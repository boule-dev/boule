using System.Net.Sockets;
using System.Runtime.ConstrainedExecution;
using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// A socket of .NET, which reads and writes. What waits for it uses poll with its descriptor, as for any other: .NET's own way takes twice as
/// long, and only sockets could end it.
/// </summary>
sealed class NetStream : UnixStream
{
    readonly Socket socket;
    readonly Closer closer; // null on Windows, where the socket goes with the descriptor that stands for it

    public NetStream(Socket socket)
        : this(socket, DescriptorOf(socket)) { }

    NetStream(Socket socket, Descriptor number)
        : base(number, FileAccess.ReadWrite)
    {
        socket.Blocking = false; // otherwise .NET itself would wait
        this.socket = socket;
        if (!OperatingSystem.IsWindows())
            closer = new(socket);
    }

    /// <summary>For the descriptor of a socket, which belongs to it from now on. On Windows null if it is one of a file.</summary>
    public static NetStream On(Descriptor number)
    {
        if (OperatingSystem.IsWindows())
            return WindowsCalls.SocketOf(number.Number) is { } known ? new(known, number) : null;
        var owner = new SafeSocketHandle(number.DangerousGetHandle(), true);
        number.SetHandleAsInvalid(); // two owners would close it twice
        try
        {
            return new NetStream(new Socket(owner));
        }
        catch
        {
            owner.Dispose();
            throw;
        }
    }

    static Descriptor DescriptorOf(Socket socket) => OperatingSystem.IsWindows() ? new(NumberFor(socket), true) : new((int)socket.Handle, false);

    /// <summary>A new descriptor that stands for the socket on Windows. Who closes it closes the socket.</summary>
    public static int NumberFor(Socket socket) =>
        WindowsCalls.NumberFor(socket) is >= 0 and var number ? number : throw RT.SystemError(Marshal.GetLastPInvokeError(), "");

    /// <summary>What Windows itself calls the socket that a descriptor stands for, or -1.</summary>
    public static int SocketAt(int number) => OperatingSystem.IsWindows() && WindowsCalls.SocketOf(number) is { } socket ? (int)socket.Handle : -1;

    /// <summary>
    /// Closes a socket that nobody uses any more. The finalizers of .NET would cut the connection off, and what was written last could get
    /// lost. This one runs after that of IoFile, which writes what is still here.
    /// </summary>
    sealed class Closer : CriticalFinalizerObject
    {
        readonly Socket socket;

        public Closer(Socket socket)
        {
            this.socket = socket;
            GC.SuppressFinalize(socket);
            GC.SuppressFinalize(socket.SafeHandle);
        }

        ~Closer() => socket.Dispose();

        public void Close()
        {
            GC.SuppressFinalize(this);
            socket.Dispose();
        }
    }

    /// <summary>For calls that do not wait. The socket stays open while one is running.</summary>
    public T Use<T>(Func<Socket, T> use)
    {
        bool held = false;
        try
        {
            Hold(ref held);
            return use(socket);
        }
        finally
        {
            Release(held);
        }
    }

    void Hold(ref bool held)
    {
        try
        {
            Handle.DangerousAddRef(ref held);
        }
        catch (ObjectDisposedException)
        {
            throw IoFile.ClosedElsewhere();
        }
    }

    void Release(bool held)
    {
        if (held)
            Handle.DangerousRelease();
        GC.KeepAlive(this);
    }

    protected override nint Take(Span<byte> to)
    {
        bool held = false;
        try
        {
            Hold(ref held);
            int n = socket.Receive(to, SocketFlags.None, out var error);
            return error == SocketError.Success ? n : -NumberOf(error);
        }
        finally
        {
            Release(held);
        }
    }

    protected override nint Give(ReadOnlySpan<byte> from)
    {
        bool held = false;
        try
        {
            Hold(ref held);
            int n;
            SocketError error;
            do
                n = socket.Send(from, SocketFlags.None, out error);
            while (error == SocketError.ProtocolType && OperatingSystem.IsMacOS()); // as in CRuby: the other end is just closing it
            return error == SocketError.Success ? n : -NumberOf(error);
        }
        finally
        {
            Release(held);
        }
    }

    internal override UnixStream Like(Descriptor other, FileAccess access)
    {
        var copy = On(other);
        copy.Listens = Listens;
        return copy;
    }

    internal override Descriptor HandOver()
    {
        if (closer == null)
            return Handle;
        CloseWhenLost(false);
        return new(Handle.Number, true);
    }

    internal override void CloseWhenLost(bool closes)
    {
        if (closer == null)
            base.CloseWhenLost(closes);
        else if (closes)
            GC.ReRegisterForFinalize(closer);
        else
            GC.SuppressFinalize(closer);
    }

