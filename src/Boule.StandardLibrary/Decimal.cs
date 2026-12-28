using System.Globalization;
using System.Numerics;
using System.Text;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>The way to round, by the numbers that BigDecimal.mode takes.</summary>
enum Rounding
{
    Up = 1,
    Down,
    HalfUp,
    HalfDown,
    Ceiling,
    Floor,
    HalfEven,
}

/// <summary>
/// A BigDecimal, which never changes: 0.ddd * 10 ** Exponent, where the digits are those of an integer without zeros at its end.
/// </summary>
/// <remarks>
/// CRuby has an array of words of nine digits instead. Where a program can notice, such as in the range of the exponent and in some of the
/// rounding, this one counts in such words too.
/// </remarks>
public sealed class BigDecimalObj : RObject
{
    internal override bool SharesWhenFrozen => true;

    const int WordDigits = 9;
    const long MaxWord = long.MaxValue / WordDigits,
        MinWord = -MaxWord;

    internal const int NotANumber = 0,
        ZeroSign = 1,
        FiniteSign = 2,
        InfiniteSign = 3;

    /// <summary>The number that BigDecimal#sign gives, negative for negative ones: 0 for NaN, 1 for zero, 2 for others and 3 for infinity.</summary>
    internal readonly int Kind;
    internal readonly BigInteger Whole; // the digits, at least 1 if the number is finite and not zero, or else 0
    internal readonly int Digits; // how many there are
    internal readonly long Exponent;

    BigDecimalObj(int kind, BigInteger whole = default, int digits = 0, long exponent = 0)
        : base(BigDecimal.Class)
    {
        (Kind, Whole, Digits, Exponent) = (kind, whole, digits, exponent);
        Frozen = true;
    }

    internal static readonly BigDecimalObj NaN = new(NotANumber),
        PlusZero = new(ZeroSign),
        MinusZero = new(-ZeroSign),
        PlusInfinity = new(InfiniteSign),
        MinusInfinity = new(-InfiniteSign);

    internal static BigDecimalObj Zero(int sign) => sign < 0 ? MinusZero : PlusZero;

    internal static BigDecimalObj Infinity(int sign) => sign < 0 ? MinusInfinity : PlusInfinity;

    internal int Sign => Kind > 0 ? 1 : -1;
    internal bool IsNaN => Kind == NotANumber;
    internal bool IsZero => Math.Abs(Kind) == ZeroSign;
    internal bool IsInfinite => Math.Abs(Kind) == InfiniteSign;
    internal bool IsNumber => Math.Abs(Kind) == FiniteSign; // but not zero

    /// <summary>The number is Whole * 10 ** Low.</summary>
    Int128 Low => (Int128)Exponent - Digits;

    static long WordOf(Int128 exponent) => (long)(exponent > 0 ? (exponent + WordDigits - 1) / WordDigits : exponent / WordDigits);

    internal long Word => WordOf(Exponent);

    /// <summary>How many words CRuby needs for it.</summary>
    internal int Words => IsNumber ? (int)((WordDigits * (Int128)Word - Exponent + Digits + WordDigits - 1) / WordDigits) : 1;

    // ---- powers of ten and digits

    /// <summary>Complete from the start: a BigInteger is two fields, so another thread could see half of one that is written later.</summary>
    static readonly BigInteger[] powers = FirstPowers();

    static BigInteger[] FirstPowers()
    {
        var all = new BigInteger[1024];
        all[0] = 1;
        for (int i = 1; i < all.Length; i++)
            all[i] = all[i - 1] * 10;
        return all;
    }

    [ThreadStatic]
    static (int Of, BigInteger Value) lastPower;

    internal static BigInteger Power(Int128 n)
    {
        if (n < powers.Length)
            return powers[(int)n];
        if (n > 600_000_000) // a BigInteger has at most 2**31 bits
            throw Err(CNoMem, "failed to allocate memory");
        if (lastPower.Of != n)
            lastPower = ((int)n, BigInteger.Pow(10, (int)n));
        return lastPower.Value;
    }

    static int CountDigits(BigInteger x)
    {
        int least = (int)((x.GetBitLength() - 1) * 0.30102999566398120) + 1;
        return x >= Power(least) ? least + 1 : least;
    }

