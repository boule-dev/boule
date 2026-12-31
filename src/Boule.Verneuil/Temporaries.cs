using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// Decides which objects stay in local variables, because the code that makes them probably only calls small methods on them. All of this is a guess:
/// if it is wrong, the object is made later. See "Objects that are not made" in docs/architecture.md.
/// </summary>
sealed class Temporaries(Compiler compiler)
{
    /// <summary>For comparing with ordinary objects: BOULE_TEMPORARIES=0 turns this off.</summary>
    public static readonly bool On = Environment.GetEnvironmentVariable("BOULE_TEMPORARIES") != "0" && SmallMethods.On;

    // Counted by SmallMethods.Weigh. More than for small methods elsewhere: here a call that stays costs an object as well.
    const int Limit = 16;
    const int RootLimit = 100;

    /// <summary>How many can be inside each other.</summary>
    const int Depth = 6;

    /// <summary>RT.Made0 and so on.</summary>
    public const int Variables = 6;

    KnownClass.All All => compiler.Classes;

    /// <summary>What is known about the variables of the code around.</summary>
    /// <param name="Of">The class of the object that a variable has, if that object is probably a temporary one.</param>
    /// <param name="Self">The class of self, if it is known.</param>
    /// <param name="IsTemporary">Whether self is one, too.</param>
    /// <param name="Around">The class or module with the code.</param>
    public sealed record Names(Func<string, uint, KnownClass> Of, KnownClass Self, bool IsTemporary, string Around);

    readonly Dictionary<(Scope, string), KnownClass> variables = [];
    readonly HashSet<Node> reads = [];

    /// <summary>Whether a variable is always such an object.</summary>
    public bool Has(Scope s, string name) => variables.ContainsKey((s, name));

    public KnownClass ClassOf(Scope s, string name) => variables.GetValueOrDefault((s, name));

    /// <summary>Whether a node reads such a variable.</summary>
    public bool Reads(Node n) => reads.Contains(n);

    // ---- methods

    /// <summary>Whether a method can become part of others that call it on such an object.</summary>
    public static bool Suits(DefNode d) =>
        On
        && d.receiver == null
        && d.Types == null
        && !Compiler.IsForCaller(d)
        && SmallMethods.HasPlainParameters(d.parameters)
        && (d.body == null || SmallMethods.Weigh(d.body) <= Limit && SmallMethods.IsPlain(d.body, temporary: true) && !Pieces.MayBeLarge(d.body))
        && (d.name != "initialize" || SetsAll(d));

    static bool SetsAll(DefNode d) => SetBy(d) != null;

    /// <summary>The instance variables of an object that is not made, in the order in which initialize sets them.</summary>
    public string[] VariablesOf(KnownClass c) => c.Finds("initialize", All, out var m, out _) && m != null ? SetBy(m.Def) : [];

    /// <summary>The same for an initialize. Null if it does not set each one for certain, or if there are too many.</summary>
    static string[] SetBy(DefNode d)
    {
        List<string> all = [];
        void Add(string name)
        {
            if (!all.Contains(name))
                all.Add(name);
        }
        bool fine = true;
        void Within(Node n)
        {
            if (n is InstanceVariableWriteNode or InstanceVariableTargetNode or InstanceVariableOperatorWriteNode or InstanceVariableOrWriteNode or ReturnNode)
                fine = false;
            n.Kids(Within);
        }
        void Statement(Node n)
        {
            switch (n)
            {
                case StatementsNode x:
                    foreach (var one in x.body)
                        Statement(one);
                    break;
                case ParenthesesNode { body: { } x }:
                    Statement(x);
                    break;
                case InstanceVariableWriteNode x:
                    Within(x.value);
                    Add(x.name);
                    break;
                case MultiWriteNode x:
                    Within(x.value);
                    foreach (var left in x.lefts)
                        if (left is InstanceVariableTargetNode y)
                            Add(y.name);
                    break;
                default:
                    Within(n);
                    break;
            }
        }
        if (d.body != null)
            Statement(d.body);
        return fine && all.Count <= Variables ? [.. all] : null;
    }

