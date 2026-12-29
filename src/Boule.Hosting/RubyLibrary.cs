using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Boule.Runtime;
using Boule.Verneuil;

namespace Boule.CompilerServices;

/// <summary>The Ruby code inside a DLL built from a Ruby project.</summary>
sealed class RubyLibrary
{
    static readonly ConcurrentDictionary<Assembly, RubyLibrary> all = new();

    // Files go by the name of their DLL, so there can be only one with that name.
    static readonly ConcurrentDictionary<string, RubyLibrary> byName = new();

    // Guards loader and waiting; held only briefly, never while Ruby code runs.
    static readonly object gate = new();

    /// <summary>Which library a thread waits for while another thread loads it.</summary>
    static readonly Dictionary<Thread, RubyLibrary> waiting = new();

    readonly Assembly assembly;
    volatile bool loaded;
    Thread loader;
    LibraryContents contents;

    RubyLibrary(Assembly assembly)
    {
        this.assembly = assembly;
    }

    public bool IsLoaded => loaded;

    public static RubyLibrary Of(Assembly assembly) =>
        all.GetOrAdd(assembly, static a => new RubyLibrary(a));

    /// <summary>
    /// Runs the library's main file, once, and checks that it defined what the generated classes call. After a failure the next
    /// call tries again, like <c>require</c>.
    /// </summary>
    public void Load()
    {
        if (loaded)
            return;
        _ = RubyEngine.Shared;
        var me = Thread.CurrentThread;
        lock (gate)
        {
            while (loader != null)
            {
                // Its own code may call .NET code that comes back here, also by way of a library that another thread is
                // loading. Waiting would never end, so that call sees what is defined so far, as with static constructors.
                if (WaitsFor(loader, me))
                    return;
                waiting[me] = this;
                try
                {
                    Monitor.Wait(gate);
                }
                finally
                {
                    waiting.Remove(me);
                }
            }
            if (loaded)
                return;
            loader = me;
        }
        try
        {
            Run();
            loaded = true;
        }
        finally
        {
            lock (gate)
            {
                loader = null;
                Monitor.PulseAll(gate);
            }
        }
    }

    /// <summary>Whether a thread cannot go on before another one does, or is that one.</summary>
    static bool WaitsFor(Thread thread, Thread other)
    {
        while (thread != other)
        {
            if (!waiting.TryGetValue(thread, out var library) || library.loader == null)
                return false;
            thread = library.loader;
        }
        return true;
    }

    void Run()
    {
        var root = Register();
        HostCall.Run(root + contents.Main, static main => RT.LoadFile(main, true));
        Check();
    }

    /// <summary>
    /// Runs the entry that the launcher belongs to as the main program. Other threads that call the library do not wait until that ends, but see what is defined so far.
    /// </summary>
    /// <returns>The exit status.</returns>
    public int RunAsProgram()
    {
        var root = Register();
        loaded = true;
        var entry = contents.EntryOf(Environment.ProcessPath, PackedGems.BaseDirectory, out var launcher);
        if (entry == null)
        {
            Console.Error.WriteLine(
                $"{launcher}: this launcher was renamed or moved, so it does not know what to run. {assembly.GetName().Name} has {string.Join(", ", contents.Entries.Select(e => e.Launcher))}"
            );
            return 1;
        }
        PackedGems.ProgramDirectory = root.TrimEnd('/');
        Backtrace.MainFile = root + entry;
        var code = Compiled(root, entry, out bool saved);
        if (saved && Resource(LibraryContents.Data + entry) is { } data) // the compiler does it for a file without IL
            // with all of the source, positions in DATA are those that CRuby has
            if (Resource(LibraryContents.Source + entry) is { } source && source.AsSpan().EndsWith(data))
                RT.DefineData(source, source.Length - data.Length);
            else
                RT.DefineData(data, 0);
        code.Call0(RT.Main, null);
        return 0;
    }

