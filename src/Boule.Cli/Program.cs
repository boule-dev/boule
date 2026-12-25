using System.Diagnostics;
using System.Runtime;
using System.Runtime.Loader;
using Boule.Runtime;
using Boule.Verneuil;

namespace Boule.Cli;

static class Program
{
    const int StackSize = 256 << 20;
    const string Usage = """
        Boule: Ruby 4 for .NET

        usage:
          boule run <file.rb|file.dll> [arguments]
          boule build <file.rb> [-o <file.dll>]
          boule version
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
                $"boule {typeof(Program).Assembly.GetName().Version.ToString(3)} (targets Ruby 4.0.10, .NET {Environment.Version})"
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
        try
        {
            switch (args[0])
            {
                case "run" when args.Length >= 2:
                    return Run(args[1], args[2..]);
                case "build" when args.Length == 2:
                    return Build(args[1], Path.ChangeExtension(args[1], ".dll"));
                case "build" when args.Length == 4 && args[2] == "-o":
                    return Build(args[1], args[3]);
                case "build-prelude" when args.Length == 2: // used by Boule.Cli.csproj
                    Boot();
                    return BuildFile(PreludeSource, "prelude", args[1]);
                default:
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }
        catch (RubyError e)
        {
            RT.Out.Flush();
            Console.Error.WriteLine(
                $"{(args.Length > 1 ? args[1] : "boule")}: {RT.ExcMsg(e.Exc)} ({e.Exc.Class.Real().Name})"
            );
            if (Environment.GetEnvironmentVariable("BOULE_TRACE") != null)
                Console.Error.WriteLine(e.StackTrace);
            return 1;
        }
        catch (Exception e)
        {
            RT.Out.Flush();
            Console.Error.WriteLine(e);
            return 2;
        }
        finally
        {
            if (Compiler.Unsup.Count > 0)
                Console.Error.WriteLine("unsupported nodes: " + string.Join(",", Compiler.Unsup));
        }
    }

    static string PreludeSource => Path.Combine(AppContext.BaseDirectory, "prelude.rb");

    static void Boot()
    {
        RT.SetStack(StackSize);
        RT.Host = new CompilerHost();
        RT.Boot();
        RT.Booted = true;
    }

    static int Run(string file, string[] rubyArgs)
    {
        var clock = Stopwatch.StartNew();
        Boot();
        var boot = clock.Elapsed.TotalMilliseconds;
        LoadPrelude();
        var prelude = clock.Elapsed.TotalMilliseconds - boot;
        RT.CObject.K["ARGV"] = new RArray(rubyArgs.Select(a => (Value)a).ToArray());

        var code = file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? LoadCompiled(file)
            : RT.Host.CompileFile(File.ReadAllBytes(file), file);
        code.Call0(RT.Main, null);
        RT.Out.Flush();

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
        LoadPrelude();
        try
        {
            return BuildFile(source, source, output);
        }
        catch (NotSupportedException)
        {
            Console.Error.WriteLine(
                $"{source}: code that uses eval, binding or local_variables cannot be saved to a DLL yet"
            );
            return 1;
        }
    }

    static int BuildFile(string source, string name, string output)
    {
        Compiler.CompileTo(Loader.Parse(File.ReadAllBytes(source), name), name, output);
        return 0;
    }

    /// <summary>Loads an assembly written by CompileTo, or null when another build of Boule produced it.</summary>
    static Code TryLoad(string path)
    {
        var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path));
        return assembly.GetType(Compiler.Stamp) == null
            ? null
            : (Code)Activator.CreateInstance(assembly.GetType("top"));
    }

    static Code LoadCompiled(string path) =>
        TryLoad(path)
        ?? throw RT.Err(
            RT.CLoadError,
            "this DLL was not built by this version of Boule; run 'boule build' again"
        );

    static void LoadPrelude()
    {
        var compiled = Path.Combine(AppContext.BaseDirectory, "boule.prelude.dll");
        var code = File.Exists(compiled) ? TryLoad(compiled) : null;
        if (code == null)
        {
            if (File.Exists(compiled))
                Console.Error.WriteLine(
                    "warning: boule.prelude.dll is from another build; compiling prelude.rb instead"
                );
            code = RT.Host.CompileFile(File.ReadAllBytes(PreludeSource), "prelude");
        }
        code.Call0(RT.Main, null);
        RT.BopRedef = false;
        foreach (var method in RT.CObject.M.Values)
            method.V = Vis.Public;
    }
}
