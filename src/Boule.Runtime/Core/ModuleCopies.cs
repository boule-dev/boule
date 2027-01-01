namespace Boule.Runtime;

/// <summary>dup and clone of classes and modules</summary>
public static partial class RT
{
    /// <summary>
    /// A class or module with the same methods, constants and modules, and without a name. What happens to the copy later does not
    /// touch the original.
    /// </summary>
    static Value CopyClass(RClass from, bool clone, Value freeze) => CopyClass(from, null) is var to && to == from ? to : Copied(from, to, clone, freeze);

    /// <summary>Makes a class that has only been allocated, or a new module, a copy of another. Only C can ask for that.</summary>
    internal static void InitializeCopy(RClass to, RClass from)
    {
        if (to == from)
            return;
        if (from.IsMod != to.IsMod)
            throw Err(CTypeError, "initialize_copy should take same class object");
        if (to.IsMod ? to.M.Any() || to.K.Any() || to.Inc.All.Length > 0 || to.Name != null : to.Super != null || to == CBasic)
            throw Err(CTypeError, $"already initialized {(to.IsMod ? "module" : "class")}");
        CopyClass(from, to);
    }

    static RClass CopyClass(RClass from, RClass to)
    {
        if (from.IsSing)
            throw Err(CTypeError, "can't copy singleton class");
        if (from == CBasic)
            throw Err(CTypeError, "can't copy the root class");
        if (from is NetClass or NetNamespace or Refinement)
            return from; // they stand for something that there is only once
        if (to == null)
            to = new RClass(null, from.Super, from.IsMod);
        else if (!from.IsMod)
            to.PutBelow(from.Super);
        to.Fields = from.Fields;
        to.CopyOf = from.IsMod ? null : from;
        if (from.IsMod)
            to.Class = from.Class.Real(); // perhaps a subclass of Module
        if (from.Class.IsSing && from.Class.Attached == from)
            CopyMembers(from.Class, Sing(to));
        CopyMembers(from, to);
        // the instance methods now belong to the copy, also when they look for constants and class variables
        from.HasCopies = to.HasCopies = true;
        foreach (var m in to.M.Values)
            if (m is not ProcMethod)
                m.Cref = Moved(m.Cref, from, to);
        Interlocked.Increment(ref ConstEpoch);
        Interlocked.Increment(ref classVariables);
        to.Refines = from.Refines?.Copy();
        if (from.Constants is { } constants)
            to.Constants = new(constants);
        CopyVariables(from, to);
        Invalidate(null);
        return to;
    }

    /// <summary>The place of code, with one class in it replaced.</summary>
    static Cref Moved(Cref at, RClass from, RClass to)
    {
        if (at == null)
            return null;
        var outer = Moved(at.P, from, to);
        return at.C != from && outer == at.P ? at
            : new Cref(at.C == from ? to : at.C, outer) { OnlyConstants = at.OnlyConstants, Unlisted = at.Unlisted };
    }

    internal static void CopyVariables(RObject from, RObject to)
    {
        var wait = new SpinWait();
        var shape = from.Shape;
        // not if another thread is just adding or removing a variable
        while (!CopySlots(from, to, shape) && wait.Count < RObject.MostWaits)
        {
            wait.SpinOnce();
            shape = from.Shape;
        }
        to.Shape = shape;
    }

    /// <summary>False if a variable has no value.</summary>
    static bool CopySlots(RObject from, RObject to, Shape shape)
    {
        int first = from is RStruct s ? s.Count : 0;
        bool complete = true;
        for (int i = 0; i < shape.Slots; i++)
            if (to.Slot(i).Copy(ref from.Slot(i)) != shape.Uses(i))
                if (!shape.Uses(i))
                    to.Slot(i).Take(out _); // another thread has just added a variable here, which this shape does not have
                else if (i >= first && Threads)
                    complete = false;
        return complete;
    }

    /// <summary>Copies methods, constants and included and prepended modules. Invalidate afterwards.</summary>
    static void CopyMembers(RClass from, RClass to)
    {
        foreach (var (n, m) in from.M)
        {
            var copy = m.Clone();
            Def(to, n, copy);
            // super goes on from the same place
            copy.Name = m.Name;
            copy.V = AlwaysPrivate(n) && !m.Follows ? Vis.Private : m.V; // also those of one object, which are public there
            copy.Follows = m.Follows;
            copy.Internal = m.Internal;
            if (m.Owner != from)
                copy.Owner = m.Owner;
            copy.CopiedFrom = m.CopiedFrom == from ? to : m.CopiedFrom;
        }
        RClass[] included,
            prepended;
        lock (from.M)
            (included, prepended) = (from.Inc.All, from.Pre.All);
        foreach (var m in included)
            Mix(to, to.Inc, m);
        to.Included = from.Included;
        foreach (var m in prepended)
            Mix(to, to.Pre, m);
        foreach (var (n, v) in from.K)
            to.K[n] = v;
    }
}
