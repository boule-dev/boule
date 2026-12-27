using System.Numerics;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>
/// BigDecimal, after bigdecimal.c of the bigdecimal gem. The numbers and how to calculate with them are in Decimal.cs; what the gem has
/// in Ruby, such as powers and roots, is in cruby/bigdecimal.rb.
/// </summary>
static class BigDecimal
{
    /// <summary>As many digits as a Float has at most.</summary>
    const int FloatDigits = 16;

    internal static RClass Class;

    // ---- the settings, which belong to a Fiber as in CRuby

    internal const int ForInfinity = 1,
        ForNaN = 2,
        ForUnderflow = 4,
        ForZeroDivision = 16;
    const int AllProblems = 255,
        RoundMode = 256;

    const string ExceptionMode = "BigDecimal.exception_mode",
        RoundingMode = "BigDecimal.rounding_mode",
        PrecisionLimit = "BigDecimal.precision_limit";

    static long Setting(string name, long usual) => ThreadObj.Current.FiberOrRoot.Locals.TryGetValue(name, out var v) && !v.IsNil ? ToLong(v) : usual;

    static void Set(string name, long value) => ThreadObj.Current.FiberOrRoot.Locals[name] = value;

    static long Problems => Setting(ExceptionMode, 0);
    static Rounding Mode => (Rounding)Setting(RoundingMode, (long)Rounding.HalfUp);
    static long Limit => Setting(PrecisionLimit, 0);

    /// <summary>Raises if the program wants to know about such a problem.</summary>
    internal static void Problem(int kind, string message)
    {
        if ((Problems & kind) != 0)
            throw Err(CFloatDomain, message);
    }

    /// <summary>For the results of methods: raises if it is infinite or not a number, always or if the program wants that.</summary>
    static BigDecimalObj Checked(BigDecimalObj x, bool always = false)
    {
        if (!x.IsNaN && !x.IsInfinite)
            return x;
        var message =
            x.IsNaN ? "Computation results in 'NaN' (Not a Number)"
            : x.Sign > 0 ? "Computation results in 'Infinity'"
            : "Computation results in '-Infinity'";
        if (always)
            throw Err(CFloatDomain, message);
        Problem(x.IsNaN ? ForNaN : ForInfinity, message);
        return x;
    }

    static BigDecimalObj NoNumber()
    {
        Problem(ForNaN, "Computation results to 'NaN'");
        return BigDecimalObj.NaN;
    }

    static BigDecimalObj NoEnd(int sign)
    {
        Problem(ForInfinity, sign > 0 ? "Computation results to 'Infinity'" : "Computation results to '-Infinity'");
        return BigDecimalObj.Infinity(sign);
    }

    /// <summary>Whether a newer version of the gem than Boule's own uses this. 4.1 has corrected some results.</summary>
    internal static bool Newer;

    // ---- arguments

    static BigDecimalObj Self(Value v) => (BigDecimalObj)v.O;

    static bool IsRational(Value v) => v.O is RObject && ClassOf(v).Real().Name == "Rational";

    static bool IsComplex(Value v) => v.O is RObject && ClassOf(v).Real().Name == "Complex";

    /// <summary>How error messages name an operand: nil and the like by their text, others by their class.</summary>
    static string Named(Value v) => v.O is null or RSymbol || v.IsFlo || v.IsNil || IsBoolean(v) ? Inspect(v) : ClassOf(v).Real().Label;

    /// <summary>The operand as a BigDecimal, or null if it is none and no Integer, Float or Rational.</summary>
    /// <param name="digits">For a Rational; 0 for as many as self has.</param>
    static BigDecimalObj Operand(BigDecimalObj self, Value v, long digits = 0)
    {
        if (v.O is BigDecimalObj x)
            return x;
        if (v.IsFlo)
            return Checked(BigDecimalObj.From(v.D, 0));
        if (v.O is null or RBig && !v.IsNil)
            return BigDecimalObj.From(ToBig(v));
        return IsRational(v) ? FromRational(v, Math.Max(digits == 0 ? self.Words * 9L : digits, 2 * FloatDigits)) : null;
    }

