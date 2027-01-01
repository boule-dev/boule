using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>Where a thread is. Noting that takes nanoseconds for each method, asking .NET for them a good part of a microsecond, so that comes when somebody wants to see them.</summary>
/// <param name="running">What is on the stack.</param>
/// <param name="waiting">In a resumed Fiber, the methods that wait for these, see WaitingCallers. Else null.</param>
/// <param name="scheduled">From the Fiber.</param>
sealed class CallStack(StackTrace running, List<WaitingCallers.Places> waiting, ScheduledCall scheduled)
{
    nint[] places; // in the methods on the stack, if there is no StackTrace yet
    List<Exception> traces;

    internal ScheduledCall Scheduled => scheduled;

    internal bool Waits => waiting != null;
    internal List<Exception> Waiting => traces ??= waiting.ConvertAll(x => WaitingCallers.Trace([.. x.All]));

    /// <param name="few">Most who ask want only the first lines, so the others are looked up when it comes to them.</param>
    internal IEnumerable<StackFrame> Frames(bool few)
    {
        const int first = 16;
        if (running != null || !few || places.Length <= first)
            return (running ??= WaitingCallers.Resolved(places)).GetFrames();
        return Parts();

        IEnumerable<StackFrame> Parts()
        {
            for (int at = 0, size = first, next; at < places.Length; at = next, size *= 2)
            {
                next = Math.Min(at + size, places.Length);
                foreach (var f in WaitingCallers.Resolved(places[at..next]).GetFrames())
                    yield return f;
            }
        }
    }

    /// <summary>The bodies in it that run step by step, which .NET knows nothing about. Innermost first.</summary>
    internal (FrameInfo Info, int At)[] Steps { get; init; } = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static CallStack Now() => Made(RT.CurFiber?.Suspended is { } body ? WaitingCallers.Of(body) : null, RT.CurFiber?.Scheduled);

    /// <summary>The same with all that wait, for a Fiber further down on the stack.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static CallStack AllFor(FiberObj f) => Made(WaitingCallers.Of(null) ?? [], f.Scheduled);

    /// <summary>StackWalk looks for it by its name.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static CallStack Made(List<WaitingCallers.Places> waiting, ScheduledCall scheduled)
    {
        var places = StackWalk.Addresses();
        return new(places == null ? new StackTrace(false) : null, waiting, scheduled) { places = places, Steps = StepFrame.Now() };
    }
}

/// <summary>A method that a Fiber scheduler does the waiting for. Many share the C# code, so the stack does not tell which it is.</summary>
/// <param name="Outer">The one that called this, if any.</param>
sealed record ScheduledCall(Code Method, ScheduledCall Outer);

/// <summary>
///     After Fiber.yield, only the innermost method of a Fiber is on the stack. .NET runs the others one by one as each returns, from
///     a list in its dispatcher. It has no public way to read that, but adds the entries to the trace of an exception that passes, and
///     this does the same without throwing one. If another version of .NET names things differently, the callers are missing.
/// </summary>
static class WaitingCallers
{
    /// <summary>Adds the methods that one dispatcher has yet to run to the trace, moves on to the next outer one and returns the task of the first.</summary>
    /// <param name="dispatcher">0 for the innermost.</param>
    delegate Task Step(ref nint dispatcher, Exception trace);

    /// <summary>Adds the methods to the trace that a task has yet to run, if nobody runs it now.</summary>
    delegate void Rest(Task task, Exception trace);

