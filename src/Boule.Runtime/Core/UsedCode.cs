using System.Collections.Concurrent;

namespace Boule.Runtime;

/// <summary>Which parts of compiled files a program uses at its start, so that the next run can have them ready. See StartCode in Boule.Verneuil.</summary>
public static class UsedCode
{
    static volatile ConcurrentDictionary<Type, int> used; // with their order
    static int count;
    static long end;

    /// <param name="time">A server goes on forever, so this ends after this long, unless Take was there first.</param>
    public static void Watch(TimeSpan time)
    {
        end = Environment.TickCount64 + (long)time.TotalMilliseconds;
        used = new();
    }

    /// <param name="type">The class of a file, of the body of a class or module, or of a method, when it runs. A body can run many times.</param>
    public static void Note(Type type)
    {
        if (used is not { } all)
            return;
        if (Environment.TickCount64 > end)
            used = null;
        else if (!all.ContainsKey(type))
            all.TryAdd(type, Interlocked.Increment(ref count));
    }

    /// <summary>Forgets them and notes no more.</summary>
    /// <returns>In the order of the program. Null if nobody watches.</returns>
    public static Type[] Take()
    {
        var all = used;
        used = null;
        return all?.OrderBy(u => u.Value).Select(u => u.Key).ToArray();
    }
}
