using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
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

public sealed class FiberObj : RBasic
{
    internal Proc Body; // null for the root Fiber of a thread, which runs what is outside of any
    public Action Cont;
    public Value X;
    Task<Value> t;
    public bool Done,
        Running;
    FiberObj prev;

    /// <summary>The $~ of a method around it belongs to this Fiber, too: for those that Enumerator#next makes.</summary>
    internal bool SharesMatch;
    internal FiberObj Resumer => prev;
    internal int ResumedIn { get; private set; }

    // For the blocks that run here but come from a method that does not
    ConditionalWeakTable<MatchCell, MatchCell> cells;

    // Only the thread that runs this Fiber calls it.
    internal MatchCell CellFor(MatchCell cell) => (cells ??= new()).GetValue(cell, static _ => new());
    internal ThreadObj Thread; // the one that made it, and only that can run it
    readonly int context = NewContext();
    CatchFrame catches;
    RObject error;

    public FiberObj(RClass c)
        : base(c) { }

    /// <summary>For Thread#[]</summary>
    internal ConcurrentDictionary<string, Value> Locals => locals ?? Interlocked.CompareExchange(ref locals, new(), null) ?? locals;
    ConcurrentDictionary<string, Value> locals;

    internal Value Local(string name) => locals is { } l && l.TryGetValue(name, out var v) ? v : RT.Nil;

    internal bool Blocking;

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

    internal bool Root => Body == null;

    /// <summary>The body, once the Fiber has yielded. Its callers in there are not on the stack then, see WaitingCallers.</summary>
    internal Task Suspended => t;

    internal bool Current => CurFiber == this || CurFiber == null && ThreadObj.Current.Root == this;

    public override string ToString() =>
        AnyS(this)[..^1]
        + (Body != null && Backtrace.PlaceOf(Body) is { } place ? " " + place : "")
        + (
            Done ? " (terminated)"
            : Running || Root ? " (resumed)"
            : t == null ? " (created)"
            : " (suspended)"
        )
        + ">";

    /// <summary>Makes the Fiber.yield that this Fiber waits in raise an error.</summary>
    public Value Raise(Value[] a)
    {
        if (!Done && t == null && !Running && !Root)
            throw Err(CFiberError, "cannot raise exception on unborn fiber");
        var e = ToRaise(a);
        if (Current || Running) // then it is resuming the current one, where CRuby raises the error, too
            throw e;
        if (!Done)
            CheckResumable();
        thrown = e;
        return Resume([]);
    }

    /// <summary>
    ///     Fiber#kill: runs the ensure blocks that the Fiber is in, and nothing else of it. False if it was killed before, even if an
    ///     ensure block yielded since.
    /// </summary>
    internal bool Kill()
    {
        if (killed)
            return false;
        if (Done)
            return killed = true;
        if (Current || Running) // then the current one, which it resumed, ends too
        {
            killed = true;
            throw new Unwind(this, Nil);
        }
        CheckResumable();
        killed = true;
        if (t == null)
        {
            Done = true;
            return true;
        }
        thrown = new Unwind(this, Nil);
        Resume([]);
        return true;
    }

    void CheckResumable()
    {
        if (Done)
            throw Err(CFiberError, "attempt to resume a terminated fiber");
        if (Current)
            throw Err(CFiberError, "attempt to resume the current fiber");
        if (Thread != ThreadObj.Current)
            throw Err(CFiberError, "fiber called across threads");
        if (Running)
            throw Err(CFiberError, "attempt to resume a resumed fiber (double resume)");
        if (Root)
            throw Err(CFiberError, "attempt to resume a resuming fiber");
    }

    Exception thrown;
    bool killed;

    /// <summary>What Fiber.yield returns.</summary>
    internal Value Resumed()
    {
        if (thrown is not { } e)
            return X;
        thrown = null;
        throw e;
    }

