using System.Collections.Concurrent;
using System.Diagnostics;
using static Boule.Runtime.RT;

namespace Boule.Runtime;

/// <summary>
/// The stack of another .NET thread, on which a Fiber goes on that wants to call C while there is a scheduler. A function of C cannot leave its stack to let
/// other Fibers run, as Ruby code can, but it can stop there. The thread that runs the Fibers waits meanwhile. So only one of the two runs at any time, and for
/// Ruby both are the same Thread.
/// <para>The Fiber stays there until it next lets another one run, so a loop with many short calls of C changes the thread only once.</para>
/// </summary>
sealed class FiberStack
{
    const int Size = 16 << 20,
        IdleTime = 5_000; // ms

    /// <summary>Some may be in use again or gone: they are only taken out when somebody looks for one.</summary>
    static readonly ConcurrentStack<FiberStack> idle = new();

    /// <summary>Whether the program has ever had a scheduler or a Fiber made by C. Without one, all this costs no more than a look here.</summary>
    internal static bool Wanted { get; set; }

    readonly Turn callee = new();

    /// <summary>The one that its Fiber belongs to, or null.</summary>
    internal ThreadObj Thread => fiber?.Thread;

    /// <summary>For the thread that runs the Fibers.</summary>
    internal Turn Caller { get; } = new();
    FiberObj fiber,
        next;
    OfThread state;
    int used = 1;
    volatile bool listed; // in idle

    bool Reserve() => Interlocked.Exchange(ref used, 1) == 0;

    /// <summary>Whether the current Fiber has to go to another stack before it calls C.</summary>
    internal static bool IsNeeded =>
        Wanted && CurFiber is { Stack: null } fiber && (fiber.OfC || !fiber.Blocking && !ThreadObj.Current.Scheduler.IsNil);

    [ThreadStatic]
    static FiberStack here;

    /// <summary>The one that this .NET thread is for. A Fiber that Ruby code resumes there is on it as well, though it is not its Stack.</summary>
    internal static FiberStack Here => Wanted ? here : null;

    /// <summary>Of the current Fiber, or null.</summary>
    internal static FiberStack Current => Wanted ? CurFiber?.Stack : null;

    /// <summary>Goes on in a stack of its own.</summary>
    internal static async Task Enter()
    {
        var me = CurFiber;
        me.WantStack();
        me.Thread.Next = me;
        await new FY(me);
        if (me.OfC && me.Stack == null) // it could not let others run from inside of C
            throw Err(CFiberError, "can't alloc machine stack to fiber: the system has no more threads");
    }

    /// <summary>One for a Fiber, or null if the system has no more threads. Then C that waits stops all Fibers, as without this.</summary>
    /// <param name="last">What it had before. C libraries keep some things for each thread, such as the errors of OpenSSL.</param>
    internal static FiberStack For(FiberObj fiber, FiberStack last)
    {
        var s = last?.Reserve() == true ? last : null;
        while (s == null && idle.TryPop(out var one))
        {
            one.listed = false;
            if (one.Reserve())
                s = one;
        }
        if (s == null)
        {
            s = new();
            Threads = true; // from now on, calls of C need not end in the reverse order
            try
            {
                new Thread(s.Loop, Size) { IsBackground = true, Name = "Fiber" }.Start();
            }
            catch (Exception e) when (e is OutOfMemoryException or ThreadStartException)
            {
                return null;
            }
        }
        s.fiber = fiber;
        return s;
    }

    /// <summary>Runs the Fiber until it gives control to another, which this returns.</summary>
    /// <param name="over">It waits in Ruby code or has ended, and so it is not in this stack any more.</param>
    internal FiberObj Step(out bool over)
    {
        state = OfThread.Now;
        callee.Give();
        Caller.Take();
        state.Restore();
        var to = next;
        next = null;
        over = fiber == null;
        if (over)
        {
            state = default;
            Volatile.Write(ref used, 0);
            if (!listed)
            {
                listed = true;
                idle.Push(this);
            }
        }
        return to;
    }

    void Loop()
    {
        here = this;
        SetStack(Size);
        ThreadObj.Tell(this, true);
        while (true)
        {
            while (!callee.Take(IdleTime))
                if (Reserve())
                {
                    ThreadObj.Tell(this, false);
                    return;
                }
            state.Restore();
            next = fiber.Step();
            fiber = null;
            state = OfThread.Now;
            ThreadObj.Impersonate(null);
            CurFiber = null;
            Caller.Give();
        }
    }

    /// <summary>For code below C: another Fiber runs until this one can go on.</summary>
    internal void SwitchTo(FiberObj to)
    {
        var (me, context, catches, error, containers) = (fiber, Context, Catches, CurError, Containers);
        var thread = me.Thread;
        next = to;
        state = OfThread.Now;
        thread.InC.Add(me);
        Caller.Give();
        callee.Take();
        thread.InC.Remove(me);
        state.Restore();
        CurFiber = thread.Fiber = me;
        (Context, Catches, CurError, Containers) = (context, catches, error, containers);
    }

