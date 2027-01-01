using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>What the source says about a method or block.</summary>
/// <param name="Parameters">Encoded, see Decode. Null in a DLL from before this was saved.</param>
/// <param name="LastLine">Where it ends. 0 if that is not known.</param>
/// <param name="Events">
/// Null for code without probes for TracePoint. Otherwise the lines that have an event, then b if there is a block in it and r if there is a rescue.
/// </param>
public sealed record Signature(string File, int Line, string Parameters, int LastLine = 0, string Events = null)
{
    /// <summary>Set if the library `coverage` counts the calls.</summary>
    public CoveredMethod Covered { get; init; }

    /// <summary>
    /// The parameters are words, separated by spaces: a letter for the kind and then the name, if there is one. Verneuil writes them.
    /// </summary>
    internal static IEnumerable<(string Kind, string Name)> Decode(string parameters) =>
        parameters
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => x is not (NoBlock or NoBlockHere) && !IsOuter(x[0]))
            .Select(x => (KindOf(x[0]), x.Length > 1 ? x[1..] : null));

    /// <summary>The names of the parameters, without those that have none, such as `*`.</summary>
    public static IEnumerable<string> NamesIn(string parameters) => Decode(parameters).Select(x => x.Name).Where(x => x is not (null or "*" or "**" or "&"));

    /// <summary>
    /// The first letters of more words for a block: a variable around it that it only reads, one that is assigned more than once, and one that
    /// the block assigns. The variable `yield` stands for a yield.
    /// </summary>
    public const char Reads = '<',
        ReadsChanging = '~',
        Assigns = '>';

    internal static bool IsOuter(char letter) => letter is Reads or ReadsChanging or Assigns;

    /// <summary>One more word for a method that does nothing with a block it is given.</summary>
    public const string NoBlock = "-";

    /// <summary>Instead of NoBlock if another method of that name in the same file uses its block. CRuby warns of neither then.</summary>
    public const string NoBlockHere = "-?";

    internal bool IgnoresBlock => Parameters != null && Parameters.Split(' ').Any(x => x is NoBlock or NoBlockHere);

    internal bool NamesakeUsesBlock => Parameters != null && Parameters.Split(' ').Contains(NoBlockHere);

    static string KindOf(char letter) =>
        letter switch
        {
            'r' => "req",
            'o' => "opt",
            's' => "rest",
            'k' => "keyreq",
            'K' => "key",
            'S' => "keyrest",
            'n' => "nokey",
            'b' => "block",
            _ => throw new ArgumentException($"no kind of parameter: {letter}"),
        };

    /// <summary>What a method marked by ruby2_keywords shows: `**` after its splat.</summary>
    internal Signature WithFlaggedKeywords() =>
        Parameters == null ? this : this with { Parameters = string.Join(' ', Parameters.Split(' ').Select(x => x is ['s', ..] ? x + " S**" : x)) };

    /// <summary>Whether ruby2_keywords has an effect: there is a splat, nothing after it, and no keywords.</summary>
    internal bool TakesFlaggedKeywords
    {
        get
        {
            if (Parameters == null)
                return true;
            var kinds = Decode(Parameters).Select(x => x.Kind).ToList();
            int rest = kinds.IndexOf("rest");
            return rest >= 0 && !kinds.Skip(rest).Any(k => k is "req" or "keyreq" or "key" or "keyrest");
        }
    }
}

/// <summary>A Method, or an UnboundMethod, which has no receiver.</summary>
public sealed class MethodObj : RObject
{
    internal readonly Code Code;
    internal readonly Value Receiver;

    /// <summary>The class it was looked up in. For one that super_method found, the class that has it.</summary>
    internal readonly RClass From;

    internal readonly Code Wrapped; // to call instead of Code

    internal MethodObj(RClass c, Code code, RClass from, Value receiver = default, Code wrapped = null)
        : base(c)
    {
        Code = code;
        From = from;
        Receiver = receiver;
        Wrapped = wrapped;
    }

