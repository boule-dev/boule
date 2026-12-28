using System.IO.Enumeration;

namespace Boule.Runtime;

/// <summary>File name patterns: what File.fnmatch and Dir.glob have in common, and the search of the latter.</summary>
sealed class Glob
{
    /// <summary>A part of a pattern between two slashes.</summary>
    readonly record struct Part(string Text, bool Magic, bool Recursive);

    const string AnyDepth = "**/";

    readonly string from;
    readonly int flags;
    readonly bool sort;
    readonly List<string> found;
    Part[] parts;
    bool wantsDirectory; // the pattern ends in a slash

    Glob(string from, int flags, bool sort, List<string> found) =>
        (this.from, this.flags, this.sort, this.found) = (from, flags, sort, found);

    bool Escapes => (flags & 1) == 0;
    bool SeesHidden => (flags & 4) != 0;

    /// <summary>The files that match a pattern, with braces.</summary>
    /// <param name="from">The directory that relative patterns start from, or null for the current one.</param>
    public static List<string> Find(string pattern, int flags, string from, bool sort)
    {
        // CRuby ignores FNM_CASEFOLD here
        flags = OperatingSystem.IsWindows() ? flags | 8 : flags & ~8;
        var found = new List<string>();
        foreach (var p in Braces(pattern, (flags & 1) == 0))
            new Glob(from, flags, sort, found).Run(p);
        return found;
    }

    void Run(string pattern)
    {
        if (pattern == "")
        {
            if (from != null && IsDirectory(from))
                found.Add("");
            return;
        }
        bool absolute = pattern[0] == '/';
        var list = new List<Part>();
        var texts = (absolute ? pattern[1..] : pattern).Split('/');
        wantsDirectory = texts.Length > 1 && texts[^1] == "";
        for (int i = 0; i < texts.Length - (wantsDirectory ? 1 : 0); i++)
        {
            bool recursive = texts[i] == "**" && i < texts.Length - 1;
            if (recursive && list.Count > 0 && list[^1].Recursive)
                continue;
            list.Add(new(texts[i], IsMagic(texts[i]), recursive));
        }
        parts = [.. list];
        if (absolute && parts is [{ Text: "" }]) // "/"
            found.Add("/");
        else
            Search(absolute ? "/" : "", false, [0], absolute || from == null || IsDirectory(from), false);
    }

    /// <summary>Goes on in a directory, or with a file that may be the end of the search.</summary>
    /// <param name="at">The parts of the pattern that can come next. A recursive one stands for itself and the one after it.</param>
    /// <param name="deeper">Whether it was found by reading a directory. Then . in it would be the same file again.</param>
    void Search(string path, bool slash, List<int> at, bool isDirectory, bool deeper)
    {
        bool magic = false,
            recursive = false;
        var literal = new List<int>();
        foreach (var start in at)
        {
            int i = start;
            if (i < parts.Length && parts[i].Recursive)
            {
                recursive = true;
                i++;
            }
            if (i == parts.Length)
            {
                if (wantsDirectory)
                {
                    if ((path != "" || from != null) && isDirectory)
                        found.Add(path + "/");
                }
                else
                    found.Add(path);
            }
            else if (parts[i].Magic)
                magic = true;
            else
                literal.Add(i);
        }
        if (!isDirectory)
            return;
        var before = path + (slash ? "/" : "");
        if (magic || recursive)
        {
            foreach (var entry in Entries(before))
            {
                bool hidden = entry.Name[0] == '.';
                if (entry.Name == ".." || entry.Name == "." && (deeper || recursive && !SeesHidden))
                    continue;
                var next = new List<int>();
                foreach (var start in at)
                {
                    int i = start;
                    if (i < parts.Length && parts[i].Recursive)
                    {
                        // links are not followed, so this ends
                        if (entry.IsDirectory && !entry.IsLink && entry.Name != "." && (!hidden || SeesHidden))
                            next.Add(i);
                        i++;
                    }
                    if (i < parts.Length && Matches(parts[i].Text, entry.Name, flags & ~2))
                        if (!next.Contains(i + 1))
                            next.Add(i + 1);
                }
                if (next.Count > 0)
                    Search(before + entry.Name, true, next, entry.IsDirectory, true);
            }
            return;
        }
        foreach (var group in literal.GroupBy(i => Unescape(parts[i].Text)))
        {
            var to = before + group.Key;
            var next = group.Select(i => i + 1).ToList();
            bool directory = IsDirectory(On(to));
            // nothing between two slashes stays as it is
            if (directory || next.Contains(parts.Length) && !wantsDirectory && IsThere(On(to)))
                Search(to, true, next, directory, deeper);
        }
    }

