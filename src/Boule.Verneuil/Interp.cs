// PROTOTYPE for the study of code that runs only once (research/run-once). Not for main.
using System.Numerics;
using System.Text;
using Boule.Runtime;

namespace Boule.Verneuil;

sealed class Jump(string kind, Value v) : RBasicBox { public string Kind = kind; public Value V = v; }
class RBasicBox : RObject { public RBasicBox() : base(RT.CObject) { } }

/// <summary>What all bodies of a file or string share.</summary>
sealed class Interp
{
    public static readonly int Level = int.Parse(Environment.GetEnvironmentVariable("BOULE_INTERP") ?? "0"); // 1 strings, 2 files and class bodies too, 4 methods at first
    public static readonly bool Why = Environment.GetEnvironmentVariable("INTERP_WHY") != null;
    public static int Bodies, Blocks, Methods, Refused;
    public static readonly Dictionary<string, int> Reasons = [];
    public string File, Enc = "UTF-8";
    public Compiler C;
    public BindObj Bind;
    public bool InEval;
    public string EvaluatedIn, EvaluatedBy;
    public Func<DefNode, string, Code> MethodOf;

    public FrameInfo Info(Node n, string label) =>
        (FrameInfo)(n.Memo ??= new FrameInfo(File, label, null) { Interpreted = true, InEval = InEval, EvaluatedIn = EvaluatedIn, EvaluatedBy = EvaluatedBy });

    // ---------------------------------------------------------------- what is supported
    public static bool Ok(Node root, bool method = false)
    {
        string no = null;
        void Check(Node n, bool top)
        {
            if (no != null || n == null)
                return;
            switch (n)
            {
                case DefNode d:
                    Check(d.receiver, false);
                    return;
                case CallNode c:
                    if (Compiler.Evaluates(c) != null || Compiler.AsksOther(c) || Compiler.TakesEval(c) || Compiler.MaySetVisibility(c) || Compiler.MaySendEval(c)
                        || c.name is "using" or "refine" or "binding" or "local_variables" or "lambda" && c.block is BlockArgumentNode)
                        no = "call " + c.name;
                    break;
                case LocalVariableReadNode or LocalVariableWriteNode or LocalVariableTargetNode or LocalVariableOrWriteNode or LocalVariableAndWriteNode or LocalVariableOperatorWriteNode
                    or StatementsNode or BlockNode or LambdaNode or ArgumentsNode or ParametersNode or BlockParametersNode or RequiredParameterNode or OptionalParameterNode
                    or OptionalKeywordParameterNode or RequiredKeywordParameterNode or KeywordRestParameterNode or BlockParameterNode or MultiTargetNode or MultiWriteNode or NumberedParametersNode or ItParametersNode or ItLocalVariableReadNode
                    or BlockArgumentNode or KeywordHashNode or HashNode or AssocNode or AssocSplatNode or SplatNode or ArrayNode or ImplicitNode or ImplicitRestNode
                    or NilNode or TrueNode or FalseNode or SelfNode or IntegerNode or FloatNode or StringNode or SymbolNode or InterpolatedStringNode or InterpolatedSymbolNode
                    or EmbeddedStatementsNode or EmbeddedVariableNode or RegularExpressionNode or RangeNode or SourceFileNode or SourceLineNode or SourceEncodingNode
                    or InstanceVariableReadNode or InstanceVariableWriteNode or InstanceVariableTargetNode or InstanceVariableOrWriteNode or InstanceVariableAndWriteNode or InstanceVariableOperatorWriteNode
                    or GlobalVariableReadNode or GlobalVariableWriteNode or GlobalVariableOrWriteNode or ClassVariableReadNode or ClassVariableWriteNode or ClassVariableOrWriteNode
                    or ConstantReadNode or ConstantPathNode or ConstantWriteNode or ConstantPathWriteNode or ConstantOrWriteNode or ConstantTargetNode
                    or CallOrWriteNode or CallAndWriteNode or CallOperatorWriteNode or IndexOrWriteNode or IndexAndWriteNode or IndexOperatorWriteNode or CallTargetNode or IndexTargetNode
                    or IfNode or UnlessNode or ElseNode or AndNode or OrNode or ParenthesesNode or CaseNode or WhenNode
                    or RescueModifierNode or EnsureNode or RescueNode or ClassNode or ModuleNode or SingletonClassNode or AliasMethodNode or UndefNode
                    or NextNode or YieldNode or NumberedReferenceReadNode { number: > 0 } or BackReferenceReadNode or XStringNode or InterpolatedXStringNode:
                    break;
                case RestParameterNode or BeginNode:
                    break;
                case WhileNode or UntilNode when !method:
                    break;
                case InterpolatedRegularExpressionNode x when (x.Flags & RegularExpressionFlags.ONCE) == 0:
                    break;
                case ShareableConstantNode { Flags: 0 }:
                    break;
                case SuperNode when method:
                    break;
                case ReturnNode when method:
                    break;
                case BreakNode:
                    break;
                case DefinedNode { value: ConstantReadNode or ConstantPathNode or InstanceVariableReadNode or GlobalVariableReadNode or LocalVariableReadNode or YieldNode or CallNode { receiver: null, arguments: null } } d:
                    if (d.value is ConstantPathNode { parent: not null and not ConstantReadNode })
                        no = "defined?";
                    break;
                default:
                    no = n.GetType().Name;
                    return;
            }
            n.Kids(k => Check(k, false));
        }
        Check(root, true);
        if (no != null)
        {
            Refused++;
            if (Why)
                lock (Reasons)
                    Reasons[no] = Reasons.GetValueOrDefault(no) + 1;
        }
        return no == null;
    }

    [ThreadStatic] public static Dictionary<int, string> Noted;
    public static void Note(DefNode d, string type) { if (Noted != null) Noted[d.Start] = type; }

