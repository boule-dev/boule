using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using static Boule.Runtime.RT;

namespace Boule.Runtime;

/// <summary>Something that threads wait for and that happens once.</summary>
sealed class OneTime
{
    volatile bool over;
    readonly List<IWaits> line = []; // lock it

    public bool Over => over;

    public void Set()
    {
        lock (line)
        {
            over = true;
            foreach (var t in line)
                t.Unpark();
        }
    }

    /// <summary>False if the time is over before. What other threads want of this one comes first.</summary>
    public bool Wait(long until)
    {
        var me = ThreadObj.Current;
        lock (line)
            line.Add(me);
        try
        {
            while (true)
            {
                me.Check(true);
                if (over)
                    return true;
                if (ThreadObj.Over(until))
                    return false;
                me.Park(until, until == ThreadObj.Never);
            }
        }
        finally
        {
            lock (line)
                line.Remove(me);
        }
    }

    /// <summary>The same for a Fiber with a scheduler. For unblock CRuby has another object than for block: the thread that waits.</summary>
    /// <param name="blocker">What the scheduler is told that the Fiber waits for.</param>
    public async Task<bool> WaitAsync(Value scheduler, Value blocker, long until)
    {
        var waits = new FiberWaits(scheduler, blocker, ThreadObj.Current.Fiber) { Unblocks = ThreadObj.Current };
        lock (line)
            line.Add(waits);
        try
        {
            while (true)
            {
                waits.Again();
                if (over)
                    return true;
                if (ThreadObj.Over(until))
                    return false;
                await waits.Block(until == ThreadObj.Never ? RT.Nil : ThreadObj.SecondsTo(until));
            }
        }
        finally
        {
            lock (line)
                line.Remove(waits);
        }
    }
}

/// <summary>
/// A Ruby Thread, which is a thread of .NET. Whatever makes one wait does so with Park, in a loop that looks again at what it
/// waits for, so that Thread#raise, kill and wakeup can reach it.
/// </summary>
public sealed class ThreadObj(RClass c) : RObject(c), IWaits
{
    internal enum States
    {
        Runs,
        Sleeps,
        SleepsForever,
    }

    [ThreadStatic]
    static ThreadObj current;

    /// <summary>The Thread that runs this. One that .NET started gets its object here.</summary>
    internal static ThreadObj Current => current ?? Adopt();

    /// <summary>The same, or null in a thread that has not run Ruby code, such as the one of finalizers.</summary>
    internal static ThreadObj Known => current;

    /// <summary>The one that starts the program.</summary>
    internal static ThreadObj Main;

    /// <summary>What Ruby started and still runs, and the main thread. Lock it to use it.</summary>
    static readonly List<ThreadObj> running = [];

    internal Thread T; // null before initialize
    internal Value Name = Nil,
        Group = Nil;
    internal bool Aborts,
        Reports;
    internal long Priority,
        NativeId;
    Value result = Nil;
    Exception error;
    Proc body;

    RactorObj ractor; // null for the main one, which most programs never need

    /// <summary>The Ractor that it belongs to.</summary>
    internal RactorObj Ractor => ractor ?? RactorObj.Main;

    internal ThreadObj MainOfRactor => ractor?.Leader ?? Main;

    internal bool IsTogetherWith(ThreadObj other) => ractor == other.ractor;

    // ---- what belongs to it

    FiberObj root;

    /// <summary>The Fiber it runs, or null outside of any.</summary>
    internal volatile FiberObj Fiber;

    /// <summary>The innermost Fiber on the stack that runs another one, and the one that is to run next. See FiberObj.</summary>
    internal FiberObj Host,
        Next;

    /// <summary>The Fiber it runs. Outside of any, that is one that nobody made.</summary>
    internal FiberObj FiberOrRoot => Fiber ?? Root;

    internal FiberObj Root => root ?? Interlocked.CompareExchange(ref root, new FiberObj(CFiber) { Thread = this }, null) ?? root;

    /// <summary>For thread_variable_get</summary>
    internal readonly ConcurrentDictionary<string, Value> Variables = new();

    /// <summary>The Fiber scheduler, or nil.</summary>
    internal Value Scheduler = Nil;

    /// <summary>The Mutexes it holds, linked by MutexObj.Next. Only the thread itself uses this.</summary>
    internal MutexObj Held;

    /// <summary>For FiberStack: this .NET thread runs code of t.</summary>
    internal static void Impersonate(ThreadObj t) => current = t;

    /// <summary>The Fibers that wait below a function of C, each on a stack of its own.</summary>
    internal HashSet<FiberObj> InC { get; } = [];

    static ThreadObj Adopt()
    {
        current = new ThreadObj(CThread) { T = Thread.CurrentThread, NativeId = OwnId() };
        if (Main == null)
        {
            Main = current;
            running.Add(current);
            awake = 1;
        }
        else
            Foreign = true;
        current.Group = DefaultGroup;
        current.Reports = ReportsByDefault;
        return current;
    }

    [DllImport("libc", EntryPoint = "gettid")]
    static extern int UnixThreadId();

    [DllImport("libc", EntryPoint = "pthread_threadid_np")]
    static extern int MacThreadId(nint thread, out ulong id);

    /// <summary>What the system calls the .NET thread that asks.</summary>
    internal static long OwnId()
    {
        try
        {
            if (OperatingSystem.IsLinux())
                return UnixThreadId();
            if (OperatingSystem.IsMacOS() && MacThreadId(0, out ulong id) == 0)
                return (long)id;
        }
        catch (EntryPointNotFoundException) { }
        return Environment.CurrentManagedThreadId;
    }

    /// <summary>Gets the NativeId of each thread, and whether it begins or ends. Only set with the lock on running.</summary>
    static Action<long, bool> watcher;

    /// <summary>Tells somebody of all threads that there are, and from now on of each that begins or ends.</summary>
    internal static void Watch(Action<long, bool> change)
    {
        lock (running)
        {
            watcher += change;
            foreach (var t in running)
                if (t.NativeId != 0)
                    change(t.NativeId, true);
            foreach (long number in stacks.Keys)
                change(number, true);
            if (Current is { } own && !running.Contains(own)) // it is not from Ruby
                change(own.NativeId, true);
        }
    }

