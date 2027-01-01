using System.Collections.Generic;
using Boule.Runtime;

namespace Boule.CApi;

/// <summary>
/// Extensions are written for CRuby's GVL: only one thread runs their code at a time. It is given back while C calls Ruby code and in
/// rb_nogvl, where CRuby can switch threads as well. A program with one thread never takes it.
/// </summary>
static class ExtensionLock
{
    [ThreadStatic]
    static bool mine;
    static int taken;
    static readonly List<ThreadObj> line = []; // lock it

    /// <returns>Whether this thread has it already, so that who asked must not release it.</returns>
    internal static bool Take()
    {
        // The first thread that is started sets RT.Threads. If one is in C then, it is in Ruby code that C called, where it does not have the lock
        if (!RT.Threads || mine)
            return mine;
        if (Interlocked.CompareExchange(ref taken, 1, 0) != 0)
            Wait();
        mine = true;
        return false;
    }

    static void Wait()
    {
        var spin = new SpinWait();
        while (!spin.NextSpinWillYield)
        {
            spin.SpinOnce();
            if (Interlocked.CompareExchange(ref taken, 1, 0) == 0)
                return;
        }
        var me = ThreadObj.Current;
        lock (line)
            line.Add(me);
        try
        {
            // Thread#raise has to wait until C has returned, so nothing is checked here
            while (Interlocked.CompareExchange(ref taken, 1, 0) != 0)
                me.Park(ThreadObj.Never, false);
        }
        finally
        {
            lock (line)
                line.Remove(me);
        }
    }

    internal static bool IsWanted => line.Count > 0;

    /// <summary>Lets others have the lock, which this thread has just released. Otherwise it would take it again before they wake up.</summary>
    internal static void LetOthersTake()
    {
        var spin = new SpinWait();
        long end = Environment.TickCount64 + 5;
        while (line.Count > 0 && Volatile.Read(ref taken) == 0 && Environment.TickCount64 < end)
            spin.SpinOnce();
    }

    internal static void Release()
    {
        if (!mine)
            return;
        mine = false;
        Interlocked.Exchange(ref taken, 0);
        if (line.Count > 0)
            lock (line)
                if (line.Count > 0)
                    line[0].Unpark();
    }
}
