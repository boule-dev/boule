using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Boule.Runtime;

/// <summary>
/// What the system knows about a file. On Linux it comes from statx, on macOS from stat: .NET cannot tell a device from a file, nor why there is nothing, and
/// has no numbers of owners, links and devices. On Windows it comes from GetFileInformationByHandle, and from .NET where that is not allowed.
/// </summary>
public sealed unsafe partial class FileStatus
{
    // kinds of files, as in st_mode
    public const int Pipe = 0x1000,
        CharacterDevice = 0x2000,
        Folder = 0x4000,
        BlockDevice = 0x6000,
        RegularFile = 0x8000,
        Link = 0xA000,
        Socket = 0xC000;

    const int NotFound = 2; // ENOENT

    [StructLayout(LayoutKind.Sequential)]
    struct Moment
    {
        public long Seconds;
        public uint Nanoseconds;
        readonly int unused;

        public readonly Instant Instant => new(Seconds, (int)Nanoseconds);
    }

    /// <summary>The start of Linux's struct statx, which is the same on every processor.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    struct Statx
    {
        [FieldOffset(0)]
        public uint Known;

        [FieldOffset(4)]
        public uint BlockSize;

        [FieldOffset(16)]
        public uint Links;

        [FieldOffset(20)]
        public uint User;

        [FieldOffset(24)]
        public uint Group;

        [FieldOffset(28)]
        public ushort Mode;

        [FieldOffset(32)]
        public ulong Number;

        [FieldOffset(40)]
        public long Size;

        [FieldOffset(48)]
        public long Blocks;

        [FieldOffset(64)]
        public Moment Accessed;

        [FieldOffset(80)]
        public Moment Born;

        [FieldOffset(96)]
        public Moment Changed;

        [FieldOffset(112)]
        public Moment Modified;

        [FieldOffset(128)]
        public uint IsMajor;

        [FieldOffset(132)]
        public uint IsMinor;

        [FieldOffset(136)]
        public uint OnMajor;

        [FieldOffset(140)]
        public uint OnMinor;
    }

    const uint BasicParts = 0x7ff,
        Birth = 0x800;

    const int CurrentDirectory = -100, // AT_FDCWD
        NoFollow = 0x100, // AT_SYMLINK_NOFOLLOW
        EmptyPath = 0x1000; // AT_EMPTY_PATH: the descriptor itself

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static partial int UnixStatus(int directory, [MarshalUsing(typeof(RawText))] string path, int flags, uint wanted, Statx* status);

    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static partial int UnixStatus(Descriptor file, [MarshalUsing(typeof(RawText))] string path, int flags, uint wanted, Statx* status);

    /// <summary>The struct stat of macOS, with 64 bits for the number of a file.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    struct MacStat
    {
        [FieldOffset(0)]
        public int On;

        [FieldOffset(4)]
        public ushort Mode;

        [FieldOffset(6)]
        public ushort Links;

        [FieldOffset(8)]
        public ulong Number;

        [FieldOffset(16)]
        public uint User;

        [FieldOffset(20)]
        public uint Group;

        [FieldOffset(24)]
        public int Is;

        [FieldOffset(32)]
        public Moment Accessed;

        [FieldOffset(48)]
        public Moment Modified;

        [FieldOffset(64)]
        public Moment Changed;

        [FieldOffset(80)]
        public Moment Born;

        [FieldOffset(96)]
        public long Size;

        [FieldOffset(104)]
        public long Blocks;

        [FieldOffset(112)]
        public int BlockSize;
    }

    // on Intel, the functions with the plain names fill an older struct
    static readonly bool onArm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    [LibraryImport("libc", EntryPoint = "stat", SetLastError = true)]
    private static partial int MacStatus([MarshalUsing(typeof(RawText))] string path, MacStat* status);

    [LibraryImport("libc", EntryPoint = "stat$INODE64", SetLastError = true)]
    private static partial int MacStatusOnIntel([MarshalUsing(typeof(RawText))] string path, MacStat* status);

    [LibraryImport("libc", EntryPoint = "lstat", SetLastError = true)]
    private static partial int MacLinkStatus([MarshalUsing(typeof(RawText))] string path, MacStat* status);

    [LibraryImport("libc", EntryPoint = "lstat$INODE64", SetLastError = true)]
    private static partial int MacLinkStatusOnIntel([MarshalUsing(typeof(RawText))] string path, MacStat* status);

    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int MacStatus(Descriptor file, out MacStat status);