    public static bool OkFile(ProgramNode r) => !r.Refines && !r.MentionsTracePoint && !r.CallsDebugger && !r.LoadsDebugger && r.Encoding is "UTF-8" or "US-ASCII" && Ok(r.statements);
    public static bool OkMethod(DefNode d) => (d.parameters is null or ParametersNode { keyword_rest: null or KeywordRestParameterNode or NoKeywordsParameterNode } && Ok(d.parameters, true)) && Ok(d.body, true);

    public static Interp For(Compiler c)
    {
        var i = new Interp { File = c.File, Enc = c.enc ?? "UTF-8", C = c };
        i.MethodOf = i.Lazy;
        return i;
    }

    Code Lazy(DefNode d, string label)
    {
        var place = Compiler.PlaceOf(d, File, false);
        return RT.Placed(new LazyCode(new AstUnit(C, d, label, place, false), Compiler.ArityOf(d.parameters), Compiler.MaxArgsOf(d.parameters)), place);
    }

    public static Code Top(ProgramNode root, string file, string dll, Dictionary<int, string> defs)
    {
        var i = For(new Compiler { File = file, enc = root.Encoding });
        if (dll != null)
        {
            var from = new Dll(dll);
            i.MethodOf = (d, label) =>
            {
                var place = Compiler.PlaceOf(d, file, true);
                return RT.Placed(new LazyCode(new DllUnit(from, defs[d.Start]), Compiler.ArityOf(d.parameters), Compiler.MaxArgsOf(d.parameters)), place);
            };
        }
        return new InterpCode { I = i, N = root.statements, Info = new FrameInfo(file, "<main>", null) { Interpreted = true }, At = 1 };
    }

    public static double ParseMs;

    public static Code FromCache(string place, byte[] source, string file)
    {
        var w = System.Diagnostics.Stopwatch.StartNew();
        var defs = System.IO.File.ReadAllLines(place + ".defs").Select(l => l.Split(' ', 2)).ToDictionary(l => int.Parse(l[0]), l => l[1]);
        var root = Loader.Parse(source, file, known: true);
        ParseMs += w.Elapsed.TotalMilliseconds;
        if (root.WantsTraces)
            RT.NeedTraces();
        return Top(root, file, place, defs);
    }

    public static Proc Eval(ProgramNode root, string file, BindObj b, string via, bool inDef)
    {
        var i = For(new Compiler { File = file, enc = root.Encoding });
        i.Bind = b;
        i.InEval = true;
        i.EvaluatedIn = b.File;
        i.EvaluatedBy = via;
        return new InterpProc { B = new BlockNode { Line = root.Line, locals = [], body = root.statements }, EvalOf = i, InDef = inDef, Self = b.Self, Home = b.Home, OuterBlk = b.Blk };
    }

    static Interp()
    {
        if (Why)
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Console.Error.WriteLine($"[interp: parse {ParseMs:f0} ms, {Bodies} bodies, {Blocks} blocks, {Methods} methods, {Refused} refused: {string.Join(", ", Reasons.OrderByDescending(x => x.Value).Take(14).Select(x => x.Key + " " + x.Value))}]");
    }
}

sealed class Frame : InterpFrame
{
    public Interp I;
    public Value Self;
    public Code Home;
    public Proc Blk;
    public Frame Up; // for a block
    public Proc Own; // that block
    public Frame Method;
    public Env E;
    public Value Cell;
    public Dictionary<string, Value> V = [];
    public Node Code, Params;
    public Value[] Args;
    public bool InDef;
    public string Name;

    public override Value Body()
    {
        if (Args != null)
            BindParameters();
        var r = Ev(Code);
        return r;
    }

    // ---------------------------------------------------------------- variables
    Frame At(uint depth, out uint more)
    {
        var f = this;
        for (; depth > 0 && f.Up != null; depth--)
            f = f.Up;
        more = depth;
        return f;
    }

    Value Get(string n, uint depth)
    {
        var f = At(depth, out var more);
        if (more == 0)
            return f.V.TryGetValue(n, out var v) ? v : RT.Nil;
        var (e, slot) = RT.BLocal(I.Bind, n, true);
        return slot == null ? RT.Nil : CapturedLocal.Slot(e, slot).Get();
    }

    void Set(string n, uint depth, Value v)
    {
        var f = At(depth, out var more);
        if (more == 0)
            f.V[n] = v;
        else
        {
            var (e, slot) = RT.BLocal(I.Bind, n, true);
            CapturedLocal.Slot(e, slot).Set(v);
        }
    }

