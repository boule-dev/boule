using System.Text;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// What a method checks, from its RBS types. A type that nothing can be said about, such as <c>untyped</c>, is not in here, and
/// neither is one that only exists in RBS: an interface, an alias or a type parameter.
/// </summary>
sealed class MethodTypes
{
    /// <summary>By the node of the parameter. For * and ** it is the type of each argument.</summary>
    readonly Dictionary<Node, string> parameters = new();

    /// <summary>The type of what the method returns, or null.</summary>
    public string Returns { get; private set; }

    /// <summary>In the form that <see cref="TypeSite"/> reads. Null if there is nothing to check.</summary>
    public string Of(Node parameter) => parameters.GetValueOrDefault(parameter);

    bool IsEmpty => parameters.Count == 0 && Returns == null;

    /// <summary>Reads the comments of a file and gives each def its types.</summary>
    /// <param name="names">Replaces the name of a class in a type, given the modules around the def, the outermost first.</param>
    /// <param name="warn">Gets what is wrong with a type, which is then not checked, and its line.</param>
    /// <param name="correct">Replaces types that are known to be wrong, see WrongTypes.</param>
    public static void Attach(
        ProgramNode program,
        byte[] source,
        List<(int, int)> found,
        Action<int, string> warn,
        Func<string, IReadOnlyList<Node>, string> names = null,
        Func<string, string, string> correct = null
    )
    {
        var comments = new RbsComments(source, found, correct);
        var parameters = comments.TypeParameters();
        var around = new List<Node>();
        Visit(program);

        void Visit(Node node)
        {
            if (node is DefNode def)
                try
                {
                    def.Types = Read(def, comments, new(parameters, names == null ? null : n => names(n, around)));
                }
                catch (RbsSyntaxException e)
                {
                    warn(e.Line, $"RBS: {e.Message}; the types of {def.name} are not checked");
                }
            bool isModule = node is ClassNode or ModuleNode;
            if (isModule)
                around.Add(node);
            node.Kids(Visit);
            if (isModule)
                around.RemoveAt(around.Count - 1);
        }
    }

    static MethodTypes Read(DefNode def, RbsComments comments, TypeNaming naming)
    {
        var functions = new List<(RbsNode Method, int Line)>();
        var types = new MethodTypes();
        var ps = def.parameters as ParametersNode;
        bool hasReturn = false;
        foreach (var (a, line) in comments.Above(def))
            switch (a.Kind["AST::Ruby::Annotations::".Length..])
            {
                case "SkipAnnotation":
                    return null;
                case "ColonMethodTypeAnnotation":
                    functions.Add((a.Node("method_type"), line));
                    break;
                case "MethodTypesAnnotation":
                    functions.AddRange(a.List("overloads").Select(o => (o.Node("method_type"), line)));
                    break;
                case "ParamTypeAnnotation":
                    var name = NameIn(a);
                    types.Add(
                        ps?.requireds.Concat(ps.optionals).Concat(ps.posts).Concat(ps.keywords).FirstOrDefault(p => NameOf(p) == name)
                            ?? throw Wrong(line, $"there is no parameter {name}"),
                        [a.Node("param_type")],
                        naming
                    );
                    break;
                case "SplatParamTypeAnnotation":
                    types.Add(ps?.rest ?? throw Wrong(line, "there is no * parameter"), [a.Node("param_type")], naming);
                    break;
                case "DoubleSplatParamTypeAnnotation":
                    types.Add(ps?.keyword_rest ?? throw Wrong(line, "there is no ** parameter"), [a.Node("param_type")], naming);
                    break;
                case "BlockParamTypeAnnotation":
                    if (a["question_location"] is (0, 0) && ps?.block is { } block)
                        types.parameters[block] = ABlock;
                    break;
                case "ReturnTypeAnnotation":
                    types.Returns = TypeText.Of([a.Node("return_type")], naming);
                    hasReturn = true;
                    break;
            }
        if (functions.Count > 0)
            types.AddFunctions(ps, functions, naming);
        else if (!hasReturn && comments.Behind(def) is var (type, _))
            types.Returns = TypeText.Of([type], naming);
        return types.IsEmpty ? null : types;
    }

    static readonly string ABlock = TypeSite.Encode("a block", [["CProc"]]);

    static string NameIn(RbsNode annotation)
    {
        var (start, end) = ((int, int))annotation["name_location"];
        return annotation.Text[start..end];
    }

    static string NameOf(Node parameter) =>
        parameter switch
        {
            RequiredParameterNode p => p.name,
            OptionalParameterNode p => p.name,
            RequiredKeywordParameterNode p => p.name,
            OptionalKeywordParameterNode p => p.name,
            _ => null, // (a, b)
        };

    static RbsSyntaxException Wrong(int line, string message) => new(message, 0) { Line = line };

