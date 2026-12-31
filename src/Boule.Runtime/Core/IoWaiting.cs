using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>A thread that waits until something can be done with one of several files: IO.select, and IO#wait.</summary>
sealed class IoWait : IDisposable
{
    /// <summary>What to wait for, with the numbers of IO::READABLE, PRIORITY and WRITABLE. Those of poll are the same.</summary>
    public const int Readable = UnixStream.Readable,
        Priority = UnixStream.Urgent,
        Writable = UnixStream.Writable;

    static readonly List<IoWait> all = [];
    static volatile bool some;

    readonly List<(IoFile File, Descriptor Handle, int Events)> wanted = [];
    readonly ThreadObj thread = ThreadObj.Known;

    /// <returns>A number for Seen.</returns>
    public int Add(IoFile file, Descriptor handle, int events)
    {
        bool held = false;
        try
        {
            handle.DangerousAddRef(ref held); // so that its number does not go to another file
        }
        catch (ObjectDisposedException)
        {
            throw RT.IoError("closed stream");
        }
        wanted.Add((file, handle, events));
        return wanted.Count - 1;
    }

    public int Count => wanted.Count;

    UnixStream.Waiting[] files = [];

    /// <summary>Which of the events have come. As with select(2), a lost connection or an error counts for reading and writing.</summary>
    public int Seen(int at)
    {
        const int error = 8, // POLLERR
            hungUp = 16; // POLLHUP
        int seen = files[at].Seen;
        if ((seen & (error | hungUp)) != 0)
            seen |= Readable;
        if ((seen & error) != 0)
            seen |= Writable;
        if (HasFailed(at))
            seen |= Priority;
        return seen & wanted[at].Events;
    }

    /// <summary>Whether a connection could not be made, which only Windows tells in this way.</summary>
    public bool HasFailed(int at) => OperatingSystem.IsWindows() && (files[at].Seen & UnixStream.Failed) != 0;

    bool AnyClosed()
    {
        foreach (var (file, _, _) in wanted)
            if (file.IsClosed)
                return true;
        return false;
    }

    /// <summary>False if the time is over.</summary>
    /// <param name="end">A moment as ThreadObj.In gives it.</param>
    public bool Wait(long end)
    {
        files = new UnixStream.Waiting[wanted.Count + 1];
        for (int i = 0; i < wanted.Count; i++)
            files[i] = new() { File = wanted[i].Handle.Number, Events = (short)wanted[i].Events };
        lock (all)
        {
            all.Add(this);
            some = true;
        }
        try
        {
            int n = UnixStream.Await(files, end, stop: AnyClosed);
            if (n < 0)
                throw IoFile.ClosedElsewhere();
            const int invalid = 32; // POLLNVAL
            foreach (var file in files)
                if ((file.Seen & invalid) != 0)
                    throw RT.SystemError(9, ""); // EBADF
            return n > 0;
        }
        catch (IOException e)
        {
            throw RT.SystemError(e, "");
        }
        finally
        {
            lock (all)
            {
                all.Remove(this);
                some = all.Count > 0;
            }
        }
    }

    /// <summary>Wakes those who wait for a file that is being closed.</summary>
    public static void Wake(IoFile file)
    {
        Interlocked.MemoryBarrier(); // either this sees the one who waits, or that one sees that the file is closed
        if (!some)
            return;
        lock (all)
            foreach (var wait in all)
                if (wait.wanted.Exists(x => x.File == file))
                    wait.thread?.Unpark(); // others look now and then
    }

    public void Dispose()
    {
        foreach (var (_, handle, _) in wanted)
            handle.DangerousRelease();
    }
}

// IO.select, IO#wait and the methods that do not wait.
public static partial class RT
{
    /// <summary>The errors of read_nonblock and write_nonblock, which programs rescue as IO::WaitReadable and IO::WaitWritable.</summary>
    static RClass readWouldBlock,
        writeWouldBlock;

    static RubyError WouldBlock(bool reads)
    {
        var e = Err(reads ? readWouldBlock : writeWouldBlock, $"{SystemCalls.Message(SystemCalls.Again)} - {(reads ? "read" : "write")} would block");
        IvPut(e.Exc, "@__errno", (long)SystemCalls.Again);
        return e;
    }

