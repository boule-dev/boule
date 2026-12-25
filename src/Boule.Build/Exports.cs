using System.Text;
using Boule.Verneuil;

namespace Boule.Build;

enum NetKind
{
    Void,
    Long,
    Double,
    Bool,
    String,
    Object,
    RubyValue,
    List,
    Dictionary,
}

/// <param name="Of">What a list or dictionary holds.</param>
readonly record struct NetType(NetKind Kind, bool Nullable = false, params NetType[] Of)
{
    public bool IsValue => Kind is NetKind.Long or NetKind.Double or NetKind.Bool;

    /// <summary>What C# tells overloads apart by: nullable reference types are no types of their own.</summary>
    public string Signature =>
        Kind
        + (Of is { Length: > 0 } ? $"<{string.Join(", ", Of.Select(t => t.Signature))}>" : "")
        + (Nullable && IsValue ? "?" : "");
}

/// <summary>A .NET method to generate. Optional parameters and RBS overloads give several for one Ruby method.</summary>
sealed record ExportedMethod(
    string RubyName,
    string Name,
    (string Name, NetType Type)[] Parameters,
    NetType Returns
)
{
    /// <summary>What C# tells overloads apart by.</summary>
    public string Signature =>
        $"{Name}({string.Join(", ", Parameters.Select(p => p.Type.Signature))})";
}

/// <summary>A Ruby module or class that becomes a static class.</summary>
sealed class ExportedType(string name, string path)
{
    public readonly string Name = name,
        Path = path;
    public readonly List<ExportedType> Nested = [];
    public readonly List<ExportedMethod> Methods = [];

    public bool IsEmpty => Methods.Count == 0 && Nested.All(t => t.IsEmpty);

    /// <summary>The type at a path such as <c>Shop::Tax</c> below this one, added when missing.</summary>
    public ExportedType Child(string path)
    {
        var type = this;
        foreach (var name in path.Split("::"))
        {
            var child = type.Nested.Find(t => t.Name == name);
            if (child == null)
                type.Nested.Add(child = new(name, type.Path == "" ? name : type.Path + "::" + name));
            type = child;
        }
        return type;
    }
}

/// <summary>A mistake in the Ruby project, printed the way MSBuild recognises.</summary>
sealed class BuildError(string file, int line, int column, string message, bool warning = false) : Exception(message)
{
    public override string ToString()
    {
        var kind = warning ? "warning BOULE0002" : "error BOULE0001";
        return file == null ? $"boule : {kind}: {Message}"
            : line == 0 ? $"{file} : {kind}: {Message}"
            : $"{file}({line},{column}): {kind}: {Message}";
    }
}

/// <summary>
/// Finds the methods a file offers to .NET: <c>def self.</c> methods of modules and classes that have an RBS type. The rules for
/// which comment belongs to which method are those of RBS::InlineParser.
/// </summary>
sealed class ExportReader
{
    const string Supported = "Integer, Float, String, bool, nil, void, untyped, Array[T], Hash[K, V] and their optional forms (T?)";

    readonly string path;
    readonly byte[] source;
    readonly int[] lineStarts;
    readonly Dictionary<int, Comment> comments = new(); // by line
    readonly ExportedType root;
    readonly List<BuildError> errors,
        warnings;
    readonly HashSet<DefNode> considered = [];

    /// <param name="Text">Without the #.</param>
    /// <param name="Trailing">Whether code stands before it on its line.</param>
    readonly record struct Comment(int Column, string Text, bool Trailing);

