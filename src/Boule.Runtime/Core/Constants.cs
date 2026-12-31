using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>Constants, and class variables, which are kept in the same table.</summary>
public static partial class RT
{
    /// <param name="Place">Where it was assigned, "file:line", or null.</param>
    /// <param name="Hidden">private_constant</param>
    /// <param name="Deprecated">Not null after deprecate_constant: the places, "file:line", that have been warned about.</param>
    internal sealed record ConstantInfo(string Place, bool Hidden, ConcurrentDictionary<string, bool> Deprecated = null);

    static bool anyDeprecated; // whether there has been a deprecate_constant

    /// <summary>To call after a constant of just this class has been found for a program that uses it. Warns if it is deprecated.</summary>
    /// <param name="once">Whether one warning for each line is enough. CRuby gives one for each place in the code, because its caches do not look again.</param>
    static void Used(RClass c, string n, bool once = true)
    {
        if (anyDeprecated && c.Constants?.GetValueOrDefault(n)?.Deprecated is { } places)
            WarnDeprecated(c, n, once ? places : null);
    }

    static void WarnDeprecated(RClass c, string n, ConcurrentDictionary<string, bool> places)
    {
        if (Verbose.IsNil || !Truthy(Send(CObject.K["Warning"], "[]", RSymbol.Get("deprecated"))))
            return;
        if (places == null || places.TryAdd(ProgramPlace(), true))
            WarnAs("deprecated", $"constant {(c == CObject ? "::" : "")}{ShownName(c, n)} is deprecated");
    }

    /// <summary>The module whose private constant a const_missing on its way is about, for the message.</summary>
    [ThreadStatic]
    static RClass hiddenIn;

    static bool IsHidden(RClass c, string n) => c.Constants?.GetValueOrDefault(n) is { Hidden: true };

    static string FullName(RClass c, string n) => c == CObject ? n : c.Label + "::" + n;

    /// <summary>The same as the program itself names the module, for messages.</summary>
    static string ShownName(RClass c, string n) =>
        c == CObject ? n : (Send(c, "name") is { O: RString name } ? name.ToString() : Inspect(c)) + "::" + n;

    /// <summary>
    /// Finds c::n. Unlike a constant without a scope it is not looked for in Object.
    /// </summary>
    /// <param name="hidden">Set if it is private there.</param>
    /// <param name="load">Whether to run the file of an autoload; without it only the result counts, not v.</param>
    /// <param name="once">See Used.</param>
    /// <param name="hiddenToo">Finds private constants as well, as const_get does.</param>
    static bool TryConstAt(RClass c, string n, out Value v, out RClass hidden, bool load = true, bool once = true, bool hiddenToo = false)
    {
        hidden = null;
        if (TryNetConst(c, n, out v))
            return true;
        if (c is NetNamespace)
            return false;
        foreach (var a in c.ForConstants())
        {
            if (a == CObject && c != CObject)
                continue;
            if (!hiddenToo && IsHidden(a, n))
            {
                hidden = a;
                v = default;
                return false;
            }
            if (load ? TryOwnConst(a, n, out v) : HasOwnConst(a, n))
            {
                if (load)
                {
                    if (!hiddenToo && IsHidden(a, n)) // the file of an autoload made it private
                    {
                        hidden = a;
                        v = default;
                        return false;
                    }
                    Used(a, n, once);
                }
                return true;
            }
            if (a is NetNamespace && TryNetConst(a, n, out v))
                return true;
        }
        return false;
    }

    static RClass ModuleOf(Value c) => c.O as RClass ?? throw Err(CTypeError, Inspect(c) + " is not a class/module");

    /// <summary>c::n</summary>
    [CompiledCode(4)]
    public static Value ConstAt(Value c, string n) => ConstAt(c, n, true);

    /// <summary>The same, and remembers the value for the module it was asked for last.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [CompiledCode]
    public static Value ConstAtSite(Value c, ConstSite s) =>
        s.At is { } known && known.Module == c.O && known.Epoch == ConstEpoch ? known.V : ConstAtSlow(c, s);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Value ConstAtSlow(Value c, ConstSite s)
    {
        int e = Volatile.Read(ref ConstEpoch); // before looking: a change from now on makes the value stale
        var k = ModuleOf(c);
        if (!TryConstAt(k, s.Name, out var v, out var hidden))
            return MissingConst(k, s.Name, hidden);
        // A constant that an autoload has set may be only for this thread. A singleton class can get modules without a new epoch, and
        // a .NET class has a table of its own.
        if (Volatile.Read(ref undisclosed) > 0 || k.IsSing || k is NetClass or NetNamespace)
            return v;
        // self.class::X for ever different classes would only make objects here
        if (s.At is { } before && before.Module != k && ++s.OtherModules > ModulesPerSite)
            return v;
        s.At = new(k, e, v);
        return v;
    }

