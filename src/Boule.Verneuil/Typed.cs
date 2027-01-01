using System.Numerics;
using System.Reflection.Emit;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

// Loops with local variables that are plain long or double; TypePlan decides which. The loop is there twice: typed, and the ordinary one. If a
// value is not what the typed one takes it for, that writes its variables back and goes on at the same place of the ordinary one.
sealed partial class Fn
{
    /// <summary>A loop that is there twice.</summary>
    sealed class TypedLoop(TypePlan plan)
    {
        public readonly TypePlan Plan = plan;

        /// <summary>The typed version is being emitted, not the ordinary one.</summary>
        public bool IsTyped = true;

        public readonly Dictionary<TypePlan.Variable, (LocalBuilder Value, LocalBuilder IsSet)> Locals = [];

        /// <summary>What both versions have to remember from one place to the next.</summary>
        public readonly Dictionary<(Node, string), LocalBuilder> Shared = [];

        /// <summary>Where the ordinary version has to go on.</summary>
        public readonly Dictionary<(Node, Spot), Label> Places = [];

        public readonly List<(Label From, Label To, (string Name, Scope Scope)[] Targets, LocalBuilder[] Values)> Exits = [];
    }

    enum Spot
    {
        Before,
        After,

        /// <summary>The call, for a loop with a block that cannot take the place of it.</summary>
        Call,
    }

    TypedLoop typed; // the one around the code being emitted
    Node place; // where the ordinary version goes on if a guess is wrong

    /// <summary>Emits a loop, and before it a typed version if that is worth it. Neither leaves anything on the stack.</summary>
    /// <param name="loop">A while or until, or the block of a call that has become a loop.</param>
    /// <param name="call">That call.</param>
    void Twice(Node loop, CallNode call, Action emit)
    {
        TypePlan plan = null;
        var plans = pieces?.TypePlans ?? C.TypePlans; // pieces have no variables that move to an Env later
        if (typed == null && CanBeTyped && !plans.TryGetValue(loop, out plan))
        {
            plan = TypePlan.For(C, loop, call, s, root, IsLocal);
            plans[loop] = plan = pieces == null || pieces.Keeps(loop, plan) ? plan : null;
        }
        if (plan == null)
        {
            WithArrays(loop, emit);
            return;
        }
        typed = new(plan);
        var variables = plan.Typed;
        Label ordinary = g.DefineLabel(),
            end = g.DefineLabel();
        int at = line;
        Enter(variables, ordinary);
        WithArrays(loop, emit);
        WriteBack(variables);
        g.Emit(Br, end);
        EmitExits(variables);
        g.MarkLabel(ordinary);
        line = 0;
        Mark(at);
        typed.IsTyped = false;
        emit();
        g.MarkLabel(end);
        if (typed.Places.Count > 0)
            throw new InvalidOperationException($"{typed.Places.First().Key} is not in the ordinary loop, line {loop.Line}");
        typed = null;
    }

    /// <summary>
    /// Not where a rescue or ensure of this method could see the variables: an error leaves the loop without writing them back.
    /// </summary>
    bool CanBeTyped =>
        (pieces == null || !A) && TypePlan.On && C.CanHaveLoops && !C.InPrelude && !s.Refined && cx.All(c => c.Loop || c.OfBranches);

    /// <summary>Null if its variables are not locals of this method, else whether those are, too, that closures share.</summary>
    bool? IsLocal(Scope t) => here.TryGetValue(t, out var h) ? h.Lazy : null;

    /// <summary>Loads the ordinary variable, which a typed one is not in an Env for.</summary>
    void LoadZone(TypePlan.Variable v)
    {
        if (pieces != null)
            LoadVariable(pieces.PlaceOf(v.Scope, v.Name));
        else
            L(Decl(v.Name, v.Scope));
    }

    /// <summary>Stores what is on the stack in it.</summary>
    void StoreZone(string name, Scope scope)
    {
        if (pieces == null)
        {
            St(Decl(name, scope));
            return;
        }
        var v = T();
        St(v);
        StoreVariable(pieces.PlaceOf(scope, name), v);
        Fr(v);
    }

