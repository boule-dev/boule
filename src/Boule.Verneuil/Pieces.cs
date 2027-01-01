using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

/// <summary>
/// The body of a large method, divided into methods that the JIT can compile. See "Large methods" in docs/architecture.md.
/// </summary>
/// <param name="type">Gets the methods.</param>
/// <param name="label">Of the Ruby method.</param>
/// <param name="body">What the method does.</param>
/// <param name="async">Whether it is the body for Fibers.</param>
/// <param name="ordinary">For that, those of the ordinary body, if it is divided.</param>
/// <param name="keepsLoops">Typed loops are not divided. See Keeps.</param>
sealed class Pieces(TypeBuilder type, string label, Node body, bool async, Pieces ordinary = null, bool keepsLoops = true)
{
    /// <summary>For tests: with BOULE_PIECES=1, every body is divided, into pieces that are as small as possible.</summary>
    static readonly bool all = Environment.GetEnvironmentVariable("BOULE_PIECES") == "1";

    /// <summary>In bytes of IL. With more in one piece the JIT takes longer for all of them and makes slower code, with less there are more calls.</summary>
    const int Target = 6_000;

    // the same, but more if there would be too many pieces
    int target;

    // About what the call of a piece takes. It is not worth it for less than a few times that.
    const int Call = 100;
    static readonly int least = all ? 0 : 4 * Call;

    /// <summary>
    /// In bytes of IL: with more in the ordinary body, the async one is divided, and the ordinary one if a call runs much of it (Work). The JIT stops
    /// inlining in such a method, and all operators and instance variables become calls.
    /// </summary>
    public static readonly int Limit = all ? 0 : Compiler.LargeMethod;

    /// <summary>In bytes of IL: with more, any ordinary body is divided. The JIT does not optimise a method of more than 60,000.</summary>
    static readonly int syncLimit = all ? 0 : 60_000;

    // The most that one is in IL is about 80 bytes. So a body with fewer is not larger than syncLimit.
    public const int FewNodes = 700;

    // the same for Limit
    const int FewToMeasure = 230;

    /// <summary>
    /// Whether a body has so much code that it is measured before it is emitted, which takes as long again. It also has no place in the code of
    /// another one, even if it consists of literals and calls nothing.
    /// </summary>
    public static bool MayBeLarge(Node body) => HasMore(body, FewNodes);

    static bool HasMore(Node body, int few)
    {
        int nodes = 0;
        void Count(Node n)
        {
            if (n == null || ++nodes > few || n is DefNode or ClassNode or ModuleNode or SingletonClassNode or BlockNode or LambdaNode)
                return;
            n.Kids(Count);
        }
        Count(body);
        return nodes > few;
    }

    /// <summary>Whether to measure the ordinary body.</summary>
    public static bool Measures(Node body) => all || HasMore(body, FewToMeasure) && (MayBeLarge(body) || Work.IsMuch(body));

    /// <summary>With so few calls, an async method can be larger than Compiler.LargeMethod.</summary>
    const int FewCalls = 40;

    /// <summary>A node whose code a method contains, with the size of that.</summary>
    sealed class Part(Node node, int start, int calls)
    {
        public readonly Node Node = node;
        public readonly List<Part> Inner = [];
        public int Size = start, // until it ends, where it starts
            Calls = calls, // the same
            Rest; // what stays of the size after its own division
    }

    readonly Stack<Part> open = [];
    Part whole;

    /// <summary>The variables that are not in an Env, and where they are in the array that all pieces share. The first place is for jumps.</summary>
    readonly Dictionary<object, int> places = ordinary == null ? [] : new(ordinary.places);
    readonly HashSet<Node> cut = [];
    readonly Dictionary<Node, Node[]> divided = [];

    /// <summary>The size is being measured, nothing is divided yet.</summary>
    public bool Measuring => whole == null;

    public int Places => places.Count + 1;

    public int PlaceOf(Scope scope, string name) => PlaceOf((scope, name));

    int PlaceOf(object variable) => places.TryGetValue(variable, out int at) ? at : places[variable] = Places;

    /// <param name="of">A divided `case`.</param>
    /// <param name="what">"value" or, for one with patterns, "deconstructed": what deconstruct has returned.</param>
    public int PlaceFor(Node of, string what) => PlaceOf((of, what));

