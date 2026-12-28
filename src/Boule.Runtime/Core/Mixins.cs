namespace Boule.Runtime;

/// <summary>The modules that were included in a class or module, or prepended to it.</summary>
public sealed class Mixins
{
    public RClass[] All { get; private set; } = [];

    public int Count => All.Length;

    public void Add(RClass module) => AddRange([module]);

    public void AddRange(IEnumerable<RClass> modules)
    {
        All = [.. All, .. modules];
        // in this order: who looks at the modules meanwhile does so again, and no method stays that was found with the old ancestors
        Interlocked.Increment(ref RT.AncestorsEpoch);
        Interlocked.Increment(ref RT.MethodEpoch);
    }
}
