using System.Numerics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>Ruby's implicit conversions (to_int, to_str, to_ary...) and argument checks for methods written in C#.</summary>
public static partial class RT
{
    /// <summary>How error messages name a value: its class, or nil, true and false themselves.</summary>
    internal static string Named(Value v) => Kind(v);

    /// <summary>How they name something that does not go together with a number: a small value itself, otherwise its class.</summary>
    static string Shown(Value v) => v.O == null || v.IsFlo || v.O is RSymbol || v.IsNil || v.O == TrueO || v.O == FalseO ? Inspect(v) : Kind(v);

    /// <summary>Whether an object has a public method, as rb_respond_to: its own respond_to? decides if it has one.</summary>
    internal static bool Responds(Value v, string n)
    {
        if (v.O is RObject && OwnRespondTo(v) is { } own)
            return Truthy(own.CallN(v, null, [RSymbol.Get(n)]));
        return ClassOf(v).Find(n) is { } m ? m.V == Vis.Public : v.O is RObject && OwnMissing(v) is { } missing && Truthy(missing.CallN(v, null, [RSymbol.Get(n), false]));
    }

    /// <summary>The respond_to_missing? of a class or object that replaces the one of Kernel, otherwise null.</summary>
    static Code OwnMissing(Value v) => ClassOf(v).Find("respond_to_missing?") is { } m && !IsFirst(m, CKernel) ? m.Traced() : null;

    /// <summary>
    /// Calls a method, also a private one, if the object has it or its method_missing knows it, as rb_check_funcall. Null if not. For conversions
    /// such as to_int and others that an object may have.
    /// </summary>
    internal static Value? CallIfAnswers(Value v, string method, params Value[] args)
    {
        var c = ClassOf(v);
        if (c.PlainConversions == MethodEpoch)
            return c.Find(method) != null ? Send(v, method, args) : (Value?)null;
        if (v.O is RObject && HasNoHooks(c))
            return c.Find(method) != null ? Send(v, method, args) : (Value?)null;
        if (AllowsConversion(v, method) == false)
            return null;
        if (c.Find(method) != null)
            return Send(v, method, args);
        if (v.O is not RObject)
            return null;
        var missing = OwnMissing(v);
        if (missing != null && !Truthy(missing.CallN(v, null, [RSymbol.Get(method), true])))
            return null;
        if (c.Find("method_missing") is not { } any || IsFirst(any, CBasic))
            return null;
        try
        {
            return Send(v, method, args);
        }
        catch (RubyError e) when (missing == null && e.Exc.Class.Is(CNoMethodError)) // an object that says it has the method means the error
        {
            return null;
        }
    }

    /// <summary>Whether a class has none of the methods that decide about conversions, as most. Remembered until a method is defined.</summary>
    static bool HasNoHooks(RClass c)
    {
        int epoch = MethodEpoch;
        if (c.Find("respond_to?") is not { } a || !IsFirst(a, CKernel) || c.Find("respond_to_missing?") is not { } b || !IsFirst(b, CKernel)
            || c.Find("method_missing") is not { } m || !IsFirst(m, CBasic))
            return false;
        c.PlainConversions = epoch;
        return true;
    }

    /// <summary>Calls a conversion method if the value has it; null result when it does not or, if <paramref name="nilFits"/>, answers nil.</summary>
    internal static Value? TryConvert<T>(Value v, string method, string type, bool nilFits = true)
        where T : RBasic
    {
        if (v.O is T)
            return v;
        if ((v.O == null || v.IsFlo) && !(anyToAry && method == "to_ary"))
            return null;
        if (CallIfAnswers(v, method) is not { } r || r.IsNil && nilFits)
            return null;
        return r.O is T
            ? r
            : throw Err(
                CTypeError,
                $"can't convert {Named(v)} to {type} ({Named(v)}#{method} gives {ClassOf(r).Real().Label})"
            );
    }

    internal static RubyError NoConversion(Value v, string type) =>
        Err(CTypeError, $"no implicit conversion of {Named(v)} into {type}");

    /// <summary>
    /// A String to read, from what may have a to_str: see <see cref="RString.Settled"/>. Take ToStrItself to change it, keep it or return it.
    /// </summary>
    public static RString ToStr(Value v) => ToStrItself(v).Settled;

    public static RString ToStrItself(Value v) =>
        v.O as RString
        ?? (RString)
            (TryConvert<RString>(v, "to_str", "String", false) ?? throw NoConversion(v, "String")).O;

    public static RArray ToAry(Value v) =>
        v.O as RArray
        ?? (RArray)(TryConvert<RArray>(v, "to_ary", "Array", false) ?? throw NoConversion(v, "Array")).O;

