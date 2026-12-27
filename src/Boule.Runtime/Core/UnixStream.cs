using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Boule.Runtime;

/// <summary>
/// A file descriptor, without a buffer. FileStream keeps a position of its own, which other descriptors of the same open file and
/// child processes would not see, and hides error numbers. An IOException from here has the error number as its HResult.
/// </summary>
public class UnixStream(SafeFileHandle file, FileAccess access) : Stream
{
    const int Interrupted = 4;

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    static extern nint UnixRead(SafeFileHandle file, ref byte to, nint count);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    static extern nint UnixWrite(SafeFileHandle file, ref byte from, nint count);

    [DllImport("libc", EntryPoint = "lseek", SetLastError = true)]
    static extern long UnixSeek(SafeFileHandle file, long offset, int whence);

    [DllImport("libc", EntryPoint = "ftruncate", SetLastError = true)]
    static extern int UnixTruncate(SafeFileHandle file, long length);

    [DllImport("libc", EntryPoint = "pread", SetLastError = true)]
    static extern nint UnixReadAt(SafeFileHandle file, ref byte to, nint count, long offset);

    [DllImport("libc", EntryPoint = "pwrite", SetLastError = true)]
    static extern nint UnixWriteAt(SafeFileHandle file, ref byte from, nint count, long offset);

    static int UnixControl(int file, int command, int argument) => SystemCalls.Control(file, command, argument);

    /// <summary>The struct pollfd.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Waiting
    {
        public int File;
        public short Events,
            Seen;
    }

