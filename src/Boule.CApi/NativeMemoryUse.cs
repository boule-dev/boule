using System.Runtime.InteropServices;

namespace Boule.CApi;

/// <summary>
/// xmalloc and its relatives. .NET does not see this memory, so it would not collect the small objects that own it. As in CRuby, a collection
/// starts once there is twice as much as after the last one. The blocks are plain ones of malloc, because extensions mix free and xfree.
/// </summary>
static unsafe class NativeMemoryUse
{
    const long Least = 64 << 20;

    static long used,
        limit = Least;

    internal static long Used => used;

    internal static bool IsOver => used > limit;

    /// <param name="partly">Calls that are over soon still keep some. If that raised the limit as much, there would be more to keep each time.</param>
    internal static void Collected(bool partly)
    {
        long now = Volatile.Read(ref used);
        limit = Math.Max(now + Least, partly ? now + now / 4 : now * 2);
    }

    static nint Count(void* block)
    {
        Interlocked.Add(ref used, (long)SizeOf(block));
        return (nint)block;
    }

    /// <summary>What an extension has allocated or freed in another way.</summary>
    internal static void Adjust(long bytes) => Interlocked.Add(ref used, bytes);

    internal static nint Allocate(nuint size) => Count(NativeMemory.Alloc(Math.Max(size, 1)));

    internal static nint AllocateZeroed(nuint size) => Count(NativeMemory.AllocZeroed(Math.Max(size, 1)));

    internal static nint Resize(nint block, nuint size)
    {
        if (block != 0)
            Interlocked.Add(ref used, -(long)SizeOf((void*)block));
        return Count(NativeMemory.Realloc((void*)block, Math.Max(size, 1)));
    }

    internal static void Free(nint block)
    {
        if (block == 0)
            return;
        Interlocked.Add(ref used, -(long)SizeOf((void*)block));
        NativeMemory.Free((void*)block);
    }

    /// <summary>What malloc of this system says about a block.</summary>
    static readonly delegate* unmanaged[SuppressGCTransition]<void*, nuint> sizeOf = (delegate* unmanaged[SuppressGCTransition]<void*, nuint>)(
        OperatingSystem.IsWindows() ? NativeLibrary.GetExport(NativeLibrary.Load("ucrtbase"), "_msize")
        : OperatingSystem.IsMacOS() ? NativeLibrary.GetExport(NativeLibrary.GetMainProgramHandle(), "malloc_size")
        : NativeLibrary.GetExport(NativeLibrary.GetMainProgramHandle(), "malloc_usable_size")
    );

    internal static nuint SizeOf(void* block) => sizeOf(block);
}