    /// <summary>The option exception: false.</summary>
    static bool WantsException(RHash options)
    {
        if (options == null)
            return true;
        var unknown = options.Keys().Where(k => k.O != RSymbol.Get("exception")).ToArray();
        if (unknown.Length > 0)
            throw Err(CArgumentError, $"unknown keyword{(unknown.Length > 1 ? "s" : "")}: {string.Join(", ", unknown.Select(Inspect))}");
        if (!options.Try(RSymbol.Get("exception"), out var given))
            return true;
        return given.O == TrueO ? true
            : given.O == FalseO ? false
            : throw Err(CArgumentError, "expected true or false as exception: " + Inspect(given));
    }

    static IoObj IoFrom(Value v) => TryConvert<IoObj>(v, "to_io", "IO", false)?.O as IoObj ?? throw NoConversion(v, "IO");

    static Value Select(Value[] a)
    {
        var limit = a.Length > 3 ? a[3] : Nil;
        double seconds = limit.IsNil || limit.IsFlo && double.IsPositiveInfinity(limit.D) ? double.PositiveInfinity : Interval(limit);
        // the objects of the program, and their numbers in the IoWait
        var lists = new List<(Value Object, int First, int Second)>[3];
        using var wait = new IoWait();
        bool pending = false;
        for (int kind = 0; kind < lists.Length; kind++)
        {
            lists[kind] = [];
            if (a.Length <= kind || a[kind].IsNil)
                continue;
            if (a[kind].O is not RArray list)
                throw Err(CTypeError, $"wrong argument type {ClassOf(a[kind]).Real().Label} (expected Array)");
            foreach (var x in list.ToArray())
            {
                var file = OpenFileOf(IoFrom(x));
                int events = kind switch
                {
                    0 => IoWait.Readable,
                    1 => IoWait.Writable,
                    _ => IoWait.Priority,
                };
                bool ahead = kind == 0 && file.HasUnread;
                pending |= ahead;
                int first = wait.Add(file, HandleOf(kind == 1 ? file.Sink : file.Inner), events),
                    second = kind == 2 && file.Sink != file.Inner ? wait.Add(file, HandleOf(file.Sink), events) : -1;
                lists[kind].Add((x, ahead ? -1 : first, second));
            }
        }
        if (!wait.Wait(ThreadObj.In(pending ? 0 : seconds)) && !pending)
            return Nil;
        // a connection that failed cannot be written to: Windows only tells those who ask for errors, and programs rely on that
        if (OperatingSystem.IsWindows())
            lists[1].RemoveAll(x => lists[2].Exists(other => other.Object.O == x.Object.O && wait.HasFailed(other.First)));
        return new RArray(
            Array.ConvertAll(
                lists,
                list => (Value)new RArray([.. list.Where(x => x.First < 0 || wait.Seen(x.First) != 0 || x.Second >= 0 && wait.Seen(x.Second) != 0).Select(x => x.Object)])
            )
        );
    }

    /// <summary>Waits for one IO. Returns the events that have come, or 0 if the time is over.</summary>
    /// <param name="raises">Whether the end of the time is an error.</param>
    internal static int WaitForIo(Value io, int events, Value limit, bool raises = false)
    {
        double seconds = limit.IsNil ? double.PositiveInfinity : Interval(limit);
        var file = OpenFileOf(io);
        if (WouldWait.Current is { } attempt && attempt.File == file)
            throw new WouldWait(events) { Limit = limit, Raises = raises };
        long end = ThreadObj.In(seconds);
        using var wait = new IoWait();
        if (file.Sink == file.Inner || (events & IoWait.Writable) == 0)
            wait.Add(file, HandleOf(file.Inner), events);
        else
        {
            wait.Add(file, HandleOf(file.Sink), IoWait.Writable);
            if (events != IoWait.Writable)
                wait.Add(file, HandleOf(file.Inner), events & ~IoWait.Writable);
        }
        return !wait.Wait(end) ? raises ? throw IoFile.TimedOut() : 0 : wait.Seen(0) | (wait.Count > 1 ? wait.Seen(1) : 0);
    }

    static int WaitMode(RSymbol mode) =>
        mode.Name switch
        {
            "r" or "read" or "readable" => IoWait.Readable,
            "w" or "write" or "writable" => IoWait.Writable,
            "rw" or "read_write" or "readable_writable" => IoWait.Readable | IoWait.Writable,
            _ => throw Err(CArgumentError, "unsupported mode: " + mode.Name),
        };

