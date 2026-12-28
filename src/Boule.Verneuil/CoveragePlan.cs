using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// Which places in a file the library `coverage` counts. CRuby's answer depends on the instructions it makes: a line counts if the first
/// instruction after the start of a statement is in it. So this goes through the tree as CRuby's compiler does and notes the lines of the
/// instructions, without what they do.
/// </summary>
sealed class CoveragePlan
{
    enum Kind : byte
    {
        Start, // of a statement
        Code,
        Jump,
        Label,
    }

    readonly record struct Item(Kind Kind, int Number = 0, Node Node = null); // the number of a line or label

    /// <summary>The line that a node counts when it begins.</summary>
    public readonly Dictionary<Node, int> Lines = new(ReferenceEqualityComparer.Instance);

    /// <summary>Lines that only the second copy of the code of an ensure has, for errors. They are in the result, but Boule does not count them.</summary>
    public readonly HashSet<int> Never = [];

    bool onlyForErrors;

    /// <summary>The counters of the branches of a node. Those of the code in a branch can be between them.</summary>
    public readonly Dictionary<Node, List<int>> Branches = new(ReferenceEqualityComparer.Instance);

    readonly HashSet<Node> known = new(ReferenceEqualityComparer.Instance); // the code of ensure is there twice

    /// <summary>The conditions with their branches, in the order of CRuby.</summary>
    public readonly List<CoveredCondition> Conditions = [];

    readonly int[] starts; // of the lines, in bytes
    readonly int firstLine;
    List<Item> code = [],
        before = []; // BEGIN { }
    int last, // the line of the last statement: only the first one in a line counts
        labels,
        counters;

    CoveragePlan(int[] starts, int firstLine) => (this.starts, this.firstLine) = (starts, firstLine);

    /// <summary>Where the counts go.</summary>
    public CoveredFile File { get; private set; }

    readonly Dictionary<Node, CoveredMethod> methods = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<Node, int> places = new(ReferenceEqualityComparer.Instance);

    /// <summary>What the branches count with.</summary>
    public long[] Counters { get; private set; }

    /// <summary>Which places have run, if only that counts.</summary>
    public bool[] Seen { get; private set; }

    /// <summary>The plan for a file, or for the source of an eval, that is about to be compiled. Null if nobody counts.</summary>
    /// <param name="named">False if eval was called without a file name. CRuby has a result for that, but does not look for lines and branches.</param>
    public static CoveragePlan For(ProgramNode program, string path, int firstLine = 1, bool isEval = false, bool named = true)
    {
        if (!CoveredFile.IsSetUp)
            return null;
        CoveragePlan OnlyMethods(CoveredFile of) =>
            of != null && (CoveredFile.Mode & CoveredFile.Modes.Methods) != 0 ? new(program.LineStarts, firstLine) { File = of } : null;
        // methods count for the file that they say they are from
        if (isEval && !CoveredFile.CoversEval)
            return OnlyMethods(CoveredFile.Known(path));
        // CRuby does not count a last line without a line end
        int lines = program.LineStarts.Length - 1 + firstLine - 1;
        if (lines < 0 || CoveredFile.Of(path, lines, isEval) is not { } file) // the source of an eval can end before line 1
            return null;
        if (!named)
            return OnlyMethods(file);
        var plan = Of(program, firstLine);
        plan.File = file;
        plan.Counters = new long[plan.counters];
        plan.Seen = new bool[plan.Lines.Count];
        foreach (var n in plan.Lines.Keys)
            plan.places[n] = plan.places.Count;
        file.Add(plan.Lines.Values.Concat(plan.Never), plan.Conditions, plan.Counters);
        return plan;
    }

    /// <summary>The number of the counter for a branch of a node, or null if there is none.</summary>
    public int? CounterOf(Node n, int branch) => Branches.TryGetValue(n, out var all) ? all[branch] : null;

