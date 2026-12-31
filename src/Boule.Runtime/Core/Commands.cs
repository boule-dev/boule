using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>Methods that run programs, wait for them, and the Process::Status they leave in $?.</summary>
public static partial class RT
{
    static RClass CStatus;

    [ThreadStatic]
    static RBasic lastStatus; // $?

    /// <summary>For C.</summary>
    internal static void SetLastStatus(int pid, int raw) => lastStatus = new StatusObj(pid, raw);

    sealed class StatusObj(RClass c) : RObject(c)
    {
        public int Pid, // only Marshal.load changes these later
            Raw; // what waitpid gives

        /// <summary>Why there is none, if the pid is -1.</summary>
        public int Error { get; init; }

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
            var (pid, status, error) = WaitFor(a.Length > 0 ? ToInt(a[0]) : -1, a.Length > 1 ? ToInt(a[1]) : 0);
            return pid == 0 ? Nil : new StatusObj(pid, status) { Error = error };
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
            return OutputOf(ToStr(a[0]));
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
        DA(Sing(process), "daemon", 0, 2, (s, b, a) =>
        {
            for (int i = 0; i < a.Length; i++)
                if (!a[i].IsNil && a[i].O != TrueO && a[i].O != FalseO)
                    throw Err(CArgumentError, $"expected true or false as {(i == 0 ? "nochdir" : "noclose")}: {Inspect(a[i])}");
            if (!OuterProcess.Exists)
                throw OuterProcess.HowToAsk is { } how
                    ? Err(CNotImpl, $"daemon() needs a second process from the start of the program. {how}")
                    : NoFork("daemon");
            Out.TryFlush();
            ErrorOut.TryFlush();
            bool stays = a.Length > 0 && Truthy(a[0]);
            if (OuterProcess.Leave(stays, a.Length > 1 && Truthy(a[1])) is not 0 and var error)
                throw SystemError(error, "daemon");
            if (!stays)
                AfterChdir?.Invoke(CurrentDirectory());
            return 0L;
        });
        Sing(process).M["daemon"].Unimplemented = !OuterProcess.Exists;
        if (OperatingSystem.IsWindows())
        {
            void NotOnWindows(RClass c, params string[] names)
            {
                foreach (var name in names)
                {
                    DN(c, name, (s, b, a) => throw NotHere(name));
                    c.M[name].Unimplemented = true;
                }
            }
            NotOnWindows(Sing((RClass)CObject.K["File"].O), "lchmod", "lchown", "lutime", "mkfifo");
            NotOnWindows(Sing((RClass)CObject.K["Dir"].O), "chroot", "fchdir", "for_fd");
            NotOnWindows(
                Sing(process),
                "getpgid", "getpgrp", "setpgid", "setpgrp", "setsid", "getsid", "getpriority", "setpriority", "getrlimit", "setrlimit", "uid=", "gid=",
                "euid=", "egid=", "groups", "groups=", "initgroups", "maxgroups", "maxgroups="
            );
        }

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
        while (true)
        {
            if (OperatingSystem.IsWindows())
            {
                var ended = Launch.Wait(pid, (flags & NoHang) == 0);
                if (ended.Pid > 0)
                    LeaveToProgram(ended.Pid); // the system may use the number again
                return ended;
            }
            if ((flags & NoHang) == 0)
            {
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
                bool ended = false;
                unsafe int Wait()
                {
                    var info = stackalloc byte[128]; // a siginfo_t
                    int result = UnixWaitId(kind, id, info, wanted);
                    ended = result == 0;
                    return result;
                }
                if (SlowCall.Useful)
                    SlowCall.Run(Wait, _ => { });
                else
                    Wait();
                if (ended && ThreadObj.Current == ThreadObj.Main)
                {
                    // Ctrl-C goes to both programs, and .NET reports it a moment after the other one has ended
                    Signals.Settle();
                    ThreadObj.Main.Check(true); // the status is not taken yet
                }
            }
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
            // else another thread was first
        }
    }

