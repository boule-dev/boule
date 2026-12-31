using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>What is known about a value before the code runs. Any means that only the value itself can tell.</summary>
enum Known
{
    Any,
    Integer,
    Float,
    Boolean,
}

/// <summary>
/// Decides which variables a loop can keep as a plain long or double, and which arithmetic it can do on them directly. The types are guesses:
/// the code checks each value that it does not make itself. See "Typed loops" in docs/architecture.md.
/// </summary>
sealed partial class TypePlan
{
    static readonly string option = Environment.GetEnvironmentVariable("BOULE_TYPES");

    /// <summary>For comparing with the ordinary variables: BOULE_TYPES=0 turns all of this off.</summary>
    public static readonly bool On = option != "0";

    /// <summary>For tests: BOULE_TYPES=all does it also where it does not pay.</summary>
    static readonly bool always = option == "all";

    // Such a loop is compiled twice, which only pays if there is something to gain in each round. If the time goes into calls, it even loses:
    // the JIT optimises less in a larger method.
    const int LeastOperations = 2;

    public sealed class Variable(Scope scope, string name)
    {
        public Scope Scope => scope;
        public string Name => name;
        public Known Type;

        /// <summary>Its value before the loop is never read, so it does not matter whether that has the right type.</summary>
        public bool Late;

        public bool IsTyped => !general && Type is Known.Integer or Known.Float;

        internal bool general; // has to stay a Value
        internal bool guess; // used together with a Float, and what is assigned to it could be one
        internal Known? literal; // the type of the literals assigned to it, Any if they differ
        internal readonly List<(Node Value, Scope Scope)> writes = [];
    }

    /// <summary>Assignments of one value to local variables: a = v, a = b = v, a += v.</summary>
    public readonly record struct Store((string Name, uint Depth)[] Targets, Node Value);

    readonly Compiler compiler;
    readonly Dictionary<(Scope, string), Variable> variables = [];
    readonly HashSet<Node> places = [];
    readonly HashSet<Scope> inside = [];
    readonly List<Variable[]> chains = [];
    readonly List<(Node Code, Scope Scope, Round In)> others = []; // might run any code
    readonly List<(Node Code, Scope Scope, Func<Known> Want)> values = []; // where arithmetic can be done directly
    readonly List<(SlotChange Change, Scope Scope, Round In)> changes = [];
    HashSet<Variable> assigned = []; // whatever the code before this has assigned in any case
    bool closures;

    /// <summary>Those that the loop keeps as long or double.</summary>
    public Variable[] Typed => [.. variables.Values.Where(v => v.IsTyped)];

    /// <summary>
    /// Whether the two versions of the loop can meet before this node: it is a statement or a condition, so nothing is on the stack, and all that
    /// the code around it has to remember is in shared locals.
    /// </summary>
    public bool IsPlace(Node n) => places.Contains(n);

    /// <summary>The loop runs code that could redefine an operator.</summary>
    public bool RunsOthers { get; private set; }

    /// <summary>How many operations it does directly.</summary>
    public int Direct { get; private set; }

    TypePlan(Compiler compiler) => this.compiler = compiler;

