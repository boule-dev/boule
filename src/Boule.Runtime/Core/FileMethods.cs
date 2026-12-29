using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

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
        ReadWrite = 2;
    internal static readonly int Create = PerSystem(0x40, 0x200, 0x100),
        Exclusive = PerSystem(0x80, 0x800, 0x400),
        Truncate = PerSystem(0x200, 0x400, 0x200),
        Append = PerSystem(0x400, 8, 8),
        NonBlocking = PerSystem(0x800, 4, 0x800),
        NoControllingTerminal = PerSystem(0x100, 0x20000, 0);

    /// <summary>A number that is another one on each system.</summary>
    internal static int PerSystem(int linux, int mac, int windows) =>
        OperatingSystem.IsMacOS() ? mac
        : OperatingSystem.IsWindows() ? windows
        : linux;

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
        if (OperatingSystem.IsLinux())
            (io.K["SEEK_DATA"], io.K["SEEK_HOLE"]) = (3L, 4L);
        else if (OperatingSystem.IsMacOS())
            (io.K["SEEK_DATA"], io.K["SEEK_HOLE"]) = (4L, 3L);
        foreach (
            var (n, v) in new[]
            {
                ("FNM_NOESCAPE", NoEscape),
                ("FNM_PATHNAME", PathName),
                ("FNM_DOTMATCH", DotMatch),
                ("FNM_CASEFOLD", CaseFold),
                ("FNM_EXTGLOB", ExtGlob),
                ("FNM_SYSCASE", OperatingSystem.IsWindows() ? CaseFold : 0),
                ("FNM_SHORTNAME", 0),
                ("RDONLY", 0),
                ("WRONLY", WriteOnly),
                ("RDWR", ReadWrite),
                ("CREAT", Create),
                ("EXCL", Exclusive),
                ("TRUNC", Truncate),
                ("APPEND", Append),
                ("NONBLOCK", PerSystem(NonBlocking, NonBlocking, 1)),
                ("NOCTTY", NoControllingTerminal),
                ("BINARY", PerSystem(0, 0, 0x8000)),
                ("SHARE_DELETE", 0),
                ("LOCK_SH", LockShared),
                ("LOCK_EX", LockExclusive),
                ("LOCK_NB", LockNoWait),
                ("LOCK_UN", Unlock),
            }
        )
            constants.K[n] = (long)v;
        if (OperatingSystem.IsLinux())
        {
            // these go to open(2) as they are; three depend on the processor
            bool arm = RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm;
            constants.K["SYNC"] = constants.K["RSYNC"] = 0x101000L;
            constants.K["DSYNC"] = 0x1000L;
            constants.K["NOATIME"] = 0x40000L;
            constants.K["NOFOLLOW"] = arm ? 0x8000L : 0x20000L;
            constants.K["DIRECT"] = arm ? 0x10000L : 0x4000L;
            constants.K["TMPFILE"] = arm ? 0x404000L : 0x410000L;
        }
        else if (OperatingSystem.IsMacOS())
        {
            constants.K["SYNC"] = 0x80L;
            constants.K["DSYNC"] = 0x400000L;
            constants.K["NOFOLLOW"] = 0x100L;
        }
        constants.K["NULL"] = Frozen(new RString(OperatingSystem.IsWindows() ? "NUL" : "/dev/null"));
        file.K["SEPARATOR"] = file.K["Separator"] = Frozen(new RString("/"));
        file.K["ALT_SEPARATOR"] = OperatingSystem.IsWindows() ? new RString("\\") { Frozen = true } : Nil;
        file.K["PATH_SEPARATOR"] = Frozen(new RString(Path.PathSeparator.ToString()));

        var f = Sing(file);
        DN(f, "join", (s, b, a) => JoinPaths(a));
        DA(f, "basename", 1, 2, (s, b, a) =>
        {
            var suffix = a.Length > 1 ? ToStr(a[1]) : null;
            if (suffix != null)
                PathArgument(suffix, "string");
            var path = PathArgument(a[0]);
            if (suffix != null && REnc.Compatible(path, suffix) == null)
                suffix = null;
            return FromParts(BaseName(ToParts(path), suffix == null ? null : ToParts(suffix)), path.Enc);
        });
        DA(f, "dirname", 1, 2, (s, b, a) =>
        {
            long level = a.Length > 1 ? ToLong(a[1]) : 1;
            if (level < 0)
                throw Err(CArgumentError, $"negative level: {level}");
            var name = PathArgument(a[0]);
            var path = ToParts(name);
            for (; level > 0; level--)
            {
                var up = DirName(path);
                if (up == path)
                    break;
                path = up;
            }
            return FromParts(path, name.Enc);
        });
        DA(f, "extname", 1, 1, (s, b, a) =>
        {
            var path = PathArgument(a[0]);
            var name = ExtName(ToParts(path));
            return FromParts(name, name == "" ? REnc.Binary : path.Enc);
        });
        DA(f, "split", 1, 1, (s, b, a) =>
        {
            var name = PathArgument(a[0]);
            var path = ToParts(name);
            return new RArray([FromParts(DirName(path), name.Enc), FromParts(BaseName(path, null), name.Enc)]);
        });
        DA(f, "path", 1, 1, (s, b, a) =>
        {
            var path = PathArgument(a[0]);
            return Frozen(new RString(path.Sp.ToArray()) { Enc = path.Enc });
        });
        DA(f, "expand_path", 1, 2, (s, b, a) => FullPath(a, true));
        DA(f, "absolute_path", 1, 2, (s, b, a) => FullPath(a, false));
        DA(f, "absolute_path?", 1, 1, (s, b, a) => ToPath(a[0]) is var path && (OperatingSystem.IsWindows() ? Path.IsPathFullyQualified(path) : Path.IsPathRooted(path)));
        DA(f, "realpath", 1, 2, (s, b, a) =>
        {
            var name = ToPath(a[0], out var given);
            var from = a.Length > 1 && !a[1].IsNil ? ToPath(a[1]) : null;
            var (path, error, at) = name == "" ? (null, 2, null) : FollowLinks(name, from, false); // ENOENT
            if (error != 0)
                throw SystemError(error, error == 20 ? "@ realpath_rec - " + at : $"@ rb_check_realpath_internal - {(from == null || Path.IsPathRooted(name) ? "" : from + "/")}{name}");
            var real = PathIn(path, given);
            // outside Windows this one has the encoding even if that cannot write the path
            return !OperatingSystem.IsWindows() && real.Enc != given && RawText.ToRuby(path, given) is { Valid: true } forced ? forced
                : !OperatingSystem.IsWindows() && !real.Valid ? RawText.ToRuby(path, REnc.Binary)
                : real;
        });
        DA(f, "realdirpath", 1, 2, (s, b, a) =>
        {
            var name = ToPath(a[0], out var given);
            var (path, error, at) = FollowLinks(name, a.Length > 1 && !a[1].IsNil ? ToPath(a[1]) : null, true);
            return error == 0 ? PathIn(path, given) : throw SystemError(error, "@ realpath_rec - " + at);
        });
        DA(f, "fnmatch", 2, 3, (s, b, a) =>
        {
            var (pattern, path) = (NoNull(ToStr(a[0])), PathArgument(a[1]));
            int flags = a.Length > 2 ? (int)ToLong(a[2]) : 0;
            bool braces = (flags & ExtGlob) != 0;
            if ((braces ? pattern.Enc : REnc.Compatible(pattern, path)) is not { } encoding)
                return false;
            var name = Glob.Characters(path.Sp, encoding);
            var text = Glob.Characters(pattern.Sp, encoding);
            return braces ? Glob.Braces(text, (flags & NoEscape) == 0).Any(p => Glob.Matches(p, name, flags)) : Glob.Matches(text, name, flags);
        });
        Also(f, "fnmatch", "fnmatch?");

        DefineFileStatus(file, constants);

        DN(f, "delete", (s, b, a) =>
        {
            foreach (var path in Array.ConvertAll(a, ToPath))
            {
                var detail = "@ apply2files - " + path;
                var status = FileStatus.Of(path, false);
                if (status.Error != 0)
                    throw SystemError(status.Error, detail);
                if (status.Kind == FileStatus.Folder)
                    throw SystemError(21, detail); // EISDIR
                PackedFiles.Protect(path, detail);
                if (OperatingSystem.IsWindows())
                    Files(detail, () => DeleteOnWindows(path));
                else if (UnixFiles.unlink(path) != 0)
                    throw SystemError(Marshal.GetLastPInvokeError(), detail);
            }
            return (long)a.Length;
        });
        Also(f, "delete", "unlink");
        DA(f, "truncate", 2, 2, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            long length = ToOffset(a[1]);
            var detail = "@ rb_file_s_truncate - " + path;
            if (length < 0)
                throw SystemError(22, detail); // EINVAL
            PackedFiles.Protect(path, detail);
            if (!OperatingSystem.IsWindows())
                return UnixFiles.truncate(path, length) == 0 ? 0L : throw SystemError(Marshal.GetLastPInvokeError(), detail);
            using var file = OpenFile(path, WriteOnly, 0);
            Files(detail, () => file.SetLength(length));
            return 0L;
        });
        DA(f, "rename", 2, 2, (s, b, a) =>
        {
            var (from, to) = (ToPath(a[0]), ToPath(a[1]));
            var detail = $"@ rb_file_s_rename - ({from}, {to})";
            PackedFiles.Protect(from, detail);
            PackedFiles.Protect(to, detail);
            if (!OperatingSystem.IsWindows())
                // .NET's methods do not replace an empty directory, and copy to another file system
                return UnixRename(from, to) == 0 ? 0L : throw SystemError(Marshal.GetLastPInvokeError(), detail);
            const uint replace = 1, // MOVEFILE_REPLACE_EXISTING
                copy = 2; // MOVEFILE_COPY_ALLOWED: to another drive
            return MoveFileExW(NameForWindows(from), NameForWindows(to), replace | copy) != 0 ? 0L : throw SystemError(new System.ComponentModel.Win32Exception(), detail);
        });
        DA(f, "symlink", 2, 2, (s, b, a) =>
        {
            var (to, link) = (ToPath(a[0]), ToPath(a[1]));
            var detail = FileStatus.Of(link, false).Error == 0 ? "@ syserr_fail2_in - " + link : $"@ rb_file_s_symlink - ({to}, {link})";
            if (!OperatingSystem.IsWindows())
                return NativeFile.symlink(to, link) == 0 ? 0L : throw SystemError(Marshal.GetLastPInvokeError(), detail);
            Files(
                detail,
                () =>
                {
                    // Windows has two kinds of links
                    if (Directory.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(link)) ?? "", to)))
                        Directory.CreateSymbolicLink(link, to);
                    else
                        File.CreateSymbolicLink(link, to);
                }
            );
            return 0L;
        });
        DA(f, "readlink", 1, 1, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            var status = FileStatus.Of(path, false);
            return status.Kind == FileStatus.Link && LinkTarget(path) is { } target
                ? RawText.ToRuby(target, FileNameEncoding)
                : throw SystemError(status.Error == 0 ? 22 : status.Error, "@ rb_readlink - " + path); // EINVAL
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
    /// <param name="Text">Whether text mode was asked for, or there are options but no mode, which is the same for CRuby on Windows.</param>
    /// <param name="Chosen">The line ends that the options want, or null.</param>
    internal sealed record OpenMode(int? Mode, int More, REnc External, REnc Internal, bool Marked, bool Universal, bool Binary, RHash Conversion, bool Text, LineEnds? Chosen)
    {
        /// <summary>For Windows: which line ends a file opened this way has. As rb_io_extract_modeenc.</summary>
        public LineEnds Ends(bool reads, bool writes, bool converts)
        {
            if (Binary)
                return LineEnds.Same;
            var ends =
                (!reads ? 0 : Text ? LineEnds.Universal : LineEnds.Returns)
                | (writes ? LineEnds.Returns : 0);
            return EndsAfter(ends, converts);
        }

        /// <param name="converts">Whether what is read gets another encoding.</param>
        public LineEnds EndsAfter(LineEnds ends, bool converts) =>
            Chosen ?? (converts && (ends & LineEnds.Returns) != 0 ? ends | LineEnds.Universal : ends);

        static LineEnds? ChosenEnds(RHash options)
        {
            if (options == null)
                return null;
            if (options.Try(RSymbol.Get("newline"), out var one) && one.O is RSymbol name)
                return name.Name switch
                {
                    "universal" => LineEnds.Universal,
                    "crlf" => LineEnds.Returns,
                    _ => LineEnds.Other,
                };
            LineEnds? ends = null;
            foreach (var (option, stands) in new[]
            {
                ("universal_newline", LineEnds.Universal), ("crlf_newline", LineEnds.Returns), ("cr_newline", LineEnds.Other), ("lf_newline", LineEnds.Other),
            })
                if (options.Try(RSymbol.Get(option), out var on) && !on.IsNil)
                    ends = (ends ?? 0) | (Truthy(on) ? stands : 0);
            return ends;
        }

        public int? Flags => Mode == null && More == 0 ? null : FlagsOr(0);

        public int FlagsOr(int usual) => (Mode ?? usual) | More;

        public static OpenMode Of(RHash options, Value mode)
        {
            Value Option(string name) => options != null && options.Try(RSymbol.Get(name), out var v) ? v : Nil;
            bool twice = !mode.IsNil && !Option("mode").IsNil;
            if (mode.IsNil)
                mode = Option("mode");
            // the two parts of "r+b:utf-8"
            string kind = null;
            var names = Nil;
            if (TryStr(mode)?.ToString() is { } whole)
            {
                int colon = whole.IndexOf(':');
                (kind, names) = colon < 0 ? (whole, Nil) : (whole[..colon], whole[(colon + 1)..]);
            }
            int? flags =
                mode.IsNil ? null
                : kind != null ? ModeFlags(kind)
                : (int)ToLong(mode.O is null || Responds(mode, "to_int") ? mode : ToStr(mode));
            if (twice)
                throw Err(CArgumentError, "mode specified twice");
            var (binary, plain) = (Option("binmode"), Option("textmode"));
            foreach (var (given, name, letter) in new[] { (plain, "textmode", 't'), (binary, "binmode", 'b') })
                if (!given.IsNil && kind?.Contains(letter) == true)
                    throw Err(CArgumentError, $"{name} specified twice");
                else if (!given.IsNil && kind?.IndexOfAny(['b', 't']) >= 0)
                    throw Err(CArgumentError, "both textmode and binmode specified");
            if (!binary.IsNil && Truthy(plain))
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
            if (!outer.IsNil && Option("external_encoding").IsNil == false)
                external = ToEnc(outer);
            else if (names.O is RString text)
                (external, inner, marked) = EncodingNames(text);
            else if (!names.IsNil)
                external = ToEnc(names);
            if (!wanted.IsNil)
                inner = TryStr(wanted)?.ToString() == "-" ? external ?? DefaultExternal : ToEnc(wanted);
            int more = Option("flags") is { IsNil: false } others ? (int)ToLong(others) : 0;
            const int binaryFlag = 0x8000;
            bool isBinary = Truthy(binary) || kind?.Contains('b') == true
                || OperatingSystem.IsWindows() && ((flags ?? 0) & binaryFlag | more & binaryFlag) != 0;
            CheckNewlineOptions(options, isBinary);
            bool isText = Truthy(plain) || kind?.Contains('t') == true;
            return new(
                flags,
                more,
                external ?? (isBinary && names.IsNil && inner == null ? REnc.Binary : null),
                inner,
                marked,
                ChosenEnds(options) is { } chosen ? (chosen & LineEnds.Universal) != 0 : isText,
                isBinary,
                ConversionOf(options),
                isText || options != null && flags == null && more == 0,
                ChosenEnds(options)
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

        internal static readonly string[] Conversions = ["invalid", "undef", "replace", "xml", "newline", "crlf_newline", "cr_newline", "lf_newline"];

        static RString CopyOf(RString s) => new(s.Sp.ToArray()) { Enc = s.Enc };

        static RHash ConversionOf(RHash options)
        {
            RHash some = null;
            foreach (var name in Conversions)
                if (options != null && options.Try(RSymbol.Get(name), out var v) && !v.IsNil && !IsForWindows(name, v))
                    // converted here, because no Ruby code may run during a conversion
                    (some ??= new()).Set(RSymbol.Get(name), name == "replace" ? CopyOf(ToStr(v)) : v);
            return some;
        }

        /// <summary>IoFile itself writes the line ends of Windows there.</summary>
        static bool IsForWindows(string option, Value v) => OperatingSystem.IsWindows() && (option == "crlf_newline" || v.O is RSymbol { Name: "crlf" });

        /// <summary>The parts of "bom|external:internal". The second one is null if there is none or it is the same.</summary>
        public static (REnc External, REnc Internal, bool Marked) EncodingNames(RString names)
        {
            CheckEncodingName(names);
            var text = names.ToString();
            if (text.Contains('\0'))
                throw Err(CArgumentError, "string contains null byte");
            int colon = text.LastIndexOf(':');
            var (outer, inner) = colon < 0 ? (text, null) : (text[..colon], text[(colon + 1)..]);
            bool marked = outer.StartsWith("bom|", StringComparison.OrdinalIgnoreCase);
            if (marked)
            {
                outer = outer[4..];
                if (!outer.StartsWith("utf-", StringComparison.OrdinalIgnoreCase))
                {
                    Warn($"BOM with non-UTF encoding {outer} is nonsense");
                    marked = false;
                }
            }
            var external = KnownEncoding(outer);
            return (external, inner == null ? null : inner == "-" ? external ?? DefaultExternal : KnownEncoding(inner), marked);
        }

        /// <summary>The encoding with that name. As in CRuby, a name that nobody knows is no error here: null.</summary>
        public static REnc KnownEncoding(string name)
        {
            var found = REnc.Find(name);
            if (found == null && !name.Equals("internal", StringComparison.OrdinalIgnoreCase))
                Warn($"Unsupported encoding {name} ignored");
            return found;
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
                else if (x is not ('b' or 't') || kind.Contains('b') && kind.Contains('t'))
                    flags = -1;
            return flags < 0 ? throw Err(CArgumentError, $"invalid access mode {kind}") : flags;
        }
    }

    /// <summary>After a failure to get a descriptor: closes files that nobody uses any more. False if that cannot help.</summary>
    internal static bool FreeDescriptors(int error, ref bool collected)
    {
        if (collected || error is not (23 or 24)) // ENFILE, EMFILE
            return false;
        collected = true;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        return true;
    }

    /// <summary>Whether opening this waits for somebody who opens the other end of a pipe, and there are threads that could interrupt it.</summary>
    static bool MayWait(string path, int flags) =>
        SlowCall.Useful && (flags & (ReadWrite | NonBlocking)) == 0 && FileStatus.Of(path).Kind == FileStatus.Pipe;

    /// <summary>Opens a file so that child processes do not inherit it.</summary>
    internal static Descriptor OpenDescriptorOf(string path, int flags, int mode, string detail)
    {
        const int notFound = 2, // ENOENT
            interrupted = 4;
        if ((flags & Create) != 0 && PackedFiles.Hides(path))
            return PackedFiles.Open(path, flags, detail);
        int file;
        bool collected = false;
        while (true)
        {
            int Open() => SystemCalls.Open(path, flags, mode);
            (file, int error) = MayWait(path, flags)
                ? SlowCall.Run(Open, opened => new Descriptor(opened, true).Dispose())
                // also after a success: the first call loads an assembly, which fails when there are no descriptors left
                : (Open(), Marshal.GetLastPInvokeError());
            if (file >= 0)
                break;
            if (error == notFound && PackedFiles.Open(path, flags, detail) is { } packed)
                return packed;
            if (error != interrupted && !FreeDescriptors(error, ref collected))
                throw SystemError(error, detail);
        }
        return new(file, true);
    }

    static UnixStream OpenFile(string path, int flags, int mode)
    {
        var detail = "@ rb_sysopen - " + path;
        bool writes = (flags & (WriteOnly | ReadWrite)) != 0;
        var access =
            (flags & ReadWrite) != 0 ? FileAccess.ReadWrite
            : writes ? FileAccess.Write
            : FileAccess.Read;
        // .NET cannot open a file for appending so that several writers do not overwrite each other
        return new UnixStream(OpenDescriptorOf(path, flags, mode, detail), access);
    }

    internal static int Seek(long position) =>
        position is >= 0 and <= int.MaxValue ? (int)position : throw SystemError(22, ""); // EINVAL

    static bool Exists(string path) => FileStatus.Of(path).Error == 0;

    /// <summary>For a file, an empty directory or a link. As in CRuby, a file that is read-only goes as well.</summary>
    static void DeleteOnWindows(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReadOnly))
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        try
        {
            if (attributes.HasFlag(FileAttributes.Directory))
                Directory.Delete(path);
            else
                File.Delete(path);
        }
        catch
        {
            if (attributes.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(path, attributes);
            throw;
        }
    }

    [DllImport("kernel32", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int MoveFileExW(string from, string to, uint flags);

    [LibraryImport("libc", EntryPoint = "rename", SetLastError = true)]
    private static partial int UnixRename([MarshalUsing(typeof(RawText))] string from, [MarshalUsing(typeof(RawText))] string to);

    static RString JoinPaths(ReadOnlySpan<Value> parts)
    {
        RString path = null;
        foreach (var part in parts)
        {
            var next = part.O is RArray a
                ? Guarded(a, a, 100, null, () => JoinPaths(a.Now)) ?? throw Err(CArgumentError, "recursive array")
                : PathArgument(part, "string");
            if (path == null)
            {
                path = new RString(next.Sp.ToArray()) { Enc = next.Enc };
                continue;
            }
            var encoding = REnc.Need(path, next);
            if (encoding == REnc.Ascii && path.Enc != REnc.Ascii)
                encoding = path.Enc;
            ReadOnlySpan<byte> before = path.Sp,
                after = next.Sp;
            if (after.Length > 0 && Separators.Has(after[0]))
                while (EndsPart(before, path.Enc))
                    before = before[..^1];
            bool separate = !(after.Length > 0 && Separators.Has(after[0])) && !EndsPart(before, path.Enc);
            path = new RString([.. before, .. separate ? "/"u8 : default, .. after]) { Enc = encoding };
        }
        return path ?? new RString([]) { Enc = REnc.Binary };
    }

    static bool EndsPart(ReadOnlySpan<byte> path, REnc encoding) =>
        path.Length > 0 && Separators.Has(path[^1]) && (path[^1] == '/' || encoding.CharacterStart(path, path.Length - 1) == path.Length - 1);

    /// <summary>
    /// A path to take apart, in the form of <see cref="RawText"/>. In encodings such as Windows-31J the second byte of a character can be a \,
    /// which separates nothing. It becomes <see cref="NoSeparator"/>.
    /// </summary>
    static string ToParts(RString path)
    {
        var bytes = path.Sp;
        if (!OperatingSystem.IsWindows() || path.Ascii || path.Enc.MaxLength == 1 || path.Enc == REnc.Utf8 || !bytes.Contains((byte)'\\'))
            return RawText.Of(path);
        var text = new System.Text.StringBuilder();
        int done = 0;
        for (int i = 0; i < bytes.Length; i++)
            if (bytes[i] == '\\' && path.Enc.CharacterStart(bytes, i) != i)
            {
                text.Append(RawText.Of(bytes[done..i])).Append(NoSeparator);
                done = i + 1;
            }
        return text.Append(RawText.Of(bytes[done..])).ToString();
    }

    /// <summary>A part of such a path.</summary>
    static RString FromParts(string path, REnc encoding)
    {
        if (!path.Contains(NoSeparator))
            return RawText.ToRuby(path, encoding);
        var parts = Array.ConvertAll(path.Split(NoSeparator), RawText.Bytes);
        return new RString(parts.Skip(1).Aggregate(parts[0], (all, part) => [.. all, (byte)'\\', .. part])) { Enc = encoding };
    }

    const char NoSeparator = '\uDC5C'; // no text from RawText has it

    static char[] separators => Separators.All;

    /// <summary>A class of its own, because the first fields of RT need these before its later ones are there.</summary>
    static class Separators
    {
        internal static readonly char[] All = OperatingSystem.IsWindows() ? ['/', '\\'] : ['/'];

        internal static bool Has(byte b) => b == '/' || b == '\\' && OperatingSystem.IsWindows();
    }

    static bool IsDrive(string name) => OperatingSystem.IsWindows() && name is [_, ':'];

    static string BaseName(string path, string suffix)
    {
        if (path.Length > 1 && IsDrive(path[..2]))
            path = path[2..];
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

    /// <summary>The length of //server/share at the start of a path of Windows, or 0.</summary>
    static int ShareLength(string path)
    {
        if (!OperatingSystem.IsWindows() || path.Length < 3 || !separators.Contains(path[0]) || !separators.Contains(path[1]) || separators.Contains(path[2]))
            return 0;
        int share = path.IndexOfAny(separators, 2) + 1;
        return share > 0 && path.IndexOfAny(separators, share) is > 0 and var end ? end : path.Length;
    }

    static string DirName(string path)
    {
        if (ShareLength(path) is > 0 and var share)
        {
            var inside = path[share..].TrimEnd(separators);
            return path[..share] + inside[..Math.Max(0, inside.LastIndexOfAny(separators))].TrimEnd(separators);
        }
        if (path.Length > 2 && IsDrive(path[..2]) && path.IndexOfAny(separators) < 0)
            return path[..2] + ".";
        var name = path.TrimEnd(separators);
        if (name == "")
            return path == "" ? "." : "/";
        if (IsDrive(name))
            return name.Length < path.Length ? path[..3] : name + ".";
        int slash = name.LastIndexOfAny(separators);
        if (slash < 0)
            return ".";
        name = name[..slash].TrimEnd(separators);
        // several slashes at the start count as one
        return IsDrive(name) ? path[..3] : name == "" ? "/" : name[0] == '/' ? "/" + name.TrimStart('/') : name;
    }

    static string ExtName(string path)
    {
        var name = path.TrimEnd(separators);
        name = name[(name.LastIndexOfAny(separators) + 1)..].TrimStart('.');
        int dot = name.LastIndexOf('.');
        return dot < 0 ? "" : dot == name.Length - 1 ? "." : name[dot..];
    }
}
