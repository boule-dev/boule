using System.Collections;
using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// A program to run, as spawn, system, exec, IO.popen and `command` take it. It is started with posix_spawn, because a copy of this process
/// (fork) would have only one of the threads that .NET needs, so no Ruby code could run in it.
/// </summary>
sealed unsafe partial class Launch : IDisposable
{
    [DllImport("libc")]
    static extern int posix_spawn(out int pid, byte* path, void* actions, void* attributes, byte** arguments, byte** environment);

    [DllImport("libc")]
    static extern int posix_spawn_file_actions_init(void* actions);

    [DllImport("libc")]
    static extern int posix_spawn_file_actions_destroy(void* actions);

    [DllImport("libc")]
    static extern int posix_spawn_file_actions_adddup2(void* actions, int from, int to);

    [DllImport("libc")]
    static extern int posix_spawn_file_actions_addclose(void* actions, int file);

    [DllImport("libc")]
    static extern int posix_spawn_file_actions_addopen(void* actions, int file, byte* path, int flags, nint mode);

    [DllImport("libc")]
    static extern int posix_spawn_file_actions_addchdir_np(void* actions, byte* path);

    [DllImport("libc")]
    static extern int posix_spawnattr_init(void* attributes);

    [DllImport("libc")]
    static extern int posix_spawnattr_destroy(void* attributes);

    [DllImport("libc")]
    static extern int posix_spawnattr_setflags(void* attributes, short flags);

    [DllImport("libc")]
    static extern int posix_spawnattr_setpgroup(void* attributes, int group);

    [DllImport("libc")]
    static extern int posix_spawnattr_setsigdefault(void* attributes, void* signals);

    [DllImport("libc", SetLastError = true)]
    static extern int execve(byte* path, byte** arguments, byte** environment);

    [DllImport("libc", SetLastError = true)]
    static extern int access(byte[] path, int mode);

    [DllImport("libc", SetLastError = true)]
    static extern int chdir(byte[] path);

    [DllImport("libc")]
    static extern uint umask(uint mask);

    static int fcntl(int file, int command, int argument) => SystemCalls.Control(file, command, argument);

    [DllImport("libc", SetLastError = true)]
    static extern int dup2(int from, int to);

    [DllImport("libc")]
    static extern int close(int file);

    [DllImport("libc", SetLastError = true)]
    static extern int setpgid(int pid, int group);

    [DllImport("libc", SetLastError = true)]
    static extern int kill(int pid, int signal);

    [DllImport("libc", SetLastError = true)]
    static extern int waitpid(int pid, out int status, int flags);

    [DllImport("libc", SetLastError = true)]
    static extern int prlimit(int pid, int resource, in RT.Limits now, nint before);

    const int NotFound = 2, // ENOENT
        NotExecutable = 8, // ENOEXEC
        BadFile = 9, // EBADF
        NotAllowed = 13, // EACCES
        Interrupted = 4, // EINTR
        Executable = 1, // X_OK
        GetFlags = 1, // F_GETFD
        SetFlags = 2; // F_SETFD

    static readonly int Duplicate = SystemCalls.DuplicateCloseOnExec;

    static readonly byte[] shell = "/bin/sh"u8.ToArray();

    // ---- what to run

    byte[] program; // as given
    byte[][] arguments; // with the name of the program first
    List<(string Name, byte[] Value)> changes; // of the environment, null to remove one

    /// <summary>What errors call the program: the first word, or everything if the shell runs it.</summary>
    public RString Name { get; private set; }

    // ---- options. Descriptors are numbers here, because the ones of the child are

    readonly List<(int Target, int Source)> copies = [], // of descriptors that this process has
        childCopies = []; // [:child, number]: of what the child has after that
    readonly List<int> closed = [];
    readonly List<(int[] Targets, string Path, int Flags, int Mode)> files = [];
    readonly List<Descriptor> held = []; // so that no other thread closes them meanwhile
    readonly List<IoFile> used = []; // the same for the garbage collector: a socket is closed when its IoFile is lost
    readonly List<Descriptor> own = []; // opened here
    readonly List<(int Resource, RT.Limits Limits)> limits = [];
    readonly HashSet<string> given = [];
    int? group;
    uint? mask;
    string directory;
    bool cleanEnvironment,
        closeOthers;

    /// <summary>The option of system, or null if it was not given.</summary>
    public bool? Raises { get; private set; }

    /// <summary>
    /// The path of a terminal that becomes the standard streams of the program and controls it. The program gets a session of its own. Not for Windows.
    /// </summary>
    public string Terminal { get; set; }

