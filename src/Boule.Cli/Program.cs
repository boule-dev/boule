using System.Diagnostics;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using Boule.Build;
using Boule.Runtime;
using Boule.Verneuil;

namespace Boule.Cli;

static class Program
{
    const string Usage = """
        Boule: Ruby 4 for .NET

        usage:
          boule [options] <file.rb|file.dll> [arguments]
          boule [options] -e <code> [arguments]
          boule run [options] <file.rb|file.dll> [arguments]
          boule build [--no-rbs-checks[=<gem>]] [<project.rbproj>] [-o <directory>]
          boule build [--no-rbs-checks[=<gem>]] <file.rb> [-o <file.dll>]
          boule build --library -o <file.dll> [options] <file.rb>...
          boule gem <command> [arguments]
          boule bundle [command] [arguments]
          boule irb [options] [file.rb] [arguments]
          boule version

        The first two are like CRuby's `ruby`, with these of its options:
          -e <code>              runs this instead of a file; - as the file is standard input
          -r <library>           requires a library first
          -I <directory>         puts a directory in front of $LOAD_PATH
          -n, -p, -a, -l, -F, -0 run the code for each line of the input, as in CRuby
          -i[<suffix>]           what is printed replaces the files that are read; with a suffix, the originals stay under another name
          -c                     only checks the syntax
          -s                     makes global variables of the options after the program's name
          -S                     searches the program in RUBYPATH and PATH, and then among those of installed gems and of Boule's own, such as rake, rdoc and typeprof
          -x[directory]          skips what is in front of the line #!ruby
          -C <directory>         works in this directory
          -E <external>[:<internal>], -U, -K
          -w, -W[level], -W:[no-]<category>, -v, --version, -d
          --enable, --disable    gems, rubyopt, frozen-string-literal
          --backtrace-limit <number>
          --debug                Boule's own: unoptimised, with symbols for a .NET debugger
          --no-rbs-checks[=<gem>] Boule's own, see below
          --allow-daemon         Boule's own: the program may call Process.daemon, for which it has a second process from the start
        The environment variables RUBYOPT, RUBYLIB and RUBYPATH work as in CRuby.

        boule gem and boule bundle are CRuby's RubyGems and Bundler. They compile C extensions if clang and make are installed;
        gems that need more of CRuby's C API than Boule has are installed without.

        Methods with an RBS type raise a TypeError when an argument or what they return does not fit it. --no-rbs-checks turns that off,
        and --no-rbs-checks=<gem> only for one gem. It can be given several times, for more gems.

        boule build makes the program of a .rbproj, by default the one in this directory, with everything it needs, also .NET. The .NET SDK is
        not needed. The program goes into the directory out next to the project, or that of -o. boule build <file.rb> only makes a DLL for boule run.

        options of build --library, which makes a DLL that C# and F# can reference:
          --main <file.rb>       the file to run first, by default the one named like the DLL
          --entry <file.rb>      makes a program instead, which is what this file does; several of them make several programs
          --launcher <path>      what runs the --entry before it, relative to the DLL; by default its path without .rb
          --allow-daemon <true or false> whether the --entry before it may call Process.daemon
          --root <directory>     what require_relative and __FILE__ start from, by default the current directory
          --gemfile <file>       packs the gems of a Gemfile into the DLL
          --gems <directory>     for a program: writes the gems into this empty directory instead; they belong into vendor/boule/gems next to the DLL
          --gem-list <file>      writes the names of all files that the gems consist of, for build systems
          --runtime <name>       what a program is for, such as linux-x64; warns about gems with machine code for another system
          --without <groups>     groups of the Gemfile to leave out, by default development,test
          --reference <path>     a .NET reference assembly, or a directory of them
          --net-rbs <file.rbs>   write RBS declarations of the .NET types used, for tools such as Steep
          --no-source            do not put the Ruby source into the DLL
          --no-file-list         Dir and File do not find the Ruby files that are only in the DLL
          --no-rbs-checks[=<gem>] methods do not check their RBS types when they run, or not those of one gem
          --version <1.2.3.4>    also --file-version, --informational-version, --framework
          @<file>                read arguments from a file, one per line
        """;

