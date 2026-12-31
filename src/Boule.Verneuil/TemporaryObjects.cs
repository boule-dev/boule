using System.Reflection.Emit;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

// Objects that stay in local variables: `new`, initialize and the methods that are called on the object all become part of the code. Temporaries
// decides which. See "Objects that are not made" in docs/architecture.md.
sealed partial class Fn
{
    /// <summary>Such an object, which can still be made later.</summary>
    sealed class TemporaryObject
    {
        public KnownClass Class;

        /// <summary>What StaysLocal gave, or 0 once there is an object.</summary>
        public LocalBuilder State;

        /// <summary>The object, or its class as long as there is none.</summary>
        public LocalBuilder Object;

        /// <summary>The instance variables, in the order in which initialize sets them.</summary>
        public (string Name, LocalBuilder Value)[] Variables;
        public TemporarySite Site;
        public FieldBuilder SiteField;

        /// <summary>In initialize: how many of the variables are set. Else all.</summary>
        public int Set;

        /// <summary>Whether it is known, where code is being emitted, that there is no object yet.</summary>
        public bool Sure;
    }

    /// <param name="Object">If it is no Value.</param>
    /// <param name="Spare">Whether nothing else uses the object.</param>
    readonly record struct Operand(LocalBuilder Value, TemporaryObject Object, bool Spare);

    readonly Dictionary<Local, TemporaryObject> temporaries = [];

    /// <summary>
    /// Not for Fibers: there each call that may wait takes so much code that the first run of a method would take seconds.
    /// </summary>
    bool CanBeTemporary => Temporaries.On && !A && !s.Refined && !checksCalls && pieces == null && C.CanHaveLoops && !C.InPrelude;

    /// <summary>The object that a local variable has, null if it is an ordinary variable.</summary>
    TemporaryObject TemporaryOf(string name, Scope q)
    {
        if (temporaries.TryGetValue(new(q, name), out var t))
            return t;
        return C.Temporaries.ClassOf(q, name) is { } c && CanBeTemporary ? temporaries[new(q, name)] = NewTemporary(c) : null;
    }

    TemporaryObject NewTemporary(KnownClass c)
    {
        var names = C.Temporaries.VariablesOf(c);
        var site = new TemporarySite(string.Join(',', names));
        return new()
        {
            Class = c,
            State = Spare(typeof(int)),
            Object = T(),
            Variables = [.. names.Select(n => (n, T()))],
            Site = site,
            SiteField = Measures ? null : C.Const(site),
            Set = names.Length,
        };
    }

    void Release(TemporaryObject t)
    {
        Release(t.State);
        Fr(t.Object);
        Fr([.. t.Variables.Select(v => v.Value)]);
    }

    Temporaries.Names NamesHere()
    {
        var method = root;
        while (method.Block && method.P != null)
            method = method.P;
        return new(
            (name, depth) => TemporaryOf(name, At(depth))?.Class,
            callee?.Temporary?.Class,
            callee?.Temporary != null,
            Temporaries.AroundOf(callee?.Label ?? Compiler.Label(method))
        );
    }

    DefNode CopyFor(CallNode c, KnownMethod m)
    {
        var around = new List<string>();
        for (var o = callee; o != null; o = o.Outer)
            around.Add(o.Label);
        return C.Temporaries.CopyFor(c, m, (Node)root.N, around);
    }

    static Node[] Given(CallNode c) => (c.arguments as ArgumentsNode)?.arguments ?? [];

    static bool IsOwn(CallNode c) => c.receiver is null or SelfNode || (c.Flags & CallNodeFlags.IGNORE_VISIBILITY) != 0;

    static int PlaceOf(CallNode c) => c.MsgLine != 0 ? c.MsgLine : c.Line;

    // ---- the object

    /// <summary>Makes the object if there is none yet, and puts it on the stack.</summary>
    void Load(TemporaryObject t)
    {
        var made = g.DefineLabel();
        if (!t.Sure)
        {
            L(t.State);
            g.Emit(Brfalse, made);
        }
        g.Emit(Ldsfld, t.SiteField);
        L(t.Object);
        for (int i = 0; i < t.Set; i++)
            L(t.Variables[i].Value);
        R("Made" + t.Set);
        St(t.Object);
        I(0);
        St(t.State);
        g.MarkLabel(made);
        t.Sure = false;
        L(t.Object);
    }