    static BigInteger ToBig(Value v) => v.O is RBig ? BI(v) : v.N;

    static BigDecimalObj Must(BigDecimalObj self, Value v, long digits = 0) =>
        Operand(self, v, digits) ?? throw Err(CTypeError, Named(v) + " can't be coerced into BigDecimal");

    static BigDecimalObj FromRational(Value v, long digits) =>
        Divided(BigDecimalObj.From(ToBig(Send(v, "numerator"))), BigDecimalObj.From(ToBig(Send(v, "denominator"))), digits);

    /// <summary>How many digits of a Rational to calculate, for the sum with x to have so many. If the two nearly cancel each other out, that is more.</summary>
    static long DigitsForSum(BigDecimalObj x, Value v, long digits)
    {
        if (!Newer || digits == 0 || !x.IsNumber || !IsRational(v))
            return digits;
        var above = BigInteger.Abs(ToBig(Send(v, "numerator")));
        if (above.IsZero)
            return digits;
        long bits = (long)above.GetBitLength(),
            bitsBelow = (long)ToBig(Send(v, "denominator")).GetBitLength();
        static long Exponent(long bits) => (long)Math.Floor(bits * Math.Log10(2)) + 1;
        if (Exponent(bits - bitsBelow + 1) < x.Exponent - 1 || Exponent(bits - bitsBelow - 1) > x.Exponent + 1)
            return digits;
        // The sum is a multiple of 1 / (denominator * 10 ** places), so it cannot be smaller than that.
        long places = Math.Max(0, (x.Words - x.Word) * 9L);
        return Math.Max(digits, Exponent(bits - bitsBelow + 1) + places + (long)Math.Ceiling(bitsBelow * Math.Log10(2)) + digits + 9);
    }

    static bool IsBoolean(Value v) => v.O == TrueO || v.O == FalseO;

    static int ToInt(Value v)
    {
        long n = ToLong(v);
        return n == (int)n ? (int)n : throw Err(CRangeError, $"integer {n} too {(n < 0 ? "small" : "big")} to convert to 'int'");
    }

    static long Precision(Value v)
    {
        long n = ToLong(v);
        return n >= 0 ? n : throw Err(CArgumentError, "negative precision");
    }

    static bool CanCoerce(Value v) => v.O != null && ClassOf(v).Find("coerce") != null;

    /// <summary>What an operator does with something that is not a number it knows.</summary>
    static Value WithOther(string op, Value self, Value other)
    {
        if (!CanCoerce(other))
            throw Err(CTypeError, Named(other) + " can't be coerced into BigDecimal");
        var (a, b) = Coerced(self, other);
        return Send(a, op, b);
    }

    // ---- calculating

    static BigDecimalObj Sum(BigDecimalObj a, BigDecimalObj b, int factor, long digits)
    {
        if (a.IsNaN || b.IsNaN)
            return Checked(BigDecimalObj.NaN);
        int sign = b.Sign * factor;
        if (a.IsInfinite)
            return b.IsInfinite && a.Sign != sign ? NoNumber() : NoEnd(a.Sign);
        if (b.IsInfinite)
            return NoEnd(sign);
        if (a.IsZero && b.IsZero)
            return BigDecimalObj.Zero(a.Sign < 0 && sign < 0 ? -1 : 1);
        var sum =
            a.IsZero ? factor > 0 ? b : b.Negated()
            : b.IsZero ? a
            : BigDecimalObj.Add(a, b, sign, digits == 0 ? Limit : digits);
        return Limited(sum, digits);
    }

    /// <summary>Rounds to that many digits, or if that is 0, to the limit that the program has set.</summary>
    static BigDecimalObj Limited(BigDecimalObj x, long digits)
    {
        if (digits == 0)
            digits = Limit;
        return digits == 0 || digits >= x.Digits ? x : x.Keep(digits, Mode);
    }

