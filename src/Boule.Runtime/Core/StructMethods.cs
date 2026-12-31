using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>What all objects of a class made by Struct.new have in common.</summary>
sealed class StructFields
{
    public readonly RSymbol[] Members;

    /// <summary>As given to Struct.new: nil, true or false.</summary>
    public readonly Value KeywordInit;

    /// <summary>The fields are the first slots of an object. The space keeps their names apart from those of instance variables.</summary>
    public readonly Shape Shape = Shape.Root;

    readonly Dictionary<RSymbol, int> index; // only if there are many

    public StructFields(RSymbol[] members, Value keywordInit)
    {
        Members = members;
        KeywordInit = keywordInit;
        foreach (var m in members)
            Shape = Shape.Writing("@__ " + m.Name, Shape.NumberOf("@__ " + m.Name)).To;
        if (members.Length > 8)
            index = members.Index().ToDictionary(x => x.Item, x => x.Index);
    }

    public int IndexOf(RSymbol name) =>
        index == null ? Array.IndexOf(Members, name) : index.GetValueOrDefault(name, -1);
}

public class RStruct : RObject
{
    /// <summary>As in RObject: the only field, so it is at the same place.</summary>
    sealed class With<T>(RClass c) : RStruct(c)
        where T : struct
    {
        T slots;
    }

    internal StructFields Fields => Class.Fields;

    RStruct(RClass c)
        : base(c) { }

    internal static new RStruct New(RClass c)
    {
        RStruct r = c.Fields.Members.Length switch
        {
            <= 1 => new With<Slot>(c) { Inside = 1 },
            2 => new With<Slots2>(c) { Inside = 2 },
            3 => new With<Slots3>(c) { Inside = 3 },
            4 => new With<Slots4>(c) { Inside = 4 },
            <= 6 => new With<Slots6>(c) { Inside = 6 },
            _ => new With<Slots8>(c) { Inside = 8 },
        };
        r.Shape = c.Fields.Shape; // new slots are nil
        return r;
    }

    internal int Count => Fields.Members.Length;

    internal void Clear(int from)
    {
        for (int i = from; i < Count; i++)
            Slot(i).Set(RT.Nil);
    }
}

[StackTraceHidden]
sealed class StructReader(int field) : M0
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b) => RT.StructOf(s).Slot(field).Get();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b) => Call0(s, b);
}

[StackTraceHidden]
sealed class StructWriter(int field) : M1
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        var o = RT.StructOf(s);
        if (o.Frozen)
            RT.Fz(o);
        o.Slot(field).Set(x);
        return x;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x) => Call1(s, b, x);
}

/// <summary>Struct, except for the methods that call a block, which are in prelude.rb.</summary>
public static partial class RT
{
    internal static RClass CStruct;

    internal static RStruct StructOf(Value v) =>
        v.O as RStruct ?? throw Err(CTypeError, $"wrong argument type {Named(v)} (expected Struct)");

    static RStruct MutStruct(Value v)
    {
        var o = StructOf(v);
        if (o.Frozen)
            Fz(o);
        return o;
    }

