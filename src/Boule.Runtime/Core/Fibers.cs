using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using static Boule.Runtime.RT;

namespace Boule.Runtime;

public struct FY(FiberObj f) : ICriticalNotifyCompletion
{
    public FY GetAwaiter() => this;

    public bool IsCompleted => false;

    public void OnCompleted(Action a) => f.Cont = a;

    public void UnsafeOnCompleted(Action a) => f.Cont = a;

    public Value GetResult() => f.X;
}

/// <summary>
///     A Fiber. Its body is an async method, which waits for an FY when it gives control to another Fiber. Someone below on the stack then
///     runs that one: the loop in Host, which belongs to the Fiber that called Host. That is the root Fiber of the thread, or one that resumes
///     another. All of them take part, as Fiber#transfer can go from any Fiber to any other.
/// </summary>
public sealed class FiberObj : RBasic
{
    internal Proc Body; // null for the root Fiber of a thread, which runs what is outside of any
    public Action Cont;
    public Value X; // what it gets when it goes on
    Value[] arguments; // the same for the first time
    Task<Value> t;
    public bool Done;
    FiberObj prev, // the one that resumed it, and gets control back
        resuming; // the one that it has resumed
    bool yielding; // it waits in Fiber.yield

    // While it is in Host:
    bool hosts,
        pinned; // it is there in a method that cannot wait, so nothing below it on the stack can go on
    FiberObj below; // the next one down the stack

    /// <summary>The $~ of a method around it belongs to this Fiber, too: for those that Enumerator#next makes.</summary>
    internal bool SharesMatch;

    /// <summary>Gets what the calls in the block of an assertion give, see PowerAssert.cs.</summary>
    internal Proc Recorder;

    /// <summary>What runs in it, the innermost last. Only while a debugger is loaded, see Debugger.cs.</summary>
    internal List<DebugFrame> Frames;

    /// <summary>Where the program last came to a call that may load the debugger.</summary>
    internal DebugFrame Stopping;

    /// <summary>The block of the assertion, until it starts.</summary>
    internal Proc Recorded;
    internal FiberObj Resumer => prev;
    internal int ResumedIn { get; private set; }
    bool Root => Body == null;
    bool Created => !Root && !begun;
    bool begun;

    // For the blocks that run here but come from a method that does not
    ConditionalWeakTable<MatchCell, MatchCell> cells;

    // Only the thread that runs this Fiber calls it.
    internal MatchCell CellFor(MatchCell cell) => (cells ??= new()).GetValue(cell, static _ => new());
    internal ThreadObj Thread; // the one that made it, and only that can run it
    readonly int context = NewContext();
    CatchFrame catches;
    RObject error;
    RunningPairs containers;

    public FiberObj(RClass c)
        : base(c) { }

    /// <summary>For Thread#[]</summary>
    internal ConcurrentDictionary<string, Value> Locals => locals ?? Interlocked.CompareExchange(ref locals, new(), null) ?? locals;
    ConcurrentDictionary<string, Value> locals;
    internal ConcurrentDictionary<string, Value> LocalsIfAny => locals;

    internal Value Local(string name) => locals is { } l && l.TryGetValue(name, out var v) ? v : RT.Nil;

    internal bool Blocking;

    /// <summary>From rb_fiber_new.</summary>
    internal bool OfC;

    /// <summary>For Fiber[]. A new Fiber or Thread gets a copy, which is only made when one of them changes it.</summary>
    internal RHash Storage;
    bool sharesStorage;

    internal void InheritStorage(FiberObj from)
    {
        if (from.Storage != null)
            (Storage, sharesStorage, from.sharesStorage) = (from.Storage, true, true);
    }

    /// <param name="own">Nobody else has it.</param>
    internal void SetStorage(RHash own) => (Storage, sharesStorage) = (own, false);

    internal RHash StorageToChange()
    {
        if (Storage == null || sharesStorage)
        {
            var own = new RHash();
            if (Storage != null)
                foreach (var (k, v) in Storage.Items())
                    own.Set(k, v);
            (Storage, sharesStorage) = (own, false);
        }
        return Storage;
    }

