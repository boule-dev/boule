using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>Which elements of an array are meant, whatever its size will be when they are read.</summary>
readonly struct Place
{
    enum Kind
    {
        Count,
        Range,
        RangeWithoutEnd,
        Last,
    }

    readonly long a,
        b;
    readonly Kind kind;

    Place(long a, long b, Kind kind)
    {
        (this.a, this.b, this.kind) = (a, b, kind);
    }

    /// <summary>Up to n elements from i on. A negative index counts from the end.</summary>
    public static Place Count(long i, long n) => new(i, n, Kind.Count);

    /// <summary>From one index to another, where a negative one counts from the end.</summary>
    public static Place Range(long from, long to, bool withoutEnd) => new(from, to, withoutEnd ? Kind.RangeWithoutEnd : Kind.Range);

    public static Place Last(long n) => new(0, n, Kind.Last);

    /// <summary>Returns false if it starts outside.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool In(int size, out int start, out int length)
    {
        long from = a,
            n = b;
        if (kind == Kind.Last)
            from = size - Math.Min(n, size);
        else if (from < 0)
            from += size;
        if (kind is Kind.Range or Kind.RangeWithoutEnd)
            n = Math.Max(0, Math.Min(n < 0 ? n + size : n, size) - from + (kind == Kind.Range ? 1 : 0));
        bool inside = from >= 0 && from <= size && n >= 0;
        (start, length) = inside ? ((int)from, (int)Math.Min(n, size - from)) : (0, 0);
        return inside;
    }
}

