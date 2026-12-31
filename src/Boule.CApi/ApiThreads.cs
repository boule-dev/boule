using System.Runtime.InteropServices;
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

    /// <summary>For rb_io_bufwrite.</summary>
    public static void boule_write_bytes(long io, long p, long n)
    {
        var v = ToRuby(io);
        CheckFile(v, false, true);
        using var _ = new Outside();
        WriteBytes(v, new ReadOnlySpan<byte>((byte*)p, checked((int)n)));
    }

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
        if (file >= 0 && events != 0 && SchedulerNow.IsNil)
        {
            // Without an IO, which would be a new one each time: eventmachine comes here for each round of its loop
            Span<UnixStream.Waiting> one = [new() { File = file, Events = (short)events }, default];
            if (!WaitFor(one, ThreadObj.In(seconds)))
                return 0;
            return (one[0].Seen & Invalid) != 0 ? -1 : Ready(one[0]);
        }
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

    /// <summary>
    /// For rb_thread_fd_select: waits as select does, but for files with any number, and other threads can end it.
    /// </summary>
    /// <param name="count">How many bits the sets have. They are whole words of 64 bits, as C has them on all the machines that Boule knows.</param>
    /// <param name="read">The address of a set, or 0. What is ready stays in it.</param>
    /// <param name="seconds">Negative to wait for as long as it takes.</param>
    /// <returns>How many are ready, in all sets together, or -1 if a file is not open.</returns>
    public static int boule_select(int count, long read, long write, long urgent, double seconds)
    {
        const int bits = 64;
        int words = (count + bits - 1) / bits;
        Span<nint> sets = [(nint)read, (nint)write, (nint)urgent];
        ReadOnlySpan<short> wanted = [UnixStream.Readable, UnixStream.Writable, UnixStream.Urgent];

        var files = new List<UnixStream.Waiting>();
        for (int file = 0; file < count; file++)
        {
            short events = 0;
            for (int i = 0; i < sets.Length; i++)
                if (sets[i] != 0 && (((ulong*)sets[i])[file / bits] >> file % bits & 1) != 0)
                    events |= wanted[i];
            if (events != 0)
                files.Add(new() { File = file, Events = events });
        }
        files.Add(default); // for the alarm of the thread
        var all = CollectionsMarshal.AsSpan(files);
        long end = ThreadObj.In(seconds);
        int n = 0;
        while (n == 0)
        {
            bool over = !WaitFor(all, end);
            foreach (ref var file in all[..^1])
            {
                if (over)
                    file.Seen = 0;
                if ((file.Seen & Invalid) != 0)
                    return -1;
                int before = n;
                for (int i = 0; i < sets.Length; i++)
                    if ((Ready(file) & file.Events & wanted[i]) != 0)
                        n++;
                if (file.Seen != 0 && n == before)
                    file.File = -1; // poll tells about its end, which nobody asked for, and would do so again at once
            }
            if (over)
                break;
        }

        foreach (var set in sets)
            if (set != 0)
                new Span<ulong>((void*)set, words).Clear();
        foreach (var file in all[..^1])
            for (int i = 0; i < sets.Length; i++)
                if (file.File >= 0 && (Ready(file) & file.Events & wanted[i]) != 0)
                    ((ulong*)sets[i])[file.File / bits] |= 1UL << file.File % bits;
        return n;
    }

    const short Invalid = 0x20, // POLLNVAL
        HungUp = 0x10; // POLLHUP

    /// <summary>What select of Linux takes for ready, also if nobody asked for it: the end of a connection only for reading, an error for writing as well.</summary>
    static int Ready(in UnixStream.Waiting file)
    {
        int ready = file.Seen & (UnixStream.Readable | UnixStream.Urgent | UnixStream.Writable);
        if ((file.Seen & HungUp) != 0)
            ready |= UnixStream.Readable;
        if ((file.Seen & UnixStream.Failed) != 0)
            ready |= UnixStream.Readable | UnixStream.Writable;
        return ready;
    }

    /// <summary>False if the time is over. Raises what other threads want this one to raise, even if a file is ready.</summary>
    /// <param name="files">The last one is left free.</param>
    static bool WaitFor(Span<UnixStream.Waiting> files, long end)
    {
        using var _ = new Outside();
        try
        {
            ThreadObj.Current.Check(true);
            bool any = UnixStream.Await(files, end) != 0;
            ThreadObj.Current.Check(true);
            return any;
        }
        catch (IOException e)
        {
            throw SystemError(e, "");
        }
    }

    /// <summary>Kernel#sleep, but a scheduler of Fibers is not asked. Negative to sleep until another thread wakes this one.</summary>
    public static void boule_sleep(double seconds)
    {
        using var _ = new Outside();
        ThreadObj.Current.Sleep(ThreadObj.In(seconds), false);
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