    /// <summary>The body, once the Fiber has yielded. Its callers in there are not on the stack then, see WaitingCallers.</summary>
    internal Task Suspended => t;

    /// <summary>The innermost method that a scheduler waits for.</summary>
    internal ScheduledCall Scheduled;

    /// <param name="above">How many other Fibers are on the stack above it.</param>
    /// <param name="place">Where that .NET thread waits, or null if it is this one.</param>
    internal bool IsOnStack(out int above, out Turn place)
    {
        (above, place) = (0, null);
        if (!hosts)
            return false;
        var on = stacks?.Hosts;
        if (on == FiberStack.Here)
            above = 1; // the current one
        for (var f = Thread.Host; f != this; f = f.below)
            if (f.stacks?.Hosts == on)
                (above, place) = (above + 1, place ?? f.stacks?.WaitsAt);
        if (on != FiberStack.Here)
            place ??= stacks?.WaitsAt;
        else
            place = null;
        return true;
    }

    /// <summary>For FiberStack. Most Fibers never have one.</summary>
    sealed class Stacks
    {
        internal FiberStack Own, // it is on this one, because of a call of C
            Last, // what it had before
            Hosts; // where Host runs, null for the stack of the thread
        internal Turn WaitsAt; // in Host, for a Fiber on another stack
        internal bool Wants; // it waits only to go on in a stack of its own
    }

    Stacks stacks;

    internal bool Current => CurFiber == this || CurFiber == null && ThreadObj.Current.Root == this;

    public override string ToString() =>
        AnyS(this)[..^1]
        + (Body != null && Backtrace.PlaceOf(Body) is { } place ? " " + place : "")
        + (
            Done ? " (terminated)"
            : Current ? " (resumed)"
            : Created ? " (created)"
            : resuming != null ? " (suspended by resuming)"
            : " (suspended)"
        )
        + ">";

    internal static FiberObj Of(Value v) =>
        (FiberObj)v.O is { Thread: not null } f ? f : throw Err(CFiberError, "uninitialized fiber");

    internal static FiberObj Now => CurFiber ?? ThreadObj.Current.Root;

    // What Fiber#resume, transfer, raise and kill, and Fiber.yield begin with. Each checks everything before it changes anything, and returns the
    // Fiber that runs next, which is the current one if there is nothing to wait for. pinned means that the caller cannot wait.

    internal FiberObj ToResume(FiberObj me, Value[] a, bool pinned)
    {
        CheckResume(me, pinned);
        Pass(a);
        Resuming(me);
        return this;
    }

    internal FiberObj ToTransfer(FiberObj me, Value[] a, bool pinned)
    {
        CheckTransfer(me, pinned);
        Pass(a);
        return this;
    }

    /// <summary>For the current one.</summary>
    internal FiberObj Yield(Value v, bool pinned)
    {
        var to = prev ?? throw Err(CFiberError, "attempt to yield on a not resumed fiber");
        to.CheckReach(pinned, "yield");
        yielding = true;
        prev = to.resuming = null;
        to.X = v;
        return Thread.Next = to;
    }

    /// <summary>Makes what this Fiber waits in raise an error.</summary>
    internal FiberObj ToRaise(FiberObj me, Value[] a, bool pinned)
    {
        var f = this;
        while (f.resuming != null)
            f = f.resuming;
        if (f.Created && !f.Done)
            throw Err(CFiberError, "cannot raise exception on unborn fiber");
        return f.Throwing(me, RT.ToRaise(a), pinned);
    }

    FiberObj Throwing(FiberObj me, Exception e, bool pinned)
    {
        if (this == me)
            throw e;
        if (yielding || Done)
        {
            CheckResume(me, pinned);
            Resuming(me);
        }
        else
            CheckTransfer(me, pinned);
        thrown = e;
        return this;
    }

