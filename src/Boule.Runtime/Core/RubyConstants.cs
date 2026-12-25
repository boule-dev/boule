using System.Reflection;
using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>The Ruby module and its RUBY_* twins: which Ruby this is and what runs it.</summary>
public static partial class RT
{
    /// <summary>The Ruby release Boule is compatible with. RUBY_PATCHLEVEL and RUBY_RELEASE_DATE belong to it.</summary>
    public const string RubyVersion = "4.0.10";
    const string RubyReleaseDate = "2026-11-19";
    const long RubyPatchLevel = 0;

    public static readonly string EngineVersion = typeof(RT).Assembly.GetName().Version.ToString(3);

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
        DefineString("REVISION", Revision());
        DefineString("COPYRIGHT", "boule - Copyright (C) 2026 Boule contributors");
        DefineString("ENGINE", "boule");
        DefineString("ENGINE_VERSION", EngineVersion);
        DefineString("DESCRIPTION", $"boule {EngineVersion} ({RubyVersion}) [{platform}]");
    }

    /// <summary>The commit Boule was built from, which the .NET SDK appends to the version, or "HEAD" if it was unknown.</summary>
    static string Revision()
    {
        var version = typeof(RT).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        int plus = version?.IndexOf('+') ?? -1;
        return plus < 0 ? "HEAD" : version[(plus + 1)..];
    }

    /// <summary>CPU and operating system under the names CRuby uses, without macOS's Darwin version.</summary>
    static string Platform()
    {
        var arch = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsWindows())
            return arch == Architecture.Arm64 ? "aarch64-mingw-ucrt" : "x64-mingw-ucrt";
        if (OperatingSystem.IsMacOS())
            return arch == Architecture.Arm64 ? "arm64-darwin" : "x86_64-darwin";
        var cpu = arch switch
        {
            Architecture.X64 => "x86_64",
            Architecture.Arm64 => "aarch64",
            _ => arch.ToString().ToLowerInvariant(),
        };
        return cpu + (RuntimeInformation.RuntimeIdentifier.Contains("musl") ? "-linux-musl" : "-linux");
    }
}