    void BindParameters()
    {
        var a = Args;
        var ps = Params as ParametersNode ?? (Params as BlockParametersNode)?.parameters as ParametersNode;
        if (ps == null)
        {
            int count = Params switch { NumberedParametersNode n => n.maximum, ItParametersNode => 1, _ => 0 };
            if (Params is ItParametersNode)
            {
                V["it"] = a.Length > 0 ? a[0] : RT.Nil;
                return;
            }
            Value none = default;
            var b = RT.Bind(a, Own, count, 0, 0, false, false, ref none);
            for (int i = 0; i < count; i++)
                V["_" + (i + 1)] = b[i];
            return;
        }
        bool kw = ps.keywords.Length > 0 || ps.keyword_rest is KeywordRestParameterNode;
        Value kwh = default;
        int req = ps.requireds.Length, opt = ps.optionals.Length, post = ps.posts.Length;
        a = RT.Bind(a, Own, req, opt, post, ps.rest is RestParameterNode or ImplicitRestNode, kw, ref kwh);
        int at = 0;
        foreach (var p in ps.requireds)
            Param(p, a[at++]);
        int extra = a.Length - req - post;
        foreach (OptionalParameterNode p in ps.optionals)
            V[p.name] = extra-- > 0 ? a[at++] : Ev(p.value);
        if (ps.rest is RestParameterNode rest)
        {
            int n = Math.Max(0, a.Length - at - post);
            V[rest.name ?? "*"] = new RArray(a[at..(at + n)]);
            at += n;
        }
        else if (ps.rest is ImplicitRestNode)
            at = Math.Max(at, a.Length - post);
        foreach (var p in ps.posts)
            Param(p, a[at++]);
        foreach (var k in ps.keywords)
            if (k is RequiredKeywordParameterNode r)
            {
                if (!RT.KwTake(kwh, r.name, out var v))
                    RT.KwMissing(r.name);
                V[r.name] = v;
            }
            else if (k is OptionalKeywordParameterNode o)
                V[o.name] = RT.KwTake(kwh, o.name, out var v) ? v : Ev(o.value);
        if (ps.keyword_rest is KeywordRestParameterNode kr)
        {
            ((RHash)kwh.O).IsKw = false;
            V[kr.name ?? "**"] = kwh;
        }
        else if (kw)
            RT.KwEnd(kwh);
        if (ps.block is BlockParameterNode bp)
            V[bp.name ?? "&"] = RT.ProcVal(GivenBlock);
    }

    public Proc GivenBlock;

    void Param(Node p, Value v)
    {
        if (p is RequiredParameterNode r)
            V[r.name] = v;
        else
            Assign(p, v);
    }

    // ---------------------------------------------------------------- calls
    static bool Is(Value v, out Jump j) => (j = v.O as Jump) != null;

    Value[] ArgsOf(Node args, out Jump jump)
    {
        jump = null;
        if (args is not ArgumentsNode { arguments: var all })
            return [];
        bool plain = true;
        foreach (var x in all)
            plain &= x is not (SplatNode or KeywordHashNode);
        if (plain)
        {
            var a = new Value[all.Length];
            for (int i = 0; i < a.Length; i++)
                a[i] = Ev(all[i]);
            return a;
        }
        return RT.KwArgs(List(all));
    }

    Value[] List(Node[] all)
    {
        var l = new List<Value>();
        foreach (var x in all)
            if (x is SplatNode s)
                l.AddRange(RT.ToA(s.expression == null ? Get("*", Depth("*")) : Ev(s.expression)).ToArray());
            else if (x is KeywordHashNode h)
                l.Add(RT.KwMark(Hash(h.elements)));
            else
                l.Add(Ev(x));
        return [.. l];
    }

    uint Depth(string n)
    {
        uint d = 0;
        for (var f = this; f.Up != null && !f.V.ContainsKey(n); f = f.Up)
            d++;
        return d;
    }

    Value Hash(Node[] all)
    {
        var h = RT.HashNew();
        foreach (var x in all)
            if (x is AssocNode a)
            {
                var k = Ev(a.key);
                RT.HashPut(h, k, Ev(a.value));
            }
            else
                RT.HashMerge(h, ((AssocSplatNode)x).value is { } e ? Ev(e) : Get("**", Depth("**")));
        return h;
    }

    Proc MakeProc(Node b)
    {
        var (ps, _) = Compiler.PartsOf(b);
        var p = new InterpProc { B = b, Around = this };
        return RT.InitProcIn(p, ps is NumberedParametersNode n ? n.maximum : Compiler.ArityOf(ps), Compiler.MaxArgsOf(ps), Self, Home, Blk);
    }

    Proc BlockOf(Node b) =>
        b switch
        {
            null => null,
            BlockNode => MakeProc(b),
            BlockArgumentNode { expression: null } => Method?.GivenBlock ?? Blk,
            BlockArgumentNode x => RT.ToProc(Ev(x.expression)),
            _ => throw new NotSupportedException(),
        };

    Value Invoke(Site site, Value r, Value[] a, Node block)
    {
        var p = BlockOf(block);
        var code = site.Fcall ? RT.Look(site, r) : RT.LookFrom(site, r, Self);
        bool keeps = false;
        if (RT.NeedsCell(code))
            keeps = RT.UseCell(code, CellNow());
        Value v;
        if (block is not BlockNode)
            v = Do(code, r, p, a);
        else
            try { v = Do(code, r, p, a); }
            catch (Unwind u) when (u.Tag == p) { v = u.V; }
            finally { RT.KillP(p); }
        if (RT.IsUnw(v))
            v = p != null && RT.UnwFor(v, p) ? RT.UnwVal(v) : RT.Un(v);
        if (keeps)
            RT.KeepMatch(CellNow());
        return v;
    }

    static Value Do(Code code, Value r, Proc p, Value[] a) =>
        a.Length switch
        {
            0 => code.Call0(r, p),
            1 => code.Call1(r, p, a[0]),
            2 => code.Call2(r, p, a[0], a[1]),
            3 => code.Call3(r, p, a[0], a[1], a[2]),
            _ => code.CallN(r, p, a),
        };

    Value CellNow()
    {
        var m = this;
        while (m.Up != null)
            m = m.Up;
        if (m.Cell.O == null)
            m.Cell = RT.NewCell(false, null);
        return RT.CellHere(m.Cell);
    }

