using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Boule.Build;

/// <summary>
/// The .rbproj of a program, read without MSBuild. It only knows the part that a Ruby program needs. Everything else is an error, because leaving it out without a word
/// would make another program than <c>dotnet publish</c> does.
/// </summary>
sealed class ProjectFile
{
    const string UseDotnet = "`dotnet publish` of the .NET SDK can build this project";

    // bin and obj are where .NET writes, vendor/bundle is where Bundler installs gems for a single project, and bundled/gems is in the directory of a program that was
    // published. The same as in Boule.Sdk
    static readonly string[] NotByDefault = ["vendor/bundle/**", "**/bundled/gems/**", "bin/**", "obj/**", "**/.*/**"];

    readonly string path;
    readonly string output; // relative to Root, with a slash, or null if it is somewhere else
    readonly List<BuildError> errors;
    readonly List<BuildError> warnings;
    readonly List<string> notByDefault = [.. NotByDefault];
    readonly Lazy<List<string>> all;
    bool findRubyFiles = true,
        packGems = true,
        isProgram;

    /// <summary>With a slash at the end. All files are relative to it.</summary>
    public readonly string Root;
    public string Name;
    public string Version = "1.0.0";
    public string Gemfile;
    public string NetRbs;
    public bool EmbedSource = true,
        ListFiles = true,
        RbsChecks = true,
        InvariantGlobalization = true;
    public List<string> WithoutGroups = ["development", "test"];
    public readonly List<LibraryBuilder.Entry> Entries = [];
    public readonly HashSet<string> UncheckedGems = [];
    public readonly HashSet<string> NoWarn = [];
    public readonly List<string> RubyFiles = [];
    public readonly List<string> Content = [];

