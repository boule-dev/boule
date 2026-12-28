using System.Collections;
using System.Collections.Concurrent;

namespace Boule.Runtime;

/// <summary>
/// The methods or constants of a class, in the order they were defined. Threads may define and look up at the same time;
/// looking up takes no lock. Locking the table keeps others from changing it, which makes several steps one.
/// </summary>
public sealed class MemberTable<T> : IEnumerable<KeyValuePair<string, T>>
{
    // there are many tables and most stay small
    readonly ConcurrentDictionary<string, Member> all = new(1, 5);
    int next;

    /// <summary>Not a tuple, for which .NET has no precompiled code: every program would wait for that at its start.</summary>
    readonly struct Member(int order, T value)
    {
        public readonly int Order = order;
        public readonly T Value = value;
    }

    bool isSealed;
    Dictionary<string, T> original; // what there was when it was sealed; null while that has not changed

    /// <summary>Remembers the members of this moment for Original.</summary>
    internal void Seal() => isSealed = true;

    internal bool Original(string name, out T value)
    {
        bool found = TryGetValue(name, out value);
        // looked at last, because another thread may change the member at this moment
        return Volatile.Read(ref original) is { } o ? o.TryGetValue(name, out value) : found;
    }

    internal bool Changed => original != null;

    public bool IsEmpty => all.IsEmpty;

    /// <summary>Whether Boule comes with these members, unless they were changed.</summary>
    internal bool IsSealed => isSealed;

    void Changing()
    {
        if (isSealed && original == null)
            Volatile.Write(ref original, all.ToDictionary(m => m.Key, m => m.Value.Value));
    }

    /// <summary>Puts the loaded form of a member in the place of the member.</summary>
    internal void Loaded(string name, T value)
    {
        lock (this)
            all[name] = new(all[name].Order, value);
    }

    /// <summary>The same, unless the member has changed since then.</summary>
    internal void Loaded(string name, T value, T instead)
    {
        lock (this)
            if (all.TryGetValue(name, out var now) && ReferenceEquals(now.Value, instead))
                all[name] = new(now.Order, value);
    }

    public T this[string name]
    {
        get => all[name].Value;
        set
        {
            lock (this)
            {
                Changing();
                all[name] = new(all.TryGetValue(name, out var old) ? old.Order : next++, value);
            }
        }
    }

    public bool TryGetValue(string name, out T value)
    {
        bool found = all.TryGetValue(name, out var member);
        value = member.Value;
        return found;
    }

    public T GetValueOrDefault(string name) => TryGetValue(name, out var value) ? value : default;

    public bool ContainsKey(string name) => all.ContainsKey(name);

    public bool TryAdd(string name, T value)
    {
        lock (this)
        {
            Changing();
            return all.TryAdd(name, new(next++, value));
        }
    }

    /// <summary>Changes a member unless there is none.</summary>
    public bool TryReplace(string name, T value)
    {
        if (!all.ContainsKey(name))
            return false;
        lock (this)
        {
            if (!all.TryGetValue(name, out var old))
                return false;
            Changing();
            all[name] = new(old.Order, value);
            return true;
        }
    }

    public bool Remove(string name) => Remove(name, out _);

    public bool Remove(string name, out T value)
    {
        lock (this)
        {
            Changing();
            bool found = all.TryRemove(name, out var member);
            value = member.Value;
            return found;
        }
    }

    /// <summary>What there was at the time of the call, like the enumerator.</summary>
    public string[] Keys => [.. Snapshot().Select(m => m.Key)];
    public T[] Values => [.. Snapshot().Select(m => m.Value)];

    public KeyValuePair<string, T>[] ToArray() => Snapshot();

    KeyValuePair<string, T>[] Snapshot()
    {
        var members = all.ToArray();
        Array.Sort(members, static (a, b) => a.Value.Order.CompareTo(b.Value.Order));
        return Array.ConvertAll(members, static m => KeyValuePair.Create(m.Key, m.Value.Value));
    }

    public IEnumerator<KeyValuePair<string, T>> GetEnumerator()
    {
        foreach (var member in Snapshot())
            yield return member;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
