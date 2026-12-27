using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>Array methods that take no block. The others are in prelude.rb.</summary>
public static partial class RT
{
    static RArray Ar(Value v) => (RArray)v.O;

    static RArray MutA(Value v)
    {
        if (v.O.Frozen)
            Fz(v.O);
        return (RArray)v.O;
    }

    static RArray ArrOf(IEnumerable<Value> e) => new(e.ToArray());

    static Value[] Copy(RArray a) => a.Sp.ToArray();

    internal static void SetAll(RArray a, Value[] v)
    {
        a.A = v;
        a.L = v.Length;
    }

    const long MaxArray = 1L << 60;

    /// <summary>Up to this size set operations compare with eql? alone and never call hash, as CRuby does.</summary>
    const int Small = 16;

    static bool HasEql(RArray a, Value v)
    {
        for (int i = 0; i < a.L; i++)
            if (Eql(a.A[i], v))
                return true;
        return false;
    }

    static RArray Once(IEnumerable<Value> all)
    {
        var r = new RArray();
        foreach (var v in all)
            if (!HasEql(r, v))
                r.Push(v);
        return r;
    }

    [BuiltinFrame("Array#shuffle!")]
    sealed class Shuffle : Code
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value CallN(Value s, Proc b, Value[] a)
        {
            var generator = Nil;
            if (a.Length > 0 && a[^1].O is RHash { IsKw: true } options)
            {
                a = a[..^1];
                foreach (var (k, v) in options.Items())
                    generator =
                        k.O == RSymbol.Get("random") ? v
                        : throw Err(CArgumentError, "unknown keyword: " + Inspect(k));
            }
            if (a.Length > 0)
                throw ArgErr(a.Length, 0);
            var x = MutA(s);
            int len = x.L;
            for (int i = len; i > 1; i--)
            {
                int j = (int)DrawBelow(i, generator);
                if (x.L != len) // by the generator
                    throw Err(CRuntimeError, "modified during shuffle");
                (x.A[i - 1], x.A[j]) = (x.A[j], x.A[i - 1]);
            }
            return s;
        }
    }

    static void ArrB()
    {
        var c = CArray;
        Def(c, "shuffle!", new Shuffle());
        D1(Sing(c), "try_convert", (s, a) => TryConvert<RArray>(a, "to_ary", "Array") ?? Nil);
        DA(Sing(c), "[]", 0, -1, (s, b, a) =>
            new RArray((Value[])a.Clone()) { Class = (RClass)s.O }
        );
        DA(c, "__init", 0, 2, (s, b, a) =>
        {
            var arr = MutA(s);
            if (a.Length == 0)
            {
                SetAll(arr, []);
                return s;
            }
            if (a.Length == 1 && !IsI(a[0]) && TryAry(a[0]) is { } o)
            {
                SetAll(arr, Copy(o));
                return s;
            }
            var v = new Value[ArraySize(a[0])];
            Array.Fill(v, a.Length > 1 ? a[1] : Nil);
            SetAll(arr, v);
            return s;
        });
        D1(c, "__size", (s, a) => (long)ArraySize(a));
        F1 replace = (s, a) =>
        {
            var arr = MutA(s);
            SetAll(arr, Copy(ToAry(a)));
            return s;
        };
        D1(c, "replace", replace);
        D1(c, "initialize_copy", replace);

        // ---- reading
        FN aref = (s, b, a) =>
        {
            var arr = Ar(s);
            if (a.Length == 2)
                return SubArray(arr, ToLong(a[0]), ToLong(a[1]));
            if (a[0].O is RRange r)
                return RangeOf(r, arr.L) is { } q
                    ? new RArray(arr.A[q.Start..(q.Start + q.Length)])
                    : Nil;
            if (a[0].O is RObject && ClassOf(a[0]).Real().Label == "Enumerator::ArithmeticSequence")
                return Send(s, "__aref_seq", a[0]);
            return arr.Get(ToLong(a[0]));
        };
        DA(c, "[]", 1, 2, aref);
        DA(c, "slice", 1, 2, aref);
        D1(c, "at", (s, a) => Ar(s).Get(ToLong(a)));
        DA(c, "[]=", 2, 3, (s, b, a) =>
        {
            var arr = MutA(s);
            long i,
                n;
            if (a.Length == 3)
            {
                i = ToLong(a[0]);
                n = ToLong(a[1]);
                if (n < 0)
                    throw Err(CIndexError, $"negative length ({n})");
                if (i < -arr.L)
                    throw Err(CIndexError, $"index {i} too small for array; minimum: -{arr.L}");
                if (i < 0)
                    i += arr.L;
            }
            else if (a[0].O is RRange r)
            {
                long from = r.A.IsNil ? 0 : ToLong(r.A),
                    to = r.B.IsNil ? -1 : ToLong(r.B);
                i = from < 0 ? from + arr.L : from;
                if (i < 0)
                    throw Err(CRangeError, $"{Inspect(a[0])} out of range");
                if (to < 0)
                    to += arr.L;
                n = Math.Max(0, to - i + (r.Ex && !r.B.IsNil ? 0 : 1));
            }
            else
            {
                i = ToLong(a[0]);
                if (i >= MaxArray)
                    throw Err(CIndexError, $"index {i} too big");
                arr.Set(i, a[1]);
                return a[1];
            }
            SpliceArray(arr, i, n, TryAry(a[^1]) is { } y ? Copy(y) : [a[^1]]);
            return a[^1];
        });
        DA(c, "first", 0, 1, (s, b, a) =>
            a.Length == 0 ? Ar(s).Get(0) : new RArray(Ar(s).A[..Upto(a[0], Ar(s).L)])
        );
        DA(c, "last", 0, 1, (s, b, a) =>
            a.Length == 0
                ? Ar(s).Get(-1)
                : new RArray(Ar(s).A[(Ar(s).L - Upto(a[0], Ar(s).L))..Ar(s).L])
        );
        D1(c, "take", (s, a) =>
            new RArray(Ar(s).A[..Upto(a, Ar(s).L, "attempt to take negative size")])
        );
        D1(c, "drop", (s, a) =>
            new RArray(Ar(s).A[Upto(a, Ar(s).L, "attempt to drop negative size")..Ar(s).L])
        );
        DA(c, "values_at", 0, -1, (s, b, a) =>
        {
            var arr = Ar(s);
            var o = new RArray();
            foreach (var x in a)
                if (x.O is RRange r)
                {
                    if (RangeOf(r, arr.L) is not { } q)
                        continue;
                    long end = r.B.IsNil ? arr.L - 1 : ToLong(r.B);
                    if (end < 0)
                        end += arr.L;
                    if (r.Ex && !r.B.IsNil)
                        end--;
                    for (long i = q.Start; i <= end; i++)
                        o.Push(arr.Get(i));
                }
                else
                    o.Push(arr.Get(ToLong(x)));
            return o;
        });
        DA(c, "dig", 1, -1, (s, b, a) =>
        {
            var v = Ar(s).Get(ToLong(a[0]));
            if (a.Length == 1 || v.IsNil)
                return v;
            return Responds(v, "dig")
                ? Send(v, "dig", a[1..])
                : throw Err(CTypeError, $"{Named(v)} does not have #dig method");
        });
        F0 size = s => (long)Ar(s).L;
        D0(c, "length", size);
        D0(c, "size", size);
        D0(c, "empty?", s => Ar(s).L == 0);
        D1(c, "include?", (s, a) =>
        {
            var arr = Ar(s);
            for (int i = 0; i < arr.L; i++)
            {
                var v = arr.A[i];
                // two integers are equal only when identical
                if (v.O == null && a.O == null ? v.N == a.N : Eq(v, a))
                    return true;
            }
            return false;
        });
        foreach (var (n, k) in new[] { ("assoc", 0), ("rassoc", 1) })
            D1(c, n, (s, a) =>
            {
                foreach (var x in Copy(Ar(s)))
                    if (TryAry(x) is { } p && p.L > k && Eq(k == 0 ? p.A[k] : p.A[k], a))
                        return p;
                return Nil;
            });
        D0(c, "to_a", s => s.O.Class.Real() == CArray ? s : new RArray(Copy(Ar(s))));
        D0(c, "to_ary", s => s);
        D0(c, "deconstruct", s => s);
        D0(c, "hash", s => (long)BuiltinHash(s));
        foreach (var n in new[] { "inspect", "to_s" })
            D0(c, n, s => Ar(s).L == 0 ? AsciiStr("[]") : V(Inspect(s)));

        // ---- adding and removing
        D1(c, "<<", (s, a) =>
        {
            MutA(s).Push(a);
            return s;
        });
        foreach (var n in new[] { "push", "append" })
            DA(c, n, 0, -1, (s, b, a) =>
            {
                var arr = MutA(s);
                foreach (var v in a)
                    arr.Push(v);
                return s;
            });
        DA(c, "pop", 0, 1, (s, b, a) =>
        {
            var arr = MutA(s);
            if (a.Length > 0)
            {
                int n = Upto(a[0], arr.L);
                var r = new RArray(arr.A[(arr.L - n)..arr.L]);
                arr.L -= n;
                return r;
            }
            if (arr.L == 0)
                return Nil;
            var v = arr.A[--arr.L];
            arr.A[arr.L] = default;
            return v;
        });
        DA(c, "shift", 0, 1, (s, b, a) =>
        {
            var arr = MutA(s);
            int n = a.Length > 0 ? Upto(a[0], arr.L) : 1;
            if (a.Length == 0 && arr.L == 0)
                return Nil;
            Value r = a.Length > 0 ? new RArray(arr.A[..n]) : arr.A[0];
            Array.Copy(arr.A, n, arr.A, 0, arr.L - n);
            Array.Clear(arr.A, arr.L - n, n);
            arr.L -= n;
            return r;
        });
        foreach (var n in new[] { "unshift", "prepend" })
            DA(c, n, 0, -1, (s, b, a) =>
            {
                SpliceArray(MutA(s), 0, 0, a);
                return s;
            });
        DA(c, "insert", 1, -1, (s, b, a) =>
        {
            var arr = MutA(s);
            long i = ToLong(a[0]);
            if (a.Length == 1)
                return s;
            if (i < -arr.L - 1)
                throw Err(CIndexError, $"index {i} too small for array; minimum: -{arr.L + 1}");
            SpliceArray(arr, i < 0 ? i + arr.L + 1 : i, 0, a[1..]);
            return s;
        });
        DA(c, "concat", 0, -1, (s, b, a) =>
        {
            var arr = MutA(s);
            foreach (var v in a.Select(x => Copy(ToAry(x))).ToArray().SelectMany(x => x))
                arr.Push(v);
            return s;
        });
        D0(c, "clear", s =>
        {
            SetAll(MutA(s), []);
            return s;
        });
        D1(c, "delete_at", (s, a) =>
        {
            var arr = MutA(s);
            long i = ToLong(a);
            if (i < 0)
                i += arr.L;
            if (i < 0 || i >= arr.L)
                return Nil;
            var v = arr.A[i];
            SpliceArray(arr, i, 1, []);
            return v;
        });
        DA(c, "slice!", 1, 2, (s, b, a) =>
        {
            var arr = MutA(s);
            long i,
                n;
            if (a.Length == 2)
                (i, n) = (ToLong(a[0]), ToLong(a[1]));
            else if (a[0].O is RRange r)
            {
                if (RangeOf(r, arr.L) is not { } q)
                    return Nil;
                (i, n) = q;
            }
            else
                return Send(s, "delete_at", ToLong(a[0]));
            var part = SubArray(arr, i, n);
            if (part.O is RArray p && p.L > 0)
                SpliceArray(arr, i < 0 ? i + arr.L : i, p.L, []);
            return part;
        });
        D1(c, "__trunc", (s, a) =>
        {
            var arr = MutA(s);
            arr.L = (int)Math.Min(arr.L, a.N);
            return s;
        });

        // ---- combining
        D1(c, "+", (s, a) => new RArray([.. Ar(s).Sp, .. ToAry(a).Sp]));
        D1(c, "*", (s, a) =>
        {
            if (TryStr(a) is { } sep)
                return Send(s, "join", sep);
            long n = ToLong(a);
            if (n < 0)
                throw Err(CArgumentError, "argument must be non-negative");
            var arr = Ar(s);
            if (n * (double)arr.L > int.MaxValue / 16)
                throw Err(CArgumentError, "argument too big");
            var r = new Value[arr.L * n];
            for (int i = 0; i < n; i++)
                arr.Sp.CopyTo(r.AsSpan(i * arr.L));
            return new RArray(r);
        });
        RArray Minus(RArray x, RArray y)
        {
            if (y.L <= Small)
                return ArrOf(Copy(x).Where(v => !HasEql(y, v)));
            var h = new HashSet<Value>(Copy(y), VCmp.I);
            return ArrOf(Copy(x).Where(v => !h.Contains(v)));
        }
        RArray And(RArray x, RArray y)
        {
            if (x.L <= Small && y.L <= Small)
                return Once(Copy(x).Where(v => HasEql(y, v)));
            var h = new HashSet<Value>(Copy(y), VCmp.I);
            return ArrOf(Copy(x).Distinct(VCmp.I).Where(h.Contains));
        }
        D1(c, "-", (s, a) => Minus(Ar(s), ToAry(a)));
        D1(c, "&", (s, a) => And(Ar(s), ToAry(a)));
        RArray Or(IEnumerable<Value> all)
        {
            var v = all.ToArray();
            return v.Length <= Small ? Once(v) : ArrOf(v.Distinct(VCmp.I));
        }
        D1(c, "|", (s, a) => Or(Copy(Ar(s)).Concat(Copy(ToAry(a)))));
        DA(c, "difference", 0, -1, (s, b, a) =>
            a.Aggregate(new RArray(Copy(Ar(s))), (x, y) => Minus(x, ToAry(y)))
        );
        DA(c, "intersection", 0, -1, (s, b, a) =>
            a.Length == 0 ? Or(Copy(Ar(s))) : a.Aggregate(Ar(s), (x, y) => And(x, ToAry(y)))
        );
        DA(c, "union", 0, -1, (s, b, a) =>
            Or(Copy(Ar(s)).Concat(a.SelectMany(x => Copy(ToAry(x)))))
        );
        D1(c, "intersect?", (s, a) => And(Ar(s), ToAry(a)).L > 0);
        DA(c, "__product", 0, -1, (s, b, a) =>
        {
            var lists = a.Select(x => Copy(ToAry(x))).Prepend(Copy(Ar(s))).ToArray();
            if (lists.Aggregate(1.0, (x, l) => x * l.Length) > int.MaxValue / 16)
                throw Err(CRangeError, "too big to product");
            IEnumerable<Value[]> r =
            [
                [],
            ];
            foreach (var l in lists)
                r = r.SelectMany(p => l.Select(v => (Value[])[.. p, v])).ToArray();
            return ArrOf(r.Select(p => (Value)new RArray(p)));
        });
        D0(c, "transpose", s =>
        {
            var rows = Copy(Ar(s)).Select(ToAry).ToArray();
            if (rows.Length == 0)
                return new RArray();
            foreach (var r in rows)
                if (r.L != rows[0].L)
                    throw Err(CIndexError, $"element size differs ({r.L} should be {rows[0].L})");
            return ArrOf(
                Enumerable.Range(0, rows[0].L).Select(i => (Value)ArrOf(rows.Select(r => r.A[i])))
            );
        });
        DA(c, "join", 0, 1, (s, b, a) =>
        {
            if (Ar(s).L == 0)
                return AsciiStr("");
            var sep = a.Length > 0 && !a[0].IsNil ? ToStr(a[0]) : GvGet("$,").O as RString;
            var o = new RString(new byte[32], 0) { Enc = REnc.Ascii };
            bool first = true;
            Join(o, Ar(s), sep, ref first);
            return o;
        });
        D1(c, "==", (s, a) => Eq(s, a));
        D1(c, "eql?", (s, a) => BuiltinEql(s, a));
        D1(c, "<=>", (s, a) => TryAry(a) is { } o ? Cmp(s, o) : Nil);
        DA(c, "pack", 0, -1, (s, b, a) => Pack(Ar(s), a));

        // ---- rearranging
        D0(c, "reverse", s => ArrOf(Copy(Ar(s)).Reverse()));
        D0(c, "reverse!", s =>
        {
            MutA(s).Sp.Reverse();
            return s;
        });
        Value[] Rotated(RArray arr, Value[] a)
        {
            long by = a.Length > 0 ? ToLong(a[0]) : 1;
            if (arr.L == 0)
                return [];
            int n = (int)((by % arr.L + arr.L) % arr.L);
            return [.. arr.A[n..arr.L], .. arr.A[..n]];
        }
        DA(c, "rotate", 0, 1, (s, b, a) => new RArray(Rotated(Ar(s), a)));
        DA(c, "rotate!", 0, 1, (s, b, a) =>
        {
            var arr = MutA(s);
            SetAll(arr, Rotated(arr, a));
            return s;
        });
        D0(c, "compact", s => ArrOf(Copy(Ar(s)).Where(v => !v.IsNil)));
        D0(c, "compact!", s => Shrunk(s, Copy(MutA(s)).Where(v => !v.IsNil)));
        DA(c, "flatten", 0, 1, (s, b, a) => Flatten(Ar(s), a, out _));
        DA(c, "flatten!", 0, 1, (s, b, a) =>
        {
            var arr = MutA(s);
            var r = Flatten(arr, a, out bool changed);
            if (!changed)
                return Nil;
            SetAll(arr, Copy(r));
            return s;
        });
        D0(c, "__uniq", s => ArrOf(Copy(Ar(s)).Distinct(VCmp.I)));
        D0(c, "__sort", s =>
        {
            var x = Copy(Ar(s));
            if (x.All(v => v.O == null) && !BopRedef)
                Array.Sort(x, (p, q) => p.N.CompareTo(q.N));
            else
                MergeSort(x, CmpI);
            return new RArray(x);
        });
        DA(c, "__sortb", 0, 0, (s, b, a) =>
        {
            var x = Copy(Ar(s));
            MergeSort(x, (p, q) => SortResult(Un(b.Call2(b.Self, null, p, q)), p, q));
            return new RArray(x);
        });
        D0(c, "__own_each?", s => OwnEach(s, CArray));
        // sorts by an array of keys computed beforehand
        D1(c, "__sort_keys", (s, a) =>
        {
            var x = Copy(Ar(s));
            var keys = Copy(Ar(a));
            if (keys.Length != x.Length)
                throw Err(CRuntimeError, "array modified during sort_by");
            var pairs = new (Value K, int I)[x.Length];
            for (int i = 0; i < x.Length; i++)
                pairs[i] = (keys[i], i);
            if (keys.All(k => k.O == null) && !BopRedef)
                Array.Sort(pairs, (p, q) =>
                    p.K.N != q.K.N ? p.K.N.CompareTo(q.K.N) : p.I.CompareTo(q.I)
                );
            else
            {
                var order = Enumerable.Range(0, x.Length).Select(i => new Value((long)i)).ToArray();
                MergeSort(order, (p, q) => CmpI(keys[p.N], keys[q.N]));
                return ArrOf(order.Select(i => x[i.N]));
            }
            return ArrOf(pairs.Select(p => x[p.I]));
        });
        DA(c, "__minmax", 1, 1, (s, b, a) =>
        {
            var arr = Ar(s);
            if (arr.L == 0)
                return Nil;
            var m = arr.A[0];
            int want = (int)a[0].N;
            for (int i = 1; i < arr.L; i++)
                if (Math.Sign(CmpI(arr.A[i], m)) == want)
                    m = arr.A[i];
            return m;
        });
        D1(c, "__sum", (s, a) => Sum(Ar(s), a));
        D1(c, "__comb", (s, a) =>
        {
            var x = Copy(Ar(s));
            var o = new RArray();
            void Go(int i, Value[] p)
            {
                if (p.Length == a.N)
                    o.Push(new RArray(p));
                else
                    for (int j = i; j <= x.Length - (a.N - p.Length); j++)
                        Go(j + 1, [.. p, x[j]]);
            }
            Go(0, []);
            return o;
        });
        D1(c, "__perm", (s, a) =>
        {
            var x = Copy(Ar(s));
            var o = new RArray();
            void Go(int[] p)
            {
                if (p.Length == a.N)
                    o.Push(new RArray(p.Select(i => x[i]).ToArray()));
                else
                    for (int j = 0; j < x.Length; j++)
                        if (Array.IndexOf(p, j) < 0)
                            Go([.. p, j]);
            }
            Go([]);
            return o;
        });
        foreach (var (n, ordered) in new[] { ("__rcomb", true), ("__rperm", false) })
            D1(c, n, (s, a) =>
            {
                var x = Copy(Ar(s));
                var o = new RArray();
                void Go(int i, Value[] p)
                {
                    if (p.Length == a.N)
                        o.Push(new RArray(p));
                    else
                        for (int j = ordered ? i : 0; j < x.Length; j++)
                            Go(j, [.. p, x[j]]);
                }
                Go(0, []);
                return o;
            });
    }

    // ---- helpers

    static int ArraySize(Value v)
    {
        long n = ToLong(v);
        if (n < 0)
            throw Err(CArgumentError, "negative array size");
        return n < int.MaxValue / 16 ? (int)n : throw Err(CArgumentError, "array size too big");
    }

    static int Upto(Value v, int len, string negative = "negative array size")
    {
        long n = ToLong(v);
        return n < 0 ? throw Err(CArgumentError, negative) : (int)Math.Min(n, len);
    }

    static Value SubArray(RArray a, long i, long n)
    {
        if (i < 0)
            i += a.L;
        return i < 0 || i > a.L || n < 0
            ? Nil
            : new RArray(a.A[(int)i..(int)Math.Min(a.L, i + Math.Min(n, a.L))]);
    }

    internal static void SpliceArray(RArray a, long at, long n, Value[] v)
    {
        if (at >= MaxArray || at + v.Length > int.MaxValue / 8)
            throw Err(CIndexError, $"index {at} too big");
        if (at >= a.L)
        {
            var g = new Value[at + v.Length];
            a.Sp.CopyTo(g);
            for (int i = a.L; i < at; i++)
                g[i] = Nil;
            v.CopyTo(g, at);
            SetAll(a, g);
            return;
        }
        n = Math.Min(n, a.L - at);
        int len = (int)(a.L - n + v.Length);
        var r = len <= a.A.Length ? a.A : new Value[Math.Max(len, a.L * 2)];
        if (r != a.A)
            Array.Copy(a.A, r, at);
        Array.Copy(a.A, at + n, r, at + v.Length, a.L - at - n);
        v.CopyTo(r, at);
        if (len < a.L)
            Array.Clear(r, len, a.L - len);
        a.A = r;
        a.L = len;
    }

    static Value Shrunk(Value s, IEnumerable<Value> left)
    {
        var v = left.ToArray();
        var a = Ar(s);
        if (v.Length == a.L)
            return Nil;
        SetAll(a, v);
        return s;
    }

    static RArray Flatten(RArray a, Value[] args, out bool changed)
    {
        long depth = args.Length == 0 || args[0].IsNil ? -1 : ToLong(args[0]);
        var o = new RArray();
        bool any = false;
        var path = new HashSet<RArray>(ReferenceEqualityComparer.Instance);
        void Go(RArray x, long d)
        {
            if (!path.Add(x))
                throw Err(CArgumentError, "tried to flatten recursive array");
            for (int i = 0; i < x.L; i++)
                if (d != 0 && x.A[i].O != null && TryAry(x.A[i]) is { } y)
                {
                    any = true;
                    Go(y, d - 1);
                }
                else
                    o.Push(x.A[i]);
            path.Remove(x);
        }
        Go(a, depth);
        changed = any;
        return o;
    }

    [ThreadStatic]
    static HashSet<RArray> joining;

    static void Join(RString o, RArray a, RString sep, ref bool first)
    {
        joining ??= new(ReferenceEqualityComparer.Instance);
        if (!joining.Add(a))
            throw Err(CArgumentError, "recursive array join");
        try
        {
            for (int i = 0; i < a.L; i++)
            {
                var v = a.A[i];
                RString t = v.O as RString;
                if (t == null && v.O is RObject)
                    t = TryStr(v);
                if (t == null && TryAry(v) is { } y)
                {
                    if (y.L == 0 && !first && sep != null || y.L == 0 && i > 0 && sep != null)
                        StrAppend(o, sep);
                    else if (y.L == 0)
                        first = false;
                    if (y.L > 0)
                        Join(o, y, sep, ref first);
                    continue;
                }
                if (!first && sep != null)
                    StrAppend(o, sep);
                t ??= StrOf(v);
                if (first && t.L == 0 && o.L == 0)
                    o.Enc = t.Enc;
                first = false;
                StrAppend(o, t);
            }
        }
        finally
        {
            joining.Remove(a);
        }
    }

    static int SortResult(Value r, Value p, Value q)
    {
        if (r.O == null)
            return Math.Sign(r.N);
        if (r.IsNil)
            throw Err(
                CArgumentError,
                $"comparison of {Named(p)} with {(q.O == null || q.IsNil || q.IsFlo ? Inspect(q) : Named(q))} failed"
            );
        return Truthy(Send(r, ">", 0L)) ? 1
            : Truthy(Send(r, "<", 0L)) ? -1
            : 0;
    }

    /// <summary>Unlike Array.Sort, copes with comparisons that contradict each other or raise.</summary>
    static void MergeSort(Value[] a, Comparison<Value> cmp)
    {
        if (a.Length < 2)
            return;
        var t = new Value[a.Length];
        void Go(int lo, int hi)
        {
            if (hi - lo < 8)
            {
                for (int i = lo + 1; i < hi; i++)
                {
                    var x = a[i];
                    int j = i;
                    for (; j > lo && cmp(a[j - 1], x) > 0; j--)
                        a[j] = a[j - 1];
                    a[j] = x;
                }
                return;
            }
            int m = (lo + hi) / 2;
            Go(lo, m);
            Go(m, hi);
            if (cmp(a[m - 1], a[m]) <= 0)
                return;
            Array.Copy(a, lo, t, lo, hi - lo);
            for (int i = lo, l = lo, r = m; i < hi; i++)
                a[i] = r >= hi || l < m && cmp(t[l], t[r]) <= 0 ? t[l++] : t[r++];
        }
        Go(0, a.Length);
    }

    /// <summary>Array#sum: exact for integers, compensated (Kahan-Babuska) once a float turns up.</summary>
    static Value Sum(RArray a, Value init)
    {
        var v = init;
        int i = 0;
        for (; i < a.L && IsI(v) && IsI(a.A[i]); i++)
            v = v.O == null && a.A[i].O == null ? AddFix(v, a.A[i]) : Big(BI(v) + BI(a.A[i]));
        if (i < a.L && (IsI(v) || v.IsFlo) && a.A[i].IsFlo || v.IsFlo)
        {
            double f = DD(v),
                c = 0;
            for (; i < a.L; i++)
            {
                var y = a.A[i];
                if (!IsN(y))
                    break;
                double x = DD(y);
                if (double.IsNaN(f))
                    continue;
                if (!double.IsFinite(x))
                {
                    f =
                        double.IsFinite(f) || f.Equals(x) ? x
                        : double.IsNaN(x) || double.IsInfinity(f) && f != x ? double.NaN
                        : f;
                    c = 0;
                    continue;
                }
                if (!double.IsFinite(f))
                    continue;
                double t = f + x;
                c += Math.Abs(f) >= Math.Abs(x) ? f - t + x : x - t + f;
                f = t;
            }
            v = f + c;
        }
        for (; i < a.L; i++)
            v = Send(v, "+", a.A[i]);
        return v;
    }
}
