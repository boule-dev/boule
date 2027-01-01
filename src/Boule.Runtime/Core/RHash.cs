using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// A Ruby hash: entries in insertion order, plus buckets once there are more than a few. A deleted entry leaves a gap until
/// the table is rebuilt. That reuses the stored hash codes, so a key that was changed stays lost until rehash, as in Ruby.
/// Every public member can be used by several threads at once: see <see cref="RShared"/>.
/// </summary>
public sealed class RHash : RShared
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

    Entry[] e
    {
        [MethodImpl(256)]
        get => Unsafe.As<Entry[]>(Content);
        set => Content = value;
    }
    int[] buckets; // index + 1 of the first entry; null while the table is small
    byte bits; // log2 of the number of buckets. As an int it would make every Hash 8 bytes larger
    int used; // entries including gaps
    int head; // the entries before this one are gaps
    int keys; // goes up with every change to the set of keys
    int iterating;
    bool kept; // a deleted entry still has its key and value

    Slot def;

    public Value Def
    {
        get => def.Get();
        set => def.Set(value);
    }

    public Proc DefP;

    /// <summary>These are the keyword arguments of the call being made.</summary>
    public bool IsKw;

    /// <summary>These keywords go to a ruby2_keywords method: if they end up in its rest parameter, WasKw is to be set.</summary>
    public bool KeepKw;

    /// <summary>Came from the rest parameter of a ruby2_keywords method: a splat turns it back into keywords.</summary>
    public bool WasKw;

    /// <summary>The keys are the elements of a Set. It only makes a difference for error messages.</summary>
    public bool OfSet { get; init; }

    /// <summary>compare_by_identity</summary>
    public bool ById { get; private set; }

    /// <summary>
    /// Whether iterations are running. Meanwhile keys cannot be added and entries keep their index. An entry deleted by another
    /// thread can still be read, by an iteration that has just arrived there.
    /// </summary>
    public bool Iterating => iterating > 0;

    public void BeginIteration()
    {
        using (Hold())
            iterating++;
    }

    public void EndIteration()
    {
        using (Hold())
            if (--iterating == 0 && kept)
            {
                kept = false;
                for (int i = 0; i < used; i++)
                    if (e[i].Next == Dead)
                        (e[i].K, e[i].V) = (default, default);
            }
    }

    /// <summary>Its contents belong to another one now.</summary>
    protected override void Forget()
    {
        (e, buckets, bits, used, head, DefP) = ([], null, 0, 0, 0, null);
        Small = 0;
        Count = 0;
        def = default;
    }

    public RHash()
        : base(RT.CHash)
    {
        e = [];
    }

    /// <summary>Room for exactly so many entries.</summary>
    internal RHash(int room)
        : base(RT.CHash)
    {
        e = new Entry[room];
        if (room > Linear)
            Index();
    }

    /// <summary>Set while another Hash may have the same entries: see Own.</summary>
    const byte SharesEntries = 1;

    /// <summary>With the entries of a literal, see Kept.</summary>
    internal RHash(RHash literal)
        : base(RT.CHash)
    {
        Content = literal.Content;
        (buckets, bits, used, Count) = (literal.buckets, literal.bits, literal.used, literal.used);
        Small = SharesEntries;
    }

    /// <summary>Whoever changes an entry in place calls this before, while holding. To add one needs a larger table anyway, as a shared one is full.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Own()
    {
        if (Small != 0)
            OwnNow();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void OwnNow()
    {
        Small = 0;
        e = CopyOf(e);
        buckets = (int[])buckets?.Clone();
    }

    static Entry[] CopyOf(Entry[] a)
    {
        if (a.Length > Linear)
            return (Entry[])a.Clone();
        var to = new Entry[a.Length]; // Clone takes longer for a few
        for (int i = 0; i < to.Length && i < a.Length; i++)
            to[i] = a[i];
        return to;
    }

    /// <summary>A Hash with the entries of this one, for a literal to copy each time. Null if they do not fill the table, as with a key that is there twice.</summary>
    internal RHash Kept()
    {
        if (used != e.Length || Count != used)
            return null;
        Small = SharesEntries;
        return new(this);
    }

    /// <summary>A key that is a Symbol or an Integer and not there yet, in a Hash that no other thread knows.</summary>
    internal void AddPlain(in Value k, in Value v) => Add(k, v, k.O == null ? k.N.GetHashCode() : RuntimeHelpers.GetHashCode(k.O));

    public int Count { get; private set; }

    /// <summary>Goes up with every change to the set of keys.</summary>
    public int KeysVersion => keys;

    /// <summary>An empty hash that compares keys the same way.</summary>
    public RHash Like() => new() { ById = ById };

    // ---- lookup
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool Same(in Value a, in Value b) => a.O == b.O && a.N == b.N;

    static int IdHash(in Value k) =>
        k.O == null || k.IsFlo ? k.N.GetHashCode() : RuntimeHelpers.GetHashCode(k.O);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int HashKey(in Value k) => HashKey(k, ById);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int HashKey(in Value k, bool byId) =>
        k.O == null ? k.N.GetHashCode()
        : byId ? IdHash(k)
        : RT.HashOf(k);

    /// <summary>
    /// Consecutive integers get consecutive buckets, for the CPU cache. The bits above those are multiplied, so that they
    /// count even if the lower ones are all the same.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int Bucket(int hash, int bits) =>
        (int)(((uint)hash + (((uint)hash >> bits) * 2654435769u >> (32 - bits))) & (uint)((1 << bits) - 1));

    /// <summary>For one thread, or a thread that holds this and a key that is plain.</summary>
    int Find(in Value k, int hash)
    {
        bool byRef = ById || k.O is null or RSymbol;
        Again:
        var a = e;
        int seen = keys;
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
                if (seen != keys)
                    goto Again; // eql? ran Ruby code that changed this hash
                if (equal)
                    return i;
            }
            return -1;
        }
        for (int i = buckets[Bucket(hash, bits)] - 1; i >= 0; i = a[i].Next)
        {
            ref var x = ref a[i];
            if (x.Hash != hash)
                continue;
            if (Same(x.K, k))
                return i;
            if (byRef)
                continue;
            bool equal = RT.Eql(k, x.K);
            if (seen != keys)
                goto Again;
            if (equal)
                return i;
        }
        return -1;
    }

    /// <summary>For several threads. The value is the one that the entry had when its key was read.</summary>
    /// <param name="hash">The hash code, in a hash that compares keys as this one did then.</param>
    /// <param name="seen">The keys that were searched: compare with the field.</param>
    int FindShared(Value k, out int hash, out Value v, out int seen)
    {
        var still = k;
        var changing = k.O is RArray or RHash && (k.O.Class == RT.CArray || k.O.Class == RT.CHash) ? (RShared)k.O : null;
        int keySeen = changing?.Version ?? 0;
        var wait = new Patience();
        Rehash:
        bool byId = ById;
        hash = HashKey(byId ? k : still, byId);
        bool byRef = byId || k.O is null or RSymbol;
        Again:
        int now = Stable(ref wait);
        if (ById != byId)
            goto Rehash;
        var a = e;
        var b = buckets;
        int size = bits,
            n = used,
            i = head;
        seen = keys;
        if (!Unchanged(now))
        {
            wait.Again(this);
            goto Again;
        }
        if (b != null)
            i = Volatile.Read(ref b[Bucket(hash, size)]) - 1;
        while (b != null ? i >= 0 : i < n)
        {
            // Other values may change meanwhile, but if the keys do, this may no longer be the right place.
            now = Stable(ref wait);
            if (keys != seen)
            {
                wait.Again(this);
                goto Again;
            }
            ref var x = ref a[i];
            bool candidate = x.Hash == hash && x.Next != Dead;
            var key = candidate ? x.K : default;
            v = candidate ? x.V : default;
            int next = b != null ? x.Next : i + 1;
            if (!Unchanged(now))
            {
                wait.Again(this);
                goto Again;
            }
            if (candidate && (Same(key, k) || !byRef && RT.Eql(still, key)))
            {
                if (KeyChanged(ref changing, keySeen, ref still))
                    goto Rehash;
                wait.Done(this);
                return i;
            }
            i = next;
        }
        v = RT.Nil;
        if (Volatile.Read(ref keys) != seen)
        {
            wait.Again(this);
            goto Again;
        }
        if (KeyChanged(ref changing, keySeen, ref still))
            goto Rehash;
        wait.Done(this);
        return -1;
    }

    /// <summary>Another thread may change an Array that is the key between hash and eql?. Then the search continues with a copy.</summary>
    static bool KeyChanged(ref RShared key, int seen, ref Value still)
    {
        if (key == null || key.IsStill(seen))
            return false;
        still = key is RArray a ? a.Settled : ((RHash)key).Now;
        key = null;
        return true;
    }

    /// <summary>Where the key is, or -1.</summary>
    public int IndexOf(Value k) =>
        Count == 0 ? -1
        : RT.Threads ? FindShared(k, out _, out _, out _)
        : Find(k, HashKey(k));

    public bool Try(Value k, out Value v)
    {
        if (RT.Threads)
        {
            v = RT.Nil;
            return Count > 0 && FindShared(k, out _, out v, out _) >= 0;
        }
        int i = Count == 0 ? -1 : Find(k, HashKey(k));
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
        if (RT.Threads)
        {
            SetShared(k, v, false);
            return;
        }
        int hash = HashKey(k);
        if (Find(k, hash) is >= 0 and var i)
        {
            Own();
            e[i].V = v;
        }
        else
            AddNew(k, v, hash);
    }

    /// <summary>Returns false if the key is there already, and changes nothing then.</summary>
    public bool TryAdd(Value k, Value v)
    {
        if (RT.Threads)
            return SetShared(k, v, true);
        int hash = HashKey(k);
        if (Find(k, hash) >= 0)
            return false;
        AddNew(k, v, hash);
        return true;
    }

    /// <summary>Returns true if the key is new.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    bool SetShared(Value k, Value v, bool onlyNew)
    {
        var wait = new Patience();
        while (true)
        {
            int i = FindShared(k, out int hash, out _, out int seen);
            using (Hold())
            {
                if (keys != seen)
                {
                    if (!CanFind(k))
                    {
                        wait.Again(this);
                        continue;
                    }
                    hash = HashKey(k); // compare_by_identity may have changed it
                    i = Find(k, hash);
                }
                if (i < 0)
                    AddNew(k, v, hash);
                else if (!onlyNew)
                {
                    Own();
                    e[i].V = v;
                }
                wait.Done(this);
                return i < 0;
            }
        }
    }

    /// <summary>Whether Find and HashKey can be used for this key while holding.</summary>
    bool CanFind(in Value k) => ById || IsPlain(k);

    void AddNew(Value k, in Value v, int hash)
    {
        if (iterating > 0)
            throw RT.Err(
                RT.CRuntimeError,
                OfSet ? "can't add a new item into set during iteration" : "can't add a new key into hash during iteration"
            );
        if (!ById && k.O is RString { IsFrozen: false } s)
        {
            var own = s.Copy();
            own.Class = s.Class == RT.CString ? s.Class : s.Class.Real();
            own.Frozen = true;
            k = own;
        }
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
            ref int b = ref buckets[Bucket(hash, bits)];
            x.Next = b - 1;
            b = used + 1;
        }
        used++;
        Count++;
        keys++;
    }

    /// <summary>Copies an entry of another hash with the same kind of keys. This one must not have the key yet, and be new.</summary>
    public void AddFrom(RHash from, int i, Value v) => Add(from.e[i].K, v, from.e[i].Hash);

    void Rebuild(int capacity)
    {
        var old = e;
        var n = new Entry[capacity];
        int j = 0;
        Small = 0;
        if (Count == used && used <= Linear) // Array.Copy takes longer, however little there is to copy
            for (; j < used; j++)
                n[j] = old[j];
        else if (Count == used)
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
        bits = (byte)(System.Numerics.BitOperations.Log2((uint)e.Length - 1) + 1);
        buckets = new int[1 << bits];
        for (int i = 0; i < used; i++)
        {
            ref int b = ref buckets[Bucket(e[i].Hash, bits)];
            e[i].Next = b - 1;
            b = i + 1;
        }
    }

    /// <summary>Returns nil if there is no such key.</summary>
    public Value Del(Value k)
    {
        if (!RT.Threads)
        {
            int i = IndexOf(k);
            if (i < 0)
                return RT.Nil;
            var old = e[i].V;
            DelNow(i);
            return old;
        }
        TryDel(k, out var v);
        return v;
    }

    public bool TryDel(Value k, out Value v)
    {
        v = RT.Nil;
        if (Count == 0)
            return false;
        bool shared = RT.Threads;
        var wait = new Patience();
        while (true)
        {
            bool plain = CanFind(k);
            int i = -1,
                seen = keys;
            if (!shared)
                i = Find(k, HashKey(k));
            else if (!plain)
                i = FindShared(k, out _, out _, out seen);
            using (Hold())
            {
                if (!shared || keys == seen && !plain) { }
                else if (CanFind(k))
                    i = Find(k, HashKey(k));
                else
                {
                    wait.Again(this);
                    continue;
                }
                wait.Done(this);
                if (i < 0)
                    return false;
                v = e[i].V;
                DelNow(i);
                return true;
            }
        }
    }

    /// <summary>Only while iterating.</summary>
    public void DelAt(int i)
    {
        using (Hold())
            DelNow(i);
    }

    /// <summary>Removes the first entry.</summary>
    public bool TryShift(out Value k, out Value v)
    {
        using (Hold())
        {
            int i = NextIndex(-1);
            (k, v) = i < 0 ? (RT.Nil, RT.Nil) : (e[i].K, e[i].V);
            if (i >= 0)
                DelNow(i);
            return i >= 0;
        }
    }

    /// <summary>Hash#compact!. Returns whether there were any.</summary>
    public bool DelNils()
    {
        using (Hold())
        {
            int n = Count;
            for (int i = head; i < used; i++)
                if (e[i].V.IsNil)
                    DelNow(i);
            return Count != n;
        }
    }

    void DelNow(int i)
    {
        Own();
        ref var x = ref e[i];
        if (x.Next == Dead)
            return;
        if (buckets != null)
        {
            ref int b = ref buckets[Bucket(x.Hash, bits)];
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
        if (RT.Threads && iterating > 0)
            kept = true;
        else
            x = default;
        x.Next = Dead;
        Count--;
        keys++;
        if (Count == 0 && iterating == 0)
            used = head = 0;
        else if (i == head)
            while (head < used && e[head].Next == Dead)
                head++;
    }

    public void Clear()
    {
        using (Hold())
        {
            if (iterating > 0)
            {
                for (int i = head; i < used; i++)
                    DelNow(i);
                return;
            }
            Small = 0;
            e = [];
            buckets = null;
            used = head = Count = 0;
            keys++;
        }
    }

    /// <summary>
    /// The entries and how keys are compared, as they are now. Without other threads that is this hash itself, so only read it, and
    /// before running Ruby code that could change this one.
    /// </summary>
    public RHash Now => !RT.Threads || IsKw ? this : Copied();

    RHash Copied()
    {
        var to = new RHash();
        var wait = new Patience();
        for (int tries = 0; tries < 4; tries++)
        {
            int now = Stable(ref wait);
            var (a, b) = (e, buckets);
            (to.bits, to.Count, to.used, to.head, to.ById) = (bits, Count, used, head, ById);
            if (!Unchanged(now))
                continue;
            to.e = to.Count == 0 ? [] : (Entry[])a.Clone();
            to.buckets = to.Count == 0 ? null : (int[])b?.Clone();
            if (Unchanged(now, ref wait))
                return to.Trim();
        }
        wait.Done(this);
        using (Hold())
        {
            to.CopyNow(this);
            return to;
        }
    }

    RHash Trim()
    {
        if (Count == 0)
            used = head = 0;
        return this;
    }

    void CopyNow(RHash from)
    {
        Small = 0;
        e = from.Count == 0 ? [] : CopyOf(from.e);
        buckets = from.Count == 0 ? null : (int[])from.buckets?.Clone();
        (bits, Count, ById) = (from.bits, from.Count, from.ById);
        (used, head) = from.Count == 0 ? (0, 0) : (from.used, from.head);
        keys++;
    }

    void Take(RHash from)
    {
        Small = from.Small;
        (e, buckets, bits, Count) = (from.e, from.buckets, from.bits, from.Count);
        (used, head, ById) = (from.used, from.head, from.ById);
        keys++;
    }

    /// <summary>Takes over the entries of another hash and how it compares keys, but not its default.</summary>
    public void CopyTable(RHash from)
    {
        if (RT.Threads)
            from = from.Copied();
        using (Hold())
        {
            if (iterating > 0)
                throw RT.Err(
                    RT.CRuntimeError,
                    OfSet ? "cannot replace set during iteration" : "can't replace hash during iteration"
                );
            if (RT.Threads)
                Take(from);
            else
                CopyNow(from);
        }
    }

    /// <summary>No subclass, default value, compare_by_identity or instance variables.</summary>
    internal bool IsOrdinary => Class == RT.CHash && Def.IsNil && DefP == null && !ById && !RT.HashVariables;

    /// <summary>A copy as with dup, but without calling initialize_copy: for keywords.</summary>
    internal RHash CopyForKeywords()
    {
        var to = new RHash();
        to.CopyTable(this);
        if (!IsOrdinary)
        {
            (to.Class, to.Def, to.DefP) = (Class.Real(), Def, DefP);
            if (RT.HashVariables)
                RT.CopySide(this, to);
        }
        return to;
    }

    /// <summary>Computes all hash codes again, after keys were changed or are to be compared differently.</summary>
    public void Rehash(bool byId)
    {
        void Check(int others)
        {
            if (others > 0)
                throw RT.Err(
                    RT.CRuntimeError,
                    (byId && !ById ? "compare_by_identity" : OfSet ? "reset" : "rehash") + " during iteration"
                );
        }
        if (RT.Threads)
            using (Hold())
            {
                bool plain = true;
                for (int i = head; i < used; i++)
                    plain &= byId || IsPlain(e[i].K);
                Check(iterating);
                if (plain)
                {
                    Take(Rehashed(this, byId));
                    return;
                }
            }
        // As in Ruby, no thread can add keys while hash methods run. They may raise, and then nothing must have changed
        BeginIteration();
        try
        {
            while (true)
            {
                int seen = Version;
                var t = Rehashed(Now, byId);
                using (Hold())
                {
                    Check(iterating - 1);
                    if (!IsAt(seen))
                        continue;
                    Take(t);
                    return;
                }
            }
        }
        finally
        {
            EndIteration();
        }
    }

    static RHash Rehashed(RHash from, bool byId)
    {
        var t = new RHash { ById = byId };
        foreach (var (k, v) in from.EntriesNow())
            t.Set(k, v);
        return t;
    }

    // ---- iteration. An index is valid between BeginIteration and EndIteration, or while nothing else can change the hash
    /// <summary>The index of the first entry after i, or -1.</summary>
    public int NextIndex(int i)
    {
        var a = e;
        int n = Math.Min(used, a.Length); // another thread may be changing them
        for (i = Math.Max(i + 1, head); i < n; i++)
            if (a[i].Next != Dead)
                return i;
        return -1;
    }

    /// <summary>The entry after i without BeginIteration. Returns false at the end, or if KeysVersion is no longer the one given.</summary>
    public bool TryNext(ref int i, int version, out Value k, out Value v)
    {
        var wait = new Patience();
        while (true)
        {
            int now = Stable(ref wait);
            var a = e;
            int next = keys == version ? NextIndex(i) : -1;
            (k, v) = (uint)next < (uint)a.Length ? (a[next].K, a[next].V) : (RT.Nil, RT.Nil);
            if (!Unchanged(now, ref wait))
                continue;
            i = next;
            return next >= 0;
        }
    }

    public Value KeyAt(int i) => At(i).K;

    public Value ValueAt(int i) => At(i).V;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public (Value K, Value V) At(int i)
    {
        if (RT.Threads)
            return AtShared(i);
        ref var x = ref e[i];
        return (x.K, x.V);
    }

    (Value K, Value V) AtShared(int i)
    {
        var wait = new Patience();
        while (true)
        {
            int now = Stable(ref wait);
            ref var x = ref e[i];
            var entry = (x.K, x.V);
            if (Unchanged(now, ref wait))
                return entry;
        }
    }

    public void SetValueAt(int i, Value v)
    {
        using (Hold())
            if (e[i].Next != Dead)
            {
                Own();
                e[i].V = v;
            }
    }

    public Value[] Keys()
    {
        var h = Now;
        var all = new Value[h.Count];
        for (int n = 0, i = h.head; i < h.used; i++)
            if (h.e[i].Next != Dead)
                all[n++] = h.e[i].K;
        return all;
    }

    public Value[] Values()
    {
        var h = Now;
        var all = new Value[h.Count];
        for (int n = 0, i = h.head; i < h.used; i++)
            if (h.e[i].Next != Dead)
                all[n++] = h.e[i].V;
        return all;
    }

    public IEnumerable<(Value K, Value V)> Items() => Now.EntriesNow();

    IEnumerable<(Value K, Value V)> EntriesNow()
    {
        for (int i = head; i < used; i++)
            if (e[i].Next != Dead)
                yield return (e[i].K, e[i].V);
    }
}

/// <summary>Keeps what is in a Hash literal with constant contents once it has run.</summary>
[method: CompiledCode]
public sealed class HashSite()
{
    internal RHash Kept;
}
