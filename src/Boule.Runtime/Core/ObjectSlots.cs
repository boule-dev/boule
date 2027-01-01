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

[InlineArray(12)]
struct Slots12
{
    Slot first;
}

[InlineArray(16)]
struct Slots16
{
    Slot first;
}

[InlineArray(24)]
struct Slots24
{
    Slot first;
}

[InlineArray(32)]
struct Slots32
{
    Slot first;
}

[InlineArray(48)]
struct Slots48
{
    Slot first;
}

[InlineArray(64)]
struct Slots64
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

    public const int MostInside = 64,
        UsuallyInside = 8; // more only for a class that needs them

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
            var o = New(c, c.Room.ForFirst());
            c.Room.Watch(o);
            return o;
        }
        return New(c, n);
    }

    /// <summary>How many slots New makes for so many.</summary>
    internal static int Room(int slots) =>
        slots switch
        {
            <= 4 => slots,
            <= 6 => 6,
            <= 8 => 8,
            <= 12 => 12,
            <= 16 => 16,
            <= 24 => 24,
            <= 32 => 32,
            <= 48 => 48,
            _ => MostInside,
        };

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
            <= 8 => new With<Slots8>(c) { Inside = 8 },
            <= 12 => new With<Slots12>(c) { Inside = 12 },
            <= 16 => new With<Slots16>(c) { Inside = 16 },
            <= 24 => new With<Slots24>(c) { Inside = 24 },
            <= 32 => new With<Slots32>(c) { Inside = 32 },
            <= 48 => new With<Slots48>(c) { Inside = 48 },
            _ => new With<Slots64>(c) { Inside = 64 },
        };

    [MethodImpl(256)]
    public ref Slot Slot(int i)
    {
        if ((uint)i < Inside)
            return ref Unsafe.Add(ref Unsafe.As<With<Slot>>(this).Slots, i);
        return ref Outside(i);
    }

    /// <summary>
    /// The shape, once each of its variables has a value. A thread that adds one changes the shape just before it assigns, and a thread that removes one
    /// takes the value first. Whoever asks which variables there are must not see that, or finds nil where there never was any. To read a variable
    /// needs no such care: nil is right as long as it is not assigned.
    /// </summary>
    internal Shape Settled
    {
        get
        {
            var shape = Shape;
            if (!RT.Threads)
                return shape;
            int first = this is RStruct s ? s.Count : 0; // the members of a Struct may have no value
            var wait = new SpinWait();
            for (int i = first; i < shape.Slots; i++)
                // not for ever, in case the other thread died just there
                while (shape.Uses(i) && Slot(i).IsNew && wait.Count < MostWaits)
                {
                    wait.SpinOnce();
                    if (shape != Shape)
                    {
                        shape = Shape;
                        i = first;
                        if (i >= shape.Slots)
                            return shape;
                    }
                }
            return shape;
        }
    }

    internal const int MostWaits = 200;

    /// <summary>
    /// All variables with their values, also the members of a Struct. To ask for the names first and then for each value is not enough: another
    /// thread can remove a variable in the meantime.
    /// </summary>
    internal (string Name, Value Value)[] Variables()
    {
        int first = this is RStruct s ? s.Count : 0;
        var wait = new SpinWait();
        while (true)
        {
            var shape = Shape;
            var all = new (string, Value)[shape.Names.Length];
            bool complete = true;
            for (int k = 0; k < all.Length && complete; k++)
            {
                int i = shape.Find(shape.Names[k]);
                complete = Slot(i).TryGet(out var v) || i < first || !RT.Threads || wait.Count >= MostWaits;
                all[k] = (shape.Names[k], v);
            }
            if (complete)
                return all;
            wait.SpinOnce();
        }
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
                Class.Real().Room.Need(Inside + 1);
        }
        return ref more[i - Inside];
    }
}

/// <summary>
/// Learns how many slots the objects of a class need from the first few of them. The very first gets the most, as many classes with a lot of variables have only one object.
/// Those that come later get as many as the first ones have used by then, and a little more each time that one of them needs more: a single object with many variables
/// must not make all the others large.
/// </summary>
sealed class SlotEstimate
{
    const int Watched = 4;

    static readonly Lock learning = new();

    List<WeakReference<RObject>> first; // weak, or the class would keep them alive

    /// <summary>-1 while the first objects are being made.</summary>
    public int Count => count;

    volatile int count = -1;

    /// <summary>For an object that is made while Count is -1.</summary>
    public int ForFirst()
    {
        lock (learning)
            return first == null ? RObject.MostInside : Math.Clamp(Used().DefaultIfEmpty().Max(), RObject.UsuallyInside, RObject.MostInside);
    }

    /// <summary>By the first objects that are still there.</summary>
    IEnumerable<int> Used()
    {
        foreach (var one in first)
            if (one.TryGetTarget(out var seen))
                yield return seen.Shape.Slots;
    }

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
            // more than usual only if two of them do. One that is gone counts as small
            var used = Used().Concat([0, 0]).OrderDescending().ToArray();
            count = Math.Clamp(used[1], Math.Min(used[0], RObject.UsuallyInside), RObject.MostInside);
            first = null;
        }
    }

    /// <summary>An object has got this many variables, which is more than it had room for. Later ones get the next larger room, however many it has.</summary>
    public void Need(int slots)
    {
        if (!TooFew(slots))
            return; // without the lock, because each object with more variables than fit inside comes here
        lock (learning)
            if (TooFew(slots))
                count = RObject.Room(RObject.Room(count) + 1);
    }

    bool TooFew(int slots) => count is >= 0 and < RObject.MostInside and var now && RObject.Room(now) < slots;
}