    /// <summary>Null if there is nothing to gain.</summary>
    /// <param name="loop">A while or until, or the block of a call that becomes a loop.</param>
    /// <param name="call">That call.</param>
    /// <param name="scope">What the loop is in.</param>
    /// <param name="method">The method or block whose code this becomes part of.</param>
    /// <param name="isLocal">Whether the variables of a scope around the loop are locals of the method, also if a block shares them.</param>
    public static TypePlan For(Compiler compiler, Node loop, CallNode call, Scope scope, Scope method, Func<Scope, bool?> isLocal)
    {
        if (!always && Arithmetic(loop) < LeastOperations)
            return null;
        var plan = new TypePlan(compiler);
        if (call != null)
            plan.Block(loop, call, scope);
        else
            plan.Statement(loop, scope);
        foreach (var v in plan.variables.Values)
            if (!plan.inside.Contains(v.Scope))
                v.general |= isLocal(v.Scope) is not { } shared || v.Scope.F.ContainsKey(v.Name) && (plan.closures || !shared);
            else // nil in each round until it is assigned
                v.general |= !v.Late || v.Scope.F.ContainsKey(v.Name) && plan.closures;
        plan.Literals(method.N as Node, method);
        if (!plan.Infer())
            return null;
        HashSet<Node> direct = [];
        int operations = 0;
        foreach (var v in plan.values)
        {
            var want = v.Want();
            bool pure = want != Known.Any && plan.IsPure(v.Code, v.Scope, want);
            if (pure)
                AddAll(v.Code);
            operations += plan.Operations(v.Code, v.Scope, pure);
        }
        int calls = 0;
        foreach (var (c, at, round) in plan.changes)
            if (plan.IsDirect(c, at))
            {
                AddAll(c.Value);
                operations += plan.Operations(c.Value, at, true) + (c.Operator != null ? 1 : 0);
            }
            else
            {
                round?.RunsOthers();
                if (c.Receiver != null)
                    calls++;
            }
        foreach (var o in plan.others)
            if (!direct.Contains(o.Code) && !plan.IsPure(o.Code, o.Scope))
            {
                o.In?.RunsOthers();
                calls++;
            }
        void AddAll(Node n)
        {
            direct.Add(n);
            n.Kids(AddAll);
        }
        plan.RunsOthers = calls > 0;
        plan.Direct = operations;
        return plan.Typed.Length > 0 && (always || operations >= Math.Max(LeastOperations, calls)) ? plan : null;
    }

    // ---- what is in the loop

    Variable Of(string name, uint depth, Scope s)
    {
        var at = Compiler.VariablesAt(s, depth);
        if (!variables.TryGetValue((at, name), out var v))
            variables[(at, name)] = v = new(at, name) { Late = true, general = compiler.Temporaries.Has(at, name) };
        return v;
    }

    void Read(Variable v) => v.Late &= assigned.Contains(v);

    /// <summary>Code that may not run, or not to its end.</summary>
    void Perhaps(Action code)
    {
        var before = assigned;
        assigned = [.. before];
        code();
        assigned = before;
    }

    void Either(Node a, Node b, Scope s)
    {
        var before = assigned;
        assigned = [.. before];
        Statement(a, s);
        var after = assigned;
        assigned = [.. before];
        Statement(b, s);
        assigned.IntersectWith(after);
    }

    /// <summary>Code whose value nobody uses, in a place where the two versions can meet.</summary>
    void Statement(Node n, Scope s)
    {
        if (n == null)
            return;
        places.Add(n);
        switch (n)
        {
            case StatementsNode x:
                foreach (var one in x.body)
                    Statement(one, s);
                return;
            case ParenthesesNode { body: { } x }:
                Statement(x, s);
                return;
            case BeginNode x when IsPlain(x):
                Statement(x.statements, s);
                return;
            case ElseNode x:
                Statement(x.statements, s);
                return;
            case IfNode x:
                Condition(x.predicate, s);
                Either(x.statements, x.subsequent, s);
                return;
            case UnlessNode x:
                Condition(x.predicate, s);
                Either(x.statements, x.else_clause, s);
                return;
            case WhileNode x:
                InRounds(x, () => While(x.predicate, x.statements, (x.Flags & LoopFlags.BEGIN_MODIFIER) != 0, s));
                return;
            case UntilNode x:
                InRounds(x, () => While(x.predicate, x.statements, (x.Flags & LoopFlags.BEGIN_MODIFIER) != 0, s));
                return;
            case CallNode { block: BlockNode b } x when compiler.Plan.Expands(b) && compiler.Plan.IsLoop(b) && !LoopPlan.TakesHash(x):
                Expression(x.receiver, s);
                Expression(x.arguments, s);
                others.Add((x, s, round)); // looks for the method
                places.Add(b);
                Perhaps(() => Block(b, x, s));
                return;
            case ForNode x when compiler.Plan.Expands(x) && !LoopPlan.TakesHash(CallOf(x)):
                Expression(x.collection, s);
                others.Add((x, s, round));
                Perhaps(() => Block(x, CallOf(x), s));
                return;
            case MultiWriteNode x when Parallel(x) is var (targets, elements):
                foreach (var e in elements)
                {
                    Expression(e, s);
                }
                for (int i = 0; i < elements.Length; i++)
                    values.Add((elements[i], s, WantedBy([targets[i]], s)));
                for (int i = 0; i < elements.Length; i++)
                    Write(targets[i], elements[i], s);
                return;
        }
        if (compiler.ChangeOf(n) is { } change)
        {
            Expression(change.Receiver, s);
            Expression(change.Value, s);
            changes.Add((change, s, round));
            round?.ChangesSlots();
            return;
        }
        if (StoreOf(n) is not { } store)
        {
            Expression(n, s);
            return;
        }
        Expression(store.Value, s);
        values.Add((store.Value, s, WantedBy(store.Targets, s)));
        foreach (var t in store.Targets)
            Write(t, store.Value, s);
        if (store.Targets.Length > 1)
            chains.Add([.. store.Targets.Select(t => Of(t.Name, t.Depth, s))]);
    }

