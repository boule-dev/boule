using System.Reflection;
using System.Runtime.Loader;

namespace Boule.CApi;

/// <summary>
/// The command rilica, for lib/boule/link_extension.rb. It is a .NET program and runs in this process, so that nobody needs the command dotnet.
/// It finds its assemblies and libLLVM next to itself.
/// </summary>
public static class RilicaProgram
{
    public static int Run(string directory, string[] arguments)
    {
        var path = Path.Combine(directory, "rilica.dll");
        return new Context(path).LoadFromAssemblyPath(path).EntryPoint.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [arguments], null) is int status ? status : 0;
    }

    sealed class Context(string path) : AssemblyLoadContext("rilica")
    {
        readonly AssemblyDependencyResolver files = new(path);

        protected override Assembly Load(AssemblyName name) => files.ResolveAssemblyToPath(name) is { } file ? LoadFromAssemblyPath(file) : null;

        protected override nint LoadUnmanagedDll(string name) => files.ResolveUnmanagedDllToPath(name) is { } file ? LoadUnmanagedDllFromPath(file) : 0;
    }
}
