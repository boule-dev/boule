using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Win32.SafeHandles;

namespace Boule.Runtime;

/// <summary>
/// The C library, as far as files are concerned, and what differs in it: numbers, and functions that only some systems have. What fails leaves
/// its error number in Marshal.GetLastPInvokeError.
/// </summary>
static partial class SystemCalls
{
    static readonly bool mac = OperatingSystem.IsMacOS();

    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    static extern nint UnixRead(Descriptor file, ref byte to, nint count);

    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    static extern nint UnixWrite(Descriptor file, ref byte from, nint count);

    [DllImport("libc", EntryPoint = "lseek", SetLastError = true)]
    static extern long UnixSeek(Descriptor file, long offset, int whence);

    [DllImport("libc", EntryPoint = "ftruncate", SetLastError = true)]
    static extern int UnixTruncate(Descriptor file, long length);

    [DllImport("libc", EntryPoint = "pread", SetLastError = true)]
    static extern nint UnixReadAt(Descriptor file, ref byte to, nint count, long offset);

    [DllImport("libc", EntryPoint = "pwrite", SetLastError = true)]
    static extern nint UnixWriteAt(Descriptor file, ref byte from, nint count, long offset);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    static extern int UnixSync(Descriptor file);

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    static extern int UnixLock(Descriptor file, int operation);

    [DllImport("libc", EntryPoint = "isatty")]
    static extern int UnixIsTerminal(Descriptor file);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    static extern int UnixClose(int file);

    /// <summary>Calls one of WindowsCalls. The descriptor stays open meanwhile, as in a call of the C library.</summary>
    static T With<T>(Descriptor file, Func<int, T> call)
    {
        bool held = false;
        try
        {
            file.DangerousAddRef(ref held);
            return call(file.Number);
        }
        finally
        {
            Release(file, held);
        }
    }

    public static nint Read(Descriptor file, ref byte to, nint count)
    {
        if (!OperatingSystem.IsWindows())
            return UnixRead(file, ref to, count);
        bool held = false;
        try
        {
            file.DangerousAddRef(ref held);
            return WindowsCalls.Read(file.Number, ref to, count);
        }
        finally
        {
            Release(file, held);
        }
    }

    public static nint Write(Descriptor file, ref byte from, nint count)
    {
        if (!OperatingSystem.IsWindows())
            return UnixWrite(file, ref from, count);
        bool held = false;
        try
        {
            file.DangerousAddRef(ref held);
            return WindowsCalls.Write(file.Number, ref from, count);
        }
        finally
        {
            Release(file, held);
        }
    }

    public static nint ReadAt(Descriptor file, ref byte to, nint count, long offset) =>
        OperatingSystem.IsWindows() ? At(file, ref to, count, offset, false) : UnixReadAt(file, ref to, count, offset);

    public static nint WriteAt(Descriptor file, ref byte from, nint count, long offset) =>
        OperatingSystem.IsWindows() ? At(file, ref from, count, offset, true) : UnixWriteAt(file, ref from, count, offset);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static nint At(Descriptor file, ref byte at, nint count, long offset, bool write)
    {
        bool held = false;
        try
        {
            file.DangerousAddRef(ref held);
            return WindowsCalls.At(file.Number, ref at, count, offset, write);
        }
        finally
        {
            Release(file, held);
        }
    }

    static void Release(Descriptor file, bool held)
    {
        if (!held)
            return;
        int error = Marshal.GetLastPInvokeError(); // this may close the file
        file.DangerousRelease();
        Marshal.SetLastPInvokeError(error);
    }

    public static long Seek(Descriptor file, long offset, int whence) =>
        OperatingSystem.IsWindows() ? With(file, x => WindowsCalls.Seek(x, offset, whence)) : UnixSeek(file, offset, whence);

    public static int Truncate(Descriptor file, long length) =>
        OperatingSystem.IsWindows() ? With(file, x => WindowsCalls.Truncate(x, length)) : UnixTruncate(file, length);

    /// <summary>flock.</summary>
    public static int Lock(Descriptor file, int operation) =>
        OperatingSystem.IsWindows() ? With(file, x => WindowsCalls.Lock(x, operation)) : UnixLock(file, operation);

    public static bool IsTerminal(Descriptor file) =>
        OperatingSystem.IsWindows() ? With(file, WindowsCalls.IsTerminal) : UnixIsTerminal(file) == 1;

    /// <summary>Until everything that was written is on the disk.</summary>
    public static int Sync(Descriptor file) => OperatingSystem.IsWindows() ? With(file, WindowsCalls.Sync) : UnixSync(file);

    public static int Close(int file) => OperatingSystem.IsWindows() ? WindowsCalls.Close(file) : UnixClose(file);

    // error numbers that are not the same everywhere
    public static readonly int Again = mac ? 35 : OperatingSystem.IsBrowser() ? 6 : 11, // EAGAIN
        NameTooLong = mac ? 63 : OperatingSystem.IsBrowser() ? 37 : OperatingSystem.IsWindows() ? 38 : 36, // ENAMETOOLONG
        TooManyLinks = mac ? 62 : OperatingSystem.IsBrowser() ? 32 : OperatingSystem.IsWindows() ? 114 : 40; // ELOOP

    // flags of open
    static readonly int closeOnExec = mac ? 0x1000000 : 0x80000; // O_CLOEXEC

