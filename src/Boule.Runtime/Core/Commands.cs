using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>Methods that run programs, wait for them, and the Process::Status they leave in $?.</summary>
public static partial class RT
{
    static RClass CStatus;

    [ThreadStatic]
    static RBasic lastStatus; // $?

    sealed class StatusObj(RClass c) : RObject(c)
    {
        public int Pid, // only Marshal.load changes these later
            Raw; // what waitpid gives

        public StatusObj(int pid, int raw)
            : this(CStatus) => (Pid, Raw, Frozen) = (pid, raw, true);

        public bool Exited => (Raw & 0x7f) == 0;
        public bool Stopped => (Raw & 0xff) == 0x7f;
        public bool Signaled => !Exited && !Stopped;
        public int Code => Raw >> 8 & 0xff; // of exit, or the signal that stopped it
        public int Signal => Raw & 0x7f;

        /// <summary>What happened, with a space before it.</summary>
        public string Text
        {
            get
            {
                static string Name(int number) => SignalName(number) is { } name ? $"SIG{name} (signal {number})" : $"signal {number}";
                return Exited ? $" exit {Code}"
                    : Stopped ? " stopped " + Name(Code)
                    : $" {Name(Signal)}{((Raw & 0x80) != 0 ? " (core dumped)" : "")}";
            }
        }
    }

    const int NoHang = 1, // WNOHANG
        Untraced = 2, // WUNTRACED
        NoChild = 10; // ECHILD

    static void BootCommands()
    {
        CStatus = new RClass("Process::Status", CObject) { Allocator = c => new StatusObj(c) };
        var process = (RClass)CObject.K["Process"].O;
        process.K["Status"] = CStatus;
        StatusObj S(Value v) => (StatusObj)v.O;
        D0(CStatus, "exitstatus", s => S(s).Exited ? (long)S(s).Code : Nil);
        D0(CStatus, "to_i", s => (long)S(s).Raw);
        D0(CStatus, "pid", s => (long)S(s).Pid);
        D0(CStatus, "success?", s => S(s).Exited ? S(s).Code == 0 : Nil);
        D0(CStatus, "exited?", s => S(s).Exited);
        D0(CStatus, "signaled?", s => S(s).Signaled);
        D0(CStatus, "termsig", s => S(s).Signaled ? (long)S(s).Signal : Nil);
        D0(CStatus, "stopped?", s => S(s).Stopped);
        D0(CStatus, "stopsig", s => S(s).Stopped ? (long)S(s).Code : Nil);
        D0(CStatus, "coredump?", s => S(s).Signaled && (S(s).Raw & 0x80) != 0);
        D0(CStatus, "to_s", s => V($"pid {S(s).Pid}{S(s).Text}"));
        D0(CStatus, "inspect", s => V($"#<{s.O.Class.Real().Label}: {(S(s) is { Pid: 0, Raw: 0 } ? "uninitialized" : $"pid {S(s).Pid}{S(s).Text}")}>"));
        D1(CStatus, "==", (s, a) => a.O is StatusObj o ? o.Raw == S(s).Raw : Eq(a, (long)S(s).Raw));
        Undefine(Sing(CStatus), "new");
        DA(Sing(CStatus), "wait", 0, 2, (s, b, a) =>
        {
            var (pid, status, _) = WaitFor(a.Length > 0 ? ToInt(a[0]) : -1, a.Length > 1 ? ToInt(a[1]) : 0);
            return pid == 0 ? Nil : new StatusObj(pid, status);
        });

        void Everywhere(string name, FN f)
        {
            DN(CKernel, name, f);
            CKernel.M[name].V = Vis.Private;
            DN(Sing(CKernel), name, f);
        }
        Everywhere("`", (s, b, a) =>
        {
            if (a.Length != 1)
                throw ArgErr(a.Length, 1);
            var command = ToStr(a[0]);
            return !OperatingSystem.IsWindows() ? OutputOf(command) : CommandByNet(command.ToString());
        });
        Everywhere("system", (s, b, a) => RunAndWait(a));
        Everywhere("spawn", (s, b, a) => (long)Spawn(a));
        Everywhere("exec", (s, b, a) => Exec(a));
        DN(Sing(process), "spawn", (s, b, a) => (long)Spawn(a));
        DN(Sing(process), "exec", (s, b, a) => Exec(a));

        void Missing(RClass c, string name)
        {
            DN(c, name, (s, b, a) => throw NoFork(name));
            c.M[name].Unimplemented = true;
        }
        Missing(CKernel, "fork");
        CKernel.M["fork"].V = Vis.Private;
        Missing(Sing(CKernel), "fork");
        Missing(Sing(process), "fork");
        Missing(Sing(process), "_fork");
        Missing(Sing(process), "daemon");

        DN(Sing(CIO), "__popen", (s, b, a) => Popen((RClass)s.O, a));
        // for the end of the block of popen: whether the thread was killed, which does not wait for the program
        D0(CIO, "__abandon", s =>
        {
            if (!ThreadObj.Current.Killed || ((IoObj)s.O).Stream is not IoFile file)
                return false;
            Abandon(file);
            return true;
        });
        DefineWaiting(Sing(process));
    }

