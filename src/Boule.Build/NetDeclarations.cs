using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Boule.Runtime;
using Boule.Verneuil;

namespace Boule.Build;

/// <summary>
/// Declares .NET types in RBS the way Ruby sees them, for tools such as Steep. All of .NET would be too much, as nearly every type
/// leads to every other: it declares the types a project names, their base types, and those that their members mention. What
/// these mention in turn is untyped, unless it is among them.
/// </summary>
sealed partial class NetDeclarations(NetTypes types)
{
    const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

    readonly HashSet<Type> named = []; // generic ones without their arguments
    readonly NullabilityInfoContext nullability = new();

    // by Ruby path; more than one where .NET has the same name with different numbers of type parameters
    readonly SortedDictionary<string, List<Type>> declared = new(StringComparer.Ordinal);
    HashSet<Type> mentioned; // while looking for them
    HashSet<string> parameters; // of the type being written

    [GeneratedRegex(@"(?:::)?\b[A-Z]\w*(?:::[A-Z]\w*)+|\b[A-Z]\w*")]
    private static partial Regex Constant();

    /// <summary>Notes the types that a file names, in code or in the types of its comments.</summary>
    public void AddUsed(Node program, byte[] source, List<(int Start, int Length)> comments, TypeNames names)
    {
        var modules = new List<(int Start, int End, Scope Scope)>();
        var includes = new List<string>();
        var plain = new List<string>();
        void Visit(Node node, Scope scope)
        {
            var (inside, body) = node switch
            {
                ModuleNode m => (scope.Inside(m.constant_path), m.body),
                ClassNode c => (scope.Inside(c.constant_path), c.body),
                _ => default,
            };
            if (inside != null)
                modules.Add((node.Start, node.Start + node.Len, inside));
            if (node is ConstantReadNode or ConstantPathNode && ExportReader.NameOf(node) is { } name)
            {
                var full = names.Resolve(name, scope);
                if (!full.StartsWith("DotNet::"))
                    plain.Add(full);
                else
                    Add(full, 0);
            }
            if (node is CallNode { receiver: null, name: "include", arguments: ArgumentsNode a })
                foreach (var x in a.arguments)
                    if (ExportReader.NameOf(x) is { } module && names.Resolve(module, scope) is var space && space.StartsWith("DotNet"))
                        includes.Add(space);
            node.Kids(k => Visit(k, k == body && inside != null ? inside : scope));
        }
        Visit(program, Scope.Top);
        foreach (var name in plain.Distinct())
            if (!name.StartsWith("::") && !RT.CObject.K.ContainsKey(name.Split("::")[0]))
                foreach (var space in includes)
                    Add(space + "::" + name, 0);

        foreach (var (start, length) in comments)
        {
            // modules are in the order of their beginnings, so the last one around it is the innermost
            var scope = modules.LastOrDefault(m => m.Start < start && start < m.End).Scope ?? Scope.Top;
            var text = Encoding.UTF8.GetString(source, start, length);
            foreach (Match m in Constant().Matches(text))
                if (names.Resolve(m.Value, scope) is var full && full.StartsWith("DotNet::"))
                    Add(full, Arguments(text, m.Index + m.Length));
        }
    }

    /// <summary>The number of type arguments in brackets.</summary>
    static int Arguments(string text, int at)
    {
        if (at >= text.Length || text[at] != '[')
            return 0;
        int depth = 0,
            count = 1;
        for (; at < text.Length; at++)
            if (text[at] is '[' or '(' or '{')
                depth++;
            else if (text[at] is ']' or ')' or '}')
            {
                if (--depth == 0)
                    break;
            }
            else if (text[at] == ',' && depth == 1)
                count++;
        return count;
    }

    void Add(string name, int arguments)
    {
        var path = name.Split("::")[1..];
        if (path is ["System", "Array"])
            arguments = 0;
        try
        {
            if (types.Open(path, arguments) is { } type && IsKnown(type) && PathOf(type) != null)
                named.Add(type);
        }
        catch (ArgumentException) { } // in two assemblies, which is an error only where it is exported
    }

    readonly Dictionary<Type, bool> known = [];