    /// <summary>Whether the entry that the launcher belongs to may call Process.daemon.</summary>
    public static bool AllowsDaemon(Assembly program)
    {
        // This runs before all else, so it costs programs without such an entry nothing
        if (program.GetManifestResourceStream(LibraryContents.Daemons) is not { } stream)
            return false;
        using var reader = new StreamReader(stream);
        var launchers = reader.ReadToEnd().Split('\n');
        var contents = LibraryContents.Read(Of(program).Resource(LibraryContents.ResourceName));
        var file = contents.EntryOf(Environment.ProcessPath, PackedGems.BaseDirectory, out var launcher);
        if (launcher == null || !contents.Entries.Any(e => e.Launcher.Equals(launcher, StringComparison.OrdinalIgnoreCase)))
            launcher = contents.Entries[0].Launcher; // with `dotnet X.dll`
        return file != null && launchers.Contains(launcher, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Tells the runtime about the files in the DLL.</summary>
    /// <returns>The directory they seem to be in, with a slash.</returns>
    string Register()
    {
        var name = assembly.GetName().Name;
        if (byName.GetOrAdd(name, this) != this)
            throw new InvalidOperationException(
                $"another {name}.dll built from Ruby is already loaded in this process"
            );
        // C# can use a program like a library
        var root = assembly.EntryPoint == null ? LibraryContents.VirtualRoot(name) : PackedGems.AddProgram(name) + "/";
        if (contents == null)
        {
            var read = LibraryContents.Read(Resource(LibraryContents.ResourceName));
            foreach (var file in read.Files)
            {
                // an assembly can only be loaded once, but a file that failed may run again
                var code = new Lazy<Code>(() => Compiled(root, file, out _), LazyThreadSafetyMode.PublicationOnly);
                RT.Pack(root + file, () => code.Value);
            }
            List<string> directories = [root];
            if (read.ListsFiles)
                PackedFiles.Add(root, read.Files, file => Resource(LibraryContents.Source + file), SourceSize, Place());
            string place = null;
            if (read.Gems.Count > 0)
            {
                place = PackedGems.Add(name, read.GemsKey, () => assembly.GetManifestResourceStream(LibraryContents.GemFiles), read.Gems, CompiledGem);
                directories.AddRange([place + "/", $"{PackedGems.Prefix}{name}/"]);
            }
            if (!read.RbsChecks) // for those files that have to be compiled from source
                directories.ForEach(Compiler.LeaveUnchecked);
            foreach (var gem in read.Gems.Where(g => read.UncheckedGems.Contains(g.Name)))
            {
                Compiler.LeaveUnchecked($"{place}/gems/{gem.FullName}/");
                Compiler.LeaveUnchecked(PackedGems.NameOf(name, gem.FullName, ""));
            }
            contents = read;
        }
        return root;
    }

    // saved: whether its IL was used, and not its source
    Code Compiled(string root, string file, out bool saved)
    {
        saved = true;
        string problem = null;
        if (Resource(LibraryContents.IL + file) is { } il)
        {
            var context = AssemblyLoadContext.GetLoadContext(assembly) ?? AssemblyLoadContext.Default;
            if (Bootstrap.TryLoad(context, new MemoryStream(il), out problem) is { } code)
                return Resource(LibraryContents.Source + file) == null
                    ? code
                    : SavedUnit.WithSource(code, () => (Resource(LibraryContents.Source + file), 1));
        }
        // it does not fit this version of Boule, or the file uses eval
        saved = false;
        return Resource(LibraryContents.Source + file) is { } source
            ? RT.Host.CompileFile(source, root + file)
            : throw RT.Err(
                RT.CLoadError,
                $"{assembly.GetName().Name}.dll {problem}, and does not contain its source"
            );
    }

    Code CompiledGem(string gem, string file, string path)
    {
        if (assembly.GetManifestResourceStream($"{LibraryContents.GemIL}{gem}/{file}") is { } il)
        {
            var context = AssemblyLoadContext.GetLoadContext(assembly) ?? AssemblyLoadContext.Default;
            if (Bootstrap.TryLoad(context, PackedGems.Decompress(il), out _) is { } code)
                return SavedUnit.WithSource(code, () => (RT.ReadFile(path), 1));
        }
        return RT.Host.CompileFile(RT.ReadFile(path), path);
    }

    long? SourceSize(string file)
    {
        using var stream = assembly.GetManifestResourceStream(LibraryContents.Source + file);
        return stream?.Length;
    }

    /// <summary>The DLL, or the program if that has it inside.</summary>
    string Place()
    {
#pragma warning disable IL3000 // it is empty in a single file
        return assembly.Location is { Length: > 0 } path ? path : Environment.ProcessPath ?? "";
#pragma warning restore IL3000
    }

    byte[] Resource(string name)
    {
        using var stream = assembly.GetManifestResourceStream(name);
        if (stream == null)
            return null;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>The module at a path such as <c>Shop::Tax</c>.</summary>
    public static RubyValue Find(string path) =>
        new(
            HostCall.Run(
                path,
                static p => p.Split("::").Aggregate((Value)RT.CObject, RT.ConstIn)
            )
        );

    void Check()
    {
        var missing = new List<string>();
        foreach (var module in contents.Exports.GroupBy(e => e.Module))
        {
            var self = Find(module.Key).Inner;
            HostCall.Run(self, self =>
            {
                foreach (var (_, method, least, most) in module)
                    if (!RT.DefdM(self, method, false))
                        missing.Add($"{module.Key}.{method} is not a public method");
                    else if (
                        (RubyProxy.Misfit(self, method, least, false) ?? RubyProxy.Misfit(self, method, most, false))
                        is { } why
                    )
                        missing.Add($"{module.Key}.{method} {why}");
                return RT.Nil;
            });
        }
        if (missing.Count > 0)
            throw new MissingMethodException(
                $"the Ruby code of {assembly.GetName().Name}.dll does not define what its types say: {string.Join("; ", missing)}"
            );
    }
}

/// <summary>What is in a DLL built from a Ruby project, apart from the generated classes. Later versions must read it too.</summary>
sealed class LibraryContents
{
    public const string ResourceName = "boule/library",
        IL = "boule/il/",
        Source = "boule/source/",
        Data = "boule/data/", // what an entry of a program finds in DATA, from the line __END__ on
        GemIL = "boule/gems/il/",
        GemFiles = "boule/gems/files",
        Daemons = "boule/daemons"; // the launchers of a program that may call Process.daemon, one in each line. It is only there if there are any
    const byte Version = 2,
        WithoutGems = 1; // which older versions of Boule can read

    /// <summary>Relative to the project, with forward slashes. For a program: its first entry.</summary>
    public string Main;
    public List<string> Files = [];
    public List<(string Module, string Method, int Least, int Most)> Exports = [];
    public List<PackedGems.Gem> Gems = [];

    /// <summary>A hash of GemFiles, or empty if the files are next to the program instead</summary>
    public string GemsKey;

    /// <summary>Whether methods check their RBS types. Those of the DLLs that do not say so do not.</summary>
    public bool RbsChecks;

    /// <summary>Whether Dir and File see the files. They do not see those of the DLLs that do not say so.</summary>
    public bool ListsFiles;

    /// <summary>The names of gems whose methods do not check them, even if the others do.</summary>
    public HashSet<string> UncheckedGems = [];

    /// <summary>For a program: its launchers, relative to the DLL and without .exe, and the file that each of them runs.</summary>
    public List<(string Launcher, string File)> Entries = [];

    /// <summary>
    /// The file to run: the first entry if no launcher runs the program, but <c>dotnet X.dll</c>, and null for a launcher that has
    /// another name now. Running the first entry then could do harm.
    /// </summary>
    /// <param name="process">The path of the running program.</param>
    /// <param name="directory">That of the program.</param>
    /// <param name="launcher">The path of the launcher relative to it, if there are several entries.</param>
    public string EntryOf(string process, string directory, out string launcher)
    {
        launcher = null;
        if (process == null || Entries.Count < 2)
            return Main;
        launcher = Path.GetRelativePath(directory, process).Replace('\\', '/');
        if (OperatingSystem.IsWindows() && launcher.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            launcher = launcher[..^4];
        var name = launcher;
        // the build makes sure that no two differ only in case
        return Entries.Find(e => e.Launcher.Equals(name, StringComparison.OrdinalIgnoreCase)).File
            ?? (Path.GetFileName(name).Equals("dotnet", StringComparison.OrdinalIgnoreCase) ? Main : null);
    }

    /// <summary>
    /// The directory the files seem to be in, for <c>__FILE__</c>, <c>require_relative</c> and backtraces. Starts like the paths
    /// .NET puts into deterministic builds.
    /// </summary>
    public static string VirtualRoot(string assembly) => $"/_/{assembly}/";

    /// <summary>The same for a program, whose files seem to be next to its DLL, wherever that is.</summary>
    public static string ProgramRoot(string assembly) => $"{PackedGems.ProgramPrefix}{assembly}/";

    public byte[] Write()
    {
        var bytes = new MemoryStream();
        using (var w = new BinaryWriter(bytes, Encoding.UTF8))
        {
            w.Write(Gems.Count > 0 ? Version : WithoutGems);
            w.Write(Main);
            w.Write(Files.Count);
            Files.ForEach(w.Write);
            w.Write(Exports.Count);
            foreach (var (module, method, least, most) in Exports)
            {
                w.Write(module);
                w.Write(method);
                w.Write(least);
                w.Write(most);
            }
            if (Gems.Count > 0)
            {
                w.Write(GemsKey);
                w.Write(Gems.Count);
                foreach (var gem in Gems)
                {
                    w.Write(gem.Name);
                    w.Write(gem.Version);
                    w.Write(gem.FullName);
                    foreach (var list in new[] { gem.RequirePaths, gem.Files })
                    {
                        w.Write(list.Length);
                        Array.ForEach(list, w.Write);
                    }
                }
            }
            // versions that do not know these do not read on
            w.Write(RbsChecks);
            var gems = Gems.Select(g => g.Name).Where(UncheckedGems.Contains).ToList();
            w.Write(gems.Count);
            gems.ForEach(w.Write);
            w.Write(Entries.Count);
            foreach (var (launcher, file) in Entries)
            {
                w.Write(launcher);
                w.Write(file);
            }
            w.Write(ListsFiles);
        }
        return bytes.ToArray();
    }

    static string[] Strings(BinaryReader r)
    {
        var all = new string[r.ReadInt32()];
        for (int i = 0; i < all.Length; i++)
            all[i] = r.ReadString();
        return all;
    }

    public static LibraryContents Read(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);
        var version = r.ReadByte();
        if (version is not (WithoutGems or Version))
            throw new NotSupportedException("this DLL needs a newer version of Boule");
        var c = new LibraryContents { Main = r.ReadString() };
        for (int n = r.ReadInt32(); n > 0; n--)
            c.Files.Add(r.ReadString());
        for (int n = r.ReadInt32(); n > 0; n--)
            c.Exports.Add((r.ReadString(), r.ReadString(), r.ReadInt32(), r.ReadInt32()));
        if (version != WithoutGems)
        {
            c.GemsKey = r.ReadString();
            for (int n = r.ReadInt32(); n > 0; n--)
                c.Gems.Add(new(r.ReadString(), r.ReadString(), r.ReadString(), Strings(r), Strings(r)));
        }
        c.RbsChecks = r.BaseStream.Position < r.BaseStream.Length && r.ReadBoolean();
        if (r.BaseStream.Position < r.BaseStream.Length)
            c.UncheckedGems = [.. Strings(r)];
        if (r.BaseStream.Position < r.BaseStream.Length)
            for (int n = r.ReadInt32(); n > 0; n--)
                c.Entries.Add((r.ReadString(), r.ReadString()));
        c.ListsFiles = r.BaseStream.Position < r.BaseStream.Length && r.ReadBoolean();
        return c;
    }
}