    const int ModulesPerSite = 100;

    static Value ConstAt(Value c, string n, bool once, bool hiddenToo = false)
    {
        var k = ModuleOf(c);
        return TryConstAt(k, n, out var v, out var hidden, once: once, hiddenToo: hiddenToo) ? v : MissingConst(k, n, hidden);
    }

    /// <summary>For defined?(c::n)</summary>
    [CompiledCode(4)]
    public static bool ConstAtDefined(Value c, string n) => c.O is RClass k && TryConstAt(k, n, out _, out _, load: false);

    static Value MissingConst(RClass c, string n, RClass hidden)
    {
        hiddenIn = hidden;
        try
        {
            return ClassOf(c).Find("const_missing") is { } missing ? missing.Traced().Call1(c, null, RSymbol.Get(n)) : throw NoConst(c, n);
        }
        finally
        {
            hiddenIn = null;
        }
    }

    internal static RubyError NoConst(RClass c, string n) =>
        hiddenIn is { } h
            ? NameErr($"private constant {ShownName(h, n)} referenced", h, RSymbol.Get(n))
            : NameErr($"uninitialized constant {ShownName(c, n)}", c, RSymbol.Get(n));

    /// <param name="place">Where the assignment is, "file:line".</param>
    [CompiledCode(4)]
    public static void ConstWrite(Code h, string n, Value v, string place) =>
        SetConst(h.Cref is { OnlyConstants: true, Unlisted: false, C: var c } && c != NilO.Class && c != TrueO.Class && c != FalseO.Class ? throw Err(CTypeError, "can't define singleton") : h.Cref?.C ?? CObject, n, v, place);

    /// <summary>c::n = v</summary>
    [CompiledCode(4)]
    public static void ConstWriteAt(Value c, string n, Value v, string place) => SetConst(ModuleOf(c), n, v, place);

    static void SetConst(RClass c, string n, Value v, string place)
    {
        Changing(c);
        c.Unasked = false;
        c.Constants ??= new();
        if (c.K.TryGetValue(n, out var old) && old.O is not Autoload { Defined: null } && Booted && !Verbose.IsNil)
        {
            Warn($"already initialized constant {FullName(c, n)}");
            if (c.Constants.GetValueOrDefault(n)?.Place is { } before)
                SendWarning($"{PackedGems.Locate(before)}: warning: previous definition of {n} was here\n");
        }
        if (v.O is RClass { Name: null } or RClass { HasTemporaryName: true })
            NameClass(c, n, (RClass)v.O);
        SetOwnConst(c, n, v, place);
        TellConstant(c, n);
    }

    /// <summary>A new value leaves a constant private or deprecated.</summary>
    static ConstantInfo InfoAt(RClass c, string n, string place) => (c.Constants.GetValueOrDefault(n) ?? new(null, false)) with { Place = place };

    /// <summary>
    /// Names a class after the first constant it is assigned to. In a module that has no name itself this is only for the time
    /// until it gets one.
    /// </summary>
    static void NameClass(RClass scope, string n, RClass c)
    {
        bool temporary = scope != CObject && !HasPermanentName(scope);
        if (temporary && c.Name != null)
            return;
        c.Name = FullName(scope, n);
        c.HasTemporaryName = temporary;
        if (temporary)
            return;
        if (!c.K.IsEmpty)
            NameThoseIn(c);
    }

    // not in NameClass, which runs for every class at the start and should have little to compile
    static void NameThoseIn(RClass c)
    {
        foreach (var (inner, k) in NamedAfter(c))
            NameClass(c, inner, k);
    }

    static bool HasPermanentName(RClass c) => c.Name != null && !c.HasTemporaryName;

    /// <summary>The classes in the constants of c whose name can still change, with these constants.</summary>
    static IEnumerable<(string, RClass)> NamedAfter(RClass c) =>
        c.K.Where(k => k.Key[0] != '@' && k.Value.O is RClass { IsSing: false } inner && !HasPermanentName(inner)).Select(k => (k.Key, (RClass)k.Value.O));

