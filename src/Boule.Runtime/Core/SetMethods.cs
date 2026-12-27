namespace Boule.Runtime;

/// <summary>A Ruby Set: the keys of a hash. The values are not used.</summary>
sealed class SetObj(RClass c) : RObject(c)
{
    public readonly RHash Items = new() { OfSet = true };

    /// <summary>initialize was called.</summary>
    public bool Initialized;
}

/// <summary>Set, except for the methods that call a block or read any enumerable, which are in prelude.rb.</summary>
public static partial class RT
{
    static RClass CSet;

    [ThreadStatic]
    static HashSet<object> inspectedSets;

    static RHash SetOf(Value v) => (v.O as SetObj ?? throw Err(CArgumentError, "value must be a set")).Items;

    static RHash MutSet(Value v)
    {
        var h = SetOf(v);
        if (((SetObj)v.O).Frozen)
            Fz(v.O);
        return h;
    }

    /// <summary>Adds an element. False if it was there.</summary>
    static bool SetAdd(Value s, Value x) => MutSet(s).TryAdd(x, true);

    static bool SetDelete(Value s, Value x) => MutSet(s).TryDel(x, out _);

    /// <summary>An empty set of the same class that compares its elements the same way.</summary>
    static SetObj EmptyLike(Value s)
    {
        var r = (SetObj)Alloc(s.O.Class.Real()).O;
        if (SetOf(s).ById)
            r.Items.Rehash(true);
        return r;
    }

    /// <summary>
    /// The elements. While they are read, comparing them may run Ruby code: that may delete elements of the set, but not add any.
    /// Other threads may do both: this then reads a copy.
    /// </summary>
    static IEnumerable<Value> Elements(RHash h) => Threads ? h.Keys() : Iterate(h);

    /// <summary>The elements for a method that counts as an iteration for all threads, as it runs Ruby code.</summary>
    static IEnumerable<Value> Iterate(RHash h)
    {
        h.BeginIteration();
        try
        {
            for (int i = -1; (i = h.NextIndex(i)) >= 0;)
                yield return h.KeyAt(i);
        }
        finally
        {
            h.EndIteration();
        }
    }

    static bool AllIn(RHash h, RHash other) => Whole(other, h, other => Elements(h).All(other.Has));

    static bool AnyIn(RHash h, RHash other) => Whole(other, h, other => Elements(h).Any(other.Has));

    static (RHash Smaller, RHash Larger) BySize(Value s, Value o)
    {
        var (x, y) = (SetOf(s), SetOf(o));
        return x.Count < y.Count ? (x, y) : (y, x);
    }

    static Value InspectSet(Value s, string before, string after)
    {
        Chk();
        inspectedSets ??= new(ReferenceEqualityComparer.Instance);
        if (!inspectedSets.Add(s.O))
            return V(before + "..." + after);
        try
        {
            return V(before + string.Join(", ", Iterate(SetOf(s)).Select(Inspect)) + after);
        }
        finally
        {
            inspectedSets.Remove(s.O);
        }
    }

    /// <summary>seen: true for the sets that are being read, false for those that were.</summary>
    static void FlattenSet(SetObj into, RHash from, Dictionary<object, bool> seen)
    {
        Chk();
        foreach (var x in Elements(from))
        {
            if (x.O is not SetObj inner)
                SetAdd(into, x);
            else if (!seen.TryGetValue(inner, out bool reading))
            {
                seen[inner] = true;
                FlattenSet(into, inner.Items, seen);
                seen[inner] = false;
            }
            else if (reading)
                throw Err(CArgumentError, "tried to flatten recursive Set");
        }
    }

    static void ReplaceSet(Value s, Value from)
    {
        MutSet(s).CopyTable(SetOf(from));
    }

