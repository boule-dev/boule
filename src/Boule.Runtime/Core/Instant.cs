using System.Numerics;

namespace Boule.Runtime;

/// <summary>
/// An exact number of seconds since 1970, or between two moments. Ruby keeps any fraction, as in Time.at(1/3r), so .NET's
/// DateTime, which counts tenths of a microsecond in the years 1 to 9999, is not enough.
/// </summary>
/// <param name="Seconds">Within Limit, so that the year fits into a long.</param>
/// <param name="Rest">What is left below a nanosecond, in nanoseconds; null for nothing, which it nearly always is.</param>
public readonly record struct Instant(Int128 Seconds, int Nanoseconds, Instant.Fraction Rest = null) : IComparable<Instant>
{
    const long Billion = 1_000_000_000;

    static readonly Int128 Limit = Int128.One << 86; // 2.5 * 10**18 years

    static Int128 Checked(Int128 seconds) =>
        seconds < Limit && seconds > -Limit ? seconds : throw RT.Err(RT.CRangeError, "argument out of Time range");

    /// <summary>In lowest terms, between 0 and 1.</summary>
    public sealed record Fraction(BigInteger Over, BigInteger Under);

    /// <summary>over / under seconds; under is positive.</summary>
    public static Instant Of(BigInteger over, BigInteger under)
    {
        var whole = Floor(over * Billion, under, out var rest);
        var seconds = Floor(whole, Billion, out var nanoseconds);
        if (BigInteger.Abs(seconds) > (BigInteger)Limit)
            seconds = (BigInteger)Limit; // for the error
        var checkedSeconds = Checked((Int128)seconds);
        if (rest.IsZero)
            return new(checkedSeconds, (int)nanoseconds);
        var g = BigInteger.GreatestCommonDivisor(rest, under);
        return new(checkedSeconds, (int)nanoseconds, new(rest / g, under / g));
    }

    static BigInteger Floor(BigInteger a, BigInteger b, out BigInteger rest)
    {
        var q = BigInteger.DivRem(a, b, out rest);
        if (rest.Sign >= 0)
            return q;
        rest += b;
        return q - 1;
    }

    /// <summary>In seconds, not in lowest terms.</summary>
    public (BigInteger Over, BigInteger Under) Ratio
    {
        get
        {
            var n = (BigInteger)Seconds * Billion + Nanoseconds;
            return Rest == null ? (n, Billion) : (n * Rest.Under + Rest.Over, Rest.Under * Billion);
        }
    }

    public bool IsWhole => Nanoseconds == 0 && Rest == null;

    /// <summary>The part below a second.</summary>
    public Instant Subsecond => this with { Seconds = 0 };

    public static Instant operator +(Instant a, Instant b)
    {
        if (a.Rest == null && b.Rest == null)
        {
            int n = a.Nanoseconds + b.Nanoseconds; // below 2 billion
            return n < Billion ? new(Checked(a.Seconds + b.Seconds), n) : new(Checked(a.Seconds + b.Seconds + 1), (int)(n - Billion));
        }
        var (x, y) = (a.Ratio, b.Ratio);
        return Of(x.Over * y.Under + y.Over * x.Under, x.Under * y.Under);
    }

    public static Instant operator -(Instant a) =>
        a.IsWhole ? new(-a.Seconds, 0)
        : a.Rest == null ? new(-a.Seconds - 1, (int)(Billion - a.Nanoseconds))
        : Of(-a.Ratio.Over, a.Ratio.Under);

    public static Instant operator -(Instant a, Instant b) => a + -b;

    public int CompareTo(Instant other)
    {
        int c = Seconds.CompareTo(other.Seconds);
        if (c == 0)
            c = Nanoseconds.CompareTo(other.Nanoseconds);
        if (c != 0 || Rest == other.Rest)
            return c;
        var (x, y) = (Rest ?? new(0, 1), other.Rest ?? new(0, 1));
        return (x.Over * y.Under).CompareTo(y.Over * x.Under);
    }

    /// <summary>With at most this many digits after the point.</summary>
    /// <param name="mode">AwayFromZero stands for the nearest, or up from the middle.</param>
    public Instant Round(int digits, MidpointRounding mode)
    {
        if (Rest == null && digits >= 9)
            return this;
        var (over, under) = Ratio;
        var unit = BigInteger.Pow(10, digits);
        over *= unit;
        if (mode == MidpointRounding.ToPositiveInfinity)
            over += under - 1;
        else if (mode == MidpointRounding.AwayFromZero)
            (over, under) = (2 * over + under, 2 * under);
        return Of(Floor(over, under, out _), unit);
    }

    /// <summary>The first digits after the point, not rounded.</summary>
    public string Digits(int count)
    {
        if (Rest == null)
        {
            var nine = Nanoseconds.ToString("D9");
            return count <= 9 ? nine[..count] : nine.PadRight(count, '0');
        }
        var (over, under) = Subsecond.Ratio;
        return (over * BigInteger.Pow(10, count) / under).ToString().PadLeft(count, '0');
    }
}
