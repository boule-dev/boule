using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <param name="Running">What is on the stack.</param>
/// <param name="Waiting">In a resumed Fiber, the methods that wait for these, see WaitingCallers. Else null.</param>
sealed record CallStack(StackTrace Running, List<Exception> Waiting)
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static CallStack Now() => new(new StackTrace(false), RT.CurFiber?.Suspended is { } body ? WaitingCallers.Of(body) : null);
}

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

    static readonly Step step = MakeStep();

    /// <summary>One for each dispatcher on the stack, innermost first, up to the one of this task. Only the traces matter.</summary>
    internal static List<Exception> Of(Task body)
    {
        if (step == null)
            return null;
        var all = new List<Exception>();
        nint dispatcher = 0;
        Task task;
        do
        {
            var trace = new Exception();
            task = step(ref dispatcher, trace);
            all.Add(trace);
        } while (task != body && dispatcher != 0);
        return all;
    }

    internal static bool IsDispatcher(MethodBase m) =>
        m?.Name is "DispatchContinuations" or "InstrumentedDispatchContinuations" && m.DeclaringType?.DeclaringType == typeof(AsyncHelpers);

    static Step MakeStep()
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
            place = Named("ResumeInfo")?.GetField("DiagnosticIP", any);
        var add = typeof(AsyncHelpers).GetMethod("AddContinuationToExInternal", any, [typeof(void*), typeof(Exception)]);
        if (innermost == null || outer == null || first == null || task == null || next == null || resume == null || place == null || add == null)
            return null;

        var method = new DynamicMethod("", typeof(Task), [typeof(nint).MakeByRefType(), typeof(Exception)], typeof(WaitingCallers).Module, true);
        var il = method.GetILGenerator();
        var at = il.DeclareLocal(typeof(nint)); // the dispatcher
        var entry = il.DeclareLocal(continuation);
        Label given = il.DefineLabel(),
            some = il.DefineLabel(),
            loop = il.DefineLabel(),
            skip = il.DefineLabel(),
            end = il.DefineLabel();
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
        il.Emit(OpCodes.Call, add);
        il.MarkLabel(skip);
        il.Emit(OpCodes.Ldloc, entry);
        il.Emit(OpCodes.Ldfld, next);
        il.Emit(OpCodes.Stloc, entry);
        il.Emit(OpCodes.Br, loop);

        il.MarkLabel(end);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldloc, at);
        il.Emit(OpCodes.Ldfld, outer);
        il.Emit(OpCodes.Stind_I);
        il.Emit(OpCodes.Ldloc, at);
        il.Emit(OpCodes.Ldfld, task);
        il.Emit(OpCodes.Ret);
        return method.CreateDelegate<Step>();
    }
}
