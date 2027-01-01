using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>require, load and what they have loaded.</summary>
public static partial class RT
{
    /// <summary>$LOAD_PATH and $LOADED_FEATURES. Programs may change both.</summary>
    static RArray loadPath, features;

    /// <summary>Ruby files that came inside a DLL, by the full path they go by. They win over files on disk.</summary>
    static readonly ConcurrentDictionary<string, Func<Code>> Packed = new();

    /// <summary>Makes a Ruby file that came inside a DLL known by a path, where require finds it.</summary>
    public static void Pack(string path, Func<Code> code) => Packed[Expand(path)] = code;

    /// <summary>What require need not load, because it is always there.</summary>
    static readonly string[] builtIn =
    [
        "enumerator.so",
        "thread.rb",
        "fiber.so",
        "rational.so",
        "complex.so",
        "ruby2_keywords.rb",
        "set.rb",
        "rubygems.rb",
    ];

    /// <summary>A file that require is running. The thread that started it does not wait for it.</summary>
    sealed class Loading
    {
        public readonly ThreadObj By = ThreadObj.Current;
        readonly FiberObj fiber = CurFiber; // null for the root Fiber
        public bool IsMine => By == ThreadObj.Current && fiber == CurFiber;
        public bool IsOf(ThreadObj thread, FiberObj one) => By == thread && fiber == one;
        public readonly OneTime Done = new();
        public bool ByAutoload;
        public readonly List<(RClass Class, string Name, Autoload Autoload)> Defined = [];
    }

    /// <summary>One that waits for a file that another thread or Fiber is loading.</summary>
    /// <param name="blocks">Whether that stops all Fibers of its thread.</param>
    sealed class Waiter(Loading file, bool blocks)
    {
        public readonly ThreadObj By = ThreadObj.Current;
        readonly FiberObj fiber = CurFiber;
        public Loading File => file;

        /// <summary>Whether another file cannot go on before this wait is over.</summary>
        public bool Holds(Loading other) => blocks ? other.By == By : other.IsOf(By, fiber);
    }

    // these are used only while loadLock is held
    static readonly Lock loadLock = new();
    static readonly Dictionary<string, Loading> loading = [];
    static readonly List<Waiter> waiting = [];
    static readonly HashSet<string> featureNames = [];
    static readonly HashSet<string> featureEnds = []; // the same without directories, to see quickly what has not been loaded
    static readonly HashSet<string> featureFiles = []; // the same without symbolic links
    static Value[] knownFeatures; // what $LOADED_FEATURES had when the sets were made

    static void InitFeatures()
    {
        // there are no classes for errors yet. / if it has been deleted
        startDirectory = OperatingSystem.IsWindows() ? CurrentDirectory() : UnixFiles.FindCurrentDirectory() ?? "/";
        // Boule's own part of the standard library
        loadPath = new RArray([new RString(Library)]);
        features = new RArray();
        foreach (var f in builtIn)
            features.Push(Frozen(new RString(f)));
        knownFeatures = null;
        Define(["$:", "$LOAD_PATH", "$-I"], () => loadPath);
        Define(["$\"", "$LOADED_FEATURES"], () => features);
        DA(Sing(loadPath), "resolve_feature_path", 1, 1, (s, b, a) =>
        {
            var name = ToPath(a[0]);
            var directories = LoadDirectories(name);
            lock (loadLock)
            {
                var file = FeatureOf(Resolve(name, directories).File ?? "");
                return !Path.IsPathRooted(file) ? Nil // also for what is always there, such as thread.rb
                    : new RArray([RSymbol.Get(file.EndsWith(".rb") ? "rb" : "so"), new RString(file)]);
            }
        });
        // here from the start in CRuby, but few programs use them
        CObject.K["Pathname"] = new Autoload(Path.Combine(Library, "boule", "pathname.rb"));
        CObject.K["Gem"] = new Autoload(Path.Combine(Library, "boule", "gems.rb"));
        CObject.K["RbConfig"] = new Autoload(Path.Combine(Library, "rbconfig.rb"));
        if (OperatingSystem.IsWindows())
            CObject.K["RubyInstaller"] = new Autoload(Path.Combine(Library, "ruby_installer.rb"));
        foreach (var name in monitors) // RubyGems requires it, so many gems do without
            CObject.K[name] = new Autoload(Path.Combine(Library, "monitor.rb"));
        foreach (var kernel in new[] { CKernel, Sing(CKernel) })
            D1(kernel, "Pathname", (s, a) => ConstGet(CObject, RSymbol.Get("Pathname"), true) is var c && ClassOf(a).Is((RClass)c.O) ? a : Send(c, "new", a));
        CKernel.M["Pathname"].V = Vis.Private;
        DA(CKernel, "require", 1, 1, Require);
        DN(CKernel, "gem", (s, b, a) =>
            a.Length == 0 ? throw ArgErr(0, "1+") : Send(ConstGet(CObject, RSymbol.Get("Gem"), true), "__gem", a[0], new RArray(a[1..]))
        );
        CKernel.M["gem"].V = Vis.Private;
        DA(CKernel, "load", 1, 2, Load);
        CKernel.M["require"].Waiting = RequireAsync;
        CKernel.M["load"].Waiting = LoadAsync;
    }

