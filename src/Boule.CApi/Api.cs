using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

/// <summary>
/// The functions of CRuby's C API, by their names in C. c/boule.c has the rest. Extensions call them; nothing else should. A function that can run
/// Ruby code does so inside a <see cref="Outside"/>. Rilica finds them by name and type, and knows only the types of the machine: a VALUE, an ID and
/// any pointer is a long here, in C an address or unsigned.
/// </summary>
public static unsafe partial class Api
{
    const long Qfalse = 0,
        Qnil = 4,
        Qtrue = 0x14;

    // ---- VALUEs

    [MethodImpl(256)]
    internal static long ToC(Value v) => v.O == null && v.N is >= -1L << 62 and < 1L << 62 ? v.N << 1 | 1 : ToCSlow(v);

    static long ToCSlow(Value v)
    {
        if (v.O == null)
            return ToC(new RBig(v.N));
        if (v.IsFlo)
            return Layout.TryFlonum(v.D, out ulong flonum) ? (long)flonum : ToC(new BoxedFloat(v.D));
        if (v.IsNil)
            return Qnil;
        if (v.O == FalseO)
            return Qfalse;
        if (v.O == TrueO)
            return Qtrue;
        if (v.O is RSymbol s)
            return Id.Of(s) << 8 | 0xc;
        return ToC(v.O);
    }

    internal static long ToC(RBasic o) => (long)Handles.Of(o);

    [MethodImpl(256)]
    internal static Value ToRuby(long v)
    {
        if ((v & 1) != 0)
            return v >> 1;
        if (!IsObject(v))
            return ToRubySlow((ulong)v);
        var o = Peek(v);
        return o is RBig or BoxedFloat ? Number(o) : o;
    }

    static Value Number(RBasic o) => o is BoxedFloat f ? f.D : Big(((RBig)o).V);

    static Value ToRubySlow(ulong v) =>
        v switch
        {
            Qfalse => false,
            Qnil => Nil,
            Qtrue => true,
            _ when (v & 0xff) == 0xc => Id.At((long)(v >> 8)).Symbol,
            _ when (v & 3) == 2 => Layout.Flonum(v),
            _ => throw new InvalidOperationException($"a C extension passed 0x{v:x}, which is no VALUE"),
        };

    static Value[] ToRuby(int n, long* a)
    {
        if (n == 0)
            return [];
        var all = new Value[n];
        for (int i = 0; i < n; i++)
            all[i] = ToRuby(a[i]);
        return all;
    }

    static bool IsObject(long v) => Layout.IsObject((ulong)v);

    static RBasic Peek(long v) => Handles.Object((ulong)v);

    static long Bool(bool b) => b ? Qtrue : Qfalse;

    static string Text(long p) => Marshal.PtrToStringUTF8((nint)p);

    /// <summary>C calls something that can run Ruby code, until this is disposed. No VALUE may be converted meanwhile: another thread can be in C.</summary>
    readonly ref struct Outside
    {
        public Outside() => Handles.Leave();

        public void Dispose() => Handles.Return();
    }

    // ---- types

    static readonly string[] types =
    [
        "", "Object", "Class", "Module", "Float", "String", "Regexp", "Array", "Hash", "Struct", "Integer", "File", "Data", "MatchData", "Complex", "Rational",
        "", "nil", "true", "false", "Symbol", "Integer",
    ];

    static RubyError WrongType(long v, string expected) =>
        Err(CTypeError, $"wrong argument type {Named(ToRuby(v))} (expected {expected})");

    public static void rb_unexpected_type(long v, int type) =>
        throw (type > 0 && type < types.Length && types[type] != "" ? WrongType(v, types[type]) : Err(CTypeError, $"unknown type 0x{type:x}"));

    public static void rb_check_type(long v, int type)
    {
        if (Layout.TypeOf((ulong)v) != type)
            rb_unexpected_type(v, type);
    }

    static T To<T>(long v, string name)
        where T : RBasic => (IsObject(v) ? Peek(v) as T : null) ?? throw WrongType(v, name);

    static RClass Module(long v) => (IsObject(v) ? Peek(v) as RClass : null) ?? throw Err(CTypeError, "class or module required");

    static RArray Array(long v) => To<RArray>(v, "Array");

    static RString String(long v) => To<RString>(v, "String");

    /// <summary>One that may be changed.</summary>
    static T Writable<T>(T o)
        where T : RBasic
    {
        Fz(o);
        return o;
    }

