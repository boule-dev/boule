using System.Runtime.InteropServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>
/// The console of Windows. Text goes to it and comes from it in UTF-16: as bytes, it would be in the code page of the console, which is hardly
/// ever UTF-8. Functions with a number for the error return 0 if they worked, and otherwise one of the C library's numbers.
/// </summary>
static unsafe class WindowsConsole
{
    // of consoles that are read
    public const uint Signals = 1, // ENABLE_PROCESSED_INPUT
        Lines = 2, // ENABLE_LINE_INPUT
        Echo = 4; // ENABLE_ECHO_INPUT

    // of those that are written
    public const uint Controls = 1, // ENABLE_PROCESSED_OUTPUT
        Wraps = 2, // ENABLE_WRAP_AT_EOL_OUTPUT
        Sequences = 4; // ENABLE_VIRTUAL_TERMINAL_PROCESSING

    [StructLayout(LayoutKind.Sequential)]
    public struct Place
    {
        public short X,
            Y;

        /// <summary>As one number: how the system takes it by value.</summary>
        public readonly int Packed => (ushort)X | Y << 16;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Area
    {
        public short Left,
            Top,
            Right,
            Bottom;
    }

    /// <summary>CONSOLE_SCREEN_BUFFER_INFO.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Screen
    {
        public Place Size,
            Cursor;
        public ushort Colors;
        public Area Window;
        public Place Largest;

        public readonly int Rows => Window.Bottom - Window.Top + 1;
        public readonly int Columns => Size.X;
    }

    public const ushort KeyEvent = 1,
        MouseEvent = 2,
        SizeEvent = 4,
        MenuEvent = 8,
        FocusEvent = 16;

    /// <summary>INPUT_RECORD: the kind of the event, and then what that has to say.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 20)]
    public struct Event
    {
        [FieldOffset(0)]
        public ushort Kind;

        /// <summary>Whether a key was pressed and not released, or a window got the focus. For menus, the number of the command.</summary>
        [FieldOffset(4)]
        public uint First;

        [FieldOffset(8)]
        public ushort Repeats;

        [FieldOffset(10)]
        public ushort Key;

        [FieldOffset(12)]
        public ushort Scan;

        [FieldOffset(14)]
        public ushort Character;

        /// <summary>Which of the keys like Shift were down.</summary>
        [FieldOffset(16)]
        public uint Controls;

        /// <summary>Where the mouse is, or the new size.</summary>
        [FieldOffset(4)]
        public Place At;

        [FieldOffset(8)]
        public uint Buttons;

        [FieldOffset(12)]
        public uint MouseControls;

        [FieldOffset(16)]
        public uint MouseFlags;
    }

    /// <summary>CONSOLE_CURSOR_INFO.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct CursorLook
    {
        public uint Size;
        public int Visible;
    }

    /// <summary>CHAR_INFO.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Cell
    {
        public char Character;
        public ushort Colors;
    }

    [DllImport("kernel32", SetLastError = true)]
    static extern int GetConsoleMode(nint console, out uint mode);

    [DllImport("kernel32", SetLastError = true)]
    static extern int SetConsoleMode(nint console, uint mode);

    [DllImport("kernel32", SetLastError = true)]
    static extern int ReadConsoleW(nint console, char* to, uint count, out uint read, nint control);

    [DllImport("kernel32", SetLastError = true)]
    static extern int WriteConsoleW(nint console, char* from, uint count, out uint written, nint reserved);

    [DllImport("kernel32", SetLastError = true)]
    static extern int PeekConsoleInputW(nint console, out Event first, uint count, out uint read);

    [DllImport("kernel32", SetLastError = true)]
    static extern int ReadConsoleInputW(nint console, Event* first, uint count, out uint read);

    [DllImport("kernel32", SetLastError = true)]
    static extern int GetNumberOfConsoleInputEvents(nint console, out uint count);

    [DllImport("kernel32", SetLastError = true)]
    static extern int GetConsoleScreenBufferInfo(nint console, out Screen screen);

    [DllImport("kernel32", SetLastError = true)]
    static extern int SetConsoleScreenBufferSize(nint console, int size);

    [DllImport("kernel32", SetLastError = true)]
    static extern int SetConsoleWindowInfo(nint console, int absolute, in Area window);

    [DllImport("kernel32", SetLastError = true)]
    static extern int SetConsoleCursorPosition(nint console, int cursor);

    [DllImport("kernel32", SetLastError = true)]
    static extern int GetConsoleCursorInfo(nint console, out CursorLook look);