    string On(string path) => from == null ? path : Path.Combine(from, path);

    static bool IsDirectory(string path) => FileStatus.Of(path).Kind == FileStatus.Folder;

    static bool IsThere(string path) => FileStatus.Of(path, false).Error == 0;

    readonly record struct Entry(string Name, bool IsDirectory, bool IsLink);

    static readonly EnumerationOptions all = new() { AttributesToSkip = 0, IgnoreInaccessible = false, ReturnSpecialDirectories = true };

    IEnumerable<Entry> Entries(string path)
    {
        path = On(path);
        Entry[] entries;
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                using var directory = UnixFiles.OpenDirectory(path == "" ? "." : path, "");
                entries = [.. UnixFiles.Entries(directory, false).Select(Known)];
            }
            catch (RubyError e) when (!e.FromOutside)
            {
                return [];
            }
            if (sort)
                Array.Sort(entries, (a, b) => RawText.Compare(a.Name, b.Name));
            return entries;

            Entry Known(UnixFiles.Entry e)
            {
                var full = path == "" || path.EndsWith('/') ? path + e.Name : $"{path}/{e.Name}";
                bool link = e.IsLink || !e.IsKnown && FileStatus.Of(full, false).Kind == FileStatus.Link;
                return new(e.Name, e.IsDirectory || (link || !e.IsKnown) && IsDirectory(full), link);
            }
        }
        try
        {
            entries =
            [
                .. new FileSystemEnumerable<Entry>(
                    path == "" ? "." : path,
                    (ref FileSystemEntry e) =>
                        new(e.FileName.ToString(), e.IsDirectory, (e.Attributes & FileAttributes.ReparsePoint) != 0),
                    all
                ),
            ];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        if (sort)
            Array.Sort(entries, (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return entries;
    }

    bool IsMagic(string text)
    {
        for (int i = 0; i < text.Length; i++)
            if (text[i] is '*' or '?' or '[')
                return true;
            else if (text[i] == '\\' && Escapes)
                i++;
        return false;
    }

    string Unescape(string text)
    {
        if (!Escapes || !text.Contains('\\'))
            return text;
        var plain = new System.Text.StringBuilder();
        for (int i = 0; i < text.Length; i++)
            plain.Append(text[i] == '\\' && i + 1 < text.Length ? text[++i] : text[i]);
        return plain.ToString();
    }

    /// <summary>The patterns that {a,b} stands for.</summary>
    public static IEnumerable<string> Braces(string pattern, bool escapes)
    {
        int open = -1,
            close = -1,
            depth = 0;
        for (int i = 0; i < pattern.Length && close < 0; i++)
            if (pattern[i] == '\\' && escapes)
                i++;
            else if (pattern[i] == '{' && depth++ == 0)
                open = i;
            else if (pattern[i] == '}' && depth > 0 && --depth == 0)
                close = i;
        if (close < 0)
            return [pattern];
        var results = new List<string>();
        int start = open + 1;
        depth = 0;
        for (int i = start; i <= close; i++)
            if (pattern[i] == '\\' && escapes && i + 1 < close)
                i++;
            else if (pattern[i] == '{')
                depth++;
            else if (pattern[i] == '}' && depth-- > 0) { }
            else if (i == close || pattern[i] == ',' && depth == 0)
            {
                results.AddRange(Braces(pattern[..open] + pattern[start..i] + pattern[(close + 1)..], escapes));
                start = i + 1;
            }
        return results;
    }

    /// <summary>File.fnmatch, without braces.</summary>
    public static bool Matches(string pattern, string name, int flags)
    {
        int p = 0,
            s = 0;
        if ((flags & 2) == 0)
            return MatchPart(pattern, name, flags, ref p, ref s);
        int retryPattern = -1,
            retryName = -1;
        while (true)
        {
            if (string.CompareOrdinal(pattern, p, AnyDepth, 0, 3) == 0)
            {
                while (string.CompareOrdinal(pattern, p, AnyDepth, 0, 3) == 0)
                    p += 3;
                (retryPattern, retryName) = (p, s);
            }
            if (MatchPart(pattern, name, flags, ref p, ref s))
            {
                while (s < name.Length && name[s] != '/')
                    s++;
                if (p < pattern.Length && s < name.Length)
                {
                    p++;
                    s++;
                    continue;
                }
                if (p == pattern.Length && s == name.Length)
                    return true;
            }
            // ** may stand for one more directory
            if (retryPattern < 0 || (flags & 4) == 0 && retryName < name.Length && name[retryName] == '.')
                return false;
            while (retryName < name.Length && name[retryName] != '/')
                retryName++;
            if (retryName == name.Length)
                return false;
            (p, s) = (retryPattern, ++retryName);
        }
    }

    /// <summary>Matches up to the end, or with FNM_PATHNAME to the next slash.</summary>
    static bool MatchPart(string pattern, string name, int flags, ref int p, ref int s)
    {
        bool escapes = (flags & 1) == 0,
            byPart = (flags & 2) != 0,
            fold = (flags & 8) != 0;
        int retryPattern = -1,
            retryName = -1;

        bool Ends(string text, int i) => i >= text.Length || byPart && text[i] == '/';
        int Unescaped(int i) => escapes && i < pattern.Length && pattern[i] == '\\' ? i + 1 : i;
        bool Equal(char a, char b) => a == b || fold && Fold(a) == Fold(b);

        if ((flags & 4) == 0 && s < name.Length && name[s] == '.')
        {
            int first = Unescaped(p);
            if (first >= pattern.Length || pattern[first] != '.')
                return false;
        }
        while (true)
        {
            switch (p < pattern.Length ? pattern[p] : '\0')
            {
                case '*':
                    while (p < pattern.Length && pattern[p] == '*')
                        p++;
                    if (Ends(pattern, Unescaped(p)))
                    {
                        p = Unescaped(p);
                        return true;
                    }
                    if (Ends(name, s))
                        return false;
                    (retryPattern, retryName) = (p, s);
                    continue;
                case '?' when Ends(name, s):
                    return false;
                case '?':
                    p++;
                    s += char.IsHighSurrogate(name[s]) && s + 1 < name.Length ? 2 : 1;
                    continue;
                case '[' when Ends(name, s):
                    return false;
                case '[':
                    int after = MatchBracket(pattern, p + 1, name[s], escapes, fold);
                    if (after >= 0)
                    {
                        p = after;
                        s++;
                        continue;
                    }
                    break;
                default:
                    p = Unescaped(p);
                    if (Ends(name, s))
                        return Ends(pattern, p);
                    if (!Ends(pattern, p) && Equal(pattern[p], name[s]))
                    {
                        p++;
                        s++;
                        continue;
                    }
                    break;
            }
            // let the last * take one more character
            if (retryPattern < 0)
                return false;
            (p, s) = (retryPattern, ++retryName);
        }
    }

    /// <summary>Only ASCII letters have two cases here.</summary>
    static char Fold(char x) => char.IsAsciiLetterLower(x) ? (char)(x - 32) : x;

    /// <returns>The place after the closing bracket, or -1 if the character is not in it.</returns>
    static int MatchBracket(string pattern, int p, char c, bool escapes, bool fold)
    {
        bool matched = false,
            negated = false;
        if (p < pattern.Length && pattern[p] is '!' or '^')
        {
            negated = true;
            p++;
        }
        while (p < pattern.Length && pattern[p] != ']')
        {
            if (pattern[p] == '\\' && escapes)
                p++;
            if (p >= pattern.Length)
                return -1;
            char low = pattern[p++],
                high = low;
            if (p + 1 < pattern.Length && pattern[p] == '-' && pattern[p + 1] != ']')
            {
                p++;
                if (pattern[p] == '\\' && escapes)
                    p++;
                if (p >= pattern.Length)
                    return -1;
                high = pattern[p++];
            }
            matched |= low <= c && c <= high || fold && Fold(low) <= Fold(c) && Fold(c) <= Fold(high);
        }
        return p < pattern.Length && matched != negated ? p + 1 : -1;
    }
}
