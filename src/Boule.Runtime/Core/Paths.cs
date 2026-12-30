using System.Text;

namespace Boule.Runtime;

/// <summary>File names, as Ruby understands them.</summary>
public static partial class RT
{
    /// <summary>A file name argument: a String, or whatever to_path or to_str makes one of.</summary>
    internal static string ToPath(Value v) => ToPath(v, out _);

    /// <param name="given">The encoding of the path that the program gave.</param>
    /// <param name="shown">Whether an error shows the path in that encoding, as when CRuby opens a file, and not as the system gets it.</param>
    /// <param name="convert">Not for a pattern of Dir.glob.</param>
    static string ToPath(Value v, out REnc given, bool shown = false, bool convert = true)
    {
        var s = PathArgument(v, convert: convert);
        given = s.Enc;
        // these systems have names in Unicode. On Linux they are only bytes
        if (!OperatingSystem.IsLinux() && !s.Ascii && s.Enc != REnc.Utf8 && s.Enc != REnc.Binary)
            s = Converted(s, REnc.Utf8);
        NoteEncoding(s);
        if (shown && s.Enc != given)
            (rareEncoding, rareInUnicode) = (given, true);
        return OperatingSystem.IsWindows() ? Encoding.UTF8.GetString(s.Sp) : RawText.Of(s);
    }

    /// <summary>The String that a file name argument stands for, to read it only.</summary>
    /// <param name="what">What it is in the error message.</param>
    /// <param name="convert">Not for what File.join and the suffix of File.basename get: they keep their encoding.</param>
    internal static RString PathArgument(Value v, string what = "path name", bool convert = true)
    {
        if (v.O is not RString && CallIfAnswers(v, "to_path") is { } path)
            v = path;
        var s = ToStr(v);
        // as in CRuby, only if there is a default_internal
        if (convert && DefaultInternal != null && !OperatingSystem.IsWindows() && s.Enc != FileNameEncoding && s.Enc != REnc.Binary && s.Enc != REnc.Ascii && !(s.Enc.AsciiCompatible && s.Ascii))
            s = Converted(s, FileNameEncoding);
        if (!s.Enc.AsciiCompatible)
            throw Err(EncErr("CompatibilityError"), $"path name must be ASCII-compatible ({s.Enc.Label}): {InspectStr(s)}");
        if (s.Sp.Contains((byte)0))
            throw Err(CArgumentError, $"{what} contains null byte");
        return s;
    }

    /// <summary>The String in another encoding, or as it is if that cannot write it.</summary>
    static RString Converted(RString s, REnc to)
    {
        if (to == REnc.Binary)
            return new RString(s.Sp.ToArray()) { Enc = to };
        try
        {
            return Transcode(s, s.Enc, to, null);
        }
        catch (RubyError e) when (!e.FromOutside)
        {
            return s;
        }
    }

    /// <summary>The encoding that the names of files are taken to have, on macOS as well, although they are in UTF-8 there.</summary>
    internal static REnc FileNameEncoding => OperatingSystem.IsWindows() ? REnc.Utf8 : DefaultExternal;

    /// <summary>The encoding of the last path if it is a rare one: then an error about it has it, too.</summary>
    [ThreadStatic]
    static REnc rareEncoding;

    /// <summary>Whether its path was converted for the system, so that an error has to convert it back.</summary>
    [ThreadStatic]
    static bool rareInUnicode;

    internal static void NoteEncoding(RString path)
    {
        var rare = path.Enc == REnc.Utf8 || path.Ascii ? null : path.Enc;
        if (rareEncoding != rare)
            rareEncoding = rare;
        rareInUnicode = false;
    }

    /// <summary>A path as the program gave it, from what ToPath made of it.</summary>
    static RString AsGiven(string path, REnc given) =>
        !OperatingSystem.IsLinux() && given != REnc.Utf8 && given != REnc.Binary && Converted(RawText.ToRuby(path, REnc.Utf8), given) is var s && s.Enc == given ? s
            : RawText.ToRuby(path, given);

