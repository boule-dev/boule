using System.Text;

namespace Boule.Runtime;

/// <summary>File names, as Ruby understands them.</summary>
public static partial class RT
{
    /// <summary>A file name argument: a String, or whatever to_path or to_str makes one of.</summary>
    internal static string ToPath(Value v) => ToPath(v, "path name");

    /// <param name="what">What it is in the error message.</param>
    static string ToPath(Value v, string what)
    {
        if (v.O is not RString && Responds(v, "to_path"))
            v = Send(v, "to_path");
        var s = ToStr(v);
        if (s.Sp.Contains((byte)0))
            throw Err(CArgumentError, $"{what} contains null byte");
        return Encoding.UTF8.GetString(s.Sp);
    }

    /// <summary>An absolute path without . and .. in it. Symbolic links stay.</summary>
    /// <param name="from">What a relative path starts from, by default the current directory.</param>
    internal static string Expand(string path, string from = null)
    {
        if (path.StartsWith('~'))
        {
            int end = path.IndexOf('/');
            var user = end < 0 ? path[1..] : path[1..end];
            path = HomeOf(user) + (end < 0 ? "" : path[end..]);
        }
        else if (!Path.IsPathRooted(path))
            path = $"{(from == null ? Directory.GetCurrentDirectory() : Expand(from))}/{path}";
        path = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
            path = path.Replace('\\', '/');
        return path.Length > 1 ? path.TrimEnd('/') is { Length: > 0 } trimmed ? trimmed : "/" : path;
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
        if (File.Exists("/etc/passwd"))
            foreach (var line in File.ReadLines("/etc/passwd"))
                if (line.Split(':') is { Length: > 5 } entry && entry[0] == user)
                    return entry[5];
        throw Err(CArgumentError, $"user {user} doesn't exist");
    }

    /// <summary>The path with all symbolic links resolved. What does not exist stays as it is.</summary>
    internal static string RealPath(string path)
    {
        var real = Expand(path);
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
}
