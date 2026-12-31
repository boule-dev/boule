using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Boule.Runtime;

// A typed loop that runs no other code asks for the elements of an Array once and then reads them without looking at the Array again. See "Typed loops" in
// docs/architecture.md.
public static partial class RT
{
    /// <summary>What a loop has seen of an Array that other threads could change. Without them it stays empty.</summary>
    public ref struct SeenShared
    {
        internal ReadOnlySpan<Value> All;
        internal RArray Array;
        internal int Version;
    }

    /// <summary>The elements of an Array, before the loop. None if it is something else, or if there are other threads: then they are in shared.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static ReadOnlySpan<Value> SeenOnce(Value a, out SeenShared shared)
    {
        shared = default;
        if (!IsArrIn(a))
            return default;
        var array = Unsafe.As<RArray>(a.O);
        var all = array.Seen(out int version);
        if (!Threads)
            return all;
        shared = new() { All = all, Array = array, Version = version };
        return default;
    }

    /// <summary>a[i] for an Array of which SeenOnce has given no such element.</summary>
    /// <param name="a">What the variable has now.</param>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Value SeenElsewhere(ref SeenShared shared, Value a, long i)
    {
        // another thread can also have given the variable another Array
        if (a.O == shared.Array && HasSeen(shared.All, i))
        {
            var v = Seen(shared.All, i);
            if (shared.Array.IsStill(shared.Version))
                return v;
        }
        return Unsafe.As<RArray>(a.O).Get(i);
    }

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasSeen(ReadOnlySpan<Value> all, long i) => (ulong)i < (ulong)all.Length;

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasSeenInteger(ReadOnlySpan<Value> all, long i) => HasSeen(all, i) && Seen(all, i).O == null;

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasSeenFloat(ReadOnlySpan<Value> all, long i) => HasSeen(all, i) && Seen(all, i).O == FloatTag;

    // these only after one of the above has said yes, which is why they do not check the index again

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Value SeenAt(ReadOnlySpan<Value> all, long i) => Seen(all, i);

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long IntegerSeenAt(ReadOnlySpan<Value> all, long i) => Seen(all, i).N;

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double FloatSeenAt(ReadOnlySpan<Value> all, long i) => BitConverter.Int64BitsToDouble(Seen(all, i).N);

    static ref readonly Value Seen(ReadOnlySpan<Value> all, long i) => ref Unsafe.Add(ref MemoryMarshal.GetReference(all), (nint)i);
}
