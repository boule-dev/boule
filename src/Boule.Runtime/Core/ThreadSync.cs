using static Boule.Runtime.RT;

namespace Boule.Runtime;

/// <summary>
/// A Thread::Mutex. It belongs to a Fiber, which RT.Context identifies. A thread that has to wait stands in line until it has
/// the Mutex, and unlock wakes the first; one that comes at the right moment may still be faster.
/// </summary>
public sealed class MutexObj(RClass c) : RObject(c)
{
    int owner; // 0 if it is free
    volatile ThreadObj holder; // the thread of the owner
    volatile int waiting;
    readonly List<IWaits> line = []; // lock it

    /// <summary>Those that wait get it in the order in which they came. Nobody is faster.</summary>
    internal bool InOrder { get; init; }

    internal bool Awaited => waiting != 0;

    /// <summary>The next one that the same thread holds.</summary>
    MutexObj next;

    internal bool Locked => Volatile.Read(ref owner) != 0;

    internal bool IsHeldBy(ThreadObj thread) => holder == thread;

    internal bool Owned => Volatile.Read(ref owner) == Context;

    /// <summary>The Turns of something that Fibers write to, made when a Fiber needs it.</summary>
    internal static MutexObj OfTurns(ref MutexObj turns) =>
        Volatile.Read(ref turns) ?? Interlocked.CompareExchange(ref turns, new(RT.CMutex) { InOrder = true }, null) ?? turns;

    /// <summary>
    /// Waits, in a thread that has no scheduler, while a Fiber is in the middle of a write. If the Fiber is one of the same thread, it cannot go on
    /// meanwhile, so nothing waits for it. Those in line go first, as they can have older lines from the buffer, but not for ever.
    /// </summary>
    /// <param name="exit">Gives up the lock on writing, which the caller has.</param>
    /// <param name="enter">Takes it again.</param>
    internal static void AwaitTurn(MutexObj turns, Action exit, Action enter)
    {
        for (int turn = 0; !turns.Owned && WouldWait.Current == null && ThreadObj.Known is { Traps: false } me; turn++)
        {
            bool first = turns.IsAwaitedIn(me);
            if (!(turns.Locked ? !turns.IsHeldBy(me) : turns.Awaited && !first && turn < 100))
                return;
            exit();
            try
            {
                turns.Lock(first: first);
                turns.Unlock();
            }
            finally
            {
                enter();
            }
        }
    }

    internal bool TryLock() => TryLock(ThreadObj.Current);

    /// <param name="place">Where the caller is in the line, if it waits.</param>
    bool TryLock(ThreadObj me, IWaits place = null)
    {
        if (InOrder && waiting != 0)
            lock (line)
                if (IWaits.First(line) != place)
                    return false;
        if (Interlocked.CompareExchange(ref owner, Context, 0) != 0)
            return false;
        holder = me;
        (next, me.Held) = (me.Held, this);
        return true;
    }

    /// <param name="interruptible">Otherwise errors from Thread#raise wait until the thread has the Mutex.</param>
    /// <param name="first">Goes before all others that wait.</param>
    internal void Lock(bool interruptible = true, bool first = false)
    {
        var me = ThreadObj.Current;
        if (me.Traps) // the code that it interrupts could have it
            throw ThreadError("can't be called from trap context");
        if (TryLock(me) && !(interruptible && GivesWay(me, false)))
            return;
        if (Owned)
            throw ThreadError("deadlock; recursive locking");
        if (holder == me)
            throw ThreadError("deadlock; lock already owned by another fiber belonging to the same thread");
        StandInLine(me, first);
        bool got = false;
        try
        {
            while (!(got = TryLock(me, me) && !(interruptible && GivesWay(me, true))))
            {
                if (interruptible)
                    me.Check(true);
                me.Park(ThreadObj.Never, true);
            }
        }
        finally
        {
            Leave(me, got);
            FiberWaits.Tell();
        }
    }

    internal void StandInLine(IWaits who, bool first = false)
    {
        lock (line)
        {
            line.Insert(first ? 0 : line.Count, who);
            waiting = line.Count;
        }
    }

    void Leave(IWaits who, bool got)
    {
        lock (line)
        {
            line.Remove(who);
            waiting = line.Count;
            if (!got && !Locked) // it may have been its turn
                WakeFirst();
        }
    }

    /// <summary>Whether a Fiber of this thread waits. It cannot go on before the thread does.</summary>
    internal bool IsAwaitedIn(ThreadObj thread)
    {
        lock (line)
            return line.Exists(x => x.Thread == thread && !x.Gone);
    }