    internal bool Bound => Class.Real().Is(RT.CMethod);

    internal MethodObj Copy(RClass c) => new(c, Code, From, Receiver, Wrapped);

    Code body;

    /// <summary>What to call. A method that has not been compiled yet is only then.</summary>
    internal Code Body => body ??= Wrapped ?? (Code is LazyCode lazy ? lazy.Real() : Code);

    /// <summary>The name it was called by.</summary>
    internal string Name => Code.Alias?.Name ?? Code.Name;

    /// <summary>The class or module that has it under that name.</summary>
    internal RClass Owner => Code.Alias?.In ?? Code.Owner;

    /// <summary>Where it was first defined.</summary>
    internal RClass Definer => Code.CopiedFrom ?? Code.Owner;

    internal CodeProc ToProc() =>
        new()
        {
            C = Body,
            Recv = Receiver,
            Lambda = true,
            Arity = Body.Arity,
            MaxArgs = Body.MaxArgs,
            FromMethod = true,
        };
}

/// <summary>Method#call</summary>
[StackTraceHidden, BuiltinFrame("Method#call")]
sealed class MethodCall : MN
{
    static readonly FrameInfo frame = new(FrameInfo.Prelude, "Method#call", null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b)
    {
        var m = (MethodObj)s.O;
        var code = RT.WithTrace(m.Body, true);
        var cell = RT.PassCell(code);
        var v = RT.Through(code.Raw0(m.Receiver, b), frame);
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        var m = (MethodObj)s.O;
        var code = RT.WithTrace(m.Body, true);
        var cell = RT.PassCell(code);
        var v = RT.Through(code.Raw1(m.Receiver, b, x), frame);
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y)
    {
        var m = (MethodObj)s.O;
        var code = RT.WithTrace(m.Body, true);
        var cell = RT.PassCell(code);
        var v = RT.Through(code.Raw2(m.Receiver, b, x, y), frame);
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        var m = (MethodObj)s.O;
        var code = RT.WithTrace(m.Body, true);
        var cell = RT.PassCell(code);
        var v = RT.Through(code.RawN(m.Receiver, b, a), frame);
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b)
    {
        var m = (MethodObj)s.O;
        var code = RT.WithTrace(m.Body, true);
        var cell = RT.PassCell(code);
        var v = await code.ACall0(m.Receiver, b);
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        var m = (MethodObj)s.O;
        var code = RT.WithTrace(m.Body, true);
        var cell = RT.PassCell(code);
        var v = await code.ACall1(m.Receiver, b, x);
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        var m = (MethodObj)s.O;
        var code = RT.WithTrace(m.Body, true);
        var cell = RT.PassCell(code);
        var v = await code.ACallN(m.Receiver, b, a);
        RT.KeepMatch(cell);
        return v;
    }
}

/// <summary>UnboundMethod#bind_call</summary>
[StackTraceHidden, BuiltinFrame("UnboundMethod#bind_call")]
sealed class BindCall : MN
{
    static Code For(Value s, Value receiver)
    {
        var m = (MethodObj)s.O;
        RT.CheckBind(m, receiver);
        return RT.WithTrace(m.Body, true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b) => throw RT.WrongCount(this, 0, "1+");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        var m = For(s, x);
        var cell = RT.PassCell(m);
        var v = m.Call0(x, b);
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y)
    {
        var m = For(s, x);
        var cell = RT.PassCell(m);
        var v = m.Call1(x, b, y);
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        if (a.Length == 0)
            return Call0(s, b);
        var m = For(s, a[0]);
        var cell = RT.PassCell(m);
        var v = m.CallN(a[0], b, RT.Copied(a.AsSpan(1)));
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        var m = For(s, x);
        var cell = RT.PassCell(m);
        var v = await m.ACall0(x, b);
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y)
    {
        var m = For(s, x);
        var cell = RT.PassCell(m);
        var v = await m.ACall1(x, b, y);
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        if (a.Length == 0)
            return Call0(s, b);
        var m = For(s, a[0]);
        var cell = RT.PassCell(m);
        var v = await m.ACallN(a[0], b, RT.Copied(a.AsSpan(1)));
        RT.KeepMatch(cell);
        return v;
    }
}