    /// <param name="a">[env,] command... [, options]</param>
    /// <param name="shell">Whether a single string is a command line, which the shell runs if that is needed.</param>
    public static Launch Of(Value[] a, bool shell, bool mayRaise = false)
    {
        var launch = new Launch();
        try
        {
            var options = a.Length > 0 ? HashFrom(a[^1]) : null;
            if (options != null)
                a = a[..^1];
            var environment = a.Length > 0 ? HashFrom(a[0]) : null;
            if (environment != null)
                a = a[1..];
            var (program, words) = Words(a);
            if (options != null && launch.TakeOptions(options) is { } wrong)
                foreach (var (key, _) in wrong.Items())
                    throw RT.Err(RT.CArgumentError, key.O is RSymbol ? "wrong exec option symbol: " + ((RSymbol)key.O).Name : "wrong exec option");
            if (launch.Raises != null && !mayRaise)
                throw RT.Err(RT.CArgumentError, "exception option is not allowed");
            if (environment != null)
                launch.ChangeEnvironment(environment);
            launch.SetProgram(program, words, shell && program == null && words.Length == 1);
            return launch;
        }
        catch
        {
            launch.Dispose();
            throw;
        }
    }

    /// <summary>A Hash, or what has to_hash. Strings and Arrays are part of the command whatever they respond to.</summary>
    static RHash HashFrom(Value v) => v.O is RString or RArray ? null : RT.TryConvert<RHash>(v, "to_hash", "Hash")?.O as RHash;

    /// <summary>The program if it was given apart from its first argument, and the arguments.</summary>
    static (RString Program, RString[] Words) Words(Value[] a)
    {
        if (a.Length == 0)
            throw RT.ArgErr(0, "1+");
        static RString Text(Value v)
        {
            var s = RT.ToStr(v);
            return s.Sp.Contains((byte)0) ? throw RT.Err(RT.CArgumentError, "string contains null byte") : s;
        }
        RString program = null;
        a = [.. a];
        if (RT.TryConvert<RArray>(a[0], "to_ary", "Array")?.O is RArray both)
        {
            if (both.ToArray() is not [var file, var name])
                throw RT.Err(RT.CArgumentError, "wrong first argument");
            program = Text(file);
            a[0] = name;
        }
        return (program, Array.ConvertAll(a, Text));
    }

    void SetProgram(RString file, RString[] words, bool commandLine)
    {
        Name = file ?? words[0];
        RT.NoteEncoding(Name);
        if (commandLine && OperatingSystem.IsWindows())
            line = Name.ToString();
        else if (!commandLine)
        {
            program = Name.Sp.ToArray();
            arguments = Array.ConvertAll(words, w => w.Sp.ToArray());
        }
        else if (NeedsShell(Name.Sp))
            (program, arguments) = (shell, ["sh"u8.ToArray(), "-c"u8.ToArray(), Name.Sp.ToArray()]);
        else
        {
            var parts = new List<byte[]>();
            var text = Name.Sp;
            foreach (var part in text.SplitAny(" \t"u8))
                if (!text[part].IsEmpty)
                    parts.Add(text[part].ToArray());
            arguments = [.. parts];
            program = parts.Count > 0 ? parts[0] : [];
            Name = Name.New(program);
        }
    }

    /// <summary>The rules of CRuby: without a shell where that makes no difference, so that a program that is not there is an error.</summary>
    static bool NeedsShell(ReadOnlySpan<byte> line)
    {
        if (line.IndexOfAny("*?{}[]<>()~&|\\$;'`\"\n#"u8) >= 0)
            return true;
        line = line.TrimStart(" \t"u8);
        int end = line.IndexOfAny(" \t"u8);
        var first = end < 0 ? line : line[..end];
        int assigns = first.IndexOf((byte)'=');
        if (assigns >= 0 && !first[..assigns].Contains((byte)'/'))
            return true;
        return shellWords.Contains(System.Text.Encoding.Latin1.GetString(first));
    }

    // commands of the shell itself. CRuby leaves out those that are programs too, or that change nothing outside of the shell, such as cd
    static readonly HashSet<string> shellWords =
    [
        "!", ".", ":", "break", "case", "continue", "do", "done", "elif", "else", "esac", "eval", "exec", "exit", "export", "fi", "for",
        "if", "in", "readonly", "return", "set", "shift", "then", "times", "trap", "unset", "until", "while",
    ];

    public void ChangeEnvironment(RHash environment)
    {
        changes = [];
        foreach (var (key, value) in environment.Items())
        {
            static RString Text(Value v)
            {
                var s = RT.ToStr(v);
                return s.Sp.Contains((byte)0) ? throw RT.Err(RT.CArgumentError, "string contains null byte") : s;
            }
            var name = Text(key);
            if (name.Sp.Contains((byte)'='))
                throw RT.Err(RT.CArgumentError, "environment name contains a equal : " + name);
            changes.Add((RawText.Of(name), value.IsNil ? null : Text(value).Sp.ToArray()));
        }
    }