    static readonly Step step;
    static readonly Rest rest;
    static readonly FieldInfo awaiting = typeof(Task).GetField("m_continuationObject", BindingFlags.Instance | BindingFlags.NonPublic),
        awaiter = typeof(AsyncHelpers).Assembly.GetType("System.Runtime.CompilerServices.RuntimeAsyncTaskContinuation")
            ?.GetField("RuntimeAsyncTask", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    /// <summary>Gets what .NET would add to the trace of an exception.</summary>
    internal sealed class Places : Exception
    {
        internal readonly List<nint> All = [];
    }

    static readonly Func<nint, Exception, bool> addTo;

    public static void Note(nint place, Exception to) => ((Places)to).All.Add(place);

    internal static Exception Trace(nint[] places)
    {
        var trace = new Exception();
        foreach (var x in places)
            addTo(x, trace);
        return trace;
    }

    /// <summary>Whether it is in code that .NET has compiled. That can also be a method of .NET's own that no StackTrace shows.</summary>
    internal static bool IsCompiled(nint place) => addTo(place, new());

    internal static StackTrace Resolved(nint[] places) => new(Trace(places), false);

    internal static bool CanResolve => addTo != null;

    /// <summary>One for each dispatcher on the stack, innermost first, up to the one of this task, or all. Only the traces matter.</summary>
    internal static List<Places> Of(Task body)
    {
        if (step == null)
            return null;
        var all = new List<Places>();
        nint dispatcher = 0;
        Task task;
        do
        {
            var trace = new Places();
            task = step(ref dispatcher, trace);
            // A Task that awaits this one may have returned from its dispatcher long ago, and is run when this one is over
            while (task != body && Outer(task) is { } outer)
            {
                rest?.Invoke(outer, trace);
                task = outer;
            }
            all.Add(trace);
        } while (task != body && dispatcher != 0);
        return all;
    }

    /// <summary>What a Fiber waits in.</summary>
    /// <param name="next">Runs the innermost method again.</param>
    internal static StackTrace OfSuspended(Task body, Action next)
    {
        var trace = new Places();
        for (var task = next?.Target as Task ?? body; task != null; task = task == body ? null : Outer(task))
            rest?.Invoke(task, trace);
        return Resolved([.. trace.All]);
    }

    /// <summary>
    ///     The Task that awaits this one. A method has a Task of its own if it is called through a delegate; else it is part of its caller's.
    /// </summary>
    static Task Outer(Task task) =>
        task is { IsCompleted: false } && awaiting?.GetValue(task) is { } entry && entry.GetType() == awaiter?.DeclaringType ? awaiter.GetValue(entry) as Task : null;

    internal static bool IsDispatcher(MethodBase m) =>
        m?.Name is "DispatchContinuations" or "InstrumentedDispatchContinuations" && m.DeclaringType?.DeclaringType == typeof(AsyncHelpers);

    static WaitingCallers()
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var core = typeof(AsyncHelpers).Assembly;
        Type Named(string name) => core.GetType("System.Runtime.CompilerServices." + name);
        var info = Named("AsyncDispatcherInfo");
        var continuation = Named("Continuation");
        FieldInfo innermost = info?.GetField("t_current", any),
            outer = info?.GetField("Next", any),
            first = info?.GetField("NextContinuation", any),
            task = info?.GetField("CurrentTask", any),
            next = continuation?.GetField("Next", any),
            resume = continuation?.GetField("ResumeInfo", any),
            place = Named("ResumeInfo")?.GetField("DiagnosticIP", any),
            suspended = typeof(Task).GetField("m_stateObject", any);
        var add = typeof(AsyncHelpers).GetMethod("AddContinuationToExInternal", any, [typeof(void*), typeof(Exception)]);
        if (innermost == null || outer == null || first == null || task == null || next == null || resume == null || place == null || add == null)
            return;

        {
            var method = new DynamicMethod("", typeof(bool), [typeof(nint), typeof(Exception)], typeof(WaitingCallers).Module, true);
            var il = method.GetILGenerator();
            // if (StackFrame.GetMethodDescFromNativeIP(place).m_handle == 0) return false: code in C has none, and add would end the process
            // add(place, trace); return true;
            var find = typeof(StackFrame).GetMethod("GetMethodDescFromNativeIP", any);
            if (find == null)
                return;
            var found = il.DeclareLocal(find.ReturnType);
            var none = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, find);
            il.Emit(OpCodes.Stloc, found);
            il.Emit(OpCodes.Ldloc, found);
            il.Emit(OpCodes.Ldfld, find.ReturnType.GetField("m_handle", any));
            il.Emit(OpCodes.Brfalse, none);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, add);
            il.Emit(OpCodes.Ldc_I4_1);
            il.Emit(OpCodes.Ret);
            il.MarkLabel(none);
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ret);
            addTo = method.CreateDelegate<Func<nint, Exception, bool>>();
        }

        // for each entry: if (entry.ResumeInfo is { DiagnosticIP: not 0 } info) add(info.DiagnosticIP, trace)
        void AddAll(ILGenerator il, LocalBuilder entry)
        {
            Label loop = il.DefineLabel(),
                skip = il.DefineLabel(),
                end = il.DefineLabel();
            il.MarkLabel(loop);
            il.Emit(OpCodes.Ldloc, entry);
            il.Emit(OpCodes.Brfalse, end);
            il.Emit(OpCodes.Ldloc, entry);
            il.Emit(OpCodes.Ldfld, resume);
            il.Emit(OpCodes.Brfalse, skip);
            il.Emit(OpCodes.Ldloc, entry);
            il.Emit(OpCodes.Ldfld, resume);
            il.Emit(OpCodes.Ldfld, place);
            il.Emit(OpCodes.Brfalse, skip);
            il.Emit(OpCodes.Ldloc, entry);
            il.Emit(OpCodes.Ldfld, resume);
            il.Emit(OpCodes.Ldfld, place);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Call, typeof(WaitingCallers).GetMethod(nameof(Note)));
            il.MarkLabel(skip);
            il.Emit(OpCodes.Ldloc, entry);
            il.Emit(OpCodes.Ldfld, next);
            il.Emit(OpCodes.Stloc, entry);
            il.Emit(OpCodes.Br, loop);
            il.MarkLabel(end);
        }

        {
            var method = new DynamicMethod("", typeof(Task), [typeof(nint).MakeByRefType(), typeof(Exception)], typeof(WaitingCallers).Module, true);
            var il = method.GetILGenerator();
            var at = il.DeclareLocal(typeof(nint)); // the dispatcher
            var entry = il.DeclareLocal(continuation);
            Label given = il.DefineLabel(),
                some = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldind_I);
            il.Emit(OpCodes.Stloc, at);
            il.Emit(OpCodes.Ldloc, at);
            il.Emit(OpCodes.Brtrue, given);
            il.Emit(OpCodes.Ldsfld, innermost);
            il.Emit(OpCodes.Stloc, at);
            il.MarkLabel(given);
            il.Emit(OpCodes.Ldloc, at);
            il.Emit(OpCodes.Brtrue, some);
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);

            il.MarkLabel(some);
            il.Emit(OpCodes.Ldloc, at);
            il.Emit(OpCodes.Ldfld, first);
            il.Emit(OpCodes.Stloc, entry);
            AddAll(il, entry);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldloc, at);
            il.Emit(OpCodes.Ldfld, outer);
            il.Emit(OpCodes.Stind_I);
            il.Emit(OpCodes.Ldloc, at);
            il.Emit(OpCodes.Ldfld, task);
            il.Emit(OpCodes.Ret);
            step = method.CreateDelegate<Step>();
        }

        if (suspended != null)
        {
            var method = new DynamicMethod("", null, [typeof(Task), typeof(Exception)], typeof(WaitingCallers).Module, true);
            var il = method.GetILGenerator();
            var entry = il.DeclareLocal(continuation);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, suspended);
            il.Emit(OpCodes.Isinst, continuation);
            il.Emit(OpCodes.Stloc, entry);
            AddAll(il, entry);
            il.Emit(OpCodes.Ret);
            rest = method.CreateDelegate<Rest>();
        }
    }
}