    /// <summary>Module.constants: all that code can use without naming a module.</summary>
    [CompiledCode(21)]
    public static Value ConstantsHere(Value module, Code from)
    {
        if (module.O != CModule || Sing(CModule).Find("constants") is { } m && m.Owner != CModule)
            return Send(module, "constants");
        List<RClass> around = [];
        for (var at = from.Cref; at != null; at = at.P)
            if (!at.Unlisted)
                around.Add(at.C);
        around.Add(CObject);
        return ConstantNames(around.Concat(around[0].ForConstants()));
    }

    static RArray ConstantNames(IEnumerable<RClass> holders) =>
        new(
            holders.Distinct()
                .SelectMany(x => x.K.Keys.Where(k => k[0] != '@' && !IsHidden(x, k)))
                .Distinct()
                .Select(k => (Value)RSymbol.Get(k))
                .ToArray()
        );

    /// <summary>Calls const_added, if the program defines one.</summary>
    static void TellConstant(RClass c, string n)
    {
        if (hooked && ClassOf(c).Find("const_added") is { } hook && !IsFirst(hook, CModule))
            hook.Traced().Call1(c, null, RSymbol.Get(n));
    }

    /// <summary>[file, line] of a constant, [] if Boule defines it, nil if there is none.</summary>
    static Value ConstSourceLocation(RClass c, Value name, bool inherit)
    {
        var path = Str(name);
        string[] parts = name.O is RSymbol ? [path] : path.Split("::"); // only a String can be a path
        for (int i = 0; ; i++)
        {
            if (i == 0 && parts[0] == "" && parts.Length > 1)
            {
                c = CObject;
                continue;
            }
            var n = parts[i] == "" ? throw NameErr($"wrong constant name {path}", c, name) : ConstantName(c, V(parts[i]));
            var holders = !inherit ? [c]
                : c.Is(CObject) ? c.ForConstants()
                : [.. c.ForConstants(), .. CObject.Ancestors()];
            var at = holders.FirstOrDefault(x => x.K.ContainsKey(n));
            if (at == null)
                return i == parts.Length - 1 ? Nil : throw NameErr($"uninitialized constant {FullName(c, n)}", c, RSymbol.Get(n));
            if (i < parts.Length - 1)
            {
                c = ConstAt(at, n, true, hiddenToo: true).O as RClass ?? throw Err(CTypeError, $"{path} does not refer to class/module");
                inherit = false; // only the first name is looked up in ancestors
                continue;
            }
            var known = at.Constants?.GetValueOrDefault(n)?.Place;
            // until the file of an autoload is over, only the thread that runs it sees the new place
            if (at.K.TryGetValue(n, out var v) && v.O is Autoload { Defined: not null } a && StateOf(a, out _) == AutoloadState.Running)
                known = a.Place;
            if (known is not { } place || place.StartsWith(FrameInfo.Prelude + ":"))
                return new RArray();
            int colon = place.LastIndexOf(':');
            return new RArray([V(place[..colon]), long.Parse(place[(colon + 1)..])]);
        }
    }

    /// <summary>For C: a name that no constant has to have.</summary>
    internal static void NameClass(RClass c, RClass under, string name) =>
        (c.Name, c.HasTemporaryName) = under == CObject ? (name, false) : ($"{under.Label}::{name}", !HasPermanentName(under));

    static void SetTemporaryName(RClass c, Value name)
    {
        if (HasPermanentName(c))
            throw Err(CRuntimeError, "can't change permanent name");
        if (name.IsNil)
        {
            Rename(c, null, []);
            return;
        }
        var n = Str(ToStr(name));
        if (n == "")
            throw Err(CArgumentError, "empty class/module name");
        if ((n.StartsWith("::") ? n[2..] : n).Split("::").All(x => x != "" && char.IsUpper(x[0]) && PlainName(x) && x[^1] is not ('=' or '?' or '!')))
            throw Err(CArgumentError, "the temporary name must not be a constant path to avoid confusion");
        Rename(c, n, []);
    }

    /// <summary>Gives a class and those in its constants another temporary name, or none.</summary>
    static void Rename(RClass c, string name, HashSet<RClass> around)
    {
        if (!around.Add(c))
            return;
        (c.Name, c.HasTemporaryName) = (name, name != null);
        foreach (var (n, inner) in NamedAfter(c).ToArray())
            Rename(inner, name == null ? null : name + "::" + n, around);
        around.Remove(c);
    }

    internal static bool StartsWithUpper(string name) =>
        NameText.Shown(name) is not "" and var s
        && char.GetUnicodeCategory(s, 0) is System.Globalization.UnicodeCategory.UppercaseLetter or System.Globalization.UnicodeCategory.TitlecaseLetter;