/// <summary>Method, UnboundMethod, and what a Proc knows about its parameters and source.</summary>
public static partial class RT
{
    public static RClass CMethod,
        CUnboundMethod;

    /// <summary>
    /// Built-in methods that take keywords or have optional parameters with a name, because CRuby writes them in Ruby. All others tell
    /// no more than their number of arguments.
    /// </summary>
    static readonly Dictionary<string, string> builtInParameters = new()
    {
        ["Array#fetch_values"] = "sindexes bblock",
        ["Array#first"] = "on",
        ["Array#last"] = "on",
        ["Array#pack"] = "rfmt Kbuffer",
        ["Array#sample"] = "on Krandom",
        ["Array#shuffle"] = "Krandom",
        ["Array#shuffle!"] = "Krandom",
        ["Dir#initialize"] = "rname Kencoding",
        ["Dir.[]"] = "sargs Kbase Ksort",
        ["Dir.glob"] = "rpattern o_flags Kflags Kbase Ksort",
        ["Dir.open"] = "rname Kencoding bblock",
        ["Enumerable#to_set"] = "sargs bblock",
        ["Marshal.load"] = "rsource oproc Kfreeze",
        ["Marshal.restore"] = "rsource oproc Kfreeze",
        ["Hash#initialize"] = "oifnone Kcapacity bblock",
        ["Integer#ceildiv"] = "rother",
        ["Kernel#Float"] = "rarg Kexception",
        ["Kernel#Integer"] = "rarg obase Kexception",
        ["Kernel#clone"] = "Kfreeze",
        ["Kernel#pp"] = "sobjs",
        ["Kernel#warn"] = "smsgs Kuplevel Kcategory",
        ["NilClass#rationalize"] = "oeps",
        ["String#unpack"] = "rfmt Koffset",
        ["String#unpack1"] = "rfmt Koffset",
        ["Time#initialize"] = "oyear omon omday ohour omin osec ozone Kin Kprecision",
        ["Time.at"] = "rtime osubsec ounit Kin",
        ["Time.now"] = "Kin",
        ["Thread::Queue#pop"] = "onon_block Ktimeout",
        ["Thread::Queue#shift"] = "onon_block Ktimeout",
        ["Thread::Queue#deq"] = "onon_block Ktimeout",
        ["Thread::SizedQueue#pop"] = "onon_block Ktimeout",
        ["Thread::SizedQueue#shift"] = "onon_block Ktimeout",
        ["Thread::SizedQueue#deq"] = "onon_block Ktimeout",
        ["Thread::SizedQueue#push"] = "robject onon_block Ktimeout",
        ["Thread::SizedQueue#enq"] = "robject onon_block Ktimeout",
        ["Thread::SizedQueue#<<"] = "robject onon_block Ktimeout",
    };

