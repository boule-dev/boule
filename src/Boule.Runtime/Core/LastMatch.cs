using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// The $~ and $_ of one call of a method, which its blocks share. Only methods that read them have one, see "$~ and $_" in docs/architecture.md.
/// </summary>
sealed class MatchCell : RBasic
{
    public RBasic Match;
    public Value Line = RT.Nil;

    /// <summary>Where the call runs. Blocks that run in another thread or Fiber have a cell of their own there.</summary>
    public readonly int Context = RT.Context;
}

public static partial class RT
{
    /// <summary>
    /// $~ and $_ as the methods in C# see them. For Ruby code without a MatchCell, it is what the last such method in this thread has set.
    /// </summary>
    [ThreadStatic]
    static RBasic lastM;

    [ThreadStatic]
    static Value lastLine;

    [ThreadStatic]
    static bool hasLastLine; // lastLine is 0 in a new thread

    public static Value LastMatch
    {
        get => lastM == null ? Nil : new(lastM);
        set => lastM = value.O;
    }

    /// <summary>$_</summary>
    public static Value LastLine
    {
        get => hasLastLine ? lastLine : Nil;
        set => (lastLine, hasLastLine) = (value, true);
    }

    /// <summary>Where lastM and lastLine come from.</summary>
    [ThreadStatic]
    static MatchCell usedCell;

    /// <summary>For a method of prelude.rb that is about to start: the cell of its caller.</summary>
    [ThreadStatic]
    internal static MatchCell CallersCell;

    /// <summary>The cell for a call that begins.</summary>
    /// <param name="ofCaller">It is a method of prelude.rb that sets the $~ of its caller. If that has no cell, the result is nil.</param>
    /// <param name="block">The one that such a method got.</param>
    [CompiledCode(14)]
    public static Value NewCell(bool ofCaller, Proc block)
    {
        if (!ofCaller)
            return new(new MatchCell());
        if (CallersCell is not { } cell)
            return block == null ? Nil : CellOfCaller(block);
        CallersCell = null;
        return new(cell);
    }

    /// <summary>
    /// In to_enum(:scan, /x/).map { $~ }, scan is called by Enumerator#each and that by map, all of them in prelude.rb. The caller that counts
    /// is the one of map. Its block leads there.
    /// </summary>
    static Value CellOfCaller(Proc block)
    {
        if (!IsOfPrelude(block))
            return Nil;
        var given = block;
        do
            given = given.OuterBlk;
        while (given != null && IsOfPrelude(given));
        return given == null ? Nil : CellHere(given.Cell());
    }

    /// <summary>Set if prelude.rb was compiled when Boule was built.</summary>
    public static System.Reflection.Module Prelude;

    static bool IsOfPrelude(Proc block) =>
        block is PackedBlock or GatheringBlock || (Prelude != null ? block.GetType().Module == Prelude : Backtrace.Find(block.GetType()) is { Builtin: true });

    /// <summary>The cell that a block has to use, given that of the method around it.</summary>
    [CompiledCode(14), MethodImpl(256)]
    public static Value CellHere(Value cell) =>
        cell.O is not MatchCell own || own.Context == Context ? cell : new(CellElsewhere(own));

    [MethodImpl(8)]
    static MatchCell CellElsewhere(MatchCell cell)
    {
        var f = CurFiber;
        for (; f is { SharesMatch: true }; f = f.Resumer) // that of an Enumerator is part of the call of next
            if (f.ResumedIn == cell.Context)
                return cell;
        return (f ?? ThreadObj.Current.Root).CellFor(cell);
    }

    /// <summary>Makes the $~ and $_ of a method the current ones, for the code in C# that comes next.</summary>
    [CompiledCode(14)]
    public static void UseMatch(Value cell)
    {
        if (cell.O is not MatchCell c)
            return;
        lastM = c.Match;
        (lastLine, hasLastLine) = (c.Line, true);
        usedCell = c;
    }

    /// <summary>The other way round, after it.</summary>
    [CompiledCode(14)]
    public static void KeepMatch(Value cell)
    {
        if (cell.O is not MatchCell c)
            return;
        c.Match = lastM;
        c.Line = lastLine;
    }

    /// <summary>Whether a method sets $~ or $_ of its caller, or reads them.</summary>
    [CompiledCode(14), MethodImpl(256)]
    public static bool NeedsCell(Code method) => method.UsesMatch;

