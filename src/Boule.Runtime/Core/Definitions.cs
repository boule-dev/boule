using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>An object that `def` in an instance_eval adds methods to. It gets a singleton class only when there is one.</summary>
sealed class SingletonOf(Value self)
{
    public readonly Value Self = self;

    public RClass Class => RT.Sing(Self);
}

/// <summary>What alias knows about the method it made. The method itself goes by the name and class of the original, for super.</summary>
sealed record AliasInfo(string Name, RClass In);

/// <summary>Defining, removing and naming methods.</summary>
public static partial class RT
{
    static readonly HashSet<string> hookNames =
    [
        "method_added", "method_removed", "method_undefined",
        "singleton_method_added", "singleton_method_removed", "singleton_method_undefined",
        "const_added",
    ];

    static bool hooked; // the program defines one of hookNames

    /// <summary>Gives a module private copies of its functions, for programs that include it.</summary>
    static void ModuleFunctions(RClass m, params string[] except)
    {
        foreach (var (name, f) in Sing(m).M.ToArray())
            if (!name.StartsWith("__") && !except.Contains(name) && !m.M.ContainsKey(name))
            {
                Def(m, name, f.Clone());
                m.M[name].V = Vis.Private;
            }
    }

    /// <summary>Whether it is the singleton class of a number: Numeric has a singleton_method_added of its own, which refuses.</summary>
    static bool IsOfNumber(RClass c) => c.IsSing && c.Attached is not RClass && ClassOf(new Value(c.Attached)).Is(CNumeric);

    /// <summary>
    /// Whether a method is one that home has had from the start, or a copy of it, as public and alias make. Not if the program has opened that class and
    /// defined its own.
    /// </summary>
    internal static bool IsFirst(Code m, RClass home) => m.Owner == home && (!home.M.Changed || home.M.Original(m.Name, out var first) && first.Origin == m.Origin);

    /// <summary>Tells the program about a method that was added, removed or undefined, if it wants to know.</summary>
    internal static void Tell(RClass c, string name, string what)
    {
        if (!hooked && !IsOfNumber(c))
            return;
        Value to = c.IsSing ? new Value(c.Attached) : c;
        var hook = ClassOf(to).Find((c.IsSing ? "singleton_method_" : "method_") + what);
        if (hook == null)
            Send(to, (c.IsSing ? "singleton_method_" : "method_") + what, RSymbol.Get(name)); // method_missing, or an error
        else if (!IsFirst(hook, CBasic) && !IsFirst(hook, CModule))
            hook.Traced().Call1(to, null, RSymbol.Get(name));
    }

    /// <summary>
    /// Whether code that only defines methods can do so without a frame of its own: nothing can fail, warn or call Ruby code, which would show the line.
    /// </summary>
    /// <param name="names">What the code defines</param>
    /// <param name="own">What it defines for self alone</param>
    /// <param name="olds">What it gives another name to, and does not define itself</param>
    /// <param name="visibilities">The methods such as private that it calls</param>
    public static bool DefinesQuietly(BindObj at, List<string> names, List<string> own, List<string> olds, List<string> visibilities)
    {
        if (traced != 0 || !preludeDone || Truthy(Verbose) || CoveredFile.NotesMethods)
            return false;
        foreach (var by in visibilities)
            if (at.Self.O is not RClass || ClassOf(at.Self).Find(by) is not { } m || !IsFirst(m, CModule))
                return false;
        if (own.Count > 0 && !(at.Self.O is RClass && QuietFor(at.Self, own)))
            return false;
        if (names.Count == 0)
            return true;
        var home = Lexical(at.Home);
        RClass c;
        if (home is { DefTarget: null, Single.Self: var one })
        {
            // not DefineeOf: it makes a singleton class, or raises an error, and both would show
            if (!QuietFor(one, names))
                return false;
            c = ClassOf(one);
        }
        else
        {
            c = DefineeOf(home);
            if (c.IsSing ? !QuietFor(new(c.Attached), names) : c is Refinement or NetClass || c.Frozen || !AreQuiet(names) || !Unheard(c, "method_added"))
                return false;
        }
        foreach (var old in olds)
            if ((c.Find(old) ?? (c.IsMod ? CObject.Find(old) : null)) is null or Undef)
                return false;
        return true;

        static bool AreQuiet(List<string> names) => !names.Any(name => hookNames.Contains(name) || name is "object_id" or "__id__" or "__send__" or "initialize");

        static bool Unheard(Value by, string name) => !hooked || ClassOf(by).Find(name) is { } hook && (IsFirst(hook, CBasic) || IsFirst(hook, CModule));

        // for singleton methods
        static bool QuietFor(Value one, List<string> names) =>
            one.O is not (null or RSymbol or RBig or NetClass)
            && one.O != FloatTag
            && !IsFrozen(one.O)
            && ClassOf(one) is var its
            && its is not NetClass and { Frozen: false } // the singleton class can be frozen alone
            && (one.O is RClass || !its.Is(CNumeric))
            && AreQuiet(names)
            && Unheard(one, "singleton_method_added");
    }

