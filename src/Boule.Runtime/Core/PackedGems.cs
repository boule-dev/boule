using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;

namespace Boule.Runtime;

/// <summary>
/// Gems inside a DLL that was built from a Ruby project. Their Ruby code runs from there, but all their files are also in a directory, because
/// gems read their data by its path, and look for their own files with Dir. For a program that is next to it, for a library a directory of the user.
/// </summary>
public static class PackedGems
{
    /// <summary>
    /// Compiled files of a gem call themselves Prefix + assembly + / + gem + / + path, since nobody knows where they will be when they are
    /// compiled. Whatever gets the name of a file from compiled code has to pass it through Locate.
    /// </summary>
    public const string Prefix = "/_gems/";

    /// <summary>The same for the files of a program that was built from a Ruby project: ProgramPrefix + assembly + / + path.</summary>
    public const string ProgramPrefix = "/_app/";

    /// <summary>Whether compiled code only knows a name for its file, and has to pass it through Locate.</summary>
    public static bool IsPlaceholder(string file) =>
        file.StartsWith(Prefix, StringComparison.Ordinal) || file.StartsWith(ProgramPrefix, StringComparison.Ordinal);

    /// <param name="Name">Its name and version.</param>
    /// <param name="RequirePaths">Relative to the gem, for $LOAD_PATH.</param>
    /// <param name="Files">The Ruby files that are compiled, relative to the gem.</param>
    public sealed record Gem(string Name, string Version, string FullName, string[] RequirePaths, string[] Files);

    static readonly ConcurrentDictionary<string, string> places = new(); // by assembly

    static readonly ConcurrentDictionary<string, string> programs = new(); // the same for programs

    static readonly Dictionary<string, (string FullName, string Assembly)> known = []; // by name. Lock it

    /// <summary>For Gem: where gems are, and what they are called.</summary>
    static readonly List<(string Place, string FullName)> added = []; // lock known

    internal static RArray Added()
    {
        lock (known)
            return new([.. added.Select(x => (Value)new RArray([new RString(x.Place), new RString(x.FullName)]))]);
    }

    public static string NameOf(string assembly, string gem, string file) => $"{Prefix}{assembly}/{gem}/{file}";

    /// <summary>Where a file really is, if it belongs to a packed gem or a program, or the same name.</summary>
    internal static string Locate(string file)
    {
        if (file == null || !IsPlaceholder(file))
            return file;
        bool gem = file.StartsWith(Prefix, StringComparison.Ordinal);
        int start = (gem ? Prefix : ProgramPrefix).Length,
            end = file.IndexOf('/', start);
        return end > 0 && (gem ? places : programs).TryGetValue(file[start..end], out var place) ? place + (gem ? "/gems" : "") + file[end..] : file;
    }

    /// <summary>A setting in X.runtimeconfig.json: the directory of the program, relative to the DLL. By default they are the same.</summary>
    public const string DirectorySetting = "Boule.ProgramDirectory";

