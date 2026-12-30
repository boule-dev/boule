using System.Buffers;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

#pragma warning disable CA1416 // only Windows gets here

namespace Boule.Runtime;

/// <summary>
/// What SystemCalls does, for Windows: with the descriptors of Microsoft's C library, as in CRuby, so that their numbers mean the same to
/// Fiddle and to programs that are started. Functions that fail return -1, and leave one of the C library's error numbers in
/// Marshal.GetLastPInvokeError.
/// </summary>
static unsafe class WindowsCalls
{
    [DllImport("ucrtbase")]
    static extern int _read(int file, void* to, uint count);

    [DllImport("ucrtbase")]
    static extern int _write(int file, void* from, uint count);

    [DllImport("ucrtbase")]
    static extern long _lseeki64(int file, long offset, int whence);

    [DllImport("ucrtbase")]
    static extern int _chsize_s(int file, long size);

    [DllImport("ucrtbase")]
    static extern int _close(int file);

    [DllImport("ucrtbase")]
    static extern int _commit(int file);

    [DllImport("ucrtbase")]
    static extern int _dup(int file);

    [DllImport("ucrtbase")]
    static extern int _dup2(int from, int to);

    [DllImport("ucrtbase")]
    static extern int _isatty(int file);

    [DllImport("ucrtbase")]
    static extern int _pipe(int* ends, uint size, int mode);

    [DllImport("ucrtbase")]
    static extern int _setmode(int file, int mode);

    [DllImport("ucrtbase")]
    static extern nint _get_osfhandle(int file);

    [DllImport("ucrtbase")]
    static extern int _open_osfhandle(nint handle, int flags);

    [DllImport("ucrtbase")]
    static extern int _get_errno(out int error);

    [DllImport("ucrtbase")]
    static extern nint _set_invalid_parameter_handler(delegate* unmanaged[Cdecl]<char*, char*, char*, uint, nuint, void> handler);

    [DllImport("kernel32", SetLastError = true)]
    static extern int GetFileType(nint file);

    [DllImport("kernel32", SetLastError = true)]
    static extern int PeekNamedPipe(nint pipe, void* to, uint size, uint* read, out uint there, uint* left);

    [DllImport("kernel32", SetLastError = true)]
    static extern int WriteFile(nint file, void* from, uint size, out uint written, nint overlapped);

    [DllImport("kernel32", SetLastError = true)]
    static extern int SetNamedPipeHandleState(nint pipe, in uint mode, nint most, nint patience);

    [DllImport("kernel32", SetLastError = true)]
    static extern int LockFileEx(nint file, uint flags, uint reserved, uint low, uint high, in NativeOverlapped place);

    [DllImport("kernel32", SetLastError = true)]
    static extern int UnlockFileEx(nint file, uint reserved, uint low, uint high, in NativeOverlapped place);

    [StructLayout(LayoutKind.Sequential)]
    struct Polled
    {
        public nint Socket;
        public short Events,
            Seen;
    }

    [DllImport("ws2_32", SetLastError = true)]
    static extern int WSAPoll(Polled* sockets, uint count, int milliseconds);

    [DllImport("ws2_32", SetLastError = true)]
    static extern int WSADuplicateSocketW(nint socket, uint process, byte* info);

    [DllImport("ws2_32", SetLastError = true)]
    static extern nint WSASocketW(int family, int type, int protocol, byte* info, uint group, uint flags);

    const int Failed = -1,
        Again = 11, // EAGAIN
        BadFile = 9, // EBADF
        Denied = 13, // EACCES
        Invalid = 22, // EINVAL
        NoSeek = 29, // ESPIPE
        BrokenPipe = 32, // EPIPE
        Binary = 0x8000, // _O_BINARY
        NotInherited = 0x80, // _O_NOINHERIT
        Appends = 8; // _O_APPEND

