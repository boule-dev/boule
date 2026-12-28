using System.Numerics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>object_id: a number that no other object has or ever had. RuntimeHelpers.GetHashCode is none, it repeats after a few thousand objects.</summary>
public static partial class RT
{
    static long lastId;

    /// <summary>
    /// The most numbers that a thread takes at once. If each object took one from lastId, threads that ask for many would wait for each other. A thread
    /// starts with one and takes twice as many each time, so that many short threads do not use up the numbers that RObject has room for.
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

    /// <summary>
    /// The numbers of what is no RObject. Strings and Hashes would all be larger with a field for it, and few are ever asked. Also those of objects that
    /// came after the numbers that RObject has room for.
    /// </summary>
    static readonly ConditionalWeakTable<RBasic, StrongBox<long>> otherIds = new();

    /// <summary>Instead of a number in RObject: look into the table.</summary>
    const ulong Elsewhere = (1ul << 48) - 1;

    /// <summary>
    /// The 8 bytes with Frozen (the lowest, as on all processors that Boule runs on), Inside and the 48 bits of the number, 0 if nobody has asked.
    /// Another thread may freeze the object at any time, so change the word only with CompareExchange.
    /// </summary>
    static ref ulong WordOf(RObject o) => ref Unsafe.As<bool, ulong>(ref o.Frozen);

    /// <summary>The object_id of anything but a number, nil, true and false. As in CRuby, an object gets one when somebody asks.</summary>
    internal static long IdOf(RBasic o) => NumberOf(o) * 8;

    static long NumberOf(RBasic o) =>
        o is RObject x
            ? Volatile.Read(ref WordOf(x)) >> 16 is not (0 or Elsewhere) and var id ? (long)id : FirstNumberOf(x)
            : NumberElsewhere(o);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long FirstNumberOf(RObject o)
    {
        ref ulong word = ref WordOf(o);
        ulong now = Volatile.Read(ref word),
            mine = 0;
        while (now >> 16 == 0) // else another thread has set it by now
        {
            if (mine == 0)
                mine = Math.Min((ulong)NewNumber(), Elsewhere);
            ulong wanted = now | mine << 16,
                before = Interlocked.CompareExchange(ref word, wanted, now);
            now = before == now ? wanted : before;
        }
        return now >> 16 is not Elsewhere and var id ? (long)id : NumberElsewhere(o);
    }

    static long NumberElsewhere(RBasic o) => otherIds.GetValue(o, static _ => new(NewNumber())).Value;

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
