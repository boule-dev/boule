using System.Reflection.Emit;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

// Calls such as [a, b].max, which need no Array. See "Calls on array literals" in docs/architecture.md.
sealed partial class Fn
{
    /// <summary>More elements would make the code long, and the Array is a smaller part of the time.</summary>
    const int MostElements = 8,
        MostForHash = 4; // what RT.HashOfElements takes

    /// <summary>Those that are being compiled as ordinary calls.</summary>
    readonly HashSet<CallNode> onRealArrays = [];

    static Node[] ElementsOf(Node n) =>
        n is ArrayNode { elements: { Length: > 0 and <= MostElements } all } && !all.Any(x => x is SplatNode or KeywordHashNode or HeldNode) ? all : null;

    /// <summary>
    /// Whether it is a call such as [a, b].max, for which CRuby has an instruction. That one asks each new element about the best so far, and Array#max the
    /// other way round. An array of constants such as [1, 2.5] gets the ordinary call there.
    /// </summary>
    internal static bool AsksNewElements(CallNode c) =>
        c is { name: "max" or "min", block: null, arguments: null, receiver: ArrayNode { elements: { Length: > 1 } all } literal }
        && (c.Flags & CallNodeFlags.SAFE_NAVIGATION) == 0
        && (literal.Flags & 2) == 0 // STATIC_LITERAL
        && !all.Any(x => x is SplatNode or KeywordHashNode);

    /// <summary>Emits [a, b].max and the like without an Array. The ordinary call follows, for elements whose methods could be those of the program.</summary>
    /// <returns>Whether it is such a call.</returns>
    bool OnArrayLiteral(CallNode c)
    {
        if (c.block != null || (c.Flags & CallNodeFlags.SAFE_NAVIGATION) != 0 || onRealArrays.Contains(c))
            return false;
        if (ElementsOf(c.receiver) is not { } all)
        {
            if (!AsksNewElements(c))
                return false;
            var array = ET(c.receiver);
            ExtremeOfRealArray(c, new HeldNode { Line = c.receiver.Line, Value = array });
            Fr(array);
            return true;
        }
        var given = (c.arguments as ArgumentsNode)?.arguments ?? [];
        switch (c.name, given)
        {
            case ("max" or "min", []) when all.Length > 1:
                WithoutArray(c, all, [], (from, _, result, needed) => Extreme(from, c.name == "max", result, needed));
                return true;
            case ("hash", []) when all.Length <= MostForHash:
                WithoutArray(c, all, [], HashOfElements);
                return true;
            case ("<=>", [var other]) when ElementsOf(other) is { } others:
                WithoutArray(c, all, others, Order);
                return true;
            case ("include?", [not (SplatNode or KeywordHashNode or ForwardingArgumentsNode) and var value]):
                Includes(c, all, value);
                return true;
            default:
                return false;
        }
    }

    /// <param name="fast">Gets the elements of both arrays and the result to set, and where to go if the arrays are needed.</param>
    void WithoutArray(CallNode c, Node[] left, Node[] right, Action<LocalBuilder[], LocalBuilder[], LocalBuilder, Label> fast)
    {
        LocalBuilder[] a = Array.ConvertAll(left, ET),
            b = Array.ConvertAll(right, ET);
        Label needed = g.DefineLabel(),
            end = g.DefineLabel();
        var result = T();
        R("NeedsNoArray");
        g.Emit(Brfalse, needed);
        fast(a, b, result, needed);
        g.Emit(Br, end);
        g.MarkLabel(needed);
        if (AsksNewElements(c))
            ExtremeOfRealArray(c, Held((ArrayNode)c.receiver, a));
        else
            OnRealArray(c, Held((ArrayNode)c.receiver, a), right.Length > 0 ? Held((ArrayNode)((ArgumentsNode)c.arguments).arguments[0], b) : null);
        St(result);
        g.MarkLabel(end);
        L(result);
        Fr(result);
        Fr(b);
        Fr(a);
    }

    static ArrayNode Held(ArrayNode n, LocalBuilder[] values) =>
        new() { Line = n.Line, elements = Array.ConvertAll(values, v => (Node)new HeldNode { Line = n.Line, Value = v }) };

