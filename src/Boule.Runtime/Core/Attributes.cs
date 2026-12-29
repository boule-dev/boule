using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// In objects of this class and shape, the method that a call finds reads or assigns the slot with this index. Never changes, because threads share
/// the site.
/// </summary>
/// <param name="index">-1 if objects of this shape do not have the variable.</param>
/// <param name="adds">How an assignment adds it to them.</param>
sealed class AttributeAt(RClass c, Shape shape, int index, IvSite.Writing adds = null)
{
    public readonly RClass Class = c;
    public readonly Shape Shape = shape;
    public readonly int Index = index;
    public readonly IvSite.Writing Adds = adds;
    public static readonly AttributeAt Never = new(null, Shape.Unused(), -1);
}

// Compiled code reads and assigns attributes itself, without calling the method. See "Attributes" in docs/architecture.md.
public static partial class RT
{
    /// <summary>With this many different ones, a site keeps what it has: it would only learn the next one in turn again and again.</summary>
    const int MaxAttributes = 4;

    /// <summary>The slot that a call of a method of attr_reader returns, or -1 if it is not known here or not such a method.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ReadsSlot(Site s, Value r)
    {
        var at = s.At;
        var o = r.O;
        return o != null && o.Class == at.Class && o.Content == at.Shape ? at.Index : -1;
    }

    /// <summary>The same for attr_writer. Also -1 if the object is frozen or does not have the variable yet.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int WritesSlot(Site s, Value r)
    {
        var at = s.At;
        var o = r.O;
        return o != null && o.Class == at.Class && o.Content == at.Shape && !o.Frozen ? at.Index : -1;
    }

    /// <param name="i">From ReadsSlot. A variable never moves, so it is there also if another thread has added one since.</param>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Value ReadSlot(Value r, int i) => Unsafe.As<RObject>(r.O).Slot(i).Get();

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteSlot(Value r, int i, Value v) => Unsafe.As<RObject>(r.O).Slot(i).Set(v);

    /// <summary>The call if ReadsSlot does not know. One method for all of it, since the JIT inlines only so much in the code around.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining), StackTraceHidden]
    public static Value CallReader(Site s, Value r, Value self)
    {
        var at = s.At;
        if (r.O is { } o && o.Class == at.Class && o.Content == at.Shape && at.Index < 0)
            return Nil;
        var m = s.Fcall ? Look(s, r) : LookFrom(s, r, self);
        if (m is AttrR a)
        {
            if (s.Attributes < MaxAttributes)
                Learn(s, m, r, a.Variable);
            return a.Raw0(r, null); // not virtual, so faster for a site that sees several classes
        }
        return m.Raw0(r, null);
    }

    /// <summary>The same for WritesSlot.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining), StackTraceHidden]
    public static Value CallWriter(Site s, Value r, Value self, Value v)
    {
        var at = s.At;
        if (at.Adds is { } adds && r.O is { Frozen: false } o && o.Class == at.Class && o.Content == at.Shape)
        {
            var to = Unsafe.As<RObject>(o);
            if (to.Reshape(adds.From, adds.To))
            {
                to.Slot(adds.Index).Set(v);
                return v;
            }
        }
        var m = s.Fcall ? Look(s, r) : LookFrom(s, r, self);
        if (m is AttrW a)
        {
            if (s.Attributes < MaxAttributes)
                Learn(s, m, r, a.Variable);
            return a.Raw1(r, null, v); // not virtual, so faster for a site that sees several classes
        }
        return m.Raw1(r, null, v);
    }

    static void Learn(Site s, Code m, Value r, string variable)
    {
        if (r.O is not RObject o)
            return;
        var shape = o.Shape;
        var at = shape.Idx.TryGetValue(variable, out int i) ? new AttributeAt(o.Class, shape, i)
            : new(o.Class, shape, -1, m is AttrW ? shape.Writing(variable) : null);
        lock (sites) // see Invalidate
        {
            // it is not there if the call depends on more than the class, or if the method has just been replaced
            for (var e = s.E; e != null; e = e.Next)
                if (e.Cls == o.Class && e.T == m)
                {
                    s.Attributes++;
                    // a new object lacks the variable only once, but may be asked for it often after that
                    if (at.Index >= 0 || s.At.Index < 0)
                        s.At = at;
                    return;
                }
        }
    }