    Value Call(CallNode c)
    {
        bool safe = (c.Flags & CallNodeFlags.SAFE_NAVIGATION) != 0,
            attr = (c.Flags & CallNodeFlags.ATTRIBUTE_WRITE) != 0,
            fc = c.receiver == null || (c.Flags & CallNodeFlags.IGNORE_VISIBILITY) != 0,
            vc = (c.Flags & CallNodeFlags.VARIABLE_CALL) != 0;
        if (c is { receiver: StringNode lit, name: "freeze", arguments: null, block: null } && !safe)
            return Frozen(lit);
        if (c.receiver is ConstantReadNode { name: "Module" } && c.name is "nesting" or "constants" && c.receiver is ConstantReadNode { name: "Module" } && c.arguments == null)
            return c.name == "nesting" ? RT.Nesting(Ev(c.receiver), Home) : RT.ConstantsHere(Ev(c.receiver), Home);
        if (c.receiver == null && c.arguments == null && c.block == null)
            switch (c.name)
            {
                case "block_given?":
                    return RT.Bool((Method?.GivenBlock ?? Blk) != null);
                case "__method__":
                    return RT.MethName(Home);
                case "__callee__":
                    return RT.CalleeName(Home);
                case "__dir__":
                    return I.InEval ? RT.DirOfEval(I.File) : RT.DirOf(I.File);
            }
        var r = c.receiver == null ? Self : Ev(c.receiver);
        if (r.O is Jump || safe && r.IsNil)
            return r;
        var a = ArgsOf(c.arguments, out _);
        Line = c.MsgLine > 0 ? c.MsgLine : c.Line;
        if (c.receiver == null && c.name == "require_relative" && a.Length == 1)
            return I.InEval ? RT.ReqRelOfEval(I.File, a[0]) : RT.ReqRel(I.File, a[0]);
        if (c.receiver != null && c.name == "!" && a.Length == 0)
            return RT.Not(r);
        if (Compiler.EvaluatesString(c) is var (name, _, through) && c.block == null && RT.IsEvalOn(r, name, through))
            return RT.EvalOn(r, name, through, through == null ? a : a[1..], new BindObj { Variables = (null, new Scope { N = new ProgramNode { locals = [] }, Env = typeof(Env), P = null }), Self = Self, Home = Home, Blk = Blk, File = I.File, Line = Line });
        var site = (Site)(c.Memo ??= new Site(c.name, fc, vc, false));
        bool asks = Compiler.AsksForPlace(c);
        if (asks)
            RT.CallFrom(Home, $"{I.File}:{c.Line}");
        var v = Invoke(site, r, a, c.block);
        if (asks)
            v = RT.CallDone(v);
        if (attr)
            return a[^1];
        if (c.receiver is null or SelfNode)
        {
            bool inMethod = InDef;
            if (Compiler.MakesMethods(c) is { } maker && !(InDef && Up == null))
                v = RT.DefinedHere(v, Self, maker, Home);
            if (c.name is "attr" or "attr_reader" or "attr_writer" or "attr_accessor" && c.block == null && c.arguments != null)
                v = RT.AttributesHere(v, Self, c.name, Home, c.Line);
            if (Compiler.SetsVisibility(c) is { } visibility)
                v = RT.VisibilityAround(v, Self, visibility, Home, !inMethod ? 2 : Up != null ? 1 : 0);
        }
        return v;
    }

    Value Frozen(StringNode x) =>
        (Value)(x.Memo ??= (object)new Value(RT.FrozenLit(Encoding.Latin1.GetString(x.unescaped), EncodingOf(x))));

    string EncodingOf(StringNode x) =>
        (x.Flags & StringFlags.FORCED_UTF8_ENCODING) != 0 ? "UTF-8" : (x.Flags & StringFlags.FORCED_BINARY_ENCODING) != 0 ? "BINARY" : I.Enc;

    Value[] Parts(Node[] parts)
    {
        var a = new Value[parts.Length];
        for (int i = 0; i < a.Length; i++)
            a[i] = parts[i] is StringNode s ? RT.StrLitIn(s.unescaped, EncodingOf(s)) : Ev(parts[i]);
        return a;
    }

    Value Send(Value r, string n, params Value[] a) => RT.Un(Do(RT.Look(new Site(n, true, false, false), r), r, null, a));

    Value Op(Value a, string op, Value b) => RT.Un(Do(RT.Look(new Site(op, false, false, false), a), a, null, [b]));

    // m: 0 operator, 1 or, 2 and
    Value Update(Func<Value> read, int m, string op, Node value, Action<Value> write)
    {
        var old = read();
        if (m == 1 && RT.Truthy(old) || m == 2 && !RT.Truthy(old))
            return old;
        var v = m == 0 ? Op(old, op, Ev(value)) : Ev(value);
        if (v.O is Jump)
            return v;
        write(v);
        return v;
    }

    Value Attribute(Node receiver, string read, string write, uint flags, int m, string op, Node value)
    {
        var r = receiver == null ? Self : Ev(receiver);
        if ((flags & CallNodeFlags.SAFE_NAVIGATION) != 0 && r.IsNil)
            return r;
        return Update(() => Send(r, read), m, op, value, v => Send(r, write, v));
    }

    Value Index(Node receiver, Node args, int m, string op, Node value)
    {
        var r = receiver == null ? Self : Ev(receiver);
        var a = ArgsOf(args, out _);
        return Update(() => Send(r, "[]", a), m, op, value, v => Send(r, "[]=", [.. a, v]));
    }

    Value Ivar(string n, Node site) => RT.IvGet((IvSite)(site.Memo ??= new IvSite(n)), Self);

    void IvarSet(string n, Node site, Value v) => RT.IvSet((IvSite)(site.Memo ??= new IvSite(n)), Self, v);

    void Assign(Node t, Value v)
    {
        switch (t)
        {
            case RequiredParameterNode x: V[x.name] = v; break;
            case LocalVariableTargetNode x: Set(x.name, x.depth, v); break;
            case InstanceVariableTargetNode x: IvarSet(x.name, x, v); break;
            case GlobalVariableTargetNode x: RT.GvSet(x.name, v); break;
            case ClassVariableTargetNode x: RT.CvSet(Home, x.name, v); break;
            case ConstantTargetNode x: RT.ConstWrite(Home, x.name, v, $"{I.File}:{x.Line}"); break;
            case CallTargetNode x: Send(Ev(x.receiver), x.name, v); break;
            case IndexTargetNode x: Send(Ev(x.receiver), "[]=", [.. ArgsOf(x.arguments, out _), v]); break;
            case MultiTargetNode x: Spread(x.lefts, x.rest, x.rights, RT.Masgn(v)); break;
            case SplatNode { expression: { } e }: Assign(e, v); break;
            case SplatNode or ImplicitRestNode: break;
            default: throw new NotSupportedException(t.GetType().Name);
        }
    }