    // ---- reading the options

    /// <returns>Those that are not for starting a program, or null.</returns>
    public RHash TakeOptions(RHash options)
    {
        RHash others = null;
        foreach (var (key, value) in options.Items())
            if (!TakeOption(key, value))
                (others ??= new()).Set(key, value);
        return others;
    }

    bool TakeOption(Value key, Value value)
    {
        if (key.O is not RSymbol { Name: var name })
        {
            if (key.O is not (null or IoObj or RArray) || key.IsFlo)
                return false;
            Redirect(key, value);
            return true;
        }
        void Once()
        {
            if (!given.Add(name))
                throw RT.Err(RT.CArgumentError, name + " option specified twice");
        }
        bool Flag() =>
            value.IsNil || value.O == RT.FalseO ? false
            : value.O == RT.TrueO ? true
            : throw RT.Err(RT.CArgumentError, $"expected true or false as {name}: {RT.Inspect(value)}");
        switch (name)
        {
            case "in" or "out" or "err":
                Redirect(key, value);
                break;
            case "new_pgroup" when OperatingSystem.IsWindows():
                Once();
                group = Flag() ? 0 : null;
                break;
            case "pgroup" when !OperatingSystem.IsWindows():
                Once();
                if (!RT.Truthy(value))
                    break;
                group = value.O == RT.TrueO ? 0 : RT.ToInt(value);
                if (group < 0)
                    throw RT.Err(RT.CArgumentError, $"negative process group ID : {group}");
                break;
            case "unsetenv_others":
                Once();
                cleanEnvironment = Flag();
                break;
            case "chdir":
                Once();
                directory = RT.ToPath(value);
                break;
            case "umask":
                Once();
                mask = RT.ToUInt(value);
                break;
            case "close_others":
                Once();
                closeOthers = Flag();
                break;
            case "exception":
                Once();
                Raises = Flag();
                break;
            case "uid" or "gid":
                throw RT.Err(RT.CNotImpl, name + " option is unimplemented on this machine");
            default:
                int resource =
                    name.StartsWith("rlimit_") && !name.Any(char.IsUpper) ? RT.ResourceNumber(name["rlimit_".Length..].ToUpperInvariant()) : -1;
                if (resource < 0)
                    return false;
                var both = RT.TryConvert<RArray>(value, "to_ary", "Array")?.O is RArray list ? list.ToArray() : [value];
                if (both.Length is not (1 or 2))
                    throw RT.Err(RT.CArgumentError, "wrong exec rlimit option");
                limits.Add((resource, new() { Current = RT.LimitFrom(RT.ToInteger(both[0])), Maximum = RT.LimitFrom(RT.ToInteger(both[^1])) }));
                break;
        }
        return true;
    }

    static readonly string[] standardNames = ["in", "out", "err"];

    /// <summary>The number of a descriptor that is given as a number, a name or an IO.</summary>
    int Descriptor(Value v)
    {
        long number;
        if (v.O == null && !v.IsFlo)
            number = v.N;
        else if (v.O is RSymbol y)
            number = Array.IndexOf(standardNames, y.Name) is >= 0 and var i ? i : throw WrongAction();
        else if (RT.TryConvert<IoObj>(v, "to_io", "IO")?.O is IoObj io)
        {
            var file = RT.OpenFileOf(io);
            if (file.Duplex && file.Inner != file.Sink)
                throw RT.Err(RT.CArgumentError, "duplex IO redirection");
            used.Add(file);
            number = Hold(RT.HandleOf(file.Reads ? file.Inner : file.Sink));
        }
        else
            throw WrongAction();
        return number is >= 0 and <= int.MaxValue ? (int)number : throw RT.Err(RT.CArgumentError, "negative file descriptor");
    }

    static RubyError WrongAction() => RT.Err(RT.CArgumentError, "wrong exec redirect action");

    int Hold(Descriptor handle)
    {
        bool done = false;
        try
        {
            handle.DangerousAddRef(ref done);
        }
        catch (ObjectDisposedException)
        {
            throw IoFile.ClosedElsewhere();
        }
        held.Add(handle);
        return handle.Number;
    }