/// <summary>A Ruby array. Every public member can be used by several threads at once: see <see cref="RShared"/>.</summary>
public sealed class RArray : RShared
{
    Value[] items
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Unsafe.As<Value[]>(Content);
        set => Content = value;
    }

    /// <summary>
    /// How many elements there are, or 0 if the first one is not at items[0]. Then shift has only moved the start, or unshift has left some room in
    /// front, Small is 1, and items[0] is free: start and count are there. So reading and changing an ordinary array costs nothing for it.
    /// </summary>
    int size;

    int count
    {
        get => size != 0 ? size : Where(items).Count;
        set => Lies(start, value);
    }

    int start => Where(items).Start;

    void Lies(int start, int count)
    {
        if (start == 0)
            (Small, size) = (0, count);
        else
        {
            items[0] = (long)start << 32 | (uint)count;
            (Small, size) = (1, 0);
        }
    }

    /// <summary>
    /// Where the elements are in this .NET array, which was in items. If another thread changes it, any numbers can come out, but no error, and the
    /// version has changed then.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    (int Start, int Count) Where(Value[] all) => Small == 0 || all.Length == 0 ? (0, size) : ((int)(all[0].N >> 32), (int)all[0].N);

    /// <summary>The elements themselves. Only for whoever holds the array, or if there is one thread.</summary>
    Span<Value> Live => items.AsSpan(start, count);

    void Become(Value[] all)
    {
        items = all;
        Lies(0, all.Length);
    }

    /// <summary>Makes sure that there is room for this many elements, counted from the first one.</summary>
    void Reserve(int size)
    {
        var all = items;
        var (start, count) = Where(all);
        if (size <= all.Length - start)
            return;
        // Room that shift has left in front is used again, but only if many elements can go in before the next time, however long a queue is in use.
        if (size <= all.Length && start >= Math.Max(8, count / 2))
            MoveTo(all, 0);
        else
            MoveTo(new Value[(int)Math.Min(Math.Max(Math.Max(start == 0 ? 4 : 16, size), count * 2L), Array.MaxLength)], 0);
    }

    void MoveTo(Value[] to, int at)
    {
        var from = items;
        var (first, count) = Where(from);
        Array.Copy(from, first, to, at, count);
        if (from == to) // the garbage collector must not find elements where there are none
            if (at < first)
                Array.Clear(from, Math.Max(at + count, first), Math.Min(count, first - at));
            else
                Array.Clear(from, first, Math.Min(count, at - first));
        items = to;
        Lies(at, count);
    }

    /// <summary>Makes sure that there is room for this many elements in front of the first one.</summary>
    void ReserveInFront(int n)
    {
        if (n <= start)
            return;
        int size = checked(count + n);
        int free = items.Length - size;
        // Half of what is free stays behind the elements, for push. If too little is free, a larger array. Either way it takes many more elements
        // until the next move, even if a program adds some at both ends in turn.
        if (free > size / 4)
            MoveTo(items, n + free / 2);
        else
        {
            int front = (int)Math.Min(Math.Max(4, size / 2), (long)Array.MaxLength - size);
            MoveTo(new Value[size + front], n + front);
        }
    }

    /// <summary>Takes over the .NET array.</summary>
    public RArray(Value[] all)
        : base(RT.CArray)
    {
        items = all;
        size = all.Length;
    }

    public RArray()
        : this([]) { }

    public int Count
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            int n = size; // once: another thread can change it
            return n != 0 ? n : CountElsewhere();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    int CountElsewhere()
    {
        if (!RT.Threads)
            return count;
        var wait = new Patience();
        while (true)
        {
            int now = Stable(ref wait);
            int n = count;
            if (Unchanged(now, ref wait))
                return n;
        }
    }

    /// <summary>Its contents belong to another one now.</summary>
    protected override void Forget() => Become([]);

    // ---- reading
    /// <summary>The element, or nil if there is none. A negative index counts from the end.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value Get(long i)
    {
        if (RT.Threads)
            return GetShared(i);
        var all = items;
        if ((ulong)i < (ulong)size && (ulong)i < (ulong)all.Length)
            return all[i];
        if (i < 0 && i + size >= 0)
            return all[i + size];
        return Small != 0 ? GetElsewhere(i) : RT.Nil;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    Value GetElsewhere(long i)
    {
        if (i < 0)
            i += count;
        return (ulong)i < (ulong)count ? items[start + i] : RT.Nil;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    Value GetShared(long i)
    {
        // like TryGetShared, but faster if no other thread is changing the array
        if (IsStable(out int now))
        {
            var all = items;
            var (first, n) = Where(all);
            long at = i < 0 ? i + n : i;
            bool has = (ulong)at < (ulong)n;
            at += first; // what is read here can belong to different moments, but then the version has changed
            var v = has && (ulong)at < (ulong)all.Length ? all[at] : RT.Nil;
            if (Unchanged(now))
                return v;
        }
        TryGetShared(i, out var later);
        return later;
    }

    /// <summary>For loops: unlike a comparison with Count before Get, this cannot be wrong when another thread removes elements.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGet(int i, out Value v)
    {
        // A call with "out v" would keep v in memory, which makes loops several times slower.
        // The less code there is after the first case, the better .NET keeps the fields in registers.
        if (!RT.Threads)
        {
            var all = items;
            if ((uint)i < (uint)size && (uint)i < (uint)all.Length)
            {
                v = all[i];
                return true;
            }
        }
        v = Next(i);
        if (v.O != Absent.O)
            return true;
        v = RT.Nil;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    Value Next(int i)
    {
        if (!RT.Threads)
            return (uint)i < (uint)count ? items[start + i] : Absent;
        var v = GetShared(i);
        return v.IsNil ? GetOrAbsent(i) : v;
    }

    /// <summary>What prelude.rb and TryGet see instead of an element that does not exist.</summary>
    internal static readonly Value Absent = new RBasic();

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal Value GetOrAbsent(long i) => TryGetShared(i, out var v) ? v : Absent;

    [MethodImpl(MethodImplOptions.NoInlining)]
    bool TryGetShared(long i, out Value v)
    {
        var wait = new Patience();
        while (true)
        {
            int now = Stable(ref wait);
            var all = items;
            var (first, n) = Where(all);
            long at = i < 0 ? i + n : i;
            bool has = (ulong)at < (ulong)n;
            at += first;
            has &= (ulong)at < (ulong)all.Length;
            v = has ? all[at] : RT.Nil;
            if (Unchanged(now, ref wait))
                return has;
        }
    }

    /// <summary>All elements, as a copy.</summary>
    public Value[] ToArray() => Part(0, int.MaxValue);

    /// <summary>This array, or a copy that no other thread can change.</summary>
    internal RArray Settled => RT.Threads ? new(ToArray()) : this;

    /// <summary>
    /// Up to n elements from i on, as a copy; null if i is outside of the array. A negative index counts from the end.
    /// </summary>
    public Value[] Part(long i, long n) => Part(Place.Count(i, n));

    /// <summary>These elements, as a copy; null if the place is outside of the array.</summary>
    internal Value[] Part(Place at)
    {
        if (!RT.Threads)
            return PartNow(items, start, count, at);
        var wait = new Patience();
        for (int tries = 0; tries < 4; tries++)
        {
            int now = Stable(ref wait);
            var all = items;
            var (first, count) = Where(all);
            if (!Unchanged(now))
                continue;
            var part = PartNow(all, first, count, at);
            if (Unchanged(now, ref wait))
                return part;
        }
        wait.Done(this);
        using (Hold())
            return PartNow(items, start, count, at);
    }

    static Value[] PartNow(Value[] all, int first, int size, Place at)
    {
        if (!at.In(size, out int start, out int length))
            return null;
        start += first;
        if (length is 0 or > 8)
            return all.AsSpan(start, length).ToArray();
        var part = new Value[length]; // ToArray takes over 100 ns, however little there is to copy
        for (int i = 0; i < part.Length; i++)
            part[i] = all[start + i];
        return part;
    }

    /// <summary>The first two elements, or nil.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal (Value, Value) Pair()
    {
        var wait = new Patience();
        while (true)
        {
            int now = Stable(ref wait);
            var all = items;
            var (first, count) = Where(all);
            int n = first < 0 ? 0 : Math.Min(count, all.Length - first);
            var x = n > 0 ? all[first] : RT.Nil;
            var y = n > 1 ? all[first + 1] : RT.Nil;
            if (Unchanged(now, ref wait))
                return (x, y);
        }
    }

    /// <summary>The elements at these places; null if there is no longer one at each.</summary>
    internal Value[] Pick(ReadOnlySpan<Value> places)
    {
        var picked = new Value[places.Length];
        var wait = new Patience();
        while (true)
        {
            int now = Stable(ref wait);
            var all = items;
            var (first, count) = Where(all);
            int n = first < 0 ? 0 : Math.Max(0, Math.Min(count, all.Length - first));
            bool has = true;
            for (int i = 0; i < places.Length; i++)
                if ((ulong)places[i].N < (ulong)n)
                    picked[i] = all[first + places[i].N];
                else
                    has = false;
            if (Unchanged(now, ref wait))
                return has ? picked : null;
        }
    }

    /// <summary>All elements to read right away: before anything can change this array, unless that is another thread.</summary>
    public ReadOnlySpan<Value> Now
    {
        get
        {
            // a copy even if it is frozen, because a change may have begun just before
            return RT.Threads ? ToArray() : Live;
        }
    }

    // ---- changing one element
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push(Value v)
    {
        if (RT.Threads)
            PushShared(v);
        else if (!TryAppend(v))
            Grow(v);
    }

    /// <summary>Returns false if there is no room.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool TryAppend(Value v)
    {
        var all = items;
        int end = size;
        if (end == 0 && Small != 0)
            return TryAppendElsewhere(v);
        if ((uint)end >= (uint)all.Length)
            return false;
        all[end] = v;
        size = end + 1;
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    bool TryAppendElsewhere(Value v)
    {
        var (start, count) = Where(items);
        if (start + count >= items.Length)
            return false;
        items[start + count] = v;
        Lies(start, count + 1);
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void PushShared(Value v)
    {
        if (TryHold(out int next)) // like the code below, but faster
        {
            bool fits = TryAppend(v);
            Release(next);
            if (fits)
                return;
        }
        using (Hold())
            if (!TryAppend(v))
                Grow(v);
    }

    /// <summary>Push that returns the index.</summary>
    internal int Add(Value v)
    {
        using (Hold())
        {
            if (!TryAppend(v))
                Grow(v);
            return count - 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void Grow(Value v)
    {
        Reserve(checked(count + 1));
        items[start + count++] = v;
    }

    /// <summary>Puts nil into the gap if there is one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(long i, Value v)
    {
        if (!RT.Threads && (ulong)i < (ulong)size)
            items[i] = v;
        else
            SetShared(i, v);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void SetShared(long i, Value v)
    {
        if (!RT.Threads)
        {
            var (first, n) = Where(items);
            if ((ulong)i < (ulong)n)
            {
                items[first + i] = v;
                return;
            }
            if (i == n && TryAppend(v))
                return;
        }
        if (TryHold(out int next)) // like the code below, but faster
        {
            bool inside = (ulong)i < (ulong)count;
            if (inside)
                items[start + i] = v;
            Release(next);
            if (inside)
                return;
        }
        using (Hold())
            if ((ulong)i < (ulong)count)
                items[start + i] = v;
            else
                SetOutside(i, v);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void SetOutside(long i, Value v)
    {
        if (i < 0)
        {
            i += count;
            if (i < 0)
                throw RT.Err(RT.CIndexError, $"index {i - count} too small for array; minimum: -{count}");
        }
        if (i >= count)
        {
            int size = checked((int)i + 1);
            Reserve(size);
            items.AsSpan(start + count, size - 1 - count).Fill(RT.Nil);
            count = size;
        }
        items[start + i] = v;
    }

    /// <summary>Returns false if there is no such element.</summary>
    public bool TrySet(int i, Value v)
    {
        using (Hold())
        {
            if ((uint)i >= (uint)count)
                return false;
            items[start + i] = v;
            return true;
        }
    }

    /// <summary>Returns false if the array no longer has this many elements.</summary>
    public bool TrySwap(int i, int j, int expected)
    {
        using (Hold())
        {
            if (count != expected)
                return false;
            (items[start + i], items[start + j]) = (items[start + j], items[start + i]);
            return true;
        }
    }

    public bool TryPop(out Value v)
    {
        using (Hold())
        {
            var all = items;
            if (size > 0)
            {
                ref var end = ref all[size - 1];
                v = end;
                end = default;
                size--;
                return true;
            }
            var (start, count) = Where(all);
            if (count == 0)
            {
                v = RT.Nil;
                return false;
            }
            ref var last = ref all[start + count - 1];
            v = last;
            last = default;
            Lies(start, count - 1);
            return true;
        }
    }

    // ---- changing more
    public void Push(ReadOnlySpan<Value> more)
    {
        using (Hold())
        {
            int size = checked(count + more.Length);
            Reserve(size);
            var to = items.AsSpan(start + count, more.Length);
            if (more.Length > 8)
                more.CopyTo(to);
            else // CopyTo takes over 100 ns, however little there is to copy
                for (int i = 0; i < more.Length; i++)
                    to[i] = more[i];
            count = size;
        }
    }

    /// <summary>Removes up to n elements at i, and returns them; null if i is outside of the array.</summary>
    public Value[] Cut(long i, long n) => Cut(Place.Count(i, n));

    internal Value[] Cut(Place at)
    {
        using (Hold())
        {
            if (!at.In(count, out int from, out int length))
                return null;
            var part = PartNow(items, start, count, at);
            if (length > 0)
                SpliceNow(from, length, []);
            return part;
        }
    }

    /// <summary>Returns false if there is no such element. A negative index counts from the end.</summary>
    public bool TryRemoveAt(long i, out Value v)
    {
        using (Hold())
        {
            if (i < 0)
                i += count;
            if ((ulong)i >= (ulong)count)
            {
                v = RT.Nil;
                return false;
            }
            v = items[start + i];
            SpliceNow(i, 1, []);
            return true;
        }
    }

    /// <summary>Removes element i if it is still this one.</summary>
    public bool RemoveIf(int i, Value v)
    {
        using (Hold())
        {
            if ((uint)i >= (uint)count || items[start + i].O != v.O || items[start + i].N != v.N)
                return false;
            SpliceNow(i, 1, []);
            return true;
        }
    }

    /// <summary>Replaces n elements at i. Puts nil into the gap if there is one.</summary>
    public void Splice(long i, long n, Value[] by)
    {
        using (Hold())
        {
            if (i < -count)
                throw RT.Err(RT.CIndexError, $"index {i} too small for array; minimum: -{count}");
            SpliceNow(i < 0 ? i + count : i, n, by);
        }
    }

    /// <summary>For a range as index: a negative end counts from the end. Returns false if from is too small.</summary>
    public bool TrySpliceRange(long from, long to, bool withoutLast, Value[] by)
    {
        using (Hold())
        {
            if (from < 0)
                from += count;
            if (from < 0)
                return false;
            if (to < 0)
                to += count;
            SpliceNow(from, Math.Max(0, to - from + (withoutLast ? 0 : 1)), by);
            return true;
        }
    }

    /// <summary>Returns false if that would leave a gap.</summary>
    internal bool TryInsert(int i, Value v)
    {
        using (Hold())
        {
            if ((uint)i > (uint)count)
                return false;
            SpliceNow(i, 0, [v]);
            return true;
        }
    }

    /// <summary>Array#insert, where -1 is after the last element.</summary>
    public void Insert(long i, Value[] more)
    {
        using (Hold())
        {
            if (i < -count - 1)
                throw RT.Err(RT.CIndexError, $"index {i} too small for array; minimum: -{count + 1}");
            SpliceNow(i < 0 ? i + count + 1 : i, 0, more);
        }
    }

    void SpliceNow(long at, long n, Value[] v)
    {
        if (at >= RT.MaxArray || at + v.Length > int.MaxValue / 8)
            throw RT.Err(RT.CIndexError, $"index {at} too big");
        if (at >= count)
        {
            int all = (int)at + v.Length;
            Reserve(all);
            items.AsSpan(start + count, (int)at - count).Fill(RT.Nil);
            v.CopyTo(items, start + at);
            count = all;
            return;
        }
        n = Math.Min(n, count - at);
        if (at == 0 && (v.Length == 0 || n == 0))
        {
            // shift and unshift: nothing behind it moves
            if (n > 0)
            {
                var (start, count) = Where(items);
                Array.Clear(items, start, (int)n);
                count -= (int)n;
                Lies(count == 0 ? 0 : start + (int)n, count);
            }
            else
            {
                ReserveInFront(v.Length);
                var (start, count) = Where(items);
                start -= v.Length;
                Lies(start, count + v.Length); // first, because it can write to items[0]
                v.CopyTo(items, start);
            }
            return;
        }
        int size = (int)(count - n + v.Length);
        Reserve(size);
        int first = start + (int)at;
        Array.Copy(items, first + n, items, first + v.Length, count - at - n);
        v.CopyTo(items, first);
        if (size < count)
            Array.Clear(items, start + size, count - size);
        count = size;
    }

    /// <summary>Sets the elements from one index up to before another. The array grows if necessary.</summary>
    public void Fill(int from, int to, Value v)
    {
        using (Hold())
        {
            if (from >= to)
                return;
            SetOutside(to - 1, v);
            Live[from..to].Fill(v);
        }
    }

    public void Reverse()
    {
        using (Hold())
            Live.Reverse();
    }

    // ---- changing everything
    /// <summary>Takes over the .NET array.</summary>
    public void Replace(Value[] all)
    {
        using (Hold())
            Become(all);
    }

    /// <summary>Replace, unless another thread has changed the array since it had this Version.</summary>
    internal bool TryReplace(Value[] all, int seen)
    {
        using (Hold())
        {
            if (!IsAt(seen))
                return false;
            Become(all);
            return true;
        }
    }

    /// <summary>
    /// Replaces all elements by what a function makes of a copy of them, or none if it returns null. If they are plain, no other thread
    /// can add or remove some in the meantime, as in Ruby. Otherwise the function may run Ruby code, and runs again if another thread
    /// was faster.
    /// </summary>
    /// <param name="alwaysPlain">The function does not even look at the elements.</param>
    internal bool Update(Func<Value[], Value[]> change, bool alwaysPlain = false)
    {
        using (Hold())
        {
            bool plain = true;
            if (!alwaysPlain)
                foreach (ref var v in Live)
                    plain &= IsPlain(v);
            if (plain)
            {
                if (change(Live.ToArray()) is not { } all)
                    return false;
                Become(all);
                return true;
            }
        }
        for (int tries = 0; ; tries++)
        {
            int seen = Version;
            if (change(ToArray()) is not { } all)
                return false;
            if (TryReplace(all, seen))
                return true;
            if (tries == 10)
            {
                Replace(all);
                return true;
            }
        }
    }

    /// <summary>
    /// Removes the elements equal to a plain value. Returns null if that needs Ruby code or raises an error, and nothing has changed then.
    /// </summary>
    internal bool? RemovePlain(Value v, out Value last)
    {
        using (Hold())
        {
            last = RT.Nil;
            if (Frozen || RT.OwnEq)
                return null;
            var all = Live;
            int n = -1;
            for (int i = 0; i < all.Length; i++)
                if (!IsPlain(all[i]))
                    return null;
                else if (n < 0 && RT.IsElement(all[i], v))
                    n = i;
            if (n < 0)
                return false;
            for (int i = n; i < all.Length; i++)
            {
                var x = all[i];
                if (RT.IsElement(x, v))
                    last = x;
                else
                    all[n++] = x;
            }
            all[n..].Clear();
            count = n;
            return true;
        }
    }
}