    /// <summary>Lock, for a Fiber with a scheduler. Then another Fiber of the thread may have the Mutex.</summary>
    /// <param name="place">Where it is in the line already.</param>
    internal async Task LockAsync(Value scheduler, bool interruptible = true, FiberWaits place = null)
    {
        var me = ThreadObj.Current;
        if (place == null)
        {
            if (me.Traps)
                throw ThreadError("can't be called from trap context");
            if (TryLock(me) && !(interruptible && GivesWay(me, false)))
                return;
            if (Owned)
                throw ThreadError("deadlock; recursive locking");
            StandInLine(place = new(scheduler, this, me.Fiber));
        }
        bool got = false;
        try
        {
            while (true)
            {
                place.Again();
                if (got = TryLock(me, place) && !(interruptible && GivesWay(me, true)))
                    break;
                await place.Block(Nil);
            }
        }
        finally
        {
            Leave(place, got);
            await FiberWaits.TellAsync();
        }
    }

    /// <summary>
    /// Another thread may have called Thread#raise while it held the Mutex, and code such as Timeout relies on it that the next one to get
    /// the Mutex has the error by then. So that one looks, without the Mutex, because the error leaves the method.
    /// </summary>
    /// <returns>Whether it has given the Mutex back, and has to try again.</returns>
    bool GivesWay(ThreadObj me, bool waited)
    {
        if (!me.Flagged)
            return false;
        Release(me);
        me.Check(waited);
        return true;
    }

    internal void Unlock()
    {
        if (!Locked)
            throw ThreadError("Attempt to unlock a mutex which is not locked");
        if (!Owned)
            throw ThreadError("Attempt to unlock a mutex which is locked by another thread/fiber");
        Release(ThreadObj.Current);
    }

    /// <summary>Unlocks it for a thread that holds it, whichever of its Fibers that is.</summary>
    internal void Release(ThreadObj me)
    {
        if (me.Held == this)
            me.Held = next;
        else
        {
            var m = me.Held;
            while (m.next != this)
                m = m.next;
            m.next = next;
        }
        next = null;
        holder = null;
        Interlocked.Exchange(ref owner, 0);
        if (waiting != 0)
        {
            lock (line)
                WakeFirst();
            FiberWaits.Tell();
        }
    }

    void WakeFirst()
    {
        IWaits.First(line)?.Unpark();
        waiting = line.Count;
    }

    /// <summary>Gives the Mutex away while the thread sleeps. False if the time was over.</summary>
    internal bool Sleep(long until)
    {
        Unlock();
        bool woken;
        try
        {
            woken = ThreadObj.Current.Sleep(until, until == ThreadObj.Never);
        }
        finally
        {
            Lock(false);
        }
        ThreadObj.Current.Check(true);
        return woken;
    }
}

public sealed class ConditionVariableObj(RClass c) : RObject(c)
{
    readonly List<IWaits> line = []; // lock it

    internal Value Wait(Value mutex, Value timeout)
    {
        var me = ThreadObj.Current;
        (me.Woken, me.KeepWoken) = (false, true);
        lock (line)
            line.Add(me);
        try
        {
            return Send(mutex, "sleep", timeout);
        }
        finally
        {
            me.KeepWoken = false;
            lock (line)
                line.Remove(me);
        }
    }

    /// <summary>The same for a Fiber with a scheduler.</summary>
    internal async Task<Value> WaitAsync(Value scheduler, Value mutex, Value timeout)
    {
        var waits = new FiberWaits(scheduler, this, ThreadObj.Current.Fiber) { Sleeps = true };
        lock (line)
            line.Add(waits);
        try
        {
            return await AskAsync(mutex, "sleep", timeout);
        }
        finally
        {
            lock (line)
                line.Remove(waits);
        }
    }

    internal void Signal()
    {
        lock (line)
            if (IWaits.First(line) is { } next)
            {
                next.Wake();
                line.RemoveAt(0);
            }
        FiberWaits.Tell();
    }

    internal void Broadcast()
    {
        lock (line)
        {
            foreach (var t in line)
                t.Wake();
            line.Clear();
        }
        FiberWaits.Tell();
    }
}

/// <summary>
/// A Thread::Queue, or a SizedQueue if it has a Max. Everything here needs the lock on it. FiberWaits.Tell has to follow what wakes others,
/// without the lock.
/// </summary>
public sealed class QueueObj(RClass c) : RObject(c)
{
    internal readonly Queue<Value> Items = new();
    internal readonly List<IWaits> Takers = [], // waiting for something to take
        Givers = []; // waiting for room
    internal long Max; // 0 before initialize
    internal bool Closed;