    // commands of fcntl
    internal const int WindowsDuplicate = 0; // F_DUPFD, as CRuby numbers it
    const int setDescriptorFlags = 2, // F_SETFD
        closesOnExec = 1; // FD_CLOEXEC
    public static readonly int DuplicateCloseOnExec = mac ? 67 : OperatingSystem.IsWindows() ? WindowsDuplicate : 1030; // F_DUPFD_CLOEXEC

    // The last argument of these is a variable one. macOS on ARM wants those on the stack, where they only are after eight others.
    static readonly bool onStack = mac && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    static extern int UnixControl(int file, int command, nint argument);

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    static extern int MacControl(int file, int command, nint c, nint d, nint e, nint f, nint g, nint h, nint argument);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    static extern int UnixDeviceControl(int file, nuint request, nint argument);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    static extern int MacDeviceControl(int file, nuint request, nint c, nint d, nint e, nint f, nint g, nint h, nint argument);

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true)]
    private static partial int UnixOpen([MarshalUsing(typeof(RawText))] string path, int flags, nint mode);

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true)]
    private static partial int MacOpen([MarshalUsing(typeof(RawText))] string path, int flags, nint c, nint d, nint e, nint f, nint g, nint h, nint mode);

    [DllImport("libc", EntryPoint = "pipe", SetLastError = true)]
    static extern unsafe int MacPipe(int* ends);

    [DllImport("libc", EntryPoint = "pipe2", SetLastError = true)]
    static extern unsafe int LinuxPipe(int* ends, int flags);

    [DllImport("libc", EntryPoint = "dup2", SetLastError = true)]
    static extern int MacDupTo(int from, int to);

    [DllImport("libc", EntryPoint = "dup3", SetLastError = true)]
    static extern int LinuxDupTo(int from, int to, int flags);

    [DllImport("libc", EntryPoint = "boule_fcntl", SetLastError = true)]
    static extern int BrowserControl(int file, int command, nint argument);

    [DllImport("libc", EntryPoint = "boule_ioctl", SetLastError = true)]
    static extern int BrowserDeviceControl(int file, nuint request, nint argument);

    [LibraryImport("libc", EntryPoint = "boule_open", SetLastError = true)]
    private static partial int BrowserOpen([MarshalUsing(typeof(RawText))] string path, int flags, nint mode);

    /// <summary>What an error number means.</summary>
    public static string Message(int error) => OperatingSystem.IsWindows() ? WindowsCalls.Message(error) : Marshal.GetPInvokeErrorMessage(error);

    /// <summary>fcntl.</summary>
    public static int Control(int file, int command, nint argument) =>
        OperatingSystem.IsWindows() ? WindowsCalls.Control(file, command, argument)
        : onStack ? MacControl(file, command, 0, 0, 0, 0, 0, 0, argument)
        : OperatingSystem.IsBrowser() ? BrowserControl(file, command, argument)
        : UnixControl(file, command, argument);

    /// <summary>Child processes do not inherit this descriptor from now on.</summary>
    public static void CloseOnExec(int file) => Control(file, setDescriptorFlags, closesOnExec);

    /// <summary>ioctl.</summary>
    public static int DeviceControl(int file, nuint request, nint argument) =>
        onStack ? MacDeviceControl(file, request, 0, 0, 0, 0, 0, 0, argument) : OperatingSystem.IsBrowser() ? BrowserDeviceControl(file, request, argument) : UnixDeviceControl(file, request, argument);

    /// <summary>Opens a file so that child processes do not inherit it.</summary>
    public static int Open(string path, int flags, int mode) =>
        OperatingSystem.IsWindows() ? WindowsCalls.Open(path, flags)
        : onStack ? MacOpen(path, flags | closeOnExec, 0, 0, 0, 0, 0, 0, mode)
        : OperatingSystem.IsBrowser() ? BrowserOpen(path, flags | closeOnExec, mode)
        : UnixOpen(path, flags | closeOnExec, mode);

    static readonly Lock starts = new();

    /// <summary>
    /// macOS cannot make a descriptor and keep child processes from inheriting it at once. So nobody starts a program between the two: what
    /// starts one and what makes a descriptor both hold this. It is not for calls that wait.
    /// </summary>
    public static Lock.Scope AloneOnMac() => mac ? starts.EnterScope() : default;

    /// <summary>A new pipe that child processes do not inherit.</summary>
    public static unsafe int Pipe(int* ends)
    {
        if (OperatingSystem.IsWindows())
            return WindowsCalls.Pipe(ends);
        if (!mac)
            return LinuxPipe(ends, closeOnExec);
        using var alone = AloneOnMac();
        if (MacPipe(ends) is not 0 and var failed)
            return failed;
        for (int i = 0; i < 2; i++)
            CloseOnExec(ends[i]);
        return 0;
    }

    /// <summary>dup2.</summary>
    public static int DupTo(int from, int to, bool inherited)
    {
        if (OperatingSystem.IsWindows())
            return WindowsCalls.DupTo(from, to);
        if (!mac)
            return LinuxDupTo(from, to, inherited ? 0 : closeOnExec);
        using var alone = AloneOnMac();
        int result = MacDupTo(from, to);
        if (result >= 0 && !inherited)
            CloseOnExec(to);
        return result;
    }
}