    ExportReader(
        string path,
        byte[] source,
        List<(int, int)> found,
        ExportedType root,
        List<BuildError> errors,
        List<BuildError> warnings
    )
    {
        (this.path, this.source, this.root) = (path, source, root);
        (this.errors, this.warnings) = (errors, warnings);
        var starts = new List<int> { 0 };
        for (int i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                starts.Add(i + 1);
        lineStarts = starts.ToArray();
        foreach (var (start, length) in found)
        {
            if (source[start] != '#') // =begin
                continue;
            int line = LineAt(start),
                first = lineStarts[line - 1];
            comments[line] = new(
                start - first,
                Encoding.UTF8.GetString(source, start + 1, length - 1),
                source.AsSpan(first, start - first).ContainsAnyExcept(" \t"u8)
            );
        }
    }

    /// <param name="path">Shown in errors.</param>
    /// <param name="root">Receives what is found.</param>
    public static void Read(
        string path,
        byte[] source,
        Node program,
        List<(int, int)> comments,
        ExportedType root,
        List<BuildError> errors,
        List<BuildError> warnings
    )
    {
        var reader = new ExportReader(path, source, comments, root, errors, warnings);
        reader.Body(((ProgramNode)program).statements, "");
        reader.WarnAboutOthers(program, false);
    }

    int LineAt(int offset)
    {
        int i = Array.BinarySearch(lineStarts, offset);
        return i < 0 ? ~i : i + 1;
    }

    void Body(Node body, string scope)
    {
        if (body is BeginNode begin) // a body with a rescue
            body = begin.statements;
        if (body is not StatementsNode statements)
            return;
        var hidden = new HashSet<string>();
        foreach (var node in statements.body)
            if (node is CallNode { receiver: null, name: "private_class_method", arguments: ArgumentsNode a })
                foreach (var name in a.arguments.SelectMany(x => x is ArrayNode list ? list.elements : [x]))
                    if (((name as SymbolNode)?.unescaped ?? (name as StringNode)?.unescaped) is { } bytes)
                        hidden.Add(Encoding.UTF8.GetString(bytes));
        foreach (var node in statements.body)
            try
            {
                var (constant, inner) = node switch
                {
                    ModuleNode m => (m.constant_path, m.body),
                    ClassNode c => (c.constant_path, c.body),
                    _ => default,
                };
                if (constant != null)
                {
                    if (NameOf(constant) is { } name && !Annotations(node).Any(IsSkip))
                        Body(
                            inner,
                            name.StartsWith("::") ? name[2..]
                                : scope == "" ? name
                                : scope + "::" + name
                        );
                }
                else if (
                    scope != ""
                    && node is DefNode { receiver: SelfNode } def
                    && considered.Add(def)
                    && !hidden.Contains(def.name)
                )
                    Method(def, scope);
            }
            catch (BuildError e)
            {
                errors.Add(e);
            }
    }

    /// <summary>
    /// Finds typed methods of modules that are written in a way <see cref="Body"/> does not export. Instance methods are left
    /// alone: Ruby projects type them for other tools.
    /// </summary>
    /// <param name="singleton">Whether a plain <c>def</c> here defines a method of the module itself.</param>
    void WarnAboutOthers(Node node, bool singleton)
    {
        switch (node)
        {
            case DefNode def:
                if ((singleton || def.receiver != null) && !considered.Contains(def))
                {
                    if (HasType(def))
                        Warn(
                            def.Line,
                            $"{def.name} has a type but is not exported; only 'def self.{def.name}' directly in a module or class is"
                        );
                    else
                        WarnAboutGap(def);
                }
                return;
            case CallNode { receiver: null, name: "private" or "private_class_method" }:
                return;
            case ModuleNode or ClassNode when IsSkipped(node):
                return;
            case ModuleNode m:
                WarnInBody(m.body, IsItsOwnInstance(m.body));
                return;
            case ClassNode c:
                WarnInBody(c.body, false);
                return;
            case SingletonClassNode s:
                WarnInBody(s.body, true);
                return;
            default:
                node.Kids(k => WarnAboutOthers(k, singleton));
                return;
        }
    }

    void WarnInBody(Node body, bool singleton)
    {
        if (body is not StatementsNode statements)
        {
            if (body != null)
                WarnAboutOthers(body, singleton);
            return;
        }
        bool isPrivate = false;
        foreach (var node in statements.body)
            if (node is CallNode { receiver: null, arguments: null, name: "private" or "public" } visibility)
                isPrivate = visibility.name == "private";
            else if (!(isPrivate && node is DefNode { receiver: null }))
                WarnAboutOthers(node, singleton);
    }

    /// <summary>Whether a module uses <c>module_function</c> or <c>extend self</c>.</summary>
    static bool IsItsOwnInstance(Node body) =>
        body is StatementsNode statements
        && statements.body.Any(n =>
            n is CallNode { receiver: null, name: "module_function" }
            || n is CallNode { receiver: null, name: "extend", arguments: ArgumentsNode a } && a.arguments.Any(x => x is SelfNode)
        );

    bool IsSkipped(Node node)
    {
        try
        {
            return Annotations(node).Any(IsSkip);
        }
        catch (BuildError) // reported before, where it matters
        {
            return false;
        }
    }

    bool HasType(DefNode def)
    {
        try
        {
            var annotations = Annotations(def);
            return !annotations.Any(IsSkip) && (annotations.Count > 0 || TrailingType(def) != null);
        }
        catch (BuildError)
        {
            return true;
        }
    }

    /// <summary>A comment belongs to a method only when no line is between them.</summary>
    void WarnAboutGap(DefNode def)
    {
        int line = def.Line - 1;
        while (line > 0 && source.AsSpan(lineStarts[line - 1]..lineStarts[line]).Trim(" \t\r\n"u8).IsEmpty)
            line--;
        if (line == def.Line - 1)
            return;
        for (; comments.TryGetValue(line, out var c) && !c.Trailing; line--)
            if (StartsAnnotation(c.Text))
            {
                Warn(line, $"this comment does not apply to {def.name}, as there is an empty line between them");
                return;
            }
    }

    void Warn(int line, string message) => warnings.Add(new(path, line, 1, message, true));

    static string NameOf(Node constant) =>
        constant switch
        {
            ConstantReadNode c => c.name,
            ConstantPathNode { parent: null } c => "::" + c.name,
            ConstantPathNode c when NameOf(c.parent) is { } parent => parent + "::" + c.name,
            _ => null, // module object::Name
        };

    static bool IsSkip((RbsNode Node, int) annotation) =>
        annotation.Node.Kind == "AST::Ruby::Annotations::SkipAnnotation";

    void Method(DefNode def, string scope)
    {
        var annotations = Annotations(def);
        if (annotations.Any(IsSkip))
            return;
        var types = new List<(RbsNode Function, int Line)>();
        var byName = new Dictionary<string, (RbsNode Type, int Line)>();
        (RbsNode Type, int Line)? returns = null;

        foreach (var (a, line) in annotations)
            switch (a.Kind["AST::Ruby::Annotations::".Length..])
            {
                case "ColonMethodTypeAnnotation":
                    types.Add((FunctionOf(a.Node("method_type"), line), line));
                    break;
                case "MethodTypesAnnotation":
                    if (a["dot3_location"] is not (0, 0))
                        throw Error(line, "'...' in a method type is not supported");
                    foreach (var overload in a.List("overloads"))
                        types.Add((FunctionOf(overload.Node("method_type"), line), line));
                    break;
                case "ParamTypeAnnotation":
                    var (start, end) = ((int, int))a["name_location"];
                    byName[a.Text[start..end]] = (a.Node("param_type"), line);
                    break;
                case "ReturnTypeAnnotation":
                    returns = (a.Node("return_type"), line);
                    break;
                case "SplatParamTypeAnnotation"
                or "DoubleSplatParamTypeAnnotation"
                or "BlockParamTypeAnnotation":
                    throw Error(line, "*, ** and & parameters cannot be exported yet");
            }
        if (types.Count == 0 && returns == null && TrailingType(def) is { } trailing)
            returns = trailing;
        if (types.Count == 0 && byName.Count == 0 && returns == null)
        {
            WarnAboutGap(def);
            return;
        }

        var parameters = def.parameters as ParametersNode;
        if (parameters?.keywords.Any(k => k is RequiredKeywordParameterNode) == true)
            throw Error(def.Line, $"{def.name} requires keyword arguments, which cannot be exported yet");
        string[] required = Names(parameters?.requireds),
            optional = Names(parameters?.optionals),
            last = Names(parameters?.posts);

        var type = root.Child(scope);
        if (types.Count == 0)
        {
            if (parameters is { rest: not null } or { keywords.Length: > 0 } or { keyword_rest: not null })
                throw Error(def.Line, "optional keywords, * and ** cannot be exported yet");
            var known = required.Concat(optional).Concat(last).ToHashSet();
            if (byName.Keys.FirstOrDefault(n => !known.Contains(n)) is { } stray)
                throw Error(byName[stray].Line, $"{def.name} has no parameter {stray}");
            (string, NetType)[] Typed(string[] names) =>
                [
                    .. names.Select(n =>
                        (
                            n,
                            byName.TryGetValue(n, out var t)
                                ? Convert(t.Type, t.Line, false)
                                : new(NetKind.Object, true)
                        )
                    ),
                ];
            Add(
                type,
                def,
                Typed(required),
                Typed(optional),
                Typed(last),
                returns is { } r ? Convert(r.Type, r.Line, true) : new(NetKind.RubyValue),
                def.Line
            );
            return;
        }

        int most = parameters?.rest != null ? int.MaxValue : required.Length + optional.Length + last.Length;
        foreach (var (f, line) in types)
        {
            RbsNode[] first = f.List("required_positionals"),
                middle = f.List("optional_positionals"),
                final = f.List("trailing_positionals");
            int least = first.Length + final.Length;
            if (least < required.Length + last.Length || least + middle.Length > most)
                throw Error(line, $"the type does not fit the parameters of {def.name}");
            var names = required.Concat(optional).Concat(last).ToArray();
            int i = 0;
            (string, NetType)[] Typed(RbsNode[] all) =>
                [
                    .. all.Select(p =>
                    {
                        var own = i < names.Length ? names[i] : null;
                        i++;
                        return ((string)p["name"] ?? own ?? "arg" + i, Convert(p.Node("type"), line, false));
                    }),
                ];
            Add(type, def, Typed(first), Typed(middle), Typed(final), Convert(f.Node("return_type"), line, true), line);
        }
    }

    static string[] Names(Node[] parameters) =>
        parameters == null
            ? []
            :
            [
                .. parameters.Select(p =>
                    p switch
                    {
                        RequiredParameterNode x => x.name,
                        OptionalParameterNode x => x.name,
                        _ => null, // def self.sum((a, b))
                    }
                ),
            ];

    /// <summary>One method for each number of optional arguments, so that Ruby works out the defaults.</summary>
    void Add(
        ExportedType type,
        DefNode def,
        (string, NetType)[] first,
        (string, NetType)[] optional,
        (string, NetType)[] last,
        NetType returns,
        int line
    )
    {
        for (int n = optional.Length; n >= 0; n--)
        {
            var parameters = first
                .Concat(optional.Take(n))
                .Concat(last)
                .Select((p, i) => (Name: Camel(p.Item1 ?? "arg" + (i + 1)), Type: p.Item2))
                .ToArray();
            var method = new ExportedMethod(
                def.name,
                NameFor(def, returns),
                parameters,
                returns
            );
            if (type.Methods.Find(m => m.Signature == method.Signature) is { } other)
                throw Error(
                    line,
                    other.RubyName == def.name
                        ? $"{def.name} has two types that look the same to .NET: {method.Signature}"
                        : $"{def.name} and {other.RubyName} would both become {method.Signature}"
                );
            type.Methods.Add(method);
        }
    }

    /// <summary>The reverse of how Bind finds a Ruby method: AddItem for add_item, IsEmpty for empty?.</summary>
    string NameFor(DefNode def, NetType returns)
    {
        var ruby = def.name;
        var bare = ruby.TrimEnd('?', '!');
        if (ruby.EndsWith('=') || bare == "" || !(char.IsLetter(bare[0]) || bare[0] == '_'))
            throw Error(def.Line, $"operators and setters such as {ruby} cannot be exported yet");
        var name = Pascal(bare);
        bool question = ruby.EndsWith('?') && def.parameters == null && returns.Kind == NetKind.Bool;
        return question && !new[] { "is_", "has_", "can_" }.Any(bare.StartsWith) ? "Is" + name : name;
    }

    static string Pascal(string s) =>
        s.Trim('_') is "" ? s
            : string.Concat(
                s.Split('_', StringSplitOptions.RemoveEmptyEntries)
                    .Select(w => char.ToUpperInvariant(w[0]) + w[1..])
            );

    static string Camel(string s) => Pascal(s) is var p && p == s ? s : char.ToLowerInvariant(p[0]) + p[1..];

    RbsNode FunctionOf(RbsNode method, int line)
    {
        if (method.List("type_params").Length > 0)
            throw Error(line, "generic methods cannot be exported yet");
        if (method["block"] != null)
            throw Error(line, "methods with a block cannot be exported yet");
        var f = method.Node("type");
        if (f.Kind == "Types::UntypedFunction")
            throw Error(line, "(?) says nothing about the parameters; list them to export the method");
        if (f["rest_positionals"] != null || f["rest_keywords"] != null || f["forwarding"] != null)
            throw Error(line, "*, ** and ... parameters cannot be exported yet");
        if ((((object, object)[])f["required_keywords"]).Length + (((object, object)[])f["optional_keywords"]).Length > 0)
            throw Error(line, "keyword arguments cannot be exported yet");
        return f;
    }

    NetType Convert(RbsNode type, int line, bool isReturn)
    {
        switch (type.Kind)
        {
            case "Types::Optional":
                return OrNil(Convert(type.Node("type"), line, isReturn));
            case "Types::Union" when type.List("types").Where(t => t.Kind != "Types::Bases::Nil").ToArray() is [var one]:
                return OrNil(Convert(one, line, isReturn));
            case "Types::Bases::Bool":
                return new(NetKind.Bool);
            case "Types::Bases::Any" or "Types::Bases::Top":
                return isReturn ? new(NetKind.RubyValue) : new(NetKind.Object, true);
            case "Types::Bases::Void" or "Types::Bases::Nil" when isReturn:
                return new(NetKind.Void);
            case "Types::ClassInstance":
                var name = type.Node("name");
                var path = (object[])name.Node("namespace")["path"];
                var of = type.List("args");
                if (path.Length > 0)
                    break;
                // the same type as parameter and result, so that what one method returns fits another
                NetType Element(RbsNode t) => Convert(t, line, false);
                switch ((name["name"], of.Length))
                {
                    case ("Array", 1):
                        return new(NetKind.List, false, Element(of[0]));
                    case ("Hash", 2):
                        var key = Element(of[0]);
                        if (key.Nullable && key.Kind != NetKind.Object)
                            throw Error(line, "nil cannot be a key of a .NET dictionary");
                        return new(NetKind.Dictionary, false, key with { Nullable = false }, Element(of[1]));
                    case ("Array" or "Hash", 0):
                        throw Error(line, $"say what the {name["name"]} holds, for example {(name["name"] is "Array" ? "Array[String]" : "Hash[String, Integer]")}");
                }
                if (of.Length > 0)
                    break;
                switch (name["name"])
                {
                    case "Integer":
                        return new(NetKind.Long);
                    case "Float":
                        return new(NetKind.Double);
                    case "String":
                        return new(NetKind.String);
                }
                break;
        }
        throw Error(line, $"this type cannot be exported yet: {TextOf(type)}. Supported are {Supported}");
    }

    static NetType OrNil(NetType t) =>
        t.Kind is NetKind.RubyValue or NetKind.Void ? t : t with { Nullable = true };

    /// <summary>The annotations above a definition, with their lines.</summary>
    List<(RbsNode Node, int Line)> Annotations(Node definition)
    {
        var all = new List<(RbsNode, int)>();
        int last = definition.Line - 1,
            first = last;
        if (!comments.TryGetValue(last, out var bottom) || bottom.Trailing)
            return all;
        while (comments.TryGetValue(first - 1, out var c) && !c.Trailing && c.Column == bottom.Column)
            first--;
        for (int line = first; line <= last; )
        {
            var text = comments[line].Text;
            int start = line++;
            if (!StartsAnnotation(text))
                continue;
            // an annotation goes on in the lines indented further
            var whole = new StringBuilder(Strip(text));
            for (; line <= last && Strip(comments[line].Text) is var more && more.StartsWith(' '); line++)
                whole.Append('\n').Append(more);
            if (Parse(whole.ToString(), start, false) is { } node)
                all.Add((node, start));
        }
        return all;
    }

    static string Strip(string comment) => comment.StartsWith(' ') ? comment[1..] : comment;

    static bool StartsAnnotation(string comment) =>
        comment.StartsWith(':')
        || Strip(comment) is var s
            && s.StartsWith("@rbs")
            && (s.Length == 4 || !(char.IsLetterOrDigit(s[4]) || s[4] == '_'));

    /// <summary>The return type in <c>def self.pi #: Float</c>.</summary>
    (RbsNode, int)? TrailingType(DefNode def)
    {
        int header = def.parameters is { } p ? LineAt(p.Start + p.Len) : def.Line,
            end = LineAt(def.Start + def.Len);
        foreach (int line in new[] { header, end })
            if (
                comments.TryGetValue(line, out var c)
                && c.Trailing
                && c.Text.StartsWith(':')
                && Parse(c.Text, line, true) is { Kind: "AST::Ruby::Annotations::NodeTypeAssertion" } a
            )
                return (a.Node("type"), line);
        return null;
    }

    RbsNode Parse(string text, int line, bool trailing)
    {
        try
        {
            var node = RbsAnnotation.Parse(text, trailing);
            if (node != null)
                node.Text = text;
            return node;
        }
        catch (RbsSyntaxException e)
        {
            var before = text[..Math.Min(e.Position, text.Length)];
            throw Error(line + before.Count(c => c == '\n'), "RBS syntax error: " + e.Message);
        }
    }

    static string TextOf(RbsNode type)
    {
        var name = type.Kind[(type.Kind.LastIndexOf(':') + 1)..];
        return type.Kind == "Types::ClassInstance" && type.Node("name")["name"] is string s
            ? type.List("args").Length > 0 ? s + "[...]" : s
            : name.ToLowerInvariant();
    }

    BuildError Error(int line, string message) =>
        new(path, line, comments.TryGetValue(line, out var c) ? c.Column + 1 : 1, message);
}