    internal static void WakeFirst(List<IWaits> line)
    {
        if (IWaits.First(line) is not { } next)
            return;
        next.Unpark();
        line.RemoveAt(0);
    }

    internal static void WakeAll(List<IWaits> line)
    {
        foreach (var t in line)
            t.Unpark();
        line.Clear();
    }

    /// <summary>
    /// Takes the lock. Whoever changed the queue may have called Thread#raise before, so this looks for that first, like MutexObj.GivesWay.
    /// Monitor.Exit has to follow.
    /// </summary>
    internal void Enter()
    {
        var me = ThreadObj.Current;
        while (true)
        {
            Monitor.Enter(this);
            if (!me.Flagged)
                return;
            Monitor.Exit(this);
            me.Check(false);
        }
    }

    /// <summary>Runs step, with the lock, until it returns true. False if the time is over before.</summary>
    /// <param name="line">Where to wait for another try. Whoever wakes a thread takes it out.</param>
    /// <param name="useful">Whether another thread in the line could go on, if this one gives up after it was woken.</param>
    internal bool Wait(List<IWaits> line, long until, Func<bool> step, Func<bool> useful)
    {
        var me = ThreadObj.Current;
        bool woken = false; // by somebody who took it out of the line, so that nobody else has been woken for this
        try
        {
            while (true)
            {
                Enter();
                try
                {
                    woken = false;
                    if (step())
                        return true;
                    if (ThreadObj.Over(until))
                        return false;
                    line.Add(me);
                }
                finally
                {
                    Monitor.Exit(this);
                    FiberWaits.Tell();
                }
                try
                {
                    me.Check(true);
                    me.Park(until, until == ThreadObj.Never);
                    me.Check(true);
                }
                finally
                {
                    lock (this)
                        woken = !line.Remove(me);
                }
            }
        }
        catch // not with a filter, which would run before the finally above
        {
            lock (this)
                if (woken && useful())
                    WakeFirst(line);
            FiberWaits.Tell();
            throw;
        }
    }

    /// <summary>The same for a Fiber with a scheduler, which gets the time limit as the program gave it.</summary>
    internal async Task<bool> WaitAsync(Value scheduler, List<IWaits> line, long until, Value timeout, Func<bool> step, Func<bool> useful)
    {
        var waits = new FiberWaits(scheduler, this, ThreadObj.Current.Fiber);
        bool woken = false;
        try
        {
            while (true)
            {
                Enter();
                try
                {
                    woken = false;
                    if (step())
                        return true;
                    if (ThreadObj.Over(until))
                        return false;
                    waits.Again();
                    line.Add(waits);
                }
                finally
                {
                    Monitor.Exit(this);
                    await FiberWaits.TellAsync();
                }
                try
                {
                    await waits.Block(timeout);
                }
                finally
                {
                    lock (this)
                        woken = !line.Remove(waits);
                }
            }
        }
        catch
        {
            lock (this)
                if (woken && useful())
                    WakeFirst(line);
            await FiberWaits.TellAsync();
            throw;
        }
    }
}

public static partial class RT
{
    internal static RClass CMutex;
    static RClass CClosedQueue;

    /// <summary>A class that is a constant of Thread and of Object.</summary>
    static RClass ThreadClass(string name, RClass super, Func<RClass, RBasic> allocate)
    {
        var c = new RClass("Thread::" + name, super) { Allocator = allocate };
        CThread.K[name] = c;
        CObject.K[name] = c;
        return c;
    }

    static void CannotCopy(RClass c)
    {
        Def(c, "initialize_copy", new Undef());
        D0(c, "marshal_dump", s => throw Err(CTypeError, $"can't dump {ClassOf(s).Real().Label}"));
    }

