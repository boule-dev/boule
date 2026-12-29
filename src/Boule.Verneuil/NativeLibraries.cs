using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Boule.Verneuil;

/// <summary>
/// Finds prism and rbs for this machine where the package Boule.Sdk has those of all platforms, in the layout of NuGet. A program that uses the package Boule
/// gets them from .NET, and a published one has them next to it.
/// </summary>
static class NativeLibraries
{
    static readonly string Platforms = Path.Combine(AppContext.BaseDirectory, "runtimes");

#pragma warning disable CA2255 // it only registers a function, and only in the package Boule.Sdk
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Register()
    {
        if (Directory.Exists(Platforms))
            NativeLibrary.SetDllImportResolver(typeof(NativeLibraries).Assembly, (name, _, _) => Find(name));
    }

    /// <returns>0 if it is not there. .NET then looks in the usual places.</returns>
    static nint Find(string name)
    {
        var (system, file) =
            OperatingSystem.IsWindows() ? ("win", name + ".dll")
            : OperatingSystem.IsMacOS() ? ("osx", $"lib{name}.dylib")
            : ("linux", $"lib{name}.so");
        var platform = $"{system}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
        return NativeLibrary.TryLoad(Path.Combine(Platforms, platform, "native", file), out var library) ? library : 0;
    }
}