    void Add(Node parameter, RbsNode[] any, TypeNaming naming)
    {
        if (TypeText.Of(any, naming) is { } type)
            parameters[parameter] = type;
    }

    /// <summary>
    /// With several signatures, each value has to fit one of them. Which of them all the arguments fit together is not looked at.
    /// </summary>
    void AddFunctions(ParametersNode ps, List<(RbsNode Method, int Line)> all, TypeNaming naming)
    {
        Node[] requireds = ps?.requireds ?? [],
            optionals = ps?.optionals ?? [],
            posts = ps?.posts ?? [],
            keywords = ps?.keywords ?? [];
        bool forwards = ps?.keyword_rest is ForwardingParameterNode;
        var found = new Dictionary<Node, List<RbsNode>>();
        void Note(Node parameter, RbsNode param, int line)
        {
            // such as (Integer a, String c) for (a, b, c): b is new, and would get the type of c
            if (
                param["name"] is string name
                && NameOf(parameter) is { } own
                && name != own
                && requireds.Concat(optionals).Concat(posts).Any(p => NameOf(p) == name)
            )
                throw Wrong(line, $"{name} is another parameter than in the type");
            if (!found.TryGetValue(parameter, out var types))
                found[parameter] = types = [];
            types.Add(param.Node("type"));
        }
        bool neverWithoutBlock = true;
        var returns = new List<RbsNode>();
        naming = naming with { TypeParameters = [.. naming.TypeParameters] };
        foreach (var (method, line) in all)
        {
            foreach (var p in method.List("type_params"))
                naming.TypeParameters.Add((string)p["name"]);
            neverWithoutBlock &= method.Node("block") is { } b && (bool)b["required"];
            var f = method.Node("type");
            returns.Add(f.Node("return_type"));
            if (f.Kind == "Types::UntypedFunction") // (?) -> T
            {
                foreach (var p in requireds.Concat(optionals).Concat(posts).Concat(keywords).Append(ps?.rest).Append(ps?.keyword_rest))
                    if (p != null)
                        found[p] = null;
                continue;
            }
            if (forwards) // (...) takes everything
                continue;

            RbsNode[] first = [.. f.List("required_positionals"), .. f.List("optional_positionals")],
                last = f.List("trailing_positionals");
            var rest = f.Node("rest_positionals");
            int least = f.List("required_positionals").Length + last.Length;
            if (
                least + (rest != null ? int.MaxValue / 2 : first.Length - f.List("required_positionals").Length) < requireds.Length + posts.Length
                || ps?.rest == null && first.Length + last.Length > requireds.Length + optionals.Length + posts.Length
            )
                throw Wrong(line, "the type does not fit the parameters");
            // from the end first: which argument goes to the parameters in front of a * depends on how many there are
            var given = first.Concat(last).ToList();
            var ending = new Stack<RbsNode>();
            for (int i = 0; i < posts.Length; i++)
            {
                ending.Push(last.Length > i || rest == null ? given[^1] : rest);
                if (last.Length > i || rest == null)
                    given.RemoveAt(given.Count - 1);
            }
            foreach (var p in posts)
                Note(p, ending.Pop(), line);
            int at = 0;
            foreach (var p in requireds.Concat(optionals))
                if ((at < given.Count ? given[at++] : rest) is { } type)
                    Note(p, type, line);
            if (ps?.rest is RestParameterNode r)
                foreach (var type in given.Skip(at).Append(rest))
                    if (type != null)
                        Note(r, type, line);

            var named = ((object, object)[])f["required_keywords"] ?? [];
            foreach (var (name, type) in named.Concat(((object, object)[])f["optional_keywords"] ?? []))
                if (keywords.FirstOrDefault(k => NameOf(k) == (string)name) is { } keyword)
                    Note(keyword, (RbsNode)type, line);
                else if (ps?.keyword_rest is KeywordRestParameterNode more)
                    Note(more, (RbsNode)type, line);
                else if (!TakesKeywordsAsHash(ps))
                    throw Wrong(line, $"there is no keyword {name}");
            if (f.Node("rest_keywords") is { } others && ps?.keyword_rest is KeywordRestParameterNode kr)
                Note(kr, others, line);
        }
        foreach (var (parameter, types) in found)
            if (types != null)
                Add(parameter, [.. types], naming);
        if (neverWithoutBlock && ps?.block is BlockParameterNode block)
            parameters[block] = ABlock;
        Returns = TypeText.Of([.. returns], naming);
    }

    /// <summary>A method without keywords gets those of a call as a Hash, its last argument.</summary>
    static bool TakesKeywordsAsHash(ParametersNode ps) =>
        ps is { keywords.Length: 0, keyword_rest: null } && (ps.rest != null || ps.requireds.Length + ps.optionals.Length + ps.posts.Length > 0);
}

