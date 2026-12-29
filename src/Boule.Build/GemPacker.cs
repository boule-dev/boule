using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Boule.CompilerServices;
using Boule.Runtime;
using Boule.Verneuil;

namespace Boule.Build;

/// <summary>Puts the gems of a Gemfile into the DLL of a Ruby project, or next to a program. Bundler has installed them, and Boule's own Bundler finds them.</summary>
sealed class GemPacker
{
    sealed record Found(string Name, string Version, string FullName, string Directory, string[] RequirePaths, bool Native, string Description, string[] Files, string Specification);

    readonly string assembly;
    readonly List<Found> gems;
    readonly string gemfile;
    readonly string[] problems; // with the versions in Gemfile.lock
    readonly string root;
    readonly string bundle; // for a program, see Bundler::Packing.list

    /// <summary>All files that were read, so that the build runs again after a change.</summary>
    public readonly List<string> Inputs = [];

    public GemPacker(string assembly, string root, string gemfile, IEnumerable<string> without)
    {
        this.assembly = assembly;
        this.gemfile = gemfile;
        try
        {
            RT.Require(RT.Nil, null, [new RString("bundler/packing")]);
            var groups = new RArray([.. without.Select(g => (Value)new RString(g))]);
            var found = RT.Send(RT.ConstIn(RT.ConstIn(RT.CObject, "Bundler"), "Packing"), "gems", new RString(Path.GetFullPath(gemfile)), groups);
            var parts = ((RArray)found.O).ToArray();
            gems = [.. ((RArray)parts[0].O).ToArray().Select(Read)];
            problems = [.. ((RArray)parts[1].O).ToArray().Select(RT.Str)];
            Inputs.AddRange(((RArray)parts[2].O).ToArray().Select(RT.Str));
            bundle = ListStart + "\n" + RT.Str(parts[3]);
        }
        catch (RubyError e)
        {
            throw new BuildError(gemfile, 0, 0, RT.ExcMsg(e.Exc));
        }
        // the project may itself be a gem, whose Gemfile says `gemspec`. Its files are in the DLL anyway
        this.root = RT.RealPath(root);
        if (gems.Find(g => g.Directory == this.root) is { } own)
        {
            gems.Remove(own);
            Inputs.Add(own.Specification);
            bundle += string.Concat(own.RequirePaths.Select(d => $"path\t{d}\n"));
        }
        foreach (var gem in gems)
            Inputs.AddRange([gem.Specification, .. gem.Files.Select(f => Path.Combine(gem.Directory, f)), .. FindExtensions(gem).Select(f => Path.Combine(gem.Directory, f))]);
        Inputs.RemoveAll(f => !File.Exists(f));

        static Found Read(Value v)
        {
            var a = ((RArray)v.O).ToArray();
            string[] Strings(int i) => [.. ((RArray)a[i].O).ToArray().Select(RT.Str)];
            return new(RT.Str(a[0]), RT.Str(a[1]), RT.Str(a[2]), RT.Str(a[3]), Strings(4), RT.Truthy(a[5]), RT.Str(a[6]), Strings(7), RT.Str(a[8]));
        }
    }

    /// <summary>Whether a file belongs to one of the gems, and so not to the project.</summary>
    public bool Contains(string file)
    {
        file = RT.RealPath(file);
        // a gem around the project, such as one whose examples it is part of, does not own the project's files
        return gems.Exists(g => IsIn(g.Directory, file) && !IsIn(g.Directory, root));

        static bool IsIn(string directory, string file) => file.StartsWith(directory + "/", StringComparison.Ordinal);
    }

    /// <param name="notes">What is good to know, but no mistake.</param>
    /// <param name="runtime">What the program is built for, such as linux-x64, or null.</param>
    /// <param name="directory">For a program: where to write the gems' files. Otherwise they go into the DLL.</param>
    public void Pack(LibraryContents contents, List<(string Name, byte[] Bytes)> resources, List<BuildError> warnings, List<string> notes, string directory, string runtime)
    {
        warnings.AddRange(problems.Select(p => new BuildError(gemfile, 0, 0, p, "BOULE0007")));
        if (gems.Count == 0 && directory == null)
            return;
        var files = new List<(string Path, byte[] Bytes)>();
        if (directory != null)
            files.Add((ListFile, Encoding.UTF8.GetBytes(bundle)));
        var machineCode = new List<string>();
        var executable = new HashSet<string>();
        foreach (var gem in gems)
        {
            var extensions = directory == null || !gem.Native ? [] : FindExtensions(gem);
            if (gem.Native && directory != null && extensions.Count == 0)
                warnings.Add(
                    new(null, 0, 0, $"the C extension of the gem {gem.FullName} is not compiled for Boule: run `boule gem pristine {gem.Name}`. The gem only works if it can do without", "BOULE0005")
                );
            else if (gem.Native && directory == null)
                warnings.Add(
                    new(null, 0, 0, $"the gem {gem.FullName} has a C extension, which is not packed. It only works if it can do without", "BOULE0005")
                );
            files.Add(($"specifications/{gem.FullName}.gemspec", Encoding.UTF8.GetBytes(gem.Description)));
            // on Linux and macOS; elsewhere extensions are always IL
            if (extensions.Exists(f => !File.ReadAllBytes(Path.Combine(gem.Directory, f)).AsSpan().StartsWith("MZ"u8)))
                machineCode.Add(gem.FullName);
            files.AddRange(extensions.Where(f => !gem.Files.Contains(f)).Select(f => ($"gems/{gem.FullName}/{f}", File.ReadAllBytes(Path.Combine(gem.Directory, f)))));
            var ruby = new List<string>();
            foreach (var file in gem.Files)
            {
                var bytes = File.ReadAllBytes(Path.Combine(gem.Directory, file));
                files.Add(($"gems/{gem.FullName}/{file}", bytes));
                if (!OperatingSystem.IsWindows() && File.GetUnixFileMode(Path.Combine(gem.Directory, file)).HasFlag(UnixFileMode.UserExecute))
                    executable.Add(files[^1].Path);
                if (!file.EndsWith(".rb") || !gem.RequirePaths.Any(d => d == "." || file.StartsWith(d + "/")))
                    continue;
                if (Compile(contents, gem, file, bytes) is { } il)
                    resources.Add(($"{LibraryContents.GemIL}{gem.FullName}/{file}", il));
                ruby.Add(file);
            }
            contents.Gems.Add(new(gem.Name, gem.Version, gem.FullName, gem.RequirePaths, [.. ruby]));
        }
        if (directory != null)
        {
            Write(directory, files, executable);
            contents.GemsKey = "";
            if (machineCode.Count > 0)
            {
                var here = $"{(OperatingSystem.IsMacOS() ? "osx" : "linux")}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
                var text = $"machine code for {here} is in the C extensions of {string.Join(", ", machineCode)}, so the program only runs there";
                if (runtime is null or "" || runtime == here)
                    notes.Add($"boule : {text}");
                else
                    warnings.Add(new(null, 0, 0, $"{text}, and not on {runtime}. Build it on such a machine", "BOULE0008"));
            }
            return;
        }
        var packed = PackedGems.Pack(files);
        contents.GemsKey = Convert.ToHexStringLower(SHA256.HashData(packed))[..16];
        resources.Add((LibraryContents.GemFiles, packed));
    }