    // the first letter has to be one that has a lower case
    static bool IsConstantName(string n) => StartsWithUpper(n) && n.All(x => x == '_' || x > 127 || char.IsAsciiLetterOrDigit(x));

    /// <param name="known">Whether the error has the name as a Symbol if there is one, as when a constant is read.</param>
    static string ConstantName(RClass c, Value name, bool known = true)
    {
        var n = Str(name);
        return IsConstantName(n)
            ? n
            : throw NameErr($"wrong constant name {n}", c, known && RSymbol.Known(n) is { } symbol ? symbol : name);
    }

    internal static Value ConstGet(RClass c, Value name, bool inherit)
    {
        if (name.O is not (RSymbol or RString))
            name = V(Str(name));
        if (name.O is not RSymbol && Str(name) is var path && path.Contains("::"))
        {
            var at = c;
            Value v = c;
            var parts = path.Split("::");
            for (int i = 0; i < parts.Length; i++)
            {
                if (i == 0 && parts[0] == "" && parts.Length > 1)
                {
                    v = at = CObject;
                    continue;
                }
                at = v.O as RClass ?? throw Err(CTypeError, $"{path} does not refer to class/module");
                if (parts[i] == "")
                    throw NameErr($"wrong constant name {path}", c, name);
                v = i == 0 || !inherit ? ConstGet(at, V(parts[i]), inherit) : ConstAt(at, ConstantName(at, V(parts[i])), false, hiddenToo: true);
            }
            return v;
        }
        var n = ConstantName(c, name);
        if (inherit)
            return ConstIn(c, n, false);
        if (TryNetConst(c, n, out var own))
            return own;
        if (!TryOwnConst(c, n, out own))
            return MissingConst(c, n, null);
        Used(c, n, false);
        return own;
    }

    internal static bool ConstDefined(RClass c, Value name, bool inherit)
    {
        var path = Str(name.O is RSymbol ? name : ToStr(name));
        string[] parts = name.O is RSymbol ? [path] : path.Split("::"); // only a String can be a path
        int first = parts.Length > 1 && parts[0] == "" ? 1 : 0;
        if (first == 1)
            c = CObject;
        for (int i = first; ; i++)
        {
            if (parts[i] == "" || i == parts.Length - 2 && parts[^1] == "")
                throw NameErr($"wrong constant name {path}", c, name);
            var n = ConstantName(c, V(parts[i]));
            // below the first name, the constants of Object do not count
            if (
                !inherit || i == first || c == CObject
                    ? !HasConst(c, n, inherit)
                    : !c.ForConstants().TakeWhile(a => a != CObject).Any(a => HasConst(a, n, false))
            )
                return false;
            if (i == parts.Length - 1)
                return true;
            c = ConstGet(c, V(n), true).O as RClass ?? throw Err(CTypeError, $"{path} does not refer to class/module");
        }
    }

    internal static void HideConstants(RClass c, Value[] names, bool hide) => MarkConstants(c, names, x => x with { Hidden = hide });

    /// <summary>For private_constant and the like.</summary>
    static void MarkConstants(RClass c, Value[] names, Func<ConstantInfo, ConstantInfo> mark)
    {
        Changing(c);
        BeginConstants();
        try
        {
            foreach (var x in names)
            {
                var n = Str(x);
                if (!c.K.ContainsKey(n) || n[0] == '@')
                    throw NameErr($"constant {FullName(c, n)} not defined", c, x);
                c.Constants ??= new();
                c.Constants[n] = mark(c.Constants.GetValueOrDefault(n) ?? new(null, false));
            }
        }
        finally
        {
            EndConstants();
        }
    }