    public bool Has(Scope scope, string name) => places.ContainsKey((scope, name));

    /// <summary>The lines in all pieces, with the offsets as FrameInfo expects them.</summary>
    public readonly SortedDictionary<int, List<(int Offset, int Line)>> Lines = [];

    /// <summary>The same for the nodes that the calls belong to.</summary>
    public readonly SortedDictionary<int, List<(int Offset, int Node)>> Nodes = [];
    int count;

    public (MethodBuilder Method, int Index) Next(Type env)
    {
        count++;
        var method = type.DefineMethod(
            label + FrameInfo.PieceSuffix(count, async),
            MethodAttributes.Private | MethodAttributes.HideBySig,
            async ? typeof(Task<Value>) : typeof(Value),
            env == null ? [typeof(Value), typeof(Proc), typeof(Value[])] : [typeof(Value), typeof(Proc), typeof(Value[]), env]
        );
        method.SetImplementationFlags(MethodImplAttributes.IL | MethodImplAttributes.NoInlining | (async ? MethodImplAttributes.Async : 0));
        return (method, count);
    }

    /// <summary>Whether a node has a method of its own.</summary>
    public bool IsCut(Node n) => cut.Contains(n) || SharedMethod(n) != null;

    bool? handlesErrors;
    HashSet<Node> listed;

    /// <summary>
    /// The variables for which a piece has locals, without those only in blocks and those that it has less than four times. Null if all stay in the array:
    /// the piece calls others, which use them, too, or has a loop, which uses them often but keeps the JIT from having all in registers, or it has many calls,
    /// or the method could handle an error that a method in the piece throws, and the locals would be lost.
    /// </summary>
    public HashSet<(string Name, uint Depth)> VariablesOf(Node piece)
    {
        if (async || (handlesErrors ??= HandlesErrors(body)))
            return null;
        listed ??= [.. divided.Where(x => x.Key is ListNode).SelectMany(x => ((ListNode)x.Key).Elements)]; // such a list is not in the syntax
        Dictionary<(string, uint), int> all = []; // how often the code has them
        // To read and store one takes as long as two uses in the array, and a call may run only a small part of the code.
        int calls = 0; // without operators. On arm64 more locals made code with many of them slower.
        return Collect(piece, true) && all.Values.Sum() >= calls * 3 ? [.. all.Where(x => x.Value > 3).Select(x => x.Key)] : null;

        bool Collect(Node n, bool first)
        {
            if (n is null or DefNode or ClassNode or ModuleNode)
                return true;
            if (n is WhileNode or UntilNode or ForNode || divided.ContainsKey(n) || listed.Contains(n) || !first && IsCut(n))
                return false;
            if (n is BlockNode or LambdaNode)
                return true;
            (string, uint)? variable = n switch
            {
                LocalVariableReadNode x => (x.name, x.depth),
                LocalVariableWriteNode x => (x.name, x.depth),
                LocalVariableTargetNode x => (x.name, x.depth),
                LocalVariableOperatorWriteNode x => (x.name, x.depth),
                LocalVariableAndWriteNode x => (x.name, x.depth),
                LocalVariableOrWriteNode x => (x.name, x.depth),
                _ => null,
            };
            if (variable is { } found)
                all[found] = all.GetValueOrDefault(found) + 1 + (n is LocalVariableOperatorWriteNode or LocalVariableAndWriteNode or LocalVariableOrWriteNode ? 1 : 0);
            if (n is CallNode c && (char.IsLetter(c.name[0]) || c.name[0] is '_' or '[' or > '\x7f') || n is InterpolatedStringNode or YieldNode or SuperNode or ForwardingSuperNode)
                calls++;
            bool may = true;
            n.Kids(k => may = may && Collect(k, false));
            return may;
        }
    }

    static bool HandlesErrors(Node n)
    {
        if (n is null or BlockNode or LambdaNode or DefNode or ClassNode or ModuleNode or SingletonClassNode)
            return false;
        bool any = n is RescueNode or RescueModifierNode or EnsureNode;
        n.Kids(k => any = any || HandlesErrors(k));
        return any;
    }

    /// <summary>
    /// For statements or the elements of an Array, these or groups of them. For a case, groups of its branches, each in a case that has only
    /// those. Null if it is not divided.
    /// </summary>
    public Node[] Divided(Node n) => divided.GetValueOrDefault(n);

