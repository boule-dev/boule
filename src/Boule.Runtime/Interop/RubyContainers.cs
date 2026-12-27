using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace Boule.Runtime;

/// <summary>What .NET code sees of a Ruby Array or Hash. Handed back to Ruby, it is the original again.</summary>
interface IRubyContainer
{
    RBasic Source { get; }
}

static class RubyContainer
{
    static readonly ConcurrentDictionary<Type, Func<RBasic, object>> makers = new();

    /// <summary>A view of an Array as IList&lt;T&gt; and of a Hash as IDictionary&lt;K, V&gt;.</summary>
    public static object View(RArray a, Type item) =>
        makers.GetOrAdd(item, static t => Maker(nameof(List), t))(a);

    public static object View(RHash h, Type key, Type value) =>
        makers.GetOrAdd(typeof(KeyValuePair<,>).MakeGenericType(key, value), (_, of) => Maker(nameof(Dictionary), of), new[] { key, value })(h);

    static Func<RBasic, object> Maker(string method, params Type[] of) =>
        typeof(RubyContainer)
            .GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            .MakeGenericMethod(of)
            .CreateDelegate<Func<RBasic, object>>();

    static object List<T>(RBasic a)
    {
        ThreadObj.Foreign = true;
        return new RubyList<T>((RArray)a);
    }

    static object Dictionary<K, V>(RBasic h)
    {
        ThreadObj.Foreign = true;
        return new RubyDictionary<K, V>((RHash)h);
    }

    /// <summary>Converts an element when .NET reads it.</summary>
    public static T To<T>(Value v) =>
        RT.TryToNet(v, typeof(T), out var o) >= 0
            ? (T)o
            : throw new InvalidCastException(
                $"the Ruby collection contains {(v.IsNil ? "nil" : "a Ruby " + RT.ClassOf(v).Real().Label)}, which is not a {typeof(T)}"
            );

    /// <summary>For the untyped interfaces.</summary>
    public static T Cast<T>(object x) =>
        x is T t ? t
        : x == null && default(T) == null ? default
        : throw new ArgumentException($"{x?.GetType().ToString() ?? "null"} is not a {typeof(T)}");

    public static NotSupportedException Frozen() => new("The Ruby collection is frozen.");
}

/// <summary>A Ruby Array as a .NET list. Nothing is copied: each side sees what the other changes.</summary>
[DebuggerDisplay("Count = {Count}")]
sealed class RubyList<T>(RArray a) : IList<T>, IReadOnlyList<T>, IList, IRubyContainer
{
    public RBasic Source => a;
    public int Count => a.L;
    public bool IsReadOnly => a.Frozen;
    public bool IsFixedSize => a.Frozen;
    public bool IsSynchronized => false;
    public object SyncRoot => a;

    public T this[int i]
    {
        get => (uint)i < (uint)a.L ? RubyContainer.To<T>(a.A[i]) : throw Range(i);
        set
        {
            Change();
            if ((uint)i >= (uint)a.L)
                throw Range(i);
            a.A[i] = RT.ToRuby(value);
        }
    }

    static ArgumentOutOfRangeException Range(int index) => new(nameof(index), index, null);

    void Change()
    {
        if (a.Frozen)
            throw RubyContainer.Frozen();
    }

    public void Add(T x)
    {
        Change();
        a.Push(RT.ToRuby(x));
    }

    public void Insert(int index, T x)
    {
        Change();
        if ((uint)index > (uint)a.L)
            throw Range(index);
        RT.SpliceArray(a, index, 0, [RT.ToRuby(x)]);
    }

    public void RemoveAt(int index)
    {
        Change();
        if ((uint)index >= (uint)a.L)
            throw Range(index);
        RT.SpliceArray(a, index, 1, []);
    }

    public bool Remove(T x)
    {
        Change();
        int i = IndexOf(x);
        if (i >= 0)
            RemoveAt(i);
        return i >= 0;
    }

    public void Clear()
    {
        Change();
        RT.SetAll(a, []);
    }

    public int IndexOf(T x)
    {
        for (int i = 0; i < a.L; i++)
            if (EqualityComparer<T>.Default.Equals(this[i], x))
                return i;
        return -1;
    }

    public bool Contains(T x) => IndexOf(x) >= 0;

    public void CopyTo(T[] to, int at)
    {
        for (int i = 0; i < a.L; i++)
            to[at + i] = this[i];
    }