    /// <summary>Where the launchers and the data files of a program are.</summary>
    public static readonly string BaseDirectory =
        AppContext.GetData(DirectorySetting) is string up ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, up)) : AppContext.BaseDirectory;

    /// <summary>Says where the files of a program seem to be: next to its data files.</summary>
    /// <returns>The directory.</returns>
    public static string AddProgram(string assembly) =>
        programs.GetOrAdd(assembly, static _ => RT.RealPath(Path.TrimEndingDirectorySeparator(BaseDirectory)).TrimEnd('/'));

    /// <summary>Where the build puts the gems of a program, relative to it.</summary>
    public const string BesideProgram = "vendor/boule/gems";

    /// <summary>The directory of the program that runs, if it was built from a Ruby project.</summary>
    public static string ProgramDirectory;

    static string FindBeside(string assembly)
    {
        var place = Path.Combine(BaseDirectory, BesideProgram);
        return Directory.Exists(place) || PackedFiles.Find(place) != null ? place
            : throw new DirectoryNotFoundException($"{assembly}.dll needs the directory {place} with its gems. Copy the whole directory that the build made, not only some files");
    }

    /// <summary>Whether a file was unpacked from a DLL, or is code that such a file gave to eval.</summary>
    internal static bool Contain(string file) => places.Values.Any(place => file.Contains(place + "/gems/", StringComparison.Ordinal));

    /// <summary>Puts gems into $LOAD_PATH.</summary>
    /// <param name="key">Names the content, or is empty if the files are in BesideProgram.</param>
    /// <param name="files">What Pack returned.</param>
    /// <param name="compiled">Gives the code of a Ruby file, by the gem's full name, the path in the gem, and the path on the disk.</param>
    /// <returns>The directory they are in.</returns>
    public static string Add(string assembly, string key, Func<Stream> files, IReadOnlyList<Gem> gems, Func<string, string, string, Code> compiled)
    {
        var place = RT.RealPath(key == "" ? FindBeside(assembly) : Unpack($"{assembly}-{key}", files));
        lock (known)
        {
            foreach (var gem in gems)
                if (known.TryGetValue(gem.Name, out var other) && other.FullName != gem.FullName)
                    throw new InvalidOperationException(
                        $"{assembly}.dll contains the gem {gem.FullName}, but {other.FullName} of {other.Assembly}.dll is already in use in this process"
                    );
            places[assembly] = place;
            var directories = new List<string>();
            foreach (var gem in gems)
            {
                if (!known.TryAdd(gem.Name, (gem.FullName, assembly)))
                    continue;
                added.Add((place, gem.FullName));
                var root = $"{place}/gems/{gem.FullName}";
                directories.AddRange(gem.RequirePaths.Select(d => $"{root}/{d}"));
                foreach (var file in gem.Files)
                {
                    var code = new Lazy<Code>(() => compiled(gem.FullName, file, $"{root}/{file}"), LazyThreadSafetyMode.PublicationOnly);
                    RT.Pack($"{root}/{file}", () => code.Value);
                }
            }
            RT.AddLoadPath(directories);
        }
        RT.TellGem();
        return place;
    }

    /// <summary>Makes one stream of files. The paths begin with gems or specifications, like those of an installation.</summary>
    public static byte[] Pack(IReadOnlyCollection<(string Path, byte[] Bytes)> files)
    {
        var output = new MemoryStream();
        using (var w = new BinaryWriter(new BrotliStream(output, CompressionLevel.Optimal), Encoding.UTF8))
        {
            w.Write(files.Count);
            foreach (var (path, bytes) in files)
            {
                w.Write(path);
                w.Write(bytes.Length);
                w.Write(bytes);
            }
        }
        return output.ToArray();
    }

    /// <summary>For compiled code, of which gems have a lot, most of it never needed.</summary>
    public static byte[] Compress(byte[] bytes)
    {
        var output = new MemoryStream();
        using (var to = new BrotliStream(output, CompressionLevel.Optimal))
            to.Write(bytes);
        return output.ToArray();
    }

    /// <param name="length">What comes out of it.</param>
    internal static byte[] Decompress(Stream from, int length)
    {
        using var all = new BrotliStream(from, CompressionMode.Decompress);
        var bytes = new byte[length];
        all.ReadExactly(bytes);
        return bytes;
    }

    public static MemoryStream Decompress(Stream from)
    {
        using var all = new BrotliStream(from, CompressionMode.Decompress);
        var output = new MemoryStream();
        all.CopyTo(output);
        output.Position = 0;
        return output;
    }

    /// <summary>Writes a file to where unpacked gems are, for those who can only use one on the disk.</summary>
    /// <param name="key">Names the content.</param>
    internal static string UnpackOne(string file, string key, byte[] bytes) =>
        Path.Combine(Unpack($"{Path.GetFileNameWithoutExtension(file)}-{key}", () => new MemoryStream(Pack([(file, bytes)]))), file);

    static string Unpack(string name, Func<Stream> files)
    {
        var parent = Environment.GetEnvironmentVariable("BOULE_GEM_DIRECTORY");
        if (string.IsNullOrEmpty(parent))
        {
            var data = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
            parent = data == "" ? null : Path.Combine(data, "boule", "gems");
            if (parent != null && !IsSafe(parent, name))
                parent = null;
        }
        if (parent != null)
        {
            parent = Path.GetFullPath(parent);
            var place = Path.Combine(parent, name);
            if (Directory.Exists(place)) // it is only there once it is complete
                return place;
            var unfinished = Path.Combine(parent, $".{name}-{Guid.NewGuid():N}");
            try
            {
                Write(unfinished, files);
                Directory.Move(unfinished, place);
                return place;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                try
                {
                    Directory.Delete(unfinished, true);
                }
                catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
                if (Directory.Exists(place)) // another process was faster
                    return place;
            }
        }
        // a user without a home directory, as in some containers
        var temporary = Directory.CreateTempSubdirectory("boule-gems-").FullName;
        Write(temporary, files);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(temporary, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        };
        return temporary;
    }

    /// <summary>
    /// Whether nobody else can have put something there. With sudo, HOME can still be that of the user, whose files root must not load. What root has
    /// unpacked is fine for all, as in a container that is made by root.
    /// </summary>
    static bool IsSafe(string parent, string name)
    {
        var place = Path.Combine(parent, name);
        if (Directory.Exists(place) && !RT.IsOwn(place) && !RT.IsOfRoot(place))
            return false;
        while (parent != null && !Directory.Exists(parent))
            parent = Path.GetDirectoryName(parent);
        return parent != null && (RT.IsOwn(parent) || RT.IsOfRoot(parent));
    }

    static void Write(string directory, Func<Stream> files)
    {
        Directory.CreateDirectory(directory);
        using var r = new BinaryReader(new BrotliStream(files(), CompressionMode.Decompress), Encoding.UTF8);
        for (int n = r.ReadInt32(); n > 0; n--)
        {
            var path = Path.Combine(directory, r.ReadString());
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, r.ReadBytes(r.ReadInt32()));
        }
    }
}

public static partial class RT
{
    /// <summary>Tells Gem about packed gems, if the program uses it already. Otherwise it asks when it is loaded.</summary>
    internal static void TellGem()
    {
        if (CObject.K.TryGetValue("Gem", out var gem) && gem.O is RClass)
            Send(gem, "__add_packed");
    }
}
