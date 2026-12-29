using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Boule.Runtime;

/// <summary>A .NET object as Ruby sees it. Exceptions are wrapped too, which is what makes them raisable.</summary>
public sealed class NetObject(NetClass c, object target) : RObject(c)
{
    public readonly object Target = target;

    /// <summary>The iterations over this dictionary that are running.</summary>
    internal volatile WeakReference<Walk>[] Walks;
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

    /// <summary>Such as List`1, or null.</summary>
    internal Type FindGeneric(string name, int arguments) => FindType((path == "" ? "" : path + ".") + name + "`" + arguments);

    /// <summary>In C# `using` names a namespace, here it names the class.</summary>
    internal override IEnumerable<Refinement> ForUsing() =>
        base.ForUsing() is var own && own.Any() ? own : throw NetClass.NothingToUse(this, "a namespace");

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

    /// <summary>Leaves out types that cannot be loaded, because an assembly they need is missing or too old.</summary>
    static IEnumerable<Type> PublicTypes(Assembly a)
    {
        try
        {
            return a.GetExportedTypes();
        }
        catch (Exception e) when (e is IOException or TypeLoadException)
        {
            try
            {
                return a.GetTypes().Where(t => t.IsPublic);
            }
            catch (ReflectionTypeLoadException some)
            {
                return some.Types.Where(t => t?.IsPublic == true);
            }
        }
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
                        foreach (var t in PublicTypes(a))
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

/// <summary>
/// A .NET type: a class whose methods are the type's public members, under their own and their snake_case names. An interface is
/// a module without methods: the classes that implement it have them, and Ruby can add more.
/// </summary>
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

    /// <summary>What another Ractor gets for one of its objects.</summary>
    internal readonly NetPassing Passing;

    /// <summary>What a list or dictionary holds, for converting what Ruby puts into it.</summary>
    internal readonly Type Item = typeof(object),
        KeyType = typeof(object),
        Value = typeof(object);

    /// <summary>Ruby treats it as an Array, or as a Hash. A type that is both, like OrderedDictionary, is a Hash.</summary>
    internal readonly bool IsList,
        IsDictionary;

    /// <summary>It has only IReadOnlyList or IReadOnlyDictionary, so Ruby can change it through its own members only.</summary>
    internal readonly bool OnlyReads;

    /// <summary>
    /// Members of a read-only collection that are named like a method of Array or Hash that changes the receiver. Ruby's could only
    /// raise, so ArrayLike and HashLike call these instead. They are not in M, where a writable subclass would inherit them.
    /// </summary>
    readonly Dictionary<string, Code> ownChanges = new();

    /// <summary>What else the type can be indexed with, if it is a dictionary.</summary>
    readonly Type[] otherKeys = [];

    // for a type that has only the generic interface
    readonly ConstructorInfo untyped;
    readonly NetLookup lookup;

    // the two names of each member, both ways; one table for instance and one for static members
    readonly Dictionary<string, string> twins = new(),
        staticTwins = new();

    Refinement[] extensions;

    // List<> and the like: only what extension methods are for, no class that Ruby could get
    static readonly ConcurrentDictionary<Type, RClass> open = new();

    internal static RClass Open(Type definition) => open.GetOrAdd(definition, static t => new RClass(RubyName(t), null, true));

    /// <summary>The generic type that this one is made from, for its extension methods, or null.</summary>
    internal readonly RClass Definition;

    NetClass(Type t, RClass super)
        : base(RubyName(t), super, t.IsInterface)
    {
        Type = t;
        Passing = NetSharing.Of(t);
        if (t.IsGenericType)
            Definition = Open(t.GetGenericTypeDefinition());
        if (t.IsInterface)
            return;
        ConstructorInfo Adapter(Type adapter, Type[] of, Type implements) =>
            adapter.MakeGenericType(of).GetConstructor([implements.MakeGenericType(of)]);
        Type[] OtherKeys() =>
            [
                .. t.GetProperties(Inst)
                    .Where(p => p.GetGetMethod() != null)
                    .Select(p => p.GetIndexParameters())
                    .Where(p => p.Length == 1 && p[0].ParameterType != KeyType)
                    .Select(p => p[0].ParameterType),
            ];
        var pair = Generic(t, typeof(IDictionary<,>));
        if (pair != null || typeof(IDictionary).IsAssignableFrom(t))
        {
            IsDictionary = true;
            if (pair != null)
            {
                (KeyType, Value) = (pair[0], pair[1]);
                lookup = (NetLookup)Activator.CreateInstance(typeof(NetLookup<,>).MakeGenericType(pair));
            }
            if (!typeof(IDictionary).IsAssignableFrom(t))
                untyped = Adapter(typeof(UntypedDictionary<,>), pair, typeof(IDictionary<,>));
            otherKeys = OtherKeys();
            return;
        }
        var one = Generic(t, typeof(IList<>));
        // int[,] has no single position to go by, and System.Array may be one
        IsList =
            t.IsArray ? t.GetArrayRank() == 1
            : t != typeof(Array) && (one != null || typeof(IList).IsAssignableFrom(t));
        if (!IsList)
        {
            if (t == typeof(Array) || t.IsArray)
                return;
            // one that is both is a list, like GroupCollection, which is an IList and an IReadOnlyDictionary; but it stays what
            // its base class is
            if (super is not NetClass { IsDictionary: true } && Generic(t, typeof(IReadOnlyList<>)) is { } item)
            {
                (IsList, OnlyReads, Item) = (true, true, item[0]);
                untyped = Adapter(typeof(ReadOnlyListView<>), item, typeof(IReadOnlyList<>));
            }
            else if (Generic(t, typeof(IReadOnlyDictionary<,>)) is { } kv)
            {
                (IsDictionary, OnlyReads, KeyType, Value) = (true, true, kv[0], kv[1]);
                lookup = (NetLookup)Activator.CreateInstance(typeof(ReadOnlyLookup<,>).MakeGenericType(kv));
                untyped = Adapter(typeof(ReadOnlyDictionaryView<,>), kv, typeof(IReadOnlyDictionary<,>));
                otherKeys = OtherKeys();
            }
            return;
        }
        if (one != null)
            Item = one[0];
        if (!typeof(IList).IsAssignableFrom(t))
            untyped = Adapter(typeof(UntypedList<>), one, typeof(IList<>));
    }

    static Type[] Generic(Type t, Type definition) =>
        t.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == definition)
            ?.GetGenericArguments();