    /// <summary>What a bare private or the like does, for DefinesQuietly.</summary>
    public static void SetVisibilityQuietly(BindObj at, string by, bool inMethod)
    {
        ((RClass)at.Self.O).VisibilityCalled = by;
        VisibilityAround(Nil, at.Self, by, at.Home, inMethod ? 1 : 2);
    }

    /// <summary>Tells the program about the singleton methods that a class made by Struct.new or Data.define has in CRuby.</summary>
    static void TellOfMembers(RClass c, params ReadOnlySpan<string> names)
    {
        if (hooked)
            foreach (var name in names)
                Tell(Sing(c), name, "added");
    }

    /// <summary>Raises if methods, constants and class variables of c cannot change.</summary>
    static void Changing(RClass c)
    {
        if (c.IsSing && (c.Frozen || IsFrozen(c.Attached)))
            throw FrozenErr(c.Attached);
        Fz(c);
    }

    /// <summary>What `def`, `alias` and `undef` in some code change.</summary>
    static RClass DefineeOf(Code from)
    {
        from = Lexical(from);
        return from.DefTarget ?? from.Single?.Class ?? from.Owner ?? CObject;
    }

    /// <summary>The visibility that a bare private or the like gives to the methods that some code defines on c.</summary>
    static Vis DefaultVisibility(Code from, RClass c)
    {
        if (from is ProcMethod { IsBody: false }) // a method, although its block may be written in the body of a class
            return Vis.Public;
        from = Lexical(from);
        if (c == CObject && from.Name == null && !from.IsBody && from.DefTarget == null && from.Cref == null && Booted)
            return from.VisGiven ? from.DefVis : Vis.Private; // the main program
        return c == from.DefTarget || from.Single != null && c == from.Single.Class ? from.DefVis : Vis.Public;
    }

    /// <summary>
    /// Gives the methods that attr_reader or define_method returned the visibility of the code that called it.
    /// </summary>
    [CompiledCode(4)]
    public static Value DefinedHere(Value names, Value self, string by, Code from)
    {
        if (from is ProcMethod { IsBody: false } || self.O is not RClass c || (from = Lexical(from)).DefVis == Vis.Public && !from.ModFunc || c != from.DefTarget)
            return names;
        if (ClassOf(self).Find(by) is not { } m || m.Owner != CModule)
            return names;
        foreach (var name in names.O is RArray several ? several.ToArray() : [names])
            if (from.ModFunc)
                ModuleFunction(c, Str(name));
            else
                SetVisibility(c, Str(name), from.DefVis);
        Invalidate(null);
        return names;
    }

    /// <summary>Notes where a call of attr_reader or the like was, for Method#source_location.</summary>
    [CompiledCode(9)]
    public static Value AttributesHere(Value names, Value self, string by, Code from, int line)
    {
        if (self.O is not RClass c || names.O is not RArray list || ClassOf(self).Find(by) is not { } m || m.Owner != CModule)
            return names;
        var file = Backtrace.FileOf(from);
        foreach (var name in list.ToArray())
            switch (name.O is RSymbol symbol ? c.M.GetValueOrDefault(symbol.Name) : null)
            {
                case AttrR r:
                    r.Place = (file, line);
                    break;
                case AttrW w:
                    w.Place = (file, line);
                    break;
            }
        return names;
    }

    static void ModuleFunction(RClass c, string name)
    {
        var copy = FindForChange(c, name).Clone();
        copy.V = Vis.Public;
        Def(Sing(c), name, copy);
        copy.V = Vis.Public; // also initialize
        SetVisibility(c, name, Vis.Private);
        Tell(Sing(c), name, "added");
    }

