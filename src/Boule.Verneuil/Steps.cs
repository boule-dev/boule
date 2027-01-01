using System.Runtime.CompilerServices;
using System.Text;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// What runs step by step: strings for eval and the like, files, the classes in them, blocks, and the first calls of the methods that they define. Most
/// of these run once or twice, and then compiling them takes a hundred times as long as running them. See "Code that runs step by step" in
/// docs/architecture.md.
/// </summary>
/// <remarks>
/// It has no loops, and leaves these and all else that it does not know to the compiler. A block that is called often goes on compiled. So nothing in it
/// runs long.
/// </remarks>
sealed class StepUnit
{
    readonly Compiler compiler;
    readonly BindObj binding; // null for a method or a file
    readonly string via;
    readonly Func<int, string[]> variablesAt;

    StepUnit(Compiler c, BindObj b, string by, Func<int, string[]> variables) => (compiler, binding, via, variablesAt) = (c, b, by, variables);

    internal string File => compiler.File;
    internal string Encoding => compiler.enc;
    internal bool InEval => binding != null || compiler.InEval;
    internal BindObj Binding => binding;

    /// <summary>For what is the same object each time.</summary>
    internal T Literal<T>(Node n, Func<T> make)
    {
        using var _ = Allocations.ForLiteral();
        return compiler.Literal(n, make);
    }

    static bool MayStep(ProgramNode root, Compiler compiler) =>
        !(root.Refines || root.AsksBlocks || root.MentionsTracePoint || root.CallsDebugger || root.LoadsDebugger || !RT.MayStep || Compiler.NoLazy || compiler.File == FrameInfo.Prelude);

    /// <summary>The code for a string, or null if it has to be compiled.</summary>
    internal static Proc For(ProgramNode root, Compiler compiler, BindObj b, string via, Func<int, string[]> variablesAt, bool inMethod)
    {
        if (!MayStep(root, compiler) || b.Home.Refs != null || StepPlan.HasTooMany(root) || !new StepCheck(b, root).Allows(root.statements))
            return null;
        if (root.WantsTraces)
            RT.NeedTraces();
        var unit = new StepUnit(compiler, b, via, variablesAt);
        return new StepProc(new(unit, root, null, b.S) { InMethod = inMethod }) { Self = b.Self, Home = b.Home, OuterBlk = b.Blk };
    }

    /// <summary>The code of a file, or null if it has to be compiled.</summary>
    internal static Code ForFile(ProgramNode root, Compiler compiler)
    {
        if (!MayStep(root, compiler) || StepPlan.HasTooMany(root) || !new StepCheck(null, root).Allows(root.statements))
            return null;
        if (root.WantsTraces)
            RT.NeedTraces();
        return new StepBody(new(ForMethods(compiler), root, null, null));
    }

    /// <summary>For the methods of a string or file.</summary>
    internal static StepUnit ForMethods(Compiler c) => new(c, null, null, c.VariablesAtNode);

    internal FrameInfo InfoFor(Node body, string label) =>
        new(File, label, null)
        {
            LineOf = node => LineOf(body, node),
            FirstNode = body.Id,
            InEval = binding != null,
            EvaluatedIn = binding == null ? null : Backtrace.ProgramOf(binding.Home),
            EvaluatedBy = body is ProgramNode ? via : null,
            VariablesAt = variablesAt,
        };

    /// <summary>The line that backtraces show for a node.</summary>
    static int LineOf(Node body, int node)
    {
        Node found = null;
        void Search(Node n)
        {
            if (found != null)
                return;
            if (n.Id == node)
                found = n;
            else
                n.Kids(Search);
        }
        Search(body);
        return found is CallNode { MsgLine: not 0 and var line } ? line : (found ?? body).Line;
    }

    /// <summary>A def in the string or in a class there.</summary>
    internal Code Method(DefNode d, Scope s)
    {
        var place = compiler.PlaceOf(d, s);
        var unit = new AstUnit(compiler, d, Compiler.DefLabel(d, s), place, false);
        return RT.Placed(new LazyCode(unit, Compiler.ArityOf(d.parameters), Compiler.MaxArgsOf(d.parameters)), place);
    }

    internal void IsAsked() => compiler.Cached?.IsAsked();

    /// <param name="asked">See StepPlan.Ask.</param>
    internal Proc Compile(Node block, Scope around, bool forIsolation, bool asked)
    {
        compiler.Cached?.IsBusy();
        return Compiler.CompileBlock(compiler, block, around, binding, forIsolation, asked);
    }
}

/// <summary>What is known about a body before it runs, and stays the same however often it does: a string, a file, a method, a class or a block.</summary>
sealed class StepPlan
{
    internal readonly StepUnit Unit;
    internal readonly Node Node,
        Body;

    /// <summary>The body around a block. Null for all others, and for what is around a string.</summary>
    internal readonly StepPlan Outer;
    internal readonly Scope Scope;

    /// <summary>The variables: Ruby's own, and with a star those that only the compiler knows.</summary>
    internal readonly string[] Names;
    internal readonly FrameInfo Info;
    readonly Dictionary<Node, StepPlan> inner = new();

    /// <param name="around">What is around it, if that is not Outer.</param>
    internal StepPlan(StepUnit unit, Node node, StepPlan outer, Scope around, string label = null, string place = null)
    {
        (Unit, Node, Outer) = (unit, node, outer);
        bool block = node is BlockNode or LambdaNode || node is ProgramNode && around != null;
        Scope = new Scope { N = node, P = around, Block = block, Lam = node is LambdaNode, Label = label, Place = place, HasCell = !block || node is ProgramNode, HasBlocks = true, HasIt = ParametersOf(node) is ItParametersNode };
        Names = NamesIn(node);
        Scope.Env = StepEnv.For(Names.Length);
        Scope.EnvC = Scope.Env.GetConstructor([]);
        Scope.EnvP = typeof(EvalEnv).GetField(nameof(EvalEnv.p));
        for (int i = 0; i < Names.Length; i++)
            Scope.F[Names[i]] = Scope.Env.GetField("V" + i);
        Scope.Names = [.. Names.Where(n => n[0] != '*')];
        Body = BodyOf(node);
        Info = unit.InfoFor(node, Compiler.FrameLabel(Scope));
        InMethod = node is DefNode || outer?.InMethod == true;
    }

    static Node BodyOf(Node node) =>
        node switch
        {
            ProgramNode x => x.statements,
            DefNode x => x.body,
            ClassNode x => x.body,
            ModuleNode x => x.body,
            SingletonClassNode x => x.body,
            _ => Compiler.PartsOf(node).Body,
        };

    static Node ParametersOf(Node n) => n is DefNode d ? d.parameters : n is BlockNode or LambdaNode ? Compiler.PartsOf(n).Parameters : null;

    static string[] NamesIn(Node node)
    {
        var locals = node switch
        {
            ProgramNode x => x.locals,
            DefNode x => x.locals,
            ClassNode x => x.locals,
            ModuleNode x => x.locals,
            SingletonClassNode x => x.locals,
            BlockNode x => x.locals,
            _ => ((LambdaNode)node).locals,
        };
        IEnumerable<string> all = locals;
        var ps = ParametersOf(node);
        if (ps is NumberedParametersNode numbered)
            all = all.Concat(Enumerable.Range(1, numbered.maximum).Select(i => "_" + i));
        else if (ps is ItParametersNode)
            all = all.Append("it");
        else if ((ps as ParametersNode ?? (ps as BlockParametersNode)?.parameters) is ParametersNode list)
            all = all.Concat(Compiler.ArgumentNames(list));
        if (node is not (BlockNode or LambdaNode))
            all = all.Append(Compiler.Cell);
        if (HasLoop(BodyOf(node)))
            all = all.Concat(Held);
        return [.. all.Distinct()];
    }

    /// <summary>Whether the code is in a def, for a string also in the one around it.</summary>
    internal bool InMethod;

    internal ParametersNode Parameters => ParametersOf(Node) is var ps ? ps as ParametersNode ?? (ps as BlockParametersNode)?.parameters as ParametersNode : null;

    internal static bool HasTooMany(Node node) => NamesIn(node).Length > StepEnv.Most;

    internal StepPlan For(Node n)
    {
        lock (inner)
            return inner.TryGetValue(n, out var plan) ? plan : inner[n] = new(Unit, n, n is BlockNode or LambdaNode ? this : null, Scope);
    }

    // ---- for blocks

    /// <summary>How often a block runs step by step before it is compiled, which takes about as long as this many calls of a small one.</summary>
    internal static readonly int MostCalls = RT.StepsOfBlocks;

    int calls;
    bool? known;
    volatile Proc compiled; // never runs, but makes others
    volatile bool asked;

