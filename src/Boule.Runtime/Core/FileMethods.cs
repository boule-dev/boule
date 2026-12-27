using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>File's class methods. Those of an open file are in IoMethods.cs.</summary>
public static partial class RT
{
    // the flags of File.fnmatch and Dir.glob
    const int NoEscape = 1,
        PathName = 2,
        DotMatch = 4,
        CaseFold = 8,
        ExtGlob = 16;

    // the flags of File.new
    internal const int WriteOnly = 1,
        ReadWrite = 2,
        Create = 0x40,
        Exclusive = 0x80,
        Truncate = 0x200,
        Append = 0x400,
        NonBlocking = 0x800,
        NoControllingTerminal = 0x100;

    const int DefaultPermissions = 0x1B6; // 0666

    static void BootFile()
    {
        CIO = Cl("IO", CObject);
        var file = Cl("File", CIO);
        var constants = new RClass("File::Constants", null, true);
        file.K["Constants"] = constants;
        var io = CIO;
        io.Inc.Add(CEnumerable);
        io.Inc.Add(constants); // File has them from there
        io.K["SEEK_SET"] = 0L;
        io.K["SEEK_CUR"] = 1L;
        io.K["SEEK_END"] = 2L;
        foreach (
            var (n, v) in new[]
            {
                ("FNM_NOESCAPE", NoEscape),
                ("FNM_PATHNAME", PathName),
                ("FNM_DOTMATCH", DotMatch),
                ("FNM_CASEFOLD", CaseFold),
                ("FNM_EXTGLOB", ExtGlob),
                ("FNM_SYSCASE", 0),
                ("FNM_SHORTNAME", 0),
                ("RDONLY", 0),
                ("WRONLY", WriteOnly),
                ("RDWR", ReadWrite),
                ("CREAT", Create),
                ("EXCL", Exclusive),
                ("TRUNC", Truncate),
                ("APPEND", Append),
                ("NONBLOCK", NonBlocking),
                ("NOCTTY", NoControllingTerminal),
                ("BINARY", 0),
                ("SHARE_DELETE", 0),
                ("LOCK_SH", LockShared),
                ("LOCK_EX", LockExclusive),
                ("LOCK_NB", LockNoWait),
                ("LOCK_UN", Unlock),
            }
        )
            constants.K[n] = (long)v;
        constants.K["NULL"] = Frozen(new RString(OperatingSystem.IsWindows() ? "NUL" : "/dev/null"));
        file.K["SEPARATOR"] = file.K["Separator"] = Frozen(new RString("/"));
        file.K["ALT_SEPARATOR"] = Nil;
        file.K["PATH_SEPARATOR"] = Frozen(new RString(Path.PathSeparator.ToString()));

        var f = Sing(file);
        DN(f, "join", (s, b, a) => new RString(JoinPaths(a)));
        DA(f, "basename", 1, 2, (s, b, a) => new RString(BaseName(ToPath(a[0]), a.Length > 1 ? ToStr(a[1]).ToString() : null)));
        DA(f, "dirname", 1, 2, (s, b, a) =>
        {
            long level = a.Length > 1 ? ToLong(a[1]) : 1;
            if (level < 0)
                throw Err(CArgumentError, $"negative level: {level}");
            var path = ToPath(a[0]);
            for (; level > 0; level--)
            {
                var up = DirName(path);
                if (up == path)
                    break;
                path = up;
            }
            return new RString(path);
        });
        DA(f, "extname", 1, 1, (s, b, a) => new RString(ExtName(ToPath(a[0]))));
        DA(f, "split", 1, 1, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            return new RArray([new RString(DirName(path)), new RString(BaseName(path, null))]);
        });
        DA(f, "path", 1, 1, (s, b, a) => new RString(ToPath(a[0])));
        DA(f, "expand_path", 1, 2, (s, b, a) =>
            new RString(Expand(ToPath(a[0]), a.Length > 1 && !a[1].IsNil ? ToPath(a[1]) : null))
        );
        DA(f, "absolute_path", 1, 2, (s, b, a) =>
        {
            // like expand_path, but ~ is an ordinary character
            var path = ToPath(a[0]);
            var from = a.Length > 1 && !a[1].IsNil ? ToPath(a[1]) : null;
            return new RString(Expand(Plain(path), from == null ? null : Plain(from)));

            static string Plain(string p) => p.StartsWith('~') ? "./" + p : p;
        });
        DA(f, "absolute_path?", 1, 1, (s, b, a) => Path.IsPathRooted(ToPath(a[0])));
        DA(f, "realpath", 1, 2, (s, b, a) =>
        {
            var name = ToPath(a[0]);
            var path = Expand(name, a.Length > 1 && !a[1].IsNil ? ToPath(a[1]) : null);
            int error = name == "" ? 2 : StatusOf(path).Error; // ENOENT
            return error == 0 ? new RString(RealPath(path)) : throw SystemError(error, "@ rb_check_realpath_internal - " + name);
        });
        DA(f, "fnmatch", 2, 3, (s, b, a) =>
        {
            var (pattern, name) = (ToStr(a[0]).ToString(), ToPath(a[1]));
            int flags = a.Length > 2 ? (int)ToLong(a[2]) : 0;
            return ((flags & ExtGlob) != 0 ? Glob.Braces(pattern, (flags & NoEscape) == 0) : [pattern]).Any(p =>
                Glob.Matches(p, name, flags)
            );
        });
        Also(f, "fnmatch", "fnmatch?");