    /// <summary>
    ///     Fiber#kill: runs the ensure blocks that the Fiber is in, and nothing else of it. Null if there is nothing to run. An ensure block
    ///     that yields goes on with the next one when it is resumed. If it has resumed another, that one gets an error, as in CRuby, and this one
    ///     ends when it gets control back.
    /// </summary>
    internal FiberObj ToKill(FiberObj me, out bool before, bool pinned)
    {
        before = killed;
        if (killed)
            return null;
        if (Created || Done)
        {
            killed = Done = true;
            return null;
        }
        if (this == me)
        {
            killed = true;
            throw Killing();
        }
        var f = this;
        while (f.resuming != null)
            f = f.resuming;
        if (f != me && f.Thread != me.Thread)
            throw Err(CFiberError, "fiber called across threads");
        killed = true;
        return f.Throwing(me, Err(CRuntimeError, ""), pinned);
    }

    /// <summary>The end of the root Fiber is that of its thread.</summary>
    Unwind Killing() => Root ? ThreadObj.Killing() : new Unwind(this, Nil);

    void CheckResume(FiberObj me, bool pinned)
    {
        if (Done)
            throw Err(CFiberError, "attempt to resume a terminated fiber");
        if (this == me)
            throw Err(CFiberError, "attempt to resume the current fiber");
        if (prev != null)
            throw Err(CFiberError, "attempt to resume a resumed fiber (double resume)");
        if (resuming != null)
            throw Err(CFiberError, "attempt to resume a resuming fiber");
        if (Thread != me.Thread)
            throw Err(CFiberError, "fiber called across threads");
        if (!yielding && !Created)
            throw Err(CFiberError, "attempt to resume a transferring fiber");
        CheckReach(pinned, "switch to this fiber");
    }

    void CheckTransfer(FiberObj me, bool pinned)
    {
        if (resuming != null)
            throw Err(CFiberError, "attempt to transfer to a resuming fiber");
        if (yielding)
            throw Err(CFiberError, "attempt to transfer to a yielding fiber");
        if (this == me)
            return;
        if (Thread != me.Thread)
            throw Err(CFiberError, "fiber called across threads");
        if (Done)
            throw Err(CFiberError, "dead fiber called");
        CheckReach(pinned, "switch to this fiber");
    }

    /// <summary>A Fiber that is on the stack can only go on once all above it have left the stack.</summary>
    void CheckReach(bool pinned, string what)
    {
        pinned = pinned && FiberStack.Current == null;
        if (hosts)
            for (var f = Thread.Host; f != this; f = f.below)
                pinned |= f.pinned;
        if (hosts && pinned)
            throw Err(CFiberError, $"can't {what} across a native (non-async) frame");
    }

    void Resuming(FiberObj me)
    {
        (prev, me.resuming, yielding) = (me, this, false);
        ResumedIn = Context;
    }

    void Pass(Value[] a)
    {
        if (Created)
        {
            arguments = a;
            return;
        }
        if (a is [.., { O: RHash { IsKw: true } last }])
            last.IsKw = false;
        X = Packed(a);
    }

    internal static Value Packed(Value[] a) =>
        a.Length == 0 ? Nil
        : a.Length == 1 ? a[0]
        : new RArray(a);

    Exception thrown; // for it to raise when it goes on
    bool ended; // that error ended another Fiber
    bool killed;

    static void TraceSwitch()
    {
        if (Traces(TraceEvents.fiber_switch))
            Trace(TraceEvents.fiber_switch, Nil, null, null, 0);
    }

    /// <summary>What the method returns that this Fiber waited in.</summary>
    internal Value GoOn()
    {
        TraceSwitch();
        if (killed)
        {
            (thrown, ended) = (null, false);
            throw Killing();
        }
        if (thrown is not { } e)
            return X;
        thrown = null;
        if (!ended)
            throw e;
        ended = false;
        if (e is RubyError { Exc: var error }) // here it goes on as an error of this one
        {
            SetCause(error);
            throw new RubyError(error, false); // e has the .NET frames of all Fibers that it went through, and copies them each time
        }
        ExceptionDispatchInfo.Throw(e);
        return default;
    }

