using System.Runtime.CompilerServices;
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

    /// <summary>The name of the method, also for a block in it. Null in Init_x.</summary>
    internal readonly string Method;

    /// <summary>What $! was when C was called.</summary>
    internal readonly Value ErrorBefore = SaveError();

    /// <summary>
    /// The error that C sees: one of this call, or of the C code that called the Ruby code that called this. Otherwise nil, also in a rescue of a Ruby caller.
    /// </summary>
    internal Value Error;

    /// <summary>The method that this is or is written in, for super. Null in Init_x.</summary>
    internal Code Home;

    /// <summary>The receiver of the method. 0 in Init_x and in a block.</summary>
    internal long Self;

    /// <summary>The last argument is a Hash of keywords.</summary>
    internal bool Named;

    /// <summary>Another thread wanted something of this one while C waited without the lock, and C goes on without a look at it.</summary>
    internal bool Unnoticed;

    MatchCell cell;

    /// <summary>
    /// The $~ and $_ that C sees and that the methods in C# which it calls set: those of the Ruby method that called C. If that one does not use them, nor
    /// anybody else can see them.
    /// </summary>
    internal MatchCell Cell
    {
        get => cell ??= new();
        set => cell = value;
    }

    CallFrame(Proc block, CBlock running, string method)
    {
        (Block, Running, Method) = (block, running, method);
        Error = outer != null && outer.Error.O == ErrorBefore.O ? ErrorBefore : Nil;
    }

    internal static CallFrame Current => current;

    internal static void Enter(Proc block, string method, CBlock running = null) => current = new CallFrame(block, running, method);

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
sealed class CMethod(ExtensionCode code, nint function, int arity, string name) : MN
{
    /// <summary>The function has other arguments or another result than the arity says.</summary>
    internal bool Cast;

    /// <summary>It can set $~ and $_ of its caller.</summary>
    internal CMethod Marked()
    {
        UsesMatch = TakesCell = true;
        return this;
    }

    public override Value RawN(Value s, Proc b, Value[] a)
    {
        bool named = false;
        if (a.Length > 0 && a[^1].O is RHash { IsKw: true } keywords)
        {
            named = keywords.Count > 0;
            a = named ? [.. a[..^1], Plain(keywords)] : a[..^1];
        }
        if (arity >= 0 && a.Length != arity)
            throw ArgErr(a.Length, arity);
        return ((Extension)code).Call(function, arity, a, s, b, name, this, named);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        if (FiberStack.IsNeeded)
            await FiberStack.Enter();
        return CallN(s, b, a);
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
    readonly string method = CallFrame.Current.Method;

    /// <summary>For super: the method it is written in, and its receiver.</summary>
    internal readonly Code Home = CallFrame.Current.Home;
    internal readonly Value Receiver = CallFrame.Current.Running?.Receiver ?? (CallFrame.Current.Self == 0 ? Nil : Api.ToRuby(CallFrame.Current.Self));

    /// <summary>The $~ and $_ of the call that it is written in.</summary>
    internal readonly MatchCell Cell = CallFrame.Current.Cell;

    /// <summary>The thread whose rb_block_call it belongs to, while that runs.</summary>
    internal ThreadObj Iterates;

    // C may give the block away, and expects its data to live as long. If it is no VALUE at all, that is up to C
    readonly RBasic keep = Handles.PeekMaybe((ulong)data);

    public override Value RawN(Value s, Proc b, Value[] a)
    {
        GC.KeepAlive(keep);
        return ((Extension)code).CallBlock(function, data, a, b, outer, method, this);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        if (FiberStack.IsNeeded)
            await FiberStack.Enter();
        return CallN(s, b, a);
    }
}

// Calls of methods and blocks, exceptions
public static unsafe partial class Api
{
    static Value Call(long receiver, long id, Proc block, int n, long* arguments, bool keywords = false)
    {
        var (r, a, site) = (ToRuby(receiver), ToRuby(n, arguments), Id.At(id).Call);
        if (keywords)
            AsKeywords(a);
        Value v;
        using (new Outside())
            v = Un(Run(Look(site, r), r, block, a));
        Refresh(receiver);
        Refresh(n, arguments);
        return v;
    }