    void Redirect(Value key, Value value)
    {
        int[] Targets() => key.O is RArray list ? Array.ConvertAll(list.ToArray(), Descriptor) : [Descriptor(key)];
        void Copy(List<(int, int)> to, int source)
        {
            foreach (int target in Targets())
                to.Add((target, source));
        }
        if (value.O is RSymbol { Name: var name })
            if (name == "close")
                closed.AddRange(Targets());
            else if (Array.IndexOf(standardNames, name) is >= 0 and var number)
                Copy(copies, number);
            else
                throw RT.Err(RT.CArgumentError, "wrong exec redirect symbol: " + name);
        else if (value.O == null && !value.IsFlo)
            Copy(copies, RT.ToInt(value));
        else if (value.O is IoObj)
            Copy(copies, Descriptor(value));
        else if (value.O is RArray list)
        {
            var parts = list.ToArray();
            if (parts is [{ O: RSymbol { Name: "child" } }, var other])
            {
                Copy(childCopies, Descriptor(other));
                return;
            }
            var path = RT.ToPath(parts.Length > 0 ? parts[0] : RT.Nil);
            var mode = parts.Length > 1 ? parts[1] : RT.Nil;
            int flags = mode.IsNil ? 0 : mode.O is RString ? RT.OpenMode.Of(null, mode).FlagsOr(0) : (int)RT.ToLong(mode);
            files.Add((Targets(), path, flags, parts.Length > 2 && !parts[2].IsNil ? (int)RT.ToLong(parts[2]) : 0x1a4)); // 0644
        }
        else if (value.O is RString)
        {
            var targets = Targets();
            files.Add((targets, RT.ToPath(value), targets.All(t => t is 1 or 2) ? RT.WriteOnly | RT.Create | RT.Truncate : 0, 0x1a4));
        }
        else if (RT.TryConvert<IoObj>(value, "to_io", "IO") is { } io)
            Copy(copies, Descriptor(io));
        else
            throw WrongAction();
    }

    /// <summary>Makes a pipe the standard input or output of the program.</summary>
    /// <returns>The other end, which is this process's.</returns>
    public Descriptor Pipe(int target)
    {
        var (reads, writes) = RT.OpenPipe();
        var (theirs, ours) = target == 0 ? (reads, writes) : (writes, reads);
        own.Add(theirs);
        copies.Add((target, theirs.Number));
        UnixStream.SetNonBlocking(ours, true); // what waits here looks with poll first
        return ours;
    }

    public void Dispose()
    {
        foreach (var handle in held)
            handle.DangerousRelease();
        held.Clear();
        GC.KeepAlive(used);
        foreach (var handle in own)
            handle.Dispose();
        own.Clear();
    }

    // ---- getting ready

    /// <summary>Opens the files and sees what the descriptors are going to be. Errors here are always raised, also by system.</summary>
    public void Prepare()
    {
        foreach (var (targets, path, flags, mode) in files)
        {
            int opened;
            var handle = RT.OpenDescriptorOf(path, flags, mode, "- " + path);
            own.Add(handle);
            opened = handle.Number;
            foreach (int target in targets)
                copies.Add((target, opened));
        }
        files.Clear();
        var seen = new Dictionary<int, int?>(); // target and the number in the child that it is a copy of; null for others, -1 if closed
        void See(int target, int? from)
        {
            if (!seen.TryAdd(target, from))
                throw RT.Err(RT.CArgumentError, $"fd {target} specified twice");
        }
        foreach (var (target, _) in copies)
            See(target, null);
        foreach (int target in closed)
            See(target, -1);
        foreach (var (target, source) in childCopies)
            See(target, source);
        for (int i = 0; i < childCopies.Count; i++)
        {
            var (target, source) = childCopies[i];
            int last = source;
            for (int depth = 0; seen.TryGetValue(last, out var next); depth++)
                if (next is not >= 0)
                {
                    if (next == null)
                        goto found;
                    break;
                }
                else if (depth > childCopies.Count)
                    throw RT.Err(RT.CArgumentError, $"cyclic child fd redirection from {source}");
                else
                    last = next.Value;
            throw RT.Err(RT.CArgumentError, $"child fd {source} is not redirected");
            found:
            childCopies[i] = (target, last);
        }
        // all copies are made at once: one that replaces a descriptor must not change the source of the next one
        var replaced = copies.Select(c => c.Target).ToHashSet();
        if (replaced.Count == 0)
            return;
        int free = replaced.Max() + 1;
        for (int i = 0; i < copies.Count; i++)
            if (copies[i] is var (target, source) && source != target && replaced.Contains(source) && copies.Count > 1)
            {
                int copy = fcntl(source, Duplicate, free);
                if (copy < 0)
                    throw RT.SystemError(Marshal.GetLastPInvokeError(), "- dup");
                own.Add(new Descriptor(copy, true));
                copies[i] = (target, copy);
            }
    }

    /// <summary>Ruby makes pipes that do not wait. Other programs do not expect that of their standard streams.</summary>
    void LetWait()
    {
        for (int target = 0; target <= 2; target++)
            if (!closed.Contains(target))
            {
                int number = target;
                if (childCopies.FindIndex(c => c.Target == number) is >= 0 and var i)
                    number = childCopies[i].Source;
                if (copies.FindIndex(c => c.Target == number) is >= 0 and var j)
                    number = copies[j].Source;
                else if (Terminal != null)
                    continue;
                UnixStream.SetNonBlocking(new Descriptor(number, false), false);
            }
    }

