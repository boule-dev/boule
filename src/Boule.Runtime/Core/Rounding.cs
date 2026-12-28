using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>round, floor, ceil and truncate of Integer and Float, and Integer#fdiv. It follows numeric.c.</summary>
public static partial class RT
{
    enum Rounding
    {
        Up, // the middle goes away from zero
        Down,
        Even,
        Floor,
        Ceil,
        Truncate,
    }

    /// <summary>One of these methods. The usual calls, with nothing or an Integer, need no array.</summary>
    [StackTraceHidden]
    sealed class RoundCode : Code
    {
        readonly Rounding how;
        readonly Func<Value, Rounding, int, Value> round;

        public RoundCode(Rounding how, Func<Value, Rounding, int, Value> round) =>
            (this.how, this.round, MaxArgs) = (how, round, 1);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Call0(Value s, Proc b) => round(s, how, 0);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Call1(Value s, Proc b, Value digits) =>
            digits.O == null ? round(s, how, Digits(digits)) : CallN(s, b, [digits]);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value CallN(Value s, Proc b, Value[] a)
        {
            var options = how == Rounding.Up ? Options(ref a) : null;
            if (a.Length == 0 && !s.IsFlo)
                return s; // even with a wrong option
            var mode = how == Rounding.Up ? HalfMode(options) : how;
            if (a.Length > 1)
                throw ArgErr(a.Length, "0..1");
            return round(s, mode, a.Length == 0 ? 0 : Digits(a[0]));
        }

        static int Digits(Value v) => ToInt(v);
    }

    /// <summary>The option half: of round, for numbers in the middle: "up", "even" or "down".</summary>
    static Rounding HalfMode(RHash options)
    {
        return options != null && options.Try(RSymbol.Get("half"), out var v) ? HalfMode(v) : Rounding.Up;
    }

    static Rounding HalfMode(Value v)
    {
        if (v.IsNil)
            return Rounding.Up;
        var mode = v.O is RSymbol or RString ? Str(v) : null;
        return mode switch
        {
            "up" => Rounding.Up,
            "down" => Rounding.Down,
            "even" => Rounding.Even,
            _ => throw Err(CArgumentError, "invalid rounding mode: " + (mode ?? Inspect(v))),
        };
    }

    /// <summary>Rounds an Integer to a multiple of a power of ten if the number of digits is negative.</summary>
    static Value RoundInteger(Value s, Rounding how, int digits)
    {
        if (digits >= 0)
            return s;
        // The result is 0, or for floor and ceil maybe a power of ten, which must be possible to make
        if (how is Rounding.Floor or Rounding.Ceil)
        {
            if (s is { O: null, N: 0 } || digits < -1_000_000_000)
                return 0L;
        }
        else if (-0.415241 * digits - 0.125 > (s.O == null ? 8 : BI(s).GetByteCount() + 1))
            return 0L;
        if (s.O == null && digits >= -18)
        {
            long unit = PowerOfTen(-digits),
                low = FloorDiv(s.N, unit),
                rest = s.N - low * unit;
            bool up = GoesUp(how, rest.CompareTo(unit - rest), rest == 0, low % 2 == 0, s.N < 0);
            if (up)
                low++;
            return Math.Abs(low) <= long.MaxValue / unit ? low * unit : Big((BigInteger)low * unit);
        }
        else
        {
            var x = BI(s);
            var unit = BigInteger.Pow(10, -digits);
            var low = FDiv(x, unit);
            var rest = x - low * unit;
            bool up = GoesUp(how, rest.CompareTo(unit - rest), rest.IsZero, low.IsEven, x.Sign < 0);
            return Big((up ? low + 1 : low) * unit);
        }
    }

    static long PowerOfTen(int n)
    {
        long power = 1;
        while (n-- > 0)
            power *= 10;
        return power;
    }

    /// <summary>Whether a number between two multiples of the unit becomes the upper one.</summary>
    /// <param name="side">where it lies: below the middle, in the middle or above it</param>
    /// <param name="exact">it is the lower one itself</param>
    static bool GoesUp(Rounding how, int side, bool exact, bool lowEven, bool negative) =>
        how switch
        {
            Rounding.Floor => false,
            Rounding.Ceil => !exact,
            Rounding.Truncate => negative && !exact,
            _ when side != 0 => side > 0,
            Rounding.Even => !lowEven,
            Rounding.Down => negative,
            _ => !negative,
        };

    static Value FloatToInteger(double x) =>
        Math.Abs(x) < 9e18 ? (long)x
        : double.IsFinite(x) ? Big(new BigInteger(x))
        : throw Err(CFloatDomain, FloS(x));