    [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
    static extern unsafe int UnixPoll(Waiting* files, nuint count, int milliseconds);

    internal const short Readable = 1, // POLLIN
        Urgent = 2, // POLLPRI
        Writable = 4, // POLLOUT
        Broken = 0x38; // POLLERR, POLLHUP and POLLNVAL

    /// <summary>A pipe that wakes those who wait. Closing its second end does that, for all of them and for good.</summary>
    internal sealed class Alarm : IDisposable
    {
        public readonly SafeFileHandle Waits,
            Rings;

        public unsafe Alarm()
        {
            var ends = stackalloc int[2];
            if (SystemCalls.Pipe(ends) != 0)
                return; // no descriptors left: then WaitFor looks now and then
            (Waits, Rings) = (new(ends[0], true), new(ends[1], true));
        }

        int rung;

        /// <summary>Wakes those who wait only once: until Quiet.</summary>
        public void Ring()
        {
            if (Rings != null && Interlocked.Exchange(ref rung, 1) == 0) // or the pipe could become full
                UnixWrite(Rings, ref MemoryMarshal.GetReference("!"u8), 1);
        }

        /// <summary>After Ring. Only for the one who waits, and only when poll says that there is something.</summary>
        public void Quiet()
        {
            Span<byte> rings = stackalloc byte[64];
            UnixRead(Waits, ref rings[0], rings.Length);
            Volatile.Write(ref rung, 0);
        }

        public void Dispose()
        {
            Rings?.Dispose();
            Waits?.Dispose();
        }
    }

    Alarm alarm; // made when somebody has to wait
    volatile bool woken;
    bool? waits; // whether reading and writing may wait: not for files

    public readonly SafeFileHandle Handle = file;

    /// <summary>How many seconds Read and Write wait before they throw a TimeoutException.</summary>
    public double Patience = double.PositiveInfinity;

    /// <summary>For standard output and error: Write is one call, and nothing interrupts it.</summary>
    public bool Steady { get; init; }

    /// <summary>Whether this is a socket that waits for connections. Read and Write then fail instead of waiting.</summary>
    public bool Listens { get; set; }

    /// <summary>Reads once, as the system does it. A negative number is that of an error.</summary>
    protected virtual nint Take(Span<byte> to) =>
        UnixRead(Handle, ref MemoryMarshal.GetReference(to), to.Length) is >= 0 and var n ? n : -Marshal.GetLastPInvokeError();

    /// <summary>Writes once, in the same way.</summary>
    protected virtual nint Give(ReadOnlySpan<byte> from) =>
        UnixWrite(Handle, ref MemoryMarshal.GetReference(from), from.Length) is >= 0 and var n ? n : -Marshal.GetLastPInvokeError();

    /// <summary>A stream of the same kind for another descriptor that stands for the same.</summary>
    internal virtual UnixStream Like(SafeFileHandle other, FileAccess access) => new(other, access);

    /// <summary>The descriptor for somebody who closes it from now on, in place of this stream.</summary>
    internal virtual SafeFileHandle HandOver() => Handle;

    /// <summary>Whether the descriptor is closed when nobody uses this any more.</summary>
    internal virtual void CloseWhenLost(bool closes)
    {
        if (closes)
            GC.ReRegisterForFinalize(Handle);
        else
            GC.SuppressFinalize(Handle);
    }

    static IOException Failure(int error) => new(Marshal.GetPInvokeErrorMessage(error), error);

    /// <summary>Makes the threads that wait in Read and Write return, with nothing done. Until Resume, others do not wait either.</summary>
    public void Wake()
    {
        woken = true;
        Interlocked.MemoryBarrier(); // either this sees the alarm, or the one who makes it sees woken
        alarm?.Rings?.Dispose();
    }

    /// <summary>Whether Read and Write do nothing.</summary>
    public bool Woken => woken;

    /// <summary>Undoes Wake, when no thread is in Read or Write.</summary>
    public void Resume()
    {
        woken = false;
        Interlocked.Exchange(ref alarm, null)?.Dispose();
    }

    /// <summary>
    /// Whether the last Read did nothing, because the handler of a signal ran while it waited, and may have read from here or closed this.
    /// </summary>
    public bool Overtaken { get; private set; }

    bool expired; // the terminal is set up not to wait longer for input

    /// <summary>
    /// Waits until the descriptor can be read or written. False if Wake was called, Overtaken or expired. Thread#raise and kill make it throw.
    /// </summary>
    bool WaitFor(short events)
    {
        if (Listens)
            return !woken;
        Span<Waiting> files = stackalloc Waiting[3];
        files[0] = new() { File = (int)Handle.DangerousGetHandle(), Events = events };
        if (Poll(files[..1], 0) > 0)
            return !woken;
        if (alarm == null)
        {
            var mine = new Alarm();
            if (Interlocked.CompareExchange(ref alarm, mine, null) != null)
                mine.Dispose();
        }
        // Wake takes the alarm away only when no thread is here
        files[1] = NumberOf(alarm.Waits);
        int patience = alarm.Waits == null ? 100 : -1;
        double limit = events == Readable && Terminal.Patience(files[0].File) is { } least && least < Patience ? least : double.PositiveInfinity;
        long end = ThreadObj.In(Math.Min(limit, Patience));
        var me = ThreadObj.Known;
        int trapped = me?.Trapped ?? 0;
        while (!woken)
        {
            int n = Await(files, end, patience, me == null ? null : () => me.Trapped != trapped);
            if (n > 0)
                return !woken;
            if (n < 0)
            {
                Overtaken = events == Readable;
                if (Overtaken || Handle.IsClosed)
                    return false;
                trapped = me.Trapped;
            }
            else if (ThreadObj.Over(end))
                return double.IsFinite(limit) ? !(expired = true) : throw new TimeoutException();
        }
        return false;
    }

    static Waiting NumberOf(SafeFileHandle alarm) =>
        new() { File = alarm == null ? -1 : (int)alarm.DangerousGetHandle(), Events = Readable }; // poll passes over negative numbers

    static unsafe int Poll(Span<Waiting> files, int milliseconds)
    {
        if (OperatingSystem.IsMacOS())
            return Select(files, milliseconds);
        fixed (Waiting* first = files)
            return UnixPoll(first, (nuint)files.Length, milliseconds);
    }

    /// <summary>The variant without a limit for the numbers of descriptors.</summary>
    [DllImport("libc", EntryPoint = "select$DARWIN_EXTSN", SetLastError = true)]
    static extern unsafe int MacSelect(int count, uint* read, uint* write, uint* urgent, long* time);

    /// <summary>
    /// The same for macOS with select, as in CRuby. Its poll does not tell about the end of a named pipe, has one answer for a descriptor that
    /// is there twice, and cannot wait for some devices.
    /// </summary>
    static unsafe int Select(Span<Waiting> files, int milliseconds)
    {
        const int bits = 32,
            enough = 96, // words on the stack, for 1024 descriptors
            invalid = 0x20, // POLLNVAL
            badDescriptor = 9, // EBADF
            getDescriptorFlags = 1; // F_GETFD
        int count = 0;
        foreach (ref var file in files)
        {
            file.Seen = 0;
            count = Math.Max(count, file.File + 1);
        }
        int words = (count + bits - 1) / bits;
        Span<uint> sets = words * 3 <= enough ? stackalloc uint[enough] : new uint[words * 3];
        sets.Clear();
        ReadOnlySpan<short> kinds = [Readable, Writable, Urgent];
        foreach (var file in files)
            for (int kind = 0; kind < kinds.Length; kind++)
                if (file.File >= 0 && (file.Events & kinds[kind]) != 0)
                    sets[kind * words + file.File / bits] |= 1u << file.File % bits;
        var time = stackalloc long[2]; // struct timeval, whose second part has 32 bits
        (time[0], time[1]) = (milliseconds / 1000, milliseconds % 1000 * 1000);
        int result;
        fixed (uint* first = sets)
            result = MacSelect(count, first, first + words, first + 2 * words, milliseconds < 0 ? null : time);
        int error = result < 0 ? Marshal.GetLastPInvokeError() : 0;
        if (result == 0 || error != 0 && error != badDescriptor)
            return result;
        int ready = 0;
        foreach (ref var file in files)
        {
            if (file.File < 0)
                continue;
            if (error != 0)
                file.Seen = (short)(SystemCalls.Control(file.File, getDescriptorFlags, 0) < 0 ? invalid : 0);
            else
                for (int kind = 0; kind < kinds.Length; kind++)
                    if ((file.Events & kinds[kind]) != 0 && (sets[kind * words + file.File / bits] >> file.File % bits & 1) != 0)
                        file.Seen |= kinds[kind];
            if (file.Seen != 0)
                ready++;
        }
        return ready;
    }

    /// <summary>
    /// Waits until something can be done with one of the descriptors. Thread#raise and kill make it throw.
    /// </summary>
    /// <returns>How many are ready. 0 if the time is over, -1 because of stop.</returns>
    /// <param name="files">The last one is left free for the alarm of the thread.</param>
    /// <param name="end">A time as ThreadObj.In gives it.</param>
    /// <param name="patience">After that many milliseconds this returns false, unless it is -1.</param>
    /// <param name="stop">Whether not to wait any more. Asked before each wait; ThreadObj.Unpark ends one.</param>
    internal static int Await(Span<Waiting> files, long end, int patience = -1, Func<bool> stop = null)
    {
        var me = ThreadObj.Known;
        var own = me?.Bell;
        files[^1] = NumberOf(own?.Waits);
        bool once = patience >= 0;
        if (!once && (me == null ? stop != null : own.Waits == null))
            patience = 100;
        try
        {
            while (true)
            {
                me?.Block();
                if (stop?.Invoke() == true)
                    return -1;
                long left = ThreadObj.MillisecondsTo(end);
                int limit = left < 0 ? patience : (int)Math.Min(left, patience < 0 ? int.MaxValue : patience);
                int n = Poll(files, limit);
                if (n < 0 && Marshal.GetLastPInvokeError() is not Interrupted and var error)
                    throw Failure(error);
                if (n > 0)
                {
                    if (files[^1].Seen != 0)
                    {
                        own.Quiet();
                        n--;
                    }
                    if (n > 0)
                        return n;
                }
                if (ThreadObj.Over(end) || once && n == 0)
                    return 0;
            }
        }
        finally
        {
            me?.Unblock();
        }
    }

    bool Waits => waits ??= !Steady && !CanSeek;

    /// <summary>After a call that failed: returns if it is to be tried again.</summary>
    void Retry(int error, short events)
    {
        if (error == SystemCalls.Again)
        {
            // whoever shares the terminal or pipe with this process made it non-blocking, or this process itself for read_nonblock
            if (!Steady)
                WaitFor(events);
            else
                Poll([new() { File = (int)Handle.DangerousGetHandle(), Events = events }], -1);
        }
        else if (error != Interrupted)
            throw Failure(error);
    }

    /// <summary>Reads once. 0 at the end, if another thread called Wake, if this is Overtaken, or if a terminal does not wait.</summary>
    public override int Read(Span<byte> to)
    {
        Overtaken = expired = false;
        if (to.IsEmpty)
            return 0;
        while (!Overtaken && !expired && (!Waits || WaitFor(Readable)))
        {
            var n = Take(to);
            if (n >= 0)
                return (int)n;
            Retry((int)-n, Readable);
        }
        return 0;
    }

    /// <summary>Sets the flag O_NONBLOCK, which all have who share the open file, also in other processes.</summary>
    public static bool SetNonBlocking(SafeFileHandle file, bool on) =>
        RT.Held(
            file,
            number =>
            {
                const int getFlags = 3,
                    setFlags = 4;
                int flags = UnixControl(number, getFlags, 0);
                int wanted = on ? flags | NonBlocking : flags & ~NonBlocking;
                return flags >= 0 && (flags == wanted || UnixControl(number, setFlags, wanted) >= 0);
            }
        );

    static readonly int NonBlocking = RT.NonBlocking;

    /// <summary>Reads what is there, without waiting. 0 at the end, -1 if there is nothing yet.</summary>
    public int ReadNow(Span<byte> to)
    {
        SetNonBlocking(Handle, true);
        return Now(Take(to));
    }

    /// <summary>Writes as much as there is room for, without waiting. -1 if there is none.</summary>
    public int WriteNow(ReadOnlySpan<byte> from)
    {
        SetNonBlocking(Handle, true);
        return Now(Give(from));
    }

    /// <summary>
    /// Waits until there is room, and then writes as much as the system takes at once. That is everything unless the file has O_NONBLOCK.
    /// </summary>
    public int WriteOnce(ReadOnlySpan<byte> from)
    {
        const int getFlags = 3;
        if (!Waits || (UnixControl((int)Handle.DangerousGetHandle(), getFlags, 0) & NonBlocking) == 0)
        {
            Write(from);
            return Written;
        }
        while (WaitFor(Writable))
            if (WriteNow(from) is >= 0 and var n)
                return n;
        return 0;
    }

    static int Now(nint result) =>
        result >= 0 ? (int)result
        : -result == SystemCalls.Again ? -1
        : throw Failure((int)-result);

    /// <summary>Reads once, somewhere else than at the position.</summary>
    public int ReadAt(Span<byte> to, long offset)
    {
        while (!to.IsEmpty)
        {
            var n = UnixReadAt(Handle, ref MemoryMarshal.GetReference(to), to.Length, offset);
            if (n >= 0)
                return (int)n;
            if (Marshal.GetLastPInvokeError() is not Interrupted and var error)
                throw Failure(error);
        }
        return 0;
    }

    /// <summary>
    /// Reads or writes as IO::Buffer does it: a call is only repeated until least bytes are done, and an error is a negative number. Like any
    /// other program, this waits unless the file has O_NONBLOCK.
    /// </summary>
    public unsafe long Transfer(byte* at, nuint size, nuint least, bool write)
    {
        const int getFlags = 3,
            part = 4096; // see Write
        bool waits = Waits && (UnixControl((int)Handle.DangerousGetHandle(), getFlags, 0) & NonBlocking) == 0;
        nuint total = 0;
        if (!write)
            expired = false;
        while (true)
        {
            if (waits && !WaitFor(write ? Writable : Readable))
            {
                ObjectDisposedException.ThrowIf(Handle.IsClosed, this); // by the handler of a signal
                if (woken || expired && !write)
                    break;
                continue; // after another handler there is nothing to look at again
            }
            int now = (int)Math.Min(size, (nuint)(write && waits ? part : 1 << 30));
            nint n = write ? Give(new(at, now)) : Take(new(at, now));
            if (n == -Interrupted)
                continue;
            if (n < 0)
                return n;
            total += (nuint)n;
            at += n;
            size -= (nuint)n;
            if (n == 0 || total >= least && !(write && waits && size > 0))
                break;
        }
        return (long)total;
    }

    /// <summary>Like Transfer, but at a position in the file, which does not change that of the descriptor.</summary>
    public static unsafe long TransferAt(SafeFileHandle file, byte* at, nuint size, nuint least, long position, bool write)
    {
        if (OperatingSystem.IsWindows())
        {
            int part = (int)Math.Min(size, 1 << 30);
            if (write)
                RandomAccess.Write(file, new ReadOnlySpan<byte>(at, part), position);
            return write ? part : RandomAccess.Read(file, new Span<byte>(at, part), position);
        }
        nuint total = 0;
        while (true)
        {
            var n = write ? UnixWriteAt(file, ref *at, (nint)size, position) : UnixReadAt(file, ref *at, (nint)size, position);
            if (n < 0 && Marshal.GetLastPInvokeError() is var error)
            {
                if (error == Interrupted)
                    continue;
                return -error;
            }
            total += (nuint)n;
            if (n == 0 || total >= least)
                return (long)total;
            at += n;
            size -= (nuint)n;
            position += n;
        }
    }

    /// <summary>How much the last call of Write has written, for when it failed.</summary>
    public int Written { get; private set; }

    /// <summary>Writes everything, unless another thread calls Wake or the handler of a signal closes this.</summary>
    public override void Write(ReadOnlySpan<byte> from)
    {
        // a pipe that can be written has room for that much, so write does not wait, where nothing could wake it
        const int part = 4096,
            getFlags = 3;
        // where write never waits, as with sockets, the system takes as much as it has room for
        bool careful = from.Length > part && Waits && (UnixControl((int)Handle.DangerousGetHandle(), getFlags, 0) & NonBlocking) == 0;
        int done = Written = 0; // the handler of a signal may call this, too
        while (!from.IsEmpty && !Handle.IsClosed && (!Waits || WaitFor(Writable)))
        {
            var n = Give(careful ? from[..Math.Min(part, from.Length)] : from);
            if (n >= 0)
            {
                Written = done += (int)n;
                from = from[(int)n..];
            }
            else
                Retry((int)-n, Writable);
        }
        Written = done;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long position = UnixSeek(Handle, offset, (int)origin);
        return position >= 0 ? position : throw Failure(Marshal.GetLastPInvokeError());
    }

    public override void SetLength(long value)
    {
        while (UnixTruncate(Handle, value) != 0)
            if (Marshal.GetLastPInvokeError() is not Interrupted and var error)
                throw Failure(error);
    }

    public override long Position
    {
        get => Seek(0, SeekOrigin.Current);
        set => Seek(value, SeekOrigin.Begin);
    }

    public override bool CanRead => (access & FileAccess.Read) != 0;
    public override bool CanWrite => (access & FileAccess.Write) != 0;
    public override bool CanSeek => UnixSeek(Handle, 0, (int)SeekOrigin.Current) >= 0;
    public override long Length => RandomAccess.GetLength(Handle);

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Flush() { }

    protected override void Dispose(bool disposing)
    {
        if (!disposing)
            return;
        Handle.Dispose();
        Interlocked.Exchange(ref alarm, null)?.Dispose();
    }
}
