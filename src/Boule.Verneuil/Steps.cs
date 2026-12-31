using System.Runtime.CompilerServices;
using System.Text;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// What runs step by step: strings for eval and the like, the classes in them, and the first calls of the methods that they define. Most of
/// these run once or twice, and then compiling them takes a hundred times as long as running them. See "Code that runs step by step" in
/// docs/architecture.md.
/// </summary>
/// <remarks>
/// It takes only code without blocks, loops and rescue, and leaves all else to the compiler. So nothing in it can run long, and it never has to
/// change to compiled code halfway.
/// </remarks>
sealed class StepUnit
{
    readonly Compiler compiler;
    readonly BindObj binding; // null for a method
    readonly string via;
    readonly Func<int, string[]> variablesAt;

    StepUnit(Compiler c, BindObj b, string by, Func<int, string[]> variables) => (compiler, binding, via, variablesAt) = (c, b, by, variables);

    internal string File => compiler.File;
    internal string Encoding => compiler.enc;
    internal BindObj Binding => binding;

    /// <summary>For what is the same object each time.</summary>
    internal T Literal<T>(Node n, Func<T> make) => compiler.Literal(n, make);

    /// <summary>The code for a string, or null if it has to be compiled.</summary>
    internal static Proc For(ProgramNode root, Compiler compiler, BindObj b, string via, Func<int, string[]> variablesAt, bool inMethod)
    {
        if (
            root.Refines || root.MentionsTracePoint || root.CallsDebugger || root.LoadsDebugger || b.Home.Refs != null || !RT.MayStep || Compiler.NoLazy
            || compiler.File == FrameInfo.Prelude
            || !new StepCheck(b, null).Allows(root.statements)
        )
            return null;
        if (root.WantsTraces)
            RT.NeedTraces();
        var unit = new StepUnit(compiler, b, via, variablesAt);
        var scope = new Scope { N = root, Block = true, P = b.S };
        return new StepProc(unit, root, unit.InfoFor(root, scope), scope, inMethod) { Self = b.Self, Home = b.Home, OuterBlk = b.Blk };
    }

    internal static StepUnit ForMethods(Compiler c) => new(c, null, null, c.VariablesAtNode);

    internal FrameInfo InfoFor(Node body, Scope s) => InfoFor(body, Compiler.FrameLabel(s));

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
}

/// <summary>The code of a string.</summary>
sealed class StepProc(StepUnit unit, ProgramNode root, FrameInfo info, Scope scope, bool inMethod) : Proc, ISteps
{
    public FrameInfo Info => info;

    Value Run(Value self) =>
        new Stepper(unit, info, scope, root.locals, root.statements) { Self = self, Home = Home, Block = OuterBlk, Own = this, InMethod = inMethod }.Run();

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

/// <summary>The body of a class or module in a string.</summary>
sealed class StepBody(StepUnit unit, FrameInfo info, Scope scope, string[] locals, Node body) : Code, ISteps
{
    public FrameInfo Info => info;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => new Stepper(unit, info, scope, locals, body) { Self = s, Home = this }.Run();
}

/// <summary>Whether code can run step by step.</summary>
/// <param name="b">For a string: with the variables around it.</param>
/// <param name="method">For a method.</param>
sealed class StepCheck(BindObj b, DefNode method)
{
    int bodies; // the classes around the code

    internal static bool AllowsMethod(DefNode d) =>
        d.Types == null
        && (d.parameters == null || d.parameters is ParametersNode ps && AllowsParameters(d, ps))
        && (d.body == null || new StepCheck(null, d).Allows(d.body));

    static bool AllowsParameters(DefNode d, ParametersNode ps) =>
        ps.requireds.Concat(ps.posts).All(p => p is RequiredParameterNode)
        && ps.rest is null or RestParameterNode
        && ps.keywords.Length == 0
        && ps.keyword_rest is null or ForwardingParameterNode
        && !ps.requireds.Concat(ps.optionals).Concat(ps.posts).Append(ps.rest).Append(ps.block).Any(p => p != null && Compiler.PNames(p).First() is { } name && Compiler.IsRepeated(ps, p, name))
        && ps.optionals.All(p => new StepCheck(null, d).Takes(((OptionalParameterNode)p).value));

