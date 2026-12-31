using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>
/// The calls for sockets, as singleton methods of the module Boule::Sock. The classes are in lib/socket.so.rb. An address is a String with
/// the struct sockaddr. A call that fails returns the error number, negative. Not for Windows.
/// .NET does what it can, so that this part can work on other systems, too. The C library does the rest with the same descriptor: what .NET
/// has no method for, what it does slower, and where its answer is not the one of the system. When .NET fails, the C library often tries
/// again, because .NET has one error for several of the system. .NET does not see what the C library did, such as listen, and then refuses
/// what depends on it.
/// </summary>
static unsafe partial class Sockets
{
    static readonly bool mac = OperatingSystem.IsMacOS(),
        windows = OperatingSystem.IsWindows();

    /// <summary>
    /// The functions are called the same on Windows. A SOCKET has 64 bits there, of which the system uses 32, and an unsigned number, which is
    /// no loss, either.
    /// </summary>
    static Sockets()
    {
        if (!windows)
            return;
        _ = Socket.OSSupportsIPv4; // .NET calls WSAStartup then
    }

    /// <summary>The number of the error that the C library had, or Windows' own functions for sockets.</summary>
    static int LastError()
    {
        int error = Marshal.GetLastPInvokeError();
        return windows ? NetStream.NumberOf((SocketError)error) : error;
    }

    const int CloseOnExec = 0x80000, // SOCK_CLOEXEC, only on Linux
        NonBlocking = 0x800, // SOCK_NONBLOCK, only on Linux
        Interrupted = 4, // EINTR
        InvalidArgument = 22, // EINVAL
        Denied = 13, // EACCES
        AddressSize = 2048; // more than any address has
    static readonly int DoNotWait = mac ? 0x80 : windows ? 0 : 0x40, // MSG_DONTWAIT
        SocketLevel = mac || windows ? 0xffff : 1, // SOL_SOCKET
        ReuseAddress = mac || windows ? 4 : 2, // SO_REUSEADDR
        Again = SystemCalls.Again,
        InProgress = NetStream.NumberOf(SocketError.InProgress),
        Already = NetStream.NumberOf(SocketError.AlreadyInProgress),
        IsConnected = NetStream.NumberOf(SocketError.IsConnected),
        NotSocket = NetStream.NumberOf(SocketError.NotSocket);

    [DllImport("libc", EntryPoint = "socket", SetLastError = true)]
    static extern int UnixSocket(int family, int type, int protocol);

    [DllImport("libc", EntryPoint = "socketpair", SetLastError = true)]
    static extern int UnixPair(int family, int type, int protocol, int* ends);

    [DllImport("libc", EntryPoint = "connect", SetLastError = true)]
    static extern int UnixConnect(int file, byte* address, int size);

    [DllImport("libc", EntryPoint = "bind", SetLastError = true)]
    static extern int UnixBind(int file, byte* address, int size);

    [DllImport("libc", EntryPoint = "getsockname", SetLastError = true)]
    static extern int UnixLocalName(int file, byte* address, int* size);

    [DllImport("libc", EntryPoint = "getpeername", SetLastError = true)]
    static extern int UnixPeerName(int file, byte* address, int* size);

    [DllImport("libc", EntryPoint = "getsockopt", SetLastError = true)]
    static extern int UnixGetOption(int file, int level, int name, void* value, int* size);

    [DllImport("libc", EntryPoint = "setsockopt", SetLastError = true)]
    static extern int UnixSetOption(int file, int level, int name, byte* value, int size);

    [DllImport("libc", EntryPoint = "recvfrom", SetLastError = true)]
    static extern nint UnixReceive(int file, byte* to, nint count, int flags, byte* address, int* size);

    [DllImport("libc", EntryPoint = "sendto", SetLastError = true)]
    static extern nint UnixSend(int file, byte* from, nint count, int flags, byte* address, int size);

    [DllImport("libc", EntryPoint = "recvmsg", SetLastError = true)]
    static extern nint UnixReceiveMessage(int file, Message* message, int flags);

