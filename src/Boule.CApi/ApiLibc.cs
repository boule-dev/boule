using System.Reflection;
using System.Runtime.InteropServices;

namespace Boule.CApi;

// What musl, the C library that is compiled into an extension, asks of its host
public static unsafe partial class Api
{
    static class Linux
    {
        /// <summary>Rilica's version of the Linux system calls for all systems. The extension brings the assembly.</summary>
        internal static readonly delegate*<long, long, long, long, long, long, long, long> Call =
            (delegate*<long, long, long, long, long, long, long, long>)Assembly
                .Load("Rilica.LinuxSyscalls")
                .GetType("Rilica.LinuxSyscalls.SyscallImports")
                .GetMethod("__rilica_syscall")
                .MethodHandle.GetFunctionPointer();
    }

    public static long __rilica_syscall(long n, long a, long b, long c, long d, long e, long f) => Linux.Call(n, a, b, c, d, e, f);

    // malloc is that of .NET and of the process, so that extensions can mix it with xmalloc and with what the API gives them

    static long OrNull(Func<nint> allocate)
    {
        try
        {
            return allocate();
        }
        catch (OutOfMemoryException)
        {
            return 0;
        }
    }

    public static long __rilica_malloc(long size) => OrNull(() => (nint)NativeMemory.Alloc((nuint)size));

    public static long __rilica_calloc(long size) => OrNull(() => (nint)NativeMemory.AllocZeroed((nuint)size));

    public static long __rilica_realloc(long p, long size) => OrNull(() => (nint)NativeMemory.Realloc((void*)p, (nuint)size));

    public static void __rilica_free(long p) => NativeMemory.Free((void*)p);

    public static long __rilica_malloc_usable_size(long p) => (long)NativeMemoryUse.SizeOf((void*)p);
}