    [DllImport("kernel32", SetLastError = true)]
    static extern int SetConsoleCursorInfo(nint console, in CursorLook look);

    [DllImport("kernel32", SetLastError = true)]
    static extern int FillConsoleOutputAttribute(nint console, ushort colors, uint count, int from, out uint written);

    [DllImport("kernel32", SetLastError = true)]
    static extern int FillConsoleOutputCharacterW(nint console, char character, uint count, int from, out uint written);

    [DllImport("kernel32", SetLastError = true)]
    static extern int ScrollConsoleScreenBufferW(nint console, in Area moved, nint clip, int to, in Cell fill);

    [DllImport("kernel32")]
    static extern nint GetStdHandle(int which);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateFileW(string name, uint access, uint share, nint security, uint how, uint flags, nint template);

    [DllImport("user32")]
    static extern short GetKeyState(int key);

    [DllImport("user32")]
    static extern int MessageBeep(uint kind);

    [DllImport("ucrtbase")]
    static extern ushort _getwch();

    [DllImport("ucrtbase")]
    static extern int _kbhit();

    [DllImport("kernel32", SetLastError = true)]
    static extern int GetFileType(nint file);

    [DllImport("kernel32", SetLastError = true)]
    static extern int GetFileInformationByHandleEx(nint file, int what, void* to, uint size);

    /// <summary>The last error of the system as one of the C library.</summary>
    static int Error() =>
        Marshal.GetLastPInvokeError() switch
        {
            5 => 13, // ERROR_ACCESS_DENIED, EACCES
            6 => 9, // ERROR_INVALID_HANDLE, EBADF
            8 => 12, // ERROR_NOT_ENOUGH_MEMORY, ENOMEM
            _ => 22, // EINVAL
        };

    static int Result(int worked) => worked != 0 ? 0 : Error();

    public static bool IsConsole(nint file) => GetConsoleMode(file, out _) != 0;

    public static int GetMode(nint console, out uint mode) => Result(GetConsoleMode(console, out mode));

    public static int SetMode(nint console, uint mode) => Result(SetConsoleMode(console, mode));

    /// <summary>Lets the console understand control sequences such as those for colors, as CRuby does when it starts.</summary>
    public static void UnderstandSequences()
    {
        const int output = -11; // STD_OUTPUT_HANDLE
        nint console = GetStdHandle(output);
        if (GetConsoleMode(console, out uint mode) != 0)
            SetConsoleMode(console, mode | Sequences);
    }

    /// <summary>What is typed, or the screen: also if the standard streams are something else. -1 if there is no console.</summary>
    public static nint Open(bool screen)
    {
        const uint readWrite = 0xC0000000, // GENERIC_READ and GENERIC_WRITE
            shared = 3, // FILE_SHARE_READ and FILE_SHARE_WRITE
            existing = 3; // OPEN_EXISTING
        return CreateFileW(screen ? "CONOUT$" : "CONIN$", readWrite, shared, 0, existing, 0, 0);
    }

    // ---- writing

    /// <summary>Shows text in UTF-8. Bytes that are no characters become U+FFFD.</summary>
    public static int Write(nint console, ReadOnlySpan<byte> text)
    {
        string characters = Encoding.UTF8.GetString(text);
        // CRuby understands the sequences itself when the console does not
        uint before = Sequences;
        bool changes = text.Contains((byte)'\e') && GetConsoleMode(console, out before) != 0 && (before & Sequences) == 0;
        if (changes)
            SetConsoleMode(console, before | Controls | Sequences);
        try
        {
            return WriteAll(console, characters);
        }
        finally
        {
            if (changes)
                SetConsoleMode(console, before);
        }
    }

    static int WriteAll(nint console, string text)
    {
        const int most = 16384; // old versions fail with more than 64 KiB
        fixed (char* first = text)
            for (int at = 0; at < text.Length; )
            {
                int count = Math.Min(text.Length - at, most);
                if (at + count < text.Length && char.IsHighSurrogate(text[at + count - 1]))
                    count--;
                if (WriteConsoleW(console, first + at, (uint)count, out uint written, 0) == 0)
                    return Error();
                at += (int)written;
            }
        return 0;
    }

    // ---- reading

    static readonly Lock reading = new();
    static byte[] rest = []; // what was read from the console and not taken yet
    static char half; // the first part of a character that needs two

