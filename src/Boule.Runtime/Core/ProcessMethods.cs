using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>Process, except for clocks and commands, and the names of signals.</summary>
public static partial class RT
{
    /// <summary>For Process.setproctitle and $0. A .NET program that embeds Ruby keeps its own name.</summary>
    static RString SetTitle(Value title)
    {
        var s = ToStrItself(title);
        if (s.Sp.Contains((byte)0))
            throw Err(CArgumentError, "string contains null byte");
        if (!Embedded)
            ProcessTitle.Set(s.Sp);
        return s;
    }

    internal static class NativeProcess
    {
        [DllImport("libc")]
        public static extern int getppid();

        [DllImport("libc")]
        public static extern int getuid();

        [DllImport("libc")]
        public static extern int geteuid();

        [DllImport("libc")]
        public static extern int getgid();

        [DllImport("libc")]
        public static extern int getegid();

        [DllImport("libc", SetLastError = true)]
        public static extern int getpgid(int pid);

        [DllImport("libc", SetLastError = true)]
        public static extern int getsid(int pid);

        [DllImport("libc", SetLastError = true)]
        public static extern int kill(int pid, int signal);

        [DllImport("libc", SetLastError = true)]
        public static extern int getrlimit(int resource, out Limits limits);

        [DllImport("libc", SetLastError = true)]
        public static extern int setrlimit(int resource, in Limits limits);

        [DllImport("libc", SetLastError = true)]
        public static extern int setpgid(int pid, int group);

        [DllImport("libc", SetLastError = true)]
        public static extern int setsid();

        [DllImport("libc", SetLastError = true)]
        public static extern int getpriority(int kind, uint id);

        [DllImport("libc", SetLastError = true)]
        public static extern int setpriority(int kind, uint id, int priority);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Limits
    {
        public ulong Current,
            Maximum;
    }

    /// <summary>In a class of their own, because few programs need them.</summary>
    static class Numbered
    {
        public static readonly (string Name, int Number)[] Signals = NumberedNames(
            OperatingSystem.IsWindows() ? "EXIT:0 INT:2 ILL:4 ABRT:22 FPE:8 KILL:9 SEGV:11 TERM:15"
            : OperatingSystem.IsLinux()
                ? "EXIT:0 HUP:1 INT:2 QUIT:3 ILL:4 TRAP:5 ABRT:6 IOT:6 FPE:8 KILL:9 BUS:7 SEGV:11 SYS:31 PIPE:13 ALRM:14 TERM:15 URG:23 "
                    + "STOP:19 TSTP:20 CONT:18 CHLD:17 CLD:17 TTIN:21 TTOU:22 IO:29 XCPU:24 XFSZ:25 VTALRM:26 PROF:27 WINCH:28 USR1:10 "
                    + "USR2:12 PWR:30 POLL:29"
            : "EXIT:0 HUP:1 INT:2 QUIT:3 ILL:4 TRAP:5 ABRT:6 IOT:6 EMT:7 FPE:8 KILL:9 BUS:10 SEGV:11 SYS:12 PIPE:13 ALRM:14 TERM:15 "
                + "URG:16 STOP:17 TSTP:18 CONT:19 CHLD:20 CLD:20 TTIN:21 TTOU:22 IO:23 XCPU:24 XFSZ:25 VTALRM:26 PROF:27 WINCH:28 "
                + "USR1:30 USR2:31 INFO:29"
        );

        public static readonly (string Name, int Number)[] Resources = NumberedNames(
            OperatingSystem.IsWindows() ? ""
            : OperatingSystem.IsLinux()
                ? "CPU:0 FSIZE:1 DATA:2 STACK:3 CORE:4 RSS:5 NPROC:6 NOFILE:7 MEMLOCK:8 AS:9 SIGPENDING:11 MSGQUEUE:12 NICE:13 "
                    + "RTPRIO:14 RTTIME:15"
            : "CPU:0 FSIZE:1 DATA:2 STACK:3 CORE:4 AS:5 RSS:5 MEMLOCK:6 NPROC:7 NOFILE:8"
        );

        static (string, int)[] NumberedNames(string list)
        {
            // Not with Select: .NET has no precompiled code for it with tuples, and every program would wait for that.
            var words = list.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var r = new (string, int)[words.Length];
            for (int i = 0; i < r.Length; i++)
            {
                int colon = words[i].IndexOf(':');
                r[i] = (words[i][..colon], int.Parse(words[i].AsSpan(colon + 1)));
            }
            return r;
        }
    }

    /// <summary>The number of a resource, or -1.</summary>
    internal static int ResourceNumber(string name) =>
        Array.FindIndex(Numbered.Resources, x => x.Name == name) is >= 0 and var i ? Numbered.Resources[i].Number : -1;

