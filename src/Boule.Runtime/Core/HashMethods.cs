using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>Hash methods that take no block. The others are in prelude.rb.</summary>
public static partial class RT
{
    static RHash Hs(Value v) => (RHash)v.O;

    static RHash MutH(Value v)
    {
        if (v.O.Frozen)
            Fz(v.O);
        return (RHash)v.O;
    }

    /// <summary>Gives a method more names. Unlike a second definition, they compare equal as Method objects.</summary>
    internal static void Also(RClass c, string n, params string[] names)
    {
        foreach (var x in names)
            Def(c, x, c.M[n].Clone());
    }

    internal static void Warn(string message)
    {
        if (Verbose.IsNil)
            return;
        SendWarning($"{ProgramPlace()}warning: {message}\n");
    }

    /// <summary>A warning of a category such as :deprecated, for code in C. The caller has looked whether that is on.</summary>
    internal static void Warn(string message, RSymbol category)
    {
        var options = new RHash { IsKw = true };
        options.Set(RSymbol.Get("category"), category);
        Send(CObject.K["Warning"], "warn", $"{ProgramPlace()}warning: {message}\n", options);
    }

    /// <summary>Where the program is, not the standard library, as it stands in front of a warning.</summary>
    static string ProgramPlace() =>
        Backtrace.Current().FirstOrDefault(f => !f.File.StartsWith(Library + "/", StringComparison.Ordinal)) is { File: not null } f ? $"{f.File}:{f.Line}: " : "";

    /// <summary>A warning of a category that CRuby shows only if it is turned on.</summary>
    static void WarnAs(string category, string message)
    {
        var at = Backtrace.Current().FirstOrDefault(f => !f.File.StartsWith(Library + "/", StringComparison.Ordinal)) is { File: not null } f ? $"{f.File}:{f.Line}: " : "";
        WarnWith(Main, new RString(at + "warning: "), new RArray([NameText.Text(message)]), RSymbol.Get(category));
    }

    /// <summary>Runs the Hash#default a subclass may have overridden; null when it is the built-in one.</summary>
    static Code OwnDefault(RHash h)
    {
        var known = plainDefault;
        if (known != null && known.Class == h.Class && known.Epoch == MethodEpoch)
            return null;
        int epoch = MethodEpoch;
        var m = h.Class.Find("default");
        if (m.Owner != CHash || m is not BiA)
            return m.Traced();
        plainDefault = new(h.Class, epoch);
        return null;
    }

    sealed record PlainDefault(RClass Class, int Epoch);

    static PlainDefault plainDefault; // the last class found to use the built-in default

    static Value HashDefault(RHash h, Value key) =>
        h.DefP != null ? Un(h.DefP.Call2(h.DefP.Self, null, h, key)) : h.Def;

    /// <summary>What a Hash has for a key that is not there. A subclass can have its own method default.</summary>
    internal static Value DefaultOf(RHash h, Value key) => Send(h, "default", key);

    static Value HashAref(RHash h, Value key) =>
        h.Try(key, out var v) ? v
        : OwnDefault(h) is { } m ? m.Call1(h, null, key)
        : HashDefault(h, key);

    static Proc DefaultProc(Proc p)
    {
        int n = p is CodeProc { C: { } c } ? c.Arity : p.Arity;
        if (p.Lambda && n != 2 && (n >= 0 || n < -3))
            throw Err(
                CTypeError,
                $"default_proc takes two arguments (2 for {(n < 0 ? -n - 1 : n)})"
            );
        return p;
    }

    static RubyError KeyErr(Value receiver, Value key)
    {
        var s = Inspect(key);
        if (s.Length > 65 && NameText.Text(s) is var text && text.Chars() > 65) // a name has more chars than characters
            s = NameText.Name(text.Sub(0, text.ByteOff(62))) + "...";
        var e = MkExc(CKeyError, "key not found: " + s);
        IvPut(e, "@__key", key);
        IvPut(e, "@__receiver", receiver);
        return new(e);
    }

    /// <summary>Everything in a is also in b.</summary>
    static bool Subset(RHash a, RHash b) =>
        Whole(b, a, b =>
        {
            foreach (var (k, v) in a.Items())
                if (!b.Try(k, out var w) || !Same(v, w) && !IsElement(v, w))
                    return false;
            return true;
        });

