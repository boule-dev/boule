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

    static Value[] Copy(RArray a) => a.ToArray();

    internal const long MaxArray = 1L << 60;

    /// <summary>Up to this size set operations compare with eql? alone and never call hash, as CRuby does.</summary>
    const int Small = 16;

    /// <summary>
    /// What a function finds out about an array that it only reads. If another thread changes the array meanwhile, it runs again on a
    /// copy: so in the end it has seen elements that were there at one time, as in Ruby, but usually nothing is copied. If the function
    /// calls methods written in Ruby, it runs only once: these may have changed the array, and in Ruby other threads can run meanwhile too.
    /// </summary>
    static T Whole<A, T>(RArray arr, A arg, Func<RArray, A, T> read)
    {
        if (!Threads)
            return read(arr, arg);
        bool Again(int seen) => !arr.IsStill(seen) && !(arg is Value v && RunsRuby(v)) && !RunsRuby(arr);
        int seen = arr.Version;
        try
        {
            var found = read(arr, arg);
            return Again(seen) ? read(arr.Settled, arg) : found;
        }
        catch (RubyError e) when (!e.FromOutside && Again(seen)) // perhaps because the elements did not go together
        {
            return read(arr.Settled, arg);
        }
    }

    /// <summary>Whole for a function that reads two arrays.</summary>
    static T Whole<T>(RArray x, RArray y, Func<RArray, RArray, T> read)
    {
        if (!Threads)
            return read(x, y);
        var (seenX, seenY) = (x.Version, y.Version);
        var found = read(x, y);
        return x.IsStill(seenX) && y.IsStill(seenY) || RunsRuby(x) || RunsRuby(y) ? found : read(x.Settled, y.Settled);
    }

    /// <summary>Whether comparing, hashing, adding or printing this may call a method that the program has defined.</summary>
    static bool RunsRuby(Value v, int depth = 0)
    {
        if (OwnEq || depth > 4)
            return true;
        if (RShared.IsPlain(v))
            return false;
        foreach (var name in calledOnElements)
            if (v.O.Class.Find(name) is { } m && !IsBuiltIn(name, m))
                return true;
        return v.O switch
        {
            RArray a => Array.Exists(a.ToArray(), x => RunsRuby(x, depth + 1)),
            RHash h => h.Items().Any(e => RunsRuby(e.K, depth + 1) || RunsRuby(e.V, depth + 1)),
            RRange r => RunsRuby(r.A, depth + 1) || RunsRuby(r.B, depth + 1),
            RStruct s => Enumerable.Range(0, s.Count).Any(i => RunsRuby(s.Slot(i).Get(), depth + 1)),
            SetObj s => RunsRuby(s.Items, depth + 1),
            _ => false,
        };
    }

    static readonly string[] calledOnElements =
    [
        "==",
        "eql?",
        "hash",
        "<=>",
        "to_s",
        "+",
        "coerce",
        "to_str",
        "to_ary",
        "to_hash",
        "respond_to?",
    ];

    /// <summary>Whether Boule comes with it, perhaps in prelude.rb, or it is a method of a .NET class.</summary>
    internal static bool IsBuiltIn(string name, Code m) =>
        m is NetMethod || m.Owner.M.IsSealed && m.Owner.M.Original(name, out var original) && original.Origin == m.Origin;

    /// <summary>v == a, where v is an element.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsElement(Value v, Value a) =>
        v.O == null && a.O == null && !BopRedef ? v.N == a.N // two integers are equal only when identical
        : v.O == TrueO || v.O == FalseO || v.O == NilO || v.O is RSymbol ? v.O == a.O
        : v.O == a.O && v.IsFlo && !BopRedef ? v.D == a.D || v.N == a.N // an identical NaN is found, as in CRuby
        : ElementEq(v, a);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool ElementEq(Value v, Value a)
    {
        if (Same(v, a))
            return true;
        if (v.O is RString s && a.O is RString t && s.Class == CString && !OwnEq)
            return StrEq(s, t);
        // unlike Eq, call the == that a subclass, a class or a single object has of its own
        return !OwnEq && (RShared.IsPlain(v) || v.O.Class == CArray || v.O.Class == CHash)
            ? Eq(v, a)
            : Truthy(Look(ownEq, v).Call1(v, null, a));
    }

    static readonly Site ownEq = new() { Name = "==", Fcall = true };

    /// <summary>Whether v.eql? one of the elements.</summary>
    static bool HasEql(RArray a, Value v)
    {
        for (int i = 0; a.TryGet(i, out var x); i++)
            if (Eql(v, x))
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
        public override Value RawN(Value s, Proc b, Value[] a)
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
            if (generator.IsNil)
            {
                x.Update(static all =>
                {
                    for (int i = all.Length; i > 1; i--)
                    {
                        int j = (int)DrawBelow(i, Nil);
                        (all[i - 1], all[j]) = (all[j], all[i - 1]);
                    }
                    return all;
                }, true);
                return s;
            }
            int len = x.Count;
            for (int i = len; i > 1; i--)
            {
                int j = (int)DrawBelow(i, generator);
                if (!x.TrySwap(i - 1, j, len)) // changed by the generator or another thread
                    throw Err(CRuntimeError, "modified during shuffle");
            }
            return s;
        }
    }

    /// <summary>The element, or RArray.Absent. Loops call this for each nil and false.</summary>
    sealed class ArrayAt : M1
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value s, Proc b, Value i)
        {
            var arr = Ar(s);
            return !Threads && (ulong)i.N < (ulong)arr.Count ? arr.Get(i.N) : arr.GetOrAbsent(i.N);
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
                arr.Replace([]);
                return s;
            }
            if (a.Length == 1 && !IsI(a[0]) && TryAry(a[0]) is { } o)
            {
                arr.Replace(o);
                return s;
            }
            var v = new Value[ArraySize(a[0])];
            Array.Fill(v, a.Length > 1 ? a[1] : Nil);
            arr.Replace(v);
            return s;
        });
        D1(c, "__size", (s, a) => (long)ArraySize(a));
        F1 replace = (s, a) =>
        {
            var arr = MutA(s);
            arr.Replace(ToAry(a));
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
                return arr.Slice(PlaceOf(r)) is { } part ? part : Nil;
            if (a[0].O is RObject && ClassOf(a[0]).Real().Label == "Enumerator::ArithmeticSequence")
                return Send(s, "__aref_seq", a[0]);
            return arr.Get(ToLong(a[0]));
        };
        DA(c, "[]", 1, 2, aref);
        DA(c, "slice", 1, 2, aref);
        D1(c, "at", (s, a) => Ar(s).Get(ToLong(a)));
        Value[] Elements(Value v) => TryAry(v) is { } y ? Copy(y) : [v];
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
                arr.Splice(i, n, Elements(a[2]));
            }
            else if (a[0].O is RRange r)
            {
                long from = r.A.IsNil ? 0 : ToLong(r.A),
                    to = r.B.IsNil ? -1 : ToLong(r.B);
                if (!arr.TrySpliceRange(from, to, r.Ex && !r.B.IsNil, Elements(a[1])))
                    throw Err(CRangeError, $"{Inspect(a[0])} out of range");
            }
            else
            {
                i = ToLong(a[0]);
                if (i >= MaxArray)
                    throw Err(CIndexError, $"index {i} too big");
                arr.Set(i, a[1]);
            }
            return a[^1];
        });
        DA(c, "first", 0, 1, (s, b, a) =>
            a.Length == 0 ? Ar(s).Get(0) : SubArray(Ar(s), 0, Upto(a[0], int.MaxValue))
        );
        DA(c, "last", 0, 1, (s, b, a) =>
            a.Length == 0
                ? Ar(s).Get(-1)
                : Ar(s).Slice(Place.Last(Upto(a[0], int.MaxValue)))
        );
        D1(c, "take", (s, a) =>
            SubArray(Ar(s), 0, Upto(a, int.MaxValue, "attempt to take negative size"))
        );
        D1(c, "drop", (s, a) =>
            Ar(s).Slice(Place.Count(Upto(a, int.MaxValue, "attempt to drop negative size"), int.MaxValue)) ?? new RArray()
        );
        DA(c, "values_at", 0, -1, (s, b, a) =>
        {
            // may run Ruby code
            Value[] places =
            [
                .. a.Select(x =>
                    x.O is RRange r
                        ? new RRange(r.A.IsNil ? 0L : ToLong(r.A), r.B.IsNil ? Nil : ToLong(r.B), r.Ex && !r.B.IsNil)
                        : (Value)ToLong(x)
                ),
            ];
            return Whole(Ar(s), places, static (arr, places) =>
            {
                var o = new RArray();
                int len = arr.Count;
                foreach (var x in places)
                    if (x.O is RRange r)
                    {
                        long start = r.A.N,
                            end = r.B.IsNil ? len - 1 : r.B.N;
                        if (start < 0 && (start += len) < 0)
                            throw Err(CRangeError, $"{Inspect(x)} out of range");
                        if (end < 0)
                            end += len;
                        if (r.Ex)
                            end--;
                        for (long i = start; i <= end; i++)
                            o.Push(arr.Get(i));
                    }
                    else
                        o.Push(arr.Get(x.N));
                return o;
            });
        });
        DA(c, "dig", 1, -1, (s, b, a) =>
        {
            var v = Ar(s).Get(ToLong(a[0]));
            if (a.Length == 1 || v.IsNil)
                return v;
            return CallIfAnswers(v, "dig", Copied(a.AsSpan(1)))
                ?? throw Err(CTypeError, $"{Named(v)} does not have #dig method");
        });
        F0 size = s => (long)Ar(s).Count;
        D0(c, "length", size);
        D0(c, "size", size);
        D0(c, "empty?", s => Ar(s).Count == 0);
        D1(c, "include?", (s, a) => Whole(Ar(s), a, static (arr, a) =>
        {
            for (int i = 0; arr.TryGet(i, out var v); i++)
                if (IsElement(v, a))
                    return true;
            return false;
        }));
        foreach (var (n, k) in new[] { ("assoc", 0), ("rassoc", 1) })
            D1(c, n, (s, a) =>
            {
                foreach (var x in Copy(Ar(s)))
                    if (TryAry(x) is { } p && p.TryGet(k, out var v) && (Same(v, a) || Eq(v, a)))
                        return p;
                return Nil;
            });
        D0(c, "to_a", s => s.O.Class.Real() == CArray ? s : new RArray(Copy(Ar(s))));
        D0(c, "to_ary", s => s);
        D0(c, "deconstruct", s => s);
        D0(c, "hash", s => (long)BuiltinHash(s));
        foreach (var n in new[] { "inspect", "to_s" })
            D0(c, n, s => InspectContainer(s));

        // ---- adding and removing
        D1(c, "<<", (s, a) =>
        {
            MutA(s).Push(a);
            return s;
        });
        foreach (var n in new[] { "push", "append" })
            DA(c, n, 0, -1, (s, b, a) =>
            {
                MutA(s).Push(a);
                return s;
            });
        DA(c, "pop", 0, 1, (s, b, a) =>
        {
            var arr = MutA(s);
            if (a.Length > 0)
                return new RArray(arr.Cut(Place.Last(Upto(a[0], int.MaxValue))));
            arr.TryPop(out var v);
            return v;
        });
        DA(c, "shift", 0, 1, (s, b, a) =>
        {
            var arr = MutA(s);
            if (a.Length > 0)
                return new RArray(arr.Cut(0, Upto(a[0], int.MaxValue)));
            arr.TryRemoveAt(0, out var v);
            return v;
        });
        foreach (var n in new[] { "unshift", "prepend" })
            DA(c, n, 0, -1, (s, b, a) =>
            {
                MutA(s).Splice(0, 0, a);
                return s;
            });
        DA(c, "insert", 1, -1, (s, b, a) =>
        {
            var arr = MutA(s);
            long i = ToLong(a[0]);
            if (a.Length > 1)
                arr.Insert(i, a[1..]);
            return s;
        });
        DA(c, "concat", 0, -1, (s, b, a) =>
        {
            var arr = MutA(s);
            arr.Push(a.Length == 1 ? Copy(ToAry(a[0])) : [.. a.SelectMany(x => Copy(ToAry(x)))]);
            return s;
        });
        D0(c, "clear", s =>
        {
            MutA(s).Replace([]);
            return s;
        });
        D1(c, "delete_at", (s, a) =>
        {
            MutA(s).TryRemoveAt(ToLong(a), out var v);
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
                var at = PlaceOf(r);
                return arr.Cut(at) is { } cut ? new RArray(cut) : Nil;
            }
            else
                return Send(s, "delete_at", ToLong(a[0]));
            return arr.Cut(i, n) is { } part ? new RArray(part) : Nil;
        });
        // for prelude.rb
        Def(c, "__at", new ArrayAt());
        // the first index of an element, or the last
        D1(c, "__index", (s, a) => Whole(Ar(s), a, static (arr, a) =>
        {
            for (int i = 0; arr.TryGet(i, out var v); i++)
                if (IsElement(v, a))
                    return (Value)(long)i;
            return Nil;
        }));
        D1(c, "__rindex", (s, a) => Whole(Ar(s), a, static (arr, a) =>
        {
            for (int i = arr.Count - 1; i >= 0; i--)
                if (!arr.TryGet(i, out var v))
                    i = Math.Min(i, arr.Count); // it has become shorter
                else if (IsElement(v, a))
                    return (Value)(long)i;
            return Nil;
        }));
        D1(c, "__count", (s, a) => Whole(Ar(s), a, static (arr, a) =>
        {
            long n = 0;
            for (int i = 0; arr.TryGet(i, out var v); i++)
                if (IsElement(v, a))
                    n++;
            return (Value)n;
        }));
        // how many elements are true, or not, but no more than a limit
        DA(c, "__true", 2, 2, (s, b, a) => Whole(Ar(s), a, static (arr, a) =>
        {
            long n = 0;
            for (int i = 0; n < a[1].N && arr.TryGet(i, out var v); i++)
                if (Truthy(v) == Truthy(a[0]))
                    n++;
            return (Value)n;
        }));
        // this array, or a copy if another thread could change it meanwhile
        D0(c, "__settled", s => Ar(s).Settled);
        // the elements at these indexes, or nil if there is no longer one at each
        DA(c, "__pick", 1, -1, (s, b, a) => Ar(s).Pick(a) is { } all ? new RArray(all) : Nil);
        DA(c, "__cut", 2, 2, (s, b, a) =>
        {
            MutA(s).Cut(a[0].N, a[1].N);
            return Nil;
        });
        DA(c, "__fill", 3, 3, (s, b, a) =>
        {
            if (a[1].O != null || a[1].N > int.MaxValue / 8)
                throw Err(CArgumentError, "argument too big");
            MutA(s).Fill((int)Math.Min(a[0].N, int.MaxValue), (int)a[1].N, a[2]);
            return s;
        });
        // Removes the elements equal to a value and returns [the last of them], or nil if there are none. False if that takes Ruby code
        D1(c, "__delete", (s, a) =>
            !RShared.IsPlain(a) || Ar(s).RemovePlain(a, out var last) is not { } found ? false
            : found ? new RArray([last])
            : Nil
        );
        // removes element i if it is still the same, and tells whether it was
        DA(c, "__delete_same", 2, 2, (s, b, a) => MutA(s).RemoveIf((int)a[0].N, a[1]));

        // ---- combining
        D1(c, "+", (s, a) =>
        {
            var y = ToAry(a);
            return new RArray([.. Ar(s).Now, .. y.Now]);
        });
        D1(c, "*", (s, a) =>
        {
            if (TryStr(a) is { } sep)
                return Send(s, "join", sep);
            long n = ToLong(a);
            if (n < 0)
                throw Err(CArgumentError, "negative argument");
            var arr = Ar(s).Now;
            if (n * (double)arr.Length > int.MaxValue / 16)
                throw Err(CArgumentError, "argument too big");
            var r = new Value[arr.Length * n];
            Repeat(arr, r.AsSpan());
            return new RArray(r);
        });
        RArray Minus(RArray x, RArray y)
        {
            y = y.Settled;
            if (y.Count <= Small)
                return ArrOf(Copy(x).Where(v => !HasEql(y, v)));
            var h = new HashSet<Value>(Copy(y), VCmp.I);
            return ArrOf(Copy(x).Where(v => !h.Contains(v)));
        }
        RArray And(RArray x, RArray y)
        {
            (x, y) = (x.Settled, y.Settled);
            if (x.Count <= Small && y.Count <= Small)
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
        D1(c, "intersect?", (s, a) => And(Ar(s), ToAry(a)).Count > 0);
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
            var rows = Copy(Ar(s)).Select(x => Copy(ToAry(x))).ToArray();
            if (rows.Length == 0)
                return new RArray();
            foreach (var r in rows)
                if (r.Length != rows[0].Length)
                    throw Err(CIndexError, $"element size differs ({r.Length} should be {rows[0].Length})");
            return ArrOf(
                Enumerable.Range(0, rows[0].Length).Select(i => (Value)ArrOf(rows.Select(r => r[i])))
            );
        });
        DA(c, "join", 0, 1, (s, b, a) =>
        {
            if (Ar(s).Count == 0)
                return AsciiStr("");
            var sep = a.Length > 0 && !a[0].IsNil ? ToStr(a[0]) : (GvGet("$,").O as RString)?.Settled;
            var o = new RString(new byte[32], 0) { Enc = REnc.Ascii };
            bool first = true;
            Join(o, Ar(s), sep, ref first);
            return o;
        });
        D1(c, "==", (s, a) => Eq(s, a));
        D1(c, "eql?", (s, a) => BuiltinEql(s, a));
        D1(c, "<=>", (s, a) => TryAry(a) is { } o ? Cmp(s, o) : Nil);
        DA(c, "pack", 0, -1, (s, b, a) => Pack(Ar(s).Settled, a));

        // ---- rearranging
        D0(c, "reverse", s => ArrOf(Copy(Ar(s)).Reverse()));
        D0(c, "reverse!", s =>
        {
            MutA(s).Reverse();
            return s;
        });
        static Value[] Rotated(Value[] all, long by)
        {
            if (all.Length == 0)
                return [];
            int n = (int)((by % all.Length + all.Length) % all.Length);
            return [.. all.AsSpan(n), .. all.AsSpan(0, n)];
        }
        DA(c, "rotate", 0, 1, (s, b, a) =>
        {
            long by = a.Length > 0 ? ToLong(a[0]) : 1;
            return new RArray(Rotated(Copy(Ar(s)), by));
        });
        DA(c, "rotate!", 0, 1, (s, b, a) =>
        {
            var arr = MutA(s);
            long by = a.Length > 0 ? ToLong(a[0]) : 1;
            arr.Update(all => Rotated(all, by), true);
            return s;
        });
        D0(c, "compact", s => ArrOf(Copy(Ar(s)).Where(v => !v.IsNil)));
        D0(c, "compact!", s => Shrink(MutA(s), static all => all.Where(v => !v.IsNil), true));
        DA(c, "flatten", 0, 1, (s, b, a) => Flatten(Ar(s), Depth(a), out _));
        DA(c, "flatten!", 0, 1, (s, b, a) =>
        {
            var arr = MutA(s);
            long depth = Depth(a);
            return arr.Update(all => Flatten(new RArray(all), depth, out bool changed) is var r && changed ? Copy(r) : null) ? s : Nil;
        });
        D0(c, "__uniq", s => ArrOf(Copy(Ar(s)).Distinct(VCmp.I)));
        D0(c, "__uniq!", s => Shrink(MutA(s), static all => all.Distinct(VCmp.I)));
        static Value[] Sorted(Value[] x)
        {
            if (!ownOrder && x.All(v => v.O == null))
                Array.Sort(x, (p, q) => p.N.CompareTo(q.N));
            else
                SortByOrder(x, x, null);
            return x;
        }
        D0(c, "__sort", s => new RArray(Sorted(Copy(Ar(s)))));
        D0(c, "__sort!", s =>
        {
            MutA(s).Update(Sorted);
            return s;
        });
        DA(c, "__sortb", 0, 0, (s, b, a) =>
        {
            var x = Copy(Ar(s));
            MergeSort(x, new ByBlock(b));
            return new RArray(x);
        });
        D0(c, "__own_each?", s => OwnEach(s, CArray));
        Def(c, "__fold", new InjectFold());
        // sorts by an array of keys computed beforehand. sort_by has made both, so nothing changes them
        D1(c, "__sort_keys", (s, a) =>
        {
            var x = Ar(s).Now;
            var keys = Ar(a).Now;
            var result = new Value[x.Length];
            if (!ownOrder && AreIntegers(keys))
            {
                var pairs = new (long Key, int I)[x.Length];
                for (int i = 0; i < x.Length; i++)
                    pairs[i] = (keys[i].N, i);
                Array.Sort(pairs, static (p, q) => p.Key != q.Key ? p.Key.CompareTo(q.Key) : p.I.CompareTo(q.I));
                for (int i = 0; i < result.Length; i++)
                    result[i] = x[pairs[i].I];
                return new RArray(result);
            }
            var (all, by) = (x.ToArray(), keys.ToArray());
            var order = new Value[all.Length];
            for (int i = 0; i < order.Length; i++)
                order[i] = (long)i;
            SortByOrder(order, by, by);
            for (int i = 0; i < result.Length; i++)
                result[i] = all[order[i].N];
            return new RArray(result);

            static bool AreIntegers(ReadOnlySpan<Value> keys)
            {
                foreach (var key in keys)
                    if (key.O != null)
                        return false;
                return true;
            }
        });
        // which is 2 for the largest, -2 for the smallest. With 1 and -1 each new element is asked about the best one so far, as Enumerable and [a, b].max
        // do it. 3 is for both in an Array, as Enumerable#minmax does it
        DA(c, "__minmax", 1, 1, (s, b, a) =>
        {
            return Whole(Ar(s), (int)a[0].N, static (arr, want) =>
                !arr.TryGet(0, out var first) ? want == 3 ? ArrOf([Nil, Nil]) : Nil
                : first.O is RString ? Find<SortsStrings>(arr, first, want)
                : first.O is RObject ? Find<SortsObjects>(arr, first, want)
                : first.O is RSymbol ? Find<SortsSymbols>(arr, first, want)
                : Find<SortsOthers>(arr, first, want));

            static Value Find<K>(RArray arr, Value m, int want)
            {
                if (want == 3)
                    return Both<K>(arr);
                var order = new ByOrder<K>();
                bool asksNew = want is 1 or -1;
                int better = asksNew ? want : want / -2;
                for (int i = 1; arr.TryGet(i, out var v); i++)
                    if (Math.Sign(asksNew ? order.Compare(v, m) : order.Compare(m, v)) == better)
                        m = v;
                return m;
            }

            // two at a time, and only the lower one with the lowest and the higher one with the highest
            static Value Both<K>(RArray arr)
            {
                var order = new ByOrder<K>();
                Value low = Nil,
                    high = Nil;
                for (int i = 0; arr.TryGet(i, out var p); i += 2)
                {
                    var q = p;
                    if (arr.TryGet(i + 1, out var next) && order.Compare(p, next) is not 0 and var way)
                        (p, q) = way < 0 ? (p, next) : (next, p);
                    if (i == 0 || order.Compare(p, low) < 0)
                        low = p;
                    if (i == 0 || order.Compare(q, high) > 0)
                        high = q;
                }
                return ArrOf([low, high]);
            }
        });
        D1(c, "__sum", (s, a) => Whole(Ar(s), a, static (all, start) => Sum(all, start, false)));
        D1(c, "__sum_of_each", (s, a) => Whole(Ar(s), a, static (all, start) => Sum(all, start, true)));
        D1(CPrimitive, "__add", (s, a) =>
        {
            ((Summing)s.O).Add(a);
            return Nil;
        });
        D0(CPrimitive, "__result", s => ((Summing)s.O).Result());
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
        return a.Slice(Place.Count(i, n)) is { } part ? part : Nil;
    }

    /// <summary>Removes elements in place; nil if there is nothing to remove.</summary>
    static Value Shrink(RArray a, Func<Value[], IEnumerable<Value>> left, bool alwaysPlain = false) =>
        a.Update(all => left(all).ToArray() is var some && some.Length < all.Length ? some : null, alwaysPlain) ? a : Nil;

    static long Depth(Value[] args) => args.Length == 0 || args[0].IsNil ? -1 : ToLong(args[0]);

    static RArray Flatten(RArray a, long depth, out bool changed)
    {
        var o = new RArray();
        bool any = false;
        var path = new HashSet<RArray>(ReferenceEqualityComparer.Instance);
        void Go(RArray x, long d)
        {
            if (!path.Add(x))
                throw Err(CArgumentError, "tried to flatten recursive array");
            var all = x.Settled;
            for (int i = 0; all.TryGet(i, out var v); i++)
                if (d != 0 && v.O != null && TryAry(v) is { } y)
                {
                    any = true;
                    Go(y, d - 1);
                }
                else
                    o.Push(v);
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
            var all = a.Settled;
            for (int i = 0; all.TryGet(i, out var v); i++)
            {
                if (i > 0 && sep != null)
                    StrAppend(o, sep);
                var t = (v.O as RString)?.Settled;
                if (t == null && v.O is RObject)
                    t = TryStr(v);
                if (t == null && TryAry(v) is { } y)
                {
                    Join(o, y, sep, ref first);
                    continue;
                }
                t ??= StrOf(v);
                StrAppend(o, t);
                if (first)
                    o.Enc = t.Enc;
                first = false;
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
                $"comparison of {ClassOf(p).Real().Label} with {Shown(q)} failed"
            );
        return Truthy(Send(r, ">", 0L)) ? 1
            : Truthy(Send(r, "<", 0L)) ? -1
            : 0;
    }

    /// <summary>How to sort. As these are structs, .NET compiles MergeSort for each of them, with direct calls.</summary>
    interface ISortOrder
    {
        int Compare(Value a, Value b);
    }

    /// <summary>By &lt;=&gt;, as CmpI, but it remembers the method of the last class. A String may have another one than the first one, too.</summary>
    /// <typeparam name="K">Only so that .NET optimises the code for each kind of values apart, not for the one that a program sorts first.</typeparam>
    struct ByOrder<K> : ISortOrder
    {
        RClass of;
        Code found; // null if CmpI has to do it
        bool ofString; // the first <=> of String
        int epoch;

        public int Compare(Value a, Value b)
        {
            if (a.O is RString s)
            {
                bool plain = s.Class == CString && !ownOrder;
                if (!plain)
                {
                    Look(s.Class);
                    plain = ofString;
                }
                if (plain)
                    return b.O is RString t && s.Enc == t.Enc && !Threads ? s.Sp.SequenceCompareTo(t.Sp) : CmpI(a, b);
            }
            else if (a.O is RSymbol p && b.O is RSymbol q && !ownOrder)
                return CmpSymbols(p, q);
            else if (a.O is RObject o)
                Look(o.Class);
            else
            {
                if (ownOrder)
                    return CmpI(a, b);
                if (a.O == null && b.O == null)
                    return a.N.CompareTo(b.N);
                if (a.IsFlo && b.IsFlo)
                    return a.D < b.D ? -1
                        : a.D > b.D ? 1
                        : a.D == b.D ? 0
                        : CmpI(a, b); // NaN
                return CmpI(a, b);
            }
            if (found == null)
                return CmpI(a, b);
            var r = found.Call1(a, null, b);
            return r.O == null ? Math.Sign(r.N) : SortResult(r, a, b);
        }

        void Look(RClass c)
        {
            if (c == of && epoch == MethodEpoch)
                return;
            epoch = Volatile.Read(ref MethodEpoch); // before looking: a change from now on makes it stale
            of = c;
            var m = c.Find("<=>");
            ofString = m != null && IsFirst(m, CString);
            found = m != null && !IsFirst(m, CKernel) && !ofString ? m.Traced() : null;
        }
    }

    readonly struct ByBlock(Proc b) : ISortOrder
    {
        public int Compare(Value x, Value y) => SortResult(Un(b.Call2(b.Self, null, x, y)), x, y);
    }

    /// <summary>For indexes of these keys.</summary>
    struct ByKeys<K>(Value[] keys) : ISortOrder
    {
        ByOrder<K> order;

        public int Compare(Value x, Value y) => order.Compare(keys[x.N], keys[y.N]);
    }

    struct SortsStrings;

    struct SortsObjects;

    struct SortsSymbols;

    struct SortsOthers;

    /// <param name="values">What is compared.</param>
    /// <param name="keys">The same if a has indexes of them, else null.</param>
    static void SortByOrder(Value[] a, Value[] values, Value[] keys)
    {
        if (a.Length < 2)
            return;
        // sorts any other values that follow just as well
        if (values[0].O is RString)
            Sort<SortsStrings>();
        else if (values[0].O is RObject)
            Sort<SortsObjects>();
        else if (values[0].O is RSymbol)
            Sort<SortsSymbols>();
        else
            Sort<SortsOthers>();

        void Sort<K>()
        {
            if (keys == null)
                MergeSort(a, new ByOrder<K>());
            else
                MergeSort(a, new ByKeys<K>(keys));
        }
    }

    /// <summary>Unlike Array.Sort, copes with comparisons that contradict each other or raise.</summary>
    static void MergeSort<T>(Value[] a, T order)
        where T : struct, ISortOrder
    {
        if (a.Length > 1)
            MergeSort(a, a.Length < 8 ? null : new Value[a.Length], 0, a.Length, ref order);
    }

    static void MergeSort<T>(Value[] a, Value[] t, int lo, int hi, ref T order)
        where T : struct, ISortOrder
    {
        if (hi - lo < 8)
        {
            for (int i = lo + 1; i < hi; i++)
            {
                var x = a[i];
                int j = i;
                for (; j > lo && order.Compare(a[j - 1], x) > 0; j--)
                    a[j] = a[j - 1];
                a[j] = x;
            }
            return;
        }
        int m = (lo + hi) / 2;
        MergeSort(a, t, lo, m, ref order);
        MergeSort(a, t, m, hi, ref order);
        if (order.Compare(a[m - 1], a[m]) <= 0)
            return;
        Array.Copy(a, lo, t, lo, hi - lo);
        for (int i = lo, l = lo, r = m; i < hi; i++)
            a[i] = r >= hi || l < m && order.Compare(t[l], t[r]) <= 0 ? t[l++] : t[r++];
    }

    /// <summary>inject with a method: nil if Array#each is not Boule's own, false if the method has to be called for each element, or else the result.</summary>
    sealed class InjectFold : M3
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw3(Value s, Proc b, Value op, Value none, Value init)
        {
            if (!OwnEach(s, CArray))
                return Nil;
            var a = Ar(s);
            // most others than numbers are seen here already
            if (!a.TryGet(0, out var first) || first.O != null && !first.IsFlo || op.O is not RSymbol { Name.Length: 1 })
                return false;
            return Fold(a, op, Truthy(none), init) is var v && v.O == RArray.Absent.O ? false : v;
        }
    }

    /// <summary>inject with an operator for Integers and Floats, or Absent if it is not so simple. Nothing has happened then.</summary>
    static Value Fold(RArray a, Value op, bool none, Value v)
    {
        if (BopRedef || IsTracing || op.O is not RSymbol { Name: { Length: 1 } name } || CInteger.Find(name) is not { V: Vis.Public } || CFloat.Find(name) is { V: not Vis.Public })
            return RArray.Absent;
        int i = 0;
        if (none && !a.TryGet(i++, out v))
            return RArray.Absent; // another thread took the last element
        char c = name[0];
        if (v.O == null)
        {
            long n = v.N;
            for (; a.TryGet(i, out var x) && x.O == null; i++)
            {
                long r;
                switch (c)
                {
                    case '+':
                        r = n + x.N;
                        if (((n ^ r) & (x.N ^ r)) < 0)
                            return RArray.Absent;
                        break;
                    case '-':
                        r = n - x.N;
                        if (((n ^ x.N) & (n ^ r)) < 0)
                            return RArray.Absent;
                        break;
                    case '*':
                        if (Math.BigMul(n, x.N, out r) != r >> 63)
                            return RArray.Absent;
                        break;
                    case '|':
                        r = n | x.N;
                        break;
                    case '&':
                        r = n & x.N;
                        break;
                    case '^':
                        r = n ^ x.N;
                        break;
                    default:
                        return RArray.Absent;
                }
                n = r;
            }
            if (i >= a.Count)
                return n;
            v = n;
        }
        if (c is not ('+' or '-' or '*') || v.O != null && !v.IsFlo || v.O == null && !a.Get(i).IsFlo)
            return RArray.Absent;
        double f = DD(v);
        for (; a.TryGet(i, out var x); i++)
        {
            if (x.O != null && !x.IsFlo)
                return RArray.Absent;
            double d = DD(x);
            f = c == '+' ? f + d : c == '-' ? f - d : f * d;
        }
        return f;
    }

    /// <summary>The sum of the elements themselves.</summary>
    static Value Sum(RArray a, Value init, bool ofEach)
    {
        // most have nothing but Integers or Floats, which need no object
        int at = 0;
        Value x;
        if (init.O == null)
        {
            long all = init.N;
            for (; a.TryGet(at, out x) && x.O == null; at++)
            {
                long more = all + x.N;
                if (((all ^ more) & (x.N ^ more)) < 0)
                    break;
                all = more;
            }
            if (!a.TryGet(at, out x))
                return all;
            init = all;
        }
        if ((init.O == null || init.IsFlo) && a.Get(at).IsFlo)
        {
            double all = DD(init),
                error = 0;
            int i = at;
            for (; a.TryGet(i, out x) && x.IsFlo; i++)
            {
                double more = all + x.D;
                error += Math.Abs(all) >= Math.Abs(x.D) ? all - more + x.D : x.D - more + all;
                all = more;
            }
            if (!a.TryGet(i, out x) && double.IsFinite(all))
                return all + error;
        }
        var sum = new Summing(init, ofEach);
        for (; a.TryGet(at, out x); at++)
            sum.Add(x);
        return sum.Result();
    }
}