    void Tell(bool begins)
    {
        lock (running)
        {
            if (begins)
                NativeId = OwnId();
            watcher?.Invoke(NativeId, begins);
        }
    }

    /// <summary>The .NET threads that run Fibers of others, by what the system calls them.</summary>
    static readonly Dictionary<long, FiberStack> stacks = [];

    /// <summary>A .NET thread for Fibers begins or ends.</summary>
    internal static void Tell(FiberStack stack, bool begins)
    {
        long number = OwnId();
        lock (running)
        {
            if (begins)
                stacks[number] = stack;
            else
                stacks.Remove(number);
            watcher?.Invoke(number, begins);
        }
    }

    /// <summary>The thread with a NativeId or with a Fiber that runs in a .NET thread with this number, or the main one. 0 is the one that asks.</summary>
    internal static ThreadObj Numbered(long number)
    {
        if (number == 0)
            return Known ?? Main;
        lock (running)
            return running.Find(t => t.NativeId == number) ?? (stacks.TryGetValue(number, out var stack) ? stack.Thread : null) ?? Main;
    }

    // ---- its life

    /// <summary>The thread has ended: nothing can reach it any more.</summary>
    internal volatile bool Ended;

    /// <summary>It is ending because of Thread#kill, and may be running ensure blocks.</summary>
    volatile bool killed;

    /// <summary>Whether Thread#kill is ending it, and only ensure blocks still run.</summary>
    internal bool Killed => killed;

    internal volatile States State;
    readonly OneTime end = new();

    internal void Start(Proc block, Value[] a, RactorObj leads = null)
    {
        var parent = Current;
        ractor = leads ?? parent.ractor;
        body = block ?? throw ThreadError("must be called with a block");
        (Group, Priority, masks) = (leads == null ? parent.Group : new ThreadGroupObj(DefaultGroup.Class), parent.Priority, parent.masks);
        Reports = ReportsByDefault;
        Root.InheritStorage(parent.FiberOrRoot);
        Threads = true;
        T = new Thread(() => Run(a), 16 << 20) { IsBackground = true };
        if (Name.O is RString name)
            T.Name = name.ToString();
        lock (running)
            running.Add(this);
        Interlocked.Increment(ref awake);
        try
        {
            T.Start();
        }
        catch (Exception e) when (e is OutOfMemoryException or ThreadStartException)
        {
            lock (running)
                running.Remove(this);
            Interlocked.Decrement(ref awake);
            T = null;
            throw ThreadError("can't create Thread: Resource temporarily unavailable");
        }
    }

    void Run(Value[] a)
    {
        SetStack(16 << 20);
        current = this;
        Tell(true);
        try
        {
            Check(true);
            if (Traces(TraceEvents.thread_begin))
                Trace(TraceEvents.thread_begin, new(this), null, null, 0);
            bool leads = ractor?.Leader == this;
            if (leads)
                for (int i = 0; i < a.Length; i++)
                    a[i] = RactorObj.Wait([Ractor.DefaultPort]).What;
            var last = body.CallN(leads ? ractor : body.Self, null, a);
            CloseScheduler();
            result = last;
        }
        catch (Unwind e) when (IsKill(e)) { }
        catch (Exception e)
        {
            error = e;
        }
        try
        {
            CloseScheduler();
        }
        catch (Unwind e) when (IsKill(e)) { }
        catch (Exception e)
        {
            error ??= e;
        }
        FiberStack.EndAll(this);
        bool exits = error != null && IsExit(error);
        try
        {
            if (Traces(TraceEvents.thread_end))
                Trace(TraceEvents.thread_end, new(this), null, null, 0);
            if (error != null && !exits && Reports)
                ReportDeath(this, error);
        }
        catch (Exception) { } // from the program's $stderr, or an interrupt: the thread ends with the first error
        bool inRactor = ractor != null;
        if (ractor?.Leader == this)
        {
            ractor.End(result, error == null ? null : ExcVal(error).O as RObject);
            exits = false;
        }
        FiberWaits.Later(() =>
        {
            while (Held != null)
                Held.Release(this);
            AbandonFiles(this);
        });
        // before a join in the main thread sees the end of this one
        if (error != null && (exits || Aborts || AbortsByDefault || Debugging) && !Embedded && ErrorOf(error) is { } reason)
            (ractor?.Leader ?? Main).Interrupt(reason);
        lock (gate)
        {
            Ended = true;
            pending.Clear();
            Unflag();
            bell?.Dispose(); // not only when it is collected: many threads could use up the descriptors before
            bell = null;
        }
        lock (running)
            running.Remove(this);
        Tell(false);
        end.Set();
        try
        {
            FiberWaits.Tell();
        }
        catch (Exception e) // from a scheduler of another thread
        {
            error ??= e;
        }
        if (exits && !inRactor)
            EndFromThread(error);
        FallAsleep();
    }

    /// <summary>What went wrong in it, once it has ended.</summary>
    internal Exception Error => error;

    /// <summary>Waits for the end of the thread. False if the time is over before.</summary>
    internal bool Join(long until)
    {
        CheckJoin();
        return end.Wait(until) && Joined();
    }

    /// <summary>The same for a Fiber with a scheduler.</summary>
    internal async Task<bool> JoinAsync(Value scheduler, Value timeout)
    {
        CheckJoin();
        return await end.WaitAsync(scheduler, this, Deadline(timeout)) && Joined();
    }

    void CheckJoin()
    {
        if (this == Current)
            throw ThreadError("Target thread must not be current thread");
        if (this == Main)
            throw ThreadError("Target thread must not be main thread");
    }

    bool Joined()
    {
        if (error is RubyError e)
            throw new RubyError(e.Exc); // like any other error, it gets $! as its cause if it has none
        Rethrow(error);
        return true;
    }

    internal Value Value
    {
        get
        {
            Join(Never);
            return result;
        }
    }

    internal static List<ThreadObj> List()
    {
        lock (running)
        {
            var all = new List<ThreadObj>(running);
            if (!all.Contains(Current))
                all.Add(Current);
            return all;
        }
    }

    internal Value Status =>
        Ended ? error != null ? Nil : false
        : new RString(
            State != States.Runs ? "sleep"
            : killed ? "aborting"
            : "run"
        );

