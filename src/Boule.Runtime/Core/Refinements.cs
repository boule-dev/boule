using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using static Boule.Runtime.RT;

namespace Boule.Runtime;

/// <summary>What `refine` makes: the methods that a class or module gets wherever the refinement is active.</summary>
public sealed class Refinement : RClass
{
    public readonly RClass Target;

    /// <summary>The module that `using` takes.</summary>
    public readonly RClass DefinedIn;

    /// <summary>It has operators that compiled code computes itself unless told otherwise.</summary>
    internal volatile bool Operators;

    public Refinement(RClass target, RClass definedIn)
        : base(null, null, true)
    {
        Target = target;
        DefinedIn = definedIn;
        Class = CRefinement;
    }

    /// <summary>C can make one that refines nothing.</summary>
    public string Label => Target == null ? base.Label : $"#<refinement:{RT.Inspect(Target)}@{RT.Inspect(DefinedIn)}>";
}

/// <summary>
/// The refinements that are active in some code. Code that `using` activates more in gets a new object, so methods defined before
/// keep theirs. Methods can be added to a refinement at any time.
/// </summary>
public sealed class Refinements
{
    /// <summary>Per refined class or module, the newest first. Never changed, only replaced.</summary>
    sealed class Table
    {
        public volatile Dictionary<RClass, Refinement[]> Active = new(ReferenceEqualityComparer.Instance);

        public Table() { }

        public Table(Table from)
        {
            Active = from.Active;
        }

        /// <returns>whether it was not active yet</returns>
        public bool Add(Refinement r)
        {
            var known = Active.GetValueOrDefault(r.Target) ?? [];
            if (known.Contains(r))
                return false;
            Active = new(Active, ReferenceEqualityComparer.Instance) { [r.Target] = [r, .. known] };
            return true;
        }
    }

    readonly Table table;

    /// <summary>For a `refine` block, those of the code around it. They come after all of the module's own.</summary>
    readonly Refinements outer;

    Refinements(Table table, Refinements outer)
    {
        this.table = table;
        this.outer = outer;
    }

    /// <summary>For the module whose `refine` blocks see each other's methods.</summary>
    internal Refinements()
        : this(new(), null) { }

    /// <summary>For a copy of the module. It has the same refinements.</summary>
    internal Refinements Copy() => new(new(table), outer);

    internal Refinements Within(Refinements around) => new(table, around);

    /// <summary>With more refinements in front, for `using`.</summary>
    internal static Refinements Using(Refinements old, IEnumerable<Refinement> more)
    {
        var t = old == null ? new Table() : new Table(old.table);
        bool changed = false;
        foreach (var r in more)
            changed |= t.Add(r);
        return changed ? new(t, old?.outer) : old;
    }

    /// <summary>The refinement of a class in this module, made if necessary.</summary>
    internal Refinement Of(RClass target, RClass module)
    {
        lock (this)
        {
            if (table.Active.TryGetValue(target, out var known))
                return known[0];
            var r = new Refinement(target, module);
            table.Add(r);
            Invalidate(null);
            return r;
        }
    }

    public IEnumerable<Refinement> All
    {
        get
        {
            for (var level = this; level != null; level = level.outer)
                foreach (var list in level.table.Active.Values)
                foreach (var r in list)
                    yield return r;
        }
    }

    // ---- method lookup

    /// <summary>What is known until some method anywhere changes.</summary>
    sealed class Known(int epoch, HashSet<string> names)
    {
        public readonly int Epoch = epoch;

        /// <summary>The names of all refined methods. Any other method is found as usual.</summary>
        public readonly HashSet<string> Names = names;
        public readonly ConcurrentDictionary<(RClass, string), (Code Method, bool Refined)> Found = new();
    }

    volatile Known known;

    Known Now()
    {
        var k = known;
        if (k != null && k.Epoch == MethodEpoch)
            return k;
        int epoch = MethodEpoch; // a change from now on makes this stale again
        return known = new(epoch, [.. All.SelectMany(r => r.M.Keys)]);
    }

    /// <summary>The method that a call finds where these refinements are active.</summary>
    public Code Find(RClass c, string n) => Look(c, n).Method;

    /// <summary>The same, but only if it is a refined one.</summary>
    public Code FindRefined(RClass c, string n) => Look(c, n) is (var m, true) ? m : null;