    public bool IsMeasuring(Node n) => open.TryPeek(out var p) && p.Node == n;

    public void Begin(Node n, BodyWriter g) => open.Push(new(n, g.ILOffset, g.Awaits));

    public void End(BodyWriter g)
    {
        var p = open.Pop();
        p.Size = g.ILOffset - p.Size;
        p.Calls = g.Awaits - p.Calls;
        if (open.TryPeek(out var outer))
            outer.Inner.Add(p);
        else
            whole = p;
    }

    /// <summary>
    /// Decides what becomes a piece. False if one would still be too large or nothing has to be divided: the ordinary body is small enough, or the
    /// async one never waits and can call the ordinary one.
    /// </summary>
    public bool Divide()
    {
        // a table of literals has nothing to wait for, and need not be there twice
        if (async ? whole.Calls == 0 && !all : whole.Size <= Limit || whole.Size <= syncLimit && !Work.IsMuch(body))
            return false;
        // CallPiece can come to the same node more than once, and what is around the pieces grows with their number
        const int most = FrameInfo.MaxPieces / 4;
        target = all ? 0 : Math.Clamp(whole.Size / (most / 2), Target, async ? Compiler.LargeMethod / 2 : FrameInfo.MaxPieceSize / 4);
        fits = true;
        Reduce(whole);
        Check(whole.Rest, whole);
        return fits && cut.Count < most;
    }

    /// <summary>What is known about the loops, see Fn.Twice.</summary>
    public readonly Dictionary<Node, TypePlan> TypePlans = [];

    /// <summary>In bytes of IL: a body with a typed loop that is too large for a piece stays whole up to here. It is slow to compile, but the loop is fast.</summary>
    public const int MostWithLoop = 2_500_000;

    /// <summary>
    /// Whether a loop stays typed. It is not divided then, as its variables are locals, and as fast as in a small method if it is not too large to be
    /// optimised. If it is, that is still better than dividing it if most of it computes in each round. If most is in branches or calls, it is not.
    /// </summary>
    public bool Keeps(Node loop, TypePlan plan)
    {
        if (plan == null || !keepsLoops)
            return false;
        if (Pieces.all) // test both
            return loop.Id % 2 == 0;
        int all = 0;
        CountAll(loop);
        if (all <= FewNodes)
            return true;
        int always = 0;
        CountAlways(loop);
        return 2 * always > all && Few * plan.Direct > all;

        void CountAll(Node n)
        {
            all++;
            n.Kids(CountAll);
        }
        void CountAlways(Node n)
        {
            always++;
            switch (n)
            {
                case IfNode x:
                    CountAlways(x.predicate);
                    break;
                case UnlessNode x:
                    CountAlways(x.predicate);
                    break;
                case CaseNode or CaseMatchNode or BlockNode or LambdaNode:
                    break;
                default:
                    n.Kids(CountAlways);
                    break;
            }
        }
    }

    // nodes for each operation
    const int Few = 8;

    public int Size => whole.Size;

    /// <summary>One of the loops that stay typed is too large for a piece.</summary>
    public bool HasHugeLoop => !async && HugeLoop(whole);

    bool HugeLoop(Part p) =>
        p.Size >= FrameInfo.MaxPieceSize && (TypePlans.GetValueOrDefault(p.Node) != null || p.Inner.Any(HugeLoop));

    bool fits;

    void Check(int size, Part of) => fits &= size < FrameInfo.MaxPieceSize && (!async || size <= Compiler.LargeMethod || of.Calls <= FewCalls);

    void Reduce(Part p)
    {
        p.Rest = p.Size;
        foreach (var x in p.Inner)
        {
            Reduce(x);
            p.Rest -= x.Size - x.Rest;
        }
        if (p.Rest <= target)
            return;
        if (p.Node is StatementsNode or CaseNode or CaseMatchNode or ListNode)
            Group(p);
        foreach (var x in p.Inner.OrderByDescending(x => x.Rest))
        {
            if (p.Rest <= target || x.Rest < least)
                break;
            if (x.Node is WhenNode or InNode or ListNode or AssocNode or AssocSplatNode || cut.Contains(x.Node) || grouped.Contains(x) || Holds(x.Node))
                continue;
            cut.Add(x.Node);
            Check(x.Rest, x);
            p.Rest -= x.Rest - Call;
        }
    }