    public override string ToString() => Describe().ToString();

    /// <summary>Thread#inspect: binary, unless the name or the path has other characters than ASCII.</summary>
    internal RString Describe()
    {
        var called = (Name.O as RString)?.Settled;
        byte[] name = called?.Sp.ToArray() ?? [];
        var place = body == null ? null : Backtrace.PlaceOf(body);
        var state =
            Ended || T == null ? "dead"
            : State switch
            {
                States.Runs => killed ? "aborting" : "run",
                States.Sleeps => "sleep",
                _ => "sleep_forever",
            };
        var end = Encoding.UTF8.GetBytes($"{(place == null ? "" : " " + place)} {state}>");
        var start = Encoding.UTF8.GetBytes(AnyS(this)[..^1] + (called == null ? "" : "@"));
        return new RString([.. start, .. name, .. end])
        {
            Enc =
                Array.Exists(name, b => b > 127) ? called.Enc
                : Array.Exists(end, b => b > 127) || Array.Exists(start, b => b > 127) ? REnc.Utf8
                : REnc.Binary,
        };
    }

    // ---- waiting

    internal const long Never = -1;

    /// <summary>The moment that is some seconds from now, for Park. Never for a negative number.</summary>
    internal static long In(double seconds)
    {
        if (seconds < 0)
            return Never;
        double at = Stopwatch.GetTimestamp() + seconds * Stopwatch.Frequency;
        return at < long.MaxValue / 2 ? (long)at : long.MaxValue / 2;
    }

    internal static bool Over(long until) => until != Never && Stopwatch.GetTimestamp() >= until;

