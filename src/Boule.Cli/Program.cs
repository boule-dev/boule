using System.Diagnostics;
using System.Reflection;
using System.Runtime;
using Boule.Build;
using Boule.Runtime;
using Boule.Verneuil;

namespace Boule.Cli;

static class Program
{
    const int StackSize = 256 << 20;
    const string Usage = """
        Boule: Ruby 4 for .NET

        usage:
          boule run [--debug] [--no-rbs-checks] [-I <directory>]... <file.rb|file.dll> [arguments]
          boule build [--no-rbs-checks] <file.rb> [-o <file.dll>]
          boule build --library -o <file.dll> [options] <file.rb>...
          boule version

        Methods with an RBS type raise a TypeError when an argument or what they return does not fit it. --no-rbs-checks turns that off.

        options of build --library, which makes a DLL that C# and F# can reference:
          --main <file.rb>       the file to run first, by default the one named like the DLL
          --root <directory>     what require_relative and __FILE__ start from, by default the current directory
          --gemfile <file>       packs the gems of a Gemfile into the DLL
          --without <groups>     groups of the Gemfile to leave out, by default development,test
          --reference <path>     a .NET reference assembly, or a directory of them
          --net-rbs <file.rbs>   write RBS declarations of the .NET types used, for tools such as Steep
          --no-source            do not put the Ruby source into the DLL
          --no-rbs-checks        methods do not check their RBS types when they run
          --version <1.2.3.4>    also --file-version, --informational-version, --framework
          @<file>                read arguments from a file, one per line
        """;

