using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// The strings that p and P of Array#pack have written the addresses of into a String. They are real addresses, for C functions. The strings live as long as the String
/// that was packed, and unpack accepts no other addresses.
/// </summary>
sealed class PackedPointers
{
    static readonly ConditionalWeakTable<RString, PackedPointers> all = new();
    static volatile bool used;

    readonly List<(RString Text, byte[] Bytes, GCHandle Handle)> texts = [];

    ~PackedPointers()
    {
        foreach (var (_, _, handle) in texts)
            handle.Free();
    }

    /// <summary>The address of the bytes, with a zero after them. C sees what the program changes later, until the string needs another buffer.</summary>
    public long Add(RString text)
    {
        var bytes = text.BytesInPlace();
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        texts.Add((text, bytes, handle));
        return handle.AddrOfPinnedObject();
    }

    public void BelongTo(RString packed)
    {
        used = true;
        all.AddOrUpdate(packed, this);
    }

    /// <summary>dup and clone have the pointers as well.</summary>
    public static void Copy(RString from, RString to)
    {
        if (used && all.TryGetValue(from, out var its))
            all.AddOrUpdate(to, its);
    }

    public static PackedPointers Of(RString packed) =>
        all.TryGetValue(packed, out var its) ? its : throw RT.Err(RT.CArgumentError, "no associated pointer");

    /// <summary>The string whose bytes are there now.</summary>
    public RString At(long address)
    {
        foreach (var (text, bytes, handle) in texts)
            if (handle.AddrOfPinnedObject() == address && text.Has(bytes))
                return text;
        throw RT.Err(RT.CArgumentError, "non associated pointer");
    }
}