    internal IList List(object target) => target as IList ?? (IList)untyped.Invoke([target]);

    internal IDictionary Dictionary(object target) =>
        target as IDictionary ?? (IDictionary)untyped.Invoke([target]);

    /// <summary>The other name of a .NET member that is about to be redefined in c, or null.</summary>
    internal static string Twin(RClass c, string name)
    {
        for (var k = c; k != null; k = k.Super)
            if (
                k is NetClass n && n.twins.TryGetValue(name, out var twin)
                || k is { IsSing: true, Attached: NetClass s }
                    && s.staticTwins.TryGetValue(name, out twin)
            )
                // in a writable subclass the Ruby name is a method of ArrayLike or HashLike
                return
                    k is NetClass o
                    && (o.ownChanges.ContainsKey(name) || o.ownChanges.ContainsKey(twin))
                    && c.Real() is NetClass { OnlyReads: false }
                    ? null
                    : twin;
        return null;
    }

    /// <summary>What a read-only collection has itself under the name of a Ruby method that changes the receiver, or null.</summary>
    internal Code OwnChange(string name)
    {
        for (var c = this; c != null; c = c.Super as NetClass)
        {
            if (c.ownChanges.TryGetValue(name, out var m))
                return m;
            // a base class that is no collection comes after Array in the ancestors
            if (!c.IsList && !c.IsDictionary && c.M.TryGetValue(name, out m))
                return m is Undef ? null : m;
        }
        return null;
    }

    /// <summary>Whether the key is not one for the dictionary, but for another indexer of the type.</summary>
    internal bool HasOtherIndexer(Value key) =>
        otherKeys.Length > 0
        && RT.TryToNet(key, KeyType, out _) < 0
        && otherKeys.Any(t => RT.TryToNet(key, t, out _) >= 0);

    /// <summary>`using` with a static class activates its extension methods.</summary>
    internal override IEnumerable<Refinement> ForUsing()
    {
        if (IsMod)
            return base.ForUsing() is var own && own.Any() ? own : throw NothingToUse(this, "an interface");
        lock (Lock)
            extensions ??= NetExtensions.Of(this);
        return extensions.Length > 0
            ? extensions
            : throw RT.Err(RT.CTypeError, $"no extension methods that Ruby can use in {Name}");
    }

    internal static Exception NothingToUse(RClass given, string what) =>
        RT.Err(RT.CTypeError, $"{given.Name} is {what}; name the static class that has the extension methods");

    internal static bool IsReserved(string alias) => reserved.Contains(alias);

    /// <summary>Looks for exactly this key. In one step if possible, since other threads may change the dictionary.</summary>
    internal bool Find(object target, object key, out object value)
    {
        if (lookup != null)
            return lookup.Try(target, key, out value);
        var d = Dictionary(target);
        value = d[key];
        return value != null || d.Contains(key);
    }

    /// <summary>Whether the dictionary takes two keys for the same.</summary>
    internal bool SameKey(object target, object a, object b) =>
        lookup?.SameKey(target, a, b) ?? Equals(a, b);

