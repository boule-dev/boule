using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Boule.Runtime;

public sealed class StatObj(RClass c) : RObject(c)
{
    /// <summary>Null after allocate.</summary>
    public FileStatus Status;
}

/// <summary>File::Stat, and the methods of File that ask for or change what the system knows about a file.</summary>
public static partial class RT
{
    static partial class NativeFile
    {
        /// <summary>The struct timespec of 64-bit systems.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct Moment
        {
            public long Seconds,
                Nanoseconds;
        }

        [DllImport("libc")]
        public static extern uint getuid();

        [DllImport("libc")]
        public static extern uint geteuid();

        [DllImport("libc")]
        public static extern uint getgid();

        [DllImport("libc")]
        public static extern uint getegid();

        [DllImport("libc")]
        public static extern int getgroups(int size, uint[] groups);

        [DllImport("libc")]
        public static extern uint umask(uint mask);

        [DllImport("ucrtbase")]
        public static extern uint _umask(uint mask);

        [LibraryImport("libc", SetLastError = true)]
        public static partial int faccessat(int directory, [MarshalUsing(typeof(RawText))] string path, int mode, int flags);

        [LibraryImport("libc", SetLastError = true)]
        public static partial int chown([MarshalUsing(typeof(RawText))] string path, uint user, uint group);

        [LibraryImport("libc", SetLastError = true)]
        public static partial int lchown([MarshalUsing(typeof(RawText))] string path, uint user, uint group);

        [LibraryImport("libc", SetLastError = true)]
        public static partial int symlink([MarshalUsing(typeof(RawText))] string to, [MarshalUsing(typeof(RawText))] string link);

        [DllImport("libc", SetLastError = true)]
        public static extern int fchown(Descriptor file, uint user, uint group);

        [LibraryImport("libc", SetLastError = true)]
        public static partial int chmod([MarshalUsing(typeof(RawText))] string path, uint mode);

        [LibraryImport("libc", SetLastError = true)]
        public static partial int lchmod([MarshalUsing(typeof(RawText))] string path, uint mode);

        [DllImport("libc", SetLastError = true)]
        public static extern int fchmod(Descriptor file, uint mode);

        [LibraryImport("libc", SetLastError = true)]
        public static partial int link([MarshalUsing(typeof(RawText))] string from, [MarshalUsing(typeof(RawText))] string to);

        [LibraryImport("libc", SetLastError = true)]
        public static partial int mkfifo([MarshalUsing(typeof(RawText))] string path, uint mode);

        [LibraryImport("libc", SetLastError = true)]
        public static unsafe partial int utimensat(int directory, [MarshalUsing(typeof(RawText))] string path, Moment* times, int flags);

        [DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern bool CreateHardLinkW(string name, string existing, nint unused);

        // AT_FDCWD, AT_EACCESS and AT_SYMLINK_NOFOLLOW
        public static readonly int CurrentDirectory = OperatingSystem.IsMacOS() ? -2 : -100,
            Effective = OperatingSystem.IsMacOS() ? 0x10 : 0x200,
            NoFollow = OperatingSystem.IsMacOS() ? 0x20 : 0x100;
    }

    // who may do what, as in st_mode
    const int SetUser = 0x800,
        SetGroup = 0x400,
        Sticky = 0x200,
        ForAll = 0x1FF, // 0777
        MayRead = 4,
        MayWrite = 2,
        MayExecute = 1;

    internal static RClass CStat;

    static bool MayAccess(string path, int mode, bool real) =>
        OperatingSystem.IsWindows()
            ? FileStatus.Of(path) is { Error: 0 } status && (status.Mode & mode << 6) != 0
            : NativeFile.faccessat(NativeFile.CurrentDirectory, path, mode, real ? 0 : NativeFile.Effective) == 0
                || PackedFiles.Find(path) != null && (FileStatus.Of(path).Mode & mode) != 0;