    /// <summary>A name or value that the system gave, in default_internal if there is one that can write it.</summary>
    static RString FromSystem(string text, REnc encoding)
    {
        var s = new RString(text);
        bool ascii = s.Ascii;
        s.Enc = encoding == REnc.Ascii && !ascii ? REnc.Binary : encoding;
        if (DefaultInternal is not { } wanted || wanted == s.Enc || s.Enc == REnc.Binary)
            return s;
        if (!ascii || !s.Enc.AsciiCompatible)
            return wanted == REnc.Binary ? s : Converted(s, wanted);
        s.Enc = wanted;
        return s;
    }

    /// <summary>A path of the system for a program that gave one in another encoding. It stays as it is if that cannot write it.</summary>
    static RString PathIn(string path, REnc e) => PathIn(path, FileNameEncoding, e);

    static RString PathIn(string path, REnc from, REnc e)
    {
        var s = RawText.ToRuby(path, from);
        if (e == s.Enc)
            return s;
        if (!s.Ascii && e != REnc.Binary)
            return Converted(s, e);
        s.Enc = e;
        return s;
    }

    /// <summary>A path of the system as Ruby shows it.</summary>
    static string WithSlashes(string path) => OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;

    static string CurrentDirectory() => OperatingSystem.IsWindows() ? WindowsPaths.CurrentDirectory() : UnixFiles.CurrentDirectory();

    /// <summary>An absolute path without . and .. in it. Symbolic links stay.</summary>
    /// <param name="from">What a relative path starts from, by default the current directory.</param>
    internal static string Expand(string path, string from = null)
    {
        path = FullPath(path, from, true);
        return path.StartsWith("//") && !OperatingSystem.IsWindows() ? "/" + path.TrimStart('/') : path;
    }

    /// <summary>The same for File.expand_path, which leaves several slashes at the start.</summary>
    /// <param name="home">Whether ~ at the start stands for a home directory.</param>
    static string FullPath(string path, string from, bool home)
    {
        if (OperatingSystem.IsWindows())
            return WindowsPaths.FullPath(path, from, home);
        string start;
        int next = 0;
        if (home && path.StartsWith('~'))
        {
            next = path.IndexOf('/') is >= 0 and var end ? end : path.Length;
            start = HomeOf(path[1..next]);
        }
        else if (path.StartsWith('/'))
        {
            while (next < path.Length && path[next] == '/')
                next++;
            start = path[..next];
        }
        else
            start = from == null ? CurrentDirectory() : FullPath(from, null, home);
        return WithNames(start, path.AsSpan(next));
    }

    /// <summary>Goes on from an absolute path with the names in another one, of which . and .. are not names.</summary>
    static string WithNames(string start, ReadOnlySpan<char> names)
    {
        int length = start.Length + 1 + names.Length;
        var path = length <= 512 ? stackalloc char[length] : new char[length];
        start.CopyTo(path);
        int root = start.AsSpan().IndexOfAnyExcept('/') is >= 0 and var first ? first : start.Length,
            end = root + start.AsSpan(root).TrimEnd('/').Length;
        foreach (var range in names.Split('/'))
        {
            var name = names[range];
            if (name is "" or ".")
                continue;
            if (name is "..")
            {
                if (end == root)
                    continue;
                int last = path[root..end].LastIndexOf('/');
                if (last < 0)
                    root = end = 1; // CRuby leaves only one slash then
                else
                    end = root + path.Slice(root, last).TrimEnd('/').Length;
                continue;
            }
            if (end > root)
                path[end++] = '/';
            name.CopyTo(path[end..]);
            end += name.Length;
        }
        return end == start.Length && path[..end].SequenceEqual(start) ? start : path[..end].ToString();
    }

