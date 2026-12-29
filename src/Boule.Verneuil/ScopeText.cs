using System.Text;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// The scopes around a call of eval or binding as text, for code that is saved: which variables there are, and what else the compiler asks about the code around a string.
/// The classes with the variables are not in the text, because the objects are there when it is read.
/// </summary>
static class ScopeText
{
    const char part = '\u0001';

    [Flags]
    enum Has
    {
        Block = 1,
        Lam = 2,
        Tag = 4,
        Shares = 8,
        Cell = 16,
        Blocks = 32,
        Refined = 64,
        It = 128,
        All = 256,
        Env = 512,
    }

    /// <summary>One line for each scope, from the inside out.</summary>
    /// <exception cref="NotSupportedException">A variable has a name that the DLL cannot hold.</exception>
    public static string Of(Scope scope)
    {
        var lines = new List<string>();
        bool reaches = true; // the variables outside of a method or class body are not visible in it
        for (var s = scope; s != null; s = s.P)
        {
            var has = (s.Block ? Has.Block : 0) | (s.Lam ? Has.Lam : 0) | (s.Tag ? Has.Tag : 0) | (s.Shares ? Has.Shares : 0) | (s.HasCell ? Has.Cell : 0)
                | (s.HasBlocks ? Has.Blocks : 0) | (s.Refined ? Has.Refined : 0) | (s.HasIt ? Has.It : 0) | (s.All ? Has.All : 0)
                | (reaches && s.Env != null ? Has.Env : 0);
            string[] parts =
            [
                ((int)has).ToString(),
                s.Blocks.ToString(),
                s.Label ?? "",
                s.Place ?? "",
                Names(s.Names),
                Names(reaches && s.Env != null ? s.F.Keys : []),
                Names((s.Assigned ?? []).Select(a => a.Key + (a.Value ? "!" : ""))),
                .. NodeText(s.N),
            ];
            if (parts.Any(p => p.Contains(part) || p.Contains('\n')))
                throw new NotSupportedException("a scope with an unusual name");
            lines.Add(string.Join(part, parts));
            reaches &= s.Block;
        }
        return string.Join('\n', lines);
    }

    static string Names(IEnumerable<string> names)
    {
        var all = names.ToArray();
        // the fields for these cannot be found by their names
        if (all.Any(name => name.Any(c => c <= ' ') || name.EnumerateRunes().Any(r => r == Rune.ReplacementChar)))
            throw new NotSupportedException("a variable with an unusual name");
        return string.Join(' ', all);
    }

    static string[] NodeText(object node) =>
        node switch
        {
            ProgramNode => ["program"],
            ClassNode c => ["class", c.name, PathOf(c.constant_path)],
            ModuleNode m => ["module", m.name, PathOf(m.constant_path)],
            SingletonClassNode { expression: SelfNode } => ["singleton", "self"],
            SingletonClassNode => ["singleton", ""],
            DefNode d => ["def", d.name, d.receiver == null ? "" : d.receiver is SelfNode ? "self" : "other", string.Join(' ', ParametersOf(d.parameters as ParametersNode))],
            BlockNode => ["block"],
            LambdaNode => ["lambda"],
            ForNode => ["for"],
            PostExecutionNode => ["end"],
            _ => throw new NotSupportedException("a scope of " + node?.GetType().Name),
        };

    static string PathOf(Node path) =>
        path switch
        {
            ConstantPathNode { parent: null } p => "::" + p.name,
            ConstantPathNode p => PathOf(p.parent) + "::" + p.name,
            ConstantReadNode c => c.name,
            _ => "?", // any expression
        };

    /// <summary>For `super` and the like, which pass the arguments on: a letter for the kind of each parameter and its name.</summary>
    static IEnumerable<string> ParametersOf(ParametersNode ps)
    {
        if (ps == null)
            yield break;
        foreach (var x in ps.requireds)
            yield return "r" + (x as RequiredParameterNode)?.name; // without a name: (a, b)
        foreach (var x in ps.optionals)
            yield return "o" + ((OptionalParameterNode)x).name;
        if (ps.rest is RestParameterNode rest)
            yield return "*" + rest.name;
        foreach (var x in ps.posts)
            yield return "p" + (x as RequiredParameterNode)?.name;
        foreach (var x in ps.keywords)
            yield return x is OptionalKeywordParameterNode o ? "K" + o.name : "k" + ((RequiredKeywordParameterNode)x).name;
        if (ps.keyword_rest is KeywordRestParameterNode more)
            yield return "d" + more.name;
        else if (ps.keyword_rest != null)
            yield return ps.keyword_rest is ForwardingParameterNode ? "f" : "n";
        if (ps.block is BlockParameterNode block)
            yield return "&" + block.name;
    }