    // ---- numbers

    public static long rb_num2long(long v)
    {
        if ((v & 1) != 0)
            return v >> 1;
        var n = ToRuby(v);
        using var _ = new Outside();
        return ToLong(n);
    }

    /// <summary>Takes negative numbers as well, like CRuby.</summary>
    public static long rb_num2ulong(long v)
    {
        if ((v & 1) != 0)
            return v >> 1;
        var n = ToRuby(v);
        using var _ = new Outside();
        if (n.IsFlo && !(n.D < 18446744073709551616.0 && n.D > -9223372036854775809.0))
            throw OutOfRange(n.D, "integer");
        if (n.IsNil)
            throw Err(CTypeError, "no implicit conversion of nil into Integer");
        var i = ToInteger(n);
        if (i.O == null)
            return i.N;
        var big = ((RBig)i.O).V;
        if (big < long.MinValue)
            throw Err(CRangeError, "bignum out of range of unsigned long");
        return big <= ulong.MaxValue ? (long)(ulong)big : throw Err(CRangeError, "bignum too big to convert into 'unsigned long'");
    }

    /// <summary>The same as rb_num2long, but CRuby has other words for what goes wrong.</summary>
    public static long rb_num2ll(long v)
    {
        if ((v & 1) != 0)
            return v >> 1;
        var n = ToRuby(v);
        if (n.IsFlo && !(Math.Abs(n.D) < 9.2233720368547758e18))
            throw OutOfRange(n.D, "long long");
        if (n.IsNil || n.O is RString || v is Qtrue or Qfalse)
            throw Err(CTypeError, $"no implicit conversion from {(n.IsNil ? "nil" : n.O is RString ? "string" : "boolean")}");
        using var _ = new Outside();
        var i = ToInteger(n);
        return i.O == null ? i.N : throw Err(CRangeError, "bignum too big to convert into 'long long'");
    }

    public static double rb_num2dbl(long v)
    {
        var n = ToRuby(v);
        using var _ = new Outside();
        return ToDouble(n);
    }

    public static double rb_float_value(long v) => ToRuby(v).D;

    public static long rb_float_new(double d) => ToC(d);

    public static long rb_float_new_in_heap(double d) => ToC(d);

    public static long rb_num2int(long v)
    {
        long n = rb_num2long(v);
        return n == (int)n ? n : throw Err(CRangeError, $"integer {n} too {(n < 0 ? "small" : "big")} to convert to 'int'");
    }

    public static long rb_int2big(long n) => ToC(new RBig(n));

    public static long rb_uint2big(long n) => ToC(new RBig((ulong)n));

    public static long rb_int2inum(long n) => ToC(n);

    public static long rb_uint2inum(long n) => ToC(Big((ulong)n));

    public static long rb_ll2inum(long n) => ToC(n);

    public static long rb_ull2inum(long n) => ToC(Big((ulong)n));

    public static void rb_out_of_int(long n) => throw Err(CRangeError, $"integer {n} too {(n < 0 ? "small" : "big")} to convert to 'int'");

    // ---- names

    public static long rb_intern2(long name, long length) => Id.Of(RSymbol.Get(System.Text.Encoding.UTF8.GetString((byte*)name, checked((int)length))));

    public static long rb_id2name(long id) => (long)Id.At(id).Bytes;

    public static long rb_id2sym(long id) => ToC(Id.At(id).Symbol);

    public static long rb_id2str(long id) => ToC(new RString(Id.At(id).Symbol.Name) { Frozen = true });

    public static long rb_sym2id(long v) => ToRuby(v).O is RSymbol s ? Id.Of(s) : throw WrongType(v, "Symbol");

    // ---- memory

    public static long ruby_xmalloc(long size) => NativeMemoryUse.Allocate(Size(size));

    public static long ruby_xmalloc2(long n, long size) => NativeMemoryUse.Allocate(Size(n, size));

    public static long ruby_xcalloc(long n, long size) => NativeMemoryUse.AllocateZeroed(Size(n, size));

    public static long ruby_xrealloc(long p, long size) => NativeMemoryUse.Resize((nint)p, Size(size));

    public static long ruby_xrealloc2(long p, long n, long size) => NativeMemoryUse.Resize((nint)p, Size(n, size));

    public static void ruby_xfree(long p) => NativeMemoryUse.Free((nint)p);

