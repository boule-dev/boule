using System.Runtime.ExceptionServices;
using static Boule.Runtime.RT;

namespace Boule.Runtime;

/// <summary>Stands in a line for something, until it is woken.</summary>
interface IWaits
{
    void Unpark();

    /// <summary>For ConditionVariable, which ends a sleep.</summary>
    void Wake();

    ThreadObj Thread { get; }

    /// <summary>It never goes on, so it is not to be woken in place of others.</summary>
    bool Gone { get; }

    /// <summary>Who is to be woken next, or null. Those that are gone leave the line. The caller has the lock on it.</summary>
    static IWaits First(List<IWaits> line)
    {
        while (line.Count > 0 && line[0].Gone)
            line.RemoveAt(0);
        return line.Count > 0 ? line[0] : null;
    }
}

/// <summary>A Fiber that has left its thread to others while it stands in line. The scheduler gets it going again.</summary>
/// <param name="blocker">What it waits for: the first argument of the methods block and unblock of the scheduler.</param>
sealed class FiberWaits(Value scheduler, Value blocker, FiberObj fiber) : IWaits
{
    const int Looks = 0,
        Waits = 1, // so unblock has to be called
        Told = 2; // since the last Again
    int state;

    /// <summary>For one that waits all the time, but not with Block.</summary>
    internal bool Sleeps
    {
        init => state = value ? Waits : Looks;
    }

    // Whoever wakes one can hold a lock, and unblock is a method of the program
    [ThreadStatic]
    static List<FiberWaits> woken;

    public void Unpark()
    {
        // A Fiber that does not wait yet sees it in Block. An unblock would end its next wait, for something else, and so would a second one
        if (Interlocked.Exchange(ref state, Told) == Waits)
            (woken ??= []).Add(this);
    }

    /// <summary>Comes before the Fiber looks whether it has to wait.</summary>
    internal void Again() => Volatile.Write(ref state, Looks);

    public void Wake() => Unpark();

    public ThreadObj Thread => fiber.Thread;

    /// <summary>Its thread has ended, or has no scheduler any more.</summary>
    public bool Gone => fiber.Thread.Scheduler.IsNil;

    /// <summary>What unblock gets, if that is not what block got.</summary>
    internal Value? Unblocks { get; init; }

    /// <summary>Tells the schedulers. Has to follow Unpark, once this thread has given back its locks.</summary>
    internal static void Tell()
    {
        if (!Schedulers || woken is not { } all || later)
            return;
        woken = null;
        ExceptionDispatchInfo error = null; // the others have to go on all the same
        foreach (var w in all)
            try
            {
                if (!w.Gone)
                    Send(w.Scheduler, "unblock", w.Unblocks ?? w.Blocker, w.Fiber);
            }
            catch (Exception e)
            {
                error ??= ExceptionDispatchInfo.Capture(e);
            }
        error?.Throw();
    }

    /// <summary>The same in a Fiber, which unblock can suspend.</summary>
    internal static async Task TellAsync()
    {
        if (woken is not { } all)
            return;
        woken = null;
        ExceptionDispatchInfo error = null;
        foreach (var w in all)
            try
            {
                if (!w.Gone)
                    await AskAsync(w.Scheduler, "unblock", w.Unblocks ?? w.Blocker, w.Fiber);
            }
            catch (Exception e)
            {
                error ??= ExceptionDispatchInfo.Capture(e);
            }
        error?.Throw();
    }

    [ThreadStatic]
    static bool later;

    /// <summary>Does something in which Tell does nothing. TellAsync has to follow, also after an error.</summary>
    internal static void Later(Action action)
    {
        bool before = later;
        later = true;
        try
        {
            action();
        }
        finally
        {
            later = before;
        }
    }

    Value Scheduler => scheduler;
    Value Blocker => blocker;
    FiberObj Fiber => fiber;

    /// <summary>Waits, unless Unpark was called since Again.</summary>
    internal async Task Block(Value timeout)
    {
        if (Interlocked.CompareExchange(ref state, Waits, Looks) != Looks)
            return;
        try
        {
            await AskAsync(scheduler, "block", blocker, timeout);
        }
        finally
        {
            Interlocked.CompareExchange(ref state, Looks, Waits);
        }
    }
}

/// <summary>What a Fiber can write to in several steps, between which its scheduler waits.</summary>
interface IWrites
{
    /// <summary>A Fiber has this from the moment when its write has to wait for the scheduler until all of it is written.</summary>
    MutexObj Turns { get; }