    /// <summary>The compiler has made a node that does the same as one of the program.</summary>
    public void StandsFor(Node made, Node original)
    {
        if (Branches.TryGetValue(original, out var all))
            Branches[made] = all;
    }

    public int PlaceForOnce(Node n) => places[n];

    /// <summary>A def or a block, which can become a method.</summary>
    public CoveredMethod MethodOf(Node n)
    {
        lock (methods)
            return methods.TryGetValue(n, out var known) ? known : methods[n] = new(File, n is LambdaNode x ? PlaceOf(x.parameters?.Start ?? x.Start + "->".Length, x.Start + x.Len) : PlaceOf(n));
    }

    public static CoveragePlan Of(ProgramNode program, int firstLine)
    {
        var plan = new CoveragePlan(program.LineStarts, firstLine);
        plan.Add(program.statements, false);
        plan.Code(plan.last);
        plan.code.InsertRange(0, plan.before);
        plan.Finish();
        return plan;
    }

    /// <summary>The lines alone, for the events of a TracePoint, which CRuby has at the same places.</summary>
    /// <param name="code">A program, a method or a block.</param>
    public static Dictionary<Node, int> LinesOf(Node code)
    {
        if (code is ProgramNode program)
            return Of(program, 1).Lines;
        var plan = new CoveragePlan(null, 1);
        if (code is BlockNode block)
            plan.Block(block, block.parameters, block.body);
        else
            plan.Add(code, false);
        return plan.Lines;
    }

    /// <summary>Where a node is, as CRuby gives it: lines from 1, columns in bytes from 0.</summary>
    public CodePlace PlaceOf(Node n) => PlaceOf(n.Start, n.Start + n.Len);

    CodePlace PlaceOf(int start, int end)
    {
        if (starts == null)
            return default;
        var (line, column) = At(start);
        var (lastLine, lastColumn) = At(end);
        return new(line, column, lastLine, lastColumn);
    }

    (int, int) At(int offset)
    {
        int i = Array.BinarySearch(starts, offset);
        if (i < 0)
            i = ~i - 1;
        return (i + firstLine, offset - starts[i]);
    }

    /// <summary>A method, block, class, rescue clause or the program: what is an instruction sequence of its own.</summary>
    void Part(Node n, Action add)
    {
        var (outer, line) = (code, last);
        (code, last) = ([], 0);
        add();
        Code(starts != null ? At(n.Start + n.Len).Item1 : n is DefNode method ? method.LastLine : n is BlockNode block ? block.LastLine : n.Line); // at the end it leaves
        Finish();
        (code, last) = (outer, line);
    }

    /// <summary>Finds the instruction that each statement starts with.</summary>
    void Finish()
    {
        Node statement = null;
        for (int i = 0; i < code.Count; i++)
        {
            var item = code[i];
            if (item.Kind == Kind.Start)
                statement = item.Node;
            else if (item.Kind == Kind.Code || item.Kind == Kind.Jump && !GoesOn(i))
            {
                if (statement != null)
                {
                    int line = item.Kind == Kind.Code ? item.Number : item.Node.Line;
                    if (onlyForErrors)
                        Never.Add(line);
                    else
                        Lines[statement] = line;
                }
                statement = null;
            }
        }
    }

    /// <summary>Whether a jump leads to the next instruction. CRuby leaves those out.</summary>
    bool GoesOn(int jump)
    {
        for (int i = jump + 1; i < code.Count && code[i].Kind is Kind.Label or Kind.Start; i++)
            if (code[i].Kind == Kind.Label && code[i].Number == code[jump].Number)
                return true;
        return false;
    }

    void Code(int line) => code.Add(new(Kind.Code, line));

    void Jump(Node at, int label) => code.Add(new(Kind.Jump, label, at));

    void Label(int label) => code.Add(new(Kind.Label, label));

    int LabelOf() => ++labels;

    /// <summary>For what CRuby compiles and then takes out again, because nothing leads there.</summary>
    void Unreached(Action add)
    {
        var outer = code;
        code = [];
        add();
        code = outer;
    }