    /// <summary>Converts something Ruby puts into a collection, or raises a TypeError.</summary>
    internal object Fit(Value v, Type into) =>
        RT.TryToNet(v, into, out var o) >= 0
            ? o
            : throw RT.Err(
                RT.CTypeError,
                $"no implicit conversion of {(v.IsNil ? "nil" : RT.ClassOf(v).Real().Label)} into {into}"
            );

    /// <summary>The object for a new key of a dictionary.</summary>
    internal object Key(Value k) =>
        (KeyType == typeof(object) && k.O is RString s ? s.ToString() : Fit(k, KeyType)) ?? throw RT.Err(RT.CTypeError, "nil cannot be a key of a .NET dictionary");

    /// <summary>
    /// What to look for in a dictionary. Where a key can be anything, an Integer may be there as an int and a String as a
    /// RubyString.
    /// </summary>
    internal IEnumerable<object> Keys(Value k)
    {
        if (KeyType == typeof(object) && k.O is RString s)
        {
            yield return s.ToString();
            yield return RT.Holder(s);
            yield break;
        }
        if (RT.TryToNet(k, KeyType, out var key) < 0 || key == null)
            yield break;
        yield return key;
        if (key is long n && KeyType != typeof(long) && n == (int)n)
            yield return (int)n;
    }

