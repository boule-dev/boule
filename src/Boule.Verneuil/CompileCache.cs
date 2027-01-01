using System.Diagnostics;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// Keeps the files that were compiled as DLLs, so that the next run only loads them. The name of a DLL covers all that it depends on: the
/// file's path and source, the build of Boule and the options. If something cannot be saved,
/// an empty DLL says so, or every run would try it again.
/// </summary>
public static class CompileCache
{
    const long MaxSize = 500_000_000;
    static readonly TimeSpan maxAge = TimeSpan.FromDays(30);
    static readonly Stopwatch running = Stopwatch.StartNew();
    static readonly PriorityQueue<CachedFile, int> waiting = new(); // small ones first: one of `prism` alone takes 4 s
    static readonly Lock writing = new();
    static readonly HashSet<CachedFile> busy = []; // those of the waiting ones that go first. Lock waiting
    static bool saves;
    static readonly Queue<string> ahead = new(); // lock it
    static int aheadThreads,
        aheadLeft; // with the files that are being compiled
    static readonly Lazy<bool> hasRoom = new(MakeRoom);
    static long? size; // of the directory
    static int stackSize;

    /// <summary>Null for none.</summary>
    static volatile string directory;

    /// <summary>The directory is Boule's own, not one that the user has given.</summary>
    static bool isDefault;

    /// <summary>The directory was there at the start and belongs to the user. One that comes later may be somebody else's.</summary>
    static bool canLoad;

    /// <summary>What changes the code, for tests and for comparing.</summary>
    static readonly string build =
        Compiler.Stamp + string.Join(",", ((string[])["LOOPS", "YIELD", "SMALL", "TYPES", "PIECES", "ATTRIBUTES"]).Select(x => Environment.GetEnvironmentVariable("BOULE_" + x)));

    /// <summary>How many methods have been prepared ahead of the program, for BOULE_TIME.</summary>
    public static int Prepared => StartCode.Prepared;

    /// <summary>For the command line. A .NET program that uses Ruby has no cache.</summary>
    /// <param name="stack">How much a thread needs to compile deeply nested code.</param>
    /// <param name="program">Its file, or null.</param>
    public static void Start(int stack, string program, string[] arguments)
    {
        stackSize = stack;
        RT.AtVeryEnd(Stop); // also if a signal ends the program
        if (Environment.GetEnvironmentVariable("BOULE_CACHE") is { } given)
        {
            directory = given is not ("" or "off") && Directory.Exists(given) ? Path.GetFullPath(given) : null;
            canLoad = true;
        }
        else if (DefaultParent() is { } parent)
        {
            canLoad = RT.IsOwn(parent, alone: true);
            directory = canLoad || !Directory.Exists(parent) ? Path.Combine(parent, Hash(build).ToString("x16")) : null;
            isDefault = true;
        }
        if (canLoad && directory != null && program is not (null or "-e" or "-"))
            StartCode.Begin(directory, Hash(build, Path.GetFullPath(program), StartCode.CommandIn(arguments)).ToString("x16"), stack);
    }

