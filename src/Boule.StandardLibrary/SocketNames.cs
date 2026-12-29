using System.Buffers.Binary;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

// Names of hosts, services and network interfaces. The C library looks them up, so that its configuration counts.
static unsafe partial class Sockets
{
    /// <summary>The struct addrinfo. macOS and Windows have the address and the name the other way round.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct AddressInfo
    {
        public int Flags,
            Family,
            Type,
            Protocol,
            Size;
        readonly byte* first,
            second;
        public AddressInfo* Next;
        public readonly byte* Address => mac || windows ? second : first;
        public readonly byte* Name => mac || windows ? first : second;
    }

    /// <summary>The struct servent.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Service
    {
        public byte* Name;
        public byte** Others;
        readonly nint first,
            second; // the port and the protocol, on Windows the other way round
        public readonly ushort Port => BinaryPrimitives.ReverseEndianness((ushort)(windows ? second : first));
    }

    /// <summary>The struct hostent.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Host
    {
        public byte* Name;
        public byte** Others;
        readonly int first,
            second;
        public byte** Addresses;
        public readonly int Family => windows ? first & 0xffff : first;
        public readonly int Size => windows ? first >> 16 : second;
    }

    /// <summary>The struct ifaddrs.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Interface
    {
        public Interface* Next;
        public byte* Name;
        public uint Flags;
        public byte* Address,
            Mask,
            Other; // for broadcasts, or of the other end
        public nint Data;
    }

    [DllImport("libc", EntryPoint = "getaddrinfo", SetLastError = true)]
    static extern int UnixAddresses(byte* host, byte* service, AddressInfo* hints, AddressInfo** result);

    [DllImport("libc", EntryPoint = "freeaddrinfo")]
    static extern void UnixFree(AddressInfo* list);

    [DllImport("libc", EntryPoint = "getnameinfo", SetLastError = true)]
    static extern int UnixNames(byte* address, int size, byte* host, int hostSize, byte* service, int serviceSize, int flags);

    [DllImport("libc", EntryPoint = "gai_strerror")]
    static extern nint UnixNameError(int error);

    [DllImport("libc", EntryPoint = "gethostname", SetLastError = true)]
    static extern int UnixHostName(byte* name, nint size);

    [DllImport("libc", EntryPoint = "getservbyname")]
    static extern Service* UnixService(byte* name, byte* protocol);

    [DllImport("libc", EntryPoint = "getservbyport")]
    static extern Service* UnixService(int port, byte* protocol);

    [DllImport("libc", EntryPoint = "gethostbyname")]
    static extern Host* UnixHost(byte* name);

    [DllImport("libc", EntryPoint = "gethostbyaddr")]
    static extern Host* UnixHost(byte* address, int size, int family);

    [DllImport("libc", EntryPoint = "getifaddrs", SetLastError = true)]
    static extern int UnixInterfaces(Interface** list);

    [DllImport("libc", EntryPoint = "freeifaddrs")]
    static extern void UnixFree(Interface* list);

    [DllImport("libc", EntryPoint = "if_nametoindex")]
    static extern uint UnixInterfaceNumber(byte* name);

    [DllImport("libc", EntryPoint = "if_indextoname")]
    static extern byte* UnixInterfaceName(uint number, byte* name);

    static readonly System.Buffers.SearchValues<char> addressLetters = System.Buffers.SearchValues.Create("0123456789abcdefABCDEF:.");

    /// <summary>The functions that return a struct use the same one for each call.</summary>
    static readonly Lock structs = new();

    static byte[] CText(Value text)
    {
        if (text.O is not RString s)
            return null;
        var bytes = new byte[s.Sp.Length + 1];
        s.Sp.CopyTo(bytes);
        return bytes;
    }