    /// <summary>As Takes, for code whose value is that of the body or used by nobody: there a return is possible.</summary>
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
            ReturnNode x => method != null && Takes(x.arguments),
            _ => Takes(n),
        };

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
    bool Has(string name, uint depth) => depth == 0 || b != null && bodies == 0 && RT.BLocal(b, name, true).Item2 != null;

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
                return x.name != "Primitive";
            case StatementsNode or ParenthesesNode or ArgumentsNode or ArrayNode or HashNode or KeywordHashNode or AssocNode or RangeNode or ImplicitNode:
            case InterpolatedStringNode or InterpolatedSymbolNode or EmbeddedStatementsNode or EmbeddedVariableNode or ConstantPathNode:
            case IfNode or UnlessNode or ElseNode or AndNode or OrNode or CaseNode or WhenNode:
            case InstanceVariableWriteNode or InstanceVariableOperatorWriteNode or InstanceVariableOrWriteNode or InstanceVariableAndWriteNode:
            case ClassVariableWriteNode or ClassVariableOperatorWriteNode or ClassVariableOrWriteNode:
            case ConstantWriteNode or ConstantPathWriteNode or ConstantOrWriteNode:
            case CallOperatorWriteNode or CallOrWriteNode or CallAndWriteNode:
                return TakesParts(n);
            case AliasMethodNode or UndefNode:
                return method == null && TakesParts(n);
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
            case YieldNode or SuperNode { block: null or BlockArgumentNode } or ForwardingSuperNode { block: null or BlockArgumentNode } when method != null:
                return TakesParts(n);
            case DefinedNode x:
                return TakesDefined(x.value);
            case DefNode x:
                return method == null && Takes(x.receiver);
            case ClassNode x when method == null:
                return Takes((x.constant_path as ConstantPathNode)?.parent) && Takes(x.superclass) && TakesBody(x.body);
            case ModuleNode x when method == null:
                return Takes((x.constant_path as ConstantPathNode)?.parent) && TakesBody(x.body);
            case SingletonClassNode x when method == null:
                return Takes(x.expression) && TakesBody(x.body);
            default:
                return false;
        }
    }

    bool TakesTargets(MultiWriteNode x) =>
        x.lefts.Concat(x.rights).Append(x.rest).All(t => (t is SplatNode { expression: { } inner } ? inner : t) is not LocalVariableTargetNode v || Has(v.name, v.depth));

    /// <summary>What needs more than a method that it calls: the variables here, or the visibility.</summary>
    static bool TakesCall(CallNode c)
    {
        if (
            c.block is not (null or BlockArgumentNode)
            || c.name is "using" or "refine" or "import_methods"
            || Compiler.Evaluates(c) != null
            || Compiler.EvaluatesString(c) != null
            || Compiler.AsksOther(c)
            || Compiler.TakesEval(c)
            || Compiler.MaySendEval(c)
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
            LocalVariableReadNode or InstanceVariableReadNode or ClassVariableReadNode or YieldNode or SuperNode or ForwardingSuperNode => true,
            GlobalVariableReadNode x => !Compiler.IsMatchVariable(x.name),
            CallNode x => x is { receiver: null, arguments: null, block: null },
            _ => false,
        };
}

/// <summary>Runs a body by walking its tree. It does what the code from Fn does, in the same order.</summary>
sealed class Stepper(StepUnit unit, FrameInfo info, Scope scope, string[] names, Node body) : StepFrame(info)
{
    internal Value Self;
    internal Code Home;
    internal Proc Block; // of the method
    internal Proc Own; // the code of the string itself, which is a block
    internal bool InMethod;
    internal DefNode Method;
    internal Value[] Arguments;

    readonly Value[] variables = Nils(names.Length);
    Value rest, // for a * or ... without a name
        cell;
    bool returned;

    static Value[] Nils(int n)
    {
        if (n == 0)
            return [];
        var all = new Value[n];
        Array.Fill(all, RT.Nil);
        return all;
    }

    protected override Value Body()
    {
        if (Method?.parameters is ParametersNode ps)
            Bind(ps);
        return E(body);
    }

    // ---- variables

    Value Get(string name, uint depth) => depth == 0 ? variables[Array.IndexOf(names, name)] : Outer(name).Get();

    void Set(string name, uint depth, Value v)
    {
        if (depth == 0)
            variables[Array.IndexOf(names, name)] = v;
        else
            Outer(name).Set(v);
    }

    ref Slot Outer(string name)
    {
        var (variables, field) = RT.BLocal(unit.Binding, name, true);
        return ref CapturedLocal.Slot(variables, field);
    }

