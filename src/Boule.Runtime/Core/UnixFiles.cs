using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Boule.Runtime;

/// <summary>
/// Functions of the C library of Linux and macOS for directories and names of files, instead of .NET's methods, which only know names in UTF-8.
/// Names are in the form of <see cref="RawText"/>.
/// </summary>
static unsafe partial class UnixFiles
{
    const int TooSmall = 34; // ERANGE

    static readonly bool mac = OperatingSystem.IsMacOS(),
        intelMac = mac && RuntimeInformation.ProcessArchitecture != Architecture.Arm64;

    // struct dirent
    static readonly int kindAt = mac ? 20 : 18,
        nameAt = mac ? 21 : 19;

    /// <summary>O_DIRECTORY: opening something else is an error.</summary>
    static readonly int onlyDirectory =
        mac ? 0x100000
        : RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm ? 0x4000
        : 0x10000;

    /// <summary>A file in a directory.</summary>
    /// <param name="Kind">As in struct dirent. Some file systems do not tell.</param>
    public readonly record struct Entry(string Name, byte Kind)
    {
        public bool IsKnown => Kind != 0; // DT_UNKNOWN
        public bool IsDirectory => Kind == 4; // DT_DIR
        public bool IsLink => Kind == 10; // DT_LNK
    }

    public static Descriptor OpenDirectory(string path, string detail) =>
        RT.OpenDescriptorOf(path, onlyDirectory | RT.NonBlocking, 0, detail);

    /// <summary>All entries of a directory, with . and .., in the order of the system.</summary>
    /// <param name="fromStart">Whether to start again if some were read before.</param>
    public static List<Entry> Entries(Descriptor directory, bool fromStart)
    {
        int copy = SystemCalls.Control(directory.Number, SystemCalls.DuplicateCloseOnExec, 0); // closedir closes it
        if (copy < 0)
            throw Failure("fdopendir");
        nint stream = intelMac ? OpenOnIntel(copy) : fdopendir(copy);
        if (stream == 0)
        {
            var failure = Failure("fdopendir");
            SystemCalls.Close(copy);
            throw failure;
        }
        try
        {
            if (fromStart)
                if (intelMac)
                    RewindOnIntel(stream);
                else
                    rewinddir(stream);
            var all = new List<Entry>();
            while (true)
            {
                byte* entry = intelMac ? ReadOnIntel(stream) : readdir(stream);
                if (entry != null)
                    all.Add(new(RawText.Of(entry + nameAt), entry[kindAt]));
                else if (Marshal.GetLastPInvokeError() == 0)
                    return all;
                else
                    throw Failure("readdir");
            }
        }
        finally
        {
            closedir(stream);
        }
    }

    public static string CurrentDirectory() => FindCurrentDirectory() ?? throw Failure("getcwd");

    /// <summary>The same, or null if it cannot be found, such as when it has been deleted.</summary>
    public static string FindCurrentDirectory()
    {
        const int usual = 512;
        byte* small = stackalloc byte[usual];
        if (getcwd(small, usual) != null)
            return RawText.Of(small);
        for (int size = usual * 8; Marshal.GetLastPInvokeError() == TooSmall; size *= 2)
            fixed (byte* large = new byte[size])
                if (getcwd(large, (nuint)size) != null)
                    return RawText.Of(large);
        return null;
    }

    /// <summary>What a symbolic link points to, or null if it is not one.</summary>
    public static string LinkTarget(string path)
    {
        const int usual = 512;
        byte* small = stackalloc byte[usual];
        nint length = readlink(path, small, usual);
        if (length < usual)
            return length < 0 ? null : RawText.Of(new ReadOnlySpan<byte>(small, (int)length));
        for (int size = usual * 8; ; size *= 2)
            fixed (byte* large = new byte[size])
            {
                length = readlink(path, large, (nuint)size);
                if (length < size)
                    return length < 0 ? null : RawText.Of(new ReadOnlySpan<byte>(large, (int)length));
            }
    }

    static RubyError Failure(string function) => RT.SystemError(Marshal.GetLastPInvokeError(), "- " + function);

    [LibraryImport("libc", SetLastError = true)]
    private static partial byte* getcwd(byte* buffer, nuint size);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint readlink([MarshalUsing(typeof(RawText))] string path, byte* buffer, nuint size);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int chdir([MarshalUsing(typeof(RawText))] string path);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int fchdir(int directory);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int chroot([MarshalUsing(typeof(RawText))] string path);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int unlink([MarshalUsing(typeof(RawText))] string path);

    [LibraryImport("libc", SetLastError = true)]
    public static partial int truncate([MarshalUsing(typeof(RawText))] string path, long length);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint fdopendir(int directory);

    [LibraryImport("libc", SetLastError = true)]
    private static partial byte* readdir(nint stream);

    [LibraryImport("libc")]
    private static partial void rewinddir(nint stream);

    [LibraryImport("libc")]
    private static partial int closedir(nint stream);

    // there, the functions with the plain names use an older struct
    [LibraryImport("libc", EntryPoint = "fdopendir$INODE64", SetLastError = true)]
    private static partial nint OpenOnIntel(int directory);

    [LibraryImport("libc", EntryPoint = "readdir$INODE64", SetLastError = true)]
    private static partial byte* ReadOnIntel(nint stream);

    [LibraryImport("libc", EntryPoint = "rewinddir$INODE64")]
    private static partial void RewindOnIntel(nint stream);
}
