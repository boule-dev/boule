using System.Reflection.Emit;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

// A typed loop that runs no other code looks at its Arrays once, before the first round. See "Typed loops" in docs/architecture.md.

sealed partial class TypePlan
{
    /// <summary>What happens in the rounds of a loop, with those of the loops in it.</summary>
    sealed class Round(Round outer)
    {
        readonly HashSet<Variable> assigned = [];
        bool changesSlots,
            runsOthers;

        /// <summary>Each a[i]: a, the call, and the scope that it is in.</summary>
        public readonly List<(Node Array, Node Call, Scope Scope)> Elements = [];

        public void Assigns(Variable v) => Each(r => r.assigned.Add(v));

        /// <summary>An instance variable gets another value.</summary>
        public void ChangesSlots() => Each(r => r.changesSlots = true);

        public void RunsOthers() => Each(r => r.runsOthers = true);

        public bool Keeps(Variable v) => !runsOthers && !assigned.Contains(v);

        public bool KeepsSlots => !runsOthers && !changesSlots;

        void Each(Action<Round> action)
        {
            for (var r = this; r != null; r = r.Outer)
                action(r);
        }

        public Round Outer => outer;
    }

    readonly Dictionary<Node, Round> rounds = [];
    Round round; // the innermost

    void InRounds(Node loop, Action code)
    {
        rounds[loop] = round = new(round);
        code();
        foreach (var e in round.Elements)
            round.Outer?.Elements.Add(e);
        round = round.Outer;
    }

    /// <summary>What tells apart the variables that hold Arrays: a Variable, or the name of an instance variable. Null for anything else.</summary>
    public object ArrayKey(Node n, Scope s) =>
        Bare(n) switch
        {
            LocalVariableReadNode x => variables.GetValueOrDefault((Compiler.VariablesAt(s, x.depth), x.name)),
            InstanceVariableReadNode x => x.name,
            _ => null,
        };

    /// <summary>
    /// The variables whose elements the loop reads directly while neither they nor any Array can change, each with code that reads it before the loop.
    /// </summary>
    public IEnumerable<(object Key, Node Read)> ArraysOf(Node loop, Scope s)
    {
        if (!rounds.TryGetValue(loop, out var r))
            yield break;
        HashSet<object> seen = [];
        foreach (var (array, call, scope) in r.Elements)
        {
            if (ArrayKey(array, scope) is not { } key || seen.Contains(key) || !IsPure(call, scope) || Binary(call) is var (_, _, index) && IsNegative(index))
                continue;
            if (key is Variable v ? v.IsTyped || !r.Keeps(v) : !r.KeepsSlots)
                continue;
            var read = key is Variable local ? ReadFrom(s, local, array.Line) : array;
            if (read != null && seen.Add(key))
                yield return (key, read);
        }
    }

    /// <summary>-1 or -i.</summary>
    public static bool IsNegative(Node n) => Negated(Bare(n)) != null || Bare(n) is IntegerNode { value.Sign: < 0 };

    /// <summary>Null for a variable of a block in the loop.</summary>
    static LocalVariableReadNode ReadFrom(Scope s, Variable v, int line)
    {
        for (uint depth = 0; ; depth++, s = s.P)
        {
            while (s is { Shares: true })
                s = s.P;
            if (s == null)
                return null;
            if (s == v.Scope)
                return new() { Line = line, name = v.Name, depth = depth };
        }
    }
}

sealed partial class Fn
{
    /// <summary>The elements of the Arrays that the loops around the code being emitted have looked at, as a span in a local.</summary>
    readonly Dictionary<object, SeenArray> seenArrays = [];

    /// <param name="Shared">The same if there are other threads. The JIT keeps it in memory, which leaves the registers to loops without threads.</param>
    /// <param name="Read">Reads the variable.</param>
    sealed record SeenArray(LocalBuilder Elements, LocalBuilder Shared, Node Read, Scope Scope);