    /// <summary>
    /// The program has asked this block for its Binding, and will probably do so again. So the code around it has to keep all variables when it is compiled,
    /// not only those that blocks use.
    /// </summary>
    internal void Ask()
    {
        for (var p = this; p is { asked: false }; p = p.Outer)
        {
            p.asked = true;
            if (p.Node is DefNode d)
                d.IsAsked = true;
        }
        Unit.IsAsked();
    }

    /// <summary>Whether this call can do without compiling the block.</summary>
    internal bool StepsNext() => compiled == null && calls < MostCalls && RT.MayStep && (known ??= !HasTooMany(Node) && StepCheck.AllowsBlock(this)) && ++calls > 0;

    internal Proc CompiledIn(Env around) => (compiled ??= Unit.Compile(Node, Scope.P, false, asked)).AnotherIn(around);

    Dictionary<Node, Proc> loops;

    /// <summary>
    /// A call that runs its block often, compiled alone, with the block. It is a block without variables of its own, and has the receiver and the argument
    /// from the variables with the names of Held.
    /// </summary>
    internal Proc LoopIn(CallNode c, Env around)
    {
        lock (inner)
        {
            if ((loops ??= []).TryGetValue(c, out var known))
                return known.AnotherIn(around);
            var call = (CallNode)c.Copy();
            if (c.receiver is not (null or SelfNode))
                call.receiver = Read(c.receiver, Held[0]);
            if (c.arguments is ArgumentsNode { arguments: [var argument] } given)
            {
                var arguments = (ArgumentsNode)given.Copy();
                arguments.arguments = [Read(argument, Held[1])];
                call.arguments = arguments;
            }
            return (loops[c] = Unit.Compile(new PostExecutionNode { Line = c.Line, statements = call }, Scope, false, asked)).AnotherIn(around);
        }

        static Node Read(Node n, string name) => n is IntegerNode ? n : new LocalVariableReadNode { Id = n.Id, Line = n.Line, Col = n.Col, EndCol = n.EndCol, name = name };
    }

    internal static readonly string[] Held = ["*held", "*held1"];

    /// <summary>Whether a call can be one for LoopIn.</summary>
    internal static bool CanLoop(CallNode c) =>
        c.block is BlockNode
        && (c.Flags & CallNodeFlags.SAFE_NAVIGATION) == 0
        && (c.receiver != null ? RT.LoopMethods.ContainsKey(c.name) : c.name == "loop")
        && c.arguments is null or ArgumentsNode { arguments: [not (SplatNode or KeywordHashNode or ForwardingArgumentsNode)] };

    static bool HasLoop(Node n)
    {
        if (n is null or DefNode or ClassNode or ModuleNode or SingletonClassNode)
            return false;
        Compiler.NeedStack();
        bool has = n is CallNode c && CanLoop(c);
        n.Kids(k => has = has || k is BlockNode or LambdaNode ? has : HasLoop(k));
        return has;
    }

    internal Proc ForIsolation(Env around) => Unit.Compile(Node, Scope.P, true, false).AnotherIn(around);

    /// <summary>Whether a break in the block can end the call that it is given to.</summary>
    internal bool Breaks => breaks ??= Body != null && Fn.HasBreak(Body);

    bool? breaks;
    Signature signature;

    internal Signature Signature =>
        signature ??= Node switch
        {
            BlockNode x => new(Unit.File, x.Line, Compiler.ParametersOf(x.parameters), x.LastLine),
            LambdaNode x => new(Unit.File, x.OpenLine != 0 ? x.OpenLine : x.Line, Compiler.ParametersOf(x.parameters), x.LastLine),
            _ => null,
        };

    internal StepBlock In(StepEnv around, Value self, Code home, Proc block)
    {
        var parameters = Compiler.PartsOf(Node).Parameters;
        var p = new StepBlock(this, around);
        RT.InitProc(p, Compiler.ArityOf(parameters), Compiler.MaxArgsOf(parameters), self, home, block);
        p.Scoped = Defines;
        return p;
    }

    bool? defines;

    /// <summary>As Scope.Defines.</summary>
    bool Defines => defines ??= Compiler.DefinesIn(Body);
}

/// <summary>A block or lambda. It runs step by step until it has been called often.</summary>
sealed class StepBlock(StepPlan plan, StepEnv around) : Proc, ISteps
{
    public FrameInfo Info => plan.Info;
    public Signature Signature => plan.Signature;
    internal StepPlan Plan => plan;
    internal override object Kind => plan;

    internal override void Asked() => plan.Ask();

    internal override (Env, Scope)? Around => (around, plan.Scope.P);

    Proc real;
    volatile StepBlock realOf; // a copy of this block needs another; written after real

    /// <summary>The compiled block, once there is one. Such a block may be called millions of times, so this is all that is asked then.</summary>
    Proc Ready => realOf == this && real is var p && p.Lambda == Lambda && p.Home == Home && !KnownShareable ? p : null;

    Proc Real()
    {
        if (Ready is { } ready)
            return ready;
        var p = plan.CompiledIn(around);
        Fill(p);
        real = p;
        realOf = this;
        return p;
    }

    void Fill(Proc p)
    {
        RT.InitProc(p, Arity, MaxArgs, Self, Home, OuterBlk);
        (p.Scoped, p.Lambda, p.CopyOf) = (Scoped, Lambda, CopyOf ?? this);
    }

    Proc isolated;

    internal override Proc Compiled
    {
        get
        {
            if (isolated == null)
                Fill(isolated = plan.ForIsolation(around));
            return isolated;
        }
    }

    public override Value Cell()
    {
        Env e = around;
        for (var p = plan.Outer; p != null; p = p.Outer, e = ((EvalEnv)e).p)
            if (Array.IndexOf(p.Names, Compiler.Cell) is >= 0 and var i)
                return ((StepEnv)e)[i].Get();
        return RT.Nil;
    }

    /// <summary>Null if the compiled block has to take the call.</summary>
    Stepper Step(Value self, Proc given, Value[] a) =>
        isolated != null && KnownShareable || !plan.StepsNext() || Lambda && !Compiler.Fits(Parameters, a.Length) ? null
            : new Stepper(plan, around)
            {
                Self = self,
                Home = Home,
                Block = OuterBlk,
                Given = given,
                Own = this,
                Arguments = a,
            };

    ParametersNode Parameters => plan.Parameters;

    Proc Runs => KnownShareable ? Compiled : Real();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b) => Ready is { } p ? p.Raw0(s, b) : Step(s, b, []) is { } frame ? frame.Run() : Runs.Raw0(s, b);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x) => Ready is { } p ? p.Raw1(s, b, x) : Step(s, b, [x]) is { } frame ? frame.Run() : Runs.Raw1(s, b, x);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y) => Ready is { } p ? p.Raw2(s, b, x, y) : Step(s, b, [x, y]) is { } frame ? frame.Run() : Runs.Raw2(s, b, x, y);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z) => Ready is { } p ? p.Raw3(s, b, x, y, z) : Step(s, b, [x, y, z]) is { } frame ? frame.Run() : Runs.Raw3(s, b, x, y, z);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => Ready is { } p ? p.RawN(s, b, a) : Step(s, b, a) is { } frame ? frame.Run() : Runs.RawN(s, b, a);

    // In a Fiber it may have to wait, which only compiled code can
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall0(Value s, Proc b) => Runs.ACall0(s, b);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall1(Value s, Proc b, Value x) => Runs.ACall1(s, b, x);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall2(Value s, Proc b, Value x, Value y) => Runs.ACall2(s, b, x, y);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) => Runs.ACall3(s, b, x, y, z);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACallN(Value s, Proc b, Value[] a) => Runs.ACallN(s, b, a);
}

/// <summary>The code of a string.</summary>
sealed class StepProc(StepPlan plan) : Proc, ISteps
{
    public FrameInfo Info => plan.Info;

    Value Run(Value self) => new Stepper(plan, plan.Unit.Binding.E) { Self = self, Home = Home, Block = OuterBlk, Own = this }.Run();

    // It takes no arguments
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b) => Run(s);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x) => Run(s);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y) => Run(s);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z) => Run(s);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => Run(s);

    // Only made where no Fiber runs, so nothing in it waits
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall0(Value s, Proc b) => Task.FromResult(Call0(s, b));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall1(Value s, Proc b, Value x) => Task.FromResult(Call0(s, b));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall2(Value s, Proc b, Value x, Value y) => Task.FromResult(Call0(s, b));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) => Task.FromResult(Call0(s, b));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACallN(Value s, Proc b, Value[] a) => Task.FromResult(Call0(s, b));
}