    static int ResourceFrom(Value v)
    {
        if ((v.O is RSymbol ? Str(v) : TryStr(v)?.ToString()) is not { } name)
            return ToInt(v);
        return ResourceNumber(name) is >= 0 and var number ? number : throw Err(CArgumentError, "invalid resource name: " + name);
    }

    internal static ulong LimitFrom(Value v)
    {
        if ((v.O is RSymbol ? Str(v) : TryStr(v)?.ToString()) is { } name)
            return name is "INFINITY" or "SAVED_MAX" or "SAVED_CUR"
                ? OperatingSystem.IsLinux() ? ulong.MaxValue : long.MaxValue
                : throw Err(CArgumentError, "invalid resource value: " + name);
        var n = BI(ToInteger(v));
        return n >= long.MinValue && n <= ulong.MaxValue
            ? (ulong)(n & ulong.MaxValue)
            : throw Err(CRangeError, "bignum too big to convert into 'unsigned long'");
    }

    internal static string SignalName(long number) => Numbered.Signals.FirstOrDefault(x => x.Number == number).Name;

    /// <summary>The number of a signal given as a number or as a name like "INT", "SIGINT" or :INT. "-INT" gives the negative number.</summary>
    internal static int SignalNumber(Value v)
    {
        if (v.O == null || v.IsFlo)
            return ToInt(v);
        var name =
            v.O is RSymbol y ? y.Name
            : v.O is RString || Responds(v, "to_str") ? ToStr(v).ToString()
            : throw Err(CArgumentError, "bad signal type " + ClassOf(v).Real().Label);
        bool group = name.StartsWith('-');
        var bare = group ? name[1..] : name;
        if (bare.StartsWith("SIG"))
            bare = bare[3..];
        foreach (var (known, number) in Numbered.Signals)
            if (known == bare && number != 0)
                return group ? -number : number;
        throw Err(CArgumentError, $"unsupported signal '{(group ? "-" : "")}SIG{bare}'");
    }

    [DllImport("kernel32")]
    static extern int GenerateConsoleCtrlEvent(uint what, uint group);

    internal static void Kill(int signal, int pid)
    {
        if (!OperatingSystem.IsWindows())
        {
            // a negative signal goes to the process group
            if (NativeProcess.kill(signal < 0 ? -pid : pid, Math.Abs(signal)) != 0)
                throw SystemError(Marshal.GetLastPInvokeError(), "");
            return;
        }
        if (signal == 2)
        {
            const uint pressed = 1; // CTRL_BREAK_EVENT, the only one that a process group gets
            if (GenerateConsoleCtrlEvent(pressed, (uint)pid) == 0)
                throw SystemError(1, ""); // EPERM
            return;
        }
        if (signal is not (0 or 9))
            throw SystemError(22, ""); // EINVAL
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            if (signal == 9)
                process.Kill();
        }
        catch (ArgumentException)
        {
            throw SystemError(3, ""); // ESRCH
        }
    }

    static int Checked(int result, string what) =>
        result != -1 ? result : throw SystemError(Marshal.GetLastPInvokeError(), what);