/// <param name="Replace">Gives another name for that of a class. Null to keep them all.</param>
readonly record struct TypeNaming(HashSet<string> TypeParameters, Func<string, string> Replace);

/// <summary>Writes RBS types down for <see cref="TypeSite"/>.</summary>
static class TypeText
{
    /// <returns>Null if not every value can be told to be of one of the types or not.</returns>
    public static string Of(RbsNode[] any, TypeNaming naming)
    {
        var all = new List<string[]>();
        foreach (var type in any)
            if (Alternatives(type, naming) is { } some)
                all.AddRange(some);
            else
                return null;
        var shown = any.Select(t => Show(t, false)).Distinct().ToArray();
        return TypeSite.Encode(string.Join(" | ", shown), all);
    }

    /// <summary>One of these has to fit; each is a list of tests that all have to. Null if any value may be of the type.</summary>
    static List<string[]> Alternatives(RbsNode type, TypeNaming naming)
    {
        switch (type.Kind)
        {
            case "Types::Optional":
                if (Alternatives(type.Node("type"), naming) is not { } some)
                    return null;
                return [.. some, ["CNilClass"]];
            case "Types::Union":
                var union = new List<string[]>();
                foreach (var t in type.List("types"))
                    if (Alternatives(t, naming) is { } more)
                        union.AddRange(more);
                    else
                        return null;
                return union;
            case "Types::Intersection":
                List<string[]> all = [[]];
                foreach (var t in type.List("types"))
                    if (Alternatives(t, naming) is { } each) // what is not known does not narrow it down
                        all = [.. all.SelectMany(a => each.Select(b => (string[])[.. a, .. b]))];
                return all is [[]] ? null : all;
            case "Types::Bases::Bool":
                return [["CTrueClass"], ["CFalseClass"]];
            case "Types::Bases::Nil":
                return [["CNilClass"]];
            case "Types::Bases::Self" or "Types::Bases::Instance":
                return [["I"]];
            case "Types::Bases::Class":
                return [["K"]];
            case "Types::Proc":
                return [["CProc"]];
            case "Types::Tuple":
                return [["CArray"]];
            case "Types::Record":
                return [["CHash"]];
            case "Types::ClassInstance":
                var name = RbsComments.NameOf(type);
                int arguments = type.List("args").Length;
                if (naming.TypeParameters.Contains(name))
                    return null;
                name = naming.Replace?.Invoke(name) ?? name;
                return
                    arguments > 0 ? [["G" + arguments + " " + name]]
                    : [["C" + name]];
            case "Types::ClassSingleton":
                return [["M" + (RbsComments.NameOf(type) is var c && naming.Replace != null ? naming.Replace(c) : c)]];
            case "Types::Literal":
                return type["literal"] switch
                {
                    bool b => [[b ? "CTrueClass" : "CFalseClass"]],
                    string symbol => Literal(':', symbol, "CSymbol"),
                    RbsNode { Kind: "integer" } n => Literal('#', (string)n["value"], "CInteger"),
                    RbsNode { Kind: "string_value" } s => Literal('"', (string)s["value"], "CString"),
                    _ => null,
                };
            default: // untyped, void, top, bot, type parameters, aliases and interfaces
                return null;
        }
    }

    static List<string[]> Literal(char kind, string value, string type) => [[value.Any(char.IsControl) ? type : kind + value]];

    static string Show(RbsNode type, bool inside)
    {
        string List(IEnumerable<RbsNode> all, string between = ", ") => string.Join(between, all.Select(t => Show(t, between != ", ")));
        string Brackets(string s) => inside ? $"({s})" : s;
        switch (type.Kind)
        {
            case "Types::Optional":
                return Show(type.Node("type"), true) + "?";
            case "Types::Union":
                return Brackets(List(type.List("types"), " | "));
            case "Types::Intersection":
                return Brackets(List(type.List("types"), " & "));
            case "Types::Tuple":
                return "[" + List(type.List("types")) + "]";
            case "Types::Record":
                return "{ ... }";
            case "Types::Proc":
                return "Proc";
            case "Types::ClassSingleton":
                return $"singleton({RbsComments.NameOf(type)})";
            case "Types::ClassInstance" or "Types::Interface" or "Types::Alias":
                var arguments = type.List("args");
                return RbsComments.NameOf(type) + (arguments.Length > 0 ? $"[{List(arguments)}]" : "");
            case "Types::Variable":
                return (string)type["name"];
            case "Types::Bases::Any":
                return "untyped";
            case "Types::Literal":
                return type["literal"] switch
                {
                    bool b => b ? "true" : "false",
                    string symbol => ":" + symbol,
                    RbsNode { Kind: "string_value" } s => $"\"{s["value"]}\"",
                    RbsNode n => (string)n["value"],
                    _ => "?",
                };
            default:
                return type.Kind[(type.Kind.LastIndexOf(':') + 1)..].ToLowerInvariant();
        }
    }
}