    /// <summary>Waits for Ruby code that C has called.</summary>
    internal Value Finish(Task<Value> t)
    {
        while (!t.IsCompleted)
        {
            SwitchTo(fiber.Thread.Next);
            var go = fiber.Cont;
            fiber.Cont = null;
            go();
        }
        return t.GetAwaiter().GetResult();
    }

    /// <summary>
    /// At the end of a thread: ends the Fibers of it that still wait in C, as Fiber#kill does. .NET cannot take a stack away from what is on it, so this
    /// runs their ensure blocks, which CRuby does not.
    /// </summary>
    internal static void EndAll(ThreadObj thread)
    {
        const int rounds = 100; // ensure blocks can wait again, and make new Fibers
        for (int i = 0; i < rounds && thread.InC.Count > 0; i++)
            foreach (var fiber in thread.InC.ToArray())
                if (thread.InC.Contains(fiber))
                    fiber.Drop();
    }

    /// <summary>For the backtrace of a Fiber that waits here. Null if it goes on meanwhile, which only another Ruby Thread can see.</summary>
    internal CallStack OfWaiting(FiberObj f, int time) =>
        callee.Ask(
            () =>
            {
                if (fiber != f)
                    return null;
                var stack = new StackTrace(false);
                var suspended = f.Cont == null ? [] : WaitingCallers.OfSuspended(null, f.Cont).GetFrames();
                return new CallStack(new([.. suspended, .. stack.GetFrames()]), WaitingCallers.Of(f.Suspended), f.Scheduled);
            },
            time
        );
}

/// <summary>Where a .NET thread waits until another one lets it go on.</summary>
sealed class Turn
{
    const int Spins = 50;
    readonly SemaphoreSlim blocked = new(0);
    int given,
        sleeps; // both 0 or 1
    Action errand;

    internal void Give()
    {
        Interlocked.Exchange(ref given, 1);
        Wake();
    }

    void Wake()
    {
        if (Volatile.Read(ref sleeps) == 1 && Interlocked.Exchange(ref sleeps, 0) == 1)
            blocked.Release();
    }

    /// <summary>False if the time is over.</summary>
    internal bool Take(int time = Timeout.Infinite)
    {
        while (true)
        {
            // most have only a little to do
            for (int i = 0; i < Spins && Volatile.Read(ref given) == 0; i++)
                Thread.SpinWait(4);
            if (Volatile.Read(ref errand) != null)
                Interlocked.Exchange(ref errand, null)?.Invoke();
            if (Interlocked.Exchange(ref given, 0) == 1)
                return true;
            Interlocked.Exchange(ref sleeps, 1);
            bool isOver = false;
            if (Volatile.Read(ref given) == 0 && Volatile.Read(ref errand) == null)
                if (blocked.Wait(time))
                    continue;
                else
                    isOver = true;
            if (Interlocked.Exchange(ref sleeps, 0) == 0)
                blocked.Wait(); // somebody wakes it at this moment
            else if (isOver)
                return false;
        }
    }

    /// <summary>
    /// Has the thread that waits here do something on its stack. It goes on to wait then. This is not Give: both can happen at once, and neither may get lost.
    /// Null if it does not wait here in that time.
    /// </summary>
    internal T Ask<T>(Func<T> question, int time)
        where T : class
    {
        T answer = null;
        Turn done = new();
        Action mine = () =>
        {
            try
            {
                answer = question();
            }
            finally
            {
                done.Give();
            }
        };
        lock (blocked) // one after the other
        {
            Interlocked.Exchange(ref errand, mine);
            Wake();
            if (!done.Take(time) && Interlocked.CompareExchange(ref errand, null, mine) != mine)
                done.Take(); // it has just begun
        }
        return answer;
    }
}

public static partial class RT
{
    /// <summary>
    /// What belongs to a Ruby Thread, not to the .NET one, but is [ThreadStatic]: that is faster, and only FiberStack makes a difference. What a method notes
    /// for the time it runs is not here, as that belongs to the stack.
    /// </summary>
    internal readonly struct OfThread
    {
        readonly ThreadObj thread;
        readonly RBasic match,
            status;
        readonly Value line;
        readonly bool hasLine;
        readonly MatchCell used,
            callers;
        readonly RandomObj numbers;
        readonly TraceState trace;

        OfThread(ThreadObj thread)
        {
            this.thread = thread;
            (match, status, line, hasLine, used, callers, numbers, trace) = (lastM, lastStatus, lastLine, hasLastLine, usedCell, CallersCell, random, traceState);
        }

        internal static OfThread Now => new(ThreadObj.Current);

        internal void Restore()
        {
            ThreadObj.Impersonate(thread);
            (lastM, lastStatus, lastLine, hasLastLine, usedCell, CallersCell, random, traceState) = (match, status, line, hasLine, used, callers, numbers, trace);
        }
    }
}
