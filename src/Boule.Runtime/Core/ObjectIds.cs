using System.Numerics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>object_id: a number that no other object has or ever had. RuntimeHelpers.GetHashCode is none, it repeats after a few thousand objects.</summary>
public static partial class RT
{
    static long lastId;

    /// <summary>
    /// The most numbers that a thread takes at once. If each object took one from lastId, threads that ask for many would wait for each other. A thread
    /// starts with one and takes twice as many each time, so that many short threads do not use up the numbers that RBasic has room for.
    /// </summary>
    const int MostIdsAtOnce = 256;

    [ThreadStatic]
    static long nextId,
        idsEnd;

    [ThreadStatic]
    static int idsAtOnce;

    static long NewNumber()
    {
        if (nextId == idsEnd)
        {
            idsAtOnce = Math.Clamp(idsAtOnce * 2, 1, MostIdsAtOnce);
            idsEnd = Interlocked.Add(ref lastId, idsAtOnce) + 1;
            nextId = idsEnd - idsAtOnce;
        }
        return nextId++;
    }

    /// <summary>The part of RBasic.Word with the number.</summary>
    internal const ulong IdBits = (1ul << 47) - 1;

    /// <summary>For RBasic.KnownShareable.</summary>
    internal const ulong SharedBit = 1ul << 47;

    /// <summary>Instead of a number there: look into the table.</summary>
    const ulong Elsewhere = IdBits;

    /// <summary>The numbers of objects that came after those that the word has room for. That takes years, but no two may ever be the same.</summary>
    static readonly ConditionalWeakTable<RBasic, StrongBox<long>> laterIds = new();

    /// <summary>The object_id of anything but a number, nil, true and false. As in CRuby, an object gets one when somebody asks.</summary>
    internal static long IdOf(RBasic o) => NumberOf(o) * 8;

    static long NumberOf(RBasic o) => (Volatile.Read(ref o.Word) & IdBits) is not (0 or Elsewhere) and var id ? (long)id : FirstNumberOf(o);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long FirstNumberOf(RBasic o)
    {
        ref ulong word = ref o.Word;
        ulong now = Volatile.Read(ref word),
            mine = 0;
        while ((now & IdBits) == 0) // else another thread has set it by now
        {
            if (mine == 0)
                mine = Math.Min((ulong)NewNumber(), Elsewhere);
            ulong before = Interlocked.CompareExchange(ref word, now | mine, now);
            now = before == now ? now | mine : before;
        }
        return (now & IdBits) is not Elsewhere and var id ? (long)id : laterIds.GetValue(o, static _ => new(NewNumber())).Value;
    }

    /// <summary>Not a real address, but different for each object, and it looks like one: those of objects made one after the other have little in common.</summary>
    internal static string AddressOf(RBasic o)
    {
        long id = NumberOf(o);
        return $"0x{(id & ~(long)uint.MaxValue | (uint)id * 0x9E3779B1u) * 8:x16}"; // an odd factor, so no two become the same
    }

    /// <summary>The object_id of a Float, which depends on its value alone. The same as in CRuby for those that are no objects there.</summary>
    static Value IdOf(double d)
    {
        ulong bits = BitConverter.DoubleToUInt64Bits(d);
        if (bits == 0)
            return Big(long.MinValue + 2);
        return bits != 0x3000000000000000 && ((int)(bits >> 60) & 7) is 3 or 4 ? (long)(BitOperations.RotateLeft(bits, 3) & ~3ul | 2) : Big(((BigInteger.One << 64) + bits) * 4 + 2);
    }
}