    [DllImport("libc", EntryPoint = "sendmsg", SetLastError = true)]
    static extern nint UnixSendMessage(int file, Message* message, int flags);

    [DllImport("libc", EntryPoint = "listen", SetLastError = true)]
    static extern int UnixListen(int file, int waiting);

    [DllImport("libc", EntryPoint = "accept4", SetLastError = true)]
    static extern int LinuxAccept(int file, byte* address, int* size, int flags);

    [DllImport("libc", EntryPoint = "accept", SetLastError = true)]
    static extern int MacAccept(int file, byte* address, int* size);

    [DllImport("libc", EntryPoint = "shutdown", SetLastError = true)]
    static extern int UnixShutdown(int file, int how);

    [DllImport("libc", EntryPoint = "close")]
    static extern int UnixClose(int file);

    [DllImport("ws2_32")]
    static extern int closesocket(int file);

    static int CloseSocket(int file) => windows ? closesocket(file) : UnixClose(file);

    // These three make sockets that child processes do not inherit. macOS cannot do it at once, see SystemCalls.AloneOnMac

    static int NewSocket(int family, int type, int protocol)
    {
        using var alone = SystemCalls.AloneOnMac();
        return mac || windows ? NotInherited(UnixSocket(family, type, protocol)) : UnixSocket(family, type | CloseOnExec | NonBlocking, protocol);
    }

    static int NewPair(int family, int type, int protocol, int* ends)
    {
        if (windows)
            return PairOnWindows(family, type, protocol, ends);
        if (!mac)
            return UnixPair(family, type | CloseOnExec | NonBlocking, protocol, ends);
        using var alone = SystemCalls.AloneOnMac();
        int result = UnixPair(family, type, protocol, ends);
        if (result == 0)
        {
            NotInherited(ends[0]);
            NotInherited(ends[1]);
        }
        return result;
    }

