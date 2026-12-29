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
}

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
        var site = C.Const(found);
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
        Self();
        if (value != null)
            L(value);
        R(calls);
        CheckFailed();
        after();
        g.MarkLabel(end);
        Release(i);
    }

    LocalBuilder Spare(Type t) => spare.TryGetValue(t, out var unused) && unused.Count > 0 ? unused.Pop() : g.DeclareLocal(t);
}
