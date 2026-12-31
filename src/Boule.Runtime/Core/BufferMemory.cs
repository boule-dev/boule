using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>Memory outside of .NET's heap. It stays until the last one who uses it is done, also if another thread frees it.</summary>
sealed class NativeMemoryBlock : SafeHandle
{
    [DllImport("libc", EntryPoint = "mmap", SetLastError = true)]
    static extern nint UnixMap(nint address, nuint length, int protection, int flags, SafeHandle file, long offset);

    [DllImport("libc", EntryPoint = "munmap", SetLastError = true)]
    static extern int UnixUnmap(nint address, nuint length);

    [DllImport("kernel32", SetLastError = true)]
    static extern nint CreateFileMappingW(nint file, nint security, uint protection, uint sizeHigh, uint size, nint name);

    [DllImport("kernel32", SetLastError = true)]
    static extern nint MapViewOfFile(nint mapping, uint access, uint offsetHigh, uint offset, nuint length);

    [DllImport("kernel32")]
    static extern bool UnmapViewOfFile(nint address);

    [DllImport("kernel32")]
    static extern bool CloseHandle(nint handle);

    readonly nuint size;
    readonly bool isFile,
        isOthers;

    /// <summary>Memory of C, which frees that itself.</summary>
    public NativeMemoryBlock(nint start)
        : base(0, true)
    {
        isOthers = true;
        SetHandle(start);
    }

    NativeMemoryBlock(nint start, nuint size, bool isFile)
        : base(0, true)
    {
        (this.size, this.isFile) = (size, isFile);
        SetHandle(start);
        if (!isFile)
            GC.AddMemoryPressure((long)size);
    }