    static void DefineConstantMethods()
    {
        var M = CModule;
        DA(M, "const_get", 1, 2, (s, b, a) => ConstGet((RClass)s.O, a[0], a.Length < 2 || Truthy(a[1])));
        DA(M, "const_set", 2, 2, (s, b, a) =>
        {
            var c = (RClass)s.O;
            TakeCall(out var place);
            SetConst(c, ConstantName(c, a[0], false), a[1], place);
            return a[1];
        });
        DA(M, "const_source_location", 1, 2, (s, b, a) => ConstSourceLocation((RClass)s.O, a[0], a.Length < 2 || Truthy(a[1])));
        D1(M, "const_added", (s, a) => Nil);
        M.M["const_added"].V = Vis.Private;
        D1(M, "set_temporary_name", (s, a) =>
        {
            SetTemporaryName((RClass)s.O, a);
            return s;
        });
        D0(M, "undefined_instance_methods", s =>
            new RArray(((RClass)s.O).M.Where(x => x.Value is Undef).Select(x => (Value)RSymbol.Get(x.Key)).ToArray())
        );
        DA(M, "constants", 0, 1, (s, b, a) =>
        {
            var c = (RClass)s.O;
            IEnumerable<RClass> holders =
                a.Length > 0 && !Truthy(a[0]) ? [c]
                : c == CObject ? c.ForConstants()
                : c.ForConstants().TakeWhile(x => x != CObject);
            return ConstantNames(holders.Prepend(c));
        });
        DN(M, "private_constant", (s, b, a) =>
        {
            HideConstants((RClass)s.O, a, true);
            return s;
        });
        DN(M, "public_constant", (s, b, a) =>
        {
            HideConstants((RClass)s.O, a, false);
            return s;
        });
        DN(M, "deprecate_constant", (s, b, a) =>
        {
            var c = (RClass)s.O;
            MarkConstants(c, a, x => x with { Deprecated = x.Deprecated ?? new() });
            anyDeprecated = true; // from now on, uses that are not remembered look for the mark
            Interlocked.Increment(ref ConstEpoch);
            return s;
        });
        D1(M, "const_missing", (s, a) => throw NoConst((RClass)s.O, Str(a)));
        D1(M, "remove_const", (s, a) =>
        {
            var c = (RClass)s.O;
            var n = Str(a);
            if (!IsConstantName(n))
                throw NameErr($"'{n}' is not allowed as a constant variable name", c, a);
            Changing(c);
            BeginConstants();
            bool there = c.K.Remove(n, out var v);
            EndConstants();
            if (!there)
                throw NameErr($"constant {FullName(c, n)} not defined", c, RSymbol.Get(n));
            Used(c, n, false);
            c.Constants?.TryRemove(n, out _);
            Interlocked.Increment(ref ConstEpoch);
            return v.O is Autoload unused ? unused.Defined ?? Nil : v;
        });
        CModule.M["remove_const"].V = Vis.Private;

        DA(M, "class_variables", 0, 1, (s, b, a) =>
            new RArray(
                (a.Length > 0 && !Truthy(a[0]) ? [(RClass)s.O] : HoldersOf((RClass)s.O))
                    .SelectMany(c => c.K.Keys)
                    .Where(k => k.StartsWith("@@"))
                    .Distinct()
                    .Select(k => (Value)RSymbol.Get(k))
                    .ToArray()
            )
        );
        D1(M, "class_variable_get", (s, a) => CvRead((RClass)s.O, VariableName(s, a)));
        DA(M, "class_variable_set", 2, 2, (s, b, a) =>
        {
            CvWrite((RClass)s.O, VariableName(s, a[0]), a[1]);
            return a[1];
        });
        D1(M, "class_variable_defined?", (s, a) =>
        {
            var n = VariableName(s, a);
            return HoldersOf((RClass)s.O).Any(c => c.K.ContainsKey(n));
        });
        D1(M, "remove_class_variable", (s, a) =>
        {
            var c = (RClass)s.O;
            var n = VariableName(s, a);
            Changing(c);
            if (c.K.Remove(n, out var v))
            {
                Interlocked.Increment(ref classVariables);
                return v;
            }
            throw HoldersOf(c).Any(k => k.K.ContainsKey(n))
                ? NameErr($"cannot remove {n} for {c.Label}", c, RSymbol.Get(n))
                : NameErr($"class variable {n} not defined for {c.Label}", c, RSymbol.Get(n));
        });
    }

    // ---- class variables

    static string VariableName(Value c, Value name)
    {
        var n = Str(name);
        return n.StartsWith("@@") && n.Length > 2 && Ident(n[2..]) && n[^1] is not ('?' or '!' or '=')
            ? n
            : throw NameErr($"'{n}' is not allowed as a class variable name", c, name);
    }

    /// <summary>Whose class variables the code can use.</summary>
    static RClass CvScope(Code h) => CvScopeOrNull(h) ?? throw Err(CRuntimeError, "class variable access from toplevel");

    static RClass CvScopeOrNull(Code h)
    {
        var at = h.Cref;
        while (at != null && (at.C.IsSing || at.OnlyConstants))
            at = at.P;
        return at?.C ?? (h.Cref?.C.Attached as RClass);
    }

