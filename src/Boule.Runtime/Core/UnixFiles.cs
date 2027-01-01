using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Boule.Runtime;

/// <summary>
/// Functions of the C library of Linux and macOS for directories and names of files, instead of .NET's methods, which only know names in UTF-8.
/// Names are in the form of <see cref="RawText"/>.
/// </summary>
static unsafe partial class UnixFiles
{
    const int TooSmall = 34, // ERANGE
        Usual = 512; // bytes that are enough for most paths

    static readonly bool mac = OperatingSystem.IsMacOS(),
        intelMac = mac && RuntimeInformation.ProcessArchitecture != Architecture.Arm64;

    // struct dirent
    static readonly int kindAt = mac ? 20 : 18,
        nameAt = mac ? 21 : 19;

    /// <summary>O_DIRECTORY: opening something else is an error.</summary>
    internal static readonly int OnlyDirectory =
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
        RT.OpenDescriptorOf(path, OnlyDirectory | RT.NonBlocking, 0, detail);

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
        int size = Usual;
        do
        {
            fixed (byte* text = new byte[size])
                if (getcwd(text, (nuint)size) != null)
                    return RawText.Of(text);
            size *= 4;
        } while (Marshal.GetLastPInvokeError() == TooSmall);
        return null;
    }

    /// <summary>What a symbolic link points to, or null if it is not one.</summary>
    public static string LinkTarget(string path)
    {
        for (int size = Usual; ; size *= 4)
            fixed (byte* text = new byte[size])
            {
                nint length = readlink(path, text, (nuint)size);
                if (length < size)
                    return length < 0 ? null : RawText.Of(new ReadOnlySpan<byte>(text, (int)length));
            }
    }

    /// <summary>Whether a directory of macOS takes upper and lower case in names for the same.</summary>
    public static bool IgnoresCase(string directory)
    {
        const int caseSensitive = 11; // _PC_CASE_SENSITIVE
        return pathconf(directory, caseSensitive) == 0;
    }

    /// <summary>The name that the last part of a path has on the disk of a Mac, composed as in CRuby, or null if the system does not tell.</summary>
    public static string NameOnMac(string path)
    {
        const uint name = 1, // ATTR_CMN_NAME
            notFollowed = 1; // FSOPT_NOFOLLOW
        const int room = 4 + 8 + 3 * 1024; // the length of all, where the name is, and the name
        uint* wanted = stackalloc uint[] { 5, name, 0, 0, 0, 0 }; // struct attrlist, starting with ATTR_BIT_MAP_COUNT
        byte* found = stackalloc byte[room];
        if (getattrlist(path, wanted, found, room, notFollowed) != 0)
            return null;
        int start = 4 + *(int*)(found + 4),
            length = *(int*)(found + 8) - 1; // without the 0 at its end
        return length > 0 && start + length <= room ? RawText.Of(Composed(new(found + start, length))) : null;
    }

    /// <summary>A name in normalization form C, but for the characters that the file system never took apart, as in CRuby's rb_str_normalize_ospath.</summary>
    static ReadOnlySpan<byte> Composed(ReadOnlySpan<byte> name)
    {
        if (System.Text.Ascii.IsValid(name) || !System.Text.Unicode.Utf8.IsValid(name))
            return name;
        var all = new List<byte>();
        int from = 0;
        void Add(ReadOnlySpan<byte> part) => all.AddRange(Normalizer.Normalize(part, Normalizer.Form.C) ?? part);
        for (int i = 0, length; i < name.Length; i += length)
        {
            System.Text.Rune.DecodeFromUtf8(name[i..], out var c, out length);
            if (c.Value is not (>= 0x2000 and <= 0x2FFF or >= 0xF900 and <= 0xFAFF or >= 0x2F800 and <= 0x2FAFF))
                continue;
            Add(name[from..i]);
            all.AddRange(name.Slice(i, length));
            from = i + length;
        }
        Add(name[from..]);
        return all.ToArray();
    }

    static RubyError Failure(string function) => RT.SystemError(Marshal.GetLastPInvokeError(), "- " + function);

    [LibraryImport("libc", SetLastError = true)]
    private static partial byte* getcwd(byte* buffer, nuint size);

    [LibraryImport("libc", SetLastError = true)]
    private static partial nint readlink([MarshalUsing(typeof(RawText))] string path, byte* buffer, nuint size);

    [LibraryImport("libc")]
    private static partial nint pathconf([MarshalUsing(typeof(RawText))] string path, int name);

    // only macOS has it
    [LibraryImport("libc")]
    private static partial int getattrlist([MarshalUsing(typeof(RawText))] string path, uint* wanted, byte* found, nuint room, uint options);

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
