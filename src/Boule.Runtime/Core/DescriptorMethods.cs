using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>IO methods that are about the descriptor: pipe, reopen, fcntl and the like.</summary>
public static partial class RT
{
    /// <summary>fcntl.</summary>
    static int UnixControl(Descriptor file, int command, nint argument) => Held(file, number => SystemCalls.Control(number, command, argument));

    [DllImport("libc", EntryPoint = "posix_fadvise")]
    static extern int UnixAdvise(Descriptor file, long offset, long length, int advice);

    const int GetDescriptorFlags = 1, // F_GETFD
        SetDescriptorFlags = 2, // F_SETFD
        CloseOnExec = 1; // FD_CLOEXEC

    /// <summary>A new pipe that child processes do not inherit: its end for reading and the one for writing.</summary>
    internal static unsafe (Descriptor Reads, Descriptor Writes) OpenPipe()
    {
        var ends = stackalloc int[2];
        bool collected = false;
        while (SystemCalls.Pipe(ends) != 0)
            if (Marshal.GetLastPInvokeError() is var error && !FreeDescriptors(error, ref collected))
                throw SystemError(error, "");
        return (new(ends[0], true), new(ends[1], true));
    }

    /// <summary>What a mode is called in an error message.</summary>
    static string ModeName(bool reads, bool writes) =>
        !writes ? "r"
        : reads ? "r+"
        : "w";

    /// <summary>The standard stream that an IO is, whatever it was reopened as, or null.</summary>
    static string StandardName(IoFile file) =>
        file.Inner == Out ? "<STDOUT>"
        : file.Inner == ErrorOut ? "<STDERR>"
        : file.Inner is UnixStream unix && unix.Handle.Number == 0 && !unix.Handle.IsClosed ? "<STDIN>"
        : null;

    /// <summary>A standard stream that has been reopened with more than it needs may lose that again.</summary>
    static void CheckReopens(IoFile file, bool reads, bool writes)
    {
        if (StandardName(file) is { } name && !(file.Inner is StandardStream ? writes : reads))
            throw Err(CArgumentError, $"{file.Path ?? name} can't change access mode from \"{ModeName(file.Reads, file.Writes)}\" to \"{ModeName(reads, writes)}\"");
    }

    /// <summary>
    /// Makes the descriptor of an IO stand for what another one stands for. It keeps its number, so child processes see the change as well.
    /// </summary>
    /// <param name="like">What the IO is like afterwards. It keeps its own descriptor.</param>
    static void ReplaceDescriptor(IoObj io, IoFile old, IoFile like, Descriptor with)
    {
        int number = HandleOf(old).Number;
        bool standard = old.Inner is StandardStream;
        if (standard)
        {
            old.FlushOutput();
            old.Inner.Flush();
        }
        const int busy = 16; // EBUSY: another thread is opening this number
        void Replace() =>
            WithHandle(old, _ =>
            {
                while (Held(with, from => SystemCalls.DupTo(from, number, number <= 2)) < 0)
                    if (Marshal.GetLastPInvokeError() is not (4 or busy) and var error)
                        throw SystemError(error, like.Path == null ? "" : "- " + like.Path);
                return 0;
            });
        if (!standard)
        {
            // a popen has two descriptors, and this is one of them
            var access =
                like.Duplex ? with == HandleOf(like.Inner) ? FileAccess.Read : FileAccess.Write
                : !like.Writes ? FileAccess.Read
                : like.Reads ? FileAccess.ReadWrite
                : FileAccess.Write;
            old.Become(like, access, Replace);
            return;
        }
        var to = (StandardStream)old.Inner;
        Replace();
        to.Terminal = to == Out && IsTerminal(number);
        to.SignalsUnread = false;
        to.Allow(like.Reads ? FileAccess.ReadWrite : FileAccess.Write);
        to.Sync = like.Inner is StandardStream { Sync: var sync } ? sync : like.Sync;
        // to has the buffer
        var now = new IoFile(to, like.Path)
        {
            Sync = true,
            Enc = like.Enc,
            Outside = like.Outside,
            Conversion = like.Conversion,
            Binary = like.Binary,
            Ends = like.Ends,
            Line = like.Line,
            Flags = like.Flags,
        };
        Keep(io, now);
    }

