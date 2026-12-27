using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// What a call such as each does with its block, for loops that Verneuil puts in place of the call. Saved DLLs contain these loops and
/// numbers. So a method that changes gets a new number, and loops with the old one go back to calling it.
/// </summary>
public enum LoopKind
{
    None = 0,
    Each = 1,
    Times = 2,
    Upto = 3,
    Map = 4,
    Select = 5,
    Reject = 6,
    EachWithIndex = 7,
    Inject = 8,
    Any = 9,
    All = 10,
    EachIndex = 11,
    Count = 12,
    Find = 13,
    Sum = 14,
}

public static partial class RT
{
    /// <summary>The methods of Array, Range and Integer that can become a loop.</summary>
    public static readonly Dictionary<string, LoopKind> LoopMethods = new()
    {
        ["each"] = LoopKind.Each,
        ["times"] = LoopKind.Times,
        ["upto"] = LoopKind.Upto,
        ["map"] = LoopKind.Map,
        ["collect"] = LoopKind.Map,
        ["select"] = LoopKind.Select,
        ["filter"] = LoopKind.Select,
        ["reject"] = LoopKind.Reject,
        ["each_with_index"] = LoopKind.EachWithIndex,
        ["inject"] = LoopKind.Inject,
        ["reduce"] = LoopKind.Inject,
        ["any?"] = LoopKind.Any,
        ["all?"] = LoopKind.All,
        ["each_index"] = LoopKind.EachIndex,
        ["count"] = LoopKind.Count,
        ["find"] = LoopKind.Find,
        ["detect"] = LoopKind.Find,
        ["sum"] = LoopKind.Sum,
    };

    /// <summary>Marks these methods, before the program can replace them.</summary>
    static void NoteLoops()
    {
        foreach (var c in new[] { CArray, CRange, CInteger })
            foreach (var (name, kind) in LoopMethods)
                if (c.Find(name) is { } m)
                    m.Loop = kind;
    }

    /// <summary>
    /// Whether the loop at this call does the same as the call. If so, tells what it goes over: the elements of an Array, else the
    /// integers from i to n - 1.
    /// </summary>
    /// <param name="end">The argument of upto</param>
    [CompiledCode(10)]
    public static bool LoopStart(Site site, Value r, Value self, Value end, int kind, out RArray a, out long i, out long n)
    {
        a = null;
        i = n = 0;
        var m = site.Fcall ? Look(site, r) : LookFrom(site, r, self);
        if ((int)m.Loop != kind)
            return false;
        RClass over;
        if (r.O == null)
        {
            n = r.N;
            if (kind == (int)LoopKind.Upto)
            {
                if (end.O != null || end.N == long.MaxValue)
                    return false;
                (i, n) = (r.N, end.N + 1);
            }
            over = CInteger;
        }
        else if (r.O is RArray x && x.Class == CArray)
        {
            a = x;
            over = CArray;
        }
        else if (r.O is RRange g && g.Class == CRange && g.A.O == null && g.B.O == null && g.B.N != long.MaxValue)
        {
            i = g.A.N;
            n = g.Ex ? g.B.N : g.B.N + 1;
            over = CRange;
        }
        else
            return false;
        // a program can include Enumerable in Integer, with an each of its own
        if (m.Owner == CEnumerable && (over == CInteger || !OwnEach(r, over)))
            return false;
        if (site.LoopOver != over)
            site.LoopOver = over;
        return true;
    }

    /// <summary>The next of the elements or integers, if there is one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(10)]
    public static bool LoopNext(RArray a, long i, long n, out Value v)
    {
        if (a != null)
            return a.TryGet((int)i, out v);
        v = new(i);
        return i < n;
    }

    /// <summary>The same for each_index.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(10)]
    public static bool LoopIndex(RArray a, long i) => i < a.Count;

    /// <summary>For the result of map and the like.</summary>
    [CompiledCode(10)]
    public static RArray LoopArray() => new();

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(10)]
    public static void LoopPush(RArray a, Value v) => a.Push(v);

    /// <summary>Adds what the block of sum has returned. This is more than + if there are Floats, so it is done at the end.</summary>
    [CompiledCode(10)]
    public static Value LoopSum(RArray all, Value start) => Sum(all, start);

    // ---- for loops with variables that are plain long or double

    /// <summary>The program has replaced an operator of Integer, Float or Array.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static bool OperatorsChanged() => BopRedef;

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static bool HoldsInteger(Value v) => v.O == null;

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static bool HoldsFloat(Value v) => v.O == FloatTag;

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static bool HoldsNumber(Value v) => v.O == null || v.O == FloatTag;

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static long IntegerOf(Value v) => v.N;

    /// <summary>Of an Integer or Float.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static double FloatOf(Value v) => Dn(v);

    // whether the result fits into 64 bits; else it is not for the loop to compute

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static bool AddFits(long a, long b)
    {
        long r = a + b;
        return ((a ^ r) & (b ^ r)) >= 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static bool SubtractFits(long a, long b)
    {
        long r = a - b;
        return ((a ^ b) & (a ^ r)) >= 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static bool MultiplyFits(long a, long b) => Math.BigMul(a, b, out long low) == low >> 63;

    /// <summary>Not if b is 0 or -1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static bool DivideFits(long a, long b) => (ulong)(b + 1) > 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static bool ShiftFits(long a, long b) => (ulong)b < 64;

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static long DivideIntegers(long a, long b)
    {
        long q = a / b;
        return (a ^ b) < 0 && q * b != a ? q - 1 : q;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(12)]
    public static long ModuloIntegers(long a, long b)
    {
        long r = a % b;
        return r != 0 && (r ^ b) < 0 ? r + b : r;
    }

    /// <summary>The methods that a backtrace shows for a loop, innermost first.</summary>
    internal static IEnumerable<string> LoopFrames(Site site)
    {
        // null if the loop has not run, which has to be a mistake; else whatever the last thread went over
        if (site.LoopOver is not { } over)
            yield break;
        if (over.M.Original(site.Name, out _))
            yield return $"{over.Name}#{site.Name}";
        else
        {
            yield return $"{over.Name}#each";
            yield return $"Enumerable#{site.Name}";
        }
    }

    /// <summary>For a method that has made no Env if nothing needed one.</summary>
    [CompiledCode(10)]
    public static void KillEnv(Env e)
    {
        if (e != null)
            e.Dead = true;
    }
}