    /// <summary>Whether a file belongs to the user and, if asked, others cannot write to it.</summary>
    public static bool IsOwn(string path, bool alone = false) =>
        OperatingSystem.IsWindows()
        || FileStatus.Of(path) is { Error: 0, More: { } more } status && more.User == NativeFile.geteuid() && (!alone || (status.Mode & 0x12) == 0);

    internal static bool IsOfRoot(string path) => FileStatus.Of(path) is { Error: 0, More.User: 0 };

    static bool IsInGroup(uint group)
    {
        if (group == NativeFile.getgid() || group == NativeFile.getegid())
            return true;
        var groups = new uint[Math.Max(0, NativeFile.getgroups(0, null))];
        return NativeFile.getgroups(groups.Length, groups) > 0 && groups.Contains(group);
    }

    /// <summary>Whether the user may do that, going by the numbers alone.</summary>
    /// <param name="real">Ask for the real user, not the effective one.</param>
    static bool MayAccess(FileStatus s, int mode, bool real)
    {
        if (s.More == null) // it is not known whose the file is
            return (s.Mode & mode << 6) != 0;
        var user = OperatingSystem.IsWindows() ? 0 : real ? NativeFile.getuid() : NativeFile.geteuid(); // CRuby's is 0 there, too
        return user == 0 ? mode != MayExecute || (s.Mode & 0x49) != 0
            : s.More.User == user ? (s.Mode & mode << 6) != 0
            : IsInGroup(s.More.Group) ? (s.Mode & mode << 3) != 0
            : (s.Mode & mode) != 0;
    }

    static FileStatus.Numbers NumbersOf(FileStatus s, string name) => s.More ?? throw NotHere(name);

    static Value ForEverybody(FileStatus s, int mode) => (s.Mode & mode) != 0 ? s.Mode & (long)ForAll : Nil;

    static TimeObj TimeOf(Instant at)
    {
        var t = new TimeObj(CTime);
        t.SetLocal(at);
        return t;
    }

    static TimeObj BirthOf(FileStatus s) =>
        TimeOf(s.Born ?? throw Err(CNotImpl, "birthtime is unimplemented on this filesystem"));

    static RString KindName(FileStatus s) =>
        AsciiStr(
            s.Kind switch
            {
                FileStatus.RegularFile => "file",
                FileStatus.Folder => "directory",
                FileStatus.CharacterDevice => "characterSpecial",
                FileStatus.BlockDevice => "blockSpecial",
                FileStatus.Pipe => "fifo",
                FileStatus.Link => "link",
                FileStatus.Socket => "socket",
                _ => "unknown",
            }
        );

    // not tuples: loading their generic types would take 2 ms of every start, and so would LINQ in DefineFileStatus
    sealed record FileTest(string Name, bool OrNil, Func<FileStatus, Value> Of);

    sealed record AccessTest(string Name, int Mode, bool Real);

    sealed record FileFact(string Name, Func<FileStatus, Value> Of);

    /// <summary>What both File and File::Stat can say, and whether File says nil, not false, if there is no such file.</summary>
    static readonly FileTest[] fileTests =
    [
        new("file?", false, s => s.Kind == FileStatus.RegularFile),
        new("directory?", false, s => s.Kind == FileStatus.Folder),
        new("pipe?", false, s => s.Kind == FileStatus.Pipe),
        new("socket?", false, s => s.Kind == FileStatus.Socket),
        new("blockdev?", false, s => s.Kind == FileStatus.BlockDevice),
        new("chardev?", false, s => s.Kind == FileStatus.CharacterDevice),
        new("zero?", false, s => s.Size == 0),
        new("size?", true, s => s.Size == 0 ? Nil : s.Size),
        new("setuid?", false, s => (s.Mode & SetUser) != 0),
        new("setgid?", false, s => (s.Mode & SetGroup) != 0),
        new("sticky?", false, s => (s.Mode & Sticky) != 0),
        new("owned?", false, s => OperatingSystem.IsWindows() || NumbersOf(s, "owned?").User == NativeFile.geteuid()),
        new("grpowned?", false, s => !OperatingSystem.IsWindows() && IsInGroup(NumbersOf(s, "grpowned?").Group)),
        new("world_readable?", true, s => ForEverybody(s, MayRead)),
        new("world_writable?", true, s => ForEverybody(s, MayWrite)),
    ];

