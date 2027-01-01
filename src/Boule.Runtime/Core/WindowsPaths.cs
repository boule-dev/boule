using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// Paths of Windows. File.basename, dirname and extname are step by step as in CRuby's file.c: with drives, //server/share, dots and spaces at
/// the end of a name, which Windows takes away, and file:stream. They get paths from RT.ToParts.
/// </summary>
static class WindowsPaths
{
    // .NET's own methods replace short names such as RUNNER~1 by long ones, and CRuby does not

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern int SetCurrentDirectoryW(string path);

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    static extern int GetCurrentDirectoryW(int room, [Out] char[] path);

    /// <returns>Whether it worked. If not, the last error of the system says why.</returns>
    public static bool GoTo(string path) => SetCurrentDirectoryW(path) != 0;

    public static string CurrentDirectory()
    {
        var path = new char[260];
        int length;
        while ((length = GetCurrentDirectoryW(path.Length, path)) > path.Length)
            path = new char[length];
        return new string(path, 0, length).Replace('\\', '/');
    }

    /// <summary>The home directory, from the variables that CRuby looks at.</summary>
    public static string Home(Func<string, string> variable)
    {
        var home =
            variable("HOME") is { Length: > 0 } own ? own
            : variable("USERPROFILE") is { Length: > 0 } profile ? profile
            : variable("HOMEDRIVE") is { Length: > 0 } drive && variable("HOMEPATH") is { Length: > 0 } path ? drive + path
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Replace('\\', '/');
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    static extern int GetFullPathNameW(string path, int room, [Out] char[] full, nint name);

    static bool IsShare(string path) => SeparatorAt(path, 0) && SeparatorAt(path, 1);

    /// <summary>File.expand_path and File.absolute_path, step by step as in CRuby's win32/file.c, where Windows does most of it.</summary>
    /// <param name="from">What a relative path starts from, by default the current directory.</param>
    /// <param name="home">Whether ~ at the start stands for a home directory.</param>
    public static string FullPath(string path, string from, bool home)
    {
        from ??= "";
        var (start, name, drive, fromDrive) = ("", path, "", "");
        // ~ becomes the start, and what is left of the path has no separator in front
        bool IsHome(ref string rest)
        {
            if (!home || !rest.StartsWith('~'))
                return false;
            if (rest.Length > 1 && !Separates(rest[1]))
                throw RT.Err(RT.CArgumentError, "can't find user " + rest[1..NextSeparator(rest, 1)]);
            start = Home(EnvironmentVariables.Get);
            if (!(IsShare(start) || HasDrive(start) && SeparatorAt(start, 2)))
                throw RT.Err(RT.CArgumentError, "non-absolute home");
            rest = rest[(SeparatorAt(rest, 1) ? 2 : 1)..];
            return true;
        }

        if (IsHome(ref name) || path.Length > 2 && path[1] == ':' && Separates(path[2]))
            from = "";
        else
        {
            if (path.Length > 1 && path[1] == ':')
                (drive, name) = (path[..2], path[2..]);
            bool rooted = SeparatorAt(name, 0);
            if (!IsHome(ref from))
                if (from.Length > 1 && from[1] == ':')
                {
                    fromDrive = from[..2];
                    if (rooted)
                        from = fromDrive;
                }
                else if (IsShare(from) && rooted)
                    // only //server/share stays
                    from = NextSeparator(from, 2) is var end && end < from.Length ? from[..NextSeparator(from, end + 1)] : from;
            if (drive != "" && fromDrive != "" && !drive.Equals(fromDrive, StringComparison.OrdinalIgnoreCase))
                (from, fromDrive) = ("", "");
            if (IsShare(path) || SeparatorAt(path, 0) && fromDrive == "" && !IsShare(from))
                from = "";
        }

        static string Joined(string before, string after) => before == "" || before[^1] is '/' or '\\' or ':' ? before + after : $"{before}\\{after}";
        var all = Joined((start != "" ? Joined(start, "") : fromDrive == "" ? drive : "") + from, name);
        if (name == "")
            all += ".";
        var room = new char[520];
        int length;
        while ((length = GetFullPathNameW(all, room.Length, room, 0)) > room.Length)
            room = new char[length];
        if (length > 1 && Separates(room[length - 1]) && room[length - 2] != ':' && !(length == 2 && Separates(room[0])))
            length--;
        if (length > 0 && room[length - 1] == '.')
            length--;
        return WithoutData(new string(room, 0, length)).Replace('\\', '/');
    }

    /// <summary>A name with ::$DATA is another one for the file itself.</summary>
    static string WithoutData(string path)
    {
        const string data = ":$DATA";
        if (path.Length <= data.Length || !path.EndsWith(data, StringComparison.OrdinalIgnoreCase))
            return path;
        var before = path[..^data.Length];
        return before[^1] == ':' ? before[..^1]
            : before.LastIndexOf(':') > before.LastIndexOfAny(['/', '\\']) ? before
            : path;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Found
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 11)]
        public uint[] Status; // attributes, three times, size and two reserved

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string Short;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    static extern nint FindFirstFileW(string path, out Found found);