    CoveredCondition Condition(Node n, string kind) => Condition(n, kind, PlaceOf(n));

    CoveredCondition Condition(Node n, string kind, CodePlace place)
    {
        var condition = new CoveredCondition(kind, place, []);
        if (known.Add(n))
            Conditions.Add(condition);
        else
            condition = null;
        return condition;
    }

    /// <param name="n">What the counter is found with, and its number among those of this node.</param>
    void Branch(CoveredCondition of, Node n, string kind, CodePlace place)
    {
        if (of == null)
            return;
        if (!Branches.TryGetValue(n, out var all))
            Branches[n] = all = [];
        all.Add(counters);
        of.Branches.Add(new(kind, place, counters++));
    }

    static bool IsStatic(Node n) => (n.Flags & 2) != 0;

    void Add(IEnumerable<Node> nodes, bool dropped = false)
    {
        foreach (var n in nodes)
            Add(n, dropped);
    }

    /// <param name="dropped">Nobody uses the value.</param>
    void Add(Node n, bool dropped)
    {
        if (n == null)
        {
            if (!dropped)
                Code(last);
            return;
        }
        int line = n is BeginNode { statements: null, rescue_clause: { } clause } ? clause.Line : n.Line;
        if ((n.Flags & 1) != 0 && line != last)
        {
            last = line;
            code.Add(new(Kind.Start, Node: n));
        }
        switch (n)
        {
            case StatementsNode x:
                for (int i = 0; i < x.body.Length; i++)
                    Add(x.body[i], dropped || i < x.body.Length - 1);
                break;
            case ParenthesesNode { body: { } x }:
                Add(x, dropped);
                break;
            case ElseNode x:
                Add(x.statements, dropped);
                break;
            case EnsureNode x:
                if (x.statements != null)
                    Add(x.statements, true);
                break;
            case ImplicitNode x:
                Add(x.value, dropped);
                break;
            case EmbeddedVariableNode x:
                Add(x.variable, dropped);
                break;
            case EmbeddedStatementsNode x:
                Add(x.statements, dropped);
                if (x.statements == null || dropped)
                    Code(line);
                break;
            case BeginNode x:
                Begin(x, dropped);
                break;
            case RescueModifierNode x:
                Part(x.rescue_expression, () => Add(x.rescue_expression, false));
                Add(x.expression, false);
                Code(line);
                break;
            case IfNode x:
                If(x, x.predicate, x.statements, x.subsequent, dropped);
                break;
            case UnlessNode x:
                If(x, x.predicate, (x.else_clause as ElseNode)?.statements, x.statements, dropped);
                break;
            case WhileNode x:
                Loop(x, x.predicate, x.statements, dropped);
                break;
            case UntilNode x:
                Loop(x, x.predicate, x.statements, dropped);
                break;
            case AndNode x:
                Add(x.left, false);
                Code(line);
                Add(x.right, dropped);
                break;
            case OrNode x:
                Add(x.left, false);
                Code(line);
                Add(x.right, dropped);
                break;
            case CaseNode x:
                Case(x, dropped);
                break;
            case CaseMatchNode x:
                CaseIn(x, dropped);
                break;
            case MatchPredicateNode or MatchRequiredNode:
                Code(line);
                n.Kids(k => Pattern(k, k == (n is MatchPredicateNode p ? p.value : ((MatchRequiredNode)n).value)));
                break;
            case DefNode x:
                Part(x, () =>
                {
                    Parameters(x.parameters);
                    Add(x.body, false);
                });
                if (x.receiver != null)
                    Add(x.receiver, false);
                Code(line);
                break;
            case ClassNode x:
                Part(x, () => Add(x.body, false));
                Path(x.constant_path);
                if (x.superclass != null)
                    Add(x.superclass, false);
                Code(line);
                break;
            case ModuleNode x:
                Part(x, () => Add(x.body, false));
                Path(x.constant_path);
                Code(line);
                break;
            case SingletonClassNode x:
                Part(x, () => Add(x.body, false));
                Add(x.expression, false);
                Code(line);
                break;
            case LambdaNode x:
                Block(x, x.parameters, x.body);
                Code(line);
                break;
            case ForNode x:
                Add(x.collection, false);
                Part(x, () =>
                {
                    Code(line);
                    Targets(x.index);
                    Add(x.statements, false);
                });
                Code(line);
                break;
            case CallNode x:
                Call(x);
                break;
            case SuperNode x:
                Code(line);
                Arguments(x.arguments, x.block);
                break;
            case ForwardingSuperNode x:
                Code(line);
                Arguments(null, x.block);
                break;
            case YieldNode x:
                Arguments(x.arguments, null);
                Code(line);
                break;
            case BlockArgumentNode { expression: { } x }:
                Add(x, false);
                break;
            case PreExecutionNode x:
            {
                var (outer, outerBefore) = (code, before);
                (code, before) = ([], []);
                Add(x.statements, true);
                (code, before) = (outer, [.. outerBefore, .. before, .. code]);
                break;
            }
            case PostExecutionNode x:
                Part(x, () => Part(x, () => Add(x.statements, false)));
                Code(line);
                break;
            case DefinedNode x:
                if (dropped)
                    break;
                Defined(x.value);
                Code(line);
                break;
            case MultiWriteNode x:
                foreach (var target in (Node[])[.. x.lefts, x.rest, .. x.rights])
                    Targets(target);
                Add(x.value, false);
                Code(line);
                break;
            case ReturnNode { arguments: null } or BreakNode { arguments: null } or NextNode { arguments: null }:
                Code(line);
                break;
            case ArgumentsNode x when x.arguments.Length == 1 && x.arguments[0] is not SplatNode:
                Add(x.arguments[0], dropped);
                break;
            // these have no instruction if nobody uses the value
            case NilNode or TrueNode or FalseNode or SelfNode or IntegerNode or FloatNode or RationalNode or ImaginaryNode:
            case StringNode or SymbolNode or RegularExpressionNode or SourceFileNode or SourceLineNode or SourceEncodingNode or ParenthesesNode:
            case LocalVariableReadNode or ItLocalVariableReadNode or InstanceVariableReadNode or ClassVariableReadNode:
            case BackReferenceReadNode or NumberedReferenceReadNode:
                if (!dropped)
                    Code(line);
                break;
            case RangeNode { left: null or IntegerNode or NilNode, right: null or IntegerNode or NilNode }:
                if (!dropped)
                    Code(line);
                break;
            case RangeNode x:
                if (x.left != null || !dropped)
                    Add(x.left, dropped);
                if (x.right != null || !dropped)
                    Add(x.right, dropped);
                if (!dropped)
                    Code(line);
                break;
            case ArrayNode or HashNode or InterpolatedStringNode or InterpolatedRegularExpressionNode or InterpolatedSymbolNode when IsStatic(n):
                if (!dropped)
                    Code(line);
                break;
            case HashNode or KeywordHashNode:
                Hash(n is HashNode h ? h.elements : ((KeywordHashNode)n).elements, line);
                break;
            case InterpolatedStringNode x:
                Interpolated(x.parts, line);
                break;
            case InterpolatedSymbolNode x:
                Interpolated(x.parts, line);
                break;
            case InterpolatedRegularExpressionNode x:
                if ((x.Flags & RegularExpressionFlags.ONCE) != 0)
                    Part(x, () => Interpolated(x.parts, line));
                else
                    Interpolated(x.parts, line);
                Code(line);
                break;
            case InterpolatedXStringNode x:
                Code(line);
                Interpolated(x.parts, line);
                break;
            // the variable is asked first
            case CallAndWriteNode or CallOrWriteNode or CallOperatorWriteNode:
            case IndexAndWriteNode or IndexOrWriteNode or IndexOperatorWriteNode:
            case ConstantPathAndWriteNode or ConstantPathOrWriteNode or ConstantPathOperatorWriteNode or ConstantPathWriteNode:
                n.Kids(k => Add(k, false));
                Code(line);
                break;
            case LocalVariableWriteNode { value: LocalVariableReadNode value } x when dropped && value.name == x.name && value.depth == x.depth:
                break; // CRuby leaves out `a = a`
            case LocalVariableWriteNode or InstanceVariableWriteNode or GlobalVariableWriteNode or ClassVariableWriteNode or ConstantWriteNode:
                n.Kids(k => Add(k, false));
                Code(line);
                break;
            case LocalVariableAndWriteNode or LocalVariableOrWriteNode or LocalVariableOperatorWriteNode:
            case InstanceVariableAndWriteNode or InstanceVariableOrWriteNode or InstanceVariableOperatorWriteNode:
            case GlobalVariableAndWriteNode or GlobalVariableOrWriteNode or GlobalVariableOperatorWriteNode:
            case ClassVariableAndWriteNode or ClassVariableOrWriteNode or ClassVariableOperatorWriteNode:
            case ConstantAndWriteNode or ConstantOrWriteNode or ConstantOperatorWriteNode:
                Code(line);
                n.Kids(k => Add(k, false));
                break;
            case UndefNode or AliasMethodNode or AliasGlobalVariableNode or FlipFlopNode:
                Code(line);
                n.Kids(k => Add(k, false));
                break;
            default:
                n.Kids(k => Add(k, false));
                Code(line);
                break;
        }
    }