    static ParametersNode Parameters(KnownMethod m) => m.Def.parameters as ParametersNode;

    static Node[] Given(CallNode c) => (c.arguments as ArgumentsNode)?.arguments ?? [];

    /// <summary>Whether a call can be in a form that this knows.</summary>
    static bool IsPlain(CallNode c)
    {
        if (c.block != null || (c.Flags & (CallNodeFlags.SAFE_NAVIGATION | CallNodeFlags.ATTRIBUTE_WRITE)) != 0)
            return false;
        var given = Given(c);
        foreach (var a in given)
            if (a is SplatNode or KeywordHashNode or ForwardingArgumentsNode)
                return false;
        return given.Length <= 3;
    }

    static bool Takes(KnownMethod m, CallNode c) => (Parameters(m)?.requireds.Length ?? 0) == Given(c).Length;

    static string AroundOf(KnownMethod m) => AroundOf(m.Label);

    /// <summary>The class or module in the label of a method.</summary>
    public static string AroundOf(string label) => label?.LastIndexOfAny(['#', '.']) is > 0 and var at ? label[..at] : "";

    public static Node Bare(Node n)
    {
        while (n is ParenthesesNode { body: StatementsNode { body: [var only] } })
            n = only;
        return n;
    }

    /// <summary>What a method knows about its parameters and self.</summary>
    Names Inside(KnownMethod m, CallNode c, KnownClass self, bool temporary, Names names, int depth)
    {
        var given = Given(c);
        var classes = new KnownClass[given.Length];
        for (int i = 0; i < given.Length; i++)
            classes[i] = Class(given[i], names, false, depth + 1);
        var all = Parameters(m)?.requireds ?? [];
        return new(
            (name, at) => at == 0 && Array.FindIndex(all, p => ((RequiredParameterNode)p).name == name) is >= 0 and var i && i < classes.Length ? classes[i] : null,
            self, temporary, AroundOf(m));
    }

    // ---- what a value is

    /// <summary>The class of the object that a value probably is, if that is a new one of a class whose objects can stay in variables. Else null.</summary>
    /// <param name="likely">Whether it is used like one, and not like a number, so that an operator can be a method of the program.</param>
    public KnownClass Class(Node n, Names names, bool likely, int depth = 0)
    {
        if (depth > Depth)
            return null;
        n = Bare(n);
        switch (n)
        {
            case StatementsNode { body: [.., var last] }:
                return Class(last, names, likely, depth);
            case LocalVariableReadNode x:
                return names.Of(x.name, x.depth);
            case SelfNode when names.IsTemporary:
                return names.Self;
            case IfNode { subsequent: ElseNode other } x:
                return Class(x.statements, names, likely, depth) ?? Class(other.statements, names, likely, depth);
            case UnlessNode { else_clause: ElseNode other } x:
                return Class(x.statements, names, likely, depth) ?? Class(other.statements, names, likely, depth);
            case CallNode c when IsPlain(c):
                if (Made(c, names) is { } made)
                    return made.Class;
                return Method(c, names, likely, depth) is var (m, self, temporary) ? Class(m.Def.body, Inside(m, c, self, temporary, names, depth), likely, depth + 1) : null;
            default:
                return null;
        }
    }

    /// <summary>The class and its initialize, null if it has none, if a call is one of `new`.</summary>
    public (KnownClass Class, KnownMethod Method)? Made(CallNode c, Names names)
    {
        if (c.name != "new" || c.receiver == null || !IsPlain(c) || KnownClass.PathOf(c.receiver) is not { } path)
            return null;
        if (KnownClass.Named(path, names.Around, All) is not { } found || !found.Finds("initialize", All, out var method, out _))
            return null;
        if (method == null ? Given(c).Length > 0 : !Takes(method, c) || !Stays(method.Def.body, IsSelf, new((_, _) => null, found, true, AroundOf(method)), 1).Fine)
            return null;
        return (found, method);
    }

