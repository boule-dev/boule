using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>
/// The system calls for sockets, as singleton methods of the module Boule::Sock. The classes are in lib/socket.so.rb. An address is
/// a String with the struct sockaddr. A call that fails returns the error number, negative. Only for Linux.
/// </summary>
static unsafe partial class Sockets
{
    const int CloseOnExec = 0x80000, // SOCK_CLOEXEC
        NonBlocking = 0x800, // SOCK_NONBLOCK
        DoNotWait = 0x40, // MSG_DONTWAIT
        SocketLevel = 1, // SOL_SOCKET
        Interrupted = 4, // EINTR
        Again = 11, // EAGAIN
        InProgress = 115, // EINPROGRESS
        AddressSize = 2048; // more than any address has

    [DllImport("libc", EntryPoint = "socket", SetLastError = true)]
    static extern int UnixSocket(int family, int type, int protocol);

    [DllImport("libc", EntryPoint = "socketpair", SetLastError = true)]
    static extern int UnixPair(int family, int type, int protocol, int* ends);

    [DllImport("libc", EntryPoint = "connect", SetLastError = true)]
    static extern int UnixConnect(int file, byte* address, int size);

    [DllImport("libc", EntryPoint = "bind", SetLastError = true)]
    static extern int UnixBind(int file, byte* address, int size);

    [DllImport("libc", EntryPoint = "listen", SetLastError = true)]
    static extern int UnixListen(int file, int waiting);

    [DllImport("libc", EntryPoint = "accept4", SetLastError = true)]
    static extern int UnixAccept(int file, byte* address, int* size, int flags);

    [DllImport("libc", EntryPoint = "getsockname", SetLastError = true)]
    static extern int UnixLocalName(int file, byte* address, int* size);

    [DllImport("libc", EntryPoint = "getpeername", SetLastError = true)]
    static extern int UnixPeerName(int file, byte* address, int* size);