    Func<Known> WantedBy((string Name, uint Depth)[] targets, Scope s)
    {
        var all = targets.Select(t => Of(t.Name, t.Depth, s)).ToArray();
        return () => all.FirstOrDefault(v => v.IsTyped)?.Type ?? Known.Any;
    }

    /// <summary>Whether an assignment to a slot can be done on a plain double: its value is a Float, and there is no other code to run.</summary>
    public bool IsDirect(SlotChange c, Scope s) =>
        (c.Receiver == null || IsPure(c.Receiver, s)) && TypeOf(c.Value, s) == Known.Float && IsPure(c.Value, s, Known.Float);

    void Write((string Name, uint Depth) target, Node value, Scope s)
    {
        var v = Of(target.Name, target.Depth, s);
        v.writes.Add((value, s));
        assigned.Add(v);
        round?.Assigns(v);
    }

    void While(Node condition, Node body, bool bodyFirst, Scope s)
    {
        if (bodyFirst) // next leads to the condition
            Perhaps(() => Statement(body, s));
        Condition(condition, s);
        if (!bodyFirst)
            Perhaps(() => Statement(body, s));
    }

    void Condition(Node n, Scope s)
    {
        n = Bare(n);
        switch (n)
        {
            case AndNode x:
                Condition(x.left, s);
                Perhaps(() => Condition(x.right, s));
                return;
            case OrNode x:
                Condition(x.left, s);
                Perhaps(() => Condition(x.right, s));
                return;
            case CallNode { name: "!", receiver: { } x, arguments: null, block: null }:
                Condition(x, s);
                return;
        }
        places.Add(n);
        values.Add((n, s, () => Known.Any));
        Expression(n, s);
    }

    void Block(Node block, CallNode call, Scope s) => InRounds(block, () => Rounds(block, call, s));

    void Rounds(Node block, CallNode call, Scope s)
    {
        var own = compiler.Sc[block];
        inside.Add(own);
        bool integers = GoesOverIntegers(call);
        if (block is ForNode { index: var index, statements: var body })
        {
            if (index is LocalVariableTargetNode t && integers)
            {
                var v = Of(t.name, t.depth, own);
                v.writes.Add((null, own));
                assigned.Add(v);
                round.Assigns(v);
            }
            else
                Expression(index, own);
        }
        else
        {
            var shape = LoopPlan.Parameters(block);
            body = ((BlockNode)block).body;
            bool counts = RT.LoopMethods[call.name] == LoopKind.EachWithIndex;
            foreach (var o in shape.Optionals)
                Expression(o.value, own);
            foreach (var name in LoopPlan.Names(shape))
            {
                var v = Of(name, 0, own);
                assigned.Add(v);
                int i = Enumerable.Range(0, shape.Required.Length).FirstOrDefault(i => shape.NameOf(i) == name, -1);
                if (i == 0 && integers && (!shape.TakesApart || counts) || i == 1 && counts)
                    v.writes.Add((null, own));
                else
                    v.general = true;
                round.Assigns(v);
            }
        }
        if (IsUsed(RT.LoopMethods[call.name]))
        {
            // the statements before the last one
            var all = (body as StatementsNode)?.body ?? [];
            foreach (var n in all.SkipLast(1))
                Statement(n, own);
            Expression(all.LastOrDefault() ?? body, own);
        }
        else
            Statement(body, own);
    }