        DA(f, "exist?", 1, 1, (s, b, a) => Exists(ToPath(a[0])));
        DA(f, "file?", 1, 1, (s, b, a) => StatusOf(ToPath(a[0])).Kind == RegularFile);
        DA(f, "directory?", 1, 1, (s, b, a) => Directory.Exists(ToPath(a[0])));
        DA(f, "symlink?", 1, 1, (s, b, a) => StatusOf(ToPath(a[0]), false).Kind == Link);
        foreach (var (n, mode) in new[] { ("readable?", 4), ("writable?", 2), ("executable?", 1) })
            DA(f, n, 1, 1, (s, b, a) => MayAccess(ToPath(a[0]), mode));
        DA(f, "size", 1, 1, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            var status = StatusOf(path);
            return status.Error == 0 ? status.Size : throw SystemError(status.Error, "@ rb_file_s_size - " + path);
        });
        DA(f, "size?", 1, 1, (s, b, a) => StatusOf(ToPath(a[0])) is { Error: 0, Size: > 0 and var n } ? n : Nil);
        DA(f, "zero?", 1, 1, (s, b, a) => StatusOf(ToPath(a[0])) is { Error: 0, Size: 0 });
        Also(f, "zero?", "empty?");

        var tests = Cl("FileTest", null, true);
        foreach (var n in "directory? empty? executable? exist? file? readable? size size? symlink? writable? zero?".Split())
            Def(Sing(tests), n, f.M[n].Clone());

        DN(f, "delete", (s, b, a) =>
        {
            foreach (var path in Array.ConvertAll(a, ToPath))
            {
                var detail = "@ apply2files - " + path;
                var (error, kind, _) = StatusOf(path, false);
                if (error != 0)
                    throw SystemError(error, detail);
                if (kind == Folder)
                    throw SystemError(21, detail); // EISDIR
                Files(detail, () => File.Delete(path));
            }
            return (long)a.Length;
        });
        Also(f, "delete", "unlink");
        DA(f, "truncate", 2, 2, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            long length = ToLong(a[1]);
            var detail = "@ rb_file_s_truncate - " + path;
            if (length < 0)
                throw SystemError(22, detail); // EINVAL
            using var file = OpenFile(path, WriteOnly, 0);
            Files(detail, () => file.SetLength(length));
            return 0L;
        });
        DA(f, "rename", 2, 2, (s, b, a) =>
        {
            var (from, to) = (ToPath(a[0]), ToPath(a[1]));
            var detail = $"@ rb_file_s_rename - ({from}, {to})";
            if (!OperatingSystem.IsWindows())
                // .NET's methods do not replace an empty directory, and copy to another file system
                return UnixRename(from, to) == 0 ? 0L : throw SystemError(Marshal.GetLastPInvokeError(), detail);
            Files(detail, () =>
            {
                if (Directory.Exists(from))
                    Directory.Move(from, to);
                else
                    File.Move(from, to, true);
            });
            return 0L;
        });
        DA(f, "symlink", 2, 2, (s, b, a) =>
        {
            var (to, link) = (ToPath(a[0]), ToPath(a[1]));
            var detail = StatusOf(link, false).Error == 0 ? "@ syserr_fail2_in - " + link : $"@ rb_file_s_symlink - ({to}, {link})";
            Files(detail, () => File.CreateSymbolicLink(link, to));
            return 0L;
        });
        DA(f, "readlink", 1, 1, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            var (error, kind, _) = StatusOf(path, false);
            return error == 0 && kind == Link
                ? new RString(new FileInfo(path).LinkTarget)
                : throw SystemError(error == 0 ? 22 : error, "@ rb_readlink - " + path); // EINVAL
        });
        DA(f, "chmod", 1, -1, (s, b, a) =>
        {
            long mode = ToLong(a[0]);
            foreach (var path in Array.ConvertAll(a[1..], ToPath))
                Files("@ apply2files - " + path, () =>
                {
                    if (!OperatingSystem.IsWindows())
                        File.SetUnixFileMode(path, (UnixFileMode)(mode & 0xfff));
                });
            return (long)a.Length - 1;
        });
    }

    internal static RubyError IoError(string message) => Err((RClass)CObject.K["IOError"].O, message);

    /// <summary>How to open a file or a StringIO, from a mode such as "r+b:utf-8" and the options that say the same.</summary>
    /// <param name="Mode">The flags that the mode stands for, or null.</param>
    /// <param name="More">Those of the option flags.</param>
    /// <param name="External">The encoding in the file, or null.</param>
    /// <param name="Internal">The one that the program wants, or null.</param>
    /// <param name="Marked">Whether to skip a byte order mark.</param>
    /// <param name="Universal">Whether \r\n and \r become \n.</param>
    /// <param name="Conversion">The options for converting text, or null.</param>
    internal sealed record OpenMode(int? Mode, int More, REnc External, REnc Internal, bool Marked, bool Universal, bool Binary, RHash Conversion)
    {
        public int? Flags => Mode == null && More == 0 ? null : FlagsOr(0);

        public int FlagsOr(int usual) => (Mode ?? usual) | More;

        public static OpenMode Of(RHash options, Value mode)
        {
            Value Option(string name) => options != null && options.Try(RSymbol.Get(name), out var v) ? v : Nil;
            if (Option("mode") is { IsNil: false } other)
                mode = mode.IsNil ? other : throw Err(CArgumentError, "mode specified twice");
            // the two parts of "r+b:utf-8"
            string kind = null;
            var names = Nil;
            if (TryStr(mode)?.ToString() is { } whole)
            {
                int colon = whole.IndexOf(':');
                (kind, names) = colon < 0 ? (whole, Nil) : (whole[..colon], whole[(colon + 1)..]);
            }
            var (binary, plain) = (Option("binmode"), Option("textmode"));
            if (Truthy(binary) && Truthy(plain))
                throw Err(CArgumentError, "both textmode and binmode specified");
            foreach (var (given, name, letter) in new[] { (binary, "binmode", 'b'), (plain, "textmode", 't') })
                if (!given.IsNil && kind?.Contains(letter) == true)
                    throw Err(CArgumentError, $"{name} specified twice");
                else if (!given.IsNil && kind?.IndexOfAny(['b', 't']) >= 0)
                    throw Err(CArgumentError, "both textmode and binmode specified");
            var wanted = Option("internal_encoding");
            if (!names.IsNil && !wanted.IsNil)
                throw Err(CArgumentError, "encoding specified twice");
            var both = Option("encoding");
            var outer = Option("external_encoding");
            if (!both.IsNil && !(outer.IsNil && wanted.IsNil))
            {
                Warn($"Ignoring encoding parameter '{ToS(both)}': {(outer.IsNil ? "internal" : "external")}_encoding is used");
                both = Nil;
            }
            if (outer.IsNil)
                outer = both;
            if (!outer.IsNil)
                names = names.IsNil ? outer : throw Err(CArgumentError, "encoding specified twice");
            REnc external = null,
                inner = null;
            bool marked = false;
            if (names.O is RString text)
                (external, inner, marked) = EncodingNames(text);
            else if (!names.IsNil)
                external = ToEnc(names);
            if (!wanted.IsNil)
                inner = TryStr(wanted)?.ToString() == "-" ? external ?? DefaultExternal : ToEnc(wanted);
            bool isBinary = Truthy(binary) || kind?.Contains('b') == true;
            CheckNewlineOptions(options, isBinary);
            int? flags =
                mode.IsNil ? null
                : kind != null ? ModeFlags(kind)
                : (int)ToLong(mode);
            return new(
                flags,
                Option("flags") is { IsNil: false } more ? (int)ToLong(more) : 0,
                external ?? (isBinary && inner == null ? REnc.Binary : null),
                inner,
                marked,
                Truthy(plain) || kind?.Contains('t') == true
                    || Truthy(Option("universal_newline")) || Option("newline").O == RSymbol.Get("universal"),
                isBinary,
                ConversionOf(options)
            );
        }

        /// <summary>Raises if the options for line ends make no sense.</summary>
        public static void CheckNewlineOptions(RHash options, bool binary)
        {
            if (options == null)
                return;
            bool some = false;
            foreach (var name in new[] { "universal_newline", "crlf_newline", "cr_newline", "lf_newline" })
                some |= options.Try(RSymbol.Get(name), out var on) && Truthy(on);
            if (options.Try(RSymbol.Get("newline"), out var newline) && !newline.IsNil)
            {
                some = true;
                if (newline.O is not RSymbol { Name: "universal" or "crlf" or "cr" or "lf" })
                    throw Err(
                        CArgumentError,
                        "unexpected value for newline option" + (newline.O is RSymbol wrong ? ": " + wrong.Name : "")
                    );
            }
            if (some && binary)
                throw Err(CArgumentError, "newline decorator with binary mode");
        }

        static readonly string[] conversions = ["invalid", "undef", "replace", "xml", "newline", "crlf_newline", "cr_newline", "lf_newline"];

        static RString CopyOf(RString s) => new(s.Sp.ToArray()) { Enc = s.Enc };

        static RHash ConversionOf(RHash options)
        {
            RHash some = null;
            foreach (var name in conversions)
                if (options != null && options.Try(RSymbol.Get(name), out var v) && !v.IsNil)
                    // converted here, because no Ruby code may run during a conversion
                    (some ??= new()).Set(RSymbol.Get(name), name == "replace" ? CopyOf(ToStr(v)) : v);
            return some;
        }

        /// <summary>The parts of "bom|external:internal". The second one is null if there is none or it is the same.</summary>
        public static (REnc External, REnc Internal, bool Marked) EncodingNames(RString names)
        {
            CheckEncodingName(names);
            var parts = names.ToString().Split(':', 2);
            bool marked = parts[0].StartsWith("bom|", StringComparison.OrdinalIgnoreCase);
            var external = ToEnc(marked ? parts[0][4..] : parts[0]);
            return (external, parts.Length < 2 ? null : parts[1] == "-" ? external : ToEnc(parts[1]), marked);
        }

        /// <summary>What "r+" and the like mean.</summary>
        static int ModeFlags(string kind)
        {
            int flags = kind.Length == 0 ? -1 : kind[0] switch
            {
                'r' => 0,
                'w' => WriteOnly | Create | Truncate,
                'a' => WriteOnly | Create | Append,
                _ => -1,
            };
            foreach (var x in kind.Skip(1))
                if (x == '+' && flags >= 0)
                    flags = flags & ~WriteOnly | ReadWrite;
                else if (x == 'x' && kind[0] == 'w')
                    flags |= Exclusive;
                else if (x is not ('b' or 't'))
                    flags = -1;
            return flags < 0 ? throw Err(CArgumentError, $"invalid access mode {kind}") : flags;
        }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    static extern int UnixOpen(string path, int flags, int mode);

    /// <summary>After a failure to get a descriptor: closes files that nobody uses any more. False if that cannot help.</summary>
    static bool FreeDescriptors(int error, ref bool collected)
    {
        if (collected || error is not (23 or 24)) // ENFILE, EMFILE
            return false;
        collected = true;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        return true;
    }

    static Stream OpenFile(string path, int flags, int mode)
    {
        var detail = "@ rb_sysopen - " + path;
        bool writes = (flags & (WriteOnly | ReadWrite)) != 0;
        if (writes && Directory.Exists(path))
            throw SystemError(21, detail); // EISDIR
        var access =
            (flags & ReadWrite) != 0 ? FileAccess.ReadWrite
            : writes ? FileAccess.Write
            : FileAccess.Read;
        if (OperatingSystem.IsLinux())
        {
            // .NET cannot open a file for appending so that several writers do not overwrite each other
            const int closeOnExec = 0x80000,
                interrupted = 4;
            int file;
            bool collected = false;
            while (true)
            {
                file = UnixOpen(path, flags | closeOnExec, mode);
                // also after a success: the first call loads an assembly, which fails when there are no descriptors left
                int error = Marshal.GetLastPInvokeError();
                if (file >= 0)
                    break;
                if (error != interrupted && !FreeDescriptors(error, ref collected))
                    throw SystemError(error, detail);
            }
            return new UnixStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(file, true), access);
        }
        var how = new FileStreamOptions
        {
            Access = access,
            Share = FileShare.ReadWrite | FileShare.Delete,
            BufferSize = 0,
            Mode =
                !writes ? FileMode.Open
                : (flags & (Create | Exclusive)) == (Create | Exclusive) ? FileMode.CreateNew
                : (flags & Create) != 0 ? (flags & Truncate) != 0 ? FileMode.Create : FileMode.OpenOrCreate
                : (flags & Truncate) != 0 ? FileMode.Truncate
                : FileMode.Open,
        };
        if (!OperatingSystem.IsWindows() && writes && (flags & Create) != 0)
            how.UnixCreateMode = (UnixFileMode)(mode & 0xfff);
        return Files(detail, () => new FileStream(path, how));
    }

    internal static int Seek(long position) =>
        position is >= 0 and <= int.MaxValue ? (int)position : throw SystemError(22, ""); // EINVAL

    static bool Exists(string path) => StatusOf(path).Error == 0;

    // kinds of files, as in st_mode
    const int Folder = 0x4000,
        RegularFile = 0x8000,
        Link = 0xA000,
        OtherFile = 0;

    /// <summary>The start of Linux's struct statx, which is the same on every processor.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    struct UnixStatus
    {
        [FieldOffset(28)]
        public ushort Mode;

        [FieldOffset(40)]
        public long Size;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    static extern int UnixStat(int directory, string path, int flags, uint wanted, out UnixStatus status);

    /// <summary>What there is under a name. .NET cannot tell a device from a file, nor why there is nothing.</summary>
    /// <param name="follow">Whether to look at what a symbolic link points to.</param>
    /// <returns>The error number or 0, the kind and the size.</returns>
    static (int Error, int Kind, long Size) StatusOf(string path, bool follow = true)
    {
        if (OperatingSystem.IsLinux())
            return UnixStat(-100, path, follow ? 0 : 0x100, 0x201, out var status) == 0
                ? (0, status.Mode & 0xF000, status.Size)
                : (Marshal.GetLastPInvokeError(), 0, 0);
        if (path == "")
            return (2, 0, 0); // ENOENT
        var file = new FileInfo(path);
        if (file.LinkTarget != null && !follow)
            return (0, Link, 0);
        return file.Exists ? (0, path.StartsWith("/dev/") ? OtherFile : RegularFile, file.Length)
            : Directory.Exists(path) ? (0, Folder, 0)
            : (2, 0, 0);
    }

    [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
    static extern int UnixRename(string from, string to);

    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    static extern int UnixAccess(string path, int mode);

    static bool MayAccess(string path, int mode) =>
        OperatingSystem.IsWindows()
            ? Exists(path) && (mode != 2 || (File.GetAttributes(path) & FileAttributes.ReadOnly) == 0)
            : UnixAccess(path, mode) == 0;

    static string JoinPaths(ReadOnlySpan<Value> parts)
    {
        var path = new System.Text.StringBuilder();
        bool first = true;
        foreach (var part in parts)
        {
            var text = part.O is RArray a
                ? Guarded(a, a, 100, null, () => JoinPaths(a.Now)) ?? throw Err(CArgumentError, "recursive array")
                : ToPath(part, "string");
            if (first)
                path.Append(text);
            else if (text.StartsWith('/'))
            {
                while (path.Length > 0 && path[^1] == '/')
                    path.Length--;
                path.Append(text);
            }
            else if (path.Length > 0 && path[^1] == '/')
                path.Append(text);
            else
                path.Append('/').Append(text);
            first = false;
        }
        return path.ToString();
    }

    static readonly char[] separators = OperatingSystem.IsWindows() ? ['/', '\\'] : ['/'];

    static bool IsDrive(string name) => OperatingSystem.IsWindows() && name is [_, ':'];

    static string BaseName(string path, string suffix)
    {
        var name = path.TrimEnd(separators);
        if (name == "")
            return path == "" ? "" : "/";
        name = name[(name.LastIndexOfAny(separators) + 1)..];
        if (suffix == ".*")
            return name[..^ExtName(name).Length];
        return suffix is { Length: > 0 } && name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal)
            ? name[..^suffix.Length]
            : name;
    }

    static string DirName(string path)
    {
        var name = path.TrimEnd(separators);
        if (name == "")
            return path == "" ? "." : "/";
        if (IsDrive(name))
            return name.Length < path.Length ? name + "/" : name + ".";
        int slash = name.LastIndexOfAny(separators);
        if (slash < 0)
            return ".";
        name = name[..slash].TrimEnd(separators);
        // several slashes at the start count as one
        return IsDrive(name) ? name + "/" : name == "" ? "/" : name[0] == '/' ? "/" + name.TrimStart('/') : name;
    }

    static string ExtName(string path)
    {
        var name = path.TrimEnd(separators);
        name = name[(name.LastIndexOfAny(separators) + 1)..].TrimStart('.');
        int dot = name.LastIndexOf('.');
        return dot < 0 ? "" : dot == name.Length - 1 ? "." : name[dot..];
    }
}