    /// <summary>Struct.new("Name", :member, ..., keyword_init: nil) { class body }</summary>
    [BuiltinFrame("Struct.new")]
    sealed class StructNew : MN
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACallN(Value s, Proc b, Value[] a) => await ThenInClass(this, s, b, a);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a)
        {
            var keywordInit = Nil;
            if (a.Length > 0 && a[^1].O is RHash { IsKw: true } options)
            {
                a = a[..^1];
                foreach (var (k, v) in options.Items())
                    keywordInit =
                        k.O != RSymbol.Get("keyword_init")
                            ? throw Err(CArgumentError, "unknown keyword: " + Inspect(k))
                        : Truthy(v) ? true
                        : v;
            }
            string name = null;
            if (a.Length > 0 && a[0].O is not RSymbol)
            {
                name = a[0].IsNil ? null : Str(ToStr(a[0]));
                a = a[1..];
            }
            var members = new RSymbol[a.Length];
            for (int i = 0; i < a.Length; i++)
            {
                var m = RSymbol.Get(Str(a[i]));
                if (m.Name.EndsWith('=') && Ident(m.Name) && m.Name.Length > 1)
                    throw Err(CArgumentError, "invalid struct member: " + m.Name);
                if (m.Name is "" or "=" || ops.Contains(m.Name) && m.Name[0] != '[')
                    throw Err(CNameError, $"cannot make operator ID :{m.Name} attrset");
                if (Array.IndexOf(members, m, 0, i) >= 0)
                    throw Err(CArgumentError, "duplicate member: " + m.Name);
                members[i] = m;
            }
            var parent = (RClass)s.O;
            if (name != null && !(StartsWithUpper(name) && PlainName(name)))
                throw NameErr($"identifier {name} needs to be constant", parent, V(name));
            var c = NewClass(null, parent, false);
            if (name != null)
            {
                if (parent.K.Remove(name, out _))
                    Warn($"redefining constant {parent.Name}::{name}");
                ConstSetIn(parent, name, c);
            }
            Inherited(c);
            c.Fields = new(members, keywordInit);
            var own = Sing(c);
            Def(own, "new", new New());
            Def(own, "[]", new New());
            D0(own, "members", k => MembersOf(((RClass)k.O).Fields));
            D0(own, "keyword_init?", k => ((RClass)k.O).Fields.KeywordInit);
            if (keywordInit.O == TrueO)
                D0(own, "inspect", k => V(ToS(k) + "(keyword_init: true)"));
            TellOfMembers(c, "new", "[]", "members", "inspect", "keyword_init?");
            for (int i = 0; i < members.Length; i++)
            {
                Def(c, members[i].Name, new StructReader(i));
                Tell(c, members[i].Name, "added");
                Def(c, members[i].Name + "=", new StructWriter(i));
                Tell(c, members[i].Name + "=", "added");
            }
            if (b != null)
                ClsEval(c, b);
            return c;
        }
    }

    [StackTraceHidden, BuiltinFrame("Struct#initialize")]
    sealed class StructInit : Code
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw0(Value s, Proc b)
        {
            MutStruct(s).Clear(0);
            return Nil;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value s, Proc b, Value x)
        {
            var o = MutStruct(s);
            if (x.O is RHash || o.Count < 1 || o.Fields.KeywordInit.O == TrueO)
                return CallN(s, b, [x]);
            o.Slot(0).Set(x);
            o.Clear(1);
            return Nil;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw2(Value s, Proc b, Value x, Value y)
        {
            var o = MutStruct(s);
            if (y.O is RHash || o.Count < 2 || o.Fields.KeywordInit.O == TrueO)
                return CallN(s, b, [x, y]);
            o.Slot(0).Set(x);
            o.Slot(1).Set(y);
            o.Clear(2);
            return Nil;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw3(Value s, Proc b, Value x, Value y, Value z)
        {
            var o = MutStruct(s);
            if (z.O is RHash || o.Count < 3 || o.Fields.KeywordInit.O == TrueO)
                return CallN(s, b, [x, y, z]);
            o.Slot(0).Set(x);
            o.Slot(1).Set(y);
            o.Slot(2).Set(z);
            o.Clear(3);
            return Nil;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a)
        {
            var o = MutStruct(s);
            bool keywords = false;
            if (a.Length > 0 && a[^1].O is RHash { IsKw: true } h)
            {
                h.IsKw = false;
                if (h.Count == 0)
                    a = a[..^1];
                else
                    keywords = a.Length == 1 && o.Fields.KeywordInit.O != FalseO;
            }
            if (a.Length == 0)
                return Call0(s, b);
            if (o.Fields.KeywordInit.O == TrueO)
                keywords = a.Length == 1 && a[0].O is RHash ? true : throw ArgErr(a.Length, 0);
            if (!keywords)
            {
                if (a.Length > o.Count)
                    throw Err(CArgumentError, "struct size differs");
                for (int i = 0; i < a.Length; i++)
                    o.Slot(i).Set(a[i]);
                o.Clear(a.Length);
                return Nil;
            }
            o.Clear(0);
            var unknown = new List<string>();
            foreach (var (k, v) in ((RHash)a[0].O).Items())
                if (FieldAt(o, k) is >= 0 and var i)
                    o.Slot(i).Set(v);
                else
                    unknown.Add(ToS(k));
            return unknown.Count == 0
                ? Nil
                : throw Err(CArgumentError, "unknown keywords: " + string.Join(", ", unknown));
        }
    }

    internal static bool PlainName(string s) =>
        s.Length > 0 && !char.IsAsciiDigit(s[0]) && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c > 127);

    static RArray MembersOf(StructFields fields) => new(Array.ConvertAll(fields.Members, m => (Value)m));

    /// <summary>The field with this name or number, or -1.</summary>
    static int FieldAt(RStruct o, Value key)
    {
        if (key.O is RSymbol y)
            return o.Fields.IndexOf(y);
        if (key.O is RString s)
            return o.Fields.IndexOf(RSymbol.Of(s));
        long i = ToLong(key);
        if (i < 0)
            i += o.Count;
        return i >= 0 && i < o.Count ? (int)i : -1;
    }

    static int NeedField(RStruct o, Value key)
    {
        int i = FieldAt(o, key);
        if (i >= 0)
            return i;
        if (key.O is RSymbol or RString)
            throw NameErr($"no member '{Str(key)}' in struct", o, key);
        long n = ToLong(key);
        throw Err(CIndexError, $"offset {n} too {(n < 0 ? "small" : "large")} for struct(size:{o.Count})");
    }

    static Value[] Values(RStruct o)
    {
        var r = new Value[o.Count];
        for (int i = 0; i < r.Length; i++)
            r[i] = o.Slot(i).Get();
        return r;
    }

    static bool StructEq(Value a, Value b, bool eql)
    {
        if (a.O == b.O)
            return true;
        if (b.O is not RStruct y || y.Class.Real() != a.O.Class.Real())
            return false;
        var x = StructOf(a);
        for (int i = 0; i < x.Count; i++)
        {
            Value p = x.Slot(i).Get(),
                q = y.Slot(i).Get();
            if (p.O != null || q.O != null)
                return Nested(x, y, eql ? 3 : 2, true, () =>
                {
                    for (int j = i; j < x.Count; j++)
                        if (
                            !Same(x.Slot(j).Get(), y.Slot(j).Get())
                            && !(eql ? Eql(x.Slot(j).Get(), y.Slot(j).Get()) : IsElement(x.Slot(j).Get(), y.Slot(j).Get()))
                        )
                            return false;
                    return true;
                });
            if (p.N != q.N)
                return false;
        }
        return true;
    }

    static string InspectStruct(Value s)
    {
        var o = StructOf(s);
        var c = o.Class.Real();
        var kind = c.Is(CData) ? "data" : "struct";
        using var inspecting = new Inspecting(o);
        if (inspecting.Already)
            return $"#<{kind} {ToS(c)}:...>";
        var fields = o.Fields.Members.Select((m, i) =>
            (PlainName(m.Name) ? m.Name : Inspect(m)) + "=" + Inspect(o.Slot(i).Get())
        );
        // a class in an anonymous module has no name either
        var name = c.Name == null || c.Name.StartsWith('#') ? "" : c.Name + " ";
        return $"#<{kind} {name}{string.Join(", ", fields)}>";
    }

    static Value StructValuesAt(RStruct o, Value[] a)
    {
        var r = new RArray();
        foreach (var x in a)
        {
            if (x.O is not RRange range)
            {
                r.Push(o.Slot(NeedField(o, ToInteger(x))).Get());
                continue;
            }
            long from = range.A.IsNil ? 0 : ToLong(range.A),
                to = range.B.IsNil ? -1 : ToLong(range.B);
            if (from < 0 && (from += o.Count) < 0)
                throw Err(CRangeError, $"{Inspect(x)} out of range");
            if (to < 0)
                to += o.Count;
            if (range.Ex && !range.B.IsNil)
                to--;
            for (long i = from; i <= to; i++)
                r.Push(i < o.Count ? o.Slot((int)i).Get() : Nil);
        }
        return r;
    }

    static void StructB()
    {
        var c = CStruct = Cl("Struct", CObject);
        c.Inc.Add(CEnumerable);
        Def(Sing(c), "new", new StructNew());
        Def(c, "initialize", new StructInit());
        D1(c, "initialize_copy", (s, a) =>
        {
            var o = MutStruct(s);
            if (a.O is not RStruct from || from.Class.Real() != o.Class.Real())
                throw Err(CTypeError, "initialize_copy should take same class object");
            for (int i = 0; i < o.Count; i++)
                o.Slot(i).Set(from.Slot(i).Get());
            return s;
        });
        D0(c, "members", s => MembersOf(StructOf(s).Fields));
        // for the prelude: a field may be called members
        Also(c, "members", "__members");
        D0(c, "to_a", s => new RArray(Values(StructOf(s))));
        Also(c, "to_a", "deconstruct", "values");
        D0(c, "size", s => (long)StructOf(s).Count);
        Also(c, "size", "length", "__size");
        D1(c, "__at", (s, i) => StructOf(s).Slot((int)i.N).Get());
        D1(c, "[]", (s, k) => StructOf(s).Slot(NeedField(StructOf(s), k)).Get());
        DA(c, "[]=", 2, 2, (s, b, a) =>
        {
            int i = NeedField(StructOf(s), a[0]);
            MutStruct(s).Slot(i).Set(a[1]);
            return a[1];
        });
        D1(c, "==", (s, a) => StructEq(s, a, false));
        D1(c, "eql?", (s, a) => StructEq(s, a, true));
        D0(c, "hash", s => (long)ContainerHash(s));
        D0(c, "inspect", s => V(InspectStruct(s)));
        Also(c, "inspect", "to_s");
        D0(c, "__to_h", s =>
        {
            var o = StructOf(s);
            var h = new RHash();
            for (int i = 0; i < o.Count; i++)
                h.Set(o.Fields.Members[i], o.Slot(i).Get());
            return h;
        });
        D1(c, "deconstruct_keys", (s, keys) =>
        {
            if (keys.IsNil)
                return Send(s, "__to_h");
            if (keys.O is not RArray wanted)
                throw Err(CTypeError, $"wrong argument type {Named(keys)} (expected Array or nil)");
            var o = StructOf(s);
            var h = new RHash();
            if (wanted.Count <= o.Count)
                for (int i = 0; wanted.TryGet(i, out var name) && FieldAt(o, name) is >= 0 and var at; i++)
                    h.Set(name, o.Slot(at).Get());
            return h;
        });
        DA(c, "values_at", 0, -1, (s, b, a) => StructValuesAt(StructOf(s), a));
        DA(c, "dig", 1, -1, (s, b, a) =>
        {
            var o = StructOf(s);
            int i = FieldAt(o, a[0]);
            var v = i < 0 ? Nil : o.Slot(i).Get();
            if (a.Length == 1 || v.IsNil)
                return v;
            return CallIfAnswers(v, "dig", Copied(a.AsSpan(1)))
                ?? throw Err(CTypeError, $"{Named(v)} does not have #dig method");
        });
    }
}