    public static long ruby_strdup(long p)
    {
        var from = MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)p);
        long to = NativeMemoryUse.Allocate((nuint)from.Length + 1);
        new Span<byte>((void*)p, from.Length + 1).CopyTo(new((void*)to, from.Length + 1));
        return to;
    }

    public static void ruby_malloc_size_overflow(long n, long size) =>
        throw Err(CArgumentError, $"malloc: possible integer overflow ({(ulong)n}*{(ulong)size})");

    /// <summary>For ALLOCV: freed at the latest when nothing refers to the VALUE that goes to `holder`.</summary>
    public static long rb_alloc_tmp_buffer_with_count(long holder, long size, long count)
    {
        long memory = ruby_xmalloc(size);
        var slot = Handles.Of(new DataObject(CObject) { Free = -1 });
        Layout.SetData(slot, 1, (nint)memory);
        *(long*)holder = (long)slot;
        return memory;
    }

    public static long rb_alloc_tmp_buffer(long holder, long size) => rb_alloc_tmp_buffer_with_count(holder, Size(size) == 0 ? 1 : size, 0);

    public static void rb_free_tmp_buffer(long holder)
    {
        long v = *(long*)holder;
        *(long*)holder = 0;
        if (v == 0)
            return;
        ruby_xfree(Layout.DataOf((byte*)v));
        Layout.SetData((byte*)v, 1, 0);
    }

    static nuint Size(long size) => size >= 0 ? (nuint)size : throw Err(CNoMem, "failed to allocate memory");

    static nuint Size(long n, long size)
    {
        if (Math.BigMul((ulong)n, (ulong)size, out ulong all) != 0)
            throw Err(CArgumentError, $"integer overflow: {(ulong)n} * {(ulong)size} > {ulong.MaxValue}");
        return Size((long)all);
    }

    // ---- lifetime

    public static void rb_gc_mark(long v) => Handles.Mark((ulong)v);

    public static void rb_gc_mark_movable(long v) => Handles.Mark((ulong)v);

    public static void rb_gc_mark_maybe(long v) => Handles.MarkMaybe((ulong)v);

    /// <summary>Nothing moves.</summary>
    public static long rb_gc_location(long v) => v;

    public static void rb_gc_writebarrier(long a, long b) { }

    public static void rb_gc_writebarrier_unprotect(long v) { }

    public static void rb_gc_register_address(long variable) => Handles.AddVariable((nint)variable);

    public static void rb_global_variable(long variable) => Handles.AddVariable((nint)variable);

    public static void rb_gc_unregister_address(long variable) => Handles.RemoveVariable((nint)variable);

    public static void rb_gc_register_mark_object(long v)
    {
        if (IsObject(v))
            Handles.KeepForever(Peek(v));
    }

    public static void boule_leave() => Handles.Leave();

    public static void boule_return() => Handles.Return();
}

/// <summary>A name as C has it: a number.</summary>
sealed unsafe class Id
{
    /// <summary>C writes the name of an operator with one character as that character.</summary>
    const long First = 1000;

    static readonly List<Id> all = [];
    static readonly Dictionary<RSymbol, long> numbers = [];

    internal readonly RSymbol Symbol;
    internal readonly IvSite Variable;
    internal readonly Site Call;

    /// <summary>The name with a zero at its end, for as long as the program runs.</summary>
    internal readonly byte* Bytes;

    Id(RSymbol symbol)
    {
        Symbol = symbol;
        Variable = new IvSite(symbol.Name);
        Call = new Site(symbol.Name, true, false, false);
        Bytes = (byte*)Marshal.StringToCoTaskMemUTF8(symbol.Name);
    }

    // Only the thread that has the lock of the extensions comes here

    internal static long Of(RSymbol s)
    {
        if (numbers.TryGetValue(s, out long n))
            return n;
        if (s.Name is [var c] && "+-*/%<>!~^&|`".Contains(c))
            return c;
        all.Add(new Id(s));
        return numbers[s] = First + all.Count - 1;
    }

    static readonly Id[] operators = new Id[128];

    internal static Id At(long n) =>
        n >= First && n - First < all.Count ? all[(int)(n - First)]
        : n is > 0 and < 128 ? operators[n] ??= new Id(RSymbol.Get(((char)n).ToString()))
        : throw new InvalidOperationException($"a C extension passed {n}, which is no ID");
}