    static readonly AccessTest[] accessTests =
    [
        new("readable?", MayRead, false),
        new("writable?", MayWrite, false),
        new("executable?", MayExecute, false),
        new("readable_real?", MayRead, true),
        new("writable_real?", MayWrite, true),
        new("executable_real?", MayExecute, true),
    ];

    static readonly FileFact[] fileTimes =
    [
        new("atime", s => TimeOf(s.Accessed)),
        new("mtime", s => TimeOf(s.Modified)),
        new("ctime", s => TimeOf(s.Changed)),
        new("birthtime", s => BirthOf(s)),
    ];

    /// <summary>In the order of inspect, which ends with the times.</summary>
    static readonly FileFact[] fileNumbers =
    [
        new("dev", s => NumbersOf(s, "dev").On.Number),
        new("ino", s => Big(NumbersOf(s, "ino").File)),
        new("mode", s => (long)s.Mode),
        new("nlink", s => (long)NumbersOf(s, "nlink").Links),
        new("uid", s => (long)NumbersOf(s, "uid").User),
        new("gid", s => (long)NumbersOf(s, "gid").Group),
        new("rdev", s => NumbersOf(s, "rdev").Is.Number),
        new("size", s => s.Size),
        new("blksize", s => OperatingSystem.IsWindows() ? Nil : (long)NumbersOf(s, "blksize").BlockSize),
        new("blocks", s => OperatingSystem.IsWindows() ? Nil : NumbersOf(s, "blocks").Blocks),
    ];

    static FileStatus StatusOf(IoFile file) =>
        WithHandle(file, FileStatus.Of);

    /// <summary>The status of the file with that name, or of an open IO.</summary>
    static FileStatus StatusOf(Value v) =>
        v.O is not RString && TryConvert<IoObj>(v, "to_io", "IO") is { } io ? StatusOf(OpenFileOf(io)) : FileStatus.Of(ToPath(v));

    static FileStatus Found(FileStatus s, string function, string path) =>
        s.Error == 0 ? s : throw SystemError(s.Error, $"@ {function} - {path}");

    static FileStatus Found(Value v, string function) => StatusOf(v) is { Error: 0 } s ? s : Found(FileStatus.Of(ToPath(v)), function, ToPath(v, out _, shown: true));

    static FileStatus Found(IoFile file, string function) => Found(StatusOf(file), function, file.Path);

    static StatObj StatOf(FileStatus s) => new(CStat) { Status = s };

    /// <summary>A moment as the system takes it, from a Time or a number of seconds. A Float is rounded, as in CRuby.</summary>
    static NativeFile.Moment MomentOf(Value v)
    {
        const long billion = 1_000_000_000;
        if (v.O is TimeObj t)
            return new() { Seconds = Big(t.At.Seconds) is { O: null, N: var n } ? n : throw Err(CArgumentError, "time out of system range"), Nanoseconds = t.At.Nanoseconds };
        if (IsI(v))
            return new() { Seconds = ToLong(v) };
        if (v.IsFlo)
        {
            var whole = Math.Floor(v.D);
            if (!(Math.Abs(whole) < long.MaxValue))
                throw Err(CRangeError, $"{(double.IsFinite(v.D) ? v.D.ToString("F6", System.Globalization.CultureInfo.InvariantCulture) : double.IsNaN(v.D) ? "NaN" : v.D < 0 ? "-Inf" : "Inf")} out of Time range");
            long rest = (long)((v.D - whole) * 1e9 + 0.5);
            return new() { Seconds = (long)whole + rest / billion, Nanoseconds = rest % billion };
        }
        if (Responds(v, "divmod") && Send(v, "divmod", 1L).O is RArray parts && parts.ToArray() is [var seconds, var part])
            return new() { Seconds = ToLong(seconds), Nanoseconds = ToLong(Send(part, "*", billion)) };
        throw Err(CTypeError, $"can't convert {ClassOf(v).Real().Name} into time");
    }