/// <summary>The body of a class or module, or a file.</summary>
sealed class StepBody(StepPlan plan) : Code, ISteps
{
    public FrameInfo Info => plan.Info;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => new Stepper(plan, null) { Self = s, Home = this }.Run();
}

/// <summary>Whether code can run step by step.</summary>
/// <param name="b">For a string: with the variables around it.</param>
/// <param name="body">The string, file, method or block.</param>
/// <param name="plan">For a block.</param>
sealed class StepCheck(BindObj b, Node body, StepPlan plan = null)
{
    readonly DefNode method = body as DefNode;
    int bodies; // the classes around the code

    internal static bool AllowsMethod(DefNode d) =>
        d.Types == null
        && !StepPlan.HasTooMany(d)
        && (d.parameters == null || d.parameters is ParametersNode ps && ps.requireds.All(p => p is RequiredParameterNode) && AllowsParameters(d, ps))
        && (d.body == null || new StepCheck(null, d).Allows(d.body));

    internal static bool AllowsBlock(StepPlan plan) =>
        (plan.Parameters is not { } ps || ps.requireds.All(p => p is RequiredParameterNode) && ps.rest is not ImplicitRestNode && AllowsParameters(plan.Node, ps))
        && (plan.Body == null || new StepCheck(plan.Unit.Binding, plan.Node, plan).Allows(plan.Body));

    static bool AllowsParameters(Node of, ParametersNode ps) =>
        ps.posts.All(p => p is RequiredParameterNode)
        && ps.rest is null or RestParameterNode
        && ps.keywords.Length == 0
        && ps.keyword_rest is null or ForwardingParameterNode
        && !ps.requireds.Concat(ps.optionals).Concat(ps.posts).Append(ps.rest).Append(ps.block).Any(p => p != null && Compiler.PNames(p).First() is { } name && Compiler.IsRepeated(ps, p, name))
        && ps.optionals.All(p => new StepCheck(null, of).Takes(((OptionalParameterNode)p).value));

    /// <summary>As Takes, for code whose value is that of the body or used by nobody: there a return, next or break is possible.</summary>
    internal bool Allows(Node n) =>
        n switch
        {
            StatementsNode x => Array.TrueForAll(x.body, Allows),
            ParenthesesNode x => Allows(x.body),
            IfNode x => Takes(x.predicate) && Allows(x.statements) && Allows(x.subsequent),
            UnlessNode x => Takes(x.predicate) && Allows(x.statements) && Allows(x.else_clause),
            ElseNode x => Allows(x.statements),
            AndNode x => Takes(x.left) && Allows(x.right),
            OrNode x => Takes(x.left) && Allows(x.right),
            CaseNode x => Takes(x.predicate) && x.conditions.All(w => w is WhenNode c && Takes(c.conditions) && Allows(c.statements)) && Allows(x.else_clause),
            BeginNode x => Allows(x.statements) && Allows(x.rescue_clause) && Allows(x.else_clause) && Takes((x.ensure_clause as EnsureNode)?.statements),
            RescueNode x => Takes(x.exceptions) && (x.reference == null || IsTarget(x.reference) && Takes(x.reference)) && Allows(x.statements) && Allows(x.subsequent),
            RescueModifierNode x => Allows(x.expression) && Allows(x.rescue_expression),
            ReturnNode x => bodies == 0 && (method != null || b == null && body is ProgramNode || plan != null && Target(plan)) && Takes(x.arguments),
            NextNode x => bodies == 0 && plan != null && Takes(x.arguments),
            BreakNode x => bodies == 0 && plan != null && Takes(x.arguments),
            _ => Takes(n),
        };

    /// <summary>Whether a return in this block ends a method that runs step by step, too, or a lambda.</summary>
    static bool Target(StepPlan p)
    {
        while (p is { Node: BlockNode })
            p = p.Outer;
        return p?.Node is DefNode or LambdaNode;
    }

    /// <summary>What only a compiled body around a block can give it.</summary>
    static bool AllowsAround(Node n)
    {
        if (n is DefNode)
            return true;
        Compiler.NeedStack();
        if (n is InterpolatedRegularExpressionNode once && (once.Flags & RegularExpressionFlags.ONCE) != 0) // the same one in all of its code
            return false;
        if (n is FlipFlopNode or PostExecutionNode or PreExecutionNode || n is ConstantReadNode { name: "Primitive" or "Ractor" } || n is CallNode c && NeedsAll(c))
            return false;
        if (n is SingletonClassNode && Leaves(n))
            return false;
        bool all = true;
        n.Kids(k => all = all && AllowsAround(k));
        return all;
    }

    static bool Leaves(Node n)
    {
        Compiler.NeedStack();
        if (n is ReturnNode or BreakNode or NextNode)
            return true;
        bool any = false;
        if (n is not DefNode)
            n.Kids(k => any = any || Leaves(k));
        return any;
    }

    bool Takes(Node[] all) => Array.TrueForAll(all, Takes);

    bool TakesParts(Node n)
    {
        bool all = true;
        n.Kids(k => all = all && Takes(k));
        return all;
    }

    bool TakesBody(Node body)
    {
        bodies++;
        bool takes = Takes(body);
        bodies--;
        return takes;
    }

    /// <summary>For a variable of the code around a string: whether the Binding has it.</summary>
    bool Has(string name, uint depth)
    {
        if (depth == 0)
            return true;
        if (bodies > 0)
            return false;
        for (var p = plan; p != null; p = p.Outer, depth--)
            if (depth == 0)
                return Array.IndexOf(p.Names, name) >= 0;
        return b != null && RT.BLocal(b, name, true).Item2 != null;
    }

    static bool IsTarget(Node n) =>
        n is LocalVariableTargetNode or InstanceVariableTargetNode or ImplicitRestNode or SplatNode { expression: null }
        || n is GlobalVariableTargetNode g && !Compiler.IsMatchVariable(g.name)
        || n is SplatNode { expression: { } x } && x is not SplatNode && IsTarget(x);

    bool Takes(Node n)
    {
        Compiler.NeedStack();
        switch (n)
        {
            case null:
            case NilNode or TrueNode or FalseNode or SelfNode or IntegerNode or FloatNode or RationalNode or ImaginaryNode:
            case StringNode or SymbolNode or SourceFileNode or SourceLineNode or SourceEncodingNode or RegularExpressionNode:
            case InstanceVariableReadNode or GlobalVariableReadNode or ClassVariableReadNode or NumberedReferenceReadNode or BackReferenceReadNode:
                return true;
            case ConstantReadNode x:
                return x.name is not ("Primitive" or "Ractor");
            case BlockNode or LambdaNode:
                return AllowsAround(n);
            case ItLocalVariableReadNode:
                return plan?.Scope.HasIt == true && bodies == 0;
            case BeginNode or RescueModifierNode or EnsureNode:
            case RescueNode { reference: null }:
                return TakesParts(n);
            case RescueNode x:
                return IsTarget(x.reference) && TakesParts(n);
            case StatementsNode or ParenthesesNode or ArgumentsNode or ArrayNode or HashNode or KeywordHashNode or AssocNode or RangeNode or ImplicitNode:
            case InterpolatedStringNode or InterpolatedSymbolNode or EmbeddedStatementsNode or EmbeddedVariableNode or ConstantPathNode:
            case IfNode or UnlessNode or ElseNode or AndNode or OrNode or CaseNode or WhenNode:
            case InstanceVariableWriteNode or InstanceVariableOperatorWriteNode or InstanceVariableOrWriteNode or InstanceVariableAndWriteNode:
            case ClassVariableWriteNode or ClassVariableOperatorWriteNode or ClassVariableOrWriteNode:
            case ConstantWriteNode or ConstantPathWriteNode or ConstantOrWriteNode:
            case CallOperatorWriteNode or CallOrWriteNode or CallAndWriteNode:
                return TakesParts(n);
            case AliasMethodNode or UndefNode:
                return !InMethod && TakesParts(n);
            case InterpolatedRegularExpressionNode x:
                return (x.Flags & RegularExpressionFlags.ONCE) == 0 && TakesParts(x);
            case SplatNode x:
                return x.expression != null ? Takes(x.expression) : method?.parameters is ParametersNode { rest: RestParameterNode { name: null } };
            case AssocSplatNode x:
                return x.value != null && Takes(x.value);
            case ForwardingArgumentsNode:
                return method?.parameters is ParametersNode { keyword_rest: ForwardingParameterNode };
            case BlockArgumentNode x:
                return Takes(x.expression);
            case LocalVariableReadNode x:
                return Has(x.name, x.depth);
            case LocalVariableWriteNode x:
                return Has(x.name, x.depth) && Takes(x.value);
            case LocalVariableOperatorWriteNode x:
                return Has(x.name, x.depth) && Takes(x.value);
            case LocalVariableOrWriteNode x:
                return Has(x.name, x.depth) && Takes(x.value);
            case LocalVariableAndWriteNode x:
                return Has(x.name, x.depth) && Takes(x.value);
            case LocalVariableTargetNode x:
                return Has(x.name, x.depth);
            case InstanceVariableTargetNode or GlobalVariableTargetNode or ImplicitRestNode:
                return true;
            case GlobalVariableWriteNode x:
                return !Compiler.IsMatchVariable(x.name) && Takes(x.value);
            case GlobalVariableOperatorWriteNode x:
                return !Compiler.IsMatchVariable(x.name) && Takes(x.value);
            case GlobalVariableOrWriteNode x:
                return !Compiler.IsMatchVariable(x.name) && Takes(x.value);
            case IndexOperatorWriteNode { block: null } or IndexOrWriteNode { block: null } or IndexAndWriteNode { block: null }:
                return TakesParts(n);
            case MultiWriteNode x:
                return x.lefts.Concat(x.rights).All(IsTarget) && (x.rest == null || IsTarget(x.rest)) && TakesTargets(x) && Takes(x.value);
            case CallNode x:
                return TakesCall(x) && Takes(x.receiver) && Takes(x.arguments) && Takes(x.block);
            case YieldNode or SuperNode when InMethod && bodies == 0:
            case ForwardingSuperNode when method != null:
                return TakesParts(n);
            case DefinedNode x:
                return TakesDefined(x.value);
            case DefNode x:
                return method == null && Takes(x.receiver);
            case ClassNode x when !InMethod:
                return Takes((x.constant_path as ConstantPathNode)?.parent) && Takes(x.superclass) && TakesBody(x.body);
            case ModuleNode x when !InMethod:
                return Takes((x.constant_path as ConstantPathNode)?.parent) && TakesBody(x.body);
            case SingletonClassNode x when !InMethod:
                return !Leaves(x) && Takes(x.expression) && TakesBody(x.body);
            default:
                return false;
        }
    }

