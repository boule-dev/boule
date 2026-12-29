using System.Text.Json;
using System.Text.Json.Nodes;
using Boule.Runtime;

namespace Boule.Build;

/// <summary>
/// Builds the program of a .rbproj without the .NET SDK, into a directory that needs neither Boule nor .NET. The parts of these come from the Boule that runs.
/// The launchers and data files are where the project has them, and everything else is in <see cref="Home"/>.
/// </summary>
public sealed class ProgramBuilder
{
    /// <summary>In the program's directory: for the DLL, Boule, .NET and the gems.</summary>
    const string Home = "vendor/boule";

    /// <summary>In Home: what a build has written, so that the next one can delete it, and nothing else.</summary>
    public const string ListFile = "files.txt";

    // parts of Boule that only build, or run the commands gem and bundle. The package for the .NET SDK does not have them either
    static readonly string[] OnlyForBoule = ["Boule.Build", "System.Reflection.MetadataLoadContext"];

    public string Project;

    /// <summary>The directory for the program. By default <c>out</c> next to the project.</summary>
    public string Output;
    public bool RbsChecks = true;
    public HashSet<string> UncheckedGems = [];

    static string Source => AppContext.BaseDirectory;
    static string Ending => OperatingSystem.IsWindows() ? ".exe" : "";