    static BigDecimalObj Product(BigDecimalObj a, BigDecimalObj b, long digits)
    {
        if (a.IsNaN || b.IsNaN)
            return NoNumber();
        int sign = a.Sign * b.Sign;
        if (a.IsInfinite || b.IsInfinite)
            return a.IsZero || b.IsZero ? NoNumber() : NoEnd(sign);
        return a.IsZero || b.IsZero ? BigDecimalObj.Zero(sign) : Limited(BigDecimalObj.Multiply(a, b), digits);
    }

    /// <param name="digits">0 for the usual precision.</param>
    static BigDecimalObj Divided(BigDecimalObj a, BigDecimalObj b, long digits)
    {
        if (a.IsNaN || b.IsNaN || a.IsInfinite && b.IsInfinite || a.IsZero && b.IsZero)
            return NoNumber();
        int sign = a.Sign * b.Sign;
        if (a.IsInfinite)
            return NoEnd(sign);
        if (b.IsInfinite)
        {
            // CRuby reports this as if the result were infinite
            Problem(ForInfinity, "Computation results to '-Infinity'");
            return BigDecimalObj.Zero(sign);
        }
        if (b.IsZero)
        {
            Problem(ForZeroDivision, "Divide by zero");
            return Checked(BigDecimalObj.Infinity(sign));
        }
        if (a.IsZero)
            return BigDecimalObj.Zero(sign);
        if (digits == 0)
        {
            digits = Math.Max(Math.Max(DigitsAround(a), DigitsAround(b)) + FloatDigits, 2 * FloatDigits);
            if (Limit is > 0 and var limit && limit < digits)
                digits = limit;
        }
        return Checked(BigDecimalObj.Divide(a, b, digits, Mode));
    }

    /// <summary>BigDecimal#precision: how many digits it takes without an exponent, except for zeros that begin the number.</summary>
    static long DigitsAround(BigDecimalObj x) =>
        !x.IsNumber ? 0
        : x.Exponent > 0 ? Math.Max(x.Exponent, x.Digits)
        : x.Digits - x.Exponent;

    static long DigitsAfterPoint(BigDecimalObj x) => x.IsNumber ? Math.Max(0, x.Digits - x.Exponent) : 0;

    /// <summary>
    /// The whole quotient and the rest. The quotient is null if it is infinite or not a number; then Infinite says which one, and what sign it has.
    /// </summary>
    static (BigInteger? Quotient, int Infinite, BigDecimalObj Left) WithRest(BigDecimalObj a, BigDecimalObj b, bool truncate)
    {
        if (a.IsNaN || b.IsNaN || a.IsInfinite && b.IsInfinite)
            return (null, 0, BigDecimalObj.NaN);
        if (b.IsZero)
            throw Err(CZeroDiv, "divided by 0");
        bool differ = a.Sign != b.Sign;
        if (a.IsInfinite)
            return (null, differ ? -1 : 1, BigDecimalObj.NaN);
        if (a.IsZero)
            return (0, 0, a);
        if (b.IsInfinite)
            return differ && !truncate ? (-1, 0, b) : (0, 0, a);
        var quotient = BigDecimalObj.DivideWhole(a, b, out var rest);
        if (differ)
        {
            quotient = -quotient;
            if (!truncate && !rest.IsZero)
                return (quotient - 1, 0, BigDecimalObj.Add(rest, b, b.Sign));
        }
        return (quotient, 0, rest);
    }

    static Value Quotient((BigInteger? Quotient, int Infinite, BigDecimalObj) x)
    {
        if (x.Quotient is { } whole)
            return Big(whole);
        throw Err(
            CFloatDomain,
            x.Infinite == 0 ? "Computation results in 'NaN' (Not a Number)"
                : x.Infinite > 0 ? "Computation results in 'Infinity'"
                : "Computation results in '-Infinity'"
        );
    }

    static Value DividedToInteger(Value s, Value other) =>
        Operand(Self(s), other) is { } b ? Quotient(WithRest(Self(s), b, false)) : WithOther("div", s, other);