    readonly HashSet<Part> grouped = [];

    /// <summary>Makes pieces with some of the statements, branches or elements in a node, and pieces with these pieces if there are many.</summary>
    void Group(Part p)
    {
        var all = p.Node switch
        {
            StatementsNode x => x.body,
            CaseNode x => x.conditions,
            CaseMatchNode x => x.conditions,
            ListNode x => x.Elements,
            _ => [],
        };
        // the keywords of a call stay the last argument
        Node[] last = all is [.., KeywordHashNode keywords] ? [keywords] : [];
        all = all[..^last.Length];
        // not in the order of the code, which begins with the other elements of a list before it stores literals
        var inner = p.Inner.DistinctBy(x => x.Node).ToDictionary(x => x.Node);
        var parts = all.Select(x => (x is SplatNode splat ? splat.expression : x) is { } n ? inner.GetValueOrDefault(n) : null).ToArray();
        if (inner.Count != p.Inner.Count || parts.Contains(null) || Holds(p.Node))
            return;
        // what storing each element of a list takes
        int more = p.Node is ListNode ? (p.Size - p.Inner.Sum(x => x.Size)) / Math.Max(all.Length, 1) : 0;
        List<Part[]> groups = [];
        for (int i = 0; i < parts.Length; )
        {
            int from = i,
                size = 0;
            do
                size += parts[i++].Rest + more;
            while (i < parts.Length && size + parts[i].Rest + more <= target);
            groups.Add(parts[from..i]);
        }
        if (groups.Count == 1)
            return;
        List<Node> nodes = [];
        int at = 0;
        foreach (var group in groups)
        {
            int size = group.Sum(x => x.Rest + more);
            var members = all[at..(at += group.Length)];
            if (size < least)
            {
                nodes.AddRange(members);
                continue;
            }
            if (group.Length == 1)
                Check(size, group[0]);
            grouped.UnionWith(group);
            nodes.Add(Piece(p.Node, members, false));
            p.Rest -= size - Call;
        }
        int many = Math.Max(target / Call, 2);
        while (nodes.Count > many)
        {
            p.Rest -= (nodes.Count - (nodes.Count + many - 1) / many) * Call;
            nodes = [.. nodes.Chunk(many).Select(some => Piece(p.Node, some, true))];
        }
        Divide(p.Node, [.. nodes, .. last]);
    }

    void Divide(Node n, Node[] parts)
    {
        divided[n] = parts;
        if (n is CaseNode or CaseMatchNode)
        {
            PlaceFor(n, "value");
            PlaceFor(n, "deconstructed");
        }
        else if (n is ListNode list)
            PlaceFor(list.Whole, "value");
    }

    /// <param name="of">What the members are from.</param>
    /// <param name="hasPieces">They are pieces, or some of them are.</param>
    Node Piece(Node of, Node[] members, bool hasPieces)
    {
        Node piece = of switch
        {
            CaseNode => new CaseNode { conditions = members },
            CaseMatchNode => new CaseMatchNode { conditions = members },
            ListNode x => new ListNode(x.Kind, members, x.Whole),
            _ => new StatementsNode { body = members },
        };
        At(members[0], piece);
        cut.Add(piece);
        if (hasPieces)
            Divide(piece, members);
        return piece;
    }

    readonly Dictionary<(Node First, ListNode.Of Kind), ListNode> lists = ordinary?.lists ?? [];

    /// <summary>The node for some elements. It is the same when they are measured and when they are emitted.</summary>
    public ListNode ListOf(Node[] elements, ListNode.Of kind)
    {
        if (Measuring)
            lists.TryAdd((elements[0], kind), new(kind, elements));
        return lists.TryGetValue((elements[0], kind), out var known) && known.Elements.AsSpan().SequenceEqual(elements) ? known : new(kind, elements);
    }

    /// <summary>The methods of the pieces.</summary>
    public readonly Dictionary<Node, MethodBuilder> Methods = [];

    /// <summary>
    /// Whether the ordinary body has pieces for a list that has nothing but literals. The async one calls these, so that large tables are not
    /// there twice.
    /// </summary>
    public bool Shares(ListNode list)
    {
        if (ordinary?.Divided(list) is not { } parts || !IsLiteral(list))
            return false;
        divided[list] = parts;
        return true;
    }