    bool InMethod => method != null || plan?.InMethod == true;

    bool TakesTargets(MultiWriteNode x) =>
        x.lefts.Concat(x.rights).Append(x.rest).All(t => (t is SplatNode { expression: { } inner } ? inner : t) is not LocalVariableTargetNode v || Has(v.name, v.depth));

    /// <summary>What sees whether the code around it is compiled, as all of it or in parts.</summary>
    static bool NeedsAll(CallNode c) => c is { name: "using" or "refine" or "import_methods" or "all_symbols" } or { name: "ruby2_keywords", receiver: not null };

    /// <summary>What needs more than a method that it calls: the variables here, or the visibility.</summary>
    static bool TakesCall(CallNode c)
    {
        if (
            NeedsAll(c)
            || Compiler.AsksOther(c)
            || Compiler.TakesEval(c)
            || Compiler.MaySetVisibility(c)
        )
            return false;
        if (c.name is "__method__" or "__callee__" or "block_given?")
            return c is { receiver: null, arguments: null, block: null };
        return !(c.name is "send" or "__send__" or "public_send")
            || Compiler.OnSelf(c).Name is not ("__method__" or "__callee__" or "using" or "refine" or "require_relative" or "__dir__" or "block_given?");
    }

    /// <summary>The kinds that cannot raise an error.</summary>
    static bool TakesDefined(Node n) =>
        n switch
        {
            ConstantReadNode x => x.name != "Primitive",
            ConstantPathNode x => x.parent == null,
            LocalVariableReadNode or InstanceVariableReadNode or ClassVariableReadNode or YieldNode => true,
            SuperNode { block: not BlockNode } or ForwardingSuperNode { block: null } => true,
            GlobalVariableReadNode x => !Compiler.IsMatchVariable(x.name),
            CallNode x => x is { receiver: null, arguments: null, block: null },
            _ => false, // with a block, a call to super is just an expression
        };
}

/// <summary>Runs a body by walking its tree. It does what the code from Fn does, in the same order.</summary>
/// <param name="around">The variables around it.</param>
sealed class Stepper(StepPlan plan, Env around) : StepFrame(plan.Info)
{
    internal Value Self;
    internal Code Home;
    internal Proc Block, // what a yield calls: the block of the method
        Given; // of a block: the one that it got itself
    internal Proc Own; // the block that this is the code of, or the string itself
    internal Value[] Arguments;

    readonly StepUnit unit = plan.Unit;
    readonly StepEnv variables = NewVariables(plan, around);
    bool isRecorded, // the block of an assertion whose values the gem power_assert wants
        skipped; // there was no call, because of &.
    bool returned; // or left by break or next, with a value that is that of the body

    DefNode Method => plan.Node as DefNode;

    static StepEnv NewVariables(StepPlan plan, Env around)
    {
        var e = StepEnv.New(plan.Names.Length);
        (e.p, e.Scope) = (around, plan.Scope);
        return e;
    }

    protected override Value Body()
    {
        variables.Lambda = Own is { Lambda: true };
        isRecorded = plan.Node is BlockNode { FirstCall: { } line } && RT.IsRecorded(Own, line);
        try
        {
            if (plan.Parameters is { } ps)
                Bind(ps);
            else if (plan.Node is BlockNode or LambdaNode)
                BindImplicit();
            return E(plan.Body);
        }
        catch (Unwind u) when (u.Tag == variables)
        {
            return u.V;
        }
        finally
        {
            variables.Dead = true; // no return in a block can end it now
        }
    }

    // ---- variables

    Value Get(string name, uint depth) => Of(name, depth).Get();

    void Set(string name, uint depth, Value v) => Of(name, depth).Set(v);

    ref Slot Of(string name, uint depth)
    {
        Env e = variables;
        for (var p = plan; p != null; p = p.Outer, e = ((EvalEnv)e).p, depth--)
            if (depth == 0)
                return ref ((StepEnv)e)[Array.IndexOf(p.Names, name)];
        var (there, field) = RT.BLocal(unit.Binding, name, true);
        return ref CapturedLocal.Slot(there, field);
    }

    /// <summary>For the numbered parameters or it.</summary>
    void BindImplicit()
    {
        switch (Compiler.PartsOf(plan.Node).Parameters)
        {
            case ItParametersNode:
                Set("it", 0, Arguments.Length > 0 ? Arguments[0] : RT.Nil);
                break;
            case NumberedParametersNode { maximum: 1 }:
                Set("_1", 0, Arguments.Length > 0 ? Arguments[0] : RT.Nil);
                break;
            case NumberedParametersNode x:
                Value none = default;
                var a = RT.Bind(Arguments, Own, x.maximum, 0, 0, false, false, ref none);
                for (int i = 0; i < x.maximum; i++)
                    Set("_" + (i + 1), 0, a[i]);
                break;
        }
    }

    void Bind(ParametersNode ps)
    {
        int req = ps.requireds.Length,
            opt = ps.optionals.Length,
            post = ps.posts.Length;
        Value none = default;
        Value forwarded = RT.Nil;
        var a = ps.keyword_rest is ForwardingParameterNode ? RT.BindForwarding(Arguments, req, opt, out forwarded)
            : Method == null && req == 1 && opt + post == 0 && ps.rest == null ? [Arguments.Length > 0 ? Arguments[0] : RT.Nil]
            : RT.Bind(Arguments, Method != null ? null : Own, req, opt, post, ps.rest != null, false, ref none);
        if (ps.keyword_rest is ForwardingParameterNode)
            Set("*fwd", 0, forwarded);
        for (int i = 0; i < req; i++)
            Set(((RequiredParameterNode)ps.requireds[i]).name, 0, a[i]);
        for (int i = 0; i < opt; i++)
        {
            var p = (OptionalParameterNode)ps.optionals[i];
            Set(p.name, 0, req + i < a.Length - post ? a[req + i] : E(p.value));
        }
        if (ps.rest is RestParameterNode r)
        {
            Set(r.name ?? "*", 0, RT.RestOf(a, req + opt, post));
        }
        for (int i = 0; i < post; i++)
            Set(((RequiredParameterNode)ps.posts[i]).name, 0, a[a.Length - post + i]);
        if (ps.block is BlockParameterNode { name: { } block })
            Set(block, 0, RT.ProcVal(Method != null ? Block : Given));
    }

    /// <summary>The $~ and $_ of this code, for the thread that runs it.</summary>
    Value Cell() => RT.CellHere(OwnCell());

    Value OwnCell()
    {
        Env e = variables;
        var p = plan;
        for (; p.Outer != null; p = p.Outer)
            e = ((EvalEnv)e).p;
        ref var slot = ref ((StepEnv)e)[Array.IndexOf(p.Names, Compiler.Cell)];
        if (slot.Get() is { IsNil: false } cell)
            return cell;
        slot.Set(unit.Binding != null && p.Node is ProgramNode ? RT.CellOf(unit.Binding) : RT.NewCell(false, null));
        return slot.Get();
    }