    static string BuiltInParametersOf(Code m) =>
        m.Owner == null || m.Name == null ? null
        : m.Owner.IsSing
            ? m.Owner.Attached is RClass c ? builtInParameters.GetValueOrDefault($"{(c == CKernel ? "Kernel#" : c.Name + ".")}{m.Name}") : null
        : builtInParameters.GetValueOrDefault($"{m.Owner.Name}#{m.Name}");

    /// <summary>Null for a method that Boule comes with.</summary>
    internal static Signature SignatureOf(Code m) =>
        m switch
        {
            KeepKw k => SignatureOf(k.Method)?.WithFlaggedKeywords(),
            ProcMethod p => SignatureOf(p.Block),
            TracedCode t => SignatureOf(t.Real),
            AttrR { Place: { File: not null } at } => new(at.File, at.Line, ""),
            AttrW { Place: { File: not null } at } => new(at.File, at.Line, "r"),
            { Source: { } unit } => unit.Signature,
            _ => Backtrace.SignatureOf(m.GetType()),
        };

    internal static Signature SignatureOf(Proc p) =>
        p is ISteps { Signature: { } own } ? own
        : p is not CodeProc c ? Backtrace.SignatureOf(p.GetType())
        : c.C != null ? SignatureOf(c.C)
        : null;

    /// <summary>
    /// The methods of prelude.rb that CRuby writes in Ruby as well, so that these tell where they are. For the others CRuby has nil, by which
    /// programs know what is not written in Ruby.
    /// </summary>
    static readonly HashSet<string> writtenInRuby =
    [
        "Array#fetch_values", "Array#sample", "Array#shuffle", "Enumerable#to_set", "Integer#ceildiv", "Integer#denominator",
        "Integer#numerator", "Integer#times", "Kernel#loop", "Kernel#pp", "Kernel#tap", "Kernel#then", "Kernel#warn", "Kernel#yield_self",
        "Kernel.loop", "Kernel.warn", "NilClass#rationalize", "NilClass#to_c", "NilClass#to_r", "Numeric#+@", "Numeric#conj",
        "Numeric#conjugate", "Numeric#dup", "Numeric#finite?", "Numeric#imag", "Numeric#imaginary", "Numeric#infinite?", "Numeric#integer?",
        "Numeric#real", "Numeric#real?", "Thread::Mutex#synchronize", "TracePoint#disable", "TracePoint#enable",
    ];

    /// <summary>Where a method is, also one of those.</summary>
    static Signature PlaceOf(Code m) =>
        SignatureOf(m) is { } own ? own
        : m.Owner != null
            && writtenInRuby.Contains(Backtrace.LabelOf(m.Owner, m.Name))
            && Backtrace.LineInPrelude(m is LazyCode lazy ? lazy.Real() : m) is > 0 and var line
            ? new("<internal:prelude>", line, null)
        : null;

    internal static Signature LineOf(Code m) => PlaceOf(m);

    static Value LocationOf(Signature s) => s == null ? Nil : new RArray([V(s.File), (long)s.Line]);

    /// <summary>
    /// What `arity` says. Code.Arity does not count optional keywords, and is made for lambdas; a block has another rule, because it
    /// may always get fewer arguments.
    /// </summary>
    static long VisibleArity(int arity, int max, bool lambda, Proc block)
    {
        if (lambda)
            return max == -3 ? ~arity : arity;
        if (arity >= 0 || max >= 0 && max != int.MaxValue)
            return arity >= 0 ? arity : ~arity;
        // optional parameters count only if there is also a splat
        return SignatureOf(block) is { Parameters: { } parameters } && Signature.Decode(parameters).All(x => x.Kind != "rest") ? ~arity : arity;
    }

    static long ArityOf(Code m) =>
        m switch
        {
            KeepKw k => ArityOf(k.Method),
            ProcMethod { Block: CodeProc p } => ArityOf(p),
            _ when SignatureOf(m) == null => m.Arity >= 0 ? m.Arity
                : BuiltInParametersOf(m) is { } known ? ~known.Split(' ').Count(x => x[0] == 'r')
                : -1,
            _ => VisibleArity(m.Arity, m.MaxArgs, true, null),
        };

    static long ArityOf(Proc p) =>
        p is CodeProc c ? c.C != null ? ArityOf(c.C) : c.Arity
        : p.Arity >= 0 && p.MaxArgs != -3 ? p.Arity
        : VisibleArity(p.Arity, p.MaxArgs, p.Lambda, p);

    static IEnumerable<(string Kind, string Name)> ParametersOf(Signature s, string known, long arity, bool lambda)
    {
        known = s != null ? s.Parameters : known;
        if (known != null)
            return Signature.Decode(known).Select(x => (x.Kind == "req" && !lambda ? "opt" : x.Kind, x.Name));
        var required = Enumerable.Repeat((lambda ? "req" : "opt", (string)null), (int)(arity >= 0 ? arity : s == null ? 0 : ~arity));
        return arity >= 0 ? required : required.Append(("rest", null));
    }

    static Value Pairs(IEnumerable<(string Kind, string Name)> parameters) =>
        new RArray([
            .. parameters.Select(x =>
                (Value)new RArray(x.Name == null ? [RSymbol.Get(x.Kind)] : [RSymbol.Get(x.Kind), RSymbol.Get(x.Name)])
            ),
        ]);

    static IEnumerable<(string Kind, string Name)> ParametersOf(Code m) =>
        m is ProcMethod { Block: CodeProc p } ? ParametersOf(p, true)
        : ParametersOf(SignatureOf(m), m is StructWriter ? "r_" : BuiltInParametersOf(m), ArityOf(m), true);

    static IEnumerable<(string Kind, string Name)> ParametersOf(Proc p, bool lambda) =>
        p is not CodeProc c ? ParametersOf(SignatureOf(p), null, ArityOf(p), lambda)
        : c.C != null ? ParametersOf(c.C)
        : [("req", null), ("rest", null)]; // Symbol#to_proc

    /// <summary>The class where a method of an object is looked up, for messages: that of a class is its singleton class.</summary>
    static RClass LookupClass(Value v) => v.O is RClass c ? Sing(c) : ClassOf(v);

    static bool IsMissing(Value s, Value name, bool all) =>
        ClassOf(s).Find("respond_to_missing?") is { } m && !IsFirst(m, CKernel) && Truthy(m.Traced().CallN(s, null, [name, all]));

    /// <summary>Kernel#method and public_method</summary>
    internal static Value MethodOf(Value s, Value given, bool onlyPublic, Refinements active)
    {
        var n = Str(given);
        var c = ClassOf(s);
        var m = active != null ? active.Find(c, n) : c.Find(n);
        if (m == null)
        {
            var name = RSymbol.Get(n);
            return IsMissing(s, name, !onlyPublic)
                ? new MethodObj(CMethod, new Missing(n, null) { Name = n, Owner = c }, c, s)
                : throw NoMethodToChange(LookupClass(s), n);
        }
        if (onlyPublic)
            OnlyPublic(m, LookupClass(s), n);
        return new MethodObj(CMethod, m, c, s, active != null && IsBuiltInInject(m) ? new InjectIn(m, active) : null);
    }

    static void OnlyPublic(Code m, RClass c, string n)
    {
        if (m.V != Vis.Public)
            throw NameErr(
                $"method '{n}' for {(c.IsMod ? "module" : "class")} '{Inspect(c)}' is {(m.V == Vis.Private ? "private" : "protected")}",
                c,
                RSymbol.Get(n)
            );
    }

    static Value InstanceMethodOf(RClass c, Value given, bool onlyPublic, Refinements active)
    {
        var n = Str(given);
        var m = (active != null ? active.Find(c, n) : c.Find(n)) ?? throw NoMethodToChange(c, n);
        if (onlyPublic)
            OnlyPublic(m, c, n);
        return new MethodObj(CUnboundMethod, m, c);
    }

    static Value SingletonMethodOf(Value s, Value given)
    {
        var n = Str(given);
        var c = ClassOf(s);
        // one of its own, or of a module that extended the object
        return c.IsSing && c.Attached == s.O && c.Find(n) is { } m && !c.Super.Ancestors().Contains(m.Alias?.In ?? m.Owner)
            ? new MethodObj(CMethod, m, c, s)
            : throw NameErr($"undefined singleton method '{n}' for '{Inspect(s)}'", s, RSymbol.Get(n));
    }

    /// <summary>Raises if a method cannot work on that object.</summary>
    internal static void CheckBind(MethodObj m, Value receiver)
    {
        var owner = m.Owner is Refinement r ? r.Target : m.Owner;
        if (owner.IsMod || ClassOf(receiver).Is(owner))
            return;
        throw Err(
            CTypeError,
            owner.IsSing ? "singleton method called for a different object" : $"bind argument must be an instance of {Inspect(owner)}"
        );
    }

    static Value SuperMethodOf(MethodObj m)
    {
        if (m.Code is Missing)
            return Nil;
        var c = m.Bound ? ClassOf(m.Receiver) : m.From;
        return !OnlyBound(c, m.Code) && FindSuper(c, m.Code) is { } above
            ? new MethodObj(m.Class.Real(), above, m.Bound ? above.Owner : c, m.Receiver)
            : Nil;
    }

    static bool SameMethod(MethodObj a, Value other)
    {
        if (a == other.O)
            return true;
        if (other.O is not MethodObj b || a.Class != b.Class || a.Bound && !Same(a.Receiver, b.Receiver))
            return false;
        return a.Definer == b.Definer
            && (a.Code.Origin == b.Code.Origin || a.Code is Missing && b.Code is Missing && a.Name == b.Name);
    }

    static string InspectMethod(MethodObj m)
    {
        var s = new StringBuilder($"#<{m.Class.Real().Label}: ");
        var sharp = "#";
        if (!m.Bound)
            s.Append(Inspect(m.Definer));
        else if (m.Owner.IsSing)
        {
            s.Append(Inspect(m.Receiver));
            if (m.Owner.Attached != m.Receiver.O)
                s.Append('(').Append(Inspect(new Value(m.Owner.Attached))).Append(')');
            sharp = ".";
        }
        else
        {
            var c = m.Receiver.O is RClass ? LookupClass(m.Receiver) : m.From.Real();
            s.Append(Inspect(c));
            if (m.Definer != c)
                s.Append('(').Append(ToS(Send(m.Definer, "to_s"))).Append(')');
        }
        s.Append(sharp).Append(m.Name);
        if (m.Name != m.Code.Name)
            s.Append('(').Append(m.Code.Name).Append(')');
        s.Append('(').Append(Describe(ParametersOf(m.Code))).Append(')');
        if (PlaceOf(m.Code) is { } at)
            s.Append(' ').Append(at.File).Append(':').Append(at.Line);
        return s.Append('>').ToString();
    }

    /// <summary>As CRuby shows them, also where that leaves out or shortens an anonymous ** or &amp;.</summary>
    static string Describe(IEnumerable<(string Kind, string Name)> parameters)
    {
        var all = parameters.ToList();
        if (all is [("rest", "*"), ("keyrest", "**"), ("block", "&")])
            return "...";
        var words = new List<string>();
        foreach (var (kind, name) in all)
            switch (kind)
            {
                case "req":
                    words.Add(name ?? "_");
                    break;
                case "opt":
                    words.Add((name ?? "_") + "=...");
                    break;
                case "keyreq":
                    words.Add(name + ":");
                    break;
                case "key":
                    words.Add(name + ": ...");
                    break;
                case "rest":
                    words.Add(name == "*" ? "*" : "*" + name);
                    break;
                case "keyrest":
                    if (name != "**")
                        words.Add("**" + name);
                    else if (words.Count == 0)
                        words.Add("**");
                    break;
                case "block":
                    words.Add(name == "&" ? "..." : "&" + name);
                    break;
                case "nokey":
                    words.Add("**nil");
                    break;
            }
        return string.Join(", ", words);
    }

    static Value InspectProc(Proc p)
    {
        var s = AnyS(p)[..^1];
        if (p is CodeProc { Sym: true } symbol)
            s += $"(&{Inspect(RSymbol.Get(symbol.SymbolName))})";
        else if (p is not CodeProc && SignatureOf(p) is { } at)
            s += $" {at.File}:{at.Line}";
        s += p.Lambda ? " (lambda)>" : ">";
        return Ascii.IsValid(s) ? new RString(Encoding.ASCII.GetBytes(s)) { Enc = REnc.Binary } : V(s);
    }

    /// <summary>The Proc that this one is a copy of, or itself.</summary>
    static Proc Root(Proc p) => p.CopyOf ?? p;

    static bool SameProc(Proc a, Value other)
    {
        if (a == other.O)
            return true;
        if (other.O is not Proc b || a.Lambda != b.Lambda)
            return false;
        return Root(a) == Root(b) || a is CodeProc x && b is CodeProc y && x.SameSymbol(y);
    }

    static int HashOf(Proc p) =>
        p is CodeProc { Sym: true } symbol
            ? symbol.SymbolName.GetHashCode()
            : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Root(p));