    /// <summary>How long it is to a moment, rounded up. -1 for Never.</summary>
    internal static long MillisecondsTo(long until) =>
        until == Never ? -1 : Math.Max(0, (long)Math.Ceiling((until - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency));

    internal static double SecondsTo(long until) => Math.Max(0, (until - Stopwatch.GetTimestamp()) / (double)Stopwatch.Frequency);

    readonly object gate = new();
    bool permit, // somebody has called Unpark since the last Park
        counted; // as asleep, in awake
    internal bool Woken, // by Thread#wakeup or a ConditionVariable
        KeepWoken; // for the next sleep: a signal that came before counts

    /// <summary>
    /// Waits until another thread calls Unpark, or it did so already since the last time. May return earlier, too.
    /// </summary>
    /// <param name="deadly">Only another Ruby thread can end this, so if all of them wait like that, it is a deadlock.</param>
    /// <param name="others">It is no deadlock if all threads wait, because the block of a trap could be what this one waits for.</param>
    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "usleep")]
    static extern int BrowserSleep(uint microseconds);

    internal void Park(long until, bool deadly, bool others = false)
    {
        lock (gate)
        {
            State = deadly ? States.SleepsForever : States.Sleeps;
            if (deadly && !others && !permit && !Foreign)
            {
                counted = true;
                FallAsleep();
            }
            if (!permit)
            {
                if (OperatingSystem.IsBrowser())
                {
                    // there are no other threads that could wake it
                    if (until == Never)
                        throw Err(CNotImpl, "Boule has only one thread in a browser, which would wait forever here");
                    while (until - Stopwatch.GetTimestamp() is > 0 and var rest)
                        BrowserSleep((uint)Math.Clamp(rest * 1000000.0 / Stopwatch.Frequency, 1, 1e9));
                }
                else if (until == Never)
                    Monitor.Wait(gate);
                else if (until - Stopwatch.GetTimestamp() is > 0 and var left)
                    // rounded up, because sleeping less than asked for is wrong
                    Monitor.Wait(gate, (int)Math.Min(int.MaxValue, Math.Ceiling(left * 1000.0 / Stopwatch.Frequency)));
            }
            WakeUp();
        }
    }

    void IWaits.Unpark() => Unpark();

    void IWaits.Wake() => Wake();

    ThreadObj IWaits.Thread => this;

    bool IWaits.Gone => false; // it leaves each line itself

    internal void Unpark()
    {
        lock (gate)
        {
            WakeUp();
            permit = true;
            Monitor.Pulse(gate);
            if (blocked)
            {
                State = States.Sleeps; // until it has seen this
                bell?.Ring();
            }
        }
    }

    // only with the lock
    void WakeUp()
    {
        permit = false;
        State = States.Runs;
        if (counted)
        {
            counted = false;
            Interlocked.Increment(ref awake);
        }
    }

    // ---- waiting in a call of the system

    UnixStream.Alarm bell;
    bool blocked;

    /// <summary>Rings when Unpark is called between Block and Unblock. Its ends are null if there were no descriptors left.</summary>
    internal UnixStream.Alarm Bell => bell is { Waits: not null } ? bell : bell = new();

    /// <summary>
    /// Comes before each call that waits for something outside the program. Does what other threads want, which can mean to throw.
    /// The call has to end soon, or when Bell rings.
    /// </summary>
    internal void Block()
    {
        Blocks();
        Look(true); // a handler may write a line before it does what it is for
    }

    /// <summary>As Block, without a look at what others want.</summary>
    internal void Blocks()
    {
        lock (gate)
        {
            blocked = true;
            State = States.Sleeps;
        }
    }

    /// <summary>Has to follow Block, also if that throws.</summary>
    internal void Unblock()
    {
        lock (gate)
        {
            blocked = false;
            State = States.Runs;
        }
    }

    /// <summary>For what cannot be waited for together with Bell: tries it again and again.</summary>
    /// <param name="done">Gets a number of milliseconds that it may wait itself.</param>
    internal void WaitUntil(Func<int, bool> done)
    {
        try
        {
            do
                Block();
            while (!done(10));
        }
        finally
        {
            Unblock();
        }
    }

    /// <summary>For Thread#wakeup and ConditionVariable: ends a sleep.</summary>
    internal void Wake()
    {
        lock (gate)
        {
            Woken = true;
            Unpark();
        }
    }

    /// <summary>Kernel#sleep. False if the time was over, true if something else woke the thread.</summary>
    internal bool Sleep(long until, bool deadly)
    {
        if (!KeepWoken)
            Woken = false;
        KeepWoken = false;
        while (true)
        {
            Check(true);
            if (Woken)
                return true;
            if (Over(until))
                return false;
            Park(until, deadly);
        }
    }

    // ---- deadlocks

    /// <summary>
    /// How many threads are not waiting for another one. A thread that wakes another counts it as awake before it can wait
    /// itself, so if this is 0, nobody is left who could.
    /// </summary>
    static int awake;

    /// <summary>
    /// There are threads that Ruby did not start, or .NET code has a block or another object of Ruby that it may call on one later.
    /// They could wake one of Ruby's threads at any time.
    /// </summary>
    internal static volatile bool Foreign;

    internal static bool IgnoresDeadlock;

    /// <summary>What the main thread gets for a deadlock. It may be waiting in a way that no error can end, and then stays so.</summary>
    static RObject deadlock;

    static void FallAsleep()
    {
        if (Interlocked.Decrement(ref awake) != 0 || Foreign || Embedded || IgnoresDeadlock)
            return;
        if (deadlock is { } known && Main.IsPending(known))
            return;
        var threads = List().Select(t => $"* {t}\n");
        deadlock = MkExc(CFatal, $"No live threads left. Deadlock?\n{string.Concat(threads)}");
        Main.Interrupt(deadlock);
    }

    // ---- interrupts: what other threads want this one to do

    /// <summary>What Thread#kill makes a thread throw. No rescue catches it, but ensure blocks run.</summary>
    static readonly object kill = new();

    internal static bool IsKill(Exception e) => e is Unwind u && u.Tag == kill;

    /// <summary>Errors to raise, kill, an Action to run, or the number of a signal. Used with the lock on gate, except for its Count.</summary>
    readonly List<object> pending = [];

    /// <summary>It should look at pending soon, and is counted in Interrupted.</summary>
    volatile bool flagged;

    internal bool Flagged => flagged;

    /// <summary>Whether Check would do something now. If a handle_interrupt keeps everything for later, the thread need not look again until then.</summary>
    internal bool Wanted
    {
        get
        {
            if (!flagged)
                return false;
            lock (gate)
            {
                if (pending.Exists(x => Allows(x, false)))
                    return true;
                postponed |= pending.Count > 0;
                Unflag();
                return false;
            }
        }
    }

    /// <summary>It has looked at pending and left something there because of a handle_interrupt.</summary>
    bool postponed;

    internal bool HasPending => pending.Count > 0 || held is { Count: > 0 };

    internal bool HasPendingOf(RClass c)
    {
        lock (gate)
            return pending.Concat(held ?? []).Any(x => x is RObject e && ClassOf(e).Is(c));
    }

    bool IsPending(object what)
    {
        lock (gate)
            return pending.Contains(what) || held?.Contains(what) == true;
    }

    /// <summary>Thread#raise, for another thread</summary>
    internal void Interrupt(RObject e) => Enqueue(e, this == current);

    /// <summary>
    /// What it should do itself, between two steps of the program. Meanwhile it does nothing else that others want, so jobs do not run inside of each other.
    /// Whatever the job raises or throws is dropped, as in CRuby.
    /// </summary>
    /// <param name="Done">Gets whether the job came to its end.</param>
    internal sealed record Job(Action Run, Action<bool> Done);

    internal void Interrupt(Job job) => Enqueue(job);

    bool inJob;

    void Do(Job job)
    {
        var (error, wasKilled) = (RT.CurError, killed);
        bool ends = false;
        inJob = true;
        try
        {
            Between(job.Run, Traps);
            ends = true;
        }
        catch (Exception e) when (e is RubyError or Unwind)
        {
            killed = wasKilled;
        }
        finally
        {
            inJob = false;
            RT.CurError = error;
        }
        job.Done(ends);
        lock (gate)
            if (pending.Count > 0)
                Flag();
    }

    /// <summary>A signal that Ruby handles, for the main thread.</summary>
    internal void Interrupt(int signal) => Enqueue(signal);

    /// <summary>Thread#kill</summary>
    internal void Kill()
    {
        if (killed || Ended)
            return;
        if (this == Current)
            Die();
        Enqueue(kill);
    }

    /// <summary>
    /// The same, because the program or its Ractor ends. Also for a thread that Thread#kill did not end, as an error in one of its ensure blocks came
    /// after that: nobody could end it any more.
    /// </summary>
    void KillAtEnd()
    {
        if (!IsPending(kill))
            Enqueue(kill);
    }

    void Die()
    {
        killed = true;
        throw Killing();
    }

    /// <summary>What the thread itself throws to end.</summary>
    internal static Unwind Killing() => new(kill, Nil);

    /// <param name="own">The thread itself wants it.</param>
    void Enqueue(object what, bool own = false)
    {
        lock (gate)
        {
            if (Ended)
                return;
            if (holds && !own && (what is RObject || what == kill))
                held.Add(what); // it wakes the thread anyway, so that nobody takes its wait for a deadlock
            else
            {
                pending.Add(what);
                Flag();
            }
            Unpark();
        }
        // Without the lock, since it runs code of C
        Volatile.Read(ref EndOfWait)?.Invoke();
    }

    // ---- while a signal's handler runs

    /// <summary>What other threads raise while a handler runs. The rest of pending goes first.</summary>
    List<object> held;

    /// <summary>
    /// An error that comes together with a signal, such as that of a Timeout, would otherwise end the handler before its first line, and nobody would ever
    /// learn of the signal. So errors wait until the handler ends, until it waits for something, or for this long. The threads of CRuby take turns,
    /// so they can hardly raise an error sooner, either.
    /// </summary>
    const int HoldFor = 100;

    volatile bool holds;
    Timer holding;

    void Hold()
    {
        lock (gate)
        {
            holds = true;
            held ??= [];
            held.AddRange(pending.Where(x => x is RObject || x == kill));
            pending.RemoveAll(x => x is RObject || x == kill);
            // the first handler of a program can take longer to start than all others, as it is not compiled yet
            holding ??= new(static t => ((ThreadObj)t).LetGo(), this, Timeout.Infinite, Timeout.Infinite);
            holding.Change(HoldFor, Timeout.Infinite);
        }
    }

    void LetGo()
    {
        if (!holds)
            return;
        lock (gate)
        {
            holds = false;
            if (held.Count == 0)
                return;
            pending.InsertRange(0, held); // they came before an error that the signal itself raises
            held.Clear();
            Flag();
            Unpark();
        }
        Volatile.Read(ref EndOfWait)?.Invoke();
    }

    // ---- after a signal has raised an error

    volatile bool holdsSignals;
    Timer holdingSignals;

    /// <summary>
    /// A signal has just raised an error, or an at_exit block starts because of that. When a terminal is closed, a shell sends a second signal some milliseconds
    /// later. CRuby has run a short ensure or at_exit block by then. Here it can still be compiling it, and the error of the second signal would end it.
    /// So other signals that raise an error wait until a `rescue` takes the first one or the thread waits for something, and for HoldFor at most.
    /// </summary>
    internal void HoldSignals()
    {
        lock (gate)
        {
            holdsSignals = true;
            holdingSignals ??= new(static t => ((ThreadObj)t).LetSignalsGo(), this, Timeout.Infinite, Timeout.Infinite);
            holdingSignals.Change(HoldFor, Timeout.Infinite);
        }
    }

    internal void LetSignalsGo()
    {
        if (!holdsSignals)
            return;
        lock (gate)
        {
            holdsSignals = false;
            if (!pending.Exists(x => x is int))
                return;
            Flag();
            Unpark();
        }
        Volatile.Read(ref EndOfWait)?.Invoke();
    }

    /// <summary>A `rescue` has taken an error. The program goes on after a signal, so the next one counts at once.</summary>
    internal static void Rescued()
    {
        if (Main is { holdsSignals: true } main && main == current)
            main.LetSignalsGo();
    }

    /// <summary>Before something after which a signal that waits would be lost.</summary>
    internal void CheckSignals()
    {
        if (!holdsSignals)
            return;
        LetSignalsGo();
        Check(false);
    }

    /// <summary>Ends what the thread waits for, if .NET does not know about that. Another thread calls it, perhaps just after the end.</summary>
    internal Action EndOfWait;

    // both only with the lock
    void Flag()
    {
        if (flagged)
            return;
        flagged = true;
        Interlocked.Increment(ref Interrupted);
    }

    void Unflag()
    {
        if (!flagged)
            return;
        flagged = false;
        Interlocked.Decrement(ref Interrupted);
    }

    internal static void CheckCurrent()
    {
        if (current is { flagged: true } t)
            t.Check(false);
    }

    /// <summary>Does what other threads want this one to do, which can mean to throw.</summary>
    /// <param name="blocking">The thread is about to wait, and nothing is lost if it does not.</param>
    internal void Check(bool blocking)
    {
        if (blocking)
        {
            LetGo();
            LetSignalsGo();
        }
        Look(blocking);
    }

    void Look(bool blocking)
    {
        while (pending.Count > 0)
        {
            object next = null;
            lock (gate)
            {
                int at = pending.FindIndex(x => Allows(x, blocking));
                if (at >= 0)
                {
                    next = pending[at];
                    pending.RemoveAt(at);
                    if (next == kill)
                        killed = true;
                }
                else if (pending.Count > 0)
                    postponed = true;
                if (at < 0 || pending.Count == 0)
                    Unflag(); // what is left waits for the end of a handle_interrupt
            }
            switch (next)
            {
                case null:
                    return;
                case Action act:
                    act();
                    break;
                case Job job:
                    Do(job);
                    break;
                case int signal:
                    RunTrap(signal);
                    break;
                case RObject e:
                    throw new RubyError(ToThrow(e), false) { FromOutside = true };
                default:
                    Die();
                    break;
            }
        }
    }

    /// <summary>CRuby asks a second time, in the thread that raises it.</summary>
    RObject ToThrow(RObject e)
    {
        if (ClassOf(e).Find("exception")?.Owner == CException)
            return Send(e, "exception").O as RObject ?? e;
        Hold(); // another error in this method, as Timeout has one, would replace e
        try
        {
            return Send(e, "exception").O as RObject ?? e;
        }
        finally
        {
            LetGo();
        }
    }

    /// <summary>The program ends already, so the errors that others wanted to raise here come too late. They are not to end an at_exit block.</summary>
    internal void DropInterrupts()
    {
        while (HasPending)
            try
            {
                LetSignalsGo();
                Check(false);
                return;
            }
            catch (Exception e) when (e is RubyError or Unwind) { }
    }

    /// <summary>It runs the handler of a signal. Meanwhile, others wait.</summary>
    internal bool Traps { get; private set; }

    /// <summary>
    /// How many handlers it has run. Whoever calls Check or Block with a lock that the thread can take twice has to look at this
    /// afterwards: a handler may have used the same object.
    /// </summary>
    internal int Trapped { get; private set; }

    internal void RunTrap(int signal) => InTrap(() => Signals.Run(signal));

    /// <summary>Runs the handler of a signal, wherever the thread is, which goes on as if nothing had happened.</summary>
    internal void InTrap(Action run) => Between(run, true);

    /// <param name="handles">Whether this is for a signal.</param>
    void Between(Action run, bool handles)
    {
        var (waits, state, woken, keeps, traps) = (blocked, State, Woken, KeepWoken, Traps);
        Traps = handles;
        Hold();
        lock (gate)
            (blocked, State) = (false, States.Runs);
        try
        {
            RT.KeepingMatch(run);
        }
        catch (RubyError e)
        {
            e.FromOutside = true;
            throw;
        }
        finally
        {
            LetGo();
            Traps = traps;
            Trapped++;
            Woken |= woken;
            KeepWoken |= keeps;
            lock (gate)
            {
                (blocked, State) = (waits, state);
                // if the handler waited, it used up what was for the code that it interrupted, which so looks again whether it has to wait
                permit = true;
                if (pending.Count > 0)
                    Flag();
            }
        }
    }

    /// <summary>The arguments of the calls of Thread.handle_interrupt it is in, innermost first.</summary>
    sealed record Mask(Value Kinds, Mask Outer);

    Mask masks;

    internal void PushMask(Value kinds) => masks = new(kinds, masks);

    internal void PopMask()
    {
        masks = masks.Outer;
        lock (gate)
            if (pending.Count > 0)
                Flag();
        Check(false);
    }

    internal bool HasMask => masks != null;

    /// <summary>Whether Thread.handle_interrupt lets an error happen at once.</summary>
    internal bool Lets(RObject error) => Allows(error, false);

    bool Allows(object what, bool blocking)
    {
        if (inJob)
            return what is Action;
        if (what is int signal)
            return !Traps && !(holdsSignals && Signals.Raises(signal));
        if (masks == null || what is Action or Job)
            return true;
        // CRuby treats kill like an error of the class Integer
        var c = what is RObject e ? ClassOf(e) : CInteger;
        for (var m = masks; m != null; m = m.Outer)
        {
            if (m.Kinds.O is not RHash kinds)
            {
                if (c != CInteger)
                    return Timely(m.Kinds, blocking);
                continue;
            }
            foreach (var k in c.Ancestors())
                if (kinds.Try(k, out var when) && !when.IsNil)
                    return Timely(when, blocking);
        }
        return true;
    }

    static bool Timely(Value when, bool blocking) =>
        ((RSymbol)when.O).Name switch
        {
            "immediate" => true,
            "on_blocking" => blocking,
            _ => false,
        };

    /// <summary>
    /// The Ruby frames it is in. Only the thread itself can tell, so it has to answer. Null if it does not do so soon, because it
    /// is in a long call of .NET code.
    /// </summary>
    internal List<RubyFrame> Frames()
    {
        if (this == Current)
            return Backtrace.Current(0);
        List<RubyFrame> frames = null;
        using var done = new ManualResetEventSlim();
        bool asked = true;
        Enqueue(() =>
        {
            var own = Backtrace.Current(0);
            lock (done)
                if (asked)
                {
                    frames = own;
                    done.Set();
                }
        });
        done.Wait(Patience);
        lock (done)
            asked = false;
        return frames;
    }

    /// <summary>How long to wait for a thread to react, in ms. One that is in a long call of .NET code does not.</summary>
    const int Patience = 200;

    /// <summary>It has seen that it should die, though it may still be in a handle_interrupt that keeps it from doing so.</summary>
    bool Dies()
    {
        lock (gate)
            return killed || postponed && pending.Contains(kill);
    }

    /// <summary>The same for the threads of a Ractor whose Leader has ended.</summary>
    internal static void KillOthers(RactorObj r)
    {
        var others = List().Where(t => t.Ractor == r && t != Current).ToList();
        foreach (var t in others)
            t.KillAtEnd();
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < Patience && others.Exists(t => !t.Ended); )
            Thread.Sleep(1);
    }

    /// <summary>Kills all other threads and waits until they have run their ensure blocks.</summary>
    internal static void KillOthers()
    {
        foreach (var t in List())
            if (t != Current && t != Main)
                t.KillAtEnd();
        for (var clock = Stopwatch.StartNew(); ; Thread.Sleep(1))
        {
            var left = List().Where(t => t != Current && t != Main);
            if (!left.Any(t => t.Dies() || clock.ElapsedMilliseconds < Patience))
                return;
        }
    }

    /// <summary>Waits until the main thread has raised an error from Interrupt. False if it does not react.</summary>
    internal static bool RaisedInMain(RObject e)
    {
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < 1000; Thread.Sleep(1))
            if (!Main.IsPending(e))
                return true;
        return false;
    }
}

