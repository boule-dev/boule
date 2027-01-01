using System.Diagnostics.SymbolStore;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

/// <summary>
/// Writes the IL of a body so that the JIT still knows the place of each call when it optimises. Backtraces are made from
/// these places, see "Line numbers and backtraces" in docs/architecture.md.
/// </summary>
/// <remarks>
/// When it optimises, the JIT notes a place only where the stack is empty and after a call that returns nothing, and gives it to
/// one statement. A call without a place gets the one of the code before it or, as part of something inlined, offset 0. The JIT
/// also moves a call into the next statement if that is the only one to use its value, and the call loses its own place.
/// Calls of GC.KeepAlive before and after a call prevent both: they return nothing, and nothing moves past them. So does storing the result in a local that
/// is used many times.
/// </remarks>
/// <param name="il">Null only measures the code.</param>
sealed class BodyWriter(ILGenerator il)
{
    static readonly MethodInfo KeepAlive = typeof(GC).GetMethod(nameof(GC.KeepAlive));

    readonly Dictionary<Label, int> depths = new();
    int depth; // of the stack
    bool placed = true; // the next call gets a place of its own

    readonly ILGenerator spare = il == null ? new DynamicMethod("", null, null).GetILGenerator() : null; // for its labels and locals
    int size; // without an il

    int place; // where the next call is for the JIT

    /// <summary>The Id of the node whose code this is, so that a backtrace can also tell which call of a line it was.</summary>
    public int Node;

    /// <summary>From an offset on, the calls belong to this node.</summary>
    public readonly List<(int Offset, int Node)> Nodes = [];

    void Place()
    {
        placed = true;
        place = ILOffset;
    }

    // What the JIT does with the code since the last fence does not matter for lines, which have a nop, but can give a call the place of another
    // node: it moves a call that returned something other than a Value into a later statement, and divides a statement with a dup.
    bool loose;

    void NoteNode()
    {
        if (Nodes.Count > 0 && Nodes[^1].Node == Node)
            return;
        if (loose)
            Fence();
        Nodes.Add((place, Node));
    }

    public int ILOffset => il?.ILOffset ?? size;

    /// <summary>How many awaits there are.</summary>
    public int Awaits { get; private set; }

    void Count(OpCode op, int operand) => size += op.Size + operand;

    /// <summary>The next call needs a place of its own, although the stack was empty where the statement began.</summary>
    public void NeedPlace() => placed = false;

    /// <summary>A call for the JIT, but in optimised code at most the instruction that makes the null.</summary>
    void Fence()
    {
        il?.Emit(Ldnull);
        il?.Emit(Call, KeepAlive);
        size += 6;
        loose = false;
        Place();
    }

    /// <summary>Keeps the object on the stack alive until here, and takes it off. Optimised code has no instruction for this.</summary>
    public void KeepAliveUntilHere()
    {
        il?.Emit(Call, KeepAlive);
        Count(Call, 4);
        depth--;
        Place();
    }

    public void Emit(OpCode op, MethodInfo m)
    {
        // the JIT only avoids the Task of a call if the await comes right after it
        bool awaits = m.DeclaringType == typeof(AsyncHelpers);
        if (!placed && !awaits)
            Fence();
        NoteNode();
        il?.Emit(op, m);
        Count(op, 4);
        if (awaits)
            Awaits++;
        depth -= m.GetParameters().Length + (m.IsStatic ? 0 : 1) - (m.ReturnType == typeof(void) ? 0 : 1);
        placed = false;
        if (depth == 0 || m.ReturnType == typeof(void))
            Place();
        if ((m.MethodImplementationFlags & MethodImplAttributes.AggressiveInlining) != 0)
            return;
        if (m.ReturnType != typeof(Value))
            loose = m.ReturnType != typeof(void);
        else if (awaits)
            Fence(); // a local that an await comes after could be kept in the Task
        else
            Keep();
    }

    /// <summary>
    /// Stores the result of a call and loads it again, always with the same local. A fence would do for the place of the call, but the JIT needs a local of its own
    /// for each value that is on the stack then, and never uses the room for it on the stack again. That makes a recursion less deep.
    /// </summary>
    void Keep()
    {
        if (il != null)
        {
            result ??= il.DeclareLocal(typeof(Value));
            il.Emit(Stloc, result);
        }
        Count(Stloc, 2);
        if (depth == 1)
            Place();
        il?.Emit(Ldloc, result);
        Count(Ldloc, 2);
    }

    LocalBuilder result;

    /// <summary>Calls a method of a type that is not complete yet, so it cannot be asked for its parameters.</summary>
    /// <param name="values">How many it takes from the stack. It leaves one.</param>
    public void EmitCall(MethodBuilder m, int values)
    {
        if (!placed)
            Fence();
        NoteNode();
        il?.Emit(Call, m);
        Count(Call, 4);
        Moved(1 - values);
    }

