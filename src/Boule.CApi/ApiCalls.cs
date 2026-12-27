using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

/// <summary>A call of a method or block that is written in C.</summary>
sealed class CallFrame
{
    [ThreadStatic]
    static CallFrame current;

    readonly CallFrame outer = current;
    List<object> kept;
    Dictionary<RArray, Elements> arrays;

    /// <summary>The block that the method got, or null. A block of C has that of the method it is written in, as a block of Ruby does.</summary>
    internal readonly Proc Block;

    /// <summary>The block of C that runs, or null for a method.</summary>
    internal readonly CBlock Running;

    CallFrame(Proc block, CBlock running) => (Block, Running) = (block, running);

    internal static CallFrame Current => current;

    internal static void Enter(Proc block, CBlock running = null) => current = new CallFrame(block, running);

    internal static void Exit() => current = current.outer;

    /// <summary>What C got for RARRAY_CONST_PTR: the VALUEs of an array and what they were made of.</summary>
    sealed class Elements
    {
        internal long[] Values = [];
        internal Value[] Made = [];
    }

    /// <summary>
    /// The address of an array's elements as VALUEs, until the call returns. Old code asks for it again for each element, so the memory is used again.
    /// What has changed in the array since then changes there, too.
    /// </summary>
    internal unsafe long* ElementsOf(RArray a)
    {
        arrays ??= new(ReferenceEqualityComparer.Instance);
        if (!arrays.TryGetValue(a, out var e))
            arrays[a] = e = new();
        int n = a.Count;
        if (n >= e.Values.Length)
        {
            if (e.Values.Length > 0)
                (kept ??= []).Add(e.Values); // C can still have its address
            int room = Math.Max(n + 1, e.Values.Length * 2);
            (e.Values, e.Made) = (GC.AllocateArray<long>(room, true), new Value[room]);
        }
        var (values, made) = (e.Values, e.Made);
        for (int i = 0; i < n; i++)
        {
            var v = a.Get(i);
            if (v.O == made[i].O && v.N == made[i].N && values[i] != 0)
                continue;
            (values[i], made[i]) = (Api.ToC(v), v);
        }
        return (long*)System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(values, 0);
    }
}

/// <summary>A method that is written in C.</summary>
sealed class CMethod(ExtensionCode code, nint function, int arity) : MN
{
    public override Value CallN(Value s, Proc b, Value[] a)
    {
        if (a.Length > 0 && a[^1].O is RHash { IsKw: true } keywords)
            a = keywords.Count == 0 ? a[..^1] : [.. a[..^1], Plain(keywords)];
        if (arity >= 0 && a.Length != arity)
            throw ArgErr(a.Length, arity);
        return ((Extension)code).Call(function, arity, a, s, b);
    }

    static RHash Plain(RHash keywords)
    {
        keywords.IsKw = false;
        return keywords;
    }
}

/// <summary>A block that is written in C.</summary>
sealed class CBlock(ExtensionCode code, nint function, long data) : MN
{
    readonly Proc outer = CallFrame.Current.Block;

    /// <summary>The thread whose rb_block_call it belongs to, while that runs.</summary>
    internal ThreadObj Iterates;

    // C may give the block away, and expects its data to live as long. If it is no VALUE at all, that is up to C
    readonly RBasic keep = Handles.PeekMaybe((ulong)data);

    public override Value CallN(Value s, Proc b, Value[] a)
    {
        GC.KeepAlive(keep);
        return ((Extension)code).CallBlock(function, data, a, b, outer, this);
    }
}

// Calls of methods and blocks, exceptions
public static unsafe partial class Api
{
    static Value Call(long receiver, long id, Proc block, int n, long* arguments)
    {
        var (r, a, site) = (ToRuby(receiver), ToRuby(n, arguments), Id.At(id).Call);
        Value v;
        using (new Outside())
            v = Un(Look(site, r).CallN(r, block, a));
        Refresh(receiver);
        Refresh(n, arguments);
        return v;
    }

    /// <summary>Ruby code may have frozen the object or given it another encoding or a singleton class, which macros of C read in the slot.</summary>
    static void Refresh(long v)
    {
        if (IsObject(v))
            Handles.Refresh((byte*)v);
    }

    static void Refresh(int n, long* a)
    {
        for (int i = 0; i < n; i++)
            Refresh(a[i]);
    }

    public static long rb_funcallv(long receiver, long id, int n, long a) => ToC(Call(receiver, id, null, n, (long*)a));

    public static int rb_block_given_p() => CallFrame.Current.Block != null ? 1 : 0;

    public static long rb_yield(long v) => rb_yield_values2(1, (long)&v);

    public static long rb_yield_values2(int n, long arguments)
    {
        var block = CallFrame.Current.Block ?? throw Err(CLocalJump, "no block given");
        var a = ToRuby(n, (long*)arguments);
        Value v;
        using (new Outside())
            v = Un(block.CallN(Nil, null, a));
        Refresh(n, (long*)arguments);
        return ToC(v);
    }

    // ---- blocks of C

    /// <summary>rb_iter_break: ends the rb_block_call that the running block belongs to.</summary>
    sealed class IterationEnd(CBlock block, Value result) : Exception
    {
        internal readonly CBlock Block = block;
        internal readonly Value Result = result;
    }

    static CodeProc Block(CBlock block) => new() { C = block, Recv = Nil, Arity = -1 };

    public static long rb_block_call(long receiver, long id, int n, long a, long function, long data)
    {
        if (function == 0)
            return rb_funcallv(receiver, id, n, a);
        var block = new CBlock(Handles.Code, (nint)function, data) { Iterates = ThreadObj.Current };
        try
        {
            return ToC(Call(receiver, id, Block(block), n, (long*)a));
        }
        catch (IterationEnd e) when (e.Block == block)
        {
            return ToC(e.Result);
        }
        finally
        {
            block.Iterates = null;
        }
    }

    public static void rb_iter_break() => rb_iter_break_value(Qnil);

    public static void rb_iter_break_value(long v) =>
        throw (
            CallFrame.Current.Running is { Iterates: { } thread } block && thread == ThreadObj.Current
                ? new IterationEnd(block, ToRuby(v))
                : Err(CLocalJump, "unexpected break")
        );

    public static long rb_catch(long tag, long function, long data) => rb_catch_obj(ToC(RSymbol.Get(Text(tag))), function, data);

    public static long rb_catch_obj(long tag, long function, long data) =>
        ToC(Call(ToC(CObject), Id.Of(RSymbol.Get("catch")), Block(new CBlock(Handles.Code, (nint)function, data)), 1, &tag));

    public static void rb_throw(long tag, long v) => rb_throw_obj(ToC(RSymbol.Get(Text(tag))), v);

    public static void rb_throw_obj(long tag, long v)
    {
        var a = stackalloc long[] { tag, v };
        Call(ToC(CObject), Id.Of(RSymbol.Get("throw")), null, 2, a);
    }

    // ---- exceptions. One of Ruby is one of .NET, and passes the functions of C, which are IL as well

    static readonly Site initialize = new("initialize", true, false, false);

    public static long rb_exc_new_str(long c, long message)
    {
        var (k, s) = (Module(c), String(message));
        Value e;
        using (new Outside())
        {
            e = Alloc(k);
            Un(Look(initialize, e).CallN(e, null, [s]));
        }
        return ToC(e);
    }

    public static void rb_exc_raise(long e) =>
        throw (ToRuby(e).O is RObject o && o.Class.Is(CException) ? new RubyError(o) : Err(CTypeError, "exception class/object expected"));
}
