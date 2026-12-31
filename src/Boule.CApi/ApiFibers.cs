using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

// What c/scheduler.c needs for schedulers of Fibers and for IO::Buffer
public static unsafe partial class Api
{
    /// <summary>The scheduler that the Fiber which a thread runs has to ask instead of waiting, or nil.</summary>
    /// <param name="thread">0 for this one.</param>
    public static long boule_scheduler(long thread) => ToC(thread == 0 ? SchedulerNow : SchedulerOf((ThreadObj)ToRuby(thread).O));

    /// <summary>From now on a scheduler does something with an IO, and IO#close can end that.</summary>
    public static void boule_scheduler_uses(long scheduler, long io) => BeginUse(ToRuby(scheduler), ToRuby(io));

    /// <summary>The end of that, also after an error. Whether the IO was closed meanwhile.</summary>
    public static int boule_scheduler_used()
    {
        using var _ = new Outside();
        return EndUse() ? 1 : 0;
    }

    /// <summary>The error that says so.</summary>
    public static void boule_closed_elsewhere() => throw IoFile.ClosedElsewhere();

    /// <summary>The signal that ends calls of the system.</summary>
    public static int boule_wake_signal() => OperatingSystem.IsWindows() ? 0 : SlowCall.Signal;

    /// <param name="at">Memory of C, or 0 for new memory with zeros.</param>
    public static long boule_buffer_new(long at, long size, int flags)
    {
        var b = NewBuffer(CBuffer);
        if (at == 0)
            b.Allocate((nuint)size, flags);
        else
            (b.Part, b.Flags) = (new(new NativeMemoryBlock((nint)at), 0, (nuint)size, (flags & BufferObj.ReadOnly) != 0), flags);
        return ToC(b);
    }

    /// <summary>Where the bytes of a buffer are and how many. Returns its flags.</summary>
    /// <param name="use">1 to read them, 2 to write, and 0 not to raise an error if it has lost them.</param>
    public static int boule_buffer_bytes(long self, int use, long at, long size)
    {
        var b = BufferFrom(ToRuby(self));
        var part = use switch
        {
            1 => ForReading(b),
            2 => ForWriting(b),
            _ => b.Part.IsValid ? b.Part : BufferPart.None,
        };
        (*(long*)at, *(long*)size) = (0, 0);
        if (part.IsNull)
            return 0;
        (*(long*)at, *(long*)size) = (
            part.Memory switch
            {
                BufferObj whole => whole.Address + (nint)part.Offset,
                RString s => boule_str_ptr(ToC(s)) + (nint)part.Offset,
                _ => b.Address,
            },
            (long)part.Size
        );
        return b.Flags;
    }

    /// <param name="what">1 to lock a buffer, 0 to unlock it.</param>
    /// <returns>Whether that was possible.</returns>
    public static int boule_buffer_lock(long self, int what)
    {
        var b = BufferFrom(ToRuby(self));
        if (what != 0)
            return b.TryLock() ? 1 : 0;
        bool was = b.Has(BufferObj.Locked);
        b.Unlock();
        return was ? 1 : 0;
    }

    /// <summary>For the errors of buffers.</summary>
    public static long boule_buffer_locked_error() => ToC(CLockedError);
}
