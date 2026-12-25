using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;

namespace Boule.Runtime;

/// <summary>A .NET object as Ruby sees it. Exceptions are wrapped too, which is what makes them raisable.</summary>
public sealed class NetObject(NetClass c, object target) : RObject(c)
{
    public readonly object Target = target;
}

/// <summary>A .NET namespace: a module whose constants are found on demand. The root is the constant DotNet.</summary>
public sealed class NetNamespace(string path) : RClass(NetClass.RubyName(path), null, true)
{
    static readonly ConcurrentDictionary<Assembly, HashSet<string>> namespaces = new();

    // everything the application was deployed with, by simple name
    static readonly Lazy<Dictionary<string, string>> deployed = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .GroupBy(Path.GetFileNameWithoutExtension)
            .ToDictionary(g => g.Key, g => g.First())
    );

    public bool TryResolve(string name, out Value v)
    {
        lock (NetClass.Lock)
        {
            if (K.TryGetValue(name, out v))
                return true;
            var full = path == "" ? name : path + "." + name;
            RClass found =
                FindType(full) is { } type ? NetClass.For(type)
                : IsNamespace(full) ? new NetNamespace(full)
                : null;
            if (found == null)
            {
                if (Enumerable.Range(1, 8).Any(n => FindType(full + "`" + n) != null))
                    throw RT.Err(RT.CNotImpl, $"generic .NET types are not supported yet: {full}");
                return false;
            }
            K[name] = v = found;
            return true;
        }
    }

    static IEnumerable<Assembly> Loaded =>
        AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic);

    static Type FindType(string full)
    {
        static Type In(Assembly a, string n) => a.GetType(n) is { IsPublic: true } t ? t : null;
        foreach (var a in Loaded)
            if (In(a, full) is { } t)
                return t;
        // Not loaded yet: assemblies are usually named after a namespace, and System.dll forwards to most of the framework.
        for (var n = full; n != ""; n = n[..Math.Max(0, n.LastIndexOf('.'))])
            if (deployed.Value.ContainsKey(n) && In(Assembly.Load(n), full) is { } t)
                return t;
        return null;
    }

    static bool IsNamespace(string full) =>
        deployed.Value.Keys.Any(n => n == full || n.StartsWith(full + "."))
        || Loaded.Any(a =>
            namespaces
                .GetOrAdd(
                    a,
                    static a =>
                    {
                        var r = new HashSet<string>();
                        foreach (var t in a.GetExportedTypes())
                            for (
                                var n = t.Namespace ?? "";
                                n != "" && r.Add(n);
                                n = n[..Math.Max(0, n.LastIndexOf('.'))]
                            ) { }
                        return r;
                    }
                )
                .Contains(full)
        );
}

/// <summary>A .NET type: a class whose methods are the type's public members, under their own and their snake_case names.</summary>
public sealed class NetClass : RClass
{
    internal static readonly Lock Lock = new();
    static readonly ConcurrentDictionary<Type, NetClass> all = new();

    // Ruby's own methods win over a snake_case alias. The .NET name still reaches the member.
    static readonly HashSet<string> reserved =
    [
        .. "class clone display dup extend freeze hash initialize inspect itself method methods send tap then".Split(),
    ];
    static readonly HashSet<string> reservedOnClass =
    [
        .. reserved,
        .. "allocate ancestors constants include name new prepend private public superclass".Split(),
    ];

    const BindingFlags Inst = BindingFlags.Public | BindingFlags.Instance,
        Stat = BindingFlags.Public | BindingFlags.Static;

    public readonly Type Type;

    /// <summary>What a list holds, for converting what Ruby puts into it.</summary>
    readonly Type item;

    // the two names of each member, both ways; one table for instance and one for static members
    readonly Dictionary<string, string> twins = new(),
        staticTwins = new();