    void Spread(Node[] lefts, Node rest, Node[] rights, RArray a)
    {
        int i = 0;
        foreach (var l in lefts)
            Assign(l, a.Get(i++));
        if (rest != null)
        {
            Assign(rest, RT.ArrMid(a, lefts.Length, rights.Length));
            for (int k = 0; k < rights.Length; k++)
                Assign(rights[k], RT.ArrPost(a, lefts.Length, k, rights.Length));
        }
    }

    // ---------------------------------------------------------------- bodies
    Value Open(Node x, string name, Node path, Node sup, Node body, bool mod)
    {
        Value p = RT.Nil;
        bool has = false;
        if (path is ConstantPathNode cp)
            (p, has) = (cp.parent == null ? RT.TopConsts() : Ev(cp.parent), true);
        Value s = sup != null ? Ev(sup) : RT.Nil;
        Line = x.Line;
        var c = RT.OpenClassAt(p, has, Home, name, s, sup != null, mod, $"{I.File}:{x.Line}");
        return RT.RunBody(new InterpCode { I = I, N = body, Info = I.Info(x, $"<{(mod ? "module" : "class")}:{name}>"), At = x.Line }, c, Home);
    }

    Value Define(DefNode d)
    {
        var receiver = d.receiver == null ? default : Ev(d.receiver);
        var code = I.MethodOf(d, LabelOf(d));
        return d.receiver != null ? RT.DefS(code, Home, receiver, d.name) : RT.DefM(code, Home, Own, Self, d.name);
    }

    string LabelOf(DefNode d) => d.name;

    Value Rescue(Func<Value> body, RescueNode clause, Node modifier, Node els)
    {
        while (true)
        {
            var outer = RT.SaveError();
            Value v;
            try
            {
                v = body();
            }
            catch (Exception e) when (e is not Unwind)
            {
                var err = RT.ExcVal(e);
                Top = this;
                if (modifier != null)
                {
                    if (!RT.IsStdErr(err))
                    {
                        RT.Rethrow(e);
                        throw;
                    }
                    RT.Rescued(err);
                    v = Ev(modifier);
                    RT.RestoreError(outer);
                    return v;
                }
                var r = clause;
                for (; r != null; r = (RescueNode)r.subsequent)
                    if (r.exceptions.Length == 0 ? RT.IsStdErr(err)
                        : r.exceptions.Any(x => RT.RescueMatch(x is SplatNode s ? RT.ToA(Ev(s.expression)) : Ev(x), err)))
                        break;
                if (r == null)
                {
                    RT.Rethrow(e);
                    throw;
                }
                RT.Rescued(err);
                if (r.reference != null)
                    Assign(r.reference, err);
                v = Ev(r.statements);
                RT.RestoreError(outer);
                return v;
            }
            return els != null && v.O is not Jump ? Ev(els) : v;
        }
    }

    Value Begin(BeginNode x)
    {
        Value Inner() => x.rescue_clause == null ? (x.else_clause == null ? Ev(x.statements) : Ev(x.else_clause)) : Rescue(() => Ev(x.statements), (RescueNode)x.rescue_clause, null, x.else_clause);
        if (x.ensure_clause == null)
            return Inner();
        try { return Inner(); }
        finally
        {
            Top = this;
            Ev(((EnsureNode)x.ensure_clause).statements);
        }
    }

    Value Given(Node args)
    {
        if (args is not ArgumentsNode)
            return RT.Nil;
        var a = ArgsOf(args, out _);
        return a.Length == 1 && ((ArgumentsNode)args).arguments[0] is not SplatNode ? a[0] : new RArray(a);
    }