    internal static void Alias(RClass c, string name, string old)
    {
        Changing(c);
        var m = FindForChange(c, old).Clone();
        var (owner, copied, first) = (m.Owner, m.CopiedFrom, m.Name);
        Def(c, name, m);
        m.Owner = owner;
        m.CopiedFrom = copied;
        m.Name = first;
        m.Alias = new(name, c);
        if (preludeDone)
            aliased.TryAdd(m.Origin, m.Origin);
        Tell(c, name, "added");
    }

    internal static void Undefine(RClass c, string name)
    {
        Changing(c);
        if (preludeDone) // it also undefines what Numeric does not have yet
            FindForChange(c, name, true);
        Def(c, name, new Undef());
        Tell(c, name, "undefined");
    }

    static void RemoveMethod(RClass c, string name)
    {
        Changing(c);
        if (!c.Has(name, out var old) || old is Undef)
            throw NameErr($"method '{name}' not defined in {c.Label}", c, RSymbol.Get(name));
        c.M.Remove(name, out _);
        Invalidate(name == "method_missing" ? null : name); // calls of any name can have found it, as in Def
        if (name == "to_s")
            LookForOwnToS();
        else if (name == "===")
            LookForOwnCaseEq();
        else if (Array.IndexOf(onLiterals, name) >= 0)
            LookForOwnOnLiterals();
        if (name == "<=>")
            LookForOwnOrder();
        Tell(c, name, "removed");
    }

    static string AttributeName(RClass c, Value name)
    {
        var s = Str(name);
        return Ident(s) && s[^1] is not ('?' or '!' or '=')
            ? s
            : throw NameErr($"invalid attribute name '{s}'", c, name);
    }

    static void DefineAttributes()
    {
        var M = CModule;
        void Add(RClass c, string name, Code m, List<Value> added)
        {
            Def(c, name, m);
            Tell(c, name, "added");
            added.Add(RSymbol.Get(name));
        }
        FN Attributes(bool read, bool write) =>
            (s, b, a) =>
            {
                var c = (RClass)s.O;
                var added = new List<Value>();
                foreach (var x in a)
                {
                    var n = AttributeName(c, x);
                    if (read)
                        Add(c, n, new AttrR(n), added);
                    if (write)
                        Add(c, n + "=", new AttrW(n), added);
                }
                return new RArray([.. added]);
            };
        DN(M, "attr_reader", Attributes(true, false));
        DN(M, "attr_writer", Attributes(false, true));
        DN(M, "attr_accessor", Attributes(true, true));
        var writable = Attributes(true, true);
        var readable = Attributes(true, false);
        DN(M, "attr", (s, b, a) =>
        {
            if (a is not [var name, { O: var flag }] || flag != TrueO && flag != FalseO)
                return readable(s, b, a);
            if (Truthy(Verbose))
                Warn("optional boolean argument is obsoleted");
            return (flag == TrueO ? writable : readable)(s, b, [name]);
        });
    }

    static Value DefineMethod(RClass c, Proc b, Value[] a)
    {
        if (a.Length == 0 || a.Length > 2)
            throw ArgErr(a.Length, "1..2");
        Changing(c);
        if (a.Length == 2 && a[1].O is not (Proc or MethodObj))
            throw Err(CTypeError, $"wrong argument type {ClassOf(a[1]).Real().Label} (expected Proc/Method/UnboundMethod)");
        if (a.Length == 1 && b == null)
            throw Err(CArgumentError, "tried to create Proc object without a block");
        var name = Str(a[0]);
        if (a.Length == 2 && a[1].O is MethodObj method)
        {
            var owner = method.Owner;
            if (!owner.IsMod && !c.Is(owner))
                throw Err(
                    CTypeError,
                    owner.IsSing ? "can't bind singleton method to a different class" : $"bind argument must be a subclass of {owner.Label}"
                );
            var copy = method.Code.Clone();
            var first = copy.Name;
            copy.V = Vis.Public;
            Def(c, name, copy);
            if (first != name) // super and __method__ go by the name it was defined with
                (copy.Name, copy.Alias) = (first, new(name, c));
        }
        else
        {
            var block = a.Length == 2 ? (Proc)a[1].O : b;
            Def(c, name, CoveredFile.NotesMethods && SignatureOf(block)?.Covered != null ? new CountedProcMethod(block) : new ProcMethod(block));
        }
        Tell(c, name, "added");
        return RSymbol.Get(name);
    }