    static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "-h" or "--help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        if (args[0] is "version" or "--version")
        {
            Console.WriteLine(
                $"boule {RT.EngineVersion} (targets Ruby {RT.RubyVersion}, .NET {Environment.Version})"
            );
            return 0;
        }
        // Ruby code recurses much deeper than the default stack allows.
        int exit = 0;
        var thread = new Thread(() => exit = Guarded(args), StackSize);
        thread.Start();
        thread.Join();
        return exit;
    }

    static int Guarded(string[] args)
    {
        Exception error = null;
        int status = 0;
        try
        {
            status = Command(args);
        }
        // under a debugger, let it see the error as unhandled, at the place it happened
        catch (Exception e) when (!Debugger.IsAttached || RT.IsExit(e))
        {
            error = e;
        }
        // Not inside the catch: its stack is only free again after it, and the blocks of at_exit may need it.
        try
        {
            return RT.End(error) is var ended && ended != 0 ? ended : status;
        }
        finally
        {
            if (Compiler.Unsup.Count > 0)
                RT.Report("unsupported nodes: " + string.Join(",", Compiler.Unsup) + "\n");
        }
    }

    static int Command(string[] args)
    {
        if (args.Length > 1 && args[0] == "build" && args[1] == "--no-rbs-checks")
        {
            Compiler.RbsChecks = false;
            args = ["build", .. args[2..]];
        }
        switch (args[0])
        {
            case "run" when args.Length >= 2:
                return RunCommand(args[1..]);
            case "build" when args.Length > 2 && args[1] == "--library":
                return BuildLibrary(args[2..]);
            case "build" when args.Length == 2:
                return Build(args[1], Path.ChangeExtension(args[1], ".dll"));
            case "build" when args.Length == 4 && args[2] == "-o":
                return Build(args[1], args[3]);
            case "build-prelude" when args.Length == 2: // used by Boule.Cli.csproj
                Boot();
                return BuildFile(Bootstrap.PreludeSource, FrameInfo.Prelude, args[1], false);
            case "build-rubylib" when args.Length == 3: // the same
                Boot();
                Bootstrap.LoadPrelude(); // literals such as 1/2r are made with its classes
                return BuildRubyLibrary(args[1], args[2]);
            default:
                Console.Error.WriteLine(Usage);
                return 2;
        }
    }

    static int RunCommand(string[] args)
    {
        var directories = new List<string>();
        bool debug = false;
        int i = 0;
        for (; i < args.Length && args[i].StartsWith('-'); i++)
            if (args[i] == "--debug")
                debug = true;
            else if (args[i] == "--no-rbs-checks")
                Compiler.RbsChecks = false;
            else if (args[i] == "-I" && i + 1 < args.Length)
                directories.AddRange(args[++i].Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
            else if (args[i].StartsWith("-I") && args[i].Length > 2)
                directories.AddRange(args[i][2..].Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
            else
                break;
        if (i == args.Length || args[i].StartsWith('-'))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        directories.AddRange(
            (Environment.GetEnvironmentVariable("RUBYLIB") ?? "").Split(
                Path.PathSeparator,
                StringSplitOptions.RemoveEmptyEntries
            )
        );
        return Run(args[i], args[(i + 1)..], debug, directories);
    }

    static void Boot()
    {
        RT.SetMainStack(StackSize);
        Bootstrap.Boot();
    }

    static int Run(string file, string[] rubyArgs, bool debug, List<string> loadPath)
    {
        Backtrace.MainFile = file;
        var clock = Stopwatch.StartNew();
        Boot();
        var boot = clock.Elapsed.TotalMilliseconds;
        Bootstrap.LoadPrelude();
        Compiler.ForDebugger = debug;
        var prelude = clock.Elapsed.TotalMilliseconds - boot;
        RT.AddLoadPath(loadPath);
        RT.CObject.K["ARGV"] = new RArray(rubyArgs.Select(a => (Value)a).ToArray());

        var code = file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? LoadCompiled(file)
            : RT.Host.CompileFile(File.ReadAllBytes(file), file);
        // a saved program reports the source it was built from
        if (code.GetType().GetCustomAttribute<RubyFrameAttribute>() is { } origin)
            Backtrace.MainFile = origin.Info.File;
        RT.CatchSignals();
        code.Call0(RT.Main, null);

        if (Environment.GetEnvironmentVariable("BOULE_TIME") != null)
            Console.Error.WriteLine(
                $"[{(Compiler.Hit ? "cache hit, " : "")}boot {boot:f1}ms, prelude {prelude:f1}ms, "
                    + $"parse {Compiler.ParseMs:f1}ms, compile {Compiler.EmitMs:f1}ms ({Compiler.Methods} methods), "
                    + $"jitted {JitInfo.GetCompiledMethodCount()} in {JitInfo.GetCompilationTime().TotalMilliseconds:f1}ms, "
                    + $"total {clock.Elapsed.TotalMilliseconds:f1}ms]"
            );
        return 0;
    }

    static int Build(string source, string output)
    {
        Boot();
        Bootstrap.LoadPrelude();
        try
        {
            return BuildFile(source, source, output, true);
        }
        catch (NotSupportedException)
        {
            Console.Error.WriteLine(
                $"{source}: code that uses eval, binding or local_variables cannot be saved to a DLL yet"
            );
            return 1;
        }
    }

    static int BuildLibrary(string[] args)
    {
        var library = new LibraryBuilder();
        var rest = new Queue<string>(
            args.SelectMany(a => a.StartsWith('@') ? File.ReadAllLines(a[1..]).Where(l => l != "") : [a])
        );
        while (rest.TryDequeue(out var arg))
        {
            if (arg == "--no-source")
                library.EmbedSource = false;
            else if (arg == "--no-rbs-checks")
                library.RbsChecks = false;
            else if (!arg.StartsWith('-'))
                library.Files.Add(arg);
            else if (!rest.TryDequeue(out var value) || !Set(library, arg, value))
                return WrongUsage();
        }
        if (library.Output == null || library.Files.Count == 0)
            return WrongUsage();
        Boot();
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
                case "--root":
                    library.Root = value;
                    return true;
                case "--reference":
                    library.References.Add(value);
                    return true;
                case "--gemfile":
                    library.Gemfile = value;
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

    static int BuildRubyLibrary(string directory, string output)
    {
        var files = Directory
            .EnumerateFiles(directory, "*.rb", SearchOption.AllDirectories)
            .Select(f => (Path.GetRelativePath(directory, f).Replace('\\', '/'), File.ReadAllBytes(f)))
            .OrderBy(f => f.Item1, StringComparer.Ordinal);
        var bytes = new MemoryStream();
        foreach (var (file, problem) in Compiler.CompileLibrary(files, bytes, Path.GetFileNameWithoutExtension(output)))
            Console.WriteLine($"{file} is compiled when required: {problem}");
        File.WriteAllBytes(output, bytes.ToArray());
        return 0;
    }

    static int BuildFile(string source, string name, string output, bool pdb)
    {
        var bytes = new MemoryStream();
        var program = Loader.Parse(File.ReadAllBytes(source), name, types: Compiler.ChecksTypes(name));
        foreach (var (line, warning) in Compiler.StringsWithoutVariables(program))
            RT.WarnOfSource($"{name}:{line}", warning, false);
        Compiler.CompileTo(
            program,
            name,
            bytes,
            Path.GetFileNameWithoutExtension(output),
            pdb
        );
        File.WriteAllBytes(output, bytes.ToArray());
        return 0;
    }

    static Code LoadCompiled(string path) =>
        Bootstrap.TryLoad(path, out var problem) ?? throw RT.Err(RT.CLoadError, $"{Path.GetFileName(path)} {problem}");
}