    /// <summary>The same number without zeros at the end of the digits.</summary>
    static (BigInteger, Int128) WithoutZeros(BigInteger whole, Int128 low)
    {
        const long Part = 1_000_000_000_000_000_000;
        if (whole.GetBitLength() > 1024 && whole.IsEven && (whole % Part).IsZero)
            for (long some = (long)BitOperations.RoundUpToPowerOf2((ulong)BigInteger.TrailingZeroCount(whole)); some > 18; some /= 2)
            {
                var less = BigInteger.DivRem(whole, Power(some), out var rest);
                if (rest.IsZero)
                    (whole, low) = (less, low + some);
            }
        while (whole.IsEven)
        {
            long end = (long)(whole % Part);
            int zeros = 0;
            for (; zeros < 18 && end % 10 == 0; end /= 10)
                zeros++;
            if (zeros == 0)
                break;
            (whole, low) = (whole / Power(zeros), low + zeros);
        }
        return (whole, low);
    }

    /// <summary>The number sign * whole * 10 ** low, for a whole of at least 1.</summary>
    /// <param name="word">The exponent that CRuby has in between, in words. It must not be too large either.</param>
    internal static BigDecimalObj Make(int sign, BigInteger whole, Int128 low, Int128? word = null)
    {
        (whole, low) = WithoutZeros(whole, low);
        int digits = CountDigits(whole);
        var exponent = low + digits;
        var own = exponent > 0 ? (exponent + WordDigits - 1) / WordDigits : exponent / WordDigits;
        if (own > MaxWord || word > MaxWord)
        {
            BigDecimal.Problem(BigDecimal.ForInfinity, "Exponent overflow");
            return Infinity(sign);
        }
        if (own < MinWord)
        {
            BigDecimal.Problem(BigDecimal.ForUnderflow, "Exponent underflow");
            return Zero(sign);
        }
        return new(sign * FiniteSign, whole, digits, (long)exponent);
    }

    internal static BigDecimalObj From(BigInteger x) => x.IsZero ? PlusZero : Make(x.Sign, BigInteger.Abs(x), 0);