    static Value Rest(Value s, Value other, string op, bool truncate) =>
        Operand(Self(s), other) is { } b ? Checked(WithRest(Self(s), b, truncate).Left) : WithOther(op, s, other);

    /// <summary>Null if one is not a number.</summary>
    static int? Compare(BigDecimalObj a, BigDecimalObj b)
    {
        if (a.IsNaN || b.IsNaN)
            return null;
        int x = a.IsZero ? 0 : a.Kind,
            y = b.IsZero ? 0 : b.Kind;
        return x != y || !a.IsNumber ? Math.Sign(x.CompareTo(y)) : BigDecimalObj.CompareSize(a, b) * a.Sign;
    }

    static bool Ordered(Value s, Value other, string op, Func<int, bool> holds)
    {
        if (Operand(Self(s), other) is { } b)
            return Compare(Self(s), b) is { } order && holds(order);
        var result = Nil;
        if (CanCoerce(other))
        {
            var (x, y) = Coerced(s, other);
            result = Send(x, op, y);
        }
        return result.IsNil ? throw Err(CArgumentError, $"comparison of BigDecimal with {Named(other)} failed") : Truthy(result);
    }

    static Value ComparedWithOther(Value s, Value other, string op)
    {
        if (!CanCoerce(other))
            return Nil;
        var (x, y) = Coerced(s, other);
        return Send(x, op, y);
    }

    // ---- rounding

    static readonly Dictionary<string, Rounding> roundings = new()
    {
        ["up"] = Rounding.Up,
        ["down"] = Rounding.Down,
        ["truncate"] = Rounding.Down,
        ["half_up"] = Rounding.HalfUp,
        ["default"] = Rounding.HalfUp,
        ["half_down"] = Rounding.HalfDown,
        ["half_even"] = Rounding.HalfEven,
        ["banker"] = Rounding.HalfEven,
        ["ceiling"] = Rounding.Ceiling,
        ["ceil"] = Rounding.Ceiling,
        ["floor"] = Rounding.Floor,
    };

    static Rounding RoundingFor(Value v)
    {
        if (v.O is RSymbol name)
            return roundings.TryGetValue(name.Name, out var known) ? known : throw Err(CArgumentError, $"invalid rounding mode ({name.Name})");
        long n = ToInt(v) & 0xffff;
        return n is >= 1 and <= 7 ? (Rounding)n : throw Err(CArgumentError, $"invalid rounding mode ({ToS(v)})");
    }

    /// <summary>For round(half: :even).</summary>
    static Rounding RoundingFor(RHash options)
    {
        if (!options.Try(RSymbol.Get("half"), out var half) || half.IsNil)
            return Mode;
        var name = half.O is RSymbol symbol ? symbol.Name : TryStr(half)?.ToString();
        return name?.ToLowerInvariant() switch
        {
            "up" => Rounding.HalfUp,
            "down" => Rounding.HalfDown,
            "even" => Rounding.HalfEven,
            _ => throw Err(CArgumentError, $"invalid rounding mode ({ToS(half)})"),
        };
    }

    static Value Rounded(Value s, Value[] a)
    {
        var mode = Mode;
        int places = 0;
        bool toInteger = a.Length == 0;
        if (a.Length == 1 && a[0].O is RHash only)
            mode = RoundingFor(only);
        else if (a.Length > 0)
        {
            places = ToInt(a[0]);
            toInteger = a.Length == 1 && places < 1;
            if (a.Length == 2)
                mode = a[1].O is RHash options ? RoundingFor(options) : RoundingFor(a[1]);
        }
        var x = Self(s).Round(places, mode);
        return toInteger ? Checked(x, true).ToInteger() : Checked(x);
    }

    static void DefineCut(string name, Rounding mode) =>
        DA(Class, name, 0, 1, (s, b, a) =>
        {
            var x = Self(s).Round(a.Length == 0 ? 0 : ToInt(a[0]), mode);
            return a.Length == 0 ? Checked(x, true).ToInteger() : Checked(x);
        });

    // ---- making them

