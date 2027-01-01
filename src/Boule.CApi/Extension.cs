using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Boule.Runtime;

namespace Boule.CApi;

/// <summary>
/// A C extension that Rilica has compiled to IL, together with c/boule.c: `x.so.dll` stands for the `x.so` of CRuby. The assembly has the functions of C as
/// static methods of its class Exports. It calls <see cref="Api"/> directly. The two assemblies of Rilica that it needs are those of Boule. Extensions of the first
/// versions have them after the end of their own, as do those of a Boule that was built without them (lib/boule/link_extension.rb writes them there).
/// </summary>
unsafe class Extension : ExtensionCode
{
    readonly delegate*<void*, int, int, void*, long, long> method;
    readonly delegate*<void*, long, long, int, void*, long, long> block;
    readonly delegate*<void*, void*, void> data;
    readonly delegate*<void*, int, void*, long> any;
    readonly nint start,
        initialize;
    readonly FieldInfo tableField;
    int* table;

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Extension> loaded = [];

    /// <summary>A function or variable of an extension that the program has loaded, or 0.</summary>
    internal static nint Symbol(string file, string name) => loaded.TryGetValue(file, out var code) ? code.Symbol(name) : 0;

    readonly Type exports;

    /// <summary>The file of a loaded extension that is IL and has this function of C. Machine code cannot call it, because it only exists in .NET.</summary>
    protected static string InIl(string function) =>
        loaded.FirstOrDefault(x => x.Value.exports?.Assembly.GetTypes().Any(t => t.GetMember(function, MemberTypes.Method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic).Length > 0) == true).Key;

    /// <summary>The files of all loaded extensions that are IL.</summary>
    protected static string[] AllInIl() => [.. loaded.Where(x => x.Value.exports != null).Select(x => x.Key).Order(StringComparer.Ordinal)];

    protected virtual nint Symbol(string name) => exports.GetMethod(name) is { } m ? m.MethodHandle.GetFunctionPointer() : 0;

    protected Extension() { }