    // ---- calls

    static Node[] ArgumentsOf(Node n) => (n as ArgumentsNode)?.arguments ?? [];

    Value[] Args(Node[] all, bool inArray = false)
    {
        if (all is [.. var before, ForwardingArgumentsNode])
            return RT.NamedOrHash(null, RT.Forward(before.Length == 0 ? null : Args(before), Get("*fwd", 0), RT.Nil));
        if (!Array.Exists(all, x => x is SplatNode or KeywordHashNode))
            return Array.ConvertAll(all, E);
        Value[] a = [];
        foreach (var x in all)
            a = x switch
            {
                SplatNode s => RT.SplatArgs(a, s.expression == null ? Get("*", 0) : E(s.expression)),
                KeywordHashNode h => RT.AppArgs(a, Hash(h.elements, true, !inArray)),
                _ => RT.AppArgs(a, E(x)),
            };
        return RT.KwArgs(a);
    }

    Value Hash(Node[] all, bool keywords, bool ofCall)
    {
        if (ofCall && all is [AssocSplatNode only])
            return RT.KwOnly(E(only.value));
        var h = Array.TrueForAll(all, x => x is AssocNode) ? RT.HashFor(all.Length) : RT.HashNew();
        foreach (var x in all)
            if (x is AssocNode a)
            {
                var key = a.key is StringNode name ? Frozen(name) : E(a.key);
                RT.HashPut(h, key, E(a.value));
            }
            else
                RT.HashMerge(h, E(((AssocSplatNode)x).value));
        return keywords ? RT.KwMark(h) : h;
    }

    Proc BlockOf(Node n) =>
        n switch
        {
            BlockNode => Make(n),
            BlockArgumentNode { expression: null } => Block,
            BlockArgumentNode x => RT.ToProc(E(x.expression)),
            _ => null,
        };

    StepBlock Make(Node n)
    {
        OwnCell(); // a compiled block expects that it is there
        return plan.For(n).In(variables, Self, Home, Block);
    }

    /// <summary>A Binding of what is here.</summary>
    BindObj Here(Node n)
    {
        OwnCell();
        return RT.MkBind(variables, plan.Scope, Self, Home, Block, unit.File, n.Line);
    }

    /// <summary>One without the variables, as for compiled code, which finds out too late that this is an eval.</summary>
    BindObj Place(Node n)
    {
        var (label, blocks) = Compiler.PlainLabel(plan.Scope);
        return RT.PlaceForEval(Self, Home, Block, unit.File, n.Line, MethodPlaces.Join(label, Compiler.PlaceOf(plan.Scope)), blocks);
    }

    Value Call(string name, Value r, Value[] a, Proc p = null, bool fcall = false, bool vcall = false, int shape = -1)
    {
        var m = RT.FindOnce(r, name, Self, fcall, vcall);
        return Call(p == null ? m : RT.Given(m, p, shape), r, a, p);
    }

    Value Call(Code m, Value r, Value[] a, Proc p)
    {
        bool keeps = RT.NeedsCell(m) && RT.UseCell(m, Cell());
        var v = p is StepBlock { Plan.Breaks: true } own && own.Plan.Outer == plan ? CallWith(own) : Run();
        if (keeps)
            RT.KeepMatch(Cell());
        return RT.Un(v);

        Value Run() =>
            a.Length switch
            {
                0 => m.Call0(r, p),
                1 => m.Call1(r, p, a[0]),
                2 => m.Call2(r, p, a[0], a[1]),
                3 => m.Call3(r, p, a[0], a[1], a[2]),
                _ => m.CallN(r, p, a),
            };

        // a break in the block ends the call
        Value CallWith(Proc block)
        {
            try
            {
                var v = Run();
                return RT.IsUnw(v) && RT.UnwFor(v, block) ? RT.UnwVal(v) : v;
            }
            catch (Unwind u) when (u.Tag == block)
            {
                return u.V;
            }
            finally
            {
                block.Dead = true;
            }
        }
    }

    // These do the same as the methods, but do not appear in backtraces, as in compiled code

    Value Operate(string op, Value a, Value b) => op == "<<" && RT.IsArr(a) ? RT.ArrPush(a, b) : Call(op, a, [b]);

    Value Element(Value r, Value[] a, bool ofSelf) => a.Length == 1 && RT.IsAref(r, a[0]) ? RT.ArefFix(r, a[0]) : Call("[]", r, a, null, ofSelf);

    void SetElement(Value r, Value[] a, bool ofSelf)
    {
        if (a.Length == 2 && RT.IsAref(r, a[0]))
            RT.AsetFix(r, a[0], a[1]);
        else
            Call("[]=", r, a, null, ofSelf);
    }

    Value Recorded(CallNode c)
    {
        var v = Call(c);
        if (!skipped)
            RT.Record(v, c.name, c.MsgLine != 0 ? c.MsgLine : c.Line);
        skipped = false;
        return v;
    }

    static bool IsSafe(Node n) => (n.Flags & CallNodeFlags.SAFE_NAVIGATION) != 0;

    Value Call(CallNode c)
    {
        var given = ArgumentsOf(c.arguments);
        if (c is { receiver: StringNode literal, name: "freeze", arguments: null, block: null } && !IsSafe(c) && RT.FreezesLiterals(null))
            return Frozen(literal);
        if (c is { receiver: ConstantReadNode { name: "Module" } or ConstantPathNode { parent: null, name: "Module" }, name: "nesting" or "constants", block: null } && given.Length == 0)
            return c.name == "nesting" ? RT.Nesting(E(c.receiver), Home) : RT.ConstantsHere(E(c.receiver), Home);
        if (Compiler.Evaluates(c) is var (how, code))
            return RT.Un(RT.EvalHere(Args(code), Here(c), how));
        if (c.receiver == null)
            switch (c.name)
            {
                case "block_given?":
                    return RT.Bool(Block != null);
                case "__method__":
                    return RT.MethName(Home);
                case "__callee__":
                    return RT.CalleeName(Home);
                case "__dir__":
                    return unit.Binding != null ? RT.DirOfEval(unit.File) : RT.DirOf(unit.File);
                case "require_relative" when given.Length == 1 && RT.ClassOf(Self).Find("require_relative")?.Owner == RT.CKernel: // else the object has its own
                    return unit.Binding != null ? RT.ReqRelOfEval(unit.File, E(given[0])) : RT.ReqRel(unit.File, E(given[0]));
            }
        else if (c is { name: "!", block: null } && given.Length == 0 && !IsSafe(c))
            return RT.Not(E(c.receiver));
        if (c is { name: "+@", receiver: StringNode { Flags: var flags } plus } && (flags & StringFlags.FROZEN) == 0)
            plus.Flags |= StringFlags.MUTABLE;
        var r = c.receiver == null ? Self : E(c.receiver);
        if (IsSafe(c) && r.IsNil)
        {
            skipped = true;
            return r;
        }
        var a = Args(given);
        var written = (c.Flags & CallNodeFlags.ATTRIBUTE_WRITE) != 0 ? a[^1] : default; // now, because the method can change the array
        if (c.block is BlockNode)
            Fn.FindReported(c, unit.File, unit.InEval);
        if (StepPlan.CanLoop(c) && IsLong(c.name, r, a))
            return Loop(c, r, a);
        var p = c.block == null && given is [.., ForwardingArgumentsNode] ? Block : BlockOf(c.block);
        if (c is { receiver: not (null or SelfNode), block: null })
            switch (c.name)
            {
                case "<<" when given is [not (SplatNode or KeywordHashNode)]:
                    return Operate("<<", r, a[0]);
                case "[]" when given is [not (SplatNode or KeywordHashNode)]:
                    return Element(r, a, false);
                case "[]=" when (c.Flags & CallNodeFlags.ATTRIBUTE_WRITE) != 0 && given is [not (SplatNode or KeywordHashNode), not (SplatNode or KeywordHashNode)]:
                    SetElement(r, a, false);
                    return written;
            }
        if (p == null)
        {
            var (name, through) = Compiler.EvaluatesString(c) is var (called, _, by) ? (called, by) : Compiler.MaySendEval(c) ? (RT.SentEvalIn(a), c.name) : default;
            if (name != null && RT.IsEvalOn(r, name, through))
                return RT.Un(RT.EvalOn(r, name, through, a, Compiler.MaySendEval(c) ? Place(c) : Here(c)));
        }
        bool onNew = Fn.AsksNewElements(c);
        if (onNew && RT.MaxIsPlain(c.name == "max"))
            return Call("__minmax", r, [c.name == "max" ? 1L : -1L], null, false, false, -1);
        bool asks = Compiler.AsksForPlace(c);
        if (asks)
            RT.CallFrom(Home, PlaceOf(c));
        var v = Call(c.name, r, a, p, onNew || c.receiver == null || (c.Flags & CallNodeFlags.IGNORE_VISIBILITY) != 0, (c.Flags & CallNodeFlags.VARIABLE_CALL) != 0, p == null ? -1 : Fn.ShapeOf(given, c.block));
        if (asks)
            v = RT.CallDone(v);
        if ((c.Flags & CallNodeFlags.ATTRIBUTE_WRITE) != 0)
            return written;
        if (c.receiver is not (null or SelfNode))
            return v;
        if (Compiler.SetsVisibility(c) is { } visibility)
            v = RT.VisibilityAround(v, Self, visibility, Home, !plan.InMethod ? 2 : Own != null ? 1 : 0);
        if (Method == null && Compiler.MakesMethods(c) is { } maker)
            v = RT.DefinedHere(v, Self, maker, Home);
        if (c is { name: "attr" or "attr_reader" or "attr_writer" or "attr_accessor", block: null, arguments: not null })
            v = RT.AttributesHere(v, Self, c.name, Home, c.Line);
        return v;
    }

