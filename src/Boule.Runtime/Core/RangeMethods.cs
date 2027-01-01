using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>Range methods that take no block, and the arithmetic of `step`. The others are in prelude.rb.</summary>
public static partial class RT
{
    static RRange Rn(Value v) => (RRange)v.O;

    /// <summary>What `<=>` says about the two, or 1 if they cannot be compared.</summary>
    static int OrderOfEnds(Value a, Value b)
    {
        if (a.O == null && b.O == null && !ownOrder)
            return a.N.CompareTo(b.N);
        var r = HoldsNumber(a) && !ownOrder ? Cmp(a, b) : Order(a, b);
        return r.IsNil ? 1 : SortResult(r, a, b);
    }

    /// <summary>Raises an error if the ends of a range cannot be compared.</summary>
    static void CheckEnds(Value a, Value b)
    {
        if ((a.O != null || b.O != null) && !(a.O is RString && a.O.Class == CString && b.O is RString && !ownOrder) && !a.IsNil && !b.IsNil && Order(a, b).IsNil)
            throw Err(CArgumentError, "bad value for range");
    }

    static bool Covers(RRange r, Value v) =>
        (r.A.IsNil || OrderOfEnds(r.A, v) <= 0) && (r.B.IsNil || OrderOfEnds(v, r.B) <= (r.Ex ? -1 : 0));

    static bool CoversRange(RRange r, RRange o)
    {
        if (!r.B.IsNil && o.B.IsNil || !r.A.IsNil && o.A.IsNil)
            return false;
        if (!o.A.IsNil && !o.B.IsNil && OrderOfEnds(o.A, o.B) > (o.Ex ? -1 : 0))
            return false;
        if (!o.A.IsNil && !Covers(r, o.A))
            return false;
        int end;
        if (!r.B.IsNil && !o.B.IsNil)
        {
            var c = Order(r.B, o.B);
            if (c.IsNil)
                return false;
            end = SortResult(c, r.B, o.B);
        }
        else
            end = OrderOfEnds(r.B, o.B);
        if (r.Ex == o.Ex)
            return end >= 0;
        if (r.Ex)
            return end > 0;
        if (end >= 0)
            return true;
        // 1..4 covers 1...5
        Value max;
        try
        {
            max = Send(o, "max");
        }
        catch (RubyError e) when (e.Exc.Class.Is(CTypeError))
        {
            return false;
        }
        return !max.IsNil && OrderOfEnds(r.B, max) >= 0;
    }

    /// <summary>Whether a value lies in a range if it lies between the ends. .NET objects have no `succ` to go through the elements with.</summary>
    static bool IsLinear(Value v) => IsN(v) || v.O is NetObject || v.O is RObject && (ClassOf(v).Is(CNumeric) || ClassOf(v).Is(CTime));

    static bool ActsAsInteger(Value v) => v.O is RObject && Responds(v, "to_int") && IsI(Send(v, "to_int"));

    /// <summary>Range#include?. Null if the elements have to be looked at one by one.</summary>
    static bool? Includes(RRange r, Value v)
    {
        if (IsLinear(r.A) || IsLinear(r.B) || ActsAsInteger(r.A) || ActsAsInteger(r.B))
            return Covers(r, v);
        if (r.A.O is RString && r.B.O is RString)
        {
            var (a, b) = (ToStr(r.A), ToStr(r.B));
            if (v.IsNil || TryStr(v) is not { } s)
                return false;
            if (a.L == 1 && b.L == 1 && a.Enc.AsciiCompatible && b.Enc.AsciiCompatible && s.Enc.AsciiCompatible)
            {
                if (s.L != 1)
                    return false;
                byte x = a.B[0],
                    y = b.B[0],
                    c = s.B[0];
                if ((x | y | c) < 128)
                    return x <= c && (r.Ex ? c < y : c <= y);
            }
            return null;
        }
        if (r.A.IsNil && r.B.IsNil && IsLinear(v))
            return true;
        if (r.A.IsNil || r.B.IsNil)
            throw Err(CTypeError, "cannot determine inclusion in beginless/endless ranges");
        return null;
    }