    void Bind(ParametersNode ps)
    {
        int req = ps.requireds.Length,
            opt = ps.optionals.Length,
            post = ps.posts.Length;
        Value none = default;
        var a = ps.keyword_rest is ForwardingParameterNode
            ? RT.BindForwarding(Arguments, req, opt, out rest)
            : RT.Bind(Arguments, null, req, opt, post, ps.rest != null, false, ref none);
        for (int i = 0; i < req; i++)
            Set(((RequiredParameterNode)ps.requireds[i]).name, 0, a[i]);
        for (int i = 0; i < opt; i++)
        {
            var p = (OptionalParameterNode)ps.optionals[i];
            Set(p.name, 0, req + i < a.Length - post ? a[req + i] : E(p.value));
        }
        if (ps.rest is RestParameterNode r)
        {
            var all = RT.RestOf(a, req + opt, post);
            if (r.name == null)
                rest = all;
            else
                Set(r.name, 0, all);
        }
        for (int i = 0; i < post; i++)
            Set(((RequiredParameterNode)ps.posts[i]).name, 0, a[a.Length - post + i]);
        if (ps.block is BlockParameterNode { name: { } block })
            Set(block, 0, RT.ProcVal(Block));
    }

    /// <summary>The $~ and $_ of this code, for the thread that runs it.</summary>
    Value Cell()
    {
        if (cell.O == null)
            cell = unit.Binding != null && Own != null ? RT.CellOf(unit.Binding) : RT.NewCell(false, null);
        return RT.CellHere(cell);
    }

    // ---- calls

    static Node[] ArgumentsOf(Node n) => (n as ArgumentsNode)?.arguments ?? [];

    Value[] Args(Node[] all, bool inArray = false)
    {
        if (all is [.. var before, ForwardingArgumentsNode])
            return RT.NamedOrHash(null, RT.Forward(before.Length == 0 ? null : Args(before), rest, RT.Nil));
        if (!Array.Exists(all, x => x is SplatNode or KeywordHashNode))
            return Array.ConvertAll(all, E);
        Value[] a = [];
        foreach (var x in all)
            a = x switch
            {
                SplatNode s => RT.SplatArgs(a, s.expression == null ? rest : E(s.expression)),
                KeywordHashNode h => RT.AppArgs(a, Hash(h.elements, true, !inArray)),
                _ => RT.AppArgs(a, E(x)),
            };
        return RT.KwArgs(a);
    }

    Value Hash(Node[] all, bool keywords, bool ofCall)
    {
        if (ofCall && all is [AssocSplatNode only])
            return RT.KwOnly(E(only.value));
        var h = RT.HashNew();
        foreach (var x in all)
            if (x is AssocNode a)
            {
                var key = E(a.key);
                RT.HashPut(h, key, E(a.value));
            }
            else
                RT.HashMerge(h, E(((AssocSplatNode)x).value));
        return keywords ? RT.KwMark(h) : h;
    }

    Proc BlockOf(Node n) =>
        n is not BlockArgumentNode x ? null
        : x.expression == null ? Block
        : RT.ToProc(E(x.expression));

    Value Call(string name, Value r, Value[] a, Proc p = null, bool fcall = false, bool vcall = false, int shape = -1)
    {
        var m = RT.FindOnce(r, name, Self, fcall, vcall);
        return Call(p == null ? m : RT.Given(m, p, shape), r, a, p);
    }

