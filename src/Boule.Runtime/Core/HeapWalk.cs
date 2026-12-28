using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>
/// Finds all objects of the program. Only a profiler can ask .NET for them, so the first time this attaches one to its own process: eng/heap-walk.c,
/// which is part of librbs. A program that never asks has no profiler, and one that did is not slower afterwards.
/// </summary>
static unsafe class HeapWalk
{
    static readonly Lock attaching = new();

    /// <summary>All objects that a program can have in hand, except for classes and modules. Some may be garbage already, as in CRuby.</summary>
    internal static List<RBasic> Objects()
    {
        lock (attaching)
            Attach();
        // Otherwise there are more of those that nobody uses any more, some of them finalized
        GC.Collect();
        var found = new List<RBasic>();
        nint* handles = null;
        nint count = 0;
        try
        {
            int error = boule_walk(typeof(RBasic).TypeHandle.Value, &handles, &count);
            for (nint i = 0; i < count; i++)
            {
                var handle = GCHandle.FromIntPtr(handles[i]);
                if (handle.Target is RBasic o && IsForPrograms(o))
                    found.Add(o);
                handle.Free();
            }
            if (error < 0)
                throw Impossible($"error 0x{error:x8} of .NET");
        }
        finally
        {
            boule_free_handles(handles);
        }
        return found;
    }

    /// <summary>Whether it is an object of Ruby, and one that another thread is not just about to make.</summary>
    static bool IsForPrograms(RBasic o) => o is { Class: not null } and not (RClass or RSymbol) && !(o is RObject && o.Content == null) && !RT.IsNumber(new(o)) && !(o == RT.TrueO || o == RT.FalseO || new Value(o).IsNil);

    static RubyError Impossible(string why) => RT.Err(RT.CNotImpl, "cannot find the objects of this program: " + why);

    static void Attach()
    {
        const int longest = 8192;
        var room = stackalloc byte[longest];
        string library;
        try
        {
            if (boule_can_walk())
                return;
            library = !boule_heap_walk_path(room, longest) ? throw Impossible("the path of librbs is not known")
                : OperatingSystem.IsWindows() ? new string((char*)room)
                : Path.GetFullPath(Marshal.PtrToStringUTF8((nint)room));
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            throw Impossible("this needs librbs, made by eng/build-rbs.sh");
        }
        using var stream = Connect() ?? throw Impossible(".NET does not listen to diagnostic tools. DOTNET_EnableDiagnostics may be 0, or the directory that TMPDIR named at the start is missing or its path too long");
        // https://github.com/dotnet/diagnostics/blob/main/documentation/design-docs/ipc-protocol.md
        const byte profiler = 3,
            attach = 1;
        const int milliseconds = 10_000;
        var message = new MemoryStream();
        var writer = new BinaryWriter(message);
        writer.Write("DOTNET_IPC_V1\0"u8);
        writer.Write((ushort)0); // the size, below
        writer.Write(profiler);
        writer.Write(attach);
        writer.Write((ushort)0);
        writer.Write(milliseconds);
        writer.Write(new Guid("8f0bd7a5-6c0c-4b0b-9f52-3f1d0f0c7e61").ToByteArray()); // any will do
        writer.Write(library.Length + 1);
        writer.Write(Encoding.Unicode.GetBytes(library + "\0"));
        writer.Write(0); // no data
        var bytes = message.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14), (ushort)bytes.Length);
        int error = 0;
        try
        {
            stream.Write(bytes);
            var answer = new byte[24];
            stream.ReadExactly(answer);
            error = BinaryPrimitives.ReadInt32LittleEndian(answer.AsSpan(20));
        }
        catch (IOException) { }
        if (!boule_can_walk())
            throw Impossible($".NET does not take a profiler, perhaps because it has one (0x{error:x8})");
    }

    /// <summary>
    /// Where .NET has its socket: the directory for temporary files when the process started. Later changes of TMPDIR only reach the C library when
    /// a C extension needs them, so until then it still knows. To be asked for before Ruby changes the variable.
    /// </summary>
    internal static readonly Lazy<string> StartingDirectory = new(() => OperatingSystem.IsWindows() || Marshal.PtrToStringUTF8(getenv("TMPDIR")) is not { Length: > 0 } path ? "/tmp/" : path);

    [DllImport("libc")]
    static extern nint getenv(string name);

    /// <summary>A connection to the part of .NET that listens to diagnostic tools, in this process. Null if there is none.</summary>
    static Stream Connect()
    {
        int id = Environment.ProcessId;
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", $"dotnet-diagnostic-{id}", PipeDirection.InOut);
            try
            {
                pipe.Connect(1000);
                return pipe;
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
            {
                pipe.Dispose();
                return null;
            }
        }
        // Containers can share a directory for temporary files and have the same process ids. The time when the process started tells them apart
        var started = OperatingSystem.IsLinux() ? File.ReadAllText("/proc/self/stat") is var stat ? stat[(stat.LastIndexOf(')') + 2)..].Split(' ')[19] : null : "*";
        foreach (var directory in new[] { StartingDirectory.Value, "/tmp/" }.Distinct())
        {
            if (!Directory.Exists(directory))
                continue;
            foreach (var path in Directory.GetFiles(directory, $"dotnet-diagnostic-{id}-{started}-socket"))
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    socket.Connect(new UnixDomainSocketEndPoint(path));
                    return new NetworkStream(socket, true);
                }
                catch (SocketException) // of a process that is gone
                {
                    socket.Dispose();
                }
            }
        }
        return null;
    }

    [DllImport("rbs")]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool boule_can_walk();

    [DllImport("rbs")]
    [return: MarshalAs(UnmanagedType.U1)]
    static extern bool boule_heap_walk_path(void* to, int bytes);

    [DllImport("rbs")]
    static extern int boule_walk(nint type, nint** handles, nint* found);

    [DllImport("rbs")]
    static extern void boule_free_handles(nint* handles);
}