    /// <summary>With the type arguments in short: DotNet::System::Collections::Generic::List[Int32].</summary>
    static string RubyName(Type t)
    {
        return RubyName(t.IsGenericParameter || t.Namespace is not { } n ? "" : n) + "::" + Short(t);

        static string Short(Type t)
        {
            if (t.HasElementType)
                return Short(t.GetElementType()) + t.Name[t.GetElementType().Name.Length..];
            var name = t.Name;
            if (!t.IsGenericParameter)
                for (var o = t.DeclaringType; o != null; o = o.DeclaringType)
                    name = o.Name + "::" + name;
            // the arguments of the types around it are among those of a nested type
            name = Regex.Replace(name, "`[0-9]+", "");
            return t.IsGenericType
                ? $"{name}[{string.Join(", ", t.GetGenericArguments().Select(Short))}]"
                : name;
        }
    }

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
                t.IsInterface ? null
                    : t == typeof(Exception) ? RT.CStandardError
                    : t.BaseType == null ? RT.CObject
                    : For(t.BaseType)
            );
            c.Fill();
            // published only when complete, so call sites never need to be reset for it
            return all[t] = c;
        }
    }

    /// <summary>
    /// The interfaces that are ancestors, without those the base class has. Not .NET's own ones for generic math and parsing, such
    /// as INumber: they are about types, not objects, and numbers have dozens of them.
    /// </summary>
    IEnumerable<Type> Interfaces() =>
        Type.GetInterfaces()
            .Except(Type.BaseType?.GetInterfaces() ?? [])
            .Where(IsAncestor);

    internal static bool IsAncestor(Type i) =>
        i.IsVisible
        && i.Namespace != "System.Numerics"
        && !(i.Namespace == "System" && i.Name.EndsWith("Parsable`1"));

    void Fill()
    {
        var single = RT.Sing(this);
        void Add(RClass to, string name, Code m)
        {
            m.Owner = to;
            m.Name = name;
            to.M[name] = m;
        }
        bool enumerable = typeof(IEnumerable).IsAssignableFrom(Type);
        // a collection that inherits the methods from its base class does not need them again
        bool list = IsList && Super is not NetClass { IsList: true },
            dictionary = IsDictionary && Super is not NetClass { IsDictionary: true };
        // ArrayLike#[] handles positions like Array and leaves other keys to the type's own indexer
        var indexerName = IsList || IsDictionary ? "__item" : "[]";
        void Member(bool isStatic, string name, string suffix, MemberInfo[] candidates)
        {
            var to = isStatic ? single : this;
            Add(to, name + suffix, new NetMethod(candidates));
            var alias = Snake(name) + suffix;
            if (to.M.ContainsKey(alias))
                return;
            bool rubys = IsRubys(alias, isStatic, enumerable, IsList || Type == typeof(Array), IsDictionary);
            if (!rubys || OnlyReads && !isStatic && IsOwnChange(alias))
            {
                if (rubys)
                    ownChanges[alias] = new NetMethod(candidates) { Owner = this, Name = alias };
                else
                    Add(to, alias, new NetMethod(candidates));
                var pairs = isStatic ? staticTwins : twins;
                pairs[name + suffix] = alias;
                pairs[alias] = name + suffix;
            }
        }

        foreach (var flags in IsMod ? new[] { Stat } : [Inst, Stat])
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
                {
                    Add(this, indexerName + "=", new NetMethod(set));
                    if (OnlyReads)
                        ownChanges["[]="] = M[indexerName + "="];
                }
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
        // the last one goes first
        if (enumerable && !IsMod && !typeof(IEnumerable).IsAssignableFrom(Type.BaseType))
            Inc.Add(RT.NetEnumerable);
        if (list)
            Inc.AddRange([RT.CArray, RT.NetList]);
        if (dictionary)
            Inc.AddRange([RT.CHash, RT.NetDict]);
        Inc.AddRange(Interfaces().Reverse().Select(For));
        if (typeof(IComparable).IsAssignableFrom(Type) && !(Super is NetClass s && typeof(IComparable).IsAssignableFrom(s.Type)) && !IsMod)
            Add(this, "<=>", new Bi1((s, a) => NetMethod.Guard(() => Compare((IComparable)((NetObject)s.O).Target, a))));
        if (BlockDelegates.IsPair(Type))
            Add(this, "to_ary", new Bi0(s => NetMethod.Guard(() => Parts(((NetObject)s.O).Target))));
        if (Super is NetClass || IsMod)
            return;
        static object T(Value v) => ((NetObject)v.O).Target;
        F1 equal = (s, a) =>
            NetMethod.Guard(() => a.O is NetObject o && Equals(T(s), o.Target));
        Add(this, "==", new Bi1(equal));
        Add(this, "eql?", new Bi1(equal));
        Add(this, "hash", new Bi0(s => NetMethod.Guard(() => (long)T(s).GetHashCode())));
        Add(this, "to_s", new Bi0(s => NetMethod.Guard(() => new RString(T(s).ToString() ?? ""))));
        Add(
            this,
            "inspect",
            new Bi0(s =>
                NetMethod.Guard(() => $"#<{RT.ClassOf(s).Real().Label}: {NameText.Plain(T(s).ToString() ?? "")}>")
            )
        );
        if (Type == typeof(Exception))
            Add(this, "message", new Bi0(s => new RString(((Exception)T(s)).Message)));
    }

    /// <summary>For Ruby's sort, max and so on. nil if .NET cannot compare the two.</summary>
    static Value Compare(IComparable x, Value other)
    {
        if (other.IsNil)
            return RT.Nil; // for .NET, anything comes after null
        try
        {
            return Math.Sign(x.CompareTo(RT.ToNet(other)));
        }
        catch (Exception e) when (e is ArgumentException or InvalidCastException)
        {
            return RT.Nil;
        }
    }

    /// <summary>So that a block can take a pair or a tuple as |a, b|.</summary>
    static RArray Parts(object pair) =>
        pair is ITuple t
            ? new([.. Enumerable.Range(0, t.Length).Select(i => RT.ToRuby(t[i]))])
            : new([.. new[] { "Key", "Value" }.Select(n => RT.ToRuby(pair.GetType().GetProperty(n).GetValue(pair)))]);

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

    /// <summary>Whether a snake_case name stays with Ruby's own method, so that a member has only its .NET name.</summary>
    internal static bool IsRubys(string alias, bool isStatic, bool enumerable, bool array, bool dictionary) =>
        isStatic
            ? reservedOnClass.Contains(alias)
            : reserved.Contains(alias)
                || enumerable
                    && (RT.CEnumerable.M.ContainsKey(alias) || RT.NetEnumerable.M.ContainsKey(alias))
                || array && (RT.CArray.M.ContainsKey(alias) || RT.NetList.M.ContainsKey(alias))
                || dictionary && (RT.CHash.M.ContainsKey(alias) || RT.NetDict.M.ContainsKey(alias));

    /// <summary>Whether a read-only collection has a member of this snake_case name for itself, although Ruby's Array or Hash has it too.</summary>
    internal static bool IsOwnChange(string alias) => RT.Changes.Contains(alias) && !reserved.Contains(alias);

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
        NetList,
        NetDict;

    static void BootInterop()
    {
        var root = new NetNamespace("");
        CObject.K["DotNet"] = root;
        // not under DotNet, where everything is .NET's
        var interop = Module(Module(CObject, "Boule"), "Interop");
        NetEnumerable = Module(interop, "EnumerableLike");
        NetList = Module(interop, "ArrayLike");
        NetDict = Module(interop, "HashLike");
        static RClass Module(RClass outer, string n)
        {
            var m = new RClass(outer == CObject ? n : outer.Name + "::" + n, null, true);
            outer.K[n] = m;
            return m;
        }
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
            NetType(s) is { OnlyReads: true, IsList: true } ? NetL(s).GetEnumerator()
            : ((NetObject)s.O).Target is IDictionary d ? d.GetEnumerator()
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
