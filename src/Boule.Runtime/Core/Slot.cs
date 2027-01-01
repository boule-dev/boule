using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// Holds the value of a variable that several threads can use: an instance variable or a local captured by a block. A Value is
/// two words, so a thread that reads a field of that type while another writes it can get half of the old value and half of the
/// new one. Here every write is a single store, without a lock.
///
/// Until an object other than nil is assigned, <c>o</c> is null and <c>n</c> alone says what the value is:
///   0       nothing was assigned yet, so new storage needs no filling. Read as nil
///   2       nil
///   ...1    an integer of 63 bits
///   4       0.0
///   ...0    any other float with a magnitude between 2^-511 and 2^513
/// From then on <c>o</c> has the value and is never null again. Numbers are in a box then, as are those that do not fit in <c>n</c>.
/// </summary>
[DebuggerDisplay("{Inspect,nq}")]
public struct Slot
{
    RBasic o;
    ulong n;

    /// <summary>For debuggers, as in Value.</summary>
    public readonly string Inspect => Get().Inspect;

    const ulong AssignedNil = 2,
        Zero = 4;

    /// <summary>In <c>o</c>: as new storage, after the variable that was here was removed.</summary>
    static readonly Number Nothing = new(RT.Nil);

    /// <summary>The two upper bits of a float's exponent differ in the range above. This makes the upper one redundant.</summary>
    const ulong Bias = 1UL << 62;

    sealed class Number(Value value) : RBasic
    {
        public readonly Value Value = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Value Get()
    {
        var now = o; // read once: another thread may change it
        if (now != null)
            return now.GetType() == typeof(Number) ? Unsafe.As<Number>(now).Value : new Value(now);
        ulong code = n;
        if ((code & 1) != 0)
            return new Value((long)code >> 1);
        if (code > Zero)
            return new Value(BitConverter.UInt64BitsToDouble(BitOperations.RotateRight((code >> 1) + Bias, 1)));
        return code == Zero ? new Value(0.0) : RT.Nil;
    }

    /// <summary>Nothing was assigned yet, or not since the last variable that was here was removed.</summary>
    internal readonly bool IsNew => o == null ? n == 0 : o == Nothing;

    /// <summary>Get, and false if IsNew. Asking for both one after the other could tell of two times, if another thread assigns in between.</summary>
    internal readonly bool TryGet(out Value v)
    {
        var now = new Slot { o = o };
        if (now.o == null)
            now.n = n;
        v = now.Get();
        return !now.IsNew;
    }

    /// <summary>Set to what the other one has, without making a Value of it. False if that one IsNew: then this one is, too.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool Copy(ref readonly Slot from)
    {
        var now = from.o;
        if (now == null)
        {
            ulong code = from.n;
            if (o == null)
                n = code;
            else if (code == 0)
                o = Nothing;
            else
                Set(new Slot { n = code }.Get());
            return code != 0;
        }
        o = now; // a Number never changes, so both can have the same
        return now != Nothing;
    }

    /// <summary>Takes the value out, for one thread only: false if there is none, because another one has taken it or is about to assign the first.</summary>
    internal bool Take(out Value v)
    {
        v = RT.Nil;
        if (o == null)
        {
            var was = new Slot { n = Interlocked.Exchange(ref n, 0) };
            if (o == null)
            {
                v = was.Get();
                return !was.IsNew;
            }
        }
        var old = new Slot { o = Interlocked.Exchange(ref o, Nothing) };
        v = old.Get();
        return !old.IsNew;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Set(Value v)
    {
        // If another thread sets o right after this check, n no longer counts, as if that thread had written second.
        if (o == null)
        {
            if (v.IsInt)
            {
                if ((v.N << 1) >> 1 == v.N)
                {
                    n = ((ulong)v.N << 1) | 1;
                    return;
                }
            }
            else if (v.IsFlo)
            {
                ulong rest = BitOperations.RotateLeft((ulong)v.N, 1) - Bias;
                if ((long)rest > (long)(Zero >> 1))
                {
                    n = rest << 1;
                    return;
                }
                if (v.N == 0)
                {
                    n = Zero;
                    return;
                }
            }
            else if (v.IsNil)
            {
                n = AssignedNil;
                return;
            }
        }
        if (v.IsInt || v.IsFlo)
            Box(v);
        else
            o = v.O;
    }

    /// <summary>What stands for a Float here, or 0.</summary>
    internal readonly ulong FloatCode
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => o == null && n is var code && (code & 1) == 0 && code > AssignedNil ? code : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Decode(ulong code) =>
        code == Zero ? 0.0 : BitConverter.UInt64BitsToDouble(BitOperations.RotateRight((code >> 1) + Bias, 1));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Set(double x)
    {
        ulong rest = BitOperations.RotateLeft(BitConverter.DoubleToUInt64Bits(x), 1) - Bias;
        if (o == null && (long)rest > (long)(Zero >> 1))
            n = rest << 1;
        else
            SetOther(x);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void SetOther(double x) => Set(new Value(x));

    [MethodImpl(MethodImplOptions.NoInlining)]
    void Box(Value v) => o = new Number(v);
}

/// <summary>
/// The instance variables of an object that have no room in the object itself. Storage that is there never moves: a thread could be writing to it.
/// </summary>
public sealed class MoreSlots
{
    [InlineArray(Size)]
    struct Slots
    {
        Slot first;
    }

    sealed class Block(int size)
    {
        public readonly Slot[] All = new Slot[size];
        public Block Next;
    }

    public const int Size = 4;

    Slots slots;
    Block next;

    public ref Slot this[int i]
    {
        get
        {
            if ((uint)i < Size)
                return ref slots[i];
            i -= Size;
            ref var at = ref next;
            for (int size = 2 * Size; ; size *= 2)
            {
                var block = at ?? Interlocked.CompareExchange(ref at, new Block(size), null) ?? at;
                if (i < size)
                    return ref block.All[i];
                i -= size;
                at = ref block.Next;
            }
        }
    }
}

/// <summary>Access to a captured local that is only known at run time, for Binding.</summary>
static class CapturedLocal
{
    delegate ref Slot Accessor(Env env);

    static readonly ConditionalWeakTable<FieldInfo, Accessor> accessors = new();

    // FieldInfo.SetValue would copy the whole Slot, which is not a single store
    public static ref Slot Slot(Env env, FieldInfo field) =>
        ref accessors.GetValue(field, static field =>
        {
            var method = new DynamicMethod("", typeof(Slot).MakeByRefType(), [typeof(Env)], typeof(CapturedLocal).Module, true);
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass, field.DeclaringType);
            il.Emit(OpCodes.Ldflda, field);
            il.Emit(OpCodes.Ret);
            return method.CreateDelegate<Accessor>();
        })(env);
}
