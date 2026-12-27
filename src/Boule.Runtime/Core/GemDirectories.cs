using System.Text.RegularExpressions;

namespace Boule.Runtime;

/// <summary>Which gem a file belongs to</summary>
public static partial class GemDirectories
{
    static readonly Dictionary<string, string> names = []; // by directory, with a / at the end. Lock it
    static readonly List<(string Name, string Directory)> added = []; // not in names yet, as that takes a look at the disk. Lock names

    /// <summary>For Gem and Bundler: a gem is in use. Only they know the names of those with `path:` or `git:`.</summary>
    internal static void Add(string name, string directory)
    {
        lock (names)
            added.Add((name, directory));
    }

    /// <summary>The gem's name, or null if the file is in none.</summary>
    public static string NameOf(string file)
    {
        lock (names)
        {
            foreach (var (name, directory) in added)
                names[directory.TrimEnd('/') + "/"] = names[RT.RealPath(directory).TrimEnd('/') + "/"] = name;
            added.Clear();
            // a repository can have a gem at its top and others in directories below
            string best = null;
            foreach (var directory in names.Keys)
                if (directory.Length > (best?.Length ?? 0) && file.StartsWith(directory, StringComparison.Ordinal))
                    best = directory;
            if (best != null)
                return names[best];
        }
        return Installed().Match(file) is { Success: true } found ? found.Groups["name"].Value : null;
    }

    /// <summary>Whether a file is from a gem that somebody else wrote. One with `path:` is taken for a part of the project, unless it is packed into a DLL.</summary>
    public static bool IsInstalled(string file) =>
        file != null && (file.StartsWith(PackedGems.Prefix, StringComparison.Ordinal) || Installed().IsMatch(file));

    /// <summary>
    /// Where RubyGems and Bundler put gems, for files that a program finds without them: gems/rack-3.2.4-java/ and bundler/gems/rack-0123456789ab/. A
    /// name can contain a hyphen and a digit, too, so what follows it has to be a whole version, and a platform starts with a letter.
    /// </summary>
    [GeneratedRegex(
        @"^.*[\\/](bundler[\\/]gems[\\/](?<name>[^\\/]+)-[0-9a-f]{7,40}|gems[\\/](?<name>[^\\/]+?)-\d+(\.[0-9A-Za-z]+)*(-[A-Za-z][^\\/]*)?)[\\/]",
        RegexOptions.ExplicitCapture | RegexOptions.Singleline
    )]
    private static partial Regex Installed();
}