    NetClass(Type t, RClass super)
        : base(RubyName(t.ToString()), super)
    {
        Type = t;
        item =
            t.GetInterfaces()
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IList<>))
                ?.GetGenericArguments()[0]
            ?? typeof(object);
    }

    /// <summary>The other name of a .NET member that is about to be redefined in c, or null.</summary>
    internal static string Twin(RClass c, string name)
    {
        for (var k = c; k != null; k = k.Super)
            if (
                k is NetClass n && n.twins.TryGetValue(name, out var twin)
                || k is { IsSing: true, Attached: NetClass s }
                    && s.staticTwins.TryGetValue(name, out twin)
            )
                return twin;
        return null;
    }

    internal object ToItem(Value v) =>
        RT.TryToNet(v, item, out var o) >= 0
            ? o
            : throw RT.Err(
                RT.CTypeError,
                $"no implicit conversion of {(v.IsNil ? "nil" : RT.ClassOf(v).Real().Name)} into {item}"
            );

    internal static string RubyName(string net) =>
        net == "" ? "DotNet" : "DotNet::" + net.Replace(".", "::").Replace("+", "::");

    public static NetClass For(Type t)
    {
        if (all.TryGetValue(t, out var c))
            return c;
        lock (Lock)
        {
            if (all.TryGetValue(t, out c))
                return c;
            c = new NetClass(
                t,
                t == typeof(Exception) ? RT.CStandardError
                    : t.BaseType == null ? RT.CObject
                    : For(t.BaseType)
            );
            c.Fill();
            // published only when complete, so call sites never need to be reset for it
            return all[t] = c;
        }
    }

    void Fill()
    {
        var single = RT.Sing(this);
        void Add(RClass to, string name, Code m)
        {
            m.Owner = to;
            m.Name = name;
            to.M[name] = m;
        }
        bool enumerable = typeof(IEnumerable).IsAssignableFrom(Type),
            list = typeof(IList).IsAssignableFrom(Type);
        bool IsRubys(string alias) =>
            enumerable
                && (RT.CEnumerable.M.ContainsKey(alias) || RT.NetEnumerable.M.ContainsKey(alias))
            || list && RT.NetList.M.ContainsKey(alias);
        // ListMethods#[] handles positions like Array and leaves other keys to the type's own indexer
        var indexerName = list ? "__item" : "[]";
        void Member(bool isStatic, string name, string suffix, MemberInfo[] candidates)
        {
            var to = isStatic ? single : this;
            Add(to, name + suffix, new NetMethod(candidates));
            var alias = Snake(name) + suffix;
            if (
                !(isStatic ? reservedOnClass : reserved).Contains(alias)
                && !to.M.ContainsKey(alias)
                && (isStatic || !IsRubys(alias))
            )
            {
                Add(to, alias, new NetMethod(candidates));
                var pairs = isStatic ? staticTwins : twins;
                pairs[name + suffix] = alias;
                pairs[alias] = name + suffix;
            }
        }

        foreach (var flags in new[] { Inst, Stat })
        {
            bool isStatic = flags == Stat;
            // Inherited overloads belong to the set as soon as this type adds one of its own.
            var own = flags | BindingFlags.DeclaredOnly;
            foreach (var g in Type.GetMethods(own).Where(m => !m.IsSpecialName).GroupBy(m => m.Name))
                Member(
                    isStatic,
                    g.Key,
                    "",
                    Type.GetMember(g.Key, MemberTypes.Method, flags | BindingFlags.FlattenHierarchy)
                );
            foreach (var g in Type.GetProperties(own).GroupBy(p => p.Name))
            {
                var get = g.Select(p => p.GetGetMethod()).Where(m => m != null).ToArray();
                var set = g.Select(p => p.GetSetMethod()).Where(m => m != null).ToArray();
                bool indexer = g.First().GetIndexParameters().Length > 0;
                if (get.Length > 0 && indexer)
                    Add(this, indexerName, new NetMethod(get));
                else if (get.Length > 0)
                    Member(isStatic, g.Key, "", get);
                if (set.Length > 0 && indexer)
                    Add(this, indexerName + "=", new NetMethod(set));
                else if (set.Length > 0)
                    Member(isStatic, g.Key, "=", set);
            }
            foreach (var f in Type.GetFields(own).Where(f => !f.IsSpecialName))
            {
                Member(isStatic, f.Name, "", [f]);
                if (!f.IsInitOnly && !f.IsLiteral)
                    Member(isStatic, f.Name, "=", [f]);
            }
        }
        Add(
            single,
            "new",
            Type.IsAbstract ? new Undef() : new NetMethod(Type.GetConstructors(Inst), Type)
        );
        if (Type.IsArray && Type.GetArrayRank() > 1)
            Add(this, "[]", new NetMethod(typeof(Array).GetMember("GetValue")));
        // Enumerable and Array methods for collections: see prelude.rb
        if (enumerable && !typeof(IEnumerable).IsAssignableFrom(Type.BaseType))
            Inc.Add(RT.NetEnumerable);
        if (list && !typeof(IList).IsAssignableFrom(Type.BaseType))
            Inc.Add(RT.NetList);
        if (Super is NetClass)
            return;
        static object T(Value v) => ((NetObject)v.O).Target;
        F1 equal = (s, a) =>
            NetMethod.Guard(() => a.O is NetObject o && Equals(T(s), o.Target));
        Add(this, "==", new Bi1(equal));
        Add(this, "eql?", new Bi1(equal));
        Add(this, "hash", new Bi0(s => NetMethod.Guard(() => (long)T(s).GetHashCode())));
        Add(this, "to_s", new Bi0(s => NetMethod.Guard(() => T(s).ToString() ?? "")));
        Add(
            this,
            "inspect",
            new Bi0(s =>
                NetMethod.Guard(() => $"#<{RT.ClassOf(s).Real().Name}: {T(s)}>")
            )
        );
        if (Type == typeof(Exception))
            Add(this, "message", new Bi0(s => ((Exception)T(s)).Message));
    }

    /// <summary>Nested types, enum members, constants and read-only static fields.</summary>
    public bool TryResolve(string name, out Value v)
    {
        lock (Lock)
        {
            if (K.TryGetValue(name, out v))
                return true;
            if (Type.GetNestedType(name) is { IsGenericTypeDefinition: false } t)
                v = For(t);
            else if (
                Type.GetField(name, Stat) is { } f
                && (f.IsLiteral || f.IsInitOnly)
                && char.IsAsciiLetterUpper(name[0])
            )
                v = RT.ToRuby(f.GetValue(null));
            else
                return false;
            K[name] = v;
            return true;
        }
    }

    /// <summary>AppendLine to append_line, ToXML to to_xml, IOStream to io_stream.</summary>
    internal static string Snake(string s)
    {
        var b = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (
                i > 0
                && char.IsUpper(s[i])
                && s[i - 1] != '_'
                && (!char.IsUpper(s[i - 1]) || i + 1 < s.Length && char.IsLower(s[i + 1]))
            )
                b.Append('_');
            b.Append(char.ToLowerInvariant(s[i]));
        }
        return b.ToString();
    }
}

