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

    int count;

    void Grow(int capacity)
    {
        var all = items;
        Array.Resize(ref all, capacity);
        items = all;
    }

    /// <summary>Takes over the .NET array.</summary>
    public RArray(Value[] all)
        : base(RT.CArray)
    {
        items = all;
        count = all.Length;
    }

    public RArray()
        : this([]) { }

    public int Count => count;

    /// <summary>Its contents belong to another one now.</summary>
    protected override void Forget() => (items, count) = ([], 0);

    // ---- reading
    /// <summary>The element, or nil if there is none. A negative index counts from the end.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value Get(long i)
    {
        if (RT.Threads)
            return GetShared(i);
        var all = items;
        if ((ulong)i < (ulong)count && (ulong)i < (ulong)all.Length)
            return all[i];
        return i < 0 && i + count >= 0 ? all[i + count] : RT.Nil;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    Value GetShared(long i)
    {
        // like TryGetShared, but faster if no other thread is changing the array
        if (IsStable(out int now))
        {
            var all = items;
            int n = count;
            long at = i < 0 ? i + n : i;
            var v = (ulong)at < (ulong)n && (ulong)at < (ulong)all.Length ? all[at] : RT.Nil;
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
        if (RT.Threads)
        {
            v = GetShared(i);
            if (!v.IsNil)
                return true;
            v = GetOrAbsent(i);
            if (v.O != Absent.O)
                return true;
            v = RT.Nil;
            return false;
        }
        var all = items;
        if ((uint)i < (uint)count && (uint)i < (uint)all.Length)
        {
            v = all[i];
            return true;
        }
        v = RT.Nil;
        return false;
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
            int n = count;
            long at = i < 0 ? i + n : i;
            bool has = (ulong)at < (ulong)n && (ulong)at < (ulong)all.Length;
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
            return PartNow(items, count, at);
        var wait = new Patience();
        for (int tries = 0; tries < 4; tries++)
        {
            int now = Stable(ref wait);
            var all = items;
            int size = count;
            if (!Unchanged(now))
                continue;
            var part = PartNow(all, size, at);
            if (Unchanged(now, ref wait))
                return part;
        }
        wait.Done(this);
        using (Hold())
            return PartNow(items, count, at);
    }

    static Value[] PartNow(Value[] all, int size, Place at)
    {
        if (!at.In(size, out int start, out int length))
            return null;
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
            int n = Math.Min(count, all.Length);
            var x = n > 0 ? all[0] : RT.Nil;
            var y = n > 1 ? all[1] : RT.Nil;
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
            int n = Math.Min(count, all.Length);
            bool has = true;
            for (int i = 0; i < places.Length; i++)
                if ((ulong)places[i].N < (ulong)n)
                    picked[i] = all[places[i].N];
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
            return RT.Threads ? ToArray() : items.AsSpan(0, count);
        }
    }

    // ---- changing one element
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push(Value v)
    {
        if (RT.Threads)
            PushShared(v);
        else if (count < items.Length)
            items[count++] = v;
        else
            Grow(v);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void PushShared(Value v)
    {
        if (TryHold(out int next)) // like the code below, but faster
        {
            bool fits = count < items.Length;
            if (fits)
                items[count++] = v;
            Release(next);
            if (fits)
                return;
        }
        using (Hold())
            if (count < items.Length)
                items[count++] = v;
            else
                Grow(v);
    }

    /// <summary>Push that returns the index.</summary>
    internal int Add(Value v)
    {
        using (Hold())
        {
            if (count < items.Length)
                items[count++] = v;
            else
                Grow(v);
            return count - 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void Grow(Value v)
    {
        Grow(Math.Max(4, count * 2));
        items[count++] = v;
    }

    /// <summary>Puts nil into the gap if there is one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(long i, Value v)
    {
        if (!RT.Threads && (ulong)i < (ulong)count)
            items[i] = v;
        else
            SetShared(i, v);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void SetShared(long i, Value v)
    {
        if (TryHold(out int next)) // like the code below, but faster
        {
            bool inside = (ulong)i < (ulong)count && (ulong)i < (ulong)items.Length;
            if (inside)
                items[i] = v;
            Release(next);
            if (inside)
                return;
        }
        using (Hold())
            if ((ulong)i < (ulong)count)
                items[i] = v;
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
            if (i >= items.Length)
                Grow((int)Math.Max(i + 1, count * 2));
            items.AsSpan(count, (int)i - count).Fill(RT.Nil);
            count = (int)i + 1;
        }
        items[i] = v;
    }

    /// <summary>Returns false if there is no such element.</summary>
    public bool TrySet(int i, Value v)
    {
        using (Hold())
        {
            if ((uint)i >= (uint)count)
                return false;
            items[i] = v;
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
            (items[i], items[j]) = (items[j], items[i]);
            return true;
        }
    }

    public bool TryPop(out Value v)
    {
        using (Hold())
        {
            if (count == 0)
            {
                v = RT.Nil;
                return false;
            }
            v = items[--count];
            items[count] = default;
            return true;
        }
    }

    // ---- changing more
    public void Push(ReadOnlySpan<Value> more)
    {
        using (Hold())
        {
            int size = checked(count + more.Length);
            if (size > items.Length)
                Grow((int)Math.Min(Math.Max(Math.Max(4, size), count * 2L), Array.MaxLength));
            var to = items.AsSpan(count, more.Length);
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
            if (!at.In(count, out int start, out int length))
                return null;
            var part = PartNow(items, count, at);
            if (length > 0)
                SpliceNow(start, length, []);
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
            v = items[i];
            SpliceNow(i, 1, []);
            return true;
        }
    }

    /// <summary>Removes element i if it is still this one.</summary>
    public bool RemoveIf(int i, Value v)
    {
        using (Hold())
        {
            if ((uint)i >= (uint)count || items[i].O != v.O || items[i].N != v.N)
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
            var all = new Value[at + v.Length];
            items.AsSpan(0, count).CopyTo(all);
            all.AsSpan(count, (int)at - count).Fill(RT.Nil);
            v.CopyTo(all, at);
            (items, count) = (all, all.Length);
            return;
        }
        n = Math.Min(n, count - at);
        int size = (int)(count - n + v.Length);
        var to = size <= items.Length ? items : new Value[Math.Max(size, count * 2)];
        if (to != items)
            Array.Copy(items, to, at);
        Array.Copy(items, at + n, to, at + v.Length, count - at - n);
        v.CopyTo(to, at);
        if (size < count)
            Array.Clear(to, size, count - size);
        (items, count) = (to, size);
    }

    /// <summary>Sets the elements from one index up to before another. The array grows if necessary.</summary>
    public void Fill(int from, int to, Value v)
    {
        using (Hold())
        {
            if (from >= to)
                return;
            SetOutside(to - 1, v);
            items.AsSpan(from, to - from).Fill(v);
        }
    }

    public void Reverse()
    {
        using (Hold())
            items.AsSpan(0, count).Reverse();
    }

    // ---- changing everything
    /// <summary>Takes over the .NET array.</summary>
    public void Replace(Value[] all)
    {
        using (Hold())
            (items, count) = (all, all.Length);
    }

    /// <summary>Replace, unless another thread has changed the array since it had this Version.</summary>
    internal bool TryReplace(Value[] all, int seen)
    {
        using (Hold())
        {
            if (!IsAt(seen))
                return false;
            (items, count) = (all, all.Length);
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
                foreach (ref var v in items.AsSpan(0, count))
                    plain &= IsPlain(v);
            if (plain)
            {
                if (change(items.AsSpan(0, count).ToArray()) is not { } all)
                    return false;
                (items, count) = (all, all.Length);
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
            int n = -1;
            for (int i = 0; i < count; i++)
                if (!IsPlain(items[i]))
                    return null;
                else if (n < 0 && RT.IsElement(items[i], v))
                    n = i;
            if (n < 0)
                return false;
            for (int i = n; i < count; i++)
            {
                var x = items[i];
                if (RT.IsElement(x, v))
                    last = x;
                else
                    items[n++] = x;
            }
            Array.Clear(items, n, count - n);
            count = n;
            return true;
        }
    }
}
