using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// The modes and the size of a terminal, from the C library, and on Windows the modes of a console. A call that fails returns the error number, and
/// 0 stands for success.
/// </summary>
static unsafe class Terminal
{
    /// <summary>
    /// The struct termios, as the system has it. Linux has four flag words with 32 bits, then a byte, then the characters. macOS has four with
    /// 64 bits, and the characters follow at once.
    /// </summary>
    internal struct Mode
    {
        const int size = 128; // more than any has: 60 bytes on Linux, 72 on macOS
        fixed byte bytes[size];

        static readonly int least = mac ? 16 : 6, // VMIN
            time = mac ? 17 : 5, // VTIME
            characters = mac ? 32 : 17;

        ulong this[int word]
        {
            get
            {
                fixed (byte* at = bytes)
                    return mac ? ((ulong*)at)[word] : ((uint*)at)[word];
            }
            set
            {
                fixed (byte* at = bytes)
                    if (mac)
                        ((ulong*)at)[word] = value;
                    else
                        ((uint*)at)[word] = (uint)value;
            }
        }

        public ulong Input
        {
            get => this[0];
            set => this[0] = value;
        }

        public ulong Output
        {
            get => this[1];
            set => this[1] = value;
        }

        public ulong Local
        {
            get => this[3];
            set => this[3] = value;
        }

        /// <summary>All there is on Windows: the flags of WindowsConsole.</summary>
        public uint Console
        {
            get => (uint)this[0];
            set => this[0] = value;
        }

        /// <summary>With how many bytes a call of read returns, if there are no lines.</summary>
        public byte Least
        {
            get => bytes[characters + least];
            set => bytes[characters + least] = value;
        }

        /// <summary>After how many tenths of a second it returns without them. 0 for never, or for at once if Least is 0.</summary>
        public byte Time
        {
            get => bytes[characters + time];
            set => bytes[characters + time] = value;
        }
    }

    static readonly bool mac = OperatingSystem.IsMacOS();

    // the flags that are not the same everywhere
    public static readonly ulong StartStop = mac ? 0x200u : 0x400, // IXON
        Signals = mac ? 0x80u : 1, // ISIG
        Lines = mac ? 0x100u : 2, // ICANON
        EchoErase = mac ? 2u : 0x10, // ECHOE
        EchoKill = mac ? 4u : 0x20, // ECHOK
        EchoNewline = mac ? 0x10u : 0x40, // ECHONL
        Extended = mac ? 0x400u : 0x8000; // IEXTEN
    public const ulong BreakInterrupts = 2, // BRKINT
        Strip = 0x20, // ISTRIP
        ReturnIsNewline = 0x100, // ICRNL
        Process = 1, // OPOST
        Echo = 8; // ECHO

    [DllImport("libc", EntryPoint = "tcgetattr", SetLastError = true)]
    static extern int UnixGet(int file, Mode* mode);

    [DllImport("libc", EntryPoint = "tcsetattr", SetLastError = true)]
    static extern int UnixSet(int file, int when, Mode* mode);

    [DllImport("libc", EntryPoint = "cfmakeraw")]
    static extern void UnixMakeRaw(Mode* mode);

    [DllImport("libc", EntryPoint = "tcflush", SetLastError = true)]
    static extern int UnixFlush(int file, int what);

    [DllImport("libc", EntryPoint = "ttyname_r")]
    static extern int UnixName(int file, byte* name, nint size);

    static int Result(int result) => result >= 0 ? 0 : Marshal.GetLastPInvokeError();

    public static int Get(int file, out Mode mode)
    {
        mode = default;
        if (OperatingSystem.IsWindows())
        {
            int failed = WindowsConsole.GetMode(WindowsCalls.HandleOf(file), out uint console);
            mode.Console = console;
            return failed;
        }
        fixed (Mode* at = &mode)
            return Result(UnixGet(file, at));
    }

    public static int Set(int file, Mode mode)
    {
        const int now = 0, // TCSANOW
            interrupted = 4; // EINTR
        if (OperatingSystem.IsWindows())
            return WindowsConsole.SetMode(WindowsCalls.HandleOf(file), mode.Console);
        int error;
        do
            error = Result(UnixSet(file, now, &mode));
        while (error == interrupted);
        return error;
    }

    public static void MakeRaw(ref Mode mode)
    {
        fixed (Mode* at = &mode)
            UnixMakeRaw(at);
    }

    /// <summary>Forgets what was typed and not read, or what was written and not sent.</summary>
    public static int Flush(int file, bool input, bool output)
    {
        int what = input && output ? 2 : output ? 1 : 0; // TCIOFLUSH, TCOFLUSH and TCIFLUSH, which are one more on macOS
        return Result(UnixFlush(file, mac ? what + 1 : what));
    }

    /// <summary>The struct winsize.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Size
    {
        public ushort Rows,
            Columns,
            Width,
            Height;
    }

    public static int GetSize(int file, out Size size)
    {
        size = default;
        fixed (Size* at = &size)
            return Result(SystemCalls.DeviceControl(file, mac ? 0x40087468u : 0x5413, (nint)at)); // TIOCGWINSZ
    }

    public static int SetSize(int file, Size size) => Result(SystemCalls.DeviceControl(file, mac ? 0x80087467u : 0x5414, (nint)(&size))); // TIOCSWINSZ

    /// <summary>The path of the device.</summary>
    public static int NameOf(int file, out byte[] name)
    {
        const int room = 4096;
        var at = stackalloc byte[room];
        int error = UnixName(file, at, room);
        name = error == 0 ? MemoryMarshal.CreateReadOnlySpanFromNullTerminated(at).ToArray() : null;
        return error;
    }

    /// <summary>
    /// How many seconds a call of read waits at most, or null if it waits until there is something. A program can set that up for its
    /// terminal, and then nothing to read is like the end of the input. Before any wait with poll one has to look here, because poll waits on.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)] // because of `fixed` in Get and Mode: the caller has stackalloc
    public static double? Patience(int file) =>
        !OperatingSystem.IsWindows() && Get(file, out var mode) == 0 && (mode.Local & Lines) == 0 && mode.Least == 0 ? mode.Time / 10.0 : null;
}