    /// <summary>
    /// Reads UTF-8: a line, or what was typed if the console does not wait for lines. 0 at the end, which is Ctrl+Z at the start of a line, or the
    /// negative number of an error.
    /// </summary>
    public static int Read(nint console, Span<byte> to)
    {
        const int interrupted = 4, // EINTR
            aborted = 995, // ERROR_OPERATION_ABORTED: somebody pressed Ctrl+C
            line = 8192;
        const char end = (char)26; // Ctrl+Z
        if (TakeRest(to) is > 0 and var taken)
            return taken;
        if (GetConsoleMode(console, out uint mode) == 0)
            return -Error();
        // the console keeps what else is typed, so that other programs get it, but not what is left of a line
        var characters = new char[(mode & Lines) != 0 ? line : Math.Clamp(to.Length, 1, line)];
        uint count;
        fixed (char* at = characters)
            if (ReadConsoleW(console, at, (uint)characters.Length, out count, 0) == 0)
                return -Error();
        if (count == 0)
            return Marshal.GetLastPInvokeError() == aborted ? -interrupted : 0;
        if ((mode & Signals) != 0 && characters[0] == end)
            return 0;
        lock (reading)
        {
            string text = (half != 0 ? half.ToString() : "") + new string(characters, 0, (int)count);
            half = '\0';
            if (char.IsHighSurrogate(text[^1]))
                (half, text) = (text[^1], text[..^1]);
            rest = [.. rest, .. Encoding.UTF8.GetBytes(text)];
        }
        return TakeRest(to) is > 0 and var some ? some : -interrupted; // without its second part a character cannot be given
    }

    static int TakeRest(Span<byte> to)
    {
        lock (reading)
        {
            int count = Math.Min(rest.Length, to.Length);
            rest.AsSpan(0, count).CopyTo(to);
            rest = rest[count..];
            return count;
        }
    }

    /// <summary>
    /// Whether something was typed. Events that are not about characters are forgotten, as in CRuby: the system would count them, but reading
    /// waits on.
    /// </summary>
    public static bool CanRead(nint console)
    {
        const int alt = 0x12; // VK_MENU, whose release ends a character typed as a number
        if (Volatile.Read(ref rest).Length > 0)
            return true;
        while (PeekConsoleInputW(console, out var next, 1, out uint count) != 0 && count > 0)
        {
            if (next.Kind == KeyEvent && next.Character != 0 && (next.First != 0 || next.Key == alt))
                return true;
            ReadConsoleInputW(console, &next, 1, out _);
        }
        return false;
    }

    /// <summary>
    /// Waits for a key, which is not shown. One or two units: keys without a character, such as the arrows, begin with 0 or 0xE0. None if there is no
    /// console.
    /// </summary>
    public static (int Count, ushort First, ushort Second) ReadKey()
    {
        const ushort none = 0xFFFF; // WEOF
        ushort first = _getwch();
        return first is 0 or 0xE0 ? (2, first, _getwch())
            : first == none ? default
            : (1, first, default(ushort));
    }

    /// <summary>Whether ReadKey would not wait.</summary>
    public static bool HasKey() => _kbhit() != 0;

    /// <summary>How many events there are that nobody has read.</summary>
    public static uint CountEvents(nint console) => GetNumberOfConsoleInputEvents(console, out uint count) != 0 ? count : 0;

    /// <summary>Reads events, and waits for the first one.</summary>
    public static int ReadEvents(nint console, Span<Event> to, out int count)
    {
        uint read = 0;
        int worked;
        fixed (Event* first = to)
            worked = ReadConsoleInputW(console, first, (uint)to.Length, out read);
        count = (int)read;
        return Result(worked);
    }

    public static bool IsPressed(int key) => (GetKeyState(key) & 0x80) != 0;

    public static void Beep() => MessageBeep(0);

    /// <summary>
    /// The name of a pipe, or null. Terminals of Cygwin and MSYS2, such as that of Git, are pipes with a name like \\msys-1888ae32e00d56aa-pty0-to-master.
    /// </summary>
    public static string PipeName(nint file)
    {
        const int pipe = 3, // FILE_TYPE_PIPE
            name = 2, // FileNameInfo
            room = 1024;
        byte* info = stackalloc byte[room]; // FILE_NAME_INFO: the length in bytes, then the name
        return GetFileType(file) == pipe && GetFileInformationByHandleEx(file, name, info, room) != 0 ? new string((char*)(info + 4), 0, *(int*)info / 2) : null;
    }

    // ---- the screen

    public static int GetScreen(nint console, out Screen screen) => Result(GetConsoleScreenBufferInfo(console, out screen));

