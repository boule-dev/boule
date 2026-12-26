using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// A Ruby hash: entries in insertion order, plus buckets once there are more than a few. A deleted entry leaves a gap until
/// the table is rebuilt. That reuses the stored hash codes, so a key that was changed stays lost until rehash, as in Ruby.
/// </summary>
public sealed class RHash : RBasic
{
    struct Entry
    {
        public Value K,
            V;
        public int Hash;
        public int Next; // in the same bucket; End, or Dead for a gap
    }

    const int End = -1,
        Dead = -2;

    /// <summary>Up to this many entries are searched one by one.</summary>
    const int Linear = 8;

    Entry[] e = [];
    int[] buckets; // index + 1 of the first entry; null while the table is small
    int bits; // log2 of the number of buckets
    int used; // entries including gaps
    int head; // the entries before this one are gaps
    int version; // goes up with every change to the set of keys

    public Value Def = RT.Nil;
    public Proc DefP;

    /// <summary>These are the keyword arguments of the call being made.</summary>
    public bool IsKw;

    /// <summary>These keywords go to a ruby2_keywords method: if they end up in its rest parameter, WasKw is to be set.</summary>
    public bool KeepKw;

    /// <summary>Came from the rest parameter of a ruby2_keywords method: a splat turns it back into keywords.</summary>
    public bool WasKw;

    /// <summary>compare_by_identity</summary>
    public bool ById { get; private set; }

    /// <summary>How many iterations are running. Meanwhile keys cannot be added and entries keep their index.</summary>
    public int Iterating;

    public RHash()
        : base(RT.CHash) { }

    public int Count { get; private set; }

    /// <summary>Goes up with every change to the set of keys.</summary>
    public int Version => version;

    /// <summary>An empty hash that compares keys the same way.</summary>
    public RHash Like() => new() { ById = ById };

    // ---- lookup
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool Same(in Value a, in Value b) => a.O == b.O && a.N == b.N;

    static int IdHash(in Value k) =>
        k.O == null || k.IsFlo ? k.N.GetHashCode() : RuntimeHelpers.GetHashCode(k.O);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int HashKey(in Value k) =>
        k.O == null ? k.N.GetHashCode()
        : ById ? IdHash(k)
        : RT.HashOf(k);

    /// <summary>
    /// Consecutive integers get consecutive buckets, for the CPU cache. The bits above those are multiplied, so that they
    /// count even if the lower ones are all the same.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int Bucket(int hash) =>
        (int)(
            ((uint)hash + (((uint)hash >> bits) * 2654435769u >> (32 - bits)))
            & (uint)(buckets.Length - 1)
        );

    int Find(in Value k, int hash)
    {
        bool byRef = ById || k.O is null or RSymbol;
        Again:
        var a = e;
        int seen = version;
        if (buckets == null)
        {
            for (int i = head, n = used; i < n; i++)
            {
                ref var x = ref a[i];
                if (x.Hash != hash || x.Next == Dead)
                    continue;
                if (Same(x.K, k))
                    return i;
                if (byRef)
                    continue;
                bool equal = RT.Eql(k, x.K);
                if (seen != version)
                    goto Again; // eql? ran Ruby code that changed this hash
                if (equal)
                    return i;
            }
            return -1;
        }
        for (int i = buckets[Bucket(hash)] - 1; i >= 0; i = a[i].Next)
        {
            ref var x = ref a[i];
            if (x.Hash != hash)
                continue;
            if (Same(x.K, k))
                return i;
            if (byRef)
                continue;
            bool equal = RT.Eql(k, x.K);
            if (seen != version)
                goto Again;
            if (equal)
                return i;
        }
        return -1;
    }

    /// <summary>Where the key is, or -1.</summary>
    public int IndexOf(Value k) => Count == 0 ? -1 : Find(k, HashKey(k));

    public bool Try(Value k, out Value v)
    {
        int i = IndexOf(k);
        if (i >= 0)
        {
            v = e[i].V;
            return true;
        }
        v = RT.Nil;
        return false;
    }

    public bool Has(Value k) => IndexOf(k) >= 0;

