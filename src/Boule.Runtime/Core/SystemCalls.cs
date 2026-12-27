using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Boule.Runtime;

/// <summary>What differs between Linux and macOS in the C library: numbers, and functions that only one of them has.</summary>
static class SystemCalls
{
    static readonly bool mac = OperatingSystem.IsMacOS();

    // error numbers that are not the same everywhere
    public static readonly int Again = mac ? 35 : 11, // EAGAIN
        NameTooLong = mac ? 63 : 36, // ENAMETOOLONG
        TooManyLinks = mac ? 62 : 40; // ELOOP

    // flags of open
    static readonly int closeOnExec = mac ? 0x1000000 : 0x80000; // O_CLOEXEC

    // commands of fcntl
    const int setDescriptorFlags = 2, // F_SETFD
        closesOnExec = 1; // FD_CLOEXEC
    public static readonly int DuplicateCloseOnExec = mac ? 67 : 1030; // F_DUPFD_CLOEXEC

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

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    static extern int UnixOpen(string path, int flags, nint mode);

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    static extern int MacOpen(string path, int flags, nint c, nint d, nint e, nint f, nint g, nint h, nint mode);

    [DllImport("libc", EntryPoint = "pipe", SetLastError = true)]
    static extern unsafe int MacPipe(int* ends);

    [DllImport("libc", EntryPoint = "pipe2", SetLastError = true)]
    static extern unsafe int LinuxPipe(int* ends, int flags);

    [DllImport("libc", EntryPoint = "dup2", SetLastError = true)]
    static extern int MacDupTo(int from, int to);

    [DllImport("libc", EntryPoint = "dup3", SetLastError = true)]
    static extern int LinuxDupTo(int from, int to, int flags);

    /// <summary>fcntl.</summary>
    public static int Control(int file, int command, nint argument) =>
        onStack ? MacControl(file, command, 0, 0, 0, 0, 0, 0, argument) : UnixControl(file, command, argument);

    /// <summary>Child processes do not inherit this descriptor from now on.</summary>
    public static void CloseOnExec(int file) => Control(file, setDescriptorFlags, closesOnExec);

    /// <summary>ioctl.</summary>
    public static int DeviceControl(int file, nuint request, nint argument) =>
        onStack ? MacDeviceControl(file, request, 0, 0, 0, 0, 0, 0, argument) : UnixDeviceControl(file, request, argument);

    /// <summary>Opens a file so that child processes do not inherit it.</summary>
    public static int Open(string path, int flags, int mode) =>
        onStack ? MacOpen(path, flags | closeOnExec, 0, 0, 0, 0, 0, 0, mode) : UnixOpen(path, flags | closeOnExec, mode);

    static readonly Lock starts = new();

    /// <summary>
    /// macOS cannot make a descriptor and keep child processes from inheriting it at once. So nobody starts a program between the two: what
    /// starts one and what makes a descriptor both hold this. It is not for calls that wait.
    /// </summary>
    public static Lock.Scope AloneOnMac() => mac ? starts.EnterScope() : default;

    /// <summary>A new pipe that child processes do not inherit.</summary>
    public static unsafe int Pipe(int* ends)
    {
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
        if (!mac)
            return LinuxDupTo(from, to, inherited ? 0 : closeOnExec);
        using var alone = AloneOnMac();
        int result = MacDupTo(from, to);
        if (result >= 0 && !inherited)
            CloseOnExec(to);
        return result;
    }
}
