using System.Collections.Concurrent;
using System.Reflection.Emit;
using System.Text;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

/// <summary>
/// The names that a program gives to attr_reader and attr_accessor. A call of such a name probably reads an attribute. See "Attributes" in
/// docs/architecture.md.
/// </summary>
sealed class Attributes
{
    /// <summary>For comparing with the ordinary calls: BOULE_ATTRIBUTES=0 turns this off.</summary>
    public static readonly bool On = Environment.GetEnvironmentVariable("BOULE_ATTRIBUTES") != "0";

    /// <summary>Those of all files that were compiled to run at once.</summary>
    public static readonly Attributes OfProgram = new();

    readonly ConcurrentDictionary<string, bool> read = new();

    public bool Has(string name) => read.ContainsKey(name);

    /// <summary>Remembers the names in a file that is being compiled.</summary>
    public void Note(Node n)
    {
        if (n is CallNode { name: "attr_reader" or "attr_accessor" or "attr", receiver: null, arguments: ArgumentsNode { arguments: var all } })
            foreach (var name in all)
                if (name is SymbolNode x)
                    read[Encoding.UTF8.GetString(x.unescaped)] = true;
        n.Kids(Note);
    }

    /// <summary>The argument of Math.sqrt.</summary>
    public static Node SquareRoot(Node n) =>
        n is CallNode { name: "sqrt", receiver: ConstantReadNode { name: "Math" }, block: null, arguments: ArgumentsNode { arguments: [not (SplatNode or KeywordHashNode or ForwardingArgumentsNode) and var x] } }
            ? x
            : null;
}

/// <summary>An assignment to an attribute or an instance variable: a.x = v, a.x += v, @x = v, @x += v.</summary>
/// <param name="Receiver">Null for an instance variable.</param>
/// <param name="Operator">Null for a plain assignment.</param>
readonly record struct SlotChange(Node Receiver, string Read, string Write, string Operator, Node Value);

sealed partial class Fn
{
    /// <summary>
    /// Not where the call may have to do more: wait in a Fiber, set $~, see refinements. And not where a debugger should step into the method.
    /// </summary>
    bool CanUseSlots => Attributes.On && !A && !HasCell && !s.Refined && !checksCalls && !C.InPrelude && !Compiler.ForDebugger;

    /// <summary>Whether a call without arguments probably reads an attribute.</summary>
    bool ReadsAttribute(string name) => CanUseSlots && C.AttributeNames.Has(name);

    void Read(string name, LocalBuilder r, bool own, bool vcall, LocalBuilder result)
    {
        if (!ReadsAttribute(name))
        {
            Look(name, r, own, vcall);
            L(r);
            g.Emit(Ldnull);
            Inv(typeof(Code), 0);
            St(result);
            return;
        }
        Slot(new Site(name, own, vcall, false), "ReadsSlot", "CallReader", r, null, i =>
        {
            L(r);
            L(i);
            R("ReadSlot");
            St(result);
        }, () => St(result));
    }

    /// <summary>An assignment. What the method returns does not matter.</summary>
    /// <param name="name">With the =. Such a method is nearly always one of attr_writer.</param>
    void Assign(string name, LocalBuilder r, bool own, LocalBuilder value)
    {
        if (!CanUseSlots)
        {
            Look(name, r, own);
            L(r);
            g.Emit(Ldnull);
            L(value);
            Inv(typeof(Code), 1);
            g.Emit(Pop);
            return;
        }
        Slot(new Site(name, own, false, false), "WritesSlot", "CallWriter", r, value, i =>
        {
            L(r);
            L(i);
            L(value);
            R("WriteSlot");
        }, () => g.Emit(Pop));
    }

    /// <summary>Uses the slot of the variable directly if the site knows it, else calls the method.</summary>
    void Slot(Site found, string finds, string calls, LocalBuilder r, LocalBuilder value, Action<LocalBuilder> here, Action after)
    {
        Label other = g.DefineLabel(),
            end = g.DefineLabel();
        var site = Measures ? null : C.Const(found);
        var i = Spare(typeof(int));
        g.Emit(Ldsfld, site);
        L(r);
        R(finds);
        St(i);
        L(i);
        I(0);
        g.Emit(Blt, other);
        here(i);
        g.Emit(Br, end);
        g.MarkLabel(other);
        g.Emit(Ldsfld, site);
        L(r);
        SelfToLook(found.Fcall);
        if (value != null)
            L(value);
        R(calls);
        CheckFailed();
        after();
        g.MarkLabel(end);
        Release(i);
    }

    LocalBuilder Spare(Type t) => spare.TryGetValue(t, out var unused) && unused.Count > 0 ? unused.Pop() : g.DeclareLocal(t);

