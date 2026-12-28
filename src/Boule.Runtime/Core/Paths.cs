using System.Text;

namespace Boule.Runtime;

/// <summary>File names, as Ruby understands them.</summary>
public static partial class RT
{
    /// <summary>A file name argument: a String, or whatever to_path or to_str makes one of.</summary>
    internal static string ToPath(Value v) => ToPath(v, "path name");

    /// <param name="what">What it is in the error message.</param>
    static string ToPath(Value v, string what) => ToPath(v, what, out _);

    /// <param name="given">The encoding of the path that the program gave.</param>
    static string ToPath(Value v, string what, out REnc given)
    {
        if (v.O is not RString && CallIfAnswers(v, "to_path") is { } path)
            v = path;
        var s = ToStr(v);
        if (!s.Enc.AsciiCompatible)
            throw Err(EncErr("CompatibilityError"), $"path name must be ASCII-compatible ({s.Enc.Label}): {InspectStr(s)}");
        if (s.Sp.Contains((byte)0))
            throw Err(CArgumentError, $"{what} contains null byte");
        given = s.Enc;
        // these systems have names in Unicode. On Linux they are only bytes
        if (!OperatingSystem.IsLinux() && !s.Ascii && s.Enc != REnc.Utf8 && s.Enc != REnc.Binary)
            try
            {
                s = Transcode(s, s.Enc, REnc.Utf8, null);
            }
            catch (RubyError) { } // CRuby takes the bytes as they are then
        return Encoding.UTF8.GetString(s.Sp);
    }

    /// <summary>A path of the system for a program that gave one in another encoding. It stays in UTF-8 if that cannot write it.</summary>
    static RString PathIn(string path, REnc e)
    {
        var s = new RString(path);
        if (e == REnc.Utf8)
            return s;
        if (!s.Ascii && e != REnc.Binary)
            try
            {
                return Transcode(s, REnc.Utf8, e, null);
            }
            catch (RubyError)
            {
                return s;
            }
        s.Enc = e;
        return s;
    }

    /// <summary>A path of the system as Ruby shows it.</summary>
    static string WithSlashes(string path) => OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;

    /// <summary>An absolute path without . and .. in it. Symbolic links stay.</summary>
    /// <param name="from">What a relative path starts from, by default the current directory.</param>
    internal static string Expand(string path, string from = null)
    {
        if (path.StartsWith('~'))
        {
            int end = path.IndexOfAny(separators);
            var user = end < 0 ? path[1..] : path[1..end];
            path = HomeOf(user) + (end < 0 ? "" : path[end..]);
        }
        else if (!Path.IsPathRooted(path))
            path = $"{(from == null ? Directory.GetCurrentDirectory() : Expand(from))}/{path}";
        if (OperatingSystem.IsWindows())
            return WithoutDots(path);
        path = Path.GetFullPath(path);
        return path.Length > 1 ? path.TrimEnd('/') is { Length: > 0 } trimmed ? trimmed : "/" : path;
    }

    /// <summary>
    /// An absolute path of Windows without . and .. in it. .NET's own GetFullPath gives devices such as NUL another name, and takes a dot away
    /// from the end of every directory. CRuby does so only for the last name.
    /// </summary>
    static string WithoutDots(string path)
    {
        var (root, rest) = ("", path);
        if (ShareLength(path) is > 0 and var share)
            (root, rest) = (WithSlashes(path[..share]), path[share..]);
        else if (path.Length > 1 && IsDrive(path[..2]))
        {
            (root, rest) = (path[..2], path[2..]);
            if (rest == "" || !separators.Contains(rest[0]))
                rest = Path.GetFullPath(root)[2..] + "/" + rest; // each drive has a current directory of its own
        }
        else
            root = WithSlashes(Path.GetPathRoot(Directory.GetCurrentDirectory())).TrimEnd('/');
        var names = new List<string>();
        foreach (var name in rest.Split(separators, StringSplitOptions.RemoveEmptyEntries))
            if (name != "..")
            {
                if (name != ".")
                    names.Add(name);
            }
            else if (names.Count > 0)
                names.RemoveAt(names.Count - 1);
        if (names.Count > 0)
            names[^1] = names[^1].TrimEnd(' ', '.');
        return names.Count > 0 || IsDrive(root) ? root + "/" + string.Join('/', names) : root;
    }

