using System.Reflection;
using System.Runtime.Loader;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>Starts the runtime of this process, for the command line and for programs that embed Ruby.</summary>
public static class Bootstrap
{
    public static string PreludeSource => Path.Combine(AppContext.BaseDirectory, "prelude.rb");

    public static void Boot()
    {
        RT.Host = new CompilerHost();
        RT.Boot();
        RT.Booted = true;
    }

    public static void LoadPrelude()
    {
        var compiled = Path.Combine(AppContext.BaseDirectory, "boule.prelude.dll");
        var code = File.Exists(compiled) ? TryLoad(compiled) : null;
        if (code == null)
        {
            if (File.Exists(compiled))
                Console.Error.WriteLine(
                    "warning: boule.prelude.dll is from another build; compiling prelude.rb instead"
                );
            code = RT.Host.CompileFile(File.ReadAllBytes(PreludeSource), FrameInfo.Prelude);
        }
        code.Call0(RT.Main, null);
        RT.BootContainers();
        RT.NoteInject();
        RT.BopRedef = false;
        Refinements.ForgetOperators();
        foreach (var method in RT.CObject.M.Values)
            method.V = Vis.Public;
    }

    /// <summary>Loads an assembly written by CompileTo, or null when another build of Boule produced it.</summary>
    public static Code TryLoad(string path) =>
        Top(AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path)));

    public static Code TryLoad(AssemblyLoadContext context, Stream assembly) =>
        Top(context.LoadFromStream(assembly));

    static Code Top(Assembly assembly) =>
        assembly.GetType(Compiler.Stamp) == null
            ? null
            : (Code)Activator.CreateInstance(assembly.GetType("top"));
}
