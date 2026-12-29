using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using Boule.CompilerServices;
using Boule.Runtime;
using Boule.Verneuil;

namespace Boule.Build;

/// <summary>Builds a Ruby project into a DLL that C#, F# and other .NET languages can reference, or into a program.</summary>
public sealed class LibraryBuilder
{
    public string Output;

    /// <summary>The project's directory. Files keep their path relative to it.</summary>
    public string Root = ".";

    /// <summary>For a program: the files that it can start with, like CRuby's `ruby`. The DLL then has a Main method.</summary>
    public List<Entry> Entries = [];

    /// <param name="File">A Ruby file of the project.</param>
    /// <param name="Launcher">
    /// The program that runs it: a path relative to the DLL, without .exe. By default that of the file in the project, without .rb.
    /// </param>
    /// <param name="AllowDaemon">Whether it may call Process.daemon, for which it has a second process from the start.</param>
    public sealed record Entry(string File, string Launcher = null, bool AllowDaemon = false);

    /// <summary>For a library: the file to run first; it requires the others. By default the one named like the DLL.</summary>
    public string Main;
    public List<string> Files = [];

    /// <summary>Reference assemblies, or directories of them. By default those of an installed .NET SDK.</summary>
    public List<string> References = [];

    /// <summary>Whether to put the Ruby source into the DLL, which lets versions of Boule run it that do not support its IL.</summary>
    public bool EmbedSource = true;

    /// <summary>Whether the program sees its Ruby files with Dir and File, although they are only in the DLL.</summary>
    public bool ListFiles = true;

    /// <summary>Whether methods check their arguments and what they return against their RBS types, also when Ruby calls them.</summary>
    public bool RbsChecks = true;

    /// <summary>The names of gems whose methods do not, although others do. Those that the project does not use do not matter.</summary>
    public HashSet<string> UncheckedGems = [];

    /// <summary>
    /// Where to write RBS declarations of the .NET types that the project uses, for tools such as Steep. None by default.
    /// </summary>
    public string NetRbs;

    /// <summary>A Gemfile, next to its lockfile. The gems it names go into the DLL. None by default.</summary>
    public string Gemfile;

    /// <summary>For a program: where to write the files of its gems, for <see cref="PackedGems.BesideProgram"/>. Without it they go into the DLL.</summary>
    public string GemDirectory;

    /// <summary>Where to write the names of all files that the gems and the Gemfile consist of, one in each line. The build has to run again when one of them changes.</summary>
    public string GemList;

    /// <summary>What a program is built for, such as linux-x64. By default anything.</summary>
    public string RuntimeIdentifier;

    /// <summary>Groups of the Gemfile whose gems stay out.</summary>
    public List<string> WithoutGroups = ["development", "test"];

    /// <summary>Codes of warnings that are not written, such as BOULE0007. MSBuild leaves them out itself.</summary>
    public HashSet<string> NoWarn = [];
    public string Version = "1.0.0.0",
        FileVersion,
        InformationalVersion,
        TargetFramework;

    /// <summary>Writes mistakes in the project to <paramref name="log"/>. Needs a started runtime.</summary>
    /// <returns>Whether the DLL was written.</returns>
    public bool Build(TextWriter log)
    {
        List<BuildError> errors = [],
            warnings = [];
        List<string> notes = [];
        try
        {
            var bytes = Build(errors, warnings, notes);
            warnings.Where(w => !NoWarn.Contains(w.Warning)).ToList().ForEach(log.WriteLine);
            notes.ForEach(log.WriteLine);
            if (errors.Count == 0)
            {
                Compiler.WriteOutput(Output, bytes);
                return true;
            }
        }
        catch (BuildError e)
        {
            errors.Add(e);
        }
        catch (IOException e)
        {
            errors.Add(new(null, 0, 0, e.Message));
        }
        errors.ForEach(e => log.WriteLine(e));
        return false;
    }