    static void SetB()
    {
        var c = CSet = Cl("Set", CObject);
        c.Inc.Add(CEnumerable);
        c.Allocator = k => new SetObj(k);
        DN(Sing(c), "[]", (k, b, a) =>
        {
            var s = Alloc((RClass)k.O);
            foreach (var x in a)
                SetAdd(s, x);
            return s;
        });
        D1(c, "initialize_copy", (s, from) =>
        {
            if (s.O != from.O)
                ReplaceSet(s, from);
            return s;
        });

        // ---- one element
        D1(c, "add", (s, x) =>
        {
            SetAdd(s, x);
            return s;
        });
        Also(c, "add", "<<");
        D1(c, "add?", (s, x) => SetAdd(s, x) ? s : Nil);
        D1(c, "delete", (s, x) =>
        {
            SetDelete(s, x);
            return s;
        });
        D1(c, "delete?", (s, x) => SetDelete(s, x) ? s : Nil);
        D1(c, "include?", (s, x) => SetOf(s).Has(x));
        Also(c, "include?", "member?", "===");

        // ---- the whole set
        D0(c, "size", s => (long)SetOf(s).Count);
        Also(c, "size", "length");
        D0(c, "empty?", s => SetOf(s).Count == 0);
        D0(c, "to_a", s => new RArray(SetOf(s).Keys()));
        D0(c, "clear", s =>
        {
            MutSet(s).Clear();
            return s;
        });
        D0(c, "compare_by_identity", s =>
        {
            if (SetOf(s).ById)
                return s;
            MutSet(s).Rehash(true);
            return s;
        });
        D0(c, "compare_by_identity?", s => SetOf(s).ById);
        D0(c, "reset", s =>
        {
            var h = MutSet(s);
            h.Rehash(h.ById);
            return s;
        });
        D0(c, "inspect", s => InspectSet(s, ToS(s.O.Class.Real()) + "[", "]"));
        Also(c, "inspect", "to_s");
        DA(c, "__inspect", 2, 2, (s, b, a) => InspectSet(s, Str(a[0]), Str(a[1])));
        D0(c, "hash", s => (long)ContainerHash(s));
        D0(c, "flatten", s =>
        {
            var r = EmptyLike(s);
            FlattenSet(r, SetOf(s), new(ReferenceEqualityComparer.Instance));
            return r;
        });

        // ---- two sets
        D1(c, "==", (s, o) =>
        {
            return s.O == o.O || o.O is SetObj && HashEq(SetOf(s), SetOf(o), true);
        });
        Also(c, "==", "eql?");
        D1(c, "subset?", (s, o) => SetOf(s).Count <= SetOf(o).Count && AllIn(SetOf(s), SetOf(o)));
        Also(c, "subset?", "<=");
        D1(c, "superset?", (s, o) => SetOf(s).Count >= SetOf(o).Count && AllIn(SetOf(o), SetOf(s)));
        Also(c, "superset?", ">=");
        D1(c, "proper_subset?", (s, o) => SetOf(s).Count < SetOf(o).Count && AllIn(SetOf(s), SetOf(o)));
        Also(c, "proper_subset?", "<");
        D1(c, "proper_superset?", (s, o) => SetOf(s).Count > SetOf(o).Count && AllIn(SetOf(o), SetOf(s)));
        Also(c, "proper_superset?", ">");
        D1(c, "<=>", (s, o) =>
        {
            if (o.O is not SetObj)
                return Nil;
            var (x, y) = (SetOf(s), SetOf(o));
            int order = x.Count.CompareTo(y.Count);
            return (order > 0 ? AllIn(y, x) : AllIn(x, y)) ? (long)order : Nil;
        });

        // ---- for prelude.rb. An index stays valid between __lock and __unlock
        D0(c, "__start", s =>
        {
            var o = (SetObj)s.O;
            if (o.Initialized)
                throw Err(CRuntimeError, "cannot reinitialize set");
            o.Initialized = true;
            return Nil;
        });
        D0(c, "__lock", s =>
        {
            SetOf(s).BeginIteration();
            return Nil;
        });
        D0(c, "__unlock", s =>
        {
            SetOf(s).EndIteration();
            return Nil;
        });
        D0(c, "__locked?", s => SetOf(s).Iterating);
        D1(c, "__next", (s, i) => SetOf(s).NextIndex((int)i.N) is >= 0 and var n ? (long)n : Nil);
        D1(c, "__k", (s, i) => SetOf(s).KeyAt((int)i.N));
        D0(c, "__like", s => EmptyLike(s));
        // these two return nil if the argument is neither a Set nor, for the first, an Array
        D1(c, "__add_all", (s, o) =>
        {
            if (o.O is SetObj set)
            {
                if (set != s.O)
                    foreach (var x in Elements(set.Items))
                        SetAdd(s, x);
            }
            else if (o.O is RArray a)
                for (int i = 0; a.TryGet(i, out var x); i++)
                    SetAdd(s, x);
            else
                return Nil;
            return s;
        });
        D1(c, "__delete_all", (s, o) =>
        {
            if (o.O is not SetObj set)
                return Nil;
            foreach (var x in Elements(set.Items))
                SetDelete(s, x);
            return s;
        });
        D1(c, "__intersection", (s, o) =>
        {
            if (o.O is not SetObj)
                return Nil;
            var (x, y) = BySize(s, o);
            return Whole(y, x, y =>
            {
                var r = EmptyLike(s);
                foreach (var e in Elements(x))
                    if (y.Has(e))
                        SetAdd(r, e);
                return r;
            });
        });
        D1(c, "__intersect?", (s, o) =>
        {
            var (x, y) = BySize(s, o);
            return AnyIn(x, y);
        });
        D1(c, "__xor", (s, o) =>
        {
            foreach (var x in Elements(SetOf(o)))
                if (!SetAdd(s, x))
                    SetDelete(s, x);
            return s;
        });
    }
}
