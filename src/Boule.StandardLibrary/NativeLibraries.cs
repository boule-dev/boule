using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Boule.Runtime;

namespace Boule.StandardLibrary;

/// <summary>Where the native functions of this assembly are, if .NET would not find them or take others.</summary>
static class NativeLibraries
{
#pragma warning disable CA2255 // it only registers a function
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Register()
    {
        // Sockets has the functions of Windows under the names of the C library
        if (OperatingSystem.IsWindows() || ProgramFiles.IsSingleFile)
            NativeLibrary.SetDllImportResolver(
                typeof(NativeLibraries).Assembly,
                (name, _, _) => name == "libc" && OperatingSystem.IsWindows() ? NativeLibrary.Load("ws2_32") : ProgramFiles.Library(name)
            );
    }
}