    /// <summary>Gives control to another Fiber, for a method that cannot wait.</summary>
    internal static Value Switch(FiberObj me, FiberObj to)
    {
        if (to == me)
            return me.X;
        if (FiberStack.Current is { } own)
            own.SwitchTo(to);
        else
            me.Host(to, true);
        return me.GoOn();
    }

    /// <summary>The same for one that can.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static async Task<Value> SwitchAsync(FiberObj me, FiberObj to)
    {
        if (to == me)
            return me.X;
        // One that resumes another nearly always goes on when that yields, so it stays on the stack until something else happens
        if (me.Root || me.resuming == to)
            to = me.Host(to, me.Root);
        if (to != me)
        {
            me.Thread.Next = to;
            await new FY(me);
        }
        return me.GoOn();
    }

    /// <summary>
    ///     Runs other Fibers until this one can go on, and returns it. If one that is further down the stack goes on instead, it returns that,
    ///     and this Fiber has to wait. Not if it is pinned.
    /// </summary>
    FiberObj Host(FiberObj next, bool pinned)
    {
        var (current, ownContext, ownCatches, ownError, ownContainers) = (CurFiber, Context, Catches, CurError, Containers);
        var thread = Thread;
        hosts = true;
        this.pinned = pinned;
        below = thread.Host;
        thread.Host = this;
        if (FiberStack.Wanted)
            (stacks ??= new()).Hosts = FiberStack.Here;
        try
        {
            do
                next = FiberStack.Wanted ? next.Advance(this) : next.Step();
            while (!next.hosts);
            if (next != this && pinned)
                next = Stranded(next);
            return next;
        }
        finally
        {
            hosts = false;
            thread.Host = below;
            below = null;
            CurFiber = thread.Fiber = current;
            (Context, Catches, CurError, Containers) = (ownContext, ownCatches, ownError, ownContainers);
        }
    }

    // A Fiber ended, and the one that is next is below this one, which cannot leave the stack.
    FiberObj Stranded(FiberObj next)
    {
        ended = next.ended;
        thrown = next.thrown ?? Err(CFiberError, "can't return to the root fiber across a native (non-async) frame");
        (next.thrown, next.ended) = (null, false);
        resuming = null;
        return this;
    }

    /// <summary>The stack it is on because of a call of C, or null if it is on that of the thread.</summary>
    internal FiberStack Stack => stacks?.Own;

    /// <summary>It is about to wait, only to go on in a stack of its own.</summary>
    internal void WantStack() => (stacks ??= new()).Wants = true;

    /// <summary>Runs this Fiber until it gives control to another, which it returns.</summary>
    FiberObj Advance(FiberObj host)
    {
        if (stacks is { Wants: true })
        {
            stacks.Wants = false;
            stacks.Last = stacks.Own = FiberStack.For(this, stacks.Last);
        }
        if (Stack is not { } own)
            return Step();
        if (host != null)
            (host.stacks ??= new()).WaitsAt = own.Caller; // it can be older than the first scheduler
        var next = own.Step(out bool over);
        if (over)
            stacks.Own = null;
        return next;
    }

    /// <summary>Its thread is at the end.</summary>
    internal void Drop()
    {
        killed = true;
        Advance(null);
    }

    /// <summary>The same on this stack. The frame is where its backtrace ends.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal FiberObj Step()
    {
        CurFiber = Thread.Fiber = this;
        (Context, Catches, CurError, Containers) = (context, catches, error, containers);
        Value result = default;
        Exception e = null;
        try
        {
            if (!begun)
            {
                begun = true;
                TraceSwitch();
                var a = arguments;
                arguments = null;
                t = Body.ACallN(Body.Self, null, a);
            }
            else
            {
                var c = Cont;
                Cont = null;
                c();
            }
            if (!t.IsCompleted)
                return Thread.Next;
            result = t.GetAwaiter().GetResult();
        }
        catch (Unwind u) when (u.Tag == this) // Fiber#kill
        {
            result = Nil;
        }
        catch (Exception x)
        {
            e = x;
        }
        finally
        {
            (catches, error, containers) = (Catches, CurError, Containers);
        }
        Done = true;
        var to = prev;
        if (to != null)
            (prev, to.resuming) = (null, null);
        else
            for (to = Thread.Root; to.resuming != null;)
                to = to.resuming;
        (to.X, to.thrown, to.ended) = (result, e, e != null);
        return to;
    }
}