    static string TextOf(Value v)
    {
        var text = ToStr(v);
        return text.Sp.Contains((byte)0) ? throw Err(CArgumentError, "string contains null byte") : text.ToString();
    }

    static BigDecimalObj Parsed(RString text, bool strict, bool raises)
    {
        if (!text.Enc.AsciiCompatible)
            throw Err(EncErr("CompatibilityError"), $"ASCII incompatible encoding: {text.Enc.Label}");
        var bytes = text.Sp;
        if (bytes.IndexOf((byte)0) is >= 0 and var end)
        {
            if (!Newer || strict && raises)
                throw Err(CArgumentError, "string contains null byte");
            if (strict)
                return null;
            bytes = bytes[..end];
        }
        var x = BigDecimalObj.Read(bytes, strict);
        if (x == null && raises)
            throw Err(CArgumentError, $"invalid value for BigDecimal(): \"{text}\"");
        return x == null ? null : Checked(x);
    }

    /// <param name="digits">Null if the program gives none.</param>
    static Value Convert(Value v, long? digits, bool raises)
    {
        if (v.IsNil || IsBoolean(v))
            return raises ? throw Err(CTypeError, $"can't convert {Inspect(v)} into BigDecimal") : Nil;
        if (v.O is BigDecimalObj x)
            return Checked(digits == null ? x : x.Copy());
        if (v.O is null or RBig)
            return BigDecimalObj.From(ToBig(v));
        if (v.IsFlo)
        {
            if (double.IsFinite(v.D) && v.D != 0 && digits > FloatDigits)
                return raises ? throw Err(CArgumentError, "precision too large.") : Nil;
            return Checked(BigDecimalObj.From(v.D, (int)(digits ?? 0)));
        }
        if (IsRational(v))
        {
            if (digits == null)
                return raises ? throw Err(CArgumentError, "can't omit precision for a Rational.") : Nil;
            return FromRational(v, digits.Value);
        }
        if (IsComplex(v))
            return Truthy(Send(Send(v, "imaginary"), "==", 0L))
                ? Convert(Send(v, "real"), digits, raises)
                : Newer && !raises ? Nil
                : throw Err(CArgumentError, "Unable to make a BigDecimal from non-zero imaginary number");
        if (TryStr(v) is not { } text)
            return raises ? throw Err(CTypeError, $"can't convert {ClassOf(v).Real().Label} into BigDecimal") : Nil;
        return Parsed(text, true, raises) is { } parsed ? parsed : Nil;
    }

    static Value New(Value[] a)
    {
        bool raises = true;
        if (Options(ref a) is { } options)
            foreach (var (k, v) in options.Items())
            {
                if (k.O != RSymbol.Get("exception"))
                    throw Err(CArgumentError, "unknown keyword: " + Inspect(k));
                if (!IsBoolean(v))
                    throw Err(CArgumentError, "expected true or false as exception: " + Inspect(v));
                raises = Truthy(v);
            }
        if (a.Length is 0 or > 2)
            throw ArgErr(a.Length, "1..2");
        long? digits = null;
        if (a.Length == 2)
        {
            if (a[1].IsNil)
                throw Err(CTypeError, "no implicit conversion of nil into Integer");
            digits = ToLong(a[1]);
            if (digits < 0)
                return raises ? throw Err(CArgumentError, "negative precision") : Nil;
        }
        return Convert(a[0], digits, raises);
    }

    // ---- text

    static RString Ascii(string text, REnc enc) => new(System.Text.Encoding.ASCII.GetBytes(text)) { Enc = enc };