    /// <summary>Those that a program inherits unless close_others is given.</summary>
    IEnumerable<int> Others()
    {
        foreach (var entry in OperatingSystem.IsMacOS() ? Directory.GetFileSystemEntries("/dev/fd") : Directory.GetFiles("/proc/self/fd"))
            if (int.TryParse(Path.GetFileName(entry), out int number) && number > 2 && fcntl(number, GetFlags, 0) == 0)
                if (!copies.Exists(c => c.Target == number) && !childCopies.Exists(c => c.Target == number))
                    yield return number;
    }

    byte[] FromEnvironment(string name)
    {
        if (changes != null && changes.FindLast(c => c.Name == name) is { Value: { } value })
            return value;
        return EnvironmentVariables.Get(name) is { } text ? RawText.Bytes(text) : null;
    }

    byte[][] FullEnvironment()
    {
        var all = new Dictionary<string, byte[]>();
        if (!cleanEnvironment)
            foreach (var (name, value) in EnvironmentVariables.All())
                all[name] = RawText.Bytes(value);
        foreach (var (name, value) in changes ?? [])
            if (value == null)
                all.Remove(name);
            else
                all[name] = value;
        return [.. all.Select(x => (byte[])[.. RawText.Bytes(x.Key), (byte)'=', .. x.Value])];
    }

    /// <summary>The file of the program, or null.</summary>
    byte[] Find()
    {
        if (program.Length == 0)
            return null;
        if (program.Contains((byte)'/'))
            return program;
        var places = FromEnvironment("PATH") ?? "/usr/local/bin:/usr/ucb:/usr/bin:/bin:."u8.ToArray();
        foreach (var place in places.AsSpan().Split((byte)':'))
        {
            var folder = places.AsSpan(place);
            byte[] file = folder.IsEmpty ? [.. "./"u8, .. program] : [.. folder, (byte)'/', .. program];
            if (access([.. file, 0], Executable) == 0 && FileStatus.Of(RawText.Of(file)) is { Error: 0, Kind: not FileStatus.Folder })
                return file;
        }
        return null;
    }

    /// <summary>C strings and arrays of them.</summary>
    sealed class Block : IDisposable
    {
        readonly List<nint> parts = [];

        public byte* Text(byte[] s)
        {
            var to = (byte*)Marshal.AllocHGlobal(s.Length + 1);
            parts.Add((nint)to);
            s.CopyTo(new Span<byte>(to, s.Length));
            to[s.Length] = 0;
            return to;
        }

        public byte** Texts(byte[][] all)
        {
            var to = (byte**)Marshal.AllocHGlobal((all.Length + 1) * sizeof(byte*));
            parts.Add((nint)to);
            for (int i = 0; i < all.Length; i++)
                to[i] = Text(all[i]);
            to[all.Length] = null;
            return to;
        }

        public void Dispose()
        {
            foreach (var part in parts)
                Marshal.FreeHGlobal(part);
        }
    }

    // ---- running

    /// <summary>What a descriptor that cannot be used, a missing program and the like give, instead of an exception: system returns nil then.</summary>
    public readonly record struct Outcome(int Pid, int Error, string Detail)
    {
        public RubyError Exception => RT.SystemError(Error, "- " + Detail);
    }

    Outcome Failure(int error) => new(-1, error, RT.Reported(Name));