    /// <summary>The method of the ordinary body for a piece that both have.</summary>
    public MethodBuilder SharedMethod(Node n) => n is ListNode ? ordinary?.Methods.GetValueOrDefault(n) : null;

    static bool IsLiteral(Node n)
    {
        bool only = n is ListNode or ArrayNode or HashNode or AssocNode or StringNode or SymbolNode or IntegerNode or FloatNode or NilNode or TrueNode or FalseNode;
        if (only)
            n.Kids(k => only = only && IsLiteral(k));
        return only;
    }

    /// <summary>Gives a new node the place of another one.</summary>
    public static T At<T>(Node place, T n)
        where T : Node
    {
        (n.Line, n.Col, n.EndCol) = (place.Line, place.Col, place.EndCol);
        return n;
    }

    /// <summary>Whether a node refers to a local of the method that it is in.</summary>
    static bool Holds(Node n)
    {
        bool holds = n is HeldNode;
        n?.Kids(k => holds = holds || Holds(k));
        return holds;
    }
}

/// <summary>Where a group of branches goes if none of them is taken. Not a node of Prism.</summary>
sealed class NoBranchNode : Node
{
    public int Depth;
    public Label Next;

    /// <summary>For a `case` with patterns: the place for what deconstruct has returned, for the next group.</summary>
    public int? Kept;

    public override void Kids(Action<Node> f) { }
}

/// <summary>The arguments of a call, the elements of an Array or a Hash or the parts of a String, or some of them that are a piece. Not a node of Prism.</summary>
sealed class ListNode : Node
{
    public enum Of
    {
        Arguments, // and the elements of an Array
        Pairs,
        Strings, // for Interp
        RegexpParts,
    }

    public readonly Of Kind;
    public readonly Node[] Elements;

    /// <summary>The list that the piece is from.</summary>
    public readonly ListNode Whole;

    /// <summary>Of a whole list: no splat or keywords, so that the place of each element is known.</summary>
    public readonly bool IsPlain;

    /// <summary>How many elements a piece has, also in the pieces it is divided into.</summary>
    public int Count => Elements.Sum(x => x is ListNode piece ? piece.Count : 1);

    /// <summary>Of a piece: the place of its first element.</summary>
    public int Start;

    public ListNode(Of kind, Node[] elements, ListNode whole = null) => (Kind, Elements, Whole, IsPlain) = (kind, elements, whole ?? this, !elements.Any(x => x is SplatNode or KeywordHashNode));

    public override void Kids(Action<Node> f) => Array.ForEach(Elements, f);
}

/// <summary>A value that is kept in the array of the variables, see Pieces.PlaceOf. Not a node of Prism.</summary>
sealed class PlaceNode : Node
{
    public int Place;

    public override void Kids(Action<Node> f) { }
}

sealed partial class Fn
{
    readonly Pieces pieces; // null unless this is the body of a large method, or a piece of one
    LocalBuilder shared; // the variables, see Pieces.PlaceOf
    static readonly MethodInfo fill = typeof(Array).GetMethods().First(m => m.Name == nameof(Array.Fill) && m.GetParameters().Length == 2).MakeGenericMethod(typeof(Value));

    // for a piece:
    readonly int around; // how much of cx is in the methods that call it
    readonly Label pieceEnd;
    readonly int index; // from 1

    /// <summary>The jumps to places in the method that calls the piece. The number of one, from 1, goes to the first place in shared.</summary>
    readonly List<(int Depth, Label To, LocalBuilder Error)> exits;

    /// <summary>For a piece of another method.</summary>
    Fn(Fn caller, MethodBuilder method, int index)
    {
        this.index = index;
        C = caller.C;
        ownFile = caller.ownFile;
        g = new(method.GetILGenerator());
        A = caller.A;
        s = root = caller.root;
        ef = caller.ef;
        pieces = caller.pieces;
        checksCalls = caller.checksCalls;
        ret = g.DeclareLocal(V);
        retL = caller.retL;
        redoL = caller.redoL;
        redoAt = caller.redoAt;
        around = caller.cx.Count;
        failL = pieceEnd = g.DefineLabel();
        exits = [];
        foreach (var c in caller.cx)
            cx.Add(
                new()
                {
                    Loop = c.Loop,
                    OfBranches = c.OfBranches,
                    Rty = c.Rty,
                    Brk = c.Brk,
                    Nxt = c.Nxt,
                    Redo = c.Redo,
                    Entry = c.Entry,
                    Outer = c.Outer,
                    Res = ret, // the value of the piece, whoever leaves it
                }
            );
        shared = g.DeclareLocal(typeof(Value[]));
        g.Emit(Ldarg_3);
        St(shared);
        here[root] = own = new Here();
        if (root.Env != null)
        {
            own.Env = g.DeclareLocal(root.Env);
            g.Emit(Ldarg, (int)4);
            St(own.Env);
        }
    }