    public static RHash ToHash(Value v) =>
        v.O as RHash
        ?? (RHash)(TryConvert<RHash>(v, "to_hash", "Hash", false) ?? throw NoConversion(v, "Hash")).O;

    /// <summary>An Integer of any size, through to_int.</summary>
    public static Value ToInteger(Value v)
    {
        if (IsI(v))
            return v;
        if (v.IsFlo)
            return double.IsFinite(v.D)
                ? Big(new BigInteger(v.D))
                : throw Err(CFloatDomain, FloS(v.D));
        if (v.IsNil)
            throw Err(CTypeError, "no implicit conversion from nil to integer");
        if (
            v.O is RString or RSymbol or RArray or RHash
            || v.O == TrueO
            || v.O == FalseO
            || CallIfAnswers(v, "to_int") is not { } r
        )
            throw NoConversion(v, "Integer");
        return IsI(r)
            ? r
            : throw Err(
                CTypeError,
                $"can't convert {Named(v)} to Integer ({Named(v)}#to_int gives {ClassOf(r).Real().Label})"
            );
    }

    internal static RubyError OutOfRange(double number, string type)
    {
        var text = double.IsInfinity(number) ? number > 0 ? "Inf" : "-Inf" : number.ToString("g10", System.Globalization.CultureInfo.InvariantCulture);
        return Err(CRangeError, $"float {text} out of range of {type}");
    }

    /// <summary>An index or a count: an Integer that fits 64 bits.</summary>
    public static long ToLong(Value v)
    {
        if (v.O == null)
            return v.N;
        if (v.IsFlo && v.D is not (>= -9.2233720368547758e18 and < 9.2233720368547758e18))
            throw OutOfRange(v.D, "integer");
        var i = ToInteger(v);
        return i.O == null ? i.N : throw Err(CRangeError, "bignum too big to convert into 'long'");
    }

    /// <summary>A place in a file. That is a long long in C on macOS and Windows, for which CRuby has other errors.</summary>
    static long ToOffset(Value v)
    {
        if (OperatingSystem.IsLinux() || v.O == null || v.IsFlo)
            return ToLong(v);
        if (v.IsNil || v.O is RString || v.O == TrueO || v.O == FalseO)
            throw Err(CTypeError, "no implicit conversion from " + (v.IsNil ? "nil" : v.O is RString ? "string" : "boolean"));
        var i = ToInteger(v); // once, because it may call the program's to_int
        return i.O == null ? i.N : throw Err(CRangeError, "bignum too big to convert into 'long long'");
    }

    /// <summary>An Integer that C code takes as an int.</summary>
    internal static int ToInt(Value v)
    {
        long n = ToLong(v);
        return n == (int)n ? (int)n : throw Err(CRangeError, $"integer {n} too {(n < 0 ? "small" : "big")} to convert to 'int'");
    }

    static bool Same(Value a, Value b) => a.O == b.O && a.N == b.N;

    /// <summary>Resolves a range against a length. Null when it starts outside.</summary>
    static (int Start, int Length)? RangeOf(RRange r, int len)
    {
        long s = r.A.IsNil ? 0 : ToLong(r.A),
            e = r.B.IsNil ? -1 : ToLong(r.B);
        bool ex = r.Ex && !r.B.IsNil;
        if (s < 0)
            s += len;
        if (s < 0 || s > len)
            return null;
        if (e < 0)
            e += len;
        if (!ex)
            e++;
        return ((int)s, (int)Math.Max(0, Math.Min(e, len) - s));
    }

    static Place PlaceOf(RRange r) =>
        Place.Range(r.A.IsNil ? 0 : ToLong(r.A), r.B.IsNil ? -1 : ToLong(r.B), r.Ex && !r.B.IsNil);

    /// <summary>Defines a method with min to max arguments; max -1 means any number.</summary>
    internal static void DA(RClass c, string n, int min, int max, FN f, [CallerMemberName] string by = null) => DefOwn(c, n, new BiA(min, max, f), by);

    sealed class BiA : Code
    {
        readonly int min,
            max;
        readonly FN f;
        private protected override object Function => f;
        internal override Delegate Frame => f;
        internal override Waiting Waiting { get => field ?? CopyOf?.Waiting; set; }
        public bool wantsHash; // a trailing object with to_hash counts as options

        public BiA(int min, int max, FN f)
        {
            (this.min, this.max, this.f) = (min, max, f);
            Arity = min == max ? min : -min - 1;
            MaxArgs = max;
        }