    static void BootThreadSync()
    {
        var c = CMutex = ThreadClass("Mutex", CObject, k => new MutexObj(k));
        static MutexObj M(Value v) => (MutexObj)v.O;
        D0(c, "lock", s =>
        {
            M(s).Lock();
            return s;
        });
        D0(c, "unlock", s =>
        {
            M(s).Unlock();
            return s;
        });
        D0(c, "try_lock", s => M(s).TryLock());
        D0(c, "locked?", s => M(s).Locked);
        D0(c, "owned?", s => M(s).Owned);
        DA(c, "sleep", 0, 1, (s, b, a) =>
        {
            var until = a.Length == 0 || a[0].IsNil ? ThreadObj.Never : ThreadObj.In(Interval(a[0]));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            return M(s).Sleep(until) ? (long)Math.Round(clock.Elapsed.TotalSeconds) : Nil;
        });

        c = ThreadClass("ConditionVariable", CObject, k => new ConditionVariableObj(k));
        CannotCopy(c);
        DA(c, "wait", 1, 2, (s, b, a) => ((ConditionVariableObj)s.O).Wait(a[0], a.Length > 1 ? a[1] : Nil));
        D0(c, "signal", s =>
        {
            ((ConditionVariableObj)s.O).Signal();
            return s;
        });
        D0(c, "broadcast", s =>
        {
            ((ConditionVariableObj)s.O).Broadcast();
            return s;
        });

        CClosedQueue = Cl("ClosedQueueError", CStopIteration);
        BootQueue();
    }