    public IEnumerator<T> GetEnumerator()
    {
        for (int i = 0; i < a.L; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    object IList.this[int i]
    {
        get => this[i];
        set => this[i] = RubyContainer.Cast<T>(value);
    }

    int IList.Add(object x)
    {
        Add(RubyContainer.Cast<T>(x));
        return a.L - 1;
    }

    void IList.Insert(int i, object x) => Insert(i, RubyContainer.Cast<T>(x));

    void IList.Remove(object x)
    {
        if (x is T t)
            Remove(t);
    }

    int IList.IndexOf(object x) => x is T or null && (x != null || default(T) == null) ? IndexOf((T)x) : -1;

    bool IList.Contains(object x) => ((IList)this).IndexOf(x) >= 0;

    void ICollection.CopyTo(Array to, int at)
    {
        for (int i = 0; i < a.L; i++)
            to.SetValue(this[i], at + i);
    }

    public override bool Equals(object other) => other is IRubyContainer c && c.Source == a;

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(a);
}

/// <summary>
/// A Ruby Hash as a .NET dictionary, not copied. A string also finds a Symbol key of that name; keys .NET adds are Strings.
/// </summary>
[DebuggerDisplay("Count = {Count}")]
sealed class RubyDictionary<K, V>(RHash h)
    : IDictionary<K, V>,
        IReadOnlyDictionary<K, V>,
        IDictionary,
        IRubyContainer
{
    public RBasic Source => h;
    public int Count => h.Count;
    public bool IsReadOnly => h.Frozen;
    public bool IsFixedSize => h.Frozen;
    public bool IsSynchronized => false;
    public object SyncRoot => h;

    // keys may be Ruby objects with their own hash and eql?
    int Find(K key, out Value k)
    {
        ArgumentNullException.ThrowIfNull(key);
        k = RT.ToRuby(key);
        int i =
            k.O is null or RString or RSymbol
                ? h.IndexOf(k)
                : (int)HostCall.Run((h, k), static x => (long)x.h.IndexOf(x.k)).N;
        if (i < 0 && k.O is RString s && RSymbol.Known(s.ToString()) is { } y)
            i = h.IndexOf(y);
        return i;
    }

    void Change()
    {
        if (h.Frozen)
            throw RubyContainer.Frozen();
    }

    public V this[K key]
    {
        get =>
            TryGetValue(key, out var v)
                ? v
                : throw new KeyNotFoundException($"The given key '{key}' was not present in the Ruby Hash.");
        set
        {
            Change();
            int i = Find(key, out var k);
            if (i >= 0)
                h.ValueAt(i) = RT.ToRuby(value);
            else
                // raises while Ruby iterates over it
                HostCall.Run((h, k, v: RT.ToRuby(value)), static x =>
                {
                    x.h.Set(x.k, x.v);
                    return RT.Nil;
                });
        }
    }

    public bool TryGetValue(K key, out V value)
    {
        int i = Find(key, out _);
        value = i >= 0 ? RubyContainer.To<V>(h.ValueAt(i)) : default;
        return i >= 0;
    }

    public bool ContainsKey(K key) => Find(key, out _) >= 0;

    public void Add(K key, V value)
    {
        Change();
        if (ContainsKey(key))
            throw new ArgumentException($"An item with the same key has already been added. Key: {key}");
        this[key] = value;
    }

    public bool Remove(K key)
    {
        Change();
        int i = Find(key, out _);
        if (i >= 0)
            h.DelAt(i);
        return i >= 0;
    }

    public void Clear()
    {
        Change();
        h.Clear();
    }

    public IEnumerator<KeyValuePair<K, V>> GetEnumerator()
    {
        int version = h.Version;
        for (int i = -1; (i = h.NextIndex(i)) >= 0; )
        {
            yield return new(RubyContainer.To<K>(h.KeyAt(i)), RubyContainer.To<V>(h.ValueAt(i)));
            if (version != h.Version)
                throw new InvalidOperationException(
                    "The Ruby Hash was modified; enumeration operation may not execute."
                );
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The keys at this moment.</summary>
    public ICollection<K> Keys => Array.AsReadOnly(this.Select(x => x.Key).ToArray());

    /// <summary>The values at this moment.</summary>
    public ICollection<V> Values => Array.AsReadOnly(this.Select(x => x.Value).ToArray());

    IEnumerable<K> IReadOnlyDictionary<K, V>.Keys => Keys;
    IEnumerable<V> IReadOnlyDictionary<K, V>.Values => Values;

    void ICollection<KeyValuePair<K, V>>.Add(KeyValuePair<K, V> x) => Add(x.Key, x.Value);

    public bool Contains(KeyValuePair<K, V> x) =>
        TryGetValue(x.Key, out var v) && EqualityComparer<V>.Default.Equals(v, x.Value);

    bool ICollection<KeyValuePair<K, V>>.Remove(KeyValuePair<K, V> x) => Contains(x) && Remove(x.Key);

    public void CopyTo(KeyValuePair<K, V>[] to, int at)
    {
        foreach (var x in this)
            to[at++] = x;
    }

    object IDictionary.this[object key]
    {
        get => key is K k && TryGetValue(k, out var v) ? v : null;
        set => this[RubyContainer.Cast<K>(key)] = RubyContainer.Cast<V>(value);
    }

    ICollection IDictionary.Keys => (ICollection)Keys;
    ICollection IDictionary.Values => (ICollection)Values;

    void IDictionary.Add(object key, object value) =>
        Add(RubyContainer.Cast<K>(key), RubyContainer.Cast<V>(value));

    bool IDictionary.Contains(object key) => key is K k && ContainsKey(k);

    void IDictionary.Remove(object key)
    {
        if (key is K k)
            Remove(k);
    }

    IDictionaryEnumerator IDictionary.GetEnumerator() =>
        ((IDictionary)new UntypedDictionary<K, V>(this)).GetEnumerator();

    void ICollection.CopyTo(Array to, int at)
    {
        foreach (var x in this)
            to.SetValue(x, at++);
    }

    public override bool Equals(object other) => other is IRubyContainer c && c.Source == h;

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(h);
}
