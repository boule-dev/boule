using System.Reflection;
using System.Runtime.Loader;

namespace Boule.Runtime;

/// <summary>The assemblies that come with Boule but that .NET does not know, because they are made after Boule itself.</summary>
public static class Bundle
{
    /// <summary>An assembly next to the program, or inside if that is a single file. Null if there is none.</summary>
    public static Assembly Load(string dll)
    {
        var path = Path.Combine(AppContext.BaseDirectory, dll);
        if (File.Exists(path))
            return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
#pragma warning disable IL3000 // it is empty in a single file
        if (typeof(Bundle).Assembly.Location != "")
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
}