    static void BootQueue()
    {
        var c = ThreadClass("Queue", CObject, k => new QueueObj(k) { Max = long.MaxValue });
        var sized = ThreadClass("SizedQueue", c, k => new QueueObj(k));
        static QueueObj Q(Value v) =>
            v.O is QueueObj { Max: > 0 } q ? q : throw Err(CTypeError, $"{ClassOf(v).Real().Label} not initialized");
        static long Limit(Value v) =>
            ToLong(v) is > 0 and var max ? max : throw Err(CArgumentError, "queue size must be positive");
        CannotCopy(c);

        DA(c, "initialize", 0, 1, (s, b, a) =>
        {
            if (a.Length == 0)
                return s;
            var items =
                a[0].O as RArray
                ?? (Responds(a[0], "to_a") ? Send(a[0], "to_a").O as RArray : null)
                ?? throw Err(
                    CTypeError,
                    $"can't convert {ClassOf(a[0]).Real().Label} into Array"
                        + (
                            Responds(a[0], "to_a")
                                ? $" ({ClassOf(a[0]).Real().Label}#to_a gives {ClassOf(Send(a[0], "to_a")).Real().Label})"
                                : ""
                        )
                );
            var elements = items.ToArray();
            lock (s.O)
                foreach (var x in elements)
                    Q(s).Items.Enqueue(x);
            return s;
        });
        DA(sized, "initialize", 1, 1, (s, b, a) =>
        {
            ((QueueObj)s.O).Max = Limit(a[0]);
            return s;
        });
        D0(sized, "max", s => Q(s).Max);
        D1(sized, "max=", (s, a) =>
        {
            var q = Q(s);
            long max = Limit(a);
            lock (q)
            {
                if (max > q.Max)
                    QueueObj.WakeAll(q.Givers);
                q.Max = max;
            }
            FiberWaits.Tell();
            return a;
        });

        // Whether not to wait, until when to, and whether the limit is exactly 0. It can call to_f of the program, so not with a lock, and only once
        static (bool NonBlock, long Until, bool AtOnce) How(Value nonBlock, Value? limit)
        {
            if (Truthy(nonBlock) && limit is { IsNil: false })
                throw Err(CArgumentError, "can't set a timeout if non_block is enabled");
            if (limit is { IsNil: false, O: not RString } time)
                limit = DD(time);
            return (Truthy(nonBlock), Deadline(limit ?? Nil), limit is { IsFlo: true, D: 0 });
        }
        // False if it has to wait, until then. FiberWaits.Tell has to follow.
        static bool PopNow(Value s, Value[] a, Func<string, Value?> option, out Value taken, out long until)
        {
            if (a.Length > 1)
                throw ArgErr(a.Length, "0..1");
            (var nonBlock, until, _) = How(a.Length > 0 ? a[0] : false, option("timeout"));
            var q = Q(s);
            taken = Nil;
            q.Enter();
            try
            {
                if (nonBlock && q.Items.Count == 0) // also if it is closed
                    throw ThreadError("queue empty");
                return Take(q, ref taken);
            }
            finally
            {
                Monitor.Exit(q);
            }
        }
        static Value Pop(Value s, Value[] a, Func<string, Value?> option)
        {
            bool done = PopNow(s, a, option, out var taken, out long until);
            FiberWaits.Tell();
            if (done)
                return taken;
            var q = Q(s);
            Value found = Nil;
            q.Wait(q.Takers, until, () => Take(q, ref found), () => q.Items.Count > 0);
            return found;
        }
        static async Task<Value> PopAsync(Value scheduler, Value s, Value[] a, Func<string, Value?> option)
        {
            bool done = PopNow(s, a, option, out var taken, out long until);
            await FiberWaits.TellAsync();
            if (done)
                return taken;
            var q = Q(s);
            Value found = Nil;
            await q.WaitAsync(scheduler, q.Takers, until, option("timeout") ?? Nil, () => Take(q, ref found), () => q.Items.Count > 0);
            return found;
        }
        static bool Take(QueueObj q, ref Value taken)
        {
            if (!q.Items.TryDequeue(out var first))
                return q.Closed;
            taken = first;
            QueueObj.WakeFirst(q.Givers);
            return true;
        }
        // Null if it is full and there is no time to wait. False if it has to wait, until then
        static bool? PushNow(Value s, Value[] a, Func<string, Value?> option, out long until)
        {
            if (a.Length is < 1 or > 2)
                throw ArgErr(a.Length, "1..2");
            (var nonBlock, until, bool atOnce) = How(a.Length > 1 ? a[1] : false, option("timeout"));
            var q = Q(s);
            q.Enter();
            try
            {
                if (q.Items.Count >= q.Max) // also if it is closed
                {
                    if (nonBlock)
                        throw ThreadError("queue full");
                    if (atOnce)
                        return null;
                }
                return Give(q, a[0]);
            }
            finally
            {
                Monitor.Exit(q);
            }
        }
        static Value Push(Value s, Value[] a, Func<string, Value?> option)
        {
            var q = Q(s);
            var item = a.Length > 0 ? a[0] : Nil;
            bool? done = PushNow(s, a, option, out long until);
            FiberWaits.Tell();
            return done == true || done == false && q.Wait(q.Givers, until, () => Give(q, item), () => q.Items.Count < q.Max) ? s : Nil;
        }
        static async Task<Value> PushAsync(Value scheduler, Value s, Value[] a, Func<string, Value?> option)
        {
            var q = Q(s);
            var item = a.Length > 0 ? a[0] : Nil;
            bool? done = PushNow(s, a, option, out long until);
            await FiberWaits.TellAsync();
            return done == true
                || done == false && await q.WaitAsync(scheduler, q.Givers, until, option("timeout") ?? Nil, () => Give(q, item), () => q.Items.Count < q.Max)
                ? s
                : Nil;
        }
        static bool Give(QueueObj q, Value item)
        {
            if (q.Closed)
                throw Err(CClosedQueue, "queue closed");
            if (q.Items.Count >= q.Max)
                return false;
            q.Items.Enqueue(item);
            QueueObj.WakeFirst(q.Takers);
            return true;
        }
        // Each class has functions of its own, for backtraces
        DK(c, "pop", ["timeout"], (s, a, option) => Pop(s, a, option), async (scheduler, s, a, option) => await PopAsync(scheduler, s, a, option));
        DK(sized, "pop", ["timeout"], (s, a, option) => Pop(s, a, option), async (scheduler, s, a, option) => await PopAsync(scheduler, s, a, option));
        foreach (var with in new[] { c, sized })
            Also(with, "pop", "shift", "deq");
        foreach (var n in new[] { "push", "enq", "<<" })
        {
            DA(c, n, 1, 1, (s, b, a) =>
            {
                lock (s.O)
                    Give(Q(s), a[0]);
                FiberWaits.Tell();
                return s;
            });
            DK(sized, n, ["timeout"], Push, PushAsync);
        }

        static Value Close(Value s)
        {
            var q = Q(s);
            lock (q)
            {
                q.Closed = true;
                QueueObj.WakeAll(q.Takers);
                QueueObj.WakeAll(q.Givers);
            }
            FiberWaits.Tell();
            return s;
        }
        D0(c, "close", s => Close(s));
        D0(sized, "close", s => Close(s));
        D0(c, "closed?", s => Q(s).Closed);
        static Value Clear(Value s)
        {
            var q = Q(s);
            lock (q)
            {
                q.Items.Clear();
                QueueObj.WakeAll(q.Givers);
            }
            FiberWaits.Tell();
            return s;
        }
        D0(c, "clear", s => Clear(s));
        D0(sized, "clear", s => Clear(s));
        D0(c, "empty?", s => Q(s).Items.Count == 0);
        D0(c, "length", s => (long)Q(s).Items.Count);
        Also(c, "length", "size");
        static Value Waiting(Value s)
        {
            var q = Q(s);
            lock (q)
                return (long)(q.Takers.Count + q.Givers.Count);
        }
        D0(c, "num_waiting", s => Waiting(s));
        D0(sized, "num_waiting", s => Waiting(s));
        D0(c, "freeze", s => throw Err(CTypeError, $"cannot freeze {Inspect(s)}"));
    }
}
