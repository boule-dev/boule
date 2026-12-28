using System.Collections.Concurrent;
using System.Reflection;

namespace Boule.Runtime;

/// <summary>
/// The classes of methods that backtraces would show without one, as the source does not tell it: a def in a block, in code for module_eval, or
/// for another object. Such a def notes the class that it adds the method to. Its label contains the key.
/// </summary>
public static class MethodPlaces
{
    const char Mark = '\u0001';

    /// <summary>The class of a method. Null if several have it, as nobody knows then which one runs.</summary>
    static readonly ConcurrentDictionary<(Assembly, string), WeakReference<RClass>> classes = new();

    /// <param name="label">Such as "block in foo".</param>
    /// <param name="place">Null if the label is right as it is.</param>
    public static string Join(string label, string place) => place == null ? label : label + Mark + place;

    internal static (string Label, string Place) Split(string label) =>
        label.IndexOf(Mark) is >= 0 and var at ? (label[..at], label[(at + 1)..]) : (label, null);

    // code in memory has keys that are different everywhere, and does not know its assembly yet
    static (Assembly, string) Key(Assembly a, string place) => (place[0] == '~' ? null : a, place);

    internal static void Note(string place, Code method)
    {
        var at = Key(method is LazyCode { Source: SavedUnit u } ? u.Assembly : method.GetType().Assembly, place);
        var owner = method.Owner;
        // threads can run one def at the same time
        if (!classes.TryGetValue(at, out var known) && !classes.TryAdd(at, new(owner)))
            known = classes[at];
        else if (known == null)
            return;
        if (known != null && !(known.TryGetTarget(out var other) && other == owner))
            classes[at] = null;
    }

    internal static string Shown(string label, Assembly a)
    {
        var (shown, place) = Split(label);
        return Shown(shown, place, a);
    }

    internal static string Shown(string label, string place, Assembly a)
    {
        if (place == null || !classes.TryGetValue(Key(a, place), out var known) || known?.TryGetTarget(out var owner) != true)
            return label;
        int name = label.StartsWith("block ") ? label.IndexOf(" in ") + 4 : 0;
        return label[..name] + Backtrace.LabelOf(owner, label[(Math.Max(name - 1, label.LastIndexOfAny(['#', '.'])) + 1)..]);
    }
}