    void Begin(BeginNode x, bool dropped)
    {
        if (x.ensure_clause is EnsureNode { statements: { } last })
        {
            var outer = code;
            var ensure = code = [];
            Add(last, true);
            code = outer;
            Rescue(x, dropped);
            code.AddRange(ensure);
            bool outerErrors = onlyForErrors;
            onlyForErrors = true;
            Part(x.ensure_clause, () => // once more for errors
            {
                Add(last, true);
                Code(x.ensure_clause.Line);
            });
            onlyForErrors = outerErrors;
        }
        else
            Rescue(x, dropped);
    }

    void Rescue(BeginNode x, bool dropped)
    {
        if (x.rescue_clause is not RescueNode clause)
        {
            Add(x.statements, dropped);
            return;
        }
        Part(clause, () =>
        {
            for (var c = clause; c != null; c = c.subsequent as RescueNode)
            {
                Code(c.Line);
                Add(c.exceptions);
                Code(c.Line);
                Targets(c.reference);
                if (c.statements == null)
                    Code(c.Line);
                else
                    Add(c.statements, false);
                Code(c.Line);
            }
        });
        if (x.statements == null)
            Code(x.Line);
        else
            Add(x.statements, false);
        if (x.else_clause != null)
        {
            if (!dropped)
                Code(x.Line);
            Add(x.else_clause, dropped);
        }
        Code(x.Line);
    }