    /// <summary>Does something to every file named. The function returns 0, or else has set an error number.</summary>
    static Value ToFiles(Value[] names, Func<string, int> change)
    {
        foreach (var path in Array.ConvertAll(names, ToPath))
        {
            PackedFiles.Protect(path, "@ apply2files - " + path);
            if (change(path) != 0)
                throw SystemError(Marshal.GetLastPInvokeError(), "@ apply2files - " + path);
        }
        return (long)names.Length;
    }

    static Value SetTimes(Value[] a, bool follow)
    {
        // without times it is now, by the clock of the file system
        NativeFile.Moment[] times = a[0].IsNil && a[1].IsNil ? null : [MomentOf(a[0]), MomentOf(a[1])];
        if (!OperatingSystem.IsWindows())
            return ToFiles(
                a[2..],
                path =>
                {
                    unsafe
                    {
                        fixed (NativeFile.Moment* first = times)
                            return NativeFile.utimensat(NativeFile.CurrentDirectory, path, first, follow ? 0 : NativeFile.NoFollow);
                    }
                }
            );
        DateTime At(int n) =>
            times == null ? DateTime.UtcNow : DateTime.UnixEpoch.AddSeconds(times[n].Seconds).AddTicks(times[n].Nanoseconds / 100);
        foreach (var path in Array.ConvertAll(a[2..], ToPath))
            Files("@ apply2files - " + path, () =>
            {
                FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
                info.LastAccessTimeUtc = At(0);
                info.LastWriteTimeUtc = At(1);
            });
        return (long)a.Length - 2;
    }

    /// <summary>A C unsigned int, for which negative numbers are fine, too.</summary>
    internal static uint ToUInt(Value v)
    {
        if (v.O is RBig { V: var big })
            throw Err(
                CRangeError,
                big > ulong.MaxValue || -big > ulong.MaxValue ? "bignum too big to convert into 'unsigned long'"
                : big < 0 ? "bignum out of range of unsigned long"
                : $"integer {big} too big to convert to 'unsigned int'"
            );
        long n = !v.IsNil ? ToLong(v) : throw Err(CTypeError, "no implicit conversion of nil into Integer");
        return n is >= int.MinValue and <= uint.MaxValue
            ? (uint)n
            : throw Err(CRangeError, $"integer {n} too {(n < 0 ? "small" : "big")} to convert to 'unsigned int'");
    }

    /// <summary>A C mode_t, which is a short on macOS and an int on Windows, where a long is not longer.</summary>
    static uint ToMode(Value v)
    {
        if (OperatingSystem.IsLinux())
            return ToUInt(v);
        long n = ToLong(v);
        if (OperatingSystem.IsWindows())
            return n == (int)n ? (uint)n : throw Err(CRangeError, "bignum too big to convert into 'long'");
        return n is >= short.MinValue and <= ushort.MaxValue
            ? (ushort)n
            : throw Err(CRangeError, $"integer {n} too {(n < 0 ? "small" : "big")} to convert to 'unsigned short'");
    }

    /// <summary>A user or group; nil leaves it as it is.</summary>
    static uint OwnerNumber(Value v) => v.IsNil ? uint.MaxValue : ToUInt(v);