    /// <summary>Two sockets that are connected to each other, by way of one that listens for a moment. The system has nothing else.</summary>
    static int PairOnWindows(int family, int type, int protocol, int* ends)
    {
        var known = FamilyOf(family);
        string path = null;
        try
        {
            using var listener = new Socket(known, SocketType.Stream, (ProtocolType)protocol);
            if (known == AddressFamily.Unix)
                path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName());
            else if (known != AddressFamily.InterNetwork || type != (int)SocketType.Stream)
                throw new SocketException((int)SocketError.OperationNotSupported);
            listener.Bind(path == null ? new IPEndPoint(IPAddress.Loopback, 0) : new UnixDomainSocketEndPoint(path));
            listener.Listen(1);
            var one = new Socket(known, SocketType.Stream, (ProtocolType)protocol);
            one.Connect(listener.LocalEndPoint!);
            Socket other;
            do
                other = listener.Accept();
            while (path == null && !other.RemoteEndPoint!.Equals(one.LocalEndPoint)); // somebody else may have found the port
            (ends[0], ends[1]) = (Release(other), Release(one)); // as in CRuby: the first one has the path
            return 0;
        }
        catch (SocketException e)
        {
            Marshal.SetLastPInvokeError(NetStream.NumberOf(e.SocketErrorCode));
            return -1;
        }
        finally
        {
            if (path != null)
                System.IO.File.Delete(path);
        }
    }

    static int UnixAccept(int file, byte* address, int* size)
    {
        using var alone = SystemCalls.AloneOnMac();
        return mac || windows ? NotInherited(MacAccept(file, address, size)) : LinuxAccept(file, address, size, CloseOnExec | NonBlocking);
    }

    static int NotInherited(int file)
    {
        if (file >= 0 && !windows) // there child processes only get their standard streams
            SystemCalls.CloseOnExec(file);
        return file;
    }

    /// <summary>
    /// The struct msghdr on 64-bit processors. The C library musl has smaller numbers, followed by zeros. So has macOS, but there the flags
    /// follow ControlSize at once, in its upper half: see Finish.
    /// </summary>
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

        /// <summary>After recvmsg: puts the last two where Linux has them.</summary>
        public void Finish()
        {
            if (mac)
                (ControlSize, Flags) = ((nint)(uint)ControlSize, (int)(ControlSize >> 32));
        }
    }

    /// <summary>The struct iovec.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Part
    {
        public byte* At;
        public nint Size;
    }

    static RString Bytes(ReadOnlySpan<byte> from) => new(from.ToArray()) { Enc = REnc.Binary };

    static Value Failed() => -(long)LastError();

    /// <summary>Uses the descriptor of a socket. Another thread that closes the socket meanwhile does not take it away.</summary>
    static T With<T>(Value socket, Func<int, T> use) =>
        StreamOf(socket) is { } stream ? stream.Use(net => use((int)net.Handle)) : WithHandle(OpenFileOf(socket), handle => use(handle.Number));

    /// <summary>Null after `reopen` with something else than a socket.</summary>
    static NetStream StreamOf(Value socket) => OpenFileOf(socket).Inner as NetStream;

    /// <summary>A call of .NET. It gives 0 or more, or the error as a negative number.</summary>
    static long Net(Socket socket, Func<Socket, long> call)
    {
        try
        {
            return call(socket);
        }
        catch (SocketException e)
        {
            return -NetStream.NumberOf(e.SocketErrorCode);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException and not ObjectDisposedException)
        {
            return -InvalidArgument; // .NET has checked what the system would refuse, such as accept without listen
        }
    }

    static long Net(Value socket, Func<Socket, long> call) => StreamOf(socket)?.Use(net => Net(net, call)) ?? -NotSocket;

    /// <summary>A call of .NET. If it fails, the C library does it again, and may tell a better error.</summary>
    static long Net(Value socket, Action<Socket> call, Func<int, long> again) =>
        StreamOf(socket)?.Use(net => Net(net, call) is < 0 ? again((int)net.Handle) is >= 0 and var n ? n : -(long)LastError() : 0)
        ?? -NotSocket;

    static long Net(Socket socket, Action<Socket> call) =>
        Net(socket, x =>
        {
            call(x);
            return 0;
        });

    /// <summary>An address that .NET passes on as it is.</summary>
    sealed class Address(byte[] bytes) : EndPoint
    {
        public byte[] Bytes => bytes;
        public override AddressFamily AddressFamily => bytes.Length < 2 ? AddressFamily.Unspecified : FamilyOf(NumberOfFamily(bytes));

        public override SocketAddress Serialize()
        {
            var address = new SocketAddress(AddressFamily, Math.Max(2, bytes.Length));
            bytes.CopyTo(address.Buffer);
            return address;
        }

        public override EndPoint Create(SocketAddress address) => new Address(BytesOf(address));
    }

    static byte[] BytesOf(SocketAddress address)
    {
        var bytes = address.Buffer.Span[..address.Size].ToArray();
        if (mac && bytes.Length is > 0 and < 256)
            bytes[0] = (byte)bytes.Length; // .NET does not set it
        return bytes;
    }

    /// <summary>The family in a struct sockaddr: on macOS after a byte with the size.</summary>
    static int NumberOfFamily(ReadOnlySpan<byte> address) => mac ? address[1] : MemoryMarshal.Read<ushort>(address);

    static AddressFamily FamilyOf(int family) =>
        family switch
        {
            1 => AddressFamily.Unix,
            2 => AddressFamily.InterNetwork,
            _ when family == (mac ? 30 : windows ? 23 : 10) => AddressFamily.InterNetworkV6,
            _ => AddressFamily.Unspecified,
        };

    /// <summary>A call of the C library that does not wait. When it would have to, this waits, and then calls again.</summary>
    /// <param name="events">What to wait for, or 0 to return then, too.</param>
    static long Call(Value socket, int events, Func<int, long> call) =>
        Repeat(socket, events, () => With(socket, file => call(file) is >= 0 and var n ? n : -(long)LastError()));

    /// <summary>The same for a call of .NET.</summary>
    static long CallNet(Value socket, int events, Func<Socket, long> call) => Repeat(socket, events, () => Net(socket, call));

    static long Repeat(Value socket, int events, Func<long> call)
    {
        while (true)
        {
            long result = call();
            if (result == -Interrupted)
                continue;
            if (result != -Again || events == 0)
                return result;
            var timeout = OpenFileOf(socket).Timeout;
            WaitForIo(socket, events, Truthy(timeout) ? timeout : Nil, true);
        }
    }

    /// <summary>A new socket, or null and the number of the error.</summary>
    static (Socket Made, int Error) Create(int family, int type, int protocol)
    {
        bool collected = false;
        while (true)
        {
            // an IPv6 socket of .NET would not take IPv4 connections, whatever the settings of the system say
            if (FamilyOf(family) is var known && (windows || known is AddressFamily.Unix or AddressFamily.InterNetwork))
                try
                {
                    using var alone = SystemCalls.AloneOnMac();
                    return (new(known, (SocketType)type, (ProtocolType)protocol) { Blocking = false }, 0);
                }
                catch (SocketException) { }
            int file = NewSocket(family, type, protocol);
            if (file >= 0)
                return (Wrap(file), 0);
            int error = LastError();
            if (!FreeDescriptors(error, ref collected))
                return (null, error);
        }
    }

    /// <summary>A Socket for a descriptor that it closes.</summary>
    static Socket Wrap(int file) => new(new SafeSocketHandle(file, true)) { Blocking = false };

    /// <summary>The descriptor of a socket, for somebody who closes it from now on.</summary>
    static int Release(Socket net)
    {
        int file = (int)net.Handle;
        net.SafeHandle.SetHandleAsInvalid();
        GC.SuppressFinalize(net);
        return file;
    }

    /// <summary>Makes a new IO stand for a socket.</summary>
    static void Attach(Value socket, Socket net, string path) =>
        ((IoObj)socket.O).Stream = FileFor(new NetStream(net), path);

    static IoFile FileFor(NetStream net, string path) => new(net, path) { Binary = true, Sync = true, Enc = REnc.Binary };

    static void Attach(Value socket, int file, string path) => Attach(socket, Wrap(file), path);

    /// <summary>The error of a connection that was being made, or 0.</summary>
    static int ErrorOf(int file)
    {
        int error = mac || windows ? 0x1007 : 4; // SO_ERROR
        int value = 0,
            size = sizeof(int);
        return UnixGetOption(file, SocketLevel, error, &value, &size) < 0 ? LastError() : windows ? NetStream.NumberOf((SocketError)value) : value;
    }

    /// <summary>
    /// By the C library: .NET refuses a second attempt with the same socket, and confuses errors of UNIX sockets.
    /// </summary>
    /// <returns>0, an error number, or null if the time is over.</returns>
    static Value Connect(Value socket, RString address, Value timeout, bool waits)
    {
        WithHandle(OpenFileOf(socket), handle => UnixStream.SetNonBlocking(handle, true));
        long end = ThreadObj.In(timeout.IsNil ? double.PositiveInfinity : Interval(timeout));
        for (bool retried = WouldWait.Current is { Again: true }; ; retried = true)
        {
            int error = With(socket, file =>
            {
                fixed (byte* at = address.Sp)
                    return UnixConnect(file, at, address.Sp.Length) == 0 ? 0
                        : LastError() is var failed && windows && failed == Again ? InProgress // that is what it says there
                        : failed;
            });
            if (retried && error == IsConnected) // on macOS, also if the connection failed
                return -(long)With(socket, ErrorOf);
            if (retried && error == Already)
                error = InProgress;
            if (error != InProgress && error != Interrupted && error != Again || !waits)
                return -(long)error;
            if (WaitForIo(socket, IoWait.Readable | IoWait.Writable, timeout.IsNil || WouldWait.Current != null ? timeout : ThreadObj.SecondsTo(end)) == 0)
                return Nil;
            if (error != Again)
                return -(long)With(socket, ErrorOf);
            // the queue of a UNIX socket is full: the connection has not begun, and the wait above does not tell when it can
            if (ThreadObj.Over(end))
                return Nil;
            Thread.Sleep(1);
        }
    }

    /// <summary>The same with .NET.</summary>
    static int ErrorOf(Socket net) =>
        NetStream.NumberOf((SocketError)(int)net.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.Error));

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
            return new Goal((int)ToLong(a[0]), (int)ToLong(a[1]), (int)ToLong(a[2]), ToStr(a[3]), (a[4].O as RString)?.Settled);
        });
        long end = ThreadObj.In(seconds),
            nextStart = ThreadObj.Never;
        var begun = new List<(Socket Net, int Position)>();
        Value failure = Nil;
        int next = 0;
        void Fail(int error, int position, string call) => failure = new RArray([-(long)error, (long)position, new RString(call)]);
        Value Done(Socket net, int position)
        {
            begun.RemoveAll(x => x.Net == net);
            Attach(socket, net, null);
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
                    var (net, refused) = Create(goal.Family, goal.Type, goal.Protocol);
                    if (net == null)
                    {
                        Fail(refused, position, "socket(2)");
                        continue;
                    }
                    begun.Add((net, position));
                    var (error, call) = Begin(net, goal);
                    if (error == 0)
                        return Done(net, position);
                    if (error == InProgress)
                        nextStart = ThreadObj.In(headStart);
                    else
                    {
                        Fail(error, position, call);
                        net.Dispose();
                        begun.RemoveAt(begun.Count - 1);
                    }
                }
                if (begun.Count == 0)
                    return failure;
                var files = new UnixStream.Waiting[begun.Count + 1];
                for (int i = 0; i < begun.Count; i++)
                    files[i] = new() { File = windows ? WindowsCalls.WithoutDescriptor(begun[i].Net) : (int)begun[i].Net.Handle, Events = UnixStream.Writable };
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
                    var (net, position) = begun[i];
                    int error = ErrorOf(net);
                    if (error == 0)
                        return Done(net, position);
                    Fail(error, position, "connect(2)");
                    net.Dispose();
                    begun.RemoveAt(i);
                }
            }
        }
        finally
        {
            foreach (var (net, _) in begun)
                net.Dispose();
        }
    }

    static (int Error, string Call) Begin(Socket net, Goal goal)
    {
        if (goal.Local != null)
        {
            // .NET's own option for this sets SO_REUSEPORT, too
            long bound = Net(net, x =>
            {
                x.SetRawSocketOption(SocketLevel, ReuseAddress, BitConverter.GetBytes(1));
                x.Bind(new Address(goal.Local.Sp.ToArray()));
            });
            if (bound < 0)
                return ((int)-bound, "bind(2)");
        }
        long begun = Net(net, x => x.Connect(new Address(goal.Address.Sp.ToArray())));
        if (begun == -Denied) // or EPERM
            fixed (byte* at = goal.Address.Sp)
                begun = UnixConnect((int)net.Handle, at, goal.Address.Sp.Length) < 0 ? -LastError() : 0;
        return (begun == -Interrupted || begun == -Again ? InProgress : (int)-begun, "connect(2)");
    }

    static long Bind(Value socket, byte[] address)
    {
        long Unix(int file)
        {
            fixed (byte* at = address.Length > 0 ? address : [0]) // macOS has another error for no address at all
                return UnixBind(file, at, address.Length);
        }
        // .NET would set SO_REUSEADDR for TCP, and then two sockets can have the same address
        return StreamOf(socket)?.Use(net => net.ProtocolType == ProtocolType.Tcp && !Reuses(net)) == true
            ? Call(socket, 0, Unix)
            : Net(socket, net => net.Bind(new Address(address)), Unix);
    }

    static bool Reuses(Socket net)
    {
        int value = 0;
        net.GetRawSocketOption(SocketLevel, ReuseAddress, new Span<byte>(&value, sizeof(int)));
        return value != 0;
    }

    /// <param name="made">What stands for the connection, or nil for its descriptor</param>
    static Value Accept(Value socket, bool waits, Value made)
    {
        WithHandle(OpenFileOf(socket), handle => UnixStream.SetNonBlocking(handle, true));
        bool collected = false;
        while (true)
        {
            Socket net = null;
            byte[] address = null;
            long result = CallNet(socket, waits ? IoWait.Readable : 0, listener =>
            {
                // Accept has no other way to say that nobody is there than an exception, which takes long
                if (!listener.Poll(0, SelectMode.SelectRead))
                    return (int)listener.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.AcceptConnection) != 0 ? -Again : -InvalidArgument;
                using (SystemCalls.AloneOnMac()) // .NET cannot do it at once, either
                    net = listener.Accept();
                var from = net.RemoteEndPoint;
                address = from is Address known ? known.Bytes : BytesOf(from.Serialize());
                return 0;
            });
            if (result == -InvalidArgument) // .NET did not see how it began to listen, or it does not
                result = Call(socket, waits ? IoWait.Readable : 0, listener =>
                {
                    var from = stackalloc byte[AddressSize];
                    int size = AddressSize,
                        file = UnixAccept(listener, from, &size);
                    if (file < 0)
                        return file;
                    net = Wrap(file);
                    address = new Span<byte>(from, Math.Min(size, AddressSize)).ToArray();
                    return 0;
                });
            if (result == 0)
            {
                if (made.IsNil)
                    return new RArray([windows ? NetStream.NumberFor(net) : (long)Release(net), Bytes(address)]);
                Attach(made, net, null);
                return new RArray([made, Bytes(address)]);
            }
            if (!waits || !FreeDescriptors((int)-result, ref collected))
                return result;
        }
    }

    delegate int NameCall(int file, byte* address, int* size);

    static Value NameOf(Value socket, NameCall call) =>
        With(socket, file =>
        {
            var address = stackalloc byte[AddressSize];
            int size = AddressSize;
            if (call(file, address, &size) >= 0)
                return Bytes(new(address, Math.Min(size, AddressSize)));
            const int noAddress = 22; // EINVAL
            if (!windows || LastError() is not noAddress)
                return Failed();
            // Windows only knows the address of a socket that has one. As in CRuby, the others at least tell their family
            var family = StreamOf(socket).Use(net => net.AddressFamily);
            var nothing = new byte[family == AddressFamily.InterNetwork ? 16 : 28];
            BinaryPrimitives.WriteInt16LittleEndian(nothing, (short)family);
            return Bytes(nothing);
        });

    /// <summary>On Windows these functions return an int.</summary>
    static nint Whole(nint result) => windows ? (int)result : result;

    static Value Receive(Value socket, long count, int flags, bool waits) => Receive(socket, count, flags, waits, out _);

    /// <param name="cut">Whether the message was longer. Only Windows says so.</param>
    static Value Receive(Value socket, long count, int flags, bool waits, out bool cut)
    {
        if (count < 0)
            throw Err(CArgumentError, "negative string size (or size too big)");
        var bytes = new byte[count];
        var address = new byte[AddressSize];
        int size = 0;
        bool longer = false;
        long n = Call(socket, waits ? IoWait.Readable : 0, file =>
        {
            const int tooLong = 10040; // WSAEMSGSIZE
            int room = address.Length;
            fixed (byte* to = bytes)
            fixed (byte* at = address)
            {
                var got = Whole(UnixReceive(file, to, bytes.Length, flags | DoNotWait, at, &room));
                longer = windows && got < 0 && Marshal.GetLastPInvokeError() == tooLong;
                size = windows && room == address.Length ? 0 : Math.Min(room, address.Length); // Windows leaves it alone for connections
                return longer ? bytes.Length : got;
            }
        });
        cut = longer;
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
                return Whole(UnixSend(file, at, bytes.Length, flags | DoNotWait, to, target?.Length ?? 0));
        });
    }

    static Value SendMessage(Value socket, RString from, int flags, RString address, RString control, bool waits)
    {
        byte[] bytes = from.Sp.ToArray(),
            target = address?.Sp.ToArray(),
            extra = control.Sp.ToArray();
        if (windows)
            return extra.Length == 0 ? Send(socket, from, flags, address, waits) : throw NotHere("sendmsg");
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
        const int peek = 2; // MSG_PEEK
        int closeOnExec = mac ? 0 : 0x40000000, // MSG_CMSG_CLOEXEC
            controlCut = mac ? 0x20 : 8; // MSG_CTRUNC
        if (limit < 0 || controlLimit < 0)
            throw Err(CArgumentError, "negative string size (or size too big)");
        if (windows) // the longest datagram has 64 KB
        {
            const long isCut = 0x100; // MSG_TRUNC
            var got = Receive(socket, limit ?? 1 << 16, flags, waits, out bool cut);
            return got.O is RArray parts ? new RArray([.. parts.ToArray(), cut ? isCut : 0, new RArray()]) : got;
        }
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
                    using var alone = SystemCalls.AloneOnMac();
                    var got = UnixReceiveMessage(file, &filled, flags | DoNotWait | closeOnExec | (looks ? peek : 0));
                    filled.Finish();
                    message = filled;
                    if (mac && got >= 0)
                        foreach (var (level, type, data) in ControlMessages(control.AsSpan(0, (int)message.ControlSize)))
                            foreach (int received in Received(level, type, data))
                                NotInherited(received);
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

    /// <summary>Each starts with the struct cmsghdr: its whole size, which 8 bytes have, on macOS 4, the level and the type.</summary>
    static List<(int Level, int Type, byte[] Data)> ControlMessages(ReadOnlySpan<byte> all)
    {
        int unit = mac ? 4 : 8,
            head = unit + 8;
        var found = new List<(int, int, byte[])>();
        while (all.Length >= head)
        {
            long size = mac ? BinaryPrimitives.ReadUInt32LittleEndian(all) : BinaryPrimitives.ReadInt64LittleEndian(all);
            if (size < head)
                break;
            int end = (int)Math.Min(size, all.Length);
            found.Add((BinaryPrimitives.ReadInt32LittleEndian(all[unit..]), BinaryPrimitives.ReadInt32LittleEndian(all[(unit + 4)..]), all[head..end].ToArray()));
            all = all[Math.Min(all.Length, (end + unit - 1) & -unit)..];
        }
        return found;
    }

    /// <summary>Closes the descriptors that came with a message, if nobody wants them.</summary>
    static void CloseReceived(int level, int type, ReadOnlySpan<byte> data)
    {
        foreach (int file in Received(level, type, data))
            CloseSocket(file);
    }

    static ReadOnlySpan<int> Received(int level, int type, ReadOnlySpan<byte> data)
    {
        const int rights = 1; // SCM_RIGHTS
        return level == SocketLevel && type == rights ? MemoryMarshal.Cast<byte, int>(data) : [];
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
            DA(c, name, count, count, (s, b, a) => body(a));
        static int I(Value v) => (int)ToLong(v);

        // These attach the new descriptors to objects of Ruby. An exception from another thread could come before Ruby gets a number.
        Does("open", 5, a =>
        {
            var (made, error) = Create(I(a[1]), I(a[2]), I(a[3]));
            if (made == null)
                return -(long)error;
            Attach(a[0], made, a[4].IsNil ? null : a[4].O.ToString());
            return 0L;
        });
        Does("open_pair", 5, a =>
        {
            var ends = stackalloc int[2];
            bool collected = false;
            while (NewPair(I(a[2]), I(a[3]), I(a[4]), ends) < 0)
                if (!FreeDescriptors(LastError(), ref collected))
                    return Failed();
            Attach(a[0], ends[0], null);
            Attach(a[1], ends[1], null);
            return 0L;
        });
        Does("attach", 2, a =>
        {
            var net = NetStream.On(new Descriptor(I(a[1]), true));
            ((IoObj)a[0].O).Stream = FileFor(net, null);
            return a[0];
        });
        Does("close", 1, a => (long)SystemCalls.Close(I(a[0])));
        // with true for waiting. Then nil means that the time is over
        Does("connect", 4, a => Connect(a[0], ToStr(a[1]), a[2], Truthy(a[3])));
        Does("connect_first", 4, a =>
            ConnectFirst(a[0], (RArray)a[1].O, a[2].IsNil ? double.PositiveInfinity : Interval(a[2]), a[3].IsNil ? double.PositiveInfinity : Interval(a[3])));
        Does("bind", 2, a => Bind(a[0], ((RString)a[1].O).Sp.ToArray()));
        Does("listen", 2, a =>
        {
            int length = ToInt(a[1]);
            long result = Net(a[0], net => net.Listen(length), file => UnixListen(file, length));
            OpenFileOf(a[0]).Listens();
            return result;
        });
        Does("accept", 3, a => Accept(a[0], Truthy(a[1]), a[2]));
        Does("getsockname", 1, a => NameOf(a[0], UnixLocalName));
        Does("getpeername", 1, a => NameOf(a[0], UnixPeerName));
        Does("getsockopt", 4, a => OptionOf(a[0], I(a[1]), I(a[2]), I(a[3])));
        Does("setsockopt", 4, a =>
        {
            var (level, name, value) = (I(a[1]), I(a[2]), ToStr(a[3]));
            return Net(a[0], net => net.SetRawSocketOption(level, name, value.Sp), file =>
            {
                fixed (byte* at = value.Sp)
                    return UnixSetOption(file, level, name, at, value.Sp.Length);
            });
        });
        Does("shutdown", 2, a => With(a[0], file => UnixShutdown(file, I(a[1])) < 0 ? Failed() : 0L));
        Does("close_one", 2, a => Shut(a[0], I(a[1])));
        Does("unread?", 1, a => OpenFileOf(a[0]).HasUnread);
        Does("reads?", 1, a => OpenFileOf(a[0]).Reads);
        Does("writes?", 1, a => OpenFileOf(a[0]).Writes);
        Does("recvfrom", 4, a => Receive(a[0], ToLong(a[1]), I(a[2]), Truthy(a[3])));
        Does("sendto", 5, a => Send(a[0], ToStr(a[1]), I(a[2]), (a[3].O as RString)?.Settled, Truthy(a[4])));
        Does("recvmsg", 5, a => ReceiveMessage(a[0], a[1].IsNil ? null : ToLong(a[1]), a[2].IsNil ? null : ToLong(a[2]), I(a[3]), Truthy(a[4])));
        Does("sendmsg", 6, a => SendMessage(a[0], ToStr(a[1]), I(a[2]), (a[3].O as RString)?.Settled, ToStr(a[4]), Truthy(a[5])));
        foreach (var name in new[] { "connect", "accept", "recvfrom", "sendto", "recvmsg", "sendmsg" })
            ScheduleFunction(c, name, name == "connect" ? Nil : -(long)Again);
        Does("close_received", 1, a =>
        {
            CloseReceived(SocketLevel, 1, ((RString)a[0].O).Sp);
            return Nil;
        });
        // what a descriptor stands for, or an error
        Does("type_of", 1, a =>
        {
            int type = mac || windows ? 0x1008 : 3; // SO_TYPE
            int value = 0,
                size = sizeof(int),
                file = I(a[0]);
            if (windows && (file = NetStream.SocketAt(file)) < 0)
                return -(long)NotSocket;
            return UnixGetOption(file, SocketLevel, type, &value, &size) < 0 ? Failed() : (long)value;
        });
        DefineNames(Does);
    }
}
