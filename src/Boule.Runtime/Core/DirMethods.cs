using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Boule.Runtime;

/// <summary>An open directory. All its entries are read at once, when the first one is wanted.</summary>
public sealed class DirObj(RClass c) : RObject(c)
{
    internal Descriptor File; // null on Windows, and if the directory is only in a DLL
    internal bool IsOpen;
    internal string Path; // null if it was opened by number
    internal REnc PathEncoding;
    internal IReadOnlyList<string> Packed = []; // what is only in a DLL
    internal string[] Entries; // null before that
    internal bool Again; // whether it was read before
    internal int Position;
    internal REnc Names; // the encoding of the names, or null
}

/// <summary>Dir and ENV, except for what takes a block, which is in prelude.rb.</summary>
public static partial class RT
{
    static void BootDir()
    {
        var dir = Cl("Dir", CObject);
        var d = Sing(dir);
        DN(dir, "initialize", (s, b, a) =>
        {
            var self = (DirObj)s.O;
            var names = TakeEncoding(ref a);
            var path = ToPath(a[0], out var encoding, shown: true);
            CloseDir(self);
            self.Path = null;
            self.Packed = PackedFiles.NamesIn(path);
            if (OperatingSystem.IsWindows() || self.Packed.Count > 0 && !IsOnDisk(path))
                self.Entries = EntriesOf(path, DirInitialize + path);
            else
                self.File = UnixFiles.OpenDirectory(path, DirInitialize + path);
            (self.IsOpen, self.Path, self.PathEncoding, self.Names) = (true, path, encoding, names);
            return s;
        });
        DA(dir, "read", 0, 0, (s, b, a) =>
        {
            var self = OpenDir(s);
            var entries = EntriesOf(self);
            int at = Interlocked.Increment(ref self.Position) - 1;
            if (at < entries.Length)
                return FromSystem(entries[at], self.Names ?? FileNameEncoding);
            self.Position = entries.Length;
            return Nil;
        });
        DA(dir, "pos", 0, 0, (s, b, a) => (long)OpenDir(s).Position);
        DA(dir, "pos=", 1, 1, (s, b, a) =>
        {
            OpenDir(s).Position = (int)Math.Max(0, ToLong(a[0]));
            return a[0];
        });
        DA(dir, "seek", 1, 1, (s, b, a) =>
        {
            OpenDir(s).Position = (int)Math.Max(0, ToLong(a[0]));
            return s;
        });
        DA(dir, "rewind", 0, 0, (s, b, a) =>
        {
            var self = OpenDir(s);
            lock (self)
                (self.Entries, self.Position) = (null, 0); // what was added since then shows
            return s;
        });
        DA(dir, "close", 0, 0, (s, b, a) =>
        {
            CloseDir((DirObj)s.O);
            return Nil;
        });
        DA(dir, "path", 0, 0, (s, b, a) => (DirObj)s.O is { Path: { } path } self ? AsGiven(path, self.PathEncoding) : Nil);
        DA(dir, "inspect", 0, 0, (s, b, a) =>
            ((DirObj)s.O).Path is { } path ? new RString($"#<{ClassOf(s).Real().Name}:{path}>") : V(AnyS(s))
        );
        Also(dir, "pos", "tell");
        Also(dir, "path", "to_path");
        DA(dir, "fileno", 0, 0, (s, b, a) => OpenDir(s).File is { } file ? (long)file.Number : throw NotHere("fileno"));

        DA(d, "for_fd", 1, 1, (s, b, a) =>
        {
            if (OperatingSystem.IsWindows())
                throw NotHere("for_fd");
            int number = ToInt(a[0]);
            const int notDirectory = 20; // ENOTDIR
            using (var borrowed = new Descriptor(number, false))
                if (FileStatus.Of(borrowed) is { Kind: not FileStatus.Folder } other)
                    throw SystemError(other.Error == 0 ? notDirectory : other.Error, "- fdopendir");
            return new DirObj((RClass)s.O) { File = new Descriptor(number, true), IsOpen = true };
        });
        DA(d, "chroot", 1, 1, (s, b, a) =>
        {
            if (OperatingSystem.IsWindows())
                throw NotHere("chroot");
            var path = DirectoryArgument(a[0]);
            return UnixFiles.chroot(path) == 0 ? 0L : throw SystemError(Marshal.GetLastPInvokeError(), "@ dir_s_chroot - " + path);
        });
        DN(d, "entries", (s, b, a) => List(a, true));
        DN(d, "children", (s, b, a) => List(a, false));
        DA(d, "exist?", 1, 1, (s, b, a) => StatusOf(a[0]).Kind == FileStatus.Folder);
        DA(d, "empty?", 1, 1, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            var status = FileStatus.Of(path);
            const int notDirectory = 20; // ENOTDIR
            var detail = "@ rb_dir_s_empty_p - " + path;
            return status.Error is not (0 or notDirectory) ? throw SystemError(status.Error, detail)
                : status.Kind == FileStatus.Folder && EntriesOf(path, detail).All(IsSpecial);
        });
        DA(d, "pwd", 0, 0, (s, b, a) =>
        {
            var path = Files("@ rb_dir_getwd", CurrentDirectory);
            var e = FileNameEncoding == REnc.Ascii ? REnc.Binary : FileNameEncoding;
            return OperatingSystem.IsLinux() ? RawText.ToRuby(path, e) : PathIn(path, REnc.Utf8, e);
        });
        DA(d, "home", 0, 1, (s, b, a) =>
            RawText.ToRuby(
                WithSlashes(
                    a.Length > 0 && !a[0].IsNil && UserName(a[0]) is not "" and var user ? HomeOf(user)
                        : EnvironmentVariables.Get("HOME") ?? HomeOf("")
                ),
                FileNameEncoding
            )
        );
        DA(d, "mkdir", 1, 2, (s, b, a) =>
        {
            var path = DirectoryArgument(a[0]);
            MakeDirectory(path, a.Length > 1 ? (int)ToMode(a[1]) : 511); // 0777
            return 0L;
        });
        DA(d, "rmdir", 1, 1, (s, b, a) =>
        {
            var path = DirectoryArgument(a[0]);
            var status = FileStatus.Of(path, false);
            if (status.Kind != FileStatus.Folder)
                throw SystemError(status.Error == 0 ? 20 : status.Error, "@ dir_s_rmdir - " + path); // ENOTDIR
            if (OperatingSystem.IsWindows())
                Files("@ dir_s_rmdir - " + path, () => DeleteOnWindows(path));
            else if (UnixRmdir(path) != 0) // .NET would take "x/." for x
                throw SystemError(Marshal.GetLastPInvokeError(), "@ dir_s_rmdir - " + path);
            return 0L;
        });
        Also(d, "pwd", "getwd");
        Also(d, "rmdir", "delete", "unlink");

