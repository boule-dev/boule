using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// The methods that super has found from one method, for up to 64 classes of self: the initialize of a base class is called for each of its
/// subclasses. Like what a call site knows, all of it is out of date once any method changes.
/// </summary>
sealed class SuperCache
{
    const int Most = 64;

    /// <summary>A copy of the method, such as an alias, starts with the same cache but must not use it.</summary>
    readonly Code home;

    sealed record Found(RClass Class, int Epoch, Code Method);

    /// <summary>The one found last. Often there is no other.</summary>
    Found last;

    /// <summary>Each class has two places, next to each other. null as long as there was only one class.</summary>
    Found[] table;

    /// <summary>How often one took the place of another since that epoch. With very many classes it is faster to stop that.</summary>
    int replaced,
        since;

    SuperCache(Code home) => this.home = home;

    static int PlaceOf(RClass c, Found[] table) => RuntimeHelpers.GetHashCode(c) & table.Length - 1;

    internal static Code Find(Code home, RClass c)
    {
        // where refinements are active, Refinements.Super looks; `using` can change that at any time
        if (home.Supers is not { } cache || cache.home != home || home.Refs != null)
            return null;
        int epoch = RT.MethodEpoch;
        if (cache.last is { } f && f.Class == c && f.Epoch == epoch)
            return f.Method;
        if (cache.table is not { } table)
            return null;
        int at = PlaceOf(c, table);
        if (table[at] is { } g && g.Class == c && g.Epoch == epoch)
            return g.Method;
        return table[at ^ 1] is { } h && h.Class == c && h.Epoch == epoch ? h.Method : null;
    }

    /// <param name="epoch">What MethodEpoch was before the search.</param>
    internal static void Keep(Code home, RClass c, int epoch, Code method)
    {
        if (home.Refs != null || home.Owner is Refinement)
            return;
        var cache = home.Supers;
        if (cache?.home != home)
            home.Supers = cache = new(home);
        cache.Keep(c, epoch, method);
    }

    // Threads can do this at the same time. Then one of them has to look again later.
    void Keep(RClass c, int epoch, Code method)
    {
        if (since != epoch)
            (since, replaced) = (epoch, 0);
        else if (replaced >= Most)
            return;
        var found = new Found(c, epoch, method);
        var before = last;
        last = found;
        if (table == null)
        {
            if (before == null || before.Epoch != epoch)
                return;
            var first = new Found[8];
            Put(first, before, epoch);
            table = first;
        }
        var all = table;
        while (!Put(all, found, epoch))
        {
            if (all.Length == Most)
            {
                replaced++;
                all[PlaceOf(c, all)] = found;
                break;
            }
            var larger = new Found[all.Length * 2];
            foreach (var f in all)
                if (f != null)
                    Put(larger, f, epoch);
            all = larger;
        }
        table = all;
    }

    static bool Put(Found[] table, Found found, int epoch)
    {
        if (found.Epoch != epoch)
            return true;
        int at = PlaceOf(found.Class, table);
        for (int i = 0; i < 2; i++, at ^= 1)
            if (table[at] is not { } there || there.Epoch != epoch || there.Class == found.Class)
            {
                table[at] = found;
                return true;
            }
        return false;
    }
}

public static partial class RT
{
    static Code KnownSuper(Value self, Code home) => SuperCache.Find(home, ClassOf(self));

    static readonly RBasic absent = new Holder(null);

    /// <summary>What the compiled code of a method gets for a parameter with a default value if the call has no argument for it.</summary>
    internal static Value Absent
    {
        [MethodImpl(256)]
        get => new(absent);
    }

    [CompiledCode, MethodImpl(256)]
    public static bool IsAbsent(Value v) => v.O == absent;
}