    static Value Reopen(IoObj io, Value[] a)
    {
        var options = Keywords(ref a);
        CheckCount(a, 1, 2);
        Fz(io);
        if (a.Length == 1 && options == null && TryConvert<IoObj>(a[0], "to_io", "IO")?.O is IoObj other)
        {
            var (mine, file) = (OpenFileOf(io), OpenFileOf(other));
            if (other == io || mine.Inner == file.Inner)
                return io;
            CheckReopens(mine, file.Reads, file.Writes);
            if (file.Inner is StandardStream)
                file.Inner.Flush();
            else
                file.Settle();
            // the end that is of use: a popen has two
            ReplaceDescriptor(io, mine, file, HandleOf(!mine.Reads && file.Duplex ? file.Sink : file.Inner));
            io.Class = other.Class.Real();
            return io;
        }
        var path = ToPath(a[0]);
        var old = FileOf(io);
        var mode = OpenMode.Of(options, a.Length > 1 ? a[1] : Nil);
        bool given = options != null || a.Length > 1 && !a[1].IsNil;
        int flags = given ? mode.FlagsOr(0) : old.Flags;
        if (!given && old.Inner is StandardStream)
            flags |= Create | Truncate; // as the mode "w" of the C library
        var next = OpenIo(path, mode, flags, DefaultPermissions);
        if (old.IsClosed)
        {
            Keep(io, next);
            return io;
        }
        try
        {
            CheckReopens(old, next.Reads, next.Writes);
            if (!given)
            {
                (next.Enc, next.Outside, next.Conversion) = (old.Enc, old.Outside, old.Conversion);
                (next.Binary, next.Universal, next.Ends) = (old.Binary, old.Universal, old.Ends);
                next.Sync = old.Inner is StandardStream { Sync: var sync } ? sync : old.Sync;
            }
            next.Line = old.Line;
            ReplaceDescriptor(io, old, next, HandleOf(next));
        }
        finally
        {
            next.Close();
        }
        return io;
    }

    const int InvalidArgument = 22; // EINVAL

    /// <summary>What CRuby makes of fcntl on Windows. Programs that are started only get the standard streams, so nothing else can be left to them.</summary>
    static Value ControlOnWindows(IoFile file, int command, Value argument)
    {
        const int duplicate = 0, // F_DUPFD
            getDescriptorFlags = 1,
            setDescriptorFlags = 2,
            setFlags = 4;
        long number = !Truthy(argument) ? 0 : argument.O == TrueO ? 1 : ToLong(argument);
        int Asked(int asked) => WithHandle(file, handle => WindowsCalls.Control(handle.Number, asked, (nint)number));
        int result = -1,
            error = InvalidArgument;
        switch (command)
        {
            case duplicate:
                // the system takes the lowest number that is free
                var low = new List<int>();
                while ((result = Asked(SystemCalls.WindowsDuplicate)) >= 0 && result < number)
                    low.Add(result);
                error = Marshal.GetLastPInvokeError();
                foreach (int other in low)
                    WindowsCalls.Close(other);
                break;
            case setDescriptorFlags when (number & 1) == 0:
                throw NotHere("fcntl");
            case setDescriptorFlags:
                return 0L;
            case getDescriptorFlags or setFlags:
                result = Asked(command);
                error = Marshal.GetLastPInvokeError();
                break;
        }
        return result >= 0 ? (long)result : throw SystemError(error, file.Path == null ? "" : "@ finish_narg - " + file.Path);
    }

    /// <summary>fcntl and ioctl: the argument is a number, or a string that the system reads and changes.</summary>
    static unsafe Value Control(IoFile file, Value argument, int room, Func<Descriptor, nint, int> call)
    {
        int Checked(int result) => result >= 0 ? result
            : throw SystemError(Marshal.GetLastPInvokeError(), file.Path == null ? "" : "@ finish_narg - " + file.Path);
        if (TryStrItself(argument) is not { } text)
        {
            nint number = !Truthy(argument) ? 0
                : argument.O == TrueO ? 1
                : (nint)ToLong(argument);
            return (long)Checked(WithHandle(file, handle => call(handle, number)));
        }
        Fz(text);
        var before = text.Sp;
        var bytes = new byte[Math.Max(before.Length, room) + 1];
        before.CopyTo(bytes);
        const byte guard = 17;
        bytes[^1] = guard;
        int result;
        fixed (byte* at = bytes)
        {
            var pointer = (nint)at;
            result = Checked(WithHandle(file, handle => call(handle, pointer)));
        }
        if (bytes[^1] != guard)
            throw Err(CArgumentError, "return value overflowed string");
        text.Set(bytes[..^1]);
        return (long)result;
    }