    static Value Text(BigDecimalObj x, Value[] a)
    {
        string plus = "";
        bool plain = false;
        int group = 0;
        if (a.Length > 0 && a[0].O is RString)
        {
            var format = TextOf(a[0]).AsSpan();
            if (format is [' ' or '+', ..])
            {
                plus = format[0].ToString();
                format = format[1..];
            }
            foreach (char c in format)
            {
                if (c is ' ' or >= '\t' and <= '\r')
                    continue;
                if (!char.IsAsciiDigit(c))
                {
                    plain = c is 'F' or 'f';
                    break;
                }
                group = (int)Math.Min(group * 10L + c - '0', int.MaxValue);
            }
        }
        else if (a.Length > 0)
        {
            group = ToInt(a[0]);
            if (group <= 0)
                throw Err(CArgumentError, "argument must be positive");
        }
        return Ascii(plain ? x.PlainText(plus, group) : x.Text(plus, group), REnc.Ascii);
    }

    // ---- the methods

    static Value SetMode(Value[] a)
    {
        int which = ToInt(a[0]);
        var value = a.Length > 1 ? a[1] : Nil;
        if ((which & AllProblems) != 0)
        {
            long now = Problems;
            if (value.IsNil)
                return now;
            if (!IsBoolean(value))
                throw Err(CArgumentError, "second argument must be true or false");
            long some = which & (ForInfinity | ForNaN | ForUnderflow | ForZeroDivision);
            now = Truthy(value) ? now | some : now & ~some;
            Set(ExceptionMode, now);
            return now;
        }
        if (which != RoundMode)
            throw Err(CTypeError, "first argument for BigDecimal.mode invalid");
        if (!value.IsNil)
            Set(RoundingMode, (long)RoundingFor(value));
        return (long)Mode;
    }

    static void DefineClassMethods()
    {
        var own = Sing(Class);
        Class.Allocator = c => throw Err(CTypeError, $"allocator undefined for {c.Label}");
        DA(CKernel, "BigDecimal", 0, -1, (s, b, a) => New(a));
        DA(Sing(CKernel), "BigDecimal", 0, -1, (s, b, a) => New(a));
        CKernel.M["BigDecimal"].V = Vis.Private;
        D0(own, "double_fig", s => FloatDigits);
        DA(own, "mode", 1, 2, (s, b, a) => SetMode(a));
        DA(own, "limit", 0, 1, (s, b, a) =>
        {
            long now = Limit;
            if (a.Length > 0 && !a[0].IsNil)
            {
                int digits = ToInt(a[0]);
                if (digits < 0)
                    throw Err(CArgumentError, "argument must be positive");
                Set(PrecisionLimit, digits);
            }
            return now;
        });
        D1(own, "interpret_loosely", (s, a) => Parsed(ToStr(a), false, true));
        D1(own, "_load", (s, a) =>
        {
            var text = TextOf(a);
            int end = text.IndexOf(':');
            if (text.AsSpan(0, end < 0 ? text.Length : end).ContainsAnyExceptInRange('0', '9'))
                throw Err(CTypeError, "load failed: invalid character in the marshaled string");
            return Parsed(new RString(end < 0 ? [] : ToStr(a).Sp[(end + 1)..].ToArray()), true, true);
        });
        // for the methods save_exception_mode and the like, which are in lib/bigdecimal.so.rb
        D0(own, "__settings", s => new RArray([Problems, (long)Mode, Limit]));
        DA(own, "__exceptions_were", 1, 1, (s, b, a) => Restore(ExceptionMode, a[0]));
        DA(own, "__rounding_was", 1, 1, (s, b, a) => Restore(RoundingMode, a[0]));
        DA(own, "__limit_was", 1, 1, (s, b, a) => Restore(PrecisionLimit, a[0]));
    }

    static Value Restore(string name, Value value)
    {
        Set(name, ToLong(value));
        return Nil;
    }