    /// <summary>Code that has to have ordinary values. It reads typed variables, but cannot assign them.</summary>
    void Expression(Node n, Scope s)
    {
        switch (n)
        {
            case null:
                return;
            case LocalVariableReadNode x:
                Read(Of(x.name, x.depth, s));
                return;
            case ItLocalVariableReadNode:
                Read(Of("it", 0, s));
                return;
            case LocalVariableTargetNode x:
                General(x.name, x.depth, s);
                return;
            case LocalVariableWriteNode x:
                General(x.name, x.depth, s);
                break;
            case LocalVariableOperatorWriteNode x:
                General(x.name, x.depth, s);
                break;
            case LocalVariableOrWriteNode x:
                General(x.name, x.depth, s);
                break;
            case LocalVariableAndWriteNode x:
                General(x.name, x.depth, s);
                break;
            case BlockNode or ForNode or LambdaNode:
                closures = true;
                others.Add((n, s, round));
                Closure(n, s);
                return;
            case DefNode or ClassNode or ModuleNode or SingletonClassNode:
                others.Add((n, s, round));
                return;
            case InstanceVariableWriteNode:
                round?.ChangesSlots();
                break;
            case CallNode when Binary(n) is var (array, op, _) && op == "[]":
                round?.Elements.Add((Bare(array), n, s));
                break;
        }
        // whatever is not known to be harmless could run other code
        if (n is not (StatementsNode or ParenthesesNode or ArgumentsNode or IfNode or UnlessNode or ElseNode or AndNode or OrNode
            or BreakNode or NextNode or RedoNode or ReturnNode or NilNode or TrueNode or FalseNode or SelfNode or IntegerNode or FloatNode
            or StringNode or SymbolNode or InstanceVariableReadNode or InstanceVariableWriteNode or ArrayNode
            or LocalVariableWriteNode or LocalVariableOrWriteNode or LocalVariableAndWriteNode))
            others.Add((n, s, round));
        n.Kids(k => Expression(k, s));
    }

    void General(string name, uint depth, Scope s)
    {
        var v = Of(name, depth, s);
        v.general = true;
        round?.Assigns(v);
    }

    /// <summary>A block that stays one. Its variables, and those of the code around it that it uses, live in an Env.</summary>
    void Closure(Node n, Scope s)
    {
        if (n is BlockNode or ForNode or LambdaNode && !compiler.Sc.TryGetValue(n, out s))
            return;
        switch (n)
        {
            case DefNode or ClassNode or ModuleNode or SingletonClassNode:
                return;
            case LocalVariableTargetNode x:
                General(x.name, x.depth, s);
                break;
            case LocalVariableReadNode x:
                General(x.name, x.depth, s);
                break;
            case LocalVariableWriteNode x:
                General(x.name, x.depth, s);
                break;
            case LocalVariableOperatorWriteNode x:
                General(x.name, x.depth, s);
                break;
            case LocalVariableOrWriteNode x:
                General(x.name, x.depth, s);
                break;
            case LocalVariableAndWriteNode x:
                General(x.name, x.depth, s);
                break;
        }
        n.Kids(k => Closure(k, s));
    }

    // ---- types

    /// <summary>Literals that the method assigns to a variable, anywhere, are a hint.</summary>
    void Literals(Node n, Scope s)
    {
        if (n is null or ClassNode or ModuleNode or SingletonClassNode || n is DefNode && s.N != n)
            return;
        if (n is BlockNode or ForNode or LambdaNode && !compiler.Sc.TryGetValue(n, out s))
            return;
        if (n is LocalVariableWriteNode && StoreOf(n) is var (targets, value) && TypeOfLiteral(value) is { } type)
            Hint(targets, type);
        if (n is MultiWriteNode m && Parallel(m) is var (lefts, elements))
            for (int i = 0; i < elements.Length; i++)
                if (TypeOfLiteral(elements[i]) is { } one)
                    Hint([lefts[i]], one);
        n.Kids(k => Literals(k, s));

        void Hint((string Name, uint Depth)[] to, Known type)
        {
            foreach (var t in to)
                if (variables.TryGetValue((Compiler.VariablesAt(s, t.Depth), t.Name), out var v))
                    v.literal = v.literal is { } other && other != type ? Known.Any : type;
        }
    }