    static void DefineIoWaiting()
    {
        var io = CIO;
        var errno = (RClass)CObject.K["Errno"].O;
        foreach (var (name, what) in new[] { ("WaitReadable", "EAGAIN"), ("WaitWritable", "EAGAIN"), ("WaitReadable", "EINPROGRESS"), ("WaitWritable", "EINPROGRESS") })
        {
            if (!io.K.ContainsKey(name))
                io.K[name] = new RClass("IO::" + name, null, true);
            var c = new RClass($"IO::{what}{name}", (RClass)errno.K[what].O);
            c.Inc.Add((RClass)io.K[name].O);
            io.K[what + name] = c;
        }
        readWouldBlock = (RClass)(io.K["EWOULDBLOCKWaitReadable"] = io.K["EAGAINWaitReadable"]).O;
        writeWouldBlock = (RClass)(io.K["EWOULDBLOCKWaitWritable"] = io.K["EAGAINWaitWritable"]).O;
        io.K["TimeoutError"] = new RClass("IO::TimeoutError", (RClass)CObject.K["IOError"].O);
        io.K["READABLE"] = (long)IoWait.Readable;
        io.K["PRIORITY"] = (long)IoWait.Priority;
        io.K["WRITABLE"] = (long)IoWait.Writable;

        foreach (var c in new[] { Sing(io), CKernel, Sing(CKernel) })
            DA(c, "select", 1, 4, (s, b, a) => Select(a));
        CKernel.M["select"].V = Vis.Private;

        DK(io, "read_nonblock", (s, b, a) =>
        {
            var options = Keywords(ref a);
            CheckCount(a, 1, 2);
            long count = CountOf(a[0]);
            var buffer = BufferOf(a, 1);
            bool raises = WantsException(options);
            var bytes = FileOf(s).ReadNow(count);
            if (bytes == null)
                return raises ? throw WouldBlock(true) : RSymbol.Get("wait_readable");
            var text = Into(buffer, bytes);
            return bytes.Length > 0 || count == 0 ? text
                : raises ? throw AtEnd()
                : Nil;
        });
        DK(io, "write_nonblock", (s, b, a) =>
        {
            var options = Keywords(ref a);
            CheckCount(a, 1, 1);
            var text = StrOf(a[0]);
            bool raises = WantsException(options);
            long n = FileOf(s).WriteAtOnce(text.Sp);
            return n >= 0 ? n
                : raises ? throw WouldBlock(false)
                : RSymbol.Get("wait_writable");
        });

        void Waits(string name, int events)
        {
            DA(io, name, 0, 1, (s, b, a) =>
            {
                var f = FileOf(s);
                if (events == IoWait.Writable)
                    f.CheckWritable();
                else
                {
                    f.CheckReadable();
                    if (f.HasUnread)
                        return true;
                }
                return WaitForIo(s, events, a.Length > 0 ? a[0] : Nil) != 0 ? s : Nil;
            });
        }
        Waits("wait_readable", IoWait.Readable);
        Waits("wait_writable", IoWait.Writable);
        Waits("wait_priority", IoWait.Priority);
        DN(io, "wait", (s, b, a) =>
        {
            // wait(events, timeout) returns events; the older wait(timeout, mode), in any order, returns the IO
            bool old = a.Length != 2 || a[0].O is RSymbol || a[1].O is RSymbol;
            int events = 0;
            Value? limit = null;
            if (!old)
            {
                events = ToInt(a[0]);
                if (events <= 0)
                    throw Err(CArgumentError, "Events must be positive integer!");
                limit = a[1];
            }
            else
                foreach (var x in a)
                    if (x.O is RSymbol mode)
                        events |= WaitMode(mode);
                    else if (limit != null)
                        throw Err(CArgumentError, "timeout given more than once");
                    else
                    {
                        if (!x.IsNil)
                            Interval(x);
                        limit = x;
                    }
            if (events == 0)
                events = IoWait.Readable;
            if ((events & IoWait.Readable) != 0 && OpenFileOf(s).HasUnread)
                return old ? true : (long)IoWait.Readable;
            int seen = WaitForIo(s, events, limit ?? Nil);
            return seen == 0 ? Nil
                : old ? s
                : (long)seen;
        });

        D0(io, "timeout", s => AnyFileOf(s).Timeout);
        D1(io, "timeout=", (s, a) =>
        {
            double seconds = Truthy(a) ? Interval(a) : double.PositiveInfinity;
            var f = AnyFileOf(s);
            (f.Timeout, f.Patience) = (a, seconds);
            Keep(s, f);
            return s;
        });
    }
}