    static void DefineArithmetic()
    {
        D0(Class, "+@", s => s);
        D0(Class, "-@", s => Checked(Self(s).Negated()));
        D0(Class, "abs", s => Checked(Self(s).Sign < 0 ? Self(s).Negated() : Self(s)));
        D1(Class, "+", (s, a) => Operand(Self(s), a) is { } b ? Sum(Self(s), b, 1, 0) : WithOther("+", s, a));
        D1(Class, "-", (s, a) => Operand(Self(s), a) is { } b ? Sum(Self(s), b, -1, 0) : WithOther("-", s, a));
        D1(Class, "*", (s, a) => Operand(Self(s), a) is { } b ? Product(Self(s), b, 0) : WithOther("*", s, a));
        D1(Class, "/", (s, a) => Operand(Self(s), a) is { } b ? Divided(Self(s), b, 0) : WithOther("/", s, a));
        DA(Class, "add", 2, 2, (s, b, a) => Precision(a[1]) is var n ? Sum(Self(s), Must(Self(s), a[0], DigitsForSum(Self(s), a[0], n)), 1, n) : Nil);
        DA(Class, "sub", 2, 2, (s, b, a) => Precision(a[1]) is var n ? Sum(Self(s), Must(Self(s), a[0], DigitsForSum(Self(s), a[0], n)), -1, n) : Nil);
        DA(Class, "mult", 2, 2, (s, b, a) => Precision(a[1]) is var n ? Product(Self(s), Must(Self(s), a[0], n), n) : Nil);
        DA(Class, "div", 1, 2, (s, b, a) =>
        {
            if (a.Length == 1 || a[1].IsNil)
                return DividedToInteger(s, a[0]);
            long n = Precision(a[1]);
            return Divided(Self(s), Must(Self(s), a[0], n), n);
        });
        DA(Class, "quo", 1, 2, (s, b, a) =>
        {
            long n = a.Length > 1 ? Precision(a[1]) : 0;
            return Operand(Self(s), a[0], n) is { } by ? Divided(Self(s), by, n)
                : n > 0 ? Must(Self(s), a[0])
                : WithOther("/", s, a[0]);
        });
        D1(Class, "%", (s, a) => Rest(s, a, "%", false));
        Also(Class, "%", "modulo");
        D1(Class, "remainder", (s, a) => Rest(s, a, "remainder", true));
        D1(Class, "divmod", (s, a) =>
        {
            if (Operand(Self(s), a) is not { } b)
                return WithOther("divmod", s, a);
            var x = WithRest(Self(s), b, false);
            var rest = Checked(x.Left); // CRuby checks this one first
            return new RArray([Quotient(x), rest]);
        });
        D1(Class, "coerce", (s, a) => new RArray([Checked(Must(Self(s), a)), s]));
        D1(Class, "_decimal_shift", (s, a) => Checked(Self(s).Shifted(ToLong(a))));
    }

    static void DefineComparison()
    {
        D1(Class, "<=>", (s, a) => Operand(Self(s), a) is not { } b ? ComparedWithOther(s, a, "<=>") : Compare(Self(s), b) is { } order ? order : Nil);
        D1(Class, "==", (s, a) => Operand(Self(s), a) is { } b ? Compare(Self(s), b) == 0 : Truthy(ComparedWithOther(s, a, "==")));
        Also(Class, "==", "===", "eql?");
        D1(Class, "<", (s, a) => Ordered(s, a, "<", x => x < 0));
        D1(Class, "<=", (s, a) => Ordered(s, a, "<=", x => x <= 0));
        D1(Class, ">", (s, a) => Ordered(s, a, ">", x => x > 0));
        D1(Class, ">=", (s, a) => Ordered(s, a, ">=", x => x >= 0));
        D0(Class, "hash", s => (long)HashCode.Combine(Self(s).Kind, Self(s).Whole, Self(s).Exponent));
        D0(Class, "zero?", s => Self(s).IsZero);
        D0(Class, "nonzero?", s => Self(s).IsZero ? Nil : s);
        D0(Class, "nan?", s => Self(s).IsNaN);
        D0(Class, "finite?", s => !Self(s).IsNaN && !Self(s).IsInfinite);
        D0(Class, "infinite?", s => Self(s).IsInfinite ? (long)Self(s).Sign : Nil);
        D0(Class, "sign", s => (long)Self(s).Kind);
    }