    /// <summary>Whether such a call will probably run its block so often that it should be compiled at once.</summary>
    static bool IsLong(string name, Value r, Value[] a)
    {
        int many = StepPlan.MostCalls;
        return r.O switch
        {
            RArray x => x.Count >= many,
            RHash x => x.Count >= many,
            RRange x => RT.IsFix(x.A) && (x.B.IsNil || RT.IsFix(x.B) && x.B.N - x.A.N >= many),
            null when RT.IsFix(r) => name == "times" ? r.N >= many : name == "upto" && a is [var to] && RT.IsFix(to) && to.N - r.N >= many,
            _ => name == "loop",
        };
    }

    /// <summary>Runs a call compiled that would run its block step by step until that is compiled, too.</summary>
    Value Loop(CallNode c, Value r, Value[] a)
    {
        OwnCell();
        if (c.receiver is not SelfNode)
            Set(StepPlan.Held[0], 0, r);
        if (a.Length > 0)
            Set(StepPlan.Held[1], 0, a[0]);
        var p = plan.LoopIn(c, variables);
        RT.InitProc(p, 0, 0, Self, Home, Block);
        return Instead(p);
    }

    string PlaceOf(Node n) => $"{unit.File}:{n.Line}";

    Value Yield(YieldNode x)
    {
        var a = Args(ArgumentsOf(x.arguments));
        var p = RT.Yb(Block);
        return RT.Un(
            a.Length switch
            {
                0 => p.Call0(p.Self, null),
                1 when x.arguments is ArgumentsNode { arguments: [not (SplatNode or KeywordHashNode)] } => p.Call1(p.Self, null, a[0]),
                2 when x.arguments is ArgumentsNode { arguments: [not (SplatNode or KeywordHashNode), not (SplatNode or KeywordHashNode)] } => p.Call2(p.Self, null, a[0], a[1]),
                _ => p.CallN(p.Self, null, a),
            }
        );
    }

    Value Super(Node n, Value[] a, Node block)
    {
        var p = block == null ? Block : BlockOf(block);
        return Call(RT.SuperM(Self, Home), Self, a, p);
    }

    /// <summary>What a super without arguments passes on.</summary>
    Value[] OwnArguments()
    {
        if (Method.parameters is not ParametersNode ps)
            return [];
        if (ps.keyword_rest is ForwardingParameterNode)
            return RT.NamedOrHash(null, RT.Forward([.. ps.requireds.Concat(ps.optionals).Select(Of)], Get("*fwd", 0), RT.Nil));
        var a = ps.requireds.Concat(ps.optionals).Select(Of).ToArray();
        if (ps.rest is RestParameterNode r)
            a = RT.SplatArgs(a, Get(r.name ?? "*", 0));
        foreach (var p in ps.posts)
            a = RT.AppArgs(a, Of(p));
        return ps.rest != null ? RT.KwArgs(a) : a;

        Value Of(Node p) => Get(p is OptionalParameterNode o ? o.name : ((RequiredParameterNode)p).name, 0);
    }

    /// <summary>What a return in this block ends: the nearest lambda around it, else the method.</summary>
    StepEnv Target()
    {
        Env e = variables;
        var p = plan;
        do
        {
            e = ((EvalEnv)e).p;
            p = p.Outer;
        } while (p.Scope.Block && !e.Lambda);
        return (StepEnv)e;
    }

    // ---- assignments

    /// <summary>a op= b, a ||= b or a &amp;&amp;= b</summary>
    /// <param name="op">Null for the last two.</param>
    /// <param name="old">What a is.</param>
    Value Update(Value old, string op, bool or, Node value, Action<Value> write)
    {
        if (op == null && RT.Truthy(old) == or)
            return old;
        var v = E(value);
        if (op != null)
            v = Operate(op, old, v);
        write(v);
        return v;
    }

    Value UpdateAttribute(Node n, Node receiver, string read, string write, string op, bool or, Node value)
    {
        var r = E(receiver);
        if (IsSafe(n) && r.IsNil)
            return r;
        bool own = receiver is SelfNode;
        return Update(Call(read, r, [], null, own), op, or, value, v => Call(write, r, [v], null, own));
    }

    Value UpdateElement(Node receiver, Node arguments, string op, bool or, Node value)
    {
        var r = E(receiver);
        var a = Args(ArgumentsOf(arguments));
        bool own = receiver is SelfNode;
        return Update(Element(r, a, own), op, or, value, v => SetElement(r, RT.AppArgs(a, v), own));
    }

    void SetIvar(string name, Value v) => RT.IvSet(new(name), Self, v);

    Value Ivar(string name) => RT.IvGet(new(name), Self);

    void SetConstant(Node n, string name, Value v) => RT.ConstWrite(Home, name, v, PlaceOf(n));

    void Assign(Node target, Value v)
    {
        switch (target)
        {
            case LocalVariableTargetNode x:
                Set(x.name, x.depth, v);
                break;
            case InstanceVariableTargetNode x:
                SetIvar(x.name, v);
                break;
            case GlobalVariableTargetNode x:
                RT.GvSet(x.name, v);
                break;
            case SplatNode { expression: { } x }:
                Assign(x, v);
                break;
        }
    }

    Value AssignAll(MultiWriteNode x)
    {
        var v = E(x.value);
        var all = RT.Masgn(v);
        for (int i = 0; i < x.lefts.Length; i++)
            Assign(x.lefts[i], RT.ArrAt(all, i));
        if (x.rest != null)
            Assign(x.rest, RT.ArrMid(all, x.lefts.Length, x.rights.Length));
        for (int i = 0; i < x.rights.Length; i++)
            Assign(x.rights[i], RT.ArrPost(all, x.lefts.Length, i, x.rights.Length));
        return v;
    }

    // ---- literals

    string EncodingOf(StringNode x) =>
        (x.Flags & StringFlags.FORCED_UTF8_ENCODING) != 0 ? "UTF-8"
        : (x.Flags & StringFlags.FORCED_BINARY_ENCODING) != 0 ? "BINARY"
        : unit.Encoding;

    Value Frozen(StringNode x)
    {
        using var _ = Allocations.ForLiteral();
        return RT.FrozenLit(System.Text.Encoding.Latin1.GetString(x.unescaped), EncodingOf(x));
    }

    Value Symbol(SymbolNode x)
    {
        using var _ = Allocations.ForLiteral();
        return RSymbol.Get(Name(x));
    }

    Value String(StringNode x) =>
        (x.Flags & StringFlags.FROZEN) != 0 ? Frozen(x)
        : EncodingOf(x) is var encoding && encoding == "UTF-8" && (x.Flags & StringFlags.MUTABLE) == 0 ? RT.StrLit(x.unescaped)
        : RT.StrLitIn(x.unescaped, encoding);

    string Name(Node n) =>
        NameText.Name(
            ((SymbolNode)n).unescaped,
            (n.Flags & SymbolFlags.FORCED_BINARY_ENCODING) != 0 ? REnc.Binary
                : (n.Flags & SymbolFlags.FORCED_UTF8_ENCODING) != 0 ? REnc.Utf8
                : REnc.Find(unit.Encoding) ?? REnc.Utf8
        );

    /// <summary>For alias and undef.</summary>
    string NameOf(Node n) => n is SymbolNode ? Name(n) : RT.Str(E(n));