    static bool IsSelf(Node n) => n is SelfNode;

    /// <summary>The method that a call probably finds, on a temporary object or on another one.</summary>
    public (KnownMethod Method, KnownClass Self, bool IsTemporary)? Method(CallNode c, Names names, bool likely, int depth = 0)
    {
        if (!IsPlain(c) || c.name is "new" or "initialize")
            return null;
        KnownClass self;
        bool temporary;
        if (c.receiver is null or SelfNode)
            (self, temporary) = (names.Self, names.IsTemporary);
        else
        {
            self = Class(c.receiver, names, likely || !IsOperator(c.name), depth + 1);
            temporary = self != null;
        }
        if (self != null)
            return self.Finds(c.name, All, out var known, out _) && known != null && Takes(known, c) ? (known, self, temporary) : null;
        if (c.receiver == null || KnownClass.WithMethod(c.name, All) is not var (other, guess) || !Takes(guess, c))
            return null;
        // most of the time it is about numbers
        if (IsOperator(c.name) && !likely && !Given(c).Any(a => Class(a, names, false, depth + 1) != null))
            return null;
        return (guess, other, false);
    }

    /// <summary>The class of the temporary object that a call is on, or null.</summary>
    public KnownClass ClassOfReceiver(CallNode c, Names names) =>
        !IsPlain(c) ? null
        : c.receiver is null or SelfNode ? names.IsTemporary ? names.Self : null
        : Class(c.receiver, names, !IsOperator(c.name));

    /// <summary>What a call on such an object probably finds.</summary>
    public bool Finds(KnownClass self, CallNode c, out KnownMethod method, out string variable) =>
        self.Finds(c.name, All, out method, out variable) && (variable != null ? Given(c).Length == 0 : method != null && c.name != "initialize" && Takes(method, c));

    static bool IsOperator(string name) => name.Length > 0 && !char.IsLetter(name[0]) && name[0] != '_';

    // ---- whether it can stay in variables

    /// <param name="Fine">Whether the object never has to be made, or only in code that perhaps does not run.</param>
    /// <param name="Uses">How often something is done with it that needs no object.</param>
    public readonly record struct Fate(bool Fine, int Uses);

    /// <param name="subject">Whether a node is the object.</param>
    /// <param name="names">Those of the code.</param>
    public Fate Stays(Node code, Func<Node, bool> subject, Names names, int depth)
    {
        bool self = subject == IsSelf;
        int uses = 0;
        bool fine = depth <= Depth;
        void Look(Node n, bool perhaps)
        {
            if (!fine || n == null)
                return;
            switch (n)
            {
                case not null when subject(n):
                    fine = perhaps;
                    return;
                case InstanceVariableReadNode or InstanceVariableWriteNode or InstanceVariableOperatorWriteNode or InstanceVariableOrWriteNode when self:
                    uses++;
                    break;
                case IfNode x:
                    Look(x.predicate, perhaps);
                    Look(x.statements, true);
                    Look(x.subsequent, true);
                    return;
                case UnlessNode x:
                    Look(x.predicate, perhaps);
                    Look(x.statements, true);
                    Look(x.else_clause, true);
                    return;
                case AndNode x:
                    Look(x.left, perhaps);
                    Look(x.right, true);
                    return;
                case OrNode x:
                    Look(x.left, perhaps);
                    Look(x.right, true);
                    return;
                case CaseNode x:
                    Look(x.predicate, perhaps);
                    foreach (var y in x.conditions)
                        Look(y, true);
                    Look(x.else_clause, true);
                    return;
                case BlockNode or LambdaNode or DefNode:
                    n.Kids(k => Look(k, false));
                    return;
                case CallNode c:
                    Call(c, perhaps);
                    return;
            }
            n.Kids(k => Look(k, perhaps));
        }
        void Call(CallNode c, bool perhaps)
        {
            bool on = c.receiver == null ? self : subject(Bare(c.receiver));
            var given = Given(c);
            if (on && IsPlain(c) && given.Length == 0 && names.Class(c, self) is { } own && own.Finds(c.name, All, out _, out var variable) && variable != null)
            {
                uses++;
                return;
            }
            var found = on || given.Any(a => subject(Bare(a))) ? Method(c, names, false, depth) : null;
            if (found is var (m, of, temporary))
            {
                var inner = Inside(m, c, of, temporary, names, depth);
                if (on)
                {
                    var fate = Stays(m.Def.body, IsSelf, inner, depth + 1);
                    fine &= fate.Fine || perhaps;
                    uses++;
                }
                else
                    Look(c.receiver, perhaps);
                for (int i = 0; i < given.Length; i++)
                    if (subject(Bare(given[i])))
                    {
                        fine &= StaysIn(m, i, inner, depth + 1) || perhaps;
                        uses++;
                    }
                    else
                        Look(given[i], perhaps);
                return;
            }
            if (on)
                fine &= perhaps;
            if (c.receiver != null && !on)
                Look(c.receiver, perhaps);
            Look(c.arguments, perhaps);
            Look(c.block, perhaps);
        }
        Look(code, false);
        return new(fine, uses);
    }