        // Small, as it is compiled each time a program starts
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a)
        {
            Prepare(ref a);
            return f(s, b, a);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
        {
            Prepare(ref a);
            return Waiting is { } w && Suspends(s, a.Length, a.Length > 0 ? a[0] : default) ? await Begun(w(s, b, a)) : f(s, b, a);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Prepare(ref Value[] a)
        {
            if (a.Length < min || max >= 0 && a.Length > max)
                // an empty **hash does not count
                a = a is [.. var others, { O: RHash { IsKw: true, Count: 0 } }] && others.Length >= min && (max < 0 || others.Length <= max)
                    ? others
                    : throw WrongCount(
                        this,
                        a is [.., { O: RHash { IsKw: true, Count: 0 } }] ? a.Length - 1 : a.Length,
                        max < 0 ? $"{min}+"
                            : min == max ? min
                            : $"{min}..{max}"
                    );
            if (a.Length > 0 && a[^1].O is RHash h)
                h.IsKw = false;
            else if (
                a.Length > 0
                && a[^1].O is RObject and not RClass
                && wantsHash
                && TryHash(a[^1]) is { } o
            )
                a = [.. a[..^1], o];
        }
    }

    /// <summary>Defines a method that tells keywords from a Hash as the last argument, with the function Keywords.</summary>
    static void DK(RClass c, string n, FN f, [CallerMemberName] string by = null) => DefOwn(c, n, new BiK(f), by);

    sealed class BiK(FN f) : Code
    {
        internal override Delegate Frame => f;
        internal override Waiting Waiting { get; set; }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a) => f(s, b, a);
    }

    /// <summary>Takes the keywords off the arguments of a method made by DK. Null if there are none.</summary>
    static RHash Keywords(ref Value[] a) => a is [.., { O: RHash { IsKw: true } }] ? Options(ref a) : null;

    public static void CheckCount(Value[] a, int min, int max)
    {
        if (a.Length < min || a.Length > max)
            throw ArgErr(a.Length, min == max ? min : $"{min}..{max}");
    }

    /// <summary>Takes a trailing options hash off the arguments.</summary>
    internal static RHash Options(ref Value[] a)
    {
        if (a.Length == 0 || a[^1].O is not RHash h)
            return null;
        a = a[..^1];
        return h;
    }

    /// <summary>The option exception of Kernel#Integer and the like.</summary>
    static bool IsException(Value option) =>
        option.O == TrueO || (option.O == FalseO ? false : throw Err(CArgumentError, $"expected true or false as exception: {Inspect(option)}"));

    /// <summary>For Kernel#Rational and Complex: what a method like to_r makes of a value.</summary>
    /// <param name="must">Raises an error if it has no such method or that returns nil. Otherwise the result is nil.</param>
    static Value Converted(Value v, string method, RClass to, bool must)
    {
        if (ClassOf(v).Is(to))
            return v;
        if (ClassOf(v).Find(method) == null && !Responds(v, method))
            return must ? throw Err(CTypeError, $"can't convert {Named(v)} into {to.Label}") : Nil;
        var result = Send(v, method);
        return ClassOf(result).Is(to) || result.IsNil && !must
            ? result
            : throw Err(CTypeError, $"can't convert {Named(v)} to {to.Label} ({Named(v)}#{method} gives {ClassOf(result).Real().Label})");
    }

    /// <summary>What to_int makes of a value that does not have the other method. The value itself if nothing comes of it.</summary>
    static Value IntegerUnless(Value v, string method)
    {
        if (Responds(v, method) || !Responds(v, "to_int"))
            return v;
        try
        {
            return Send(v, "to_int") is var n && IsI(n) ? n : v;
        }
        catch (RubyError)
        {
            return v;
        }
    }

    // ---- recursion guards for structures that contain themselves
    /// <summary>Runs body unless the same operation is already running on the same objects; then returns whenRecursive.</summary>
    static T Guarded<T>(object a, object b, int op, T whenRecursive, Func<T> body)
    {
        var busy = (Containers ??= new()).More;
        if (!busy.Add((a, b, op)))
            return whenRecursive;
        try
        {
            return body();
        }
        finally
        {
            busy.Remove((a, b, op));
        }
    }

    internal sealed class PairCmp : IEqualityComparer<(object, object, int)>
    {
        public static readonly PairCmp I = new();

        public bool Equals((object, object, int) x, (object, object, int) y) =>
            ReferenceEquals(x.Item1, y.Item1)
            && ReferenceEquals(x.Item2, y.Item2)
            && x.Item3 == y.Item3;

        public int GetHashCode((object, object, int) x) =>
            HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(x.Item1),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(x.Item2),
                x.Item3
            );
    }
}