    static Known? TypeOfLiteral(Node n) =>
        Bare(n) switch
        {
            IntegerNode => Known.Integer,
            FloatNode => Known.Float,
            _ => null,
        };

    /// <summary>Finds types that agree with all assignments. False if they do not settle.</summary>
    bool Infer()
    {
        foreach (var v in variables.Values)
            v.Type = v.literal ?? Known.Any;
        for (int round = 0; round < 10; round++)
        {
            bool changed = GuessFloats();
            foreach (var v in variables.Values.Where(v => !v.general))
            {
                Known? type = null;
                foreach (var (value, s) in v.writes)
                {
                    var one = value == null ? Known.Integer : TypeOf(value, s);
                    if (one == Known.Any)
                        continue; // the code checks it
                    if (one == Known.Boolean || type != null && type != one)
                        v.general = true;
                    type = one;
                }
                var now = v.general ? Known.Any : type ?? v.literal ?? (v.guess ? Known.Float : Known.Any);
                changed |= now != v.Type;
                v.Type = now;
            }
            // a = b = v checks v only once
            foreach (var chain in chains)
                if (chain.Where(v => v.IsTyped).Select(v => v.Type).Distinct().Count() > 1)
                    foreach (var v in chain)
                        (v.general, v.Type, changed) = (true, Known.Any, true);
            if (!changed)
                return true;
        }
        return false;
    }

    /// <summary>
    /// A variable that gets the difference of two attributes, say, is taken to be a Float if it is used with one. Not one that comes from outside
    /// of the loop or out of an Array: a loop that is wrong about it would lose more than there is to gain.
    /// </summary>
    bool GuessFloats()
    {
        bool changed = false;
        foreach (var (code, s, _) in values)
            Look(code, s);
        foreach (var (c, s, _) in changes)
            Look(c.Value, s);
        return changed;

        void Look(Node n, Scope s)
        {
            n = Bare(n);
            if (n is BlockNode or ForNode or LambdaNode or DefNode or ClassNode or ModuleNode or SingletonClassNode)
                return; // has a scope of its own
            if (Attributes.SquareRoot(n) is { } x)
                Take(x, s);
            if (Binary(n) is var (left, op, right) && op is "+" or "-" or "*" or "/" && TypeOf(n, s) == Known.Float)
            {
                Take(left, s);
                Take(right, s);
            }
            n.Kids(k => Look(k, s));
        }

        void Take(Node n, Scope s)
        {
            n = Bare(n);
            if (n is LocalVariableReadNode x && Of(x.name, x.depth, s) is { general: false, guess: false, Type: Known.Any, literal: null, writes.Count: > 0 } v
                && v.writes.All(w => w.Value != null && ReadsSlots(w.Value) && IsPure(w.Value, w.Scope, Known.Float)))
                v.guess = changed = true;
            else if (Binary(n) is var (left, op, right) && op is "+" or "-" or "*" or "/" && TypeOf(n, s) == Known.Any)
            {
                Take(left, s);
                Take(right, s);
            }
        }
    }

    /// <summary>Arithmetic on attributes, instance variables and other such variables.</summary>
    bool ReadsSlots(Node n) =>
        Bare(n) switch
        {
            InstanceVariableReadNode or LocalVariableReadNode or FloatNode => true,
            var x when compiler.ReadsOf(x) != null || Attributes.SquareRoot(x) != null => true,
            var x => Binary(x) is var (left, op, right) && op is "+" or "-" or "*" or "/" && ReadsSlots(left) && ReadsSlots(right),
        };