    /// <param name="digits">How many to keep, or 0 for as many as it takes to tell the Float from others, but not more than 16.</param>
    internal static BigDecimalObj From(double x, int digits)
    {
        if (double.IsNaN(x))
            return NaN;
        int sign = double.IsNegative(x) ? -1 : 1;
        if (double.IsInfinity(x))
            return Infinity(sign);
        if (x == 0)
            return Zero(sign);
        if (digits == 0)
        {
            var text = Math.Abs(x).ToString("R", CultureInfo.InvariantCulture);
            int e = text.IndexOf('E'),
                power10 = e < 0 ? 0 : int.Parse(text.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            if (e >= 0)
                text = text[..e];
            if (text.IndexOf('.') is >= 0 and var point)
                (text, power10) = (text.Remove(point, 1), power10 - (text.Length - point - 1));
            text = text.TrimStart('0');
            if (text.Length > 16)
                (text, power10) = (text[..16], power10 + text.Length - 16);
            return Make(sign, ulong.Parse(text, CultureInfo.InvariantCulture), power10);
        }
        long bits = BitConverter.DoubleToInt64Bits(x);
        int power = (int)(bits >> 52 & 0x7ff);
        long mantissa = bits & 0xfffffffffffff;
        if (power == 0)
            power = 1;
        else
            mantissa |= 1L << 52;
        power -= 1075;
        var exact = power >= 0 ? Make(sign, (BigInteger)mantissa << power, 0) : Make(sign, mantissa * BigInteger.Pow(5, -power), power);
        return exact.Keep(digits, Rounding.HalfEven);
    }

    // ---- calculations. What is not a number or zero has been dealt with

    internal BigDecimalObj Copy() => new(Kind, Whole, Digits, Exponent);

    internal BigDecimalObj Negated() => IsNaN ? this : IsZero ? Zero(-Sign) : IsInfinite ? Infinity(-Sign) : new(-Kind, Whole, Digits, Exponent);

    internal static int CompareSize(BigDecimalObj a, BigDecimalObj b)
    {
        if (a.Exponent != b.Exponent)
            return a.Exponent.CompareTo(b.Exponent);
        return a.Digits == b.Digits ? a.Whole.CompareTo(b.Whole)
            : a.Digits < b.Digits ? (a.Whole * Power(b.Digits - a.Digits)).CompareTo(b.Whole)
            : a.Whole.CompareTo(b.Whole * Power(a.Digits - b.Digits));
    }

    /// <param name="digits">How many will be kept, or 0 for all.</param>
    internal static BigDecimalObj Add(BigDecimalObj a, BigDecimalObj b, int signOfB, long digits = 0)
    {
        if (digits > 0)
            (a, b) = (WithoutGap(a, b, digits), WithoutGap(b, a, digits));
        var low = Int128.Min(a.Low, b.Low);
        BigInteger x = a.Low == low ? a.Whole : a.Whole * Power(a.Low - low),
            y = b.Low == low ? b.Whole : b.Whole * Power(b.Low - low);
        var sum = a.Sign == signOfB ? x + y : x - y;
        return sum.IsZero ? PlusZero : Make(sum.Sign * a.Sign, BigInteger.Abs(sum), low, (Int128)Math.Max(a.Word, b.Word) + 1);
    }

    /// <summary>If x is far below all digits that count in a sum with y, it is only there for the rounding. A larger one does that, too, and does not need all the zeros
    /// in between.</summary>
    static BigDecimalObj WithoutGap(BigDecimalObj x, BigDecimalObj y, long digits)
    {
        const int enough = 1000;
        var last = Int128.Min(y.Low, (Int128)y.Exponent - digits) - enough;
        return x.Exponent < last ? new(x.Kind, BigInteger.One, 1, (long)last) : x;
    }

    internal static BigDecimalObj Multiply(BigDecimalObj a, BigDecimalObj b) =>
        Make(a.Sign * b.Sign, a.Whole * b.Whole, a.Low + b.Low, (Int128)a.Word + b.Word);

    /// <summary>The quotient with so many digits, rounded.</summary>
    internal static BigDecimalObj Divide(BigDecimalObj a, BigDecimalObj b, long digits, Rounding mode)
    {
        // CRuby calculates a few more words, without rounding
        long last = (digits + WordDigits - 1) / WordDigits,
            words = last + 2;
        var word = (Int128)a.Word - b.Word + 1;
        var low = (word - words) * WordDigits;
        var shift = a.Low - b.Low - low;
        var quotient = shift >= 0 ? BigInteger.DivRem(a.Whole * Power(shift), b.Whole, out var rest) : BigInteger.DivRem(a.Whole, b.Whole * Power(-shift), out rest);
        if (!rest.IsZero && BigDecimal.Newer)
            (quotient, low) = (quotient * 10 + 1, low - 1); // for the rounding to see that there is more
        else if (!rest.IsZero)
        {
            // and marks the word after those digits, if it could look like zero or half, for the rounding to see that there is more
            long below = (CountDigits(quotient) + WordDigits - 1) / WordDigits - 1 - last;
            var unit = Power(below * WordDigits);
            var part = (int)(quotient / unit % 1_000_000_000);
            if (part is 0 or 500_000_000)
                quotient += unit;
        }
        var result = Make(a.Sign * b.Sign, quotient, low, Int128.Max(word, (Int128)a.Word + 1));
        return result.Keep(digits, mode);
    }

    /// <summary>The quotient without a fraction and the rest, for sizes without a sign.</summary>
    internal static BigInteger DivideWhole(BigDecimalObj a, BigDecimalObj b, out BigDecimalObj rest)
    {
        rest = a;
        if (a.Exponent < b.Exponent)
            return BigInteger.Zero;
        var low = Int128.Min(a.Low, b.Low);
        BigInteger x = a.Low == low ? a.Whole : a.Whole * Power(a.Low - low),
            y = b.Low == low ? b.Whole : b.Whole * Power(b.Low - low);
        var quotient = BigInteger.DivRem(x, y, out var left);
        rest = left.IsZero ? PlusZero : Make(a.Sign, left, low);
        return quotient;
    }

    /// <summary>With so many digits.</summary>
    internal BigDecimalObj Keep(Int128 digits, Rounding mode)
    {
        if (!IsNumber || digits >= Digits)
            return this;
        // CRuby does not look at whole words that are missing on the left
        if (digits - Exponent + WordDigits * (Int128)Word < 0 && mode is not (Rounding.Ceiling or Rounding.Floor) && !(mode == Rounding.Up && BigDecimal.Newer))
            return Zero(Sign);
        var cut = Digits - digits;
        BigInteger kept = BigInteger.Zero,
            rest = Whole;
        int half = -1; // how the rest compares to half
        if (digits >= 0)
        {
            var unit = Power(cut);
            if (digits > 0)
                kept = BigInteger.DivRem(Whole, unit, out rest);
            half = (rest * 2).CompareTo(unit);
        }
        bool up = mode switch
        {
            Rounding.Up => !rest.IsZero,
            Rounding.HalfUp => half >= 0,
            Rounding.HalfDown => half > 0,
            Rounding.HalfEven => half > 0 || half == 0 && !kept.IsEven,
            Rounding.Ceiling => !rest.IsZero && Sign > 0,
            Rounding.Floor => !rest.IsZero && Sign < 0,
            _ => false,
        };
        if (up)
            kept += 1;
        return kept.IsZero ? Zero(Sign) : Make(Sign, kept, Low + cut);
    }

    /// <summary>With so many digits after the point.</summary>
    internal BigDecimalObj Round(long places, Rounding mode) => Keep((Int128)Exponent + places, mode);

    internal BigDecimalObj Fraction()
    {
        if (!IsNumber || Exponent <= 0)
            return this;
        if (Exponent >= Digits)
            return Zero(Sign);
        var rest = Whole % Power(Digits - Exponent);
        return rest.IsZero ? Zero(Sign) : Make(Sign, rest, Low);
    }

    internal BigDecimalObj Shifted(long places) => !IsNumber || places == 0 ? this : Make(Sign, Whole, Low + places);

    internal Value ToInteger()
    {
        if (!IsNumber || Exponent <= 0)
            return 0L;
        if (Low < 0)
            return Big(Whole / Power(-Low) * Sign);
        return Low == 0 ? Big(Whole * Sign) : Send(Big(Whole * Sign), "*", Send(10L, "**", Big((BigInteger)Low)));
    }

    internal double ToFloat()
    {
        if (IsNaN)
            return double.NaN;
        if (IsInfinite)
            return Sign * double.PositiveInfinity;
        if (IsZero)
            return Sign < 0 ? -0.0 : 0.0;
        double x = 0;
        bool large = Exponent > 400;
        if (!large && Exponent > -400)
        {
            x = double.Parse($"{Whole}E{Low}", CultureInfo.InvariantCulture);
            large = double.IsInfinity(x);
        }
        if (large)
            BigDecimal.Problem(BigDecimal.ForInfinity, "BigDecimal to Float conversion");
        else if (x == 0)
            BigDecimal.Problem(BigDecimal.ForUnderflow, "BigDecimal to Float conversion");
        return Sign * (large ? double.PositiveInfinity : x);
    }

    internal Value ToRational() =>
        IsZero ? Send(Main, "Rational", 0L)
        : Low < 0 ? Send(Main, "Rational", Big(Whole * Sign), Send(10L, "**", Big((BigInteger)(-Low))))
        : Send(Main, "Rational", ToInteger());

    // ---- text

    string Special(string plus) =>
        IsNaN ? "NaN"
        : IsInfinite ? Sign < 0 ? "-Infinity" : plus + "Infinity"
        : IsZero ? Sign < 0 ? "-0.0" : plus + "0.0"
        : null;

    /// <summary>All digits, without point and exponent.</summary>
    internal string DigitText() => IsZero ? "0" : IsInfinite ? "Infinity" : IsNaN ? "NaN" : Whole.ToString(CultureInfo.InvariantCulture);

    /// <param name="plus">What is before a number that is not negative.</param>
    /// <param name="group">After how many digits comes a space, or 0.</param>
    internal string Text(string plus = "", int group = 0)
    {
        if (Special(plus) is { } name)
            return name;
        var text = new StringBuilder(Digits + 24).Append(Sign < 0 ? "-" : plus).Append("0.");
        Grouped(text, DigitText(), group, 0);
        return text.Append('e').Append(Exponent.ToString(CultureInfo.InvariantCulture)).ToString();
    }

    /// <summary>The same without an exponent.</summary>
    internal string PlainText(string plus, int group)
    {
        if (Special(plus) is { } name)
            return name;
        if (Exponent > 1_000_000_000 || Exponent < -1_000_000_000)
            throw Err(CNoMem, "failed to allocate memory");
        var digits = DigitText();
        int point = (int)Exponent;
        var text = new StringBuilder().Append(Sign < 0 ? "-" : plus);
        if (point <= 0)
        {
            text.Append("0.");
            Grouped(text, new string('0', -point) + digits, group, 0);
        }
        else
        {
            Grouped(text, digits.Length > point ? digits[..point] : digits.PadRight(point, '0'), group, point);
            text.Append('.');
            Grouped(text, digits.Length > point ? digits[point..] : "0", group, 0);
        }
        return text.ToString();
    }

    /// <param name="fromRight">The length if the first group is the one that can be shorter.</param>
    static void Grouped(StringBuilder text, string digits, int group, int fromRight)
    {
        int first = group == 0 || group >= digits.Length ? digits.Length : fromRight % group is > 0 and var some ? some : group;
        text.Append(digits, 0, first);
        for (int i = first; i < digits.Length; i += group)
            text.Append(' ').Append(digits, i, Math.Min(group, digits.Length - i));
    }

    // ---- reading text

    static bool IsSpace(int c) => c is ' ' or >= 9 and <= 13;

    static bool IsDigit(int c) => c is >= '0' and <= '9';

    /// <summary>Null if the text is not a number, which only counts if strict.</summary>
    /// <param name="strict">Or else what follows a number does not matter, and a text without one is zero.</param>
    internal static BigDecimalObj Read(ReadOnlySpan<byte> s, bool strict)
    {
        int j = 0;
        while (j < s.Length && IsSpace(s[j]))
            j++;
        foreach (var (name, value) in new[] { ("Infinity", PlusInfinity), ("+Infinity", PlusInfinity), ("-Infinity", MinusInfinity), ("NaN", NaN) })
        {
            if (s.Length - j < name.Length || Encoding.Latin1.GetString(s.Slice(j, name.Length)) != name)
                continue;
            int end = j + name.Length;
            while (end < s.Length && IsSpace(s[end]))
                end++;
            if (end == s.Length)
                return value;
        }
        if (j < s.Length && s[j] == '#')
            j++;
        int sign = 1;
        if (j < s.Length && s[j] is (byte)'-' or (byte)'+')
            sign = s[j++] == '-' ? -1 : 1;
        var digits = new StringBuilder(s.Length);
        bool over = false; // the rest does not matter
        if (!Digit(s, ref j, digits, strict, true, ref over))
            return strict ? null : PlusZero;
        int before = digits.Length;
        if (!over && j < s.Length && s[j] == '.')
        {
            j++;
            if (!Digit(s, ref j, digits, strict, false, ref over))
                return null;
        }
        var exponent = new StringBuilder();
        bool hasExponent = false;
        if (!over && j < s.Length && s[j] is (byte)'e' or (byte)'E' or (byte)'d' or (byte)'D')
        {
            hasExponent = true;
            j++;
            if (j < s.Length && s[j] is (byte)'-' or (byte)'+')
                exponent.Append((char)s[j++]);
            int none = exponent.Length;
            if (!Digit(s, ref j, exponent, strict, false, ref over))
                return null;
            if (exponent.Length == none)
                exponent.Clear();
        }
        if (strict)
        {
            while (j < s.Length && IsSpace(s[j]))
                j++;
            if (j < s.Length || digits.Length == 0 || hasExponent && exponent.Length == 0)
                return null;
        }
        return FromText(sign, digits.ToString(), before, exponent.Length == 0 ? BigInteger.Zero : BigInteger.Parse(exponent.ToString(), CultureInfo.InvariantCulture));
    }

    /// <summary>Reads digits, which may have single underscores in between. False if there is another underscore.</summary>
    static bool Digit(ReadOnlySpan<byte> s, ref int j, StringBuilder to, bool strict, bool whole, ref bool over)
    {
        int from = to.Length;
        for (; j < s.Length; j++)
        {
            if (!strict && IsSpace(s[j]))
            {
                over = true;
                return true;
            }
            if (s[j] == '_')
            {
                // one at the end is right after the digits of the whole part only
                if (to.Length > from && (j + 1 < s.Length ? IsDigit(s[j + 1]) || whole && IsSpace(s[j + 1]) : whole))
                    continue;
                over = true;
                return !strict && !(whole && to.Length == from);
            }
            if (!IsDigit(s[j]))
                return true;
            to.Append((char)s[j]);
        }
        return true;
    }

    static BigDecimalObj FromText(int sign, string digits, int before, BigInteger exponent)
    {
        var some = digits.AsSpan().TrimStart('0');
        int zeros = digits.Length - some.Length;
        if (some.Length == 0)
            return Zero(sign);
        // CRuby counts the exponent before it looks at zeros after the point
        var first = exponent + before - Math.Min(zeros, before);
        var last = first + (WordDigits - (long)(first % WordDigits)) % WordDigits;
        if (last > long.MaxValue || last > MaxWord * WordDigits || exponent < long.MinValue || last < MinWord * WordDigits - (WordDigits - 1))
        {
            if (last < 0)
                return Zero(sign);
            BigDecimal.Problem(BigDecimal.ForInfinity, "exponent overflow");
            return Infinity(sign);
        }
        return Make(sign, BigInteger.Parse(some.TrimEnd('0'), CultureInfo.InvariantCulture), (Int128)exponent + before - digits.Length + some.Length - some.TrimEnd('0').Length);
    }
}