    void Enter(TypePlan.Variable[] variables, Label ordinary)
    {
        R("OperatorsChanged");
        g.Emit(Brtrue, ordinary);
        // the variables may have moved to an Env
        foreach (var scope in variables.Where(v => v.Scope.F.ContainsKey(v.Name)).Select(v => v.Scope).Distinct())
            if (here.TryGetValue(scope, out var h))
            {
                L(h.Env);
                g.Emit(Brtrue, ordinary);
            }
        foreach (var v in variables)
        {
            var value = g.DeclareLocal(TypeFor(v.Type));
            LocalBuilder set = null;
            if (v.Late)
            {
                set = g.DeclareLocal(typeof(bool));
                I(0);
                St(set);
            }
            else
            {
                LoadZone(v);
                R(v.Type == Known.Integer ? "HoldsInteger" : "HoldsFloat");
                g.Emit(Brfalse, ordinary);
            }
            typed.Locals[v] = (value, set);
        }
        foreach (var v in variables.Where(v => !v.Late))
        {
            LoadZone(v);
            Unwrap(v.Type);
            St(typed.Locals[v].Value);
        }
    }

    void WriteBack(TypePlan.Variable[] variables)
    {
        foreach (var v in variables)
        {
            var (value, set) = typed.Locals[v];
            var no = g.DefineLabel();
            if (set != null)
            {
                L(set);
                g.Emit(Brfalse, no);
            }
            L(value);
            Wrap(v.Type);
            StoreZone(v.Name, v.Scope);
            g.MarkLabel(no);
        }
    }

    /// <summary>The ways from the typed version to the ordinary one. They share the code that writes the variables back.</summary>
    void EmitExits(TypePlan.Variable[] variables)
    {
        var exits = typed.Exits;
        if (exits.Count == 0)
            return;
        var which = g.DeclareLocal(typeof(int));
        var back = g.DefineLabel();
        for (int i = 0; i < exits.Count; i++)
        {
            g.MarkLabel(exits[i].From);
            I(i);
            St(which);
            g.Emit(Br, back);
        }
        g.MarkLabel(back);
        WriteBack(variables);
        var to = exits.Select(_ => g.DefineLabel()).ToArray();
        L(which);
        g.Emit(Switch, to);
        for (int i = 0; i < exits.Count; i++)
        {
            g.MarkLabel(to[i]); // the switch never falls through
            for (int j = 0; j < exits[i].Targets.Length; j++)
            {
                L(exits[i].Values[j]);
                StoreZone(exits[i].Targets[j].Name, exits[i].Targets[j].Scope);
            }
            g.Emit(Br, exits[i].To);
        }
    }

    /// <summary>A label for jumping to a place in the ordinary version.</summary>
    /// <param name="targets">Typed variables that get these values on the way.</param>
    Label Exit(Node n, Spot where = Spot.Before, (string, Scope)[] targets = null, LocalBuilder[] values = null)
    {
        if (!typed.Places.TryGetValue((n, where), out var to))
            typed.Places[(n, where)] = to = g.DefineLabel();
        var from = g.DefineLabel();
        typed.Exits.Add((from, to, targets ?? [], values ?? []));
        return from;
    }

    /// <summary>Marks such a place, if anything jumps there.</summary>
    void Arrive(Node n, Spot where = Spot.Before)
    {
        if (typed is { IsTyped: false } && n != null && typed.Places.Remove((n, where), out var label))
            g.MarkLabel(label);
    }

    /// <summary>A local that is the same one in both versions of a loop.</summary>
    LocalBuilder Shared(Node n, string what, Type type = null)
    {
        if (typed == null)
            return type == null ? T() : g.DeclareLocal(type);
        if (!typed.Shared.TryGetValue((n, what), out var l))
            typed.Shared[(n, what)] = l = g.DeclareLocal(type ?? V);
        return l;
    }

    void FreeShared(params LocalBuilder[] all)
    {
        if (typed == null)
            Fr(all);
    }

