using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

/// <summary>
/// The async body of a large method, divided into methods that the JIT can compile. See "Large methods in a Fiber" in docs/architecture.md.
/// </summary>
/// <param name="type">Gets the methods.</param>
/// <param name="label">Of the Ruby method.</param>
sealed class Pieces(TypeBuilder type, string label)
{
    /// <summary>For tests: with BOULE_PIECES=1, every body is divided, into pieces that are as small as possible.</summary>
    static readonly bool all = Environment.GetEnvironmentVariable("BOULE_PIECES") == "1";

    // In bytes of IL. With more in one piece the JIT takes longer for all of them, with less there are more calls.
    static readonly int target = all ? 0 : 6_000;

    // About what the call of a piece takes. It is not worth it for less than a few times that.
    const int Call = 100;
    static readonly int least = all ? 0 : 4 * Call;

    /// <summary>In bytes of IL: the ordinary body for which the async one is divided.</summary>
    public static readonly int Limit = all ? 0 : Compiler.LargeMethod;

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
    readonly Dictionary<object, int> places = [];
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
            label + FrameInfo.PieceSuffix(count),
            MethodAttributes.Private | MethodAttributes.HideBySig,
            typeof(Task<Value>),
            env == null ? [typeof(Value), typeof(Proc), typeof(Value[])] : [typeof(Value), typeof(Proc), typeof(Value[]), env]
        );
        method.SetImplementationFlags(MethodImplAttributes.IL | MethodImplAttributes.NoInlining | MethodImplAttributes.Async);
        return (method, count);
    }

    /// <summary>Whether a node has a method of its own.</summary>
    public bool IsCut(Node n) => cut.Contains(n);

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

    /// <summary>Counts the constants of the body, each a field, while it is measured.</summary>
    public int Constants;

    /// <summary>Decides what becomes a piece. False if one would still be too large.</summary>
    public bool Divide()
    {
        fits = true;
        Reduce(whole);
        Check(whole.Rest, whole);
        return fits && cut.Count < FrameInfo.MaxPieces / 4; // code can be there more than once
    }

    bool fits;

    void Check(int size, Part of) => fits &= size <= Compiler.LargeMethod || of.Calls <= FewCalls && size < FrameInfo.MaxPieceSize;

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
        if (p.Node is StatementsNode or CaseNode or CaseMatchNode or ArrayNode)
            Group(p);
        foreach (var x in p.Inner.OrderByDescending(x => x.Rest))
        {
            if (p.Rest <= target || x.Rest < least)
                break;
            if (x.Node is WhenNode or InNode || cut.Contains(x.Node) || grouped.Contains(x) || Holds(x.Node))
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
            ArrayNode x => x.elements,
            _ => [],
        };
        // not in the order of the code, which begins with the other elements of an Array before it stores literals
        var inner = p.Inner.DistinctBy(x => x.Node).ToDictionary(x => x.Node);
        var parts = all.Select(x => (x is SplatNode splat ? splat.expression : x) is { } n ? inner.GetValueOrDefault(n) : null).ToArray();
        if (inner.Count != p.Inner.Count || parts.Contains(null) || Holds(p.Node))
            return;
        // what storing each element of an Array takes
        int more = p.Node is ArrayNode ? (p.Size - p.Inner.Sum(x => x.Size)) / Math.Max(all.Length, 1) : 0;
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
        Divide(p.Node, [.. nodes]);
    }

    void Divide(Node n, Node[] parts)
    {
        divided[n] = parts;
        if (n is CaseNode or CaseMatchNode)
        {
            PlaceFor(n, "value");
            PlaceFor(n, "deconstructed");
        }
    }

    /// <param name="of">What the members are from.</param>
    /// <param name="hasPieces">They are pieces, or some of them are.</param>
    Node Piece(Node of, Node[] members, bool hasPieces)
    {
        Node piece = of switch
        {
            CaseNode => new CaseNode { conditions = members },
            CaseMatchNode => new CaseMatchNode { conditions = members },
            ArrayNode => new ArrayNode { elements = members },
            _ => new StatementsNode { body = members },
        };
        At(members[0], piece);
        cut.Add(piece);
        if (hasPieces)
            Divide(piece, members);
        return piece is ArrayNode ? At(piece, new SplatNode { expression = piece }) : piece;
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

/// <summary>A value that is kept in the array of the variables, see Pieces.PlaceOf. Not a node of Prism.</summary>
sealed class PlaceNode : Node
{
    public int Place;

    public override void Kids(Action<Node> f) { }
}

sealed partial class Fn
{
    readonly Pieces pieces; // null unless this is the async body of a large method, or a piece of one
    LocalBuilder shared; // the variables, see Pieces.PlaceOf

    // for a piece:
    readonly int around; // how much of cx is in the methods that call it
    readonly Label pieceEnd;

    /// <summary>The jumps to places in the method that calls the piece. The number of one, from 1, goes to the first place in shared.</summary>
    readonly List<(int Depth, Label To, LocalBuilder Error)> exits;

    /// <summary>For a piece of another method.</summary>
    Fn(Fn caller, MethodBuilder method)
    {
        C = caller.C;
        ownFile = caller.ownFile;
        g = new(method.GetILGenerator());
        A = true;
        s = root = caller.root;
        ef = caller.ef;
        pieces = caller.pieces;
        checksCalls = caller.checksCalls;
        ret = g.DeclareLocal(V);
        retL = caller.retL;
        redoL = caller.redoL;
        redoAt = caller.redoAt;
        around = caller.cx.Count;
        pieceEnd = g.DefineLabel();
        exits = [];
        foreach (var c in caller.cx)
            cx.Add(
                new()
                {
                    Loop = c.Loop,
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

    bool Measures => pieces is { Measuring: true };

    /// <summary>The code of the statements or, if there is too much of it, calls of pieces.</summary>
    Node[] Parts(StatementsNode x) => pieces?.Divided(x) ?? x.body;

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
        var (method, index) = pieces.Next(root.Env);
        var piece = new Fn(this, method);
        piece.Value(n);
        piece.St(piece.ret);
        piece.g.MarkLabel(piece.pieceEnd);
        piece.L(piece.ret);
        piece.g.Emit(Ret);
        pieces.Lines[index] = piece.Lines;
        pieces.Nodes[index] = piece.Nodes;

        g.Emit(Ldarg_0);
        g.Emit(Ldarg_1);
        g.Emit(Ldarg_2);
        L(shared);
        if (own.Env != null)
            L(own.Env);
        g.EmitCall(method, own.Env != null ? 5 : 4);
        g.Emit(Call, Aw);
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
        cx.Add(new Ctx()); // a jump to this depth is one in this method, even if that is a piece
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
