using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// The Ruby files of a DLL that was built from a project, for Dir and File: programs look for their code with Dir["app/**/*.rb"] or File.exist?.
/// These files are not on the disk, so other programs and C extensions do not see them. What is on the disk under the same name wins here, although
/// require runs what is in the DLL.
/// </summary>
public static partial class PackedFiles
{
    /// <summary>A Ruby file, or a directory if Source is null.</summary>
    /// <param name="Number">Tells the files apart, as the number of an inode does.</param>
    /// <param name="Size">Null for the size if the DLL does not contain the source.</param>
    /// <param name="Dll">A file on the disk whose times and owner are also those of this one.</param>
    internal sealed record Entry(ulong Number, Func<byte[]> Source, Func<long?> Size, string Dll);

    /// <param name="Files">Also the directories. By their full paths.</param>
    /// <param name="Names">What is in each directory, by its full path.</param>
    /// <param name="Last">The last parts of all paths, to see quickly that a file is not one of these.</param>
    sealed record Table(Dictionary<string, Entry> Files, Dictionary<string, List<string>> Names, HashSet<string> Last);

    static readonly Lock changes = new();
    static volatile Table table; // never changed, only replaced. Null as long as there are no files

    /// <summary>Makes files known.</summary>
    /// <param name="root">The directory they seem to be in, with a slash at the end.</param>
    /// <param name="files">Relative to it, with forward slashes.</param>
    /// <param name="source">Gives what is in a file, or null if that is not known.</param>
    /// <param name="size">The same for its length.</param>
    /// <param name="dll">Where they come from.</param>
    public static void Add(string root, IEnumerable<string> files, Func<string, byte[]> source, Func<string, long?> size, string dll)
    {
        lock (changes)
        {
            var all = table is { } old
                ? new Table(new(old.Files), old.Names.ToDictionary(x => x.Key, x => new List<string>(x.Value)), new(old.Last))
                : new Table([], [], []);
            foreach (var file in files)
            {
                var path = RT.Expand(root + file);
                if (!all.Files.TryAdd(path, new(NextNumber(), () => source(file), () => size(file), dll)))
                    continue;
                // the directories, too, up to the root of the file system: those of a library do not exist
                while (path.LastIndexOf('/') is > 0 and var slash)
                {
                    var (directory, name) = (path[..slash], path[(slash + 1)..]);
                    all.Last.Add(name);
                    (CollectionsMarshal.GetValueRefOrAddDefault(all.Names, directory, out _) ??= []).Add(name);
                    if (!all.Files.TryAdd(directory, new(NextNumber(), null, null, dll)))
                        break;
                    path = directory;
                }
                all.Last.Add(path[(path.LastIndexOf('/') + 1)..]);
            }
            table = all;

            ulong NextNumber() => (ulong)all.Files.Count + 1;
        }
    }