    /// <summary>The name that a method was called by, which an alias changes.</summary>
    [CompiledCode(4)]
    public static Value CalleeName(Code h) => h.Name == null ? Nil : RSymbol.Get(h.Alias?.Name ?? h.Name);

    /// <summary>Module.nesting</summary>
    [CompiledCode(4)]
    public static Value Nesting(Value module, Code from)
    {
        if (module.O != CModule)
            return Send(module, "nesting");
        var l = new RArray();
        for (var c = from.Cref; c != null; c = c.P)
            if (!c.Unlisted)
                l.Push(c.C);
        return l;
    }

    // ---- include, prepend and extend

    /// <summary>Each module has a method that does it, which it can replace, and one that hears about it.</summary>
    static Value Mix(Value to, Value[] modules, string how, string done, string refinement)
    {
        if (modules.Length == 0)
            throw ArgErr(0, "1+");
        foreach (var m in modules)
            if (m.O is Refinement)
                throw Err(CTypeError, refinement);
            else if (m.O is not RClass { IsMod: true })
                throw Err(CTypeError, $"wrong argument type {ClassOf(m).Real().Label} (expected Module)");
        foreach (var m in Enumerable.Reverse(modules)) // the first goes in front
        {
            foreach (var name in new[] { how, done })
                (ClassOf(m).Find(name) ?? MissingOr(m, name, true, false, null)).Traced().Call1(m, null, to);
        }
        return to;
    }

    static void OnlyModule(Value m)
    {
        if (m.O is not RClass { IsMod: true })
            throw Err(CTypeError, $"wrong argument type {ClassOf(m).Real().Label} (expected Module)");
    }

    static RClass MixedInto(Value module, Value c)
    {
        OnlyModule(module);
        return c.O as RClass
            ?? throw Err(CTypeError, $"wrong argument type {ClassOf(c).Real().Label} (expected Class or Module)");
    }

    static void NotCyclic(RClass into, RClass module, string how)
    {
        if (Array.IndexOf(module.Ancestors(), into) >= 0)
            throw Err(CArgumentError, $"cyclic {how} detected");
    }

    static void DefineMixing()
    {
        var M = CModule;
        DN(M, "include", (s, b, a) => Mix(s, a, "append_features", "included", "Cannot include refinement"));
        DN(M, "prepend", (s, b, a) => Mix(s, a, "prepend_features", "prepended", "Cannot prepend refinement"));
        D1(M, "append_features", (s, a) =>
        {
            var c = MixedInto(s, a);
            Changing(c);
            NotCyclic(c, (RClass)s.O, "include");
            if (!c.Is((RClass)s.O))
            {
                Include(c, (RClass)s.O);
                Invalidate(null);
                if (c.IsMod)
                {
                    LookForOwnToS();
                    LookForOwnOnLiterals();
                    LookForOwnOrder();
                }
                if (MayGiveCaseEq(c))
                    LookForOwnCaseEq();
                Interlocked.Increment(ref ConstEpoch);
            }
            return s;
        });
        D1(M, "prepend_features", (s, a) =>
        {
            var c = MixedInto(s, a);
            Changing(c);
            NotCyclic(c, (RClass)s.O, "prepend");
            Prepend(c, (RClass)s.O);
            if (c == CInteger || c == CFloat || c == CArray)
                RedefineOperators();
            Invalidate(null);
            LookForOwnToS();
            LookForOwnCaseEq();
            LookForOwnOnLiterals();
            LookForOwnOrder();
            Interlocked.Increment(ref ConstEpoch);
            return s;
        });
        D1(M, "extend_object", (s, a) =>
        {
            OnlyModule(s);
            // nil, true and false can be extended, and numbers and symbols have no singleton class
            if (a.O != null && IsFrozen(a.O) && !a.IsNil && a.O != TrueO && a.O != FalseO && a.O is not RSymbol)
                throw FrozenErr(a.O);
            var own = Sing(a);
            if (!own.Is((RClass)s.O))
                Include(own, (RClass)s.O);
            Invalidate(null);
            if (MayGiveCaseEq(own))
                LookForOwnCaseEq();
            return a;
        });
        foreach (var n in new[] { "append_features", "prepend_features", "extend_object" })
        {
            M.M[n].V = Vis.Private;
            Def(CClass, n, new Undef());
        }
    }

    // ---- who may call it

