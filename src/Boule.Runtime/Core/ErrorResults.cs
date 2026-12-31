using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>What a method returns instead of a result when an error leaves it. There is only one.</summary>
sealed class FailedObj : RBasic;

/// <summary>
/// Errors as results: between Ruby methods an error is returned, not thrown, since a throw takes .NET microseconds and more for each
/// method that it leaves. See "Errors as results" in docs/architecture.md.
/// </summary>
public static partial class RT
{
    static readonly RBasic failed = new FailedObj();

    /// <summary>What is on its way from a method that returned to the one that called it: a RubyError, or the Unwind of a Kernel#throw.</summary>
    [ThreadStatic]
    static Exception failing;

    /// <summary>Compiled code asks this after each call.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Failed(Value v) => v.O == failed;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Value OrThrow(Value v)
    {
        if (Failed(v))
            ThrowFailing(false);
        return v;
    }

    /// <summary>Raises an error. Only for what a Raw method returns: everything else has to throw.</summary>
    /// <param name="method">The builtin method that raises it, if backtraces show that.</param>
    internal static Value Fail(RubyError e, FrameInfo method = null)
    {
        e.Thrown = false;
        if (method != null)
            e.Leaves(method, 0);
        failing = e;
        return new(failed);
    }

    /// <summary>For a builtin method that hands on what a Raw method returned.</summary>
    /// <param name="method">What backtraces show for it, or null.</param>
    internal static Value Through(Value v, FrameInfo method)
    {
        if (method != null && Failed(v))
            (failing as RubyError)?.Leaves(method, 0);
        return v;
    }

    /// <summary>The error leaves a method or block. Its result.</summary>
    [CompiledCode]
    public static Value Leave(object body, int offset)
    {
        (failing as RubyError)?.Leaves(body.GetType(), offset);
        return new(failed);
    }

    /// <summary>The error has come to a rescue or ensure in this method or block.</summary>
    [CompiledCode]
    public static Exception Arrive(object body, int offset)
    {
        var e = failing;
        failing = null;
        (e as RubyError)?.Leaves(body.GetType(), offset);
        return e;
    }

    /// <summary>After an ensure or a rescue that did not fit. Any other Unwind than that of a Kernel#throw, and an exception of .NET, are thrown.</summary>
    /// <returns>What the method returns if nothing in it takes the error.</returns>
    [CompiledCode, StackTraceHidden]
    public static Value LeaveAgain(Exception e)
    {
        if (e is RubyError error)
            error.Caught();
        else if (!IsThrow(e))
        {
            Rethrow(e);
            return default;
        }
        failing = e;
        return new(failed);
    }

    /// <summary>The same for an ensure or rescue around that one. The place of the method is known already.</summary>
    [CompiledCode]
    public static Exception ArriveAgain()
    {
        var e = failing;
        failing = null;
        return e;
    }

    /// <summary>For code that does not return errors: that with probes for TracePoint.</summary>
    [CompiledCode, StackTraceHidden, MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowFailed(Value v)
    {
        if (Failed(v))
            ThrowFailing(false);
    }

    /// <param name="again">The method that throws it is in its trace already.</param>
    [DoesNotReturn, StackTraceHidden, MethodImpl(MethodImplOptions.NoInlining)]
    static void ThrowFailing(bool again)
    {
        var e = failing;
        failing = null;
        if (e is RubyError error)
            error.ThrowNow(again);
        throw e;
    }
}

public sealed partial class RubyError
{
    // Where the error was, innermost first: What is the class of a method or block that it left as a result, with the offset in its code, the
    // FrameInfo of a builtin method or of one that ran step by step, or an ExceptionDispatchInfo with all that .NET noted while it was thrown, and then At is 1 if that begins
    // with the method before it. A Repeat stands for the steps right before it, once more or many times.
    (object What, int At)[] way;
    int steps;

    /// <summary>
    /// A recursion that never came to an end leaves the same few methods hundreds of thousands of times. An array of them all would be so large that the garbage
    /// collector runs for it, several times, and each time it has to look at the whole stack: longer than all the rest.
    /// </summary>
    sealed class Repeat(int period)
    {
        public readonly int Period = period;
        public int Count; // of steps
    }

