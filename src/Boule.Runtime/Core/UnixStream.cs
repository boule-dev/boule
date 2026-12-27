using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Boule.Runtime;

/// <summary>
/// A file descriptor, without a buffer. FileStream keeps a position of its own, which other descriptors of the same open file and
/// child processes would not see, and hides error numbers. An IOException from here has the error number as its HResult.
/// </summary>
public sealed class UnixStream(SafeFileHandle file, FileAccess access) : Stream
{
    const int Interrupted = 4,
        Again = 11,
        MacAgain = 35;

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

    [DllImport("libc", EntryPoint = "pipe")]
    static extern unsafe int UnixPipe(int* ends);

    [DllImport("libc", EntryPoint = "fcntl")]
    static extern int UnixControl(int file, int command, int argument);

    [StructLayout(LayoutKind.Sequential)]
    struct Waiting
    {
        public int File;
        public short Events,
            Seen;
    }

    [DllImport("libc", EntryPoint = "poll", SetLastError = true)]
    static extern unsafe int UnixPoll(Waiting* files, nuint count, int milliseconds);

    const short Readable = 1, // POLLIN
        Writable = 4; // POLLOUT

    /// <summary>A pipe that wakes those who wait. Closing its second end does that, for all of them and for good.</summary>
    internal sealed class Alarm : IDisposable
    {
        public readonly SafeFileHandle Waits,
            Rings;

        public unsafe Alarm()
        {
            var ends = stackalloc int[2];
            if (UnixPipe(ends) != 0)
                return; // no descriptors left: then WaitFor looks now and then
            (Waits, Rings) = (new(ends[0], true), new(ends[1], true));
            const int setDescriptorFlags = 2,
                closeOnExec = 1;
            UnixControl(ends[0], setDescriptorFlags, closeOnExec);
            UnixControl(ends[1], setDescriptorFlags, closeOnExec);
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
    /// Waits until the descriptor can be read or written. False if Wake was called. Thread#raise and kill make it throw.
    /// </summary>
    unsafe bool WaitFor(short events)
    {
        var files = stackalloc Waiting[3];
        files[0] = new() { File = (int)Handle.DangerousGetHandle(), Events = events };
        if (UnixPoll(files, 1, 0) > 0)
            return !woken;
        if (alarm == null)
        {
            var mine = new Alarm();
            if (Interlocked.CompareExchange(ref alarm, mine, null) != null)
                mine.Dispose();
        }
        var me = ThreadObj.Known;
        var (bell, own) = (alarm.Waits, me?.Bell);
        // poll passes over negative numbers
        files[1] = new() { File = bell == null ? -1 : (int)bell.DangerousGetHandle(), Events = Readable };
        files[2] = new() { File = own?.Waits == null ? -1 : (int)own.Waits.DangerousGetHandle(), Events = Readable };
        int patience = bell == null || me != null && own.Waits == null ? 100 : -1;
        try
        {
            while (!woken)
            {
                me?.Block();
                int n = UnixPoll(files, 3, patience);
                if (n <= 0)
                    continue;
                if (files[2].Seen != 0)
                    own.Quiet();
                if (files[0].Seen != 0 || files[1].Seen != 0)
                    return !woken;
            }
            return false;
        }
        finally
        {
            me?.Unblock();
        }
    }

    bool Waits => waits ??= !CanSeek;

    /// <summary>After a call that failed: returns if it is to be tried again.</summary>
    void Retry(short events)
    {
        int error = Marshal.GetLastPInvokeError();
        if (error == (OperatingSystem.IsMacOS() ? MacAgain : Again))
            WaitFor(events); // whoever shares the terminal or pipe with this process made it non-blocking
        else if (error != Interrupted)
            throw Failure(error);
    }

    /// <summary>Reads once. 0 at the end, or if another thread called Wake.</summary>
    public override int Read(Span<byte> to)
    {
        if (to.IsEmpty)
            return 0;
        while (!Waits || WaitFor(Readable))
        {
            var n = UnixRead(Handle, ref MemoryMarshal.GetReference(to), to.Length);
            if (n >= 0)
                return (int)n;
            Retry(Readable);
        }
        return 0;
    }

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

    /// <summary>How much the last call of Write has written, for when it failed.</summary>
    public int Written { get; private set; }

    /// <summary>Writes everything, unless another thread calls Wake.</summary>
    public override void Write(ReadOnlySpan<byte> from)
    {
        // a pipe that can be written has room for that much, so write does not wait, where nothing could wake it
        const int part = 4096;
        Written = 0;
        while (!from.IsEmpty && (!Waits || WaitFor(Writable)))
        {
            var n = UnixWrite(Handle, ref MemoryMarshal.GetReference(from), Waits ? Math.Min(part, from.Length) : from.Length);
            if (n >= 0)
            {
                Written += (int)n;
                from = from[(int)n..];
            }
            else
                Retry(Writable);
        }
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