    // not in a typed loop, which is not divided
    bool Measures => pieces is { Measuring: true } && typed == null;

    /// <summary>The code of the statements or, if there is too much of it, calls of pieces.</summary>
    Node[] Parts(StatementsNode x) => pieces?.Divided(x) ?? x.body;

    /// <summary>Emits a list that can be long. The code gets the elements or, if it is divided, pieces with groups of them.</summary>
    void Listed(Node[] elements, ListNode.Of kind, Action<Node[], ListNode> emit)
    {
        if (pieces == null || elements.Length < 2)
        {
            emit(elements, null);
            return;
        }
        var list = pieces.ListOf(elements, kind);
        if (pieces.Shares(list))
        {
            emit(pieces.Divided(list), list);
            return;
        }
        Measure(list, () => emit(pieces.Divided(list) ?? elements, list));
    }

    /// <summary>
    /// What a piece with some elements of a list does. It puts them where the whole list is made, but if that has a splat, nobody knows how many come
    /// before it, and its value is an Array of them.
    /// </summary>
    void ListPiece(ListNode x)
    {
        var elements = pieces.Divided(x) ?? x.Elements;
        if (x.Kind == ListNode.Of.Pairs)
        {
            var h = T();
            LoadPlace(pieces.PlaceFor(x.Whole, "value"));
            St(h);
            Pairs(elements, h);
            Fr(h);
            Nl();
            return;
        }
        if (!x.Whole.IsPlain)
        {
            SomeArgs(elements, x.Whole);
            R("ArrLit");
            return;
        }
        var to = g.DeclareLocal(typeof(Value[]));
        LoadPlace(pieces.PlaceFor(x.Whole, "value"));
        R("ElementsOf");
        St(to);
        if (x.Kind == ListNode.Of.Arguments)
            Fill(elements, x.Start, to, (n, _) => E(n), IsLit);
        else
            SomeParts(elements, x.Kind, x, to);
        Nl();
    }

    /// <summary>Emits a node that is not a piece of its own, and measures it when that is still to be decided.</summary>
    void Measure(Node n, Action emit)
    {
        bool measures = Measures && !pieces.IsMeasuring(n);
        if (measures)
            pieces.Begin(n, g);
        emit();
        if (measures)
            pieces.End(g);
    }

    /// <summary>Calls the piece with the code of a node, and leaves its value on the stack.</summary>
    void CallPiece(Node n)
    {
        if (pieces.SharedMethod(n) is { } known)
        {
            CallMethodOf(known);
            return;
        }
        var (method, index) = pieces.Next(root.Env);
        var piece = new Fn(this, method, index);
        piece.TakeVariables(n);
        piece.Value(n);
        piece.St(piece.ret);
        piece.g.MarkLabel(piece.pieceEnd);
        piece.GiveVariables();
        piece.L(piece.ret);
        piece.g.Emit(Ret);
        piece.LeaveWithError();
        pieces.Methods[n] = method;
        pieces.Lines[index] = piece.Lines;
        pieces.Nodes[index] = piece.Nodes;

        CallMethodOf(method);
        if (A)
            g.Emit(Call, Aw);
        else if (!ThrowsErrors)
            CheckFailedPiece();
        if (piece.exits.Count == 0)
            return;
        var v = T();
        St(v);
        var end = g.DefineLabel();
        var exit = g.DeclareLocal(typeof(long));
        LoadPlace(0);
        R("IntegerOf");
        St(exit);
        L(exit);
        g.Emit(Brfalse, end);
        SetExit(0);
        foreach (var ((depth, to, error), i) in piece.exits.Select((x, i) => (x, i)))
        {
            var next = g.DefineLabel();
            L(exit);
            LoadLong(i + 1);
            g.Emit(Bne_Un, next);
            var result =
                depth == 0 && to == retL ? ret
                : depth > 0 && cx[depth - 1] is { Loop: true } loop && to == loop.Brk ? loop.Res
                : null;
            if (result != null)
            {
                L(v);
                St(result);
            }
            JumpOut(depth, to, error);
            g.MarkLabel(next);
        }
        g.MarkLabel(end);
        L(v);
        Fr(v);
    }

