using System.Runtime.CompilerServices;

namespace Boule.Runtime;

[InlineArray(2)]
struct Slots2
{
    Slot first;
}

[InlineArray(3)]
struct Slots3
{
    Slot first;
}

[InlineArray(4)]
struct Slots4
{
    Slot first;
}

[InlineArray(6)]
struct Slots6
{
    Slot first;
}

[InlineArray(8)]
struct Slots8
{
    Slot first;
}

/// <summary>The slots of an object are in the object itself, as many as its class needs. If that turns out to be too few, the rest is in MoreSlots.</summary>
public partial class RObject
{
    /// <summary>The only field of the types with slots, so in all of them it is at the same place, after the fields of RObject.</summary>
    sealed class With<T>(RClass c) : RObject(c)
        where T : struct
    {
        public T Slots;

        internal override bool IsPlain => true;
    }

    public const int MostInside = 8;

    /// <summary>This many slots are in the object. 0 for the types with fields of their own.</summary>
    protected byte Inside
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Small;
        init => Small = value;
    }

    MoreSlots more;

    /// <summary>It was made by New: its class has no .NET type for its objects.</summary>
    internal virtual bool IsPlain => GetType() == typeof(RObject);

    /// <summary>
    /// Whether Ractors can share it once it is frozen. A type with fields of its own in C# says so if they do not change then, and Refers has the objects
    /// in them.
    /// </summary>
    internal virtual bool SharesWhenFrozen => IsPlain;

    /// <summary>
    /// Whether Ractor.make_shareable freezes this only if it has no variables and Ractors can already share all that it refers to, and raises an error otherwise. Until then it
    /// cannot be shared, even if it is frozen.
    /// </summary>
    internal virtual bool SharesAlone => false;

    /// <summary>An extension in C has made it, with a struct that only its own functions know.</summary>
    internal virtual bool IsOfC => false;

    internal virtual IEnumerable<Value> Refers => [];

    /// <summary>An object of a class whose objects have no .NET type of their own.</summary>
    public static RObject New(RClass c)
    {
        int n = c.Room.Count;
        if (n < 0)
        {
            var o = New(c, MostInside);
            c.Room.Watch(o);
            return o;
        }
        return New(c, n);
    }

    /// <summary>With this many slots, whatever the class has learned: for `self` of a program, which is no typical Object.</summary>
    internal static RObject New(RClass c, int slots) =>
        slots switch
        {
            0 => new RObject(c),
            1 => new With<Slot>(c) { Inside = 1 },
            2 => new With<Slots2>(c) { Inside = 2 },
            3 => new With<Slots3>(c) { Inside = 3 },
            4 => new With<Slots4>(c) { Inside = 4 },
            <= 6 => new With<Slots6>(c) { Inside = 6 },
            _ => new With<Slots8>(c) { Inside = 8 },
        };

    [MethodImpl(256)]
    public ref Slot Slot(int i)
    {
        if ((uint)i < Inside)
            return ref Unsafe.Add(ref Unsafe.As<With<Slot>>(this).Slots, i);
        return ref Outside(i);
    }

    /// <summary>For an object that was moved: another one has all its variables now, and also MoreSlots itself.</summary>
    internal void ForgetSlots()
    {
        more = null;
        for (int i = Math.Min(Inside, Shape.Slots) - 1; i >= 0; i--)
            Slot(i) = default;
    }

    ref Slot Outside(int i)
    {
        if (more == null)
        {
            Interlocked.CompareExchange(ref more, new MoreSlots(), null);
            if (IsPlain)
                Class.Real().Room.Need(i + 1);
        }
        return ref more[i - Inside];
    }
}

/// <summary>
/// Learns how many slots the objects of a class need from the first few of them, which get the most. Those that come later get as many as these
/// have used by then, and more once one of them needs more.
/// </summary>
sealed class SlotEstimate
{
    const int Watched = 4;

    static readonly Lock learning = new();

    List<WeakReference<RObject>> first; // weak, or the class would keep them alive

    /// <summary>-1 while the first objects are being made.</summary>
    public int Count => count;

    volatile int count = -1;

    public void Watch(RObject o)
    {
        lock (learning)
        {
            if (count >= 0)
                return;
            first ??= new(Watched);
            if (first.Count < Watched)
            {
                first.Add(new(o));
                return;
            }
            int most = 0;
            foreach (var one in first)
                if (one.TryGetTarget(out var seen))
                    most = Math.Max(most, seen.Shape.Slots);
            count = Math.Min(most, RObject.MostInside);
            first = null;
        }
    }

    public void Need(int slots)
    {
        slots = Math.Min(slots, RObject.MostInside);
        if (!TooFew(slots))
            return; // without the lock, because each object with more variables than fit inside comes here
        lock (learning)
            if (TooFew(slots))
                count = slots;
    }

    bool TooFew(int slots) => count is >= 0 and var now && now < slots;
}