    /// <summary>Where the files of Boule's own standard library are.</summary>
    public static readonly string Library = Expand(Path.Combine(AppContext.BaseDirectory, "rubylib"));

    /// <summary>Where the files of CRuby's RubyGems and Bundler are. Only the commands gem and bundle have its lib in $LOAD_PATH.</summary>
    static readonly string OriginalGems = Expand(Path.Combine(AppContext.BaseDirectory, "rubygems"));

    /// <summary>What the names of the compiled files of OriginalGems start with, since some are in both places.</summary>
    public const string OriginalGemsPrefix = "gems:";

    /// <summary>Where the gems are that Boule has as if they were installed, such as csv and irb: a directory like the others that Gem.path names.</summary>
    public static readonly string BundledGems = Expand(Path.Combine(AppContext.BaseDirectory, "bundled"));

    /// <summary>The same as OriginalGemsPrefix for these.</summary>
    public const string BundledGemsPrefix = "bundled:";

    /// <summary>The full path of a file in there. Compiled files of the library call this, because they do not know where they are.</summary>
    public static string InLibrary(string file) =>
        file.StartsWith(OriginalGemsPrefix, StringComparison.Ordinal) ? OriginalGems + "/" + file[OriginalGemsPrefix.Length..]
        : file.StartsWith(BundledGemsPrefix, StringComparison.Ordinal) ? BundledGems + "/" + file[BundledGemsPrefix.Length..]
        : Library + "/" + file;

    /// <summary>The opposite of InLibrary, or null for a file of the program</summary>
    static string NameInLibrary(string file) =>
        file.StartsWith(Library + "/", StringComparison.Ordinal) ? file[(Library.Length + 1)..]
            : file.StartsWith(OriginalGems + "/", StringComparison.Ordinal) ? OriginalGemsPrefix + file[(OriginalGems.Length + 1)..]
            : file.StartsWith(BundledGems + "/", StringComparison.Ordinal) ? BundledGemsPrefix + file[(BundledGems.Length + 1)..]
            : null;

    public static bool IsInLibrary(string file) => NameInLibrary(file) != null;

    /// <summary>Runs Define of a class in Boule.StandardLibrary, which is only loaded when a program needs it.</summary>
    static void LoadLibrary(string name)
    {
        System.Reflection.Assembly library;
        try
        {
            library = System.Reflection.Assembly.Load("Boule.StandardLibrary");
        }
        catch (FileNotFoundException)
        {
            throw Err(CLoadError, "Boule.StandardLibrary.dll is missing");
        }
        library.GetType("Boule.StandardLibrary." + name, true).GetMethod("Define").CreateDelegate<Action>()();
    }