    static byte[] CText(byte* text) => text == null ? null : MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text).ToArray();

    static Value Text(byte[] text) => text == null ? Nil : new RString(text) { Enc = REnc.Binary };

    /// <summary>
    /// Whether .NET can start a thread, which takes two descriptors for a moment. Trying it is not the way to find out: with no descriptors left,
    /// throwing an exception can go on forever, because the library that looks at the stack wants a pipe.
    /// </summary>
    static bool RoomForThread()
    {
        var ends = stackalloc int[2];
        bool collected = false;
        while (SystemCalls.Pipe(ends) != 0)
            if (!FreeDescriptors(Marshal.GetLastPInvokeError(), ref collected))
                return false;
        SystemCalls.Close(ends[0]);
        SystemCalls.Close(ends[1]);
        return true;
    }

    /// <summary>
    /// Runs a call that may ask a server, and that nothing can interrupt, in a thread of its own. If the time is over, or something
    /// interrupts the one who waits, the call goes on, and nobody uses its result.
    /// </summary>
    /// <returns>False if the time is over.</returns>
    static bool Apart(double seconds, Action call)
    {
        if (ThreadObj.Known == null)
        {
            call();
            return true;
        }
        long end = ThreadObj.In(seconds);
        var over = new ManualResetEventSlim();
        if (!RoomForThread())
        {
            call(); // better than not at all
            return true;
        }
        new Thread(() =>
        {
            call();
            over.Set();
        }) { IsBackground = true }.Start();
        ThreadObj.Known.WaitUntil(milliseconds => over.Wait(milliseconds) || ThreadObj.Over(end));
        return over.IsSet;
    }

    /// <returns>Family, type, protocol, address and canonical name of each result; or the number of the error, and errno; or null if the time is over.</returns>
    static Value AddressesOf(Value host, Value service, int family, int type, int protocol, int flags, double seconds)
    {
        const int numeric = 4; // AI_NUMERICHOST
        byte[] name = CText(host),
            port = CText(service);
        var found = new List<(int Family, int Type, int Protocol, byte[] Address, byte[] Name)>();
        int failure = 0,
            error = 0;
        void Ask()
        {
            var hints = new AddressInfo
            {
                Flags = flags,
                Family = family,
                Type = type,
                Protocol = protocol,
            };
            AddressInfo* list = null;
            fixed (byte* a = name)
            fixed (byte* b = port)
                failure = UnixAddresses(a, b, &hints, &list);
            error = LastError();
            if (failure != 0)
                return;
            for (var one = list; one != null; one = one->Next)
                found.Add((one->Family, one->Type, one->Protocol, new Span<byte>(one->Address, one->Size).ToArray(), CText(one->Name)));
            UnixFree(list);
        }
        if (host.IsNil || (flags & numeric) != 0 || IPAddress.TryParse(host.O.ToString(), out _))
            Ask();
        else if (!Apart(seconds, Ask))
            return Nil;
        return failure != 0
            ? new RArray([(long)failure, (long)error])
            : new RArray([.. found.Select(x => (Value)new RArray([(long)x.Family, (long)x.Type, (long)x.Protocol, Text(x.Address), Text(x.Name)]))]);
    }

    /// <returns>Host and service, or the number of the error, and errno.</returns>
    static Value NamesOf(RString address, int flags)
    {
        const int numericHost = 1; // NI_NUMERICHOST
        var given = address.Sp.ToArray();
        int failure = 0,
            error = 0;
        byte[] host = null,
            service = null;
        void Ask()
        {
            const int room = 1025; // NI_MAXHOST
            fixed (byte* at = given, a = new byte[room], b = new byte[room])
            {
                failure = UnixNames(at, given.Length, a, room, b, room, flags);
                error = LastError();
                if (failure == 0)
                    (host, service) = (CText(a), CText(b));
            }
        }
        if ((flags & numericHost) != 0)
            Ask();
        else
            Apart(double.PositiveInfinity, Ask);
        return failure != 0 ? new RArray([(long)failure, (long)error]) : new RArray([Text(host), Text(service)]);
    }

    static Value HostOf(Host* host)
    {
        if (host == null)
            return Nil;
        static RArray All(byte** list, Func<nint, Value> one)
        {
            var all = new List<Value>();
            for (var at = list; at != null && *at != null; at++)
                all.Add(one((nint)(*at)));
            return new([.. all]);
        }
        int size = host->Size;
        return new RArray([
            Text(CText(host->Name)),
            All(host->Others, x => Text(CText((byte*)x))),
            (long)host->Family,
            All(host->Addresses, x => Bytes(new((byte*)x, size))),
        ]);
    }

    /// <summary>The struct sockaddr has no size of its own on Linux, only a family. On macOS its first byte is the size, unless that is 0.</summary>
    static Value AddressAt(byte* address)
    {
        if (address == null)
            return Nil;
        if (mac)
            return Bytes(new(address, Math.Max((int)address[0], 2)));
        const int hardwareSize = 11, // sll_halen
            hardware = 12; // sll_addr
        int size = *(ushort*)address switch
        {
            2 => 16, // AF_INET
            10 => 28, // AF_INET6
            17 => hardware + address[hardwareSize], // AF_PACKET
            _ => sizeof(ushort),
        };
        return Bytes(new(address, size));
    }

    /// <summary>What .NET knows about the network interfaces, in the form that the others have.</summary>
    static Value InterfacesOfNet()
    {
        const long up = 1, // IFF_UP
            broadcast = 2, // IFF_BROADCAST
            loopback = 4, // IFF_LOOPBACK
            multicast = 0x10; // IFF_MULTICAST
        static Value Text(IPAddress address) => address == null ? Nil : Bytes(BytesOf(new IPEndPoint(address, 0).Serialize()));
        var all = new List<Value>();
        foreach (var one in NetworkInterface.GetAllNetworkInterfaces())
        {
            bool own = one.NetworkInterfaceType == NetworkInterfaceType.Loopback;
            long flags = (one.OperationalStatus == OperationalStatus.Up ? up : 0) | (own ? loopback : broadcast) | (one.SupportsMulticast ? multicast : 0);
            foreach (var address in one.GetIPProperties().UnicastAddresses)
            {
                bool old = address.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
                IPAddress last = null;
                if (old && !own)
                {
                    byte[] bytes = address.Address.GetAddressBytes(),
                        mask = address.IPv4Mask.GetAddressBytes();
                    last = new([.. bytes.Zip(mask, (x, y) => (byte)(x | ~y))]);
                }
                all.Add(new RArray([new RString(one.Name), flags, Text(address.Address), Text(old ? address.IPv4Mask : null), Text(last)]));
            }
        }
        return new RArray([.. all]);
    }

    static Value Interfaces()
    {
        if (windows)
            return InterfacesOfNet();
        Interface* list;
        if (UnixInterfaces(&list) < 0)
            return Failed();
        var all = new List<Value>();
        for (var one = list; one != null; one = one->Next)
            all.Add(new RArray([Text(CText(one->Name)), (long)one->Flags, AddressAt(one->Address), AddressAt(one->Mask), AddressAt(one->Other)]));
        UnixFree(list);
        return new RArray([.. all]);
    }

    static int IndexOf(NetworkInterface one)
    {
        var properties = one.GetIPProperties();
        return one.Supports(NetworkInterfaceComponent.IPv4) ? properties.GetIPv4Properties().Index
            : one.Supports(NetworkInterfaceComponent.IPv6) ? properties.GetIPv6Properties().Index
            : 0;
    }

    static void DefineNames(Action<string, int, Func<Value[], Value>> does)
    {
        does("getaddrinfo", 7, a => AddressesOf(
            a[0], a[1], (int)ToLong(a[2]), (int)ToLong(a[3]), (int)ToLong(a[4]), (int)ToLong(a[5]), a[6].IsNil ? double.PositiveInfinity : Interval(a[6])));
        does("getnameinfo", 2, a => NamesOf(ToStr(a[0]), (int)ToLong(a[1])));
        // whether inet_pton takes it, which knows no short forms and no zones
        does("address?", 1, a => ToStr(a[0]).ToString() is var text && !text.AsSpan().ContainsAnyExcept(addressLetters) && IPAddress.TryParse(text, out var address)
            && (text.Contains(':') || address.ToString() == text));
        does("gai_strerror", 1, a => new RString(windows ? Marshal.GetPInvokeErrorMessage((int)ToLong(a[0])) : Marshal.PtrToStringUTF8(UnixNameError((int)ToLong(a[0])))));
        does("gethostname", 0, a =>
        {
            const int room = 1024;
            var name = stackalloc byte[room];
            return UnixHostName(name, room) < 0 ? Failed() : Text(CText(name));
        });
        does("service_named", 2, a =>
        {
            fixed (byte* name = CText(NoNull(ToStr(a[0]))))
            fixed (byte* protocol = CText(NoNull(ToStr(a[1]))))
                lock (structs)
                    return UnixService(name, protocol) is var found && found == null ? Nil : (long)found->Port;
        });
        does("service_at", 2, a =>
        {
            fixed (byte* protocol = CText(NoNull(ToStr(a[1]))))
                lock (structs)
                    return UnixService(BinaryPrimitives.ReverseEndianness((ushort)ToLong(a[0])), protocol) is var found && found == null ? Nil : Text(CText(found->Name));
        });
        // name, other names, family and addresses, or nil
        does("host_named", 1, a =>
        {
            Value found = Nil;
            var name = CText(a[0]);
            Apart(double.PositiveInfinity, () =>
            {
                fixed (byte* at = name)
                    lock (structs)
                        found = HostOf(UnixHost(at));
            });
            return found;
        });
        does("host_at", 2, a =>
        {
            Value found = Nil;
            var (address, family) = (((RString)a[0].O).Sp.ToArray(), (int)ToLong(a[1]));
            Apart(double.PositiveInfinity, () =>
            {
                fixed (byte* at = address)
                    lock (structs)
                        found = HostOf(UnixHost(at, address.Length, family));
            });
            return found;
        });
        does("interfaces", 0, a => Interfaces());
        does("interface_number", 1, a =>
        {
            if (windows)
                return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => x.Name == a[0].O.ToString()) is { } found ? (long)IndexOf(found) : 0L;
            fixed (byte* name = CText(a[0]))
                return (long)UnixInterfaceNumber(name);
        });
        does("interface_name", 1, a =>
        {
            if (windows)
                return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(x => IndexOf(x) == ToLong(a[0])) is { } found ? new RString(found.Name) : Nil;
            const int room = 16; // IFNAMSIZ
            var name = stackalloc byte[room];
            return Text(CText(UnixInterfaceName((uint)ToLong(a[0]), name)));
        });
    }
}