    void Call(CallNode x)
    {
        int line = x.MsgLine != 0 ? x.MsgLine : x.Line;
        if (x is { name: "freeze" or "-@", receiver: StringNode, arguments: null, block: null })
        {
            Code(line);
            return;
        }
        if (x.receiver == null)
            Code(line);
        else if (!TakesArrayLast(x))
            Add(x.receiver, false);
        if ((x.Flags & CallNodeFlags.SAFE_NAVIGATION) != 0)
        {
            var place = PlaceOf(x.Start, x.EndOfCall);
            var condition = Condition(x, "&.", place);
            Code(line);
            Branch(condition, x, "then", place);
            Branch(condition, x, "else", place);
        }
        Arguments(x.arguments, x.block);
        Code(line);
    }

    void Arguments(Node arguments, Node block)
    {
        if (arguments is ArgumentsNode x)
            foreach (var a in x.arguments)
                Add(a is SplatNode { expression: { } inner } ? inner : a, false);
        if (block is BlockNode b)
            Block(b, b.parameters, b.body);
        else if (block != null)
            Add(block, false);
    }

    void Block(Node n, Node parameters, Node body) =>
        Part(n, () =>
        {
            Parameters(parameters);
            Code(n.Line);
            Add(body, false);
        });

    void Parameters(Node n)
    {
        if (n is BlockParametersNode { parameters: var inner })
            n = inner;
        if (n is not ParametersNode x)
            return;
        foreach (var p in x.optionals)
            Add(((OptionalParameterNode)p).value, false);
        foreach (var p in x.keywords)
            if (p is OptionalKeywordParameterNode k)
                Add(k.value, false);
    }