    Repeat repeat; // the last step, as long as it goes on
    int literal; // where the steps after the last Repeat begin

    /// <summary>Whether it was thrown last, so that .NET has the end of its way.</summary>
    internal bool Thrown = true;

    bool again;

    int rethrown;

    /// <summary>
    /// For each time it is thrown again, .NET copies all that it has noted. With an ensure in every method of a deep recursion that never came to an end,
    /// so from some time on each throw begins a new trace, as for an error that was a result in between.
    /// </summary>
    /// <returns>Whether it has been thrown often enough for that.</returns>
    internal bool CountThrow() => ++rethrown > 8;

    internal void Leaves(object what, int at)
    {
        if (repeat is { } r)
        {
            var (expected, place) = way[steps - 1 - r.Period + r.Count % r.Period];
            if (expected == what && place == at)
            {
                r.Count++;
                return;
            }
            repeat = null;
            literal = steps;
        }
        Add(what, at);
        const int often = 64; // looking for it takes longer than a step
        if ((steps - literal) % often == 0 && steps - literal >= 4 * often && PeriodOf(way.AsSpan(literal, steps - literal)) is > 0 and var period)
            Add(repeat = new(period), 0);
    }

    /// <summary>After how many steps the last ones repeat, or 0.</summary>
    static int PeriodOf(ReadOnlySpan<(object What, int At)> all)
    {
        const int longest = 64;
        for (int p = 1; p <= longest; p++)
        {
            int i = all.Length - 1,
                end = all.Length - longest;
            while (i >= end && all[i].What == all[i - p].What && all[i].At == all[i - p].At)
                i--;
            if (i < end)
                return p;
        }
        return 0;
    }

    void Add(object what, int at)
    {
        if (way == null)
            way = new (object, int)[4];
        else if (steps == way.Length)
            Array.Resize(ref way, steps * 2);
        way[steps++] = (what, at);
    }

    /// <summary>It goes on as a result, or is thrown once more, which would begin a new trace.</summary>
    internal void Caught()
    {
        if (!Thrown)
            return;
        Leaves(ExceptionDispatchInfo.Capture(this), again ? 1 : 0);
        Thrown = again = false;
    }

    [DoesNotReturn, StackTraceHidden]
    internal void ThrowNow(bool again)
    {
        (Thrown, this.again) = (true, again);
        throw this;
    }

    /// <summary>The Ruby methods that it has left, innermost first.</summary>
    internal List<Backtrace.Entry> Entries()
    {
        var all = new List<Backtrace.Entry>();
        // first, because asking for the older ones replaces it
        var last = Thrown ? Backtrace.Raw(new(new(this, false), null, null), true) : [];
        var passed = way.AsSpan(); // another thread may still add to it
        for (int i = 0; i < Math.Min(steps, passed.Length); i++)
            switch (passed[i])
            {
                case (Repeat r, _):
                    // these are only methods, and each has made one entry
                    all.EnsureCapacity(all.Count + r.Count);
                    for (int n = r.Count; n > 0; n--)
                        all.Add(all[^r.Period]);
                    break;
                case (Type body, var at):
                    all.Add(new(Backtrace.Find(body), body, false, at));
                    break;
                case (FrameInfo method, var at): // of Boule's own, or one that ran step by step
                    all.Add(new(method, null, false, at));
                    break;
                case (ExceptionDispatchInfo seen, var at):
                    Add(Backtrace.Raw(new(TraceOf(seen), null, null), true), at == 1);
                    break;
            }
        Add(last, again);
        return all;

        void Add(List<Backtrace.Entry> part, bool again) =>
            all.AddRange(again && all.Count > 0 && part is [var first, ..] && first.Info == all[^1].Info ? part.Skip(1) : part);
    }

    /// <summary>Only a throw gives access to it.</summary>
    static StackTrace TraceOf(ExceptionDispatchInfo seen)
    {
        try
        {
            seen.Throw();
        }
        catch (Exception e)
        {
            return new(e, false);
        }
        return null;
    }
}