    // ---- for typed loops, which must not run any other code here

    /// <summary>As ReadsSlot, but looks for the method if the site does not know it. -1 means that the ordinary loop has to go on.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FindsSlot(Site s, Value r, Value self) => ReadsSlot(s, r) is >= 0 and var i ? i : FindSlot(s, r, self);

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FindsSlotToWrite(Site s, Value r, Value self) => WritesSlot(s, r) is >= 0 and var i ? i : FindSlot(s, r, self, true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int FindSlot(Site s, Value r, Value self, bool write = false)
    {
        if (r.O is not RObject o || write && o.Frozen)
            return -1;
        var shape = o.Shape;
        Code m = null;
        for (var e = s.E; e != null && m == null; e = e.Next)
            if (e.Cls == o.Class)
                m = e.T;
        if (m == null)
        {
            // without method_missing, which would be code of the program
            if (o.Class.Find(s.Name) is not { } known || known.V != Vis.Public && !s.Fcall)
                return -1;
            m = s.Fcall ? Look(s, r) : LookFrom(s, r, self);
        }
        int i = write ? m is AttrW w ? w.IndexIn(shape) : -1 : m is AttrR a ? a.IndexIn(shape) : -1;
        if (i >= 0 && s.Attributes < MaxAttributes)
            Learn(s, m, r, write ? ((AttrW)m).Variable : ((AttrR)m).Variable);
        return i;
    }

    /// <summary>The slot of an instance variable of self, or -1.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int VariableSlot(IvSite s, Value self)
    {
        var at = s.LastRead;
        var o = self.O;
        return o != null && o.Content == at.Shape ? at.Index : FindVariable(s, self);
    }

    /// <summary>The same for an assignment, so also -1 if self is frozen.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int VariableSlotToWrite(IvSite s, Value self)
    {
        var at = s.LastRead;
        var o = self.O;
        return o != null && o.Content == at.Shape && !o.Frozen ? at.Index
            : o is { Frozen: false } ? FindVariable(s, self)
            : -1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int FindVariable(IvSite s, Value self)
    {
        if (self.O is not RObject o || o.Shape is var shape && !shape.Idx.TryGetValue(s.Name, out int i))
            return -1;
        s.LastRead = shape.Reading(i);
        return i;
    }

    /// <summary>What a slot has for a Float, which FloatFromCode decodes, or 0 if it has something else.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong FloatCodeInSlot(Value r, int i) => Unsafe.As<RObject>(r.O).Slot(i).FloatCode;

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double FloatFromCode(ulong code) => Slot.Decode(code);

    /// <summary>As ReadSlot, for a slot that does not have a plain Float. This is rare, so it takes nothing away from what the JIT inlines.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value ReadOtherSlot(Value r, int i) => ReadSlot(r, i);

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteFloatSlot(Value r, int i, double x) => Unsafe.As<RObject>(r.O).Slot(i).Set(x);

    static Code squareRoot;

    /// <summary>Whether a call of sqrt is that of Math as Boule comes with it.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSquareRoot(Site s, Value math)
    {
        var e = s.E;
        return math.O == CMath && e.Cls == CMath.Class && e.T == squareRoot || FindSquareRoot(s, math);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool FindSquareRoot(Site s, Value math)
    {
        if (math.O != CMath || CMath.Class.Find("sqrt") is not { V: Vis.Public } found || !IsBuiltIn("sqrt", found))
            return false;
        var m = Look(s, math);
        if (m != found) // a TracePoint wants to see the call
            return false;
        squareRoot = m;
        return true;
    }

    /// <summary>Of what is not negative. That of -0.0 is 0.0, as in Math.sqrt.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double SquareRootOf(double x) => x == 0 ? 0.0 : Math.Sqrt(x);
}