    void Path(Node n)
    {
        if (n is ConstantPathNode { parent: { } parent })
            Add(parent, false);
        else
            Code(n.Line);
    }

    /// <summary>What the target of an assignment needs before the value is there.</summary>
    void Targets(Node n)
    {
        switch (n)
        {
            case SplatNode x:
                Targets(x.expression);
                break;
            case MultiTargetNode x:
                foreach (var target in (Node[])[.. x.lefts, x.rest, .. x.rights])
                    Targets(target);
                break;
            case CallTargetNode x:
                Add(x.receiver, false);
                break;
            case IndexTargetNode x:
                Add(x.receiver, false);
                Arguments(x.arguments, x.block);
                break;
            case ConstantPathTargetNode { parent: { } parent }:
                Add(parent, false);
                break;
        }
    }

    void Hash(Node[] elements, int line)
    {
        if (elements is [AssocSplatNode, ..] or [])
            Code(line);
        for (int i = 0; i < elements.Length; i++)
            if (i == 0 && IsStatic(elements[i]))
            {
                while (i + 1 < elements.Length && IsStatic(elements[i + 1]))
                    i++;
                Code(line);
            }
            else
                elements[i].Kids(k => Add(k, false));
        Code(line);
    }

    void Interpolated(Node[] parts, int line)
    {
        foreach (var (i, part) in parts.Index())
            if (part is StringNode)
            {
                if (i == 0)
                    Code(line);
            }
            else
            {
                if (parts.Length == 1)
                    Code(line);
                Add(part, false);
            }
        Code(line);
    }

    void Defined(Node n)
    {
        switch (n)
        {
            case ParenthesesNode { body: StatementsNode { body: [var x] } }:
                Defined(x);
                break;
            case CallNode x:
                if (x.receiver != null)
                    Add(x.receiver, false);
                break;
        }
    }

    // ---- conditions

    /// <summary>
    /// Where a condition can lead. Then and Else are what CRuby compiles, and only if it is both there are branches. ToThen and ToElse are
    /// what is left in the end.
    /// </summary>
    readonly record struct Ways(bool Then, bool Else, bool ToThen, bool ToElse)
    {
        public static readonly Ways Both = new(true, true, true, true),
            OnlyThen = new(true, false, true, false),
            OnlyElse = new(false, true, false, true);
    }