    /// <summary>RubyGems copies compiled extensions to where `require` finds them.</summary>
    static List<string> FindExtensions(Found gem) =>
    [
        .. gem.RequirePaths.Select(d => Path.Combine(gem.Directory, d))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*.so.dll", SearchOption.AllDirectories))
            .Select(f => Path.GetRelativePath(gem.Directory, f).Replace('\\', '/'))
            .Distinct(),
    ];

    const string ListFile = "bundle",
        ListStart = "# The gems of the Gemfile, made by the build of the program"; // also shows whose directory it is

    /// <summary>The files in a directory, and symbolic links, also those to directories.</summary>
    static IEnumerable<FileSystemInfo> FilesIn(DirectoryInfo directory) =>
        directory.EnumerateFileSystemInfos().SelectMany(f => f is DirectoryInfo d && d.LinkTarget == null ? FilesIn(d) : [f]);

    /// <summary>Makes a directory contain these files and no others. Those that stay the same keep their time, so that nobody copies them again.</summary>
    /// <param name="executable">Those that can be started, such as a program for another language that a gem brings along.</param>
    static void Write(string directory, List<(string Path, byte[] Bytes)> files, HashSet<string> executable)
    {
        Directory.CreateDirectory(directory);
        var list = Path.Combine(directory, ListFile);
        var found = FilesIn(new(directory)).ToList();
        if (found.Count > 0 && !(File.Exists(list) && File.ReadLines(list).FirstOrDefault() == ListStart))
            throw new BuildError(directory, 0, 0, "the gems of the program go here, but there are other files, which would be deleted. Name an empty directory");
        var old = new HashSet<string>();
        foreach (var file in found)
            if (file.LinkTarget != null)
                file.Delete(); // only the link
            else
                old.Add(file.FullName);
        foreach (var (path, bytes) in files)
        {
            var file = Path.GetFullPath(Path.Combine(directory, path));
            if (old.Remove(file) && new FileInfo(file).Length == bytes.Length && File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes))
            {
                SetMode();
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllBytes(file, bytes);
            SetMode();

            void SetMode()
            {
                if (OperatingSystem.IsWindows())
                    return;
                const UnixFileMode x = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                var mode = File.GetUnixFileMode(file);
                var wanted = executable.Contains(path) ? mode | x : mode & ~x;
                if (mode == wanted)
                    return;
                File.SetUnixFileMode(file, wanted);
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow); // MSBuild only copies it again if it is newer
            }
        }
        foreach (var file in old)
            File.Delete(file);
    }

    /// <summary>Null if the file is compiled when it is required, because it cannot be saved, or is not Ruby code but a template for it.</summary>
    byte[] Compile(LibraryContents contents, Found gem, string file, byte[] source)
    {
        var name = PackedGems.NameOf(assembly, gem.FullName, file);
        var il = new MemoryStream();
        try
        {
            var comments = new List<(int, int)>();
            var program = Loader.Parse(source, name, comments: comments);
            // who builds the project cannot do anything about wrong types in a gem
            if (contents.RbsChecks && !contents.UncheckedGems.Contains(gem.Name) && !WrongTypes.AreIn(gem.Name) && RbsComments.MayBeIn(source))
                MethodTypes.Attach(program, source, comments, (_, _) => { }, correct: WrongTypes.CorrectionsFor(gem.Name));
            Compiler.CompileTo(program, name, il, $"{assembly}/{gem.FullName}/{file}", pdb: true, sourcePath: name);
            return PackedGems.Compress(il.ToArray());
        }
        catch (Exception e) when (e is RubyError or NotSupportedException or ImageFormatLimitationException)
        {
            return null;
        }
    }
}