    /// <summary>Writes what there is room for. Has to run in an Attempt.</summary>
    int WriteSome(ReadOnlySpan<byte> bytes);

    /// <summary>Ends a write. After an error, what came from the buffer goes back there, before what has come since.</summary>
    void Finish(WouldWait.Rest rest);

    /// <summary>The error for a write that failed.</summary>
    Exception Failed(IOException e);
}

/// <summary>
/// Thrown instead of waiting for a file, if a scheduler can do that. The method that needed the file then waits with the scheduler and runs
/// again, so whatever it has read by then has to go back into the buffer or into Attempt.Partial. A write does not run again: what is left of it
/// goes into Attempt.Unwritten.
/// </summary>
sealed class WouldWait(int events) : Exception
{
    internal int Events => events;

    /// <summary>The time limit, or null for that of the IO.</summary>
    internal Value? Limit { get; init; }

    /// <summary>How much the method wants to read, if the scheduler does that itself.</summary>
    internal int Room { get; init; }

    /// <summary>Whether the end of the time is an error. Otherwise the method returns nil.</summary>
    internal bool Raises { get; init; } = true;

    /// <summary>What a method that runs now does instead of waiting. Null if it waits.</summary>
    [ThreadStatic]
    static Attempt current;

    /// <param name="file">The file of the method, the only one that it may read from without waiting.</param>
    /// <param name="reads">Whether the scheduler reads itself.</param>
    /// <param name="writes">Whether it writes itself.</param>
    internal sealed class Attempt(IoFile file, bool reads = false, bool writes = false)
    {
        internal IoFile File => file;
        internal bool Reads => reads;
        internal bool Writes => writes;

        /// <summary>What the scheduler has read, once: nothing means the end.</summary>
        internal byte[] Given;
        internal Exception Failure;
        bool ended;

        internal int Read(Span<byte> to)
        {
            if (Failure is { } e)
            {
                Failure = null;
                throw e;
            }
            if (ended)
                return 0;
            if (Given is not { } bytes)
                throw new WouldWait(IoWait.Readable) { Room = Math.Min(to.Length, 1 << 20) };
            ended = bytes.Length == 0; // a method that asks again would never see the end otherwise, as it starts anew after each wait
            int n = Math.Min(to.Length, bytes.Length);
            bytes.AsSpan(0, n).CopyTo(to);
            Given = n < bytes.Length ? bytes[n..] : null;
            return n;
        }

        /// <summary>Whether it runs again after a wait.</summary>
        internal bool Again;

        /// <summary>For a method that keeps what it has done: the next step asks the scheduler for the end of the file again.</summary>
        internal void TookStep() => ended = false;

        /// <summary>For a method that takes several steps: what it has done before it had to wait.</summary>
        internal object Kept;

        /// <summary>What a method that wants many bytes has read so far.</summary>
        internal Read Partial;

        internal readonly List<Rest> Unwritten = [];

        /// <summary>Whether something else has to be written there before.</summary>
        internal bool GoesLast(IWrites file, MutexObj turns) =>
            RestOf(file) != null || turns is { Owned: false } others && (others.Locked || others.Awaited);

        internal Rest RestOf(IWrites file) => Unwritten.Find(x => x.File == file);

        /// <summary>Leaves bytes for later. The caller has the lock on writing.</summary>
        internal void Leave(IWrites file, ReadOnlySpan<byte> bytes, bool buffered)
        {
            if (RestOf(file) is not { } rest)
            {
                Unwritten.Add(rest = new(file) { HasTurn = file.Turns.TryLock() });
                // Already here, so that nobody writes what comes into the buffer from now on before this
                if (!rest.HasTurn)
                    file.Turns.StandInLine(rest.Place = new(RT.SchedulerNow, file.Turns, rest.Fiber));
                (file as StandardStream)?.Await(rest);
            }
            rest.Add(bytes.ToArray(), buffered);
        }
    }

    internal sealed class Read
    {
        internal byte[] Bytes;
        internal int Length;
    }

    /// <summary>What a method has left to write to a file.</summary>
    internal sealed class Rest(IWrites file)
    {
        readonly Queue<(byte[] Bytes, bool Buffered)> parts = [];
        int done; // of the first part

        internal IWrites File => file;

        internal FiberObj Fiber { get; } = FiberObj.Now;

        /// <summary>Whether io_write has the bytes, so that nobody else knows how many are left.</summary>
        internal volatile bool GivenAway;