    (Code Method, bool Refined) Look(RClass c, string n)
    {
        var k = Now();
        if (!k.Names.Contains(n))
            return (c.Find(n), false);
        if (k.Found.TryGetValue((c, n), out var found))
            return found;
        found = First(c.Ancestors(), 0, n, this);
        if (found.Method is LazyCode lazy)
            found.Method = lazy.Real();
        return k.Found[(c, n)] = found;
    }

    /// <summary>The method that a super in <paramref name="home"/> means, or null.</summary>
    /// <param name="refined">Whether it can be one of an active refinement.</param>
    internal static Code Super(RClass c, Code home, bool refined = true)
    {
        if (home.Name == null)
            return null;
        var all = c.Ancestors();
        var own = home.Owner as Refinement;
        int at = Array.IndexOf(all, own?.Target ?? (RT.AfterAlias(c, home) ? home.Alias.In : home.CopiedFrom ?? home.Owner));
        if (at < 0 && !RT.OnlyBound(c, home))
            return null;
        // from a refinement on to the class itself, with its prepended modules
        at = own != null && at >= 0 ? Start(all, at) : at + 1;
        var active = refined && home.Refs != null && home.Refs.Now().Names.Contains(home.Name) ? home.Refs : null;
        return First(all, at, home.Name, active, home).Method;
    }

    /// <summary>
    /// The first method in the ancestors from an index on. The refinements of a class come before the modules prepended to it, and
    /// so after its subclasses. Only .NET extension methods wait for what comes later, up to Object, since in C# the members of an
    /// object go first, and an interface may be before a base class or Array. If there is nothing else, all of them are overloads.
    /// </summary>
    static (Code Method, bool Refined) First(RClass[] all, int from, string n, Refinements active, Code super = null)
    {
        var refined = active?.In(all);
        var within = (super?.Owner as Refinement)?.Target;
        Code before = null; // it passes on to the method that is still looked for
        List<NetMethod> extensions = null;
        for (int i = from; i < all.Length; i++)
        {
            if (extensions != null && all[i] == CObject)
                break;
            if (refined != null)
            {
                // a super in a refinement has been to the classes that this one is prepended to,
                // unless it is of a module that is only bound to the object: then nothing has been searched yet
                bool been = i == from && within != null && Array.IndexOf(all, within) >= 0;
                foreach (var (start, target) in refined)
                {
                    if (start != i || been && target != within)
                        continue;
                    been = false;
                    if (active.Refined(target, n, super, ref extensions) is { } r)
                        return (r is Undef ? null : r, true);
                }
            }
            // private :foo in a refinement makes a copy of the class's method: a super in it must not find the original
            if (all[i].Has(n, out var m) && !(within != null && m.Origin == super.Origin))
            {
                if (m.PassesOn && refined != null)
                    before ??= m;
                else
                    return (m is Undef ? null : before ?? m, false);
            }
        }
        return extensions == null ? default : (NetMethod.Merge(extensions), true);
    }

    /// <summary>Which of the ancestors are refined, and where their refinements belong.</summary>
    List<(int Start, RClass Target)> In(RClass[] all)
    {
        List<(int, RClass)> found = null;
        for (int i = all.Length - 1; i >= 0; i--) // a class goes before the modules prepended to it
            for (var level = this; level != null; level = level.outer)
                if (level.table.Active.ContainsKey(all[i]))
                {
                    (found ??= []).Add((Start(all, i), all[i]));
                    break;
                }
        // extension methods for List<T> and the like
        for (int i = 0; i < all.Length; i++)
            if (all[i] is NetClass { Definition: { } open })
                for (var level = this; level != null; level = level.outer)
                    if (level.table.Active.ContainsKey(open))
                    {
                        (found ??= []).Add((Start(all, i), open));
                        break;
                    }
        return found;
    }

    /// <summary>Where a class with its prepended modules begins.</summary>
    static int Start(RClass[] all, int at)
    {
        var c = all[at];
        if (c.Pre.Count == 0)
            return at;
        var own = c.Ancestors();
        int self = Array.IndexOf(own, c);
        while (at > 0 && Array.IndexOf(own, all[at - 1], 0, self) >= 0)
            at--;
        return at;
    }

    Code Refined(RClass target, string n, Code super, ref List<NetMethod> extensions)
    {
        for (var level = this; level != null; level = level.outer)
            if (
                level.table.Active.TryGetValue(target, out var list)
                && FirstOf(list, n, ref extensions) is { } m
                && (super == null || m.Origin != super.Origin) // like CRuby, goes on with the code around, not with the list
            )
                return m;
        return null;
    }