    static int Main(string[] args)
    {
        if (args.Length == 0 && !Console.IsInputRedirected || args is ["help" or "-h" or "--help", ..])
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        if (args is ["version", ..])
        {
            Console.WriteLine(
                $"boule {RT.EngineVersion} (targets Ruby {RT.RubyVersion}, .NET {Environment.Version})"
            );
            return 0;
        }
        int status = RT.RunProgram(() => Command(args));
        if (Compiler.Unsup.Count > 0)
            RT.Report("unsupported nodes: " + string.Join(",", Compiler.Unsup) + "\n");
        return status;
    }

    static int Command(string[] args)
    {
        while (args.Length > 1 && args[0] == "build" && (args[1] == "--no-rbs-checks" || GemIn(args[1]) != null))
        {
            if (GemIn(args[1]) is { } gem)
                Compiler.UncheckedGems.Add(gem);
            else
                Compiler.RbsChecks = false;
            args = ["build", .. args[2..]];
        }
        switch (args.FirstOrDefault())
        {
            case "run" when args.Length >= 2:
                return RunCommand(args[1..]);
            case "build" when args.Length > 2 && args[1] == "--library":
                return BuildLibrary(args[2..]);
            case "build" when args.Length == 1 || args[1] == "-o" && args.Length == 3:
                return BuildProgram(null, args.ElementAtOrDefault(2));
            case "build" when args[1].EndsWith(".rbproj", StringComparison.OrdinalIgnoreCase) && (args.Length == 2 || args.Length == 4 && args[2] == "-o"):
                return BuildProgram(args[1], args.ElementAtOrDefault(3));
            case "build" when args[^1] == "-o" || args.Length == 2 && args[1].StartsWith('-'):
                Console.Error.WriteLine(Usage);
                return 2;
            case "build" when args.Length is 2 or 4 && Directory.Exists(args[1]):
                Console.Error.WriteLine($"boule build: {args[1]} is a directory. Name the .rbproj in it");
                return 1;
            case "build" when args.Length == 2:
                return Build(args[1], Path.ChangeExtension(args[1], ".dll"));
            case "build" when args.Length == 4 && args[2] == "-o":
                return Build(args[1], args[3]);
            case "build-prelude" when args.Length == 2: // used by Boule.Cli.csproj
                Bootstrap.Boot();
                return BuildFile(Bootstrap.PreludeSource, FrameInfo.Prelude, args[1], false);
            case "build-files" when args.Length == 3: // used by Boule.targets
                return BuildFiles(args[1], File.ReadAllLines(args[2]));
            case "gem" or "bundle" or "irb": // those of CRuby
                return RunCommand([RubyOptions.ProgramOfBoule(args[0]), .. args[1..]]);
            case "build-rubylib" when args.Length is 3 or 4: // the same
                Bootstrap.Boot();
                Bootstrap.LoadPrelude(); // literals such as 1/2r are made with its classes
                return BuildRubyLibrary(args[1], args[2], args.ElementAtOrDefault(3) ?? "");
            case "run" or "build" or "build-prelude" or "build-rubylib":
                Console.Error.WriteLine(Usage);
                return 2;
            default:
                return RunCommand(args);
        }
    }

    /// <summary>The name in --no-rbs-checks=name, or null for anything else.</summary>
    static string GemIn(string option) => option.StartsWith("--no-rbs-checks=") && option[(option.IndexOf('=') + 1)..] is { Length: > 0 } gem ? gem : null;

