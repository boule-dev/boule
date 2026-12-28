using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Boule.Runtime;

/// <summary>
/// The files of a program that was published as a single file, other than assemblies: the standard library, data files, gems and Boule's native libraries. .NET would leave
/// them next to the program, or write them to the disk when it starts. Here they are resources of an assembly, which .NET puts into the program like any other, and are seen
/// through PackedFiles.
/// </summary>
public static partial class ProgramFiles
{
    /// <summary>The assembly, and its two resources: names and places, and what is in the files.</summary>
    public const string AssemblyName = "boule.files",
        List = "list",
        Content = "content";

    static bool opened;
    static Func<string, byte[]> read; // null if there are no files

#pragma warning disable IL3000 // it is empty in a single file, and only there
    public static readonly bool IsSingleFile = typeof(ProgramFiles).Assembly.Location == "";
#pragma warning restore IL3000

    /// <summary>Makes the files known, if there are any. Boule needs some of them itself, so this comes first.</summary>
    public static void Open()
    {
        if (opened || !IsSingleFile)
            return;
        opened = true;
        Assembly files;
        try
        {
            files = Assembly.Load(AssemblyName);
        }
        catch (FileNotFoundException) // the program is not from a Ruby project, and has them next to it
        {
            return;
        }
        var places = new Dictionary<string, (long Start, int Length, int Packed)>();
        using (var r = new BinaryReader(files.GetManifestResourceStream(List), Encoding.UTF8))
            for (int n = r.ReadInt32(); n > 0; n--)
                places.Add(r.ReadString(), (r.ReadInt64(), r.ReadInt32(), r.ReadInt32()));
        PackedFiles.Add(RT.Expand(AppContext.BaseDirectory).TrimEnd('/') + "/", places.Keys, Read, file => places[file].Length, Environment.ProcessPath);
        read = file => places.ContainsKey(file) ? Read(file) : null;
        NativeLibrary.SetDllImportResolver(typeof(ProgramFiles).Assembly, (name, _, _) => Library(name));

        byte[] Read(string file)
        {
            var (start, length, packed) = places[file];
            using var from = files.GetManifestResourceStream(Content);
            from.Position = start;
            var bytes = new byte[packed];
            from.ReadExactly(bytes);
            return packed == length ? bytes : PackedGems.Decompress(new MemoryStream(bytes), length);
        }
    }

    /// <summary>
    /// One of Boule's own native libraries, for NativeLibrary.SetDllImportResolver. Unlike data files, these always come from the inside: one next to the
    /// program can be of another version, or from somebody who may write into that directory.
    /// </summary>
    /// <returns>0 for all others.</returns>
    public static nint Library(string name)
    {
        var file = OperatingSystem.IsWindows() ? name + ".dll" : $"lib{name}.{(OperatingSystem.IsMacOS() ? "dylib" : "so")}";
        lock (loadable)
        {
            if (!loadable.TryGetValue(file, out var place))
                loadable[file] = place = read?.Invoke(file) is { } bytes ? OnDisk(file, bytes) : null;
            return place == null ? 0 : NativeLibrary.Load(place);
        }
    }

    static readonly Dictionary<string, string> loadable = []; // lock it

    /// <summary>The path of a native library that the system can load: the same if the file is on the disk or nowhere.</summary>
    public static string Loadable(string path)
    {
        if (File.Exists(path) || PackedFiles.Read(path) is not { } bytes)
            return path;
        lock (loadable)
        {
            if (!loadable.TryGetValue(path, out var place))
                loadable[path] = place = OnDisk(Path.GetFileName(path), bytes);
            return place;
        }
    }

    static string OnDisk(string name, byte[] bytes) => InMemory(name, bytes) ?? PackedGems.UnpackOne(name, Convert.ToHexStringLower(SHA256.HashData(bytes))[..16], bytes);

    [LibraryImport("libc", EntryPoint = "memfd_create", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MakeInMemory(string name, uint flags);

    /// <summary>Linux can load a library that is only in memory, so a program also runs where it cannot write.</summary>
    static string InMemory(string name, byte[] bytes)
    {
        const uint closeOnExec = 1; // MFD_CLOEXEC
        if (!OperatingSystem.IsLinux() || MakeInMemory(name, closeOnExec) is not (>= 0 and var number))
            return null;
        // It stays open: the system compares names, and would take a library with the same number for this one
        var path = $"/proc/self/fd/{number}";
        try
        {
            using var file = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(number, false), FileAccess.Write);
            file.Write(bytes);
            return File.Exists(path) ? path : null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