    /// <param name="hint">What an operation with nothing known about its operands is taken to give.</param>
    public Known TypeOf(Node n, Scope s, Known hint = Known.Any)
    {
        n = Bare(n);
        switch (n)
        {
            case IntegerNode x:
                return x.value >= long.MinValue && x.value <= long.MaxValue ? Known.Integer : Known.Any;
            case FloatNode:
                return Known.Float;
            case LocalVariableReadNode x:
                return Find(x.name, x.depth, s)?.Type ?? Known.Any;
            case ItLocalVariableReadNode:
                return Find("it", 0, s)?.Type ?? Known.Any;
        }
        if (Attributes.SquareRoot(n) != null)
            return Known.Float;
        if (Negated(n) is { } positive)
            return TypeOf(positive, s) is Known.Integer or Known.Float ? TypeOf(positive, s) : Known.Any;
        if (Binary(n) is not var (left, op, right) || op == "[]")
            return Known.Any;
        Known a = TypeOf(left, s),
            b = TypeOf(right, s);
        if (a == Known.Boolean || b == Known.Boolean)
            return Known.Any;
        bool compares = IsComparison(op);
        if (a == Known.Any && b == Known.Any)
        {
            bool guess = hint is Known.Integer or Known.Float && op is "+" or "-" or "*";
            return guess && IsPure(left, s, hint) && IsPure(right, s, hint) ? hint : Known.Any;
        }
        if (compares)
            return Known.Boolean;
        if (a == Known.Float || b == Known.Float)
            return op is "+" or "-" or "*" or "/" ? Known.Float : Known.Any;
        return op is "+" or "-" or "*" or "/" or "%" or "&" or "|" or "^" or ">>" ? Known.Integer : Known.Any;
    }

    /// <summary>The variable if it is typed, else null.</summary>
    public Variable Find(string name, uint depth, Scope s) =>
        variables.TryGetValue((Compiler.VariablesAt(s, depth), name), out var v) && v.IsTyped ? v : null;

    /// <summary>
    /// Whether evaluating it has no effect but its value, so it can be done again. This holds as long as all guesses in it are right.
    /// </summary>
    public bool IsPure(Node n, Scope s, Known hint = Known.Any)
    {
        n = Bare(n);
        if (n is IntegerNode)
            return TypeOf(n, s) == Known.Integer;
        if (IsReadOnly(n))
            return true;
        if (compiler.ReadsOf(n) is { } r)
            return IsPure(r, s);
        if (Attributes.SquareRoot(n) is { } root)
            return IsPure(root, s, Known.Float);
        if (Negated(n) is { } positive)
            return TypeOf(n, s) != Known.Any && IsPure(positive, s);
        if (Binary(n) is not var (left, op, right))
            return false;
        if (op == "[]")
            return IsPure(left, s) && IsPure(right, s) && TypeOf(right, s) is Known.Any or Known.Integer;
        var type = TypeOf(n, s, hint);
        var operands = OperandsOf(left, right, s, type);
        return type != Known.Any && IsPure(left, s, operands) && IsPure(right, s, operands);
    }

    /// <summary>What the operands of an operation are taken to be if nothing is known about them.</summary>
    public Known OperandsOf(Node left, Node right, Scope s, Known result)
    {
        if (result is Known.Integer or Known.Float)
            return result;
        Known a = TypeOf(left, s),
            b = TypeOf(right, s);
        return a == Known.Float || b == Known.Float ? Known.Float
            : a == Known.Integer || b == Known.Integer ? Known.Integer
            : Known.Any;
    }

    /// <summary>How many operations it has that can be done on plain numbers, or on an Array with such an index.</summary>
    int Operations(Node n, Scope s, bool pure = false)
    {
        n = Bare(n);
        if (n is null or BlockNode or ForNode or LambdaNode or DefNode or ClassNode or ModuleNode or SingletonClassNode)
            return 0;
        pure |= Binary(n) is var (_, op, _) && IsPure(n, s) && (op != "[]" || TypeOf(n, s) != Known.Any);
        int all = pure && Binary(n) != null ? 1 : 0;
        n.Kids(k => all += Operations(k, s, pure));
        return all;
    }

