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

    // The same for a method that moves there, too, with its own blocks. The code of a call that was there before goes away for it.
    const int MethodLimit = 60;

    /// <summary>A method that becomes part of the one that calls it, and the block with it.</summary>
    /// <param name="Def">A copy of the method for this call.</param>
    /// <param name="Yield">Where it gives the block something. Null if it only passes it on:</param>
    /// <param name="Pass">the call that gets it, a loop.</param>
    public sealed record Callee(KnownMethod Method, DefNode Def, YieldNode Yield, CallNode Pass);

    readonly Compiler compiler;
    readonly HashSet<Node> loops = [];
    readonly Dictionary<Node, Callee> callees = []; // null if there is none
    readonly HashSet<Scope> around = [];

    /// <param name="root">The program or the def to compile. The scopes in it must be known.</param>
    public LoopPlan(Compiler compiler, Node root)
    {
        this.compiler = compiler;
        if (on && compiler.CanHaveLoops)
            Method(root);
    }

    /// <summary>Whether the block of a call becomes a loop.</summary>
    public bool Expands(Node block) => block != null && loops.Contains(block);

    /// <summary>Whether the call of an expanded block can be a loop itself. Else there is only a method for it, see CalleeOf.</summary>
    public bool IsLoop(Node block) => alone.Contains(block);

    /// <summary>The method that a call with this block may find, if it becomes part of the method around the call.</summary>
    public Callee CalleeOf(Node block) => block == null ? null : callees.GetValueOrDefault(block);

    /// <summary>
    /// Whether a method makes the Env only when it makes a closure. Without this, a variable that a block uses would live in an Env
    /// although the block is part of the method.
    /// </summary>
    public bool HasLazyEnv(Scope s) => s.Env != null && !s.All && around.Contains(s) && !s.F.Keys.Any(k => k[0] == '*' && k != Compiler.Cell);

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
                others = [],
                ofCallees = [],
                without = [];
            int more = 0;
            for (int i = 0; i < all.Count; i++)
            {
                var b = all[i];
                if (CalleeOf(b) is { } callee)
                {
                    List<Node> own = [callee.Def];
                    int extra = 6;
                    for (int j = 0; j < own.Count; j++)
                        extra += Weigh(own[j], own, others, inCallee: true);
                    // half of it, because it is instead of a call
                    if (weight + more + extra <= MethodLimit && weight + more + extra / 2 <= Limit)
                    {
                        more += extra / 2;
                        ofCallees.AddRange(own);
                    }
                    else
                    {
                        Forget(b);
                        without.Add(b);
                    }
                }
                if (alone.Contains(b) || CalleeOf(b) != null)
                    more += Weigh(b, all, others);
                else
                {
                    all.RemoveAt(i--);
                    others.Add(b);
                }
            }
            if (
                all is not [var first, ..]
                || first != block
                || weight + more > Limit
                || body is not (DefNode or BlockNode or ForNode or LambdaNode) && HasReturn(block)
            )
            {
                Forget(block);
                without.ForEach(b => callees.Remove(b)); // there may be more room for them now
                callees[block] = null;
                Method(block);
                continue;
            }
            weight += more;
            others.ForEach(Method);
            foreach (var b in all.Concat(ofCallees))
            {
                if (b is not DefNode)
                    loops.Add(b);
                if (b is BlockArgumentNode)
                    continue;
                around.Add(compiler.Sc[b]);
                if (compiler.Sc[b].P is { } outer)
                    around.Add(outer);
            }
        }
    }

    /// <summary>Finds a method that a call may run and that can become part of the code around it, with the block.</summary>
    Callee Find(CallNode c, BlockNode block)
    {
        if ((c.Flags & CallNodeFlags.SAFE_NAVIGATION) != 0 || compiler.InPrelude || !Fits(block, block.body) || Parameters(block) is not { } shape)
            return null;
        foreach (var method in KnownMethod.For(c, compiler.UnitLabel, compiler.Known))
        {
            // a $~ for each call is only in a method of its own
            if (Compiler.IsForCaller(method.Def))
                continue;
            if (method.Encoding != compiler.enc || method.CopyFor(c, out var yield, out var pass) is not { } def)
                continue;
            if (pass != null ? !Fits(pass, block) : shape is not { HasRest: false, Optionals: [] } && ((yield.arguments as ArgumentsNode)?.arguments ?? []).Length != 1)
                continue;
            compiler.AddCallee(def, method);
            // a closure in it would need the block of the call as one, too
            if (!compiler.Sc[def].HasCell && HasPlainBlocks(def.body))
                return new(method, def, yield, pass);
            compiler.RemoveCallee(def);
        }
        return null;
    }

    /// <summary>Whether the code of a callee has no blocks but loops.</summary>
    bool HasPlainBlocks(Node n)
    {
        bool plain =
            n switch
            {
                CallNode { block: BlockNode b } c => Fits(c, b),
                ForNode loop => Fits(loop),
                _ => true,
            };
        n.Kids(k => plain = plain && HasPlainBlocks(k));
        return plain;
    }

    void Forget(Node block)
    {
        if (CalleeOf(block) is not { } callee)
            return;
        compiler.RemoveCallee(callee.Def);
        callees[block] = null;
    }

    readonly HashSet<Node> alone = []; // blocks that can be loops also without a callee

    /// <summary>About how much a body asks of the JIT, without the blocks in it.</summary>
    /// <param name="blocks">Gets the blocks that could become loops.</param>
    /// <param name="methods">Gets the other code in it that has a class of its own.</param>
    /// <param name="inCallee">It is itself part of a callee. Those in there stay calls.</param>
    int Weigh(Node body, List<Node> blocks, List<Node> methods, bool inCallee = false)
    {
        int weight = 0,
            nodes = 0;
        void Visit(Node n)
        {
            nodes++;
            if (n is DefNode or ClassNode or ModuleNode or SingletonClassNode or LambdaNode or BlockNode or ForNode or PostExecutionNode)
            {
                if (n is ForNode loop)
                {
                    weight += 4;
                    Visit(loop.collection);
                    if (Fits(loop))
                    {
                        alone.Add(n);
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
                CallNode { block: BlockArgumentNode sym } x when Fits(x, sym) => 5,
                CallNode or YieldNode or SuperNode or ForwardingSuperNode => 1,
                CallOperatorWriteNode or CallAndWriteNode or CallOrWriteNode => 3,
                IndexOperatorWriteNode or IndexAndWriteNode or IndexOrWriteNode => 3,
                LocalVariableOperatorWriteNode or InstanceVariableOperatorWriteNode => 1,
                _ => 0,
            };
            if (n is CallNode { block: BlockNode own } call && !inCallee && !callees.ContainsKey(own))
                callees[own] = Find(call, own);
            if (n is CallNode { block: { } b } c && Fits(c, b))
                alone.Add(b);
            if (n is CallNode { block: { } block } with && (alone.Contains(block) || CalleeOf(block) != null))
            {
                if (with.receiver != null)
                    Visit(with.receiver);
                if (with.arguments != null)
                    Visit(with.arguments);
                blocks.Add(block);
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
        return nodes > Pieces.FewNodes ? weight + MethodLimit : weight; // a table of literals weighs nothing, but it can be large
    }

    bool Fits(ForNode x) => x.index is LocalVariableTargetNode or MultiTargetNode && Fits(x, x.statements);

    bool Fits(CallNode c, Node b)
    {
        if (!RT.LoopMethods.TryGetValue(c.name, out var kind) || (c.Flags & CallNodeFlags.SAFE_NAVIGATION) != 0)
            return false;
        // the methods for prelude.rb itself, the only ones it needs loops for
        if (c.name.StartsWith("__") != compiler.InPrelude)
            return false;
        var given = (c.arguments as ArgumentsNode)?.arguments ?? [];
        bool right = kind switch
        {
            LoopKind.Upto or LoopKind.EachWithObject => given.Length == 1,
            LoopKind.Inject or LoopKind.Sum => given.Length <= 1,
            _ => given.Length == 0,
        };
        if (!right || given.Any(a => a is SplatNode or KeywordHashNode or ForwardingArgumentsNode))
            return false;
        if (b is BlockArgumentNode { expression: var name })
            return name is SymbolNode;
        // only one value can be taken apart
        bool several = kind is LoopKind.EachWithIndex or LoopKind.EachWithObject or LoopKind.Inject;
        return Parameters(b) is { } shape
            && !(several && (shape.HasRest || shape.Optionals.Length > 0))
            && Fits(b, ((BlockNode)b).body);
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

    // ---- parameters

    /// <summary>The parameters of a block that takes no others than these, in this order. Each of Required can take a value apart.</summary>
    public sealed record Shape(Node[] Required, OptionalParameterNode[] Optionals, RestParameterNode Rest, bool HasRest)
    {
        /// <summary>One value for all of them is taken apart.</summary>
        public bool TakesApart => Required.Length > 1 || HasRest || Optionals.Length > 0;

        /// <summary>The name of a parameter that takes a value as it is, else null.</summary>
        public string NameOf(int i) =>
            Required[i] switch
            {
                RequiredParameterNode p => p.name,
                LocalVariableTargetNode p => p.name,
                _ => null,
            };
    }

    /// <summary>Null if there are others.</summary>
    public static Shape Parameters(Node block)
    {
        if (block is ForNode loop)
            return new([loop.index], [], null, false);
        switch (((BlockNode)block).parameters)
        {
            case null or BlockParametersNode { parameters: null }:
                return new([], [], null, false);
            case ItParametersNode:
                return Simple(["it"]);
            case NumberedParametersNode n:
                return Simple(Enumerable.Range(1, n.maximum).Select(i => "_" + i));
            case BlockParametersNode
            {
                parameters: ParametersNode { posts: [], keywords: [], keyword_rest: null, block: null } p
            }:
                if (p.rest is not (null or RestParameterNode or ImplicitRestNode))
                    return null;
                // these are rare without a parameter before them, and then other rules hold
                if (p.requireds.Length == 0 && (p.optionals.Length > 0 || p.rest != null))
                    return null;
                if (!p.requireds.All(IsTarget) || !p.optionals.All(o => IsSimple(((OptionalParameterNode)o).value)))
                    return null;
                // a default value does not see what comes out of (a, b)
                var apart = p.requireds.Where(r => r is MultiTargetNode).SelectMany(NamesIn).ToHashSet();
                if (apart.Count > 0 && p.optionals.Any(o => Reads(((OptionalParameterNode)o).value, apart)))
                    return null;
                var shape = new Shape(
                    p.requireds,
                    [.. p.optionals.Cast<OptionalParameterNode>()],
                    p.rest as RestParameterNode,
                    p.rest != null
                );
                var names = Names(shape).ToArray();
                return names.Distinct().Count() < names.Length ? null : shape;
            default:
                return null;
        }

        static Shape Simple(IEnumerable<string> names) =>
            new([.. names.Select(n => new RequiredParameterNode { name = n })], [], null, false);

        static bool Reads(Node n, HashSet<string> names)
        {
            bool reads = n is LocalVariableReadNode x && names.Contains(x.name);
            n.Kids(k => reads = reads || Reads(k, names));
            return reads;
        }

        static bool IsTarget(Node n) =>
            n is RequiredParameterNode
            || n is MultiTargetNode m
                && m.lefts.All(IsTarget)
                && (m.rights ?? []).All(IsTarget)
                && m.rest is null or ImplicitRestNode or SplatNode { expression: null or RequiredParameterNode };

        // a default value that can be computed anywhere
        static bool IsSimple(Node n)
        {
            if (
                n
                is not (
                    NilNode
                    or TrueNode
                    or FalseNode
                    or SelfNode
                    or IntegerNode
                    or FloatNode
                    or StringNode
                    or SymbolNode
                    or ArrayNode
                    or HashNode { elements: [] }
                    or LocalVariableReadNode
                    or InstanceVariableReadNode
                    or ConstantReadNode
                )
            )
                return false;
            bool simple = true;
            n.Kids(k => simple = simple && IsSimple(k));
            return simple;
        }
    }

    /// <summary>The names of all parameters, also inside of (a, b).</summary>
    public static IEnumerable<string> Names(Shape shape) =>
        [
            .. shape.Required.SelectMany(NamesIn),
            .. shape.Optionals.Select(o => o.name),
            .. shape.Rest?.name is { } rest ? new[] { rest } : [],
        ];

    static IEnumerable<string> NamesIn(Node n) =>
        n switch
        {
            RequiredParameterNode x => [x.name],
            MultiTargetNode x => [.. x.lefts.SelectMany(NamesIn), .. NamesIn(x.rest), .. (x.rights ?? []).SelectMany(NamesIn)],
            SplatNode x => NamesIn(x.expression),
            _ => [],
        };

    /// <summary>
    /// The parameters if one of them is the key of a Hash and the next one the value, null if not. A block with other parameters gets an
    /// entry as an array.
    /// </summary>
    public static Node[] KeyAndValue(Node block, LoopKind kind)
    {
        if (block is BlockArgumentNode)
            return null;
        if (Parameters(block) is not { Optionals: [], HasRest: false, Required: var all })
            return null;
        static Node[] Both(Node n) =>
            n is MultiTargetNode { lefts: [_, _] both, rest: null, rights: null or [] }
            && both.All(x => x is RequiredParameterNode or LocalVariableTargetNode)
                ? both
                : null;
        switch (kind)
        {
            case LoopKind.EachWithIndex or LoopKind.EachWithObject:
                return all is [var entry, _] && Both(entry) is { } first ? [.. first, all[1]] : null;
            case LoopKind.Inject:
                return all is [_, var x] && Both(x) is { } second ? [all[0], .. second] : null;
            case LoopKind.Times or LoopKind.Upto or LoopKind.EachIndex or LoopKind.EachKey or LoopKind.EachValue
                or LoopKind.TransformValues or LoopKind.Entries:
                return null;
            default:
                if (all is [_, _])
                    return all;
                // Hash#select and reject give the block two values, so (a, b) would take the key apart
                return kind is not (LoopKind.Select or LoopKind.Reject) && all is [var one] ? Both(one) : null;
        }
    }

    /// <summary>
    /// Whether the loop can go over a Hash. That needs more code. The parameters tell: nobody takes elements apart that are no arrays.
    /// </summary>
    /// <param name="block">If it is not the one of the call.</param>
    public static bool TakesHash(CallNode call, Node block = null) =>
        RT.LoopMethods[call.name] is LoopKind.EachPair or LoopKind.EachKey or LoopKind.EachValue or LoopKind.TransformValues
            or LoopKind.Entries
        || !TypePlan.IsRange(call.receiver) && KeyAndValue(block ?? call.block, RT.LoopMethods[call.name]) != null;
}