    static RubyError NoFork(string name) =>
        Err(
            CNotImpl,
            $"{name}() function is unimplemented on this machine: a copy of this process would have only one of the threads that .NET needs. "
                + "Use spawn or IO.popen to run a program, or Thread.new to run a block"
        );

    // ---- waiting

    [DllImport("libc", EntryPoint = "waitpid", SetLastError = true)]
    static extern int UnixWait(int pid, out int status, int flags);

    [DllImport("libc", EntryPoint = "waitid", SetLastError = true)]
    static extern unsafe int UnixWaitId(int kind, int id, void* info, int flags);

    /// <summary>
    /// waitpid, which Thread#raise and the like can interrupt. The status is only taken once the process ended, so an interrupted wait
    /// loses nothing.
    /// </summary>
    /// <returns>The pid is 0 if there is nothing yet, and -1 after an error.</returns>
    static (int Pid, int Status, int Error) WaitFor(int pid, int flags)
    {
        if (OperatingSystem.IsWindows())
            throw NotHere("wait");
        while (true)
        {
            int found = UnixWait(pid, out int status, flags | NoHang);
            if (found > 0)
            {
                lock (popened)
                    popened.RemoveAll(x => x.Process == found);
                return (found, status, 0);
            }
            if (found < 0)
                return (-1, 0, Marshal.GetLastPInvokeError());
            if ((flags & NoHang) != 0)
                return (0, 0, 0);
            const int all = 0, // P_ALL
                one = 1, // P_PID
                group = 2, // P_PGID
                exited = 4; // WEXITED
            int stopped = OperatingSystem.IsMacOS() ? 8 : 2, // WSTOPPED
                keep = OperatingSystem.IsMacOS() ? 0x20 : 0x1000000; // WNOWAIT
            var (kind, id) =
                pid > 0 ? (one, pid)
                : pid == -1 ? (all, 0)
                : (group, pid == 0 ? NativeProcess.getpgid(0) : -pid);
            int wanted = exited | keep | ((flags & Untraced) != 0 ? stopped : 0);
            unsafe int Wait()
            {
                var info = stackalloc byte[128]; // a siginfo_t
                return UnixWaitId(kind, id, info, wanted);
            }
            if (SlowCall.Useful)
                SlowCall.Run(Wait, _ => { });
            else
                Wait();
            // the next round sees errors, and whether another thread was first
        }
    }

    /// <summary>Waits for a process and sets $?. The pid is 0 if there is nothing yet.</summary>
    static int Wait(Value[] a)
    {
        var (pid, status, error) = WaitFor(a.Length > 0 ? ToInt(a[0]) : -1, a.Length > 1 && !a[1].IsNil ? (int)ToUInt(a[1]) : 0);
        if (pid < 0)
            throw SystemError(error, "");
        lastStatus = pid > 0 ? new StatusObj(pid, status) : null;
        return pid;
    }

    static void DefineWaiting(RClass p)
    {
        DA(p, "wait", 0, 2, (s, b, a) => Wait(a) is not 0 and var pid ? (long)pid : Nil);
        Also(p, "wait", "waitpid");
        DA(p, "wait2", 0, 2, (s, b, a) => Wait(a) is not 0 and var pid ? new RArray([(long)pid, lastStatus]) : Nil);
        Also(p, "wait2", "waitpid2");
        D0(p, "waitall", s =>
        {
            var all = new RArray();
            lastStatus = null;
            while (!OperatingSystem.IsWindows())
            {
                var (pid, status, error) = WaitFor(-1, 0);
                if (pid < 0)
                    return error == NoChild ? all : throw SystemError(error, "");
                lastStatus = new StatusObj(pid, status);
                all.Push(new RArray([(long)pid, lastStatus]));
            }
            return all;
        });
        D0(p, "last_status", s => lastStatus is { } status ? status : Nil);
    }

    // ---- running

    static readonly Lazy<bool> childrenReady = new(() =>
    {
        SlowCall.StopIgnoring(OperatingSystem.IsMacOS() ? 20 : 17); // or the system would throw away how they ended
        return true;
    });