    /// <summary>Does what CRuby's `ruby` does with these arguments.</summary>
    static int RunCommand(string[] args)
    {
        var options = new RubyOptions();
        try
        {
            args = options.Read(RT.ArgumentsAsGiven(args));
            if (options.Help)
            {
                Console.WriteLine(Usage);
                return 0;
            }
            options.ReadEnvironment();
            options.Directories.AddRange(
                (Environment.GetEnvironmentVariable("RUBYLIB") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            );
            if (options.AllowDaemon)
                OuterProcess.Start(); // before the program is read, which may come from standard input
            if (options.Code != null)
                return Run("-e", () => RT.BytesOf(options.Code.ToString()), args, options);
            if (args.Length == 0 && options.ShowVersion)
                return Run(null, null, args, options);
            string file = args.Length == 0 || args[0] == "" ? "-" : options.Search ? RubyOptions.Find(args[0]) : args[0];
            if (OperatingSystem.IsWindows())
                file = file.Replace('\\', '/'); // `$0` and `__FILE__` have slashes, as CRuby's
            return Run(file, () => options.ReadFirstLine(ReadProgram(file, options), file), args.Length == 0 ? args : args[1..], options);
        }
        catch (RubyOptions.Mistake e)
        {
            using var errors = Console.OpenStandardError();
            errors.Write(RT.BytesOf(e.Message + Environment.NewLine)); // names in it need not be UTF-8
            return 1;
        }
    }

    static byte[] unread; // of standard input, when the program came from there

    static byte[] ReadProgram(string file, RubyOptions options)
    {
        if (file == "-")
        {
            // what follows __END__ is for the program, and may come later
            var all = new List<byte>();
            using var input = Console.OpenStandardInput();
            var part = new byte[4096];
            int searched = 0;
            while (input.Read(part) is > 0 and var size)
            {
                all.AddRange(part.AsSpan(0, size));
                var text = CollectionsMarshal.AsSpan(all);
                for (int at; (at = text[searched..].IndexOf((byte)'\n')) >= 0; searched += at + 1)
                    if (text.Slice(searched, at) is var line && (line.SequenceEqual("__END__"u8) || line.SequenceEqual("__END__\r"u8)))
                    {
                        var program = text[..(searched + at + 1)];
                        if (options.BeginOf(program) is var begin && (begin < 0 || !Loader.HasData(program[begin..].ToArray())))
                            continue; // such as in a string of several lines
                        unread = text[(searched + at + 1)..].ToArray();
                        return program.ToArray();
                    }
            }
            return all.ToArray();
        }
        try
        {
            return RT.ReadFile(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new RubyOptions.Mistake($"{RT.WhyUnreadable(file)} -- {file}", "LoadError");
        }
    }

    /// <param name="file">Its name, or null for no program, only the version</param>
    static int Run(string file, Func<byte[]> read, string[] rubyArgs, RubyOptions options)
    {
        bool compiled = file?.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) == true;
        if (compiled && options.OnlyCheck)
            throw new RubyOptions.Mistake($"-c is for source files -- {file}");
        var source = compiled || file == null || options.OnlyVersion ? null : read(); // the first line can have options, too
        if (options.AllowDaemon && file != "-")
            OuterProcess.Start();
        OuterProcess.HowToAsk = "Start the program with boule --allow-daemon";
        Backtrace.MainFile = file;
        var clock = Stopwatch.StartNew();
        Bootstrap.Boot();
        var boot = clock.Elapsed.TotalMilliseconds;
        if (options.ShowVersion)
        {
            Console.WriteLine(RT.CObject.K["RUBY_DESCRIPTION"].O);
            if (options.OnlyVersion || file == null)
                return 0;
        }
        Bootstrap.LoadPrelude();
        Compiler.ForDebugger = options.ForDebugger;
        CompileCache.Start(RT.StackSize, file, rubyArgs);
        var prelude = clock.Elapsed.TotalMilliseconds - boot;
        RT.AddLoadPath(options.Directories);
        if (options.Switches)
            rubyArgs = RubyOptions.SetGlobals(rubyArgs);
        options.Apply();
        RT.SetArguments(rubyArgs);
        if (unread is { Length: > 0 })
            RT.Send(RT.GvGet("$stdin"), "ungetbyte", new RString(unread));
        if (options.OnlyCheck)
        {
            Backtrace.MainFile = null; // no program runs, so an error is Boule's
            Loader.Parse(source, file, encoding: options.Source, wrap: (byte)options.Wrapped);
            Console.WriteLine("Syntax OK");
            return 0;
        }
        RT.CatchSignals();
        RT.SetHome();
        foreach (var library in options.Libraries)
            RT.Send(RT.Main, "require", new RString(library));
        var code = compiled ? LoadCompiled(file) : Compiler.CompileFile(source, file, (byte)options.Wrapped, options.Source);
        // a saved program reports the source it was built from
        if (code.GetType().GetCustomAttribute<RubyFrameAttribute>() is { } origin)
            Backtrace.MainFile = origin.Info.File;
        if (compiled)
        {
            RT.RunsFrom(file, Backtrace.MainFile);
            Bootstrap.DefineData(code); // the compiler does it for a source file
        }
        RT.CompiledMain(file == "-e" ? source : null);
        code.Call0(RT.Main, null);

        if (Environment.GetEnvironmentVariable("BOULE_TIME") != null)
            Console.Error.WriteLine(
                $"[{(Compiler.Hit ? "cache hit, " : "")}boot {boot:f1}ms, prelude {prelude:f1}ms, "
                    + $"parse {Compiler.ParseMs:f1}ms, compile {Compiler.EmitMs:f1}ms ({Compiler.Methods} methods), "
                    + $"jitted {JitInfo.GetCompiledMethodCount()} in {JitInfo.GetCompilationTime().TotalMilliseconds:f1}ms, "
                    + (CompileCache.Prepared > 0 ? $"{CompileCache.Prepared} prepared, " : "")
                    + $"total {clock.Elapsed.TotalMilliseconds:f1}ms]"
            );
        return 0;
    }

    static int Build(string source, string output)
    {
        if (!File.Exists(source))
        {
            Console.Error.WriteLine($"boule build: there is no file {source}");
            return 1;
        }
        if (Path.GetFileNameWithoutExtension(output).Length == 0) // such as "directory/"
        {
            var directory = Directory.Exists(output) || Path.EndsInDirectorySeparator(output) ? output : Path.GetDirectoryName(output) ?? "";
            var example = Path.Combine(directory, Path.GetFileNameWithoutExtension(source) + ".dll");
            Console.Error.WriteLine($"boule build: name the file to write after -o, such as {example}");
            return 1;
        }
        Bootstrap.Boot();
        Bootstrap.LoadPrelude();
        try
        {
            return BuildFile(source, source, output, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("boule build: " + e.Message);
            return 1;
        }
        catch (NotSupportedException e)
        {
            Console.Error.WriteLine($"{source}: this cannot be saved to a DLL: {e.Message}");
            return 1;
        }
    }

    /// <param name="project">By default the one in the current directory.</param>
    static int BuildProgram(string project, string output) // a method of its own, so that other commands do not load Boule.Build.dll
    {
        var problem = File.Exists(project) ? null : $"there is no file {project}";
        project ??= ProgramBuilder.FindProject(".", out problem);
        if (problem != null)
        {
            Console.Error.WriteLine("boule build: " + problem);
            return 1;
        }
        Bootstrap.Boot();
        Bootstrap.LoadPrelude();
        var program = new ProgramBuilder { Project = project, Output = output, RbsChecks = Compiler.RbsChecks };
        program.UncheckedGems.UnionWith(Compiler.UncheckedGems);
        if (!program.Build(Console.Error))
            return 1;
        var directory = Path.GetRelativePath(".", program.Output);
        Console.WriteLine($"The program is in {directory}. Start it with {string.Join(" or ", program.Launchers.Select(l => Path.Combine(directory, l)))}");
        return 0;
    }

    /// <param name="files">For each file two lines: where it is, and its path in the program.</param>
    static int BuildFiles(string output, string[] files)
    {
        // each project that the program refers to brings some of them, too
        var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in files.Where(l => l != "").Chunk(2))
            all[pair[1].Replace('\\', '/')] = pair[0];
        return FilePacker.Write(output, all, Console.Error) ? 0 : 1;
    }

    static int BuildLibrary(string[] args)
    {
        var library = new LibraryBuilder { RbsChecks = Compiler.RbsChecks };
        library.UncheckedGems.UnionWith(Compiler.UncheckedGems);
        var rest = new Queue<string>(
            args.SelectMany(a => a.StartsWith('@') ? File.ReadAllLines(a[1..]).Where(l => l != "") : [a])
        );
        while (rest.TryDequeue(out var arg))
        {
            if (arg == "--no-source")
                library.EmbedSource = false;
            else if (arg == "--no-file-list")
                library.ListFiles = false;
            else if (arg == "--no-rbs-checks")
                library.RbsChecks = false;
            else if (GemIn(arg) is { } gem)
                library.UncheckedGems.Add(gem);
            else if (!arg.StartsWith('-'))
                library.Files.Add(arg);
            else if (!rest.TryDequeue(out var value) || !Set(library, arg, value))
                return WrongUsage();
        }
        if (library.Output == null || library.Files.Count == 0)
            return WrongUsage();
        Bootstrap.Boot();
        Bootstrap.LoadPrelude();
        return library.Build(Console.Error) ? 0 : 1;

        static int WrongUsage()
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        static bool Set(LibraryBuilder library, string option, string value)
        {
            switch (option)
            {
                case "-o":
                    library.Output = value;
                    return true;
                case "--main":
                    library.Main = value;
                    return true;
                case "--entry":
                    library.Entries.Add(new(value));
                    return true;
                case "--launcher" when library.Entries.Count > 0: // of the entry before it
                    library.Entries[^1] = library.Entries[^1] with { Launcher = value };
                    return true;
                case "--allow-daemon" when library.Entries.Count > 0 && value is "true" or "false": // the same
                    library.Entries[^1] = library.Entries[^1] with { AllowDaemon = value == "true" };
                    return true;
                case "--root":
                    library.Root = value;
                    return true;
                case "--reference":
                    library.References.Add(value);
                    return true;
                case "--gemfile":
                    library.Gemfile = value;
                    return true;
                case "--gems":
                    library.GemDirectory = value;
                    return true;
                case "--gem-list":
                    library.GemList = value;
                    return true;
                case "--runtime":
                    library.RuntimeIdentifier = value;
                    return true;
                case "--without":
                    library.WithoutGroups = [.. value.Split([';', ',', ' ', ':'], StringSplitOptions.RemoveEmptyEntries)];
                    return true;
                case "--net-rbs":
                    library.NetRbs = value;
                    return true;
                case "--version":
                    library.Version = value;
                    return true;
                case "--file-version":
                    library.FileVersion = value;
                    return true;
                case "--informational-version":
                    library.InformationalVersion = value;
                    return true;
                case "--framework":
                    library.TargetFramework = value;
                    return true;
                default:
                    return false;
            }
        }
    }

    static int BuildRubyLibrary(string directory, string output, string prefix = "")
    {
        string assembly = Path.GetFileNameWithoutExtension(output);
        var files = Directory
            .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".rb" or ".gemspec")
            .Select(f => (prefix + Path.GetRelativePath(directory, f).Replace('\\', '/'), File.ReadAllBytes(f)))
            .Where(f => Bootstrap.InSyntaxLibrary(f.Item1) == (assembly == "boule.syntax"))
            .OrderBy(f => f.Item1, StringComparer.Ordinal);
        var bytes = new MemoryStream();
        foreach (var (file, problem) in Compiler.CompileLibrary(files, bytes, assembly))
            Console.WriteLine($"{file} is compiled when required: {problem}");
        File.WriteAllBytes(output, bytes.ToArray());
        return 0;
    }

    static int BuildFile(string source, string name, string output, bool pdb)
    {
        var bytes = new MemoryStream();
        var text = File.ReadAllBytes(source);
        var program = Loader.Parse(text, name, types: Compiler.ChecksTypes(name));
        if (name != FrameInfo.Prelude)
            Compiler.KeepTopLevel(program, text);
        Compiler.CompileTo(
            program,
            name,
            bytes,
            Path.GetFileNameWithoutExtension(output),
            pdb,
            data: program.Data >= 0 ? text[program.Data..] : null
        );
        Compiler.WriteOutput(output, bytes.ToArray());
        return 0;
    }

    static Code LoadCompiled(string path) =>
        Bootstrap.TryLoad(path, out var problem) ?? throw RT.Err(RT.CLoadError, $"{Path.GetFileName(path)} {problem}");
}