    /// <summary>
    /// Before a call of such a method. One in C# works with the $~ of the thread. One of prelude.rb takes the cell and uses it like its own, and
    /// so does one that passes it on, such as send.
    /// </summary>
    /// <returns>Whether KeepMatch has to follow.</returns>
    [CompiledCode(14)]
    public static bool UseCell(Code method, Value cell)
    {
        if (cell.O is not MatchCell c)
            return false;
        if (method.TakesCell)
        {
            CallersCell = c;
            return false;
        }
        UseMatch(cell);
        return !method.OnlyReadsMatch;
    }

    /// <summary>For a method such as send that is about to call another one: UseCell with the cell that it got itself.</summary>
    /// <returns>What to give to KeepMatch after the call.</returns>
    internal static Value PassCell(Code method)
    {
        if (CallersCell is not { } cell)
            return Nil;
        CallersCell = null;
        return method.UsesMatch && UseCell(method, new(cell)) ? new(cell) : Nil;
    }

    /// <summary>CaseEq in a method with a cell.</summary>
    /// <param name="active">The refinements if there can be any, or null.</param>
    [CompiledCode(14)]
    public static bool CaseEqFor(Value pat, Value v, Refinements active, Value cell)
    {
        if (pat.O is not RRegexp)
            return active == null ? CaseEq(pat, v) : CaseEqIn(pat, v, active);
        UseMatch(cell);
        bool matches = active == null ? CaseEq(pat, v) : CaseEqIn(pat, v, active);
        KeepMatch(cell);
        return matches;
    }

    /// <summary>CaseSplat in a method with a cell.</summary>
    [CompiledCode(14)]
    public static bool CaseSplatFor(Value list, Value v, Refinements active, Value cell)
    {
        foreach (var x in ToA(list).ToArray())
            if (CaseEqFor(x, v, active, cell))
                return true;
        return false;
    }

    /// <summary>Marks built-in methods that set $~ or $_ of their caller, or read them.</summary>
    internal static void UseMatchOfCaller(RClass c, params string[] names)
    {
        foreach (var n in names)
            c.M[n].UsesMatch = true;
    }

    internal static void ReadMatchOfCaller(RClass c, params string[] names)
    {
        UseMatchOfCaller(c, names);
        foreach (var n in names)
            c.M[n].OnlyReadsMatch = true;
    }

    /// <summary>Marks those that take CallersCell.</summary>
    internal static void TakeCellOfCaller(RClass c, params string[] names)
    {
        UseMatchOfCaller(c, names);
        foreach (var n in names)
            c.M[n].TakesCell = true;
    }

    /// <summary>For String#=~ and Kernel#!~, which call =~ of an object for their caller.</summary>
    static Value MatchForCaller(Value s, Value x)
    {
        var m = Resolve(s, "=~", true, false);
        var cell = PassCell(m);
        var matches = m.Call1(s, null, x);
        KeepMatch(cell);
        return matches;
    }

    /// <summary>
    /// Runs what converts an argument of a built-in method. Methods of the program that it calls, such as to_int, could change the $~ of the
    /// thread.
    /// </summary>
    static T KeepingMatch<T>(Value v, Func<Value, T> convert)
    {
        if (v.O is not RObject)
            return convert(v);
        var last = lastM;
        var line = LastLine;
        var result = convert(v);
        (lastM, LastLine) = (last, line);
        return result;
    }

    /// <summary>
    /// Runs the handler of a signal, which can come while a method in C# has the $~ of its caller, as gets does while it waits. A handler that
    /// is a block of that caller changes it, any other one does not.
    /// </summary>
    internal static void KeepingMatch(Action run)
    {
        var (last, line, used, callers) = (lastM, LastLine, usedCell, CallersCell);
        var (match, itsLine) = (used?.Match, used?.Line);
        CallersCell = null;
        bool finished = false;
        try
        {
            run();
            finished = true;
        }
        finally
        {
            lastM = used?.Match == match ? last : used.Match;
            LastLine = used == null || Same(used.Line, itsLine.Value) ? line : used.Line;
            (usedCell, CallersCell) = (used, finished ? callers : null); // the call that would take it does not happen after an exception
        }

        static bool Same(Value a, Value b) => a.O == b.O && a.N == b.N;
    }
}
