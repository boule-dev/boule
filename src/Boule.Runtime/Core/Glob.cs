using System.IO.Enumeration;

namespace Boule.Runtime;

/// <summary>File name patterns: what File.fnmatch and Dir.glob have in common, and the search of the latter.</summary>
sealed class Glob
{
    /// <summary>A part of a pattern between two slashes.</summary>
    /// <param name="Name">Of the only file that matches if it is not magic.</param>
    /// <param name="Choices">What the braces in it stand for, or null. They can have slashes.</param>
    readonly record struct Part(uint[] Text, string Name, bool Magic, bool Recursive, uint[][] Choices);

    /// <summary>A byte that is no character of the encoding is this and its value.</summary>
    const uint NoCharacter = 0xFFFFFF00;

    static ReadOnlySpan<uint> AnyDepth => ['*', '*', '/'];

    readonly string from;
    readonly int flags;
    readonly bool sort;
    readonly REnc encoding; // of the pattern; names are taken to have it, too
    readonly List<string> found;
    Part[] parts;
    bool wantsDirectory; // the pattern ends in a slash
    uint[] room = new uint[256]; // for the characters of a name

    /// <summary>For one pattern.</summary>
    Glob(string from, int flags, bool sort, REnc encoding, List<string> found) =>
        (this.from, this.flags, this.sort, this.encoding, this.found) = (from, flags, sort, encoding, found);

    bool Escapes => (flags & 1) == 0;
    bool SeesHidden => (flags & 4) != 0;

    /// <summary>The files that match a pattern, with braces.</summary>
    /// <param name="from">The directory that relative patterns start from, or null for the current one.</param>
    public static List<string> Find(string pattern, REnc encoding, int flags, string from, bool sort)
    {
        // CRuby ignores FNM_CASEFOLD here
        flags = OperatingSystem.IsWindows() ? flags | 8 : flags & ~8;
        var found = new List<string>();
        new Glob(from, flags, sort, encoding, found).Run(Characters(RawText.Bytes(pattern), encoding));
        return found;
    }

    void Run(uint[] pattern)
    {
        if (pattern.Length == 0)
        {
            if (from != null && IsThere(from))
                found.Add("");
            return;
        }
        if (pattern[0] == '{')
        {
            foreach (var p in Braces(pattern, Escapes))
                Run(p);
            return;
        }
        bool absolute = pattern[0] == '/';
        Divide(pattern.AsSpan(absolute ? 1 : 0));
        Search(absolute ? "/" : "", false, [0], absolute || from == null || IsDirectory(from), false);
    }

    /// <summary>Sets the parts of a pattern.</summary>
    void Divide(ReadOnlySpan<uint> pattern)
    {
        var list = new List<Part>();
        wantsDirectory = false;
        while (!pattern.IsEmpty)
        {
            if (pattern.StartsWith(AnyDepth))
            {
                while (pattern.StartsWith(AnyDepth))
                    pattern = pattern[3..].TrimStart('/');
                list.Add(new([], null, true, true, null));
                wantsDirectory = true;
                continue;
            }
            int end = EndOfPart(pattern);
            var text = pattern[..end];
            bool braces = Has(text, '{'),
                magic = braces || Has(text, '*', '?', '[');
            list.Add(new(text.ToArray(), magic ? null : NameOf(text), magic, false, braces ? [.. Braces(text.ToArray(), Escapes)] : null));
            wantsDirectory = end < pattern.Length;
            pattern = pattern[Math.Min(end + 1, pattern.Length)..];
        }
        parts = [.. list];
    }

    /// <summary>Where the next slash is that is not in braces or brackets. As in CRuby, the first closing one ends them.</summary>
    int EndOfPart(ReadOnlySpan<uint> pattern)
    {
        bool open = false;
        for (int i = 0; i < pattern.Length; i++)
            if (pattern[i] is '[' or '{')
                open = true;
            else if (pattern[i] is ']' or '}')
                open = false;
            else if (pattern[i] == '/' && !open)
                return i;
            else if (pattern[i] == '\\' && Escapes)
                i++;
        return pattern.Length;
    }