    [DllImport("kernel32")]
    static extern bool FindClose(nint search);

    /// <summary>Gives the last part the name that it has on the disk, if it could be a short one such as RUNNER~1.</summary>
    public static string WithLongName(string path)
    {
        const int longest = 12,
            longestExtension = 3;
        int start = path.LastIndexOf('/') + 1;
        var name = path[start..];
        if (path.Length == 3 && HasDrive(path) || name.Length > longest || path.AsSpan().ContainsAny('*', '?')
            || name.LastIndexOf('.') is >= 0 and var dot && name.Length - dot - 1 > longestExtension
            || path.StartsWith("//") && path.AsSpan(2, Math.Max(0, start - 3)).IndexOf('/') < 0) // only //server/share
            return path;
        return NameOnDisk(path) is { } known ? path[..start] + known : path;
    }

    /// <summary>The name that the last part of a path has on the disk, or null if there is no such file. The path must not have * or ? in it.</summary>
    public static string NameOnDisk(string path)
    {
        nint search = FindFirstFileW(path, out var found);
        if (search == -1)
            return null;
        FindClose(search);
        return found.Name;
    }

    /// <summary>The number of the drive that a path is on, 0 for A.</summary>
    public static int DriveOf(string path) => (path != null && HasDrive(path) ? path : CurrentDirectory())[0] % 32 - 1;

    static bool Separates(char c) => c is '/' or '\\';

    /// <summary>What Windows takes away at the end of a name.</summary>
    static bool IsDropped(char c) => c is '.' or ' ';

    static bool HasDrive(string path) => path.Length > 1 && char.IsAsciiLetter(path[0]) && path[1] == ':';

    static bool SeparatorAt(string path, int at) => at < path.Length && Separates(path[at]);

    static int SkipSeparators(string path, int at)
    {
        while (SeparatorAt(path, at))
            at++;
        return at;
    }

    static int NextSeparator(string path, int at)
    {
        while (at < path.Length && !Separates(path[at]))
            at++;
        return at;
    }

    /// <summary>Where the path goes on after its drive or //server/share.</summary>
    static int AfterPrefix(string path, int start = 0)
    {
        if (SeparatorAt(path, start) && SeparatorAt(path, start + 1))
        {
            int at = NextSeparator(path, SkipSeparators(path, start));
            return at + 1 < path.Length && !Separates(path[at + 1]) ? NextSeparator(path, at + 1) : at;
        }
        return start == 0 && HasDrive(path) ? 2 : start;
    }

    /// <summary>Where the last separators start that have something after them, or -1.</summary>
    static int LastSeparator(string path, int from)
    {
        int last = -1;
        for (int at = from; at < path.Length; at++)
            if (Separates(path[at]))
            {
                int first = at;
                at = SkipSeparators(path, at);
                if (at < path.Length)
                    last = first;
            }
        return last;
    }