    static void BootProcess()
    {
        var c = Cl("Process", null, true);
        BootClocks();
        var p = Sing(c);
        bool unix = !OperatingSystem.IsWindows();
        D0(p, "pid", s => (long)Environment.ProcessId);
        D0(p, "ppid", s => unix ? (long)OuterProcess.Parent(NativeProcess.getppid()) : WindowsCalls.ParentProcess());
        // on Windows there are no such numbers, and CRuby answers 0
        void Id(string name, Func<int> read)
        {
            D0(p, name, s => unix ? (long)read() : 0L);
        }
        Id("uid", NativeProcess.getuid);
        Id("euid", NativeProcess.geteuid);
        Id("gid", NativeProcess.getgid);
        Id("egid", NativeProcess.getegid);
        if (unix)
        {
            D1(p, "getpgid", (s, a) => (long)Checked(NativeProcess.getpgid(ToInt(a)), ""));
            D0(p, "getpgrp", s => (long)Checked(NativeProcess.getpgid(0), ""));
            BootPrivileges(c);
            DA(p, "setpgid", 2, 2, (s, b, a) => (long)Checked(NativeProcess.setpgid(ToInt(a[0]), ToInt(a[1])), ""));
            D0(p, "setpgrp", s => (long)Checked(NativeProcess.setpgid(0, 0), ""));
            D0(p, "setsid", s => (long)Checked(NativeProcess.setsid(), ""));
            DA(p, "getpriority", 2, 2, (s, b, a) =>
            {
                Marshal.SetLastSystemError(0); // -1 can be a priority
                int priority = NativeProcess.getpriority(ToInt(a[0]), (uint)ToInt(a[1]));
                return priority != -1 || Marshal.GetLastPInvokeError() == 0 ? (long)priority : Checked(-1, "");
            });
            DA(p, "setpriority", 3, 3, (s, b, a) =>
                (long)Checked(NativeProcess.setpriority(ToInt(a[0]), (uint)ToInt(a[1]), ToInt(a[2])), "")
            );
            foreach (var (name, number) in new[] { ("PROCESS", 0L), ("PGRP", 1L), ("USER", 2L) })
                c.K["PRIO_" + name] = number;
            DA(p, "getsid", 0, 1, (s, b, a) => (long)Checked(NativeProcess.getsid(a.Length > 0 ? ToInt(a[0]) : 0), ""));
        }

        foreach (var (name, number) in Numbered.Resources)
            c.K["RLIMIT_" + name] = (long)number;
        var infinity = Big(OperatingSystem.IsLinux() ? ulong.MaxValue : long.MaxValue);
        foreach (var name in new[] { "RLIM_INFINITY", "RLIM_SAVED_CUR", "RLIM_SAVED_MAX" })
            c.K[name] = infinity;
        D1(p, "getrlimit", (s, a) =>
        {
            Checked(NativeProcess.getrlimit(ResourceFrom(a), out var limits), "- getrlimit");
            return new RArray([Big(limits.Current), Big(limits.Maximum)]);
        });
        DA(p, "setrlimit", 2, 3, (s, b, a) =>
        {
            int resource = ResourceFrom(a[0]);
            Checked(NativeProcess.setrlimit(resource, new() { Current = LimitFrom(a[1]), Maximum = LimitFrom(a[^1]) }), "- setrlimit");
            return Nil;
        });

        DA(p, "kill", 1, -1, (s, b, a) =>
        {
            if (a.Length < 2)
                throw ArgErr(a.Length, "2+");
            int signal = SignalNumber(a[0]);
            foreach (var pid in a[1..].Select(ToInt))
                if (pid != Environment.ProcessId || !Signals.SendToSelf(signal))
                {
                    if (pid == Environment.ProcessId)
                        OuterProcess.SendsToSelf(signal);
                    Kill(signal, pid);
                    Signals.SentToGroup(signal < 0 ? -signal : signal, signal < 0 ? -pid : pid);
                }
            ThreadObj.CheckCurrent();
            return (long)a.Length - 1;
        });
        c.K["WNOHANG"] = 1L;
        c.K["WUNTRACED"] = 2L;
        D0(p, "__times", s =>
        {
            var used = Environment.CpuUsage;
            return new RArray([used.UserTime.TotalSeconds, used.PrivilegedTime.TotalSeconds, 0.0, 0.0]);
        });
        RString own = null;
        D0(p, "argv0", s => own ??= new RString(Backtrace.MainFile ?? "main") { Frozen = true }); // not what $0 was set to
        D1(p, "setproctitle", (s, a) => SetTitle(a));
        D0(p, "warmup", s =>
        {
            GC.Collect();
            return true;
        });
    }

    /// <summary>The error that a signal raises in the main thread if the program has no handler for it.</summary>
    internal static RObject SignalError(int signal) =>
        (RObject)(SignalName(signal) == "INT" ? Send(CObject.K["Interrupt"], "new", V("")) : Send(CObject.K["SignalException"], "new", (long)signal)).O;

    /// <summary>
    /// Lets signals such as SIGINT and SIGTERM raise an error in the main thread, which calls this, so that ensure and at_exit still run.
    /// </summary>
    public static void CatchSignals() => Signals.CatchDefaults();

    /// <summary>Sets HOME on Windows, as CRuby does: many programs look there, also those that this one starts.</summary>
    public static void SetHome()
    {
        if (OperatingSystem.IsWindows() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HOME")))
            Environment.SetEnvironmentVariable("HOME", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).Replace('\\', '/'));
    }

    static void BootSignals()
    {
        var p = Sing(Cl("Signal", null, true));
        D0(p, "list", s =>
        {
            var h = new RHash();
            foreach (var (name, number) in Numbered.Signals)
                h.Set(V(name), (long)number);
            return h;
        });
        D1(p, "signame", (s, a) => SignalName(ToLong(a)) is { } name ? V(name) : Nil);
        DA(p, "trap", 1, 2, (s, b, a) => Signals.Trap(a, b));
        DA(CKernel, "trap", 1, 2, (s, b, a) => Signals.Trap(a, b));
        D1(Sing(CPrimitive), "signal", (s, a) => (long)SignalNumber(a));
    }
}
