using System.Collections.Concurrent;
using System.Reflection;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// A method of the program that can become part of a method that calls it. Either it gives its block a value in one place, and the block comes
/// with it, or it is small and has no block. See "Methods with a yield" and "Small methods" in docs/architecture.md.
/// </summary>
sealed class KnownMethod(DefNode def, string label, string place, string file, string encoding, bool small)
{
    /// <summary>For comparing with the ordinary calls: BOULE_YIELD=0 turns this off.</summary>
    static readonly bool on = Environment.GetEnvironmentVariable("BOULE_YIELD") != "0";

    // Any of them can be the one that a call finds, but looking at many takes time.
    const int PerName = 4,
        Names = 10_000;

    static readonly Dictionary<string, List<KnownMethod>> all = [];

    /// <summary>What the code runs if a call finds this method.</summary>
    public DefNode Def => def;

    /// <summary>As backtraces show it, "Foo#bar".</summary>
    public string Label => label;

    /// <summary>See <see cref="MethodPlaces"/>.</summary>
    public string Place => place;
    public string File => file;
    public string Encoding => encoding;

    /// <summary>See <see cref="SmallMethods"/>.</summary>
    bool Small => small;

    /// <summary>The methods in a program that may be suitable.</summary>
    static IEnumerable<KnownMethod> In(ProgramNode program, string file, bool saved)
    {
        List<KnownMethod> found = [];
        void Search(Node n, Scope s)
        {
            if (n is DefNode d)
            {
                bool takesBlock = TakesBlock(d) || Yields(d.body);
                if (takesBlock ? on : SmallMethods.Suits(d))
                    found.Add(new(d, Compiler.DefLabel(d, s), Compiler.IsCertain(d, s) ? null : Compiler.PlaceOf(d, file, saved), file, program.Encoding, !takesBlock));
            }
            if (n is ProgramNode or ClassNode or ModuleNode or SingletonClassNode or DefNode or BlockNode or LambdaNode)
                s = new Scope { N = n, P = s, Block = n is BlockNode or LambdaNode };
            n.Kids(k => Search(k, s));
        }
        Search(program, null);
        return found;
    }

    static bool TakesBlock(DefNode d) => d.parameters is ParametersNode { block: not null };

    /// <summary>Remembers the methods of a file that is being compiled, for all that is compiled later.</summary>
    /// <param name="known">Where a DLL keeps them. It cannot use the methods of other files.</param>
    public static void Note(ProgramNode program, string file, Dictionary<string, List<KnownMethod>> known = null)
    {
        if (!on && !SmallMethods.On)
            return;
        bool saved = known != null;
        known ??= all;
        foreach (var m in In(program, file, saved))
        {
            if (known.Count > Names)
                known.Clear();
            if (!known.TryGetValue(m.Def.name, out var same))
                known[m.Def.name] = same = [];
            if (same.Count(x => x.Small == m.Small) == PerName)
                same.Remove(same.First(x => x.Small == m.Small));
            same.Add(m);
        }
    }

    /// <summary>The methods that a call may find, the most likely one first.</summary>
    /// <param name="from">The label of the method with the call.</param>
    /// <param name="small">Those without a block, else those with one.</param>
    public static IEnumerable<KnownMethod> For(CallNode c, string from, Dictionary<string, List<KnownMethod>> known = null, bool small = false)
    {
        if (!(known ?? all).TryGetValue(c.name, out var same))
            return [];
        static string ClassOf(string label) => label?[..(label.LastIndexOfAny(['#', '.']) + 1)];
        var own = c.receiver is null or SelfNode ? ClassOf(from) : null;
        // the latest definition is the one that counts if a method is defined twice
        return same.Where(m => m.Small == small).Reverse().OrderByDescending(m => own is { Length: > 0 } && ClassOf(m.Label) == own);
    }

    /// <summary>What is left of the method if there is a block. Null if it does too much with it to be suitable.</summary>
    DefNode Reduced
    {
        get
        {
            if (!looked)
            {
                looked = true;
                reduced = Suits(Copy(def, WithBlock)) as DefNode;
            }
            return reduced;
        }
    }
    DefNode reduced;
    bool looked;
    YieldNode yields; // in there
    CallNode passes;

    /// <summary>A copy of a small method for one call, or null if the call does not suit it.</summary>
    public DefNode CopyFor(CallNode c)
    {
        int given = (c.arguments as ArgumentsNode)?.arguments.Length ?? 0,
            wanted = (def.parameters as ParametersNode)?.requireds.Length ?? 0;
        return given == wanted ? (DefNode)Copy(def, (_, made) => made) : null;
    }

    /// <summary>The same for one with a block.</summary>
    /// <param name="yield">The yield in it, if there is one.</param>
    /// <param name="pass">Else the call that gets the block, as in `@items.each(&amp;block)`.</param>
    public DefNode CopyFor(CallNode c, out YieldNode yield, out CallNode pass)
    {
        (yield, pass) = (null, null);
        var given = (c.arguments as ArgumentsNode)?.arguments ?? [];
        if (given.Any(a => a is SplatNode or KeywordHashNode or ForwardingArgumentsNode) || Reduced == null)
            return null;
        var p = Reduced.parameters as ParametersNode;
        int least = p?.requireds.Length ?? 0,
            most = least + (p?.optionals.Length ?? 0);
        if (given.Length < least || given.Length > most || given.Length > 3) // calls with more pass an Array, see Code.CallN
            return null;
        // each copy has variables and blocks of its own, so a method can be there several times, also inside of itself
        YieldNode y = null;
        CallNode to = null;
        var copy = Copy(
            Reduced,
            (n, made) =>
            {
                if (n == yields)
                    y = (YieldNode)made;
                if (n == passes)
                    to = (CallNode)made;
                return made;
            }
        );
        (yield, pass) = (y, to);
        return (DefNode)copy;
    }