    [LibraryImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static partial int MacStatusOnIntel(Descriptor file, out MacStat status);

    /// <summary>A device, by its two numbers.</summary>
    public readonly record struct Device(uint Major, uint Minor)
    {
        /// <summary>Both in one number, as the C library does it.</summary>
        public long Number => OperatingSystem.IsMacOS() ? (int)(Major << 24 | Minor) : (long)(Major & 0xfff) << 8 | (long)(Major & ~0xfffu) << 32 | Minor & 0xff | (long)(Minor & ~0xffu) << 12;
    }

    /// <summary>What Windows does not tell.</summary>
    /// <param name="On">The device that the file is on.</param>
    /// <param name="Is">The device that the file stands for.</param>
    public sealed record Numbers(Device On, Device Is, ulong File, uint Links, uint User, uint Group, uint BlockSize, long Blocks);

    /// <summary>The error number, or 0 if the file is there.</summary>
    public int Error { get; private init; }

    /// <summary>The kind of the file and who may do what with it.</summary>
    public int Mode { get; private init; }

    public int Kind => Mode & 0xF000;
    public long Size { get; private init; }
    public Instant Accessed { get; private init; }
    public Instant Modified { get; private init; }
    public Instant Changed { get; private init; }

    /// <summary>Null if the file system does not record it.</summary>
    public Instant? Born { get; private init; }

    /// <summary>Null if the system does not tell, on Windows.</summary>
    public Numbers More { get; private init; }

    /// <summary>The volume that the file is on, on Windows.</summary>
    public uint Volume { get; private init; }

    /// <summary>From a struct stat that C has: mode, size, links, user, group, number, blocks, and the times of access, writing and change, each with nanoseconds.</summary>
    internal static FileStatus FromC(ReadOnlySpan<long> s) =>
        new()
        {
            Mode = (int)s[0],
            Size = s[1],
            Accessed = new(s[7], (int)s[8]),
            Modified = new(s[9], (int)s[10]),
            Changed = new(s[11], (int)s[12]),
            More = OperatingSystem.IsWindows() ? null : new(new(0, 0), new(0, 0), (ulong)s[5], (uint)s[2], (uint)s[3], (uint)s[4], 0, s[6]),
        };

    /// <param name="follow">Whether to look at what a symbolic link points to.</param>
    public static FileStatus Of(string path, bool follow = true)
    {
        var status = OnDisk(path, follow);
        return status.Error == NotFound && PackedFiles.Find(path) is { } packed ? OfPacked(packed) : status;
    }

    /// <summary>A Ruby file in a DLL. Nobody can write to it, or read it if its source is not there.</summary>
    static FileStatus OfPacked(PackedFiles.Entry file)
    {
        const int mayRead = 0x124, // 0444
            mayList = 0x16D; // 0555
        var dll = OnDisk(file.Dll, true);
        bool folder = file.Source == null;
        var size = folder ? 0 : file.Size();
        return new()
        {
            Mode = folder ? Folder | mayList : RegularFile | (size == null ? 0 : mayRead),
            Size = size ?? 0,
            Accessed = dll.Accessed,
            Modified = dll.Modified,
            Changed = dll.Changed,
            Born = dll.Born,
            More = new(default, default, file.Number, 1, dll.More?.User ?? 0, dll.More?.Group ?? 0, 0, 0),
        };
    }

    /// <summary>The same, but only for what really is a file of the system.</summary>
    internal static FileStatus OnDisk(string path, bool follow) =>
        OperatingSystem.IsLinux()
            ? OfLinux(path, follow)
            : OperatingSystem.IsMacOS() ? OfMac(path, follow)
            : OfWindows(path, follow);

    public static FileStatus Of(Descriptor file) =>
        OperatingSystem.IsWindows() ? OfWindows(file) :
        OperatingSystem.IsMacOS() ? FromMac(onArm ? MacStatus(file, out var mac) : MacStatusOnIntel(file, out mac), mac)
        : OfLinux(file);

    static FileStatus OfLinux(string path, bool follow)
    {
        Statx status;
        return From(UnixStatus(CurrentDirectory, path, follow ? 0 : NoFollow, BasicParts | Birth, &status), status);
    }

    static FileStatus OfLinux(Descriptor file)
    {
        Statx status;
        return From(UnixStatus(file, "", EmptyPath, BasicParts | Birth, &status), status);
    }

    static FileStatus From(int result, in Statx s) =>
        result != 0
            ? new() { Error = Marshal.GetLastPInvokeError() }
            : new()
            {
                Mode = s.Mode,
                Size = s.Size,
                Accessed = s.Accessed.Instant,
                Modified = s.Modified.Instant,
                Changed = s.Changed.Instant,
                Born = (s.Known & Birth) != 0 ? s.Born.Instant : null,
                More = new(
                    new(s.OnMajor, s.OnMinor),
                    new(s.IsMajor, s.IsMinor),
                    s.Number,
                    s.Links,
                    s.User,
                    s.Group,
                    s.BlockSize,
                    s.Blocks
                ),
            };

    static FileStatus OfMac(string path, bool follow)
    {
        MacStat status;
        int result = follow
            ? onArm ? MacStatus(path, &status) : MacStatusOnIntel(path, &status)
            : onArm ? MacLinkStatus(path, &status) : MacLinkStatusOnIntel(path, &status);
        return FromMac(result, status);
    }

    static FileStatus FromMac(int result, in MacStat s)
    {
        static Device DeviceOf(int number) => new((uint)number >> 24, (uint)number & 0xffffff);
        return result != 0
            ? new() { Error = Marshal.GetLastPInvokeError() }
            : new()
            {
                Mode = s.Mode,
                Size = s.Size,
                Accessed = s.Accessed.Instant,
                Modified = s.Modified.Instant,
                Changed = s.Changed.Instant,
                Born = s.Born.Instant,
                More = new(DeviceOf(s.On), DeviceOf(s.Is), s.Number, s.Links, s.User, s.Group, (uint)s.BlockSize, s.Blocks),
            };
    }

    /// <summary>The struct BY_HANDLE_FILE_INFORMATION.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct WindowsStat
    {
        public FileAttributes Attributes;
        public long Born,
            Accessed,
            Modified;
        public uint Volume,
            SizeHigh,
            SizeLow,
            Links,
            NumberHigh,
            NumberLow;
    }

    [DllImport("kernel32", SetLastError = true)]
    static extern bool GetFileInformationByHandle(nint file, out WindowsStat status);

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security, FileMode mode, uint flags, nint like);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static FileStatus OfWindows(Descriptor file)
    {
        nint handle = WindowsCalls.HandleOf(file.Number);
        const int badFile = 9; // EBADF
        var nothing = new Numbers(default, default, 0, 1, 0, 0, 0, 0);
        return handle == -1 ? new() { Error = badFile }
            : WindowsCalls.SocketOf(file.Number) != null ? new() { Mode = Socket, More = nothing }
            : WindowsCalls.IsPipe(file.Number) ? new() { Mode = Pipe, More = nothing } // Windows answers for these as well, as if they were files
            : GetFileInformationByHandle(handle, out var s) ? FromWindows(handle, null, s, RegularFile | (s.Attributes.HasFlag(FileAttributes.ReadOnly) ? 0x124 : 0x1B6)) // 0444 or 0666, as in CRuby
            : new() { Mode = CharacterDevice, More = nothing };
    }