    /// <summary>Calls a method that C has looked up, with the $~ and $_ of C if it uses them.</summary>
    static Value Run(Code method, Value receiver, Proc block, Value[] a)
    {
        if (!NeedsCell(method))
            return RunHere(method, receiver, block, a);
        Value cell = CallFrame.Current.Cell;
        bool keep = UseCell(method, cell);
        var v = RunHere(method, receiver, block, a);
        if (keep)
            KeepMatch(cell);
        return v;
    }

    /// <summary>In a Fiber with a stack of its own, other Fibers can run while the method waits.</summary>
    static Value RunHere(Code method, Value receiver, Proc block, Value[] a) =>
        FiberStack.Current is { } own ? own.Finish(method.ACallN(receiver, block, a)) : method.CallN(receiver, block, a);

    public static long rb_funcallv_kw(long receiver, long id, int n, long a, int keywords) =>
        ToC(Call(receiver, id, null, n, (long*)a, keywords == PassKeywords ? CallFrame.Current.Named : keywords != 0));

    /// <summary>RB_PASS_CALLED_KEYWORDS</summary>
    const int PassKeywords = 2;

    public static int rb_keyword_given_p() => CallFrame.Current.Named ? 1 : 0;

    /// <summary>Like rb_funcallv_public, only public methods.</summary>
    public static long rb_funcall_with_block(long receiver, long id, int n, long a, long block)
    {
        var name = Id.At(id).Symbol;
        var given = ToRuby(block).O as Proc;
        if (ClassOf(ToRuby(receiver)).Find(name.Name) is { V: Vis.Public })
            return ToC(Call(receiver, id, given, n, (long*)a));
        long[] all = [ToC(name), .. new ReadOnlySpan<long>((long*)a, n)];
        fixed (long* p = all)
            return ToC(Call(receiver, Id.Of(RSymbol.Get("public_send")), given, all.Length, p));
    }

    /// <summary>Any call: with a block or nil, keywords as for rb_funcallv_kw, and only a public method if that is asked for.</summary>
    public static long boule_call(long receiver, long id, int n, long a, long block, int keywords, int onlyPublic)
    {
        var given = block == Qnil ? null : ToRuby(block).O as Proc ?? ToRuby(Invoke(block, "to_proc")).O as Proc;
        bool named = keywords == PassKeywords ? CallFrame.Current.Named : keywords != 0;
        var name = Id.At(id).Symbol;
        if (onlyPublic == 0 || ClassOf(ToRuby(receiver)).Find(name.Name) is { V: Vis.Public })
            return ToC(Call(receiver, id, given, n, (long*)a, named));
        long[] all = [ToC(name), .. new ReadOnlySpan<long>((long*)a, n)];
        fixed (long* p = all)
            return ToC(Call(receiver, Id.Of(RSymbol.Get("public_send")), given, all.Length, p, named));
    }

    public static long rb_call_super(int n, long arguments) => rb_call_super_kw(n, arguments, 0);

    public static long rb_call_super_kw(int n, long arguments, int keywords)
    {
        var frame = CallFrame.Current;
        if (frame.Home == null)
            throw Err(CRuntimeError, "super called outside of method");
        var (self, a) = (frame.Running?.Receiver ?? ToRuby(frame.Self), ToRuby(n, (long*)arguments));
        if (keywords == PassKeywords ? frame.Named : keywords != 0)
            AsKeywords(a);
        Value v;
        using (new Outside())
            v = Un(Run(SuperM(self, frame.Home), self, frame.Block, a));
        Refresh(n, (long*)arguments);
        return ToC(v);
    }

    /// <summary>Calls initialize, with the block of the method in C.</summary>
    public static void rb_obj_call_init(long o, int n, long a) => rb_obj_call_init_kw(o, n, a, 0);

    public static void rb_obj_call_init_kw(long o, int n, long a, int keywords) =>
        Call(o, Id.Of(RSymbol.Get("initialize")), CallFrame.Current.Block, n, (long*)a, keywords != 0);

    /// <summary>The last argument is a Hash with keywords.</summary>
    static void AsKeywords(Value[] a)
    {
        if (a.Length == 0)
            return;
        var all = new RHash { IsKw = true };
        using (new Outside()) // to_hash, and hash and eql? of the keys
            foreach (var (k, v) in ToHash(a[^1]).Items())
                all.Set(k, v);
        a[^1] = all;
    }