    public static int MoveTo(nint console, Place cursor) => Result(SetConsoleCursorPosition(console, cursor.Packed));

    public static int ShowCursor(nint console, bool on)
    {
        if (GetConsoleCursorInfo(console, out var look) == 0)
            return Error();
        look.Visible = on ? 1 : 0;
        return Result(SetConsoleCursorInfo(console, look));
    }

    public static void Clear(nint console, in Screen screen, Place from, int count)
    {
        FillConsoleOutputAttribute(console, screen.Colors, (uint)count, from.Packed, out _);
        FillConsoleOutputCharacterW(console, ' ', (uint)count, from.Packed, out _);
    }

    /// <summary>Moves the lines up, or down if the number is negative.</summary>
    public static int Scroll(nint console, int lines)
    {
        int error = GetScreen(console, out var screen);
        if (error != 0 || lines == 0)
            return error;
        var moved = new Area
        {
            Top = (short)Math.Max(lines, 0),
            Right = (short)(screen.Columns - 1),
            Bottom = (short)(screen.Rows - 1 + Math.Min(lines, 0)),
        };
        var fill = new Cell { Character = ' ', Colors = screen.Colors };
        ScrollConsoleScreenBufferW(console, moved, 0, new Place { Y = (short)Math.Max(-lines, 0) }.Packed, fill);
        return 0;
    }

    /// <summary>
    /// Changes the size of the window, and with it that of the screen, which is at least as large. As CRuby's winsize=, step by step.
    /// </summary>
    /// <param name="failed">The function that failed, or null if the size is out of range.</param>
    public static int Resize(nint console, int rows, int columns, out string failed)
    {
        failed = nameof(GetConsoleScreenBufferInfo);
        if (GetScreen(console, out var now) is not 0 and var error)
            return error;
        var (oldSize, oldWindow) = (now.Size, now.Window);
        if (now.Window.Right + 1 < columns)
            now.Size.X = (short)columns;
        if (now.Size.Y < rows)
            now.Size.Y = (short)rows;
        failed = "SetConsoleScreenBufferInfo"; // as CRuby calls it
        if (SetConsoleScreenBufferSize(console, now.Size.Packed) == 0)
            return Error();
        failed = nameof(GetConsoleScreenBufferInfo);
        error = GetScreen(console, out now);
        if (error != 0)
            return error;
        if (rows <= 0 || columns <= 0 || rows > now.Largest.Y || columns > now.Largest.X)
        {
            SetConsoleScreenBufferSize(console, oldSize.Packed);
            SetConsoleWindowInfo(console, 1, oldWindow);
            failed = null;
            return 22; // EINVAL
        }
        now.Size.X = (short)columns;
        if (oldSize.Y == now.Rows)
            now.Size.Y = (short)rows; // there was nothing to scroll back to
        var window = new Area { Top = now.Window.Top, Right = (short)(columns - 1), Bottom = (short)(now.Window.Top + rows - 1) };
        if (now.Cursor.Y > window.Bottom)
        {
            Scroll(console, now.Cursor.Y - window.Bottom);
            now.Cursor.Y = window.Bottom;
            MoveInWindow(console, now.Cursor.Y, now.Cursor.X);
        }
        if (window.Bottom > now.Size.Y - 1)
        {
            int over = window.Bottom - (now.Size.Y - 1);
            Scroll(console, over);
            now.Cursor.Y -= (short)over;
            MoveInWindow(console, now.Cursor.Y, now.Cursor.X);
            window.Bottom = (short)(now.Size.Y - 1);
        }
        window.Top = (short)(window.Bottom - (rows - 1));
        failed = nameof(SetConsoleWindowInfo);
        if (SetConsoleWindowInfo(console, 1, window) == 0)
        {
            error = Error();
            SetConsoleScreenBufferSize(console, oldSize.Packed);
            return error;
        }
        failed = "SetConsoleScreenBufferInfo";
        if ((now.Size.Y < oldSize.Y || now.Size.X < oldSize.X) && SetConsoleScreenBufferSize(console, now.Size.Packed) == 0)
            return Error();
        failed = nameof(SetConsoleWindowInfo);
        return Result(SetConsoleWindowInfo(console, 1, window));
    }

    /// <summary>Moves the cursor to a line of the window, which shows a part of the screen.</summary>
    public static int MoveInWindow(nint console, int line, int column) =>
        GetScreen(console, out var screen) is not 0 and var error
            ? error
            : MoveTo(console, new() { X = (short)column, Y = (short)(screen.Window.Top + line) });
}