    static void DefineFileStatus(RClass file, RClass constants)
    {
        var f = Sing(file);
        D1(f, "exist?", (s, a) => StatusOf(a).Error == 0);
        foreach (var (name, orNil, of) in fileTests)
            D1(f, name, (s, a) => StatusOf(a) is { Error: 0 } status ? of(status) : orNil ? Nil : false);
        Also(f, "zero?", "empty?");
        D1(f, "symlink?", (s, a) => FileStatus.Of(ToPath(a), false).Kind == FileStatus.Link);
        foreach (var (name, mode, real) in accessTests)
            D1(f, name, (s, a) => MayAccess(ToPath(a), mode, real));
        D1(f, "size", (s, a) => Found(a, "rb_file_s_size").Size);
        DA(f, "identical?", 2, 2, (s, b, a) =>
        {
            var (one, other) = (StatusOf(a[0]), StatusOf(a[1]));
            if (one.Error != 0 || other.Error != 0)
                return false;
            if (OperatingSystem.IsWindows() && (one.More.File == 0 || other.More.File == 0)) // it says nothing about a pipe, a device or a locked file
                return a[0].O == a[1].O || a[0].O is not IoObj && a[1].O is not IoObj && RealPath(ToPath(a[0])) == RealPath(ToPath(a[1]));
            if (one.More != null)
                // on Windows an open file does not know its path, and so has another drive if that is not the current one
                return (OperatingSystem.IsWindows() || one.More.On == other.More.On) && one.Volume == other.Volume
                    && one.More.File == other.More.File;
            return RealPath(ToPath(a[0])) == RealPath(ToPath(a[1]));
        });

        var tests = Cl("FileTest", null, true);
        void Test(string name)
        {
            Def(tests, name, f.M[name].Clone());
            ModuleFunction(tests, name);
        }

        foreach (var t in fileTests)
            Test(t.Name);
        foreach (var t in accessTests)
            Test(t.Name);
        foreach (var name in new[] { "empty?", "exist?", "identical?", "size", "symlink?" })
            Test(name);

        D1(f, "ftype", (s, a) =>
        {
            var path = ToPath(a);
            return KindName(Found(FileStatus.Of(path, false), "rb_file_s_ftype", path));
        });
        foreach (var (name, of) in fileTimes)
        {
            D1(f, name, (s, a) => of(Found(a, "rb_file_s_" + name)));
            D0(file, name, s => of(Found(OpenFileOf(s), "rb_file_" + name)));
        }

        CStat = new RClass("File::Stat", CObject) { Allocator = c => c == CStat ? new StatObj(c) : throw Err(CTypeError, "wrong instance allocation") };
        file.K["Stat"] = CStat;
        CStat.Inc.Add((RClass)CObject.K["Comparable"].O);
        D1(f, "stat", (s, a) =>
        {
            var path = ToPath(a);
            return StatOf(Found(FileStatus.Of(path), "rb_file_s_stat", path));
        });
        D1(f, "lstat", (s, a) =>
        {
            var path = ToPath(a);
            return StatOf(Found(FileStatus.Of(path, false), "rb_file_s_lstat", path));
        });
        D0(CIO, "stat", s => StatOf(Found(OpenFileOf(s), "rb_io_stat")));
        D0(file, "lstat", s =>
        {
            var path = OpenFileOf(s).Path;
            return path == null ? Nil : StatOf(Found(FileStatus.Of(path, false), "rb_file_lstat", path));
        });
        DefineStat(CStat);

        // changes
        D1(file, "chmod", (s, a) =>
        {
            uint mode = ToMode(a);
            var open = OpenFileOf(s);
            if (OperatingSystem.IsWindows())
                Files("@ rb_file_chmod - " + open.Path, () => SetReadOnly(open.Path, mode));
            else if (WithHandle(open, h => NativeFile.fchmod(h, mode) == 0 ? 0 : Marshal.GetLastPInvokeError()) is not 0 and var error)
                throw SystemError(error, "@ rb_file_chmod - " + open.Path);
            return 0L;
        });
        DA(file, "chown", 2, 2, (s, b, a) =>
        {
            var (user, group) = (OwnerNumber(a[0]), OwnerNumber(a[1]));
            var open = OpenFileOf(s);
            if (OperatingSystem.IsWindows())
                return 0L; // CRuby does nothing there, either
            return WithHandle(open, h => NativeFile.fchown(h, user, group) == 0 ? 0 : Marshal.GetLastPInvokeError()) is not 0 and var error
                ? throw SystemError(error, "@ rb_file_chown - " + open.Path)
                : 0L;
        });
        DA(f, "chmod", 1, -1, (s, b, a) =>
        {
            uint mode = ToMode(a[0]);
            if (!OperatingSystem.IsWindows())
                return ToFiles(a[1..], path => NativeFile.chmod(path, mode));
            foreach (var path in Array.ConvertAll(a[1..], ToPath))
                Files("@ apply2files - " + path, () => SetReadOnly(path, mode));
            return (long)a.Length - 1;
        });
        DA(f, "lchmod", 1, -1, (s, b, a) =>
        {
            uint mode = ToMode(a[0]);
            return ToFiles(a[1..], path => NativeFile.lchmod(path, mode));
        });
        DA(f, "chown", 2, -1, (s, b, a) =>
        {
            var (user, group) = (OwnerNumber(a[0]), OwnerNumber(a[1]));
            return ToFiles(a[2..], path => OperatingSystem.IsWindows() ? 0 : NativeFile.chown(path, user, group)); // CRuby does nothing there, either
        });
        DA(f, "lchown", 2, -1, (s, b, a) =>
        {
            var (user, group) = (OwnerNumber(a[0]), OwnerNumber(a[1]));
            return ToFiles(a[2..], path => NativeFile.lchown(path, user, group));
        });
        DA(f, "utime", 2, -1, (s, b, a) => SetTimes(a, true));
        DA(f, "lutime", 2, -1, (s, b, a) => SetTimes(a, false));
        DA(f, "link", 2, 2, (s, b, a) =>
        {
            var (from, to) = (ToPath(a[0]), ToPath(a[1]));
            bool done = OperatingSystem.IsWindows() ? NativeFile.CreateHardLinkW(to, from, 0) : NativeFile.link(from, to) == 0;
            if (done)
                return 0L;
            const int exists = 17, // EEXIST
                notFound = 2;
            int error =
                !OperatingSystem.IsWindows() ? Marshal.GetLastPInvokeError()
                : Exists(to) ? exists
                : notFound;
            throw SystemError(error, error == exists ? "@ syserr_fail2_in - " + to : $"@ rb_file_s_link - ({from}, {to})");
        });
        DA(f, "mkfifo", 1, 2, (s, b, a) =>
        {
            uint mode = a.Length > 1 ? ToMode(a[1]) : DefaultPermissions;
            var path = ToPath(a[0]);
            return NativeFile.mkfifo(path, mode) == 0
                ? 0L
                : throw SystemError(Marshal.GetLastPInvokeError(), "@ rb_file_s_mkfifo - " + path);
        });
        DA(f, "umask", 0, 1, (s, b, a) =>
        {
            uint mask = a.Length > 0 ? ToMode(a[0]) : 0;
            // there is only one per process, and no way to read it without changing it
            lock (f)
            {
                uint old = OperatingSystem.IsWindows() ? NativeFile._umask(mask) : NativeFile.umask(mask);
                if (a.Length == 0)
                    _ = OperatingSystem.IsWindows() ? NativeFile._umask(old) : NativeFile.umask(old);
                return (long)old;
            }
        });
    }