    static Value RoundFloat(Value s, Rounding how, int digits)
    {
        double x = s.D;
        if (how == Rounding.Truncate)
            how = x > 0 ? Rounding.Floor : Rounding.Ceil;
        if (digits <= 0)
        {
            if (digits == 0)
                return FloatToInteger(how switch
                {
                    Rounding.Floor => Math.Floor(x),
                    Rounding.Ceil => Math.Ceiling(x),
                    _ => RoundScaled(x, 1, how),
                });
            var whole = FloatToInteger(
                how switch
                {
                    Rounding.Floor => Math.Floor(x),
                    Rounding.Ceil => Math.Ceiling(x),
                    _ => Math.Truncate(x),
                }
            );
            return RoundInteger(whole, how, digits);
        }
        if (x == 0 || !double.IsFinite(x))
            return s;
        int binary = Math.ILogB(x) + 1; // 0.5 <= |x| / 2**binary < 1
        if (digits >= 17 - (binary > 0 ? binary / 4 : binary / 3 - 1)) // x has no more digits
            return s;
        if (digits < -(binary > 0 ? binary / 3 + 1 : binary / 4) && !(how == Rounding.Floor && x < 0 || how == Rounding.Ceil && x > 0))
            return 0.0;
        if (digits >= 15) // the power of ten is not exact enough
            return Send(RoundExactly(Send(s, "to_r"), how, digits), "to_f");
        double unit = Math.Pow(10, digits);
        if (how == Rounding.Ceil)
            return Math.Ceiling(x * unit) / unit;
        if (how != Rounding.Floor)
            return RoundScaled(x, unit, how) / unit;
        double low = Math.Floor(x * unit),
            next = (low + 1) / unit;
        return next > x ? low / unit : next;
    }

    static Value RoundExactly(Value rational, Rounding how, int digits)
    {
        if (how is Rounding.Floor or Rounding.Ceil)
            return Send(rational, how == Rounding.Floor ? "floor" : "ceil", digits);
        var options = new RHash { IsKw = true };
        options.Set(RSymbol.Get("half"), RSymbol.Get(how.ToString().ToLowerInvariant()));
        return Send(rational, "round", digits, options);
    }

    /// <summary>x * unit as a whole number. x * unit is not exact, so the result is compared with x again.</summary>
    static double RoundScaled(double x, double unit, Rounding how)
    {
        if (how == Rounding.Even)
        {
            double size = Math.Abs(x),
                whole = Math.Truncate(size) * unit,
                part = (size - Math.Truncate(size)) * unit,
                low = Math.Floor(part),
                rest = part - low,
                up =
                    rest > 0.5 ? 1
                    : rest == 0.5 || (whole + low + 0.5) / unit <= size ? (whole + low) % 2
                    : 0;
            return Math.CopySign(whole + (low + up), x);
        }
        double near = Math.Round(x * unit, MidpointRounding.AwayFromZero);
        if (unit == 1 && how == Rounding.Up)
            return near;
        int away = x > 0 ? 1 : -1;
        if (how == Rounding.Up)
        {
            double middle = (near + 0.5 * away) / unit;
            return away > 0 ? middle <= x ? near + 1 : near : middle >= x ? near - 1 : near;
        }
        double before = (near - 0.5 * away) / unit;
        return away > 0 ? before >= x ? near - 1 : near : before <= x ? near + 1 : near;
    }

    /// <summary>The quotient of two Integers as a Float. The last bit can be wrong, but it is the one that CRuby gives.</summary>
    static double DivideAsFloats(BigInteger x, BigInteger y)
    {
        if (!y.IsZero && BigInteger.GreatestCommonDivisor(x, y) is { IsOne: false } common)
            (x, y) = (x / common, y / common);
        bool smallX = IsSmall(x),
            smallY = IsSmall(y);
        if (smallY && (smallX ? BigInteger.Abs(y) < 1L << 53 : double.IsFinite((double)x)))
            return (double)x / (double)y;
        // 64 bits of y and up to 192 of x
        int shiftY = Bits(y) - 64,
            shiftX = Bits(x) - 128;
        shiftX =
            shiftX > 64 ? shiftX - 64
            : shiftX > 0 ? 0
            : shiftX;
        return Math.ScaleB((double)((x >> shiftX) / (y >> shiftY)), shiftX - shiftY);

        static bool IsSmall(BigInteger n) => n >= -(1L << 62) && n < 1L << 62; // what CRuby keeps in a VALUE

        static int Bits(BigInteger n) => (int)BigInteger.Abs(n).GetBitLength();
    }

    static void BootRounding()
    {
        D1(CInteger, "fdiv", (s, a) =>
            IsI(a) ? DivideAsFloats(BI(s), BI(a))
            : a.IsFlo ? DD(s) / a.D
            : KernelFloat(Num("fdiv", s, a))
        );
        foreach (
            var (name, how) in new[]
            {
                ("round", Rounding.Up),
                ("floor", Rounding.Floor),
                ("ceil", Rounding.Ceil),
                ("truncate", Rounding.Truncate),
            }
        )
        {
            Def(CInteger, name, new RoundCode(how, RoundInteger));
            Def(CFloat, name, new RoundCode(how, RoundFloat));
        }
    }
}