    byte[] Build(List<BuildError> errors, List<BuildError> warnings, List<string> notes)
    {
        var name = Path.GetFileNameWithoutExtension(Output);
        var contents = new LibraryContents { RbsChecks = RbsChecks, ListsFiles = ListFiles, UncheckedGems = UncheckedGems };
        var resources = new List<(string Name, byte[] Bytes)>();
        var exports = new ExportedType("", "");
        var root = Path.GetFullPath(Root);
        var gems = Gemfile == null ? null : new GemPacker(name, root, Gemfile, WithoutGroups);
        var paths = Files
            .Where(f => gems?.Contains(Path.GetFullPath(f)) != true)
            .Select(f => (Full: Path.GetFullPath(f), Relative: RelativeTo(root, f)))
            .OrderBy(f => f.Relative, StringComparer.Ordinal)
            .ToList();
        contents.Files = [.. paths.Select(f => f.Relative)];
        foreach (var entry in Entries)
            contents.Entries.Add(FindEntry(root, name, entry, contents));
        contents.Main = Entries.Count > 0 ? contents.Entries[0].File : FindMain(root, name, contents.Files);

        var references = FindReferences().ToList();
        using var context = new MetadataLoadContext(new PathAssemblyResolver(references), "System.Runtime");
        var types = new PublicTypes(context);
        var netTypes = new NetTypes(context, references);
        var names = new TypeNames(netTypes, types.Clr);

        var parsed = new List<(string Full, string Relative, byte[] Source, ProgramNode Program, List<(int, int)> Comments)>();
        foreach (var (full, relative) in paths)
        {
            if (!File.Exists(full))
            {
                errors.Add(new(full, 0, 0, (Directory.Exists(full) ? "this is a directory, not a file" : "there is no such file")
                    + (contents.Entries.Any(e => e.File == relative) ? "; RubyEntry in the project names the files that the program starts with" : "")));
                continue;
            }
            var source = File.ReadAllBytes(full);
            if (contents.Entries.Any(e => e.File == relative) && IsForAnotherProgram(source))
            {
                errors.Add(new(full, 1, 1, $"this is not a Ruby program. Leave it out: <RubyEntry Include=\"...\" Exclude=\"{relative}\" />"));
                continue;
            }
            var comments = new List<(int, int)>();
            try
            {
                var program = Loader.Parse(source, full, comments: comments);
                parsed.Add((full, relative, source, program, comments));
                names.AddConstants(program); // those of one file are known in all
            }
            catch (RubyError e)
            {
                errors.Add(
                    SyntaxErrors.First(e) is var (line, column, text)
                        ? new(full, line, column, text)
                        : SyntaxError(full, RT.ExcMsg(e.Exc))
                );
            }
        }
        if (errors.Count > 0) // types may need a constant from a file that cannot be read
            return null;
        if (NetRbs != null)
        {
            var declarations = new NetDeclarations(netTypes);
            foreach (var file in parsed)
                declarations.AddUsed(file.Program, file.Source, file.Comments, names);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(NetRbs)));
            File.WriteAllText(NetRbs, declarations.Write());
        }
        foreach (var (full, relative, source, program, comments) in parsed)
        {
            ExportReader.Read(full, source, program, comments, names, exports, errors, warnings);
            if (RbsChecks)
                MethodTypes.Attach(
                    program,
                    source,
                    comments,
                    (line, text) =>
                    {
                        if (!errors.Any(e => e.IsAt(full, line)))
                            warnings.Add(new(full, line, 1, text, "BOULE0006"));
                    },
                    // the file with the short name of a .NET type may not have run when the method does
                    (type, modules) =>
                        modules.Aggregate(Scope.Top, (scope, m) => scope?.Inside((m as ClassNode)?.constant_path ?? ((ModuleNode)m).constant_path)) is { } scope
                        && names.Resolve(type, scope) is var full
                        && full.StartsWith("DotNet::")
                            ? "::" + full
                            : type
                );

            var file = (Entries.Count > 0 ? LibraryContents.ProgramRoot(name) : LibraryContents.VirtualRoot(name)) + relative;
            if (contents.Entries.Any(e => e.File == relative))
            {
                if (program.Data >= 0)
                    resources.Add((LibraryContents.Data + relative, source[program.Data..]));
                Compiler.KeepTopLevel(program, source);
            }
            var il = new MemoryStream();
            try
            {
                Compiler.CompileTo(program, file, il, $"{name}/{relative}", pdb: true, sourcePath: full, exact: EmbedSource);
                resources.Add((LibraryContents.IL + relative, il.ToArray()));
                if (!EmbedSource)
                    warnings.AddRange(Compiler.StringsWithoutVariables(program).Select(w => new BuildError(full, w.Line, 1, w.Warning, "BOULE0004")));
            }
            catch (Exception e) when (e is NotSupportedException or ImageFormatLimitationException)
            {
                if (!EmbedSource)
                    errors.Add(
                        new(full, 0, 0, "a file that uses eval, binding or local_variables needs its source in the DLL")
                    );
            }
            if (EmbedSource)
                resources.Add((LibraryContents.Source + relative, source));
        }
        if (errors.Count > 0)
            return null;

        ListExports(exports, contents, errors);
        if (errors.Count > 0)
            return null;
        gems?.Pack(contents, resources, warnings, notes, GemDirectory == null ? null : Path.GetFullPath(GemDirectory), RuntimeIdentifier);
        if (GemList != null)
            File.WriteAllLines(GemList, gems?.Inputs ?? []);
        resources.Add((LibraryContents.ResourceName, contents.Write()));
        if (Entries.Any(e => e.AllowDaemon))
            resources.Add((LibraryContents.Daemons, Encoding.UTF8.GetBytes(string.Join('\n', contents.Entries.Where((_, i) => Entries[i].AllowDaemon).Select(e => e.Launcher)))));
        var assembly = types.Emit(new AssemblyName { Name = name, Version = System.Version.Parse(Version) }, exports, Entries.Count > 0, out var main);
        return Write(assembly, context, resources, main);
    }

    static string RelativeTo(string root, string file)
    {
        var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        return relative.StartsWith("../") || Path.IsPathRooted(relative)
            ? throw new BuildError(file, 0, 0, "the file is outside the project's directory")
            : relative;
    }

    static string PartOf(string root, string file, List<string> files)
    {
        var relative = RelativeTo(root, Path.Combine(root, file));
        return files.Contains(relative) ? relative : throw new BuildError(null, 0, 0, $"the main file {file} is not part of the project");
    }

    /// <summary>Whether the file names another program than ruby or boule in its first line, such as a shell script in bin.</summary>
    static bool IsForAnotherProgram(ReadOnlySpan<byte> source)
    {
        var line = source[..(source.IndexOf((byte)'\n') is >= 0 and var end ? end : source.Length)];
        return line.StartsWith("#!"u8) && line.IndexOf("ruby"u8) < 0 && line.IndexOf("boule"u8) < 0;
    }

    /// <param name="contents">With the entries before it.</param>
    static (string Launcher, string File) FindEntry(string root, string name, Entry entry, LibraryContents contents)
    {
        var file = PartOf(root, entry.File, contents.Files);
        var launcher = (entry.Launcher ?? (file.EndsWith(".rb") ? file[..^3] : file)).Replace('\\', '/');
        var problem =
            launcher.Split('/').Any(part => part.Trim() is "" or "." or "..") || Path.IsPathRooted(launcher) ? "has to be a path inside the program's directory"
            : contents.Entries.Find(e => e.Launcher.Equals(launcher, StringComparison.OrdinalIgnoreCase)).File is { } other ? $"is already that of {other}"
            : contents.Entries.Any(e => IsBelow(launcher, e.Launcher) || IsBelow(e.Launcher, launcher)) || contents.Files.Any(f => IsBelow(f, launcher))
                ? "would be where the program has a directory"
            : new[] { ".dll", ".deps.json", ".runtimeconfig.json" }.Any(end => launcher.Equals(name + end, StringComparison.OrdinalIgnoreCase))
                ? "is the name of another file of the program"
            : null;
        return problem == null
            ? (launcher, file)
            : throw new BuildError(
                null,
                0,
                0,
                $"the launcher {launcher} of {file} {problem}. Give it another name: <RubyEntry Include=\"{file}\" Launcher=\"...\" />"
            );

        static bool IsBelow(string path, string directory) => path.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase);
    }

    string FindMain(string root, string name, List<string> files)
    {
        if (Main != null)
            return PartOf(root, Main, files);
        static string Plain(string s) => s.Replace("_", "").Replace("-", "").Replace(".", "").ToLowerInvariant();
        return files.Count == 1
            ? files[0]
            : files.Find(f => !f.Contains('/') && Plain(Path.GetFileNameWithoutExtension(f)) == Plain(name))
                ?? throw new BuildError(
                    null,
                    0,
                    0,
                    $"which file is to run first? Name it like the project ({name}), or set RubyMain in the project"
                );
    }

    // a mistake in a Regexp literal has the form "file:line: message"
    static BuildError SyntaxError(string file, string message)
    {
        var rest = message.StartsWith(file + ":") ? message[(file.Length + 1)..] : message;
        int colon = rest.IndexOf(": ");
        return colon > 0 && int.TryParse(rest[..colon], out int line)
            ? new(file, line, 1, rest[(colon + 2)..])
            : new(file, 0, 0, message);
    }

    static void ListExports(ExportedType type, LibraryContents contents, List<BuildError> errors)
    {
        foreach (var method in type.Methods.GroupBy(m => m.RubyName))
            contents.Exports.Add(
                (
                    type.Path,
                    method.Key,
                    method.Min(m => m.Parameters.Length),
                    method.Max(m => m.Parameters.Length)
                )
            );
        foreach (var nested in type.Nested.Where(t => !t.IsEmpty))
        {
            if (type.Methods.Find(m => m.Name == nested.Name) is { } method)
                errors.Add(
                    new(null, 0, 0, $"{type.Path}.{method.RubyName} and {nested.Path} would have the same name in .NET")
                );
            ListExports(nested, contents, errors);
        }
    }

    byte[] Write(
        PersistedAssemblyBuilder assembly,
        MetadataLoadContext references,
        List<(string Name, byte[] Bytes)> resources,
        MethodInfo main
    )
    {
        void Describe(string attribute, string value)
        {
            if (string.IsNullOrEmpty(value))
                return;
            var blob = new BlobBuilder(); // CustomAttributeBuilder does not accept strings from reference assemblies
            blob.WriteUInt16(1);
            blob.WriteSerializedString(value);
            blob.WriteUInt16(0);
            var core = references.CoreAssembly;
            assembly.SetCustomAttribute(
                core.GetType(attribute, true).GetConstructor([core.GetType("System.String")]),
                blob.ToArray()
            );
        }
        Describe("System.Runtime.Versioning.TargetFrameworkAttribute", TargetFramework);
        Describe("System.Reflection.AssemblyFileVersionAttribute", FileVersion);
        Describe("System.Reflection.AssemblyInformationalVersionAttribute", InformationalVersion);

        var metadata = assembly.GenerateMetadata(out var il, out var fieldData);
        var data = new BlobBuilder();
        foreach (var (resource, bytes) in resources)
        {
            data.Align(8);
            metadata.AddManifestResource(
                ManifestResourceAttributes.Public,
                metadata.GetOrAddString(resource),
                default,
                (uint)data.Count
            );
            data.WriteInt32(bytes.Length);
            data.WriteBytes(bytes);
        }
        var pe = new BlobBuilder();
        new ManagedPEBuilder(
            new PEHeaderBuilder(imageCharacteristics: main == null ? Characteristics.Dll | Characteristics.ExecutableImage : Characteristics.ExecutableImage),
            new MetadataRootBuilder(metadata),
            il,
            mappedFieldData: fieldData,
            managedResources: data,
            entryPoint: main == null ? default : MetadataTokens.MethodDefinitionHandle(main.MetadataToken)
        ).Serialize(pe);
        return pe.ToArray();
    }

    IEnumerable<string> FindReferences()
    {
        var given = References.SelectMany(r => Directory.Exists(r) ? Directory.GetFiles(r, "*.dll") : [r]).ToList();
        bool Has(string assembly) => given.Any(f => Path.GetFileNameWithoutExtension(f) == assembly);
        if (!Has("System.Runtime"))
        {
            // <dotnet>/shared/Microsoft.NETCore.App/<version>/ is where we run
            var dotnet = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location), "../../.."));
            var framework = $"net{Environment.Version.Major}.{Environment.Version.Minor}";
            var packs = Path.Combine(dotnet, "packs", "Microsoft.NETCore.App.Ref");
            var pack = Directory.Exists(packs)
                ? Directory
                    .GetDirectories(packs)
                    .Select(d => Path.Combine(d, "ref", framework))
                    .Where(Directory.Exists)
                    .OrderBy(d => d, StringComparer.Ordinal)
                    .LastOrDefault()
                : null;
            given.AddRange(
                pack != null
                    ? Directory.GetFiles(pack, "*.dll")
                    : throw new BuildError(null, 0, 0, "no .NET SDK found; pass its reference assemblies with --reference")
            );
        }
        foreach (var ours in new[] { typeof(RubyModule), typeof(RT) })
            if (!Has(ours.Assembly.GetName().Name))
                given.Add(ours.Assembly.Location);
        // the same assembly may come from two places
        return given.DistinctBy(Path.GetFileName);
    }
}