    [DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    static extern int UnixGetOption(int file, int level, int name, void* value, int* size);

    [DllImport("libc", EntryPoint = "setsockopt", SetLastError = true)]
    static extern int UnixSetOption(int file, int level, int name, void* value, int size);

    [DllImport("libc", EntryPoint = "recvfrom", SetLastError = true)]
    static extern nint UnixReceive(int file, byte* to, nint count, int flags, byte* address, int* size);

    [DllImport("libc", EntryPoint = "sendto", SetLastError = true)]
    static extern nint UnixSend(int file, byte* from, nint count, int flags, byte* address, int size);

    [DllImport("libc", EntryPoint = "recvmsg", SetLastError = true)]
    static extern nint UnixReceiveMessage(int file, Message* message, int flags);

    [DllImport("libc", EntryPoint = "sendmsg", SetLastError = true)]
    static extern nint UnixSendMessage(int file, Message* message, int flags);

    [DllImport("libc", EntryPoint = "shutdown", SetLastError = true)]
    static extern int UnixShutdown(int file, int how);

    [DllImport("libc", EntryPoint = "close")]
    static extern int UnixClose(int file);

    /// <summary>The struct msghdr on 64-bit processors. The C library musl has smaller numbers, followed by zeros.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Message
    {
        public byte* Address;
        public int AddressSize;
        public Part* Parts;
        public nint PartCount;
        public byte* Control;
        public nint ControlSize;
        public int Flags;
    }

    /// <summary>The struct iovec.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Part
    {
        public byte* At;
        public nint Size;
    }

    static RString Bytes(ReadOnlySpan<byte> from) => new(from.ToArray()) { Enc = REnc.Binary };

    static Value Failed() => -(long)Marshal.GetLastPInvokeError();

    /// <summary>Uses the descriptor of a socket. Another thread that closes the socket meanwhile does not take it away.</summary>
    static T With<T>(Value socket, Func<int, T> use) => WithHandle(OpenFileOf(socket), handle => use((int)handle.DangerousGetHandle()));

    /// <summary>A call that does not wait. When it would have to, this waits, and then calls again.</summary>
    /// <param name="events">What to wait for, or 0 to return then, too.</param>
    static long Call(Value socket, int events, Func<int, long> call)
    {
        while (true)
        {
            var (result, error) = With(socket, file => (call(file), Marshal.GetLastPInvokeError()));
            if (result >= 0)
                return result;
            if (error == Interrupted)
                continue;
            if (error != Again || events == 0)
                return -error;
            var timeout = OpenFileOf(socket).Timeout;
            if (WaitForIo(socket, events, Truthy(timeout) ? timeout : Nil) == 0)
                throw IoFile.TimedOut();
        }
    }

    static int Create(int family, int type, int protocol)
    {
        int Try() => UnixSocket(family, type | CloseOnExec | NonBlocking, protocol);
        int file = Try();
        bool collected = false;
        return file < 0 && FreeDescriptors(Marshal.GetLastPInvokeError(), ref collected) ? Try() : file;
    }

    /// <summary>Makes a new IO stand for a descriptor.</summary>
    static void Attach(Value socket, int file, string path)
    {
        var stream = new UnixStream(new((nint)file, true), FileAccess.ReadWrite);
        ((IoObj)socket.O).Stream = new IoFile(stream, path) { Binary = true, Sync = true, Enc = REnc.Binary };
    }

    /// <summary>The error of a connection that was being made, or 0.</summary>
    static int ErrorOf(int file)
    {
        const int error = 4; // SO_ERROR
        int value = 0,
            size = sizeof(int);
        return UnixGetOption(file, SocketLevel, error, &value, &size) < 0 ? Marshal.GetLastPInvokeError() : value;
    }

    /// <returns>0, an error number, or null if the time is over.</returns>
    static Value Connect(Value socket, RString address, Value timeout, bool waits)
    {
        WithHandle(OpenFileOf(socket), handle => UnixStream.SetNonBlocking(handle, true));
        long end = ThreadObj.In(timeout.IsNil ? double.PositiveInfinity : Interval(timeout));
        while (true)
        {
            int error = With(socket, file =>
            {
                fixed (byte* at = address.Sp)
                    return UnixConnect(file, at, address.Sp.Length) == 0 ? 0 : Marshal.GetLastPInvokeError();
            });
            if (error is not (InProgress or Interrupted or Again) || !waits)
                return -(long)error;
            if (WaitForIo(socket, IoWait.Readable | IoWait.Writable, end == ThreadObj.Never ? Nil : ThreadObj.MillisecondsTo(end) / 1000.0) == 0)
                return Nil;
            if (error != Again)
                return -(long)With(socket, ErrorOf);
            // the queue of a UNIX socket is full: the connection has not begun, and the wait above does not tell when it can
            if (ThreadObj.Over(end))
                return Nil;
            Thread.Sleep(1);
        }
    }

    /// <summary>One of the addresses that ConnectFirst may use.</summary>
    readonly record struct Goal(int Family, int Type, int Protocol, RString Address, RString Local);

    /// <summary>
    /// Connects to one of several addresses, whichever answers first. Each one has a head start on the next, or until it fails.
    /// </summary>
    /// <param name="headStart">In seconds.</param>
    /// <param name="socket">What stands for the connection then. Nobody else could close it if an exception came before Ruby knows about it.</param>
    /// <returns>
    /// 0 or an error number, with the position of the address and the name of the call that failed. Null if the time is over.
    /// </returns>
    static Value ConnectFirst(Value socket, RArray addresses, double headStart, double seconds)
    {
        var goals = Array.ConvertAll(addresses.ToArray(), x =>
        {
            var a = ((RArray)x.O).ToArray();
            return new Goal((int)ToLong(a[0]), (int)ToLong(a[1]), (int)ToLong(a[2]), (RString)a[3].O, a[4].O as RString);
        });
        long end = ThreadObj.In(seconds),
            nextStart = ThreadObj.Never;
        var begun = new List<(int File, int Position)>();
        Value failure = Nil;
        int next = 0;
        void Fail(int error, int position, string call) => failure = new RArray([-(long)error, (long)position, new RString(call)]);
        Value Done(int file, int position)
        {
            begun.RemoveAll(x => x.File == file);
            Attach(socket, file, null);
            return new RArray([0L, (long)position, Nil]);
        }
        try
        {
            while (true)
            {
                while (next < goals.Length && (begun.Count == 0 || ThreadObj.Over(nextStart)))
                {
                    int position = next++;
                    var goal = goals[position];
                    int file = Create(goal.Family, goal.Type, goal.Protocol);
                    if (file < 0)
                    {
                        Fail(Marshal.GetLastPInvokeError(), position, "socket(2)");
                        continue;
                    }
                    begun.Add((file, position));
                    var (error, call) = Begin(file, goal);
                    if (error == 0)
                        return Done(file, position);
                    if (error == InProgress)
                        nextStart = ThreadObj.In(headStart);
                    else
                    {
                        Fail(error, position, call);
                        UnixClose(file);
                        begun.RemoveAt(begun.Count - 1);
                    }
                }
                if (begun.Count == 0)
                    return failure;
                var files = new UnixStream.Waiting[begun.Count + 1];
                for (int i = 0; i < begun.Count; i++)
                    files[i] = new() { File = begun[i].File, Events = UnixStream.Writable };
                bool more = next < goals.Length && nextStart != ThreadObj.Never && (end == ThreadObj.Never || nextStart < end);
                if (UnixStream.Await(files, more ? nextStart : end) == 0)
                {
                    if (ThreadObj.Over(end))
                        return Nil;
                    continue;
                }
                for (int i = begun.Count - 1; i >= 0; i--)
                {
                    if (files[i].Seen == 0)
                        continue;
                    var (file, position) = begun[i];
                    int error = ErrorOf(file);
                    if (error == 0)
                        return Done(file, position);
                    Fail(error, position, "connect(2)");
                    UnixClose(file);
                    begun.RemoveAt(i);
                }
            }
        }
        finally
        {
            foreach (var (file, _) in begun)
                UnixClose(file);
        }
    }

    static (int Error, string Call) Begin(int file, Goal goal)
    {
        if (goal.Local != null)
        {
            const int reuseAddress = 2; // SO_REUSEADDR
            int on = 1;
            UnixSetOption(file, SocketLevel, reuseAddress, &on, sizeof(int));
            fixed (byte* at = goal.Local.Sp)
                if (UnixBind(file, at, goal.Local.Sp.Length) < 0)
                    return (Marshal.GetLastPInvokeError(), "bind(2)");
        }
        fixed (byte* at = goal.Address.Sp)
        {
            int error = UnixConnect(file, at, goal.Address.Sp.Length) == 0 ? 0 : Marshal.GetLastPInvokeError();
            return (error == Interrupted ? InProgress : error, "connect(2)");
        }
    }

    /// <param name="made">What stands for the connection, or nil for its descriptor</param>
    static Value Accept(Value socket, bool waits, Value made)
    {
        WithHandle(OpenFileOf(socket), handle => UnixStream.SetNonBlocking(handle, true));
        var address = new byte[AddressSize];
        int size = 0;
        bool collected = false;
        while (true)
        {
            long file = Call(socket, waits ? IoWait.Readable : 0, listener =>
            {
                int room = address.Length;
                fixed (byte* at = address)
                {
                    int accepted = UnixAccept(listener, at, &room, CloseOnExec | NonBlocking);
                    size = Math.Min(room, address.Length);
                    return accepted;
                }
            });
            if (file >= 0)
            {
                if (!made.IsNil)
                    Attach(made, (int)file, null);
                return new RArray([made.IsNil ? file : made, Bytes(address.AsSpan(0, size))]);
            }
            if (!waits || !FreeDescriptors((int)-file, ref collected))
                return file;
        }
    }

    delegate int NameCall(int file, byte* address, int* size);

    static Value NameOf(Value socket, NameCall call) =>
        With(socket, file =>
        {
            var address = stackalloc byte[AddressSize];
            int size = AddressSize;
            return call(file, address, &size) < 0 ? Failed() : Bytes(new(address, Math.Min(size, AddressSize)));
        });

    static Value Receive(Value socket, long count, int flags, bool waits)
    {
        if (count < 0)
            throw Err(CArgumentError, "negative string size (or size too big)");
        var bytes = new byte[count];
        var address = new byte[AddressSize];
        int size = 0;
        long n = Call(socket, waits ? IoWait.Readable : 0, file =>
        {
            int room = address.Length;
            fixed (byte* to = bytes)
            fixed (byte* at = address)
            {
                var got = UnixReceive(file, to, bytes.Length, flags | DoNotWait, at, &room);
                size = Math.Min(room, address.Length);
                return got;
            }
        });
        return n < 0 ? n : new RArray([new RString(bytes, (int)Math.Min(n, count)) { Enc = REnc.Binary }, Bytes(address.AsSpan(0, size))]);
    }

    static Value Send(Value socket, RString from, int flags, RString address, bool waits)
    {
        var bytes = from.Sp.ToArray(); // another thread may change the String
        var target = address?.Sp.ToArray();
        return Call(socket, waits ? IoWait.Writable : 0, file =>
        {
            fixed (byte* at = bytes)
            fixed (byte* to = target)
                return UnixSend(file, at, bytes.Length, flags | DoNotWait, to, target?.Length ?? 0);
        });
    }

    static Value SendMessage(Value socket, RString from, int flags, RString address, RString control, bool waits)
    {
        byte[] bytes = from.Sp.ToArray(),
            target = address?.Sp.ToArray(),
            extra = control.Sp.ToArray();
        return Call(socket, waits ? IoWait.Writable : 0, file =>
        {
            fixed (byte* at = bytes)
            fixed (byte* to = target)
            fixed (byte* more = extra)
            {
                var part = new Part { At = at, Size = bytes.Length };
                var message = new Message
                {
                    Address = to,
                    AddressSize = target?.Length ?? 0,
                    Parts = &part,
                    PartCount = 1,
                    Control = more,
                    ControlSize = extra.Length,
                };
                return UnixSendMessage(file, &message, flags | DoNotWait);
            }
        });
    }

    /// <param name="limit">The size of the data, or null for all of it.</param>
    /// <param name="controlLimit">The same for the control messages.</param>
    /// <returns>The data, the address, the flags, and level, type and data of each control message.</returns>
    static Value ReceiveMessage(Value socket, long? limit, long? controlLimit, int flags, bool waits)
    {
        const int peek = 2, // MSG_PEEK
            closeOnExec = 0x40000000, // MSG_CMSG_CLOEXEC
            controlCut = 8; // MSG_CTRUNC
        if (limit < 0 || controlLimit < 0)
            throw Err(CArgumentError, "negative string size (or size too big)");
        byte[] bytes = new byte[limit ?? 4096],
            control = new byte[controlLimit ?? 4096],
            address = new byte[AddressSize];
        bool looks = limit == null || controlLimit == null; // first only look, to see how much there is
        while (true)
        {
            Message message = default;
            long n = Call(socket, waits ? IoWait.Readable : 0, file =>
            {
                fixed (byte* to = bytes)
                fixed (byte* at = address)
                fixed (byte* more = control)
                {
                    var part = new Part { At = to, Size = bytes.Length };
                    var filled = new Message
                    {
                        Address = at,
                        AddressSize = address.Length,
                        Parts = &part,
                        PartCount = 1,
                        Control = more,
                        ControlSize = control.Length,
                    };
                    var got = UnixReceiveMessage(file, &filled, flags | DoNotWait | closeOnExec | (looks ? peek : 0));
                    message = filled;
                    return got;
                }
            });
            if (n < 0)
                return n;
            var messages = ControlMessages(control.AsSpan(0, (int)message.ControlSize));
            if (looks)
            {
                foreach (var (level, type, data) in messages)
                    CloseReceived(level, type, data);
                looks = false;
                if (limit == null && n == bytes.Length)
                    (bytes, looks) = (new byte[bytes.Length * 2], true);
                if (controlLimit == null && (message.Flags & controlCut) != 0 && control.Length < 1 << 20)
                    (control, looks) = (new byte[control.Length * 2], true);
                continue;
            }
            return new RArray([
                new RString(bytes, (int)Math.Min(n, bytes.Length)) { Enc = REnc.Binary },
                Bytes(address.AsSpan(0, Math.Min(message.AddressSize, address.Length))),
                (long)message.Flags,
                new RArray([.. messages.Select(x => (Value)new RArray([(long)x.Level, (long)x.Type, Bytes(x.Data)]))]),
            ]);
        }
    }

    /// <summary>Each starts with the struct cmsghdr: its whole size, which 8 bytes have, the level and the type.</summary>
    static List<(int Level, int Type, byte[] Data)> ControlMessages(ReadOnlySpan<byte> all)
    {
        const int head = 16;
        var found = new List<(int, int, byte[])>();
        while (all.Length >= head)
        {
            long size = BinaryPrimitives.ReadInt64LittleEndian(all);
            if (size < head)
                break;
            int end = (int)Math.Min(size, all.Length);
            found.Add((BinaryPrimitives.ReadInt32LittleEndian(all[8..]), BinaryPrimitives.ReadInt32LittleEndian(all[12..]), all[head..end].ToArray()));
            all = all[Math.Min(all.Length, (end + 7) & ~7)..];
        }
        return found;
    }

    /// <summary>Closes the descriptors that came with a message, if nobody wants them.</summary>
    static void CloseReceived(int level, int type, ReadOnlySpan<byte> data)
    {
        const int rights = 1; // SCM_RIGHTS
        if (level == SocketLevel && type == rights)
            foreach (int file in MemoryMarshal.Cast<byte, int>(data))
                UnixClose(file);
    }

    static Value OptionOf(Value socket, int level, int name, int room) =>
        With(socket, file =>
        {
            var value = stackalloc byte[room];
            int size = room;
            return UnixGetOption(file, level, name, value, &size) < 0 ? Failed() : Bytes(new(value, Math.Min(size, room)));
        });

    static Value Shut(Value socket, int how)
    {
        const int reading = 0,
            writing = 1;
        var file = OpenFileOf(socket);
        switch (how)
        {
            case reading:
                file.EndReading(() => With(socket, number => UnixShutdown(number, how)));
                break;
            case writing:
                file.EndWriting(() => With(socket, number => UnixShutdown(number, how)));
                break;
        }
        return Nil;
    }

    public static void Define()
    {
        var c = Sing((RClass)((RClass)CObject.K["Boule"].O).K["Sock"].O);

        void Does(string name, int count, Func<Value[], Value> body) =>
            DA(c, name, count, count, (s, b, a) => OperatingSystem.IsLinux() ? body(a) : throw NotHere(name));
        static int I(Value v) => (int)ToLong(v);

        // These attach the new descriptors to objects of Ruby. An exception from another thread could come before Ruby gets a number.
        Does("open", 5, a =>
        {
            int file = Create(I(a[1]), I(a[2]), I(a[3]));
            if (file < 0)
                return Failed();
            Attach(a[0], file, a[4].IsNil ? null : a[4].O.ToString());
            return 0L;
        });
        Does("open_pair", 5, a =>
        {
            var ends = stackalloc int[2];
            if (UnixPair(I(a[2]), I(a[3]) | CloseOnExec | NonBlocking, I(a[4]), ends) < 0)
                return Failed();
            Attach(a[0], ends[0], null);
            Attach(a[1], ends[1], null);
            return 0L;
        });
        Does("attach", 2, a =>
        {
            Attach(a[0], I(a[1]), null);
            return a[0];
        });
        Does("close", 1, a => (long)UnixClose(I(a[0])));
        // with true for waiting. Then nil means that the time is over
        Does("connect", 4, a => Connect(a[0], (RString)a[1].O, a[2], Truthy(a[3])));
        Does("connect_first", 4, a =>
            ConnectFirst(a[0], (RArray)a[1].O, a[2].IsNil ? double.PositiveInfinity : Interval(a[2]), a[3].IsNil ? double.PositiveInfinity : Interval(a[3])));
        Does("bind", 2, a => With(a[0], file =>
        {
            var address = (RString)a[1].O;
            fixed (byte* at = address.Sp)
                return UnixBind(file, at, address.Sp.Length) < 0 ? Failed() : 0L;
        }));
        Does("listen", 2, a =>
        {
            var result = With(a[0], file => UnixListen(file, I(a[1])) < 0 ? Failed() : 0L);
            OpenFileOf(a[0]).Listens();
            return result;
        });
        Does("accept", 3, a => Accept(a[0], Truthy(a[1]), a[2]));
        Does("getsockname", 1, a => NameOf(a[0], UnixLocalName));
        Does("getpeername", 1, a => NameOf(a[0], UnixPeerName));
        Does("getsockopt", 4, a => OptionOf(a[0], I(a[1]), I(a[2]), I(a[3])));
        Does("setsockopt", 4, a => With(a[0], file =>
        {
            var value = (RString)a[3].O;
            fixed (byte* at = value.Sp)
                return UnixSetOption(file, I(a[1]), I(a[2]), at, value.Sp.Length) < 0 ? Failed() : 0L;
        }));
        Does("shutdown", 2, a => With(a[0], file => UnixShutdown(file, I(a[1])) < 0 ? Failed() : 0L));
        Does("close_one", 2, a => Shut(a[0], I(a[1])));
        Does("unread?", 1, a => OpenFileOf(a[0]).HasUnread);
        Does("reads?", 1, a => OpenFileOf(a[0]).Reads);
        Does("writes?", 1, a => OpenFileOf(a[0]).Writes);
        Does("recvfrom", 4, a => Receive(a[0], ToLong(a[1]), I(a[2]), Truthy(a[3])));
        Does("sendto", 5, a => Send(a[0], (RString)a[1].O, I(a[2]), a[3].O as RString, Truthy(a[4])));
        Does("recvmsg", 5, a => ReceiveMessage(a[0], a[1].IsNil ? null : ToLong(a[1]), a[2].IsNil ? null : ToLong(a[2]), I(a[3]), Truthy(a[4])));
        Does("sendmsg", 6, a => SendMessage(a[0], (RString)a[1].O, I(a[2]), a[3].O as RString, (RString)a[4].O, Truthy(a[5])));
        Does("close_received", 1, a =>
        {
            CloseReceived(SocketLevel, 1, ((RString)a[0].O).Sp);
            return Nil;
        });
        // what a descriptor stands for, or an error
        Does("type_of", 1, a =>
        {
            const int type = 3; // SO_TYPE
            int value = 0,
                size = sizeof(int);
            return UnixGetOption(I(a[0]), SocketLevel, type, &value, &size) < 0 ? Failed() : (long)value;
        });
        DefineNames(Does);
    }
}