        DA(d, "__glob", 4, 4, (s, b, a) =>
        {
            int flags = (int)ToLong(a[1]);
            if (a[2].O is DirObj)
                OpenDir(a[2]);
            var from = a[2].IsNil ? null : ToPath(a[2]);
            if (from == "")
                from = null;
            if (a[3].O != TrueO && a[3].O != FalseO)
                throw Err(CArgumentError, $"expected true or false as sort: {Inspect(a[3])}");
            var found = new List<Value>();
            foreach (var p in ((RArray)a[0].O).ToArray())
            {
                if (p.O is RString { Enc.AsciiCompatible: false } odd)
                    throw Err(
                        (RClass)CEncoding.K["CompatibilityError"].O,
                        $"incompatible character encodings: {odd.Enc.Name} and US-ASCII"
                    );
                var pattern = p.O is RString s0 ? s0.Settled : PathArgument(p);
                if (pattern.Sp.Contains((byte)0))
                    throw Err(CArgumentError, "nul-separated glob pattern is deprecated");
                var e = pattern.Enc == REnc.Ascii ? FileNameEncoding : pattern.Enc;
                if (e == REnc.Ascii)
                    e = REnc.Binary;
                foreach (var path in Glob.Find(ToPath(pattern, out _, convert: false), OperatingSystem.IsLinux() ? e : REnc.Utf8, flags, from, Truthy(a[3])))
                    found.Add(OperatingSystem.IsLinux() ? FromSystem(path, e) : PathIn(path, REnc.Utf8, DefaultInternal ?? e));
            }
            return new RArray([.. found]);
        });
        DA(d, "__chdir", 2, 2, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            bool nested = Truthy(a[1]);
            ChangeDirectory(nested, () => GoTo(path, nested ? "@ dir_chdir0 - " + path : "@ chdir_path - " + path));
            return 0L;
        });
        DA(d, "__fchdir", 2, 2, (s, b, a) =>
        {
            if (OperatingSystem.IsWindows())
                throw NotHere("fchdir");
            int directory = ToInt(a[0]);
            ChangeDirectory(Truthy(a[1]), () => GoTo(directory));
            return 0L;
        });
        DA(d, "__leave_chdir", 1, 1, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            lock (chdirLock)
            {
                chdirBlocks--;
                GoTo(path, "@ dir_chdir0 - " + path);
            }
            return Nil;
        });
        DA(d, "__leave_fchdir", 1, 1, (s, b, a) =>
        {
            int directory = ToInt(a[0]);
            lock (chdirLock)
            {
                chdirBlocks--;
                GoTo(directory);
            }
            return Nil;
        });

        var prim = Sing(CPrimitive);
        D1(prim, "all_may_use", (s, a) => // for ENV, which CRuby's Ractors share though it changes
        {
            a.O.KnowShareable();
            return a;
        });
        D1(prim, "env", (s, a) => EnvironmentVariables.Get(EnvText(a, "name")) is { } v ? EnvValue(v) : Nil);
        DA(prim, "set_env", 2, 2, (s, b, a) =>
        {
            var name = EnvText(a[0], "name");
            var value = a[1].IsNil ? null : EnvText(a[1], "value");
            if (name == "" || name.Contains('='))
                return value == null ? Nil : throw SystemError(22, $"- {(OperatingSystem.IsWindows() ? "ruby_setenv" : "setenv")}({name})"); // EINVAL
            EnvironmentVariables.Set(name, value);
            AfterEnv?.Invoke(name, value);
            return a[1];
        });
        DA(prim, "env_names", 0, 0, (s, b, a) => new RArray(Array.ConvertAll(EnvironmentVariables.Names(), n => (Value)EnvValue(n))));
        D1(prim, "env_name_of", (s, a) =>
        {
            // only the bytes count
            var value = RawText.Of(ToStr(a));
            return EnvironmentVariables.Names().FirstOrDefault(n => EnvironmentVariables.Get(n) == value) is { } name ? EnvValue(name) : Nil;
        });
    }

    static readonly Lock chdirLock = new();
    static int chdirBlocks; // how many chdir { } are running
    static ThreadObj chdirBy;

    /// <summary>The C library of extensions has a current directory of its own.</summary>
    internal static Action<string> AfterChdir;

    /// <summary>.NET has a copy of the environment, which C libraries of the system do not see. The value is null if the variable is gone.</summary>
    internal static Action<string, string> AfterEnv;

    /// <param name="nested">Whether the change is for a block.</param>
    static void ChangeDirectory(bool nested, Action change)
    {
        lock (chdirLock)
        {
            if (chdirBlocks > 0)
                if (chdirBy != ThreadObj.Current)
                    throw Err(CRuntimeError, "conflicting chdir during another chdir block");
                else if (!nested)
                    Warn("conflicting chdir during another chdir block"); // where the other one is would cost a backtrace for each
            change();
            if (nested)
            {
                chdirBlocks++;
                chdirBy = ThreadObj.Current;
            }
        }
    }

    static void GoTo(string path, string detail)
    {
        if (OperatingSystem.IsWindows())
        {
            if (File.Exists(path))
                throw SystemError(20, detail); // ENOTDIR
            if (!WindowsPaths.GoTo(path))
                throw SystemError(new System.ComponentModel.Win32Exception(), detail);
        }
        else if (UnixFiles.chdir(path) != 0)
            throw SystemError(Marshal.GetLastPInvokeError(), detail);
        AfterChdir?.Invoke(CurrentDirectory());
    }

    static void GoTo(int directory)
    {
        if (UnixFiles.fchdir(directory) != 0)
            throw SystemError(Marshal.GetLastPInvokeError(), "- fchdir");
        AfterChdir?.Invoke(CurrentDirectory());
    }

    static string EnvText(Value v, string what)
    {
        var s = ToStr(v);
        if (!s.Enc.AsciiCompatible)
            throw Err(CArgumentError, $"bad environment variable {what}: ASCII incompatible encoding: {s.Enc.Name}");
        return s.Sp.Contains((byte)0)
            ? throw Err(CArgumentError, $"bad environment variable {what}: contains null byte")
            : RawText.Of(s);
    }

    static RString EnvValue(string text)
    {
        // a program that runs without a locale gets UTF-8, as default_external does. Windows has them in Unicode
        var encoding = OperatingSystem.IsWindows() || System.Text.Ascii.IsValid(text) || LocaleEncoding == REnc.Ascii ? REnc.Utf8 : LocaleEncoding;
        return Frozen(FromSystem(text, encoding));
    }

    static DirObj OpenDir(Value v) => (DirObj)v.O is { IsOpen: true } open ? open : throw IoError("closed directory");

    static void CloseDir(DirObj directory)
    {
        lock (directory)
        {
            var file = directory.File;
            (directory.IsOpen, directory.File, directory.Entries, directory.Position) = (false, null, null, 0);
            if (file == null)
                return;
            int number = file.Number;
            file.SetHandleAsInvalid();
            if (SystemCalls.Close(number) != 0)
                throw SystemError(Marshal.GetLastPInvokeError(), "- closedir");
        }
    }

    static string[] EntriesOf(DirObj directory)
    {
        lock (directory)
        {
            if (directory.Entries != null)
                return directory.Entries;
            if (!directory.IsOpen)
                throw IoError("closed directory");
            bool again = directory.Again;
            directory.Again = true;
            return directory.Entries =
                directory.File is { } file ? PackedFiles.AddTo(NamesOf(UnixFiles.Entries(file, again)), directory.Packed) : EntriesOf(directory.Path, DirInitialize + directory.Path);
        }
    }

    static string[] NamesOf(List<UnixFiles.Entry> entries) => [.. entries.Select(e => e.Name)];

    /// <summary>Takes the option encoding from the arguments, which leaves the path.</summary>
    static REnc TakeEncoding(ref Value[] a)
    {
        var options = Options(ref a);
        if (a.Length != 1)
            throw ArgErr(a.Length, 1);
        REnc encoding = null;
        foreach (var (key, value) in options?.Items() ?? [])
            if (key.O is not RSymbol { Name: "encoding" })
                throw Err(CArgumentError, "unknown keyword: " + Inspect(key));
            else if (!value.IsNil)
                encoding = ToEnc(value);
        return encoding;
    }

    static RArray List(Value[] a, bool special)
    {
        var encoding = TakeEncoding(ref a) ?? FileNameEncoding;
        var path = ToPath(a[0], out _, shown: true);
        return new([.. EntriesOf(path, DirInitialize + path).Where(n => special || !IsSpecial(n)).Select(n => (Value)FromSystem(n, encoding))]);
    }

    /// <summary>A path without the slashes at the end.</summary>
    static string DirectoryArgument(Value v) =>
        ToPath(v) is var path && path.TrimEnd(separators) is { Length: > 0 } trimmed && !IsDrive(trimmed) ? trimmed : path;

    static string UserName(Value v)
    {
        var name = ToStr(v);
        if (!name.Enc.AsciiCompatible)
            throw Err(EncErr("CompatibilityError"), "ASCII incompatible encoding: " + name.Enc.Label);
        return name.Sp.Contains((byte)0) ? throw Err(CArgumentError, "string contains null byte") : RawText.Of(name);
    }

    static bool IsSpecial(string name) => name is "." or "..";

    const string DirInitialize = "@ dir_initialize - ";

    /// <summary>The names in a directory, with . and ..</summary>
    static string[] EntriesOf(string path, string detail)
    {
        var packed = PackedFiles.NamesIn(path);
        return PackedFiles.AddTo(packed.Count > 0 && !IsOnDisk(path) ? [".", ".."] : EntriesOnDisk(path, detail), packed);
    }

    static bool IsOnDisk(string path) => FileStatus.OnDisk(path, true).Error == 0;

    static string[] EntriesOnDisk(string path, string detail)
    {
        if (!OperatingSystem.IsWindows())
        {
            using var directory = UnixFiles.OpenDirectory(path, detail);
            return NamesOf(UnixFiles.Entries(directory, false));
        }
        if (File.Exists(path) || PackedFiles.Find(path)?.Source != null)
            throw SystemError(20, detail); // ENOTDIR
        return Files(detail, () =>
            (string[])[".", "..", .. Directory.EnumerateFileSystemEntries(path == "" ? throw new FileNotFoundException() : path).Select(Path.GetFileName)]
        );
    }

    [LibraryImport("libc", EntryPoint = "rmdir", SetLastError = true)]
    private static partial int UnixRmdir([MarshalUsing(typeof(RawText))] string path);

    [LibraryImport("libc", EntryPoint = "mkdir", SetLastError = true)]
    private static partial int UnixMkdir([MarshalUsing(typeof(RawText))] string path, int mode);

    [DllImport("kernel32", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int CreateDirectoryW(string path, nint security);

    /// <summary>Without the prefix, some functions of Windows only take short names.</summary>
    static string NameForWindows(string path)
    {
        const int longest = 247; // MAX_PATH without a file name of the old kind
        return path == "" || Path.GetFullPath(path) is var full && (full.Length <= longest || full.StartsWith(@"\\")) ? path : @"\\?\" + full;
    }

    /// <summary>Unlike .NET's method, this fails if the directory exists: programs use it as a lock.</summary>
    static void MakeDirectory(string path, int mode)
    {
        if (OperatingSystem.IsWindows())
        {
            if (CreateDirectoryW(NameForWindows(path), 0) == 0)
                throw SystemError(new System.ComponentModel.Win32Exception(), "@ dir_s_mkdir - " + path);
            const int ownerWrites = 0x80; // 0200
            if ((mode & ownerWrites) == 0)
                File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        }
        else if (UnixMkdir(path, mode) != 0)
            throw SystemError(Marshal.GetLastPInvokeError(), "@ dir_s_mkdir - " + path);
    }
}
