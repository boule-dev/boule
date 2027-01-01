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
    EachPair = 15,
    EachKey = 16,
    EachValue = 17,
    TransformValues = 18,
    EachWithObject = 19,
    FilterMap = 20,

    /// <summary>Goes over the indexes of the entries of a Hash.</summary>
    Entries = 21,
}

public static partial class RT
{
    /// <summary>The methods of Array, Hash, Range and Integer that can become a loop.</summary>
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
        ["each_pair"] = LoopKind.EachPair,
        ["each_key"] = LoopKind.EachKey,
        ["each_value"] = LoopKind.EachValue,
        ["transform_values"] = LoopKind.TransformValues,
        ["each_with_object"] = LoopKind.EachWithObject,
        ["filter_map"] = LoopKind.FilterMap,
        // only in prelude.rb
        ["__each1"] = LoopKind.Each,
        ["__each_or_none"] = LoopKind.EachWithIndex,
        ["__each_element"] = LoopKind.Each,
        ["__each"] = LoopKind.Entries,
    };

    /// <summary>Marks these methods, before the program can replace them.</summary>
    static void NoteLoops()
    {
        foreach (var c in new[] { CArray, CHash, CRange, CInteger })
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

    /// <summary>
    /// The same for a loop that can also go over a Hash. Then h is the one to go over, and LoopEnd has to be called however the loop ends.
    /// </summary>
    [CompiledCode(13)]
    public static bool LoopStartHash(
        Site site,
        Value r,
        Value self,
        Value end,
        int kind,
        out RArray a,
        out RHash h,
        out long i,
        out long n
    )
    {
        h = null;
        if (r.O is not RHash x || x.Class != CHash)
            return LoopStart(site, r, self, end, kind, out a, out i, out n);
        a = null;
        i = n = 0;
        var m = site.Fcall ? Look(site, r) : LookFrom(site, r, self);
        if ((int)m.Loop != kind || kind != (int)LoopKind.Each && !OwnEach(r, CHash))
            return false;
        if (site.LoopOver != CHash)
            site.LoopOver = CHash;
        if ((LoopKind)kind is LoopKind.Select or LoopKind.Reject or LoopKind.TransformValues)
        {
            // the block may change the original
            h = new();
            h.CopyTable(x);
        }
        else
            h = x;
        h.BeginIteration();
        return true;
    }

    /// <summary>After a loop that may have gone over a Hash.</summary>
    [CompiledCode(13)]
    public static void LoopEnd(RHash h) => h?.EndIteration();

    /// <summary>The index of the next entry of the Hash, i or a later one, -1 if there is none. Without a Hash, i.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(13)]
    public static long LoopSeek(RHash h, long i) => h == null ? i : h.NextIndex((int)i - 1);

    /// <summary>
    /// The next element or entry for a block that takes it apart, if there is one: the key and value, or what is in the element.
    /// </summary>
    /// <param name="v">The element itself, nil for a Hash.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode(13)]
    public static bool LoopPair(RArray a, RHash h, long i, long n, out Value v, out Value first, out Value second)
    {
        if (h != null && i >= 0)
        {
            v = Nil;
            (first, second) = h.At((int)i);
            return true;
        }
        if (a != null && !Threads && a.TryGet((int)i, out var x) && x.O is RArray parts)
        {
            v = x;
            first = parts.Get(0);
            second = parts.Get(1);
            return true;
        }
        return PairOf(a, h, i, n, out v, out first, out second);
    }

    static bool PairOf(RArray a, RHash h, long i, long n, out Value v, out Value first, out Value second)
    {
        first = second = v = Nil;
        if (h != null)
            return false;
        if (a == null)
        {
            first = v = i;
            return i < n;
        }
        if (!a.TryGet((int)i, out v))
            return false;
        var parts = v.O as RArray ?? Masgn(v);
        (first, second) = Threads ? parts.Pair() : (parts.Get(0), parts.Get(1));
        return true;
    }

    /// <summary>The element as one value.</summary>
    [CompiledCode(13)]
    public static Value LoopElement(RHash h, Value v, Value first, Value second) => h == null ? v : new RArray([first, second]);

    /// <summary>For the result of select and reject.</summary>
    [CompiledCode(13)]
    public static RBasic LoopResult(Value r, RHash h) => h == null ? new RArray() : ((RHash)r.O).Like();

    /// <summary>Adds the element v, or entry i.</summary>
    [CompiledCode(13)]
    public static void LoopKeep(RBasic all, RHash h, long i, Value v)
    {
        if (h == null)
            ((RArray)all).Push(v);
        else
            ((RHash)all).AddFrom(h, (int)i, h.ValueAt((int)i));
    }

    /// <summary>For transform_values.</summary>
    [CompiledCode(13)]
    public static void LoopSetValue(RHash h, long i, Value v) => h.SetValueAt((int)i, v);

    /// <summary>What *rest gets of an element that is taken apart.</summary>
    [CompiledCode(13)]
    public static RArray LoopRest(RArray parts, int from) => new(parts.ToArray()[Math.Min(from, parts.Count)..]);

    [CompiledCode(13)]
    public static int LoopParts(RArray parts) => parts.Count;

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

    /// <summary>For sum. CRuby has one for Arrays, and another for everything else.</summary>
    [CompiledCode]
    public static Summing LoopSumming(RArray a, Value start) => new(start, a == null);

    [MethodImpl(MethodImplOptions.AggressiveInlining), CompiledCode]
    public static void LoopAdd(Summing sum, Value v) => sum.Add(v);

    [CompiledCode]
    public static Value LoopSummed(Summing sum) => sum.Result();

    /// <summary>What sum called at the end, before it added one value after the other.</summary>
    [CompiledCode(10)]
    public static Value LoopSum(RArray all, Value start) => Sum(all, start, false);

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
        if (site.Name.StartsWith("__"))
        {
            if (site.Name is "__each1" or "__each_or_none")
                yield return $"{over.Name}#each";
            yield break;
        }
        // some that CRuby has only in Enumerable are in Hash, too, to make them faster
        bool own =
            over == CHash
                ? LoopMethods[site.Name] is LoopKind.Each or LoopKind.EachPair or LoopKind.EachKey or LoopKind.EachValue
                    or LoopKind.TransformValues or LoopKind.Select or LoopKind.Reject or LoopKind.Any
                : over.M.Original(site.Name, out _) && !(over == CRange && site.Name == "sum"); // Range#sum is only for sums without a block
        if (own)
            yield return $"{over.Name}#{site.Name}";
        else
        {
            if (over != CHash || LoopMethods[site.Name] != LoopKind.Sum) // which CRuby does in one go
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