    /// <summary>The project in a directory.</summary>
    /// <param name="problem">Why there is none, or null.</param>
    public static string FindProject(string directory, out string problem)
    {
        var found = Directory.GetFiles(directory, "*.rbproj").Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        problem =
            found.Count == 1 ? null
            : found.Count > 1 ? $"there are several projects in this directory: {string.Join(", ", found)}. Name one: boule build {found[0]}"
            : $"""
            there is no .rbproj in this directory. Create one, such as {NameFor(directory)}.rbproj, and name the files the program starts with:

            <Project Sdk="Boule.Sdk/{RT.PackageVersion}">
              <PropertyGroup>
                <TargetFramework>net{Environment.Version.Major}.{Environment.Version.Minor}</TargetFramework>
                <OutputType>Exe</OutputType>
              </PropertyGroup>
              <ItemGroup>
                <RubyEntry Include="main.rb" />
              </ItemGroup>
            </Project>
            """;
        return problem == null ? found[0] : null;

        static string NameFor(string directory)
        {
            var name = string.Concat(Path.GetFileName(Path.GetFullPath(directory)).Split('_', '-', ' ', '.').Where(p => p != "").Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
            return name == "" ? "Program" : name;
        }
    }

    /// <summary>Writes mistakes in the project to <paramref name="log"/>. Needs a started runtime.</summary>
    /// <returns>Whether the program was made. If not, an earlier one is still there, unless files could not be written.</returns>
    public bool Build(TextWriter log)
    {
        List<BuildError> errors = [],
            warnings = [];
        string scratch = null;
        try
        {
            CheckInstallation();
            Output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Output ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Project)), "out")));
            var project = new ProjectFile(Project, Output, errors, warnings);
            CheckOutput(project);
            var files = errors.Count > 0 ? null : FindData(project, errors, log);
            warnings.Where(w => !project.NoWarn.Contains(w.Warning)).ToList().ForEach(log.WriteLine);
            if (errors.Count == 0)
            {
                scratch = Directory.CreateTempSubdirectory("boule-build-").FullName;
                var dll = Path.Combine(scratch, project.Name + ".dll");
                var gems = Path.Combine(scratch, "gems");
                if (!Compile(project, dll, gems, log))
                    return false;
                AddParts(project, scratch, files, errors);
            }
            if (errors.Count == 0)
            {
                Write(project, files);
                return true;
            }
        }
        catch (BuildError e)
        {
            errors.Add(e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            errors.Add(new(null, 0, 0, e.Message));
        }
        finally
        {
            if (scratch != null)
                Directory.Delete(scratch, true);
        }
        errors.ForEach(log.WriteLine);
        return false;
    }

    /// <summary>The launchers of the last build, relative to its directory.</summary>
    public List<string> Launchers = [];

    static void CheckInstallation()
    {
        if (!File.Exists(Path.Combine(Source, "boule" + Ending)) || !File.Exists(Path.Combine(Source, Path.GetFileName(typeof(object).Assembly.Location))))
            throw new BuildError(null, 0, 0, "this Boule runs on a separate .NET, but `boule build` puts its own into the program. Take a Boule that was published with --self-contained, or build the project with `dotnet publish`");
    }

    void CheckOutput(ProjectFile project)
    {
        var root = Path.TrimEndingDirectorySeparator(project.Root);
        if (root == Output || root.StartsWith(Path.TrimEndingDirectorySeparator(Output) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new BuildError(null, 0, 0, $"{Output} has the project in it. Name another directory for the program with -o");
        if (Verneuil.Compiler.FileAbove(Output) is { } above)
            throw new BuildError(null, 0, 0, $"cannot write {Output}: {above} is a file, not a directory");
        if (File.Exists(Output))
            throw new BuildError(null, 0, 0, $"{Output} is a file. Name a directory for the program with -o");
        if (Directory.Exists(Output) && Directory.EnumerateFileSystemEntries(Output).Any() && !File.Exists(Path.Combine(Output, Home, ListFile)))
            throw new BuildError(null, 0, 0, $"{Output} has files that `boule build` did not write. Delete them, or name another directory with -o");
    }

    bool Compile(ProjectFile project, string dll, string gems, TextWriter log)
    {
        var version = project.Version.Split('-', '+')[0];
        version += string.Concat(Enumerable.Repeat(".0", 3 - version.Count(c => c == '.')));
        var library = new LibraryBuilder
        {
            Output = dll,
            Root = project.Root,
            Entries = project.Entries,
            Files = [.. project.RubyFiles.Select(f => project.Root + f)],
            // these are not reference assemblies, but a program needs none: it brings its .NET
            References = [.. Dependencies().Where(p => p.Key.StartsWith("runtimepack.")).SelectMany(p => Dlls(p.Value)).Select(f => Path.Combine(Source, f))],
            EmbedSource = project.EmbedSource,
            ListFiles = project.ListFiles,
            RbsChecks = project.RbsChecks && RbsChecks,
            UncheckedGems = [.. project.UncheckedGems, .. UncheckedGems],
            NetRbs = project.NetRbs == null ? null : Path.Combine(project.Root, project.NetRbs),
            Gemfile = project.Gemfile == null ? null : project.Root + project.Gemfile,
            GemDirectory = project.Gemfile == null ? null : gems,
            NoWarn = project.NoWarn,
            WithoutGroups = project.WithoutGroups,
            Version = version,
            FileVersion = version,
            InformationalVersion = project.Version,
            TargetFramework = $".NETCoreApp,Version=v{Environment.Version.Major}.{Environment.Version.Minor}",
        };
        return library.Build(log);
    }

    static JsonObject ReadJson(string file) => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Source, file)));

    static JsonObject Dependencies() => (JsonObject)Targets(ReadJson("boule.deps.json"))[^1].Value;

    static List<KeyValuePair<string, JsonNode>> Targets(JsonObject dependencies) => [.. (JsonObject)dependencies["targets"]];

    static IEnumerable<string> Dlls(JsonNode library) => (library["runtime"] as JsonObject ?? []).Select(f => Path.GetFileName(f.Key));

    /// <summary>What to write, by the path in the program's directory: a file to copy, or its content.</summary>
    sealed class Files() : SortedDictionary<string, (string From, byte[] Bytes)>(ProjectFile.Names);

    static Files FindData(ProjectFile project, List<BuildError> errors, TextWriter log)
    {
        var files = new Files();
        foreach (var file in project.Content)
        {
            // Ruby files are in the DLL. They are only copied for others that look for them, empty if the project does not want to show its source
            bool hidden = !project.EmbedSource && project.RubyFiles.Contains(file, ProjectFile.Names);
            files[file] = hidden ? (null, []) : (project.Root + file, null);
            if (IsAt(file, Home) || IsAt(Home, file))
                errors.Add(new(project.Root + file, 0, 0, $"the directory {Home} of a program is for Boule, .NET and the gems, so there cannot be Content of that name"));
        }
        var secrets = project.Content.Where(f => f.EndsWith(".key") || Path.GetFileName(f).StartsWith(".env")).ToList();
        if (secrets.Count > 0)
            log.WriteLine($"{project.Name} : the program comes with files that may be secrets: {string.Join(", ", secrets)}. Exclude at the Content leaves them out.");
        if (project.Gemfile != null)
        {
            files["Gemfile"] = (project.Root + project.Gemfile, null);
            files["Gemfile.lock"] = (project.Root + project.Gemfile + ".lock", null);
        }
        foreach (var entry in project.Entries)
        {
            var launcher = PathOf(entry);
            if (ProjectFile.Names.Equals(launcher, entry.File))
                files.Remove(launcher); // its launcher is there instead
            var place = launcher + Ending;
            if (IsAt(launcher, Home) || IsAt(Home, launcher) || files.Keys.Any(f => IsAt(f, place) || IsAt(f, launcher) || IsAt(launcher, f)))
                errors.Add(new(null, 0, 0, $"The launcher {launcher} of {entry.File} would be where the program has a data file or a directory with some. Give it another name: <RubyEntry Include=\"{entry.File}\" Launcher=\"...\" />."));
        }
        return files;

        static bool IsAt(string file, string place) =>
            file.Equals(place, StringComparison.OrdinalIgnoreCase) || file.StartsWith(place + "/", StringComparison.OrdinalIgnoreCase);
    }

    static string PathOf(LibraryBuilder.Entry entry) => (entry.Launcher ?? (entry.File.EndsWith(".rb") ? entry.File[..^3] : entry.File)).Replace('\\', '/');

    void AddParts(ProjectFile project, string scratch, Files files, List<BuildError> errors)
    {
        var name = project.Name;
        // Boule and .NET. The command itself and what only that needs stays out
        foreach (var file in Directory.GetFiles(Source))
        {
            var part = Path.GetFileName(file);
            if (part != "boule" + Ending
                && !part.StartsWith("boule.dll")
                && part != "boule.rubygems.dll"
                && (part != "boule.bundled.dll" || project.Gemfile == null)
                && !part.EndsWith(".json")
                && !part.EndsWith(".xml")
                && !part.EndsWith(".pdb")
                && !OnlyForBoule.Contains(Path.GetFileNameWithoutExtension(part)))
                files[$"{Home}/{part}"] = (file, null);
        }
        foreach (var directory in new[] { "rubylib", "licenses" })
            AddAll(Path.Combine(Source, directory), $"{Home}/{directory}");
        // with a Gemfile the program only has its gems, also those of them that come with Boule
        if (project.Gemfile != null)
            AddAll(Path.Combine(scratch, "gems"), PackedGems.BesideProgram);
        else
            AddAll(Path.Combine(Source, "bundled"), $"{Home}/bundled");

        if (files.Keys.Contains($"{Home}/{name}.dll", StringComparer.OrdinalIgnoreCase))
            errors.Add(new(null, 0, 0, $"{name}.dll is already a part of Boule or .NET. Give the program another name with AssemblyName in the project"));
        files[$"{Home}/{name}.dll"] = (Path.Combine(scratch, name + ".dll"), null);
        files[$"{Home}/{name}.deps.json"] = (null, DependenciesOf(name));
        files[$"{Home}/{name}.runtimeconfig.json"] = (null, SettingsOf(project));

        var launcher = File.ReadAllBytes(Path.Combine(Source, "boule" + Ending));
        Launchers = [.. project.Entries.Select(e => PathOf(e) + Ending)];
        foreach (var path in Launchers)
        {
            var dll = string.Concat(Enumerable.Repeat("../", path.Count(c => c == '/'))) + $"{Home}/{name}.dll";
            files[path] = (null, Launcher.For(launcher, "boule.dll", dll.Replace('/', Path.DirectorySeparatorChar)));
        }

        void AddAll(string from, string to)
        {
            if (Directory.Exists(from))
                foreach (var file in Directory.EnumerateFiles(from, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                    files[$"{to}/{Path.GetRelativePath(from, file).Replace('\\', '/')}"] = (file, null);
        }
    }

    /// <summary>The list of assemblies that .NET looks for at the start.</summary>
    static byte[] DependenciesOf(string name)
    {
        var json = ReadJson("boule.deps.json");
        var libraries = (JsonObject)Targets(json)[^1].Value;
        foreach (var (key, library) in libraries.ToList())
        {
            if (OnlyForBoule.Contains(key.Split('/')[0]))
            {
                libraries.Remove(key);
                ((JsonObject)json["libraries"]).Remove(key);
            }
            if (library["dependencies"] is JsonObject needs)
                foreach (var part in OnlyForBoule)
                    needs.Remove(part);
            if (key.StartsWith("boule/"))
                library["runtime"] = new JsonObject { [name + ".dll"] = new JsonObject() };
        }
        return JsonSerializer.SerializeToUtf8Bytes(json, Indented);
    }

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    static byte[] SettingsOf(ProjectFile project)
    {
        var json = ReadJson("boule.runtimeconfig.json");
        var settings = (JsonObject)json["runtimeOptions"]["configProperties"];
        settings[PackedGems.DirectorySetting] = "../..";
        settings["System.Globalization.Invariant"] = project.InvariantGlobalization;
        settings["System.Globalization.PredefinedCulturesOnly"] = project.InvariantGlobalization;
        return JsonSerializer.SerializeToUtf8Bytes(json, Indented);
    }

    /// <summary>
    /// Replaces the last build by this one. All files are first written into a directory of their own, and nothing is deleted before it is clear that each can get its place,
    /// so that the old program stays if something is wrong.
    /// </summary>
    void Write(ProjectFile project, Files files)
    {
        // the system follows .. only from a directory that is there, and the program can look for File.join(__dir__, "../data/x")
        var directories = files.Keys.Concat(project.RubyFiles).SelectMany(Above).Append(Home).Distinct(ProjectFile.Names).ToList();
        var list = Path.Combine(Output, Home, ListFile);
        var old = File.Exists(list) ? File.ReadAllLines(list).Where(f => !f.Split('/', '\\').Contains("..") && !Path.IsPathRooted(f)).ToHashSet(ProjectFile.Names) : null;
        CheckPlaces(files, directories, old ?? []);

        var made = new[] { Output, Path.Combine(Output, "vendor"), Path.Combine(Output, Home) }.Where(d => !Directory.Exists(d)).Reverse().ToList();
        var stage = Path.Combine(Output, Home, Stage);
        try
        {
            Directory.CreateDirectory(Path.Combine(Output, Home));
            if (old == null)
                File.WriteAllText(list, ""); // so that also what an interrupted build leaves is known to be from one
            if (Directory.Exists(stage))
                Directory.Delete(stage, true);
            foreach (var directory in files.Keys.SelectMany(Above).Prepend("").Distinct(ProjectFile.Names))
                Directory.CreateDirectory(Path.Combine(stage, directory));
            foreach (var (path, (from, bytes)) in files)
            {
                var to = Path.Combine(stage, path);
                if (from != null)
                    File.Copy(from, to);
                else
                    File.WriteAllBytes(to, bytes);
            }
            if (!OperatingSystem.IsWindows())
                foreach (var launcher in Launchers)
                    File.SetUnixFileMode(Path.Combine(stage, launcher), (UnixFileMode)0b111_101_101);
        }
        catch
        {
            if (Directory.Exists(stage))
                Directory.Delete(stage, true);
            if (old == null)
            {
                File.Delete(list);
                made.Where(Directory.Exists).ToList().ForEach(Directory.Delete);
            }
            throw;
        }

        var now = files.Keys.Concat(directories.Select(d => d + "/")).ToHashSet(ProjectFile.Names);
        File.WriteAllLines(list, now.Union(old ?? []));
        DeleteOld((old ?? []).Except(now, ProjectFile.Names).ToLookup(f => f.EndsWith('/')));
        foreach (var directory in directories)
            Directory.CreateDirectory(Path.Combine(Output, directory));
        foreach (var path in files.Keys)
            File.Move(Path.Combine(stage, path), Path.Combine(Output, path), true);
        Directory.Delete(stage, true);
        File.WriteAllLines(list, now);
    }

    /// <summary>In Home, too: where a build writes its files first.</summary>
    const string Stage = "new";

    /// <summary>All directories that a path is in, without that of the program.</summary>
    static IEnumerable<string> Above(string path)
    {
        for (int end = path.LastIndexOf('/'); end > 0; end = path.LastIndexOf('/', end - 1))
            yield return path[..end];
    }

    static bool IsLink(string path) => new FileInfo(path).LinkTarget != null;

    /// <summary>Looks for files of others where this build has to write.</summary>
    /// <param name="old">What the last build has written.</param>
    void CheckPlaces(Files files, List<string> directories, HashSet<string> old)
    {
        const string Advice = "Move it away, or name another directory with -o. The program there is still the old one";
        var directorySet = directories.ToHashSet(ProjectFile.Names);
        foreach (var path in directories.Concat(files.Keys))
        {
            var place = Path.Combine(Output, path);
            bool directory = directorySet.Contains(path);
            if (directory && files.ContainsKey(path))
                throw new BuildError(null, 0, 0, $"{path} would be both a file and a directory of the program");
            if (IsLink(place))
                throw new BuildError(null, 0, 0, $"{place} is a link, which `boule build` did not make, and it does not write to other places. {Advice}");
            if (File.Exists(place) && !old.Contains(path))
                throw new BuildError(null, 0, 0, $"{place} is a file that `boule build` did not write. {Advice}");
            if (!directory && Directory.Exists(place)
                && Directory.EnumerateFileSystemEntries(place, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
                    .Any(f => IsLink(f) || !old.Contains(Path.GetRelativePath(Output, f).Replace('\\', '/') + (Directory.Exists(f) ? "/" : ""))))
                throw new BuildError(null, 0, 0, $"{place} is a directory with something in it that `boule build` did not write, and the program has a file of this name. {Advice}");
        }
    }

    /// <summary>Deletes what only the last build has written. What is behind a link belongs to somebody else.</summary>
    /// <param name="old">The files, and with true the directories.</param>
    void DeleteOld(ILookup<bool, string> old)
    {
        foreach (var file in old[false].Where(f => !IsBehindLink(f)).Select(f => Path.Combine(Output, f)).Where(File.Exists))
            File.Delete(file);
        foreach (var directory in old[true].Select(d => d.TrimEnd('/')).OrderByDescending(d => d.Length).Where(d => !IsBehindLink(d)).Select(d => Path.Combine(Output, d)))
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);

        bool IsBehindLink(string path) => Above(path).Append(path).Any(p => IsLink(Path.Combine(Output, p)));
    }
}
