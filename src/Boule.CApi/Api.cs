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
    internal static long ToC(Value v) =>
        v.O == null && v.N is >= -1L << 62 and < 1L << 62 && (!OperatingSystem.IsWindows() || FitsInWindows(v.N)) ? v.N << 1 | 1 : ToCSlow(v);

    /// <summary>The headers of Ruby read a Fixnum as a `long`. That is short in machine code there, and so are the Fixnums.</summary>
    static bool FitsInWindows(long n) => n is >= int.MinValue / 2 and <= int.MaxValue / 2 || !NativeExtension.IsCode;

    static long ToCSlow(Value v)
    {
        if (v.O == null)
            return ToC(new RBig(v.N));
        if (v.IsFlo)
            return Layout.TryFlonum(v.D, out ulong flonum) ? (long)flonum : ToC(double.IsNaN(v.D) ? BoxedFloat.NaN(v.D) : new BoxedFloat(v.D));
        if (v.IsNil)
            return Qnil;
        if (v.O == FalseO)
            return Qfalse;
        if (v.O == TrueO)
            return Qtrue;
        if (v.O is RSymbol s)
            return ToC(s);
        return ToC(v.O);
    }

    /// <summary>A number like its ID, so that C can compare symbols.</summary>
    static long ToC(RSymbol s) => Id.Of(s) << 8 | 0xc;

    internal static long ToC(RBasic o) => (long)Handles.Of(o);

    [MethodImpl(256)]
    internal static Value ToRuby(long v)
    {
        if ((v & 1) != 0)
            return v >> 1;
        if (!IsObject(v))
            return ToRubySlow((ulong)v);
        var o = Peek(v);
        return o is RBig or BoxedFloat ? Unboxed(o) : o;
    }

    internal static Value Unboxed(RBasic o) => o is BoxedFloat f ? f.D : o is RBig b ? Big(b.V) : o;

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

        public void Dispose()
        {
            Handles.Return();
            Refresh(CallFrame.Current?.Self ?? 0);
        }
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
        if (Layout.TypeOf((ulong)v) != type || type == 12 && (*(ulong*)v & Layout.TypedData) == Layout.TypedData) // as in Check_Type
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
        if (o.Frozen)
            using (new Outside()) // the message has what inspect says
                Fz(o);
        return o;
    }

    // ---- numbers

    public static c_long rb_num2long(long v)
    {
        if ((v & 1) != 0)
            return v >> 1;
        var n = ToRuby(v);
        using var _ = new Outside();
        return ToLong(n);
    }

    /// <summary>Takes negative numbers as well, like CRuby.</summary>
    public static c_long rb_num2ulong(long v)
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
        if (big < long.MinValue && big >= -(System.Numerics.BigInteger)ulong.MaxValue)
            throw Err(CRangeError, "bignum out of range of unsigned long");
        return big >= long.MinValue && big <= ulong.MaxValue ? (long)(ulong)(big & ulong.MaxValue) : throw Err(CRangeError, "bignum too big to convert into 'unsigned long'");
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

    /// <summary>The same as rb_num2ulong, but CRuby has other words for what goes wrong.</summary>
    public static long rb_num2ull(long v)
    {
        var n = ToRuby(v);
        if (n.IsFlo && !(n.D < 18446744073709551616.0 && n.D > -9223372036854775809.0))
            throw OutOfRange(n.D, "unsigned long long");
        return n.O is null or RBig ? Unsigned(Number(n), "unsigned long long") : rb_num2ulong(v);
    }

    public static c_long rb_num2uint(long v)
    {
        long n = rb_num2ulong(v);
        var from = ToRuby(v);
        bool negative = from.IsFlo ? from.D <= -1 : from.O == null || from.O is not RBig ? n < 0 : ((RBig)from.O).V.Sign < 0;
        if (negative && (ulong)n < unchecked((ulong)(long)int.MinValue))
            throw Err(CRangeError, $"integer {n} too small to convert to 'unsigned int'");
        return negative || (ulong)n <= uint.MaxValue ? n : throw Err(CRangeError, $"integer {(ulong)n} too big to convert to 'unsigned int'");
    }

    // ---- big numbers, where C may also pass what CRuby would have as a Bignum only

    static System.Numerics.BigInteger Number(Value v) => v.O is RBig b ? b.V : v.N;

    static long Unsigned(System.Numerics.BigInteger n, string type) =>
        n > ulong.MaxValue || n < -(System.Numerics.BigInteger)ulong.MaxValue ? throw Err(CRangeError, $"bignum too big to convert into '{type}'")
        : n < long.MinValue ? throw Err(CRangeError, $"bignum out of range of {type}")
        : n < 0 ? (long)n
        : (long)(ulong)n;

    public static long rb_big2ull(long v) => Unsigned(Number(ToRuby(v)), "unsigned long long");

    public static long rb_big2ll(long v) =>
        Number(ToRuby(v)) is var n && n >= long.MinValue && n <= long.MaxValue ? (long)n : throw Err(CRangeError, "bignum too big to convert into 'long long'");

    public static long rb_big2str(long v, int digits) => Invoke(v, "to_s", ToC(digits));

    public static int rb_big_sign(long v) => Number(ToRuby(v)).Sign >= 0 ? 1 : 0;

    /// <summary>How many bytes the number takes without its sign, and how many bits of the first are not used.</summary>
    public static long rb_absint_size(long v, long unusedBits)
    {
        var n = ToRuby(v);
        if (n.IsNil)
            throw Err(CTypeError, "no implicit conversion of nil into Integer");
        using (new Outside())
            n = ToInteger(n);
        long bits = (long)System.Numerics.BigInteger.Abs(Number(n)).GetBitLength(),
            bytes = (bits + 7) / 8;
        if (unusedBits != 0)
            *(int*)unusedBits = (int)(bytes * 8 - bits);
        return bytes;
    }

    /// <summary>
    /// Writes a number as words. Returns its sign, as 2 or -2 if it does not fit. The flags are those of INTEGER_PACK_*; in each word, the highest bits, as
    /// many as `nails` says, stay 0.
    /// </summary>
    public static int rb_integer_pack(long v, long words, long count, long size, long nails, int flags)
    {
        const int mostWordFirst = 1,
            mostByteFirst = 0x10,
            twosComplement = 0x80;
        var number = ToRuby(v);
        using (new Outside())
            number = ToInteger(number);
        var n = Number(number);
        int sign = n.Sign,
            used = checked((int)(size * 8 - nails));
        var limit = System.Numerics.BigInteger.One << checked((int)(count * used));
        bool complement = (flags & twosComplement) != 0,
            fits = complement && sign < 0 ? n >= -limit : System.Numerics.BigInteger.Abs(n) < limit;
        var rest = complement ? n & (limit - 1) : System.Numerics.BigInteger.Abs(n) & (limit - 1);
        bool bigEndian = (flags & mostByteFirst) != 0;
        if (nails == 0 && size == 1 || count == 1)
            (count, size, used, bigEndian) = (1, size * count, 0, count == 1 ? bigEndian : (flags & mostWordFirst) != 0);
        var mask = used == 0 ? limit - 1 : (System.Numerics.BigInteger.One << used) - 1;
        for (long i = 0; i < count; i++)
        {
            var word = new Span<byte>((byte*)words + ((flags & mostWordFirst) != 0 ? count - 1 - i : i) * size, (int)size);
            word.Clear();
            var part = rest & mask;
            var bytes = word[(bigEndian ? (int)size - part.GetByteCount(true) : 0)..];
            part.TryWriteBytes(bytes, out _, true, bigEndian);
            rest >>= used;
        }
        return fits ? sign : 2 * sign;
    }

    /// <summary>The number that such words stand for.</summary>
    public static long rb_integer_unpack(long words, long count, long size, long nails, int flags)
    {
        const int mostWordFirst = 1,
            mostByteFirst = 0x10,
            twosComplement = 0x80,
            asBignum = 0x100,
            negative = 0x200;
        int used = checked((int)(size * 8 - nails));
        bool bigEndian = (flags & mostByteFirst) != 0,
            bigWords = (flags & mostWordFirst) != 0;
        long bits = checked(count * used);
        if (nails == 0 && size == 1)
            (count, size, bigEndian) = (Math.Min(count, 1), count, bigWords);
        var n = System.Numerics.BigInteger.Zero;
        for (long i = 0; i < count; i++)
        {
            var word = new ReadOnlySpan<byte>((byte*)words + (bigWords ? i : count - 1 - i) * size, checked((int)size));
            var part = new System.Numerics.BigInteger(word, true, bigEndian);
            n = count == 1 && nails == 0 ? part : n << used | part & (System.Numerics.BigInteger.One << used) - 1;
        }
        if ((flags & twosComplement) == 0)
            n = (flags & negative) != 0 ? -n : n;
        else if ((flags & negative) != 0 || bits > 0 && !(n >> checked((int)bits - 1)).IsZero)
            n -= System.Numerics.BigInteger.One << checked((int)bits);
        return ToC((flags & asBignum) != 0 ? new RBig(n) : Big(n));
    }

    /// <summary>A Bignum that would fit into a Fixnum becomes one.</summary>
    public static long rb_big_norm(long v) => ToC(Big(Number(ToRuby(v))));

    /// <summary>For numbers that are at least 0.</summary>
    public static long rb_int_positive_pow(c_long x, c_long n) => ToC(Big(System.Numerics.BigInteger.Pow(x, checked((int)n))));

    /// <summary>An Integer, through to_int</summary>
    public static long rb_to_int(long v)
    {
        var n = ToRuby(v);
        if (n.IsNil)
            throw Err(CTypeError, "no implicit conversion of nil into Integer");
        using (new Outside())
            n = ToInteger(n);
        return ToC(n);
    }

    public static double rb_num2dbl(long v)
    {
        var n = ToRuby(v);
        if (IsObject(v) && n.O is not (null or RBig or RString) && !ClassOf(n).Is(CNumeric)) // with a to_f that has nothing to do with numbers
            fixed (byte* type = "Float\0"u8, method = "to_f\0"u8)
                return ToRuby(rb_convert_type(v, 4, (long)type, (long)method)).D;
        using var _ = new Outside();
        return ToDouble(n);
    }

    public static double rb_float_value(long v) => ToRuby(v).D;

    public static long rb_float_new(double d) => ToC(d);

    public static long rb_float_new_in_heap(double d) => ToC(d);

    public static c_long rb_num2int(long v)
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

    public static void rb_out_of_int(c_long n) => throw Err(CRangeError, $"integer {n} too {(n < 0 ? "small" : "big")} to convert to 'int'");

    // ---- numbers in text. With `strict`, anything else in there is an ArgumentError

    public static long rb_str_to_inum(long v, int radix, int strict) =>
        strict != 0 ? Invoke(ToC(Main), "Integer", v, ToC(radix)) : Invoke(v, "to_i", ToC(radix));

    public static long rb_str2inum(long v, int radix) => rb_str_to_inum(v, radix, radix == 0 ? 1 : 0);

    public static long rb_cstr_to_inum(long p, int radix, int strict) => rb_str_to_inum(rb_str_new_cstr(p), radix == 0 ? 10 : radix, strict); // no prefixes, unlike rb_str_to_inum

    public static long rb_cstr2inum(long p, int radix) => rb_cstr_to_inum(p, radix, radix == 0 ? 1 : 0);

    public static double rb_str_to_dbl(long v, int strict) => ToRuby(strict != 0 ? Invoke(ToC(Main), "Float", v) : Invoke(v, "to_f")).D;

    public static double rb_cstr_to_dbl(long p, int strict) => rb_str_to_dbl(rb_str_new_cstr(p), strict);

    // ---- names

    public static long rb_intern2(long name, c_long length) => Id.Of(RSymbol.Get(System.Text.Encoding.UTF8.GetString((byte*)name, checked((int)length))));

    public static long rb_id2name(long id) => id == 0 ? 0 : (long)Id.At(id).Bytes;

    public static long rb_id2sym(long id) => ToC(Id.At(id).Symbol);

    public static long rb_id2str(long id) => id == 0 ? 0 : rb_sym2str(ToC(Id.At(id).Symbol));

    public static long rb_sym2str(long v)
    {
        var s = SymStr(ToRuby(v).O as RSymbol ?? throw WrongType(v, "Symbol"));
        s.Frozen = true;
        return ToC(s);
    }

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

    public static long rb_alloc_tmp_buffer(long holder, c_long size) => rb_alloc_tmp_buffer_with_count(holder, Size(size) == 0 ? 1 : size, 0);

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
        : (n & 0xff) == 0xc && Api.ToRuby(n).O is RSymbol s ? At(Of(s)) // libxml-ruby passes a Symbol for reading from an IO, and gets by with it in CRuby
        : throw new InvalidOperationException($"a C extension passed {n}, which is no ID");
}