    /// <summary>Starts a program. If that fails, $? gets the status 127, as from a shell.</summary>
    static Launch.Outcome Start(Launch launch)
    {
        if (OperatingSystem.IsWindows())
            throw NotHere("spawn");
        _ = childrenReady.Value;
        launch.Prepare();
        // what this program wrote comes before what the other one writes
        Out.TryFlush();
        ErrorOut.TryFlush();
        var outcome = launch.Start();
        if (outcome.Pid < 0)
            lastStatus = new StatusObj(0, 127 << 8);
        return outcome;
    }

    static int Spawn(Value[] a)
    {
        using var launch = Launch.Of(a, true);
        var outcome = Start(launch);
        return outcome.Pid < 0 ? throw outcome.Exception : outcome.Pid;
    }

    static Value RunAndWait(Value[] a)
    {
        using var launch = Launch.Of(a, true, mayRaise: true);
        lastStatus = null;
        var outcome = Start(launch);
        bool raises = launch.Raises == true;
        if (outcome.Pid < 0)
            return raises ? throw SystemError(outcome.Error, "- " + launch.Name) : Nil;
        Wait([(long)outcome.Pid]);
        var status = (StatusObj)lastStatus;
        return status.Raw == 0 || (raises ? throw Err(CRuntimeError, $"Command failed with{status.Text}: {launch.Name}") : false);
    }

    static Value Exec(Value[] a)
    {
        using var launch = Launch.Of(a, true);
        if (OperatingSystem.IsWindows())
            throw NotHere("exec");
        if (Embedded)
            throw Err(CNotImpl, "exec() would replace the .NET program that runs this. Use system or spawn");
        launch.Prepare();
        // CRuby loses what is still in the buffers
        Out.TryFlush();
        ErrorOut.TryFlush();
        throw launch.Replace().Exception;
    }

    // ---- pipes

    /// <summary>The processes of popen, so that they do not stay zombies if the program loses the IO without closing it.</summary>
    static readonly List<(WeakReference<IoFile> File, int Process)> popened = [];

    static void ReapLost()
    {
        int[] lost;
        lock (popened)
            lost = [.. popened.Where(x => !x.File.TryGetTarget(out _)).Select(x => x.Process)];
        foreach (int process in lost)
            WaitFor(process, NoHang);
    }

    /// <summary>Starts a program with pipes for what this process reads from it and writes to it.</summary>
    static IoFile StartWithPipes(Launch launch, OpenMode mode)
    {
        int flags = mode.FlagsOr(0);
        var (enc, outside) = EncodingsFor(mode.External, mode.Internal, mode.Marked);
        bool reads = (flags & WriteOnly) == 0,
            writes = (flags & (WriteOnly | ReadWrite)) != 0;
        CheckNewlines(reads, mode.Binary, enc, outside);
        var from = reads ? new UnixStream(launch.Pipe(1), FileAccess.Read) : null;
        UnixStream to = null;
        try
        {
            to = writes ? new UnixStream(launch.Pipe(0), FileAccess.Write) : null;
            var outcome = Start(launch);
            if (outcome.Pid < 0)
                throw outcome.Exception;
            launch.Dispose(); // the ends of the program, so that this one sees when it closes them
            var file = new IoFile(from ?? to, to ?? from, null) { Child = outcome.Pid, Sync = true };
            ReapLost();
            lock (popened)
                popened.Add((new(file), outcome.Pid));
            return Prepare(file, mode, enc, outside);
        }
        catch
        {
            from?.Dispose();
            to?.Dispose();
            throw;
        }
    }

    static IoObj Popen(RClass c, Value[] a)
    {
        int given = a.Length;
        var options = given > 1 ? TryConvert<RHash>(a[^1], "to_hash", "Hash")?.O as RHash : null;
        if (options != null)
            a = a[..^1];
        var environment = a.Length > 1 ? TryConvert<RHash>(a[0], "to_hash", "Hash")?.O as RHash : null;
        if (environment != null)
            a = a[1..];
        if (a.Length is not (1 or 2))
            throw ArgErr(a.Length + (options != null ? 1 : 0), options != null ? "2..3" : "1..2");
        var words = TryConvert<RArray>(a[0], "to_ary", "Array")?.O as RArray;
        if (words == null && ToStr(a[0]).Sp.SequenceEqual("-"u8))
            throw NoFork("fork");
        using var launch = words != null ? Launch.Of(words.ToArray(), false) : Launch.Of([ToStr(a[0])], true);
        if (options != null)
            options = launch.TakeOptions(options);
        if (environment != null)
            launch.ChangeEnvironment(environment);
        return new IoObj(c, StartWithPipes(launch, OpenMode.Of(options, a.Length > 1 ? a[1] : Nil)));
    }

    /// <summary>Closes an IO. If popen made it, this waits for the program and sets $?.</summary>
    static void CloseIo(IoFile file)
    {
        try
        {
            file.Close();
        }
        finally
        {
            if (file.TakeChild() is not 0 and var process)
            {
                lastStatus = null;
                if (WaitFor(process, 0) is { Pid: > 0 } ended)
                    lastStatus = new StatusObj(ended.Pid, ended.Status);
            }
        }
    }

