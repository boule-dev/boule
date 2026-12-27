using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Boule.Runtime;

/// <summary>
/// What the system knows about a file. On Linux it comes from statx: .NET cannot tell a device from a file, nor why there is nothing, and
/// has no numbers of owners, links and devices. Elsewhere it is what .NET knows, and those numbers are missing.
/// </summary>
public sealed class FileStatus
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

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    static extern int UnixStatus(int directory, string path, int flags, uint wanted, out Statx status);

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    static extern int UnixStatus(SafeFileHandle file, string path, int flags, uint wanted, out Statx status);

    /// <summary>A device, by its two numbers.</summary>
    public readonly record struct Device(uint Major, uint Minor)
    {
        /// <summary>Both in one number, as the C library does it.</summary>
        public long Number => (long)(Major & 0xfff) << 8 | (long)(Major & ~0xfffu) << 32 | Minor & 0xff | (long)(Minor & ~0xffu) << 12;
    }

    /// <summary>What only Linux tells here.</summary>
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

    /// <summary>Null if this is not Linux.</summary>
    public Numbers More { get; private init; }

    /// <param name="follow">Whether to look at what a symbolic link points to.</param>
    public static FileStatus Of(string path, bool follow = true) =>
        OperatingSystem.IsLinux()
            ? From(UnixStatus(CurrentDirectory, path, follow ? 0 : NoFollow, BasicParts | Birth, out var status), status)
            : FromNet(path, follow);

    /// <summary>Only for Linux.</summary>
    public static FileStatus Of(SafeFileHandle file) => From(UnixStatus(file, "", EmptyPath, BasicParts | Birth, out var status), status);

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
            Mode = kind | (OperatingSystem.IsWindows() ? WindowsPermissions(info) : (int)info.UnixFileMode),
            Size = info is FileInfo { Exists: true } file ? file.Length : 0,
            Accessed = InstantOf(info.LastAccessTimeUtc),
            Modified = InstantOf(info.LastWriteTimeUtc),
            Changed = InstantOf(OperatingSystem.IsWindows() ? info.CreationTimeUtc : info.LastWriteTimeUtc),
            Born = InstantOf(info.CreationTimeUtc),
        };
    }

    /// <summary>What CRuby makes up there.</summary>
    static int WindowsPermissions(FileSystemInfo info) =>
        (info.Attributes.HasFlag(FileAttributes.ReadOnly) ? 0x124 : 0x1A4) // 0444 and 0644
        | (info is DirectoryInfo || info.Extension.ToLowerInvariant() is ".exe" or ".com" or ".bat" or ".cmd" ? 0x49 : 0); // 0111

    static Instant InstantOf(DateTime time)
    {
        long ticks = time.Ticks - DateTime.UnixEpoch.Ticks;
        var (seconds, rest) = Math.DivRem(ticks, TimeSpan.TicksPerSecond);
        return rest < 0 ? new(seconds - 1, (int)(rest + TimeSpan.TicksPerSecond) * 100) : new(seconds, (int)rest * 100);
    }
}