    /// <summary>Whole for a Hash.</summary>
    /// <param name="other">What it is compared with.</param>
    static T Whole<T>(RHash h, Value other, Func<RHash, T> read)
    {
        if (!Threads)
            return read(h);
        int seen = h.Version;
        var found = read(h);
        return h.IsStill(seen) || RunsRuby(h) || RunsRuby(other) ? found : read(h.Now);
    }

    /// <summary>The values that these keys had at one time.</summary>
    static Value?[] ValuesOf(RHash h, Value[] keys) =>
        Whole(h, new RArray(keys), h => Array.ConvertAll(keys, k => h.Try(k, out var v) ? v : (Value?)null));

    static bool HashEq(RHash h, RHash k, bool eql) =>
        h.Count == k.Count
        && (
            h.Count == 0
            || h.ById == k.ById
                && Nested(h, k, eql ? 3 : 2, true, () => Whole(k, h, k =>
                {
                    var all = h.Now;
                    if (all.Count != k.Count)
                        return false;
                    foreach (var (key, v) in all.Items())
                        if (!k.Try(key, out var w) || !Same(v, w) && !(eql ? Eql(v, w) : IsElement(v, w)))
                            return false;
                    return true;
                }))
        );

    static Value HashDup(Value h, RClass c)
    {
        var from = Hs(h);
        var r = new RHash
        {
            Class = c,
            Def = from.Def,
            DefP = from.DefP,
        };
        r.CopyTable(from);
        return r;
    }

    static RArray List(RHash h, Func<RHash, int, Value> entry)
    {
        h = h.Now;
        var r = new Value[h.Count];
        for (int n = 0, i = -1; (i = h.NextIndex(i)) >= 0; )
            r[n++] = entry(h, i);
        return new(r);
    }