    /// <summary>What goes into a string. The to_s of each comes before the next one is evaluated.</summary>
    Value[] Parts(Node whole, Node[] all, bool ofRegexp = false)
    {
        bool plain = !ofRegexp && unit.Encoding == "UTF-8";
        var parts = new List<Value>(all.Length + 1);
        if (!ofRegexp && !plain && all is [not StringNode]) // the encoding of the file is that of the string
            parts.Add(RT.StrLitIn([], unit.Encoding));
        foreach (var x in all)
        {
            var v = plain && x is StringNode s ? new RString(s.unescaped) : E(x);
            At = x.Line == whole.Line ? whole.Id : x.Id;
            parts.Add(RT.NeedsText(v) ? RT.OrThrow(RT.PartOrFail(v)) : v);
        }
        if (!ofRegexp)
            At = whole.Id; // for an error that they do not fit together
        return [.. parts];
    }

    /// <summary>Always the same object.</summary>
    Value Regexp(RegularExpressionNode x) =>
        unit.Encoding == "UTF-8" || Ascii.IsValid(x.unescaped) && !x.unescaped.AsSpan().Contains((byte)'\\')
            ? RT.RxOnce(unit.Literal(x, () => new RxLitSite()), System.Text.Encoding.UTF8.GetString(x.unescaped), Fn.RxF(x.Flags))
            : RT.RxOnceIn(unit.Literal(x, () => new RxLitSite()), System.Text.Encoding.Latin1.GetString(x.unescaped), unit.Encoding, Fn.RxF(x.Flags));

    // ---- classes

    Value Open(Node x, Node path, string name, Node superclass, bool isModule)
    {
        bool isIn = path is ConstantPathNode;
        var outer = path is not ConstantPathNode p ? RT.Nil : p.parent == null ? RT.TopConsts() : E(p.parent);
        var above = E(superclass);
        return RunIn(x, RT.OpenClassAt(outer, isIn, Home, name, above, superclass != null, isModule, PlaceOf(x)));
    }

    Value RunIn(Node x, RClass c) => RT.RunBody(new StepBody(plan.For(x)), c, Home);

    // ---- errors

    Value Begin(BeginNode x) => x.ensure_clause is EnsureNode { statements: var last } ? Ensure(() => Inner(x), last) : Inner(x);

    Value Inner(BeginNode x) => x.rescue_clause == null ? E(x.statements) : Rescue(x.statements, (RescueNode)x.rescue_clause, null, x.else_clause);

    Value Ensure(Func<Value> body, Node last)
    {
        var outer = RT.SaveError();
        int at = At;
        Value v = default;
        Exception error = null;
        try
        {
            v = body();
        }
        catch (Exception e)
        {
            Comes(e);
            error = e;
        }
        int failed = At;
        At = at;
        bool left = returned;
        returned = false;
        if (error != null)
            RT.SetErrorOrRestore(error, outer);
        E(last);
        returned = left;
        if (error != null)
            GoesOn(error, failed);
        RT.Rethrow(error);
        return v;
    }

    /// <param name="modifier">For a rescue b. Else null.</param>
    Value Rescue(Node body, RescueNode clause, Node modifier, Node others)
    {
        var outer = RT.SaveError();
        int at = At;
        Exception error;
        try
        {
            var v = E(body);
            if (others == null || returned)
                return v;
            error = null;
        }
        catch (Exception e) when (e is not Unwind)
        {
            Comes(e);
            error = e;
        }
        if (error == null)
            return E(others);
        int failed = At;
        var x = RT.ExcVal(error);
        At = at;
        var then = modifier;
        if (modifier != null ? !RT.IsStdErr(x) : (clause = Fitting(clause, x)) == null)
        {
            GoesOn(error, failed);
            RT.Rethrow(error);
        }
        Taken();
        RT.Rescued(x);
        if (clause != null)
        {
            if (clause.reference != null)
                Assign(clause.reference, x);
            then = clause.statements;
        }
        try
        {
            var result = E(then);
            RT.RestoreError(outer);
            return result;
        }
        catch (Unwind)
        {
            RT.RestoreError(outer);
            throw;
        }
    }

    RescueNode Fitting(RescueNode clause, Value error)
    {
        for (; clause != null; clause = (RescueNode)clause.subsequent)
            if (clause.exceptions.Length == 0 ? RT.IsStdErr(error) : clause.exceptions.Any(c => RT.RescueMatch(c is SplatNode s ? new(RT.ToA(E(s.expression))) : E(c), error)))
                return clause;
        return null;
    }

    // ---- all else

    Value Case(CaseNode x)
    {
        var v = E(x.predicate);
        foreach (WhenNode w in x.conditions)
            foreach (var c in w.conditions)
                if (Fits(c))
                    return E(w.statements);
        return E(x.else_clause);

        bool Fits(Node c) =>
            c is SplatNode s
                ? E(s.expression) is var all && (x.predicate == null ? RT.AnyTruthy(all) : RT.CaseSplatFor(all, v, null, Cell()))
                : E(c) is var one && (x.predicate == null ? RT.Truthy(one) : RT.CaseEqFor(one, v, null, Cell()));
    }

    string Defined(Node n) =>
        n switch
        {
            ConstantReadNode x => RT.ConstDef(Home, x.name) ? "constant" : null,
            ConstantPathNode x => RT.ConstAtDefined(RT.TopConsts(), x.name) ? "constant" : null,
            LocalVariableReadNode => "local-variable",
            InstanceVariableReadNode x => RT.IvDef(Self, x.name) ? "instance-variable" : null,
            ClassVariableReadNode x => RT.CvDef(Home, x.name) ? "class variable" : null,
            GlobalVariableReadNode x => RT.GvDef(x.name) ? "global-variable" : null,
            YieldNode => Block != null ? "yield" : null,
            CallNode x => RT.DefdM(Self, x.name, true) ? "method" : null,
            _ => RT.SuperDef(Self, Home) ? "super" : null,
        };

    Value ValueOfReturn(Node arguments)
    {
        var all = ArgumentsOf(arguments);
        return all.Length == 0 ? RT.Nil
            : all is [not SplatNode and var only] ? E(only)
            : RT.ArrLit(Args(all));
    }

    /// <summary>Evaluates a node. If it raises an error, At stays there.</summary>
    Value E(Node n)
    {
        if (n == null)
            return RT.Nil;
        Compiler.NeedStack();
        int around = At;
        At = n.Id;
        var v = ValueOf(n);
        At = around;
        return v;
    }

    /// <summary>A::B::C. An error in a part belongs to the whole, because CRuby finds such a constant at once.</summary>
    Value ConstantIn(ConstantPathNode x) =>
        RT.ConstAt(
            x.parent switch
            {
                null => RT.TopConsts(),
                ConstantReadNode first when Fn.IsPath(x) => RT.Const(new(first.name), Home),
                ConstantPathNode rest when Fn.IsPath(x) => ConstantIn(rest),
                var module => E(module),
            },
            x.name
        );