    /// <summary>The variable if the code being emitted keeps it as long or double, else null.</summary>
    TypePlan.Variable TypedVariable(string name, uint depth) =>
        typed is { IsTyped: true } t ? t.Plan.Find(name, depth, s) : null;

    static Type TypeFor(Known type) =>
        type switch
        {
            Known.Integer => typeof(long),
            Known.Float => typeof(double),
            Known.Boolean => typeof(bool),
            _ => V,
        };

    /// <summary>Makes an ordinary value of what is on the stack.</summary>
    void Wrap(Known type)
    {
        if (type == Known.Boolean)
            R("Bool");
        else if (type != Known.Any)
            g.Emit(Newobj, type == Known.Integer ? VL : VD);
    }

    void Unwrap(Known type) => R(type == Known.Integer ? "IntegerOf" : "FloatOf");

    /// <summary>Stores the long or double on the stack.</summary>
    void Set(TypePlan.Variable v)
    {
        var (value, set) = typed.Locals[v];
        St(value);
        if (set != null)
        {
            I(1);
            St(set);
        }
    }

    /// <summary>At the start of a block, whose own variables are nil again.</summary>
    void Unset(TypePlan.Variable v)
    {
        I(0);
        St(typed.Locals[v].IsSet);
    }

    // ---- values

    readonly Dictionary<Type, Stack<LocalBuilder>> spare = [];

    /// <summary>Moves what is on the stack to a local that is only used until the next place.</summary>
    LocalBuilder Keep(Known type)
    {
        var t = TypeFor(type);
        var l = t == V ? T() : spare.TryGetValue(t, out var unused) && unused.Count > 0 ? unused.Pop() : g.DeclareLocal(t);
        St(l);
        return l;
    }

    void Release(LocalBuilder l)
    {
        if (l.LocalType == V)
        {
            Fr(l);
            return;
        }
        if (!spare.TryGetValue(l.LocalType, out var unused))
            spare[l.LocalType] = unused = [];
        unused.Push(l);
    }

    /// <summary>Evaluates pure code. Leaves a long or double on the stack, as asked for.</summary>
    /// <param name="exactly">An Integer must not become a Float.</param>
    /// <param name="precisely">Nor must it if that would round it.</param>
    /// <param name="other">Instead of exactly: only this and the other operand must not both be an Integer.</param>
    void Plain(Node n, Known want, bool exactly, bool precisely = false, OtherOperand? other = null)
    {
        if (want == Known.Float && !precisely && FloatInSlot(TypePlan.Bare(n), exactly, other))
            return;
        if (NumberSeen(TypePlan.Bare(n), want, exactly, precisely, other))
            return;
        var got = Pure(n, want);
        if (got == want)
            return;
        if (got == Known.Integer)
        {
            if (precisely)
            {
                var i = Keep(got);
                CheckPrecise(() => L(i));
                L(i);
                Release(i);
            }
            g.Emit(Conv_R8);
            return;
        }
        NumberIn(Keep(Known.Any), want, exactly, precisely, other);
    }

    /// <summary>Makes a long or double of a value, see Plain, and releases it.</summary>
    void NumberIn(LocalBuilder v, Known want, bool exactly, bool precisely, OtherOperand? other)
    {
        if (other is { } either)
        {
            NumberOf(v, either);
            Release(v);
            return;
        }
        if (precisely && !exactly)
        {
            var fine = g.DefineLabel();
            L(v);
            R("HoldsFloat");
            g.Emit(Brtrue, fine);
            CheckPrecise(() =>
            {
                L(v);
                R("IntegerOf");
            });
            g.MarkLabel(fine);
        }
        L(v);
        R(want == Known.Integer ? "HoldsInteger" : exactly ? "HoldsFloat" : "HoldsNumber");
        g.Emit(Brfalse, Exit(place));
        L(v);
        Unwrap(want);
        Release(v);
    }