    const int Disk = 1, // FILE_TYPE_DISK
        Characters = 2, // FILE_TYPE_CHAR
        Pipes = 3; // FILE_TYPE_PIPE

    // what the C library does not know about its descriptors
    static readonly bool[] neverWaits = new bool[Room];
    static readonly Socket[] sockets = new Socket[Room];
    const int Room = 8192; // the most it can have

    static WindowsCalls()
    {
        // without this, a number that is no descriptor would end the program
        _set_invalid_parameter_handler(&Pass);
        for (int number = 0; number <= 2; number++)
            _setmode(number, Binary);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Pass(char* expression, char* function, char* file, uint line, nuint reserved) { }

    static int Error(int error)
    {
        Marshal.SetLastPInvokeError(error);
        return Failed;
    }

    static int Error()
    {
        _get_errno(out int error);
        return Error(error);
    }

    [DllImport("ucrtbase")]
    static extern int strerror_s(byte* text, nuint room, int error);

    /// <summary>EWOULDBLOCK</summary>
    internal const int WouldBlock = 140;

    /// <summary>What Windows calls the errors of sockets, for each that the C library has a number for: from EADDRINUSE to EWOULDBLOCK.</summary>
    static readonly Dictionary<int, int> socketErrors = new()
    {
        [100] = 10048, [101] = 10049, [102] = 10047, [103] = 10037, [106] = 10053, [107] = 10061, [108] = 10054, [109] = 10039, [110] = 10065, [112] = 10036, [113] = 10056, [114] = 10062,
        [115] = 10040, [116] = 10050, [117] = 10052, [118] = 10051, [119] = 10055, [123] = 10042, [126] = 10057, [128] = 10038, [130] = 10045, [135] = 10043, [136] = 10041, [138] = 10060,
        [WouldBlock] = 10035,
    };
    static readonly Dictionary<int, int> fromSocketErrors = socketErrors.ToDictionary(e => e.Value, e => e.Key);

    /// <summary>The number that the C library has for an error of Windows' sockets.</summary>
    internal static int FromSocketError(int error) =>
        error == (int)SocketError.WouldBlock ? SystemCalls.Again
        : fromSocketErrors.TryGetValue(error, out int number) ? number
        : error is > 10000 and <= 10024 ? error - 10000 // these are the same as 4 to 24
        : error;

    public static string Message(int error)
    {
        const int firstOfSystem = 10000,
            room = 256;
        if (socketErrors.TryGetValue(error, out int known))
            error = known;
        if (error >= firstOfSystem)
            return Marshal.GetPInvokeErrorMessage(error);
        var text = stackalloc byte[room];
        strerror_s(text, room, error);
        return Marshal.PtrToStringUTF8((nint)text);
    }

    static int Checked(int result) => result >= 0 ? result : Error();

    /// <summary>What the system calls the file, or -1.</summary>
    public static nint HandleOf(int file) => file is < 0 or >= Room ? -1 : _get_osfhandle(file) is not -2 and var handle ? handle : -1;

    /// <summary>The same for .NET's methods. It does not own the file.</summary>
    static SafeFileHandle NetHandle(int file) => new(HandleOf(file), false);

    static int KindOf(int file) => HandleOf(file) is not -1 and var handle ? GetFileType(handle) : 0;

    public static bool IsPipe(int file) => KindOf(file) == Pipes;

    /// <summary>For Poll: a socket that has no descriptor. Those are never negative, and a number like the handle's own would be that of another file.</summary>
    public static int WithoutDescriptor(Socket socket) => WithoutDescriptor(socket.Handle);

    public static int WithoutDescriptor(nint socket) => ~(int)socket;

    /// <summary>The same for something that may be a pipe. The system leaves the last two bits of handles to programs.</summary>
    public static int WithoutDescriptor(nint handle, bool isSocket) => ~((int)handle | (isSocket ? 0 : 1));

    public static nint HandleWithoutDescriptor(int file) => ~file & ~1;

    public static bool IsSocket(nint handle)
    {
        const int level = 0xffff, // SOL_SOCKET
            kind = 0x1008; // SO_TYPE
        int value,
            size = sizeof(int);
        return getsockopt(handle, level, kind, &value, &size) == 0;
    }

    [DllImport("ws2_32")]
    static extern int getsockopt(nint socket, int level, int name, void* value, int* size);

    /// <summary>The socket for one of the numbers that Poll takes, or -1 if it is something else.</summary>
    static nint SocketHandleOf(int file) =>
        file < Nothing ? (~file & 1) == 0 ? ~file : Nothing
        : SocketOf(file) is { } socket ? socket.Handle
        : Nothing;

    const int Nothing = -1;

    public static Socket SocketOf(int file) => file is < 0 or >= Room ? null : Volatile.Read(ref sockets[file]);

    // ---- opening and closing

    public static int Open(string path, int flags)
    {
        const int accessMask = 3;
        bool writes = (flags & accessMask) != 0;
        if (ConsoleNamed(path, writes) is { } console)
            return console == -1 ? Error(2) : Numbered(console, 0); // ENOENT
        if (Directory.Exists(path))
            return Error(21); // EISDIR
        bool makes = (flags & RT.Create) != 0 && (flags & (RT.Exclusive | RT.Truncate)) != 0;
        if (!writes && !makes && (flags & RT.Truncate) != 0)
            return Error(Invalid);
        SafeFileHandle opened;
        try
        {
            opened = File.OpenHandle(
                path,
                (flags & (RT.Create | RT.Exclusive)) == (RT.Create | RT.Exclusive) ? FileMode.CreateNew
                    : (flags & RT.Create) != 0 ? (flags & RT.Truncate) != 0 ? FileMode.Create : FileMode.OpenOrCreate
                    : (flags & RT.Truncate) != 0 ? FileMode.Truncate
                    : FileMode.Open,
                (flags & accessMask) switch
                {
                    0 when !makes => FileAccess.Read, // .NET refuses to make a file that is only for reading
                    RT.WriteOnly => FileAccess.Write,
                    _ => FileAccess.ReadWrite,
                },
                FileShare.ReadWrite | FileShare.Delete
            );
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Error(e is NotSupportedException ? Invalid : RT.ErrorNumber(e));
        }
        int file = Numbered(opened.DangerousGetHandle(), (flags & RT.Append) != 0 ? Appends : 0);
        opened.SetHandleAsInvalid(); // it belongs to the descriptor now
        return file;
    }

    [DllImport("kernel32")]
    static extern int CloseHandle(nint handle);

    /// <summary>A descriptor for something open, which belongs to it. Without one it is closed.</summary>
    static int Numbered(nint handle, int flags)
    {
        int file = _open_osfhandle(handle, Binary | NotInherited | flags);
        if (file >= 0)
        {
            neverWaits[file] = false;
            return file;
        }
        Error();
        int error = Marshal.GetLastPInvokeError();
        CloseHandle(handle);
        return Error(error);
    }

    /// <summary>What CONIN$, CONOUT$ or CON stands for. -1 if there is no console, and null for other names.</summary>
    static nint? ConsoleNamed(string path, bool writes) =>
        path.ToUpperInvariant() switch
        {
            "CONIN$" => WindowsConsole.Open(false),
            "CONOUT$" => WindowsConsole.Open(true),
            "CON" => WindowsConsole.Open(writes),
            _ => null,
        };

    /// <summary>A number for a socket, which the C library cannot have as a file: this one is of a file that has nothing in it.</summary>
    public static int NumberFor(Socket socket)
    {
        int file = Open("NUL", RT.ReadWrite);
        if (file >= 0)
            Volatile.Write(ref sockets[file], socket);
        return file;
    }

    [DllImport("ntdll")]
    static extern unsafe int NtQueryInformationProcess(nint process, int what, nint* information, int length, nint result);

    /// <summary>The process that started this one. It may be gone.</summary>
    public static unsafe long ParentProcess()
    {
        const int size = 6; // of PROCESS_BASIC_INFORMATION, whose last field this is
        var basic = stackalloc nint[size];
        return NtQueryInformationProcess(-1, 0, basic, size * sizeof(nint), 0) == 0 ? basic[size - 1] : 0;
    }

    public static int Close(int file)
    {
        var socket = SocketOf(file);
        if (file is >= 0 and < Room)
            (sockets[file], neverWaits[file]) = (null, false);
        int result = Checked(_close(file));
        socket?.Dispose();
        return result;
    }

    public static int Pipe(int* ends)
    {
        const uint size = 65536;
        int result = Checked(_pipe(ends, size, Binary | NotInherited));
        if (result == 0)
            neverWaits[ends[0]] = neverWaits[ends[1]] = false;
        return result;
    }

    public static int Duplicate(int file)
    {
        if (SocketOf(file) is { } socket)
        {
            if (Copy(socket) is not { } other)
                return Failed;
            int number = NumberFor(other);
            if (number < 0)
                other.Dispose();
            return number;
        }
        int copy = Checked(_dup(file));
        if (copy >= 0)
            neverWaits[copy] = neverWaits[file];
        return copy;
    }

    public static int DupTo(int from, int to)
    {
        if (HandleOf(from) == -1)
            return Error(BadFile);
        Socket copy = null;
        if (SocketOf(from) is { } socket && (copy = Copy(socket)) == null)
            return Failed;
        if (Checked(_dup2(from, to)) < 0)
        {
            copy?.Dispose();
            return Failed;
        }
        neverWaits[to] = neverWaits[from];
        Interlocked.Exchange(ref sockets[to], copy)?.Dispose();
        return to;
    }

    /// <summary>Another handle for the same socket, or null.</summary>
    static Socket Copy(Socket socket)
    {
        const int infoSize = 628, // sizeof(WSAPROTOCOL_INFOW)
            fromInfo = -1; // FROM_PROTOCOL_INFO
        const uint overlapped = 1, // WSA_FLAG_OVERLAPPED
            notInherited = 0x80; // WSA_FLAG_NO_HANDLE_INHERIT
        byte* info = stackalloc byte[infoSize];
        nint copy = -1;
        if (WSADuplicateSocketW(socket.Handle, (uint)Environment.ProcessId, info) == 0)
            copy = WSASocketW(fromInfo, fromInfo, fromInfo, info, 0, overlapped | notInherited);
        if (copy != -1)
            return new(new SafeSocketHandle(copy, true));
        Error(NetStream.NumberOf((SocketError)Marshal.GetLastPInvokeError()));
        return null;
    }

    // ---- reading and writing

    [MethodImpl(MethodImplOptions.NoInlining)] // because of `fixed`: callers have stackalloc
    public static nint Read(int file, ref byte to, nint count)
    {
        if (neverWaits[file] && KindOf(file) == Pipes && !CanRead(HandleOf(file)))
            return Error(Again);
        if (IsTerminal(file))
        {
            int read = WindowsConsole.Read(HandleOf(file), MemoryMarshal.CreateSpan(ref to, (int)Math.Min(count, int.MaxValue)));
            return read >= 0 ? read : Error(-read);
        }
        fixed (byte* at = &to)
            return Checked(_read(file, at, (uint)Math.Min(count, int.MaxValue)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)] // because of `fixed`: callers have stackalloc
    public static nint Write(int file, ref byte from, nint count)
    {
        if (IsTerminal(file))
        {
            int size = (int)Math.Min(count, int.MaxValue);
            int error = WindowsConsole.Write(HandleOf(file), MemoryMarshal.CreateReadOnlySpan(ref from, size));
            return error == 0 ? size : Error(error);
        }
        fixed (byte* at = &from)
        {
            if (neverWaits[file] && KindOf(file) == Pipes)
                return WriteSome(file, at, count);
            int done = Checked(_write(file, at, (uint)Math.Min(count, int.MaxValue)));
            // the C library says EINVAL when nobody reads from the pipe any more
            return done < 0 && Marshal.GetLastPInvokeError() == Invalid && KindOf(file) == Pipes ? Error(BrokenPipe) : done;
        }
    }

    /// <summary>As much as there is room for in a pipe that never waits. If all of it is too much, the system writes nothing.</summary>
    static nint WriteSome(int file, byte* from, nint count)
    {
        nint pipe = HandleOf(file);
        const int pipeSize = 65536;
        const int closing = 232, // ERROR_NO_DATA
            closed = 109; // ERROR_BROKEN_PIPE
        for (int size = (int)Math.Min(count, pipeSize); size > 0; size /= 2)
            if (WriteFile(pipe, from, (uint)size, out uint done, 0) == 0)
                return Error(Marshal.GetLastPInvokeError() is closing or closed ? BrokenPipe : BadFile);
            else if (done > 0)
                return (nint)done;
        if (count == 0)
            return 0;
        full[file] = Stopwatch.GetTimestamp();
        return Error(Again);
    }

    public static long Seek(int file, long offset, int whence)
    {
        if (KindOf(file) != Disk) // the system can say that it worked
            return Error(HandleOf(file) == -1 ? BadFile : NoSeek);
        long position = _lseeki64(file, offset, whence);
        return position >= 0 ? position : Error();
    }

    public static int Truncate(int file, long size) => _chsize_s(file, size) is not 0 and var error ? Error(error) : 0;

    /// <summary>pread and pwrite. The system moves the position even so, so it is put back.</summary>
    public static nint At(int file, ref byte at, nint count, long offset, bool write)
    {
        if (Seek(file, 0, (int)SeekOrigin.Current) is var before && before < 0)
            return Failed;
        try
        {
            if (offset < 0)
                return Error(Invalid);
            using var handle = NetHandle(file);
            int size = (int)Math.Min(count, int.MaxValue);
            if (!write)
                return RandomAccess.Read(handle, MemoryMarshal.CreateSpan(ref at, size), offset);
            RandomAccess.Write(handle, MemoryMarshal.CreateReadOnlySpan(ref at, size), offset);
            return size;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Error(e is UnauthorizedAccessException ? BadFile : RT.ErrorNumber(e));
        }
        finally
        {
            int error = Marshal.GetLastPInvokeError();
            _lseeki64(file, before, (int)SeekOrigin.Begin);
            Marshal.SetLastPInvokeError(error);
        }
    }

    public static int Sync(int file) => Checked(_commit(file));

    public static bool IsTerminal(int file) => HandleOf(file) != -1 && _isatty(file) != 0 && KindOf(file) == Characters && !IsNull(file);

    /// <summary>NUL is a device with characters as well, but has nothing like a screen.</summary>
    static bool IsNull(int file) => !WindowsConsole.IsConsole(HandleOf(file));

    // ---- flags

    /// <summary>The parts of fcntl that Boule itself needs.</summary>
    public static int Control(int file, int command, nint argument)
    {
        const int getDescriptorFlags = 1,
            getFlags = 3,
            setFlags = 4;
        if (HandleOf(file) == -1)
            return Error(BadFile);
        switch (command)
        {
            case SystemCalls.WindowsDuplicate:
                return Duplicate(file);
            case getDescriptorFlags:
                return 1; // FD_CLOEXEC: programs only get their standard streams
            case getFlags:
                return RT.ReadWrite | (neverWaits[file] ? RT.NonBlocking : 0); // the system does not tell what it was opened for
            case setFlags:
                neverWaits[file] = (argument & RT.NonBlocking) != 0;
                if (KindOf(file) == Pipes)
                {
                    uint mode = neverWaits[file] ? 1u : 0; // PIPE_NOWAIT or PIPE_WAIT
                    SetNamedPipeHandleState(HandleOf(file), mode, 0, 0); // the end for reading may not allow it, and does not need it
                }
                return 0;
            default:
                return Error(Invalid);
        }
    }

    // ---- locks

    /// <summary>flock.</summary>
    public static int Lock(int file, int operation)
    {
        const int locked = 33, // ERROR_LOCK_VIOLATION
            pending = 997, // ERROR_IO_PENDING
            notLocked = 158; // ERROR_NOT_LOCKED
        const uint atOnce = 1, // LOCKFILE_FAIL_IMMEDIATELY
            alone = 2; // LOCKFILE_EXCLUSIVE_LOCK
        // a part of the file that nobody reads or writes: other than on Unix, these locks keep programs from doing that
        var place = new NativeOverlapped { OffsetLow = -2, OffsetHigh = int.MaxValue };
        nint handle = HandleOf(file);
        bool done;
        // the lock that this one replaces
        done = UnlockFileEx(handle, 0, 1, 0, place) != 0 || Marshal.GetLastPInvokeError() == notLocked;
        if ((operation & RT.Unlock) == 0)
        {
            uint flags = ((operation & RT.LockNoWait) != 0 ? atOnce : 0) | ((operation & RT.LockExclusive) != 0 ? alone : 0);
            done = LockFileEx(handle, flags, 0, 1, 0, place) != 0;
        }
        return done ? 0 : Error(Marshal.GetLastPInvokeError() is locked or pending ? Again : BadFile);
    }

    // ---- waiting

    /// <summary>Whether reading does not wait: there is something, or nobody writes any more.</summary>
    static bool CanRead(nint pipe)
    {
        const int denied = 5; // ERROR_ACCESS_DENIED: this end is for writing
        return PeekNamedPipe(pipe, null, 0, null, out uint there, null) != 0 ? there > 0 : Marshal.GetLastPInvokeError() != denied;
    }

    /// <summary>
    /// poll. The system has no such thing for pipes, so this looks at them again and again, as CRuby does. A pipe counts as one that
    /// can be written, unless that has just failed.
    /// </summary>
    public static int Poll(Span<UnixStream.Waiting> files, int milliseconds)
    {
        const int longest = 10; // milliseconds from one look to the next
        long start = Environment.TickCount64;
        for (int round = 0; ; round++)
        {
            int ready = 0;
            bool net = false;
            foreach (ref var file in files)
            {
                file.Seen = 0;
                if (file.File == Nothing)
                    continue;
                if (SocketHandleOf(file.File) != Nothing)
                {
                    net = true;
                    continue;
                }
                file.Seen = Look(file);
                if (file.Seen != 0)
                    ready++;
            }
            long passed = Environment.TickCount64 - start;
            int step = ready > 0 || milliseconds == 0 ? 0 : Math.Min(longest, round / 8 + (round > 0 ? 1 : 0));
            if (milliseconds >= 0)
                step = (int)Math.Clamp(milliseconds - passed, 0, step);
            if (net)
                ready += PollSockets(files, step);
            if (ready > 0 || milliseconds >= 0 && passed >= milliseconds)
                return ready;
            if (!net)
                Thread.Sleep(step);
        }
    }

    static short Look(in UnixStream.Waiting file)
    {
        const short invalid = 0x20; // POLLNVAL
        nint handle = file.File < Nothing ? HandleWithoutDescriptor(file.File) : HandleOf(file.File);
        if (handle == -1)
            return invalid;
        short wanted = (short)(file.Events & (UnixStream.Readable | UnixStream.Writable));
        if ((wanted & UnixStream.Readable) != 0)
        {
            bool there = GetFileType(handle) switch
            {
                Pipes => CanRead(handle),
                Characters when file.File < 0 || !IsNull(file.File) => WindowsConsole.CanRead(handle),
                _ => true,
            };
            if (!there)
                wanted &= ~UnixStream.Readable;
        }
        if ((wanted & UnixStream.Writable) != 0 && file.File >= 0 && IsFull(file.File, handle))
            wanted &= ~UnixStream.Writable;
        return wanted;
    }

    /// <summary>When a pipe that never waits last had no room, or 0.</summary>
    static readonly long[] full = new long[Room];

    /// <summary>
    /// The room that the system tells is without what somebody waits to read, so 0 does not say that nothing can be written. A write that
    /// failed does, but only for a short time.
    /// </summary>
    static bool IsFull(int file, nint pipe)
    {
        const int pipeEnd = 24; // FilePipeLocalInformation
        if (full[file] == 0)
            return false;
        var state = stackalloc nint[2];
        var numbers = stackalloc int[10];
        if (Stopwatch.GetElapsedTime(full[file]).TotalMilliseconds < 10 && NtQueryInformationFile(pipe, state, numbers, 40, pipeEnd) == 0 && numbers[7] == 0)
            return true;
        full[file] = 0;
        return false;
    }

    [DllImport("ntdll")]
    static extern int NtQueryInformationFile(nint file, nint* state, void* information, int size, int kind);

    struct SocketSet
    {
        public uint Count;
        public nint First;
    }

    struct TimeSpanOfC
    {
        public int Seconds,
            Microseconds;
    }

    [DllImport("ws2_32")]
    static extern int select(int ignored, SocketSet* reads, SocketSet* writes, SocketSet* failed, TimeSpanOfC* time);

    /// <summary>Whether connecting has failed, or there is urgent data. Before version 2004 of Windows 10, WSAPoll says nothing about the former, and it never tells which data is urgent.</summary>
    static bool IsSpecial(nint socket)
    {
        var set = new SocketSet { Count = 1, First = socket };
        var now = default(TimeSpanOfC);
        return select(0, null, null, &set, &now) == 1;
    }

    static int PollSockets(Span<UnixStream.Waiting> files, int milliseconds)
    {
        const short readable = 0x300, // POLLRDNORM and POLLRDBAND
            writable = 0x10, // POLLWRNORM
            failed = 1, // POLLERR
            hungUp = 2, // POLLHUP
            invalid = 4; // POLLNVAL
        var asked = ArrayPool<Polled>.Shared.Rent(files.Length);
        try
        {
            int count = 0;
            foreach (ref var file in files)
                if (SocketHandleOf(file.File) is not Nothing and var socket)
                    asked[count++] = new()
                    {
                        Socket = socket,
                        Events = (short)(((file.Events & UnixStream.Readable) != 0 ? readable : 0) | ((file.Events & UnixStream.Writable) != 0 ? writable : 0)),
                    };
            fixed (Polled* first = asked)
                if (WSAPoll(first, (uint)count, milliseconds) < 0)
                    return 0;
            int ready = 0,
                next = 0;
            foreach (ref var file in files)
            {
                if (next == count || SocketHandleOf(file.File) == Nothing)
                    continue;
                short seen = asked[next++].Seen;
                bool urgent = (file.Events & UnixStream.Urgent) != 0,
                    special = (urgent || seen == 0 && (file.Events & UnixStream.Writable) != 0) && IsSpecial(asked[next - 1].Socket);
                if (special && seen == 0)
                    seen = failed | writable;
                file.Seen = (short)(
                    ((seen & readable) != 0 ? UnixStream.Readable : 0)
                    | ((seen & writable) != 0 ? UnixStream.Writable : 0)
                    | (special && urgent ? UnixStream.Urgent : 0)
                    | ((seen & failed) != 0 ? 8 : 0)
                    | ((seen & hungUp) != 0 ? 0x10 : 0)
                    | ((seen & invalid) != 0 ? 0x20 : 0)
                );
                if (file.Seen != 0)
                    ready++;
            }
            return ready;
        }
        finally
        {
            ArrayPool<Polled>.Shared.Return(asked);
        }
    }
}