    /// <summary>Sets DATA for a main program with __END__. It is a File, or a StringIO if the program does not come from one that is still there.</summary>
    /// <param name="end">Where __END__ is.</param>
    public static void DefineData(byte[] source, int end)
    {
        if (Backtrace.MainFile == "-e")
            return;
        if (Backtrace.MainFile == "-") // what follows is still there to be read
        {
            CObject.K["DATA"] = GvGet("$stdin");
            return;
        }
        int line = source.AsSpan(end).IndexOf((byte)'\n');
        int left = line < 0 ? 0 : source.Length - (end + line + 1);
        var name = new RString(Backtrace.MainFile);
        if (Truthy(Send(CObject.K["File"], "file?", name)) && EndsWith(Backtrace.MainFile, source.AsSpan(end))) // not a pipe, which has been read
        {
            var file = Send(CObject.K["File"], "open", name);
            Send(file, "pos=", ToLong(Send(file, "size")) - left); // with -x, the source is not all of the file
            CObject.K["DATA"] = file;
            return;
        }
        if (OperatingSystem.IsWindows())
            source = [.. source.AsSpan(0, end), .. WithoutReturns(source.AsSpan(end))];
        Require(Nil, null, [new RString("stringio")]);
        line = source.AsSpan(end).IndexOf((byte)'\n');
        var text = Frozen(new RString(source) { Enc = (REnc)Send(CEncoding, "default_external").O });
        var data = Send(CObject.K["StringIO"], "new", text);
        Send(data, "pos=", (long)(line < 0 ? source.Length : end + line + 1));
        CObject.K["DATA"] = data;

        static bool EndsWith(string path, ReadOnlySpan<byte> end)
        {
            try
            {
                using var file = System.IO.File.OpenRead(path);
                if (file.Length < end.Length)
                    return false;
                file.Seek(-end.Length, SeekOrigin.End);
                var last = new byte[end.Length];
                file.ReadExactly(last);
                return end.SequenceEqual(last);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Puts directories in front of $LOAD_PATH.</summary>
    public static void AddLoadPath(IEnumerable<string> directories) =>
        loadPath.Splice(0, 0, [.. directories.Select(d => (Value)new RString(d))]);

    // These and their async versions must keep a stack frame of their own: backtraces show them.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Value Require(Value s, Proc b, Value[] a)
    {
        var name = ToPath(a[0]);
        Value loaded = RequireFile(name);
        return loaded;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static async Task<Value> RequireAsync(Value s, Proc b, Value[] a) => await RequireFileAsync(ToPath(a[0]));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Value Load(Value s, Proc b, Value[] a)
    {
        var (file, name, wrap) = ToLoad(a);
        RunFile(file, name, wrap);
        Value loaded = true;
        return loaded;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static async Task<Value> LoadAsync(Value s, Proc b, Value[] a)
    {
        var (file, name, wrap) = ToLoad(a);
        var code = CodeOf(file, name);
        await code.ACall0(SelfOf(code, wrap), null);
        return true;
    }

    static (string File, string Name, RClass Wrap) ToLoad(Value[] a)
    {
        var name = ToPath(a[0]);
        string[] directories = [.. LoadDirectories(name), CurrentDirectory()];
        var file = Places(name, directories).FirstOrDefault(f => IsFile(f) && !IsHidden(f, name, directories))
            ?? throw CannotLoad(name);
        var wrap = a.Length < 2 || !Truthy(a[1]) ? null
            : a[1].O is RClass { IsMod: true } m ? m
            : new RClass(null, null, true);
        NoteRealFile(file);
        return (file, name, wrap);
    }

    [CompiledCode(1)]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Value ReqRel(string file, Value n)
    {
        var name = ToPath(n);
        Value loaded = RequireFile(Beside(file, name));
        return loaded;
    }

    /// <summary>ReqRel in a Fiber, which the file can suspend.</summary>
    [CompiledCode]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<Value> ReqRelAsync(string file, Value n) => await RequireFileAsync(Beside(file, ToPath(n)));

    static bool ownRequireRelative; // some class or object of the program defines it

    static Code OwnRequireRelative(Value self) =>
        ownRequireRelative && ClassOf(self).Find("require_relative") is { } m && m.Owner != CKernel ? m.Traced() : null;

    /// <summary>`require_relative` without a receiver, which the object can define itself.</summary>
    [CompiledCode]
    public static Value ReqRelBy(Value self, string file, Value n) =>
        OwnRequireRelative(self) is { } own ? own.Call1(self, null, n) : ReqRel(file, n);

    /// <summary>ReqRelBy in a Fiber.</summary>
    [CompiledCode]
    public static async Task<Value> ReqRelByAsync(Value self, string file, Value n) =>
        OwnRequireRelative(self) is { } own ? await own.ACall1(self, null, n) : await ReqRelAsync(file, n);

    static (string File, string Directory) movedProgram;

    /// <summary>
    /// For a main program in a DLL, which knows its source only by the path that the build got: require_relative first looks next to the DLL.
    /// </summary>
    /// <param name="file">The name of the source in the DLL.</param>
    public static void RunsFrom(string dll, string file) => movedProgram = (file, DirName(RealPath(dll)));

    /// <summary>What require_relative means by a name in this file.</summary>
    static string Beside(string file, string name)
    {
        if (movedProgram.File == file && Expand(name, movedProgram.Directory) is var path && IsThere(path))
            return path;
        return Expand(name, DirectoryOf(file));

        static bool IsThere(string path)
        {
            lock (loadLock)
                return Resolve(path, []).File != null;
        }
    }

    /// <summary>require_relative in a string of code, which has a directory only if the program gave it a file name.</summary>
    public static Value ReqRelOfEvalBy(Value self, string file, Value n) =>
        OwnRequireRelative(self) is { } own ? own.Call1(self, null, n) : ReqRelOfEval(file, n);

    /// <summary>For DLLs of an older Boule.</summary>
    public static Value ReqRelOfEval(string file, Value n) =>
        IsUnnamed(file)
            ? throw Err((RClass)CObject.K["LoadError"].O, "cannot infer basepath")
            : RequireFile(Expand(ToPath(n), DirName(Expand(file, null))));

    /// <summary>__dir__ in a string of code</summary>
    public static Value DirOfEval(string file) => IsUnnamed(file) ? Nil : new RString(DirName(file));

    static bool IsUnnamed(string file) => file.StartsWith("(eval at ", StringComparison.Ordinal);

    [CompiledCode(1)]
    public static Value DirOf(string file) => new RString(file is "-e" or "-" && file == Backtrace.MainFile ? "." : DirectoryOf(file));

    static string startDirectory; // the main program may have a relative path

    // of files found through a symbolic link, which may be gone later
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> realFiles = new();

    internal static string RealFile(string file) => realFiles.GetValueOrDefault(file) ?? FromStart(file);

    static string NoteRealFile(string file)
    {
        var real = RealPath(file);
        if (real != file)
            realFiles[file] = OperatingSystem.IsWindows() ? RealPathAsGiven(file) : real;
        return real;
    }

    /// <summary>The directory that a Ruby file is really in, even if it was found through a symbolic link.</summary>
    static string DirectoryOf(string file) => DirName(FromStart(file));

    // a file name that begins with ~ is not a home directory
    static string FromStart(string file) =>
        RealPathAsGiven(Expand(PackedGems.Locate(file) is var path && path.StartsWith('~') ? "./" + path : path, startDirectory));

    /// <summary>Runs a Ruby file for a .NET program.</summary>
    /// <param name="once">Not again if it has run before.</param>
    public static Value LoadFile(string path, bool once)
    {
        var full = Expand(path);
        if (once)
            return RequireFile(full);
        RunFile(full, path, null);
        return true;
    }

    /// <summary>The same as File.ReadAllBytes, also for files that are only in the program, and if the name or that of the current directory is not UTF-8.</summary>
    public static byte[] ReadFile(string path)
    {
        try
        {
            return ReadFromDisk(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException && PackedFiles.Find(path)?.Source != null)
        {
            return PackedFiles.Read(path) ?? throw new FileNotFoundException();
        }
    }

    static byte[] ReadFromDisk(string path)
    {
        if (OperatingSystem.IsWindows() || path.StartsWith('/') && RawText.IsPlain(path))
            return File.ReadAllBytes(path);
        int number = SystemCalls.Open(path, 0, 0);
        if (number < 0)
            throw new FileNotFoundException();
        using var file = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(number, true), FileAccess.Read);
        var all = new MemoryStream();
        file.CopyTo(all);
        return all.ToArray();
    }

    /// <summary>Why <see cref="ReadFile"/> has failed.</summary>
    public static string WhyUnreadable(string path) =>
        FileStatus.Of(path) is not { Error: 0 } status ? "No such file or directory"
        : status.Kind == FileStatus.Folder ? "Is a directory"
        : "Permission denied";

    /// <summary>Goes to a directory before the program starts.</summary>
    public static bool TryChangeDirectory(string path)
    {
        return OperatingSystem.IsWindows() ? WindowsPaths.GoTo(path) : UnixFiles.chdir(path) == 0;
    }

    public static bool IsFile(string path) =>
        Packed.ContainsKey(path)
        || (OperatingSystem.IsWindows() ? File.Exists(path) : FileStatus.Of(path) is { Error: 0 } status && status.Kind != FileStatus.Folder)
        || PackedFiles.Find(path)?.Source != null;

    /// <summary>Whether a name says where the file is, so that $LOAD_PATH does not matter.</summary>
    static bool IsExplicit(string name) =>
        name.StartsWith('~') || Path.IsPathRooted(name) || name.StartsWith("./") || name.StartsWith("../")
        || OperatingSystem.IsWindows() && (name.StartsWith(@".\") || name.StartsWith(@"..\"));

    /// <summary>The directories of $LOAD_PATH, if they matter for this name. May call Ruby methods.</summary>
    static string[] LoadDirectories(string name)
    {
        if (IsExplicit(name))
            return [];
        var known = searchPath;
        if (known == null || !known.Fits(loadPath.Now))
            searchPath = known = new SearchPath(loadPath.ToArray());
        return known.Directories();
    }

    static volatile SearchPath searchPath;

    /// <summary>
    /// $LOAD_PATH without symbolic links. As in CRuby, they are only followed again when $LOAD_PATH has changed, so the strings in there get
    /// frozen. Doing it at every require takes seconds in a program with many gems.
    /// </summary>
    sealed class SearchPath
    {
        readonly Value[] given;
        readonly string[] real; // null for what is looked at each time: paths in a home directory, and objects with to_path
        readonly int[] relative;
        readonly bool changes;
        (string From, string[] Real) here; // the relative ones, and the current directory they were found in

        public SearchPath(Value[] given)
        {
            this.given = given;
            real = new string[given.Length];
            var relative = new List<int>();
            for (int i = 0; i < given.Length; i++)
            {
                var path = ToPath(given[i]);
                if (given[i].O is not RString s || path.StartsWith('~'))
                {
                    changes = true;
                    continue;
                }
                s.Frozen = true;
                if (!Path.IsPathRooted(path))
                    relative.Add(i);
                real[i] = RealPath(path);
            }
            this.relative = [.. relative];
            if (relative.Count > 0)
                here = (CurrentDirectory(), real);
        }

        public bool Fits(ReadOnlySpan<Value> now)
        {
            if (now.Length != given.Length)
                return false;
            for (int i = 0; i < now.Length; i++)
                if (!Same(now[i], given[i]))
                    return false;
            return true;
        }

        public string[] Directories()
        {
            var all = real;
            if (relative.Length > 0)
                lock (relative)
                {
                    var from = CurrentDirectory();
                    if (from != here.From)
                    {
                        all = [.. real];
                        foreach (int i in relative)
                            all[i] = RealPath(ToPath(given[i]));
                        here = (from, all);
                    }
                    all = here.Real;
                }
            if (!changes)
                return all;
            all = [.. all];
            for (int i = 0; i < all.Length; i++)
                all[i] ??= RealPath(ToPath(given[i]));
            return all;
        }
    }

    static IEnumerable<string> Places(string name, string[] directories) =>
        IsExplicit(name) ? [Expand(name)]
        : IsPlain(name) ? directories.Select(d => d.EndsWith('/') ? d + name : d + "/" + name)
        : directories.Select(d => Expand(name, d));

    /// <summary>Whether a name only has to be put after a directory: nothing in it is empty, . or .., and Windows changes nothing.</summary>
    static bool IsPlain(string name) =>
        !OperatingSystem.IsWindows() && name.Length > 0 && name[^1] != '/' && name[0] != '.' && !name.Contains("//") && !name.Contains("/.");

    static RubyError CannotLoad(string name, string note = null)
    {
        var e = Err(CLoadError, "cannot load such file -- " + name + (note == null ? "" : $" ({note})"));
        IvPut(e.Exc, "@path", name);
        return e;
    }

    /// <summary>Makes the sets fit $LOADED_FEATURES if the program has changed it.</summary>
    static void SyncFeatures()
    {
        if (knownFeatures != null && features.Count == knownFeatures.Length)
        {
            int same = 0;
            while (features.TryGet(same, out var x) && same < knownFeatures.Length && Same(x, knownFeatures[same]))
                same++;
            if (same == knownFeatures.Length)
                return;
        }
        knownFeatures = features.ToArray();
        featureNames.Clear();
        featureEnds.Clear();
        featureFiles.Clear();
        foreach (var f in knownFeatures)
            if (f.O is RString s)
            {
                featureNames.Add(s.ToString());
                featureEnds.Add(EndOf(s.ToString()));
                if (Path.IsPathRooted(s.ToString()))
                    featureFiles.Add(RealPath(s.ToString()));
            }
    }

    /// <summary>
    /// What Ruby programs see as the path of a file: etc.so.rb of the library has in Boule what is in etc.so in CRuby. They see it as etc.so.dll, since
    /// RbConfig says that extensions end like that.
    /// </summary>
    static string FeatureOf(string file) => IsInLibrary(file) ? FeatureEndOf(file) : file;

    static void AddFeature(string file)
    {
        file = FeatureOf(file);
        SyncFeatures();
        Value name = Frozen(new RString(file));
        features.Push(name);
        knownFeatures = [.. knownFeatures, name]; // not what is in features now, which another thread may just have changed
        featureNames.Add(file);
        featureEnds.Add(EndOf(file));
        featureFiles.Add(NoteRealFile(file));
    }

    /// <summary>What a program under Bundler can and cannot require</summary>
    /// <param name="Hidden">Libraries of Boule that are not found, because CRuby has them as gems that the Gemfile has to name</param>
    /// <param name="Watched">Those that are found, but with a warning</param>
    /// <param name="Warn">A Proc that gets the name of a file that is missing or watched</param>
    sealed record Bundle(string[] Hidden, string[] Watched, Value Warn);

    static volatile Bundle bundle;

    static void HideLibraries(string[] hidden, string[] watched, Value warn) => bundle = warn.IsNil ? null : new(hidden, watched, warn);

    /// <summary>The files of a gem are all in a directory with its name, or in one file.</summary>
    static string LibraryOf(string file) => file.Split('/', '.')[0];

    /// <summary>Whether a file that was found in $LOAD_PATH belongs to a library that the Gemfile has to name, is only there on Windows, or is for a newer digest</summary>
    static bool IsHidden(string file, string name, string[] directories) =>
        !OperatingSystem.IsWindows() && (file.StartsWith(Library + "/win32/", StringComparison.Ordinal) || file.StartsWith(Library + "/ruby_installer", StringComparison.Ordinal))
        || bundle is { } b && !IsExplicit(name) && file.StartsWith(Library + "/", StringComparison.Ordinal)
        && b.Hidden.Contains(LibraryOf(file[(Library.Length + 1)..]))
        || IsOfNewerDigest(file, directories);

    /// <summary>
    /// Whether this is a part of the gem digest from 3.3 on, which Boule has for those who use that, and CRuby 4.0 has not: a file of that name is then
    /// in another gem, such as digest-crc.
    /// </summary>
    static bool IsOfNewerDigest(string file, string[] directories) =>
        (file == Library + "/digest/crc32.rb" || file == Library + "/digest/blake3.rb")
        && Places("digest/version.rb", directories).FirstOrDefault(IsFile) == Library + "/digest/version.rb";

    /// <summary>CRuby gives its warning before it looks for the file, also if that has been loaded.</summary>
    static bool IsWatched(string name) =>
        bundle is { } b && !IsExplicit(name) && LibraryOf(name) is var library && (b.Watched.Contains(library) || b.Hidden.Contains(library));

    static void WarnOfBundle(string name)
    {
        if (bundle is { } b && !IsExplicit(name))
            Send(b.Warn, "call", new RString(name));
    }

    /// <summary>What a file can be called that require finds by a name. A Ruby file anywhere goes before a native library.</summary>
    static string[] NamesFor(string name) =>
        name.EndsWith(".rb") ? [name]
        : name.EndsWith(CompiledExtension) ? [name, name[..^4] + ".rb"] // see FeatureOf
        : name.EndsWith(".so") || name.EndsWith(".o") || OperatingSystem.IsMacOS() && name.EndsWith(".bundle") // what CRuby calls them there; psych.so.rb is psych.so for Boule
            ? [Path.ChangeExtension(name, CompiledExtension), Path.ChangeExtension(name, ".so"), Path.ChangeExtension(name, ".so.rb"), name + ".rb"]
        : [name + ".rb", name + CompiledExtension, name + ".so", name + ".so.rb"];

    static string EndOf(string file) => file[(file.LastIndexOf('/') + 1)..];

    /// <summary>Which of these files has been loaded, or null. Does not look at the disk.</summary>
    /// <param name="name">One of NamesFor, which $LOADED_FEATURES may have without a directory.</param>
    static string LoadedAs(string name, IEnumerable<string> places)
    {
        var end = EndOf(name);
        if (!featureEnds.Contains(end) && !featureEnds.Contains(FeatureEndOf(end)))
            return null;
        return featureNames.Contains(name) ? name : places.FirstOrDefault(file => featureNames.Contains(FeatureOf(file)));
    }

    static string FeatureEndOf(string end) => end.EndsWith(".so.rb") ? end[..^6] + CompiledExtension : end;

    /// <summary>Whether a file for this name has been loaded, and else the one that is being loaded. As in CRuby, only those count, not what is on the disk.</summary>
    static bool IsProvided(string name, string[] directories, out Loading by)
    {
        by = null;
        lock (loadLock)
        {
            SyncFeatures();
            foreach (var n in NamesFor(name)) // openssl.rb may still be running when openssl.so has been loaded
            {
                if (LoadedAs(n, Places(n, directories)) != null)
                    return true;
                foreach (var (file, now) in loading)
                    if (file.EndsWith(EndOf(n), StringComparison.Ordinal) && Places(n, directories).Contains(file))
                    {
                        by = now;
                        return false;
                    }
            }
            return featureNames.Contains(name);
        }
    }

    /// <summary>Finds what require means by a name.</summary>
    /// <returns>The file, null if there is none, and whether it has been loaded.</returns>
    static (string File, bool Loaded) Resolve(string name, string[] directories)
    {
        SyncFeatures();
        foreach (var n in NamesFor(name))
        {
            var places = Places(n, directories).ToArray();
            if (LoadedAs(n, places) is { } loaded)
                return (loaded, true);
            foreach (var file in places)
                if (HasDebugger && file.EndsWith("/debug/debug.so", StringComparison.Ordinal) && IsFile(file))
                    return Resolve(InLibrary("debug/debug.so.rb"), []); // what CRuby compiled
                else if (IsFile(file) && !IsHidden(file, name, directories))
                    return name is ("strscan" or "strscan.rb") && OnlyChoosesEngine(file) ? Resolve("strscan.so", directories) : (file, featureFiles.Contains(RealPath(file)));
        }
        return featureNames.Contains(name) ? (name, true) : (null, false);
    }

    /// <summary>
    /// Whether a file is lib/strscan.rb of the gem from 3.1.8 on. It only requires what fits RUBY_ENGINE, and raises an error for one that it does not
    /// know. For Boule that would be strscan.so, which is taken instead, and requires strscan/strscan.rb of the gem.
    /// </summary>
    static bool OnlyChoosesEngine(string file) => IsFile(file[..^3] + "/strscan.rb");

    static readonly string[] monitors = ["Monitor", "MonitorMixin"];

    static bool withoutGems;

    /// <summary>For a program that was built from a project: what is installed on the machine does not matter, as in one that embeds Ruby.</summary>
    public static bool IgnoresInstalledGems;
    static (Value Module, Code Method) gems;

    /// <summary>For --disable-gems: there is no Gem, and only $LOAD_PATH counts.</summary>
    public static void WithoutGems()
    {
        withoutGems = true;
        gems = (CObject.K["Gem"], CKernel.M["gem"]);
        CObject.K.Remove("Gem");
        foreach (var name in monitors)
            CObject.K.Remove(name);
        CKernel.M.Remove("gem");
    }

    /// <summary>For a program that requires rubygems although it was started without.</summary>
    static bool WithGems()
    {
        withoutGems = false;
        (CObject.K["Gem"], CKernel.M["gem"]) = gems;
        return true;
    }

    [ThreadStatic]
    static bool findsGem;

    /// <summary>
    /// Whether an installed gem has a file that is not in $LOAD_PATH, which it is then. A .NET program that embeds Ruby does not depend on what
    /// is installed on the machine, unless it asks for it, so there only the gems count that come with Boule.
    /// </summary>
    /// <param name="note">What to say about a gem in use that has a C extension, if the file may belong to that</param>
    static bool ActivateGemFor(string name, out string note)
    {
        note = null;
        if (withoutGems || findsGem || IsExplicit(name))
            return false;
        findsGem = true;
        try
        {
            var gem = ConstGet(CObject, RSymbol.Get("Gem"), true);
            if (!Truthy(Send(gem, "respond_to?", RSymbol.Get("__extension_for"))))
                return false; // the original RubyGems, whose own `require` does this
            if (Truthy(Send(gem, Embedded ? "__try_activate_bundled" : "try_activate", new RString(name))))
                return true;
            note = TryStr(Send(gem, "__extension_for", new RString(name)))?.ToString();
            return false;
        }
        finally
        {
            findsGem = false;
        }
    }

    /// <summary>Whether a wait for a file would never end, since who loads it waits, maybe through others, for the one that waits here.</summary>
    static bool WouldDeadlock(Waiter me)
    {
        var file = me.File;
        for (int i = 0; i <= waiting.Count; i++)
            if (me.Holds(file))
                return true;
            else if (waiting.Find(x => x.Holds(file)) is { } next)
                file = next.File;
            else
                return false;
        return true;
    }

    /// <summary>At the end of a thread: its Fibers never finish the files in which they are.</summary>
    internal static void AbandonFiles(ThreadObj thread)
    {
        List<Loading> left = null;
        lock (loadLock)
        {
            waiting.RemoveAll(x => x.By == thread);
            foreach (var (name, file) in loading)
                if (file.By == thread)
                {
                    (left ??= []).Add(file);
                    loading.Remove(name);
                }
        }
        if (left != null)
            foreach (var file in left)
            {
                Disclose(file, false);
                file.Done.Set();
            }
    }

    /// <summary>The end of the name of a C extension that was compiled for Boule: x.so.dll does what x.so does in CRuby.</summary>
    const string CompiledExtension = ".so.dll";

    static Action<string> loadExtension;
    static bool? loadsExtensions;

    /// <summary>Whether C extensions can be loaded, which needs Boule.CApi.</summary>
    public static bool LoadsExtensions
    {
        get
        {
            try
            {
                return loadsExtensions ??= Assembly.Load("Boule.CApi") != null;
            }
            catch (FileNotFoundException)
            {
                return (loadsExtensions = false).Value;
            }
        }
    }

    static void LoadExtension(string file)
    {
        try
        {
            loadExtension ??= Assembly.Load("Boule.CApi").GetType("Boule.CApi.Extension").GetMethod("Load").CreateDelegate<Action<string>>();
        }
        catch (FileNotFoundException)
        {
            throw Err(CLoadError, $"this program was built without support for C extensions - {file}");
        }
        loadExtension(file);
    }

    /// <summary>The file in which the gem concurrent-ruby asks for the engine. It does not know Boule, which adds what it needs.</summary>
    const string ConcurrentRubyEngine = "/concurrent/utility/engine.rb";

    /// <summary>Whether that file has just run, and not one of another program with the same name: it defines a module and extends Concurrent with it.</summary>
    static bool HasConcurrentRuby()
    {
        static RClass Module(RClass c, string n) => c != null && PeekOwnConst(c, n, out var v) && v.O is RClass { IsMod: true } m ? m : null;
        var gem = Module(CObject, "Concurrent");
        return Module(Module(gem, "Utility"), "EngineDetector") is { } detector && ClassOf(gem).Is(detector);
    }

    /// <summary>Files of gems, and what Boule runs after them. These look themselves whether it is the gem, and not another file of that name.</summary>
    static readonly (string End, string Addition)[] additions =
    [
        ("/action_view/template.rb", "boule/rails/template.rb"),
        ("/action_dispatch/middleware/exception_wrapper.rb", "boule/rails/exception_wrapper.rb"),
        ("/skiptrace.rb", "boule/bindex.rb"),
        ("/bootsnap/cli.rb", "boule/bootsnap_cli.rb"),
        ("/mini_racer/version.rb", "boule/mini_racer.rb"),
        ("/rb_sys/mkmf.rb", "boule/rb_sys.rb"),
        ("/rake/baseextensiontask.rb", "boule/rake_compiler.rb"),
        ("/io/event/selector.rb", "boule/io_event.rb"),
        ("/stackprof.rb", "boule/stackprof.rb"),
        ("/vernier/collector.rb", "boule/vernier.rb"),
    ];

    /// <summary>What a require does next.</summary>
    enum Next
    {
        Nothing, // the file has run before
        Run,
        Wait, // for another thread that is running it
        Gems,
    }

    /// <summary>One call of require, without what can suspend a Fiber: running the file, and waiting for another thread that does.</summary>
    sealed class Requiring
    {
        readonly string name;
        readonly bool warned;
        string[] directories;
        bool searched;
        Loading mine;
        Waiter place;
        string file;
        readonly bool byAutoload;

        public Requiring(string name)
        {
            this.name = name;
            byAutoload = autoloading == name;
            if (withoutGems && name is "rubygems" or "rubygems.rb" && Resolve(name, LoadDirectories(name)) is ("rubygems.rb", true))
                return;
            warned = IsWatched(name);
            if (warned)
                WarnOfBundle(name);
            if (IsAwaitedHelper(name))
                LoadMessageHelpers();
            directories = LoadDirectories(name);
        }

        /// <summary>Finds the file. After Run comes Finish, after Wait StopWaiting and Next again.</summary>
        /// <param name="blocks">Whether a wait stops all Fibers of the thread.</param>
        public Next Next(bool blocks)
        {
            if (directories == null)
                return RT.Next.Gems;
            bool circular;
            while (true)
            {
                (mine, place) = (null, null);
                circular = false;
                lock (loadLock)
                {
                    (file, bool loaded) = Resolve(name, directories);
                    if (loaded)
                        return RT.Next.Nothing;
                    if (file == null)
                    {
                        if (searched)
                            throw CannotLoad(name);
                    }
                    else if (!file.EndsWith(".rb") && !file.EndsWith(CompiledExtension))
                        throw Err(CLoadError, "Boule cannot load C extensions -- " + file);
                    else if (!loading.TryGetValue(file, out var other))
                        loading[file] = mine = new() { ByAutoload = byAutoload };
                    else if (!(circular = WouldDeadlock(place = new(other, blocks))))
                        waiting.Add(place);
                    else if (blocks && other.By == ThreadObj.Current && !other.IsMine) // that Fiber waits in the file, and only goes on after this one
                        throw ThreadError("deadlock; lock already owned by another fiber belonging to the same thread");
                }
                if (file != null)
                    break;
                if (!ActivateGemFor(name, out var note))
                {
                    if (!warned)
                        WarnOfBundle(name);
                    throw CannotLoad(name, note);
                }
                searched = true;
                directories = LoadDirectories(name);
            }
            if (mine != null)
                return RT.Next.Run;
            if (!circular)
                return RT.Next.Wait;
            if (Truthy(Verbose))
                Warn($"loading in progress, circular require considered harmful - {file}");
            return RT.Next.Nothing;
        }

        /// <summary>The program in the file, or null for a C extension, which this loads.</summary>
        public Code Program()
        {
            if (!file.EndsWith(CompiledExtension))
            {
                if (IsPowerAssert(file))
                    LoadPowerAssert(file);
                else if (IsDebugGem(file))
                    LoadDebugGem(file);
                else
                    return CodeOf(file, name);
                return null;
            }
            LoadExtension(file);
            return null;
        }

        public void AfterRun()
        {
            if (file.EndsWith(ConcurrentRubyEngine, StringComparison.Ordinal) && HasConcurrentRuby())
                RequireFile(InLibrary("boule/concurrent_ruby.rb"));
            foreach (var (end, addition) in additions)
                if (file.EndsWith(end, StringComparison.Ordinal))
                    RequireFile(InLibrary(addition));
        }

        public void Finish(bool done)
        {
            lock (loadLock)
                if (loading.GetValueOrDefault(file) != mine)
                    return; // see AbandonFiles
            Disclose(mine, done);
            lock (loadLock)
            {
                if (done) // otherwise requiring it again tries again
                    AddFeature(file);
                loading.Remove(file);
            }
            mine.Done.Set();
        }

        public OneTime Over => place.File.Done;

        public void StopWaiting()
        {
            lock (loadLock)
                waiting.Remove(place);
        }
    }

    /// <summary>Runs a file unless it has run before. Of several threads one runs it and the others wait.</summary>
    static bool RequireFile(string name)
    {
        var require = new Requiring(name);
        while (true)
            switch (require.Next(true))
            {
                case Next.Nothing:
                    return false;
                case Next.Gems:
                    return WithGems();
                case Next.Run:
                    bool done = false;
                    try
                    {
                        require.Program()?.Call0(Main, null);
                        require.AfterRun();
                        done = true;
                    }
                    finally
                    {
                        require.Finish(done);
                    }
                    return true;
                case Next.Wait:
                    try
                    {
                        require.Over.Wait(ThreadObj.Never);
                    }
                    finally
                    {
                        require.StopWaiting();
                    }
                    break;
            }
    }

    /// <summary>The same in a Fiber, which the file can suspend.</summary>
    static async Task<bool> RequireFileAsync(string name)
    {
        var require = new Requiring(name);
        var scheduler = SchedulerNow;
        while (true)
            switch (require.Next(scheduler.IsNil))
            {
                case Next.Nothing:
                    return false;
                case Next.Gems:
                    return WithGems();
                case Next.Run:
                    bool done = false;
                    try
                    {
                        if (require.Program() is { } program)
                            await program.ACall0(Main, null);
                        require.AfterRun();
                        done = true;
                    }
                    finally
                    {
                        FiberWaits.Later(() => require.Finish(done));
                        await FiberWaits.TellAsync();
                    }
                    return true;
                case Next.Wait:
                    try
                    {
                        if (!scheduler.IsNil)
                            await require.Over.WaitAsync(scheduler, ThreadObj.Current, ThreadObj.Never);
                        else
                            require.Over.Wait(ThreadObj.Never);
                    }
                    finally
                    {
                        require.StopWaiting();
                    }
                    break;
            }
    }

    /// <param name="wrap">The module that gets the constants and methods the file defines, instead of Object.</param>
    static void RunFile(string file, string name, RClass wrap)
    {
        var code = CodeOf(file, name);
        code.Call0(SelfOf(code, wrap), null);
    }

    /// <summary>The value of a file that has one, such as a .gemspec</summary>
    internal static Value ValueOf(string file) => CodeOf(file, file).Call0(Main, null);

    static Code CodeOf(string file, string name)
    {
        if (Packed.TryGetValue(file, out var packed))
            return packed();
        if (NameInLibrary(file) is { } known && Host.LibraryFile(known) is { } compiled)
            return Loaded(compiled);
        byte[] source;
        try
        {
            source = ReadFile(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw CannotLoad(name);
        }
        return Loaded(Host.CompileFile(source, file));

        Code Loaded(Code program)
        {
            if (Traces(TraceEvents.script_compiled))
                Trace(TraceEvents.script_compiled, Main, null, file, 0);
            return program;
        }
    }

    /// <summary>What self is in a file. Prepares the code if there is a module around it.</summary>
    static Value SelfOf(Code code, RClass wrap)
    {
        if (wrap == null)
            return Main;
        var self = RObject.New(CObject, RObject.UsuallyInside);
        var own = Sing(self);
        foreach (var (n, m) in Sing(Main).M)
            Def(own, n, m.Clone());
        foreach (var n in new[] { "include", "public", "private" })
        {
            DN(own, n, (s, b, a) => Send(wrap, n, a));
            own.M[n].V = Vis.Private;
        }
        own.Inc.AddRange(Sing(Main).Inc.All);
        Include(own, wrap);
        Invalidate(null);
        code.Cref = new Cref(wrap, null);
        code.DefTarget = wrap;
        code.DefVis = Vis.Private;
        code.Wrapped = true;
        return self;
    }
}
