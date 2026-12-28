using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

public static unsafe partial class Api
{
    // ---- what waits, and how other threads end that. c/boule.c has the functions that call a function of C

    public static long rb_thread_current() => Invoke(ToC(CObject.K["Thread"].O), "current");

    public static long rb_thread_local_aref(long thread, long id) => Invoke(thread, "[]", rb_id2sym(id));

    public static long rb_thread_local_aset(long thread, long id, long v) => Invoke(thread, "[]=", rb_id2sym(id), v);

    public static long rb_fiber_current() => Invoke(ToC(CObject.K["Fiber"].O), "current");

    /// <summary>Raises what other threads want this one to raise, and runs the handlers of signals. Others can use C meanwhile, as in CRuby.</summary>
    public static void rb_thread_check_ints()
    {
        if (ExtensionLock.IsWanted)
            using (new Outside())
                ExtensionLock.LetOthersTake();
        CheckInterrupts(false);
    }

    static void CheckInterrupts(bool blocking)
    {
        var me = ThreadObj.Current;
        if (!me.HasPending)
            return;
        using var _ = new Outside();
        me.Check(blocking);
    }

    /// <summary>C goes on without the lock until boule_wait_end. Meanwhile, the function `unblock` ends what it waits for.</summary>
    /// <param name="fail">Do not raise what is pending, and return 0 instead.</param>
    public static int boule_wait_begin(long unblock, long data, int fail)
    {
        if (fail != 0 && NotesPending())
            return 0;
        var wait = new Waiting(Handles.Code, (nint)unblock, (nint)data);
        while (true)
        {
            if (fail == 0)
                CheckInterrupts(true);
            if (wait.Start())
                break;
            if (fail != 0 && NotesPending())
                return 0;
        }
        Handles.Leave();
        return 1;
    }

    public static void boule_wait_end(int check)
    {
        Waiting.End();
        Handles.Return();
        if (check != 0)
            CheckInterrupts(true);
        else
            NotesPending();
    }

    /// <summary>Whether another thread wants something of this one. Then Extension.Call looks at it when the method ends.</summary>
    static bool NotesPending() => ThreadObj.Current.Wanted && (CallFrame.Current.Unnoticed = true);

    // For rb_thread_call_with_gvl, and in extensions that were made with an older Boule also for rb_thread_call_without_gvl

    public static void boule_leave()
    {
        Handles.Leave();
        Waiting.Resume();
    }

    public static void boule_return()
    {
        Waiting.Pause();
        Handles.Return();
    }

    // ---- files

    public static long rb_io_wait(long io, long events, long timeout)
    {
        long result = events == ToC((Value)0) ? Nothing(timeout) : Invoke(io, "wait", events, timeout);
        return ToRuby(result).IsNil ? ToC((Value)false) : result;
    }

    /// <summary>Waits for no event, so until the time is over.</summary>
    static long Nothing(long seconds)
    {
        Invoke(ToC(CObject.K["Kernel"].O), "sleep", seconds);
        return Qnil;
    }

    public static long rb_io_timeout(long io) => Invoke(io, "timeout");

    public static long rb_io_closed_p(long io) => Invoke(io, "closed?");

    public static void boule_check_file(long io, int reads, int writes) => CheckFile(ToRuby(io), reads != 0, writes != 0);

    public static int rb_io_descriptor(long io)
    {
        bool has;
        using (new Outside())
            has = Responds(ToRuby(io), "fileno");
        return has ? (int)rb_num2int(Invoke(io, "fileno")) : throw Err(CTypeError, $"expected IO or #fileno, {ClassOf(ToRuby(io)).Real().Name} given");
    }

    /// <summary>For rb_wait_for_single_fd: the events that have happened, 0 after the time, or -1 if there is no such file.</summary>
    public static long boule_wait_for_file(int file, int events, double seconds)
    {
        long timeout = ToC(seconds < 0 ? Nil : (Value)seconds);
        if (file < 0)
        {
            Nothing(timeout); // as poll does
            return 0;
        }
        long io;
        try
        {
            io = Invoke(ToC(CObject.K["IO"].O), "for_fd", ToC((Value)(long)file));
        }
        catch (RubyError e) when (ClassOf(e.Exc).Name == "Errno::EBADF")
        {
            return -1;
        }
        Invoke(io, "autoclose=", ToC((Value)false));
        long result = Invoke(io, "wait", ToC((Value)(long)events), timeout);
        return ToRuby(result) is { IsInt: true } n ? n.N : 0;
    }
}

/// <summary>A function that C runs without the lock of the extensions, in this thread.</summary>
sealed class Waiting(ExtensionCode code, nint unblock, nint data)
{
    /// <summary>The one that was started last. There can be several: the function can call Ruby code, and that another one.</summary>
    [ThreadStatic]
    static Waiting last;

    const nint WithSignal = -1; // RUBY_UBF_IO and RUBY_UBF_PROCESS

    /// <summary>CRuby sends it as often, because a signal just before a call of the system does not end that.</summary>
    const int Again = 10;

    readonly ThreadObj thread = ThreadObj.Current;
    readonly int depth = Handles.Depth;
    readonly CallFrame frame = CallFrame.Current;
    readonly nint system = unblock == WithSignal && !OperatingSystem.IsWindows() ? SlowCall.Self() : 0;
    Waiting outer;
    bool active; // used with the lock on this. So C has not left the function, and what it uses is there, while Unblock runs
    Timer timer;

    /// <summary>False if another thread already wants something from this one.</summary>
    internal bool Start()
    {
        // An error can have left the function of an outer one, together with the functions of C around it
        while (last != null && (last.depth > depth || last.depth == depth && last.frame != frame))
            last = last.outer;
        if (!Activate())
            return false;
        (outer, last) = (last, this);
        return true;
    }

    bool Activate()
    {
        thread.Blocks();
        lock (this)
            active = true;
        if (unblock == 0)
            return true;
        Interlocked.Exchange(ref thread.EndOfWait, Unblock); // and then look, since the other thread does it the other way round
        if (!thread.Flagged)
            return true;
        Deactivate();
        return false;
    }

    void Deactivate()
    {
        thread.Unblock();
        if (unblock != 0)
            thread.EndOfWait = null;
        lock (this)
        {
            active = false;
            timer?.Dispose();
            timer = null;
        }
    }

    internal static void End()
    {
        last.Deactivate();
        last = last.outer;
    }

    internal static void Pause()
    {
        if (last is { active: true } w)
            w.Deactivate();
    }

    internal static void Resume()
    {
        if (last is { active: false } w && w.depth == Handles.Depth && !w.Activate())
        {
            // C cannot be left here, so it goes on, and is told at once to end
            w.thread.Blocks();
            lock (w)
                w.active = true;
            w.thread.EndOfWait = w.Unblock;
            w.Unblock();
        }
    }

    void Unblock()
    {
        lock (this)
        {
            if (!active)
                return;
            if (unblock != WithSignal)
                code.Call(unblock, data);
            else if (system != 0)
                timer ??= new Timer(_ => Signal(), null, 0, Again);
        }
    }

    void Signal()
    {
        lock (this)
            if (active)
                SlowCall.Wake(system);
    }
}