    /// <summary>Closes an IO of popen without waiting for the program. A later popen reaps it.</summary>
    static void Abandon(IoFile file)
    {
        lock (popened)
            for (int i = 0; i < popened.Count; i++)
                if (popened[i].File.TryGetTarget(out var known) && known == file)
                    popened[i] = (new(null), popened[i].Process);
        file.TakeChild();
        file.Close();
    }

    /// <summary>What a command prints. Its input and standard error are those of this process.</summary>
    static Value OutputOf(RString command)
    {
        lastStatus = null;
        using var launch = Launch.Of([command], true);
        var file = StartWithPipes(launch, OpenMode.Of(null, Nil));
        try
        {
            var text = ReadIo(file, Nil, null);
            CloseIo(file);
            return text;
        }
        catch
        {
            Abandon(file); // Thread#raise and kill, for example of a timeout, do not wait for the program
            throw;
        }
    }

    // ---- without posix_spawn: on Windows and macOS, only for `command`

    /// <summary>What a command prints. Its input and standard error are those of this process.</summary>
    static Value CommandByNet(string command)
    {
        Out.TryFlush();
        if (command.Contains('\0'))
            throw Err(CArgumentError, "string contains null byte");
        if (string.IsNullOrWhiteSpace(command))
            throw Failed("ENOENT", "");
        if (OperatingSystem.IsWindows())
            return Run("cmd.exe", [], "/c " + command);
        // like CRuby, without a shell unless the command needs one, so that a program that is not there is an error
        if (
            command.AsSpan().IndexOfAny("*?{}[]<>()~&|\\$;'`\"\n#=%") >= 0
            || command.Split((char[])null, StringSplitOptions.RemoveEmptyEntries) is not [var name, .. var arguments]
            || shellWords.Contains(name)
        )
            return Run("/bin/sh", ["-c", command]);
        var program = FindProgram(name);
        try
        {
            return Run(program, arguments);
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 8) // ENOEXEC: a script that does not say what runs it
        {
            return Run("/bin/sh", [program, .. arguments]);
        }
        catch (Win32Exception e) // another user's program, or a script for an interpreter that is not there
        {
            throw Failed(e.NativeErrorCode == 13 ? "EACCES" : "ENOENT", name);
        }
    }

    static RString Run(string program, string[] arguments, string line = null)
    {
        var info = new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, UseShellExecute = false };
        if (line != null)
            info.Arguments = line;
        var process = Process.Start(info);
        var output = new MemoryStream();
        var over = Task.Factory.StartNew(
            () =>
            {
                process.StandardOutput.BaseStream.CopyTo(output);
                process.WaitForExit();
            },
            TaskCreationOptions.LongRunning
        );
        // a signal or Thread#raise ends this at once, while the command goes on
        if (ThreadObj.Known is { } me)
            me.WaitUntil(milliseconds => over.IsCompleted || ((IAsyncResult)over).AsyncWaitHandle.WaitOne(milliseconds));
        over.GetAwaiter().GetResult();
        using var ended = process;
        lastStatus = new StatusObj(process.Id, (process.ExitCode & 0xff) << 8);
        return new RString(output.ToArray());
    }

    /// <summary>
    /// The file that a command names. Process.Start would also look beside this program and in the current directory, and before the PATH.
    /// </summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    static string FindProgram(string name)
    {
        string error = "ENOENT";
        var places = name.Contains('/')
            ? [name]
            : (Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin:/bin")
                .Split(':')
                .Select(d => Path.Combine(d == "" ? "." : d, name));
        const UnixFileMode executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        foreach (var path in places)
            if (File.Exists(path) && (File.GetUnixFileMode(path) & executable) != 0)
                return Path.GetFullPath(path);
            else if (name.Contains('/') && Path.Exists(path))
                error = "EACCES";
        throw Failed(error, name);
    }

    static RubyError Failed(string error, string program)
    {
        lastStatus = new StatusObj(0, 127 << 8);
        return Err(
            (RClass)((RClass)CObject.K["Errno"].O).K[error].O,
            $"{(error == "ENOENT" ? "No such file or directory" : "Permission denied")} - {program}"
        );
    }

    // commands of the shell itself
    static readonly HashSet<string> shellWords =
    [
        ".", ":", "break", "case", "cd", "continue", "do", "done", "elif", "else", "esac", "eval", "exec", "exit", "export", "fi",
        "for", "if", "in", "read", "readonly", "return", "set", "shift", "then", "times", "trap", "umask", "unset", "until", "wait",
        "while",
    ];
}