    static Code FirstOf(Refinement[] list, string n, ref List<NetMethod> extensions)
    {
        foreach (var r in list)
            if (r.Has(n, out var m))
                if (m is NetMethod { IsExtension: true } e)
                    (extensions ??= []).Add(e);
                else
                    return m;
        return null;
    }

    /// <summary>The names of all methods that any refinement ever had. Calls of others need not ask what is active.</summary>
    static readonly ConcurrentDictionary<string, bool> names = new();

    /// <summary>Before the refinement gets the method, so that a call site that misses the name gets invalidated.</summary>
    internal static void NoteName(string n) => names[n] = true;

    internal static bool IsRefined(string n) => names.ContainsKey(n);

    // ---- operators that compiled code computes itself

    /// <summary>Counts changes, also the redefinition of an operator without a refinement (RT.BopRedef). 0 if there was none.</summary>
    static int operators;
    int seenOperators = -1;
    bool plain;

    internal static void NoteOperator(Refinement r)
    {
        r.Operators = true;
        NoteOperators();
    }

    internal static void NoteOperators() => Interlocked.Increment(ref operators);

    /// <summary>For the start: the prelude's own definitions do not count.</summary>
    public static void ForgetOperators() => operators = 0;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool NoOperators() => operators == 0;

    /// <summary>Whether compiled code may add numbers and read arrays without calling a method.</summary>
    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool PlainOperators(Refinements active) =>
        active == null ? !BopRedef : active.HasPlainOperators();

    bool HasPlainOperators()
    {
        int now = Volatile.Read(ref operators);
        if (Volatile.Read(ref seenOperators) == now)
            return plain;
        plain = !BopRedef && !All.Any(r => r.Operators);
        Volatile.Write(ref seenOperators, now);
        return plain;
    }
}

/// <summary>
/// A built-in method that depends on the refinements of the code that calls it, such as send. The call site gets a copy that knows them.
/// </summary>
public interface ICallerAware
{
    /// <param name="caller">Null if not known. Only a method with <see cref="PerCall"/> may keep it.</param>
    Code For(Refinements active, Code caller);

    /// <summary>The call site must ask again each time.</summary>
    bool PerCall => false;
}

public delegate Value RefinedFn(Refinements active, Value s, Proc b, Value[] a);

/// <summary>Takes min to max arguments; max is -1 for no limit.</summary>
public class Scoped : MN, ICallerAware
{
    readonly int min,
        max;
    readonly RefinedFn f;
    internal override Delegate Frame => f;
    internal override Waiting Waiting { get => field ?? CopyOf?.Waiting; set; }

    /// <summary>eval, class_eval or module_eval, which can take a string of code</summary>
    internal bool RunsCode { get; init; }

    public Scoped(int min, int max, RefinedFn f)
    {
        this.min = min;
        this.max = max;
        this.f = f;
        Arity = min == max ? min : -min - 1;
        MaxArgs = max;
    }

    public Code For(Refinements active, Code caller)
    {
        if (active == Refs)
            return this;
        var c = Clone();
        c.Refs = active;
        return c;
    }

    private protected Value Run(Value s, Value[] a) => f(Refs, s, null, a);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        if (a.Length < min || max >= 0 && a.Length > max)
            throw Wrong(a.Length);
        return f(Refs, s, b, a);
    }

    RubyError Wrong(int given) => RT.WrongCount(this, given, max < 0 ? $"{min}+" : min == max ? min : $"{min}..{max}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
        b != null && a.Length == 0 && Waiting is { } w ? await RT.Begun(w(s, b, a)) : CallN(s, b, a);
}

/// <summary>Kernel#respond_to?, which remembers its answers at a call site.</summary>
sealed class RespondTo(RefinedFn f) : Scoped(1, 2, f)
{
    FoundByName found; // only in the copy that a call site has

    internal RespondTo ForSite()
    {
        var c = (RespondTo)Clone();
        c.found = FoundByName.None;
        return c;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value name)
    {
        var known = Volatile.Read(ref found);
        if (known != null && known.For(ClassOf(s), name) is { } before)
            return before.Answer;
        if (Refs == null && name.O is RSymbol)
        {
            int epoch = MethodEpoch;
            bool has = MethDef(s, Str(name), false);
            // the program's own respond_to_missing? can say something else each time, and a TracePoint wants to see the calls of Kernel's
            if (has || !IsTracing && ClassOf(s).Find("respond_to_missing?") is { } missing && IsFirst(missing, CKernel))
            {
                if (known?.With(ClassOf(s), name, epoch, null, has) is { } more)
                    Volatile.Write(ref found, more);
                return has;
            }
        }
        return Run(s, [name]); // whatever can raise an error or run Ruby code: backtraces show respond_to? by its function
    }
}

