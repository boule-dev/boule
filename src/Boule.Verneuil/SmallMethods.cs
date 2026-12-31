using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// Decides which calls without a block get the code of the method that they probably find. See "Small methods" in docs/architecture.md.
/// </summary>
sealed class SmallMethods(Compiler compiler)
{
    /// <summary>For comparing with the ordinary calls: BOULE_SMALL=0 turns this off.</summary>
    public static readonly bool On = Environment.GetEnvironmentVariable("BOULE_SMALL") != "0";

    // Counted by Weigh. In a larger method the call itself matters little, and a caller that grows too much gets slower, as with loops.
    const int Limit = 8,
        CallerLimit = 40;

    /// <summary>
    /// How much the code outside of loops can grow, for a caller of a certain size: without this, a program of many small methods that call
    /// each other would become several times as large, for calls that perhaps run once.
    /// </summary>
    static int GrowthFor(int weight) => weight / 2 + 3;

    /// <summary>How many can be inside each other.</summary>
    const int Depth = 3;

    // code can be emitted more than once, for example the body of a typed loop
    readonly Dictionary<CallNode, LoopPlan.Callee> found = [];
    readonly Dictionary<Node, Size> sizes = [];

    /// <param name="Weight">Of all code there now.</param>
    /// <param name="Growth">What is left for calls outside of loops.</param>
    readonly record struct Size(int Weight, int Growth);

    /// <summary>Whether a method has nothing in it that depends on being a method of its own, and is small enough.</summary>
    public static bool Suits(DefNode d)
    {
        if (!On || d.receiver is not (null or SelfNode) || d.body == null || Compiler.IsForCaller(d) || !HasPlainParameters(d.parameters))
            return false;
        return Weigh(d.body) <= Limit && IsPlain(d.body) && !Pieces.MayBeLarge(d.body);
    }

    internal static bool HasPlainParameters(Node n)
    {
        if (n == null)
            return true;
        if (n is not ParametersNode { optionals: [], rest: null, posts: [], keywords: [], keyword_rest: null, block: null, requireds: var all })
            return false;
        // a call with more arguments passes them as an array
        var names = all.OfType<RequiredParameterNode>().Select(r => r.name).Distinct();
        return all.Length <= 3 && names.Count() == all.Length;
    }

    /// <param name="temporary">For an object that is not made (<see cref="Temporaries"/>), where a call that stays costs more.</param>
    internal static bool IsPlain(Node n, bool temporary = false)
    {
        switch (n)
        {
            case CallNode { block: null, receiver: null, name: "raise" } when temporary:
            case MultiWriteNode { rest: null, rights: [], value: ArrayNode } m when temporary && m.lefts.All(x => x is InstanceVariableTargetNode or LocalVariableTargetNode):
            case CallNode { block: null } c when Compiler.Evaluates(c) == null && Compiler.EvaluatesString(c) == null && !Compiler.MaySendEval(c) && !Compiler.TakesEval(c) && !IsAboutMethod(c):
            case StatementsNode or ParenthesesNode or ArgumentsNode or ElseNode or IfNode or UnlessNode or AndNode or OrNode or ReturnNode:
            case NilNode or TrueNode or FalseNode or SelfNode or IntegerNode or FloatNode or SymbolNode or StringNode or ArrayNode:
            case InterpolatedStringNode or EmbeddedStatementsNode or ConstantReadNode or ConstantPathNode:
            case LocalVariableReadNode or LocalVariableWriteNode or LocalVariableOperatorWriteNode:
            case InstanceVariableReadNode or InstanceVariableWriteNode or InstanceVariableOperatorWriteNode or InstanceVariableOrWriteNode:
                bool plain = true;
                n.Kids(k => plain = plain && IsPlain(k, temporary));
                return plain;
            case InstanceVariableTargetNode or LocalVariableTargetNode:
                return temporary;
            default:
                return false;
        }
    }

    /// <summary>Whether a call asks about the method it is in or changes something there. One that raises is rarely worth it.</summary>
    static bool IsAboutMethod(CallNode c) =>
        c.name
            is "block_given?" or "iterator?" or "binding" or "proc" or "lambda" or "caller" or "caller_locations" or "raise"
                or "private" or "public" or "protected" or "module_function";

    /// <summary>About how much code there is, without what has a class of its own.</summary>
    internal static int Weigh(Node n)
    {
        if (n is DefNode or ClassNode or ModuleNode or SingletonClassNode or LambdaNode)
            return 0;
        int all = n
            is CallNode or InstanceVariableReadNode or InstanceVariableWriteNode or InstanceVariableOperatorWriteNode
                or LocalVariableOperatorWriteNode
            ? 1
            : 0;
        n.Kids(k => all += Weigh(k));
        return all;
    }

    /// <summary>The method whose code the call gets, or null.</summary>
    /// <param name="root">The method or block that is being compiled.</param>
    /// <param name="unit">The label of that method.</param>
    /// <param name="inLoop">Whether the call is in a loop there.</param>
    /// <param name="around">The labels of the methods whose code the call is in, the inner ones first, if they have become part of it.</param>
    public LoopPlan.Callee For(CallNode c, Node root, string unit, bool inLoop, IReadOnlyList<string> around)
    {
        if (!On || compiler.InPrelude || !compiler.CanHaveLoops)
            return null;
        if (!found.TryGetValue(c, out var callee))
            found[c] = callee = around.Count < Depth ? Find(c, root, unit, inLoop, around) : null;
        return callee;
    }

    LoopPlan.Callee Find(CallNode c, Node root, string unit, bool inLoop, IReadOnlyList<string> around)
    {
        if (!sizes.TryGetValue(root, out var size))
        {
            int own = 0;
            root.Kids(k => own += Weigh(k));
            sizes[root] = size = new(own, GrowthFor(own));
        }
        foreach (var method in KnownMethod.For(c, around.FirstOrDefault() ?? unit, compiler.Known, small: true))
        {
            // one that calls itself would only be there once more
            if (method.Label == unit || around.Contains(method.Label) || method.Encoding != compiler.enc)
                continue;
            int more = Weigh(method.Def.body);
            int growth = size.Growth - (inLoop ? 0 : more + 1); // the ordinary call stays there, too
            if (size.Weight + more > CallerLimit || growth < 0 || method.CopyFor(c) is not { } def)
                continue;
            compiler.AddCallee(def, method);
            if (compiler.Sc[def].HasCell)
            {
                compiler.RemoveCallee(def);
                continue;
            }
            sizes[root] = new(size.Weight + more, growth);
            return new(method, def, null, null);
        }
        return null;
    }
}