    public Value Ev(Node n)
    {
        switch (n)
        {
            case null: return RT.Nil;
            case StatementsNode x:
            {
                var v = RT.Nil;
                foreach (var s in x.body)
                {
                    Line = s.Line;
                    v = Ev(s);
                    if (v.O is Jump)
                        return v;
                }
                return v;
            }
            case CallNode x: return Call(x);
            case SymbolNode x: return (Value)(x.Memo ??= (object)new Value(RSymbol.Get(Loader.NameIn(x))));
            case ConstantReadNode x:
                Line = x.Line;
                return RT.Const((ConstSite)(x.Memo ??= new ConstSite(x.name)), Home);
            case ConstantPathNode x:
            {
                var p = x.parent == null ? RT.TopConsts() : Ev(x.parent);
                Line = x.Line;
                return RT.ConstAt(p, x.name);
            }
            case StringNode x: return (x.Flags & StringFlags.FROZEN) != 0 ? Frozen(x) : (x.Flags & StringFlags.MUTABLE) == 0 && EncodingOf(x) == "UTF-8" ? RT.StrLit(x.unescaped) : RT.StrLitIn(x.unescaped, EncodingOf(x));
            case DefNode x: return Define(x);
            case LocalVariableReadNode x: return Get(x.name, x.depth);
            case ItLocalVariableReadNode: return Get("it", 0);
            case LocalVariableWriteNode x: return Write(x.value, v => Set(x.name, x.depth, v));
            case InstanceVariableReadNode x: return Ivar(x.name, x);
            case InstanceVariableWriteNode x: return Write(x.value, v => IvarSet(x.name, x, v));
            case ConstantWriteNode x: return Write(x.value, v => RT.ConstWrite(Home, x.name, v, $"{I.File}:{x.Line}"));
            case ConstantPathWriteNode x:
            {
                var t = (ConstantPathNode)x.target;
                var p = t.parent == null ? RT.TopConsts() : Ev(t.parent);
                return Write(x.value, v => RT.ConstWriteAt(p, t.name, v, $"{I.File}:{x.Line}"));
            }
            case ShareableConstantNode x: return Ev(x.write);
            case SelfNode: return Self;
            case NilNode: return RT.Nil;
            case TrueNode: return true;
            case FalseNode: return false;
            case IntegerNode x: return x.value >= long.MinValue && x.value <= long.MaxValue ? (long)x.value : RT.Big(x.value);
            case FloatNode x: return x.value;
            case ArrayNode x: return new RArray(List(x.elements));
            case HashNode x: return Hash(x.elements);
            case KeywordHashNode x: return Hash(x.elements);
            case ImplicitNode x: return Ev(x.value);
            case InterpolatedStringNode x:
                if (x.parts.All(p => p is StringNode))
                    return Ev((Node)(x.Memo ??= new StringNode { Line = x.Line, unescaped = [.. x.parts.SelectMany(p => ((StringNode)p).unescaped)], Flags = x.parts.Length > 0 ? x.parts[0].Flags & ~(StringFlags.FROZEN | StringFlags.MUTABLE) | ((x.Flags & InterpolatedStringNodeFlags.FROZEN) != 0 ? StringFlags.FROZEN : 0) | ((x.Flags & InterpolatedStringNodeFlags.MUTABLE) != 0 ? StringFlags.MUTABLE : 0) : 0 }));
                return RT.StrCat(Parts(x.parts));
            case InterpolatedSymbolNode x: return RT.SymOf(RT.StrCat(Parts(x.parts)));
            case EmbeddedStatementsNode x: return Ev(x.statements);
            case EmbeddedVariableNode x: return Ev(x.variable);
            case RegularExpressionNode x:
                return I.Enc == "UTF-8" || Ascii.IsValid(x.unescaped) && !x.unescaped.Contains((byte)'\\')
                    ? RT.RxOnce((RxLitSite)(x.Memo ??= new RxLitSite()), Encoding.UTF8.GetString(x.unescaped), Fn.RxF(x.Flags))
                    : RT.RxOnceIn((RxLitSite)(x.Memo ??= new RxLitSite()), Encoding.Latin1.GetString(x.unescaped), I.Enc, Fn.RxF(x.Flags));
            case InterpolatedRegularExpressionNode x: return RT.RxDyn(Parts(x.parts), Fn.RxF(x.Flags));
            case XStringNode x: return Send(Self, "`", RT.StrLitIn(x.unescaped, I.Enc));
            case InterpolatedXStringNode x: return Send(Self, "`", RT.StrCat(Parts(x.parts)));
            case RangeNode x: return x.Memo is Value known ? known : Keep(x, RT.RangeLit(Ev(x.left), Ev(x.right), (x.Flags & RangeFlags.EXCLUDE_END) != 0), x.left is null or IntegerNode or NilNode && x.right is null or IntegerNode or NilNode);
            case SourceFileNode x: return RT.FileLit(I.File);
            case SourceLineNode x: return (long)x.Line;
            case SourceEncodingNode: return RT.ConstAt(RT.ConstAt(RT.TopConsts(), "Encoding"), I.Enc.Replace('-', '_'));
            case ClassNode x: return Open(x, x.name, x.constant_path, x.superclass, x.body, false);
            case ModuleNode x: return Open(x, x.name, x.constant_path, null, x.body, true);
            case SingletonClassNode x:
                return RT.RunBody(new InterpCode { I = I, N = x.body, Info = I.Info(x, "singleton class"), At = x.Line }, RT.SingV(Ev(x.expression)), Home);
            case IfNode x:
            {
                var p = Ev(x.predicate);
                return p.O is Jump ? p : RT.Truthy(p) ? Ev(x.statements) : Ev(x.subsequent);
            }
            case UnlessNode x:
            {
                var p = Ev(x.predicate);
                return p.O is Jump ? p : !RT.Truthy(p) ? Ev(x.statements) : Ev(x.else_clause);
            }
            case ElseNode x: return Ev(x.statements);
            case ParenthesesNode x: return Ev(x.body);
            case AndNode x:
            {
                var v = Ev(x.left);
                return v.O is Jump || !RT.Truthy(v) ? v : Ev(x.right);
            }
            case OrNode x:
            {
                var v = Ev(x.left);
                return v.O is Jump || RT.Truthy(v) ? v : Ev(x.right);
            }
            case LambdaNode x:
            {
                var p = MakeProc(x);
                RT.SetLambda(p);
                return new Value(p);
            }
            case BeginNode x: return Begin(x);
            case RescueModifierNode x: return Rescue(() => Ev(x.expression), null, x.rescue_expression, null);
            case AliasMethodNode x:
                RT.AliasM(Home, RT.Str(Ev(x.new_name)), RT.Str(Ev(x.old_name)));
                return RT.Nil;
            case UndefNode x:
                foreach (var y in x.names)
                    RT.UndefM(Home, RT.Str(Ev(y)));
                return RT.Nil;
            case CaseNode x: return Case(x);
            case MultiWriteNode x:
            {
                var v = Ev(x.value);
                Spread(x.lefts, x.rest, x.rights, RT.Masgn(v));
                return v;
            }
            case LocalVariableOrWriteNode x: return Update(() => Get(x.name, x.depth), 1, null, x.value, v => Set(x.name, x.depth, v));
            case LocalVariableAndWriteNode x: return Update(() => Get(x.name, x.depth), 2, null, x.value, v => Set(x.name, x.depth, v));
            case LocalVariableOperatorWriteNode x: return Update(() => Get(x.name, x.depth), 0, x.binary_operator, x.value, v => Set(x.name, x.depth, v));
            case InstanceVariableOrWriteNode x: return Update(() => Ivar(x.name, x), 1, null, x.value, v => IvarSet(x.name, x, v));
            case InstanceVariableAndWriteNode x: return Update(() => Ivar(x.name, x), 2, null, x.value, v => IvarSet(x.name, x, v));
            case InstanceVariableOperatorWriteNode x: return Update(() => Ivar(x.name, x), 0, x.binary_operator, x.value, v => IvarSet(x.name, x, v));
            case GlobalVariableReadNode x: return x.name is "$~" or "$_" ? WithMatch(() => RT.GvGet(x.name)) : RT.GvGet(x.name);
            case GlobalVariableWriteNode x: return Write(x.value, v => RT.GvSet(x.name, v));
            case GlobalVariableOrWriteNode x: return Update(() => RT.GvPeek(x.name), 1, null, x.value, v => RT.GvSet(x.name, v));
            case ClassVariableReadNode x: return RT.CvGet(Home, x.name);
            case ClassVariableWriteNode x: return Write(x.value, v => RT.CvSet(Home, x.name, v));
            case ClassVariableOrWriteNode x: return RT.CvDef(Home, x.name) && RT.CvGet(Home, x.name) is var old && RT.Truthy(old) ? old : Write(x.value, v => RT.CvSet(Home, x.name, v));
            case ConstantOrWriteNode x: return RT.ConstDef(Home, x.name) && RT.Const(new ConstSite(x.name), Home) is var had && RT.Truthy(had) ? had : Write(x.value, v => RT.ConstWrite(Home, x.name, v, $"{I.File}:{x.Line}"));
            case CallOrWriteNode x: return Attribute(x.receiver, x.read_name, x.write_name, x.Flags, 1, null, x.value);
            case CallAndWriteNode x: return Attribute(x.receiver, x.read_name, x.write_name, x.Flags, 2, null, x.value);
            case CallOperatorWriteNode x: return Attribute(x.receiver, x.read_name, x.write_name, x.Flags, 0, x.binary_operator, x.value);
            case IndexOrWriteNode x: return Index(x.receiver, x.arguments, 1, null, x.value);
            case IndexAndWriteNode x: return Index(x.receiver, x.arguments, 2, null, x.value);
            case IndexOperatorWriteNode x: return Index(x.receiver, x.arguments, 0, x.binary_operator, x.value);
            case NumberedReferenceReadNode x: return WithMatch(() => RT.NthRef((int)x.number));
            case BackReferenceReadNode x: return WithMatch(() => RT.BackRef(x.name));
            case NextNode x: return new Value(new Jump("next", Given(x.arguments)));
            case BreakNode x: return new Value(new Jump("break", Given(x.arguments)));
            case ReturnNode x: return new Value(new Jump("return", Given(x.arguments)));
            case YieldNode x:
            {
                var a = ArgsOf(x.arguments, out _);
                var p = RT.Yb(Method?.GivenBlock ?? Blk);
                return RT.Un(p.CallN(p.Self, null, a));
            }
            case SuperNode x:
            {
                var a = ArgsOf(x.arguments, out _);
                var p = x.block == null ? Method?.GivenBlock ?? Blk : BlockOf(x.block);
                return RT.Un(RT.SuperM(Self, Home).CallN(Self, p, a));
            }
            case WhileNode x: return Loop(x.predicate, x.statements, true, (x.Flags & LoopFlags.BEGIN_MODIFIER) != 0);
            case UntilNode x: return Loop(x.predicate, x.statements, false, (x.Flags & LoopFlags.BEGIN_MODIFIER) != 0);
            case DefinedNode x: return Defined(x.value) is { } word ? RT.StrV(word) : RT.Nil;
            default: throw new NotSupportedException(n.GetType().Name);
        }
    }