    /// <summary>Memory full of zeros. Null if there is not that much.</summary>
    public static unsafe NativeMemoryBlock Allocate(nuint size)
    {
        try
        {
            return size > (nuint)nint.MaxValue ? null : new((nint)NativeMemory.AllocZeroed(size), size, false);
        }
        catch (OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>A part of a file as memory. Null if the system refuses, and then the last P/Invoke error says why.</summary>
    /// <param name="shared">Whether changes go to the file.</param>
    public static NativeMemoryBlock Map(SafeHandle file, long offset, nuint size, bool writable, bool shared)
    {
        const int read = 1, // PROT_READ
            write = 2; // PROT_WRITE
        var start = UnixMap(0, size, writable ? read | write : read, shared ? 1 : 2, file, offset); // MAP_SHARED or MAP_PRIVATE
        return start == -1 ? null : new(start, size, true);
    }

    /// <summary>The same on Windows.</summary>
    public static NativeMemoryBlock MapOnWindows(int file, long offset, nuint size, bool writable, bool shared)
    {
        // PAGE_WRITECOPY and FILE_MAP_COPY, PAGE_READWRITE and FILE_MAP_WRITE, or PAGE_READONLY and FILE_MAP_READ
        var (protection, access) =
            !shared ? (8u, 1u)
            : writable ? (4u, 2u)
            : (2u, 4u);
        nint mapping = CreateFileMappingW(WindowsCalls.HandleOf(file), 0, protection, 0, 0, 0);
        if (mapping == 0)
            return null;
        nint start = MapViewOfFile(mapping, access, (uint)(offset >> 32), (uint)offset, size);
        int error = Marshal.GetLastPInvokeError();
        CloseHandle(mapping); // the memory keeps it as long as it needs it
        Marshal.SetLastPInvokeError(error);
        return start == 0 ? null : new(start, size, true);
    }

    public override bool IsInvalid => handle == 0;

    protected override unsafe bool ReleaseHandle()
    {
        if (isOthers)
            return true;
        if (isFile)
            return OperatingSystem.IsWindows() ? UnmapViewOfFile(handle) : UnixUnmap(handle, size) == 0;
        NativeMemory.Free((void*)handle);
        GC.RemoveMemoryPressure((long)size);
        return true;
    }
}

/// <summary>Which bytes an IO::Buffer has. Immutable, so that a thread never sees the start of one part and the size of another.</summary>
/// <param name="Memory">
/// A byte array or a NativeMemoryBlock that belongs to the buffer. An RString or, for slices, the BufferObj that they are a part of. Null if there is nothing.
/// </param>
/// <param name="ReadOnly">Whether nobody may write to it. The system does not allow it either if this is a file, and would end the process.</param>
sealed record BufferPart(object Memory, nuint Offset, nuint Size, bool ReadOnly, bool IsNull = false)
{
    public static readonly BufferPart None = new(null, 0, 0, false, true);

    /// <summary>Whether the bytes are those of another object, which can lose them.</summary>
    public bool IsSlice => Memory is RString or BufferObj;

    /// <summary>Only a slice can be invalid, if the buffer or String does not have these bytes any more.</summary>
    public bool IsValid =>
        Memory switch
        {
            BufferObj { Part: var whole } => !whole.IsNull && Offset + Size <= whole.Size,
            RString s => Offset + Size <= (nuint)s.L,
            _ => true,
        };
}

/// <summary>An IO::Buffer.</summary>
sealed class BufferObj(RClass c) : RObject(c)
{
    public const int External = 1,
        Internal = 2,
        Mapped = 4,
        Shared = 8,
        Locked = 32,
        Private = 64,
        ReadOnly = 128,
        File = 256;

    public volatile BufferPart Part = BufferPart.None;
    int flags;

    public int Flags
    {
        get => Volatile.Read(ref flags);
        set => Volatile.Write(ref flags, value);
    }

    public bool Has(int flag) => (Flags & flag) != 0;

    /// <summary>Its memory, if that is not a part of another one or of .NET.</summary>
    public override long SizeOutside => Part is { Memory: NativeMemoryBlock, Size: var size } ? (long)size : 0;

    /// <summary>Keeps an array at its place.</summary>
    sealed class Pinned(byte[] array)
    {
        internal readonly byte[] Array = array;
        GCHandle handle = GCHandle.Alloc(array, GCHandleType.Pinned);

        internal nint Address => handle.AddrOfPinnedObject();

        ~Pinned() => handle.Free();
    }

    volatile Pinned pinned;

    /// <summary>For C: where its bytes are, for as long as it has them. Not for a part of something else.</summary>
    internal nint Address
    {
        get
        {
            var part = Part;
            if (part.Memory is NativeMemoryBlock block)
                return block.DangerousGetHandle() + (nint)part.Offset;
            var array = (byte[])part.Memory;
            if (pinned is not { } place || place.Array != array)
                lock (this)
                    pinned = place = pinned is { } other && other.Array == array ? other : new(array);
            return place.Address + (nint)part.Offset;
        }
    }

    /// <summary>False if it is locked already.</summary>
    public bool TryLock() => (Interlocked.Or(ref flags, Locked) & Locked) == 0;

    public void Unlock() => Interlocked.And(ref flags, ~Locked);

    /// <summary>From here on arrays would only cost time, and could not be given back at once.</summary>
    const int LargeSize = 1 << 20;

    static BufferPart New(nuint size, int flags)
    {
        object memory =
            (flags & (Internal | Mapped)) == 0 ? null
            : size < LargeSize ? new byte[size]
            : NativeMemoryBlock.Allocate(size);
        return memory != null ? new(memory, 0, size, (flags & ReadOnly) != 0)
            : (flags & (Internal | Mapped)) == Mapped ? throw RT.SystemError(12, "- io_buffer_map_memory:mmap") // ENOMEM
            : throw RT.Err(RT.CAllocationError, "Could not allocate buffer!");
    }

    /// <summary>Gets memory of its own, full of zeros. Without a size this stays as it is.</summary>
    public void Allocate(nuint size, int newFlags)
    {
        if (size != 0)
            (Part, Flags) = (New(size, newFlags), newFlags);
    }

    public void Free()
    {
        if (Part.IsNull)
            return;
        var memory = Part.Memory;
        (Part, Flags) = (BufferPart.None, 0);
        (memory as NativeMemoryBlock)?.Dispose();
    }

    public void Resize(nuint size)
    {
        var old = Part;
        int kept = Has(Internal) || Has(Mapped) && OperatingSystem.IsLinux() ? Flags : RT.FlagsForSize(size);
        // mremap keeps a mapped one mapped, which only Linux has
        if (old.Memory is byte[] array && size <= (nuint)array.Length && size >= (nuint)array.Length / 4)
        {
            if (size > old.Size)
                array.AsSpan((int)old.Size, (int)(size - old.Size)).Clear();
            Part = old with { Size = size };
            return;
        }
        var other = New(size, kept);
        using (var from = new BufferBytes(old))
        using (var to = new BufferBytes(other))
            BufferBytes.Copy(ref from.At(0), ref to.At(0), Math.Min(old.Size, size));
        (Part, Flags) = (other, kept);
        (old.Memory as NativeMemoryBlock)?.Dispose();
    }
}

/// <summary>
/// The bytes of an IO::Buffer or String, for as long as this lives: nobody frees them, but others can write to them. The references
/// that At gives must not be used after Dispose.
/// </summary>
readonly ref struct BufferBytes
{
    readonly ref byte start;
    readonly NativeMemoryBlock block;
    readonly RString written;
    public readonly nuint Size;

    /// <param name="part">Valid when the caller looked. If another thread took the bytes away since then, this raises an error.</param>
    public BufferBytes(BufferPart part, bool write = false)
    {
        Size = part.Size;
        var (memory, offset) = (part.Memory, part.Offset);
        if (memory is BufferObj { Part: var whole })
        {
            memory = whole.Memory;
            offset += whole.Offset;
            if (whole.IsNull || part.Offset + Size > whole.Size)
                throw Gone();
            if (write && whole.ReadOnly)
                throw RT.Err(RT.CAccessError, "Buffer is not writable!");
        }
        switch (memory)
        {
            case RString s:
                var text = write ? s.BytesToChange() : s.B;
                if (write)
                    written = s;
                if (offset + Size > (nuint)text.Length)
                    throw Gone();
                start = ref MemoryMarshal.GetArrayDataReference(text);
                break;
            case byte[] array:
                start = ref MemoryMarshal.GetArrayDataReference(array);
                break;
            case NativeMemoryBlock native:
                bool held = false;
                try
                {
                    native.DangerousAddRef(ref held);
                }
                catch (ObjectDisposedException)
                {
                    throw Gone();
                }
                block = native;
                unsafe
                {
                    start = ref *(byte*)native.DangerousGetHandle();
                }
                break;
            default:
                return;
        }
        start = ref Unsafe.AddByteOffset(ref start, offset);
    }

    static RubyError Gone() => RT.Err(RT.CInvalidatedError, "Buffer has been invalidated!");

    public ref byte At(nuint offset) => ref Unsafe.AddByteOffset(ref start, offset);

    public void Dispose()
    {
        block?.DangerousRelease();
        written?.Touch();
    }

    /// <summary>The two parts may overlap.</summary>
    public static unsafe void Copy(ref byte from, ref byte to, nuint count)
    {
        fixed (byte* source = &from, target = &to)
            Buffer.MemoryCopy(source, target, count, count);
    }
}