    internal static Proc CopyProc(Proc p, RClass c)
    {
        var copy = p.CloneP();
        copy.CopyOf = Root(p);
        copy.Class = c;
        copy.Frozen = false;
        return copy;
    }

    static Value Ruby2Keywords(RClass c, Value[] names)
    {
        if (names.Length == 0)
            throw ArgErr(0, "1+");
        Changing(c);
        foreach (var name in names)
        {
            var n = Str(name);
            var m = FindForChange(c, n);
            if (m is KeepKw && m.Owner == c)
                continue;
            var why =
                m.Owner != c ? "can only set in method defining module"
                : SignatureOf(m) is not { } s || m is AttrR or AttrW ? "method not defined in Ruby"
                : !s.TakesFlaggedKeywords
                    ? "method accepts keywords or post arguments or method does not accept argument splat"
                : null;
            if (why != null)
            {
                Warn($"Skipping set of ruby2_keywords flag for {n} ({why})");
                continue;
            }
            // it counts for the aliases too
            foreach (var (other, same) in c.M.ToArray())
                if (same.Origin == m.Origin && same is not KeepKw)
                {
                    var k = new KeepKw(same);
                    k.SameAs(same);
                    var (v, owner, first, copied, alias) = (same.V, same.Owner, same.Name, same.CopiedFrom, same.Alias);
                    Def(c, other, k);
                    (k.V, k.Owner, k.Name, k.CopiedFrom, k.Alias) = (v, owner, first, copied, alias);
                }
        }
        return Nil;
    }