    Extension(Type exports, string name)
    {
        this.exports = exports;
        method = (delegate*<void*, int, int, void*, long, long>)Function(exports, "boule_call_method");
        block = (delegate*<void*, long, long, int, void*, long, long>)Function(exports, "boule_call_block");
        data = (delegate*<void*, void*, void>)Function(exports, "boule_call_data");
        // One that was compiled before Boule had functions that need this does not have it, and does not call them either
        if (exports.GetMethod("boule_call_any") != null)
            any = (delegate*<void*, int, void*, long>)Function(exports, "boule_call_any");
        tableField = exports.Assembly.GetType(exports.Namespace + ".State")?.GetField("Table", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        start = Function(exports, "boule_start");
        initialize = Function(exports, "Init_" + name);
    }

    static nint Function(Type exports, string name)
    {
        var m = exports.GetMethod(name) ?? throw new BadImageFormatException($"{exports.Assembly.GetName().Name} has no {name}");
        return m.MethodHandle.GetFunctionPointer();
    }

    /// <summary>Runs Init_x. If the file is no extension that works with this Boule, that is a LoadError: gems then use Ruby code instead.</summary>
    public static void Load(string file)
    {
        Extension code;
        try
        {
            var name = Path.GetFileName(file)[..^".so.dll".Length];
            code = NativeExtension.Is(file) ? NativeExtension.Open(file, name) : Open(file, name);
        }
        catch (Exception e) when (IsBroken(e))
        {
            throw Broken(e, file);
        }
        loaded[file] = code;
        RT.CollectInC ??= CollectAll;
        CallFrame.Enter(null, null);
        Handles.Enter(code);
        try
        {
            code.Start();
        }
        catch (Exception e) when (IsBroken(e))
        {
            throw Broken(e, file);
        }
        finally
        {
            Handles.Exit();
            CallFrame.Exit();
        }
    }

    /// <summary>For GC.start. A free function can use the API.</summary>
    static void CollectAll()
    {
        CallFrame.Enter(null, null);
        try
        {
            Handles.CollectAll();
        }
        finally
        {
            CallFrame.Exit();
        }
    }

    /// <summary>The file may only be in the program.</summary>
    internal static Stream Read(string file) => File.Exists(file) || PackedFiles.Read(file) is not { } bytes ? File.OpenRead(file) : new MemoryStream(bytes);

    static Extension Open(string file, string name)
    {
        LoadNeeded(file);
        RT.AfterChdir ??= ChangeDirectory;
        var exports = new Context(file).Load(file).GetExportedTypes().FirstOrDefault(t => t.Name == "Exports")
            ?? throw new BadImageFormatException("it is no extension for Boule");
        return new Extension(exports, name);
    }

    internal virtual void Start()
    {
        ((delegate*<void>)start)();
        ((delegate*<void>)initialize)();
    }

    // How a function of C is called. One that is machine code has another way

    protected virtual long Method(nint f, int arity, int n, long* a, long self) => method((void*)f, arity, n, a, self);

    protected virtual long Block(nint f, long first, long about, int n, long* a, long given) => block((void*)f, first, about, n, a, given);

    protected virtual long Any(nint f, int n, long* a) =>
        any != null ? any((void*)f, n, a) : n == 1 ? method((void*)f, 0, 0, null, a[0]) : method((void*)f, n - 1, n - 1, a + 1, a[0]);

    protected virtual void Data(nint f, nint at) => data((void*)f, (void*)at);

    /// <summary>Not an assembly, one that is missing, or a function that Boule does not have.</summary>
    static bool IsBroken(Exception e) =>
        e is BadImageFormatException or DllNotFoundException or IOException or UnauthorizedAccessException or TypeLoadException or MissingMemberException or OverflowException
        || e is TypeInitializationException or TargetInvocationException && IsBroken(e.InnerException);

    static RubyError Broken(Exception e, string file)
    {
        // "The type initializer threw an exception" says nothing
        while (e is TypeInitializationException or TargetInvocationException && e.InnerException != null)
            e = e.InnerException;
        return RT.Err(RT.CLoadError, $"{e.Message} - {file}");
    }

    static readonly Lazy<bool> Shared = new(() => Bundle.Load("Rilica.Runtime.dll") != null && Bundle.Load("Rilica.LinuxSyscalls.dll") != null);

    /// <summary>Each of them is followed by its length, and all by their number and a mark.</summary>
    internal static void LoadNeeded(string file)
    {
        // Never those of an older extension if Boule has some: a newer one would not find all that it needs
        if (Shared.Value)
            return;
        using var f = Read(file);
        using var reader = new BinaryReader(f);
        long end = f.Length - 16;
        if (end < 0)
            return;
        f.Position = end;
        long n = reader.ReadInt64();
        if (!reader.ReadBytes(8).AsSpan().SequenceEqual("BOULE.SO"u8))
            return;
        var all = new List<MemoryStream>();
        for (; n > 0; n--)
        {
            f.Position = Math.Max(0, end - 8);
            long length = reader.ReadInt64();
            if (length < 0 || length > end - 8)
                throw new BadImageFormatException("its end is damaged");
            f.Position = end -= 8 + length;
            all.Add(new MemoryStream(reader.ReadBytes(checked((int)length))));
        }
        all.Reverse(); // the first is needed by the second
        lock (Context.Loading)
            foreach (var one in all)
            {
                using var pe = new PEReader(one, PEStreamOptions.LeaveOpen);
                var metadata = pe.GetMetadataReader();
                if (Context.Loaded(metadata.GetString(metadata.GetAssemblyDefinition().Name)) != null)
                    continue;
                one.Position = 0;
                AssemblyLoadContext.Default.LoadFromStream(one);
            }
    }

    /// <summary>The C library that all extensions share took the current directory when the first one started.</summary>
    static void ChangeDirectory(string path)
    {
        var host = Context.Loaded("Rilica.LinuxSyscalls")?.GetType("Rilica.LinuxSyscalls.LinuxSyscallHost");
        if (host?.GetProperty("Default").GetValue(null) is { } current)
            host.GetProperty("CurrentDirectory").SetValue(current, path);
    }

    /// <summary>Every extension can have files of its own next to it, but the API is the one that is running.</summary>
    sealed class Context(string file) : AssemblyLoadContext(Path.GetFileName(file))
    {
        internal static readonly object Loading = new();

        internal static Assembly Loaded(string name) => Default.Assemblies.FirstOrDefault(a => a.GetName().Name == name);

        readonly string directory = Path.GetDirectoryName(file);

        protected override Assembly Load(AssemblyName name)
        {
            if (Loaded(name.Name) is { } loaded)
                return loaded;
            var beside = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(beside) ? Default.LoadFromAssemblyPath(beside) : PackedFiles.Read(beside) is { } bytes ? Default.LoadFromStream(new MemoryStream(bytes)) : null;
        }

        internal Assembly Load(string path) => File.Exists(path) ? LoadFromAssemblyPath(path) : LoadFromStream(Read(path));
    }

    internal override void Call(nint function, nint at) => Data(function, at);

    /// <summary>For ruby_vm_at_exit.</summary>
    internal void Run(nint function)
    {
        CallFrame.Enter(null, null);
        Handles.Enter(this);
        try
        {
            Data(function, 0);
        }
        finally
        {
            Handles.Exit();
            CallFrame.Exit();
        }
    }

    internal override long SizeOf(nint function, nint data)
    {
        CallFrame.Enter(null, null);
        Handles.Enter(this);
        try
        {
            return Any(function, 1, data);
        }
        finally
        {
            Handles.Exit();
            CallFrame.Exit();
        }
    }

    // While C is running and has called the API, which calls C at once: it is still the same call

    internal long Call(nint function, long a) => Any(function, 1, a);

    internal long Call(nint function, long a, long b) => Any(function, 2, a, b);

    /// <summary>A function for each entry of a Hash.</summary>
    internal int Call(nint function, long key, long value, long more) => (int)Any(function, 3, key, value, more);

    /// <summary>
    /// CRuby calls these functions through pointers that extensions cast, such as xfree for rb_ensure. IL cannot call one as if it had other arguments
    /// or another result, so C looks what it has.
    /// </summary>
    long Any(nint function, int n, long a, long b = 0, long c = 0)
    {
        var all = stackalloc long[] { a, b, c };
        return Any(function, n, all);
    }

    /// <summary>The table of Rilica has 16 bytes for each function: the address and the number of its type.</summary>
    internal virtual bool SameType(long function, long other)
    {
        if (table == null) // it is filled when the first function runs
            table = (int*)(nint)tableField.GetValue(null);
        return table[function * 4 + 2] == table[other * 4 + 2];
    }

    [SkipLocalsInit]
    internal Value Call(nint function, int arity, Value[] a, Value self, Proc given = null, string name = null, Code home = null, bool named = false)
    {
        var cell = RT.CallersCell;
        if (cell != null)
            RT.CallersCell = null;
        CallFrame.Enter(given, name);
        Handles.Enter(this);
        Value result;
        bool unnoticed;
        try
        {
            var values = stackalloc long[a.Length + 1];
            Convert(a, values);
            if (arity == -2)
                values[0] = Api.ToC(new RArray(a));
            var frame = CallFrame.Current;
            (frame.Home, frame.Named) = (home, named);
            if (cell != null)
                frame.Cell = cell;
            long receiver = frame.Self = Api.ToC(self);
            result = Api.ToRuby(home is CMethod { Cast: true } ? Cast(function, arity, a.Length, values, receiver) : Method(function, arity, a.Length, values, receiver));
            unnoticed = frame.Unnoticed;
        }
        finally
        {
            Handles.Exit();
            CallFrame.Exit();
        }
        // As CRuby does when a method of C returns, so what another thread raises replaces the result. If it came while C had the lock, where threads of CRuby
        // cannot raise anything, the caller gets the result first
        if (unnoticed)
            RT.Poll();
        return result;
    }

    long Cast(nint function, int arity, int n, long* values, long self)
    {
        var all = stackalloc long[n + 3];
        if (arity == -1)
            (all[0], all[1], all[2]) = (n, (long)values, self);
        else
        {
            n = arity == -2 ? 1 : n;
            all[0] = self;
            new ReadOnlySpan<long>(values, n).CopyTo(new Span<long>(all + 1, n));
        }
        return Any(function, arity == -1 ? 3 : n + 1, all);
    }

    [SkipLocalsInit]
    internal Value CallBlock(nint function, long about, Value[] a, Proc given, Proc outer, string name, CBlock running)
    {
        CallFrame.Enter(outer, name, running);
        CallFrame.Current.Home = running.Home;
        CallFrame.Current.Cell = (MatchCell)RT.CellHere(running.Cell).O;
        Handles.Enter(this);
        try
        {
            var values = stackalloc long[a.Length + 1];
            Convert(a, values);
            long first = a.Length > 0 ? values[0] : Api.ToC(RT.Nil);
            return Api.ToRuby(Block(function, first, about, a.Length, values, Api.ToC(given == null ? RT.Nil : (Value)given)));
        }
        finally
        {
            Handles.Exit();
            CallFrame.Exit();
        }
    }

    static void Convert(Value[] a, long* values)
    {
        for (int i = 0; i < a.Length; i++)
            values[i] = Api.ToC(a[i]);
    }
}