        /// <summary>Whether this Fiber has file.Turns.</summary>
        internal bool HasTurn;

        /// <summary>Where it waits for that.</summary>
        internal FiberWaits Place;

        internal void Add(byte[] bytes, bool buffered)
        {
            if (bytes.Length > 0)
                parts.Enqueue((bytes, buffered));
        }

        /// <summary>Null if there is nothing left.</summary>
        internal byte[] Bytes => parts.TryPeek(out var first) ? first.Bytes : null;

        /// <summary>Where the rest of Bytes starts.</summary>
        internal int Start => done;

        internal void Skip(int count)
        {
            if (Bytes == null)
                return; // a StandardStream has written it meanwhile
            if ((done += count) < parts.Peek().Bytes.Length)
                return;
            parts.Dequeue();
            done = 0;
        }

        /// <summary>What goes back into the buffer after an error. The rest of a write without the buffer is lost, as in CRuby.</summary>
        internal byte[] TakeBuffered()
        {
            var all = parts.SelectMany((x, i) => x.Buffered ? x.Bytes.Skip(i == 0 ? done : 0) : []).ToArray();
            parts.Clear();
            return all;
        }
    }

    internal static Attempt Current => current;

    /// <summary>Runs a method. Not null if it has to wait.</summary>
    internal static WouldWait Run(Attempt attempt, Func<Value> run, out Value result)
    {
        var before = current;
        current = attempt;
        try
        {
            result = run();
            return null;
        }
        catch (WouldWait wait)
        {
            result = RT.Nil;
            attempt.Again = true;
            return wait;
        }
        finally
        {
            current = before;
        }
    }
}

public static partial class RT
{
    /// <summary>Whether there has ever been a scheduler.</summary>
    internal static volatile bool Schedulers;

    /// <summary>The scheduler, if what runs here is to call it instead of waiting. Otherwise nil.</summary>
    internal static Value SchedulerNow => Schedulers && CurFiber is { Blocking: false } f ? f.Thread.Scheduler : Nil;

    internal static async Task<Value> AskAsync(Value scheduler, string method, params Value[] a) =>
        await Resolve(scheduler, method, true, false).ACallN(scheduler, null, a);

    static void CheckScheduler(Value scheduler)
    {
        foreach (var name in new[] { "block", "unblock", "kernel_sleep", "io_wait" })
            if (!Responds(scheduler, name))
                throw Err(CArgumentError, "Scheduler must implement #" + name);
        if (!Responds(scheduler, "fiber_interrupt"))
            Warn("Scheduler should implement #fiber_interrupt");
    }

    /// <summary>Ends the scheduler of this thread, which runs what is left of its Fibers.</summary>
    internal static void CloseScheduler()
    {
        var me = ThreadObj.Current;
        if (me.Scheduler is not { IsNil: false } scheduler)
            return;
        try
        {
            foreach (var name in new[] { "scheduler_close", "close" })
                if (Responds(scheduler, name))
                {
                    Send(scheduler, name);
                    break;
                }
        }
        finally
        {
            me.Scheduler = Nil;
        }
    }

    static void BootSchedulers(RClass own)
    {
        D1(own, "set_scheduler", (s, a) =>
        {
            if (!a.IsNil)
                CheckScheduler(a);
            CloseScheduler();
            if (!a.IsNil)
            {
                PrepareForSchedulers();
                FiberStack.Wanted = true;
            }
            return ThreadObj.Current.Scheduler = a;
        });
        D0(own, "scheduler", s => ThreadObj.Current.Scheduler);
        D0(own, "current_scheduler", s => SchedulerNow);
        Def(own, "schedule", new FiberSchedule());
    }