    /// <summary>The end of a name without what Windows takes away, separators, and the name of a stream.</summary>
    static int EndOfName(string path, int at)
    {
        while (at < path.Length && path[at] == '.')
            at++;
        while (at < path.Length && path[at] != ':')
        {
            int last = at;
            if (IsDropped(path[at]))
            {
                while (at < path.Length && IsDropped(path[at]))
                    at++;
                if (at >= path.Length || path[at] == ':')
                    return last;
            }
            else if (Separates(path[at]))
            {
                at = SkipSeparators(path, at);
                if (at >= path.Length)
                    return last;
                if (path[at] == ':')
                    at++;
            }
            else
                at++;
        }
        return at;
    }

    public static string BaseName(string path, string suffix)
    {
        if (path == "")
            return "";
        int root = AfterPrefix(path),
            start = SkipSeparators(path, root);
        if (start == path.Length)
            return start > root ? path[(start - 1)..]
                : path[root - 1] == ':' ? ""
                : "/";
        if (LastSeparator(path, start) is >= 0 and var last)
            start = SkipSeparators(path, last);
        var name = path[start..Math.Max(start, EndOfName(path, start))];
        if (string.IsNullOrEmpty(suffix))
            return name;
        int kept;
        if (suffix == ".*")
        {
            int first = 0;
            while (first < name.Length && name[first] == '.')
                first++;
            kept = name.LastIndexOf('.') is var dot && dot >= first ? dot : name.Length;
        }
        else if (suffix.Length == 2 && suffix[1] == '*')
            kept = Math.Max(0, name.LastIndexOf(suffix[0]) is >= 0 and var other ? other : name.Length);
        else
            kept = name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? name.Length - suffix.Length : 0;
        return kept == 0 ? name : name[..kept];
    }

    /// <param name="levels">How many names to take away.</param>
    public static string DirName(string path, long levels)
    {
        int start = 0,
            root = SkipSeparators(path, HasDrive(path) ? 2 : 0);
        if (root > 1 && SeparatorAt(path, 0))
            root = AfterPrefix(path, start = root - 2);
        int end = path.Length;
        if (levels > (path.Length - root + 1) / 2)
            end = root;
        else if (levels > 0)
        {
            var starts = new Queue<int>();
            for (int at = root; at < path.Length; at++)
                if (Separates(path[at]))
                {
                    int first = at;
                    at = SkipSeparators(path, at);
                    if (at >= path.Length)
                        break;
                    starts.Enqueue(first);
                    if (starts.Count > levels)
                        starts.Dequeue();
                }
            end = starts.Count == levels ? starts.Peek() : root;
        }
        if (end == start)
            return ".";
        bool drive = start == 0 && HasDrive(path);
        if (drive && SeparatorAt(path, 2))
        {
            int top = SkipSeparators(path, 2);
            return path[..3] + path[top..Math.Max(top, end)];
        }
        return path[start..end] + (drive && root == 2 && end == 2 ? "." : "");
    }

    public static string ExtName(string path)
    {
        int at = LastSeparator(path, 0) is >= 0 and var last ? SkipSeparators(path, last) : 0,
            name = at,
            dot = -1;
        while (at < path.Length && path[at] == '.')
            at++;
        while (at < path.Length && path[at] != ':' && !Separates(path[at]))
            if (IsDropped(path[at]))
            {
                int first = at,
                    lastDot = at++;
                for (; at < path.Length && IsDropped(path[at]); at++)
                    if (path[at] == '.')
                        lastDot = at;
                if (at >= path.Length || path[at] == ':')
                {
                    at = first;
                    break;
                }
                if (path[first] == '.' || lastDot > first)
                    dot = lastDot;
            }
            else
                at++;
        return dot <= name ? "" : path[dot..at];
    }
}
