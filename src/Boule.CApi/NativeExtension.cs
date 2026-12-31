using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Boule.Runtime;

namespace Boule.CApi;

/// <summary>
/// A C extension that is machine code, together with c/boule.c, c/native.c and c/native_api.c: for gems that need libraries of the system or C++. The file has the same
/// name as one that is IL. It calls <see cref="Api"/> through <see cref="NativeApi"/>.
/// </summary>
sealed unsafe partial class NativeExtension : Extension
{
    readonly delegate* unmanaged<nint, int, int, long*, long, int*, long> method;
    readonly delegate* unmanaged<nint, long, long, int, long*, long, int*, long> block;
    readonly delegate* unmanaged<nint, int, long*, int*, long> any;
    readonly delegate* unmanaged<nint, nint, int*, long> data;
    readonly delegate* unmanaged[SuppressGCTransition]<void> letWait;
    readonly nint start,
        initialize;

    [ThreadStatic]
    static Exception waiting;

    /// <summary>The one whose C function runs. That is not always Handles.Code: a free function runs after the method.</summary>
    [ThreadStatic]
    static NativeExtension running;

    /// <summary>Whether the code of C that runs is machine code. A free function runs after the method.</summary>
    internal static bool IsCode => Handles.Depth > 0 ? Handles.Code is NativeExtension : running != null;

    /// <summary>struct boule_function</summary>
    struct Function
    {
        public byte* Name;
        public nint Address;
    }

    readonly nint library;

    protected override nint Symbol(string name) => NativeLibrary.TryGetExport(library, name, out nint p) ? p : 0;

    NativeExtension(nint library, string name)
    {
        this.library = library;
        nint Export(string f) => NativeLibrary.TryGetExport(library, f, out nint p) ? p : throw new BadImageFormatException($"it has no {f}");
        method = (delegate* unmanaged<nint, int, int, long*, long, int*, long>)Export("boule_enter_method");
        block = (delegate* unmanaged<nint, long, long, int, long*, long, int*, long>)Export("boule_enter_block");
        any = (delegate* unmanaged<nint, int, long*, int*, long>)Export("boule_enter_any");
        data = (delegate* unmanaged<nint, nint, int*, long>)Export("boule_enter_data");
        letWait = (delegate* unmanaged[SuppressGCTransition]<void>)Export("boule_let_wait");
        start = Export("boule_start");
        initialize = Export("Init_" + name);
        for (var f = (Function*)Export("boule_functions"); f->Name != null; f++)
        {
            var function = Marshal.PtrToStringUTF8((nint)f->Name);
            f->Address = NativeApi.All.TryGetValue(function, out nint address) ? address : throw new BadImageFormatException($"this Boule has no {function}");
        }
    }

    /// <summary>Every system has its own kind of file. On Windows, that of an assembly is the same, but says that it is one.</summary>
    internal static bool Is(string file)
    {
        var start = new byte[4];
        using var f = Extension.Read(file);
        f.ReadAtLeast(start, 4, false);
        if (start.AsSpan().SequenceEqual("\u007fELF"u8) || BitConverter.ToUInt32(start) == 0xFEEDFACF) // Mach-O
            return true;
        if (!OperatingSystem.IsWindows() || !start.AsSpan().StartsWith("MZ"u8))
            return false;
        f.Position = 0;
        using var pe = new PEReader(f);
        return !pe.HasMetadata;
    }

    internal static NativeExtension Open(string file, string name)
    {
        if (RT.AfterEnv == null)
        {
            NativeEnvironment.Update();
            RT.AfterEnv = NativeEnvironment.Set;
            EnvironmentVariables.LookInC = NativeEnvironment.Look;
        }
        bool available = openSsl.Value;
        file = ProgramFiles.Loadable(file);
        try
        {
            nint found = OperatingSystem.IsWindows() ? LoadWithMsys2(file) : 0;
            return new(found != 0 ? found : NativeLibrary.Load(file), name);
        }
        catch (DllNotFoundException) when (Problem(file) is { } problem)
        {
            if (available && NewerOpenSsl().Match(problem) is { Success: true } newer)
                problem = $"it was compiled with OpenSSL {newer.Groups[1]} or newer, but .NET uses {OpenSslVersion()}. Compile it with that one";
            throw new DllNotFoundException(problem);
        }
    }