    // ---- in typed loops

    /// <summary>The object and the index of the slot that a call reads. Leaves the typed loop if there is none.</summary>
    (LocalBuilder Object, LocalBuilder Index) SlotOf(CallNode c, Node receiver)
    {
        Wrap(Pure(receiver));
        var r = Keep(Known.Any);
        return (r, Find("FindsSlot", c.name, r, receiver is SelfNode));
    }

    LocalBuilder Find(string how, string name, LocalBuilder r, bool own)
    {
        g.Emit(Ldsfld, C.Const(new Site(name, own, false, false)));
        L(r);
        Self();
        return FoundSlot(how);
    }

    (LocalBuilder Object, LocalBuilder Index) SlotOfVariable(string name, bool write)
    {
        K(new IvSite(name));
        Self();
        var i = FoundSlot(write ? "VariableSlotToWrite" : "VariableSlot");
        Self();
        return (Keep(Known.Any), i);
    }

    LocalBuilder FoundSlot(string how)
    {
        var i = Spare(typeof(int));
        R(how);
        St(i);
        L(i);
        I(0);
        g.Emit(Blt, Exit(place));
        return i;
    }

    /// <summary>Leaves the double on the stack if the code reads a slot. False if it is something else.</summary>
    bool FloatInSlot(Node n, bool exactly, OtherOperand? other)
    {
        LocalBuilder r, i;
        if (n is InstanceVariableReadNode x)
            (r, i) = SlotOfVariable(x.name, false);
        else if (C.ReadsOf(n) is { } owner)
            (r, i) = SlotOf((CallNode)n, owner);
        else
            return false;
        FloatIn(r, i, exactly, other);
        Release(i);
        Release(r);
        return true;
    }

    /// <param name="exactly">Leaves the loop if it is an Integer, which otherwise becomes a double.</param>
    /// <param name="operand">As in Plain.</param>
    void FloatIn(LocalBuilder r, LocalBuilder i, bool exactly, OtherOperand? operand = null)
    {
        Label other = g.DefineLabel(),
            end = g.DefineLabel();
        var code = Spare(typeof(ulong));
        var x = Spare(typeof(double));
        L(r);
        L(i);
        R("FloatCodeInSlot");
        St(code);
        L(code);
        g.Emit(Brfalse, other);
        L(code);
        R("FloatFromCode");
        St(x);
        g.Emit(Br, end);
        g.MarkLabel(other); // also a Float that is in an object of its own, see Slot
        L(r);
        L(i);
        R("ReadOtherSlot");
        var v = Keep(Known.Any);
        if (operand is { } either)
            NumberOf(v, either);
        else
        {
            L(v);
            R(exactly ? "HoldsFloat" : "HoldsNumber");
            g.Emit(Brfalse, Exit(place));
            L(v);
            R("FloatOf");
        }
        St(x);
        g.MarkLabel(end);
        L(x);
        Release(v);
        Release(x);
        Release(code);
    }

    Known SquareRoot(CallNode c, Node of)
    {
        g.Emit(Ldsfld, C.Const(new Site("sqrt", false, false, false)));
        E(c.receiver);
        R("IsSquareRoot");
        g.Emit(Brfalse, Exit(place));
        Plain(of, Known.Float, false);
        var x = Keep(Known.Float);
        L(x);
        g.Emit(Ldc_R8, 0.0);
        g.Emit(Blt, Exit(place)); // an error
        L(x);
        R("SquareRootOf");
        Release(x);
        return Known.Float;
    }

    /// <summary>Assigns a Float to a slot. False if it is like in the ordinary version.</summary>
    bool TypedChange(Node n, SlotChange x)
    {
        if (!typed.Plan.IsDirect(x, s))
            return false;
        Begins(n);
        LocalBuilder r, to, from = null, old = null;
        if (x.Receiver == null)
            (r, to) = SlotOfVariable(x.Write, true);
        else
        {
            Wrap(Pure(x.Receiver));
            r = Keep(Known.Any);
            bool own = x.Receiver is SelfNode;
            if (x.Operator != null)
                from = Find("FindsSlot", x.Read, r, own);
            to = Find("FindsSlotToWrite", x.Write, r, own);
        }
        if (x.Operator != null)
        {
            FloatIn(r, from ?? to, false);
            old = Keep(Known.Float);
        }
        Plain(x.Value, Known.Float, false);
        var v = Keep(Known.Float);
        L(r);
        L(to);
        if (old != null)
        {
            L(old);
            L(v);
            Operate(x.Operator, Known.Float);
            Release(old);
        }
        else
            L(v);
        R("WriteFloatSlot");
        Release(v);
        Release(to);
        if (from != null)
            Release(from);
        Release(r);
        return true;
    }
}