public static partial class RT
{
    internal static RClass NetEnumerable,
        NetList;

    static void BootInterop()
    {
        var root = new NetNamespace("");
        CObject.K["DotNet"] = root;
        RClass Module(string n)
        {
            var m = new RClass("DotNet::" + n, null, true);
            root.K[n] = m;
            return m;
        }
        NetEnumerable = Module("EnumerableMethods");
        NetList = Module("ListMethods");
        static IList L(Value s) => (IList)((NetObject)s.O).Target;
        static object Item(Value s, Value v) => ((NetClass)s.O.Class.Real()).ToItem(v);
        D0(NetList, "__size", s => (long)L(s).Count);
        D1(NetList, "__at", (s, i) => NetMethod.Guard(() =>
            ToRuby(L(s) is Array { Rank: > 1 } a ? a.Cast<object>().ElementAt((int)i.N) : L(s)[(int)i.N])
        ));
        DA(NetList, "__put", 2, 2, (s, b, a) => NetMethod.Guard(() =>
        {
            L(s)[(int)a[0].N] = Item(s, a[1]);
            return a[1];
        }));
        D1(NetList, "__add", (s, v) => NetMethod.Guard(() =>
        {
            L(s).Add(Item(s, v));
            return s;
        }));
        D1(NetList, "__remove_at", (s, i) => NetMethod.Guard(() =>
        {
            L(s).RemoveAt((int)i.N);
            return Nil;
        }));
        D0(NetEnumerable, "to_a", s => NetMethod.Guard(() =>
        {
            var r = new RArray();
            var e = Items(s);
            using var _ = e as IDisposable;
            while (e.MoveNext())
                r.Push(Entry(e));
            return r;
        }));
        // each goes one by one, so that it can stop early, and in Ruby, so that a Fiber can yield across it
        static IEnumerator Items(Value s) =>
            ((NetObject)s.O).Target is IDictionary d
                ? d.GetEnumerator()
                : ((IEnumerable)((NetObject)s.O).Target).GetEnumerator();
        // dictionaries give pairs, like Hash
        static Value Entry(IEnumerator e) =>
            e is IDictionaryEnumerator d
                ? new RArray([ToRuby(d.Key), ToRuby(d.Value)])
                : ToRuby(e.Current);
        static IEnumerator E(Value e) => (IEnumerator)((Holder)e.O).O2;
        D0(NetEnumerable, "__items", s => NetMethod.Guard(() => new Holder(Items(s))));
        D1(NetEnumerable, "__next?", (s, e) => NetMethod.Guard(() => E(e).MoveNext()));
        D1(NetEnumerable, "__item_of", (s, e) => NetMethod.Guard(() => Entry(E(e))));
        D1(NetEnumerable, "__done", (s, e) => NetMethod.Guard(() =>
        {
            (E(e) as IDisposable)?.Dispose();
            return Nil;
        }));
        D1(Sing(root), "load_assembly", (s, a) => NetMethod.Guard(() =>
        {
            var name = Str(a);
            _ = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                ? Assembly.LoadFrom(Path.GetFullPath(name))
                : Assembly.Load(name);
            return true;
        }));
    }
}