    /// <param name="output">Where the program is written. Files in there are never part of the project.</param>
    /// <param name="errors">Gets the mistakes in the project. If there are any, the rest of what this found is not complete.</param>
    public ProjectFile(string path, string output, List<BuildError> errors, List<BuildError> warnings)
    {
        this.path = path = Path.GetFullPath(path);
        this.errors = errors;
        this.warnings = warnings;
        Root = Path.GetDirectoryName(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        Name = Path.GetFileNameWithoutExtension(path);
        this.output = Path.GetRelativePath(Root, output).Replace('\\', '/') + "/";
        if (this.output.StartsWith("../") || Path.IsPathRooted(this.output))
            this.output = null;
        all = new(FindFiles);

        XElement project;
        try
        {
            project = XDocument.Load(path, LoadOptions.SetLineInfo).Root;
        }
        catch (XmlException e)
        {
            errors.Add(new(path, e.LineNumber, e.LinePosition, e.Message));
            return;
        }
        ReadRoot(project);
        LookForImports();

        NoText(project);
        // MSBuild reads all properties first, too
        foreach (var group in project.Elements())
            if (Is(group, "PropertyGroup"))
                ReadProperties(group);
            else if (!Is(group, "ItemGroup"))
                Unknown(group, $"<{group.Name.LocalName}>");
        if (!isProgram && errors.Count == 0)
            errors.Add(new(path, 0, 0, $"`boule build` makes programs, and this project is a library. Set <OutputType>Exe</OutputType> in a PropertyGroup for a program. {UseDotnet}"));
        if (findRubyFiles)
        {
            var others = FilesOfPrograms();
            RubyFiles.AddRange(Find("**/*.rb", project).Where(f => !notByDefault.Any(p => Matches(p, f)) && !others.Contains(f)).Where(IsRegular));
        }
        foreach (var group in project.Elements().Where(e => Is(e, "ItemGroup")))
        {
            OnlyAttributes(group);
            NoText(group);
            foreach (var item in group.Elements())
                ReadItem(item);
        }

        RubyFiles.AddRange(Entries.Select(e => e.File).Where(f => !Has(RubyFiles, f)).Distinct().ToList());
        if (Entries.Count == 0 && errors.Count == 0)
            errors.Add(new(path, 0, 0, "Which file does the program start with? Add it to an ItemGroup of the project, such as <RubyEntry Include=\"main.rb\" />."));
        if (!packGems)
            Gemfile = null;
        else if (Gemfile == null && File.Exists(Root + "Gemfile"))
            Gemfile = "Gemfile";
    }

    void ReadRoot(XElement project)
    {
        if (!Is(project, "Project"))
        {
            errors.Add(At(project, "this is no project file: it has to start with <Project Sdk=\"Boule.Sdk/...\">"));
            return;
        }
        var named = project.Attribute("Sdk")?.Value.Trim(' ', ';');
        var sdk = named?.Split('/');
        if (named?.Contains(';') == true)
            Unknown(project.Attribute("Sdk"), "several SDKs");
        else if (sdk?[0].Trim() != "Boule.Sdk")
            errors.Add(At(project, $"`boule build` only reads projects with <Project Sdk=\"Boule.Sdk/{Runtime.RT.PackageVersion}\">. {UseDotnet}, whatever it imports"));
        else if (sdk.Length > 1 && sdk[1].Trim() != Runtime.RT.PackageVersion)
            warnings.Add(new(path, Line(project), Column(project), $"the project names Boule {sdk[1].Trim()}, but `boule build` takes the version it belongs to, {Runtime.RT.PackageVersion}", "BOULE0009"));
        OnlyAttributes(project, "Sdk");
    }

    /// <summary>MSBuild reads these files by itself, also from the directories above.</summary>
    void LookForImports()
    {
        foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets" })
            for (var directory = new DirectoryInfo(Root); directory != null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, name)))
                {
                    warnings.Add(new(Path.Combine(directory.FullName, name), 0, 0, "`boule build` does not read this file. `dotnet publish` does", "BOULE0009"));
                    break;
                }
    }

    void ReadProperties(XElement group)
    {
        OnlyAttributes(group);
        NoText(group);
        foreach (var property in group.Elements())
        {
            OnlyAttributes(property);
            if (property.HasElements)
            {
                Unknown(property.Elements().First(), $"<{property.Elements().First().Name.LocalName}>");
                continue;
            }
            var name = property.Name.LocalName;
            var value = property.Value.Trim();
            if (name.ToLowerInvariant() is "defaultitemexcludes" or "nowarn")
                value = value.Replace($"$({name})", "", StringComparison.OrdinalIgnoreCase); // that they add to what there is, is usual, and always so here
            if (!IsPlain(property, value))
                continue;
            switch (name.ToLowerInvariant())
            {
                case "outputtype":
                    isProgram = value.Equals("Exe", StringComparison.OrdinalIgnoreCase);
                    if (!isProgram)
                        errors.Add(At(property, $"`boule build` makes programs, so OutputType has to be Exe, not {value}. {UseDotnet}"));
                    break;
                case "targetframework":
                    var ours = $"net{Environment.Version.Major}.{Environment.Version.Minor}";
                    if (!value.Equals(ours, StringComparison.OrdinalIgnoreCase))
                        errors.Add(At(property, $"the .NET that `boule build` puts into the program is {ours}, not {value}"));
                    break;
                case "assemblyname":
                    if (value == "" || value.AsSpan().ContainsAny("/\\:*?\"<>|"))
                        errors.Add(At(property, "AssemblyName has to be the name of a file, without .dll"));
                    Name = value;
                    break;
                case "version":
                    if (!Regex.IsMatch(value, @"^\d{1,5}(\.\d{1,5}){1,3}([-+][0-9A-Za-z.+-]+)?$"))
                        errors.Add(At(property, $"{value} is no version. It has the form 1.2.3 or 1.2.3-beta"));
                    Version = value;
                    break;
                case "gemfile":
                    Gemfile = value == "" ? null : Relative(property, value);
                    break;
                case "nettypesrbs":
                    NetRbs = value;
                    break;
                case "bundlewithout":
                    WithoutGroups = [.. value.Split([';', ',', ' ', ':'], StringSplitOptions.RemoveEmptyEntries)];
                    break;
                case "defaultitemexcludes":
                    notByDefault.AddRange(Patterns(property, value));
                    break;
                case "nowarn":
                    NoWarn.UnionWith(value.Split([';', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                    break;
                case "enabledefaultrubyitems":
                    ReadBool(ref findRubyFiles);
                    break;
                case "packgems":
                    ReadBool(ref packGems);
                    break;
                case "embedrubysource":
                    ReadBool(ref EmbedSource);
                    break;
                case "listpackedfiles":
                    ReadBool(ref ListFiles);
                    break;
                case "rbschecks":
                    ReadBool(ref RbsChecks);
                    break;
                case "invariantglobalization":
                    ReadBool(ref InvariantGlobalization);
                    break;
                case "selfcontained":
                    var contained = true;
                    ReadBool(ref contained);
                    if (!contained)
                        errors.Add(At(property, $"`boule build` always puts .NET into the program. {UseDotnet}"));
                    break;
                case "rubymain":
                    errors.Add(At(property, "RubyMain is for libraries. A program starts with its RubyEntry."));
                    break;
                default:
                    Unknown(property, $"the property {name}");
                    break;
            }

            void ReadBool(ref bool to)
            {
                if (value.Equals("true", StringComparison.OrdinalIgnoreCase))
                    to = true;
                else if (value.Equals("false", StringComparison.OrdinalIgnoreCase))
                    to = false;
                else
                    errors.Add(At(property, $"{name} is true or false, not {(value == "" ? "empty" : value)}"));
            }
        }
    }

    void ReadItem(XElement item)
    {
        var kind = item.Name.LocalName.ToLowerInvariant();
        if (kind is not ("rubyentry" or "rubycompile" or "content" or "rbsuncheckedgem"))
        {
            Unknown(item, $"<{item.Name.LocalName}>");
            return;
        }
        NoText(item);
        // MSBuild takes both forms: Launcher="x" and <Launcher>x</Launcher>
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in item.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value, Node: (XObject)a))
            .Concat(item.Elements().Select(e => (e.Name, e.Value, Node: (XObject)e))))
        {
            var name = x.Name.LocalName;
            if (x.Node is XElement element && (element.HasAttributes || element.HasElements)
                || !name.Equals("Include", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("Exclude", StringComparison.OrdinalIgnoreCase)
                    && !(name.Equals("Remove", StringComparison.OrdinalIgnoreCase) && kind != "rubyentry")
                    && !(name.ToLowerInvariant() is "launcher" or "allowdaemon" && kind == "rubyentry")
                    && !(name.Equals("CopyToOutputDirectory", StringComparison.OrdinalIgnoreCase) && kind == "content"))
                Unknown(x.Node, $"{name} at <{item.Name.LocalName}>");
            else if (IsPlain(x.Node, x.Value))
                values[name] = x.Value.Trim();
            else
                return;
        }
        var include = values.GetValueOrDefault("Include");
        var remove = values.GetValueOrDefault("Remove");
        if ((include == null) == (remove == null))
        {
            errors.Add(At(item, $"<{item.Name.LocalName}> needs Include{(kind == "rubyentry" ? "" : " or Remove")}{(include == null ? "" : ", not both")}"));
            return;
        }
        if (remove != null && values.Keys.FirstOrDefault(k => !k.Equals("Remove", StringComparison.OrdinalIgnoreCase)) is { } extra)
        {
            Unknown(item, $"{extra} together with Remove");
            return;
        }
        if (kind == "rbsuncheckedgem")
        {
            var names = (include ?? remove).Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (remove == null)
                UncheckedGems.UnionWith(names);
            else
                UncheckedGems.ExceptWith(names);
            return;
        }
        var files = kind == "content" ? Content : RubyFiles;
        if (remove != null)
        {
            var patterns = Patterns(item, remove).ToList();
            files.RemoveAll(f => patterns.Any(p => Matches(p, f)));
            return;
        }
        var exclude = Patterns(item, values.GetValueOrDefault("Exclude") ?? "").ToList();
        var found = Patterns(item, include).SelectMany(p => Find(p, item)).Where(f => !exclude.Any(p => Matches(p, f))).Where(IsRegular);
        switch (kind)
        {
            case "rubyentry":
                var launcher = values.GetValueOrDefault("Launcher");
                var daemon = values.GetValueOrDefault("AllowDaemon") ?? "";
                if (daemon.ToLowerInvariant() is not ("true" or "false" or ""))
                    errors.Add(At(item, $"AllowDaemon is true or false, not {daemon}"));
                Entries.AddRange(found.Select(f => new LibraryBuilder.Entry(f, launcher is "" ? null : launcher, daemon.Equals("true", StringComparison.OrdinalIgnoreCase))));
                break;
            case "content":
                var copy = values.GetValueOrDefault("CopyToOutputDirectory") ?? "PreserveNewest";
                if (copy.ToLowerInvariant() is not ("never" or "always" or "preservenewest" or "ifdifferent"))
                    errors.Add(At(item, $"CopyToOutputDirectory is PreserveNewest or Never, not {copy}"));
                foreach (var file in found.ToList())
                    if (!copy.Equals("Never", StringComparison.OrdinalIgnoreCase) && !Has(files, file))
                        files.Add(file);
                break;
            default:
                files.AddRange(found.Where(f => !Has(files, f)).Distinct().ToList());
                break;
        }
    }

    /// <summary>Compares names of files, as the disks that a system usually has do.</summary>
    public static readonly StringComparer Names = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    static bool Has(List<string> files, string file) => files.Contains(file, Names);

    static bool Is(XElement element, string name) => element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reports all other attributes, above all Condition.</summary>
    void OnlyAttributes(XElement element, params string[] names)
    {
        foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration && !names.Contains(a.Name.LocalName)))
            Unknown(attribute, $"{attribute.Name.LocalName} at <{element.Name.LocalName}>");
    }

    void NoText(XElement element)
    {
        if (element.Nodes().OfType<XText>().FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Value)) is { } text)
            errors.Add(At(text, $"there is text in <{element.Name.LocalName}>: {text.Value.Trim()}"));
    }

    void Unknown(XObject at, string what) => errors.Add(At(at, $"`boule build` does not support {what}. {UseDotnet}"));

    BuildError At(XObject at, string message) => new(path, Line(at), Column(at), message);

    static int Line(IXmlLineInfo at) => at.HasLineInfo() ? at.LineNumber : 0;

    static int Column(IXmlLineInfo at) => at.LinePosition;

    /// <summary>Whether a value means what it says, and MSBuild would not first calculate it.</summary>
    bool IsPlain(XObject at, string value)
    {
        var special = Regex.Match(value, @"\$\([^)]*\)?|@\([^)]*\)?|%\([^)]*\)?|%[0-9A-Fa-f]{2}");
        if (special.Success)
            Unknown(at, special.Value);
        return !special.Success;
    }

    /// <summary>The parts of a list with semicolons, relative to the project.</summary>
    IEnumerable<string> Patterns(XObject at, string list) =>
        list.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(p => Relative(at, p)).Where(p => p != null);

    string Relative(XObject at, string file)
    {
        var parts = new List<string>();
        file = file.Replace('\\', '/');
        var root = Root.Replace('\\', '/');
        if (file.StartsWith(root, StringComparison.Ordinal))
            file = file[root.Length..];
        bool outside = Path.IsPathRooted(file);
        foreach (var part in file.Split('/'))
            if (part == ".." && parts.Count > 0 && !parts.Contains("**"))
                parts.RemoveAt(parts.Count - 1);
            else if (part == "..")
                outside = true;
            else if (part is not ("" or "."))
                parts.Add(part);
        if (outside)
            errors.Add(At(at, $"{file} is outside the project's directory, which `boule build` does not support. {UseDotnet}"));
        else if (parts.Find(p => p.Contains("**") && p != "**") is { } wrong)
            errors.Add(At(at, $"{wrong}: ** has to be a whole directory, as in {wrong.Replace("**", "**/*")}"));
        else
            return string.Join('/', parts);
        return null;
    }

    /// <summary>The files that a pattern means. A name without wildcards has to exist.</summary>
    IEnumerable<string> Find(string pattern, XObject at)
    {
        if (pattern.AsSpan().IndexOfAny('*', '?') is >= 0 and var wild)
        {
            // the directories before the first wildcard are those of the disk, also for MSBuild
            var start = pattern[..(pattern.LastIndexOf('/', wild) + 1)];
            return all.Value.Where(f => f.Length > start.Length && Names.Equals(f[..start.Length], start) && Matches(pattern, f));
        }
        if (Runtime.FileStatus.OnDisk(Root + pattern, false).Error == 0 && !Directory.Exists(Root + pattern))
            return [pattern];
        errors.Add(At(at, Directory.Exists(Root + pattern) ? $"{pattern} is a directory. {pattern}/** names all files in it" : $"there is no file {pattern}"));
        return [];
    }

    /// <summary>Reports what cannot be read like a file. Reading a pipe would wait forever.</summary>
    bool IsRegular(string file)
    {
        var status = Runtime.FileStatus.OnDisk(Root + file, true);
        if (status.Error == 0 && status.Kind == Runtime.FileStatus.RegularFile)
            return true;
        errors.Add(new(Root + file, 0, 0, (status.Error != 0 ? "this is a link to a file that is not there" : "this is no file, but a pipe, a socket or a device") + ". Exclude it"));
        return false;
    }

    readonly Dictionary<string, Regex> patterns = [];

    /// <summary>MSBuild does not look at the case of names on any system.</summary>
    bool Matches(string pattern, string file)
    {
        if (!patterns.TryGetValue(pattern, out var regex))
        {
            var parts = pattern.Split('/');
            var text = string.Concat(parts.Select((p, i) =>
                p == "**" ? (i == parts.Length - 1 ? ".*" : "(?:[^/]+/)*")
                : (p == "*.*" ? "[^/]*" : Regex.Escape(p).Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]")) + (i == parts.Length - 1 ? "" : "/")));
            patterns[pattern] = regex = new($@"\A{text}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        }
        return regex.IsMatch(file);
    }

    /// <summary>
    /// The files of programs that were built into other directories of the project: Boule's own Ruby files, the gems, and what `boule build` has listed.
    /// Others in there are the user's. Boule.Sdk has the same in the target LeaveOutPrograms.
    /// </summary>
    HashSet<string> FilesOfPrograms()
    {
        const string marker = "boule.rubylib.dll", home = "vendor/boule/";
        var found = new HashSet<string>(Names);
        foreach (var program in all.Value.Where(f => f == marker || f.EndsWith("/" + marker, StringComparison.Ordinal)))
        {
            var directory = program[..^marker.Length];
            found.UnionWith(all.Value.Where(f => f.StartsWith(directory + "rubylib/", StringComparison.Ordinal) || f.StartsWith(directory + home + "gems/", StringComparison.Ordinal) || f == directory + "prelude.rb"));
            if (directory != home && !directory.EndsWith("/" + home, StringComparison.Ordinal))
                continue;
            found.UnionWith(all.Value.Where(f => f.StartsWith(directory + "gems/", StringComparison.Ordinal)));
            var top = directory[..^home.Length];
            // the project itself is not a program that was built there
            if (top != "" && File.Exists(Root + directory + ProgramBuilder.ListFile))
                found.UnionWith(File.ReadAllLines(Root + directory + ProgramBuilder.ListFile).Select(f => top + f.Replace('\\', '/')));
        }
        return found;
    }

    List<string> FindFiles()
    {
        var files = new List<string>();
        Add("", []);
        files.Sort(StringComparer.Ordinal);
        return files;

        void Add(string directory, List<string> above)
        {
            // a link to a directory above would never end
            var real = Runtime.RT.RealPath(Root + directory);
            if (directory == output || above.Contains(real))
                return;
            foreach (var entry in new DirectoryInfo(Root + directory).EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }))
                if (Directory.Exists(entry.FullName))
                    Add(directory + entry.Name + "/", [.. above, real]);
                else
                    files.Add(directory + entry.Name);
        }
    }
}
