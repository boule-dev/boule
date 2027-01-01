using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>What eng/launcher.c tells .NET by environment variables. See "The launcher" in docs/architecture.md.</summary>
static class LaunchSettings
{
    /// <summary>.NET has read them, and neither the program nor other programs that it starts should see them. What the user has set stays.</summary>
    internal static void Remove()
    {
        // the values as in launcher.c
        Remove("DOTNET_GCgen0size", "01000000");
        Remove("DOTNET_TieredPGO_InstrumentOnlyHotCode", "00");
    }

    static void Remove(string variable, string value)
    {
        if (Environment.GetEnvironmentVariable(variable) != value)
            return;
        Environment.SetEnvironmentVariable(variable, null);
        // .NET only changes its own copy. C has another one, which libraries and system() use
        if (OperatingSystem.IsWindows())
            _wputenv_s(variable, "");
        else
            unsetenv(variable);
    }

    [DllImport("libc")]
    static extern int unsetenv(string name);

    [DllImport("ucrtbase", CharSet = CharSet.Unicode)]
    static extern int _wputenv_s(string name, string value);
}