    /// <summary>Starts the program. Prepare must have run.</summary>
    public Outcome Start()
    {
        if (OperatingSystem.IsWindows())
            return StartOnWindows();
        foreach (var (_, source) in copies)
            if (fcntl(source, GetFlags, 0) < 0)
                return new(-1, BadFile, "dup2");
        var file = Find();
        if (file == null)
            return Failure(NotFound);
        var words = arguments;
        // on macOS a terminal that posix_spawn opens does not control the program
        opensTerminal = Terminal != null && OperatingSystem.IsMacOS();
        bool wrapped = mask != null || limits.Count > 0 || Signals.IgnoredHere != 0 || opensTerminal;
        if (wrapped)
        {
            // Only the process itself can set these before the program starts, so a shell does. For the limits it waits until this process has
            // set them. (If it stopped itself instead, a Process.wait of another thread could take that status away.)
            if (Missing(file) is not 0 and var error)
                return Failure(error);
            if (limits.Count > 0)
            {
                if (OperatingSystem.IsMacOS()) // a process can only set its own there
                    throw RT.NotHere("limits for another process: prlimit");
                (gate, var opens) = RT.OpenPipe();
                own.AddRange([gate, opens]);
                gateOpens = opens;
                gateNumber = FreeDigit(gate);
                FindFewFiles();
            }
            if (opensTerminal)
            {
                (started, ready) = RT.OpenPipe();
                own.AddRange([started, ready]);
                readyNumber = FreeDigit(ready);
            }
            // bash can give the program another name than its file's, and every macOS has it. As sh it does not read what BASH_ENV names
            words = ["sh"u8.ToArray(), "-c"u8.ToArray(), Script(), file, .. opensTerminal ? words : words[1..]];
            file = opensTerminal ? "/bin/bash"u8.ToArray() : shell;
        }
        LetWait();
        int pid = 0,
            result = Spawn(file, words, ref pid);
        if (result == NotExecutable) // a script that does not say what runs it
            result = Spawn(shell, [shell, file, .. words[1..]], ref pid);
        if (result != 0)
            return directory != null && FileStatus.Of(directory) is { Error: 0, Kind: not FileStatus.Folder } ? new(-1, 20, directory) // ENOTDIR
                : directory != null && access(Directory0, Executable) != 0 ? new(-1, Marshal.GetLastPInvokeError(), directory)
                : group > 0 && result is 1 or 3 ? new(-1, result, "setpgid") // EPERM, ESRCH
                : Failure(result);
        if (opensTerminal)
            WaitUntilStarted();
        return limits.Count > 0 ? Limit(pid) : new(pid, 0, null);
    }

    Descriptor gate, // where the shell reads a line before it goes on, and the other end
        gateOpens;
    int gateNumber; // what the shell knows it as

    Descriptor started, // where this process reads until the shell closes the other end
        ready;
    int readyNumber;

    /// <summary>
    /// Waits until the shell becomes the program. Before that a Ctrl+C would not reach it, and if somebody closed the terminal, the shell
    /// would wait forever to open it.
    /// </summary>
    void WaitUntilStarted()
    {
        ready.Dispose();
        byte nothing = 0;
        while (SystemCalls.Read(started, ref nothing, 1) < 0 && Marshal.GetLastPInvokeError() == Interrupted) { }
    }

    /// <summary>A descriptor for the shell, which only takes numbers with one digit, that the program does not get from here.</summary>
    int FreeDigit(Descriptor source)
    {
        for (int number = 3; number <= 9; number++)
            if (
                !closed.Contains(number)
                && !copies.Exists(c => c.Target == number || c.Source == number)
                && !childCopies.Exists(c => c.Target == number || c.Source == number)
                && number != source.Number
                && fcntl(number, GetFlags, 0) != 0 // open, and children inherit it
            )
                return number;
        throw RT.SystemError(24, "- pipe"); // EMFILE
    }

    /// <summary>The shell has to open the terminal once more.</summary>
    bool opensTerminal;

    /// <summary>What the shell does before it becomes the program.</summary>
    byte[] Script()
    {
        var script = new MemoryStream();
        void Add(string text) => script.Write(System.Text.Encoding.ASCII.GetBytes(text));
        void AddQuoted(byte[] text)
        {
            Add("'");
            script.Write(text.SelectMany(b => b == '\'' ? "'\\''"u8.ToArray() : [b]).ToArray());
            Add("'");
        }
        if (limits.Count > 0)
            Add($"read BOULE_GO <&{gateNumber} || exit 127; exec {gateNumber}<&-; unset BOULE_GO; "); // no line comes if this process ends
        if (Signals.IgnoredHere is not 0 and var ignored)
            Add($"trap '' {ignored}; ");
        if (opensTerminal)
            Add($": <>'{Terminal}'; ");
        if (mask is { } m)
            Add($"umask {Convert.ToString(m & 0x1ff, 8)}; "); // 0777
        byte[] last = null; // the variable _
        // shells add these to the environment, or change them
        foreach (var name in new[] { "PWD", "OLDPWD", "SHLVL", "_" })
        {
            var value =
                changes?.FindLast(c => c.Name == name) is { Name: not null } change ? change.Value
                : cleanEnvironment ? null
                : FromEnvironment(name);
            if (value == null)
                // bash sets SHLVL again before exec, but the environment never has an array
                Add(name == "SHLVL" && opensTerminal ? "unset SHLVL; declare -a SHLVL; " : $"unset {name}; ");
            else if (name == "_")
                last = value;
            else if (name is "PWD" or "OLDPWD" || !opensTerminal)
            {
                if (name == "SHLVL") // that of BusyBox counts, and bash takes 1 away at the exec
                    Add("[ \"$BASH_VERSION\" ] || ");
                Add(name + "=");
                AddQuoted(value);
                Add($"; export {name}; ");
            }
        }
        if (fewFiles is { } files)
            Add($"ulimit -Sn {files.Current}; ulimit -Hn {files.Maximum}; ");
        if (opensTerminal) // not at the exec itself: bash 3.2 of macOS leaves a copy open for the program then
            Add($"exec {readyNumber}>&-; ");
        if (opensTerminal && last != null)
        {
            Add("_=");
            AddQuoted(last);
            Add(" ");
        }
        Add(opensTerminal ? "exec -a \"$1\" \"$0\" \"${@:2}\"" : "exec \"$0\" \"$@\"");
        return script.ToArray();
    }