    /// <summary>Whether a method can get such an object as an argument.</summary>
    /// <param name="inner">What it knows.</param>
    public bool StaysIn(KnownMethod m, int argument, Names inner, int depth)
    {
        var name = ((RequiredParameterNode)Parameters(m).requireds[argument]).name;
        return !Assigns(m.Def.body, name) && Stays(m.Def.body, n => n is LocalVariableReadNode x && x.name == name, inner, depth) is { Fine: true, Uses: > 0 };
    }

    /// <summary>The same for a call that is about to be emitted.</summary>
    public bool Keeps(KnownMethod m, CallNode c, int argument, KnownClass self, bool temporary, Names names) =>
        StaysIn(m, argument, Inside(m, c, self, temporary, names, 0), 1);

    /// <summary>Whether a method leaves the object that it is called on in variables.</summary>
    public bool Keeps(KnownMethod m, CallNode c, KnownClass self, Names names) => Stays(m.Def.body, IsSelf, Inside(m, c, self, true, names, 0), 1).Fine;

    static bool Assigns(Node n, string name)
    {
        if (n == null)
            return false;
        bool found = n switch
        {
            LocalVariableWriteNode x => x.name == name,
            LocalVariableOperatorWriteNode x => x.name == name,
            LocalVariableOrWriteNode x => x.name == name,
            LocalVariableAndWriteNode x => x.name == name,
            LocalVariableTargetNode x => x.name == name,
            _ => false,
        };
        n.Kids(k => found = found || Assigns(k, name));
        return found;
    }

    // ---- variables

    /// <summary>Finds the variables in a method, block or program that only get such an object.</summary>
    public void Find(Node root)
    {
        if (!On || compiler.InPrelude || !compiler.CanHaveLoops || compiler.Refined || All.WithMethod.Count == 0 && All.Classes.Count == 0)
            return;
        if (compiler.Sc.TryGetValue(root, out var s))
            root.Kids(k => Search(k, s));
    }

    void Search(Node n, Scope s)
    {
        if (n is DefNode or ClassNode or ModuleNode or SingletonClassNode or BlockNode or LambdaNode or ForNode && !compiler.Sc.TryGetValue(n, out s))
            return; // it is compiled on its own
        if (n is StatementsNode { body: var all })
            for (int i = 0; i < all.Length - 1; i++)
                if (all[i] is LocalVariableWriteNode { depth: 0 } w && Bare(w.value) is CallNode or IfNode or UnlessNode && !s.Refined)
                    Variable(w, all, i, s);
        n.Kids(k => Search(k, s));
    }