    /// <summary>
    /// Whether the braces of a part have to be replaced before the search goes on, as in CRuby: always, but below ** only if they have a slash in them.
    /// So the files of one directory are found together.
    /// </summary>
    bool NeedsChoices(List<int> at)
    {
        bool recursive = false;
        foreach (var start in at)
        {
            int i = start;
            if (i < parts.Length && parts[i].Recursive)
            {
                recursive = true;
                i++;
            }
            if (i < parts.Length && parts[i].Choices != null && (!recursive || parts[i].Text.Contains('/')))
                return true;
        }
        return false;
    }

    /// <summary>What is left of the pattern from a part on.</summary>
    uint[] Rest(int part)
    {
        var all = new List<uint>();
        for (int i = part; i < parts.Length; i++)
        {
            if (i > part)
                all.Add('/');
            all.AddRange(parts[i].Recursive ? AnyDepth[..2] : parts[i].Text);
        }
        if (wantsDirectory)
            all.Add('/');
        return [.. all];
    }

    /// <summary>Goes on in a directory, or with a file that may be the end of the search.</summary>
    /// <param name="at">The parts of the pattern that can come next. A recursive one stands for itself and the one after it.</param>
    /// <param name="deeper">Whether it was found by reading a directory. Then . in it would be the same file again.</param>
    void Search(string path, bool slash, List<int> at, bool isDirectory, bool deeper)
    {
        if (NeedsChoices(at))
        {
            foreach (var choice in Braces(Rest(at[0]), Escapes))
            {
                var next = new Glob(from, flags, sort, encoding, found);
                next.Divide(choice);
                next.Search(path, slash, [0], isDirectory, deeper);
            }
            return;
        }
        bool magic = false,
            recursive = false,
            ends = false;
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
                ends = true;
            else if (parts[i].Magic)
                magic = true;
            else
                literal.Add(i);
        }
        // once, whatever number of ways there is to this file
        if (ends && !wantsDirectory)
            found.Add(path);
        else if (ends && isDirectory && (path != "" || from != null))
            found.Add(path + "/");
        if (!isDirectory)
            return;
        var before = path + (slash ? "/" : "");
        if (magic || recursive)
        {
            // Windows always ignores upper and lower case, see Find
            int fold = OperatingSystem.IsMacOS() && UnixFiles.IgnoresCase(On(before) is { Length: > 0 } directory ? directory : ".") ? 8 : 0;
            foreach (var entry in Entries(before))
            {
                bool hidden = entry.Name[0] == '.';
                if (entry.Name == ".." || entry.Name == "." && (deeper || recursive && !SeesHidden))
                    continue;
                var next = new List<int>();
                var name = CharactersOf(entry.Name);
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
                    if (i < parts.Length && Matches(parts[i], name, flags & ~2 | fold))
                        if (!next.Contains(i + 1))
                            next.Add(i + 1);
                }
                if (next.Count > 0)
                    Search(before + entry.Name, true, next, entry.IsDirectory, true);
            }
            return;
        }
        foreach (var group in literal.GroupBy(i => parts[i].Name))
        {
            var to = before + group.Key;
            var next = group.Select(i => i + 1).ToList();
            bool directory = IsDirectory(On(to));
            // nothing between two slashes stays as it is
            bool mayEnd = next.Exists(i => i == parts.Length ? !wantsDirectory : parts[i].Choices != null); // {,a} stands for nothing, too
            if (directory || mayEnd && IsThere(On(to)))
                Search(AsksForName(parts[group.First()].Text) ? WithNameOnDisk(to, before.Length) : to, true, next, directory, deeper);
        }
    }

    string On(string path) => from == null ? path : Path.Combine(from, path);

    /// <summary>
    /// Gives the last part of a path that exists the name that it has on the disk, where that can be another one: with other upper and lower case, and on
    /// Windows a long one for a short one such as RUNNER~1.
    /// </summary>
    /// <param name="start">Where the last part starts.</param>
    string WithNameOnDisk(string path, int start)
    {
        if (OperatingSystem.IsWindows())
        {
            if (start == 0 && path.Length > 1 && path[1] == ':')
                start = 2; // a drive
            return path.AsSpan(start).ContainsAnyExcept('.') && WindowsPaths.NameOnDisk(On(path)) is { } known ? path[..start] + known : path;
        }
        return OperatingSystem.IsMacOS() && UnixFiles.NameOnMac(On(path)) is { } real ? path[..start] + real : path;
    }

    /// <summary>
    /// Whether CRuby asks for the name on the disk of a part without magic. On macOS the part needs a letter, on Windows anything but a dot,
    /// and what comes after a backslash does not count: \a stays a if the file is called A.
    /// </summary>
    bool AsksForName(ReadOnlySpan<uint> text)
    {
        for (int i = 0; i < text.Length; i++)
            if (text[i] == '\\' && Escapes)
                i++;
            else if (OperatingSystem.IsWindows() ? text[i] != '.' : text[i] < 0x80 && char.IsAsciiLetter((char)text[i]))
                return true;
        return false;
    }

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
                entries = [];
            }
            entries = AddPacked(entries, path);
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
            entries = [];
        }
        entries = AddPacked(entries, path);
        if (sort)
            Array.Sort(entries, (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return entries;
    }

    static Entry[] AddPacked(Entry[] entries, string path)
    {
        var packed = PackedFiles.NamesIn(path == "" ? "." : path);
        if (packed.Count == 0)
            return entries;
        var known = entries.Select(e => e.Name).ToHashSet();
        return [.. entries, .. packed.Where(known.Add).Select(name => new Entry(name, IsDirectory($"{(path == "" ? "." : path)}/{name}"), false))];
    }

    /// <summary>Whether one of these is in a part, without a backslash.</summary>
    bool Has(ReadOnlySpan<uint> text, params ReadOnlySpan<uint> characters)
    {
        for (int i = 0; i < text.Length; i++)
            if (characters.Contains(text[i]))
                return true;
            else if (text[i] == '\\' && Escapes)
                i++;
        return false;
    }

    static bool Matches(in Part part, ReadOnlySpan<uint> name, int flags)
    {
        if (part.Choices == null)
            return Matches(part.Text, name, flags);
        foreach (var choice in part.Choices)
            if (Matches(choice, name, flags))
                return true;
        return false;
    }

    /// <summary>The name that a part without magic stands for.</summary>
    string NameOf(ReadOnlySpan<uint> text)
    {
        var bytes = new List<byte>(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            uint x = text[i] == '\\' && Escapes && i + 1 < text.Length ? text[++i] : text[i];
            if (x < 0x80 || x >= NoCharacter)
                bytes.Add((byte)x);
            else
                bytes.AddRange(encoding.Encode(x));
        }
        return RawText.Of(bytes.ToArray());
    }

    /// <summary>The patterns that {a,b} stands for. As in CRuby, there is none if the closing one is missing.</summary>
    public static IEnumerable<uint[]> Braces(uint[] pattern, bool escapes)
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
            return open < 0 ? [pattern] : [];
        var results = new List<uint[]>();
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
                results.AddRange(Braces([.. pattern.AsSpan(0, open), .. pattern.AsSpan(start, i - start), .. pattern.AsSpan(close + 1)], escapes));
                start = i + 1;
            }
        return results;
    }

    /// <summary>The numbers that the characters have in the encoding, to match them.</summary>
    public static uint[] Characters(ReadOnlySpan<byte> bytes, REnc encoding)
    {
        var all = new uint[bytes.Length];
        return all[..Characters(bytes, encoding, all)];
    }

    static int Characters(ReadOnlySpan<byte> bytes, REnc encoding, Span<uint> to)
    {
        int count = 0;
        bool anyByte = encoding.MaxLength == 1 && encoding != REnc.Ascii;
        while (!bytes.IsEmpty)
        {
            int length = 1;
            uint x = bytes[0];
            if (x >= 0x80 && !anyByte)
                if ((length = encoding.CharacterLength(bytes)) > 0)
                    x = (uint)encoding.Code(bytes[..length].ToArray(), 0, length);
                else
                    (x, length) = (NoCharacter | x, 1);
            to[count++] = x;
            bytes = bytes[length..];
        }
        return count;
    }

    /// <summary>Those of a file's name, until the next call.</summary>
    ReadOnlySpan<uint> CharactersOf(string name)
    {
        if (encoding == REnc.Utf8 || System.Text.Ascii.IsValid(name))
        {
            if (room.Length < name.Length)
                room = new uint[name.Length];
            int count = 0;
            for (int i = 0; i < name.Length; i++)
                room[count++] =
                    !char.IsSurrogate(name[i]) ? name[i]
                    : i + 1 < name.Length && char.IsSurrogatePair(name[i], name[i + 1]) ? (uint)char.ConvertToUtf32(name[i], name[++i])
                    : NoCharacter | (byte)name[i]; // as RawText has them
            return room.AsSpan(0, count);
        }
        var bytes = RawText.Bytes(name);
        if (room.Length < bytes.Length)
            room = new uint[bytes.Length];
        return room.AsSpan(0, Characters(bytes, encoding, room));
    }

    /// <summary>File.fnmatch, without braces.</summary>
    public static bool Matches(ReadOnlySpan<uint> pattern, ReadOnlySpan<uint> name, int flags)
    {
        int p = 0,
            s = 0;
        if ((flags & 2) == 0)
            return MatchPart(pattern, name, flags, ref p, ref s);
        int retryPattern = -1,
            retryName = -1;
        while (true)
        {
            if (pattern[p..].StartsWith(AnyDepth))
            {
                while (pattern[p..].StartsWith(AnyDepth))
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
    static bool MatchPart(ReadOnlySpan<uint> pattern, ReadOnlySpan<uint> name, int flags, ref int p, ref int s)
    {
        bool escapes = (flags & 1) == 0,
            byPart = (flags & 2) != 0,
            fold = (flags & 8) != 0;
        int retryPattern = -1,
            retryName = -1;

        bool Ends(ReadOnlySpan<uint> text, int i) => i >= text.Length || byPart && text[i] == '/';
        int Unescaped(ReadOnlySpan<uint> text, int i) => escapes && i < text.Length && text[i] == '\\' ? i + 1 : i;

        if ((flags & 4) == 0 && s < name.Length && name[s] == '.')
        {
            int first = Unescaped(pattern, p);
            if (first >= pattern.Length || pattern[first] != '.')
                return false;
        }
        while (true)
        {
            switch (p < pattern.Length ? pattern[p] : 0)
            {
                case '*':
                    while (p < pattern.Length && pattern[p] == '*')
                        p++;
                    if (Ends(pattern, Unescaped(pattern, p)))
                    {
                        p = Unescaped(pattern, p);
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
                    s++;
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
                    p = Unescaped(pattern, p);
                    if (Ends(name, s))
                        return Ends(pattern, p);
                    // as in CRuby, a byte that is no character only matches in brackets
                    if (!Ends(pattern, p) && pattern[p] < NoCharacter && (pattern[p] == name[s] || fold && Fold(pattern[p]) == Fold(name[s])))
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
    static uint Fold(uint x) => x is >= 'a' and <= 'z' ? x - 32 : x;

    /// <returns>The place after the closing bracket, or -1 if the character is not in it.</returns>
    static int MatchBracket(ReadOnlySpan<uint> pattern, int p, uint c, bool escapes, bool fold)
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
            uint low = pattern[p++];
            if (p + 1 < pattern.Length && pattern[p] == '-' && pattern[p + 1] != ']')
            {
                p++;
                if (pattern[p] == '\\' && escapes)
                    p++;
                if (p >= pattern.Length)
                    return -1;
                uint high = pattern[p++];
                // CRuby compares with both ends first, so that they match also if they are the wrong way round
                matched |= c == low || c == high || (fold ? Fold(low) <= Fold(c) && Fold(c) <= Fold(high) : low <= c && c <= high);
            }
            else
                // where upper and lower case do not matter, CRuby compares with the character after the one that it should look at: [a] is not A, but [xa] is
                matched |= c == low || fold && p < pattern.Length && Fold(c) == Fold(pattern[p]);
        }
        return p < pattern.Length && matched != negated ? p + 1 : -1;
    }
}