    [BuiltinFrame("Fiber.schedule")]
    sealed class FiberSchedule : MN
    {
        static Value Scheduler() =>
            ThreadObj.Current.Scheduler is { IsNil: false } scheduler ? scheduler : throw Err(CRuntimeError, "No scheduler is available!");

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a) =>
            Scheduler() is var to ? Resolve(to, "fiber", true, false).CallN(to, b, a) : Nil;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
            Scheduler() is var to ? await Resolve(to, "fiber", true, false).ACallN(to, b, a) : Nil;
    }

    /// <summary>Gives a method another version for Fibers that a scheduler runs.</summary>
    public static void Scheduled(RClass c, string name, Func<Value, Value, Value[], Task<Value>> run)
    {
        var method = OwnMethod(c, name);
        var usual = method.Waiting;
        method.Waiting = async (s, b, a) =>
            SchedulerNow is { IsNil: false } scheduler ? await RunScheduled(method, () => run(scheduler, s, a))
            : usual != null ? await Begun(usual(s, b, a))
            : method.CallN(s, b, a);
    }

    /// <summary>Backtraces show this as the method.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static async Task<Value> RunScheduled(Code method, Func<Task<Value>> run)
    {
        var fiber = FiberObj.Now;
        var outer = fiber.Scheduled;
        fiber.Scheduled = new(method, outer);
        try
        {
            return await run();
        }
        finally
        {
            fiber.Scheduled = outer;
        }
    }

    /// <summary>The same for one that does not wait, but wakes others.</summary>
    public static void ScheduledToWake(RClass c, string name)
    {
        var method = OwnMethod(c, name);
        Scheduled(c, name, async (scheduler, s, a) =>
        {
            Value result = Nil;
            try
            {
                FiberWaits.Later(() => result = method.CallN(s, null, a));
            }
            finally
            {
                await FiberWaits.TellAsync();
            }
            return result;
        });
    }

    static void PrepareForSchedulers()
    {
        PrepareForFibers();
        lock (defining)
            if (!Schedulers)
            {
                DefineForSchedulers();
                Schedulers = true;
            }
    }

    static void DefineForSchedulers()
    {
        Scheduled(CKernel, "sleep", async (scheduler, s, a) =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            await AskAsync(scheduler, "kernel_sleep", a);
            return (long)Math.Round(clock.Elapsed.TotalSeconds);
        });

        Scheduled(CMutex, "lock", async (scheduler, s, a) =>
        {
            CheckCount(a, 0, 0);
            await ((MutexObj)s.O).LockAsync(scheduler);
            return s;
        });
        Scheduled(CMutex, "sleep", async (scheduler, s, a) =>
        {
            CheckCount(a, 0, 1);
            var limit = a.Length > 0 ? a[0] : Nil;
            if (!limit.IsNil)
                Interval(limit);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var mutex = (MutexObj)s.O;
            FiberWaits.Later(mutex.Unlock);
            await FiberWaits.TellAsync();
            try
            {
                await AskAsync(scheduler, "kernel_sleep", limit);
            }
            finally
            {
                await mutex.LockAsync(scheduler);
            }
            ThreadObj.Current.Check(true);
            return (long)Math.Round(clock.Elapsed.TotalSeconds);
        });
        Scheduled((RClass)CThread.K["ConditionVariable"].O, "wait", async (scheduler, s, a) =>
        {
            CheckCount(a, 1, 2);
            return await ((ConditionVariableObj)s.O).WaitAsync(scheduler, a[0], a.Length > 1 ? a[1] : Nil);
        });
        var queue = (RClass)CThread.K["Queue"].O;
        foreach (
            var (c, names) in new (RClass, string[])[]
            {
                (CMutex, ["unlock"]),
                ((RClass)CThread.K["ConditionVariable"].O, ["signal", "broadcast"]),
                (queue, ["push", "enq", "<<", "close", "clear"]),
                ((RClass)CThread.K["SizedQueue"].O, ["max=", "close", "clear"]),
            }
        )
            foreach (var name in names)
                ScheduledToWake(c, name);
        Scheduled(CThread, "join", async (scheduler, s, a) =>
        {
            CheckCount(a, 0, 1);
            var limit = a.Length > 0 ? a[0] : Nil;
            return await Th(s).JoinAsync(scheduler, limit) ? s : Nil;
        });
        Scheduled(CThread, "value", async (scheduler, s, a) =>
        {
            CheckCount(a, 0, 0);
            await Th(s).JoinAsync(scheduler, Nil);
            return Th(s).Value;
        });
        ScheduleProcesses();
        ScheduleFiles();
    }

    // ---- processes

    /// <summary>Like WaitFor, but the scheduler waits. Null if there is nothing yet.</summary>
    static async Task<StatusObj> WaitForAsync(Value scheduler, int pid, int flags)
    {
        if ((flags & NoHang) == 0 && Responds(scheduler, "process_wait"))
        {
            var result = await AskAsync(scheduler, "process_wait", (long)pid, (long)flags);
            return result.O as StatusObj ?? (result.IsNil ? null : throw NoConversion(result, "Process::Status"));
        }
        var (found, status, error) = WaitFor(pid, flags);
        return found == 0 ? null : new(found, status) { Error = error };
    }

    /// <summary>Like Wait.</summary>
    static async Task<int> WaitAsync(Value scheduler, params Value[] a)
    {
        var (pid, flags) = WhatToWaitFor(a);
        var status = await WaitForAsync(scheduler, pid, flags);
        if (status is { Pid: < 0 })
            throw SystemError(status.Error, "");
        lastStatus = status;
        return status?.Pid ?? 0;
    }

    static void ScheduleProcesses()
    {
        var process = Sing((RClass)CObject.K["Process"].O);
        foreach (var name in new[] { "wait", "waitpid" })
            Scheduled(process, name, async (scheduler, s, a) => await WaitAsync(scheduler, a) is not 0 and var pid ? (long)pid : Nil);
        foreach (var name in new[] { "wait2", "waitpid2" })
            Scheduled(process, name, async (scheduler, s, a) =>
                await WaitAsync(scheduler, a) is not 0 and var pid ? new RArray([(long)pid, lastStatus]) : Nil);
        Scheduled(process, "waitall", async (scheduler, s, a) =>
        {
            CheckCount(a, 0, 0);
            var all = new RArray();
            lastStatus = null;
            while (true)
            {
                var status = await WaitForAsync(scheduler, -1, 0);
                if (status is null or { Pid: < 0 })
                    return status is null or { Error: NoChild } ? all : throw SystemError(status.Error, "");
                lastStatus = status;
                all.Push(new RArray([(long)status.Pid, status]));
            }
        });
        Scheduled(Sing(CStatus), "wait", async (scheduler, s, a) =>
        {
            CheckCount(a, 0, 2);
            var status = await WaitForAsync(scheduler, a.Length > 0 ? ToInt(a[0]) : -1, a.Length > 1 ? ToInt(a[1]) : 0);
            return status != null ? status : Nil;
        });
        foreach (var c in new[] { CKernel, Sing(CKernel) })
        {
            Scheduled(c, "system", async (scheduler, s, a) =>
            {
                using var launch = StartToWait(a, out int pid);
                if (pid < 0)
                    return Nil;
                await WaitAsync(scheduler, (long)pid);
                return HowItEnded(launch);
            });
            Scheduled(c, "`", async (scheduler, s, a) =>
            {
                CheckCount(a, 1, 1);
                lastStatus = null;
                using var launch = Launch.Of([ToStr(a[0])], true);
                var file = StartWithPipes(launch, OpenMode.Of(null, Nil));
                try
                {
                    var io = new IoObj(CIO, file);
                    var text = await WithFile(scheduler, io, () => ReadIo(file, Nil, null));
                    await CloseIoAsync(scheduler, io, file);
                    return text;
                }
                catch
                {
                    Abandon(file);
                    throw;
                }
            });
        }
    }

    static async Task CloseIoAsync(Value scheduler, Value io, IoFile file)
    {
        try
        {
            if (file.Writes)
                await WithFile(scheduler, io, () =>
                {
                    file.FlushOutput();
                    return Nil;
                });
        }
        finally
        {
            try
            {
                // as in CRuby, the descriptor stays open until nobody waits for it any more
                file.Leaving = true;
                var waiting = WaitingFor(file);
                foreach (var wait in waiting)
                    await AskAsync(wait.Scheduler, "fiber_interrupt", wait.Fiber, IoFile.ClosedElsewhere().Exc);
                foreach (var wait in waiting)
                    await wait.Over.WaitAsync(scheduler, io, ThreadObj.Never);
                file.Close();
            }
            finally
            {
                if (file.TakeChild() is not 0 and var process)
                {
                    lastStatus = null;
                    if (await WaitForAsync(scheduler, process, 0) is { Pid: > 0 } ended)
                        lastStatus = ended;
                    GC.KeepAlive(file); // as in CloseIo
                }
            }
        }
    }

    // ---- files

    /// <summary>A Fiber that waits for a file, for IO#close.</summary>
    /// <param name="Over">When it does not any more.</param>
    sealed record WaitForFile(IoFile File, Value Scheduler, FiberObj Fiber, OneTime Over);

    static readonly List<WaitForFile> waitingForFiles = []; // lock it

    static WaitForFile[] WaitingFor(IoFile file)
    {
        if (!Schedulers)
            return [];
        lock (waitingForFiles)
        {
            waitingForFiles.RemoveAll(x => x.Fiber.Thread.Scheduler.IsNil); // the thread has ended: they never go on
            return [.. waitingForFiles.Where(x => x.File == file && Responds(x.Scheduler, "fiber_interrupt")).Reverse()]; // as CRuby
        }
    }

    /// <summary>Tells the Fibers that wait for a file that it is closed now.</summary>
    internal static void InterruptFibers(IoFile file)
    {
        foreach (var wait in WaitingFor(file))
            Send(wait.Scheduler, "fiber_interrupt", wait.Fiber, IoFile.ClosedElsewhere().Exc);
    }

    static Task<Value> WaitFor(Value scheduler, Value io, int events, Value limit) =>
        WhileUsing(scheduler, io, () => AskAsync(scheduler, "io_wait", io, (long)events, limit));

    /// <summary>While this Fiber waits, IO#close can end that.</summary>
    static async Task<Value> WhileUsing(Value scheduler, Value io, Func<Task<Value>> wait)
    {
        var entry = new WaitForFile((io.O as IoObj)?.Stream as IoFile, scheduler, FiberObj.Now, new());
        lock (waitingForFiles)
            waitingForFiles.Add(entry);
        try
        {
            var result = await wait();
            return entry.File is { Leaving: true } ? throw IoFile.ClosedElsewhere() : result;
        }
        finally
        {
            lock (waitingForFiles)
                waitingForFiles.Remove(entry);
            entry.Over.Set();
            await FiberWaits.TellAsync();
        }
    }

    /// <summary>For C, the beginning of what WhileUsing does.</summary>
    internal static void BeginUse(Value scheduler, Value io)
    {
        lock (waitingForFiles)
            waitingForFiles.Add(new((io.O as IoObj)?.Stream as IoFile, scheduler, FiberObj.Now, new()));
    }

    /// <summary>The end of it.</summary>
    /// <returns>Whether the file was closed meanwhile.</returns>
    internal static bool EndUse()
    {
        WaitForFile entry;
        var fiber = FiberObj.Now;
        lock (waitingForFiles)
        {
            int i = waitingForFiles.FindLastIndex(x => x.Fiber == fiber);
            if (i < 0)
                return false;
            entry = waitingForFiles[i];
            waitingForFiles.RemoveAt(i);
        }
        entry.Over.Set();
        FiberWaits.Tell();
        return entry.File is { Leaving: true };
    }

    /// <summary>What SchedulerNow is in another thread.</summary>
    internal static Value SchedulerOf(ThreadObj thread) => Schedulers && thread.Fiber is { Blocking: false } ? thread.Scheduler : Nil;

    /// <summary>Runs a method of an IO, but lets the scheduler wait for the file, or read and write, if it can do that.</summary>
    /// <param name="given">What the method returns if the scheduler gives up, with nil from io_wait. Without it that is an error.</param>
    static async Task<Value> WithFile(Value scheduler, Value io, Func<Value> run, Value? given = null)
    {
        var attempt = new WouldWait.Attempt((io.O as IoObj)?.Stream as IoFile, Responds(scheduler, "io_read"), Responds(scheduler, "io_write"));
        while (true)
        {
            WouldWait wait = null;
            Value result = Nil;
            ExceptionDispatchInfo error = null;
            try
            {
                wait = WouldWait.Run(attempt, run, out result);
            }
            catch (Exception e) when (attempt.Unwritten.Count > 0)
            {
                error = ExceptionDispatchInfo.Capture(e);
            }
            finally
            {
                if (wait == null && attempt.Given is { Length: > 0 } rest)
                    attempt.File.Keep(rest);
            }
            foreach (var left in attempt.Unwritten)
                try
                {
                    await WriteRest(scheduler, io, left);
                }
                catch (Exception e)
                {
                    error ??= ExceptionDispatchInfo.Capture(e);
                }
            attempt.Unwritten.Clear();
            error?.Throw();
            if (wait == null)
                return result;
            bool goesOn = false;
            try
            {
                if (wait.Room > 0)
                    await ReadWith(scheduler, io, attempt, wait.Room);
                else
                {
                    var seen = await WaitFor(scheduler, io, wait.Events, wait.Limit ?? OpenFileOf(io).Timeout);
                    if (!Truthy(seen))
                        return !wait.Raises ? Nil
                            : seen.IsNil && given is { } instead ? instead
                            : throw GivesUp(seen, wait.Events);
                }
                goesOn = true;
            }
            finally
            {
                if (!goesOn && attempt.Partial is { } partial)
                    attempt.File.PutBack(partial);
            }
        }
    }

    /// <summary>The error for what io_wait returned: false if the time is over.</summary>
    static RubyError GivesUp(Value seen, int events) =>
        seen.IsNil ? SystemError(SystemCalls.Again, "")
        : Err((RClass)CIO.K["TimeoutError"].O, $"Timed out waiting for IO to become {(events == IoWait.Writable ? "writable" : "readable")}!");

    static async Task ReadWith(Value scheduler, Value io, WouldWait.Attempt attempt, int room)
    {
        var bytes = new byte[room];
        long n = await Transfer(scheduler, "io_read", io, bytes, 0);
        if (n >= 0)
            attempt.Given = bytes[..(int)Math.Min(n, room)];
        else
            attempt.Failure = new IOException(SystemCalls.Message((int)-n), (int)-n);
    }

    /// <summary>Calls io_read or io_write of the scheduler with a buffer that is only valid until then.</summary>
    /// <returns>The number of bytes, or that of an error, which is negative.</returns>
    /// <param name="from">The bytes before that are not part of the buffer.</param>
    static async Task<long> Transfer(Value scheduler, string method, Value io, byte[] bytes, int from)
    {
        int flags = BufferObj.External | BufferObj.Locked | (method == "io_write" ? BufferObj.ReadOnly : 0);
        var buffer = NewBuffer((RClass)CIO.K["Buffer"].O);
        (buffer.Part, buffer.Flags) = (new(bytes, (nuint)from, (nuint)(bytes.Length - from), method == "io_write"), flags);
        try
        {
            while (true)
            {
                long n = ToLong(await WhileUsing(scheduler, io, () => AskAsync(scheduler, method, io, buffer, 0L, 0L)));
                if (n != -SystemCalls.Again)
                    return n;
                int events = method == "io_write" ? IoWait.Writable : IoWait.Readable;
                var seen = await WaitFor(scheduler, io, events, OpenFileOf(io).Timeout);
                if (!Truthy(seen))
                    throw GivesUp(seen, events);
            }
        }
        finally
        {
            buffer.Free();
        }
    }

    static async Task WriteRest(Value scheduler, Value io, WouldWait.Rest rest)
    {
        var file = rest.File;
        try
        {
            if (!WritesTo(io))
                io = Array.Find([stdout.Object, stderr], WritesTo) is { O: not null } known ? known : new IoObj(CIO, (Stream)file);
            if (!rest.HasTurn)
                await file.Turns.LockAsync(scheduler, place: rest.Place);
            rest.HasTurn = true;
            bool writes = Responds(scheduler, "io_write");
            var attempt = new WouldWait.Attempt(file as IoFile);
            while (rest.Bytes is { } bytes)
            {
                long n;
                if (writes)
                {
                    rest.GivenAway = true;
                    try
                    {
                        n = await Transfer(scheduler, "io_write", io, bytes, rest.Start);
                    }
                    finally
                    {
                        rest.GivenAway = false;
                    }
                    if (n < 0)
                        throw file.Failed(new IOException(SystemCalls.Message((int)-n), (int)-n));
                }
                else
                {
                    WouldWait.Run(attempt, () => (long)file.WriteSome(bytes.AsSpan(rest.Start)), out var written);
                    n = ToLong(written);
                    if (n == 0 && await WaitFor(scheduler, io, IoWait.Writable, OpenFileOf(io).Timeout) is var seen && !Truthy(seen))
                        throw GivesUp(seen, IoWait.Writable);
                }
                rest.Skip((int)Math.Min(n, bytes.Length - rest.Start));
            }
        }
        finally
        {
            file.Finish(rest);
            if (rest.HasTurn)
            {
                FiberWaits.Later(file.Turns.Unlock);
                await FiberWaits.TellAsync();
            }
        }

        bool WritesTo(Value io) => io.O is IoObj { Stream: var stream } && (stream == file || stream is IoFile { Inner: StandardStream inner } && inner == file);
    }

    /// <summary>Lets a scheduler wait for the file that a method of an IO needs.</summary>
    static void ScheduleFile(RClass c, string name)
    {
        var method = OwnMethod(c, name);
        method.UsesFile = true;
        if (method.Waiting == null) // or that looks at UsesFile
            Scheduled(c, name, (scheduler, s, a) => WithFile(scheduler, s, () => method.CallN(s, null, a)));
    }

    /// <summary>The same for a function whose first argument is the IO.</summary>
    /// <param name="given">See WithFile.</param>
    public static void ScheduleFunction(RClass c, string name, Value given)
    {
        var method = c.M[name];
        Scheduled(c, name, (scheduler, s, a) => WithFile(scheduler, a[0], () => method.CallN(s, null, a), given));
    }

    static void ScheduleFiles()
    {
        foreach (
            var name in new[]
            {
                "read", "readpartial", "sysread", "gets", "readline", "readlines", "__next_line", "getc", "readchar", "getbyte", "readbyte", "eof?",
                "eof", "__read_bytes", "write", "syswrite", "<<", "puts", "print", "printf", "putc", "flush", "__write_bytes",
            }
        )
            ScheduleFile(CIO, name);
        foreach (var c in new[] { CKernel, Sing(CKernel) })
            foreach (var name in new[] { "puts", "print", "p", "printf", "putc" })
                if (c.M.ContainsKey(name))
                    ScheduleFile(c, name);
        foreach (var name in new[] { "wait", "wait_readable", "wait_writable", "wait_priority" })
        {
            var method = OwnMethod(CIO, name);
            int events = name switch { "wait_readable" => IoWait.Readable, "wait_writable" => IoWait.Writable, _ => 0 };
            Scheduled(CIO, name, async (scheduler, s, a) =>
            {
                if (events != 0 && a.Length <= 1)
                {
                    // asks the scheduler at once, since a server waits for each request and the throw of a WouldWait takes longer than the rest
                    var file = FileOf(s);
                    if (events == IoWait.Writable)
                        file.CheckWritable();
                    else if (Truthy(await WithFile(scheduler, s, () =>
                    {
                        file.CheckReadable(); // writes what is in the buffer
                        return file.HasUnread;
                    })))
                        return true;
                    return Truthy(await WaitFor(scheduler, s, events, a.Length > 0 ? a[0] : Nil)) ? s : Nil;
                }
                var wait = WouldWait.Run(new(OpenFileOf(s)), () => method.CallN(s, null, a), out var result);
                if (wait == null)
                    return result;
                var seen = await WaitFor(scheduler, s, wait.Events, wait.Limit ?? Nil);
                return !Truthy(seen) ? Nil
                    : name == "wait" && a.Length == 2 && a[0].O is not RSymbol && a[1].O is not RSymbol ? seen
                    : s;
            });
        }
        void OpensFile(string name, Func<Value[], FileJob> open) =>
            Scheduled(Sing(CIO), name, async (scheduler, s, a) =>
            {
                var job = open(a);
                using var file = job.File;
                var io = new IoObj(CIO, file);
                var result = await WithFile(scheduler, io, job.Run);
                await CloseIoAsync(scheduler, io, file);
                return result;
            });
        OpensFile("read", a => ReadByName(a, false));
        OpensFile("binread", a => ReadByName(a, true));
        OpensFile("write", a => WriteByName(a, false));
        OpensFile("binwrite", a => WriteByName(a, true));
        OpensFile("readlines", LinesByName);
        var close = OwnMethod(CIO, "close");
        foreach (var name in new[] { "read", "write", "pread", "pwrite" })
        {
            var usual = OwnMethod(CBuffer, name);
            bool positioned = name[0] == 'p';
            Scheduled(CBuffer, name, async (scheduler, s, a) =>
            {
                int first = positioned ? 2 : 1;
                if (a.Length < first || !Responds(scheduler, "io_" + name))
                    return usual.CallN(s, null, a);
                var (offset, length) = PartFrom((BufferObj)s.O, At(a, first + 1), At(a, first));
                Value io = IoFrom(a[0]);
                Value[] all = positioned ? [io, s, ToLong(a[1]), Big(length), Big(offset)] : [io, s, Big(length), Big(offset)];
                return await WhileUsing(scheduler, io, () => AskAsync(scheduler, "io_" + name, all));
            });
        }
        Scheduled(CIO, "close", async (scheduler, s, a) =>
        {
            if (a.Length > 0 || IoOf(s).Stream is not IoFile file)
                return close.CallN(s, null, a);
            if (file is { IsClosed: false, Leaving: false })
                await CloseIoAsync(scheduler, s, file);
            return Nil;
        });
        foreach (var c in new[] { Sing(CIO), CKernel, Sing(CKernel) })
        {
            var method = OwnMethod(c, "select");
            Scheduled(c, "select", async (scheduler, s, a) =>
            {
                CheckCount(a, 1, 4);
                return Responds(scheduler, "io_select")
                    ? await AskAsync(scheduler, "io_select", [.. a, .. Enumerable.Repeat(Nil, 4 - a.Length)])
                    : method.CallN(s, null, a);
            });
        }
    }
}