    static void SetReadOnly(string path, uint mode)
    {
        const uint ownerWrites = 0x80;
        var attributes = File.GetAttributes(path);
        File.SetAttributes(path, (mode & ownerWrites) == 0 ? attributes | FileAttributes.ReadOnly : attributes & ~FileAttributes.ReadOnly);
    }

    static void DefineStat(RClass c)
    {
        static FileStatus S(Value v) => ((StatObj)v.O).Status ?? throw Err(CTypeError, "uninitialized File::Stat");

        D1(c, "initialize", (s, a) =>
        {
            var path = ToPath(a);
            Fz(s.O);
            ((StatObj)s.O).Status = Found(FileStatus.Of(path), "rb_stat_init", path);
            return Nil;
        });
        D1(c, "initialize_copy", (s, a) =>
        {
            Fz(s.O);
            ((StatObj)s.O).Status = (a.O as StatObj ?? throw Err(CTypeError, "initialize_copy should take same class object")).Status;
            return s;
        });
        D1(c, "<=>", (s, a) => a.O is StatObj ? S(s).Modified.CompareTo(S(a).Modified) : Nil);
        foreach (var (name, _, of) in fileTests)
            D0(c, name, s => of(S(s)));
        foreach (var (name, mode, real) in accessTests)
            D0(c, name, s => MayAccess(S(s), mode, real));
        foreach (var (name, of) in fileNumbers)
            D0(c, name, s => of(S(s)));
        foreach (var (name, of) in fileTimes)
            D0(c, name, s => of(S(s)));
        D0(c, "symlink?", s => S(s).Kind == FileStatus.Link);
        D0(c, "ftype", s => KindName(S(s)));
        D0(c, "dev_major", s => OperatingSystem.IsWindows() ? Nil : (long)NumbersOf(S(s), "dev_major").On.Major);
        D0(c, "dev_minor", s => OperatingSystem.IsWindows() ? Nil : (long)NumbersOf(S(s), "dev_minor").On.Minor);
        D0(c, "rdev_major", s => OperatingSystem.IsWindows() ? Nil : (long)NumbersOf(S(s), "rdev_major").Is.Major);
        D0(c, "rdev_minor", s => OperatingSystem.IsWindows() ? Nil : (long)NumbersOf(S(s), "rdev_minor").Is.Minor);
        D0(c, "inspect", s =>
        {
            if (((StatObj)s.O).Status is not { } status)
                return new RString("#<File::Stat: uninitialized>");
            var parts = fileNumbers
                .Where(n => status.More != null || n.Name is "mode" or "size")
                .Concat(OperatingSystem.IsMacOS() ? fileTimes : fileTimes[..3])
                .Select(n =>
                {
                    var v = n.Of(status);
                    return n.Name + "=" + n.Name switch
                    {
                        "mode" => "0" + Convert.ToString(v.N, 8),
                        "dev" or "rdev" => "0x" + v.N.ToString("x"),
                        _ => Inspect(v),
                    };
                });
            return new RString($"#<File::Stat {string.Join(", ", parts)}>");
        });
    }