    /// <summary>File.expand_path and File.absolute_path.</summary>
    static RString FullPath(Value[] a, bool home)
    {
        var name = PathArgument(a[0]);
        var from = a.Length > 1 && !a[1].IsNil ? PathArgument(a[1]) : null;
        if (OperatingSystem.IsWindows())
        {
            var given = home && name.Ascii && name.Sp.StartsWith((byte)'~') ? REnc.Utf8 : from == null ? name.Enc : REnc.Need(name, from);
            return PathIn(WindowsPaths.WithLongName(FullPath(InUnicode(name), from == null ? null : InUnicode(from), home)), given);
        }
        return RawText.ToRuby(FullPath(RawText.Of(name), from == null ? null : RawText.Of(from), home), EncodingOf(name, from));

        // the current directory can have characters that the encoding of the argument does not have
        static string InUnicode(RString path) => RawText.Of(path.Ascii || path.Enc == REnc.Utf8 || path.Enc == REnc.Binary ? path : Converted(path, REnc.Utf8));

        // that of both parts of the result, which need to go together
        REnc EncodingOf(RString path, RString from)
        {
            bool atHome = home && path.Sp.StartsWith((byte)'~');
            if (path.Sp.StartsWith((byte)'/') || path.Enc == FileNameEncoding && (from == null || from.Enc == path.Enc))
                return path.Enc;
            var start =
                atHome ? RawText.ToRuby(FullPath("~", null, true), FileNameEncoding)
                : from == null ? RawText.ToRuby(CurrentDirectory(), FileNameEncoding)
                : new RString(from.Sp.ToArray()) { Enc = EncodingOf(from, null) };
            if (atHome && path.Enc != start.Enc && !path.Ascii)
                throw Err(EncErr("CompatibilityError"), $"incompatible character encodings: {path.Enc.Label} and {start.Enc.Label}");
            var both = REnc.Need(atHome || from != null ? start : path, atHome || from != null ? path : start);
            return atHome ? start.Enc
                : both != REnc.Ascii ? both
                : path.Enc == REnc.Ascii ? start.Enc
                : path.Enc;
        }
    }

    /// <summary>The home directory of a user, or of the one running the program if the name is empty.</summary>
    static string HomeOf(string user)
    {
        if (user == "")
        {
            var home = OperatingSystem.IsWindows() ? WindowsPaths.Home(EnvironmentVariables.Get)
                : EnvironmentVariables.Get("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.IsPathRooted(home) ? home : throw Err(CArgumentError, "non-absolute home");
        }
        if (OperatingSystem.IsWindows())
        {
            if (user.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase) && EnvironmentVariables.Get("HOME") is { } own)
                return own;
        }
        else if (OperatingSystem.IsMacOS())
        {
            const int home = 5;
            if (Users.Find(new RString(user), false).O is RArray found)
                return found.ToArray()[home].O.ToString();
        }
        else if (File.Exists("/etc/passwd"))
            foreach (var line in File.ReadLines("/etc/passwd"))
                if (line.Split(':') is { Length: > 5 } entry && entry[0] == user)
                    return entry[5];
        var e = Err(CArgumentError, "");
        IvPut(e.Exc, "@__msg", new RString($"user {user} doesn't exist"));
        throw e;
    }

    /// <summary>The path with all symbolic links resolved. What does not exist stays as it is.</summary>
    internal static string RealPath(string path)
    {
        var real = Expand(path);
        if (OperatingSystem.IsWindows() && NameOnDisk(real) is { } known)
            return known;
        return WithoutLinks(real);
    }

    /// <summary>
    /// The same, but on Windows short names such as RUNNER~1, and upper and lower case, stay as they were given. File.realpath, __dir__ and absolute_path do that in
    /// CRuby, and the gem debug compares them.
    /// </summary>
    static string RealPathAsGiven(string path) => WithoutLinks(Expand(path));

    /// <summary>An absolute path with all symbolic links in it resolved.</summary>
    static string WithoutLinks(string real)
    {
        for (int links = 0; links < 40; links++)
        {
            int end = 0;
            string next = null;
            while (next == null && end < real.Length)
            {
                end = real.IndexOf('/', end + 1) is > 0 and var slash ? slash : real.Length;
                if (LinkTarget(real[..end]) is { } target)
                    next = Expand(target, Path.GetDirectoryName(real[..end])) + real[end..];
            }
            if (next == null)
                break;
            real = next;
        }
        return real;
    }

    /// <summary>What a symbolic link points to, or null if it is not one.</summary>
    static string LinkTarget(string path) => OperatingSystem.IsWindows() ? new FileInfo(path).LinkTarget : UnixFiles.LinkTarget(path);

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
            if (FileStatus.Of(path).Error == SystemCalls.TooManyLinks)
                return (null, SystemCalls.TooManyLinks, path);
            return Exists(path) || lastMayMiss && Directory.Exists(Path.GetDirectoryName(path)) ? (WithoutLinks(path), 0, null) : (null, notFound, path);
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

        foreach (var start in new[] { path, from, CurrentDirectory() })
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
                Add(LinkTarget(next));
        }
        return (real == "" ? "/" : real, 0, null);
    }
}