    byte[] Directory0 => RawText.ForC(directory);

    /// <summary>The error that running a file would give, as far as that can be seen before.</summary>
    int Missing(byte[] file)
    {
        var path = RawText.Of(file);
        if (directory != null)
            path = Path.Combine(directory, path);
        var status = FileStatus.Of(path);
        return status.Error != 0 ? NotFound
            : status.Kind == FileStatus.Folder || access(RawText.ForC(path), Executable) != 0 ? NotAllowed
            : 0;
    }

    /// <summary>
    /// A limit for descriptors that is too small for the shell: it needs some of its own, with numbers above 9. So it sets this one last
    /// itself. An error would only show there, so Limit sets the same as far as the shell can take it. Null if there is none.
    /// </summary>
    RT.Limits? fewFiles;

    const ulong ShellFiles = 32;

    void FindFewFiles()
    {
        int files = RT.ResourceNumber("NOFILE"),
            last = limits.FindLastIndex(l => l.Resource == files);
        if (last < 0 || limits[last].Limits is not { Current: < ShellFiles } wanted || wanted.Current > wanted.Maximum)
            return;
        fewFiles = wanted;
        limits.RemoveAll(l => l.Resource == files);
        ulong own = RT.NativeProcess.getrlimit(files, out var mine) == 0 ? mine.Maximum : ShellFiles,
            most = Math.Max(wanted.Maximum, Math.Min(own, ShellFiles)); // only root may set more than there was
        limits.Add((files, new() { Current = Math.Min(most, ShellFiles), Maximum = most }));
    }

    /// <summary>Sets the limits of the shell that Start started, and lets it go on.</summary>
    Outcome Limit(int pid)
    {
        foreach (var (resource, limit) in limits)
            if (prlimit(pid, resource, limit, 0) != 0)
            {
                int error = Marshal.GetLastPInvokeError();
                const int end = 9; // SIGKILL
                kill(pid, end);
                while (waitpid(pid, out _, 0) < 0 && Marshal.GetLastPInvokeError() == Interrupted) { }
                return new(-1, error, "setrlimit");
            }
        try
        {
            SystemCalls.Write(gateOpens, ref System.Runtime.InteropServices.MemoryMarshal.GetReference("\n"u8), 1);
        }
        catch (IOException) { } // somebody killed it already
        return new(pid, 0, null);
    }

    int Spawn(byte[] file, byte[][] words, ref int pid)
    {
        // more than the opaque structs of any C library take
        const int size = 1024;
        byte* actions = stackalloc byte[size],
            attributes = stackalloc byte[size];
        using var block = new Block();
        using var alone = SystemCalls.AloneOnMac();
        posix_spawn_file_actions_init(actions);
        posix_spawnattr_init(attributes);
        try
        {
            if (gate != null)
                Check(posix_spawn_file_actions_adddup2(actions, gate.Number, gateNumber)); // first, because a copy may take the number
            if (ready != null)
                Check(posix_spawn_file_actions_adddup2(actions, ready.Number, readyNumber));
            if (Terminal != null)
            {
                const int readWrite = 2; // O_RDWR
                // the first terminal that the first process of a session opens controls it
                Check(posix_spawn_file_actions_addopen(actions, 0, block.Text(System.Text.Encoding.UTF8.GetBytes(Terminal)), readWrite, 0));
                Check(posix_spawn_file_actions_adddup2(actions, 0, 1));
                Check(posix_spawn_file_actions_adddup2(actions, 0, 2));
            }
            foreach (var (target, source) in copies)
                Check(posix_spawn_file_actions_adddup2(actions, source, target));
            foreach (int number in closed)
                Check(posix_spawn_file_actions_addclose(actions, number));
            foreach (var (target, source) in childCopies)
                Check(posix_spawn_file_actions_adddup2(actions, source, target));
            if (closeOthers)
                foreach (int number in Others())
                    Check(posix_spawn_file_actions_addclose(actions, number));
            if (directory != null)
                Check(posix_spawn_file_actions_addchdir_np(actions, block.Text(RawText.Bytes(directory))));
            const short setGroup = 2,
                setDefault = 4;
            if (group is { } g)
                posix_spawnattr_setpgroup(attributes, g);
            // ignored signals stay ignored in a new program, except for SIGPIPE, even if trap ignores it. That is so in CRuby, too
            var defaults = stackalloc ulong[16]; // a sigset_t
            new Span<ulong>(defaults, 16).Clear();
            const int brokenPipe = 13; // SIGPIPE
            foreach (int signal in Signals.IgnoredUnasked().Append(brokenPipe))
                defaults[0] |= 1UL << (signal - 1);
            posix_spawnattr_setsigdefault(attributes, defaults);
            int flags = setDefault;
            if (group != null)
                flags |= setGroup;
            if (Terminal != null)
                flags |= OperatingSystem.IsMacOS() ? 0x400 : 0x80; // POSIX_SPAWN_SETSID
            posix_spawnattr_setflags(attributes, (short)flags);
            return posix_spawn(out pid, block.Text(file), actions, attributes, block.Texts(words), block.Texts(FullEnvironment()));
        }
        finally
        {
            posix_spawn_file_actions_destroy(actions);
            posix_spawnattr_destroy(attributes);
        }

        static void Check(int error)
        {
            if (error != 0)
                throw RT.SystemError(error, "");
        }
    }