    public Value Resume(Value[] a)
    {
        CheckResumable();
        if (t != null && a is [.., { O: RHash { IsKw: true } last }])
            last.IsKw = false; // what Fiber.yield returns
        Value v =
            a.Length == 0 ? Nil
            : a.Length == 1 ? a[0]
            : new RArray(a);
        prev = CurFiber;
        CurFiber = Thread.Fiber = this;
        var (outerContext, outerCatches, outerError, outerContainers) = (Context, Catches, CurError, Containers);
        ResumedIn = outerContext;
        (Context, Catches, CurError, Containers) = (context, catches, error, null); // it cannot stop inside an operation on containers
        Running = true;
        RObject raised = null;
        try
        {
            if (t == null)
                t = Body.ACallN(Body.Self, null, a);
            else
            {
                X = v;
                var c = Cont;
                Cont = null;
                c();
            }
            if (t.IsCompleted)
            {
                Done = true;
                return t.GetAwaiter().GetResult();
            }
            return X;
        }
        catch (Unwind e) when (e.Tag == this) // Fiber#kill
        {
            return Nil;
        }
        catch (RubyError e)
        {
            raised = e.Exc;
            throw;
        }
        finally
        {
            CurFiber = Thread.Fiber = prev;
            (catches, error) = (Catches, CurError);
            (Context, Catches, CurError, Containers) = (outerContext, outerCatches, outerError, outerContainers);
            Running = false;
            if (raised != null) // here it goes on as an error of the caller
                SetCause(raised);
        }
    }
}

public sealed class FiberYield : MN
{
    static Value A(Value[] a) =>
        a.Length == 0 ? Nil
        : a.Length == 1 ? a[0]
        : new RArray(a);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value CallN(Value s, Proc b, Value[] a) =>
        throw Err(
            CFiberError,
            CurFiber == null ? "can't yield from root fiber"
                : Backtrace.TooLargeToSuspend() is { } label ? $"can't yield in '{label}', which is too large for that; divide it into smaller methods"
                : "can't yield across a native (non-async) frame"
        );

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        var f = CurFiber ?? throw Err(CFiberError, "can't yield from root fiber");
        f.X = x;
        await new FY(f);
        return f.Resumed();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        var f = CurFiber ?? throw Err(CFiberError, "can't yield from root fiber");
        f.X = A(a);
        await new FY(f);
        return f.Resumed();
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
                    else
                        throw Err(CArgumentError, $"unknown keyword: {Inspect(k)}");
            if (storage.O == TrueO)
                f.InheritStorage(Now());
            else
                SetStorage(f, storage);
            return Nil;
        });
        Def(own, "yield", new FiberYield());
        Def(CFiber, "resume", new PassesOn((s, b, a) => F(s).Resume(a)));
        Def(CFiber, "raise", new RaiseMethod());
        D0(CFiber, "kill", s => F(s).Kill() ? s : false);
        D0(CFiber, "alive?", s => !F(s).Done);
        D0(CFiber, "to_s", s => V(s.O.ToString()));
        Also(CFiber, "to_s", "inspect");
        D0(own, "current", s => Now());

        // there is no Fiber::Scheduler, so nothing depends on this
        D0(CFiber, "blocking?", s => F(s).Blocking || F(s).Root);
        D0(own, "blocking?", s => CurFiber is { Blocking: false } ? false : 1L);
        D0(own, "scheduler", s => Nil);
        D0(own, "current_scheduler", s => Nil);

        D1(Sing((RClass)CObject.K["Primitive"].O), "shares_match", (s, a) =>
        {
            F(a).SharesMatch = true;
            return a;
        });
        D1(Sing((RClass)CObject.K["Primitive"].O), "set_blocking", (s, a) =>
        {
            if (CurFiber is not { } f)
                return true;
            (bool before, f.Blocking) = (f.Blocking, Truthy(a));
            return before;
        });

        static RSymbol key(Value v) =>
            v.O as RSymbol ?? (TryStr(v) is { } s ? RSymbol.Get(s.ToString()) : null) ?? throw Err(CTypeError, $"{Inspect(v)} is not a symbol nor a string");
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
