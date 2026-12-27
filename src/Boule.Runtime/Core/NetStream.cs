using System.Net.Sockets;
using System.Runtime.ConstrainedExecution;
using Microsoft.Win32.SafeHandles;

namespace Boule.Runtime;

/// <summary>
/// A socket of .NET, which reads and writes. What waits for it uses poll with its descriptor, as for any other: .NET's own way takes twice as
/// long, and only sockets could end it.
/// </summary>
sealed class NetStream : UnixStream
{
    readonly Socket socket;
    readonly Closer closer;

    public NetStream(Socket socket)
        : base(new(socket.Handle, false), FileAccess.ReadWrite)
    {
        socket.Blocking = false; // otherwise .NET itself would wait
        this.socket = socket;
        closer = new(socket);
    }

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
            int n = socket.Send(from, SocketFlags.None, out var error);
            return error == SocketError.Success ? n : -NumberOf(error);
        }
        finally
        {
            Release(held);
        }
    }

    internal override UnixStream Like(SafeFileHandle other, FileAccess access)
    {
        var copy = new NetStream(new(new SafeSocketHandle(other.DangerousGetHandle(), true))) { Listens = Listens };
        other.SetHandleAsInvalid(); // it belongs to the copy now
        return copy;
    }

    internal override SafeFileHandle HandOver()
    {
        CloseWhenLost(false);
        return new(Handle.DangerousGetHandle(), true);
    }

    internal override void CloseWhenLost(bool closes)
    {
        if (closes)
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

    /// <summary>The number on Linux. .NET has one name for some errors that differ, and none for others: these are EIO.</summary>
    public static int NumberOf(SocketError error) =>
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