    /// <param name="goesOn">What a constant leads to follows directly, so it needs no jump.</param>
    Ways Test(Node n, bool goesOn = false)
    {
        switch (n)
        {
            case AndNode x:
            {
                var left = Test(x.left, goesOn);
                var right = left.ToThen ? Test(x.right, goesOn) : TestUnreached(x.right, goesOn);
                return new(right.Then, left.Else || right.Else, left.ToThen && right.ToThen, left.ToElse || left.ToThen && right.ToElse);
            }
            case OrNode x:
            {
                var left = Test(x.left, goesOn);
                var right = left.ToElse ? Test(x.right, goesOn) : TestUnreached(x.right, goesOn);
                return new(left.Then || right.Then, right.Else, left.ToThen || left.ToElse && right.ToThen, left.ToElse && right.ToElse);
            }
            case FalseNode or NilNode:
                if (!goesOn)
                    Code(n.Line);
                return Ways.OnlyElse;
            case TrueNode or SourceLineNode or IntegerNode or FloatNode or RationalNode or ImaginaryNode or RegularExpressionNode or StringNode or SymbolNode or LambdaNode:
                if (!goesOn)
                    Code(n.Line);
                return Ways.OnlyThen;
            case DefinedNode x:
                Defined(x.value);
                Code(n.Line);
                return Ways.Both;
        }
        var ways = InTheEnd(n) switch
        {
            TrueNode or SourceLineNode or IntegerNode or FloatNode or RationalNode or ImaginaryNode or SymbolNode or RegularExpressionNode => Ways.OnlyThen,
            FalseNode => Ways.OnlyElse,
            NilNode or ParenthesesNode { body: null } => new(true, true, false, true), // seen to be constant only after all is compiled
            StringNode => new(true, true, true, false),
            ArrayNode x when x.elements.Length == 0 || IsStatic(x) => new(true, true, true, false),
            _ => Ways.Both,
        };
        if (ways == Ways.Both || !goesOn)
        {
            Add(n, false);
            Code(n.Line);
        }
        return ways;
    }

    Ways TestUnreached(Node n, bool goesOn)
    {
        Ways ways = default;
        Unreached(() => ways = Test(n, goesOn));
        return ways;
    }

    /// <summary>What is in parentheses.</summary>
    static Node InTheEnd(Node n) => n is ParenthesesNode { body: StatementsNode { body: [var x] } } ? InTheEnd(x) : n;

    /// <summary>For `[1, 2].include?(x)` with a constant array CRuby has one instruction after that for x, if x is simple.</summary>
    static bool TakesArrayLast(CallNode x)
    {
        if (x is not { name: "include?", receiver: ArrayNode array, arguments: ArgumentsNode { arguments: [var value] }, block: null } || !IsStatic(array))
            return false;
        while (value is CallNode { receiver: { } inner, arguments: null, block: null } call && (call.Flags & CallNodeFlags.SAFE_NAVIGATION) == 0)
            value = inner;
        return value is LocalVariableReadNode or InstanceVariableReadNode or SelfNode;
    }

    /// <param name="then">What runs if the condition is true. For unless, that is its else.</param>
    void If(Node n, Node condition, Node then, Node otherwise, bool dropped)
    {
        bool unless = n is UnlessNode;
        int end = LabelOf();
        var ways = Test(condition, true);
        bool both = ways.Then && ways.Else;
        var covered = both ? Condition(n, unless ? "unless" : "if") : null;
        var outer = code;
        if (ways.Then)
        {
            if (!ways.ToThen)
                code = [];
            if (both)
                Branch(covered, n, unless ? "else" : "then",
                    then != null ? PlaceOf(then)
                    : unless ? PlaceOf(n)
                    : PlaceOf(condition.Start + condition.Len, condition.Start + condition.Len));
            if (then != null || !dropped)
                Add(then, dropped);
            if (ways.Else)
                Jump(n, end);
        }
        code = outer;
        if (ways.Else)
        {
            if (!ways.ToElse)
                code = [];
            if (both)
                Branch(covered, n, unless ? "then" : "else",
                    otherwise == null ? PlaceOf(n)
                    : PlaceOf(otherwise is ElseNode { statements: { } inner } ? inner : otherwise));
            if (otherwise != null || !dropped)
                Add(otherwise, dropped);
        }
        code = outer;
        Label(end);
    }

    void Loop(Node n, Node condition, Node body, bool dropped)
    {
        Code(n.Line);
        var covered = Condition(n, n is WhileNode ? "while" : "until");
        Branch(covered, n, "body", body != null ? PlaceOf(body) : PlaceOf(n));
        if (body != null)
            Add(body, true);
        Test(condition);
        Code(n.Line);
    }