public sealed class ThreadGroupObj(RClass c) : RObject(c)
{
    internal volatile bool Enclosed;
}

public static partial class RT
{
    /// <summary>How many threads should look at what other threads want them to do.</summary>
    internal static int Interrupted;

    /// <summary>Runs at the start of each round of a loop, so that Thread#raise and kill work in the middle of Ruby code.</summary>
    [MethodImpl(256)]
    [CompiledCode(8)]
    public static void Poll()
    {
        if (Volatile.Read(ref Interrupted) != 0)
            LookAtInterrupts();
    }

    /// <summary>The same. Whether other code may have run, such as the handler of a signal.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool PollRan()
    {
        if (Volatile.Read(ref Interrupted) == 0)
            return false;
        LookAtInterrupts();
        return true;
    }

    [MethodImpl(8)]
    static void LookAtInterrupts() => ThreadObj.CheckCurrent();

    static RClass CThread0,
        CThreadError;
    internal static RClass CThread => CThread0;

    /// <summary>What Ruby raises for a deadlock. Programs cannot name it.</summary>
    internal static RClass CFatal;

    internal static ThreadGroupObj DefaultGroup;
    internal static volatile bool ReportsByDefault = true,
        AbortsByDefault;

    internal static bool Debugging => Truthy(G["$DEBUG"].Read());