    static void DefineParts()
    {
        D0(Class, "precision", s => DigitsAround(Self(s)));
        D0(Class, "scale", s => DigitsAfterPoint(Self(s)));
        D0(Class, "precision_scale", s => new RArray([DigitsAround(Self(s)), DigitsAfterPoint(Self(s))]));
        D0(Class, "n_significant_digits", s => (long)Self(s).Digits);
        D0(Class, "exponent", s => Self(s).Exponent);
        D0(Class, "split", s =>
        {
            var x = Self(s);
            return new RArray([x.IsNaN ? 0L : (long)x.Sign, Ascii(x.DigitText(), REnc.Binary), 10L, x.Exponent]);
        });
        D0(Class, "fix", s => Checked(Self(s).Round(0, Rounding.Down)));
        D0(Class, "frac", s => Checked(Self(s).Fraction()));
        DA(Class, "round", 0, 2, (s, b, a) => Rounded(s, a));
        DefineCut("truncate", Rounding.Down);
        DefineCut("floor", Rounding.Floor);
        DefineCut("ceil", Rounding.Ceiling);
    }

    static void DefineConversions()
    {
        D0(Class, "to_i", s => Checked(Self(s), true).ToInteger());
        Also(Class, "to_i", "to_int");
        D0(Class, "to_f", s => Self(s).ToFloat());
        D0(Class, "to_r", s => Checked(Self(s), true).ToRational());
        DA(Class, "to_s", 0, 1, (s, b, a) => Text(Self(s), a));
        D0(Class, "inspect", s => Ascii(Self(s).Text(), REnc.Binary));
        DA(Class, "_dump", 0, 1, (s, b, a) => Ascii(Self(s).Words * 9 + ":" + Self(s).Text(), REnc.Binary));
        D0(Class, "clone", s => s);
        Also(Class, "clone", "dup");
        D1(Class, "initialize_copy", (s, _) =>
        {
            Fz(s.O);
            return s;
        });
    }

    static void DefineConstants()
    {
        foreach (
            var (name, value) in new (string, long)[]
            {
                ("BASE", 1_000_000_000),
                ("EXCEPTION_ALL", AllProblems),
                ("EXCEPTION_NaN", ForNaN),
                ("EXCEPTION_INFINITY", ForInfinity),
                ("EXCEPTION_UNDERFLOW", ForUnderflow),
                ("EXCEPTION_OVERFLOW", ForInfinity),
                ("EXCEPTION_ZERODIVIDE", ForZeroDivision),
                ("ROUND_MODE", RoundMode),
                ("ROUND_UP", (long)Rounding.Up),
                ("ROUND_DOWN", (long)Rounding.Down),
                ("ROUND_HALF_UP", (long)Rounding.HalfUp),
                ("ROUND_HALF_DOWN", (long)Rounding.HalfDown),
                ("ROUND_CEILING", (long)Rounding.Ceiling),
                ("ROUND_FLOOR", (long)Rounding.Floor),
                ("ROUND_HALF_EVEN", (long)Rounding.HalfEven),
                ("SIGN_NaN", BigDecimalObj.NotANumber),
                ("SIGN_POSITIVE_ZERO", BigDecimalObj.ZeroSign),
                ("SIGN_NEGATIVE_ZERO", -BigDecimalObj.ZeroSign),
                ("SIGN_POSITIVE_FINITE", BigDecimalObj.FiniteSign),
                ("SIGN_NEGATIVE_FINITE", -BigDecimalObj.FiniteSign),
                ("SIGN_POSITIVE_INFINITE", BigDecimalObj.InfiniteSign),
                ("SIGN_NEGATIVE_INFINITE", -BigDecimalObj.InfiniteSign),
            }
        )
            Class.K[name] = value;
        Class.K["INFINITY"] = BigDecimalObj.PlusInfinity;
        Class.K["NAN"] = BigDecimalObj.NaN;
    }

    public static void Define()
    {
        Class = (RClass)CObject.K["BigDecimal"].O;
        Newer = Class.K["VERSION"].O.ToString() != "4.0.1";
        DefineClassMethods();
        DefineArithmetic();
        DefineComparison();
        DefineParts();
        DefineConversions();
        DefineConstants();
    }
}