    void Case(CaseNode x, bool dropped)
    {
        var covered = Condition(x, "case");
        var outer = code;
        List<Item> conditions = [],
            bodies = [];
        bool goesOn = true; // whether it can come to the next condition
        int end = LabelOf();
        foreach (var clause in x.conditions.Cast<WhenNode>())
        {
            if (x.predicate != null)
            {
                code = conditions;
                foreach (var c in clause.conditions)
                {
                    Add(c, false);
                    Code(c.Line);
                }
            }
            Branch(covered, clause, "when", PlaceOf(clause.statements ?? clause));
            List<Item> body = code = [];
            int label = LabelOf();
            Label(label);
            if (x.predicate != null)
                Code(clause.Line);
            if (clause.statements != null || !dropped)
                Add(clause.statements, dropped);
            Jump(x.predicate != null ? clause : x, end); // CRuby gives it the line of the `when` only then
            bool reached = x.predicate != null;
            if (!reached)
                foreach (var c in clause.conditions)
                {
                    code = goesOn ? conditions : [];
                    var ways = Ways.Both;
                    if (c is SplatNode)
                    {
                        Add(c, false);
                        Code(c.Line);
                    }
                    else
                        ways = Test(c, true);
                    if (!ways.ToElse)
                        Jump(c, label);
                    reached |= goesOn && ways.ToThen;
                    goesOn &= ways.ToElse;
                }
            if (reached)
                bodies.AddRange(body);
        }
        code = outer;
        if (x.predicate != null)
            Add(x.predicate, false);
        code.AddRange(conditions);
        if (goesOn)
            Else(covered, x, x.else_clause, dropped, end);
        else
            Unreached(() => Else(covered, x, x.else_clause, dropped, end));
        code.AddRange(bodies);
        Label(end);
    }

    void Else(CoveredCondition covered, Node n, Node clause, bool dropped, int end)
    {
        Branch(covered, n, "else", clause == null ? PlaceOf(n) : PlaceOf((clause as ElseNode)?.statements ?? clause));
        var place = n is not CaseNode { predicate: not null } ? n : clause is ElseNode { statements: { } inner } ? inner : clause ?? n;
        if (n is not CaseNode { predicate: null })
            Code(place.Line);
        if (clause != null)
            Add(clause, dropped);
        else if (!dropped)
            Code(last);
        Jump(place, end);
    }

    void CaseIn(CaseMatchNode x, bool dropped)
    {
        var covered = Condition(x, "case");
        Code(x.Line);
        Add(x.predicate, false);
        int end = LabelOf();
        var outer = code;
        List<Item> patterns = [],
            bodies = [];
        foreach (var clause in x.conditions.Cast<InNode>())
        {
            code = bodies;
            Branch(covered, clause, "in", PlaceOf(clause.statements ?? clause));
            Code(clause.Line);
            if (clause.statements != null || !dropped)
                Add(clause.statements, dropped);
            Jump(clause, end);
            code = patterns;
            Pattern(clause.pattern, false);
        }
        code = outer;
        code.AddRange(patterns);
        Else(covered, x, x.else_clause, dropped, end);
        code.AddRange(bodies);
        Label(end);
    }

    /// <summary>A pattern can contain expressions, as in `^(a + b)` and the condition after it.</summary>
    void Pattern(Node n, bool isValue)
    {
        if (isValue)
        {
            Add(n, false);
            return;
        }
        Code(n.Line);
        switch (n)
        {
            case IfNode x:
                Pattern(x.statements, false);
                Test(x.predicate);
                break;
            case UnlessNode x:
                Pattern(x.statements, false);
                Test(x.predicate);
                break;
            case PinnedExpressionNode x:
                Add(x.expression, false);
                break;
            case ArrayPatternNode or HashPatternNode or FindPatternNode or AlternationPatternNode or CapturePatternNode:
            case StatementsNode or ParenthesesNode or AssocNode or SplatNode or ImplicitNode or AssocSplatNode:
                n.Kids(k => Pattern(k, false));
                break;
            case LocalVariableTargetNode or MultiTargetNode or NoKeywordsParameterNode:
                break;
            default:
                Add(n, false);
                break;
        }
    }
}