    static Value Keep(Node n, Value v, bool constant)
    {
        if (constant)
            n.Memo = v;
        return v;
    }

    Value Loop(Node predicate, Node body, bool wanted, bool first)
    {
        while (first || RT.Truthy(Ev(predicate)) == wanted)
        {
            first = false;
            if (Is(Ev(body), out var j))
                if (j.Kind == "break")
                    return j.V;
                else if (j.Kind != "next")
                    return new Value(j);
        }
        return RT.Nil;
    }

    Value WithMatch(Func<Value> f)
    {
        RT.UseMatch(CellNow());
        return f();
    }

    string Defined(Node n) =>
        n switch
        {
            ConstantReadNode x => RT.ConstDef(Home, x.name) || RT.ConstAtDefined(RT.TopConsts(), x.name) ? "constant" : null,
            ConstantPathNode { parent: null } x => RT.ConstAtDefined(RT.TopConsts(), x.name) ? "constant" : null,
            ConstantPathNode x => Defined(x.parent) != null && RT.ConstAtDefined(Ev(x.parent), x.name) ? "constant" : null,
            InstanceVariableReadNode x => RT.IvDef(Self, x.name) ? "instance-variable" : null,
            GlobalVariableReadNode x => RT.GvDef(x.name) ? "global-variable" : null,
            LocalVariableReadNode => "local-variable",
            YieldNode => (Method?.GivenBlock ?? Blk) != null ? "yield" : null,
            CallNode x => RT.DefdM(Self, x.name, true) ? "method" : null,
            _ => null,
        };

    Value Write(Node value, Action<Value> set)
    {
        var v = Ev(value);
        if (v.O is Jump)
            return v;
        set(v);
        return v;
    }