    /// <summary>
    /// Where the libraries of MSYS2 are, if it is there: an extension that was compiled with them needs them again, as with RubyInstaller, and hardly anybody has the directory in PATH.
    /// `CCompiler.msys2` looks in the same places.
    /// </summary>
    static readonly Lazy<bool> msys2 = new(() =>
    {
        string drive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + "\\";
        IEnumerable<string> places = [Environment.GetEnvironmentVariable("MSYS2_PATH"), drive + "msys64"];
        if (Directory.Exists(drive))
            places = places.Concat(Directory.EnumerateDirectories(drive, "Ruby*").Select(d => Path.Combine(d, "msys64")));
        string place = places.FirstOrDefault(p => p is { Length: > 0 } && File.Exists(Path.Combine(p, "usr", "bin", "pacman.exe")));
        return place != null && Directory.Exists(place = Path.GetFullPath(Path.Combine(place, "ucrt64", "bin"))) && AddDllDirectory(place) != 0;
    });

    /// <summary>
    /// The libraries of an extension come from its own directory, the system, MSYS2, or what else the program has added. 0 if one of them is not there: then .NET looks in PATH.
    /// </summary>
    static nint LoadWithMsys2(string file)
    {
        const int ownDirectory = 0x100, // LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR
            usual = 0x1000; // LOAD_LIBRARY_SEARCH_DEFAULT_DIRS
        _ = msys2.Value;
        return LoadLibraryExW(Path.GetFullPath(file), 0, ownDirectory | usual);
    }

    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadLibraryExW(string file, nint reserved, int flags);

    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint AddDllDirectory(string path);

    /// <summary>Why the system does not load a file. The exception of .NET does not say it.</summary>
    static string Problem(string file)
    {
        if (OperatingSystem.IsWindows())
            return null;
        dlerror(); // now, because .NET looks it up at the first call, which would clear the error
        const int lazy = 1;
        return dlopen(file, lazy) == 0 ? Marshal.PtrToStringUTF8(dlerror()) : null;
    }

    [LibraryImport("libc", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint dlopen(string file, int flags);

    [LibraryImport("libc")]
    private static partial nint dlerror();

    /// <summary>
    /// Whether .NET has an OpenSSL. This also loads it, if there is one, without the rest of what .NET needs for cryptography. An extension that links another one, itself or through a library such as libpq,
    /// then gets that of .NET, as both have the same name. The other way round, .NET would get the extension's, and end the process if it is too old.
    /// </summary>
    static readonly Lazy<bool> openSsl = new(() =>
    {
        try
        {
            return OperatingSystem.IsLinux() && CryptoNative_OpenSslAvailable() != 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) // it is no public function of .NET
        {
            return false;
        }
    });

    [DllImport("libSystem.Security.Cryptography.Native.OpenSsl")]
    static extern int CryptoNative_OpenSslAvailable();

    // What the loader of the system says about a function that only a newer one has
    [GeneratedRegex(@"version [`'""]OPENSSL_(\d[\d.]*)' not found")]
    private static partial Regex NewerOpenSsl();

    static string OpenSslVersion()
    {
        long n = OperatingSystem.IsWindows() ? 0 : System.Security.Cryptography.SafeEvpPKeyHandle.OpenSslVersion;
        return $"{n >> 28}.{n >> 20 & 0xFF}.{n >> 4 & 0xFF}";
    }

    internal override void Start()
    {
        Data(start, 0);
        Data(initialize, 0);
    }

    /// <summary>A function of the API has failed. C learns that when it returns, and then leaves.</summary>
    internal static void Wait(Exception e)
    {
        waiting = e;
        running.letWait();
    }

    NativeExtension Enter()
    {
        var outer = running;
        running = this;
        return outer;
    }

    /// <param name="outer">What ran before</param>
    static long Checked(long result, int failed, NativeExtension outer)
    {
        running = outer;
        if (failed != 0)
        {
            var e = waiting;
            waiting = null;
            RT.ThrowAgain(e);
        }
        return result;
    }

    protected override long Method(nint f, int arity, int n, long* a, long self)
    {
        int failed;
        var outer = Enter();
        return Checked(method(f, arity, n, a, self, &failed), failed, outer);
    }

    protected override long Block(nint f, long first, long about, int n, long* a, long given)
    {
        int failed;
        var outer = Enter();
        return Checked(block(f, first, about, n, a, given, &failed), failed, outer);
    }

    protected override long Any(nint f, int n, long* a)
    {
        int failed;
        var outer = Enter();
        return Checked(any(f, n, a, &failed), failed, outer);
    }

    protected override void Data(nint f, nint at)
    {
        int failed;
        var outer = Enter();
        Checked(data(f, at, &failed), failed, outer);
    }

    internal override bool SameType(long function, long other) => true; // the machine does not mind
}