    // ---- syntax

    /// <summary>How many calls there are that could be such operations. This is quick to find out.</summary>
    static int Arithmetic(Node n)
    {
        int all = n is LocalVariableOperatorWriteNode || n is CallNode { name: var name } && !char.IsAsciiLetter(name[0]) ? 1 : 0;
        n.Kids(k => all += Arithmetic(k));
        return all;
    }

    public static bool IsPlain(BeginNode x) => x is { rescue_clause: null, else_clause: null, ensure_clause: null };

    /// <summary>The value of the block matters.</summary>
    public static bool IsUsed(LoopKind kind) =>
        kind is not (LoopKind.Each or LoopKind.Times or LoopKind.Upto or LoopKind.EachWithIndex or LoopKind.EachIndex
            or LoopKind.EachPair or LoopKind.EachKey or LoopKind.EachValue or LoopKind.EachWithObject
            or LoopKind.Entries);

    /// <summary>If the call becomes a loop, the first parameter of the block is an Integer.</summary>
    public static bool GoesOverIntegers(CallNode call) =>
        RT.LoopMethods[call.name] is LoopKind.Times or LoopKind.Upto or LoopKind.EachIndex || IsRange(call.receiver) && RT.LoopMethods[call.name] != LoopKind.Inject;

    /// <summary>A literal, so not an Array.</summary>
    public static bool IsRange(Node n) => Bare(n) is RangeNode;

    public static CallNode CallOf(ForNode x) => new() { Line = x.Line, receiver = x.collection, name = "each", block = x };

    public static Node Bare(Node n)
    {
        while (n is ParenthesesNode { body: StatementsNode { body: [var x] } })
            n = x;
        return n;
    }

    static bool IsReadOnly(Node n) =>
        n is FloatNode or LocalVariableReadNode or ItLocalVariableReadNode or InstanceVariableReadNode or SelfNode;

    public static bool IsComparison(string op) => op is "<" or "<=" or ">" or ">=" or "==" or "!=";

    /// <summary>The operand of a unary minus.</summary>
    public static Node Negated(Node n) => n is CallNode { name: "-@", receiver: { } x, arguments: null, block: null, Reported: false } ? x : null;

    /// <summary>The parts of a call with one ordinary argument.</summary>
    public static (Node Left, string Name, Node Right)? Binary(Node n) =>
        n is CallNode { receiver: { } left, block: null, arguments: ArgumentsNode { arguments: [var right] }, Reported: false } c
        && right is not (SplatNode or KeywordHashNode or ForwardingArgumentsNode)
        && (c.Flags & (CallNodeFlags.SAFE_NAVIGATION | CallNodeFlags.ATTRIBUTE_WRITE)) == 0
            ? (left, c.name, right)
            : null;

    public static Store? StoreOf(Node n)
    {
        if (n is LocalVariableOperatorWriteNode x)
            return new(
                [(x.name, x.depth)],
                new CallNode
                {
                    Line = x.Line,
                    receiver = new LocalVariableReadNode { Line = x.Line, name = x.name, depth = x.depth },
                    name = x.binary_operator,
                    arguments = new ArgumentsNode { Line = x.Line, arguments = [x.value] },
                }
            );
        var targets = new List<(string, uint)>();
        for (; n is LocalVariableWriteNode w; n = w.value)
            targets.Add((w.name, w.depth));
        return targets.Count > 0 ? new([.. targets], n) : null;
    }

    /// <summary>The parts of a, b = x, y with only local variables on the left.</summary>
    public static ((string Name, uint Depth)[] Targets, Node[] Values)? Parallel(MultiWriteNode x) =>
        x is { rest: null, rights: null or [], value: ArrayNode { elements: var all } }
        && all.Length == x.lefts.Length
        && x.lefts.All(l => l is LocalVariableTargetNode)
        && !all.Any(e => e is SplatNode or KeywordHashNode)
            ? ([.. x.lefts.Cast<LocalVariableTargetNode>().Select(l => (l.name, l.depth))], all)
            : null;
}