/// <summary>Module#using and main.using, which change the code that calls them.</summary>
[StackTraceHidden]
public sealed class Using : MN, ICallerAware
{
    Code caller;

    public bool PerCall => true;

    public Code For(Refinements active, Code from)
    {
        var c = (Using)Clone();
        c.caller = from;
        return c;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        if (a.Length != 1)
            throw ArgErr(a.Length, 1);
        if (caller == null)
            throw Err(CNotImpl, "using must be called by its name, or by send(:using, ...)");
        bool main = s.O == Main || caller.Wrapped;
        if (main)
        {
            if (!caller.Wrapped && (caller.Name != null || caller.DefTarget != null || caller.Cref != null))
                throw Err(CRuntimeError, "main.using is permitted only at toplevel");
        }
        else if (caller.Name != null)
            throw Err(CRuntimeError, "Module#using is not permitted in methods");
        else if (caller.DefTarget != s.O && caller.Single?.Self.O != s.O)
            throw Err(CRuntimeError, "Module#using is not called on self");
        if (a[0].O is not RClass module)
        {
            var c = ClassOf(a[0]).Real();
            var given = c == CNil || c == CTrue || c == CFalse ? Inspect(a[0]) : c.Name;
            throw Err(CTypeError, $"wrong argument type {given} (expected Module)");
        }
        var more = module.ForUsing();
        if (b != null)
            Warn(
                $"{(main ? "main." : "Module#")}using doesn't call the given block"
                    + (module.Name == null ? ", maybe for Module.new." : ".")
            );
        caller.Refs = Refinements.Using(caller.Refs, more);
        return s;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) => CallN(s, b, a);
}

/// <summary>Enumerable#inject and reduce where refinements are active. They count for a method given by its name.</summary>
public sealed class InjectIn : MN
{
    readonly Code all;
    readonly Refinements active;

    public InjectIn(Code all, Refinements active)
    {
        this.all = all;
        this.active = active;
        Arity = all.Arity;
        MaxArgs = all.MaxArgs;
    }

    (Proc, Value[]) With(Proc b, Value[] a) =>
        b == null && a.Length is 1 or 2 && a[^1].O is (RSymbol or RString) ? (Named(ToS(a[^1])), a[..^1]) : (b, a);

    /// <summary>Like CRuby, takes a refined method only where the class has none of that name.</summary>
    CodeProc Named(string name)
    {
        CodeProc plain = CodeProc.FromSym(name),
            refined = CodeProc.FromSym(name, active);
        return new()
        {
            C = new BiN((_, _, p) => (ClassOf(p[0]).Find(name) == null ? refined : plain).Call2(p[0], null, p[0], p[1])),
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        (b, a) = With(b, a);
        return all.CallN(s, b, a);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        (b, a) = With(b, a);
        return await all.ACallN(s, b, a);
    }
}

public static partial class RT
{
    static void DefineRefinements()
    {
        var M = CModule;
        CRefinement = Cl("Refinement", CModule);
        foreach (var n in new[] { "append_features", "prepend_features", "extend_object" })
            Def(CRefinement, n, new Undef());
        Hide(M, "refine", new Scoped(1, 1, (_, s, b, a) => Refine((RClass)s.O, b, a[0])));
        Def(CClass, "refine", new Undef());
        Hide(M, "using", new Using());
        Hide(Sing(Main), "using", new Using());
        D0(M, "refinements", s => List(((RClass)s.O).Refines?.All));
        DefOwn(Sing(M), "used_refinements", new Scoped(0, 0, (active, s, b, a) => List(active?.All)));
        Def(
            Sing(M),
            "used_modules",
            new Scoped(0, 0, (active, s, b, a) => List(active?.All.Select(r => r.DefinedIn).Distinct()))
        );
        var R = CRefinement;
        D0(R, "target", s => ((Refinement)s.O).Target);
        F0 label = s => V(s.O is Refinement r ? r.Label : AnyS(s));
        D0(R, "to_s", label);
        D0(R, "inspect", label);
        D0(R, "ancestors", s => new RArray([s]));
        foreach (var n in new[] { "include", "prepend" })
            DN(R, n, (s, b, a) => throw Err(CTypeError, $"Refinement#{n} has been removed"));
        Hide(R, "import_methods", new Scoped(1, -1, ImportMethods));
    }