    /// <summary>Waits for a process and sets $?. The pid is 0 if there is nothing yet.</summary>
    static int Wait(Value[] a)
    {
        var (wanted, flags) = WhatToWaitFor(a);
        var (pid, status, error) = WaitFor(wanted, flags);
        if (pid < 0)
            throw SystemError(error, "");
        lastStatus = pid > 0 ? new StatusObj(pid, status) : null;
        return pid;
    }

    static (int Pid, int Flags) WhatToWaitFor(Value[] a)
    {
        CheckCount(a, 0, 2);
        return (a.Length > 0 ? ToInt(a[0]) : -1, a.Length > 1 && !a[1].IsNil ? (int)ToUInt(a[1]) : 0);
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
            while (true)
            {
                var (pid, status, error) = WaitFor(-1, 0);
                if (pid < 0)
                    return error == NoChild ? all : throw SystemError(error, "");
                lastStatus = new StatusObj(pid, status);
                all.Push(new RArray([(long)pid, lastStatus]));
            }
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
        if (!OperatingSystem.IsWindows())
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

    /// <summary>For PTY.spawn: starts a program in a session of its own, with this terminal.</summary>
    internal static int SpawnInTerminal(Value[] a, string terminal)
    {
        using var launch = Launch.Of(a, true);
        launch.Terminal = terminal;
        var outcome = Start(launch);
        return outcome.Pid < 0 ? throw outcome.Exception : outcome.Pid;
    }

    static Value RunAndWait(Value[] a)
    {
        using var launch = StartToWait(a, out int pid);
        if (pid < 0)
            return Nil;
        Wait([(long)pid]);
        return HowItEnded(launch);
    }

    /// <summary>Starts the program of Kernel#system.</summary>
    static Launch StartToWait(Value[] a, out int pid)
    {
        var launch = Launch.Of(a, true, mayRaise: true);
        try
        {
            lastStatus = null;
            var outcome = Start(launch);
            pid = outcome.Pid;
            return pid >= 0 || launch.Raises != true ? launch : throw SystemError(outcome.Error, "- " + Reported(launch.Name));
        }
        catch
        {
            launch.Dispose();
            throw;
        }
    }

    static Value HowItEnded(Launch launch)
    {
        var status = (StatusObj)lastStatus;
        return status.Raw == 0 || (launch.Raises == true ? throw Err(CRuntimeError, $"Command failed with{status.Text}: {launch.Name}") : false);
    }

    static Value Exec(Value[] a)
    {
        using var launch = Launch.Of(a, true);
        if (Embedded)
            throw Err(CNotImpl, "exec() would replace the .NET program that runs this. Use system or spawn");
        launch.Prepare();
        // CRuby loses what is still in the buffers
        Out.TryFlush();
        ErrorOut.TryFlush();
        var me = ThreadObj.Current;
        while (true)
        {
            me.LetSignalsGo();
            me.Check(false); // exec does not wait, so an error for which handle_interrupt says :on_blocking stays where it is
            // what still waits after that does so because of a handle_interrupt or the handler that runs, and not for exec
            if (launch.Replace(looks: me == ThreadObj.Main && !me.HasPending) is { } failure)
                throw failure.Exception;
        }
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

    /// <summary>The program that asks for the number of a process may wait for it itself, also after it has lost the IO.</summary>
    static void LeaveToProgram(int process)
    {
        lock (popened)
            popened.RemoveAll(x => x.Process == process);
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
            Prepare(file, mode, enc, outside);
            if ((file.Ends & LineEnds.Returns) != 0 && file.Reads)
                file.EndLinesWith(file.Ends | LineEnds.Universal);
            return file;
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
        var mode = OpenMode.Of(options, a.Length > 1 ? a[1] : Nil);
        return new IoObj(c, StartWithPipes(launch, mode));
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
                GC.KeepAlive(file); // if it were gone, ReapLost in another thread could take the status first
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
}
