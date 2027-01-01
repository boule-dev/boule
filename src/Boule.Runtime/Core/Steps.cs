using System.Runtime.CompilerServices;

namespace Boule.Runtime;

using static RT;

/// <summary>Code without a class of its own, which backtraces and others would ask: that of a body which runs step by step.</summary>
interface ISteps
{
    FrameInfo Info { get; }

    /// <summary>Null if it is no block.</summary>
    Signature Signature => null;
}

/// <summary>
/// A body that runs step by step, by walking its syntax tree, because it would take longer to compile it than to run it once or twice. See
/// "Code that runs step by step" in docs/architecture.md.
/// </summary>
abstract class StepFrame(FrameInfo info)
{
    readonly FrameInfo info = info;

    [ThreadStatic]
    static StepFrame top;

    /// <summary>The next one further down on the stack of this thread. None of them is ever in a Fiber.</summary>
    StepFrame below;

    /// <summary>The number of the node that runs, which backtraces take for the offset in the code.</summary>
    protected int At = info.FirstNode;

    protected abstract Value Body();

    /// <summary>This method is on the .NET stack once for each body, and that is how Backtrace.Walk knows where they are.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal Value Run()
    {
        below = top;
        top = this;
        try
        {
            Chk();
            return Body();
        }
        catch (RubyError e)
        {
            Comes(e);
            return Passes(e);
        }
        catch (Exception e) when (Notes(e))
        {
            throw; // never comes here
        }
        finally
        {
            top = below;
        }
    }

    bool instead; // a part of this body runs compiled, and that is the frame that backtraces show

    /// <summary>Runs a part of the body that is compiled.</summary>
    protected Value Instead(Proc part)
    {
        instead = true;
        try
        {
            return Un(part.Call0(part.Self, null));
        }
        catch (Exception e) when (e is not Unwind)
        {
            Comes(e);
            Rethrow(e);
            return default;
        }
        finally
        {
            instead = false;
        }
    }

    FrameInfo Shown => instead ? null : info;

    Exception known; // the last one that came to a rescue or ensure here, and may go on

    /// <summary>An exception has come from what this body does, to its end or to a rescue or ensure in it: notes the place.</summary>
    protected void Comes(Exception e)
    {
        if (e is RubyError error)
        {
            error.Caught();
            if (e != known && !instead)
                error.Leaves(info, At);
        }
        else if (e != known)
            Notes(e);
        known = e;
    }

    /// <summary>After an ensure or a rescue that did not fit, which may have had errors of their own.</summary>
    protected void GoesOn(Exception e, int at) => (known, At) = (e, at);

    /// <summary>A rescue has taken it.</summary>
    protected void Taken() => known = null;

    // for exceptions of .NET: which bodies they have left, innermost first
    static readonly ConditionalWeakTable<Exception, List<(FrameInfo, int)>> left = new();

    /// <summary>Runs before anything is unwound, for each body on the way to whoever catches it.</summary>
    bool Notes(Exception e)
    {
        if (e is not Unwind && e != known)
            lock (left)
                left.GetOrCreateValue(e).Add((Shown, At));
        return false;
    }

    internal static (FrameInfo, int)[] LeftBy(Exception e)
    {
        lock (left)
            return left.TryGetValue(e, out var all) ? [.. all] : [];
    }

    /// <summary>All that run in this thread, innermost first. No FrameInfo for one that is not to be shown.</summary>
    internal static (FrameInfo, int)[] Now()
    {
        if (top == null)
            return [];
        var all = new List<(FrameInfo, int)>();
        for (var f = top; f != null; f = f.below)
            all.Add((f.Shown, f.At));
        return [.. all];
    }
}

/// <summary>
/// What a call finds in place of a method that has not been compiled, on its first calls. No call site keeps it, but others may, so it can go on
/// with the compiled method at any time.
/// </summary>
sealed class StepCode(LazyCode method) : Code, ISteps
{
    public FrameInfo Info => Source.StepInfo;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => Source.Step(this, s, b, a) is { } frame ? frame.Run() : method.Real().RawN(s, b, a);

    // In a Fiber it may have to wait, which only compiled code can
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACallN(Value s, Proc b, Value[] a) => method.Real().ACallN(s, b, a);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall0(Value s, Proc b) => method.Real().ACall0(s, b);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall1(Value s, Proc b, Value x) => method.Real().ACall1(s, b, x);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall2(Value s, Proc b, Value x, Value y) => method.Real().ACall2(s, b, x, y);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) => method.Real().ACall3(s, b, x, y, z);
}

public static partial class RT
{
    /// <summary>
    /// How often a block runs step by step before it is compiled. For tests, BOULE_STEPS sets it: with 2 most blocks change to compiled code while
    /// they are in use, and 0 turns all of this off, for comparing with compiled code.
    /// </summary>
    internal static readonly int StepsOfBlocks = int.TryParse(Environment.GetEnvironmentVariable("BOULE_STEPS"), out int n) && n >= 0 ? n : 100;

    /// <summary>Whether code may run step by step now: not in a Fiber, and not if a TracePoint or a debugger could ask for more than that tells.</summary>
    internal static bool MayStep => StepsOfBlocks > 0 && CurFiber == null && traced == 0 && !HasDebugger;

    /// <summary>The error is the result of a body.</summary>
    internal static Value Passes(RubyError e)
    {
        failing = e;
        return new(failed);
    }

    /// <summary>The method for a call that runs only once or twice, so that a call site would not pay off.</summary>
    internal static Code FindOnce(Value r, string name, Value self, bool fcall, bool vcall)
    {
        if (!fcall && ClassOf(r).Find(name) is { V: Vis.Protected } m)
            return MayCall(m, self) ? WithTrace(Resolve(r, name, false, false), true) : MissingOr(r, name, false, false, m);
        var found = Resolve(r, name, fcall, vcall, null, true);
        return IsMissing(found) ? found : WithTrace(found, true);
    }

    /// <summary>The $~ and $_ of the code around a string for eval, or new ones if that has none. See Compiler.SharedCell.</summary>
    internal static Value CellOf(BindObj b)
    {
        var (e, s) = b.Variables;
        if (s.Env == null && s.Block)
            s = s.NextEnv();
        while (s?.Env != null && e != null)
        {
            if (s.F.TryGetValue("*match", out var field))
                return CapturedLocal.Slot(e, field).Get();
            if (s.NextEnv() is not { } next)
                break;
            (e, s) = ((Env)s.EnvP.GetValue(e), next);
        }
        return NewCell(false, null);
    }
}