    Value ValueOf(Node n)
    {
        switch (n)
        {
            case NilNode:
                return RT.Nil;
            case StatementsNode x:
            {
                var v = RT.Nil;
                foreach (var y in x.body)
                {
                    v = E(y);
                    if (returned)
                        break;
                }
                return v;
            }
            case CallNode x:
                return isRecorded && x.Reported ? Recorded(x) : Call(x);
            case SelfNode:
                return Self;
            case TrueNode:
                return true;
            case FalseNode:
                return false;
            case IntegerNode x:
                return Fn.Fixnum(x) ?? unit.Literal(x, () => Fn.Number(x));
            case FloatNode x:
                return x.value;
            case RationalNode or ImaginaryNode:
                return unit.Literal(n, () => Fn.Number(n));
            case StringNode x:
                return String(x);
            case SymbolNode x:
                return Symbol(x);
            case InterpolatedStringNode { parts: [StringNode first, ..] } x when x.parts.All(q => q is StringNode && q.Flags == first.Flags):
                return String(
                    new()
                    {
                        Flags =
                            (first.Flags & ~(StringFlags.FROZEN | StringFlags.MUTABLE))
                            | ((x.Flags & InterpolatedStringNodeFlags.FROZEN) != 0 ? StringFlags.FROZEN : 0)
                            | ((x.Flags & InterpolatedStringNodeFlags.MUTABLE) != 0 ? StringFlags.MUTABLE : 0),
                        unescaped = [.. x.parts.SelectMany(q => ((StringNode)q).unescaped)],
                    }
                );
            case InterpolatedStringNode x:
                return RT.StrCat(Parts(x, x.parts));
            case InterpolatedSymbolNode x:
                return RT.SymOf(RT.StrCat(Parts(x, x.parts)));
            case EmbeddedStatementsNode x:
                return E(x.statements);
            case EmbeddedVariableNode x:
                return E(x.variable);
            case RegularExpressionNode x:
                return Regexp(x);
            case InterpolatedRegularExpressionNode x:
                return RT.RxDyn(Parts(x, x.parts, true), Fn.RxF(x.Flags));
            case ArrayNode { elements: [.., KeywordHashNode] } x:
                return RT.ArrLit(RT.HashInArray(Args(x.elements, true)));
            case ArrayNode x:
                return RT.ArrLit(Args(x.elements));
            case HashNode x:
                return Hash(x.elements, false, false);
            case KeywordHashNode x:
                return Hash(x.elements, true, true);
            case ImplicitNode x:
                return E(x.value);
            case RangeNode x:
            {
                var from = E(x.left);
                var to = E(x.right);
                bool open = (x.Flags & RangeFlags.EXCLUDE_END) != 0;
                return Fn.Fixnum(x.left) != null && Fn.Fixnum(x.right) != null ? new(unit.Literal(x, () => Fn.RangeOf(x))) : RT.RangeLit(from, to, open);
            }
            case SourceFileNode when PackedGems.IsPlaceholder(unit.File):
                return RT.DirOf(unit.File + "/-");
            case SourceFileNode x:
                return (x.Flags & StringFlags.FROZEN) != 0 ? RT.StrV(unit.File) : RT.FileLit(unit.File);
            case SourceLineNode:
                return (long)n.Line;
            case SourceEncodingNode:
                return RT.SrcEnc(unit.Encoding);
            case ParenthesesNode x:
                return E(x.body);
            case IfNode x:
                return E(RT.Truthy(E(x.predicate)) ? x.statements : x.subsequent);
            case UnlessNode x:
                return E(RT.Truthy(E(x.predicate)) ? x.else_clause : x.statements);
            case ElseNode x:
                return E(x.statements);
            case AndNode x:
                return E(x.left) is var a && RT.Truthy(a) ? E(x.right) : a;
            case OrNode x:
                return E(x.left) is var o && RT.Truthy(o) ? o : E(x.right);
            case CaseNode x:
                return Case(x);
            case LocalVariableReadNode x:
                return Get(x.name, x.depth);
            case InstanceVariableReadNode x:
                return Ivar(x.name);
            case GlobalVariableReadNode x:
                if (Compiler.IsMatchVariable(x.name))
                    RT.UseMatch(Cell());
                return RT.GvGet(x.name);
            case ClassVariableReadNode x:
                return RT.CvGet(Home, x.name);
            case NumberedReferenceReadNode { number: 0 }:
                return RT.Nil;
            case NumberedReferenceReadNode x:
                RT.UseMatch(Cell());
                return RT.NthRef((int)x.number);
            case BackReferenceReadNode x:
                RT.UseMatch(Cell());
                return RT.BackRef(x.name);
            case ConstantReadNode x:
                return RT.Const(new(x.name), Home);
            case ConstantPathNode x:
                return ConstantIn(x);
            case LocalVariableWriteNode x:
            {
                var v = E(x.value);
                Set(x.name, x.depth, v);
                return v;
            }
            case InstanceVariableWriteNode x:
            {
                var v = E(x.value);
                SetIvar(x.name, v);
                return v;
            }
            case GlobalVariableWriteNode x:
            {
                var v = E(x.value);
                RT.GvSet(x.name, v);
                return v;
            }
            case ClassVariableWriteNode x:
            {
                var v = E(x.value);
                RT.CvSet(Home, x.name, v);
                return v;
            }
            case ConstantWriteNode x:
            {
                var v = E(x.value);
                SetConstant(x, x.name, v);
                return v;
            }
            case ConstantPathWriteNode { target: ConstantPathNode to } x:
            {
                var parent = to.parent == null ? RT.TopConsts() : E(to.parent);
                var v = E(x.value);
                RT.ConstWriteAt(parent, to.name, v, PlaceOf(to));
                return v;
            }
            case MultiWriteNode x:
                return AssignAll(x);
            case LocalVariableOperatorWriteNode x:
                return Update(Get(x.name, x.depth), x.binary_operator, false, x.value, v => Set(x.name, x.depth, v));
            case LocalVariableOrWriteNode x:
                return Update(Get(x.name, x.depth), null, true, x.value, v => Set(x.name, x.depth, v));
            case LocalVariableAndWriteNode x:
                return Update(Get(x.name, x.depth), null, false, x.value, v => Set(x.name, x.depth, v));
            case InstanceVariableOperatorWriteNode x:
                return Update(Ivar(x.name), x.binary_operator, false, x.value, v => SetIvar(x.name, v));
            case InstanceVariableOrWriteNode x:
                return Update(Ivar(x.name), null, true, x.value, v => SetIvar(x.name, v));
            case InstanceVariableAndWriteNode x:
                return Update(Ivar(x.name), null, false, x.value, v => SetIvar(x.name, v));
            case GlobalVariableOperatorWriteNode x:
                return Update(RT.GvGet(x.name), x.binary_operator, false, x.value, v => RT.GvSet(x.name, v));
            case GlobalVariableOrWriteNode x:
                return Update(RT.GvPeek(x.name), null, true, x.value, v => RT.GvSet(x.name, v));
            case ClassVariableOperatorWriteNode x:
                return Update(RT.CvGet(Home, x.name), x.binary_operator, false, x.value, v => RT.CvSet(Home, x.name, v));
            case ClassVariableOrWriteNode x:
                return Update(RT.CvDef(Home, x.name) ? RT.CvGet(Home, x.name) : RT.Nil, null, true, x.value, v => RT.CvSet(Home, x.name, v));
            case ConstantOrWriteNode x:
                return Update(RT.ConstDef(Home, x.name) ? RT.Const(new(x.name), Home) : RT.Nil, null, true, x.value, v => SetConstant(x, x.name, v));
            case CallOperatorWriteNode x:
                return UpdateAttribute(x, x.receiver, x.read_name, x.write_name, x.binary_operator, false, x.value);
            case CallOrWriteNode x:
                return UpdateAttribute(x, x.receiver, x.read_name, x.write_name, null, true, x.value);
            case CallAndWriteNode x:
                return UpdateAttribute(x, x.receiver, x.read_name, x.write_name, null, false, x.value);
            case IndexOperatorWriteNode x:
                return UpdateElement(x.receiver, x.arguments, x.binary_operator, false, x.value);
            case IndexOrWriteNode x:
                return UpdateElement(x.receiver, x.arguments, null, true, x.value);
            case IndexAndWriteNode x:
                return UpdateElement(x.receiver, x.arguments, null, false, x.value);
            case YieldNode x:
                return Yield(x);
            case SuperNode x:
                return Super(x, Args(ArgumentsOf(x.arguments)), x.block);
            case ForwardingSuperNode x:
                return Super(x, OwnArguments(), x.block);
            case ReturnNode x:
            {
                var v = ValueOfReturn(x.arguments);
                if (Own is { Lambda: false })
                    v = RT.Return(Target(), v); // or an error, for which there can be a rescue here
                returned = true;
                return v;
            }
            case NextNode x:
            {
                var v = ValueOfReturn(x.arguments);
                returned = true;
                return v;
            }
            case BreakNode x:
            {
                var v = RT.Break(Own, ValueOfReturn(x.arguments));
                returned = true;
                return v;
            }
            case BeginNode x:
                return Begin(x);
            case RescueModifierNode x:
                return Rescue(x.expression, null, x.rescue_expression, null);
            case LambdaNode:
            {
                var p = Make(n);
                RT.SetLambda(p);
                return RT.ProcVal(p);
            }
            case ItLocalVariableReadNode:
                return Get("it", 0);
            case DefinedNode x:
                return Defined(x.value) is { } word ? RT.StrV(word) : RT.Nil;
            case DefNode x:
            {
                var receiver = E(x.receiver);
                var m = unit.Method(x, plan.Scope);
                return x.receiver != null ? RT.DefS(m, Home, receiver, x.name) : RT.DefM(m, Home, Own, Self, x.name);
            }
            case ClassNode x:
                return Open(x, x.constant_path, x.name, x.superclass, false);
            case ModuleNode x:
                return Open(x, x.constant_path, x.name, null, true);
            case SingletonClassNode x:
            {
                var of = E(x.expression);
                return RunIn(x, RT.SingV(of));
            }
            case AliasMethodNode x:
            {
                string name = NameOf(x.new_name),
                    old = NameOf(x.old_name);
                RT.AliasM(Home, name, old);
                return RT.Nil;
            }
            case UndefNode x:
                foreach (var y in x.names)
                {
                    var name = NameOf(y);
                    RT.UndefM(Home, name);
                }
                return RT.Nil;
            default:
                throw new InvalidOperationException(n.GetType().Name); // StepCheck should not have let it pass
        }
    }
}
