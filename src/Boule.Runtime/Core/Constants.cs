using System.Collections.Concurrent;

namespace Boule.Runtime;

/// <summary>Constants, and class variables, which are kept in the same table.</summary>
public static partial class RT
{
    /// <param name="Place">Where it was assigned, "file:line", or null.</param>
    /// <param name="Hidden">private_constant</param>
    internal sealed record ConstantInfo(string Place, bool Hidden);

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
    static bool TryConstAt(RClass c, string n, out Value v, out RClass hidden, bool load = true)
    {
        hidden = null;
        if (TryNetConst(c, n, out v))
            return true;
        if (c is NetNamespace)
            return false;
        foreach (var a in c.Ancestors())
        {
            if (a == CObject && c != CObject)
                continue;
            if (IsHidden(a, n))
            {
                hidden = a;
                v = default;
                return false;
            }
            if (load ? TryOwnConst(a, n, out v) : HasOwnConst(a, n))
                return true;
            if (a is NetNamespace && TryNetConst(a, n, out v))
                return true;
        }
        return false;
    }

    static RClass ModuleOf(Value c) => c.O as RClass ?? throw Err(CTypeError, Inspect(c) + " is not a class/module");

    /// <summary>c::n</summary>
    [CompiledCode(4)]
    public static Value ConstAt(Value c, string n)
    {
        var k = ModuleOf(c);
        return TryConstAt(k, n, out var v, out var hidden) ? v : MissingConst(k, n, hidden);
    }

    /// <summary>For defined?(c::n)</summary>
    [CompiledCode(4)]
    public static bool ConstAtDefined(Value c, string n) => c.O is RClass k && TryConstAt(k, n, out _, out _, load: false);

    static Value MissingConst(RClass c, string n, RClass hidden)
    {
        hiddenIn = hidden;
        try
        {
            return ClassOf(c).Find("const_missing") is { } missing ? missing.Call1(c, null, RSymbol.Get(n)) : throw NoConst(c, n);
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
        c.Constants ??= new();
        if (c.K.TryGetValue(n, out var old) && old.O is not Autoload { Defined: null } && Booted && !Verbose.IsNil)
        {
            Warn($"already initialized constant {FullName(c, n)}");
            if (c.Constants.GetValueOrDefault(n)?.Place is { } before)
                SendWarning($"{before}: warning: previous definition of {n} was here\n");
        }
        if (v.O is RClass { Name: null } or RClass { HasTemporaryName: true })
            NameClass(c, n, (RClass)v.O);
        c.Constants[n] = new(place, IsHidden(c, n));
        SetOwnConst(c, n, v);
        TellConstant(c, n);
    }

    /// <summary>
    /// Names a class after the first constant it is assigned to. In a module that has no name itself this is only for the time
    /// until it gets one.
    /// </summary>
    static void NameClass(RClass scope, string n, RClass c)
    {
        bool temporary = scope != CObject && (scope.Name == null || scope.HasTemporaryName);
        if (temporary && c.Name != null)
            return;
        c.Name = FullName(scope, n);
        c.HasTemporaryName = temporary;
        if (temporary)
            return;
        foreach (var (inner, v) in c.K)
            if (v.O is RClass { HasTemporaryName: true } k)
                NameClass(c, inner, k);
    }

    /// <summary>Calls const_added, if the program defines one.</summary>
    static void TellConstant(RClass c, string n)
    {
        if (hooked && ClassOf(c).Find("const_added") is { } hook && hook.Owner != CModule)
            hook.Call1(c, null, RSymbol.Get(n));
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
                : c.Is(CObject) ? c.Ancestors()
                : [.. c.Ancestors(), .. CObject.Ancestors()];
            var at = holders.FirstOrDefault(x => x.K.ContainsKey(n));
            if (at == null)
                return i == parts.Length - 1 ? Nil : throw NameErr($"uninitialized constant {FullName(c, n)}", c, RSymbol.Get(n));
            if (i < parts.Length - 1)
            {
                c = ConstAt(at, n).O as RClass ?? throw Err(CTypeError, $"{path} does not refer to class/module");
                inherit = false; // only the first name is looked up in ancestors
                continue;
            }
            if (at.Constants?.GetValueOrDefault(n)?.Place is not { } place)
                return new RArray();
            int colon = place.LastIndexOf(':');
            return new RArray([V(place[..colon]), long.Parse(place[(colon + 1)..])]);
        }
    }

    static void SetTemporaryName(RClass c, Value name)
    {
        if (c.Name != null && !c.HasTemporaryName)
            throw Err(CRuntimeError, "can't change permanent name");
        if (name.IsNil)
        {
            (c.Name, c.HasTemporaryName) = (null, false);
            return;
        }
        var n = ToStr(name).ToString();
        if (n == "")
            throw Err(CArgumentError, "empty class/module name");
        if (n.Split("::").All(x => x == "" || char.IsUpper(x[0]) && PlainName(x)))
            throw Err(CArgumentError, "the temporary name must not be a constant path to avoid confusion");
        (c.Name, c.HasTemporaryName) = (n, true);
    }

