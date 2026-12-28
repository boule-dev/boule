using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>A Monitor: a Mutex that its owner can lock again.</summary>
public sealed class MonitorObj(RClass c) : RObject(c)
{
    internal readonly MutexObj Mutex = new(CMutex);
    volatile int owner; // the Context of a Fiber
    long count;

    internal bool Owned => owner == Context && Mutex.Locked;

    internal bool TryEnter()
    {
        if (!Owned && !Mutex.TryLock())
            return false;
        Entered();
        return true;
    }

    internal void Enter()
    {
        if (!Owned)
            Mutex.Lock();
        Entered();
    }

    /// <summary>Enter, for a Fiber with a scheduler.</summary>
    internal async Task EnterAsync(Value scheduler)
    {
        if (!Owned)
            await Mutex.LockAsync(scheduler);
        Entered();
    }

    void Entered()
    {
        if (owner != Context)
            (owner, count) = (Context, 0);
        count++;
    }

    internal void CheckOwner()
    {
        if (!Owned)
            throw ThreadError("current fiber not owner");
    }

    internal void Exit()
    {
        CheckOwner();
        if (--count > 0)
            return;
        owner = 0;
        Mutex.Unlock();
    }

    internal async Task<Value> WaitAsync(Value condition, Value timeout)
    {
        long before = count;
        (owner, count) = (0, 0);
        try
        {
            return Truthy(await AskAsync(condition, "wait", Mutex, timeout));
        }
        finally
        {
            (owner, count) = (Context, before);
        }
    }

    internal bool Wait(Value condition, Value timeout)
    {
        long before = count;
        (owner, count) = (0, 0);
        try
        {
            return Truthy(Send(condition, "wait", Mutex, timeout));
        }
        finally
        {
            (owner, count) = (Context, before);
        }
    }
}

/// <summary>The class Monitor, except for what is in lib/monitor.rb.</summary>
static class Monitor
{
    public static void Define()
    {
        var c = Cl("Monitor", CObject);
        c.Allocator = k => new MonitorObj(k);
        static MonitorObj M(Value v) => (MonitorObj)v.O;
        D0(c, "try_enter", s => M(s).TryEnter());
        D0(c, "enter", s =>
        {
            M(s).Enter();
            return Nil;
        });
        D0(c, "exit", s =>
        {
            M(s).Exit();
            return Nil;
        });
        D0(c, "mon_locked?", s => M(s).Mutex.Locked);
        D0(c, "mon_owned?", s => M(s).Owned);
        D0(c, "mon_check_owner", s =>
        {
            M(s).CheckOwner();
            return Nil;
        });
        DA(c, "wait_for_cond", 2, 2, (s, b, a) => M(s).Wait(a[0], a[1]));

        Scheduled(c, "enter", async (scheduler, s, a) =>
        {
            CheckCount(a, 0, 0);
            await M(s).EnterAsync(scheduler);
            return Nil;
        });
        ScheduledToWake(c, "exit");
        Scheduled(c, "wait_for_cond", async (scheduler, s, a) =>
        {
            CheckCount(a, 2, 2);
            return await M(s).WaitAsync(a[0], a[1]);
        });
    }
}