    [BuiltinFrame("Range#include?")]
    sealed class RangeInclude : Code
    {
        public RangeInclude()
        {
            Arity = 1;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value s, Proc b, Value v) => Includes(Rn(s), v) ?? Send(s, "__include_element?", v);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a) => a.Length == 1 ? Call1(s, b, a[0]) : throw ArgErr(a.Length, 1);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACall1(Value s, Proc b, Value v) =>
            Includes(Rn(s), v) ?? await ClassOf(s).Find("__include_element?").ACall1(s, null, v);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Task<Value> ACallN(Value s, Proc b, Value[] a) => a.Length == 1 ? ACall1(s, b, a[0]) : throw ArgErr(a.Length, 1);
    }

    internal static double ToDouble(Value v) =>
        v.O is RString || v.IsNil || v.O == TrueO || v.O == FalseO
            ? throw Err(CTypeError, $"no implicit conversion to float from {(v.O is RString ? "string" : Inspect(v))}")
            : DD(v);

    /// <summary>How many Floats there are from one to another, allowing for rounding errors, as CRuby counts them.</summary>
    static double FloatSteps(double from, double to, double step, bool withoutEnd)
    {
        if (step == 0)
            return double.PositiveInfinity;
        if (double.IsInfinity(step))
            return (step > 0 ? from <= to : from >= to) ? 1 : 0;
        const double epsilon = 2.2204460492503131e-16;
        double n = (to - from) / step,
            error = (Math.Abs(from) + Math.Abs(to) + Math.Abs(to - from)) / Math.Abs(step) * epsilon;
        if (error > 0.5)
            error = 0.5;
        if (withoutEnd ? n <= 0 : n < 0)
            return 0;
        n = withoutEnd ? n < 1 ? 0 : Math.Floor(n - error) : Math.Floor(n + error);
        double next = (n + 1) * step + from;
        if (from < to ? withoutEnd ? next < to : next <= to : from > to && (withoutEnd ? next > to : next >= to))
            n++;
        return n + 1;
    }

    static void RangeB()
    {
        var c = CRange;
        c.Allocator = k => new RRange(k);
        DA(c, "initialize", 2, 3, (s, b, a) =>
        {
            Fz(s.O);
            var r = Rn(s);
            if (r.Ready)
                throw NameErr("'initialize' called twice", s, RSymbol.Get("initialize"));
            CheckEnds(a[0], a[1]);
            r.Set(a[0], a[1], a.Length > 2 && Truthy(a[2]));
            return Nil;
        });
        D1(c, "initialize_copy", (s, from) =>
        {
            Fz(s.O);
            if (from.O is not RRange o || o.Class.Real() != s.O.Class.Real())
                throw Err(CTypeError, "initialize_copy should take same class object");
            var r = Rn(s);
            if (r.Ready)
                throw NameErr("'initialize' called twice", s, RSymbol.Get("initialize"));
            if (o.Ready)
                r.Copy(o);
            return s;
        });
        c.M["initialize"].V = c.M["initialize_copy"].V = Vis.Private;
        D0(c, "begin", s => Rn(s).A);
        D0(c, "end", s => Rn(s).B);
        D0(c, "exclude_end?", s => Rn(s).Ex);
        D1(c, "==", (s, a) => Eq(s, a));
        D1(c, "eql?", (s, a) => Eql(s, a));
        D0(c, "hash", s => (long)HashOf(s));
        D0(c, "inspect", s => InspectContainer(s));
        Def(c, "===", new Bi1((s, a) => Covers(Rn(s), a)).Apart());
        Def(c, "cover?", new Bi1((s, a) => a.O is RRange o ? CoversRange(Rn(s), o) : Covers(Rn(s), a)).Apart());
        Def(c, "include?", new RangeInclude());
        Also(c, "include?", "member?");
        // the elements, if they are Integers and the program has not changed how to get them; else nil
        D0(c, "__integers", s =>
        {
            var r = Rn(s);
            if (r.A.O != null || r.B.O != null || BopRedef || !OwnEach(s, CRange))
                return Nil;
            var n = (Int128)r.B.N - r.A.N + (r.Ex ? 0 : 1);
            if (n > Array.MaxLength)
                return Nil;
            var all = new Value[Math.Max(0, (int)n)];
            for (int i = 0; i < all.Length; i++)
                all[i] = r.A.N + i;
            return new RArray(all);
        });
        D0(c, "__own_each?", s => OwnEach(s, CRange));

        var prim = Sing(CPrimitive);
        D1(prim, "shown", (s, a) => V(Shown(a)));
        D1(prim, "double", (s, a) => ToDouble(a));
        // for a class whose objects only come from methods of others: no allocate, dup or clone
        D1(prim, "no_allocator", (s, a) =>
        {
            ((RClass)a.O).Allocator = k => throw Err(CTypeError, $"allocator undefined for {k.Label}");
            return Nil;
        });
        // what CRuby keeps in a word. Beyond that some of its methods go other ways
        D1(prim, "fixnum?", (s, a) => a.O == null && a.N is >= -(1L << 62) and < 1L << 62);
        DA(prim, "float_steps", 4, 4, (s, b, a) =>
        {
            double n = FloatSteps(ToDouble(a[0]), ToDouble(a[1]), ToDouble(a[2]), Truthy(a[3]));
            return double.IsFinite(n) ? FloorOf(n) : n;
        });
        // the elements of an array that an ArithmeticSequence stands for: nil if there are none, false if the sequence is out of range
        DA(prim, "slice_steps", 5, 5, (s, b, a) =>
        {
            var all = Ar(a[0]).ToArray();
            var (from, to, step, withoutEnd) = (a[1], a[2], ToLong(a[3]), Truthy(a[4]));
            if (step < 0)
            {
                if (withoutEnd && !to.IsNil)
                    (to, withoutEnd) = (ToLong(to) + 1, false);
                (from, to) = (to, from);
            }
            long start = from.IsNil ? 0 : ToLong(from),
                end = to.IsNil ? -1 : ToLong(to);
            bool strict = step is < -1 or > 1;
            if (start < 0)
                start += all.Length;
            if (start < 0 || start > all.Length)
                return strict ? false : Nil;
            if (end < 0)
                end += all.Length;
            if ((!withoutEnd || to.IsNil) && end < long.MaxValue)
                end++;
            if (strict && end - start > all.Length)
                return false;
            long n = Math.Max(0, Math.Min(end, all.Length) - start);
            if (n == 0)
                return new RArray();
            if (step == 0)
                throw Err(CArgumentError, "slice step cannot be zero");
            var result = new List<Value>();
            if (step > 0)
                for (long i = 0; i < n; i = step < n - i ? i + step : n)
                    result.Add(all[start + i]);
            else
                for (long i = n - 1; i >= 0; i = step < -i ? -1 : i + step)
                    result.Add(all[start + i]);
            return new RArray([.. result]);
        });
    }
}