    internal static RubyError ThreadError(string message) => Err(CThreadError, message);

    internal static void ReportDeath(ThreadObj t, Exception e)
    {
        var title = $"{t} terminated with exception (report_on_exception is true):\n"; // first, because message may be Ruby code
        ReportError(title + (ErrorOf(e) is { } o ? Backtrace.Report(o) : e + "\n"));
    }

    /// <summary>A number of seconds to sleep.</summary>
    internal static double Interval(Value v)
    {
        double seconds;
        if (IsI(v))
            seconds = ToLong(v);
        else if (v.IsFlo)
            seconds = v.D;
        else
        {
            if (!Responds(v, "divmod") || TryAry(Send(v, "divmod", 1L)) is not { } parts)
                throw Err(CTypeError, $"can't convert {ClassOf(v).Real().Label} into time interval");
            long whole = ToLong(parts.Get(0));
            seconds = whole < 0 ? whole : whole + ToLong(Send(parts.Get(1), "*", 1_000_000_000L)) / 1e9;
        }
        return seconds >= 0 && seconds < long.MaxValue ? seconds
            : double.IsNaN(seconds) ? throw Err(CRangeError, "NaN out of Time range")
            : double.IsPositiveInfinity(seconds) ? throw Err(CRangeError, "Inf out of Time range")
            : seconds > 0 ? throw Err(CRangeError, seconds.ToString("F6", System.Globalization.CultureInfo.InvariantCulture) + " out of Time range")
            : throw Err(CArgumentError, "time interval must not be negative");
    }