    /// <summary>What is on the stack is the object.</summary>
    void StoreObject(TemporaryObject t)
    {
        St(t.Object);
        I(0);
        St(t.State);
        t.Sure = false;
    }

    /// <summary>Puts an instance variable on the stack.</summary>
    bool ReadVariable(TemporaryObject t, string name)
    {
        int i = Array.FindIndex(t.Variables, v => v.Name == name);
        void Here()
        {
            if (i >= 0 && i < t.Set)
                L(t.Variables[i].Value);
            else
                Nl();
        }
        if (t.Sure)
        {
            Here();
            return true;
        }
        Label made = g.DefineLabel(),
            end = g.DefineLabel();
        var x = T();
        L(t.State);
        g.Emit(Brfalse, made);
        Here();
        St(x);
        g.Emit(Br, end);
        g.MarkLabel(made);
        K(new IvSite(name));
        L(t.Object);
        R("IvGet");
        St(x);
        g.MarkLabel(end);
        L(x);
        Fr(x);
        return true;
    }

    /// <returns>False if that takes an object.</returns>
    bool WriteVariable(TemporaryObject t, string name, LocalBuilder x)
    {
        int i = Array.FindIndex(t.Variables, v => v.Name == name);
        if (i < 0 || i > t.Set)
            return false;
        if (t.Sure)
        {
            L(x);
            St(t.Variables[i].Value);
        }
        else
        {
            Label made = g.DefineLabel(),
                end = g.DefineLabel();
            L(t.State);
            g.Emit(Brfalse, made);
            L(x);
            St(t.Variables[i].Value);
            g.Emit(Br, end);
            g.MarkLabel(made);
            K(new IvSite(name));
            L(t.Object);
            L(x);
            R("IvSet");
            g.MarkLabel(end);
        }
        t.Set = Math.Max(t.Set, i + 1);
        return true;
    }

    // ---- calls

    /// <summary>A call that has, or gets, such an object. It leaves its value on the stack. False if it is like any other.</summary>
    bool OnTemporary(CallNode c)
    {
        if (!CanBeTemporary || c.name == "new" || c.receiver == null && callee?.Temporary == null)
            return false;
        var names = NamesHere();
        var plan = C.Temporaries;
        if (plan.ClassOfReceiver(c, names) is { } own)
        {
            if (!plan.Finds(own, c, out var m, out var variable))
                return false;
            if (variable != null)
            {
                var (t, spare) = TemporaryFor(c.receiver);
                Attribute(c, t, variable);
                if (spare)
                    Release(t);
                return true;
            }
            if (!IsReady(c.receiver) && !plan.Keeps(m, c, own, names) || CopyFor(c, m) is not { } def)
                return false;
            CallOnTemporary(c, m, def, own, null);
            return true;
        }
        if (Given(c).Length == 0 || plan.Method(c, names, false) is not var (other, self, _))
            return false;
        bool any = false;
        for (int i = 0; i < Given(c).Length; i++)
            any |= plan.Class(Given(c)[i], names, false) != null && plan.Keeps(other, c, i, self, false, names);
        if (!any || CopyFor(c, other) is not { } copy)
            return false;
        CallOnObject(c, other, copy, self, null);
        return true;
    }

    /// <summary>Whether the object is there already, in a variable or as self.</summary>
    static bool IsReady(Node n) => Temporaries.Bare(n) is null or SelfNode or LocalVariableReadNode;

    (TemporaryObject, bool Spare) TemporaryFor(Node n)
    {
        n = Temporaries.Bare(n);
        if (n is null or SelfNode)
            return (callee.Temporary, false);
        if (n is LocalVariableReadNode x)
            return (TemporaryOf(x.name, At(x.depth)), false);
        var t = NewTemporary(C.Temporaries.Class(n, NamesHere(), true));
        Into(t, n, true);
        return (t, true);
    }

