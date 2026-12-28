namespace Boule.Runtime;

/// <summary>
/// Frozen strings of which there is one object for each text and encoding: what -"text" returns, and the literals under
/// # frozen_string_literal: true. The table does not keep them alive.
/// </summary>
sealed class InternedStrings
{
    sealed class Entry(int hash, RString s, Entry next)
    {
        public readonly int Hash = hash;
        public readonly WeakReference<RString> String = new(s);
        public Entry Next = next;
    }

    const int Least = 64;

    readonly Lock gate = new();
    Entry[] buckets = new Entry[Least]; // the length is a power of two
    int count; // with those whose string is gone

    /// <summary>The string that stands for all like this one, which may be the given one itself. That has to be frozen.</summary>
    public RString Get(RString s)
    {
        var text = s.Sp;
        var enc = s.Enc;
        int hash = HashOf(s);
        lock (gate)
        {
            for (var e = buckets[hash & buckets.Length - 1]; e != null; e = e.Next)
                if (e.Hash == hash && e.String.TryGetTarget(out var known) && known.Enc == enc && known.Sp.SequenceEqual(text))
                    return known;
            if (count >= buckets.Length)
                Clean();
            ref var first = ref buckets[hash & buckets.Length - 1];
            first = new(hash, s, first);
            count++;
            return s;
        }
    }

    /// <summary>Whether Get returns this very string for all like it.</summary>
    public bool Has(RString s)
    {
        int hash = HashOf(s);
        lock (gate)
            for (var e = buckets[hash & buckets.Length - 1]; e != null; e = e.Next)
                if (e.Hash == hash && e.String.TryGetTarget(out var known) && known == s)
                    return true;
        return false;
    }

    static int HashOf(RString s)
    {
        var hashing = new HashCode();
        hashing.AddBytes(s.Sp);
        hashing.Add(s.Enc.Number);
        return hashing.ToHashCode();
    }

    /// <summary>Drops the entries whose string is gone, and makes the table as large as the rest needs.</summary>
    void Clean()
    {
        var old = buckets;
        count = 0;
        foreach (var first in old)
            for (var e = first; e != null; e = e.Next)
                if (e.String.TryGetTarget(out _))
                    count++;
        int size = Least;
        while (size < count * 2L)
            size *= 2;
        buckets = new Entry[size];
        int kept = 0;
        foreach (var first in old)
            for (Entry e = first, next; e != null; e = next)
            {
                next = e.Next;
                if (!e.String.TryGetTarget(out _))
                    continue;
                ref var to = ref buckets[e.Hash & size - 1];
                e.Next = to;
                to = e;
                kept++;
            }
        count = kept;
    }
}

public static partial class RT
{
    static readonly InternedStrings interned = new();

    /// <summary>
    /// The one object for all frozen strings with this text and encoding. One with instance variables, a singleton class or another class than
    /// String is not like any other, so this returns it as it is.
    /// </summary>
    internal static RString Intern(RString frozen) =>
        frozen.Class == CString && OtherIv(frozen, all => all.Count) == 0 ? interned.Get(frozen) : frozen;

    static F0 interning; // one for both names, because that is what makes them aliases

    /// <summary>For -@ and dedup.</summary>
    /// <param name="freeze">Returns the string itself if it is frozen, and else a frozen copy without instance variables.</param>
    static F0 Interned(F0 freeze) => interning ??= s =>
    {
        var frozen = (RString)freeze(s).O;
        if (frozen != s.O)
            frozen.Class = s.O.Class.Real();
        return Intern(frozen);
    };
}
