using System.Collections;
using System.Runtime.InteropServices;

namespace Boule.CApi;

/// <summary>
/// The environment variables of the system's C library, which libraries such as libpq read. .NET copies them when the program starts, and
/// changes only its copy.
/// </summary>
static unsafe class NativeEnvironment
{
    [DllImport("libc", EntryPoint = "setenv")]
    static extern int SetInC([MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int overwrite);

    [DllImport("libc", EntryPoint = "unsetenv")]
    static extern int RemoveInC([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport("libc", EntryPoint = "getenv")]
    static extern byte* GetInC([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    /// <summary>For macOS, where only the program itself can name `environ`.</summary>
    [DllImport("libc", EntryPoint = "_NSGetEnviron")]
    static extern byte*** AllInMacOS();

    internal static void Set(string name, string value)
    {
        if (value == null)
            RemoveInC(name);
        else
            SetInC(name, value, 1);
    }

    /// <summary>Tells C what has changed before the first extension was loaded.</summary>
    internal static void Update()
    {
        var now = Environment.GetEnvironmentVariables();
        foreach (var name in Names())
            if (!now.Contains(name))
                RemoveInC(name);
        foreach (DictionaryEntry e in now)
            if (Marshal.PtrToStringUTF8((nint)GetInC((string)e.Key)) != (string)e.Value)
                SetInC((string)e.Key, (string)e.Value, 1);
    }

    static List<string> Names()
    {
        var names = new List<string>();
        var at = OperatingSystem.IsMacOS() ? AllInMacOS()
            : NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "environ", out nint found) ? (byte***)found
            : null;
        if (at != null)
            for (var p = *at; p != null && *p != null; p++)
                if (Marshal.PtrToStringUTF8((nint)(*p)) is var text && text.IndexOf('=') is > 0 and var end)
                    names.Add(text[..end]);
        return names;
    }
}
