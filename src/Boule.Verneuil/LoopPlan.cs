using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// Decides which blocks become part of the method around them. For `a.each { |x| ... }` the method then has a loop with the code of the
/// block in it, and still the call, in case `a` turns out to be something else. See "Loops" in docs/architecture.md.
/// </summary>
sealed class LoopPlan
{
    /// <summary>For comparing with the ordinary calls: BOULE_LOOPS=0 turns all of this off.</summary>
    static readonly bool on = Environment.GetEnvironmentVariable("BOULE_LOOPS") != "0";

    // The JIT stops inlining in a method with too much in it, and then all of its operators become calls. So a block only moves into
    // a method that stays small with it. In a large block the call around it hardly matters anyway. Counted by Weight.
    const int Limit = 40;

    readonly Compiler compiler;
    readonly HashSet<Node> loops = [];
    readonly HashSet<Scope> around = [];

    /// <param name="root">The program or the def to compile. The scopes in it must be known.</param>
    public LoopPlan(Compiler compiler, Node root)
    {
        this.compiler = compiler;
        if (on && compiler.CanHaveLoops)
            Method(root);
    }

    /// <summary>Whether the block of a call becomes a loop.</summary>
    public bool Expands(Node block) => loops.Contains(block);

    /// <summary>
    /// Whether a method makes the Env only when it makes a closure. Without this, a variable that a block uses would live in an Env
    /// although the block is part of the method.
    /// </summary>
    public bool HasLazyEnv(Scope s) => s.Env != null && !s.All && around.Contains(s) && !s.F.Keys.Any(k => k[0] == '*');

    /// <summary>Decides for the blocks in a body that has a class of its own.</summary>
    void Method(Node body)
    {
        List<Node> blocks = [],
            methods = [];
        int weight = Weigh(body, blocks, methods);
        methods.ForEach(Method);
        foreach (var block in blocks)
        {
            List<Node> all = [block],
                others = [];
            int more = 0;
            for (int i = 0; i < all.Count; i++)
                more += Weigh(all[i], all, others);
            if (weight + more > Limit || body is not (DefNode or BlockNode or ForNode or LambdaNode) && HasReturn(block))
            {
                Method(block);
                continue;
            }
            weight += more;
            others.ForEach(Method);
            foreach (var b in all)
            {
                loops.Add(b);
                around.Add(compiler.Sc[b]);
                around.Add(compiler.Sc[b].P);
            }
        }
    }

    /// <summary>About how much a body asks of the JIT, without the blocks in it.</summary>
    /// <param name="blocks">Gets the blocks that could become loops.</param>
    /// <param name="methods">Gets the other code in it that has a class of its own.</param>
    int Weigh(Node body, List<Node> blocks, List<Node> methods)
    {
        int weight = 0;
        void Visit(Node n)
        {
            if (n is DefNode or ClassNode or ModuleNode or SingletonClassNode or LambdaNode or BlockNode or ForNode or PostExecutionNode)
            {
                if (n is ForNode loop)
                {
                    weight += 4;
                    Visit(loop.collection);
                    if (Fits(loop))
                    {
                        blocks.Add(n);
                        return;
                    }
                }
                if (compiler.Sc.ContainsKey(n)) // else a def that is compiled later
                    methods.Add(n);
                return;
            }
            weight += n switch
            {
                CallNode { block: BlockNode } => 4,
                CallNode or YieldNode or SuperNode or ForwardingSuperNode => 1,
                CallOperatorWriteNode or CallAndWriteNode or CallOrWriteNode => 3,
                IndexOperatorWriteNode or IndexAndWriteNode or IndexOrWriteNode => 3,
                LocalVariableOperatorWriteNode or InstanceVariableOperatorWriteNode => 1,
                _ => 0,
            };
            if (n is CallNode { block: BlockNode b } c && Fits(c, b))
            {
                if (c.receiver != null)
                    Visit(c.receiver);
                if (c.arguments != null)
                    Visit(c.arguments);
                blocks.Add(b);
                return;
            }
            n.Kids(Visit);
        }
        if (body is ForNode { statements: var inner })
        {
            if (inner != null)
                Visit(inner);
        }
        else
            body.Kids(Visit);
        return weight;
    }

    bool Fits(ForNode x) => x.index is LocalVariableTargetNode or MultiTargetNode && Fits(x, x.statements);

    bool Fits(CallNode c, BlockNode b)
    {
        if (!RT.LoopMethods.TryGetValue(c.name, out var kind) || (c.Flags & CallNodeFlags.SAFE_NAVIGATION) != 0)
            return false;
        var given = (c.arguments as ArgumentsNode)?.arguments ?? [];
        bool right = kind switch
        {
            LoopKind.Upto => given.Length == 1,
            LoopKind.Inject or LoopKind.Sum => given.Length <= 1,
            _ => given.Length == 0,
        };
        return right
            && !given.Any(a => a is SplatNode or KeywordHashNode or ForwardingArgumentsNode)
            && Parameters(b) != null
            && Fits(b, b.body);
    }

    bool Fits(Node block, Node body) =>
        compiler.Sc[block] is { All: false, Defines: false, Refined: false } && (body == null || IsPlain(body));

    /// <summary>Whether code does nothing that depends on the method or class it runs in.</summary>
    static bool IsPlain(Node n)
    {
        if (
            n
            is DefNode
                or ClassNode
                or ModuleNode
                or SingletonClassNode
                or SuperNode
                or ForwardingSuperNode
                or PreExecutionNode
                or PostExecutionNode
                or FlipFlopNode
                or AliasMethodNode
                or UndefNode
        )
            return false;
        // evaluated only once, and the class of the block would do it again
        if (n is InterpolatedRegularExpressionNode x && (x.Flags & RegularExpressionFlags.ONCE) != 0)
            return false;
        bool plain = true;
        n.Kids(k => plain = plain && IsPlain(k));
        return plain;
    }

    static bool HasReturn(Node n)
    {
        if (n is ReturnNode)
            return true;
        bool found = false;
        if (n is not (LambdaNode or DefNode))
            n.Kids(k => found = found || HasReturn(k));
        return found;
    }

    /// <summary>The names of the parameters, null if there are others than |a, b|.</summary>
    public static string[] Parameters(BlockNode b)
    {
        switch (b.parameters)
        {
            case null or BlockParametersNode { parameters: null }:
                return [];
            case ItParametersNode:
                return ["it"];
            case NumberedParametersNode n:
                return [.. Enumerable.Range(1, n.maximum).Select(i => "_" + i)];
            case BlockParametersNode
            {
                parameters: ParametersNode
                {
                    optionals: [],
                    rest: null,
                    posts: [],
                    keywords: [],
                    keyword_rest: null,
                    block: null
                } p
            }:
                var names = p.requireds.Select(r => (r as RequiredParameterNode)?.name).ToArray();
                return names.Contains(null) || names.Distinct().Count() < names.Length ? null : names;
            default:
                return null;
        }
    }
}