    Node Suits(Node n)
    {
        var d = (DefNode)n;
        if (d.body == null || !HasPlainParameters(d.parameters as ParametersNode))
            return null;
        var block = BlockName(d);
        int uses = 0;
        bool Fine(Node n, bool inBlock)
        {
            switch (n)
            {
                case YieldNode y:
                    uses++;
                    yields = y;
                    if (((y.arguments as ArgumentsNode)?.arguments ?? []).Any(a => a is SplatNode or KeywordHashNode))
                        return false;
                    break;
                case CallNode { block: BlockArgumentNode b } c when IsBlock(b.expression, block):
                    uses++;
                    passes = c;
                    // its arguments and receiver are looked at below, but the block itself is not
                    return !inBlock
                        && RT.LoopMethods.ContainsKey(c.name)
                        && (c.receiver == null || Fine(c.receiver, false))
                        && (c.arguments == null || Fine(c.arguments, false));
                case LambdaNode or DefNode or ClassNode or ModuleNode or SingletonClassNode or SuperNode or ForwardingSuperNode:
                case PreExecutionNode or PostExecutionNode or FlipFlopNode or AliasMethodNode or UndefNode or ForwardingArgumentsNode:
                case InterpolatedRegularExpressionNode x when (x.Flags & RegularExpressionFlags.ONCE) != 0:
                case ReturnNode when inBlock:
                case DefinedNode when Yields(n):
                case BlockArgumentNode { expression: null }:
                case LocalVariableReadNode v when v.name == block:
                case LocalVariableWriteNode w when w.name == block:
                case LocalVariableTargetNode t when t.name == block:
                case LocalVariableOrWriteNode o when o.name == block:
                case LocalVariableAndWriteNode a when a.name == block:
                case LocalVariableOperatorWriteNode q when q.name == block:
                case CallNode c when Compiler.Evaluates(c) != null || Compiler.EvaluatesString(c) != null || Compiler.MaySendEval(c) || Compiler.TakesEval(c):
                case CallNode { receiver: null, name: "proc" or "lambda" or "iterator?" }:
                case CallNode g when Compiler.AsksForBlock(g):
                    return false;
            }
            bool fine = true;
            n.Kids(k => fine = fine && Fine(k, inBlock || n is BlockNode or ForNode));
            return fine;
        }
        return Fine(d.body, false) && uses == 1 ? d : null;
    }

    static bool HasPlainParameters(ParametersNode p)
    {
        if (p == null)
            return true;
        if (p is not { rest: null, posts: [], keywords: [], keyword_rest: null } || !p.requireds.All(x => x is RequiredParameterNode))
            return false;
        string[] names =
        [
            .. p.requireds.Select(x => ((RequiredParameterNode)x).name),
            .. p.optionals.Select(x => ((OptionalParameterNode)x).name),
        ];
        return names.Distinct().Count() == names.Length && !p.optionals.Any(o => Yields(o) || Names(o, BlockName(p)));

        static bool Names(Node n, string block)
        {
            bool found = n is LocalVariableReadNode v && v.name == block || n is LambdaNode or BlockNode or CallNode { receiver: null };
            n.Kids(k => found = found || Names(k, block));
            return found;
        }
    }

    static string BlockName(DefNode d) => BlockName(d.parameters as ParametersNode);

    static string BlockName(ParametersNode p) => p?.block is BlockParameterNode { name: { } name } ? name : null;

    static bool IsBlock(Node n, string block) => n == null || n is LocalVariableReadNode v && v.name == block;

    static bool Yields(Node n)
    {
        if (n is null or DefNode)
            return false;
        bool found = n is YieldNode;
        n.Kids(k => found = found || Yields(k));
        return found;
    }

    /// <summary>Leaves out what happens only without a block, such as `return to_enum(:each) unless block_given?`.</summary>
    Node WithBlock(Node old, Node n)
    {
        var block = BlockName(def);
        bool? Known(Node condition) =>
            condition switch
            {
                CallNode { receiver: null, name: "block_given?", arguments: null, block: null } => true,
                LocalVariableReadNode v when v.name == block => true,
                CallNode { receiver: LocalVariableReadNode v, name: "nil?", arguments: null, block: null } when v.name == block => false,
                CallNode { receiver: { } x, name: "!", arguments: null, block: null } => !Known(x),
                ParenthesesNode { body: StatementsNode { body: [var x] } } => Known(x),
                _ => null,
            };
        static Node Bare(Node x) => x is ElseNode e ? e.statements : x;
        var chosen = n switch
        {
            IfNode x when Known(x.predicate) is { } yes => Bare(yes ? x.statements : x.subsequent),
            UnlessNode x when Known(x.predicate) is { } yes => Bare(yes ? x.else_clause : x.statements),
            _ => n,
        };
        return chosen ?? new NilNode { Line = n.Line, Col = n.Col, EndCol = n.EndCol };
    }

    static readonly ConcurrentDictionary<Type, FieldInfo[]> parts = new();

    /// <param name="change">Gets each old node with its copy, inner ones first, and returns what to put there.</param>
    static Node Copy(Node n, Func<Node, Node, Node> change)
    {
        var copy = n.Copy();
        foreach (var f in parts.GetOrAdd(n.GetType(), t => [.. t.GetFields().Where(f => f.FieldType == typeof(Node) || f.FieldType == typeof(Node[]))]))
            if (f.GetValue(n) is Node one)
                f.SetValue(copy, Copy(one, change));
            else if (f.GetValue(n) is Node[] several)
                f.SetValue(copy, several.Select(x => x == null ? null : Copy(x, change)).ToArray());
        return change(n, copy);
    }
}