    /// <summary>[a, b].max for elements with a &lt;=&gt; that only the method knows, see <see cref="AsksNewElements"/>.</summary>
    void ExtremeOfRealArray(CallNode c, Node receiver)
    {
        Label ordinary = g.DefineLabel(),
            end = g.DefineLabel();
        var result = T();
        I(c.name == "max" ? 1 : 0);
        R("MaxIsPlain");
        g.Emit(Brfalse, ordinary);
        OnRealArray(c, receiver, new IntegerNode { Line = c.Line, value = c.name == "max" ? 1 : -1 }, "__minmax");
        St(result);
        g.Emit(Br, end);
        g.MarkLabel(ordinary);
        OnRealArray(c, receiver, null, mayBePrivate: true); // CRuby's instruction does not ask
        St(result);
        g.MarkLabel(end);
        L(result);
        Fr(result);
    }

    /// <summary>The ordinary call, with operands that have been evaluated already.</summary>
    void OnRealArray(CallNode c, Node receiver, Node argument, string name = null, bool mayBePrivate = false)
    {
        var call = new CallNode
        {
            Line = c.Line,
            MsgLine = c.MsgLine,
            Id = c.Id,
            Flags = c.Flags | (mayBePrivate ? CallNodeFlags.IGNORE_VISIBILITY : 0),
            receiver = receiver,
            name = name ?? c.name,
            arguments = argument != null ? new ArgumentsNode { Line = argument.Line, arguments = [argument] } : null,
        };
        onRealArrays.Add(call);
        CallE(call);
        onRealArrays.Remove(call);
    }

    void Extreme(LocalBuilder[] all, bool max, LocalBuilder result, Label needed)
    {
        var order = g.DeclareLocal(typeof(int));
        L(all[0]);
        St(result);
        foreach (var x in all.Skip(1))
        {
            var next = g.DefineLabel();
            L(x);
            L(result);
            R("OrderOf");
            St(order);
            LeaveIfNotSimple(order, needed);
            L(order);
            I(0);
            g.Emit(max ? Ble : Bge, next);
            L(x);
            St(result);
            g.MarkLabel(next);
        }
    }

    void LeaveIfNotSimple(LocalBuilder answer, Label needed)
    {
        L(answer);
        I(RT.NotSimple);
        g.Emit(Beq, needed);
    }

    void HashOfElements(LocalBuilder[] all, LocalBuilder[] none, LocalBuilder result, Label needed)
    {
        for (int i = 0; i < MostForHash; i++)
            if (i < all.Length)
                L(all[i]);
            else
                R("NoElement");
        R("HashOfElements");
        St(result);
        L(result);
        R("IsNil");
        g.Emit(Brtrue, needed);
    }

    void Order(LocalBuilder[] a, LocalBuilder[] b, LocalBuilder result, Label needed)
    {
        var order = g.DeclareLocal(typeof(int));
        var found = g.DefineLabel();
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            L(a[i]);
            L(b[i]);
            R("OrderOf");
            St(order);
            LeaveIfNotSimple(order, needed);
            L(order);
            g.Emit(Brtrue, found);
        }
        I(a.Length.CompareTo(b.Length));
        St(order);
        g.MarkLabel(found);
        L(order);
        g.Emit(Conv_I8);
        g.Emit(Newobj, VL);
        St(result);
    }

    /// <summary>[1, 2].include?(x). Literals are not even evaluated: a String among them is the same object each time.</summary>
    void Includes(CallNode c, Node[] all, Node value)
    {
        bool literals = Array.TrueForAll(all, x => IsLit(x) && x is not SelfNode || x is StringNode);
        var held = literals ? [] : Array.ConvertAll(all, ET);
        var v = ET(value);
        var answer = g.DeclareLocal(typeof(int));
        var result = T();
        Label needed = g.DefineLabel(),
            found = g.DefineLabel(),
            end = g.DefineLabel();
        R("NeedsNoArray");
        g.Emit(Brfalse, needed);
        for (int i = 0; i < all.Length; i++)
        {
            if (!literals)
                L(held[i]);
            else if (all[i] is StringNode text)
                FrozenLiteral(text);
            else
                E(all[i]);
            L(v);
            R("EqualTo");
            St(answer);
            LeaveIfNotSimple(answer, needed);
            L(answer);
            g.Emit(Brtrue, found);
        }
        g.MarkLabel(found);
        L(answer);
        R("Bool");
        St(result);
        g.Emit(Br, end);
        g.MarkLabel(needed);
        OnRealArray(c, literals ? c.receiver : Held((ArrayNode)c.receiver, held), new HeldNode { Line = value.Line, Value = v });
        St(result);
        g.MarkLabel(end);
        L(result);
        Fr(result);
        Fr(v);
        Fr(held);
    }
}