    /// <summary>Whether the code calls a method on a variable that is no operator.</summary>
    static bool IsLikely(Node n, string name)
    {
        bool found = n is CallNode { receiver: LocalVariableReadNode x } c && x.name == name && !IsOperator(c.name);
        n.Kids(k => found = found || IsLikely(k, name));
        return found;
    }

    void Variable(LocalVariableWriteNode w, Node[] all, int at, Scope s)
    {
        var around = AroundOf(Compiler.Label(s));
        var names = new Names((name, depth) => depth == 0 ? ClassOf(s, name) : null, null, false, around);
        if (s.All || s.Cap.Contains(w.name) || Class(w.value, names, all.Skip(at + 1).Any(n => IsLikely(n, w.name))) is not { } c)
            return;
        // it has to be the only one that sets the variable, and whatever reads it has to come afterwards
        List<Node> later = [];
        for (int i = at + 1; i < all.Length; i++)
            Reads(all[i], later);
        List<Node> everywhere = [];
        int writes = 0;
        void Count(Node n)
        {
            if (n is DefNode or ClassNode or ModuleNode or SingletonClassNode && n != s.N)
                return;
            writes += n switch
            {
                LocalVariableWriteNode x when x.name == w.name => 1,
                LocalVariableOperatorWriteNode x when x.name == w.name => 2,
                LocalVariableOrWriteNode x when x.name == w.name => 2,
                LocalVariableAndWriteNode x when x.name == w.name => 2,
                LocalVariableTargetNode x when x.name == w.name => 2,
                _ => 0,
            };
            n.Kids(Count);
        }
        void Reads(Node n, List<Node> to)
        {
            if (n is DefNode or ClassNode or ModuleNode or SingletonClassNode && n != s.N)
                return;
            if (n is LocalVariableReadNode x && x.name == w.name)
                to.Add(n);
            n.Kids(k => Reads(k, to));
        }
        Count((Node)s.N);
        Reads((Node)s.N, everywhere);
        if (writes != 1 || everywhere.Count != later.Count || later.Count == 0)
            return;
        var inner = names with { Of = (name, depth) => depth != 0 ? null : name == w.name ? c : ClassOf(s, name) };
        int uses = 0;
        for (int i = at + 1; i < all.Length; i++)
        {
            var fate = Stays(all[i], n => n is LocalVariableReadNode x && x.name == w.name, inner, 0);
            if (!fate.Fine)
                return;
            uses += fate.Uses;
        }
        if (uses == 0)
            return;
        variables[(s, w.name)] = c;
        reads.UnionWith(later);
    }

    // ---- copies

    readonly Dictionary<CallNode, DefNode> copies = [];
    readonly Dictionary<Node, int> weights = [];

    /// <summary>The code of a method for one call, or null if there is already too much. Code can be emitted more than once, and gets the same.</summary>
    /// <param name="root">The method or block that is being compiled.</param>
    /// <param name="around">The labels of the methods whose code the call is in.</param>
    public DefNode CopyFor(CallNode c, KnownMethod m, Node root, IReadOnlyList<string> around)
    {
        if (copies.TryGetValue(c, out var copy))
            return copy;
        int weight = weights.GetValueOrDefault(root),
            more = 1 + (m.Def.body == null ? 0 : SmallMethods.Weigh(m.Def.body));
        if (around.Count < Depth && !around.Contains(m.Label) && m.Encoding == compiler.enc && weight + more <= RootLimit && m.CopyFor(c) is { } made)
        {
            compiler.AddCallee(made, m);
            if (compiler.Sc[made].HasCell)
                compiler.RemoveCallee(made);
            else
            {
                weights[root] = weight + more;
                copy = made;
                Find(made);
            }
        }
        return copies[c] = copy;
    }
}

static class NamesExtensions
{
    /// <summary>The class of the object that Stays asks about, for a call on it.</summary>
    public static KnownClass Class(this Temporaries.Names names, CallNode c, bool self) =>
        self ? names.Self : c.receiver is LocalVariableReadNode x ? names.Of(x.name, x.depth) : null;
}