    Value Case(CaseNode x)
    {
        var v = x.predicate == null ? RT.Nil : Ev(x.predicate);
        foreach (WhenNode w in x.conditions)
            foreach (var c in w.conditions)
                if (c is SplatNode s
                    ? x.predicate == null ? RT.ToA(Ev(s.expression)).ToArray().Any(RT.Truthy) : RT.CaseSplat(Ev(s.expression), v)
                    : x.predicate == null ? RT.Truthy(Ev(c)) : Same(Ev(c), v))
                    return Ev(w.statements);
        return Ev(x.else_clause);
    }

    bool Same(Value pattern, Value v)
    {
        if (pattern.O is not RRegexp)
            return RT.CaseEq(pattern, v);
        RT.UseMatch(CellNow());
        bool r = RT.CaseEq(pattern, v);
        RT.KeepMatch(CellNow());
        return r;
    }
}

/// <summary>The body of a file or class, or a method.</summary>
sealed class InterpCode : Code
{
    public Interp I;
    public Node N;
    public FrameInfo Info;
    public int At;
    public bool Top;

    public override Value RawN(Value s, Proc b, Value[] a)
    {
        Interp.Bodies++;
        var r = new Frame { I = I, Self = s, Home = this, Blk = b, Code = N, Info = Info, Line = At, Name = Info.Label }.Run();
        return r.O is Jump j ? j.V : r;
    }
}

sealed class InterpProc : Proc
{
    public Node B;
    public Frame Around;
    public Interp EvalOf;
    public bool InDef;

    Value Go(Value s, Proc b, Value[] a)
    {
        Interp.Blocks++;
        var (ps, body) = Compiler.PartsOf(B);
        if (Lambda && ps == null && a.Length > 0 || Lambda && ps is NumberedParametersNode n && n.maximum != a.Length)
            throw RT.WrongCount(this, a.Length, 0);
        if (EvalOf != null)
            return new Frame { I = EvalOf, Self = s, Home = Home, Blk = OuterBlk, Own = this, Code = body, InDef = InDef, Name = "<main>", Line = 1, Info = new FrameInfo(EvalOf.File, "<main>", null) { Interpreted = true, InEval = true, EvaluatedIn = EvalOf.EvaluatedIn, EvaluatedBy = EvalOf.EvaluatedBy } }.Run();
        var f = new Frame { I = Around.I, Self = s, Home = Home, Blk = OuterBlk, Up = Around, Method = Around.Method, Own = this, Params = ps, Args = a, Code = body, InDef = Around.InDef, GivenBlock = b, Name = Around.Name, Line = B.Line };
        f.Info = Around.I.Info(B, "block in " + Around.Name);
        var r = f.Run();
        if (r.O is not Jump j)
            return r;
        return j.Kind switch
        {
            "next" => j.V,
            "break" => RT.Break(this, j.V),
            _ when Lambda => j.V,
            _ => RT.Return(Around.Method?.E ?? new Env { Dead = true }, j.V),
        };
    }

    public override Value Raw0(Value s, Proc b) => Go(s, b, []);
    public override Value Raw1(Value s, Proc b, Value x) => Go(s, b, [x]);
    public override Value Raw2(Value s, Proc b, Value x, Value y) => Go(s, b, [x, y]);
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z) => Go(s, b, [x, y, z]);
    public override Value RawN(Value s, Proc b, Value[] a) => Go(s, b, a);
    public override Task<Value> ACall0(Value s, Proc b) => Task.FromResult(Call0(s, b));
    public override Task<Value> ACall1(Value s, Proc b, Value x) => Task.FromResult(Call1(s, b, x));
    public override Task<Value> ACall2(Value s, Proc b, Value x, Value y) => Task.FromResult(Call2(s, b, x, y));
    public override Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) => Task.FromResult(Call3(s, b, x, y, z));
    public override Task<Value> ACallN(Value s, Proc b, Value[] a) => Task.FromResult(CallN(s, b, a));
}

/// <summary>A method that runs step by step the first times, and is compiled then.</summary>
sealed class InterpMethod : Code
{
    public Interp I;
    public DefNode D;
    public FrameInfo Info;
    public Func<Code> Compile;
    int runs;
    Code real;
    const int Most = 2;

    public override Value RawN(Value s, Proc b, Value[] a)
    {
        if (real == null && ++runs > Most)
        {
            var c = Compile();
            foreach (var f in new Action[] { () => c.Owner = Owner, () => c.CopiedFrom = CopiedFrom, () => c.Name = Name, () => c.V = V, () => c.Cref = Cref, () => c.Refs = Refs, () => c.DefTarget = DefTarget, () => c.Arity = Arity, () => c.MaxArgs = MaxArgs, () => c.Def = Def })
                f();
            real = c;
        }
        if (real != null)
            return real.RawN(s, b, a);
        Interp.Methods++;
        var m = new Frame { I = I, Self = s, Home = this, Blk = b, GivenBlock = b, Params = D.parameters, Args = a, Code = D.body, Info = Info, Line = D.Line, InDef = true, Name = Info.Label, E = new Env() };
        m.Method = m;
        try
        {
            var r = m.Run();
            return r.O is Jump j ? j.V : r;
        }
        catch (Unwind u) when (u.Tag == m.E) { return u.V; }
        finally { m.E.Dead = true; }
    }
}

sealed class Dll(string path)
{
    System.Reflection.Assembly loaded;
    public System.Reflection.Assembly Assembly
    {
        get
        {
            if (loaded == null)
                lock (this)
                {
                    loaded ??= System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
                    StartCode.Loaded();
                }
            return loaded;
        }
    }
}

sealed class DllUnit(Dll from, string type) : LazyUnit
{
    protected override Code Load()
    {
        var t = from.Assembly.GetType(type);
        UsedCode.Note(t);
        return (Code)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t);
    }
    protected internal override Signature Signature => Backtrace.SignatureOf(from.Assembly.GetType(type));
}