    protected override void Dispose(bool disposing)
    {
        if (!disposing || Handle.IsClosed)
            return;
        base.Dispose(true);
        // Handle is closed when no thread uses it any more. To close the socket before that would shut the connection down, also for other
        // processes that have it, and its number could go to another file. Who waits with it has been woken up. Until then the address of the
        // socket is not free, so this waits, too, but not forever: perhaps this is a signal handler, and the thread below it has the socket
        const int patience = 50; // milliseconds
        SpinWait.SpinUntil(() => Handle.IsClosed, patience);
        if (closer == null)
            return;
        if (Handle.IsClosed)
            closer.Close();
        else
            new Thread(() =>
            {
                while (!Handle.IsClosed)
                    Thread.Sleep(1);
                closer.Close();
            }) { IsBackground = true }.Start();
    }

    /// <summary>The number of the system. .NET has one name for some errors that differ, and none for others: these are EIO.</summary>
    public static int NumberOf(SocketError error) =>
        OperatingSystem.IsMacOS() ? NumberOnMac(error)
        : !OperatingSystem.IsWindows() ? NumberOnLinux(error)
        : error == SocketError.WouldBlock ? SystemCalls.Again
        // .NET has its numbers from there, and 10004 to 10024 are the same as 4 to 24
        : (int)error is > 10000 and <= 10024 and var number ? number - 10000
        : (int)error;

    static int NumberOnMac(SocketError error) =>
        error switch
        {
            SocketError.WouldBlock => 35,
            SocketError.InProgress or SocketError.IOPending => 36,
            SocketError.AlreadyInProgress => 37,
            SocketError.NotSocket => 38,
            SocketError.DestinationAddressRequired => 39,
            SocketError.MessageSize => 40,
            SocketError.ProtocolType => 41,
            SocketError.ProtocolOption => 42,
            SocketError.ProtocolNotSupported => 43,
            SocketError.SocketNotSupported => 44,
            SocketError.OperationNotSupported => 45,
            SocketError.ProtocolFamilyNotSupported => 46,
            SocketError.AddressFamilyNotSupported => 47,
            SocketError.AddressAlreadyInUse => 48,
            SocketError.AddressNotAvailable => 49,
            SocketError.NetworkDown => 50,
            SocketError.NetworkUnreachable => 51,
            SocketError.NetworkReset => 52,
            SocketError.ConnectionAborted => 53,
            SocketError.ConnectionReset => 54,
            SocketError.NoBufferSpaceAvailable => 55,
            SocketError.IsConnected => 56,
            SocketError.NotConnected => 57,
            SocketError.TimedOut => 60,
            SocketError.ConnectionRefused => 61,
            SocketError.HostDown => 64,
            SocketError.HostUnreachable => 65,
            _ => NumberOnLinux(error), // the first 34 are the same
        };

    static int NumberOnLinux(SocketError error) =>
        error switch
        {
            SocketError.Success => 0,
            SocketError.Interrupted => 4,
            SocketError.WouldBlock => 11,
            SocketError.AccessDenied => 13,
            SocketError.Fault => 14,
            SocketError.InvalidArgument => 22,
            SocketError.TooManyOpenSockets => 24,
            SocketError.Shutdown => 32,
            SocketError.NotSocket => 88,
            SocketError.DestinationAddressRequired => 89,
            SocketError.MessageSize => 90,
            SocketError.ProtocolType => 91,
            SocketError.ProtocolOption => 92,
            SocketError.ProtocolNotSupported => 93,
            SocketError.SocketNotSupported => 94,
            SocketError.OperationNotSupported => 95,
            SocketError.ProtocolFamilyNotSupported => 96,
            SocketError.AddressFamilyNotSupported => 97,
            SocketError.AddressAlreadyInUse => 98,
            SocketError.AddressNotAvailable => 99,
            SocketError.NetworkDown => 100,
            SocketError.NetworkUnreachable => 101,
            SocketError.NetworkReset => 102,
            SocketError.ConnectionAborted => 103,
            SocketError.ConnectionReset => 104,
            SocketError.NoBufferSpaceAvailable => 105,
            SocketError.IsConnected => 106,
            SocketError.NotConnected => 107,
            SocketError.TimedOut => 110,
            SocketError.ConnectionRefused => 111,
            SocketError.HostDown => 112,
            SocketError.HostUnreachable => 113,
            SocketError.AlreadyInProgress => 114,
            SocketError.InProgress or SocketError.IOPending => 115,
            _ => 5,
        };
}