    /// <param name="Integer">Is set to 1 if the first operand is an Integer.</param>
    /// <param name="IsSecond">Whether this is the second.</param>
    readonly record struct OtherOperand(LocalBuilder Integer, bool IsSecond);

    /// <summary>Makes a double of a Float or Integer. Leaves if both operands are Integers, whose result would be another.</summary>
    void NumberOf(LocalBuilder v, OtherOperand other)
    {
        var isFloat = g.DefineLabel();
        L(v);
        R("HoldsFloat");
        g.Emit(Brtrue, isFloat);
        L(v);
        R("HoldsNumber");
        g.Emit(Brfalse, Exit(place));
        if (other.IsSecond)
        {
            L(other.Integer);
            g.Emit(Brtrue, Exit(place));
        }
        else
        {
            I(1);
            St(other.Integer);
        }
        g.MarkLabel(isFloat);
        L(v);
        R("FloatOf");
    }

    /// <summary>Leaves if an Integer is so large that a double may not be exact.</summary>
    void CheckPrecise(Action load)
    {
        load();
        LoadLong(Precise);
        g.Emit(Add);
        LoadLong(2 * Precise);
        g.Emit(Bgt_Un, Exit(place));
    }

    const long Precise = 1L << 53;

    /// <summary>A literal of which no other number has the same double.</summary>
    static bool IsPreciseLiteral(Node n) =>
        TypePlan.Bare(n) switch
        {
            IntegerNode x => BigInteger.Abs(x.value) < Precise,
            FloatNode x => Math.Abs(x.value) < Precise,
            _ => false,
        };

    /// <summary>Evaluates pure code, see TypePlan.IsPure. Leaves a value of the type that it returns on the stack.</summary>
    Known Pure(Node n, Known hint = Known.Any)
    {
        n = TypePlan.Bare(n);
        switch (n)
        {
            case IntegerNode x:
                LoadLong((long)x.value);
                return Known.Integer;
            case FloatNode x:
                g.Emit(Ldc_R8, x.value);
                return Known.Float;
            case LocalVariableReadNode x when TypedVariable(x.name, x.depth) is { } v:
                L(typed.Locals[v].Value);
                return v.Type;
            case ItLocalVariableReadNode when TypedVariable("it", 0) is { } v:
                L(typed.Locals[v].Value);
                return v.Type;
        }
        if (C.ReadsOf(n) is { } owner)
        {
            var (r, i) = SlotOf((CallNode)n, owner);
            L(r);
            L(i);
            R("ReadSlot");
            Release(i);
            Release(r);
            return Known.Any;
        }
        if (Attributes.SquareRoot(n) is { } square)
            return SquareRoot((CallNode)n, square);
        if (TypePlan.Negated(n) is { } positive)
            return Negative(positive);
        if (TypePlan.Binary(n) is not var (left, op, right))
        {
            E(n);
            return Known.Any;
        }
        Mark(n is CallNode { MsgLine: not 0 } c ? c.MsgLine : n.Line);
        int outer = g.Node;
        g.Node = n.Id;
        if (op == "[]")
        {
            Element(left, right);
            g.Node = outer;
            return Known.Any;
        }
        var plan = typed.Plan;
        var result = plan.TypeOf(n, s, hint);
        var type = plan.OperandsOf(left, right, s, result);
        // if both are guesses, Integers would give an Integer
        bool exactly = plan.TypeOf(left, s) == Known.Any && plan.TypeOf(right, s) == Known.Any;
        // Ruby compares an Integer and a Float exactly
        bool precisely = result == Known.Boolean && type == Known.Float && !IsPreciseLiteral(left) && !IsPreciseLiteral(right);
        LocalBuilder integer = null;
        if (exactly && !precisely && type == Known.Float)
        {
            integer = Spare(typeof(int));
            I(0);
            St(integer);
        }
        Plain(left, type, exactly, precisely, integer != null ? new(integer, false) : null);
        var a = Keep(type);
        Plain(right, type, exactly, precisely, integer != null ? new(integer, true) : null);
        var b = Keep(type);
        if (integer != null)
            Release(integer);
        if (result == Known.Integer && op is "+" or "-" or "*" or "/" or "%" or ">>")
        {
            L(a);
            L(b);
            R(op switch { "+" => "AddFits", "-" => "SubtractFits", "*" => "MultiplyFits", ">>" => "ShiftFits", _ => "DivideFits" });
            g.Emit(Brfalse, Exit(place));
        }
        L(a);
        L(b);
        Operate(op, type);
        g.Node = outer;
        Release(b);
        Release(a);
        return result;
    }