    // ---- changes
    public void Set(Value k, Value v)
    {
        int hash = HashKey(k);
        int i = Find(k, hash);
        if (i >= 0)
        {
            e[i].V = v;
            return;
        }
        if (Iterating > 0)
            throw RT.Err(RT.CRuntimeError, "can't add a new key into hash during iteration");
        if (!ById && k.O is RString { Frozen: false } s)
            k = new RString(s.Sp.ToArray())
            {
                Enc = s.Enc,
                Class = s.Class == RT.CString ? s.Class : s.Class.Real(),
                Frozen = true,
            };
        Add(k, v, hash);
    }

    void Add(in Value k, in Value v, int hash)
    {
        if (used == e.Length)
            Rebuild(Math.Max(4, Count > used - used / 4 ? used * 2 : used));
        ref var x = ref e[used];
        x.K = k;
        x.V = v;
        x.Hash = hash;
        x.Next = End;
        if (buckets != null)
        {
            ref int b = ref buckets[Bucket(hash)];
            x.Next = b - 1;
            b = used + 1;
        }
        used++;
        Count++;
        version++;
    }

    /// <summary>Copies an entry of another hash with the same kind of keys. This one must not have the key yet.</summary>
    public void AddFrom(RHash from, int i, Value v) => Add(from.e[i].K, v, from.e[i].Hash);

    void Rebuild(int capacity)
    {
        var old = e;
        var n = new Entry[capacity];
        int j = 0;
        if (Count == used)
            Array.Copy(old, n, j = used);
        else
            for (int i = head; i < used; i++)
                if (old[i].Next != Dead)
                    n[j++] = old[i];
        e = n;
        used = j;
        head = 0;
        Index();
    }

    void Index()
    {
        if (e.Length <= Linear)
        {
            buckets = null;
            for (int i = 0; i < used; i++)
                e[i].Next = End;
            return;
        }
        bits = System.Numerics.BitOperations.Log2((uint)e.Length - 1) + 1;
        buckets = new int[1 << bits];
        for (int i = 0; i < used; i++)
        {
            ref int b = ref buckets[Bucket(e[i].Hash)];
            e[i].Next = b - 1;
            b = i + 1;
        }
    }

    public Value Del(Value k)
    {
        int i = IndexOf(k);
        if (i < 0)
            return RT.Nil;
        var v = e[i].V;
        DelAt(i);
        return v;
    }

    public void DelAt(int i)
    {
        ref var x = ref e[i];
        if (x.Next == Dead)
            return;
        if (buckets != null)
        {
            ref int b = ref buckets[Bucket(x.Hash)];
            if (b == i + 1)
                b = x.Next + 1;
            else
            {
                int p = b - 1;
                while (e[p].Next != i)
                    p = e[p].Next;
                e[p].Next = x.Next;
            }
        }
        x = default;
        x.Next = Dead;
        Count--;
        version++;
        if (Count == 0 && Iterating == 0)
            used = head = 0;
        else if (i == head)
            while (head < used && e[head].Next == Dead)
                head++;
    }

    public void Clear()
    {
        if (Iterating > 0)
        {
            for (int i = head; i < used; i++)
                DelAt(i);
            return;
        }
        e = [];
        buckets = null;
        used = head = Count = 0;
        version++;
    }

    /// <summary>Takes over the entries of another hash and how it compares keys, but not its default.</summary>
    public void CopyTable(RHash from)
    {
        e = from.Count == 0 ? [] : (Entry[])from.e.Clone();
        buckets = from.Count == 0 ? null : (int[])from.buckets?.Clone();
        (bits, Count, ById) = (from.bits, from.Count, from.ById);
        (used, head) = from.Count == 0 ? (0, 0) : (from.used, from.head);
        version++;
    }

    /// <summary>Computes all hash codes again, after keys were changed or are to be compared differently.</summary>
    public void Rehash(bool byId)
    {
        // a hash method may raise, and then nothing must have changed
        var t = new RHash { ById = byId };
        foreach (var (k, v) in Items())
            t.Set(k, v);
        CopyTable(t);
    }

    // ---- iteration
    /// <summary>The index of the first entry after i, or -1.</summary>
    public int NextIndex(int i)
    {
        for (i = Math.Max(i + 1, head); i < used; i++)
            if (e[i].Next != Dead)
                return i;
        return -1;
    }

    public Value KeyAt(int i) => e[i].K;

    public ref Value ValueAt(int i) => ref e[i].V;

    public IEnumerable<(Value K, Value V)> Items()
    {
        for (int i = head; i < used; i++)
            if (e[i].Next != Dead)
                yield return (e[i].K, e[i].V);
    }
}