    static Value Ruby2Keywords(Proc p)
    {
        Fz(p);
        var why =
            p is CodeProc { FromMethod: true } ? "proc created from method"
            : SignatureOf(p) is not { } s ? "proc not defined in Ruby"
            : !s.TakesFlaggedKeywords ? "proc accepts keywords or post arguments or proc does not accept argument splat"
            : null;
        if (why == null)
            p.KeepKw = true;
        else
            Warn($"Skipping set of ruby2_keywords flag for proc ({why})");
        return p;
    }

    static void DefineMethodObjects()
    {
        DefOwn(CKernel, "method", new Scoped(1, 1, (active, s, b, a) => MethodOf(s, a[0], false, active)));
        DefOwn(CKernel, "public_method", new Scoped(1, 1, (active, s, b, a) => MethodOf(s, a[0], true, active)));
        D1(CKernel, "singleton_method", (s, a) => SingletonMethodOf(s, a));
        DefOwn(CModule, "instance_method", new Scoped(1, 1, (active, s, b, a) => InstanceMethodOf((RClass)s.O, a[0], false, active)));
        DefOwn(CModule, "public_instance_method", new Scoped(1, 1, (active, s, b, a) => InstanceMethodOf((RClass)s.O, a[0], true, active)));
        DN(CModule, "ruby2_keywords", (s, b, a) => Ruby2Keywords((RClass)s.O, a));
        CModule.M["ruby2_keywords"].V = Vis.Private;
        DN(Sing(Main), "ruby2_keywords", (s, b, a) => Ruby2Keywords(CObject, a));

        static MethodObj This(Value s) => (MethodObj)s.O;
        foreach (var c in new[] { CMethod, CUnboundMethod })
        {
            Def(Sing(c), "new", new Undef());
            D1(c, "==", (s, a) => SameMethod(This(s), a));
            Also(c, "==", "eql?");
            D0(c, "hash", s =>
                This(s).Code is Missing
                    ? This(s).Name.GetHashCode()
                    : (long)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(This(s).Code.Origin)
            );
            D0(c, "arity", s => ArityOf(This(s).Code));
            D0(c, "name", s => RSymbol.Get(This(s).Name));
            D0(c, "original_name", s => RSymbol.Get(This(s).Code.Name));
            D0(c, "owner", s => This(s).Owner);
            D0(c, "parameters", s => Pairs(ParametersOf(This(s).Code)));
            D0(c, "source_location", s => LocationOf(PlaceOf(This(s).Code)));
            D0(c, "super_method", s => SuperMethodOf(This(s)));
            D0(c, "to_s", s => V(InspectMethod(This(s))));
            Also(c, "to_s", "inspect");
        }
        Def(CMethod, "call", new MethodCall());
        Also(CMethod, "call", "===", "[]");
        TakeCellOfCaller(CMethod, "call", "===", "[]");
        D0(CMethod, "receiver", s => This(s).Receiver);
        D0(CMethod, "unbind", s => new MethodObj(CUnboundMethod, This(s).Code, ClassOf(This(s).Receiver), default, This(s).Wrapped));
        D0(CMethod, "to_proc", s => This(s).ToProc());
        D1(CUnboundMethod, "bind", (s, a) =>
        {
            CheckBind(This(s), a);
            return new MethodObj(CMethod, This(s).Code, ClassOf(a), a, This(s).Wrapped);
        });
        Def(CUnboundMethod, "bind_call", new BindCall());
        TakeCellOfCaller(CUnboundMethod, "bind_call");

        D0(CProc, "arity", s => ArityOf((Proc)s.O));
        D1(CProc, "==", (s, a) => SameProc((Proc)s.O, a));
        Also(CProc, "==", "eql?");
        D0(CProc, "ruby2_keywords", s => Ruby2Keywords((Proc)s.O));
        D0(CProc, "hash", s => (long)HashOf((Proc)s.O));
        D0(CProc, "to_s", s => InspectProc((Proc)s.O));
        Also(CProc, "to_s", "inspect");
        D0(CProc, "binding", s => BindingOf((Proc)s.O));
        D0(CProc, "source_location", s => LocationOf(s.O is CodeProc { C: { } code } ? PlaceOf(code) : SignatureOf((Proc)s.O)));
        DA(CProc, "parameters", 0, 1, (s, b, a) =>
        {
            var p = (Proc)s.O;
            var given = Options(ref a);
            if (a.Length > 0)
                throw ArgErr(a.Length, 0);
            return Pairs(ParametersOf(p, given != null && given.Try(RSymbol.Get("lambda"), out var lambda) && !lambda.IsNil ? Truthy(lambda) : p.Lambda));
        });
        DN(Sing(CProc), "new", (s, b, a) =>
        {
            if (b == null)
                throw Err(CArgumentError, "tried to create Proc object without a block");
            if (b.Class == s.O)
                return b;
            var p = CopyProc(b, (RClass)s.O);
            Send(p, "initialize", a);
            return p;
        });
        // for Proc#curry in prelude.rb: how many arguments to collect
        DN(Sing(CPrimitive), "curry_arity", (s, b, a) =>
        {
            var p = (Proc)a[0].O;
            long arity = ArityOf(p),
                least = arity < 0 ? ~arity : arity;
            if (a[1].IsNil)
                return least;
            long n = ToLong(a[1]);
            var (own, max) = p is CodeProc { C: { } m } ? (m.Arity, m.MaxArgs) : (p.Arity, p.MaxArgs);
            if (p.Lambda && (n < least || arity >= 0 && n > least || own < 0 && max >= 0 && max != int.MaxValue && n > max))
                throw ArgErr((int)n, arity >= 0 ? least : max >= 0 && max != int.MaxValue ? $"{least}..{max}" : $"{least}+");
            return n;
        });
    }
}