    Known Negative(Node n)
    {
        var type = typed.Plan.TypeOf(n, s);
        Plain(n, type, false);
        if (type == Known.Float)
        {
            g.Emit(Neg);
            return type;
        }
        var x = Keep(type);
        LoadLong(0);
        L(x);
        R("SubtractFits");
        g.Emit(Brfalse, Exit(place));
        L(x);
        g.Emit(Neg);
        Release(x);
        return type;
    }

    /// <summary>a[i] for an Array.</summary>
    void Element(Node array, Node index)
    {
        if (SeenBefore(array, index) is { } seen)
        {
            ElementSeen(array, index, seen);
            return;
        }
        Wrap(Pure(array));
        var a = Keep(Known.Any);
        Plain(index, Known.Integer, true);
        Wrap(Known.Integer);
        var i = Keep(Known.Any);
        L(a);
        R("IsArrIn");
        g.Emit(Brfalse, Exit(place));
        L(a);
        L(i);
        R("ArefFix");
        Release(i);
        Release(a);
    }

    void Operate(string op, Known type)
    {
        void Not()
        {
            I(0);
            g.Emit(Ceq);
        }
        bool f = type == Known.Float;
        switch (op)
        {
            case "+":
                g.Emit(Add);
                break;
            case "-":
                g.Emit(Sub);
                break;
            case "*":
                g.Emit(Mul);
                break;
            case "/" when f:
                g.Emit(Div);
                break;
            case "/":
                R("DivideIntegers");
                break;
            case "%":
                R("ModuloIntegers");
                break;
            case "&":
                g.Emit(And);
                break;
            case "|":
                g.Emit(Or);
                break;
            case "^":
                g.Emit(Xor);
                break;
            case ">>":
                g.Emit(Conv_I4);
                g.Emit(Shr);
                break;
            case "<":
                g.Emit(Clt);
                break;
            case ">":
                g.Emit(Cgt);
                break;
            case "==":
                g.Emit(Ceq);
                break;
            case "!=":
                g.Emit(Ceq);
                Not();
                break;
            // the opposite, which for Floats has to be true if one is NaN
            case "<=":
                g.Emit(f ? Cgt_Un : Cgt);
                Not();
                break;
            case ">=":
                g.Emit(f ? Clt_Un : Clt);
                Not();
                break;
            default:
                throw new InvalidOperationException(op);
        }
    }

    // ---- places in the typed version

    /// <summary>Begins code that only does what it should if the operators are Boule's own.</summary>
    void Begins(Node n)
    {
        place = n;
        if (!typed.Plan.RunsOthers)
            return;
        R("OperatorsChanged");
        g.Emit(Brtrue, Exit(n));
    }

    /// <summary>A statement of the typed version. False if it is like in the ordinary one.</summary>
    bool TypedStatement(Node n)
    {
        if (!typed.Plan.IsPlace(n))
            return false;
        if (n is MultiWriteNode multi && TypePlan.Parallel(multi) is var (targets, values))
            return TypedAssignment(n, targets, values);
        if (C.ChangeOf(n) is { } change)
            return TypedChange(n, change);
        if (TypePlan.StoreOf(n) is not { } store)
            return false;
        var variables = store.Targets.Select(t => TypedVariable(t.Name, t.Depth)).ToArray();
        var wanted = variables.FirstOrDefault(v => v != null)?.Type ?? Known.Any;
        if (typed.Plan.IsPure(store.Value, s, wanted) && (wanted != Known.Any || TypePlan.Bare(store.Value) is CallNode))
        {
            Begins(n);
            var type = Pure(store.Value, wanted);
            var value = Keep(type);
            if (type != wanted && wanted != Known.Any)
                Check(value, wanted, Exit(n));
            Assign(store.Targets, variables, value, type);
            Release(value);
            return true;
        }
        if (wanted == Known.Any)
            return false;
        E(store.Value);
        var got = Shared(n, "value");
        St(got);
        AssignChecked(n, store.Targets, variables, [.. store.Targets.Select(_ => got)]);
        return true;
    }

