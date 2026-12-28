using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>An open directory. All its entries are read at once.</summary>
public sealed class DirObj(RClass c) : RObject(c)
{
    public string Path;
    public string[] Entries; // null when closed
    public int Position;
    public REnc Names; // the encoding of the names, or null
}

/// <summary>Dir and ENV, except for what takes a block, which is in prelude.rb.</summary>
public static partial class RT
{
    static void BootDir()
    {
        var dir = Cl("Dir", CObject);
        var d = Sing(dir);
        DA(dir, "initialize", 1, 2, (s, b, a) =>
        {
            var self = (DirObj)s.O;
            self.Names = NameEncoding(ref a);
            self.Path = ToPath(a[0]);
            self.Entries = EntriesOf(self.Path);
            self.Position = 0;
            return Nil;
        });
        DA(dir, "read", 0, 0, (s, b, a) =>
        {
            var self = OpenDir(s);
            return self.Position < self.Entries.Length ? EntryName(self.Entries[self.Position++], self.Names) : Nil;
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
            self.Entries = EntriesOf(self.Path); // what was added since then shows
            self.Position = 0;
            return s;
        });
        DA(dir, "close", 0, 0, (s, b, a) =>
        {
            ((DirObj)s.O).Entries = null;
            return Nil;
        });
        DA(dir, "path", 0, 0, (s, b, a) => ((DirObj)s.O).Path is { } path ? new RString(path) : Nil);
        DA(dir, "inspect", 0, 0, (s, b, a) =>
            V(((DirObj)s.O).Path is { } path ? $"#<{ClassOf(s).Real().Name}:{path}>" : AnyS(s))
        );
        Also(dir, "pos", "tell");
        Also(dir, "path", "to_path");

        DA(d, "entries", 1, 2, (s, b, a) => List(a, true));
        DA(d, "children", 1, 2, (s, b, a) => List(a, false));
        DA(d, "exist?", 1, 1, (s, b, a) => Directory.Exists(ToPath(a[0])));
        DA(d, "empty?", 1, 1, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            if (!Exists(path))
                throw SystemError(2, "@ rb_dir_s_empty_p - " + path);
            return Directory.Exists(path) && EntriesOf(path).Length == 2;
        });
        DA(d, "pwd", 0, 0, (s, b, a) => new RString(WithSlashes(Files("@ rb_dir_getwd", Directory.GetCurrentDirectory))));
        DA(d, "home", 0, 1, (s, b, a) =>
            new RString(
                WithSlashes(
                    a.Length == 0 || a[0].IsNil
                        ? Environment.GetEnvironmentVariable("HOME") ?? HomeOf("")
                        : HomeOf(ToStr(a[0]).ToString())
                )
            )
        );
        DA(d, "mkdir", 1, 2, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            MakeDirectory(path, a.Length > 1 ? (int)ToMode(a[1]) : 511); // 0777
            return 0L;
        });
        DA(d, "rmdir", 1, 1, (s, b, a) =>
        {
            var path = ToPath(a[0]);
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
                        $"incompatible character encodings: {odd.Enc.Name} and UTF-8"
                    );
                var pattern = p.O is RString s0 ? s0.Settled : Responds(p, "to_path") ? ToStr(Send(p, "to_path")) : ToStr(p);
                if (pattern.Sp.Contains((byte)0))
                    throw Err(CArgumentError, "nul-separated glob pattern is deprecated");
                var e = pattern.Enc == REnc.Ascii ? REnc.Utf8 : pattern.Enc;
                foreach (var path in Glob.Find(ToPath(pattern), flags, from, Truthy(a[3])))
                    found.Add(OperatingSystem.IsLinux() ? new RString(path) { Enc = e } : PathIn(path, e));
            }
            return new RArray([.. found]);
        });
        DA(d, "__chdir", 2, 2, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            bool nested = Truthy(a[1]);
            lock (chdirLock)
            {
                if (chdirBlocks > 0)
                    if (chdirBy != Thread.CurrentThread)
                        throw Err(CRuntimeError, "conflicting chdir during another chdir block");
                    else if (!nested)
                        Warn("conflicting chdir during another chdir block");
                if (File.Exists(path))
                    throw SystemError(20, "@ chdir_path - " + path); // ENOTDIR
                Files("@ chdir_path - " + path, () => GoTo(path));
                if (nested)
                {
                    chdirBlocks++;
                    chdirBy = Thread.CurrentThread;
                }
            }
            return 0L;
        });
        DA(d, "__leave_chdir", 1, 1, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            lock (chdirLock)
            {
                chdirBlocks--;
                Files("@ chdir_restore - " + path, () => GoTo(path));
            }
            return Nil;
        });

        var prim = Sing((RClass)CObject.K["Primitive"].O);
        D1(prim, "env", (s, a) => Environment.GetEnvironmentVariable(EnvText(a, "name")) is { } v ? EnvValue(v) : Nil);
        DA(prim, "set_env", 2, 2, (s, b, a) =>
        {
            var name = EnvText(a[0], "name");
            var value = a[1].IsNil ? null : EnvText(a[1], "value");
            if (name == "" || name.Contains('='))
                return value == null ? Nil : throw SystemError(22, $"- setenv({name})"); // EINVAL
            Environment.SetEnvironmentVariable(name, value);
            AfterEnv?.Invoke(name, value);
            return a[1];
        });
        DA(prim, "env_names", 0, 0, (s, b, a) =>
        {
            // .NET has them in no particular order
            var names = Environment.GetEnvironmentVariables().Keys.Cast<string>().ToArray();
            Array.Sort(names, string.CompareOrdinal);
            return new RArray(Array.ConvertAll(names, n => (Value)EnvValue(n)));
        });
    }

    static readonly Lock chdirLock = new();
    static int chdirBlocks; // how many chdir { } are running
    static Thread chdirBy;

    /// <summary>The C library of extensions has a current directory of its own.</summary>
    internal static Action<string> AfterChdir;

    /// <summary>.NET has a copy of the environment, which C libraries of the system do not see. The value is null if the variable is gone.</summary>
    internal static Action<string, string> AfterEnv;

    static void GoTo(string path)
    {
        Directory.SetCurrentDirectory(path);
        AfterChdir?.Invoke(Directory.GetCurrentDirectory());
    }

    static string EnvText(Value v, string what)
    {
        var s = ToStr(v);
        if (!s.Enc.AsciiCompatible)
            throw Err(CArgumentError, $"bad environment variable {what}: ASCII incompatible encoding: {s.Enc.Name}");
        return s.Sp.Contains((byte)0)
            ? throw Err(CArgumentError, $"bad environment variable {what}: contains null byte")
            : s.ToString();
    }

    static RString EnvValue(string text) => Frozen(new RString(text));

    static DirObj OpenDir(Value v) =>
        (DirObj)v.O is { Entries: not null } open ? open : throw Err((RClass)CObject.K["IOError"].O, "closed directory");

    static REnc NameEncoding(ref Value[] a) =>
        Options(ref a) is { } o && o.Try(RSymbol.Get("encoding"), out var e) && !e.IsNil ? ToEnc(e) : null;

    static RString EntryName(string name, REnc encoding) =>
        encoding == null ? new RString(name) : new RString(name) { Enc = encoding };

    static RArray List(Value[] a, bool special)
    {
        var encoding = NameEncoding(ref a);
        if (a.Length == 0)
            throw ArgErr(0, 1);
        return new([.. EntriesOf(ToPath(a[0])).Skip(special ? 0 : 2).Select(n => (Value)EntryName(n, encoding))]);
    }

    /// <summary>The names in a directory, with . and .. first.</summary>
    static string[] EntriesOf(string path)
    {
        if (File.Exists(path))
            throw SystemError(20, "@ dir_initialize - " + path); // ENOTDIR
        return Files("@ dir_initialize - " + path, () =>
            (string[])[".", "..", .. Directory.EnumerateFileSystemEntries(path == "" ? throw new FileNotFoundException() : path).Select(Path.GetFileName)]
        );
    }

    [DllImport("libc", EntryPoint = "rmdir", SetLastError = true)]
    static extern int UnixRmdir(string path);

    [DllImport("libc", EntryPoint = "mkdir", SetLastError = true)]
    static extern int UnixMkdir(string path, int mode);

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
        }
        else if (UnixMkdir(path, mode) != 0)
            throw SystemError(Marshal.GetLastPInvokeError(), "@ dir_s_mkdir - " + path);
    }
}
