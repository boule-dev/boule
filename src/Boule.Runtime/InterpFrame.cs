using System.Runtime.CompilerServices;
namespace Boule.Runtime;

/// <summary>PROTOTYPE (run-once study): a body that is run step by step. Its Run is on the .NET stack once for each.</summary>
public abstract class InterpFrame
{
    [ThreadStatic] public static InterpFrame Top;
    public InterpFrame Below;
    public FrameInfo Info;
    public int Line;
    static readonly ConditionalWeakTable<Exception, List<(FrameInfo, int)>> left = new();
    public abstract Value Body();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Value Run()
    {
        Below = Top;
        Top = this;
        try { return Body(); }
        catch (Exception e) when (Note(e)) { throw; }
        finally { Top = Below; }
    }

    bool Note(Exception e)
    {
        if (e is RubyError)
            lock (left)
                left.GetOrCreateValue(e).Add((Info, Line));
        return false;
    }

    [ThreadStatic] internal static Exception Asked;
    internal static IEnumerator<(FrameInfo, int)> Frames(bool fromException, (FrameInfo, int)[] steps)
    {
        if (fromException)
        {
            if (Asked != null && left.TryGetValue(Asked, out var list))
                foreach (var x in list.ToArray())
                    yield return x;
        }
        else
            foreach (var x in steps)
                yield return x;
    }

    internal static IEnumerable<(FrameInfo, int)> All()
    {
        for (var f = Top; f != null; f = f.Below)
            yield return (f.Info, f.Line);
    }
}