    /// <summary>Evaluates something that probably gives a new object, which can stay in the variables of t.</summary>
    void Into(TemporaryObject t, Node n, bool likely)
    {
        n = Temporaries.Bare(n);
        switch (n)
        {
            case StatementsNode { body: { Length: > 0 } all }:
                foreach (var x in all[..^1])
                    S(x);
                Into(t, all[^1], likely);
                return;
            case IfNode { subsequent: ElseNode other } x:
                Either(x.predicate, x.statements, other.statements);
                return;
            case UnlessNode { else_clause: ElseNode other } x:
                Either(x.predicate, other.statements, x.statements);
                return;
            case CallNode c when !c.Reported:
                var names = NamesHere();
                if (C.Temporaries.Made(c, names) is var (made, init))
                {
                    if (made != t.Class || init != null && CopyFor(c, init) == null)
                        break;
                    New(t, c, init);
                    return;
                }
                if (C.Temporaries.Method(c, names, likely) is var (m, self, temporary) && C.Temporaries.Class(c, names, likely) == t.Class && CopyFor(c, m) is { } def)
                {
                    if (temporary)
                        CallOnTemporary(c, m, def, self, t);
                    else
                        CallOnObject(c, m, def, self, t);
                    return;
                }
                break;
        }
        E(n);
        StoreObject(t);

        void Either(Node condition, Node then, Node otherwise)
        {
            Mark(n.Line, n);
            Label no = g.DefineLabel(),
                end = g.DefineLabel();
            Cond(condition, no);
            Into(t, then, likely);
            g.Emit(Br, end);
            g.MarkLabel(no);
            Into(t, otherwise, likely);
            g.MarkLabel(end);
            t.Sure = false;
        }
    }

    Operand[] ArgumentsFor(CallNode c, KnownMethod m, KnownClass self, bool temporary)
    {
        var names = NamesHere();
        var given = Given(c);
        var all = new Operand[given.Length];
        for (int i = 0; i < given.Length; i++)
            if (m != null && C.Temporaries.Class(given[i], names, false) != null && C.Temporaries.Keeps(m, c, i, self, temporary, names))
            {
                var (t, spare) = TemporaryFor(given[i]);
                all[i] = new(null, t, spare);
            }
            else
                all[i] = new(ET(given[i]), null, true);
        return all;
    }

    void Release(Operand[] all)
    {
        foreach (var x in all.Reverse())
            if (x.Object == null)
                Fr(x.Value);
            else if (x.Spare)
                Release(x.Object);
    }

    /// <summary>The ordinary call, with an object. It leaves the value on the stack.</summary>
    /// <param name="found">The method, if the code has looked for it, and that with the site.</param>
    void Ordinary(CallNode c, LocalBuilder r, Operand[] arguments, LocalBuilder found = null, FieldBuilder site = null)
    {
        foreach (var x in arguments)
            if (x.Object != null)
            {
                Load(x.Object);
                g.Emit(Pop);
            }
        var values = arguments.Select(x => x.Value ?? x.Object.Object).ToArray();
        if (found != null)
        {
            CallFound(c, site ?? SiteFor(c), IsOwn(c), r, null, values, found);
            return;
        }
        g.Emit(Ldsfld, SiteFor(c));
        L(r);
        SelfToLook(IsOwn(c));
        foreach (var x in values)
            L(x);
        R("Call" + values.Length);
        CheckFailed();
    }

    FieldBuilder SiteFor(CallNode c) => Measures ? null : C.Const(new Site(c.name, IsOwn(c), false, false));

    /// <summary>
    /// Finds the method for a call, whose site and receiver are on the stack. Only for a protected method it matters what self is, so an object that
    /// is not made stays so.
    /// </summary>
    void LookFrom(bool own)
    {
        if (own)
            R("Look");
        else if (callee?.Temporary is { } t)
        {
            L(t.Object);
            L(t.State);
            R("LookFromTemporary");
        }
        else
        {
            Self();
            R("LookFrom");
        }
    }

    /// <summary>Puts what LookFrom needs on the stack, for a method of the runtime that calls it.</summary>
    void SelfToLook(bool own)
    {
        if (own)
            Nl();
        else if (callee?.Temporary is { } t)
        {
            L(t.Object);
            L(t.State);
            R("SelfToLook");
        }
        else
            Self();
    }

    object CodeOf(KnownMethod m) => C.Saving ? C.ClassOf(m.Def) : m.Def;