    static void DefineDescriptors()
    {
        var io = CIO;
        // for IO.pipe: two descriptors that belong to the program
        D0(Sing(io), "__pipe", s =>
        {
            var (reads, writes) = OpenPipe();
            foreach (var end in new[] { reads, writes })
                UnixStream.SetNonBlocking(end, true); // as in CRuby. What waits here looks with poll first
            var numbers = new RArray([(long)reads.Number, (long)writes.Number]);
            reads.SetHandleAsInvalid();
            writes.SetHandleAsInvalid();
            return numbers;
        });
        DK(io, "reopen", (s, b, a) => Reopen((IoObj)s.O, a));

        IEnumerable<Descriptor> Handles(Value s)
        {
            var f = OpenFileOf(s);
            return f.Inner == f.Sink ? [HandleOf(f)] : [HandleOf(f), HandleOf(f.Sink)];
        }
        static int Flags(Descriptor handle) =>
            UnixControl(handle, GetDescriptorFlags, 0) is >= 0 and var flags ? flags
            : throw SystemError(Marshal.GetLastPInvokeError(), "");
        D0(io, "close_on_exec?", s => Handles(s).All(x => (Flags(x) & CloseOnExec) != 0));
        D1(io, "close_on_exec=", (s, a) =>
        {
            foreach (var handle in Handles(s))
                UnixControl(handle, SetDescriptorFlags, Truthy(a) ? Flags(handle) | CloseOnExec : Flags(handle) & ~CloseOnExec);
            return a;
        });

        DA(io, "fcntl", 1, 2, (s, b, a) =>
        {
            int command = ToInt(a[0]);
            const int room = 256;
            if (OperatingSystem.IsWindows())
                return ControlOnWindows(OpenFileOf(s), command, a.Length > 1 ? a[1] : Nil);
            return Control(OpenFileOf(s), a.Length > 1 ? a[1] : Nil, room, (handle, argument) => UnixControl(handle, command, argument));
        });
        DA(io, "ioctl", 1, 2, (s, b, a) =>
        {
            if (OperatingSystem.IsWindows()) // as in CRuby
                throw SystemError(InvalidArgument, OpenFileOf(s).Path is { } path ? "@ finish_narg - " + path : "");
            nuint request = (nuint)(uint)(ToLong(a[0]) & uint.MaxValue);
            const int usual = 256;
            // the number says how many bytes the system wants, if it is a new one
            int room = request > 0xFFFF ? Math.Max(usual, (int)(request >> 16 & 0x3FFF)) : usual;
            return Control(OpenFileOf(s), a.Length > 1 ? a[1] : Nil, room, (handle, argument) => SystemCalls.DeviceControl(handle.Number, request, argument));
        });
        DA(io, "advise", 1, 3, (s, b, a) =>
        {
            if (a[0].O is not RSymbol advice)
                throw Err(CTypeError, "advice must be a Symbol");
            int number = Array.IndexOf(["normal", "random", "sequential", "willneed", "dontneed", "noreuse"], advice.Name);
            if (number < 0)
                throw Err(CNotImpl, "Unsupported advice: " + Inspect(advice));
            var f = OpenFileOf(s);
            long offset = a.Length > 1 && !a[1].IsNil ? ToLong(a[1]) : 0,
                length = a.Length > 2 && !a[2].IsNil ? ToLong(a[2]) : 0;
            if (OperatingSystem.IsLinux() && WithHandle(f, handle => UnixAdvise(handle, offset, length, number)) is not (0 or 38) and var error) // ENOSYS
                throw SystemError(error, $"- {f.Path} ({offset}, {length}, {advice.Name})");
            return Nil;
        });

        // for io/nonblock
        D0(io, "__nonblock?", s => WithHandle(OpenFileOf(s), handle => UnixControl(handle, 3, 0)) is var flags && (flags & NonBlocking) != 0); // F_GETFL
        D1(io, "__nonblock=", (s, a) =>
        {
            foreach (var handle in Handles(s))
                UnixStream.SetNonBlocking(handle, Truthy(a));
            return a;
        });
    }
}