    /// <summary>Kernel#test.</summary>
    static Value TestFile(Value[] a)
    {
        if (a.Length == 0)
            throw ArgErr(a.Length, "2..3");
        var letter = TryStr(a[0]) is { L: > 0 } text ? text.Sp[0] : (byte)ToLong(a[0]);
        var command = (char)letter;
        int wanted =
            "bcdefgGkloOprRsSuwWxXzMAC".Contains(command) ? 2
            : "-=<>".Contains(command) ? 3
            : throw Err(CArgumentError, letter is >= 32 and < 127 ? $"unknown command '{(command is '\'' or '\\' ? "\\" : "")}{command}'" : $"unknown command \"\\x{letter:X2}\"");
        if (a.Length != wanted)
            throw ArgErr(a.Length, wanted);
        if (command == '-')
            return Send(CObject.K["File"], "identical?", a[1], a[2]);
        if (wanted == 3)
            return StatusOf(a[1]) is { Error: 0 } one && StatusOf(a[2]) is { Error: 0 } other
                && one.Modified.CompareTo(other.Modified) == (command == '=' ? 0 : command == '<' ? -1 : 1);
        if (command is 'M' or 'A' or 'C')
        {
            var s = Found(a[1], "rb_f_test");
            return TimeOf(command == 'M' ? s.Modified : command == 'A' ? s.Accessed : s.Changed);
        }
        if (command == 'O')
            return StatusOf(a[1]) is { Error: 0 } mine && (OperatingSystem.IsWindows() || NumbersOf(mine, "test").User == NativeFile.getuid());
        var name = command switch
        {
            'b' => "blockdev?",
            'c' => "chardev?",
            'd' => "directory?",
            'e' => "exist?",
            'f' => "file?",
            'g' => "setgid?",
            'G' => "grpowned?",
            'k' => "sticky?",
            'l' => "symlink?",
            'o' => "owned?",
            'p' => "pipe?",
            'r' => "readable?",
            'R' => "readable_real?",
            's' => "size?",
            'S' => "socket?",
            'u' => "setuid?",
            'w' => "writable?",
            'W' => "writable_real?",
            'x' => "executable?",
            'X' => "executable_real?",
            _ => "zero?",
        };
        return Send(CObject.K["File"], name, a[1]);
    }
}