    /// <summary>Assigns values that cannot be computed again, so if one has the wrong type, the ordinary version goes on after the statement.</summary>
    void AssignChecked(Node n, (string Name, uint Depth)[] targets, TypePlan.Variable[] variables, LocalBuilder[] values)
    {
        // what is not typed comes first, for the way out only assigns the others
        var all = targets.Zip(variables, values).ToArray();
        foreach (var (target, v, value) in all)
            if (v == null)
                StL(target.Name, target.Depth, value);
        var plain = all.Where(x => x.Second != null).ToArray();
        if (plain.Length == 0)
            return;
        var exit = Exit(n, Spot.After, [.. plain.Select(x => (x.First.Name, At(x.First.Depth)))], [.. plain.Select(x => x.Third)]);
        foreach (var (_, v, value) in plain)
            Check(value, v.Type, exit);
        foreach (var (_, v, value) in plain)
        {
            L(value);
            Unwrap(v.Type);
            Set(v);
        }
    }

    /// <summary>Leaves if a value is not of this type.</summary>
    void Check(LocalBuilder value, Known type, Label exit)
    {
        L(value);
        R(type == Known.Integer ? "HoldsInteger" : "HoldsFloat");
        g.Emit(Brfalse, exit);
    }

    void Assign((string Name, uint Depth)[] targets, TypePlan.Variable[] variables, LocalBuilder value, Known type)
    {
        for (int i = 0; i < targets.Length; i++)
        {
            L(value);
            if (variables[i] is { } v)
            {
                if (type == Known.Any)
                    Unwrap(v.Type);
                Set(v);
                continue;
            }
            Wrap(type);
            var t = Keep(Known.Any);
            StL(targets[i].Name, targets[i].Depth, t);
            Release(t);
        }
    }

    /// <summary>a, b = x, y</summary>
    bool TypedAssignment(Node n, (string Name, uint Depth)[] targets, Node[] values)
    {
        var variables = targets.Select(t => TypedVariable(t.Name, t.Depth)).ToArray();
        if (variables.All(v => v == null))
            return false;
        if (!values.Zip(variables).All(x => typed.Plan.IsPure(x.First, s, x.Second?.Type ?? Known.Any)))
        {
            var all = values
                .Select(
                    (x, i) =>
                    {
                        E(x);
                        var value = Shared(n, "value" + i);
                        St(value);
                        return value;
                    }
                )
                .ToArray();
            AssignChecked(n, targets, variables, all);
            return true;
        }
        Begins(n);
        var kept = values
            .Zip(variables)
            .Select(x =>
            {
                var type = Pure(x.First, x.Second?.Type ?? Known.Any);
                var value = Keep(type);
                if (x.Second != null && type != x.Second.Type)
                    Check(value, x.Second.Type, Exit(n));
                return (Value: value, Type: type);
            })
            .ToArray();
        for (int i = 0; i < targets.Length; i++)
            Assign([targets[i]], [variables[i]], kept[i].Value, kept[i].Type);
        foreach (var (value, _) in kept)
            Release(value);
        return true;
    }

    /// <summary>A condition of the typed version. False if it is like in the ordinary one.</summary>
    bool TypedCondition(Node n, Label no)
    {
        if (!typed.Plan.IsPlace(n) || typed.Plan.TypeOf(n, s) != Known.Boolean || !typed.Plan.IsPure(n, s))
            return false;
        Begins(n);
        Pure(n);
        g.Emit(Brfalse, no);
        return true;
    }
}
