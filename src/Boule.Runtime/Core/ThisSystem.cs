using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>What machine code has to be for to run in this process.</summary>
public static class ThisSystem
{
    /// <summary>
    /// Whether this is Linux with the C library musl, such as Alpine Linux. The name of .NET's own platform does not always say so: the .NET that
    /// a distribution builds itself has the distribution's name there. So this looks for a function that only glibc has.
    /// </summary>
    public static readonly bool Musl =
        OperatingSystem.IsLinux() && !NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "gnu_get_libc_version", out _);

    /// <summary>Linux, or the C library of Emscripten, which is made from musl.</summary>
    public static readonly bool LikeLinux = OperatingSystem.IsLinux() || OperatingSystem.IsBrowser();

    /// <summary>BUFSIZ of the C library: how much CRuby reads or writes at once in some places.</summary>
    internal static readonly int BufferSize = Musl ? 1024 : 8192;

    /// <summary>The name in NuGet packages, such as linux-x64, linux-musl-arm64 or win-x64.</summary>
    public static string Platform
    {
        get
        {
            var system =
                OperatingSystem.IsWindows() ? "win"
                : OperatingSystem.IsMacOS() ? "osx"
                : Musl ? "linux-musl"
                : "linux";
            return $"{system}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
        }
    }
}
