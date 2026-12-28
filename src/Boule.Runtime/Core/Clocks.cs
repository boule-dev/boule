using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>Process.clock_gettime, and the time of day.</summary>
public static partial class RT
{
    [StructLayout(LayoutKind.Sequential)]
    struct TimeSpec
    {
        public nint Seconds,
            Nanoseconds;
    }

    [DllImport("libc", EntryPoint = "clock_gettime", SetLastError = true)]
    static extern int UnixClockGetTime(int clock, out TimeSpec time);

    [DllImport("libc", EntryPoint = "clock_getres", SetLastError = true)]
    static extern int UnixClockGetRes(int clock, out TimeSpec resolution);

    const int RealTime = 0;
    static readonly int Monotonic = OperatingSystem.IsMacOS() ? 6 : 1;

    /// <summary>What the system calls clocks, in its own numbers.</summary>
    static readonly (string Name, int Id)[] clocks = OperatingSystem.IsMacOS()
        ?
        [
            ("REALTIME", RealTime),
            ("MONOTONIC", Monotonic),
            ("PROCESS_CPUTIME_ID", 12),
            ("THREAD_CPUTIME_ID", 16),
            ("MONOTONIC_RAW", 4),
            ("MONOTONIC_RAW_APPROX", 5),
            ("UPTIME_RAW", 8),
            ("UPTIME_RAW_APPROX", 9),
        ]
        : OperatingSystem.IsLinux()
        ?
        [
            ("REALTIME", RealTime),
            ("MONOTONIC", Monotonic),
            ("PROCESS_CPUTIME_ID", 2),
            ("THREAD_CPUTIME_ID", 3),
            ("MONOTONIC_RAW", 4),
            ("REALTIME_COARSE", 5),
            ("MONOTONIC_COARSE", 6),
            ("BOOTTIME", 7),
            ("REALTIME_ALARM", 8),
            ("BOOTTIME_ALARM", 9),
            ("TAI", 11),
        ]
        : [("REALTIME", RealTime), ("MONOTONIC", Monotonic), ("PROCESS_CPUTIME_ID", WindowsProcess), ("THREAD_CPUTIME_ID", WindowsThread)];

    static readonly int ClockOfProcess = Array.Find(clocks, c => c.Name == "PROCESS_CPUTIME_ID").Id;

    /// <summary>The time of day, to the nanosecond where the system can. .NET's own answer counts in steps of 100.</summary>
    static Instant Now => ReadClock(RealTime);

    static Instant ReadClock(int clock)
    {
        if (!OperatingSystem.IsWindows())
            return UnixClockGetTime(clock, out var t) == 0 ? new(t.Seconds, (int)t.Nanoseconds)
                : throw SystemError(Marshal.GetLastPInvokeError(), $"- clock_gettime({clock})");
        var ticks = clock switch
        {
            RealTime => (DateTime.UtcNow - DateTime.UnixEpoch).Ticks,
            1 => Stopwatch.GetElapsedTime(0).Ticks,
            WindowsProcess => Environment.CpuUsage.TotalTime.Ticks,
            WindowsThread => GetThreadTimes(GetCurrentThread(), out _, out _, out long system, out long user) ? system + user : 0,
            _ => throw SystemError(22, $"- clock_gettime({clock})"), // EINVAL
        };
        return new(ticks / TimeSpan.TicksPerSecond, (int)(ticks % TimeSpan.TicksPerSecond) * 100);
    }

    const int WindowsProcess = 2, // the numbers that CRuby gives them there
        WindowsThread = 3;

    [DllImport("kernel32")]
    static extern nint GetCurrentThread();

    [DllImport("kernel32")]
    static extern bool GetThreadTimes(nint thread, out long start, out long end, out long system, out long user);

    static Instant ClockResolution(int clock)
    {
        if (OperatingSystem.IsWindows())
            return new(0, 100);
        return UnixClockGetRes(clock, out var t) == 0 ? new(t.Seconds, (int)t.Nanoseconds)
            : throw SystemError(Marshal.GetLastPInvokeError(), $"- clock_getres({clock})");
    }

    static Value InUnit(Instant t, Value unit)
    {
        var name = unit.IsNil ? "float_second" : (unit.O as RSymbol)?.Name;
        long factor = name?.Replace("float_", "") switch
        {
            "second" => 1,
            "millisecond" => 1000,
            "microsecond" => 1_000_000,
            "nanosecond" => 1_000_000_000,
            _ => throw Err(CArgumentError, $"unexpected unit: {ToS(unit)}"),
        };
        if (name.StartsWith("float_"))
            return factor == 1_000_000_000 ? throw Err(CArgumentError, $"unexpected unit: {name}")
                : (double)t.Seconds * factor + t.Nanoseconds / (1e9 / factor);
        return Big((System.Numerics.BigInteger)t.Seconds * factor + t.Nanoseconds / (1_000_000_000 / factor));
    }

    static void BootClocks()
    {
        var process = (RClass)CObject.K["Process"].O;
        foreach (var (name, id) in clocks)
            process.K["CLOCK_" + name] = (long)id;
        // clocks that CRuby offers under a name of its own: how they are read, and their steps in nanoseconds
        (int Clock, int Step) Named(Value v, string by) =>
            (v.O as RSymbol)?.Name switch
            {
                "CLOCK_REALTIME" => (RealTime, 1),
                "CLOCK_MONOTONIC" => (Monotonic, 1),
                "CLOCK_PROCESS_CPUTIME_ID" => (ClockOfProcess, 1),
                "CLOCK_THREAD_CPUTIME_ID" => (Array.Find(clocks, c => c.Name == "THREAD_CPUTIME_ID").Id, 1),
                "GETTIMEOFDAY_BASED_CLOCK_REALTIME" => (RealTime, 1000),
                "TIME_BASED_CLOCK_REALTIME" => (RealTime, 1_000_000_000),
                "GETRUSAGE_BASED_CLOCK_PROCESS_CPUTIME_ID" or "CLOCK_BASED_CLOCK_PROCESS_CPUTIME_ID" => (ClockOfProcess, 1000),
                "TIMES_BASED_CLOCK_MONOTONIC" => (Monotonic, 10_000_000),
                "TIMES_BASED_CLOCK_PROCESS_CPUTIME_ID" => (ClockOfProcess, 10_000_000),
                null => ((int)ToLong(v), 1),
                _ => throw SystemError(22, $"- {by}({Inspect(v)})"), // EINVAL
            };
        DA(Sing(process), "clock_gettime", 1, 2, (s, b, a) =>
        {
            var (clock, step) = Named(a[0], "clock_gettime");
            var t = ReadClock(clock);
            return InUnit(new(t.Seconds, t.Nanoseconds / step * step), a.Length > 1 ? a[1] : Nil);
        });
        DA(Sing(process), "clock_getres", 1, 2, (s, b, a) =>
        {
            var (clock, step) = Named(a[0], "clock_getres");
            var t = step == 1 ? ClockResolution(clock) : new(step / 1_000_000_000, step % 1_000_000_000);
            return InUnit(t, a.Length > 1 ? a[1] : Nil);
        });
    }
}