    static void Hide(RClass c, string n, Code m)
    {
        Def(c, n, m);
        m.V = Vis.Private;
    }

    static RArray List(IEnumerable<RClass> l) => new(l?.Select(c => (Value)c).ToArray() ?? []);

    static Value Refine(RClass module, Proc b, Value target)
    {
        if (b == null)
            throw Err(CArgumentError, "no block given");
        if (!b.Scoped)
            throw Err(CArgumentError, "can't pass a Proc as a block to Module#refine");
        if (target.O is not RClass c)
            throw Err(CTypeError, $"wrong argument type {ClassOf(target).Real().Label} (expected Class or Module)");
        if (module.Refines == null) // like CRuby, a frozen module that has refinements can get more
            Fz(module);
        Refinements own;
        lock (module.M)
            own = module.Refines ??= new();
        var r = own.Of(c, module);
        var body = AsBody(b, r);
        body.Home.Refs = own.Within(b.Home.Refs);
        Un(body.Call0(r, null));
        return r;
    }

    /// <summary>
    /// A copy of a block that runs as the body of a class: it has its own `using`, `private` and target of `def`. Only blocks that
    /// define methods or deal with refinements need it.
    /// </summary>
    internal static Proc AsBody(Proc b, RClass c)
    {
        if (!b.Scoped)
            return b;
        var own = Lexical(b.Home).Clone();
        own.DefTarget = c;
        own.Single = null;
        return AsBody(b, own);
    }

    /// <summary>The same for instance_eval, where `def` makes singleton methods.</summary>
    internal static Proc OnSingleton(Proc b, Value self)
    {
        if (!b.Scoped)
            return b;
        var own = Lexical(b.Home).Clone();
        own.DefTarget = null;
        own.Single = new(self);
        return AsBody(b, own);
    }

    static Proc AsBody(Proc b, Code own)
    {
        own.IsBody = true;
        own.Body = own; // for a bare private, also in a method
        own.VisGiven = false;
        own.DefVis = Vis.Public;
        own.ModFunc = false;
        var body = b.CloneP();
        body.Home = b.Home is ProcMethod m ? m.WrittenIn(own) : own;
        body.Home.IsBody = true;
        body.CopyOf = b.CopyOf ?? b;
        return body;
    }

    static Value ImportMethods(Refinements active, Value s, Proc b, Value[] a)
    {
        foreach (var m in a)
        {
            if (m.O is not RClass { IsMod: true } c)
                throw Err(
                    CTypeError,
                    $"wrong argument type {(m.O is RClass ? "Class" : ClassOf(m).Real().Label)} (expected Module)"
                );
            if (c.Ancestors().Length > 1)
                Warn($"{Inspect(m)} has ancestors, but Refinement#import_methods doesn't import their methods");
        }
        foreach (var m in a)
        foreach (var (n, code) in ((RClass)m.O).M)
        {
            if (code.Source?.ForRefinements() is not { } unit)
                throw Err(
                    CArgumentError,
                    $"Can't import method which is not defined with Ruby code: {Inspect(m)}#{n}"
                );
            var copy = new LazyCode(unit)
            {
                Cref = code.Cref,
                // those of the module that refines, then those around the def, but not those around the `refine` block
                Refs = active?.Within(code.Refs) ?? code.Refs,
                Arity = code.Arity,
                MaxArgs = code.MaxArgs,
            };
            Def((RClass)s.O, n, copy);
            copy.V = code.V;
            Tell((RClass)s.O, n, "added");
        }
        return s;
    }

    // ---- for code in files that deal with refinements, where the other methods here are not enough

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Code LookIn(Site s, Value r, Code home)
    {
        var e = s.E;
        var c = ClassOf(r);
        if (c == e.Cls)
            return e.T;
        var active = home.Refs;
        return c == e.RefinedCls && active == e.Refs ? e.T : LookOn(s, r, active, home);
    }

    internal static Code LookOn(Site s, Value r, Refinements active, Code caller)
    {
        var c = ClassOf(r);
        for (var e = s.E; e != null; e = e.Next)
            if (e.Cls == c || e.RefinedCls == c && e.Refs == active)
                return e.T;
        return Miss(s, r, active, caller);
    }