    /// <summary>Opens a file or directory of Windows, not to read it, but to ask about it.</summary>
    internal static Microsoft.Win32.SafeHandles.SafeFileHandle OpenToLook(string path, bool follow = true)
    {
        const uint folders = 0x2000000, // FILE_FLAG_BACKUP_SEMANTICS, which opens these, too
            links = 0x200000; // FILE_FLAG_OPEN_REPARSE_POINT
        return CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, follow ? folders : folders | links, 0);
    }

    static FileStatus OfWindows(string path, bool follow)
    {
        const uint disk = 1; // FILE_TYPE_DISK
        const int endless = 1921; // ERROR_CANT_RESOLVE_FILENAME: links that point at each other
        if (path.Length > 3 && path[^1] is '/' or '\\' && File.Exists(path.TrimEnd('/', '\\')))
            path = path.TrimEnd('/', '\\'); // CRuby takes this for the file, but the system does not
        using var asked = OpenToLook(path, follow);
        if (asked.IsInvalid && Marshal.GetLastPInvokeError() == endless)
            return new() { Error = SystemCalls.TooManyLinks };
        // the system does not open what stands for a socket, but tells about it
        using var link = asked.IsInvalid && follow ? OpenToLook(path, false) : null;
        var file = link != null && TagOf(link) == SocketTag ? link : asked;
        if (!file.IsInvalid && GetFileType(file) is not (0 or disk))
            return new() { Mode = CharacterDevice | 0x124, More = new(default, default, 0, 0, 0, 0, 0, 0) }; // 0444. NUL is one
        if (file.IsInvalid || !GetFileInformationByHandle(file.DangerousGetHandle(), out var s))
            return FromNet(path, follow);
        int kind =
            s.Attributes.HasFlag(FileAttributes.ReparsePoint) && TagOf(file) == SocketTag ? Socket
            : !follow && s.Attributes.HasFlag(FileAttributes.ReparsePoint) && new FileInfo(path).LinkTarget != null ? Link
            : s.Attributes.HasFlag(FileAttributes.Directory) ? Folder
            : RegularFile;
        return FromWindows(file.DangerousGetHandle(), path, s, kind | (kind == Link ? 0x49 : 0) | WindowsPermissions(s.Attributes, Path.GetExtension(path)));
    }

    const uint SocketTag = 0x80000023; // IO_REPARSE_TAG_AF_UNIX

    /// <summary>What a file that is more than a file or directory is, such as a link, or 0.</summary>
    static uint TagOf(Microsoft.Win32.SafeHandles.SafeFileHandle file)
    {
        const int tag = 9; // FileAttributeTagInfo
        var info = stackalloc uint[2];
        return !file.IsInvalid && GetFileInformationByHandleEx(file.DangerousGetHandle(), tag, info, 8) ? info[1] : 0;
    }

    [DllImport("kernel32")]
    static extern uint GetFileType(Microsoft.Win32.SafeHandles.SafeFileHandle file);

    [DllImport("kernel32")]
    static extern bool GetFileInformationByHandleEx(nint file, int kind, void* info, int size);

    static FileStatus FromWindows(nint file, string path, in WindowsStat s, int mode)
    {
        static Instant At(long time) => InstantOf(DateTime.FromFileTimeUtc(time));
        const int identity = 18; // FileIdInfo: the number of the volume and one with 128 bits for the file
        var id = stackalloc ulong[3];
        ulong number = GetFileInformationByHandleEx(file, identity, id, 24) ? id[1] : (ulong)s.NumberHigh << 32 | s.NumberLow;
        var on = new Device(0, (uint)WindowsPaths.DriveOf(path)); // as in CRuby
        return new()
        {
            Mode = mode,
            Volume = s.Volume,
            Size = (mode & 0xF000) != RegularFile ? 0 : (long)((ulong)s.SizeHigh << 32 | s.SizeLow),
            Accessed = At(s.Accessed),
            Modified = At(s.Modified),
            Changed = At(s.Born), // as in CRuby
            Born = At(s.Born),
            More = new(on, on, number, s.Links, 0, 0, 0, 0),
        };
    }

    static FileStatus FromNet(string path, bool follow)
    {
        if (path == "")
            return new() { Error = NotFound };
        FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
        bool link = info.LinkTarget != null;
        if (link && follow)
        {
            info = info.ResolveLinkTarget(true);
            link = false;
        }
        if (info is not { Exists: true } && !link)
            return new() { Error = NotFound };
        int kind =
            link ? Link
            : info is DirectoryInfo ? Folder
            : path.StartsWith("/dev/") ? CharacterDevice
            : RegularFile;
        return new()
        {
            Mode = kind | (OperatingSystem.IsWindows() ? WindowsPermissions(info.Attributes, info.Extension) : (int)info.UnixFileMode),
            Size = info is FileInfo { Exists: true } file ? file.Length : 0,
            Accessed = InstantOf(info.LastAccessTimeUtc),
            Modified = InstantOf(info.LastWriteTimeUtc),
            Changed = InstantOf(OperatingSystem.IsWindows() ? info.CreationTimeUtc : info.LastWriteTimeUtc),
            Born = InstantOf(info.CreationTimeUtc),
            More = OperatingSystem.IsWindows() ? new(default, default, 0, 1, 0, 0, 0, 0) : null,
        };
    }

    /// <summary>What CRuby makes up there.</summary>
    static int WindowsPermissions(FileAttributes attributes, string extension) =>
        (attributes.HasFlag(FileAttributes.ReadOnly) ? 0x124 : 0x1A4) // 0444 and 0644
        | (attributes.HasFlag(FileAttributes.Directory) || extension.ToLowerInvariant() is ".exe" or ".com" or ".bat" or ".cmd" ? 0x49 : 0); // 0111

    static Instant InstantOf(DateTime time)
    {
        long ticks = time.Ticks - DateTime.UnixEpoch.Ticks;
        var (seconds, rest) = Math.DivRem(ticks, TimeSpan.TicksPerSecond);
        return rest < 0 ? new(seconds - 1, (int)(rest + TimeSpan.TicksPerSecond) * 100) : new(seconds, (int)rest * 100);
    }
}
