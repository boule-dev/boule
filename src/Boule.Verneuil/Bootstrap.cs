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
        ProgramFiles.Open();
        RT.Host = new CompilerHost();
        RT.Boot();
        RT.Booted = true;
    }

    public static void LoadPrelude()
    {
        var compiled = Beside("boule.prelude.dll");
        var code = compiled != null ? TryLoadPrelude(compiled) : null;
        if (code == null)
        {
            if (compiled != null)
                Console.Error.WriteLine(
                    "warning: boule.prelude.dll is from another build; compiling prelude.rb instead"
                );
            code = RT.Host.CompileFile(RT.ReadFile(PreludeSource), FrameInfo.Prelude);
        }
        code.Call0(RT.Main, null);
        RT.BootContainers();
        RT.BootNumberLiterals();
        RT.NoteInject();
        RT.ForgetRedefined();
        Refinements.ForgetOperators();
        foreach (var method in RT.CObject.M.Values)
            method.V = Vis.Public;
        RT.HideFunctions();
        RT.Start();
    }

    /// <summary>An assembly next to the program, or inside if that is a single file.</summary>
    static Assembly Beside(string dll)
    {
        var path = Path.Combine(AppContext.BaseDirectory, dll);
        if (File.Exists(path))
            return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
#pragma warning disable IL3000 // it is empty in a single file
        if (typeof(Bootstrap).Assembly.Location != "")
            return null;
#pragma warning restore IL3000
        try
        {
            return Assembly.Load(Path.GetFileNameWithoutExtension(dll));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The prelude uses more of the runtime than other code may, so it has to come from the same build.</summary>
    static Code TryLoadPrelude(Assembly assembly)
    {
        if (assembly.GetType(Compiler.Stamp) == null)
            return null;
        RT.Prelude = assembly.ManifestModule;
        return Top(assembly);
    }

    static readonly Lazy<Assembly> library = CompiledLibrary("boule.rubylib.dll"),
        syntax = CompiledLibrary("boule.syntax.dll"),
        originalGems = CompiledLibrary("boule.rubygems.dll"),
        bundledGems = CompiledLibrary("boule.bundled.dll");

    /// <summary>Whether a file of the library is in boule.syntax.dll. Native code for these is 10 times as large and few programs need them.</summary>
    public static bool InSyntaxLibrary(string file) =>
        file == "prism.rb" || file.StartsWith("prism/", StringComparison.Ordinal);

    static Lazy<Assembly> CompiledLibrary(string dll) => new(() =>
    {
        var assembly = Beside(dll);
        return assembly?.GetType(Compiler.Stamp) == null ? null : assembly; // it uses more of the runtime than other code may, too
    });

    internal static Code LibraryFile(string file) =>
        !Compiler.WantsSymbols && LibraryWith(file).Value?.GetType(file) is { } type ? (Code)Activator.CreateInstance(type) : null;

    static Lazy<Assembly> LibraryWith(string file) =>
        file.StartsWith(RT.OriginalGemsPrefix, StringComparison.Ordinal) ? originalGems
        : file.StartsWith(RT.BundledGemsPrefix, StringComparison.Ordinal) ? bundledGems
        : InSyntaxLibrary(file) ? syntax
        : library;

    /// <summary>Loads an assembly written by CompileTo, or null if it does not fit this version of Boule.</summary>
    /// <param name="problem">Why it does not fit, to go after the name of the DLL.</param>
    public static Code TryLoad(string path, out string problem) =>
        TryLoad(AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(path)), out problem);

    internal const string DataResource = "boule/data";

    /// <summary>Sets DATA for a main program written by CompileTo, if it has any.</summary>
    public static void DefineData(Code program)
    {
        if (program.GetType().Assembly.GetManifestResourceStream(DataResource) is not { } stream)
            return;
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        RT.DefineData(data, 0);
    }

    public static Code TryLoad(AssemblyLoadContext context, Stream assembly, out string problem) =>
        TryLoad(context.LoadFromStream(assembly), out problem);

    static Code TryLoad(Assembly assembly, out string problem)
    {
        problem = Problem(assembly);
        return problem == null ? Top(assembly) : null;
    }

    static string Problem(Assembly assembly)
    {
        // comes first, because .NET cannot load any type that needs a newer assembly
        foreach (var reference in assembly.GetReferencedAssemblies())
        {
            if (reference.Name == PublicCore.Name && NeedsNewer(reference.Version, Environment.Version))
                return $"needs .NET {reference.Version.ToString(2)}";
            if (reference.Name == runtime.Name && reference.Version > runtime.Version)
                return "needs a newer version of Boule";
        }
        return assembly.GetCustomAttribute<CompiledForAttribute>()?.Version switch
        {
            // conditions, not patterns: C# would refuse those while Oldest is raised and the new lines of test/compat/interface are not written yet
            { } n when n > CompiledCodeAttribute.Current => "needs a newer version of Boule",
            { } n when n < CompiledCodeAttribute.Oldest => "was built by a version of Boule that is too old for this one",
            null when assembly.GetManifestResourceInfo("boule/library") != null =>
                "is a library for .NET programs, not a program",
            // before there was a CompiledFor
            null when assembly.GetType("top")?.IsSubclassOf(typeof(Code)) == true =>
                "was built by a version of Boule that is too old for this one",
            null => "was not made by 'boule build'",
            _ => null,
        };
    }

    /// <summary>
    /// Only major and minor count. The rest cannot be compared: .NET 11.0.0 is 11.0.0 without a revision, which is less than
    /// the 11.0.0.0 of its System.Runtime.
    /// </summary>
    public static bool NeedsNewer(Version reference, Version running) =>
        (reference.Major, reference.Minor).CompareTo((running.Major, running.Minor)) > 0;

    static readonly AssemblyName runtime = typeof(RT).Assembly.GetName();

    /// <summary>
    /// The System.Runtime that Boule itself was compiled for. Saved assemblies refer to it too, and not to the one that is
    /// running, which may be newer: then they run wherever Boule does.
    /// </summary>
    internal static readonly AssemblyName PublicCore = typeof(RT)
        .Assembly.GetReferencedAssemblies()
        .Single(a => a.Name == "System.Runtime");

    static Code Top(Assembly assembly) => (Code)Activator.CreateInstance(assembly.GetType("top"));
}