    /// <summary>
    /// Whether the assemblies with all it is based on are referenced. If not, it is left out: a comment that mentions it is no
    /// reason to stop the build.
    /// </summary>
    bool IsKnown(Type type)
    {
        if (!known.TryGetValue(type, out var all))
            known[type] = all = Get(() =>
            {
                for (var t = type; t != null; t = t.BaseType)
                {
                    _ = t.IsByRefLike; // reads the attributes
                    foreach (var i in t.GetInterfaces())
                        _ = i.IsVisible;
                }
                return type.DeclaringType == null || IsKnown(type.DeclaringType);
            });
        return all;
    }

    /// <summary>The default value when something needs an assembly that is not referenced.</summary>
    static T Get<T>(Func<T> get)
    {
        try
        {
            return get();
        }
        catch (FileNotFoundException)
        {
            return default;
        }
    }

    /// <summary>The Ruby path of a type; null if Ruby code or RBS has no way to write it.</summary>
    static string PathOf(Type t)
    {
        t = Open(t);
        if (!t.IsVisible || t.IsByRefLike || t.DeclaringType is { IsGenericType: true })
            return null;
        var name = "DotNet::" + t.FullName.Replace(".", "::").Replace("+", "::");
        name = name.Split('`')[0];
        return name.Split("::").All(part => char.IsAsciiLetterUpper(part[0]) && part.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            ? name
            : null;
    }

    /// <summary>
    /// The name of a type parameter. Methods of Ruby's classes have parameters such as T too, and Steep 2.2 confuses the two:
    /// in class List[T] &lt; ::Array[T], map would give its block nothing it knows.
    /// </summary>
    static string NameOf(Type parameter) =>
        parameter.Name.Length > 1 ? parameter.Name
        : parameter.Name == "T" ? "Item"
        : "Item" + parameter.Name;

    static Type Open(Type t) => t.IsGenericType ? t.GetGenericTypeDefinition() : t;

    /// <summary>What a .NET type is in Ruby, where it is one of Ruby's own classes.</summary>
    static string RubyClass(Type t) =>
        Open(t).FullName switch
        {
            "System.SByte" or "System.Byte" or "System.Int16" or "System.UInt16" or "System.Int32" or "System.UInt32"
                or "System.Int64" or "System.UInt64" or "System.Numerics.BigInteger" => "::Integer",
            "System.Single" or "System.Double" => "::Float",
            "System.Char" or "System.String" or "Boule.RubyString" => "::String",
            "System.Collections.Generic.IList`1" => "::Array",
            "System.Collections.Generic.IDictionary`2" => "::Hash",
            _ => null,
        };

    // interfaces about types rather than objects are not in ancestors either
    static bool Counts(Type i) =>
        PathOf(i) != null
        && i.Namespace != "System.Numerics"
        && !(i.Namespace == "System" && i.Name.EndsWith("Parsable`1"))
        && RubyClass(i) == null;

    /// <summary>Adds a type and all that its declaration cannot do without.</summary>
    static void AddWithBases(Type type, HashSet<Type> all)
    {
        type = Open(type);
        if (PathOf(type) == null || !all.Add(type) || RubyClass(type) != null)
            return;
        if (type.BaseType != null)
            AddWithBases(type.BaseType, all);
        if (type.DeclaringType != null)
            AddWithBases(type.DeclaringType, all);
        if (type.IsInterface)
            foreach (var i in type.GetInterfaces().Where(Counts))
                AddWithBases(i, all);
    }

    public string Write()
    {
        var all = new HashSet<Type>();
        foreach (var type in named)
            AddWithBases(type, all);
        // these would bring in reflection
        var sources = all.Where(t => t.FullName is not ("System.Object" or "System.ValueType" or "System.Enum")).ToList();
        Declare(all);
        mentioned = [];
        foreach (var type in sources)
            Members(type, new());
        var paths = declared.Keys.ToHashSet();
        foreach (var type in mentioned.Where(t => !paths.Contains(PathOf(t))))
            AddWithBases(type, all);
        mentioned = null;
        declared.Clear();
        Declare(all);

        var text = new StringBuilder(
            """
            # Generated by Boule from .NET assemblies. Changes will be overwritten.

            # The type of a String that Ruby and .NET share.
            class RubyString = ::String

            module DotNet
              def self.load_assembly: (::String name) -> bool
            end

            """
        );
        var namespaces = declared.Keys.SelectMany(p => Outer(p)).Distinct().Where(p => p != "DotNet" && !declared.ContainsKey(p));
        foreach (var space in namespaces.Order(StringComparer.Ordinal))
            text.Append($"\nmodule {space}\nend\n");
        foreach (var (path, variants) in declared)
            Declaration(path, variants, text);
        return text.ToString();
    }

    static IEnumerable<string> Outer(string path)
    {
        while (path.LastIndexOf("::") is > 0 and var end)
            yield return path = path[..end];
    }

    void Declare(IEnumerable<Type> all)
    {
        foreach (var group in all.GroupBy(PathOf))
            declared[group.Key] = [.. group.OrderByDescending(t => t.GetGenericArguments().Length)];
    }

    static bool IsArrayClass(Type t) => t.FullName == "System.Array";

    static Type[] Implemented(Type t, string name) =>
        t.GetInterfaces().Append(t).FirstOrDefault(i => i.IsInterface && Open(i).FullName == name)?.GetGenericArguments();

    /// <summary>What Ruby treats a type as, and what it holds. The same rules as in NetClass.</summary>
    static (bool Enumerable, Type[] List, Type[] Dictionary, bool OnlyReads) KindOf(Type t)
    {
        const string collections = "System.Collections.";
        bool enumerable = Implemented(t, collections + "IEnumerable") != null;
        if ((Implemented(t, collections + "Generic.IDictionary`2") ?? Implemented(t, collections + "IDictionary")) is { } dictionary)
            return (enumerable, null, dictionary, false);
        if (IsArrayClass(t))
            return (enumerable, null, null, false);
        if ((Implemented(t, collections + "Generic.IList`1") ?? Implemented(t, collections + "IList")) is { } list)
            return (enumerable, list, null, false);
        if (t.IsInterface)
            return (enumerable, null, null, false);
        // a class with only a read-only interface; one with both is a list, unless its base class is a dictionary
        bool isDictionary = t.BaseType is { } b && KindOf(b).Dictionary != null;
        if (!isDictionary && Implemented(t, collections + "Generic.IReadOnlyList`1") is { } items)
            return (enumerable, items, null, true);
        var pairs = Implemented(t, collections + "Generic.IReadOnlyDictionary`2");
        return (enumerable, null, pairs, pairs != null);
    }

    void Declaration(string path, List<Type> variants, StringBuilder text)
    {
        var main = variants[0];
        if (RubyClass(main) is { } ruby)
        {
            text.Append($"\nclass {path} = {ruby}\n");
            return;
        }
        // where the same name also exists without type parameters, as with Task, they may be left out
        bool array = IsArrayClass(main);
        var all = array ? ["Item"] : main.GetGenericArguments().Select(NameOf).ToArray();
        var brackets = string.Join(", ", all.Select(p => $"unchecked out {p}{(array || variants.Count > 1 ? " = untyped" : "")}"));
        parameters = [.. all];
        var own = variants[^1].BaseType is { } b && PathOf(b) != path ? variants[^1] : main;
        SetParameters(own, main);
        bool enumerable = KindOf(own).Enumerable;
        text.Append(
            $"\n{(main.IsInterface ? "module" : "class")} {path}{(brackets == "" ? "" : $"[{brackets}]")}{Superclass(own)}\n"
        );
        foreach (var include in variants.SelectMany(v => { SetParameters(v, main); return Includes(v, path); }).DistinctBy(i => i.Split('[')[0]))
            text.Append($"  include {include}\n");
        var members = new Dictionary<string, List<Signature>>();
        foreach (var variant in variants)
        {
            SetParameters(variant, main);
            Members(variant, members);
        }
        SetParameters(main, main);
        if (enumerable && !array)
            Each(own, text);
        foreach (var field in variants[^1].GetFields(Public | BindingFlags.DeclaredOnly))
            if (!variants[^1].IsGenericType && Get(() => field.FieldType) != null && field.IsStatic && !field.IsSpecialName && (field.IsLiteral || field.IsInitOnly) && Regex.IsMatch(field.Name, "^[A-Z][A-Za-z0-9_]*$"))
                text.Append($"  {field.Name}: {TextOf(field.FieldType, Get(() => nullability.Create(field)), false)}\n");
        var aliases = new HashSet<string>();
        foreach (var (name, overloads) in members)
        {
            var head = $"  def {Quoted(name)}: ";
            text.Append(head).AppendJoin("\n" + new string(' ', head.Length - 2) + "| ", Combined(overloads)).Append('\n');
            if (AliasOf(main, name) is { } alias && !members.ContainsKey(alias) && aliases.Add(alias)) // URL and Url: the first has it
                text.Append($"  alias {Quoted(alias)} {Quoted(name)}\n");
        }
        text.Append("end\n");
    }

    // those of a type with fewer parameters mean nothing in the shared declaration
    void SetParameters(Type variant, Type main) =>
        parameters = variant == main ? [.. main.GetGenericArguments().Select(NameOf)] : [];

    static string AliasOf(Type type, string name)
    {
        bool isStatic = name.StartsWith("self.");
        var bare = isStatic ? name[5..] : name;
        if (!char.IsLetter(bare[0]) || bare == "initialize")
            return null;
        var (enumerable, list, dictionary, onlyReads) = KindOf(type);
        var suffix = bare.EndsWith('=') ? "=" : "";
        var alias = NetClass.Snake(bare.TrimEnd('=')) + suffix;
        return
            alias == bare
            || NetClass.IsRubys(alias, isStatic, enumerable, list != null || IsArrayClass(type), dictionary != null)
                && !(onlyReads && !isStatic && NetClass.IsOwnChange(alias))
            ? null
            : (isStatic ? "self." : "") + alias;
    }

    static readonly HashSet<string> keywords =
    [
        .. "alias and attr_accessor attr_reader attr_writer begin bool bot break case class def do else elsif end ensure extend false for".Split(),
        .. "if in include instance interface module next nil not or out prepend private public redo rescue retry return self singleton".Split(),
        .. "super then top true type unchecked undef unless until untyped use void when while yield".Split(),
    ];

    static string Quoted(string method)
    {
        var bare = method.StartsWith("self.") ? method[5..] : method;
        return bare != "[]" && bare != "[]=" && (!Regex.IsMatch(bare, "^[A-Za-z_][A-Za-z0-9_]*=?$") || keywords.Contains(bare.TrimEnd('='))) ? method[..^bare.Length] + "`" + bare + "`" : method;
    }

    /// <summary>The class above, unless it is Ruby's Object.</summary>
    string Superclass(Type t)
    {
        string Of(Type[] of) => string.Join(", ", (of is { Length: > 0 } ? of : null)?.Select(x => TextOf(x, null, false)) ?? ["untyped"]);
        if (t.IsInterface || t.FullName == "System.Object")
            return "";
        if (IsArrayClass(t))
            return " < ::Array[Item]";
        if (RubysOwn(t) is { } known)
        {
            var (_, list, dictionary, _) = KindOf(t);
            return " < " + (
                known == "::Array" ? $"::Array[{Of(list)}]"
                : known == "::Hash" ? $"::Hash[{(dictionary is { Length: 2 } ? Of(dictionary) : "untyped, untyped")}]"
                : known
            );
        }
        for (var super = t.BaseType; super != null; super = super.BaseType)
            if (PathOf(super) is { } path && declared.ContainsKey(path) && Declared(super, path) is { } text and not "untyped")
                return " < " + text;
        return "";
    }

    /// <summary>
    /// Ruby's class that takes the place of the .NET base class: lists are Arrays, dictionaries are Hashes. Really these are among
    /// the modules a class includes, but RBS only knows them as classes.
    /// </summary>
    static string RubysOwn(Type t)
    {
        if (t.FullName == "System.Exception")
            return "::StandardError";
        if (t.IsInterface)
            return null;
        var (_, list, dictionary, _) = KindOf(t);
        var super = t.BaseType is { } b ? KindOf(b) : default;
        return dictionary != null && super.Dictionary == null ? "::Hash"
            : list != null && super.List == null ? "::Array"
            : null;
    }

    IEnumerable<string> Includes(Type t, string path)
    {
        var (enumerable, list, dictionary, _) = KindOf(t);
        bool collection = list != null || dictionary != null || IsArrayClass(t);
        if (enumerable && !collection && (t.IsInterface ? IsEnumerable(t) : KindOf(t.BaseType) is { Enumerable: false }))
            yield return $"::Enumerable[{ElementOf(t)}]";
        var inherited = t.BaseType?.GetInterfaces() ?? [];
        foreach (var i in t.GetInterfaces().Except(inherited).Where(Counts).OrderBy(PathOf, StringComparer.Ordinal))
            if (
                PathOf(i) is var name
                && name != path
                && declared.ContainsKey(name)
                // they would come before the methods of Array and Hash
                && !(collection && !t.IsInterface && KindOf(i).Enumerable)
                && !(IsEnumerable(t) && IsEnumerable(i))
                && Declared(i, name) is var text and not "untyped"
            )
                yield return text;
    }

    static bool IsEnumerable(Type t) =>
        Open(t).FullName is "System.Collections.IEnumerable" or "System.Collections.Generic.IEnumerable`1";

    string ElementOf(Type t) =>
        Implemented(t, "System.Collections.Generic.IEnumerable`1") is [var item] ? TextOf(item, null, false) : "untyped";

    void Each(Type t, StringBuilder text)
    {
        var (_, list, dictionary, _) = KindOf(t);
        if (!t.IsInterface && (list != null || dictionary != null || KindOf(t.BaseType).Enumerable) || t.IsInterface && !IsEnumerable(t))
            return;
        var item = ElementOf(t);
        text.Append(
            $$"""
              def each: () { ({{item}}) -> void } -> self
                      | () -> ::Enumerator[{{item}}, self]
              def size: () -> ::Integer
              def length: () -> ::Integer
              def empty?: () -> bool

            """
        );
    }

    /// <param name="Weight">How little the parameters say: checkers take the first overload that fits.</param>
    readonly record struct Signature(string Parameters, string Returns, int Weight);

    static IEnumerable<string> Combined(List<Signature> all) =>
        all.OrderBy(s => s.Weight)
            .GroupBy(s => s.Parameters)
            .Select(g =>
            {
                var returns = g.Select(s => s.Returns).Distinct().ToArray();
                return $"({g.Key}) -> {(returns.Contains("untyped") ? "untyped" : returns is [var one] ? one : $"({string.Join(" | ", returns.Select(r => r == "void" ? "nil" : r))})")}";
            });

    /// <summary>Collects what a type adds to its superclass, by the name of the Ruby method.</summary>
    void Members(Type t, Dictionary<string, List<Signature>> into)
    {
        if (RubyClass(t) != null)
            return;
        void Add(string name, Signature? s)
        {
            if (s is not { } known || name.Contains('<')) // such as <Clone>$ of records
                return;
            if (!into.TryGetValue(name, out var list))
                into[name] = list = [];
            if (!list.Contains(known))
                list.Add(known);
        }
        // no constant leads to a generic class, so Ruby only meets its objects
        bool isGeneric = t.IsGenericType;
        if (!t.IsAbstract && !isGeneric)
        {
            if (t.IsValueType && !t.IsEnum)
                Add("initialize", new("", "void", 0));
            foreach (var c in t.GetConstructors())
                Add("initialize", Get(() => SignatureOf(c)));
        }
        // Array, Hash and StandardError do not have what the .NET base classes do
        var level = t;
        bool isList = IsArrayClass(t) || KindOf(t) is { List: not null } or { Dictionary: not null };
        var overridden = new HashSet<string>();
        for (; level != null; level = level.BaseType)
        {
            bool first = level == t;
            foreach (var group in level.GetMethods(Public | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName).GroupBy(m => (m.Name, m.IsStatic)))
            {
                if (group.Key.IsStatic && (!first || isGeneric))
                    continue;
                var name = (group.Key.IsStatic ? "self." : "") + group.Key.Name;
                if (!overridden.Add(name))
                    continue;
                // inherited overloads stay callable
                var known = new HashSet<string>();
                for (var from = level; from != null; from = from.BaseType)
                    foreach (var m in from.GetMethods(Public | BindingFlags.DeclaredOnly))
                        if (
                            m.Name == group.Key.Name
                            && m.IsStatic == group.Key.IsStatic
                            && Get(() => string.Join(",", m.GetParameters().Select(p => p.ParameterType.ToString()))) is { } types
                            && known.Add(types)
                        )
                            Add(name, Get(() => SignatureOf(m)));
            }
            foreach (var p in level.GetProperties(Public | BindingFlags.DeclaredOnly))
                foreach (var accessor in p.GetAccessors())
                {
                    if (Get(() => (accessor.ReturnType, accessor.ToString(), p.GetIndexParameters().Length)).ReturnType == null)
                        continue;
                    bool setter = accessor.ReturnType.FullName == "System.Void",
                        indexer = p.GetIndexParameters().Length > 0;
                    if (indexer && isList || accessor.IsStatic && (!first || isGeneric))
                        continue;
                    var name = (accessor.IsStatic ? "self." : "") + (indexer ? "[]" : p.Name) + (setter ? "=" : "");
                    if (overridden.Add(name + (indexer ? accessor.ToString() : "")))
                        Add(name, Get(() => SignatureOf(accessor)));
                }
            foreach (var f in level.GetFields(Public | BindingFlags.DeclaredOnly))
            {
                if (Get(() => f.FieldType) == null || f.IsSpecialName || f.IsStatic && (!first || isGeneric))
                    continue;
                var name = (f.IsStatic ? "self." : "") + f.Name;
                var info = Get(() => nullability.Create(f));
                if (!overridden.Add(name) || TextOf(f.FieldType, info, false) is not { } type)
                    continue;
                Add(name, new("", type, 0));
                if (!f.IsInitOnly && !f.IsLiteral)
                    Add(name + "=", new(TextOf(f.FieldType, info, true) + " value", "void", 0));
            }
            if (RubysOwn(t) == null && !IsArrayClass(t))
                break;
            if (t.FullName == "System.Exception") // its superclass in Ruby is StandardError alone
                break;
        }
    }

    /// <summary>A method as Ruby can call it; null if it cannot.</summary>
    Signature? SignatureOf(MethodBase m)
    {
        if (m.IsGenericMethodDefinition)
            return null;
        var result = "void";
        if (m is MethodInfo { ReturnType: var type, ReturnParameter: var returned } && type.FullName != "System.Void")
        {
            if (type.IsByRef)
                type = type.GetElementType();
            if (type.IsPointer || type.IsByRefLike)
                return null;
            result = TextOf(type, Get(() => nullability.Create(returned)), false);
            if (type.IsGenericParameter && IsMarkedNullable(returned, m))
                result = OrNil(result);
        }
        var all = new List<string>();
        int weight = 0;
        foreach (var p in m.GetParameters())
        {
            var t = p.ParameterType;
            if (t.IsByRef || t.IsPointer)
                return null;
            bool rest = p.GetCustomAttributesData().Any(a => a.AttributeType.FullName is "System.ParamArrayAttribute");
            if (t.IsByRefLike)
            {
                if (p.IsOptional)
                    break; // can only be left out
                return null;
            }
            var info = Get(() => nullability.Create(p));
            var text = rest ? TextOf(t.GetElementType(), info?.ElementType, true) : TextOf(t, info, true);
            weight += (text == "untyped" ? 100 : 0) + text.Count(c => c == '|') + (rest ? 10 : 0);
            if (text.Contains(" | ") && !text.EndsWith('?') && !text.EndsWith(']'))
                text = $"({text})";
            var name = p.Name is { } n && Regex.IsMatch(n, "^[a-z_][A-Za-z0-9_]*$") && !keywords.Contains(n) ? " " + n : "";
            all.Add((rest ? "*" : p.IsOptional ? "?" : "") + text + name);
        }
        return new(string.Join(", ", all), result, weight);
    }

    /// <summary>Whether C# says <c>T?</c> where the type is a type parameter.</summary>
    static bool IsMarkedNullable(ParameterInfo returned, MethodBase method)
    {
        static byte? Mark(IEnumerable<CustomAttributeData> all, string name) =>
            all.FirstOrDefault(a => a.AttributeType.Name == name)?.ConstructorArguments[0].Value as byte?;
        var mark = Mark(returned.GetCustomAttributesData(), "NullableAttribute")
            ?? Mark(method.GetCustomAttributesData(), "NullableContextAttribute");
        for (var t = method.DeclaringType; mark == null && t != null; t = t.DeclaringType)
            mark = Mark(t.GetCustomAttributesData(), "NullableContextAttribute");
        return mark == 2;
    }

    /// <param name="info">Whether it may be null; not known if null.</param>
    /// <param name="given">Whether Ruby passes it to .NET, which converts more than it returns.</param>
    string TextOf(Type t, NullabilityInfo info, bool given)
    {
        if (!t.IsGenericParameter && !t.HasElementType && !IsKnown(Open(t)))
            return "untyped";
        if (t.IsGenericType && Open(t).FullName == "System.Nullable`1")
            return OrNil(TextOf(t.GetGenericArguments()[0], null, given));
        var text = NotNull(t, info, given);
        bool mayBeNull =
            !t.IsValueType
            && !t.IsGenericParameter // the context calls all of them nullable, as an argument might be
            && (
                !given ? info?.ReadState == NullabilityState.Nullable
                : info != null && info.WriteState != NullabilityState.NotNull
            );
        return mayBeNull ? OrNil(text) : text;
    }

    static string OrNil(string text) =>
        text is "untyped" || text.EndsWith('?') ? text
        : text.Contains(" | ") && !text.EndsWith(']') ? $"({text})?"
        : text + "?";

    string NotNull(Type t, NullabilityInfo info, bool given)
    {
        const string generic = "System.Collections.Generic.";
        if (t.IsGenericParameter)
            return parameters?.Contains(NameOf(t)) == true ? NameOf(t) : "untyped";
        if (t.IsPointer || t.IsByRef || t.IsByRefLike)
            return "untyped";
        if (t.IsArray)
        {
            if (t.GetArrayRank() > 1)
                return "untyped";
            var item = TextOf(t.GetElementType(), info?.ElementType, given);
            return given && t.GetElementType().FullName == "System.Byte" ? "::String | ::Array[::Integer]"
                : !given && declared.ContainsKey("DotNet::System::Array") ? $"DotNet::System::Array[{item}]"
                : $"::Array[{item}]";
        }
        string Argument(int i) =>
            TextOf(t.GetGenericArguments()[i], info?.GenericTypeArguments is { } a && i < a.Length ? a[i] : null, given);
        var path = PathOf(t);
        // .NET takes an Array or Hash for its interface, as well as what implements it
        string Or(string ruby) =>
            t.IsInterface && Declared(t, path) is var net and not "untyped" ? ruby + " | " + net : ruby;
        switch (Open(t).FullName)
        {
            case "System.Void":
                return "void";
            case "System.Boolean":
                return "bool";
            case "System.Object" or "Boule.RubyValue":
                return "untyped";
            case "System.String" when given:
                return "::String | ::Symbol";
            case "System.Single" or "System.Double" when given:
                return "::Float | ::Integer";
            case "System.Decimal" when given:
                return $"::Integer | ::Float | {Declared(t, path)}".Replace(" | untyped", "");
            case generic + "IList`1":
                return $"::Array[{Argument(0)}]";
            case generic + "IDictionary`2":
                return $"::Hash[{Argument(0)}, {Argument(1)}]";
            case "System.Collections.IList":
                return "::Array[untyped]";
            case "System.Collections.IDictionary":
                return "::Hash[untyped, untyped]";
            case generic + "List`1" when given:
                return $"::Array[{Argument(0)}]";
            case generic + "IEnumerable`1" or generic + "ICollection`1" or generic + "IReadOnlyList`1" or generic + "IReadOnlyCollection`1" when given:
                return Or($"::Array[{Argument(0)}]");
            case "System.Collections.IEnumerable" or "System.Collections.ICollection" when given:
                return Or("::Array[untyped]");
            case generic + "Dictionary`2" when given:
                return $"::Hash[{Argument(0)}, {Argument(1)}]";
            case generic + "IReadOnlyDictionary`2" when given:
                return Or($"::Hash[{Argument(0)}, {Argument(1)}]");
        }
        return RubyClass(t) ?? Declared(t, path, info);
    }

    /// <summary>A type that has a declaration here, otherwise untyped.</summary>
    string Declared(Type t, string path, NullabilityInfo info = null)
    {
        if (path == null)
            return "untyped";
        var open = Open(t);
        if (mentioned != null && IsKnown(open))
            mentioned.Add(open);
        if (!declared.TryGetValue(path, out var variants) || !variants.Contains(open))
            return "untyped";
        if (!t.IsGenericType)
            return path;
        if (variants[0] != open)
            return "untyped";
        var of = t.GetGenericArguments();
        return $"{path}[{string.Join(", ", of.Select((a, i) => TextOf(a, info?.GenericTypeArguments is { } n && i < n.Length ? n[i] : null, false)))}]";
    }
}
