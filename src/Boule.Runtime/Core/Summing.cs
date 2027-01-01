using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// What `sum` has so far. As in CRuby, Integers and Rationals are added exactly at first. From the first Float on, the numbers are added as Floats whose
/// errors are made up for (Kahan-Babuska). Anything else is added with +.
/// </summary>
public sealed class Summing : RBasic
{
    enum By
    {
        Exactly,

        /// <summary>Nothing has come yet. Only used if the sum of an Array starts with a Float.</summary>
        Nothing,
        Floats,
        Plus,
    }

    By by;
    readonly bool ofEach;

    /// <summary>Added to value while the numbers are exact: nearly always all there is.</summary>
    long small;
    Value value;

    /// <summary>The same for Rationals, 0 if there were none.</summary>
    Value rational;

    /// <summary>A Float that the sum of an Array starts with, 0 for others. It is added after the numbers that are exact.</summary>
    Value first;
    double sum,
        error;

    /// <param name="ofEach">For the sum of Enumerable. After a + it looks again at what it has, while that of Array stays with +.</param>
    internal Summing(Value start, bool ofEach)
    {
        this.ofEach = ofEach;
        Class = RT.CPrimitive;
        value = start;
        if (start.O == null) // most of them
            return;
        Start(start);
        if (!start.IsFlo)
            return;
        if (ofEach)
            (by, sum) = (By.Floats, start.D);
        else
            (by, value, first) = (By.Nothing, 0, start);
    }

    void Start(Value v)
    {
        value = v;
        // What comes before the first Float is added exactly, also if this is a Float
        by = RT.IsN(v) || RT.IsRational(v) ? By.Exactly : By.Plus;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Add(Value v)
    {
        if (v.O == null && by == By.Exactly)
        {
            long all = small + v.N;
            if (((small ^ all) & (v.N ^ all)) >= 0)
            {
                small = all;
                return;
            }
        }
        AddOther(v);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void AddOther(Value v)
    {
        if (by == By.Nothing)
            by = By.Exactly;
        if (by == By.Floats)
        {
            if (v.IsFlo)
            {
                AddFloat(v.D);
                return;
            }
            if (RT.IsI(v) || RT.IsRational(v))
            {
                AddFloat(RT.DD(v));
                return;
            }
            (by, value) = (By.Plus, sum); // without the error
        }
        else if (by == By.Exactly)
        {
            if (RT.IsRational(v))
            {
                rational = rational.O == null ? v : RT.Send(rational, "+", v);
                return;
            }
            AddExact();
            if (RT.IsI(v))
            {
                value = Exact(v, value);
                return;
            }
            if (v.IsFlo)
            {
                (by, sum, error) = (By.Floats, RT.DD(value), 0);
                if (first.IsFlo)
                    AddFloat(first.D);
                AddFloat(v.D);
                return;
            }
            (by, value) = (By.Plus, WithFirst);
        }
        value = RT.Send(value, "+", v);
        if (ofEach)
            Start(value);
    }

    static Value Exact(Value a, Value b) => RT.IsI(a) && RT.IsI(b) ? RT.Big(RT.BI(a) + RT.BI(b)) : RT.Send(a, "+", b);

    void AddExact()
    {
        if (small != 0)
            value = Exact(small, value);
        if (rational.O != null)
            value = RT.Send(rational, "+", value);
        (small, rational) = (0, default);
    }

    Value WithFirst => first.IsFlo ? first.D + RT.DD(value) : value;

    void AddFloat(double x)
    {
        double before = sum;
        if (double.IsNaN(before))
            return;
        if (!double.IsFinite(x))
        {
            sum = double.IsInfinity(before) && !before.Equals(x) ? double.NaN : x;
            return;
        }
        if (!double.IsFinite(before))
            return;
        double all = before + x;
        error += Math.Abs(before) >= Math.Abs(x) ? before - all + x : x - all + before;
        sum = all;
    }

    internal Value Result()
    {
        if (by == By.Floats)
            return sum + error;
        if (by == By.Nothing)
            return first;
        if (by == By.Plus)
            return value;
        AddExact();
        return WithFirst;
    }
}
