using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>File's class methods. There are no open files yet, only methods that take a name.</summary>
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
        Append = 0x400;

    static void BootFile()
    {
        var file = Cl("File", Cl("IO", CObject));
        var constants = new RClass("File::Constants", null, true);
        file.K["Constants"] = constants;
        var io = (RClass)CObject.K["IO"].O;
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
        DA(f, "write", 2, 4, (s, b, a) =>
        {
            var options = Options(ref a);
            var path = ToPath(a[0]);
            Value offset = a.Length > 2 ? a[2] : Nil;
            var mode = OpenMode.Of(options, Nil);
            var text = a[1].O as RString ?? new RString(ToS(a[1]));
            if (mode.External is { } enc && enc != REnc.Binary && text.Enc != enc && !(text.Ascii && enc.AsciiCompatible))
                text = Transcode(text, text.Enc, enc, null);
            int flags = mode.FlagsOr(WriteOnly | Create | (offset.IsNil ? Truncate : 0));
            using var file = OpenFile(path, flags, options);
            if (!file.CanWrite)
                throw IoError("not opened for writing");
            if (!offset.IsNil)
                file.Position = Seek(ToLong(offset));
            Files("@ fptr_finalize_flush - " + path, () =>
            {
                if ((flags & Append) == 0 || OperatingSystem.IsLinux())
                    file.Write(text.Sp); // to append, Linux finds the end itself, also if others write there
                else
                    lock (appending)
                    {
                        file.Seek(0, SeekOrigin.End);
                        file.Write(text.Sp);
                    }
            });
            return (long)text.L;
        });
        DA(f, "read", 1, 4, (s, b, a) =>
        {
            var options = Options(ref a);
            var path = ToPath(a[0]);
            long length = a.Length > 1 && !a[1].IsNil ? ToLong(a[1]) : long.MaxValue,
                offset = a.Length > 2 && !a[2].IsNil ? ToLong(a[2]) : 0;
            if (offset < 0)
                throw Err(CArgumentError, $"negative offset {offset} given");
            if (length < 0)
                throw Err(CArgumentError, $"negative length {length} given");
            var mode = OpenMode.Of(options, Nil);
            if (Directory.Exists(path))
                throw SystemError(21, "@ io_fread - " + path); // EISDIR
            if (length == long.MaxValue && offset == 0 && options == null)
                return new RString(Files("@ rb_sysopen - " + path, () => File.ReadAllBytes(path)));
            using var file = OpenFile(path, mode.FlagsOr(0), options);
            if (!file.CanRead)
                throw IoError("not opened for reading");
            if (offset > 0)
                file.Position = offset;
            else if (mode.Marked && file.CanSeek && !ReadUpTo(file, 3).AsSpan().SequenceEqual(ByteOrderMark))
                file.Position = 0;
            var bytes = Files("@ io_fread - " + path, () => ReadUpTo(file, length));
            if (length != long.MaxValue)
                return bytes.Length == 0 && length > 0 ? Nil : new RString(bytes) { Enc = REnc.Binary };
            return mode.Decode(bytes);
        });
    }

    static ReadOnlySpan<byte> ByteOrderMark => [0xEF, 0xBB, 0xBF];

    static byte[] ReadUpTo(Stream file, long length)
    {
        var all = new MemoryStream();
        var part = new byte[Math.Min(length, 81920)];
        while (length > 0 && file.Read(part, 0, (int)Math.Min(length, part.Length)) is > 0 and var n)
        {
            all.Write(part, 0, n);
            length -= n;
        }
        return all.ToArray();
    }

    internal static RubyError IoError(string message) => Err((RClass)CObject.K["IOError"].O, message);

    /// <summary>How to open a file or a StringIO, from a mode such as "r+b:utf-8" and the options that say the same.</summary>
    /// <param name="Mode">The flags that the mode stands for, or null.</param>
    /// <param name="More">Those of the option flags.</param>
    /// <param name="External">The encoding in the file, or null.</param>
    /// <param name="Internal">The one that the program wants, or null.</param>
    /// <param name="Marked">Whether to skip a byte order mark.</param>
    internal sealed record OpenMode(int? Mode, int More, REnc External, REnc Internal, bool Marked, bool Universal)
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
            foreach (var name in new[] { "external_encoding", "encoding" })
                if (Option(name) is { IsNil: false } given)
                    names = names.IsNil ? given : throw Err(CArgumentError, "encoding specified twice");
            bool marked = false;
            if (names.O is RString { } text)
            {
                var parts = text.ToString().Split(':', 2);
                if (parts.Length > 1 && parts[1] != "-")
                    wanted = parts[1];
                marked = parts[0].StartsWith("bom|", StringComparison.OrdinalIgnoreCase);
                names = marked ? parts[0][4..] : parts[0];
            }
            int? flags =
                mode.IsNil ? null
                : kind != null ? ModeFlags(kind)
                : (int)ToLong(mode);
            return new(
                flags,
                Option("flags") is { IsNil: false } more ? (int)ToLong(more) : 0,
                !names.IsNil ? ToEnc(names) : Truthy(binary) || kind?.Contains('b') == true ? REnc.Binary : null,
                wanted.IsNil ? null : ToEnc(wanted),
                marked,
                Truthy(plain) || kind?.Contains('t') == true
            );
        }

        /// <summary>What a program gets that reads a whole file.</summary>
        public RString Decode(byte[] bytes)
        {
            var text = new RString(bytes) { Enc = External ?? REnc.Utf8 };
            if (Internal != null && Internal != text.Enc && text.Enc != REnc.Binary)
                text = Transcode(text, text.Enc, Internal, null);
            if (Universal && text.Enc.AsciiCompatible)
            {
                var lines = new List<byte>(text.L);
                for (int i = 0; i < text.L; i++)
                    if (text.B[i] != '\r')
                        lines.Add(text.B[i]);
                    else if (i + 1 == text.L || text.B[i + 1] != '\n')
                        lines.Add((byte)'\n');
                text = new RString([.. lines]) { Enc = text.Enc };
            }
            return text;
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

    static readonly Lock appending = new();

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    static extern int UnixOpen(string path, int flags, int mode);

    static FileStream OpenFile(string path, int flags, RHash options)
    {
        int mode = options != null && options.Try(RSymbol.Get("perm"), out var given) && !given.IsNil ? (int)ToLong(given) : 0x1B6; // 0666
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
            while ((file = UnixOpen(path, flags | closeOnExec, mode)) < 0)
                if (Marshal.GetLastPInvokeError() is not interrupted and var error)
                    throw SystemError(error, detail);
            return new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(file, true), access, 0);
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
                ? Guarded(a, a, 100, null, () => JoinPaths(a.Sp)) ?? throw Err(CArgumentError, "recursive array")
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