    /// <summary>A method that Boule has in any case.</summary>
    static long Invoke(long receiver, string method, params long[] arguments)
    {
        fixed (long* a = arguments)
            return ToC(Call(receiver, Id.Of(RSymbol.Get(method)), null, arguments.Length, a));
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

    /// <summary>With the arguments in an Array</summary>
    public static long rb_apply(long receiver, long id, long arguments)
    {
        var all = System.Array.ConvertAll(Array(arguments).ToArray(), ToC);
        fixed (long* a = all)
            return rb_funcallv(receiver, id, all.Length, (long)a);
    }

    public static long rb_funcallv_public(long receiver, long id, int n, long a)
    {
        var name = Id.At(id).Symbol;
        return ClassOf(ToRuby(receiver)).Find(name.Name) is { V: Vis.Public } ? rb_funcallv(receiver, id, n, a) : Invoke(receiver, "public_send", [ToC(name), .. new ReadOnlySpan<long>((long*)a, n)]);
    }

    /// <summary>What rb_check_funcall returns if there is no such method.</summary>
    const long Qundef = 0x24;

    public static long rb_check_funcall(long receiver, long id, int n, long a)
    {
        var (r, name) = (ToRuby(receiver), Id.At(id).Symbol.Name);
        bool calls,
            unsure = false; // only method_missing knows
        using (new Outside())
        {
            calls = AllowsConversion(r, name) != false;
            if (calls && ClassOf(r).Find(name) == null)
            {
                unsure = ClassOf(r).Find("respond_to_missing?") is not { } m || m.Owner == CKernel;
                calls = (unsure || Truthy(ClassOf(r).Find("respond_to_missing?").CallN(r, null, [RSymbol.Get(name), true])))
                    && ClassOf(r).Find("method_missing") is { } missing && missing.Owner != CBasic;
            }
        }
        if (!calls)
            return Qundef;
        try
        {
            return rb_funcallv(receiver, id, n, a);
        }
        catch (RubyError e) when (unsure && e.Exc.Class.Is(CNoMethodError))
        {
            return Qundef;
        }
    }

    public static int rb_respond_to(long v, long id) => rb_obj_respond_to(v, id, 0);

    public static int rb_obj_respond_to(long v, long id, int alsoPrivate)
    {
        var (o, name) = (ToRuby(v), Id.At(id).Symbol);
        using var _ = new Outside();
        if (ClassOf(o).Find("respond_to?") is not { } m || m.Owner == CKernel && ClassOf(o).Find(name.Name) is { V: Vis.Public })
            return ClassOf(o).Find(name.Name) is { Unimplemented: false } found && (alsoPrivate != 0 || found.V == Vis.Public) ? 1 : 0;
        return Truthy(m.CallN(o, null, alsoPrivate != 0 ? [name, true] : [name])) ? 1 : 0;
    }

    public static long rb_frame_this_func() => CallFrame.Current.Method is { } name ? Id.Of(RSymbol.Get(name)) : 0;

    /// <summary>The class or module that has the method, or 0 outside of one.</summary>
    public static long boule_frame_class() => CallFrame.Current is var f && (f.Home ?? f.Running?.Home) is { Owner: { } owner } ? ToC(owner) : 0;

    public static long rb_current_receiver() =>
        CallFrame.Current is var f && f.Self != 0 ? f.Self : f.Running != null ? ToC(f.Running.Receiver) : ToC(Main);

    public static void rb_error_arity(int given, int least, int most) =>
        throw ArgErr(given, least == most ? least : most < 0 ? $"{least}+" : $"{least}..{most}");

    public static long rb_require(long file) => Invoke(ToC(Main), "require", rb_str_new_cstr(file));

    /// <summary>A function that another extension exports, by the name that require takes. 0 if it is not loaded or has none.</summary>
    public static long rb_ext_resolve_symbol(long file, long name)
    {
        var found = ToRuby(Invoke(ToC(GvGet("$LOAD_PATH")), "resolve_feature_path", rb_str_new_cstr(file)));
        return found.O is RArray { Count: 2 } a && a.Get(1).O is RString path ? Extension.Symbol(path.ToString(), Text(name)) : 0;
    }

    public static int rb_block_given_p() => CallFrame.Current.Block != null ? 1 : 0;

    public static long rb_yield(long v) => rb_yield_values2(v == Qundef ? 0 : 1, (long)&v);

    public static long rb_yield_splat(long values) =>
        ToRuby(values).O is RArray a ? rb_yield_values2(a.Count, boule_ary_ptr(values)) : throw Err(CArgumentError, "not an array");

    public static long rb_yield_values2(int n, long arguments) => rb_yield_values_kw(n, arguments, 0);

    public static long rb_yield_values_kw(int n, long arguments, int keywords)
    {
        var block = CallFrame.Current.Block ?? throw Err(CLocalJump, "no block given");
        var a = ToRuby(n, (long*)arguments);
        if (keywords == PassKeywords ? CallFrame.Current.Named : keywords != 0)
            AsKeywords(a);
        Value v;
        using (new Outside())
            v = Un(FiberStack.Current is { } own ? own.Finish(block.ACallN(block.Self, null, a)) : block.CallN(block.Self, null, a));
        Refresh(n, (long*)arguments);
        return ToC(v);
    }

    // ---- blocks of C

    static CodeProc Block(CBlock block) => new() { C = block, Recv = Nil, Arity = -1 };

    public static long rb_block_call(long receiver, long id, int n, long a, long function, long data) => rb_block_call_kw(receiver, id, n, a, function, data, 0);

    public static long rb_block_call_kw(long receiver, long id, int n, long a, long function, long data, int keywords)
    {
        bool named = keywords == PassKeywords ? CallFrame.Current.Named : keywords != 0;
        if (function == 0) // then it gets the block of the method in C
            return ToC(Call(receiver, id, CallFrame.Current.Block, n, (long*)a, named));
        var block = new CBlock(Handles.Code, (nint)function, data) { Iterates = ThreadObj.Current };
        try
        {
            return ToC(Call(receiver, id, Block(block), n, (long*)a, named));
        }
        catch (Unwind e) when (e.Tag == block)
        {
            return ToC(e.V);
        }
        finally
        {
            block.Iterates = null;
        }
    }

    // ends the rb_block_call that the running block belongs to

    public static void rb_iter_break() => rb_iter_break_value(Qnil);

    public static void rb_iter_break_value(long v) =>
        throw (
            CallFrame.Current.Running is { Iterates: { } thread } block && thread == ThreadObj.Current
                ? new Unwind(block, ToRuby(v))
                : Err(CLocalJump, "unexpected break")
        );

    // ---- Procs

    public static long rb_obj_is_proc(long v) => Bool(ToRuby(v).O is Proc);

    public static long rb_block_proc() => ToC(ProcVal(CallFrame.Current.Block ?? throw Err(CArgumentError, "tried to create Proc object without a block")));

    /// <summary>C runs in this Fiber from its beginning, so it can only wait on a stack of its own.</summary>
    public static void boule_own_stack(long fiber)
    {
        FiberStack.Wanted = true;
        ((FiberObj)ToRuby(fiber).O).OfC = true;
    }

    /// <summary>A block that is written at the call becomes a lambda, a Proc given with & stays what it is.</summary>
    public static long rb_block_lambda()
    {
        var block = CallFrame.Current.Block ?? throw Err(CArgumentError, "tried to create Proc object without a block");
        if (!block.Known)
            block.Lambda = true;
        return ToC(ProcVal(block));
    }

    public static long rb_proc_new(long function, long data) => ToC(ProcVal(Block(new CBlock(Handles.Code, (nint)function, data))));

    public static long rb_proc_call_with_block(long proc, int n, long a, long block) =>
        ToC(Call(proc, Id.Of(RSymbol.Get("call")), ToRuby(block).O as Proc, n, (long*)a));

    public static long rb_proc_call(long proc, long all)
    {
        var a = Array(all);
        return rb_proc_call_with_block(proc, a.Count, boule_ary_ptr(all), Qnil);
    }

    public static long rb_catch(long tag, long function, long data) => rb_catch_obj(ToC(RSymbol.Get(Text(tag))), function, data);

    public static long rb_catch_obj(long tag, long function, long data) =>
        ToC(Call(ToC(CObject), Id.Of(RSymbol.Get("catch")), Block(new CBlock(Handles.Code, (nint)function, data)), 1, &tag));

    public static void rb_throw(long tag, long v) => rb_throw_obj(ToC(RSymbol.Get(Text(tag))), v);

    public static void rb_throw_obj(long tag, long v)
    {
        var a = stackalloc long[] { tag, v };
        Call(ToC(CObject), Id.Of(RSymbol.Get("throw")), null, 2, a);
    }
}