    /// <summary>Emits a loop, and before a typed one the look at its Arrays.</summary>
    void WithArrays(Node loop, Action emit)
    {
        if (typed is not { IsTyped: true } || A)
        {
            emit();
            return;
        }
        var added = typed.Plan.ArraysOf(loop, s).Where(x => !seenArrays.ContainsKey(x.Key)).ToArray();
        foreach (var (key, read) in added)
        {
            var seen = new SeenArray(g.DeclareLocal(typeof(ReadOnlySpan<Value>)), g.DeclareLocal(typeof(RT.SeenShared)), read, s);
            seenArrays[key] = seen;
            Look(seen);
        }
        emit();
        foreach (var (key, _) in added)
            seenArrays.Remove(key);
    }

    void Look(SeenArray seen)
    {
        var here = s;
        s = seen.Scope;
        E(seen.Read);
        s = here;
        g.Emit(Ldloca, seen.Shared);
        R("SeenOnce");
        St(seen.Elements);
    }

    /// <summary>At the start of a round. If the handler of a signal has run there, the Arrays may have changed.</summary>
    void Poll()
    {
        if (seenArrays.Count == 0)
        {
            R("Poll");
            return;
        }
        var same = g.DefineLabel();
        R("PollRan");
        g.Emit(Brfalse, same);
        foreach (var seen in seenArrays.Values)
            Look(seen);
        g.MarkLabel(same);
    }

    /// <summary>What a loop around this has seen of the Array, or null.</summary>
    /// <param name="index">If it is clearly negative, the ordinary way is faster.</param>
    SeenArray SeenBefore(Node array, Node index) =>
        seenArrays.Count > 0 && !TypePlan.IsNegative(index) && typed is { IsTyped: true } && typed.Plan.ArrayKey(array, s) is { } key && seenArrays.TryGetValue(key, out var seen)
            ? seen
            : null;

    /// <summary>a[i] for such an Array. Leaves the element on the stack.</summary>
    void ElementSeen(Node array, Node index, SeenArray seen)
    {
        Label other = g.DefineLabel(),
            end = g.DefineLabel();
        Plain(index, Known.Integer, true);
        var i = Keep(Known.Integer);
        var x = T();
        L(seen.Elements);
        L(i);
        R("HasSeen");
        g.Emit(Brfalse, other);
        L(seen.Elements);
        L(i);
        R("SeenAt");
        St(x);
        g.Emit(Br, end);
        g.MarkLabel(other);
        ElementElsewhere(array, i, seen);
        St(x);
        g.MarkLabel(end);
        L(x);
        Fr(x);
        Release(i);
    }

    /// <summary>The same if a number is wanted, see Plain, which is faster if it is one. False if this is not such an element.</summary>
    bool NumberSeen(Node n, Known want, bool exactly, bool precisely, OtherOperand? operand)
    {
        if (want is not (Known.Integer or Known.Float) || TypePlan.Binary(n) is not (var array, "[]", var index) || SeenBefore(array, index) is not { } seen)
            return false;
        Mark(n is CallNode { MsgLine: not 0 } c ? c.MsgLine : n.Line);
        int outer = g.Node;
        g.Node = n.Id;
        Label other = g.DefineLabel(),
            end = g.DefineLabel();
        Plain(index, Known.Integer, true);
        var i = Keep(Known.Integer);
        L(seen.Elements);
        L(i);
        R(want == Known.Integer ? "HasSeenInteger" : "HasSeenFloat");
        g.Emit(Brfalse, other);
        L(seen.Elements);
        L(i);
        R(want == Known.Integer ? "IntegerSeenAt" : "FloatSeenAt");
        var number = Keep(want);
        g.Emit(Br, end);
        g.MarkLabel(other);
        ElementElsewhere(array, i, seen);
        NumberIn(Keep(Known.Any), want, exactly, precisely, operand);
        St(number);
        g.MarkLabel(end);
        L(number);
        Release(number);
        Release(i);
        g.Node = outer;
        return true;
    }

    /// <summary>If there are other threads, or for an index outside or from the end.</summary>
    void ElementElsewhere(Node array, LocalBuilder i, SeenArray seen)
    {
        Wrap(Pure(array));
        var a = Keep(Known.Any);
        L(a);
        R("IsArrIn");
        g.Emit(Brfalse, Exit(place));
        g.Emit(Ldloca, seen.Shared);
        L(a);
        L(i);
        R("SeenElsewhere");
        Release(a);
    }
}