    /// <summary>Where the system wants it. Null without a home directory, or with that of somebody else, as sudo may leave it.</summary>
    static string DefaultParent()
    {
        if (OperatingSystem.IsWindows())
            return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } data ? Path.Combine(data, "boule", "cache") : null;
        var home = Environment.GetEnvironmentVariable("HOME");
        if (!Path.IsPathRooted(home) || !RT.IsOwn(home))
            return null;
        if (Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is var caches && Path.IsPathRooted(caches))
            return Path.Combine(caches, "boule");
        return Path.Combine(home, OperatingSystem.IsMacOS() ? "Library/Caches" : ".cache", "boule");
    }

    static ulong Hash(params ReadOnlySpan<string> all)
    {
        ulong h = 14695981039346656037;
        foreach (var x in all)
            h = Hash(System.Text.Encoding.UTF8.GetBytes(x + "\0"), h);
        return h;
    }

    static ulong Hash(ReadOnlySpan<byte> all, ulong h)
    {
        foreach (var x in all)
            h = (h ^ x) * 1099511628211;
        return h;
    }

    /// <returns>Null if the file is not to be saved.</returns>
    public static string PlaceFor(byte[] source, string file, byte wrap, string encoding)
    {
        if (directory == null || file is "-e" or "-") // each has another program
            return null;
        var options = $"{RT.WarningLevel} {Compiler.ChecksTypes(file)} {wrap} {Loader.FrozenStrings} {file == Backtrace.MainFile}";
        return Path.Combine(directory, "boule_" + Hash(source, Hash(file, build, options, encoding ?? "")).ToString("x16") + ".dll");
    }

    /// <param name="place">Becomes null if nothing is to be saved there.</param>
    /// <returns>Null if the file is not there.</returns>
    internal static CachedFile Find(ref string place, byte[] source, string file, byte wrap, string encoding)
    {
        if (!canLoad)
            return null;
        try
        {
            if (!File.Exists(place) || !File.Exists(place + ".src"))
                return null;
            if (new FileInfo(place).Length > 0 && CachedFile.Read(place, source, file, wrap, encoding) is { } found)
                return found;
            place = null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            place = null; // it may belong to another user
        }
        return null;
    }

    /// <summary>
    /// Saving takes longer than compiling for one run, so it happens on another thread while the program goes on. What is not saved when the
    /// program ends has its turn in the next run. What the program is busy with is saved first. In a directory that the user has given, all files are saved at once.
    /// </summary>
    internal static void Save(CachedFile file)
    {
        if (!isDefault)
        {
            Write(file, Compile(file));
            return;
        }
        lock (waiting)
        {
            waiting.Enqueue(file, file.Length);
            Monitor.Pulse(waiting);
            if (saves)
                return;
            saves = true;
        }
        new Thread(SaveAll, stackSize) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "compile cache" }.Start();
    }

    /// <summary>A file need not wait for its turn.</summary>
    internal static void Hurry(CachedFile file)
    {
        lock (waiting)
        {
            busy.Add(file);
            Monitor.Pulse(waiting);
        }
    }

    static CachedFile Next()
    {
        lock (waiting)
            while (true)
            {
                if (busy.Count > 0)
                {
                    var file = waiting.UnorderedItems.FirstOrDefault(x => busy.Contains(x.Element)).Element;
                    if (file != null)
                    {
                        busy.Remove(file);
                        waiting.Remove(file, out _, out _);
                        return file;
                    }
                    busy.Clear(); // they had their turn
                }
                // short programs are not to notice
                long left = Math.Max(0, 500 - running.ElapsedMilliseconds);
                if (left == 0 && waiting.TryDequeue(out var next, out _))
                    return next;
                Monitor.Wait(waiting, left == 0 ? Timeout.Infinite : (int)left);
            }
    }

    static void SaveAll()
    {
        while (true)
        {
            var file = Next();
            if (!hasRoom.Value)
                Stop();
            if (directory == null)
                return;
            long before = running.ElapsedMilliseconds;
            Write(file, Compile(file));
            if (Environment.ProcessorCount == 1) // it takes the time from the program
                Thread.Sleep((int)(running.ElapsedMilliseconds - before) * 4);
        }
    }

    /// <summary>
    /// For gems that were just installed: the first program that needs them loads these files, instead of compiling them. Nothing waits for them, so there can be
    /// a thread for each processor.
    /// </summary>
    /// <returns>How many files are left, with those of earlier calls.</returns>
    public static int Ahead(IEnumerable<string> files)
    {
        lock (ahead)
        {
            if (directory == null)
                return 0;
            foreach (var file in files)
            {
                ahead.Enqueue(file);
                aheadLeft++;
            }
            for (; aheadThreads < Math.Min(Environment.ProcessorCount, ahead.Count); aheadThreads++)
                new Thread(CompileAhead, stackSize) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "compile ahead" }.Start();
            return aheadLeft;
        }
    }

    static void CompileAhead()
    {
        RT.KeepsWarnings = true;
        if (isDefault && !hasRoom.Value)
            Stop();
        while (true)
        {
            string file;
            lock (ahead)
                if (!ahead.TryDequeue(out file))
                {
                    aheadThreads--;
                    return;
                }
            try
            {
                CompileAhead(file);
            }
            catch (Exception) { } // whatever it is, a program that needs the file finds out itself
            lock (ahead)
                aheadLeft--;
        }
    }

    static void CompileAhead(string file)
    {
        lock (ahead)
        {
            size ??= new DirectoryInfo(directory).EnumerateFiles().Sum(f => f.Exists ? f.Length : 0);
            // the next run would remove a directory that is too large, with all that programs have saved there
            if (size > MaxSize / 2)
                return;
        }
        var source = RT.ReadFile(file);
        if (PlaceFor(source, file, 0, null) is not { } place || File.Exists(place))
            return;
        var root = Loader.Parse(source, file, types: Compiler.ChecksTypes(file));
        if (root.HasWarned || root.Data >= 0) // as in Compiler.CompileFile
            return;
        var saved = new CachedFile(place, source, file, 0, null);
        var dll = saved.Compile(root);
        Write(saved, dll);
        lock (ahead)
            size += dll.Length + source.Length;
    }

    /// <summary>Saves what the program has used so far, if it still goes on.</summary>
    internal static void SaveStart()
    {
        lock (writing)
            if (directory != null)
                StartCode.Save();
    }

    /// <summary>Lets no more files be saved, and waits for the one that is being written.</summary>
    public static void Stop()
    {
        lock (writing)
        {
            if (directory != null)
                StartCode.Save();
            directory = null;
        }
    }

    static byte[] Compile(CachedFile file)
    {
        try
        {
            return file.Compile(file.Parse());
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>Makes the directory. Removes those of other builds that have not changed for long, and any that is too large.</summary>
    static bool MakeRoom()
    {
        try
        {
            var place = directory;
            var parent = Path.GetDirectoryName(place);
            if (OperatingSystem.IsWindows())
                Directory.CreateDirectory(parent);
            else
                Directory.CreateDirectory(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (!RT.IsOwn(parent, alone: true)) // somebody else was faster
                return false;
            foreach (var one in new DirectoryInfo(parent).EnumerateDirectories())
                if (one.FullName != place && DateTime.UtcNow - one.LastWriteTimeUtc > maxAge || one.EnumerateFiles().Sum(f => f.Exists ? f.Length : 0) > MaxSize)
                    one.Delete(true);
            Directory.CreateDirectory(place);
            // from runs that ended while they wrote, as by exec or SIGKILL. Newer ones may belong to a run that goes on
            foreach (var one in new DirectoryInfo(place).EnumerateFiles("*.tmp"))
                if (DateTime.UtcNow - one.LastWriteTimeUtc > TimeSpan.FromHours(1))
                    one.Delete();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentNullException) // the last: the program has ended
        {
            return false;
        }
    }

    /// <summary>
    /// Both files get their names when they are complete, the DLL last, because a run uses them if both are there. After the first failure,
    /// this run saves no more.
    /// </summary>
    static void Write(CachedFile file, byte[] dll)
    {
        lock (writing)
        {
            if (directory == null)
                return;
            string end = $".{Guid.NewGuid():N}.tmp",
                newDll = file.Place + end,
                newSource = file.Place + ".src" + end;
            try
            {
                File.WriteAllBytes(newDll, dll);
                file.WriteTo(newSource);
                File.Move(newSource, file.Place + ".src", true);
                File.Move(newDll, file.Place, true);
                file.Saved();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) // the last: over `ulimit -f`
            {
                directory = null;
                // what was written may fill the disk
                foreach (var left in (string[])[newDll, newSource])
                    try
                    {
                        File.Delete(left);
                    }
                    catch (Exception again) when (again is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