    /// <summary>Hash#initialize: Hash.new(default = nil, capacity: 0) { |hash, key| ... }</summary>
    sealed class HashInit : Code
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a)
        {
            var h = MutH(s);
            if (a.Length > 0 && a[^1].O is RHash { IsKw: true } kw)
            {
                a = a[..^1];
                var bad = kw.Items().Where(x => x.K.O != RSymbol.Get("capacity")).ToArray();
                if (bad.Length > 0)
                    throw Err(
                        CArgumentError,
                        $"unknown keyword{(bad.Length > 1 ? "s" : "")}: "
                            + string.Join(", ", bad.Select(x => Inspect(x.K)))
                    );
                if (kw.Try(RSymbol.Get("capacity"), out var n))
                    ToLong(n);
            }
            if (a.Length > 1 || b != null && a.Length > 0)
                throw ArgErr(a.Length, b != null ? 0 : "0..1");
            h.DefP = b == null ? null : DefaultProc(b);
            h.Def = a.Length > 0 ? a[0] : Nil;
            return s;
        }
    }

    sealed class HashAset : M2
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw2(Value s, Proc b, Value k, Value v)
        {
            if (v.O is RHash h)
                h.IsKw = false;
            MutH(s).Set(k, v);
            return v;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACall2(Value s, Proc b, Value k, Value v) =>
            !HashesInRuby(k) || Hs(s) is { ById: true } or { Frozen: true } ? Call2(s, b, k, v) : await SetAsync(s, k, v);

        async Task<Value> SetAsync(Value s, Value k, Value v) => await WithHash(k, () => Call2(s, null, k, v));
    }

    [BuiltinFrame("Hash#[]")]
    sealed class HashElement : M1
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value s, Proc b, Value k) => HashAref(Hs(s), k);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACall1(Value s, Proc b, Value k) =>
            AsksForHash(Hs(s), k) ? await ElementAsync(Hs(s), k)
            : Hs(s).Try(k, out var v) ? v
            : OwnDefault(Hs(s)) is { } m ? await m.ACall1(s, null, k)
            : Hs(s).DefP is { } p ? Un(await p.ACall2(p.Self, null, s, k))
            : Hs(s).Def;
    }

    /// <summary>The object has the each that Boule comes with, so there is no need to call it.</summary>
    static bool OwnEach(Value s, RClass c) =>
        s.O.Class == c && !c.M.Changed && c.Pre.Count == 0
        || c.M.Original("each", out var m) && s.O.Class.Find("each").Origin == m.Origin;

    /// <summary>Hash#fetch. Calling the block is the last thing it does, so a Fiber can yield in there.</summary>
    [BuiltinFrame("Hash#fetch")]
    sealed class HashFetch : Code
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value s, Proc b, Value k) =>
            Hs(s).Try(k, out var v) ? v
            : b != null ? b.Call1(b.Self, null, k)
            : throw KeyErr(s, k);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw2(Value s, Proc b, Value k, Value other)
        {
            if (b != null)
                Warn("block supersedes default value argument");
            return Hs(s).Try(k, out var v) ? v
                : b != null ? b.Call1(b.Self, null, k)
                : other;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a) =>
            a.Length switch
            {
                1 => Call1(s, b, a[0]),
                2 => Call2(s, b, a[0], a[1]),
                _ => throw ArgErr(a.Length, "1..2"),
            };

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACall1(Value s, Proc b, Value k)
        {
            Value v = default;
            return (AsksForHash(Hs(s), k) ? await WithHash(k, () => Hs(s).Try(k, out v)) : Hs(s).Try(k, out v)) ? v
                : b != null ? await b.ACall1(b.Self, null, k)
                : throw KeyErr(s, k);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACall2(Value s, Proc b, Value k, Value other)
        {
            if (b == null)
                return AsksForHash(Hs(s), k) ? await WithHash(k, () => Call2(s, null, k, other)) : Call2(s, null, k, other);
            Warn("block supersedes default value argument");
            return await ACall1(s, b, k);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
            a.Length switch
            {
                1 => await ACall1(s, b, a[0]),
                2 => await ACall2(s, b, a[0], a[1]),
                _ => throw ArgErr(a.Length, "1..2"),
            };
    }

    /// <summary>Hash[...]</summary>
    static Value HashOfArgs(RClass c, Value[] a)
    {
        var h = new RHash { Class = c };
        if (a.Length == 1)
        {
            if (TryHash(a[0]) is { } from)
            {
                if (from.ById)
                    foreach (var (k, v) in from.Items())
                        h.Set(k, v);
                else
                    h.CopyTable(from);
                return h;
            }
            if (TryAry(a[0]) is { } pairs)
            {
                for (int i = 0; pairs.TryGet(i, out var pair); i++)
                {
                    var p =
                        TryAry(pair)
                        ?? throw Err(
                            CArgumentError,
                            $"wrong element type {Named(pair)} at {i} (expected array)"
                        );
                    var kv = p.Now;
                    if (kv.Length is not (1 or 2))
                        throw Err(
                            CArgumentError,
                            $"invalid number of elements ({kv.Length} for 1..2)"
                        );
                    h.Set(kv[0], kv.Length > 1 ? kv[1] : Nil);
                }
                return h;
            }
        }
        if (a.Length % 2 != 0)
            throw Err(CArgumentError, "odd number of arguments for Hash");
        for (int i = 0; i < a.Length; i += 2)
            h.Set(a[i], a[i + 1]);
        return h;
    }

    static RHash CheckedHash(Value v) =>
        v.O as RHash
        ?? throw Err(CTypeError, $"wrong argument type {Named(v)} (expected Hash)");

    static void HashB()
    {
        var c = CHash;
        DA(Sing(c), "[]", 0, -1, (s, b, a) => HashOfArgs((RClass)s.O, a));
        D1(Sing(c), "try_convert", (s, a) => TryConvert<RHash>(a, "to_hash", "Hash") ?? Nil);
        D1(Sing(c), "ruby2_keywords_hash?", (s, a) => CheckedHash(a).WasKw);
        D1(Sing(c), "ruby2_keywords_hash", (s, a) =>
        {
            CheckedHash(a);
            var h = DupV(a);
            Hs(h).WasKw = true;
            return h;
        });
        Def(c, "initialize", new HashInit());
        F1 replace = (s, a) =>
        {
            var h = MutH(s);
            var from = ToHash(a);
            if (h == from)
                return s;
            h.CopyTable(from);
            h.Def = from.Def;
            h.DefP = from.DefP;
            return s;
        };
        D1(c, "replace", replace);
        D1(c, "initialize_copy", replace);

        // ---- reading
        Def(c, "fetch", new HashFetch());
        Def(c, "[]", new HashElement());
        D1(c, "include?", (s, k) => Hs(s).Has(k));
        Also(c, "include?", "key?", "has_key?", "member?");
        D0(c, "size", s => (long)Hs(s).Count);
        Also(c, "size", "length", "__size");
        D0(c, "empty?", s => Hs(s).Count == 0);
        D0(c, "keys", s => new RArray(Hs(s).Keys()));
        D0(c, "values", s => new RArray(Hs(s).Values()));
        D0(c, "to_a", s => List(Hs(s), (h, i) => new RArray([h.KeyAt(i), h.ValueAt(i)])));
        D0(c, "to_hash", s => s);
        D1(c, "deconstruct_keys", (s, a) => s);
        D0(c, "inspect", s => InspectContainer(s));
        Also(c, "inspect", "to_s");
        DA(c, "values_at", 0, -1, (s, b, a) =>
        {
            var h = Hs(s);
            if (!Threads)
                return ArrOf(a.Select(k => HashAref(h, k)));
            var found = ValuesOf(h, a);
            return ArrOf(a.Select((k, i) => found[i] ?? HashAref(h, k)));
        });
        DA(c, "dig", 1, -1, (s, b, a) =>
        {
            var v = s.O is RHash h ? HashAref(h, a[0]) : Send(s, "[]", a[0]); // a subclass can have its own [], and collections of .NET use this, too
            if (a.Length == 1 || v.IsNil)
                return v;
            return CallIfAnswers(v, "dig", Copied(a.AsSpan(1)))
                ?? throw Err(CTypeError, $"{Named(v)} does not have #dig method");
        });
        D1(c, "value?", (s, a) =>
        {
            foreach (var (_, v) in Hs(s).Items())
                if (Same(v, a) || IsElement(v, a))
                    return true;
            return false;
        });
        Also(c, "value?", "has_value?");
        D1(c, "key", (s, a) =>
        {
            foreach (var (k, v) in Hs(s).Items())
                if (Same(v, a) || IsElement(v, a))
                    return k;
            return Nil;
        });
        D1(c, "assoc", (s, a) =>
        {
            foreach (var (k, v) in Hs(s).Items())
                if (Same(a, k) || Eq(a, k))
                    return new RArray([k, v]);
            return Nil;
        });
        D1(c, "rassoc", (s, a) =>
        {
            foreach (var (k, v) in Hs(s).Items())
                if (Same(a, v) || Eq(a, v))
                    return new RArray([k, v]);
            return Nil;
        });
        DA(c, "flatten", 0, 1, (s, b, a) =>
        {
            long depth = a.Length > 0 ? ToLong(a[0]) : 1;
            if (depth == 0)
                return Send(s, "to_a");
            Value r = ArrOf(Hs(s).Items().SelectMany(e => new[] { e.K, e.V }));
            return depth == 1 ? r
                : depth < 0 ? Send(r, "flatten")
                : Send(r, "flatten", depth - 1);
        });
        DA(c, "slice", 0, -1, (s, b, a) =>
        {
            var r = Hs(s).Like();
            var found = ValuesOf(Hs(s), a);
            for (int i = 0; i < a.Length; i++)
                if (found[i] is { } v)
                    r.Set(a[i], v);
            return r;
        });
        DA(c, "except", 0, -1, (s, b, a) =>
        {
            var r = new RHash();
            r.CopyTable(Hs(s));
            foreach (var k in a)
                r.Del(k);
            return r;
        });
        D0(c, "invert", s =>
        {
            var r = new RHash();
            foreach (var (k, v) in Hs(s).Items())
                r.Set(v, k);
            return r;
        });
        D0(c, "compact", s =>
        {
            var r = HashDup(s, s.O.Class.Real());
            Hs(r).DelNils();
            return r;
        });
        D0(c, "__to_h", s => s.O.Class.Real() == CHash ? s : HashDup(s, CHash));

        // ---- comparing
        F1 Equal(string op, bool eql) =>
            (s, a) =>
                a.O is RHash k ? HashEq(Hs(s), k, eql)
                : a.O is RObject && Responds(a, "to_hash") && Truthy(Send(a, op, s));
        D1(c, "==", Equal("==", false));
        D1(c, "eql?", Equal("eql?", true));
        D0(c, "hash", s => (long)BuiltinHash(s));
        D1(c, "<=", (s, a) => ToHash(a) is var k && Hs(s).Count <= k.Count && Subset(Hs(s), k));
        D1(c, "<", (s, a) => ToHash(a) is var k && Hs(s).Count < k.Count && Subset(Hs(s), k));
        D1(c, ">=", (s, a) => ToHash(a) is var k && k.Count <= Hs(s).Count && Subset(k, Hs(s)));
        D1(c, ">", (s, a) => ToHash(a) is var k && k.Count < Hs(s).Count && Subset(k, Hs(s)));
        D0(c, "compare_by_identity?", s => Hs(s).ById);
        D0(c, "compare_by_identity", s =>
        {
            if (Hs(s).ById)
                return s;
            MutH(s).Rehash(true);
            return s;
        });

        // ---- default values
        DA(c, "default", 0, 1, (s, b, a) => a.Length > 0 ? HashDefault(Hs(s), a[0]) : Hs(s).Def);
        D1(c, "default=", (s, a) =>
        {
            var h = MutH(s);
            h.Def = a;
            h.DefP = null;
            return a;
        });
        D0(c, "default_proc", s => ProcVal(Hs(s).DefP));
        D1(c, "default_proc=", (s, a) =>
        {
            var h = MutH(s);
            Value p =
                a.IsNil || a.O is Proc ? a
                : Responds(a, "to_proc") ? Send(a, "to_proc")
                : Nil;
            if (!a.IsNil && p.O is not Proc)
                throw Err(CTypeError, $"wrong default_proc type {Named(a)} (expected Proc)");
            h.DefP = p.O is Proc q ? DefaultProc(q) : null;
            h.Def = Nil;
            return a;
        });

        // ---- changing
        Def(c, "[]=", new HashAset());
        Also(c, "[]=", "store", "__store");
        D0(c, "clear", s =>
        {
            MutH(s).Clear();
            return s;
        });
        D0(c, "shift", s =>
        {
            var h = MutH(s);
            return h.TryShift(out var k, out var v) ? new RArray([k, v]) : Nil;
        });
        D0(c, "compact!", s => MutH(s).DelNils() ? s : Nil);
        D0(c, "rehash", s =>
        {
            if (Hs(s).Iterating) // even if it is frozen
                throw Err(CRuntimeError, "rehash during iteration");
            var h = MutH(s);
            h.Rehash(h.ById);
            return s;
        });

        // ---- for prelude.rb. An index stays valid between __lock and __unlock
        D0(c, "__lock", s =>
        {
            Hs(s).BeginIteration();
            return Nil;
        });
        D0(c, "__unlock", s =>
        {
            Hs(s).EndIteration();
            return Nil;
        });
        D1(c, "__next", (s, i) => Hs(s).NextIndex((int)i.N) is >= 0 and var n ? (long)n : Nil);
        D1(c, "__k", (s, i) => Hs(s).KeyAt((int)i.N));
        D1(c, "__v", (s, i) => Hs(s).ValueAt((int)i.N));
        D1(c, "__pair", (s, i) =>
            Hs(s).At((int)i.N) is var (k, v) ? new RArray([k, v]) : Nil
        );
        // the value, or the second argument if there is no such key
        DA(c, "__get", 2, 2, (s, b, a) => Hs(s).Try(a[0], out var v) ? v : a[1]);
        D1(c, "__del", (s, k) => MutH(s).Del(k));
        DA(c, "__take", 2, 2, (s, b, a) => MutH(s).TryDel(a[0], out var v) ? v : a[1]);
        D1(c, "__del_at", (s, i) =>
        {
            MutH(s).DelAt((int)i.N);
            return Nil;
        });
        DA(c, "__set_at", 2, 2, (s, b, a) =>
        {
            MutH(s).SetValueAt((int)a[0].N, a[1]);
            return a[1];
        });
        D0(c, "__own_each?", s => OwnEach(s, CHash));
        D0(c, "__like", s => Hs(s).Like());
        // the same entries in a plain Hash. Blocks may change the original while this one is iterated
        D0(c, "__copy", s =>
        {
            var r = new RHash();
            r.CopyTable(Hs(s));
            return r;
        });
        // adds entry i of another hash with the same kind of keys, which is not in this one yet
        DA(c, "__add", 3, 3, (s, b, a) =>
        {
            Hs(s).AddFrom(Hs(a[0]), (int)a[1].N, a[2]);
            return Nil;
        });
        D1(c, "__update", (s, a) =>
        {
            var h = MutH(s);
            foreach (var (k, v) in ToHash(a).Items())
                h.Set(k, v);
            return s;
        });
        D1(c, "__missing", (s, k) => throw KeyErr(s, k));
    }
}