    Value Call(Code m, Value r, Value[] a, Proc p)
    {
        bool keeps = RT.NeedsCell(m) && RT.UseCell(m, Cell());
        var v = a.Length switch
        {
            0 => m.Call0(r, p),
            1 => m.Call1(r, p, a[0]),
            2 => m.Call2(r, p, a[0], a[1]),
            3 => m.Call3(r, p, a[0], a[1], a[2]),
            _ => m.CallN(r, p, a),
        };
        if (keeps)
            RT.KeepMatch(Cell());
        return RT.Un(v);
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

    static bool IsSafe(Node n) => (n.Flags & CallNodeFlags.SAFE_NAVIGATION) != 0;

    Value Call(CallNode c)
    {
        var given = ArgumentsOf(c.arguments);
        if (c is { receiver: StringNode literal, name: "freeze", arguments: null, block: null } && !IsSafe(c) && RT.FreezesLiterals(null))
            return Frozen(literal);
        if (c is { receiver: ConstantReadNode { name: "Module" } or ConstantPathNode { parent: null, name: "Module" }, name: "nesting" or "constants", block: null } && given.Length == 0)
            return c.name == "nesting" ? RT.Nesting(E(c.receiver), Home) : RT.ConstantsHere(E(c.receiver), Home);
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
            return r;
        var a = Args(given);
        var written = (c.Flags & CallNodeFlags.ATTRIBUTE_WRITE) != 0 ? a[^1] : default; // now, because the method can change the array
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
        bool asks = Compiler.AsksForPlace(c);
        if (asks)
            RT.CallFrom(Home, PlaceOf(c));
        var v = Call(c.name, r, a, p, c.receiver == null || (c.Flags & CallNodeFlags.IGNORE_VISIBILITY) != 0, (c.Flags & CallNodeFlags.VARIABLE_CALL) != 0, p == null ? -1 : Fn.ShapeOf(given, c.block));
        if (asks)
            v = RT.CallDone(v);
        if ((c.Flags & CallNodeFlags.ATTRIBUTE_WRITE) != 0)
            return written;
        if (c.receiver is not (null or SelfNode))
            return v;
        if (Compiler.SetsVisibility(c) is { } visibility)
            v = RT.VisibilityAround(v, Self, visibility, Home, !InMethod ? 2 : Own != null ? 1 : 0);
        if (Method == null && Compiler.MakesMethods(c) is { } maker)
            v = RT.DefinedHere(v, Self, maker, Home);
        if (c is { name: "attr" or "attr_reader" or "attr_writer" or "attr_accessor", block: null, arguments: not null })
            v = RT.AttributesHere(v, Self, c.name, Home, c.Line);
        return v;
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
            return RT.NamedOrHash(null, RT.Forward([.. ps.requireds.Concat(ps.optionals).Select(Of)], rest, RT.Nil));
        var a = ps.requireds.Concat(ps.optionals).Select(Of).ToArray();
        if (ps.rest is RestParameterNode r)
            a = RT.SplatArgs(a, r.name == null ? rest : Get(r.name, 0));
        foreach (var p in ps.posts)
            a = RT.AppArgs(a, Of(p));
        return ps.rest != null ? RT.KwArgs(a) : a;

        Value Of(Node p) => Get(p is OptionalParameterNode o ? o.name : ((RequiredParameterNode)p).name, 0);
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

    Value Frozen(StringNode x) => RT.FrozenLit(System.Text.Encoding.Latin1.GetString(x.unescaped), EncodingOf(x));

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
        return [.. parts];
    }

    Value Regexp(RegularExpressionNode x) =>
        unit.Encoding == "UTF-8" || Ascii.IsValid(x.unescaped) && !x.unescaped.AsSpan().Contains((byte)'\\')
            ? RT.RxOnce(unit.Literal(x, () => new RxLitSite()), System.Text.Encoding.UTF8.GetString(x.unescaped), Fn.RxF(x.Flags))
            : RT.RxOnceIn(unit.Literal(x, () => new RxLitSite()), System.Text.Encoding.Latin1.GetString(x.unescaped), unit.Encoding, Fn.RxF(x.Flags));

    // ---- classes

    Value Open(Node x, Node path, string name, Node superclass, string[] locals, Node body, bool isModule)
    {
        bool isIn = path is ConstantPathNode;
        var outer = path is not ConstantPathNode p ? RT.Nil : p.parent == null ? RT.TopConsts() : E(p.parent);
        var above = E(superclass);
        return RunIn(x, RT.OpenClassAt(outer, isIn, Home, name, above, superclass != null, isModule, PlaceOf(x)), locals, body);
    }

    Value RunIn(Node x, RClass c, string[] locals, Node body)
    {
        var inside = new Scope { N = x, P = scope };
        return RT.RunBody(new StepBody(unit, unit.InfoFor(x, inside), inside, locals, body), c, Home);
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
                return Call(x);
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
                return RSymbol.Get(Name(x));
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
                return Fn.Fixnum(x.left) != null && Fn.Fixnum(x.right) != null ? new(unit.Literal(x, () => new RRange(from, to, open))) : RT.RangeLit(from, to, open);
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
                returned = true;
                return v;
            }
            case DefinedNode x:
                return Defined(x.value) is { } word ? RT.StrV(word) : RT.Nil;
            case DefNode x:
            {
                var receiver = E(x.receiver);
                var m = unit.Method(x, scope);
                return x.receiver != null ? RT.DefS(m, Home, receiver, x.name) : RT.DefM(m, Home, Own, Self, x.name);
            }
            case ClassNode x:
                return Open(x, x.constant_path, x.name, x.superclass, x.locals, x.body, false);
            case ModuleNode x:
                return Open(x, x.constant_path, x.name, null, x.locals, x.body, true);
            case SingletonClassNode x:
            {
                var of = E(x.expression);
                return RunIn(x, RT.SingV(of), x.locals, x.body);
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
