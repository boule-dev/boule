using System.Runtime.InteropServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>
/// The environment variables, for ENV and new processes. .NET keeps them, so that code in C# sees changes and makes them, but it has no order
/// for them, and replaces what is not UTF-8. Those are kept here as well, in the form of <see cref="RawText"/>.
/// </summary>
static unsafe class EnvironmentVariables
{
    static readonly Lock access = new();
    static List<string> order; // of the names; null before the first use

    /// <summary>Variables that .NET cannot keep as they are.</summary>
    /// <param name="Seen">What .NET has as the value. If that is something else now, code in C# has changed it. Null if it cannot keep the name.</param>
    sealed record Odd(string Value, string Seen);

    static readonly Dictionary<string, Odd> odd = [];
    static volatile bool anyOdd; // whether there was one, for a fast way without a lock

    /// <summary>With C extensions: looks whether C has changed this variable, or any if the name is null.</summary>
    internal static Action<string> LookInC;

    public static string Get(string name)
    {
        Prepare();
        LookInC?.Invoke(name);
        if (!anyOdd)
            return Environment.GetEnvironmentVariable(name);
        lock (access)
            return Find(name);
    }

    static string Find(string name)
    {
        if (odd.Count > 0 && odd.TryGetValue(name, out var known) && (known.Seen == null || known.Seen == Environment.GetEnvironmentVariable(name)))
            return known.Value;
        return RawText.IsPlain(name) ? Environment.GetEnvironmentVariable(name) : null;
    }

    /// <param name="value">Null removes the variable.</param>
    public static void Set(string name, string value)
    {
        Prepare();
        lock (access)
        {
            bool known = Find(name) != null;
            Store(name, value);
            if (value == null || !known) // a new one goes to the end, also if code in C# removed it before
                order.Remove(name);
            if (value != null && !known)
                order.Add(name);
        }
    }

    static void Store(string name, string value)
    {
        if (name == "TMPDIR")
            _ = HeapWalk.StartingDirectory.Value;
        bool keepsName = RawText.IsPlain(name);
        if (keepsName)
            Environment.SetEnvironmentVariable(name, value);
        if (value == null || keepsName && RawText.IsPlain(value))
            odd.Remove(name);
        else
        {
            odd[name] = new(value, keepsName ? Environment.GetEnvironmentVariable(name) : null);
            anyOdd = true;
        }
    }

    /// <summary>The names, in the order of the C library: a new one is the last.</summary>
    public static string[] Names()
    {
        Prepare();
        LookInC?.Invoke(null);
        lock (access)
        {
            var left = Environment.GetEnvironmentVariables().Keys.Cast<string>().ToHashSet();
            if (anyOdd)
                left.RemoveWhere(name => Environment.GetEnvironmentVariable(name) == null); // .NET lists a name that is not UTF-8, in its own form
            left.UnionWith(odd.Where(x => x.Value.Seen == null).Select(x => x.Key));
            order.RemoveAll(name => !left.Remove(name));
            order.AddRange(left.Order(StringComparer.Ordinal)); // from code in C#
            return [.. order];
        }
    }

    public static IEnumerable<(string Name, string Value)> All() => Names().Select(name => (name, Get(name))).Where(x => x.Item2 != null);

    static void Prepare()
    {
        if (Volatile.Read(ref order) != null)
            return;
        lock (access)
            if (order == null)
            {
                var names = new List<string>();
                if (OperatingSystem.IsWindows())
                    AddUsual();
                else
                    ReadBlock(names);
                Volatile.Write(ref order, names);
            }
    }

    /// <summary>What programs expect on Unix, and CRuby adds on Windows when it starts.</summary>
    static void AddUsual()
    {
        static string Given(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
        if (Given("HOME") == null)
            Environment.SetEnvironmentVariable("HOME", WindowsPaths.Home(Given));
        if (Given("USER") == null)
            Environment.SetEnvironmentVariable("USER", Given("USERNAME") ?? Environment.UserName);
        if (Given("TMPDIR") == null && Given("TMP") == null && Given("TEMP") == null)
            Environment.SetEnvironmentVariable("TMPDIR", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData).Replace('\\', '/') + "/temp");
    }

    static void ReadBlock(List<string> names)
    {
        Environment.GetEnvironmentVariables(); // .NET makes its own copy now
        byte** variables =
            OperatingSystem.IsMacOS() ? *_NSGetEnviron()
            : OperatingSystem.IsBrowser() ? null
            : NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "environ", out var environ) ? *(byte***)environ
            : null;
        if (variables == null)
            return;
        var seen = new HashSet<string>();
        for (; *variables != null; variables++)
        {
            var text = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(*variables);
            int equals = text.IndexOf((byte)'=');
            if (equals <= 0)
                continue;
            var name = RawText.Of(text[..equals]);
            if (!seen.Add(name))
                continue; // the first one counts
            names.Add(name);
            if (System.Text.Unicode.Utf8.IsValid(text))
                continue;
            if (!RawText.IsPlain(name))
                Environment.SetEnvironmentVariable(Encoding.UTF8.GetString(text[..equals]), null);
            Store(name, RawText.Of(text[(equals + 1)..]));
        }
    }

    [DllImport("libc")]
    static extern byte*** _NSGetEnviron();
}