    /// <summary>The home directory of a user, or of the one running the program if the name is empty.</summary>
    static string HomeOf(string user)
    {
        if (user == "")
        {
            var home = Environment.GetEnvironmentVariable("HOME");
            if (string.IsNullOrEmpty(home))
                home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (home == "")
                throw Err(CArgumentError, "couldn't find HOME environment -- expanding '~'");
            return Path.IsPathRooted(home) ? home : throw Err(CArgumentError, "non-absolute home");
        }
        if (OperatingSystem.IsMacOS())
        {
            const int home = 5;
            if (Users.Find(new RString(user), false).O is RArray found)
                return found.ToArray()[home].O.ToString();
        }
        else if (File.Exists("/etc/passwd"))
            foreach (var line in File.ReadLines("/etc/passwd"))
                if (line.Split(':') is { Length: > 5 } entry && entry[0] == user)
                    return entry[5];
        throw Err(CArgumentError, $"user {user} doesn't exist");
    }

    /// <summary>The path with all symbolic links resolved. What does not exist stays as it is.</summary>
    internal static string RealPath(string path)
    {
        var real = Expand(path);
        if (OperatingSystem.IsWindows() && NameOnDisk(real) is { } known)
            return known;
        for (int links = 0; links < 40; links++)
        {
            int end = 0;
            string next = null;
            while (next == null && end < real.Length)
            {
                end = real.IndexOf('/', end + 1) is > 0 and var slash ? slash : real.Length;
                if (new FileInfo(real[..end]).LinkTarget is { } target)
                    next = Expand(target, Path.GetDirectoryName(real[..end])) + real[end..];
            }
            if (next == null)
                break;
            real = next;
        }
        return real;
    }

    [System.Runtime.InteropServices.DllImport("kernel32", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle file, [System.Runtime.InteropServices.Out] char[] path, int room, uint flags);

    /// <summary>
    /// What Windows itself calls a file: without links, and with upper and lower case as they are there, so that a file with two spellings is
    /// only required once. Null if it does not exist, or if the drive is one of the network, whose names are other ones.
    /// </summary>
    static string NameOnDisk(string path)
    {
        const string prefix = @"\\?\";
        using var file = FileStatus.OpenToLook(path);
        if (file.IsInvalid)
            return null;
        var name = new char[1024];
        int length = GetFinalPathNameByHandleW(file, name, name.Length, 0);
        if (length > name.Length)
            length = GetFinalPathNameByHandleW(file, name = new char[length], length, 0);
        var found = new string(name, 0, length);
        return found.StartsWith(prefix, StringComparison.Ordinal) && found.Length > prefix.Length + 2 && IsDrive(found.Substring(prefix.Length, 2))
            ? found[prefix.Length..].Replace('\\', '/')
            : null;
    }

    /// <summary>The path without symbolic links, . and .., found step by step as the system does it, so a .. after a link leaves its target.</summary>
    /// <param name="from">What a relative path starts from, by default the current directory.</param>
    /// <param name="lastMayMiss">Whether the last part does not have to exist.</param>
    /// <returns>The path, or an error number and where it happened.</returns>
    static (string Path, int Error, string At) FollowLinks(string path, string from, bool lastMayMiss)
    {
        const int notFound = 2, // ENOENT
            tooManyLinks = 40;
        if (OperatingSystem.IsWindows())
        {
            path = Expand(path, from);
            return Exists(path) || lastMayMiss && Directory.Exists(Path.GetDirectoryName(path)) ? (RealPath(path), 0, null) : (null, notFound, path);
        }
        lastMayMiss &= !path.EndsWith('/') && !path.EndsWith("/."); // what comes before that has to be a directory
        var left = new Stack<string>();
        var real = "";
        void Add(string more)
        {
            if (more.StartsWith('/'))
                real = "";
            foreach (var part in more.Split('/').Reverse())
                if (part is not ("" or "."))
                    left.Push(part);
        }

        foreach (var start in new[] { path, from, Directory.GetCurrentDirectory() })
            if (start != null)
            {
                Add(start); // on top of what follows it
                if (start.StartsWith('/'))
                    break;
            }
        for (int links = 0; left.TryPop(out var part); )
        {
            if (part == "..")
            {
                real = real[..Math.Max(0, real.LastIndexOf('/'))];
                continue;
            }
            var next = $"{real}/{part}";
            var status = FileStatus.Of(next, false);
            if (status.Error == notFound && lastMayMiss && left.Count == 0)
                return (next, 0, null);
            if (status.Error != 0)
                return (null, status.Error, next);
            if (status.Kind != FileStatus.Link)
                real = next;
            else if (++links > tooManyLinks)
                return (null, SystemCalls.TooManyLinks, next);
            else
                Add(new FileInfo(next).LinkTarget);
        }
        return (real == "" ? "/" : real, 0, null);
    }
}