    void CallMethodOf(MethodBuilder piece)
    {
        g.Emit(Ldarg_0);
        g.Emit(Ldarg_1);
        g.Emit(Ldarg_2);
        L(shared);
        if (own.Env != null)
            L(own.Env);
        g.EmitCall(piece, own.Env != null ? 5 : 4);
    }

    /// <summary>An error that the piece returned goes on in this method. The piece has noted the place.</summary>
    void CheckFailedPiece()
    {
        var v = T();
        St(v);
        var ok = g.DefineLabel();
        L(v);
        R("Failed");
        g.Emit(Brfalse, ok);
        L(v);
        GoOnWithError();
        g.MarkLabel(ok);
        L(v);
        Fr(v);
    }

    void SetExit(int number)
    {
        L(shared);
        I(0);
        LoadLong(number);
        g.Emit(Newobj, VL);
        g.Emit(Stelem, V);
    }

    void LoadPlace(int place)
    {
        L(shared);
        I(place);
        g.Emit(Ldelem, V);
    }

    void StorePlace(int place, LocalBuilder v)
    {
        L(shared);
        I(place);
        L(v);
        g.Emit(Stelem, V);
    }

    /// <summary>For a piece that has locals for variables: by their place in the array.</summary>
    readonly Dictionary<int, LocalBuilder> taken = [];
    readonly HashSet<int> changed = [];

    /// <summary>Gives a piece locals for its variables. The JIT can have these in registers, and reads and writes the array each time.</summary>
    void TakeVariables(Node piece)
    {
        foreach (var (name, depth) in pieces.VariablesOf(piece) ?? [])
        {
            var q = At(depth);
            if (q.F.ContainsKey(name))
                continue;
            int place = pieces.PlaceOf(q, name);
            LoadPlace(place);
            St(taken[place] = g.DeclareLocal(V));
        }
    }

    /// <summary>Puts those that the piece may have changed back, however it ends. Only an error that is thrown does not come here.</summary>
    void GiveVariables()
    {
        foreach (int place in changed)
            StorePlace(place, taken[place]);
    }

    void LoadVariable(int place)
    {
        if (taken.TryGetValue(place, out var l))
            L(l);
        else
            LoadPlace(place);
    }

    void StoreVariable(int place, LocalBuilder v)
    {
        if (!taken.TryGetValue(place, out var l))
        {
            StorePlace(place, v);
            return;
        }
        changed.Add(place);
        L(v);
        St(l);
    }

    /// <summary>Leaves a piece for a place in the method that calls it.</summary>
    void LeavePiece(int depth, Label to, LocalBuilder error)
    {
        int at = exits.FindIndex(x => x.Depth == depth && x.To == to);
        if (at < 0)
        {
            at = exits.Count;
            exits.Add((depth, to, error));
        }
        SetExit(at + 1);
        g.Emit(Leave, pieceEnd);
    }

    /// <summary>Calls the piece with some branches of a `case`. The next instruction is where it goes on if none of them is taken.</summary>
    /// <param name="of">The whole `case`.</param>
    void Branches(Node group, Node of, LocalBuilder result, Label end)
    {
        var next = g.DefineLabel();
        var value = Pieces.At(group, new PlaceNode { Place = pieces.PlaceFor(of, "value") });
        cx.Add(new Ctx { OfBranches = true }); // a jump to this depth is one in this method, even if that is a piece
        var none = new NoBranchNode { Depth = cx.Count, Next = next };
        if (group is CaseNode x)
        {
            x.predicate = ((CaseNode)of).predicate == null ? null : value;
            x.else_clause = none;
        }
        else if (group is CaseMatchNode y)
        {
            y.predicate = value;
            y.else_clause = none;
            none.Kept = pieces.PlaceFor(of, "deconstructed");
        }
        CallPiece(group);
        cx.RemoveAt(cx.Count - 1);
        St(result);
        g.Emit(Br, end);
        g.MarkLabel(next);
    }
}