// Each has its own methods, because their class tells the backtrace what they are

[BuiltinFrame("Fiber#resume")]
sealed class FiberResume : MN
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        var me = FiberObj.Now;
        return FiberObj.Switch(me, FiberObj.Of(s).ToResume(me, a, true));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        var me = FiberObj.Now;
        return await FiberObj.SwitchAsync(me, FiberObj.Of(s).ToResume(me, a, false));
    }
}

[BuiltinFrame("Fiber#transfer")]
sealed class FiberTransfer : MN
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        var me = FiberObj.Now;
        return FiberObj.Switch(me, FiberObj.Of(s).ToTransfer(me, a, true));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        var me = FiberObj.Now;
        return await FiberObj.SwitchAsync(me, FiberObj.Of(s).ToTransfer(me, a, false));
    }
}

[BuiltinFrame("Fiber#raise")]
sealed class FiberRaise : MN
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        var me = FiberObj.Now;
        return FiberObj.Switch(me, FiberObj.Of(s).ToRaise(me, a, true));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        var me = FiberObj.Now;
        return await FiberObj.SwitchAsync(me, FiberObj.Of(s).ToRaise(me, a, false));
    }
}

[BuiltinFrame("Fiber#kill")]
sealed class FiberKill : MN
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        CheckNone(a);
        var me = FiberObj.Now;
        var to = FiberObj.Of(s).ToKill(me, out bool before, true);
        if (to != null)
            FiberObj.Switch(me, to);
        return before ? false : s;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        CheckNone(a);
        var me = FiberObj.Now;
        var to = FiberObj.Of(s).ToKill(me, out bool before, false);
        if (to != null)
            await FiberObj.SwitchAsync(me, to);
        return before ? false : s;
    }

    static void CheckNone(Value[] a)
    {
        if (a.Length > 0)
            throw ArgErr(a.Length, 0);
    }
}

[BuiltinFrame("Fiber.yield")]
public sealed class FiberYield : MN
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        FiberObj me = FiberObj.Now,
            to;
        try
        {
            to = me.Yield(FiberObj.Packed(a), true);
        }
        catch (RubyError) when (Backtrace.TooLargeToSuspend() is { } label)
        {
            throw Err(CFiberError, $"can't yield in '{label}', which is too large for that; divide it into smaller methods");
        }
        return FiberObj.Switch(me, to);
    }

    // Not with SwitchAsync, as each method that waits takes time
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        var f = FiberObj.Now;
        f.Yield(x, false);
        await new FY(f);
        return f.GoOn();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        var f = FiberObj.Now;
        f.Yield(FiberObj.Packed(a), false);
        await new FY(f);
        return f.GoOn();
    }
}