    [CompiledCode(1)]
    public static Proc InitProcIn(Proc p, int arity, int maxArgs, Value self, Code home, Proc outer)
    {
        p.Scoped = true;
        return InitProc(p, arity, maxArgs, self, home, outer);
    }

    /// <summary>For a block argument that Module#refine must be able to tell from a block.</summary>
    [CompiledCode(1)]
    public static Proc NotLiteral(Proc p)
    {
        if (p is not { Scoped: true })
            return p;
        p = p.CloneP();
        p.Scoped = false;
        return p;
    }

    [CompiledCode(1)]
    public static Proc ToProcIn(Value v, Refinements active)
    {
        if (active == null || v.IsNil || v.O is Proc)
            return ToProc(v);
        if (v.O is RSymbol s)
            return CodeProc.FromSym(s, active);
        return active.FindRefined(ClassOf(v), "to_proc") is { } m
            ? m.Call0(v, null).O as Proc ?? throw Err(CTypeError, "wrong argument type (expected Proc)")
            : ToProc(v);
    }

    /// <summary>Part of an interpolated string.</summary>
    [CompiledCode(1)]
    public static Value PartIn(Value v, Refinements active) =>
        active != null
        && v.O is not RString
        && active.FindRefined(ClassOf(v), "to_s") is { } m
        && m.Call0(v, null) is { O: RString } s
            ? s
            : v;

    [CompiledCode(1)]
    public static Value NotIn(Value v, Refinements active) =>
        active?.FindRefined(ClassOf(v), "!") is { } m ? m.Call0(v, null) : Not(v);

    [CompiledCode(1)]
    public static bool CaseEqIn(Value pat, Value v, Refinements active) =>
        active?.FindRefined(ClassOf(pat), "===") is { } m ? Truthy(m.Call1(pat, null, v)) : CaseEq(pat, v);

    [CompiledCode(1)]
    public static bool CaseSplatIn(Value l, Value v, Refinements active)
    {
        foreach (var p in ToA(l).ToArray())
            if (CaseEqIn(p, v, active))
                return true;
        return false;
    }

    [CompiledCode(1)]
    public static bool RescueMatchIn(Value list, Value exc, Refinements active)
    {
        if (list.O is not RArray a)
            return active?.FindRefined(ClassOf(list), "===") is { } m && list.O is RClass
                ? Truthy(m.Call1(list, null, exc))
                : RescueMatch(list, exc);
        foreach (var c in a.ToArray())
            if (RescueMatchIn(c, exc, active))
                return true;
        return false;
    }

    [CompiledCode(1)]
    public static RArray PatArrIn(Value v, int n, bool rest, Refinements active)
    {
        if (active?.FindRefined(ClassOf(v), "deconstruct") is { } m)
            v = m.Call0(v, null) is { O: RArray } a ? a : throw Err(CTypeError, "deconstruct must return Array");
        return PatArr(v, n, rest);
    }

    [CompiledCode(1)]
    public static Value PatHashIn(Value v, Value[] keys, bool rest, Refinements active)
    {
        if (active?.FindRefined(ClassOf(v), "deconstruct_keys") is { } m)
            v = m.Call1(v, null, rest ? Nil : new RArray(keys)) is { O: RHash } h
                ? h
                : throw Err(CTypeError, "deconstruct_keys must return Hash");
        return PatHash(v, keys, rest);
    }

    /// <summary>What a for loop assigns for a yield with these arguments.</summary>
    [CompiledCode(1)]
    public static Value ForItem(Value[] a, bool several) =>
        a.Length == 1 ? a[0]
        : several ? new RArray(a)
        : a.Length == 0 ? Nil
        : a[0];

    static LazyUnit[] injects = [];

    /// <summary>For when Enumerable is complete.</summary>
    public static void NoteInject() =>
        injects = [CEnumerable.M["inject"].Source, CEnumerable.M["reduce"].Source];

    static bool IsBuiltInInject(Code m) => m.Name is "inject" or "reduce" && injects.Contains(m.Source);

    public static bool MethDefIn(Value r, string n, bool f, Refinements active)
    {
        if (active == null)
            return MethDef(r, n, f);
        var m = active.Find(ClassOf(r), n);
        return m != null && (f || m.V == Vis.Public) && !m.Unimplemented;
    }

    [CompiledCode(1)]
    public static bool DefdMIn(Value r, string n, bool f, Refinements active) =>
        active != null && MethDefIn(r, n, f, active) || DefdM(r, n, f);
}