    /// <summary>
    /// Runs the program in place of this one. Returns only if that fails, or null if a signal came before that this program has to react to. Everything is
    /// as before then.
    /// </summary>
    /// <param name="looks">Whether to look for signals.</param>
    public Outcome? Replace(bool looks)
    {
        if (OperatingSystem.IsWindows())
            return ReplaceOnWindows();
        foreach (var (_, source) in copies)
            if (fcntl(source, GetFlags, 0) < 0)
                return new(-1, BadFile, "dup2");
        var file = Find();
        if (file == null)
            return Failure(NotFound);
        var undo = new Stack<Action>();
        void Change(int target, int source)
        {
            const int first = 10; // out of the way
            int flags = fcntl(target, GetFlags, 0),
                saved = flags < 0 ? -1 : fcntl(target, Duplicate, first);
            undo.Push(() =>
            {
                if (saved < 0)
                    close(target);
                else
                {
                    dup2(saved, target);
                    fcntl(target, SetFlags, flags);
                    close(saved);
                }
            });
            if (source < 0)
                close(target);
            else if (source == target)
                fcntl(target, SetFlags, 0);
            else
                dup2(source, target);
        }
        using var block = new Block();
        using var alone = SystemCalls.AloneOnMac();
        try
        {
            if (group is { } g && setpgid(0, g) != 0)
                return new(-1, Marshal.GetLastPInvokeError(), "setpgid");
            foreach (var (resource, limit) in limits)
                if (RT.NativeProcess.setrlimit(resource, limit) != 0)
                    return new(-1, Marshal.GetLastPInvokeError(), "setrlimit");
            if (mask is { } m)
            {
                uint before = umask(m);
                undo.Push(() => umask(before));
            }
            LetWait();
            var others = closeOthers ? Others().ToArray() : [];
            foreach (var (target, source) in copies)
                Change(target, source);
            foreach (int number in closed)
                Change(number, -1);
            foreach (var (target, source) in childCopies)
                Change(target, source);
            foreach (int number in others)
            {
                fcntl(number, SetFlags, 1); // FD_CLOEXEC
                undo.Push(() => fcntl(number, SetFlags, 0));
            }
            if (directory != null)
            {
                var before = RawText.ForC(UnixFiles.CurrentDirectory());
                if (chdir(Directory0) != 0)
                    return new(-1, Marshal.GetLastPInvokeError(), directory);
                undo.Push(() => chdir(before));
            }
            foreach (int signal in Signals.IgnoredUnasked())
            {
                var changed = SlowCall.WithDefault(signal);
                undo.Push(changed.Dispose);
            }
            var environment = block.Texts(FullEnvironment());
            if (Signals.IgnoredHere is not 0 and var ignored)
                undo.Push(SlowCall.Ignoring(ignored).Dispose);
            var path = block.Text(file);
            var words = block.Texts(arguments);
            if (looks)
            {
                // From here on they end this program, as they would the new one
                foreach (int signal in Signals.Caught())
                {
                    var changed = SlowCall.WithDefault(signal);
                    undo.Push(changed.Dispose);
                }
                Signals.Settle();
                if (ThreadObj.Main.HasPending)
                    return null;
            }
            execve(path, words, environment);
            int error = Marshal.GetLastPInvokeError();
            if (error == NotExecutable)
                execve(block.Text(shell), block.Texts([shell, file, .. arguments[1..]]), environment);
            return Failure(error);
        }
        finally
        {
            while (undo.TryPop(out var back))
                back();
        }
    }
}