public static partial class RT
{
    static void BootFibers()
    {
        var own = Sing(CFiber);
        CFiber.Allocator = c => new FiberObj(c);
        static FiberObj F(Value v) => (FiberObj)v.O;
        static FiberObj Now() => CurFiber ?? ThreadObj.Current.Root;
        DN(CFiber, "initialize", (s, b, a) =>
        {
            PrepareForFibers();
            var options = Options(ref a);
            var f = F(s); // CRuby ignores other arguments, too
            f.Thread = ThreadObj.Current;
            f.Body = b ?? throw Err(CArgumentError, "tried to create Proc object without a block");
            Value storage = true;
            if (options != null)
                foreach (var (k, v) in options.Items())
                    if (k.O == RSymbol.Get("storage"))
                        storage = v;
                    else if (k.O == RSymbol.Get("blocking"))
                        f.Blocking = Truthy(v);
                    else if (k.O != RSymbol.Get("pool")) // of stacks in CRuby
                        throw Err(CArgumentError, $"unknown keyword: {Inspect(k)}");
            if (storage.O == TrueO)
                f.InheritStorage(Now());
            else
                SetStorage(f, storage);
            return s;
        });
        Def(own, "yield", new FiberYield());
        Def(CFiber, "resume", new FiberResume());
        Def(CFiber, "transfer", new FiberTransfer());
        Def(CFiber, "raise", new FiberRaise());
        Def(CFiber, "kill", new FiberKill { Arity = 0 });
        static List<RubyFrame> frames(FiberObj f, Value[] a) =>
            Slice(f.Thread == ThreadObj.Current || f.Suspended != null ? Backtrace.Of(f) : [], a, 0);
        DA(CFiber, "backtrace", 0, 2, (s, b, a) => frames(F(s), a) is { } l ? new RArray([.. l.Select(f => V(f.ToString()))]) : Nil);
        DA(CFiber, "backtrace_locations", 0, 2, (s, b, a) => frames(F(s), a) is { } l ? Locations(l) : Nil);
        D0(CFiber, "alive?", s => !F(s).Done);
        D0(CFiber, "to_s", s => V(s.O.ToString()));
        Also(CFiber, "to_s", "inspect");
        D0(own, "current", s => Now());

        D0(CFiber, "blocking?", s => F(s).Blocking || F(s).Body == null);
        D0(own, "blocking?", s => CurFiber is { Blocking: false } ? false : 1L);
        BootSchedulers(own);

        D1(Sing(CPrimitive), "shares_match", (s, a) =>
        {
            F(a).SharesMatch = true;
            return a;
        });
        D1(Sing(CPrimitive), "set_blocking", (s, a) =>
        {
            if (CurFiber is not { } f)
                return true;
            (bool before, f.Blocking) = (f.Blocking, Truthy(a));
            return before;
        });

        static RSymbol key(Value v) =>
            v.O as RSymbol ?? (TryStr(v) is { } s ? RSymbol.Of(s) : null) ?? throw Err(CTypeError, $"{Inspect(v)} is not a symbol nor a string");
        D1(own, "[]", (s, a) => key(a) is var k && Now().Storage is { } all && all.Try(k, out var v) ? v : Nil);
        DA(own, "[]=", 2, 2, (s, b, a) =>
        {
            var k = key(a[0]);
            if (a[1].IsNil)
                Now().StorageToChange().Del(k);
            else
                Now().StorageToChange().Set(k, a[1]);
            return a[1];
        });
        static FiberObj reachable(Value s) =>
            F(s).Current
                ? F(s)
                : throw Err(CArgumentError, "Fiber storage can only be accessed from the Fiber it belongs to");
        D0(CFiber, "storage", s => reachable(s).Storage is { } all ? DupV(all) : Nil);
        D1(CFiber, "storage=", (s, a) =>
        {
            if (Truthy(Send(CObject.K["Warning"], "[]", RSymbol.Get("experimental"))))
                Warn("Fiber#storage= is experimental and may be removed in the future!");
            SetStorage(reachable(s), a);
            return a;
        });
    }

    static void SetStorage(FiberObj f, Value storage)
    {
        if (storage.IsNil)
        {
            f.Storage = null;
            return;
        }
        if (storage.O is not RHash given)
            throw Err(CTypeError, "storage must be a hash");
        if (given.Frozen)
            throw Err(CFrozenError, "storage must not be frozen");
        var own = new RHash(); // the program may change its own
        foreach (var (k, v) in given.Items())
            if (k.O is RSymbol)
                own.Set(k, v);
            else
                throw Err(CTypeError, $"wrong argument type {ClassOf(k).Real().Label} (expected Symbol)");
        f.SetStorage(own);
    }
}
