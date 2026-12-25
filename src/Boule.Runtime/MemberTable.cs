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
    readonly ConcurrentDictionary<string, (int Order, T Value)> all = new(1, 5);
    int next;

    public T this[string name]
    {
        get => all[name].Value;
        set
        {
            lock (this)
                all[name] = (all.TryGetValue(name, out var old) ? old.Order : next++, value);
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
            return all.TryAdd(name, (next++, value));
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
            all[name] = (old.Order, value);
            return true;
        }
    }

    public bool Remove(string name) => Remove(name, out _);

    public bool Remove(string name, out T value)
    {
        lock (this)
        {
            bool found = all.TryRemove(name, out var member);
            value = member.Value;
            return found;
        }
    }

    /// <summary>What there was at the time of the call, like the enumerator.</summary>
    public string[] Keys => [.. Snapshot().Select(m => m.Key)];
    public T[] Values => [.. Snapshot().Select(m => m.Value)];

    KeyValuePair<string, T>[] Snapshot()
    {
        var members = all.ToArray();
        Array.Sort(members, static (a, b) => a.Value.Order.CompareTo(b.Value.Order));
        return Array.ConvertAll(members, static m => KeyValuePair.Create(m.Key, m.Value.Value));
    }

    public IEnumerator<KeyValuePair<string, T>> GetEnumerator() =>
        ((IEnumerable<KeyValuePair<string, T>>)Snapshot()).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
