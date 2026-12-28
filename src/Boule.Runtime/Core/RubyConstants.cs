using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>The Ruby module and its RUBY_* twins: which Ruby this is and what runs it.</summary>
public static partial class RT
{
    /// <summary>The Ruby release Boule is compatible with. RUBY_PATCHLEVEL and RUBY_RELEASE_DATE belong to it.</summary>
    public const string RubyVersion = "4.0.10";
    const string RubyReleaseDate = "2026-11-19";
    const long RubyPatchLevel = 0;

    public const string EngineVersion = BuildInfo.Version;

    /// <summary>That of the packages Boule and Boule.Sdk made from the same source.</summary>
    public const string PackageVersion = BuildInfo.Package;

    static void DefineRubyConstants()
    {
        var platform = Platform();
        var ruby = Cl("Ruby", null, true);
        void Define(string name, Value value) => ruby.K[name] = CObject.K["RUBY_" + name] = value;
        void DefineString(string name, string value) =>
            Define(name, Frozen(new RString(value) { Enc = REnc.Ascii }));

        DefineString("VERSION", RubyVersion);
        DefineString("RELEASE_DATE", RubyReleaseDate);
        DefineString("PLATFORM", platform);
        Define("PATCHLEVEL", RubyPatchLevel);
        DefineString("REVISION", BuildInfo.Revision); // the commit, or HEAD if it was unknown
        DefineString("COPYRIGHT", "boule - Copyright (C) 2026 Boule contributors");
        DefineString("ENGINE", "boule");
        DefineString("ENGINE_VERSION", EngineVersion);
        DefineString("DESCRIPTION", $"boule {EngineVersion} ({RubyVersion}) [{platform}]");
    }

    [DllImport("libc")]
    static extern unsafe int sysctlbyname(string name, byte* value, ref nuint size, nint next, nuint nextSize);

    /// <summary>The version of macOS's kernel up to the first point, which is another one than that of macOS. CRuby has that of the machine it was built on.</summary>
    static unsafe string DarwinVersion()
    {
        const int room = 64;
        var text = stackalloc byte[room];
        nuint size = room;
        return sysctlbyname("kern.osrelease", text, ref size, 0, 0) == 0 ? Marshal.PtrToStringUTF8((nint)text).Split('.')[0] : "";
    }

    /// <summary>CPU and operating system under the names CRuby uses.</summary>
    static string Platform()
    {
        var arch = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsWindows())
            return arch == Architecture.Arm64 ? "aarch64-mingw-ucrt" : "x64-mingw-ucrt";
        if (OperatingSystem.IsMacOS())
            return (arch == Architecture.Arm64 ? "arm64-darwin" : "x86_64-darwin") + DarwinVersion();
        var cpu = arch switch
        {
            Architecture.X64 => "x86_64",
            Architecture.Arm64 => "aarch64",
            _ => arch.ToString().ToLowerInvariant(),
        };
        return cpu + (RuntimeInformation.RuntimeIdentifier.Contains("musl") ? "-linux-musl" : "-linux");
    }
}