    internal static RClass[] HoldersOf(RClass c) =>
        c.IsSing && c.Attached is RClass own ? own.Ancestors() : c.Ancestors();

    /// <summary>Counts how often a class variable was added or removed.</summary>
    static int classVariables;

    /// <summary>Where a class found one of its class variables, as long as neither these nor the ancestors change.</summary>
    internal sealed record ClassVariable(string Name, RClass Holder, int Variables, int Methods, ClassVariable Next);

    static RClass CvHolder(RClass c, string n)
    {
        int variables = Volatile.Read(ref classVariables),
            methods = Volatile.Read(ref MethodEpoch);
        for (var known = c.ClassVariables; known != null && known.Variables == variables && known.Methods == methods; known = known.Next)
            if (known.Name == n)
                return known.Holder;
        var at = FindCvHolder(c, n);
        if (at != null)
        {
            var others = c.ClassVariables;
            if (others != null && (others.Variables != variables || others.Methods != methods))
                others = null;
            c.ClassVariables = new(n, at, variables, methods, others);
        }
        return at;
    }

    static RClass FindCvHolder(RClass c, string n)
    {
        RClass front = null,
            last = null;
        foreach (var a in HoldersOf(c))
            if (a.K.ContainsKey(n))
            {
                front ??= a;
                last = a;
            }
        if (front != last)
            throw Err(CRuntimeError, $"class variable {n} of {front.Label} is overtaken by {last.Label}");
        return front;
    }

    internal static Value CvRead(RClass c, string n) =>
        CvHolder(c, n)?.K.TryGetValue(n, out var v) == true
            ? v
            : throw NameErr($"uninitialized class variable {n} in {c.Label}", c, RSymbol.Get(n));

    internal static void CvWrite(RClass c, string n, Value v)
    {
        var at = CvHolder(c, n);
        Changing(at ?? c);
        (at ?? c).K[n] = v;
        if (at == null)
            Interlocked.Increment(ref classVariables);
    }

    [CompiledCode(1)]
    public static Value CvGet(Code h, string n) => CvRead(CvScope(h), n);

    [CompiledCode(1)]
    public static void CvSet(Code h, string n, Value v) => CvWrite(CvScope(h), n, v);

    [CompiledCode(1)]
    public static bool CvDef(Code h, string n) =>
        h.Cref != null && CvScopeOrNull(h) is { } c && HoldersOf(c).Any(a => a.K.ContainsKey(n));

    // ---- class and module

    /// <param name="place">Where the class is written, "file:line".</param>
    [CompiledCode(4)]
    public static RClass OpenClassAt(Value scope, bool hasScope, Code from, string n, Value sup, bool hasSup, bool mod, string place)
    {
        var at = hasScope ? ModuleOf(scope) : from.Cref?.C ?? CObject;
        if (hasScope && IsHidden(at, n))
        {
            hiddenIn = at;
            try
            {
                throw NoConst(at, n);
            }
            finally
            {
                hiddenIn = null;
            }
        }
        bool found = TryOwnConst(at, n, out var old);
        if (found)
            Used(at, n);
        else
            found = TryNetConst(at, n, out old);
        if (hasSup && sup.O is not RClass { IsMod: false })
            throw Err(CTypeError, $"superclass must be an instance of Class (given {Desc(sup, true)})");
        if (found)
        {
            if (old.O is not RClass q || q.IsMod != mod && q is not (NetClass or NetNamespace))
                throw Err(
                    CTypeError,
                    $"{n} is not a {(mod ? "module" : "class")}"
                        + (at.Constants?.GetValueOrDefault(n)?.Place is { } before ? $"\n{PackedGems.Locate(before)}: previous definition of {n} was here" : "")
                );
            if (hasSup && sup.O != q.Super.Real())
                throw Err(CTypeError, $"superclass mismatch for class {n}");
            return q;
        }
        Changing(at);
        var c = NewClass(null, mod ? null : hasSup ? (RClass)sup.O : CObject, mod);
        NameClass(at, n, c);
        at.Constants ??= new();
        if (at.K.TryGetValue(n, out old) && old.O is Autoload)
            SetOwnConst(at, n, c, place);
        else if (at.K.TryAdd(n, c))
            at.Constants[n] = InfoAt(at, n, place);
        else // another thread was faster
            return OpenClassAt(scope, hasScope, from, n, sup, hasSup, mod, place);
        Interlocked.Increment(ref ConstEpoch);
        TellConstant(at, n);
        if (!mod)
            Inherited(c);
        return c;
    }
}