    void New(TemporaryObject t, CallNode c, KnownMethod init)
    {
        var type = ET(c.receiver);
        var arguments = ArgumentsFor(c, init, t.Class, true);
        Mark(PlaceOf(c));
        Label other = g.DefineLabel(),
            end = g.DefineLabel();
        int index = t.Site.Add("initialize", init == null ? null : CodeOf(init), null, true);
        g.Emit(Ldsfld, t.SiteField);
        L(type);
        R("StaysLocal");
        St(t.State);
        L(t.State);
        g.Emit(Brfalse, other);
        L(type);
        St(t.Object);
        if (init != null)
        {
            (t.Sure, t.Set) = (true, 0);
            MethodInPlace(c, new(init, CopyFor(c, init), null, null), null, null, arguments, null, t, index);
            t.Set = t.Variables.Length;
        }
        g.Emit(Br, end);
        g.MarkLabel(other);
        Ordinary(c, type, arguments);
        StoreObject(t);
        g.MarkLabel(end);
        Release(arguments);
        Fr(type);
    }

    void Attribute(CallNode c, TemporaryObject t, string variable)
    {
        Label other = g.DefineLabel(),
            end = g.DefineLabel();
        var result = T();
        Mark(PlaceOf(c));
        t.Site.Add(c.name, null, variable, IsOwn(c));
        bool sure = t.Sure;
        L(t.State);
        R("IsStillLocal");
        g.Emit(Brfalse, other);
        t.Sure = true;
        ReadVariable(t, variable);
        St(result);
        g.Emit(Br, end);
        g.MarkLabel(other);
        t.Sure = sure;
        Load(t);
        g.Emit(Pop);
        g.Emit(Ldsfld, SiteFor(c));
        L(t.Object);
        SelfToLook(IsOwn(c));
        R("CallReader");
        CheckFailed();
        St(result);
        g.MarkLabel(end);
        L(result);
        Fr(result);
    }

    /// <summary>Calls a method on a temporary object.</summary>
    /// <param name="into">Where the result goes, if that is one, too. Else it is left on the stack.</param>
    void CallOnTemporary(CallNode c, KnownMethod m, DefNode def, KnownClass self, TemporaryObject into)
    {
        var (t, spare) = TemporaryFor(c.receiver);
        var arguments = ArgumentsFor(c, m, self, true);
        Mark(PlaceOf(c));
        Label other = g.DefineLabel(),
            end = g.DefineLabel();
        var result = into == null ? T() : null;
        int index = t.Site.Add(c.name, CodeOf(m), null, IsOwn(c));
        L(t.State);
        R("IsStillLocal");
        g.Emit(Brfalse, other);
        t.Sure = true;
        MethodInPlace(c, new(m, def, null, null), null, null, arguments, result, t, index, into);
        g.Emit(Br, end);
        g.MarkLabel(other);
        t.Sure = false;
        Load(t);
        g.Emit(Pop);
        Ordinary(c, t.Object, arguments);
        Finish(result, into, end);
        Release(arguments);
        if (spare)
            Release(t);
    }

    /// <summary>Calls a method that gets a temporary object or returns one, on something that is not one itself.</summary>
    void CallOnObject(CallNode c, KnownMethod m, DefNode def, KnownClass self, TemporaryObject into)
    {
        var r = ET(c.receiver);
        var arguments = ArgumentsFor(c, m, self, false);
        Mark(PlaceOf(c));
        Label other = g.DefineLabel(),
            end = g.DefineLabel();
        var result = into == null ? T() : null;
        var found = Spare(typeof(Code));
        var site = SiteFor(c);
        g.Emit(Ldsfld, site);
        L(r);
        LookFrom(IsOwn(c));
        St(found);
        Compare(found, m);
        g.Emit(Brfalse, other);
        MethodInPlace(c, new(m, def, null, null), found, r, arguments, result, null, 0, into);
        g.Emit(Br, end);
        g.MarkLabel(other);
        Ordinary(c, r, arguments, found, site);
        Finish(result, into, end);
        Release(found);
        Release(arguments);
        Fr(r);
    }

    void Finish(LocalBuilder result, TemporaryObject into, Label end)
    {
        if (into != null)
            StoreObject(into);
        else
            St(result);
        g.MarkLabel(end);
        if (result == null)
            return;
        L(result);
        Fr(result);
    }
}