    static string ConstantName(RClass c, Value name)
    {
        var n = Str(name);
        // the first letter has to be one that has a lower case
        return
            n.Length > 0
            && (char.IsUpper(n[0]) || char.GetUnicodeCategory(n, 0) is System.Globalization.UnicodeCategory.UppercaseLetter
                or System.Globalization.UnicodeCategory.TitlecaseLetter)
            && n.All(x => x == '_' || x > 127 || char.IsAsciiLetterOrDigit(x))
            ? n
            : throw NameErr($"wrong constant name {n}", c, name);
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
                v = i == 0 ? ConstGet(at, V(parts[i]), inherit) : ConstAt(at, ConstantName(at, V(parts[i])));
            }
            return v;
        }
        var n = ConstantName(c, name);
        if (inherit)
            return ConstIn(c, n);
        return TryNetConst(c, n, out var own) || TryOwnConst(c, n, out own) ? own : MissingConst(c, n, null);
    }

    internal static bool ConstDefined(RClass c, Value name, bool inherit)
    {
        var path = name.O is RSymbol ? Str(name) : ToStr(name).ToString();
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
                    : !c.Ancestors().TakeWhile(a => a != CObject).Any(a => HasConst(a, n, false))
            )
                return false;
            if (i == parts.Length - 1)
                return true;
            c = ConstGet(c, V(n), true).O as RClass ?? throw Err(CTypeError, $"{path} does not refer to class/module");
        }
    }

    static Value HideConstants(RClass c, Value[] names, bool hide)
    {
        foreach (var x in names)
        {
            var n = ConstantName(c, x);
            if (!c.K.ContainsKey(n))
                throw NameErr($"constant {FullName(c, n)} not defined", c, RSymbol.Get(n));
            c.Constants ??= new();
            c.Constants[n] = new(c.Constants.GetValueOrDefault(n)?.Place, hide);
        }
        Interlocked.Increment(ref ConstEpoch);
        return Nil;
    }

    static void DefineConstantMethods()
    {
        var M = CModule;
        DA(M, "const_get", 1, 2, (s, b, a) => ConstGet((RClass)s.O, a[0], a.Length < 2 || Truthy(a[1])));
        DA(M, "const_set", 2, 2, (s, b, a) =>
        {
            var c = (RClass)s.O;
            SetConst(c, ConstantName(c, a[0]), a[1], null);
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
                : c == CObject ? c.Ancestors()
                : c.Ancestors().TakeWhile(x => x != CObject);
            return new RArray(
                holders.Prepend(c).Distinct()
                    .SelectMany(x => x.K.Keys.Where(k => k[0] != '@' && !IsHidden(x, k)))
                    .Distinct()
                    .Select(k => (Value)RSymbol.Get(k))
                    .ToArray()
            );
        });
        DN(M, "private_constant", (s, b, a) => HideConstants((RClass)s.O, a, true));
        DN(M, "public_constant", (s, b, a) => HideConstants((RClass)s.O, a, false));
        D1(M, "const_missing", (s, a) => throw NoConst((RClass)s.O, Str(a)));
        D1(M, "remove_const", (s, a) =>
        {
            var c = (RClass)s.O;
            var n = ConstantName(c, a);
            Changing(c);
            if (!c.K.Remove(n, out var v))
                throw NameErr($"constant {FullName(c, n)} not defined", c, RSymbol.Get(n));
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
    static RClass CvScope(Code h)
    {
        var at = h.Cref;
        while (at != null && (at.C.IsSing || at.OnlyConstants))
            at = at.P;
        return at?.C
            ?? (h.Cref?.C.Attached as RClass)
            ?? throw Err(CRuntimeError, "class variable access from toplevel");
    }

    static RClass[] HoldersOf(RClass c) =>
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

    static Value CvRead(RClass c, string n) =>
        CvHolder(c, n)?.K.TryGetValue(n, out var v) == true
            ? v
            : throw NameErr($"uninitialized class variable {n} in {c.Label}", c, RSymbol.Get(n));

    static void CvWrite(RClass c, string n, Value v)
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
        h.Cref != null && HoldersOf(CvScope(h)).Any(a => a.K.ContainsKey(n));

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
        bool found = TryOwnConst(at, n, out var old) || TryNetConst(at, n, out old);
        if (hasSup && sup.O is not RClass { IsMod: false })
            throw Err(CTypeError, $"superclass must be an instance of Class (given {Desc(sup, true)})");
        if (found)
        {
            if (old.O is not RClass q || q.IsMod != mod && q is not (NetClass or NetNamespace))
                throw Err(
                    CTypeError,
                    $"{n} is not a {(mod ? "module" : "class")}"
                        + (at.Constants?.GetValueOrDefault(n)?.Place is { } before ? $"\n{before}: previous definition of {n} was here" : "")
                );
            if (hasSup && sup.O != q.Super.Real())
                throw Err(CTypeError, $"superclass mismatch for class {n}");
            return q;
        }
        Changing(at);
        var c = NewClass(null, mod ? null : hasSup ? (RClass)sup.O : CObject, mod);
        NameClass(at, n, c);
        if (at.K.TryGetValue(n, out old) && old.O is Autoload)
            SetOwnConst(at, n, c);
        else if (!at.K.TryAdd(n, c)) // another thread was faster
            return OpenClassAt(scope, hasScope, from, n, sup, hasSup, mod, place);
        (at.Constants ??= new())[n] = new(place, false);
        Interlocked.Increment(ref ConstEpoch);
        TellConstant(at, n);
        if (!mod)
            Inherited(c);
        return c;
    }
}