    /// <summary>A file or directory that is not on the disk, or null.</summary>
    internal static Entry Find(string path)
    {
        if (table is not { } all || string.IsNullOrEmpty(path))
            return null;
        var name = path.AsSpan(LastSlash(path) + 1);
        if (name is not ("" or "." or "..") && !all.Last.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name))
            return null;
        if (FullPath(path) is not { } full)
            return null;
        if (all.Files.GetValueOrDefault(full) is not { } found)
        {
            // through a symbolic link to a directory that is on the disk
            if (full.LastIndexOf('/') is not (> 0 and var slash))
                return null;
            found = all.Files.GetValueOrDefault(RT.RealPath(full[..slash]) + full[slash..]);
        }
        return found?.Source != null && name is "" or "." ? null : found; // a file is no directory
    }

    /// <summary>What is in a file that is not on the disk, or null.</summary>
    public static byte[] Read(string path) => Find(path)?.Source?.Invoke();

    static int LastSlash(string path) => OperatingSystem.IsWindows() ? path.AsSpan().LastIndexOfAny('/', '\\') : path.LastIndexOf('/');

    /// <summary>Null if the current directory has been deleted.</summary>
    static string FullPath(string path)
    {
        if (path.StartsWith('~')) // not a home directory
            path = "./" + path;
        if (!OperatingSystem.IsWindows() && !path.StartsWith('/'))
            return UnixFiles.FindCurrentDirectory() is { } current ? RT.Expand(path, current) : null;
        return RT.Expand(path);
    }

    /// <summary>What such files a directory has. It may be on the disk or not.</summary>
    internal static IReadOnlyList<string> NamesIn(string directory)
    {
        if (table is not { } all || string.IsNullOrEmpty(directory) || FullPath(directory) is not { } full)
            return [];
        return all.Names.GetValueOrDefault(full) ?? all.Names.GetValueOrDefault(RT.RealPath(full)) ?? [];
    }

    /// <summary>All names in a directory: those on the disk and then the others.</summary>
    internal static string[] AddTo(string[] onDisk, IReadOnlyList<string> packed)
    {
        if (packed.Count == 0)
            return onDisk;
        var known = onDisk.ToHashSet();
        return [.. onDisk, .. packed.Where(known.Add)];
    }

    /// <summary>Whether opening this must not make a file, because the program sees one in a DLL. That one would lose its content.</summary>
    internal static bool Hides(string path) => Find(path) != null && FileStatus.OnDisk(path, true).Error != 0;

    /// <summary>Refuses to change or replace such a file. The system would say that there is none, or make one that hides it.</summary>
    internal static void Protect(string path, string detail)
    {
        const int denied = 13; // EACCES
        if (Hides(path))
            throw RT.SystemError(denied, detail);
    }

    /// <summary>Opens a file that is not on the disk, for reading.</summary>
    /// <param name="flags">As for open. All that would change the file is refused.</param>
    /// <returns>Null if there is no such file here either.</returns>
    internal static Descriptor Open(string path, int flags, string detail)
    {
        const int denied = 13, // EACCES
            exists = 17, // EEXIST
            notDirectory = 20, // ENOTDIR
            directory = 21; // EISDIR
        if (Find(path) is not { } entry)
            return null;
        if ((flags & RT.Create) != 0 && (flags & RT.Exclusive) != 0)
            throw RT.SystemError(exists, detail);
        if (entry.Source == null)
            throw RT.SystemError(directory, detail);
        if (!OperatingSystem.IsWindows() && (flags & UnixFiles.OnlyDirectory) != 0)
            throw RT.SystemError(notDirectory, detail);
        if ((flags & (RT.WriteOnly | RT.ReadWrite | RT.Truncate)) != 0)
            throw RT.SystemError(denied, detail);
        var source = entry.Source() ?? throw RT.SystemError(denied, detail + ", because the source of this file is not in the DLL");
        var file = OpenEmpty(detail);
        for (var rest = source.AsSpan(); rest.Length > 0; )
        {
            var written = SystemCalls.Write(file, ref MemoryMarshal.GetReference(rest), rest.Length);
            if (written < 0)
            {
                int error = Marshal.GetLastPInvokeError();
                file.Dispose();
                throw RT.SystemError(error, detail);
            }
            rest = rest[(int)written..];
        }
        SystemCalls.Seek(file, 0, 0);
        return file;
    }

    [DllImport("libc", EntryPoint = "memfd_create", SetLastError = true)]
    static extern int MakeInMemory(byte[] name, uint flags);

    /// <summary>A file without a name: in memory on Linux, and elsewhere a temporary one that is deleted before anything is in it.</summary>
    static Descriptor OpenEmpty(string detail)
    {
        const uint closeOnExec = 1; // MFD_CLOEXEC
        if (OperatingSystem.IsLinux() && MakeInMemory([.. "ruby\0"u8], closeOnExec) is >= 0 and var number)
            return new(number, true);
        // TMPDIR may say something that is not there
        string[] places = OperatingSystem.IsWindows() ? [Path.GetTempPath()] : [Path.GetTempPath(), "/tmp"];
        const int onlyForUser = 0x180; // 0600
        int error = 0;
        bool collected = false;
        foreach (var place in places)
        {
            var path = Path.Combine(place, "boule-" + Guid.NewGuid().ToString("N"));
            do
            {
                number = SystemCalls.Open(path, RT.ReadWrite | RT.Create | RT.Exclusive, onlyForUser);
                error = Marshal.GetLastPInvokeError();
            } while (number < 0 && RT.FreeDescriptors(error, ref collected));
            if (number < 0)
                continue;
            File.Delete(path);
            return new(number, true);
        }
        throw RT.SystemError(error, $"{detail}, which is in the DLL and can only be read with a temporary file in {string.Join(" or ", places.Distinct())}");
    }
}
