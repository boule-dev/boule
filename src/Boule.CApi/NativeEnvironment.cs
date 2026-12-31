using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Boule.Runtime;

namespace Boule.CApi;

/// <summary>
/// The environment variables of the system's C library, which libraries such as libpq read. .NET copies them when the program starts, and
/// changes only its copy.
/// </summary>
static unsafe partial class NativeEnvironment
{
    [LibraryImport("libc", EntryPoint = "setenv")]
    private static partial int SetInC([MarshalUsing(typeof(RawText))] string name, [MarshalUsing(typeof(RawText))] string value, int overwrite);

    [LibraryImport("libc", EntryPoint = "unsetenv")]
    private static partial int RemoveInC([MarshalUsing(typeof(RawText))] string name);

    [LibraryImport("libc", EntryPoint = "getenv")]
    private static partial byte* GetInC([MarshalUsing(typeof(RawText))] string name);

    /// <summary>For macOS, where only the program itself can name `environ`.</summary>
    [DllImport("libc", EntryPoint = "_NSGetEnviron")]
    static extern byte*** AllInMacOS();

    /// <summary>What C had when Boule last looked or changed it. Anything else is a change made by C, and otherwise .NET's copy is right.</summary>
    static readonly Dictionary<string, string> seen = [];

    /// <summary>Takes over what C has changed with setenv and the like.</summary>
    internal static void Look(string name)
    {
        lock (seen)
            if (name != null)
                LookAt(name);
            else
                foreach (var one in Names().Union(seen.Keys).ToArray())
                    LookAt(one);
    }

    static void LookAt(string name)
    {
        var now = RawText.Of(GetInC(name));
        if (now == seen.GetValueOrDefault(name))
            return;
        Note(name, now);
        EnvironmentVariables.Set(name, now);
    }

    static void Note(string name, string value)
    {
        if (value == null)
            seen.Remove(name);
        else
            seen[name] = value;
    }

    internal static void Set(string name, string value)
    {
        lock (seen)
        {
            Change(name, value);
            Note(name, value);
        }
    }

    static void Change(string name, string value)
    {
        if (value == null)
            RemoveInC(name);
        else
            SetInC(name, value, 1);
    }

    /// <summary>Tells C what has changed before the first extension was loaded.</summary>
    internal static void Update()
    {
        var now = EnvironmentVariables.All().ToDictionary(v => v.Name, v => v.Value);
        foreach (var name in Names())
            if (!now.ContainsKey(name))
                RemoveInC(name);
        foreach (var (name, value) in now)
            if (RawText.Of(GetInC(name)) != value)
                SetInC(name, value, 1);
        foreach (var name in Names())
            Note(name, RawText.Of(GetInC(name)));
    }

    static List<string> Names()
    {
        var names = new List<string>();
        var at = OperatingSystem.IsMacOS() ? AllInMacOS()
            : NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "environ", out nint found) ? (byte***)found
            : null;
        if (at != null)
            for (var p = *at; p != null && *p != null; p++)
                if (RawText.Of(*p) is var text && text.IndexOf('=') is > 0 and var end)
                    names.Add(text[..end]);
        return names;
    }
}