    /// <summary>The end of a time limit that may be nil.</summary>
    internal static long Deadline(Value limit) =>
        limit.IsNil ? ThreadObj.Never
        : limit.O is RString ? throw Err(CTypeError, "no implicit conversion to float from string")
        : ThreadObj.In(Math.Max(0, DD(limit)));

    /// <summary>The name of a variable of a thread.</summary>
    static string VariableName(Value v) =>
        v.O switch
        {
            RSymbol y => y.Name,
            RString s => s.ToString(),
            _ => TryStr(v)?.ToString() ?? throw Err(CTypeError, $"{Inspect(v)} is not a symbol nor a string"),
        };

    static ThreadObj Th(Value v) =>
        v.O is ThreadObj { T: not null } t
            ? t
            : throw ThreadError($"uninitialized thread - check '{ClassOf(v).Real().Label}#initialize'");

    static void BootThreads()
    {
        var c = CThread0 = Cl("Thread", CObject);
        var own = Sing(c);
        c.Allocator = k => new ThreadObj(k);
        CThreadError = Cl("ThreadError", CStandardError);
        CFatal = new RClass("fatal", CException);

        var group = Cl("ThreadGroup", CObject);
        group.Allocator = k => new ThreadGroupObj(k);
        group.K["Default"] = DefaultGroup = new ThreadGroupObj(group);
        static ThreadGroupObj Gr(Value v) => (ThreadGroupObj)v.O;
        D0(group, "list", s => new RArray([.. ThreadObj.List().Where(t => t.Group.O == s.O).Select(t => (Value)t)]));
        D0(group, "enclose", s =>
        {
            Gr(s).Enclosed = true;
            return s;
        });
        D0(group, "enclosed?", s => Gr(s).Enclosed);
        D1(group, "add", (s, a) =>
        {
            var t = Th(a);
            if (s.O.Frozen)
                throw ThreadError("can't move to the frozen thread group");
            if (Gr(s).Enclosed)
                throw ThreadError("can't move to the enclosed thread group");
            if (t.Group.O.Frozen)
                throw ThreadError("can't move from the frozen thread group");
            if (Gr(t.Group).Enclosed)
                throw ThreadError("can't move from the enclosed thread group");
            t.Group = s;
            return s;
        });

        // making one
        DefOwn(c, "initialize", new PassesOn((s, b, a) =>
        {
            var t = (ThreadObj)s.O;
            if (b == null)
                throw ThreadError("must be called with a block");
            if (t.T != null)
                throw ThreadError("already initialized thread");
            t.Start(b, a);
            return s;
        }));
        DefOwn(own, "new", new PassesOn((s, b, a) =>
        {
            var t = Alloc((RClass)s.O);
            Un(Look(New.S((RClass)s.O), t).CallN(t, b, a));
            Th(t);
            return t;
        }));
        DefOwn(own, "start", new PassesOn((s, b, a) =>
        {
            var t = (ThreadObj)Alloc((RClass)s.O).O;
            t.Start(b ?? throw Err(CArgumentError, "tried to create Proc object without a block"), a);
            return t;
        }));
        Also(own, "start", "fork");
        D0(own, "allocate", s => throw Err(CTypeError, $"allocator undefined for {Inspect(s)}"));

        D0(own, "current", s => ThreadObj.Current);
        D0(own, "main", s => ThreadObj.Current.MainOfRactor);
        D0(own, "list", s => new RArray([.. ThreadObj.List().Where(ThreadObj.Current.IsTogetherWith).Select(t => (Value)t)]));
        D0(own, "pass", s =>
        {
            Thread.Yield();
            Poll();
            return Nil;
        });
        D0(own, "stop", s =>
        {
            if (!ThreadObj.Foreign && ThreadObj.List().Count == 1)
                throw ThreadError("stopping only thread\n\tnote: use sleep to stop forever");
            ThreadObj.Current.Sleep(ThreadObj.Never, true);
            return Nil;
        });
        D0(own, "exit", s => KillThread(ThreadObj.Current));
        D1(own, "kill", (s, a) => KillThread(Th(a)));
        D0(own, "abort_on_exception", s => AbortsByDefault);
        D1(own, "abort_on_exception=", (s, a) => AbortsByDefault = Truthy(a));
        D0(own, "report_on_exception", s => ReportsByDefault);
        D1(own, "report_on_exception=", (s, a) => ReportsByDefault = Truthy(a));
        D0(own, "ignore_deadlock", s => ThreadObj.IgnoresDeadlock);
        D1(own, "ignore_deadlock=", (s, a) => ThreadObj.IgnoresDeadlock = Truthy(a));
        DA(own, "pending_interrupt?", 0, 1, (s, b, a) => Send(ThreadObj.Current, "pending_interrupt?", a));

        // how it is doing
        DA(c, "join", 0, 1, (s, b, a) => Th(s).Join(a.Length == 0 ? ThreadObj.Never : Deadline(a[0])) ? s : Nil);
        D0(c, "value", s => Th(s).Value);
        D0(c, "alive?", s => !Th(s).Ended);
        D0(c, "stop?", s => Th(s) is { Ended: true } or { State: not ThreadObj.States.Runs });
        D0(c, "status", s => Th(s).Status);
        D0(c, "to_s", s => ((ThreadObj)s.O).Describe());
        Also(c, "to_s", "inspect");
        D0(c, "group", s => Th(s).Group);
        D0(c, "native_thread_id", s => Th(s) is { Ended: false, NativeId: not 0 } t ? t.NativeId : Nil);
        D0(c, "name", s => ((ThreadObj)s.O).Name);
        D1(c, "name=", (s, a) =>
        {
            var t = (ThreadObj)s.O;
            var name = a.IsNil ? null : ToStr(a);
            if (name is { Enc.AsciiCompatible: false })
                throw Err(CArgumentError, $"ASCII incompatible encoding ({name.Enc.Name})");
            if (name?.Sp.Contains((byte)0) == true)
                throw Err(CArgumentError, "string contains null byte");
            t.Name = name == null ? Nil : Frozen(new RString(name.Sp.ToArray()) { Enc = name.Enc });
            if (t.T is { } thread && t != ThreadObj.Main && !t.Ended)
                thread.Name = name?.ToString(); // debuggers show it
            return a;
        });
        D0(c, "priority", s => Th(s).Priority);
        D1(c, "priority=", (s, a) =>
        {
            Th(s).Priority = Math.Clamp(ToLong(a), -3, 3);
            return a;
        });
        D0(c, "abort_on_exception", s => ((ThreadObj)s.O).Aborts);
        D1(c, "abort_on_exception=", (s, a) => ((ThreadObj)s.O).Aborts = Truthy(a));
        D0(c, "report_on_exception", s => ((ThreadObj)s.O).Reports);
        D1(c, "report_on_exception=", (s, a) => ((ThreadObj)s.O).Reports = Truthy(a));
        DN(c, "backtrace", (s, b, a) =>
            Th(s).Ended ? Nil
            : Slice(FramesOf(Th(s), "backtrace"), a, 0) is { } l ? new RArray([.. l.Select(f => V(f.ToString()))])
            : Nil
        );
        DN(c, "backtrace_locations", (s, b, a) =>
            Th(s).Ended ? Nil
            : Slice(FramesOf(Th(s), "backtrace_locations"), a, 0) is { } l ? Locations(l)
            : Nil
        );

        // interrupting it
        Def(c, "raise", new RaiseMethod());
        foreach (var n in new[] { "kill", "terminate", "exit" })
            D0(c, n, s => KillThread(Th(s)));
        Value wakeUp(Value s)
        {
            if (Th(s).Ended)
                throw ThreadError("killed thread");
            Th(s).Wake();
            Volatile.Read(ref Th(s).EndOfWait)?.Invoke();
            return s;
        }
        D0(c, "wakeup", wakeUp);
        D0(c, "run", s =>
        {
            wakeUp(s);
            Thread.Yield();
            return s;
        });
        DA(c, "pending_interrupt?", 0, 1, (s, b, a) =>
            a.Length == 0 ? Th(s).HasPending
            : a[0].O is RClass { } k ? Th(s).HasPendingOf(k)
            : throw Err(CTypeError, "class or module required for rescue clause")
        );

        // its variables; [] and []= are those of the Fiber it runs
        static ConcurrentDictionary<string, Value> locals(Value s) => ((ThreadObj)s.O).FiberOrRoot.Locals;
        D1(c, "[]", (s, a) => locals(s).TryGetValue(VariableName(a), out var v) ? v : Nil);
        DA(c, "[]=", 2, 2, (s, b, a) =>
        {
            if (s.O.Frozen)
                throw FrozenErr(s, "can't modify frozen thread locals");
            Assign(locals(s), a);
            return a[1];
        });
        D1(c, "key?", (s, a) => locals(s).ContainsKey(VariableName(a)));
        D0(c, "keys", s => new RArray([.. locals(s).Keys.Select(k => (Value)RSymbol.Get(k))]));
        D1(c, "thread_variable_get", (s, a) =>
            ((ThreadObj)s.O).Variables.TryGetValue(VariableName(a), out var v) ? v : Nil
        );
        DA(c, "thread_variable_set", 2, 2, (s, b, a) =>
        {
            if (s.O.Frozen)
                throw FrozenErr(s, "can't modify frozen thread locals");
            Assign(((ThreadObj)s.O).Variables, a);
            return a[1];
        });
        D1(c, "thread_variable?", (s, a) => ((ThreadObj)s.O).Variables.ContainsKey(VariableName(a)));
        D0(c, "thread_variables", s =>
            new RArray([.. ((ThreadObj)s.O).Variables.Keys.Select(k => (Value)RSymbol.Get(k))])
        );
        static void Assign(ConcurrentDictionary<string, Value> to, Value[] a)
        {
            if (a[1].IsNil)
                to.TryRemove(VariableName(a[0]), out _);
            else
                to[VariableName(a[0])] = a[1];
        }

        BootTracePoints();
        // for Thread.handle_interrupt in prelude.rb
        var prim = CPrimitive;
        D1(Sing(prim), "push_interrupt_mask", (s, a) =>
        {
            var kinds = a;
            if (a.O is not RSymbol)
            {
                var own = new RHash(); // the program may change its own
                own.CopyTable(ToHash(a));
                kinds = own;
            }
            foreach (var when in kinds.O is RHash all ? all.Items().Select(x => x.V) : [kinds])
                if (when.O is not RSymbol { Name: "immediate" or "on_blocking" or "never" })
                    throw Err(CArgumentError, "unknown mask signature");
            ThreadObj.Current.PushMask(kinds);
            return Nil;
        });
        D0(Sing(prim), "pop_interrupt_mask", s =>
        {
            ThreadObj.Current.PopMask();
            return Nil;
        });
        D0(Sing(prim), "check_interrupts", s =>
        {
            ThreadObj.Current.Check(false);
            return Nil;
        });

        DA(CKernel, "sleep", 0, 1, (s, b, a) =>
        {
            var clock = Stopwatch.StartNew();
            ThreadObj.Current.Sleep(a.Length == 0 || a[0].IsNil ? ThreadObj.Never : ThreadObj.In(Interval(a[0])), false);
            return (long)Math.Round(clock.Elapsed.TotalSeconds);
        });

        _ = ThreadObj.Current; // the main thread
    }

    static List<RubyFrame> FramesOf(ThreadObj t, string method)
    {
        var frames = t.Frames() ?? [];
        // in the current thread, this very call is the first
        return t == ThreadObj.Current && frames.Count > 0 ? [frames[0] with { Label = "Thread#" + method }, .. frames] : frames;
    }

    /// <summary>Thread#raise</summary>
    static Value RaiseIn(ThreadObj t, Value[] a)
    {
        if (t.Ended)
            return Nil;
        // unlike Kernel#raise, does not raise $! again
        if (a.Length == 0)
            a = [CRuntimeError, V("")];
        if (t == ThreadObj.Current && !t.HasMask)
            throw ToRaise(a);
        var e = ErrorToRaise(a, out bool noCause);
        if (!noCause)
            SetCause(e);
        if (t == ThreadObj.Current && t.Lets(e))
            throw Raise(e);
        t.Interrupt(e);
        return Nil;
    }

    static Value KillThread(ThreadObj t)
    {
        if (t == ThreadObj.Main && !t.Ended)
            throw Exit(0, "exit");
        t.Kill();
        return t;
    }
}
