namespace Boule.Runtime;

/// <summary>What eng/launcher.c tells .NET by an environment variable. See "The launcher" in docs/architecture.md.</summary>
static class LaunchSettings
{
    const string Variable = "DOTNET_GCgen0size",
        Value = "01000000"; // as in launcher.c

    /// <summary>.NET has read it, and neither the program nor other programs that it starts should see it. What the user has set stays.</summary>
    internal static void Remove()
    {
        if (Environment.GetEnvironmentVariable(Variable) == Value)
            Environment.SetEnvironmentVariable(Variable, null);
    }
}