    /// <summary>Whether code with this self may call a protected method.</summary>
    static bool MayCall(Code m, Value self)
    {
        var owner = m.CopiedFrom ?? m.Owner;
        return ClassOf(self).Is(owner is Refinement r ? r.Target : owner);
    }

    /// <summary>As Look, for a call with a receiver, where a protected method depends on self.</summary>
    [MethodImpl(256)]
    [CompiledCode(4)]
    public static Code LookFrom(Site s, Value r, Value self)
    {
        var e = s.E;
        return ClassOf(r) == e.Cls ? e.T : LookFromSlow(s, r, self, null, null);
    }

    /// <summary>The same where refinements can be active.</summary>
    [MethodImpl(256)]
    [CompiledCode(4)]
    public static Code LookInFrom(Site s, Value r, Code home, Value self)
    {
        var e = s.E;
        return ClassOf(r) == e.Cls ? e.T : LookFromSlow(s, r, self, home.Refs, home);
    }

    [MethodImpl(8)]
    static Code LookFromSlow(Site s, Value r, Value self, Refinements active, Code home)
    {
        var c = ClassOf(r);
        if (s.Many && home == null && FindOfMany(s, r, c) is { } found)
            return found;
        for (var e = s.E; e != null; e = e.Next)
            if (e.Cls == c || e.RefinedCls == c && e.Refs == active)
                return e.T;
        int epoch = MethodEpoch;
        var by = ClassOf(self);
        if (s.Protected is { } known && known.Class == c && known.Caller == by && known.Epoch == epoch && known.Refs == active)
            return known.Method;
        var m = active != null ? active.Find(c, s.Name) : c.Find(s.Name);
        if (m is not { V: Vis.Protected })
            return Miss(s, r, active, home);
        if (!MayCall(m, self))
            return MissingOr(r, s.Name, false, false, m);
        m = Resolve(r, s.Name, false, false, active);
        s.Protected = new(c, by, epoch, active, m);
        return m;
    }

    /// <summary>Takes the place of a method that is not there or cannot be called: method_missing, or an error.</summary>
    static Code MissingOr(Value r, string n, bool fcall, bool vcall, Code hidden)
    {
        var why =
            hidden != null ? hidden.V == Vis.Protected ? Missing.Reason.Protected : Missing.Reason.Private
            : vcall ? Missing.Reason.Variable
            : Missing.Reason.Undefined;
        var mm = ClassOf(r).Find("method_missing");
        if (mm != null && !IsFirst(mm, CBasic))
            return new Missing(n, mm, why);
        return new NoSuchMethod(n, why, fcall);
    }

    /// <summary>What a Symbol as a block calls instead of a protected method, whoever calls it.</summary>
    internal static Code NotCallable(Value r, string n, Code hidden) => MissingOr(r, n, false, false, hidden);