    public void Emit(OpCode op, ConstructorInfo c)
    {
        il?.Emit(op, c);
        Count(op, 4);
        // the constructors that the compiler makes itself have no parameters
        Moved(1 - (c is ConstructorBuilder ? 0 : c.GetParameters().Length));
    }

    public void Emit(OpCode op, LocalBuilder l)
    {
        il?.Emit(op, l);
        Count(op, 2);
        Moved(op == Stloc ? -1 : 1);
    }

    void Moved(int by)
    {
        depth += by;
        if (depth == 0)
            Place();
    }

    void Moved(OpCode op) => Moved(Change(op.StackBehaviourPush) + Change(op.StackBehaviourPop));

    static int Change(StackBehaviour b) =>
        b switch
        {
            StackBehaviour.Pop0 or StackBehaviour.Push0 => 0,
            StackBehaviour.Push1
            or StackBehaviour.Pushi
            or StackBehaviour.Pushi8
            or StackBehaviour.Pushr4
            or StackBehaviour.Pushr8
            or StackBehaviour.Pushref => 1,
            StackBehaviour.Push1_push1 => 2,
            StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => -1,
            StackBehaviour.Pop1_pop1
            or StackBehaviour.Popi_pop1
            or StackBehaviour.Popi_popi
            or StackBehaviour.Popi_popi8
            or StackBehaviour.Popi_popr4
            or StackBehaviour.Popi_popr8
            or StackBehaviour.Popref_pop1
            or StackBehaviour.Popref_popi => -2,
            _ => -3,
        };

    public void Emit(OpCode op)
    {
        il?.Emit(op);
        Count(op, 0);
        loose |= op == Dup;
        if (op == Ret)
            AtLabel(0);
        else
            Moved(op);
    }

    public void Emit(OpCode op, int v)
    {
        il?.Emit(op, v);
        Count(op, 4);
        Moved(op);
    }

    public void Emit(OpCode op, long v)
    {
        il?.Emit(op, v);
        Count(op, 8);
        Moved(op);
    }

    public void Emit(OpCode op, double v)
    {
        il?.Emit(op, v);
        Count(op, 8);
        Moved(op);
    }

    public void Emit(OpCode op, string v)
    {
        il?.Emit(op, v);
        Count(op, 4);
        Moved(op);
    }

    public void Emit(OpCode op, Type v)
    {
        il?.Emit(op, v);
        Count(op, 4);
        Moved(op);
    }

    public void Emit(OpCode op, FieldInfo v)
    {
        il?.Emit(op, v);
        Count(op, 4);
        Moved(op);
    }

    public void Emit(OpCode op, Label l)
    {
        il?.Emit(op, l);
        Count(op, 4);
        Moved(op);
        depths[l] = op == Leave ? 0 : depth;
        if (op.FlowControl == FlowControl.Branch)
            AtLabel(0);
    }

    public void Emit(OpCode op, Label[] labels)
    {
        il?.Emit(op, labels);
        Count(op, 4 + 4 * labels.Length);
        Moved(op);
        foreach (var l in labels)
            depths[l] = depth;
    }

    public LocalBuilder DeclareLocal(Type t) => il?.DeclareLocal(t) ?? spare.DeclareLocal(t is TypeBuilder ? typeof(object) : t);

    public Label DefineLabel() => (il ?? spare).DefineLabel();

    public void MarkLabel(Label l)
    {
        il?.MarkLabel(l);
        AtLabel(depths.GetValueOrDefault(l, depth));
    }

    void AtLabel(int d)
    {
        depth = d;
        placed = false;
        if (d == 0)
            Place();
    }

    public void MarkSequencePoint(ISymbolDocumentWriter doc, int line, int col, int endLine, int endCol) =>
        il?.MarkSequencePoint(doc, line, col, endLine, endCol);

    public void BeginExceptionBlock()
    {
        il?.BeginExceptionBlock();
        size += 5; // about what this adds to leave the block
        AtLabel(0);
    }

    public void BeginExceptFilterBlock()
    {
        il?.BeginExceptFilterBlock();
        size += 5; // about what this adds to leave the block
        AtLabel(1);
    }

    public void BeginCatchBlock(Type t)
    {
        il?.BeginCatchBlock(t);
        size += 5; // about what this adds to leave the block
        AtLabel(1);
    }

    public void BeginFinallyBlock()
    {
        il?.BeginFinallyBlock();
        size += 5; // about what this adds to leave the block
        AtLabel(0);
    }

    public void EndExceptionBlock()
    {
        il?.EndExceptionBlock();
        size += 5; // about what this adds to leave the block
        AtLabel(0);
    }
}