    /// <param name="variables">Those of the innermost scope that has any.</param>
    public static void Read(Scope scope, string text, Env variables)
    {
        var lines = text.Split('\n');
        for (int i = 0; ; i++)
        {
            var parts = lines[i].Split(part);
            var has = (Has)int.Parse(parts[0]);
            scope.Block = has.HasFlag(Has.Block);
            scope.Lam = has.HasFlag(Has.Lam);
            scope.Tag = has.HasFlag(Has.Tag);
            scope.Shares = has.HasFlag(Has.Shares);
            scope.HasCell = has.HasFlag(Has.Cell);
            scope.HasBlocks = has.HasFlag(Has.Blocks);
            scope.Refined = has.HasFlag(Has.Refined);
            scope.HasIt = has.HasFlag(Has.It);
            scope.All = has.HasFlag(Has.All);
            scope.Blocks = int.Parse(parts[1]);
            scope.Label = parts[2] == "" ? null : parts[2];
            scope.Place = parts[3] == "" ? null : parts[3];
            scope.Names = Words(parts[4]);
            foreach (var name in Words(parts[6]))
                (scope.Assigned ??= [])[name.TrimEnd('!')] = name.EndsWith('!');
            scope.N = Node(parts[7..]);
            if (has.HasFlag(Has.Env))
            {
                scope.Env = variables.GetType();
                foreach (var name in Words(parts[5]))
                {
                    scope.F[name] = scope.Env.GetField((name == "it" && scope.HasIt ? "it_" : "v_") + name);
                    scope.Cap.Add(name);
                }
                scope.EnvP = scope.Env.GetField("p");
                variables = (Env)scope.EnvP?.GetValue(variables);
            }
            if (i == lines.Length - 1)
                return;
            scope = scope.P = new();
        }
    }

    static string[] Words(string text) => text == "" ? [] : text.Split(' ');

    static Node Node(string[] parts)
    {
        switch (parts[0])
        {
            case "program":
                return new ProgramNode();
            case "class":
                return new ClassNode { name = parts[1], constant_path = Path(parts[2]) };
            case "module":
                return new ModuleNode { name = parts[1], constant_path = Path(parts[2]) };
            case "singleton":
                return new SingletonClassNode { expression = parts[1] == "self" ? new SelfNode() : new NilNode() };
            case "def":
                return new DefNode
                {
                    name = parts[1],
                    receiver = parts[2] switch
                    {
                        "" => null,
                        "self" => new SelfNode(),
                        _ => new NilNode(),
                    },
                    parameters = Parameters(Words(parts[3])),
                };
            case "block":
                return new BlockNode();
            case "lambda":
                return new LambdaNode();
            case "for":
                return new ForNode();
            default:
                return new PostExecutionNode();
        }
    }

    static Node Path(string text)
    {
        Node path = null;
        bool first = true;
        foreach (var name in text.Split("::"))
        {
            if (first && name != "")
                path = new ConstantReadNode { name = name };
            else if (!first)
                path = new ConstantPathNode { parent = path, name = name };
            first = false;
        }
        return path;
    }

    static ParametersNode Parameters(string[] all)
    {
        if (all.Length == 0)
            return null;
        Node[] Of(char kind, Func<string, Node> make) => [.. all.Where(p => p[0] == kind).Select(p => make(p.Length == 1 ? null : p[1..]))];
        static Node Required(string name) => name == null ? new MultiTargetNode { lefts = [], rights = [] } : new RequiredParameterNode { name = name };
        return new()
        {
            requireds = Of('r', Required),
            optionals = Of('o', name => new OptionalParameterNode { name = name }),
            rest = Of('*', name => new RestParameterNode { name = name }).FirstOrDefault(),
            posts = Of('p', Required),
            keywords = [.. all.Where(p => p[0] is 'k' or 'K').Select(p => p[0] == 'k' ? (Node)new RequiredKeywordParameterNode { name = p[1..] } : new OptionalKeywordParameterNode { name = p[1..] })],
            keyword_rest = Of('d', name => new KeywordRestParameterNode { name = name })
                .Concat(Of('f', _ => new ForwardingParameterNode()))
                .Concat(Of('n', _ => new NoKeywordsParameterNode()))
                .FirstOrDefault(),
            block = Of('&', name => new BlockParameterNode { name = name }).FirstOrDefault(),
        };
    }
}
