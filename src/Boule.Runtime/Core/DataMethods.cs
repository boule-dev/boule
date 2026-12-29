using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>Data. Its objects are stored like those of Struct.</summary>
public static partial class RT
{
    static RClass CData;

    /// <summary>Data.define(:member, ...) { class body }</summary>
    static Value DataDefine(Value s, Proc b, Value[] a)
    {
        var members = new RSymbol[a.Length];
        for (int i = 0; i < a.Length; i++)
        {
            var m = RSymbol.Get(Str(a[i]));
            if (m.Name.EndsWith('='))
                throw Err(CArgumentError, "invalid data member: " + m.Name);
            if (Array.IndexOf(members, m, 0, i) >= 0)
                throw Err(CArgumentError, "duplicate member: " + m.Name);
            members[i] = m;
        }
        var c = NewClass(null, (RClass)s.O, false);
        Inherited(c);
        c.Fields = new(members, Nil);
        var own = Sing(c);
        Def(own, "new", new DataNew());
        Def(own, "[]", new DataNew());
        D0(own, "members", k => MembersOf(((RClass)k.O).Fields));
        Def(own, "define", new Undef());
        TellOfMembers(c, "new", "[]", "members", "inspect");
        for (int i = 0; i < members.Length; i++)
        {
            Def(c, members[i].Name, new StructReader(i));
            Tell(c, members[i].Name, "added");
        }
        if (b != null)
            ClsEval(c, b);
        return c;
    }

    /// <summary>
    /// new of a class made by Data.define. initialize always gets keywords; if the class did not define one, the values go to
    /// their places directly.
    /// </summary>
    [StackTraceHidden, BuiltinFrame("Data.new")]
    sealed class DataNew : MN
    {
        /// <summary>The new object, or nothing if its class has an initialize of its own.</summary>
        static Value Plain(Value s, Value[] a)
        {
            var c = (RClass)s.O;
            if (a.Length != c.Fields.Members.Length || a.Length > 0 && a[^1].O is RHash { IsKw: true })
                return default;
            if (c.Find("initialize") is not DataInit)
                return default;
            var o = RStruct.New(c);
            for (int i = 0; i < a.Length; i++)
                o.Slot(i).Set(a[i]);
            o.Frozen = true;
            return o;
        }

        static Value[] Keywords(Value s, Value[] a)
        {
            if (a.Length > 0 && a[^1].O is RHash { IsKw: true })
                return a;
            var members = ((RClass)s.O).Fields.Members;
            if (a.Length > members.Length)
                throw Err(
                    CArgumentError,
                    $"wrong number of arguments (given {a.Length}, expected {(members.Length == 0 ? "0" : "0.." + members.Length)})"
                );
            if (a.Length == 0)
                return a;
            var h = new RHash { IsKw = true };
            for (int i = 0; i < a.Length; i++)
                h.Set(members[i], a[i]);
            return [h];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value CallN(Value s, Proc b, Value[] a) =>
            Plain(s, a) is { O: not null } o ? o : new New().CallN(s, b, Keywords(s, a));

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
            Plain(s, a) is { O: not null } o ? o : await new New().ACallN(s, b, Keywords(s, a));
    }

    [StackTraceHidden, BuiltinFrame("Data#initialize")]
    sealed class DataInit : Code
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value CallN(Value s, Proc b, Value[] a)
        {
            var o = MutStruct(s);
            var members = o.Fields.Members;
            RHash given = null;
            if (a.Length > 0)
                given = a.Length == 1 && a[0].O is RHash h ? h : throw ArgErr(a.Length, 0);
            var found = new bool[members.Length];
            var unknown = new List<Value>();
            foreach (var (k, v) in given?.Items() ?? [])
            {
                var name = MemberName(k);
                int i = FieldAt(o, name);
                if (i < 0)
                {
                    unknown.Add(name);
                    continue;
                }
                o.Slot(i).Set(v);
                found[i] = true;
            }
            Complain("missing", members.Where((_, i) => !found[i]).Select(m => (Value)m));
            Complain("unknown", unknown);
            o.Frozen = true;
            return Nil;
        }

        static void Complain(string what, IEnumerable<Value> keywords)
        {
            var names = keywords.Select(Inspect).ToArray();
            if (names.Length > 0)
                throw Err(CArgumentError, $"{what} keyword{(names.Length > 1 ? "s" : "")}: {string.Join(", ", names)}");
        }
    }

    /// <summary>A copy with some members changed. It goes through initialize, which may check them.</summary>
    [StackTraceHidden, BuiltinFrame("Data#with")]
    sealed class DataWith : MN
    {
        static Value[] Changed(Value s, Value[] a)
        {
            if (a.Length > 1 || a[0].O is not RHash { IsKw: true } changes)
                throw ArgErr(a.Length, 0);
            var all = (RHash)Send(s, "__to_h").O;
            foreach (var (k, v) in changes.Items())
                all.Set(k, v);
            all.IsKw = true;
            return [all];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value CallN(Value s, Proc b, Value[] a) =>
            a.Length == 0 ? s : new New().CallN(s.O.Class.Real(), null, Changed(s, a));

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
            a.Length == 0 ? s : await new New().ACallN(s.O.Class.Real(), null, Changed(s, a));
    }

    /// <summary>A Symbol or String. Struct also takes a number, Data does not.</summary>
    static Value MemberName(Value key) => key.O is RSymbol or RString ? key : V(Str(key));

    static void DataB()
    {
        var c = CData = Cl("Data", CObject);
        Def(Sing(c), "new", new Undef());
        DN(Sing(c), "define", (s, b, a) => DataDefine(s, b, a));
        Def(c, "initialize", new DataInit());
        c.M["initialize"].V = Vis.Private;
        D1(c, "initialize_copy", (s, a) =>
        {
            var o = MutStruct(s);
            if (a.O is not RStruct from || from.Class.Real() != o.Class.Real())
                throw Err(CTypeError, "initialize_copy should take same class object");
            for (int i = 0; i < o.Count; i++)
                o.Slot(i).Set(from.Slot(i).Get());
            o.Frozen = true;
            return s;
        });
        c.M["initialize_copy"].V = Vis.Private;
        // what a Struct does in the same way
        foreach (
            var name in new[] { "==", "eql?", "hash", "members", "__members", "__size", "__at", "__to_h" }
        )
            Def(c, name, CStruct.M[name].Clone());
        D0(c, "inspect", s => V(InspectStruct(s)));
        Also(c, "inspect", "to_s");
        Def(c, "with", new DataWith());
        D0(c, "deconstruct", s => new RArray(Values(StructOf(s))));
        D1(c, "deconstruct_keys", (s, keys) =>
        {
            if (keys.IsNil)
                return Send(s, "__to_h");
            if (keys.O is not RArray list)
                throw Err(CTypeError, $"wrong argument type {Named(keys)} (expected Array or nil)");
            var o = StructOf(s);
            var h = new RHash();
            var wanted = list.ToArray();
            for (int i = 0; i < wanted.Length && wanted.Length <= o.Count; i++)
            {
                var name = MemberName(wanted[i]);
                int at = FieldAt(o, name);
                if (at < 0)
                    break;
                h.Set(name, o.Slot(at).Get());
            }
            return h;
        });
    }
}