    /// <summary>Raises when it is called, because the error has the arguments.</summary>
    sealed class NoSuchMethod(string n, Missing.Reason why, bool fcall) : MN
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a) => throw Error(s, a);

        internal RubyError Error(Value r, Value[] a) => Missing.Error(why, r, n, RSymbol.Get(n), a, fcall);
    }

    /// <summary>What super calls if there is nothing to call. It raises when it is called, as the error has the arguments.</summary>
    sealed class NoSuperMethod(string n) : MN
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a) =>
            throw NoMethodErr($"super: no superclass method '{n}' for {Desc(s)}", s, RSymbol.Get(n), a);
    }

    /// <summary>For defined?(receiver.name)</summary>
    [CompiledCode(4)]
    public static bool MethodDefined(Value r, string n, Value self)
    {
        if (ClassOf(r).Find(n) is { } m)
            return m.V == Vis.Public || m.V == Vis.Protected && MayCall(m, self);
        return (OwnRespondTo(r) is not { } own || AskRespondTo(own, r, "respond_to_missing?"))
            && ClassOf(r).Find("respond_to_missing?") is { } missing
            && !IsFirst(missing, CKernel)
            && Truthy(missing.Traced().CallN(r, null, [RSymbol.Get(n), false]));
    }

    /// <summary>A NameError or NoMethodError that knows what its message is about.</summary>
    internal static RubyError NameErr(string message, Value receiver, Value name, RClass c = null)
    {
        var e = MkExc(c ?? CNameError, message);
        IvPut(e, "@__name", name);
        IvPut(e, "@__receiver", receiver);
        return new(e);
    }

    internal static RubyError NoMethodErr(string message, Value receiver, Value name, Value[] args, bool own = false)
    {
        var e = NameErr(message, receiver, name, CNoMethodError);
        IvPut(e.Exc, "@__args", new RArray([.. args]));
        if (own)
            IvPut(e.Exc, "@__private", true);
        return e;
    }

    static bool preludeDone;

    static readonly string[] functions = (
        "Array Complex Float Hash Integer Pathname Rational String __callee__ __dir__ __method__ ` abort at_exit autoload autoload? "
        + "binding block_given? caller caller_locations catch eval exec exit exit! fail fork format gets global_variables iterator? "
        + "lambda load local_variables loop open p pp print printf proc putc puts raise rand readline readlines require require_relative "
        + "select set_trace_func sleep spawn sprintf srand syscall system test throw trace_var trap untrace_var warn"
    ).Split(' ');

    /// <summary>
    /// Methods of Kernel like puts are private, and also methods of the module itself. Called when all of them are defined.
    /// </summary>
    public static void HideFunctions()
    {
        NameArgumentFiles();
        preludeDone = true;
        var own = Sing(CKernel);
        foreach (var name in functions)
            foreach (var c in new[] { CKernel, CObject })
                if (c.M.TryGetValue(name, out var m))
                {
                    if (!own.M.ContainsKey(name))
                    {
                        var copy = m.Clone();
                        Def(own, name, copy);
                        copy.V = Vis.Public;
                    }
                    m.V = Vis.Private;
                }
        var process = (RClass)CObject.K["Process"].O;
        foreach (var name in new[] { "abort", "exit", "exit!", "fork", "spawn", "exec" })
            if (!Sing(process).M.ContainsKey(name))
                Def(Sing(process), name, own.M[name].Clone());
        ModuleFunctions(process, "abort", "exit", "exit!", "fork", "_fork", "spawn", "exec", "last_status");
        foreach (var inner in new[] { "UID", "GID", "Sys" })
            if (process.K.TryGetValue(inner, out var functions))
                ModuleFunctions((RClass)functions.O);
        ModuleFunctions((RClass)CObject.K["Signal"].O);
        ModuleFunctions((RClass)CObject.K["ObjectSpace"].O);
        foreach (var name in new[] { "initialize_dup", "initialize_clone" })
            CKernel.M[name].V = Vis.Private;
        foreach (var name in new[] { "include", "public", "private", "define_method", "ruby2_keywords" })
            Sing(Main).M[name].V = Vis.Private;
        Invalidate(null);
    }

    // ---- copies

    /// <summary>Lets a copy that dup or clone made take over from the original.</summary>
    static void Initialize(Value copy, Value from, bool clone, Value freeze)
    {
        // singleton methods and extended modules come along, and initialize_copy can use them
        if (clone && from.O.Class is { IsSing: true, Unasked: false } single && from.O is not RClass)
        {
            CopyMembers(single, Sing(copy));
            Invalidate(null);
        }
        var c = ClassOf(copy);
        if (c.Find(clone ? "initialize_clone" : "initialize_dup") is { } own && !IsFirst(own, CKernel))
            own.Traced().CallN(copy, null, clone && !freeze.IsNil ? [from, Keywords("freeze", freeze)] : [from]);
        else if (c.Find("initialize_copy") is { } plain)
            plain.Traced().Call1(copy, null, from);
        else
            Send(copy, "initialize_copy", from); // undefined, so this raises an error
    }

    static RHash Keywords(string name, Value v)
    {
        var h = new RHash { IsKw = true };
        h.Set(RSymbol.Get(name), v);
        return h;
    }

    static void DefineCopying()
    {
        D1(CKernel, "initialize_dup", (s, a) => Send(s, "initialize_copy", a));
        DK(CKernel, "initialize_clone", (s, b, a) =>
        {
            var options = Keywords(ref a); // the other object can be a Hash, too
            if (a.Length != 1)
                throw ArgErr(a.Length, 1);
            if (options != null && options.Try(RSymbol.Get("freeze"), out var freeze) && !freeze.IsNil && freeze.O != TrueO && freeze.O != FalseO)
                throw Err(CArgumentError, $"unexpected value for freeze: {Named(freeze)}");
            return Send(s, "initialize_copy", a[0]);
        });
    }
}
