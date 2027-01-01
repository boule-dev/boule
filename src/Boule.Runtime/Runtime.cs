// Object model. Everything a Value can point to derives from RBasic, so class lookup never needs a cast.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Boule.Loupe;

namespace Boule.Runtime;

using static RT;

public class RBasic
{
    public RClass Class;

    /// <summary>
    /// What nearly every object has, in one field: the shape of an RObject, the array of an RString, RArray or RHash. The type
    /// of the object says which, but comparing this with a shape needs no look at the type.
    /// </summary>
    internal object Content;

    // One word of 8 bytes, at the same place in all objects: the number that RT.IdOf gives, 0 if nobody has asked, and the two bytes after it. See Word.
#pragma warning disable CS0169, IDE0051
    uint id;
    readonly ushort idToo;
#pragma warning restore CS0169, IDE0051
    public bool Frozen;

    /// <summary>For what a type has to know about its objects. It is there anyway, so a type with little needs no field, which would take 8 bytes more.</summary>
    private protected byte Small;

    /// <summary>0 if neither is set. They are next to each other in Word.</summary>
    private protected ushort FrozenAndSmall => Unsafe.As<bool, ushort>(ref Frozen);

    /// <summary>
    /// The number is the lower 47 bits and the next one is KnownShareable, as on all processors that Boule runs on. Other threads may freeze the
    /// object at any time, so write the word only with CompareExchange.
    /// </summary>
    internal ref ulong Word => ref Unsafe.As<uint, ulong>(ref id);

    /// <summary>For a copy that nobody else knows yet.</summary>
    internal void ForgetId() => Word &= ~(RT.IdBits | RT.SharedBit);

    /// <summary>
    /// Whether Ractor.shareable? has found out that it is. That never changes, because such objects are frozen. Only if one thread changes an object
    /// while another freezes it and asks, a last change can still come after that, about once in a million times.
    /// </summary>
    internal bool KnownShareable => (Volatile.Read(ref Word) & RT.SharedBit) != 0;

    internal void KnowShareable() => Interlocked.Or(ref Word, RT.SharedBit);

    private protected bool Has(byte mark) => (Small & mark) != 0;

    /// <summary>Only while no other thread can do the same.</summary>
    private protected void Mark(byte mark, bool on) => Small = (byte)(on ? Small | mark : Small & ~mark);

    public RBasic()
    {
        if (Allocations.Wanted)
            Allocations.Made(this);
    }

    public RBasic(RClass c)
    {
        Class = c;
        if (Allocations.Wanted)
            Allocations.Made(this);
    }
}

// 16 bytes. O==null means Integer (full 64 bits); O==FloatTag means N holds the double bits. Neither allocates.
[System.Diagnostics.DebuggerDisplay("{Inspect,nq}")]
public struct Value
{
    /// <summary>Compiled code reads this itself, the only field for which that is allowed, so it has to stay as it is.</summary>
    public RBasic O;

    [System.Diagnostics.DebuggerBrowsable(System.Diagnostics.DebuggerBrowsableState.Never)]
    public long N;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public Value(long n)
    {
        O = null;
        N = n;
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public Value(RBasic o)
    {
        O = o;
        N = 0;
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public Value(double d)
    {
        O = FloatTag;
        N = BitConverter.DoubleToInt64Bits(d);
    }

    [System.Diagnostics.DebuggerBrowsable(System.Diagnostics.DebuggerBrowsableState.Never)]
    public double D => BitConverter.Int64BitsToDouble(N);

    [System.Diagnostics.DebuggerBrowsable(System.Diagnostics.DebuggerBrowsableState.Never)]
    public bool IsInt => O == null;

    [System.Diagnostics.DebuggerBrowsable(System.Diagnostics.DebuggerBrowsableState.Never)]
    public bool IsFlo => O == FloatTag;

    [System.Diagnostics.DebuggerBrowsable(System.Diagnostics.DebuggerBrowsableState.Never)]
    public bool IsNil => O == NilO;

    /// <summary>What Ruby's inspect returns; also what debuggers show.</summary>
    public string Inspect => RT.Inspect(this);

    public override string ToString() => Inspect;

    public static implicit operator Value(RBasic o) => new(o);

    public static implicit operator Value(long n) => new(n);

    public static implicit operator Value(double n) => new(n);

    public static implicit operator Value(bool b) => new(b ? TrueO : FalseO);

    public static implicit operator Value(string s) => new(NameText.Text(s));
}

/// <summary>
/// Which instance variables an object has, and where. A variable never moves, and the slot of a removed one stays free for a while:
/// another thread could still be assigning to it.
/// </summary>
public sealed class Shape
{
    /// <summary>The variables in the order they were added.</summary>
    public readonly string[] Names;

    /// <summary>A hash table from the numbers of the variables' names (NumberOf) to their slots, at most half full. -1 is an empty place.</summary>
    readonly int[] places;

    /// <summary>The number of the variable in each slot, 0 if it was removed.</summary>
    readonly int[] numbers;

    static readonly ConcurrentDictionary<string, int> known = new();
    static int lastNumber;

    /// <summary>What each slot is for, or was before its variable was removed.</summary>
    readonly string[] slots;

    /// <summary>The slots of removed variables, the one that has been free for longest first.</summary>
    readonly int[] free;

    /// <summary>With this many free slots, a variable with a new name gets the first. Otherwise it gets a new slot.</summary>
    const int MaxFree = 16;

    readonly IvSite.Reading[] readings;
    readonly IvSite.Writing[] writings;

    /// <summary>
    /// What adding a variable leads to, null as long as nothing was added. Read without a lock, because threads that make errors or call
    /// instance_variable_set ask the same few shapes each time. Changed in a lock on `without`.
    /// </summary>
    ConcurrentDictionary<string, IvSite.Writing> next;

    readonly Dictionary<string, Shape> without = new();

    /// <summary>Those that a removal led to, so that removing and adding in turn does not make ever more shapes.</summary>
    static readonly ConcurrentDictionary<string, Shape> afterRemoval = new();

    public static readonly Shape Root = new([], [], []);

    Shape(string[] names, string[] slots, int[] free)
    {
        Names = names;
        this.slots = slots;
        this.free = free;
        places = new int[Math.Max(4, (int)BitOperations.RoundUpToPowerOf2((uint)names.Length * 2))];
        places.AsSpan().Fill(-1);
        numbers = new int[slots.Length];
        for (int i = 0; i < slots.Length; i++)
        {
            if (free.Length > 0 && Array.IndexOf(free, i) >= 0)
                continue;
            int number = numbers[i] = NumberOf(slots[i]);
            int at = number & places.Length - 1;
            while (places[at] >= 0)
                at = at + 1 & places.Length - 1;
            places[at] = i;
        }
        readings = new IvSite.Reading[slots.Length];
        writings = new IvSite.Writing[slots.Length];
    }

    /// <summary>The number that stands for a variable's name, never 0. They count up, so those of one class are most often in places of their own.</summary>
    public static int NumberOf(string name) => known.GetOrAdd(name, static _ => Interlocked.Increment(ref lastNumber));

    /// <summary>The slot of a variable, or -1 if objects of this shape do not have it.</summary>
    /// <param name="number">From NumberOf.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Find(int number)
    {
        var all = places;
        int i = all[number & all.Length - 1];
        var there = numbers;
        return (uint)i >= (uint)there.Length ? -1
            : there[i] == number ? i
            : FindFurther(number);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    int FindFurther(int number)
    {
        for (int at = number + 1; places[at & places.Length - 1] is >= 0 and var i; at++)
            if (numbers[i] == number)
                return i;
        return -1;
    }

    public int Find(string name) => known.TryGetValue(name, out int number) ? Find(number) : -1;

    /// <summary>One that no object has.</summary>
    public static Shape Unused() => new([], [], []);

    public int Slots => slots.Length;

    /// <summary>Whether a variable is in this slot, so not if it was removed.</summary>
    internal bool Uses(int slot) => slot < numbers.Length && numbers[slot] != 0;

    // Sites get the same object each time, because one that sees several classes asks again and again.
    public IvSite.Reading Reading(int i) => readings[i] ??= new(this, i);

    public IvSite.Writing Writing(string name) => Writing(name, NumberOf(name));

    /// <param name="number">That of the name, from NumberOf.</param>
    internal IvSite.Writing Writing(string name, int number)
    {
        if (Find(number) is >= 0 and var i)
            return writings[i] ??= new(this, this, i);
        return Adding(name);
    }

    // apart from Writing, which would otherwise pay for its locals on each call
    [MethodImpl(MethodImplOptions.NoInlining)]
    IvSite.Writing Adding(string name)
    {
        if (Volatile.Read(ref next) is { } before && before.TryGetValue(name, out var known))
            return known;
        int i;
        lock (without)
        {
            if (next == null)
                Volatile.Write(ref next, new(1, 3)); // most shapes lead to none or one
            if (next.TryGetValue(name, out known))
                return known;
            string[] names = [.. Names, name];
            i = Array.IndexOf(slots, name); // it was removed before
            if (i < 0 && free.Length >= MaxFree)
                i = free[0];
            if (i < 0)
                return next[name] = new(this, After(names, [.. slots, name], free), slots.Length);
            var reused = (string[])slots.Clone();
            reused[i] = name;
            return next[name] = new(this, After(names, reused, [.. free.Where(f => f != i)]), i);
        }
    }

    public Shape Without(string name)
    {
        lock (without)
        {
            if (!without.TryGetValue(name, out var shape))
                without[name] = shape = After([.. Names.Where(n => n != name)], slots, [.. free, Find(name)]);
            return shape;
        }
    }

    static Shape After(string[] names, string[] slots, int[] free)
    {
        // without free slots there is only one way here from the shape before
        if (free.Length == 0 && names.AsSpan().SequenceEqual(slots))
            return new Shape(names, slots, free);
        // a name can contain any character
        var key = $"{slots.Length};{string.Concat(slots.Concat(names).Select(n => $"{n.Length}:{n}"))}|{string.Join(',', free)}";
        return afterRemoval.GetOrAdd(key, static (_, x) => new Shape(x.names, x.slots, x.free), (names, slots, free));
    }
}

public partial class RObject : RBasic
{
    public RObject(RClass c)
        : base(c)
    {
        Shape = Shape.Root;
    }

    /// <summary>The bytes that it has outside of .NET, such as a struct of C.</summary>
    public virtual long SizeOutside => 0;

    public Shape Shape
    {
        [MethodImpl(256)]
        get => Unsafe.As<Shape>(Content);
        set => Content = value;
    }

    /// <summary>
    /// Changes the shape unless another thread did so first; if it returns false, look at the new one. Adds a variable
    /// with the value nil, so assign afterwards.
    /// </summary>
    [MethodImpl(256)]
    public bool Reshape(Shape from, Shape to)
    {
        if (Threads)
            return Interlocked.CompareExchange(ref Content, to, from) == from;
        Content = to;
        return true;
    }
}

public sealed class RSymbol : RBasic
{
    /// <summary>See <see cref="NameText"/> for a name that is in another encoding than UTF-8.</summary>
    public readonly string Name;

    /// <summary>The bytes, only if they are not ASCII and in another encoding than UTF-8. Never changes.</summary>
    internal readonly RString Text;

    RSymbol(string n)
        : base(CSymbol)
    {
        Name = n;
        Text = NameText.Of(n);
        Frozen = true;
        Mark(IsRunsCode, RT.RunsCode(n));
    }

    const byte IsRunsCode = 1;

    internal bool RunsCode => Has(IsRunsCode); // see RT.RunsCode

    RString shown;

    /// <summary>What Symbol#name returns, always the same object.</summary>
    internal RString Shown
    {
        get
        {
            if (Volatile.Read(ref shown) is { } known)
                return known;
            var name = RT.SymStr(this);
            name.Frozen = true;
            return Interlocked.CompareExchange(ref shown, name, null) ?? name;
        }
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, RSymbol> t = new();

    [CompiledCode(1)]
    public static RSymbol Get(string s) => t.GetOrAdd(s, x => new RSymbol(string.Intern(x)));

    /// <summary>The symbol if there is one already. Symbols are never freed, so looking for one should not make it.</summary>
    public static RSymbol Known(string s) => t.GetValueOrDefault(s);

    internal static RSymbol Of(RString s) => Get(NameText.Name(s));

    internal static IEnumerable<RSymbol> All => t.Values;
}

public sealed class RBig : RBasic
{
    public BigInteger V;

    public RBig(BigInteger v)
        : base(CInteger)
    {
        V = v;
        Frozen = true;
    }
}

public sealed class VCmp : IEqualityComparer<Value>
{
    public static readonly VCmp I = new();

    // .NET's sets and dictionaries give the key that they have first, and CRuby asks the one that it looks for
    public bool Equals(Value a, Value b) => Eql(b, a);

    public int GetHashCode(Value v) => HashOf(v);
}

public sealed class RRegexp : RObject
{
    public Rx X; // null after Regexp.allocate

    public RString Source;

    /// <summary>US-ASCII if it can be applied to any text that is compatible with ASCII</summary>
    public REnc Enc;

    /// <summary>As Ruby has them, with Regexp::FIXEDENCODING and Regexp::NOENCODING</summary>
    public int Options;

    /// <summary>Whether it can only be applied to text in Enc, or to ASCII</summary>
    public bool IsFixed;

    /// <summary>Made from a String that is to be found as it is, also in text with invalid bytes</summary>
    internal bool IsText;

    public RRegexp(Rx x)
        : base(CRegexp)
    {
        X = x;
        Frozen = true; // like a literal; Regexp.new changes that
    }
}

public sealed class RMatch : RObject
{
    public RRegexp R;
    public byte[] B;
    public int L;
    public int[] G;
    public bool Asc;
    public REnc Enc;

    RString text;

    /// <summary>What was searched, always the same object.</summary>
    public RString Text => text ?? Interlocked.CompareExchange(ref text, RT.Frozen(Part(0, L)), null) ?? text;

    public RString Part(int from, int to) => new(B[from..to]) { Enc = Enc };

    internal RMatch(RMatch m, RClass c)
        : base(c)
    {
        Copy(m);
    }

    internal void Copy(RMatch m) => (R, B, L, G, Asc, Enc, text) = (m.R, m.B, m.L, m.G, m.Asc, m.Enc, m.text);

    public RMatch(RRegexp r, RString s, int[] g)
        : base(CMatch)
    {
        s = s.Settled;
        R = r;
        Asc = s.Ascii;
        B = s.B; // not copied; see RString.Shared
        s.Share();
        L = s.L;
        Enc = s.Enc;
        G = g;
    }

    public Value Grp(int i) =>
        i < 0 || i > R.X.NG || G[2 * i] < 0 || G[2 * i + 1] < 0
            ? Nil
            : Part(G[2 * i], G[2 * i + 1]);

    public int CO(int b) => Asc ? b : Part(0, b).Chars();
}

public sealed class RRange : RBasic
{
    public Value A,
        B;
    const byte IsEx = 1,
        IsReady = 2;

    public bool Ex
    {
        get => Has(IsEx);
        set => Mark(IsEx, value);
    }

    /// <summary>Has its ends. Only one made by `allocate` lacks them at first; afterwards they never change.</summary>
    internal bool Ready
    {
        get => Has(IsReady);
        set => Mark(IsReady, value);
    }

    public RRange(Value a, Value b, bool e)
        : base(CRange)
    {
        Set(a, b, e);
    }

    internal RRange(RClass c)
        : base(c)
    {
        A = B = Nil;
    }

    internal void Set(Value a, Value b, bool e)
    {
        (A, B, Ex, Ready) = (a, b, e, true);
        // those of a subclass can have variables
        Frozen = Class == CRange;
    }

    internal void Copy(RRange from) => (A, B, Ex, Ready) = (from.A, from.B, from.Ex, true);
}

public sealed class Cref
{
    public RClass C;
    public Cref P;

    /// <summary>For a string given to instance_eval: its class variables are those of the code around it.</summary>
    public bool OnlyConstants;

    /// <summary>Not in Module.nesting.</summary>
    public bool Unlisted;

    public Cref(RClass c, Cref p)
    {
        C = c;
        P = p;
    }
}

public class RClass : RObject
{
    internal int PlainConversions; // see RT.HasNoHooks

    /// <summary>Null if it is anonymous or a singleton class; then see Label.</summary>
    public string Name;

    /// <summary>The name begins with that of an anonymous module, and changes when the module gets one.</summary>
    internal bool HasTemporaryName;

    sealed record KnownName(string Of, RString Text);

    KnownName known;

    /// <summary>What Module#name returns: the same String until the name changes, or nil.</summary>
    internal Value NameValue
    {
        get
        {
            if (Name is not { } name)
                return RT.Nil;
            if (known is not { } k || k.Of != name)
                known = k = new(name, (RString)RT.V(name).O);
            k.Text.Frozen = true;
            return k.Text;
        }
    }

    /// <summary>What inspect shows.</summary>
    public string Label =>
        IsSing ? $"#<Class:{(Attached is RClass c ? c.Label : RT.AnyS(new(Attached)))}>"
        : Name ?? $"#<{(!IsMod ? "Class" : Class?.Real() is { } kind && kind != RT.CModule ? kind.Label : "Module")}:{RT.AddressOf(this)}>";

    internal volatile RT.ClassVariable ClassVariables;

    /// <summary>What is known about constants apart from their value.</summary>
    internal System.Collections.Concurrent.ConcurrentDictionary<string, RT.ConstantInfo> Constants;
    public RClass Super;
    public bool IsMod,
        IsSing;
    public RBasic Attached;

    /// <summary>A singleton class that instance_eval made for a string of code, and that the program did not ask for: CRuby makes none.</summary>
    internal bool Unasked;
    public readonly MemberTable<Code> M = new();
    public readonly MemberTable<Value> K = new();
    public readonly Mixins Inc = new(),
        Pre = new();

    /// <summary>
    /// For a module in Inc: those of its ancestors that this class did not have yet when it was included. They stay in this place, even if
    /// a superclass includes them later, or they are prepended here.
    /// </summary>
    internal Dictionary<RClass, RClass[]> Included;

    /// <summary>The method of Ruby that was just called on it without arguments: private, public, protected or module_function.</summary>
    internal string VisibilityCalled;

    // these are changed only while M is locked, as are Inc and Pre
    RClass[] ancestors;
    HashSet<RClass> manyAncestors; // the same, only if there are many: .NET classes with their interfaces
    int ancestorsEpoch,
        cacheEpoch;

    /// <summary>How many slots new objects have room for.</summary>
    internal readonly SlotEstimate Room = new();
    readonly Dictionary<string, Code> Cache = new();
    public Site InitSite;

    /// <summary>Made after the start, so by the program.</summary>
    internal readonly bool Late = RT.Started;

    /// <summary>For the classes that Struct.new makes and their subclasses.</summary>
    internal StructFields Fields;

    /// <summary>Makes the objects of this class and its subclasses, if they are not plain RObjects.</summary>
    internal Func<RClass, RBasic> Allocator
    {
        get;
        set
        {
            field = value;
            Interlocked.Increment(ref allocators);
        }
    }

    static int allocators = 1; // changes when any class gets an allocator, which its subclasses use as well
    int plainAt; // what that was when the objects of this class were found to be plain RObjects

    /// <summary>Its objects are plain RObjects. To find that out, Alloc looks at all superclasses, which takes longer than to make the object.</summary>
    internal bool MakesPlain
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => plainAt == Volatile.Read(ref allocators);
    }

    internal static int Allocators => Volatile.Read(ref allocators);

    /// <param name="at">Allocators, from before looking.</param>
    internal void FoundPlain(int at) => plainAt = at;

    /// <summary>The class that dup or clone made this one from. Its objects are of the same kind.</summary>
    internal RClass CopyOf;

    /// <summary>The refinements that `refine` made in this module. They are active in its blocks.</summary>
    internal Refinements Refines;

    /// <summary>It was copied, or is a copy, so another class has methods with the same code.</summary>
    internal bool HasCopies;

    /// <summary>What `using` with this module activates, those that must go in front last. Throws if it cannot be used.</summary>
    internal virtual IEnumerable<Refinement> ForUsing() =>
        IsMod
            ? Ancestors().Reverse().SelectMany(m => m.Refines?.All ?? [])
            : throw Err(CTypeError, "wrong argument type Class (expected Module)");

    /// <summary>Makes it a subclass, when it has no superclass yet.</summary>
    internal void PutBelow(RClass s)
    {
        Super = s;
        lock (sharing)
        {
            if (s.Class is { IsSing: true } inherited)
                Class = inherited;
            if (s.subclasses.Count == s.subclasses.Capacity)
                s.subclasses.RemoveAll(c => !c.TryGetTarget(out _));
            s.subclasses.Add(new(this));
        }
    }

    public RClass(string n, RClass s, bool mod = false)
        : base(null)
    {
        Name = n;
        Super = s;
        IsMod = mod;
        Fields = s?.Fields;
        if (!Late)
            RT.Core.Add(this);
        // until it gets a singleton class of its own, that of the superclass
        Class = mod ? CModule
            : CClass;
        if (!mod && s != null)
            PutBelow(s);
        if (mod && Late)
            lock (modules)
            {
                if (modules.Count == modules.Capacity)
                    modules.RemoveAll(m => !m.TryGetTarget(out _));
                modules.Add(new(this));
            }
    }

    /// <summary>The modules of the program, which may have no name.</summary>
    static readonly List<WeakReference<RClass>> modules = [];

    internal static RClass[] LaterModules()
    {
        lock (modules)
            return [.. modules.Select(m => m.TryGetTarget(out var known) ? known : null).Where(m => m != null)];
    }

    static readonly Lock sharing = new();
    readonly List<WeakReference<RClass>> subclasses = [];

    /// <summary>Gives this class its own singleton class, which its subclasses without one share.</summary>
    internal void SetSingleton(RClass singleton)
    {
        lock (sharing)
            Share(singleton);
    }

    /// <summary>The classes that inherit directly from this one, the last one first.</summary>
    internal RClass[] Subclasses(bool singletons = false)
    {
        lock (sharing)
            return [.. subclasses.Select(c => c.TryGetTarget(out var known) ? known : null).Where(c => c != null && (singletons || !c.IsSing)).Reverse()];
    }

    void Share(RClass singleton)
    {
        Class = singleton;
        foreach (var known in subclasses)
            if (known.TryGetTarget(out var c) && !(c.Class.IsSing && c.Class.Attached == c))
                c.Share(singleton);
    }

    public RClass[] Ancestors()
    {
        if (Volatile.Read(ref ancestorsEpoch) == AncestorsEpoch)
            return ancestors;
        lock (M)
        {
            if (ancestorsEpoch != AncestorsEpoch)
                FindAncestors();
            return ancestors;
        }
    }

    /// <summary>Where a constant is looked for: first in the class or module itself, even before what is prepended to it.</summary>
    public RClass[] ForConstants() => Pre.Count == 0 ? Ancestors() : [this, .. Ancestors()];

    void FindAncestors()
    {
        int epoch = Volatile.Read(ref AncestorsEpoch); // a change from now on makes this stale again
        var l = new List<RClass>();
        // alias, private and instance_methods in a refinement also see the methods of what it refines
        var sup = (this is Refinement r ? r.Target : Super)?.Ancestors() ?? [];
        bool repeats = this is not Refinement && Super is { Repeats: true }; // after Ancestors, which finds that out
        // each goes in front of those before it, except for what it shares with them
        void AddMods(Mixins mods, bool prepended)
        {
            int start = l.Count;
            foreach (var m in mods.All)
            {
                int at = start;
                RClass[] own = null;
                if (!prepended)
                    Included?.TryGetValue(m, out own);
                foreach (var x in m.Ancestors())
                    if (l.IndexOf(x, start) is >= 0 and var there)
                        at = Math.Max(at, there + 1);
                    else
                    {
                        bool again = sup.Contains(x) || start > 0 && l.Contains(x);
                        if (again && !prepended && (own == null || !own.Contains(x)))
                            continue;
                        repeats |= again;
                        l.Insert(at++, x);
                    }
            }
        }
        AddMods(Pre, true);
        l.Add(this);
        AddMods(Inc, false);
        l.AddRange(sup);
        Repeats = repeats;
        manyAncestors = l.Count > 8 ? [.. l] : null;
        ancestors = l.ToArray();
        Volatile.Write(ref ancestorsEpoch, epoch);
    }

    /// <summary>The method that the class itself has. Copies made by private and the like are brought up to date.</summary>
    internal bool Has(string n, out Code m)
    {
        if (!M.TryGetValue(n, out m))
            return false;
        if (m.Follows)
            m = Followed(n, m);
        return true;
    }

    Code Followed(string n, Code now)
    {
        Code original = null;
        bool on = false;
        // without Find: a module also sees the methods of Object, which can include it
        foreach (var a in Ancestors())
            if (on && a.Has(n, out original))
                break;
            else if (a == this)
                on = true;
        if (original == null && IsMod)
            foreach (var a in RT.CObject.Ancestors())
                if (a != this && a.M.TryGetValue(n, out original))
                    break;
        if (original is null or Undef ? now is Undef : now is not Undef && now.Origin == original.Origin)
            return now;
        var m = original is null or Undef ? new Undef() : original.Clone();
        (m.V, m.Follows, m.Owner, m.Name) = (now.V, true, this, n);
        if (m is not Undef)
            m.CopiedFrom ??= original.Owner;
        M.Loaded(n, m, now);
        return m;
    }

    /// <summary>What Find has found for a name while MethodEpoch had this value.</summary>
    sealed record Found(string Name, int Epoch, Code Method);

    // in front of Cache: read without a lock. A name is at its place or the one next to it. Null until something is looked for
    Found[] recent;

    /// <summary>By what is in the name, because a String gives another string of .NET each time.</summary>
    static int PlaceOf(string n, Found[] all)
    {
        // four characters at once, the last ones again if there are not enough; string.GetHashCode takes several times as long
        var bytes = MemoryMarshal.AsBytes(n.AsSpan());
        ulong mixed = (uint)bytes.Length;
        if (bytes.Length >= 8)
        {
            for (int i = 0; i < bytes.Length - 8; i += 8)
                mixed = BitOperations.RotateLeft((mixed ^ MemoryMarshal.Read<ulong>(bytes[i..])) * 0x9E3779B97F4A7C15, 29);
            mixed ^= MemoryMarshal.Read<ulong>(bytes[^8..]);
        }
        else
            foreach (char c in n)
                mixed = mixed << 16 | c;
        return (int)(mixed * 0x9E3779B97F4A7C15 >> 48) & (all.Length - 1);
    }

    public Code Find(string n)
    {
        int epoch = Volatile.Read(ref MethodEpoch); // before looking: a change from now on makes what is found stale again
        if (Volatile.Read(ref recent) is { } all)
        {
            int at = PlaceOf(n, all);
            if (Volatile.Read(ref all[at]) is { } first && first.Name == n && first.Epoch == epoch)
                return first.Method;
            if (Volatile.Read(ref all[at ^ 1]) is { } second && second.Name == n && second.Epoch == epoch)
                return second.Method;
        }
        var m = FindInCache(n);
        Remember(ref recent, new(n, epoch, m));
        return m;
    }

    Found[] recentForPrelude;

    /// <summary>The method for a call in prelude.rb, see RT.ResolveForPrelude, remembered in the same way. All objects of a class have the same one.</summary>
    internal Code FindForPrelude(Value r, string n, bool vcall)
    {
        int epoch = Volatile.Read(ref MethodEpoch);
        if (Volatile.Read(ref recentForPrelude) is { } all)
        {
            int at = PlaceOf(n, all);
            foreach (int place in (ReadOnlySpan<int>)[at, at ^ 1])
                if (Volatile.Read(ref all[place]) is { } known && known.Name == n && known.Epoch == epoch)
                    return known.Method;
        }
        var m = ResolveForPrelude(r, n, vcall);
        if (IsMissing(m))
            return m;
        Remember(ref recentForPrelude, new(n, epoch, m));
        return m;
    }

    static void Remember(ref Found[] recent, Found found)
    {
        var all = Volatile.Read(ref recent);
        if (all == null)
            Volatile.Write(ref recent, all = new Found[16]);
        if (Put(all, found))
            return;
        if (all.Length < 1024)
        {
            // three names in use for two places: more places. What another thread adds to the old ones meanwhile is only looked for again
            var more = new Found[all.Length * 2];
            foreach (var old in all)
                if (old?.Epoch == found.Epoch)
                    Put(more, old);
            Volatile.Write(ref recent, all = more);
            if (Put(all, found))
                return;
        }
        Volatile.Write(ref all[PlaceOf(found.Name, all)], found);
    }

    static bool Put(Found[] all, Found found)
    {
        int at = PlaceOf(found.Name, all);
        foreach (int place in (ReadOnlySpan<int>)[at, at ^ 1])
            if (Volatile.Read(ref all[place]) is not { } other || other.Epoch != found.Epoch || other.Name == found.Name)
            {
                Volatile.Write(ref all[place], found);
                return true;
            }
        return false;
    }

    /// <summary>From now on, Find returns the loaded method instead of the one that only knows how to load it.</summary>
    internal void Loaded(string n, LazyCode lazy, Code m)
    {
        lock (M)
            if (Cache.GetValueOrDefault(n) == lazy) // not redefined meanwhile
                Cache[n] = m;
        if (Volatile.Read(ref recent) is not { } all)
            return;
        int at = PlaceOf(n, all);
        foreach (int place in (ReadOnlySpan<int>)[at, at ^ 1])
            if (Volatile.Read(ref all[place])?.Name == n)
                Volatile.Write(ref all[place], null);
    }

    Code FindInCache(string n)
    {
        RClass found = null;
        int epoch;
        lock (M)
        {
            epoch = Volatile.Read(ref MethodEpoch); // before the ancestors, which change first
            if (cacheEpoch != epoch)
            {
                Cache.Clear();
                cacheEpoch = epoch;
            }
            if (Cache.TryGetValue(n, out var c))
                return c;
            foreach (var a in Ancestors())
                if (a.M.TryGetValue(n, out c))
                {
                    found = a;
                    break;
                }
            if (c is not { Follows: true })
                return Cache[n] = c is Undef ? null : c;
        }
        // Without the lock: this looks at other classes, among them Object for a module that Object includes, and a thread that
        // looks for a method of Object locks the two the other way round
        if (!found.Has(n, out var copy))
            return FindInCache(n); // removed meanwhile, so another class may have it
        if (copy is Undef)
            copy = null;
        lock (M)
            if (cacheEpoch == epoch)
                Cache[n] = copy;
        return copy;
    }

    /// <summary>Whether a module is among the ancestors more than once.</summary>
    internal bool Repeats;

    /// <param name="repeat">Which time the owner is among the ancestors, from 0; see Code.Repeat.</param>
    public Code FindAfter(RClass owner, string n, int repeat = 0)
    {
        if (n == null)
            return null;
        bool on = false;
        var all = Ancestors();
        for (int i = 0; i < all.Length; i++)
        {
            var a = all[i];
            if (on && a.Has(n, out var c))
                return c is Undef ? null
                    : Repeats && all.AsSpan(0, i).Count(a) is > 0 and var before ? Again(c, before)
                    : c;
            if (a == owner && repeat-- == 0)
                on = true;
        }
        return null;
    }

    static Code Again(Code method, int before)
    {
        var copy = (method is LazyCode lazy ? lazy.Real() : method).Clone();
        copy.Repeat = before;
        return copy;
    }

    public bool Is(RClass c)
    {
        if (c == this)
            return true;
        var all = Ancestors();
        if (manyAncestors is { } many)
            return many.Contains(c);
        foreach (var a in all)
            if (a == c)
                return true;
        return false;
    }

    public RClass Real()
    {
        var c = this;
        while (c.IsSing)
            c = c.Super;
        return c;
    }
}

public enum Vis : byte
{
    Public,
    Private,
    Protected,
}

// Every Ruby method/block is a sealed subclass. Virtual slots (not delegates) keep runtime-async calls allocation-free and let dynamic PGO devirtualize.
[StackTraceHidden]
public abstract class Code
{
    /// <summary>The def that it was compiled from, unless it came from a DLL.</summary>
    public object Def;
    public RClass DefTarget;
    public Vis DefVis;
    public bool ModFunc;

    /// <summary>A bare private, public or the like ran in it.</summary>
    internal bool VisGiven;

    /// <summary>A copy for a block that runs as the body of a class, or in instance_eval; see RT.AsBody.</summary>
    internal bool IsBody;

    /// <summary>Of a method: the code with its def, which a bare private in the method changes.</summary>
    internal Code Body;

    /// <summary>The program in a file that load wrapped in a module.</summary>
    internal bool Wrapped;

    /// <summary>In instance_eval: what def works on. DefTarget is null then.</summary>
    internal SingletonOf Single;
    public string Name;

    /// <summary>
    /// If its module is several times among the ancestors of an object: how many of these are before the one that super found this copy of
    /// the method in. A super in it goes on from there.
    /// </summary>
    internal int Repeat;

    /// <summary>What a super in it has found.</summary>
    internal SuperCache Supers;

    /// <summary>Only Boule's own code calls it, so methods and the like leave it out.</summary>
    internal bool Internal;

    /// <summary>It only raises NotImplementedError, so respond_to? says that it is not there.</summary>
    internal bool Unimplemented;

    /// <summary>Of a def: what MethodPlaces knows it by, if anything.</summary>
    internal string Place;

    /// <summary>Set if alias made it.</summary>
    internal AliasInfo Alias;

    /// <summary>For a TracePoint: the method inside a KeepKw.</summary>
    internal bool KeepsKw;
    public RClass Owner;

    /// <summary>Where the method was defined, if private, public or protected copied it to Owner. super goes on from there.</summary>
    public RClass CopiedFrom;

    /// <summary>private, public or protected copied it to Owner, so it changes when the method it stands for does: RClass.Has.</summary>
    internal bool Follows;
    public Vis V;
    public Cref Cref;

    /// <summary>
    /// The refinements that are active in it. `using` changes them for the code after it, and for the blocks around that code, also
    /// those that have become methods.
    /// </summary>
    public Refinements Refs
    {
        [CompiledCode(1), MethodImpl(256)]
        get => refsOf == null ? refs : refsOf.Refs;
        set
        {
            if (refsOf == null)
                refs = value;
            else
                refsOf.Refs = value;
        }
    }
    Refinements refs;

    /// <summary>For a method made of a block, the code around the block.</summary>
    private protected Code refsOf;

    /// <summary>Where the IL comes from, if it was made from a def.</summary>
    internal virtual LazyUnit Source => MadeFrom;
    internal LazyUnit MadeFrom;
    public int Arity = -1;

    /// <summary>What it does, if a loop in the place of the call can do the same.</summary>
    internal LoopKind Loop;

    /// <summary>The most arguments it takes, if Arity does not tell: -1 no limit or not known, -2 it requires keywords, -3 it can take some.</summary>
    public int MaxArgs = -1;

    /// <summary>Defined along with the other name of a .NET member; see NetClass.Twin.</summary>
    public bool Linked;

    /// <summary>Whether the last argument can be a KwNames.</summary>
    public virtual bool TakesNames
    {
        [CompiledCode]
        get => false;
    }

    /// <summary>It only calls the next method of that name in the ancestors, so a refinement of that one goes before it.</summary>
    internal virtual bool PassesOn => false;

    /// <summary>It sets $~ or $_ of its caller, or reads them.</summary>
    internal bool UsesMatch;
    internal bool OnlyReadsMatch;

    /// <summary>One that does it with the MatchCell of its caller, from RT.CallersCell. In prelude.rb, Primitive.for_caller marks them.</summary>
    internal bool TakesCell;

    /// <summary>The method for calls in prelude.rb, which must not pass on to one that the program has defined.</summary>
    internal virtual Code ForPrelude => this;

    // C# calls these: an error that comes as a result is thrown. See ErrorResults.cs
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value Call0(Value s, Proc b) => RT.OrThrow(Raw0(s, b));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value Call1(Value s, Proc b, Value x) => RT.OrThrow(Raw1(s, b, x));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value Call2(Value s, Proc b, Value x, Value y) => RT.OrThrow(Raw2(s, b, x, y));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value Call3(Value s, Proc b, Value x, Value y, Value z) => RT.OrThrow(Raw3(s, b, x, y, z));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value CallN(Value s, Proc b, Value[] a) => RT.OrThrow(RawN(s, b, a));

    [CompiledCode]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual Value Raw0(Value s, Proc b) => RawN(s, b, []);

    [CompiledCode]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual Value Raw1(Value s, Proc b, Value x) => RawN(s, b, [x]);

    [CompiledCode]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual Value Raw2(Value s, Proc b, Value x, Value y) => RawN(s, b, [x, y]);

    [CompiledCode]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual Value Raw3(Value s, Proc b, Value x, Value y, Value z) =>
        RawN(s, b, [x, y, z]);

    [CompiledCode]
    public abstract Value RawN(Value s, Proc b, Value[] a);

    [CompiledCode(1)]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual async Task<Value> ACall0(Value s, Proc b) =>
        Waiting is { } w && Suspends(s, 0, default) ? await RT.Begun(w(s, b, [])) : Call0(s, b);

    [CompiledCode(1)]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual async Task<Value> ACall1(Value s, Proc b, Value x) =>
        Waiting is { } w && Suspends(s, 1, x) ? await RT.Begun(w(s, b, [x])) : Call1(s, b, x);

    [CompiledCode(1)]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual async Task<Value> ACall2(Value s, Proc b, Value x, Value y) =>
        Waiting is { } w && Suspends(s, 2, x) ? await RT.Begun(w(s, b, [x, y])) : Call2(s, b, x, y);

    [CompiledCode(1)]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual async Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) =>
        Waiting is { } w && Suspends(s, 3, x) ? await RT.Begun(w(s, b, [x, y, z])) : Call3(s, b, x, y, z);

    [CompiledCode(1)]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
        Waiting is { } w && Suspends(s, a.Length, a.Length > 0 ? a[0] : default) ? await RT.Begun(w(s, b, a)) : CallN(s, b, a);

    /// <summary>For a built-in method: what it does in a Fiber instead. See InFiber.</summary>
    internal virtual Waiting Waiting
    {
        get => null;
        set => throw new InvalidOperationException($"{GetType().Name} {Owner?.Name}#{Name}");
    }

    /// <summary>Whether Waiting has something to do, for one that costs much more than the usual method. Gets the first argument, too.</summary>
    internal Func<Value, Value, bool> Needed;

    /// <summary>Whether to call Waiting. Not with a wrong number of arguments: the usual method finds that.</summary>
    private protected bool Suspends(Value s, int count, Value first) =>
        (Arity >= 0 ? count == Arity : count >= -Arity - 1 && (MaxArgs < 0 || count <= MaxArgs)) && (Needed ?? CopyOf?.Needed)?.Invoke(s, first) != false;

    /// <summary>For a copy, such as an alias: the first one. It can get its Waiting later.</summary>
    protected Code CopyOf { get; private set; }

    /// <summary>Whether a Fiber with a scheduler runs it in WithFile.</summary>
    internal bool UsesFile;

    object origin;

    /// <summary>The same method with other compiled code.</summary>
    internal Code CompiledFrom(LazyUnit unit) => Becomes(unit.Get().Clone(), unit);

    /// <summary>Makes this method of another object.</summary>
    private protected Code Becomes(Code c, LazyUnit unit)
    {
        c.Owner = Owner;
        c.CopiedFrom = CopiedFrom;
        c.Follows = Follows;
        c.Name = Name;
        (c.Alias, c.KeepsKw) = (Alias, KeepsKw);
        c.V = V;
        c.Cref = Cref;
        c.Refs = Refs;
        c.Body = Body;
        c.MadeFrom = unit;
        c.DefTarget = DefTarget;
        c.Arity = Arity;
        c.SameAs(this);
        c.MaxArgs = MaxArgs;
        c.Loop = Loop;
        c.Linked = Linked;
        c.Internal = Internal;
        c.Repeat = Repeat;
        (c.UsesMatch, c.TakesCell) = (UsesMatch, TakesCell);
        return c;
    }

    /// <summary>What copies of a method, such as aliases, have in common.</summary>
    public virtual object Origin => origin ?? Function ?? this;

    /// <summary>For a built-in method: names that CRuby gives to one function compare equal.</summary>
    private protected virtual object Function => null;

    /// <summary>For a built-in method: the function that is in stack traces.</summary>
    internal virtual Delegate Frame => null;

    public virtual Code Clone()
    {
        var copy = (Code)MemberwiseClone();
        copy.CopyOf = CopyOf ?? this;
        return copy.SameAs(this);
    }

    public Code SameAs(Code m)
    {
        origin = m.Origin;
        return this;
    }

    /// <summary>Not equal to others that are made of the same delegate, because CRuby has a function for each.</summary>
    internal Code Apart()
    {
        origin = this;
        return this;
    }

    protected Value[] Ck(Value[] a, int n)
    {
        if (a.Length != n)
            throw RT.WrongCount(this, a.Length, n);
        if (n > 0 && a[n - 1].O is RHash h)
            h.IsKw = false;
        return a;
    }
}

public sealed class Undef : Code
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => Nil;
}

[StackTraceHidden]
[CompiledCode(1)]
public abstract class M0 : Code
{
    protected M0()
    {
        Arity = 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        Ck(a, 0);
        return Raw0(s, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        Ck(a, 0);
        return await ACall0(s, b);
    }
}

[StackTraceHidden]
[CompiledCode(1)]
public abstract class M1 : Code
{
    protected M1()
    {
        Arity = 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        Ck(a, 1);
        return Raw1(s, b, a[0]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        Ck(a, 1);
        return await ACall1(s, b, a[0]);
    }
}

[StackTraceHidden]
[CompiledCode(1)]
public abstract class M2 : Code
{
    protected M2()
    {
        Arity = 2;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        Ck(a, 2);
        return Raw2(s, b, a[0], a[1]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        Ck(a, 2);
        return await ACall2(s, b, a[0], a[1]);
    }
}

[StackTraceHidden]
[CompiledCode(1)]
public abstract class M3 : Code
{
    protected M3()
    {
        Arity = 3;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        Ck(a, 3);
        return Raw3(s, b, a[0], a[1], a[2]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        Ck(a, 3);
        return await ACall3(s, b, a[0], a[1], a[2]);
    }
}

[StackTraceHidden]
[CompiledCode(1)]
public abstract class MN : Code
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b) => await ACallN(s, b, []);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x) => await ACallN(s, b, [x]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y) =>
        await ACallN(s, b, [x, y]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) =>
        await ACallN(s, b, [x, y, z]);
}

/// <summary>
/// A method with one to three parameters, some of which have default values: the compiled code overrides the one of Raw1 to Raw3 that takes
/// all of them, and gets RT.Absent for those that are not given.
/// </summary>
[StackTraceHidden]
public abstract class MOpt : Code
{
    /// <summary>For one with fewer arguments than parameters.</summary>
    protected void Enough(int given)
    {
        if (given < -Arity - 1)
            throw Wrong(given);
    }

    protected RubyError Wrong(int given) => RT.WrongCount(this, given, $"{-Arity - 1}..{Most}");

    protected abstract int Most { get; }

    protected Value[] Ck(Value[] a)
    {
        if (a.Length < -Arity - 1 || a.Length > Most)
            throw Wrong(a.Length);
        if (a.Length > 0 && a[^1].O is RHash h)
            h.IsKw = false;
        return a;
    }

    protected static Value At(Value[] a, int i) => i < a.Length ? a[i] : RT.Absent;
}

[StackTraceHidden]
public abstract class MOpt1 : MOpt
{
    [CompiledCode]
    protected MOpt1() { }

    protected override int Most => 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b)
    {
        Enough(0);
        return Raw1(s, b, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => Raw1(s, b, At(Ck(a), 0));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b)
    {
        Enough(0);
        return await ACall1(s, b, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) => await ACall1(s, b, At(Ck(a), 0));
}

[StackTraceHidden]
public abstract class MOpt2 : MOpt
{
    [CompiledCode]
    protected MOpt2() { }

    protected override int Most => 2;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b)
    {
        Enough(0);
        return Raw2(s, b, RT.Absent, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        Enough(1);
        return Raw2(s, b, x, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => Raw2(s, b, At(Ck(a), 0), At(a, 1));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b)
    {
        Enough(0);
        return await ACall2(s, b, RT.Absent, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        Enough(1);
        return await ACall2(s, b, x, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) => await ACall2(s, b, At(Ck(a), 0), At(a, 1));
}

[StackTraceHidden]
public abstract class MOpt3 : MOpt
{
    [CompiledCode]
    protected MOpt3() { }

    protected override int Most => 3;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b)
    {
        Enough(0);
        return Raw3(s, b, RT.Absent, RT.Absent, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        Enough(1);
        return Raw3(s, b, x, RT.Absent, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y)
    {
        Enough(2);
        return Raw3(s, b, x, y, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => Raw3(s, b, At(Ck(a), 0), At(a, 1), At(a, 2));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b)
    {
        Enough(0);
        return await ACall3(s, b, RT.Absent, RT.Absent, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        Enough(1);
        return await ACall3(s, b, x, RT.Absent, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y)
    {
        Enough(2);
        return await ACall3(s, b, x, y, RT.Absent);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) => await ACall3(s, b, At(Ck(a), 0), At(a, 1), At(a, 2));
}

[CompiledCode(1)]
public class Env
{
    /// <summary>Where a return to this call can work.</summary>
    public readonly int Context = RT.Context;

    /// <summary>The call is over; no return can reach it.</summary>
    public bool Dead;

    /// <summary>The call is one of a lambda, so a return in a block inside it ends it.</summary>
    public bool Lambda;

    /// <summary>A copy for a block that is cut off from the variables around it, see Isolation.</summary>
    internal bool Cut;
}

/// <summary>The variables that code given to eval adds to a Binding.</summary>
public class EvalEnv : Env
{
    /// <summary>Those around it. A field of its exact type would not do.</summary>
    public Env p;

    /// <summary>
    /// The variables some steps further out. When a Binding has seen hundreds of evals, code that names the type of each step takes
    /// long to compile.
    /// </summary>
    public static Env Climb(Env from, int steps)
    {
        for (; steps > 0; steps--)
            from = System.Runtime.CompilerServices.Unsafe.As<EvalEnv>(from).p;
        return from;
    }
}

// A closure instance is the compiled block object itself: fields = captured env + self.
public abstract class Proc : RBasic
{
    public Value Self;
    public Code Home;
    public Proc OuterBlk;
    public bool Lambda,
        Dead;

    /// <summary>It was passed on with &, so it is not the block that was written at a call.</summary>
    internal bool Known;

    /// <summary>A block that defines methods, or in a file that deals with refinements. See RT.AsBody.</summary>
    public bool Scoped;

    /// <summary>
    /// The block that this is a copy of, which a break in it ends: made by dup or clone, or to run as the body of a class.
    /// </summary>
    internal Proc CopyOf;
    public int Arity,
        MaxArgs = -1;

    /// <summary>Where a break out of this block can work.</summary>
    public readonly int Context = RT.Context;

    /// <summary>Marked by ruby2_keywords, like a method that is a KeepKw.</summary>
    internal bool KeepKw
    {
        get => anyKeepsKw && keepingKw.TryGetValue(Kind, out _);
        set
        {
            if (value)
                keepingKw.TryAdd(Kind, null);
            anyKeepsKw = true;
        }
    }

    // as in CRuby it counts for the code, so also for all other blocks from the same place. That has a class
    static readonly ConditionalWeakTable<object, object> keepingKw = new();
    static volatile bool anyKeepsKw;

    /// <summary>The same object for all blocks from the same place.</summary>
    internal virtual object Kind => GetType();

    /// <summary>Somebody wants a Binding of it.</summary>
    internal virtual void Asked() { }

    /// <summary>The variables around a block that runs step by step. Compiled ones have a field for them.</summary>
    internal virtual (Env Variables, Scope Scope)? Around => null;

    /// <summary>For what looks into the class of a block: this, or for one that runs step by step the one that it has when it is compiled.</summary>
    internal virtual Proc Compiled => this;

    protected Proc()
        : base(CProc) { }

    /// <summary>A new block of the same class with these variables around it. Only blocks that a LateBlock loads can do this.</summary>
    [CompiledCode(11)]
    public virtual Proc AnotherIn(Env around) => throw new NotSupportedException();

    /// <summary>The MatchCell of the method around it, or nil if that has none.</summary>
    [CompiledCode(14)]
    public virtual Value Cell() => Nil;

    // C# calls these: an error that comes as a result is thrown. See ErrorResults.cs
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value Call0(Value s, Proc b) => RT.OrThrow(Raw0(s, b));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value Call1(Value s, Proc b, Value x) => RT.OrThrow(Raw1(s, b, x));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value Call2(Value s, Proc b, Value x, Value y) => RT.OrThrow(Raw2(s, b, x, y));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value Call3(Value s, Proc b, Value x, Value y, Value z) => RT.OrThrow(Raw3(s, b, x, y, z));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Value CallN(Value s, Proc b, Value[] a) => RT.OrThrow(RawN(s, b, a));

    [CompiledCode]
    public abstract Value Raw0(Value s, Proc b);
    [CompiledCode]
    public abstract Value Raw1(Value s, Proc b, Value x);
    [CompiledCode]
    public abstract Value Raw2(Value s, Proc b, Value x, Value y);
    [CompiledCode]
    public abstract Value Raw3(Value s, Proc b, Value x, Value y, Value z);
    [CompiledCode]
    public abstract Value RawN(Value s, Proc b, Value[] a);
    [CompiledCode(1)]
    public abstract Task<Value> ACall0(Value s, Proc b);
    [CompiledCode(1)]
    public abstract Task<Value> ACall1(Value s, Proc b, Value x);
    [CompiledCode(1)]
    public abstract Task<Value> ACall2(Value s, Proc b, Value x, Value y);
    [CompiledCode(1)]
    public abstract Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z);
    [CompiledCode(1)]
    public abstract Task<Value> ACallN(Value s, Proc b, Value[] a);

    protected void L(int g, int n)
    {
        if (Lambda && g != n)
            throw RT.WrongCount(this, g, n);
    }

    protected static Value At(RArray a, int i) => a.Get(i);

    protected static Value At(Value[] a, int i) => i < a.Length ? a[i] : Nil;

    public Proc CloneP()
    {
        var copy = (Proc)MemberwiseClone();
        copy.ForgetId();
        return copy;
    }
}

[StackTraceHidden]
[CompiledCode(1)]
public abstract class B0 : Proc
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        L(1, 0);
        return Raw0(s, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y)
    {
        L(2, 0);
        return Raw0(s, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z)
    {
        L(3, 0);
        return Raw0(s, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        L(a.Length, 0);
        return Raw0(s, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        L(1, 0);
        return await ACall0(s, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y)
    {
        L(2, 0);
        return await ACall0(s, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z)
    {
        L(3, 0);
        return await ACall0(s, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        L(a.Length, 0);
        return await ACall0(s, b);
    }
}

[StackTraceHidden]
[CompiledCode(1)]
public abstract class B1 : Proc
{
    protected B1()
    {
        Arity = 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b)
    {
        L(0, 1);
        return Raw1(s, b, Nil);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y)
    {
        L(2, 1);
        return Raw1(s, b, x);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z)
    {
        L(3, 1);
        return Raw1(s, b, x);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        L(a.Length, 1);
        return Raw1(s, b, At(a, 0));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b)
    {
        L(0, 1);
        return await ACall1(s, b, Nil);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y)
    {
        L(2, 1);
        return await ACall1(s, b, x);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z)
    {
        L(3, 1);
        return await ACall1(s, b, x);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        L(a.Length, 1);
        return await ACall1(s, b, At(a, 0));
    }
}

[StackTraceHidden]
[CompiledCode(1)]
public abstract class B2 : Proc
{
    protected B2()
    {
        Arity = 2;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b)
    {
        L(0, 2);
        return Raw2(s, b, Nil, Nil);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        L(1, 2);
        if ((x.O == null && !RT.anyToAry || Lambda ? null : TryAry(x)) is not { } a)
            return Raw2(s, b, x, Nil);
        if (!Threads)
            return Raw2(s, b, At(a, 0), At(a, 1));
        var (y, z) = a.Pair();
        return Raw2(s, b, y, z);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z)
    {
        L(3, 2);
        return Raw2(s, b, x, y);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        if (a.Length == 1)
            return Raw1(s, b, a[0]);
        L(a.Length, 2);
        return Raw2(s, b, At(a, 0), At(a, 1));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b)
    {
        L(0, 2);
        return await ACall2(s, b, Nil, Nil);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        L(1, 2);
        if ((x.O == null && !RT.anyToAry || Lambda ? null : TryAry(x)) is not { } a)
            return await ACall2(s, b, x, Nil);
        var (y, z) = a.Pair();
        return await ACall2(s, b, y, z);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z)
    {
        L(3, 2);
        return await ACall2(s, b, x, y);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        if (a.Length == 1)
            return await ACall1(s, b, a[0]);
        L(a.Length, 2);
        return await ACall2(s, b, At(a, 0), At(a, 1));
    }
}

[StackTraceHidden]
[CompiledCode(1)]
public abstract class BN : Proc
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b) => RawN(s, b, []);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x) => RawN(s, b, [x]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y) => RawN(s, b, [x, y]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z) =>
        RawN(s, b, [x, y, z]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b) => await ACallN(s, b, []);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x) => await ACallN(s, b, [x]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y) =>
        await ACallN(s, b, [x, y]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) =>
        await ACallN(s, b, [x, y, z]);
}

public sealed class CodeProc : BN
{
    public Code C;
    Code Called => WithTrace(C, true);
    public Value Recv;
    public bool Sym; // method object / Symbol#to_proc

    /// <summary>What Method#to_proc returned: a lambda with a receiver of its own.</summary>
    internal bool FromMethod;
    internal string SymbolName => site.Name;

    internal bool SameSymbol(CodeProc o) => Sym && o.Sym && SymbolName == o.SymbolName && active == o.active;

    Site site;
    Refinements active; // for a symbol where refinements are

    [MethodImpl(256)]
    Code Target(Value r)
    {
        var m = active != null ? LookOn(site, r, active, null) : Look(site.Many ? OwnSite() : site, r);
        return m.V == Vis.Protected ? NotCallable(r, site.Name, m) : m;
    }

    int calls;

    /// <summary>
    /// When the site that the blocks of a symbol share sees many classes, a block that is called often gets one of its own, as it may see only a few.
    /// For others that would take longer than it saves.
    /// </summary>
    Site OwnSite()
    {
        if (!site.Owned && ++calls > 32)
            site = Site.OfObject(site.Name, false);
        return site;
    }

    (Value, Value[]) Split(Value[] a)
    {
        if (a.Length == 0)
            throw Err(CArgumentError, "no receiver given");
        return (a[0], RT.Copied(a.AsSpan(1)));
    }

    /// <summary>These stay for ever, like the symbols.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<RSymbol, Site> ofSymbols = new();

    public static CodeProc FromSym(string n, Refinements active = null) => FromSym(RSymbol.Get(n), active);

    internal static CodeProc FromSym(RSymbol symbol, Refinements active = null) =>
        new()
        {
            active = active,
            Sym = true,
            Lambda = true,
            Arity = -2,
            // Without refinements all blocks of a symbol share a site, as a program may make one for each call: map(&name.to_sym)
            site = active == null ? ofSymbols.GetOrAdd(symbol, static x => new() { Name = x.Name }) : Site.OfObject(symbol.Name, false),
        };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x) =>
        Sym ? Target(x).Call0(x, b) : Called.Call1(Recv, b, x);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        if (!Sym)
            return Called.CallN(Recv, b, a);
        var (r, q) = Split(a);
        return Target(r).CallN(r, b, q);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x) =>
        Sym ? await Target(x).ACall0(x, b) : await Called.ACall1(Recv, b, x);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        if (!Sym)
            return await Called.ACallN(Recv, b, a);
        var (r, q) = Split(a);
        return await Target(r).ACallN(r, b, q);
    }
}

/// <summary>A method body that is materialised when a call site first resolves to it.</summary>
public abstract class LazyUnit
{
    Code real;

    public Code Get() => real ??= Load();

    /// <summary>How often a method runs step by step before it is compiled. Most that are made of strings run only once or twice.</summary>
    const int MostSteps = 2;

    int stepped;

    /// <summary>Whether a call can do without compiling it.</summary>
    internal bool MayStep => real == null && stepped < MostSteps && RT.MayStep && CanStep;

    private protected virtual bool CanStep => false;

    /// <summary>What runs this call. Null if that takes the compiled method.</summary>
    internal StepFrame Step(Code method, Value self, Proc block, Value[] arguments)
    {
        if (!MayStep || StepsFor(method, self, block, arguments) is not { } frame)
            return null;
        stepped++;
        return frame;
    }

    private protected virtual StepFrame StepsFor(Code method, Value self, Proc block, Value[] arguments) => null;

    internal virtual FrameInfo StepInfo => null;

    protected abstract Code Load();

    /// <summary>Where the method is and its parameters. Null for one that Boule comes with.</summary>
    protected internal virtual Signature Signature => Backtrace.SignatureOf(Get().GetType());

    /// <summary>The same method with calls that see refinements, for import_methods. Null if there is none.</summary>
    protected internal virtual LazyUnit ForRefinements() => null;

    /// <summary>The same method with probes for the lines and blocks in it. Null if there is no source to compile it from.</summary>
    protected internal virtual LazyUnit ForTracePoint() => null;

    /// <summary>Whether it is from a file that mentions TracePoint, so that `binding` is known for its calls, too.</summary>
    protected internal virtual bool WantsProbes => false;
}

/// <summary>A method stored in a precompiled assembly, looked up by type name.</summary>
/// <param name="start">Where the def is in the source, for a method that import_methods can take; see ForRefinements.</param>
public sealed class SavedUnit(string typeName, RuntimeTypeHandle anchor, int start = SavedUnit.NotImportable) : LazyUnit
{
    public const int NotImportable = -1,
        SeesRefinements = -2,
        /// <summary>From here on down it is for TracePoint only: this minus the place in the source.</summary>
        ForTracing = -3;

    static readonly ConditionalWeakTable<System.Reflection.Assembly, Func<(byte[] Text, int Line)>> sources = new();

    /// <summary>Remembers where the source of a loaded assembly is, given its main program.</summary>
    public static Code WithSource(Code main, Func<(byte[] Text, int Line)> source)
    {
        HasSource(main.GetType().Assembly, source);
        return main;
    }

    internal static void HasSource(System.Reflection.Assembly assembly, Func<(byte[] Text, int Line)> source) => sources.AddOrUpdate(assembly, source);

    protected internal override LazyUnit ForRefinements()
    {
        if (start < 0)
            return start == SeesRefinements ? this : null;
        return FromSource(start);
    }

    LazyUnit FromSource(int place)
    {
        var assembly = Type.GetTypeFromHandle(anchor).Assembly;
        var type = assembly.GetType(typeName);
        var attribute = (RubyFrameAttribute)Attribute.GetCustomAttribute(type, typeof(RubyFrameAttribute));
        var frame = attribute.Info;
        if (attribute is LibraryFrameAttribute)
            return Host.CompileMethod(ReadFile(frame.File), frame.File, 1, place, frame.Label);
        if (!sources.TryGetValue(assembly, out var source))
            throw Err(
                CNotImpl,
                $"import_methods needs the source of {frame.File}, which is not in the DLL. "
                    + "Methods of a file that itself calls import_methods can be imported without it"
            );
        var (text, line) = source();
        return Host.CompileMethod(text, frame.File, line, place, frame.Label);
    }

    protected internal override LazyUnit ForTracePoint()
    {
        if (Signature?.Events != null)
            return this;
        if (start is NotImportable or SeesRefinements)
            return null;
        try
        {
            return FromSource(start < 0 ? ForTracing - start : start).ForTracePoint();
        }
        catch (Exception e) when (e is RubyError or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal System.Reflection.Assembly Assembly => Type.GetTypeFromHandle(anchor).Assembly;

    Type Compiled => Assembly.GetType(typeName);

    protected internal override Signature Signature => Backtrace.SignatureOf(Compiled);

    protected override Code Load()
    {
        var type = Compiled;
        UsedCode.Note(type);
        return (Code)RuntimeHelpers.GetUninitializedObject(type);
    }
}

[StackTraceHidden]
public sealed class LazyCode(LazyUnit u) : Code
{
    public LazyCode(LazyUnit unit, int arity, int maxArgs)
        : this(unit)
    {
        Arity = arity;
        MaxArgs = maxArgs;
    }

    /// <summary>A method in a saved assembly.</summary>
    /// <param name="type">The name of its class.</param>
    /// <param name="anchor">Any type of the assembly.</param>
    /// <param name="start">See SavedUnit.</param>
    [CompiledCode(1)]
    public LazyCode(string type, RuntimeTypeHandle anchor, int start, int arity, int maxArgs)
        : this(new SavedUnit(type, anchor, start), arity, maxArgs) { }

    internal override LazyUnit Source => u;

    Code r;

    /// <summary>What a call runs now: perhaps not the compiled method yet.</summary>
    /// <param name="keep">Whether whoever finds it can keep it.</param>
    internal Code Next(out bool keep) => (keep = r != null || !u.MayStep) ? Real() : Becomes(new StepCode(this), u);

    public Code Real()
    {
        if (r != null)
            return r;
        var c = CompiledFrom(u);
        if (Owner != null)
            lock (Owner.M)
                if (Owner.M.TryGetValue(Name, out var m) && m == this)
                    Owner.M.Loaded(Name, c);
        return r = c;
    }

    public override Code Clone()
    {
        var c = (LazyCode)base.Clone();
        c.r = null; // what changes in the copy, such as its visibility, has to be in what it makes
        return c;
    }

    public override bool TakesNames => Real().TakesNames;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => Real().RawN(s, b, a);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
        await Real().ACallN(s, b, a);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b) => await Real().ACall0(s, b);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x) =>
        await Real().ACall1(s, b, x);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y) =>
        await Real().ACall2(s, b, x, y);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) =>
        await Real().ACall3(s, b, x, y, z);
}

public sealed class BodyCode : Code
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => Nil;
}

[StackTraceHidden]
public sealed class ProcCall : MN
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b)
    {
        var p = (Proc)s.O;
        return Un(p.Raw0(p.Self, b));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        var p = (Proc)s.O;
        return Un(p.Raw1(p.Self, b, x));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y)
    {
        var p = (Proc)s.O;
        return Un(p.Raw2(p.Self, b, x, y));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        var p = (Proc)s.O;
        return Un(p.RawN(p.Self, b, a));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b)
    {
        var p = (Proc)s.O;
        return Un(await p.ACall0(p.Self, b));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        var p = (Proc)s.O;
        return Un(await p.ACall1(p.Self, b, x));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        var p = (Proc)s.O;
        return Un(await p.ACallN(p.Self, b, a));
    }
}

public class ProcMethod : MN
{
    Proc P;

    public ProcMethod(Proc p)
    {
        Arity = p.Arity;
        MaxArgs = p.MaxArgs;
        // super and __method__ in the block mean this method; constants and def still mean the place where it was written
        Written = RT.Lexical(p.Home);
        Cref = Written?.Cref;
        refsOf = Written;
        Attach(p);
    }

    internal Code Written { get; private set; }

    internal Proc Block => P;

    /// <summary>The same method, but the block is somewhere else.</summary>
    internal ProcMethod WrittenIn(Code place)
    {
        var c = (ProcMethod)Clone();
        c.Written = c.refsOf = place;
        return c;
    }

    void Attach(Proc p)
    {
        P = p.CloneP();
        P.Lambda = true;
        P.Home = this;
    }

    public override Code Clone()
    {
        var c = (ProcMethod)base.Clone();
        c.Attach(P);
        return c;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b)
    {
        return Un(P.Raw0(s, b));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        return Un(P.Raw1(s, b, x));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y) => Un(P.Raw2(s, b, x, y));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z) => Un(P.Raw3(s, b, x, y, z));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        return Un(P.RawN(s, b, a));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b)
    {
        return Un(await P.ACall0(s, b));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        return Un(await P.ACall1(s, b, x));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y) => Un(await P.ACall2(s, b, x, y));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) => Un(await P.ACall3(s, b, x, y, z));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        return Un(await P.ACallN(s, b, a));
    }
}

/// <summary>One whose block the library `coverage` counts as a method.</summary>
[StackTraceHidden]
sealed class CountedProcMethod(Proc p) : ProcMethod(p)
{
    void Count()
    {
        if (CoveredFile.CountsMethods)
            CoveredFile.CountBlock(this);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b)
    {
        Count();
        return base.Raw0(s, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        Count();
        return base.Raw1(s, b, x);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y)
    {
        Count();
        return base.Raw2(s, b, x, y);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z)
    {
        Count();
        return base.Raw3(s, b, x, y, z);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        Count();
        return base.RawN(s, b, a);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall0(Value s, Proc b)
    {
        Count();
        return base.ACall0(s, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall1(Value s, Proc b, Value x)
    {
        Count();
        return base.ACall1(s, b, x);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall2(Value s, Proc b, Value x, Value y)
    {
        Count();
        return base.ACall2(s, b, x, y);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z)
    {
        Count();
        return base.ACall3(s, b, x, y, z);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        Count();
        return base.ACallN(s, b, a);
    }
}

public sealed class AttrR : M0
{
    readonly IvSite iv;

    internal string Variable => iv.Name;

    /// <summary>Where attr_reader was called.</summary>
    internal (string File, int Line) Place;

    public AttrR(string n)
    {
        iv = new IvSite("@" + n);
    }

    // may be inlined, because it never raises nor calls anything of the program
    public override Value Raw0(Value s, Proc b)
    {
        var o = s.O;
        var at = iv.LastRead;
        if (o != null && o.Content == at.Shape)
            return Unsafe.As<RObject>(o).Slot(at.Index).Get();
        return IvSlow(iv, s);
    }

    /// <summary>The slot of the variable, or -1.</summary>
    internal int IndexIn(Shape shape)
    {
        var at = iv.LastRead;
        return at.Shape == shape ? at.Index : shape.Find(iv.Number);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b) => Call0(s, b);
}

public sealed class AttrW : M1
{
    readonly IvSite iv;

    internal string Variable => iv.Name;

    /// <summary>Where attr_writer was called.</summary>
    internal (string File, int Line) Place;

    public AttrW(string n)
    {
        iv = new IvSite("@" + n);
    }

    /// <summary>The slot of the variable, or -1.</summary>
    internal int IndexIn(Shape shape)
    {
        var at = iv.LastRead;
        return at.Shape == shape ? at.Index : shape.Find(iv.Number);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        IvSet(iv, s, x);
        return x;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x) => Call1(s, b, x);
}

[StackTraceHidden]
public sealed class New : MN
{
    internal static Site S(RClass c) => c.InitSite ??= Site.OfObject("initialize", true);

    public override bool TakesNames => true;

    static Value Al(Value s) => Alloc((RClass)s.O);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b)
    {
        var o = Al(s);
        return Made(o, Look(IS(s), o).Raw0(o, b));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        var o = Al(s);
        return Made(o, Look(IS(s), o).Raw1(o, b, x));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y)
    {
        var o = Al(s);
        return Made(o, Look(IS(s), o).Raw2(o, b, x, y));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z)
    {
        var o = Al(s);
        return Made(o, Look(IS(s), o).Raw3(o, b, x, y, z));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        var o = Al(s);
        var m = Look(IS(s), o);
        return Made(o, m.RawN(o, b, NamedFor(m, a)));
    }

    /// <summary>The new object, unless initialize has failed.</summary>
    static Value Made(Value o, Value result)
    {
        if (Failed(result))
            return result;
        Un(result);
        return o;
    }

    static Site IS(Value s) => S((RClass)s.O);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b)
    {
        var o = Al(s);
        Un(await Look(IS(s), o).ACall0(o, b));
        return o;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        var o = Al(s);
        Un(await Look(IS(s), o).ACall1(o, b, x));
        return o;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y)
    {
        var o = Al(s);
        Un(await Look(IS(s), o).ACall2(o, b, x, y));
        return o;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        var o = Al(s);
        var m = Look(IS(s), o);
        Un(await m.ACallN(o, b, NamedFor(m, a)));
        return o;
    }
}

public sealed class Missing : MN
{
    readonly string n;
    readonly Code mm;
    readonly Reason why;

    [ThreadStatic]
    static Reason last;

    /// <summary>Why there was nothing to call, for the message of the error.</summary>
    internal enum Reason : byte
    {
        Undefined,
        Private,
        Protected,
        Variable, // or a method: a name alone
        Super,
    }

    /// <param name="m">The method_missing to call. If null, the one that the object has then.</param>
    public Missing(string n, Code m)
        : this(n, m, Reason.Undefined) { }

    internal Missing(string n, Code m, Reason why)
    {
        this.n = n;
        mm = m;
        this.why = why;
    }

    /// <summary>The error of BasicObject#method_missing, if the method_missing of a program calls super.</summary>
    internal static RubyError Error(Value s, Value name, Value[] a)
    {
        var why = last;
        last = Reason.Undefined;
        return Error(why, s, RT.ToS(name), name, a, false);
    }

    internal static RubyError Error(Reason why, Value s, string n, Value name, Value[] a, bool fcall) =>
        why switch
        {
            Reason.Variable => RT.NameErr($"undefined local variable or method '{n}' for {RT.Desc(s)}", s, name),
            Reason.Private => RT.NoMethodErr($"private method '{n}' called for {RT.Desc(s)}", s, name, a),
            Reason.Protected => RT.NoMethodErr($"protected method '{n}' called for {RT.Desc(s)}", s, name, a),
            Reason.Super => RT.NoMethodErr($"super: no superclass method '{n}' for {RT.Desc(s)}", s, name, a),
            _ => RT.NoMethodErr($"undefined method '{n}' for {RT.Desc(s)}", s, name, a, fcall),
        };

    Code For(Value s) => WithTrace(mm ?? ClassOf(s).Find("method_missing"), false);

    Value[] A(Value[] a)
    {
        last = why;
        return RT.Joined([RSymbol.Get(n)], a);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => For(s).RawN(s, b, A(a));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
        await For(s).ACallN(s, b, A(a));
}

/// <summary>A method marked by ruby2_keywords: its rest parameter remembers that its last hash was keywords.</summary>
[StackTraceHidden]
public sealed class KeepKw : MN
{
    Code m;

    internal Code Method => m;

    /// <summary>The same with other compiled code of the method.</summary>
    internal KeepKw With(Code method)
    {
        var copy = (KeepKw)Clone();
        copy.m = method;
        return copy;
    }

    public KeepKw(Code m)
    {
        this.m = m;
        Arity = m.Arity;
        MaxArgs = m.MaxArgs;
    }

    static Value[] A(Value[] a)
    {
        if (a.Length == 0 || a[^1].O is not RHash { IsKw: true, Count: > 0 } h)
            return a;
        // Bind knows which parameter it goes to
        var kw = RT.OwnKeywords(h);
        kw.KeepKw = true;
        return RT.Joined(a.AsSpan(..^1), [kw]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => m.RawN(s, b, A(a));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
        await m.ACallN(s, b, A(a));
}

[StackTraceHidden]
public class Send : MN, ICallerAware
{
    Code caller; // only for a site that asks each time

    private protected virtual bool OnlyPublic => false;

    /// <summary>What backtraces show for it, or null.</summary>
    private protected virtual FrameInfo Shown => null;

    public Code For(Refinements active, Code from)
    {
        var c = (Send)Clone();
        c.Refs = active;
        c.caller = from;
        return c;
    }

    FoundByName found; // only in the copy that a call site has

    /// <summary>A copy for a call site, which remembers the methods found there.</summary>
    internal Send ForSite()
    {
        var c = (Send)Clone();
        c.found = FoundByName.None;
        return c;
    }

    Code Target(Value s, Value name)
    {
        var known = Volatile.Read(ref found);
        if (known != null && known.For(ClassOf(s), name) is { } f)
            return WithTrace(f.Method, true);
        int epoch = MethodEpoch;
        var m = Resolve(s, Str(name), !OnlyPublic, false, Refs, OnlyPublic);
        if (m is ICallerAware aware)
            return WithTrace(Refs != null || caller != null ? aware.For(Refs, caller) : m, true);
        if (known != null && Refs == null && !IsTracing && !IsMissing(m) && known.With(ClassOf(s), name, epoch, m, false) is { } more)
            Volatile.Write(ref found, more);
        return WithTrace(m, true);
    }

    public override bool TakesNames => true;

    (Code, Value[]) R(Value s, Value[] a)
    {
        if (a.Length > 0 && a[^1].O is KwNames names && names.Start(a) == 0)
            a = NamedFor(null, a); // no name: the Hash takes its place
        if (a.Length == 0)
            throw Err(CArgumentError, "no method name given");
        var m = Target(s, a[0]);
        return (m, NamedFor(m, RT.Copied(a.AsSpan(1))));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Value Done(Value v, Value cell)
    {
        if (Failed(v))
            return RT.Through(v, Shown);
        RT.KeepMatch(cell);
        return v;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value name)
    {
        var c = Target(s, name);
        var cell = RT.PassCell(c);
        return Done(c.Raw0(s, b), cell);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value name, Value x)
    {
        var c = Target(s, name);
        var cell = RT.PassCell(c);
        return Done(c.Raw1(s, b, x), cell);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value name, Value x, Value y)
    {
        var c = Target(s, name);
        var cell = RT.PassCell(c);
        return Done(c.Raw2(s, b, x, y), cell);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        var (c, q) = R(s, a);
        var cell = RT.PassCell(c);
        return Done(c.RawN(s, b, q), cell);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        var (c, q) = R(s, a);
        var cell = RT.PassCell(c);
        var v = await c.ACallN(s, b, q);
        RT.KeepMatch(cell);
        return v;
    }
}

/// <summary>
/// What a call site of send or respond_to? has found for the names it was given, the last one first. None of them changes, so threads can
/// share them. It keeps only a few: a site with more finds the others in the classes, which is slower but takes no lock either.
/// </summary>
sealed class FoundByName(RClass c, object name, int epoch, Code method, bool answer, FoundByName next)
{
    const int Most = 4;

    internal static readonly FoundByName None = new(null, null, -1, null, false, null);

    internal readonly Code Method = method;
    internal readonly bool Answer = answer;
    readonly int count = next == null ? 1 : next.count + 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal FoundByName For(RClass of, Value wanted)
    {
        if (epoch != MethodEpoch)
            return null;
        for (var x = this; x != null; x = x.Next)
            if (x.Name == wanted.O && x.Class == of)
                return x;
        return null;
    }

    RClass Class => c;
    object Name => name;
    FoundByName Next => next;

    /// <summary>With another one in front, or null if that is not to be remembered.</summary>
    /// <param name="at">What MethodEpoch was before the search. What was found with another one is forgotten.</param>
    internal FoundByName With(RClass of, Value wanted, int at, Code found, bool says)
    {
        if (wanted.O is not RSymbol || at != MethodEpoch)
            return null;
        bool old = epoch != at;
        return !old && count >= Most ? null : new(of, wanted.O, at, found, says, old ? null : this);
    }
}

/// <summary>What inject does with the name of a method, which has to be public. Not in the backtrace.</summary>
sealed class SendOfInject : Send
{
    private protected override bool OnlyPublic => true;
}

/// <summary>It finds only public methods, and unlike send it is in the backtrace.</summary>
[BuiltinFrame("Kernel#public_send")]
sealed class PublicSend : Send
{
    static readonly FrameInfo frame = new(FrameInfo.Prelude, "Kernel#public_send", null);

    private protected override bool OnlyPublic => true;

    private protected override FrameInfo Shown => frame;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value name) => base.Raw1(s, b, name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value name, Value x) => base.Raw2(s, b, name, x);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value name, Value x, Value y) => base.Raw3(s, b, name, x, y);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => base.RawN(s, b, a);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) => await base.ACallN(s, b, a);
}

/// <summary>instance_exec and instance_eval</summary>
abstract class RunsOnObject : MN, ICallerAware
{
    public Code For(Refinements active, Code caller)
    {
        if (active == Refs)
            return this;
        var c = Clone();
        c.Refs = active;
        return c;
    }
}

[BuiltinFrame("BasicObject#instance_exec")]
sealed class InstanceExec : RunsOnObject
{
    static readonly FrameInfo frame = new(FrameInfo.Prelude, "BasicObject#instance_exec", null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) =>
        b == null ? throw NoBlock("no block given") : RT.Through(Un(OnSingleton(b, s).RawN(s, null, a)), frame);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
        b == null ? throw NoBlock("no block given") : Un(await OnSingleton(b, s).ACallN(s, null, a));
}

[BuiltinFrame("BasicObject#instance_eval")]
sealed class InstanceEval : RunsOnObject
{
    static readonly FrameInfo frame = new(FrameInfo.Prelude, "BasicObject#instance_eval", null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) =>
        b == null
            ? a.Length == 0 ? throw ArgErr(0, "1..3") : EvalIn(s, s.O is RClass ? Sing(s) : null, a, Refs)
        : a.Length > 0 ? throw ArgErr(a.Length, 0)
        : RT.Through(Un(OnSingleton(b, s).RawN(s, null, [s])), frame);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
        b == null || a.Length > 0 ? CallN(s, b, a) : Un(await OnSingleton(b, s).ACallN(s, null, [s]));
}

public delegate Value F0(Value s);
public delegate Value F1(Value s, Value a);
public delegate Value FN(Value s, Proc b, Value[] a);

public sealed class Bi0(F0 f) : M0
{
    private protected override object Function => f;
    internal override Delegate Frame => f;
    internal override Waiting Waiting { get => field ?? CopyOf?.Waiting; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b) => f(s);
}

public sealed class Bi1(F1 f) : M1
{
    private protected override object Function => f;
    internal override Delegate Frame => f;
    internal override Waiting Waiting { get => field ?? CopyOf?.Waiting; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x) => f(s, x);
}

public sealed class BiN(FN f) : Code
{
    private protected override object Function => f;
    internal override Delegate Frame => f;
    internal override Waiting Waiting { get => field ?? CopyOf?.Waiting; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        if (a.Length > 0 && a[^1].O is RHash h)
            h.IsKw = false;
        return f(s, b, a);
    }
}

/// <summary>The same for one that passes its arguments on to a block, where keywords stay keywords.</summary>
public sealed class PassesOn(FN f) : Code
{
    internal override Delegate Frame => f;
    internal override Waiting Waiting { get => field ?? CopyOf?.Waiting; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => f(s, b, a);
}

// Call-site cache. Entry is immutable so a racing reader sees a consistent (class,target) pair; redefinition resets entries, so the hot path has no epoch check.
public sealed class Entry
{
    public readonly RClass Cls;
    public readonly Code T;
    public readonly Entry Next;
    public readonly int Depth;

    /// <summary>The Depth of the last one that a site can have.</summary>
    internal const int Deepest = 7;

    /// <summary>Set instead of Cls if T is right only where Refs are the active refinements.</summary>
    public readonly RClass RefinedCls;
    public readonly Refinements Refs;

    public Entry(RClass c, Code t, Entry n = null)
        : this(n)
    {
        Cls = c;
        T = t;
    }

    public Entry(RClass c, Refinements active, Code t, Entry n)
        : this(n)
    {
        RefinedCls = c;
        Refs = active;
        T = t;
    }

    Entry(Entry n)
    {
        if (n != null && n != Invalid && n.Depth < Deepest)
        {
            Next = n;
            Depth = n.Depth + 1;
        }
    }

    public static readonly Entry Invalid = new(null, null);
}

sealed record ProtectedCall(RClass Class, RClass Caller, int Epoch, Refinements Refs, Code Method);

public sealed class Site
{
    public Entry E = Entry.Invalid;

    /// <summary>Where the variable is if the method is one of attr_reader or attr_writer. Only for sites of RT.CallReader and CallWriter.</summary>
    internal AttributeAt At = AttributeAt.Never;

    /// <summary>How many classes that knows, and how often another one has become the first.</summary>
    internal byte Attributes,
        Moves;
    public string Name;
    public bool Fcall,
        Vcall;

    /// <summary>Must not keep the method, because it depends on more than the class: send(:using, ...).</summary>
    public bool Fresh;
    public bool Reg;

    /// <summary>It is in RT.filledSites, or in filledOwned.</summary>
    internal bool Filled;

    /// <summary>
    /// It belongs to an object and not to compiled code, which stays for ever. RT then only has weak references to it, or it would keep the object, and the class
    /// that was called here last with all its methods.
    /// </summary>
    internal bool Owned;

    /// <summary>More classes come here than an Entry can remember, so the methods of others are looked up in the classes. That takes no lock.</summary>
    internal volatile bool Many;

    /// <summary>The last protected method called here, which depends on the class of the caller's self.</summary>
    internal ProtectedCall Protected;

    /// <summary>In prelude.rb: finds the method that Boule comes with, not one that the program has put in its place.</summary>
    public bool Core;

    /// <summary>For backtraces: the class of what a loop in the place of this call went over last.</summary>
    internal RClass LoopOver;

    public Site() { }

    /// <summary>For the prelude only.</summary>
    public Site(string name)
    {
        Name = name;
        Fcall = Core = true;
    }

    /// <summary>For the calls that an object makes, such as those of a class to initialize.</summary>
    internal static Site OfObject(string name, bool fcall) =>
        new()
        {
            Name = name,
            Fcall = fcall,
            Owned = true,
        };

    [CompiledCode(1)]
    public Site(string name, bool fcall, bool vcall, bool fresh)
    {
        Name = name;
        Fcall = fcall;
        Vcall = vcall;
        Fresh = fresh;
    }
}

/// <summary>
/// Where an instance variable is read or assigned, and what was found there last. Threads that run the same code share a site, so
/// what belongs together is replaced together.
/// </summary>
[method: CompiledCode(1)]
public sealed class IvSite(string name)
{
    /// <summary>In objects of this shape, the variable is at this index.</summary>
    public sealed class Reading(Shape shape, int index)
    {
        public readonly Shape Shape = shape;
        public readonly int Index = index;
        public static readonly Reading Never = new(Shape.Unused(), 0);
    }

    /// <summary>The same for an assignment, which leads to another shape if the variable is new.</summary>
    public sealed class Writing(Shape from, Shape to, int index)
    {
        public readonly Shape From = from,
            To = to;
        public readonly int Index = index;
        public static readonly Writing Never = new(Shape.Unused(), null, 0);
    }

    public readonly string Name = name;
    internal readonly int Number = Shape.NumberOf(name);
    public Reading LastRead = Reading.Never;
    public Writing LastWrite = Writing.Never;
    int others;

    /// <summary>How many more shapes the places of this thread that see many leave out before one of them remembers its own.</summary>
    [ThreadStatic]
    static int leftOut;

    /// <summary>
    /// Whether to remember a shape that is not the one remembered. A place that sees many in turn asks each shape (Shape.Find), which takes less time than
    /// remembering a new one each time, but now and then it does, in case most objects have the same by now, as after the start of a program. Each thread
    /// counts for itself, because threads that write to the same place again and again are much slower.
    /// </summary>
    internal bool Remembers()
    {
        if (others < 64)
        {
            others++;
            return true;
        }
        if (--leftOut > 0)
            return false;
        leftOut = 127;
        return true;
    }
}

[CompiledCode(1)]
public sealed class FlipSite
{
    public bool On;
}

public sealed class Holder(object o) : RBasic
{
    public object O2 = o;
}

/// <summary>What the runtime needs from a compiler: eval, require and lazy methods. Implemented by Boule.Verneuil.</summary>
public interface ICompilerHost
{
    Code CompileFile(byte[] source, string file);

    /// <summary>A file of the standard library that was compiled when Boule was built, or null.</summary>
    /// <param name="file">Its path in the library.</param>
    Code LibraryFile(string file);

    /// <param name="refined">The code will run where refinements are active.</param>
    Code CompileString(byte[] source, string encoding, string file, int line, bool refined = false);
    /// <param name="via">The method that was called to run it, as backtraces show it.</param>
    /// <param name="keep">The binding is to know the variables of the code afterwards.</param>
    Proc CompileEval(byte[] source, string encoding, string file, int line, BindObj binding, string via, bool keep, out Value literal);

    /// <summary>The def that starts at a byte of the source, with calls that see refinements.</summary>
    LazyUnit CompileMethod(byte[] source, string file, int line, int start, string label);

    /// <summary>The local variables that a node of a file can use, by Prism's number of that.</summary>
    /// <param name="ofProgram">The file is the program.</param>
    string[] VariablesAt(string file, int node, bool ofProgram);

    /// <summary>What is in a file or a piece of code, and the events there, for a debugger.</summary>
    /// <param name="source">Null for a file.</param>
    /// <param name="ofProgram">The file is the program.</param>
    CodePart PartsOf(byte[] source, string file, int line, bool ofProgram);

    /// <summary>The lines of a file that the library `coverage` would count.</summary>
    IEnumerable<int> StatementsOf(string file);

    /// <summary>Fills a scope from a DLL, given the variables of the innermost one that has any.</summary>
    void ReadScope(Scope scope, string text, Env variables);

    /// <summary>Compiles files that no program needs yet into the compile cache, on other threads.</summary>
    /// <returns>How many still wait, with those of earlier calls.</returns>
    int CompileAhead(IEnumerable<string> files) => 0;
}

public sealed class Scope
{
    volatile string unread; // in a DLL, until the call is reached

    public Scope() { }

    /// <summary>One in a DLL, see ScopeText in Boule.Verneuil.</summary>
    [CompiledCode]
    public Scope(string text)
    {
        unread = text;
    }

    internal Scope Read(Env variables)
    {
        if (unread != null)
            lock (F)
                if (unread is { } text)
                {
                    RT.Host.ReadScope(this, text, variables);
                    unread = null;
                }
        return this;
    }

    public bool All;
    public Scope P;
    public object N; // AST node, opaque to the runtime
    public bool Block,
        Lam,
        Tag,
        Shares, // has no variables of its own: the body of END { }
        HasCell, // the body of a method, class or file that needs its own $~ and $_, see MatchCell
        HasBlocks, // such a body with blocks in it
        Defines, // a block that contains def, alias or the like
        Refined; // refinements can be active in it, so its calls ask for them
    public HashSet<string> Cap = new();

    /// <summary>For a block: the variables around it that it uses, and whether it assigns them.</summary>
    public Dictionary<string, bool> Outer;

    /// <summary>The variables with an assignment, and whether there is more than one.</summary>
    public Dictionary<string, bool> Assigned;
    public Type Env;
    public ConstructorInfo EnvC;
    public FieldInfo EnvP;
    public Dictionary<string, FieldInfo> F = new();
    public string[] Names = [];
    /// <summary>Found from the objects at run time, for Proc#binding: it has only what is in an Env.</summary>
    public bool Rebuilt;
    public bool HasIt; // "it" is there, but as the parameter and not a variable
    public string Label; // set for a def: Foo#bar
    public int Blocks; // if there are no scopes for them: how many are around the code
    public string Place; // of a def, if the source does not tell its class: MethodPlaces

    /// <summary>Whether it is a parameter such as _1, which nobody declared and which is not a variable.</summary>
    public bool IsImplicit(string name) => name == "it" ? HasIt : name is ['_', >= '1' and <= '9'];

    public Scope NextEnv()
    {
        var s = this;
        while (s.Block)
        {
            s = s.P;
            if (s.Env != null)
                return s;
        }
        return null;
    }
}

public sealed class BindObj : RObject
{
    sealed record Known(Env Env, Scope Scope);

    volatile Known variables = new(null, null);

    /// <summary>The variables, and the scope that tells where each is. Another thread may add some at any time.</summary>
    public (Env Env, Scope Scope) Variables
    {
        get => variables is var v ? (v.Env, v.Scope) : default;
        set => variables = new(value.Env, value.Scope);
    }
    public Env E => variables.Env;
    public Scope S => variables.Scope;

    /// <summary>Whether the code being compiled for it adds variables; until these are there, its thread holds the lock.</summary>
    public bool Extends;
    public readonly object Lock = new();
    public Value Self;
    public Code Home;
    public Proc Blk;
    public string File; // where it was made
    public int Line;

    public BindObj()
        : base(CBinding) { }
}

[CompiledCode(1)]
public sealed class RxLitSite
{
    public RRegexp R;

    /// <summary>The one of the same literal in code that ran step by step before this.</summary>
    internal RxLitSite Same;
}

[method: CompiledCode(1)]
public sealed class ConstSite(string name)
{
    public readonly string Name = name;

    /// <summary>For code from a string that can run again for other classes, else null.</summary>
    public CodeUse Use;
    public int Epoch = -1;
    public Value V;

    /// <summary>
    /// Used instead inside of class &lt;&lt; object and of a class that was copied, where the same code belongs to several classes.
    /// </summary>
    internal KnownConst InClass;

    /// <summary>For c::n, what it was for one c.</summary>
    internal KnownAt At;

    /// <summary>How often there was another c than the one before.</summary>
    internal int OtherModules;
}

/// <summary>Where code runs that was compiled from a string and is kept for the next time.</summary>
public sealed class CodeUse
{
    WeakReference<RClass>[] first;
    volatile bool inSeveral,
        isKnown; // the ConstSites have forgotten their values, too

    /// <summary>Its constants can mean different things, as in class &lt;&lt; object.</summary>
    public bool InSeveral => inSeveral;

    /// <summary>To be called before the code runs or its methods are defined.</summary>
    public void Note(Cref at)
    {
        if (isKnown)
            return;
        var known = first;
        if (known == null)
        {
            List<WeakReference<RClass>> all = [];
            for (var c = at; c != null; c = c.P)
                all.Add(new(c.C));
            if ((known = Interlocked.CompareExchange(ref first, [.. all], null)) == null)
                return;
        }
        int i = 0;
        for (; at != null && i < known.Length && known[i].TryGetTarget(out var c) && c == at.C; at = at.P)
            i++;
        if (at == null && i == known.Length)
            return;
        inSeveral = true; // before the epoch, as ConstSlow reads them the other way round
        Interlocked.Increment(ref RT.ConstEpoch); // the values that they remember now count for the first place only
        isKnown = true; // not earlier: another thread would go on and could still get such a value
    }
}

/// <summary>The value of a constant for code in one place.</summary>
sealed record KnownConst(Cref Cref, int Epoch, Value V);

/// <summary>The value of a constant of one module.</summary>
sealed record KnownAt(RClass Module, int Epoch, Value V);

public sealed partial class RubyError : Exception
{
    public RObject Exc;

    /// <summary>Another thread raised it in this one, so it says nothing about what this one was doing.</summary>
    internal bool FromOutside { get; set; }

    public RubyError(RObject e)
        : this(e, true) { }

    /// <param name="setCause">Whether $! becomes the cause.</param>
    internal RubyError(RObject e, bool setCause)
    {
        Exc = e;
        CallersCell = null; // of a call that has failed before the method took it
        if (setCause)
            SetCause(e);
        NoteRaise(e, this);
    }

    public override string Message => $"{Exc.Class.Name}: {ExcMsg(Exc)}";
}

public sealed class UnwObj : RBasic
{
    public object Tag;
    public Value V;
}

public sealed class Unwind : Exception
{
    public object Tag;
    public Value V;

    public Unwind(object t, Value v)
    {
        Tag = t;
        V = v;
    }
}

public static partial class RT
{
    public static RClass CBasic,
        CObject,
        CModule,
        CRefinement,
        CClass,
        CKernel,
        CComparable,
        CNumeric,
        CInteger,
        CFloat,
        CString,
        CSymbol,
        CArray,
        CHash,
        CRange,
        CNil,
        CTrue,
        CFalse,
        CProc,
        CFiber,
        CMath,
        CException,
        CStandardError,
        CArgumentError,
        CTypeError,
        CNameError,
        CNoMethodError,
        CZeroDiv,
        CIndexError,
        CKeyError,
        CRuntimeError,
        CFrozenError,
        CLocalJump,
        CFiberError,
        CRangeError,
        CStopIteration,
        CSystemStackError,
        CNotImpl,
        CFloatDomain,
        CScriptError,
        CUncaught,
        CEnumerable,
        CRegexp,
        CMatch,
        CBinding,
        CSyntaxError,
        CLoadError,
        CNoMem,
        CNoPat,
        CNoPatKey,
        CRegexpError;

    public static readonly RBasic NilO = new() { Frozen = true },
        TrueO = new() { Frozen = true },
        FalseO = new() { Frozen = true },
        FloatTag = new() { Frozen = true };
    public static Value Nil
    {
        [CompiledCode(1), MethodImpl(256)]
        get => new(NilO);
    }

    /// <summary>Goes up when a class or module gets another one among its ancestors. They change much more rarely than the methods.</summary>
    public static int AncestorsEpoch = 1;

    public static int MethodEpoch = 1,
        ConstEpoch = 1;
    public static bool BopRedef,
        Booted;

    [ThreadStatic]
    public static FiberObj CurFiber;
    public static RObject Main;
    /// <summary>$!, which every thread has its own of.</summary>
    [ThreadStatic]
    internal static RObject CurError;
    static readonly Dictionary<string, List<Site>> sites = new();

    /// <summary>Those that know a method. Only they have to forget something when ancestors change, which a large program does thousands of times while it starts.</summary>
    static readonly List<Site> filledSites = [];

    /// <summary>The same two for sites that belong to an object.</summary>
    static readonly Dictionary<string, OwnedSites> ownedSites = [];

    static readonly OwnedSites filledOwned = new();

    /// <summary>Forgets those whose object is gone. That is looked for when the list is twice as long as it was after the last time.</summary>
    sealed class OwnedSites
    {
        readonly List<WeakReference<Site>> all = [];
        int most = 16;

        public void Add(Site s)
        {
            if (all.Count >= most)
            {
                all.RemoveAll(static w => !w.TryGetTarget(out _));
                most = Math.Max(16, 2 * all.Count);
            }
            all.Add(new(s));
        }

        public void Reset(bool unfill)
        {
            foreach (var w in all)
                if (w.TryGetTarget(out var s))
                    RT.Reset(s, unfill);
            if (unfill)
                all.Clear();
        }
    }

    static void Reset(Site s, bool unfill)
    {
        (s.E, s.Many, s.At, s.Attributes, s.Moves) = (Entry.Invalid, false, AttributeAt.Never, 0, 0);
        if (unfill)
            s.Filled = false;
    }

    // ---- fast paths, inlined into emitted IL by the JIT
    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool Truthy(Value v) => v.O != NilO && v.O != FalseO;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value Bool(bool b) => new(b ? TrueO : FalseO);

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool BothFix(Value a, Value b) => a.O == null && b.O == null && !BopRedef;

    // these are for code that has just asked Refinements.PlainOperators, which also looks at BopRedef
    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool BothFixIn(Value a, Value b) => a.O == null && b.O == null;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool BothNumIn(Value a, Value b) =>
        a.O == FloatTag && (b.O == FloatTag || b.O == null) || a.O == null && b.O == FloatTag;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool IsArefIn(Value a, Value i) => a.O != null && a.O.Class == CArray && i.O == null;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool IsArrIn(Value a) => a.O != null && a.O.Class == CArray;

    [MethodImpl(256)]
    public static bool IsFix(Value a) => a.O == null && !BopRedef;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool BothNum(Value a, Value b) =>
        (a.O == FloatTag && (b.O == FloatTag || b.O == null) || a.O == null && b.O == FloatTag)
        && !BopRedef;

    [MethodImpl(256)]
    static double Dn(Value a) => a.O == null ? a.N : BitConverter.Int64BitsToDouble(a.N);

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value AddFix(Value a, Value b)
    {
        long r = a.N + b.N;
        if (((a.N ^ r) & (b.N ^ r)) < 0)
            return Big((BigInteger)a.N + b.N);
        return new(r);
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value SubFix(Value a, Value b)
    {
        long r = a.N - b.N;
        if (((a.N ^ b.N) & (a.N ^ r)) < 0)
            return Big((BigInteger)a.N - b.N);
        return new(r);
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value MulFix(Value a, Value b)
    {
        long h = Math.BigMul(a.N, b.N, out long l);
        if (h != (l >> 63))
            return Big((BigInteger)a.N * b.N);
        return new(l);
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value DivFix(Value a, Value b)
    {
        if ((ulong)(b.N + 1) <= 1)
            return DivSlow(a, b);
        long q = a.N / b.N;
        if ((a.N ^ b.N) < 0 && q * b.N != a.N)
            q--;
        return new(q);
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value ModFix(Value a, Value b)
    {
        if ((ulong)(b.N + 1) <= 1)
            return ModSlow(a, b);
        long r = a.N % b.N;
        if (r != 0 && (r ^ b.N) < 0)
            r += b.N;
        return new(r);
    }

    [MethodImpl(8)]
    internal static Value DivSlow(Value a, Value b) =>
        b.N == 0 ? throw Err(CZeroDiv, "divided by 0") : Big(-(BigInteger)a.N);

    [MethodImpl(8)]
    internal static Value ModSlow(Value a, Value b) =>
        b.N == 0 ? throw Err(CZeroDiv, "divided by 0") : new Value(0L);

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value AndFix(Value a, Value b) => new(a.N & b.N);

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value OrFix(Value a, Value b) => new(a.N | b.N);

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value XorFix(Value a, Value b) => new(a.N ^ b.N);

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value ShrFix(Value a, Value b) =>
        (ulong)b.N < 64 ? new(a.N >> (int)b.N) : Shift(a, -b.N);

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value ShlFix(Value a, Value b)
    {
        if ((ulong)b.N < 64)
        {
            long r = a.N << (int)b.N;
            if (r >> (int)b.N == a.N)
                return new(r);
        }
        return Shift(a, b.N);
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value AddFlo(Value a, Value b) => new(Dn(a) + Dn(b));

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value SubFlo(Value a, Value b) => new(Dn(a) - Dn(b));

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value MulFlo(Value a, Value b) => new(Dn(a) * Dn(b));

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value DivFlo(Value a, Value b) => new(Dn(a) / Dn(b));

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool LtFix(Value a, Value b) => a.N < b.N;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool LeFix(Value a, Value b) => a.N <= b.N;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool GtFix(Value a, Value b) => a.N > b.N;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool GeFix(Value a, Value b) => a.N >= b.N;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool EqFix(Value a, Value b) => a.N == b.N;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool NeFix(Value a, Value b) => a.N != b.N;

    // Ruby compares an Integer and a Float exactly. A large Integer is rounded when it becomes a double, but that never changes the order:
    // at most, two different numbers become equal. So only equal ones need another look.

    /// <summary>Up to here every Integer is a double, 2**53.</summary>
    const double Precise = 1L << 53;

    /// <summary>Compares numbers that are equal as doubles, of which the Integers have 64 bits.</summary>
    [MethodImpl(8)]
    static int CompareEqual(Value a, Value b) =>
        a.O == b.O ? 0 // both are Floats
        : a.O == null ? CompareExactly(a.N, b.D)
        : -CompareExactly(b.N, a.D);

    static int CompareExactly(long i, double d) => d >= 9223372036854775808.0 ? -1 : i.CompareTo((long)d);

    /// <summary>Compares two numbers of which at least one is a Float. Null if that is NaN.</summary>
    static int? CompareMixed(Value a, Value b)
    {
        if (a.IsFlo && !b.IsFlo)
            return -CompareMixed(b, a);
        double x = DD(a),
            y = DD(b);
        if (double.IsNaN(x) || double.IsNaN(y))
            return null;
        if (double.IsInfinity(y) && !a.IsFlo) // a very large Integer is infinite, too, as a double
            return y > 0 ? -1 : 1;
        return x != y || a.IsFlo ? x.CompareTo(y)
            : a.O == null ? CompareExactly(a.N, y)
            : BI(a).CompareTo(new BigInteger(y));
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool LtFlo(Value a, Value b)
    {
        double x = Dn(a),
            y = Dn(b);
        return x < y || x == y && Math.Abs(x) >= Precise && CompareEqual(a, b) < 0;
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool LeFlo(Value a, Value b)
    {
        double x = Dn(a),
            y = Dn(b);
        return x < y || x == y && (Math.Abs(x) < Precise || CompareEqual(a, b) <= 0);
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool GtFlo(Value a, Value b)
    {
        double x = Dn(a),
            y = Dn(b);
        return x > y || x == y && Math.Abs(x) >= Precise && CompareEqual(a, b) > 0;
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool GeFlo(Value a, Value b)
    {
        double x = Dn(a),
            y = Dn(b);
        return x > y || x == y && (Math.Abs(x) < Precise || CompareEqual(a, b) >= 0);
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool EqFlo(Value a, Value b)
    {
        double x = Dn(a);
        return x == Dn(b) && (Math.Abs(x) < Precise || CompareEqual(a, b) == 0);
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool NeFlo(Value a, Value b) => !EqFlo(a, b);

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool IsAref(Value a, Value i) =>
        a.O != null && a.O.Class == CArray && i.O == null && !BopRedef;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value ArefFix(Value a, Value i)
    {
        return Unsafe.As<RArray>(a.O).Get(i.N);
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static void AsetFix(Value a, Value i, Value v)
    {
        var r = Unsafe.As<RArray>(a.O);
        if (r.TrySetAtOnce(i.N, v))
            return;
        if (r.Frozen)
            Fz(r);
        r.Set(i.N, v);
    }

    [MethodImpl(256)]
    public static RClass ClassOf(Value v) => v.O == null ? CInteger : v.O.Class;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Code Look(Site s, Value r)
    {
        var e = s.E;
        var c = ClassOf(r);
        if (c == e.Cls)
            return e.T;
        return Poly(s, r, c, e);
    }

    /// <summary>Whether a method comes from a def that has become part of its caller.</summary>
    [MethodImpl(256)]
    public static bool Runs(Code m, object def) => m.Def == def;

    [MethodImpl(8)]
    static Code Poly(Site s, Value r, RClass c, Entry e)
    {
        if (s.Many)
            return FindOfMany(s, r, c) ?? Miss(s, r);
        for (e = e.Next; e != null; e = e.Next)
            if (e.Cls == c)
                return e.T;
        return Miss(s, r);
    }

    [ThreadStatic]
    static nint lim;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static unsafe void Chk()
    {
        byte b;
        // The first test is for the main thread, which then need not read a [ThreadStatic]
        if ((nuint)(mainTop - (nint)(&b)) >= mainSize && (nint)(&b) < lim)
            Deep();
        Poll();
    }

    /// <summary>What <see cref="Chk"/> does, for code that returns errors.</summary>
    /// <returns>Whether the stack is full. Then the error is on its way.</returns>
    [MethodImpl(256)]
    [CompiledCode]
    public static unsafe bool StackIsFull()
    {
        byte b;
        if ((nuint)(mainTop - (nint)(&b)) >= mainSize && (nint)(&b) < lim && !MayGoOn())
            return true;
        Poll();
        return false;
    }

    // The part of the main thread's stack that Ruby code may use for now. The size is all that changes, since other threads read this, too
    static nint mainTop;
    static nuint mainSize;

    // How much it may use at most
    static nuint mainMost;

    // Where the stack was full, as a distance from mainTop, or 0. See NoteFreeStack
    static nuint fullAt;

    /// <summary>So much of the main thread's stack needs no look at it: the smallest methods are not more than <see cref="MostFrames"/> there.</summary>
    const nuint FirstPart = 4 << 20;

    /// <summary>
    /// The most methods on the main thread's stack, those in C# included. There is room for ten times as many small ones, but the garbage collector looks at
    /// each whenever it runs, so that a recursion without end would take many seconds. Large methods need all of the room to get as deep as in CRuby.
    /// </summary>
    const int MostFrames = 100_000;

    // Set on threads that belong to the embedding program, whose stack size is unknown.
    [ThreadStatic]
    static bool measured;

    /// <summary>
    /// Whether the stack has room for more than the next call. After a SystemStackError the ensure blocks of all methods that it leaves run
    /// at the end of the full stack.
    /// </summary>
    internal static unsafe bool HasRoom()
    {
        const int needed = 128 << 10;
        byte b;
        var at = (nint)(&b);
        return (nuint)(mainTop - at) < mainMost ? (nuint)(mainTop - at) + needed < (fullAt != 0 ? fullAt : mainMost)
            : measured ? RuntimeHelpers.TryEnsureSufficientExecutionStack()
            : at - lim > needed;
    }

    static void Deep()
    {
        if (!MayGoOn())
            ThrowFailing(false);
    }

    /// <summary>At the limit. If this is the end of the stack, the error is on its way.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static unsafe bool MayGoOn()
    {
        byte b;
        // .NET knows how much is left, but asking is too slow for every call: ask again each 32 KB
        if (measured && RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            lim = (nint)(&b) - 32768;
            return true;
        }
        // no other stack is there
        if ((nuint)(mainTop - (nint)(&b)) < StackSize && MainMayGoOn((nuint)(mainTop - (nint)(&b))))
            return true;
        Fail(Err(CSystemStackError, "stack level too deep"));
        return false;
    }

    /// <summary>When a part of the main thread's stack is used up: whether there is another one.</summary>
    /// <param name="used">How much is in use.</param>
    static bool MainMayGoOn(nuint used)
    {
        // Each ensure on the way out can call a method that comes here again
        if (fullAt != 0 && CurError?.Class.Is(CSystemStackError) == true)
        {
            // It may use what was in use before, also if a collection has made the part smaller since
            UseMain(fullAt);
            if (used < fullAt)
                return true;
            fullAt = used;
            return false;
        }
        int frames = 0;
        if (used >= mainMost || (frames = CountFrames()) > MostFrames)
        {
            fullAt = used;
            UseMain(used);
            return false;
        }
        fullAt = 0;
        // To where there are as many as allowed, if they stay as large. Small ones can lie on top of large ones, so not much further at once.
        // Windows counts slowly, so not as often
        double more = 1.1 * (MostFrames - frames) * used / frames;
        UseMain(Math.Min(used + (nuint)Math.Clamp(more, 1 << 20, OperatingSystem.IsWindows() ? 32 << 20 : 4 << 20), mainMost));
        return true;
    }

    /// <summary>How many methods are on the main thread's stack, or some number above <see cref="MostFrames"/>.</summary>
    /// <remarks>
    /// Except on Windows, each has the address of the frame of its caller in its own frame, so this can go from one to the next, which takes a few nanoseconds.
    /// Asking .NET takes a microsecond for each and cannot stop early. That is left for where the way ends: on Windows, and in extensions compiled without frame pointers.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static unsafe int CountFrames()
    {
        nint here = 0;
        var from = (nint*)&here;
        // The first one is a little above. Other values there that look like it do not lead far
        for (int i = 1; i < 64; i++)
        {
            int frames = 0;
            var at = (nint)(from + i);
            while (frames <= MostFrames)
            {
                nint next = *(nint*)at;
                if (next >= mainTop && next - mainTop < 4096)
                    return Math.Max(frames, 1);
                if (next <= at || next >= mainTop || (next & 7) != 0)
                    break;
                at = next;
                frames++;
            }
            if (frames > MostFrames)
                return frames;
        }
        return new StackTrace(false).FrameCount;
    }

    static void UseMain(nuint size)
    {
        mainSize = size;
        if (size > FirstPart && Interlocked.Exchange(ref lowering, 1) == 0)
            _ = new LowerMain();
    }

    // Whether there is a LowerMain
    static int lowering;

    /// <summary>
    /// After a large part of the main thread's stack was in use, a recursion of small methods could get a million deep in it before anything counts them. That matters
    /// when the garbage collector runs. So its next run ends this object, and the methods are counted again if there is more than the first part.
    /// </summary>
    sealed class LowerMain
    {
        ~LowerMain()
        {
            // In this order, so that a UseMain at the same time makes another one if its size is the one that stays
            Interlocked.Exchange(ref lowering, 0);
            mainSize = Math.Min(FirstPart, mainMost);
        }
    }

    /// <summary>
    /// A rescue, an ensure or a block of at_exit begins, which can call methods while a SystemStackError is $!. They may use more of the stack if a good part
    /// of what was full has become free. But a part that was made large for deeper methods gets small again.
    /// </summary>
    internal static unsafe void NoteFreeStack()
    {
        byte b;
        var used = (nuint)(mainTop - (nint)(&b));
        // on another thread it is more than this one has
        if (used < mainMost && (fullAt != 0 ? used < fullAt / 4 * 3 : mainSize > used + 2 * FirstPart))
        {
            fullAt = 0;
            UseMain(Math.Min(used + FirstPart, mainMost));
        }
    }

    /// <summary>Must run before Ruby code on a thread that was not started by Boule. Cheap when repeated.</summary>
    internal static void EnterFromHost()
    {
        if (lim != 0)
            return;
        Threads = true;
        measured = true;
        lim = nint.MaxValue;
    }

    public static unsafe void SetStack(long size)
    {
        byte b;
        lim = (nint)(&b) - (nint)(size - (size >> 3) - 65536);
        StackWalk.BeginAt((nint)(&b));
        HostCall.StartInRuby();
    }

    /// <summary>
    /// SetStack for the thread that runs the program. It must live as long as the process: once a thread has ended, another one can
    /// get the same addresses, and Chk would not see how deep that one is.
    /// </summary>
    public static unsafe void SetMainStack(long size)
    {
        SetStack(size);
        byte b;
        mainTop = (nint)(&b);
        mainMost = (nuint)(mainTop - lim);
        lim = mainTop; // mainSize says it
        UseMain(Math.Min(FirstPart, mainMost));
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value IvGet(IvSite s, Value self)
    {
        var o = self.O;
        var at = s.LastRead;
        if (o != null && o.Content == at.Shape)
            return Unsafe.As<RObject>(o).Slot(at.Index).Get();
        return IvSlow(s, self);
    }

    [MethodImpl(8)]
    internal static Value IvSlow(IvSite s, Value self)
    {
        if (self.O is not RObject o)
            return SideVariable(self, s.Name);
        var shape = o.Shape;
        int i = shape.Find(s.Number);
        if (i < 0)
            return Nil;
        if (s.Remembers())
            s.LastRead = shape.Reading(i);
        return o.Slot(i).Get();
    }

    /// <summary>The instance variables of what is not an RObject. Lock the dictionary to use it.</summary>
    internal static readonly ConditionalWeakTable<RBasic, Dictionary<string, Value>> side = new();

    /// <summary>Whether any Hash ever had an instance variable. Calls with **hash need not look for them until then.</summary>
    internal static bool HashVariables;

    internal static void CopySide(RBasic from, RBasic to)
    {
        if (!side.TryGetValue(from, out var vars))
            return;
        var copy = side.GetOrCreateValue(to); // no other thread knows it yet
        lock (vars)
            foreach (var (n, x) in vars)
                copy[n] = x;
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static void IvSet(IvSite s, Value self, Value v)
    {
        var o = self.O;
        var at = s.LastWrite;
        if (o != null && o.Content == at.From && !o.Frozen)
        {
            var r = Unsafe.As<RObject>(o);
            if (at.To == at.From || r.Reshape(at.From, at.To))
            {
                r.Slot(at.Index).Set(v);
                return;
            }
        }
        IvSetSlow(s, self, v);
    }

    /// <summary>
    /// Other threads may run Ruby code. Until then an object gets new instance variables without an atomic operation, which would take
    /// longer than the rest of the work. Set it before anything can start such a thread; it stays set.
    /// </summary>
    internal static bool Threads;

    [MethodImpl(8)]
    static void IvSetSlow(IvSite s, Value self, Value v)
    {
        if (self.O == null || IsFrozen(self.O))
            throw FrozenErr(self);
        if (self.O is not RObject o)
        {
            HashVariables |= self.O is RHash;
            var all = side.GetOrCreateValue(self.O);
            lock (all)
                all[s.Name] = v;
            return;
        }
        var shape = o.Shape;
        if (shape.Find(s.Number) is >= 0 and var i)
        {
            if (s.Remembers())
                s.LastWrite = shape.Writing(s.Name, s.Number);
            o.Slot(i).Set(v);
            return;
        }
        IvSite.Writing at;
        do
            at = o.Shape.Writing(s.Name, s.Number);
        while (at.To != at.From && !o.Reshape(at.From, at.To));
        if (s.Remembers())
            s.LastWrite = at;
        o.Slot(at.Index).Set(v);
    }

    /// <summary>A captured local. The compiler keeps them in fields of this type.</summary>
    [MethodImpl(256)]
    [CompiledCode(5)]
    public static Value GetSlot(ref Slot slot) => slot.Get();

    [MethodImpl(256)]
    [CompiledCode(5)]
    public static void SetSlot(ref Slot slot, Value v) => slot.Set(v);

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool IsArr(Value a) => a.O != null && a.O.Class == CArray && !BopRedef;

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value ArrPush(Value a, Value v)
    {
        var r = Unsafe.As<RArray>(a.O);
        if (r.Frozen)
            Fz(r);
        r.Push(v);
        return a;
    }

    /// <summary>The code around a block, also if the block has become a method.</summary>
    internal static Code Lexical(Code home) => home is ProcMethod m ? m.Written : home;

    public static void SetVis(Code h, string n)
    {
        h = Lexical(h);
        h.VisGiven = true;
        h.ModFunc = n == "module_function";
        h.DefVis =
            n == "private" ? Vis.Private
            : n == "protected" ? Vis.Protected
            : Vis.Public;
    }

    /// <summary>
    /// After a bare private or the like in a method. It is for the code around the method, as if it were written there.
    /// </summary>
    /// <param name="place">Where the call is: 0 in a method, 1 in a block in a method, 2 outside of methods.</param>
    [CompiledCode(16)]
    public static Value VisibilityAround(Value result, Value self, string by, Code from, int place)
    {
        // a class can have its own, which need not call Ruby's with super
        if ((self.O as RClass ?? CObject) is var c && c.VisibilityCalled != by)
            return result;
        c.VisibilityCalled = null;
        var around = place == 2 || Lexical(from).IsBody ? from : Lexical(from).Body; // a block that runs as the body of a class has its own
        if (around == null)
            return result;
        if (place == 0)
            Warn($"calling {by} without arguments inside a method may not have the intended effect");
        SetVis(around, by);
        return result;
    }

    /// <summary>After send(name) outside of methods, which can be a bare private or the like.</summary>
    [CompiledCode(21)]
    public static Value VisibilityBySend(Value result, Value self, Value name, Code from) =>
        name.O is RSymbol or RString && Str(name) is var by && by is "private" or "protected" or "public" or "module_function"
        && (self.O is RClass || self.O == Main)
            ? VisibilityAround(result, self, by, from, 2)
            : result;

    /// <summary>The code with the call that is about to begin, and where that is, "file:line". For methods that ask for it.</summary>
    [ThreadStatic]
    static (Code From, string Place) call;

    [CompiledCode(21)]
    public static void CallFrom(Code from, string place) => call = (from, place);

    [CompiledCode(21)]
    public static Value CallDone(Value result)
    {
        call = default;
        return result;
    }

    /// <summary>What CallFrom noted, once. Null for a call that the compiler did not recognise, such as one through send.</summary>
    static Code TakeCall(out string place)
    {
        (var from, place) = call;
        call = default;
        place ??= Backtrace.Here() is { } at ? $"{at.File}:{at.Line}" : null;
        return from;
    }

    [CompiledCode(1)]
    public static Value ArrAt(RArray a, int i) => a.Get(i);

    [CompiledCode(1)]
    public static Value ArrMid(RArray a, int from, int post) =>
        a.Slice(Place.Count(from, Math.Max(0, a.Count - post - from))) ?? new RArray();

    [CompiledCode(1)]
    public static Value ArrPost(RArray a, int lefts, int k, int post) =>
        ArrAt(a, Math.Max(a.Count - post, lefts) + k);

    /// <param name="around">What surrounds the call, if that is known.</param>
    /// <param name="via">The method that was called, as backtraces show it.</param>
    internal static Value EvalIn(Value self, RClass c, Value[] a, Refinements active = null, BindObj around = null, string via = null)
    {
        if (a.Length is 0 or > 3)
            throw ArgErr(a.Length, "1..3");
        if (around != null)
        {
            var own = Lexical(around.Home).Clone();
            (own.DefTarget, own.Single, own.IsBody) = (c, c == null ? new(self) : null, true);
            (own.VisGiven, own.DefVis, own.ModFunc, own.Body) = (false, Vis.Public, false, own); // the last for a bare private
            if (c != null)
                (own.Cref, own.Owner) = (new Cref(c, own.Cref), c);
            else if (self.O is null or RSymbol or RBig || self.O == FloatTag || self.O is RString { Frozen: true } text && interned.Has(text))
                own.Cref = new Cref(ClassOf(self), own.Cref) { OnlyConstants = true };
            else
            {
                own.Cref = new Cref(ClassOf(self).Real(), own.Cref) { OnlyConstants = true, Unlisted = true };
                var single = SingToEval(self);
                own.Cref = new Cref(single, own.Cref) { OnlyConstants = !single.IsSing }; // nil, true and false have a class of their own
            }
            var inside = MkBind(around.E, around.S, self, own, around.Blk, around.File, around.Line);
            return EvalB(SourceOf(a[0]), inside, FileOf(a, 1) ?? NameOf(around), LineOf(a, 2), via);
        }
        var h = new BodyCode { Cref = c == null ? null : new Cref(c, null), DefTarget = c };
        if (c == null)
            (h.IsBody, h.Single) = (true, new(self));
        var source = SourceOf(a[0]);
        var k = Host.CompileString(
            source.Sp.ToArray(),
            source.Enc.Name,
            FileOf(a, 1) ?? EvalName(),
            LineOf(a, 2),
            active != null
        );
        if (Traces(TraceEvents.script_compiled))
            Trace(TraceEvents.script_compiled, self, EvaluatorOf(via), FileOf(a, 1) ?? EvalName(), LineOf(a, 2), script: source);
        k.Refs = active;
        k.Cref = h.Cref;
        (k.DefTarget, k.IsBody, k.Single) = (h.DefTarget, h.IsBody, h.Single);
        k.Owner = c;
        return k.Call0(self, null);
    }

    static string FileOf(Value[] a, int at) => a.Length > at ? ToStr(a[at]).ToString() : null;

    static int LineOf(Value[] a, int at) => a.Length > at ? (int)ToLong(a[at]) : 1;

    static RString SourceOf(Value code)
    {
        var source = ToStr(code);
        return source.Enc.AsciiCompatible
            ? source
            : throw Err(CArgumentError, "invalid source encoding");
    }

    /// <summary>What a string of code is called if the program does not say.</summary>
    static string EvalName() => Backtrace.Here() is { } at ? $"(eval at {at.File}:{at.Line})" : "(eval)";

    static string NameOf(BindObj at) => $"(eval at {at.File}:{at.Line})";

    [CompiledCode]
    public static BindObj MkBind(Env e, Scope s, Value self, Code home, Proc blk, string file, int line) =>
        new()
        {
            Variables = (e, s.Read(e)),
            Self = self,
            Home = home,
            Blk = blk,
            File = PackedGems.Locate(file),
            Line = line,
        };

    /// <summary>What a string of code can know about the place of the call that runs it, except for the variables: constants, where def and @@a belong, the block.</summary>
    [CompiledCode]
    public static BindObj PlaceForEval(Value self, Code home, Proc blk, string file, int line, string label, int blocks) =>
        MkBind(null, new Scope { Rebuilt = true, Label = MethodPlaces.Shown(label, home.GetType().Assembly), Blocks = blocks }, self, home, blk, file, line);

    /// <summary>One without variables, for a call that the compiler did not recognise, such as method(:binding).call.</summary>
    static BindObj MkBind(Value self, Refinements active = null)
    {
        var home = new BodyCode { Refs = active };
        var at = Backtrace.Here() ?? default;
        return MkBind(null, new Scope { Rebuilt = true }, self, home, null, at.File ?? "(eval)", at.Line);
    }

    /// <summary>
    /// For Proc#binding. A block keeps only the variables that some block uses, unless its file asks for this. Which those are is read
    /// from the classes of the block and its Env, so that blocks have nothing to carry for it.
    /// </summary>
    static BindObj BindingOf(Proc p)
    {
        if (p is CodeProc { FromMethod: true } of)
            return MkBind(null, new Scope { Rebuilt = true }, of.Recv, new BodyCode(), null, SignatureOf(p)?.File ?? "(eval)", SignatureOf(p)?.Line ?? 0);
        if (p is CodeProc || SignatureOf(p) is not { } at)
            throw Err(CArgumentError, "Can't create Binding from C level Proc");
        if (p.KnownShareable)
            throw Err(CArgumentError, "Can't create Binding from isolated Proc");
        p.Asked();
        if (p.Around is var (variables, scope))
            return MkBind(variables, scope, p.Self, p.Home, p.OuterBlk, at.File, at.Line);
        var env = (Env)p.GetType().GetField("e")?.GetValue(p);
        return MkBind(env, ScopeOf(env) ?? new Scope { Rebuilt = true }, p.Self, p.Home, p.OuterBlk, at.File, at.Line);
    }

    /// <summary>Those of Env classes that were made for somebody to ask for a Binding. They know more than the classes: whether it is a method, for a return.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Scope> scopes = new();

    internal static void Knows(Type env, Scope scope) => scopes[env] = scope;

    static Scope ScopeOf(Env env)
    {
        if (env == null)
            return null;
        if (env is StepEnv { Scope: { } known } || scopes.TryGetValue(env.GetType(), out known))
            return known;
        var type = env.GetType();
        var scope = new Scope { Rebuilt = true, Env = type, EnvP = type.GetField("p") };
        scope.P = ScopeOf((Env)scope.EnvP?.GetValue(env));
        scope.Block = scope.P != null;
        foreach (var field in type.GetFields())
            if (field.Name.StartsWith("v_"))
                scope.F[field.Name[2..]] = field;
        scope.Names = [.. scope.F.Keys.Where(name => name[0] != '*')];
        return scope;
    }

    /// <summary>The binding that the code of an eval extends, if it does. This thread runs it next, and Extend comes first in it.</summary>
    [ThreadStatic]
    static BindObj extended;

    /// <summary>Adds the variables of a scope inside a binding to it.</summary>
    /// <param name="b">Null for `extended`.</param>
    public static void Extend(BindObj b, Env e, Scope s)
    {
        if (b == null)
            (b, extended) = (extended, null);
        b.Variables = (e, s);
        Monitor.Exit(b.Lock); // see EvalB
    }

    /// <summary>Set once at startup by whoever embeds the runtime.</summary>
    public static ICompilerHost Host;

    public static List<Scope> Chain(Scope s)
    {
        var l = new List<Scope>();
        for (var q = s; q != null; q = q.Block ? q.P : null)
            if (!q.Shares)
                l.Add(q);
        l.Reverse();
        return l;
    }

    static Value EvalB(RString source, BindObj b, string file, int line, string via, bool keep = false)
    {
        var code = CompileEval(source, b, file, line, via, keep, out var literal);
        return code != null ? code.Call0(b.Self, null) : literal;
    }

    /// <returns>The code to run with the self of the binding, or null if there is nothing left to run: the string is just a literal, or the methods in it are defined already.</returns>
    static Proc CompileEval(RString source, BindObj b, string file, int line, string via, bool keep, out Value literal)
    {
        if (!keep)
        {
            var code = Host.CompileEval(source.Sp.ToArray(), source.Enc.Name, file, line, b, via, false, out literal);
            TraceScript(code);
            return code;
        }
        // From here until the new variables are there, no other thread can add any. The code itself runs without the lock
        Monitor.Enter(b.Lock);
        Proc p = null;
        bool extends = false;
        try
        {
            p = Host.CompileEval(source.Sp.ToArray(), source.Enc.Name, file, line, b, via, true, out literal);
        }
        finally
        {
            extends = p != null && b.Extends;
            if (!extends) // otherwise Extend does it, first of all
                Monitor.Exit(b.Lock);
        }
        try
        {
            TraceScript(p);
        }
        catch when (extends)
        {
            Monitor.Exit(b.Lock);
            throw;
        }
        extended = extends ? b : null; // not before, as a TracePoint can use eval, too
        return p;

        void TraceScript(Proc code)
        {
            if (Traces(TraceEvents.script_compiled))
                Trace(TraceEvents.script_compiled, b.Self, EvaluatorOf(via), file, line, script: source);
        }
    }

    /// <summary>
    /// Runs eval and its relatives. The result may be a jump on its way out, for the method that contains the call. A binding
    /// made elsewhere belongs to a method that is further up the stack, with callers in between that expect no jump.
    /// </summary>
    [CompiledCode]
    public static Value EvalHere(Value[] a, BindObj b, string how)
    {
        if (how == TopLevel)
        {
            if (PackedGems.Locate(b.File) != Backtrace.MainFile) // another entry of the program, which this one requires
                return Nil;
            var top = (BindObj)CObject.K["TOPLEVEL_BINDING"].O;
            (top.Variables, top.Home, top.File, top.Line) = (b.Variables, b.Home, b.File, b.Line);
            return Nil;
        }
        if (how == "Kernel.eval")
            return Evaluate(a, OfKernel(b), "eval", how);
        return OwnEval(b.Self, how) is { } m ? m.CallN(b.Self, null, a) : Evaluate(a, b, how);
    }

    /// <summary>The same in a Fiber, which the code can suspend.</summary>
    [CompiledCode]
    public static async Task<Value> EvalHereAsync(Value[] a, BindObj b, string how)
    {
        if (how is not ("eval" or "Kernel.eval"))
            return EvalHere(a, b, how);
        if (how == "Kernel.eval")
            return await EvaluateAsync(a, OfKernel(b), how);
        return OwnEval(b.Self, how) is { } m ? await m.ACallN(b.Self, null, a) : await EvaluateAsync(a, b);
    }

    /// <summary>For Kernel.eval, the only one that asks for its receiver.</summary>
    static BindObj OfKernel(BindObj b) => new() { Variables = b.Variables, Self = CKernel, Home = b.Home, Blk = b.Blk, File = b.File, Line = b.Line };

    /// <summary>The method that the program has with the name of eval or the like.</summary>
    static Code OwnEval(Value self, string how) =>
        ClassOf(self).Find(how) is { } m && !IsFirst(m, CKernel) && !IsFirst(m, Sing(CKernel)) ? m : null;

    /// <summary>object.send(:binding)</summary>
    [CompiledCode]
    public static Value BindingThrough(Value receiver, BindObj b) =>
        ClassOf(receiver).Find("binding") is { } own && (IsFirst(own, CKernel) || IsFirst(own, Sing(CKernel))) ? b : Send(receiver, "__send__", RSymbol.Get("binding"));

    /// <summary>The name of the call that the compiler adds to a main program that mentions TOPLEVEL_BINDING.</summary>
    const string TopLevel = "*toplevel";

    /// <summary>Whether it is the name of a method that takes a string of code, unless the program has its own.</summary>
    public static bool RunsCode(string name) => name is "eval" or "instance_eval" or "class_eval" or "module_eval";

    /// <summary>For the first argument of send: the name, if it is one of those, else null.</summary>
    [CompiledCode]
    public static string SentEval(Value name) =>
        name.O is RSymbol symbol ? symbol.RunsCode ? symbol.Name : null
        : name.O is RString text && text.Sp.Length is >= 4 and <= 13 && text.ToString() is var s && RunsCode(s) ? s
        : null;

    [CompiledCode]
    public static string SentEvalIn(Value[] arguments) => arguments.Length > 0 ? SentEval(arguments[0]) : null;

    static bool TakesCode(Code m) => m is InstanceEval or Scoped { RunsCode: true };

    /// <summary>What method(:eval) gives. It runs the code as if it was called in the place of b.</summary>
    [CompiledCode]
    public static Value MethodToEval(Value receiver, BindObj b)
    {
        var found = Send(receiver, "method", RSymbol.Get("eval"));
        if (found.O is not MethodObj { Wrapped: null, Code: var m } method || !TakesCode(m))
            return found;
        var here = new Scoped(0, -1, (_, s, _, a) => Un(EvalWith(m, s, a, b)))
        {
            Name = m.Name,
            Owner = m.Owner,
            V = m.V,
            Alias = m.Alias,
            CopiedFrom = m.CopiedFrom,
            Arity = m.Arity,
        };
        here.SameAs(m);
        return new MethodObj(method.Class, here, method.From, method.Receiver);
    }

    /// <summary>Whether receiver.instance_eval and the like are Ruby's own, and not methods of the program.</summary>
    /// <param name="through">send and the like, or null</param>
    [CompiledCode]
    public static bool IsEvalOn(Value receiver, string name, string through)
    {
        var c = ClassOf(receiver);
        if (through != null && c.Find(through)?.Owner is var sender && sender != CKernel && sender != CBasic)
            return false;
        var m = c.Find(name);
        return TakesCode(m) && (m.V == Vis.Public || through != "public_send");
    }

    /// <summary>Such a call without a block, so with a string of code.</summary>
    /// <param name="a">With the name, if it goes through send.</param>
    [CompiledCode]
    public static Value EvalOn(Value receiver, string name, string through, Value[] a, BindObj b)
    {
        var method = ClassOf(receiver).Find(name);
        return through == "public_send" ? EvalByPublicSend(method, receiver, a[1..], b) : EvalWith(method, receiver, through != null ? a[1..] : a, b);
    }

    /// <summary>The only one of these that is in backtraces.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static Value EvalByPublicSend(Code method, Value receiver, Value[] a, BindObj b)
    {
        var result = EvalWith(method, receiver, a, b);
        return result;
    }

    /// <param name="b">Made for this call, or for method(:eval).</param>
    static Value EvalWith(Code method, Value receiver, Value[] a, BindObj b)
    {
        if (method.Name == "eval")
            return Evaluate(a, MkBind(b.E, b.S, receiver, b.Home, b.Blk, b.File, b.Line), "eval");
        return method is InstanceEval
            ? EvalIn(receiver, receiver.O is RClass ? Sing(receiver) : null, a, b.Home.Refs, b, "BasicObject#instance_eval")
            : EvalIn(receiver, (RClass)receiver.O, a, b.Home.Refs, b, "Module#" + method.Name);
    }

    /// <summary>The methods of Kernel, when the compiler did not recognise the call and their variables are not known.</summary>
    static void DefineEval()
    {
        foreach (var (name, min, max) in new[] { ("eval", 1, 4), ("binding", 0, 0), ("local_variables", 0, 0) })
            DefOwn(CKernel, name, new Scoped(min, max, (active, s, b, a) => Un(Evaluate(a, MkBind(s, active), name))) { RunsCode = name == "eval" });
        // nobody but the compiler knows the block of the caller, so this is only there to be found
        D0(CKernel, "block_given?", s => throw Err(CNotImpl, "block_given? only works when it is called by its own name"));
    }

    static Value Evaluate(Value[] a, BindObj b, string how, string via = "Kernel#eval")
    {
        if (Prepare(a, ref b, how, via, out var answer) is not { } prepared)
            return answer;
        try
        {
            return prepared.Result(prepared.Code != null ? prepared.Code.Call0(b.Self, null) : answer);
        }
        finally
        {
            prepared.Leave();
        }
    }

    /// <summary>eval in a Fiber, which the code can suspend.</summary>
    static async Task<Value> EvaluateAsync(Value[] a, BindObj b, string via = "Kernel#eval")
    {
        var prepared = Prepare(a, ref b, "eval", via, out var answer);
        try
        {
            return prepared.Result(prepared.Code != null ? await prepared.Code.ACall0(b.Self, null) : answer);
        }
        finally
        {
            prepared.Leave();
        }
    }

    /// <summary>A string that eval is to run.</summary>
    /// <param name="Code">Null if it is just a literal.</param>
    /// <param name="Elsewhere">It has got a binding.</param>
    sealed record Evaluation(Proc Code, bool Elsewhere, Code Around, bool VisGiven, Vis DefVis, bool ModFunc)
    {
        public Value Result(Value v) => Elsewhere ? Un(v) : v;

        public void Leave()
        {
            if (!Elsewhere) // a bare private in the string ends with it; with a binding it does not
                (Around.VisGiven, Around.DefVis, Around.ModFunc) = (VisGiven, DefVis, ModFunc);
        }
    }

    /// <returns>Null for binding and local_variables, which only have an answer.</returns>
    /// <param name="b">Becomes the binding that eval was given.</param>
    static Evaluation Prepare(Value[] a, ref BindObj b, string how, string via, out Value answer)
    {
        answer = default;
        var (least, most) = how == "eval" ? (1, 4) : (0, 0);
        if (a.Length < least || a.Length > most)
            throw ArgErr(a.Length, most == 0 ? 0 : "1..4");
        if (how == "binding")
        {
            answer = b;
            return null;
        }
        if (how == "local_variables")
        {
            var binding = b;
            answer = new RArray(
                Chain(b.S)
                    .AsEnumerable()
                    .Reverse()
                    .SelectMany(q => q.Names.Where(n => !q.IsImplicit(n) && !Isolation.Hides(binding, q, n)))
                    .Distinct()
                    .Select(n => (Value)RSymbol.Get(n))
                    .ToArray()
            );
            return null;
        }
        var source = SourceOf(a[0]);
        var name = NameOf(b);
        bool elsewhere = false;
        if (a.Length > 1 && !a[1].IsNil)
            (b, elsewhere) = (
                a[1].O as BindObj
                    ?? throw Err(CTypeError, $"wrong argument type {ClassOf(a[1]).Real().Label} (expected binding)"),
                true
            );
        else if (source.Sp.IndexOf("using"u8) >= 0) // it lasts until the end of the string; with a binding, longer
            b.Home = b.Home.Clone();
        var around = Lexical(b.Home);
        var (given, visibility, functions) = (around.VisGiven, around.DefVis, around.ModFunc);
        var code = CompileEval(source, b, FileOf(a, 2) ?? name, LineOf(a, 3), via, elsewhere, out answer);
        return new(code, elsewhere, around, given, visibility, functions);
    }

    /// <param name="implicitly">it and _1 as well</param>
    public static (Env, FieldInfo) BLocal(BindObj b, string n, bool implicitly = false)
    {
        if (n.StartsWith('*'))
            return default; // see Compiler.ArgumentName
        var (e, s) = b.Variables;
        if (s.Env == null)
            s = s.NextEnv();
        while (s != null)
        {
            if (s.F.TryGetValue(n, out var f) && (implicitly || !s.IsImplicit(n)))
                return e is { Cut: true } && Isolation.Hides(e, n) ? default : (e, f);
            var nx = s.NextEnv();
            if (nx == null)
                break;
            e = (Env)s.EnvP.GetValue(e);
            s = nx;
        }
        return default;
    }

    /// <summary>Why the value did not match a pattern, for the message of the error.</summary>
    sealed class PatMismatch(string message, Value a, Value b) : RBasic
    {
        public readonly string Message = message;
        public readonly Value A = a,
            B = b;
    }

    /// <param name="message">May contain {0} and {1} for a and b.</param>
    [CompiledCode(2)]
    public static Value PatMiss(string message, Value a, Value b) => new PatMismatch(message, a, b);

    /// <summary>Nothing matched.</summary>
    /// <param name="why">From PatMiss, or nil if there were several patterns.</param>
    [CompiledCode(2)]
    public static void NoPatWhy(Value v, Value why)
    {
        if (why.O is not PatMismatch miss)
            throw Err(CNoPat, v.IsNil ? CNoPat.Label : ToS(v)); // as in CRuby, only the message for a single pattern shows it like inspect
        string message = miss.Message;
        if (message.Contains("{size}"))
            message = miss.B.O is RArray given
                ? message.Replace("{size}", given.Count.ToString())
                : "{0} does not respond to #deconstruct";
        bool key = message.StartsWith("key not found");
        var e = MkExc(
            key ? CNoPatKey : CNoPat,
            Inspect(v) + ": "
                + string.Format(
                    message,
                    message.Contains("{0}") ? Inspect(miss.A) : "",
                    message.Contains("{1}") ? Inspect(miss.B) : ""
                )
        );
        if (key)
        {
            IvPut(e, "@__matchee", miss.A);
            IvPut(e, "@__key", miss.B);
        }
        throw new RubyError(e);
    }

    [CompiledCode(1)]
    public static RArray PatArr(Value v, int n, bool rest)
    {
        return DeconstructNow(v)?.Settled is { } a && PatFits(a, n, rest) ? a : null;
    }

    static RArray DeconstructNow(Value v)
    {
        if (v.O is RArray a && a.Class == CArray)
            return a;
        if (!AnswersTo(v, "deconstruct"))
            return null;
        return Send(v, "deconstruct").O as RArray ?? throw Err(CTypeError, "deconstruct must return Array");
    }

    /// <summary>The elements of the subject of a case for array patterns, or null if it has none.</summary>
    /// <param name="kept">nil at first; keeps the answer for the next pattern.</param>
    [CompiledCode(2)]
    public static RArray Deconstruct(Value v, ref Value kept, Refinements active)
    {
        if (kept.O is RArray known)
            return known;
        if (kept.O == FalseO)
            return null;
        var a = active != null ? PatArrIn(v, 0, true, active) : DeconstructNow(v)?.Settled;
        kept = a ?? (Value)false;
        return a;
    }

    /// <summary>Whether an array pattern for n elements, or n and more, can match.</summary>
    [CompiledCode(2)]
    public static bool PatFits(RArray a, int n, bool more) => a != null && (more ? a.Count >= n : a.Count == n);

    /// <summary>What respond_to?(name) returns, where the method itself is not asked unless the class has its own.</summary>
    static bool AnswersTo(Value v, string name) =>
        OwnRespondTo(v) is { } own
            ? Truthy(own.CallN(v, null, [RSymbol.Get(name)]))
            : ClassOf(v).Find(name) is { } m
                ? m.V == Vis.Public
                : ClassOf(v).Find("respond_to_missing?") is { } missing
                    && !IsFirst(missing, CKernel)
                    && Truthy(missing.Traced().CallN(v, null, [RSymbol.Get(name), false]));

    /// <summary>
    /// Whether an object has a method, also a private one. Works for a BasicObject. For methods that CRuby calls only if there is one.
    /// </summary>
    static bool Answers(Value v, string name)
    {
        var own = OwnRespondTo(v);
        if (own != null && !Truthy(own.CallN(v, null, own.Arity == 1 ? [RSymbol.Get(name)] : [RSymbol.Get(name), true])))
            return false;
        var c = ClassOf(v);
        return c.Find(name) != null
            || c.Find("respond_to_missing?") is { } missing
                && !IsFirst(missing, CKernel)
                && Truthy(missing.Traced().CallN(v, null, [RSymbol.Get(name), true]))
            || own != null && c.Find("method_missing") is { } any && !IsFirst(any, CBasic);
    }

    /// <summary>The respond_to? of a class or object that replaces the one of Kernel, otherwise null.</summary>
    static Code OwnRespondTo(Value v) =>
        ClassOf(v).Find("respond_to?") is { } m && !IsFirst(m, CKernel) ? m.Traced() : null;

    /// <summary>Whether an implicit conversion may call to_ary or to_a, as far as an object's own respond_to? says. Null if it has none.</summary>
    internal static bool? AllowsConversion(Value v, string name) =>
        v.O is RObject && OwnRespondTo(v) is { } own
            ? AskRespondTo(own, v, name)
            : null;

    /// <summary>What an object's own respond_to? says about a method that may be private.</summary>
    static bool AskRespondTo(Code own, Value v, string name)
    {
        if (own.Arity != 1)
            return Truthy(own.CallN(v, null, [RSymbol.Get(name), true]));
        if (!Verbose.IsNil && Truthy(Send(CObject.K["Warning"], "[]", RSymbol.Get("deprecated"))))
        {
            bool single = own.Owner.IsSing;
            WarnAs(
                "deprecated",
                $"{(single ? Str(Send(v, "to_s")) : own.Owner.Label)}{(single ? '.' : '#')}respond_to?(:{name}) uses the deprecated method signature, "
                    + "which takes one parameter"
            );
            if (SignatureOf(own) is { } at)
                SendWarning($"{at.File}:{at.Line}: warning: respond_to? is defined here\n");
        }
        return Truthy(own.CallN(v, null, [RSymbol.Get(name)]));
    }

    [CompiledCode(1)]
    public static Value PatHash(Value v, Value[] keys, bool rest)
    {
        if (v.O is RHash plain && plain.Class == CHash)
            return v;
        if (!AnswersTo(v, "deconstruct_keys"))
            return Nil;
        var h = Send(v, "deconstruct_keys", rest ? Nil : new RArray(keys));
        return h.O is RHash ? h : throw Err(CTypeError, "deconstruct_keys must return Hash");
    }

    [CompiledCode(1)]
    public static bool PatKey(Value h, string k, out Value v)
    {
        var key = RSymbol.Get(k);
        if (h.O.Class == CHash)
            return ((RHash)h.O).Try(key, out v);
        bool found = Truthy(Send(h, "key?", key));
        v = found ? Send(h, "[]", key) : Nil;
        return found;
    }

    [CompiledCode(1)]
    public static Value PatRest(Value h, Value[] ks)
    {
        var o = new RHash { Class = h.O.Class.Real() };
        foreach (var (k, v) in ((RHash)h.O).Items())
            if (!ks.Any(x => x.O == k.O))
                o.Set(k, v);
        return o;
    }

    [CompiledCode(1)]
    public static bool PatOnly(Value h, int n) => ((RHash)h.O).Count == n;

    [CompiledCode(1)]
    public static Value ConstTry(Value c, string n)
    {
        return TryConstAt(ModuleOf(c), n, out var v, out _) ? v : Nil;
    }

    [CompiledCode(1)]
    public static void KillP(Proc p) => p.Dead = true;

    [CompiledCode(1)]
    public static void KillE(Env e) => e.Dead = true;

    [CompiledCode(1)]
    public static byte[] LatB(string s) => Encoding.Latin1.GetBytes(s);

    [CompiledCode(1)]
    public static RString LatS(string s) => new(LatB(s));

    // ---- slow paths
    [MethodImpl(8)]
    static Code Miss(Site s, Value r, Refinements active = null, Code caller = null)
    {
        var c = ClassOf(r);
        int epoch = MethodEpoch;
        var t = s.Core ? CoreMethod(r, s.Name) : null;
        t ??= Resolve(r, s.Name, s.Fcall, s.Vcall, active, true); // LookFromSlow has seen to protected methods, for all callers with a self
        if (t is NoSuchMethod or StepCode)
            return t;
        // a site that never asks for refinements, or a method that is the same with any of them
        bool any =
            active == null && caller == null
            || !Refinements.IsRefined(s.Name) && t is not (ICallerAware or InjectIn) && !IsBuiltInInject(t);
        if (t is ICallerAware aware && (active != null || caller != null))
        {
            if (aware.PerCall || s.Fresh)
                return aware.For(active, caller);
            t = aware.For(active, null);
        }
        t = t is Boule.Runtime.Send send ? send.ForSite()
            : t is RespondTo asks ? asks.ForSite()
            : t;
        t = WithTrace(t, !s.Core);
        lock (sites)
        {
            if (!s.Reg)
            {
                s.Reg = true;
                if (s.Owned)
                {
                    if (!ownedSites.TryGetValue(s.Name, out var owned))
                        ownedSites[s.Name] = owned = new();
                    owned.Add(s);
                }
                else
                {
                    if (!sites.TryGetValue(s.Name, out var l))
                        sites[s.Name] = l = new();
                    l.Add(s);
                }
            }
            if (epoch == MethodEpoch) // otherwise t may be out of date already
            {
                if (s.E.Depth == Entry.Deepest && active == null && caller == null && (!s.Core || Started))
                {
                    s.Many = true;
                    return t;
                }
                s.E = any ? new Entry(c, t, s.E) : new Entry(c, active, t, s.E);
                if (!s.Filled)
                {
                    s.Filled = true;
                    if (s.Owned)
                        filledOwned.Add(s);
                    else
                        filledSites.Add(s);
                }
            }
        }
        return t;
    }

    /// <summary>For a site that sees many classes, in a place without refinements. Null if Miss has to look.</summary>
    static Code FindOfMany(Site s, Value r, RClass c)
    {
        var m = s.Core ? c.FindForPrelude(r, s.Name, s.Vcall) : c.Find(s.Name);
        if (m is null or LazyCode || m.V != Vis.Public && !s.Fcall)
            return null;
        return IsMissing(m) ? m : WithTrace(m, !s.Core);
    }

    internal static Code ResolveForPrelude(Value r, string n, bool vcall) => CoreMethod(r, n) ?? Resolve(r, n, true, vcall, null, true);

    /// <summary>Whether it stands for a method that is not there. Each call needs one of its own.</summary>
    internal static bool IsMissing(Code m) => m is Missing or NoSuchMethod;

    /// <summary>All classes, until the program starts.</summary>
    internal static List<RClass> Core = new();

    internal static bool Started;

    /// <summary>From now on, what is defined comes from the program.</summary>
    public static void Start()
    {
        foreach (var c in Core)
            c.M.Seal();
        NoteLoops();
        Core = null;
        Started = true;
    }

    /// <summary>
    /// The method as it was at the start, for calls in prelude.rb. Array#map must not notice that a subclass has its own
    /// size, just as it does not in CRuby, where both are C.
    /// </summary>
    static Code CoreMethod(Value r, string n, RClass after = null)
    {
        if (!Started)
            return null;
        var ancestors = ClassOf(r).Ancestors();
        // the prelude calls operators of other objects, and any method of the program's own numbers, on behalf of the program
        if (r.O is RObject o && (!char.IsLetter(n[0]) && n[0] != '_' || o.Class.Real().Late && ancestors.Contains(CNumeric)))
            return null;
        foreach (var c in ancestors)
            if (after != null)
                after = c == after ? null : after;
            else if ((!c.Late || c is NetClass) && c.M.Original(n, out var m))
                return m is LazyCode lazy ? lazy.Real()
                    : m is Undef ? null
                    : m.ForPrelude;
        return null;
    }

    /// <param name="onlyPublic">Protected methods do not count either. Otherwise it is up to the caller to check them.</param>
    public static Code Resolve(Value r, string n, bool fcall, bool vcall, Refinements active = null, bool onlyPublic = false)
    {
        var t = active != null ? active.Find(ClassOf(r), n) : ClassOf(r).Find(n);
        if (t is LazyCode lz)
        {
            t = lz.Next(out bool keep);
            if (keep)
                ClassOf(r).Loaded(n, lz, t);
        }
        if (t != null && (t.V == Vis.Public || fcall || t.V == Vis.Protected && !onlyPublic))
            return active != null && IsBuiltInInject(t)
                ? new InjectIn(t, active)
                : WithTrace(t, false);
        return MissingOr(r, n, fcall, vcall, t);
    }

    public static string Desc(Value r, bool byClass = false) =>
        byClass ? "an instance of " + ClassOf(r).Real().Label
        : r.IsNil ? "nil"
        : r.O == TrueO ? "true"
        : r.O == FalseO ? "false"
        : r.O == Main ? "main"
        : r.O is Refinement f ? "module " + f.Label
        : r.O is RClass c ? (c.IsMod ? "module " : "class ") + NameNow(c)
        : r.O?.Class is { IsSing: true, Unasked: false } ? AnyS(r)
        : "an instance of " + NameNow(ClassOf(r).Real());

    /// <summary>The name of a class for a message. The program may have its own method name.</summary>
    static string NameNow(RClass c)
    {
        if (ClassOf(c).Find("name") is not { } name || IsFirst(name, CModule))
            return c.Name ?? c.Label;
        try
        {
            return name.Traced().Call0(c, null) switch { { O: RString own } => own.ToString(), { IsNil: true } => Inspect(c), _ => AnyS(c) };
        }
        catch (RubyError)
        {
            return c.Label;
        }
    }

    public static void Invalidate(string n)
    {
        lock (sites)
        {
            if (n == null)
                Interlocked.Increment(ref AncestorsEpoch); // first, or Find could keep what it found with the old ones
            Interlocked.Increment(ref MethodEpoch);
            if (n == null)
            {
                foreach (var s in filledSites)
                    Reset(s, true);
                filledSites.Clear();
                filledOwned.Reset(true);
            }
            else
            {
                if (sites.TryGetValue(n, out var l))
                    foreach (var s in l)
                        Reset(s, false);
                if (ownedSites.TryGetValue(n, out var owned))
                    owned.Reset(false);
            }
        }
    }

    /// <summary>Whether a method of this name is private in a class or module, however the program defines it.</summary>
    static bool AlwaysPrivate(string n) => n is "initialize" or "initialize_copy" or "initialize_dup" or "initialize_clone" or "respond_to_missing?";

    public static void Def(RClass c, string n, Code m)
    {
        m.Owner = c;
        m.CopiedFrom = null;
        m.Follows = false;
        m.Name = n;
        m.Alias = null;
        m.Internal = !preludeDone && IsInternalName(n);
        if (Booted)
            Changing(c);
        if (!c.IsSing && AlwaysPrivate(n))
            m.V = Vis.Private;
        if (preludeDone)
            if (n is "hash" or "eql?")
                classesCompare |= c.IsSing || c.IsMod || CClass.Is(c);
            else if (n == "require_relative")
                ownRequireRelative = true;
        if (c is Refinement refinement)
        {
            Refinements.NoteName(n);
            NoteRefinedOnLiterals(refinement, n);
        }
        if (preludeDone && m is not Undef && (Truthy(Verbose) || n is "object_id" or "__id__" or "__send__" or "initialize" && !Verbose.IsNil))
            WarnOfRedefinition(c, n, m);
        c.M[n] = m;
        if (!Booted)
            return;
        if (CoveredFile.NotesMethods)
            CoveredFile.Note(m);
        if (preludeDone && hookNames.Contains(n))
            hooked = true;
        if (n == "detailed_message" && c != CException && m is not Undef) // it is to come after those that CRuby has from the start
            PrepareForOverride();
        // AppendLine and append_line are one method, also after Ruby redefines it
        if (NetClass.Twin(c, n) is { } twin && c.M.GetValueOrDefault(twin) is null or NetMethod or { Linked: true })
        {
            var copy = m.Clone();
            copy.Name = twin;
            copy.Linked = true;
            c.M[twin] = copy;
            Invalidate(twin);
        }
        var refined = c as Refinement;
        if ((refined?.Target ?? c) is var k && HasFastOperators(k) && !char.IsLetter(n[0]))
            if (refined != null)
                Refinements.NoteOperator(refined);
            else
                RedefineOperators();
        else if (refined == null && n == "==" && (k == CString || k == CHash || k == CSymbol || k == CNil || k == CTrue || k == CFalse || k == CObject || k == CKernel || k == CBasic))
            eqRedefined = true;
        else if (refined == null && n == "inspect" && HasBuiltinInspect(k))
            ownInspect = true;
        if (n == "to_ary")
            anyToAry = true;
        else if (n == "!")
            notRedefined = true;
        else if (n == "freeze")
            freezeDefined = true;
        Invalidate(n == "method_missing" ? null : n);
        if (n == "to_s" && (k.IsMod || HasPlainToS(k)))
            LookForOwnToS();
        else if (n == "===" && MayGiveCaseEq(k))
            LookForOwnCaseEq();
        else if (MayBeOnLiterals(k, n))
            LookForOwnOnLiterals();
        if (n == "<=>")
            LookForOwnOrder();
    }

    /// <summary>From now on, compiled code calls the methods for operators on numbers and arrays.</summary>
    static void RedefineOperators()
    {
        BopRedef = true;
        Refinements.NoteOperators();
    }

    /// <summary>Whether an object of a class whose to_s Boule normally does not call has got another one.</summary>
    static bool ownToS;

    static RClass[] WithPlainToS => [CInteger, CFloat, CSymbol, CNil, CTrue, CFalse];
    static Code[] plainToS; // Boule's own methods

    static bool HasPlainToS(RClass c) => Array.IndexOf(WithPlainToS, c) >= 0;

    /// <summary>After a to_s has come or gone in one of these classes or in a module, or a module has got into another.</summary>
    static void LookForOwnToS()
    {
        if (ownToS || plainToS == null)
            return;
        var classes = WithPlainToS;
        for (int i = 0; i < classes.Length; i++)
            if (classes[i].Find("to_s") != plainToS[i])
                ownToS = true;
    }

    // Of the values that a `case` often compares with. Only objects of a String, Regexp, Class or Module can have a class of their own, see CaseEq.
    static RClass[] WithPlainCaseEq => [CInteger, CFloat, CSymbol, CString, CRegexp, CNil, CTrue, CFalse, CClass, CModule];
    static Code[] plainCaseEq; // Boule's own methods

    /// <summary>Whether what a class or module defines or includes can be found in one of WithPlainCaseEq.</summary>
    static bool MayGiveCaseEq(RClass c) => c.IsMod || c == CObject || c == CBasic || Array.IndexOf(WithPlainCaseEq, c) >= 0;

    /// <summary>After an === has come or gone where one of these classes could find it. Other classes often have one, already with `require "delegate"`.</summary>
    static void LookForOwnCaseEq()
    {
        if (caseEqRedefined || plainCaseEq == null)
            return;
        var classes = WithPlainCaseEq;
        for (int i = 0; i < classes.Length; i++)
            if (classes[i].Find("===") != plainCaseEq[i])
                caseEqRedefined = true; // not |=, which could write over what another thread has just set
    }

    /// <summary>Whether one of WithPlainOrder has got another &lt;=&gt; than Boule's own.</summary>
    static bool ownOrder;

    static RClass[] WithPlainOrder => [CInteger, CFloat, CString, CSymbol, CArray];
    static Code[] plainOrder; // Boule's own methods

    /// <summary>After a &lt;=&gt; has come or gone somewhere, or a module has got before a class or into another module.</summary>
    static void LookForOwnOrder()
    {
        if (ownOrder || plainOrder == null)
            return;
        var classes = WithPlainOrder;
        for (int i = 0; i < classes.Length; i++)
            if (classes[i].Find("<=>") != plainOrder[i])
                ownOrder = true;
    }

    static bool eqRedefined,
        notRedefined, // any class or refinement has its own !
        caseEqRedefined, // one of WithPlainCaseEq has another ===
        freezeDefined; // or its own freeze

    /// <summary>Forgets what the prelude has defined.</summary>
    public static void ForgetRedefined()
    {
        BopRedef = eqRedefined = notRedefined = caseEqRedefined = freezeDefined = anyToAry = ownToS = ownOrder = false;
        ownOnLiterals = 0;
        stringFreeze = CString.M["freeze"];
        plainToS = Array.ConvertAll(WithPlainToS, c => c.Find("to_s"));
        plainCaseEq = Array.ConvertAll(WithPlainCaseEq, c => c.Find("==="));
        plainOnLiterals = Array.ConvertAll(onLiterals, CArray.Find);
        plainOrder = Array.ConvertAll(WithPlainOrder, c => c.Find("<=>"));
    }

    static Code stringFreeze; // Boule's own String#freeze

    [CompiledCode(15)]
    public static Value Not(Value v) => notRedefined ? Send(v, "!") : Bool(!Truthy(v));

    /// <summary>Whether == of a number, String, Symbol, nil, Array or Hash was redefined.</summary>
    internal static bool OwnEq => BopRedef || eqRedefined;

    static bool HasFastOperators(RClass c) =>
        c == CInteger || c == CFloat || c == CArray || c == CNumeric || c == CComparable;

    public static RObject MkExc(RClass c, string m)
    {
        var e = RObject.New(c);
        IvPut(e, "@__msg", m);
        return e;
    }

    /// <param name="m">A String that keeps its encoding.</param>
    public static RObject MkExc(RClass c, RString m)
    {
        var e = RObject.New(c);
        IvPut(e, "@__msg", m);
        return e;
    }

    public static RObject SyntaxError(RString message, string file)
    {
        var e = MkExc(CSyntaxError, message);
        IvPut(e, "@path", file);
        return e;
    }

    public static RubyError Err(RClass c, string m) => new(MkExc(c, m));

    public static RubyError ArgErr(int g, object n) =>
        Err(CArgumentError, $"wrong number of arguments (given {g}, expected {n})");

    /// <summary>The same for a method or block that was called without coming to its body, which the backtrace shows nevertheless.</summary>
    internal static RubyError WrongCount(object called, int given, object expected)
    {
        var e = ArgErr(given, expected);
        if (IvAt(e.Exc, TraceVar).O is Trace t)
            t.Called = called;
        return e;
    }

    public static void IvPut(RObject o, string n, Value v) =>
        IvSetSlow(new IvSite(n), o, v);

    public static Value IvAt(Value o, string n)
    {
        if (o.O is not RObject r)
            return SideVariable(o, n);
        int i = r.Shape.Find(n);
        return i < 0 ? Nil : r.Slot(i).Get();
    }

    /// <summary>An instance variable of something that is no RObject.</summary>
    static Value SideVariable(Value o, string name)
    {
        if (o.O == null || !side.TryGetValue(o.O, out var all))
            return Nil;
        lock (all)
            return all.TryGetValue(name, out var v) ? v : Nil;
    }

    public static void Fz(RBasic o)
    {
        if (o.Frozen)
            throw FrozenErr(new Value(o));
    }

    /// <summary>What frozen? says. A String that belongs to an IO::Buffer keeps its bytes, but can get variables and methods.</summary>
    static bool IsFrozen(RBasic o) => o is RString s ? s.IsFrozen : o.Frozen;

    [ThreadStatic]
    static HashSet<object> frozenShown;

    /// <summary>For the message of a FrozenError. The object's own inspect may try to change it again.</summary>
    static string InspectFrozen(Value o)
    {
        if (o.O == null)
            return Inspect(o);
        if (!(frozenShown ??= new(ReferenceEqualityComparer.Instance)).Add(o.O))
            return " ...";
        try
        {
            return Inspect(o);
        }
        finally
        {
            frozenShown.Remove(o.O);
        }
    }

    internal static RubyError FrozenErr(Value o)
    {
        if (o.O is RString { Locked: true })
            return Err(CRuntimeError, "can't modify string; temporarily locked");
        return FrozenErr(
            o,
            $"can't modify frozen {ClassOf(o).Real().Label}: {InspectFrozen(o)}"
                + (o.O is RString { FromNet: true } ? " (a .NET string; change a copy, +str, or pass a RubyString)" : "")
        );
    }

    static RubyError FrozenErr(Value o, string message)
    {
        var e = MkExc(CFrozenError, message);
        IvPut(e, "@__receiver", o);
        return new(e);
    }

    public static string ExcMsg(RObject e)
    {
        var m = IvAt(e, "@__msg");
        return m.IsNil ? e.Class.Real().Label : ToS(m);
    }

    static readonly object singletons = new();

    public static RClass Sing(Value v)
    {
        if (v.O is null or RSymbol or RBig || v.O == FloatTag)
            throw Err(CTypeError, "can't define singleton");
        if (v.O == NilO || v.O == TrueO || v.O == FalseO)
            return v.O.Class; // there is only one of each
        var o = v.O;
        if (o.Class.IsSing && o.Class.Attached == o)
        {
            if (o.Class.Unasked)
                o.Class.Unasked = false;
            return o.Class;
        }
        if (o is RString { Frozen: true } text && interned.Has(text))
            throw Err(CTypeError, "can't define singleton");
        lock (singletons)
        {
            if (o.Class.IsSing && o.Class.Attached == o)
                return o.Class;
            RClass sup = o.Class;
            if (o is RClass k && !k.IsMod && k.Super != null)
                sup = Sing(k.Super);
            var s = new RClass(null, sup)
            {
                IsSing = true,
                Attached = o,
                Frozen = IsFrozen(o),
            };
            if (o is RClass owner)
                owner.SetSingleton(s);
            else
                o.Class = s;
            Interlocked.Increment(ref MethodEpoch);
            return s;
        }
    }

    /// <summary>The singleton class as the scope of a string given to instance_eval.</summary>
    static RClass SingToEval(Value v)
    {
        if (v.O.Class is { IsSing: true } known && known.Attached == v.O)
            return known;
        var made = Sing(v);
        made.Unasked = made.IsSing;
        return made;
    }

    public static Value Alloc(RClass c) => Alloc(c, false);

    internal static Value Alloc(RClass c, bool withoutC)
    {
        if (c.MakesPlain)
            return RObject.New(c);
        int at = RClass.Allocators;
        if (c.IsSing)
            throw Err(CTypeError, "can't create instance of singleton class");
        if (c.IsMod)
            throw Err(CNoMethodError, "undefined method 'new' for " + Desc(c));
        if (c.Fields != null)
            return RStruct.New(c);
        if (c.Super == null && c != CBasic)
            throw Err(CTypeError, "can't instantiate uninitialized class");
        for (var k = c; k != null; k = k.CopyOf ?? k.Super)
        {
            if (k == CObject)
                break;
            if (k.Allocator is { } own && !(withoutC && AllocatesInC(own)))
                return new(own(c));
            if (HasNoAllocator(k))
                throw Err(CTypeError, $"allocator undefined for {c.Label}");
            if (k == CModule)
                return new RClass(null, null); // Class.allocate
            if (k == CString)
                return new RString([]) { Class = c, Enc = REnc.Binary };
            if (k == CArray)
                return new RArray { Class = c };
            if (k == CObject.K.GetValueOrDefault("Random").O)
                return new RandomObj(c);
            if (k == CObject.K.GetValueOrDefault("Dir").O)
                return new DirObj(c);
            if (k == CTime)
                return new TimeObj(c);
            if (k == CIO)
                return new IoObj(c, null);
            if (k == CHash)
                return new RHash { Class = c };
        }
        var allocate = AllocatorOf(c);
        if (allocate == null)
            c.FoundPlain(at);
        return new((withoutC ? null : allocate?.Invoke(c)) ?? RObject.New(c));
    }

    internal static bool HasNoAllocator(RClass k) =>
        k is NetClass
        || k == CStruct
        || k == CData
        || k == CProc
        || k == CMethod
        || k == CUnboundMethod
        || k == CInteger
        || k == CFloat
        || k == CSymbol
        || k == CNil
        || k == CTrue
        || k == CFalse;

    /// <summary>Whether an allocator is a function of a C extension.</summary>
    internal static Predicate<Func<RClass, RBasic>> AllocatesInC;

    internal static Func<RClass, RBasic> AllocatorOf(RClass c)
    {
        for (; c != null; c = c.CopyOf ?? c.Super)
            if (c.Allocator is { } allocate)
                return allocate;
        return null;
    }

    // ---- helpers for emitted code
    [CompiledCode(1), MethodImpl(256)]
    public static Value BlockSelf(Proc block) => block.Self;

    /// <summary>The method that a block is in.</summary>
    [CompiledCode(1), MethodImpl(256)]
    public static Code BlockHome(Proc block) => block.Home;

    /// <summary>The block that was given to the method that a block is in.</summary>
    [CompiledCode(1), MethodImpl(256)]
    public static Proc BlockOuter(Proc block) => block.OuterBlk;

    [CompiledCode(1), MethodImpl(256)]
    public static bool BlockIsLambda(Proc block) => block.Lambda;

    /// <summary>Notes in the variables of a call whether it is one of a lambda.</summary>
    [CompiledCode(1), MethodImpl(256)]
    public static void SetEnvLambda(Env env, Proc block) => env.Lambda = block.Lambda;

    [CompiledCode(1), MethodImpl(256)]
    public static bool EnvIsLambda(Env env) => env.Lambda;

    [CompiledCode(1), MethodImpl(256)]
    public static int ArrLen(RArray a) => a.Count;

    /// <summary>The class Object, where constants written with a leading :: are.</summary>
    [CompiledCode(1)]
    public static Value TopConsts() => new(CObject);

    [CompiledCode(1)]
    public static Proc InitProc(Proc p, int arity, int maxArgs, Value self, Code home, Proc outer)
    {
        p.Arity = arity;
        p.MaxArgs = maxArgs;
        p.Self = self;
        p.Home = home;
        p.OuterBlk = outer;
        return p;
    }

    /// <summary>For a def whose class only shows when it runs: see MethodPlaces.</summary>
    [CompiledCode]
    public static Code Placed(Code method, string place)
    {
        method.Place = place;
        return method;
    }

    [CompiledCode(1)]
    public static Value DefM(Code m, Code from, Proc inBlk, Value self, string n)
    {
        var at = Lexical(from);
        var t =
            !at.IsBody && inBlk != null && self.O is RClass k && self.O != inBlk.Self.O
                ? k // the block runs in a method that knows nothing of AsBody
                : DefineeOf(at);
        m.Cref = at.Cref;
        m.Refs = at.Refs;
        m.Body = at.Body ?? at;
        m.V = DefaultVisibility(from, t);
        bool moduleFunction = at.ModFunc && from is not ProcMethod { IsBody: false };
        Def(t, n, m);
        if (m.Place != null)
            MethodPlaces.Note(m.Place, m);
        if (moduleFunction)
            ModuleFunction(t, n);
        Tell(t, n, "added");
        return RSymbol.Get(n);
    }

    [CompiledCode(1)]
    public static Value DefS(Code m, Code from, Value recv, string n)
    {
        m.Cref = from.Cref;
        m.Refs = from.Refs;
        m.Body = Lexical(from).Body ?? Lexical(from);
        m.DefTarget = DefineeOf(from); // a def in it does not define singleton methods
        Def(Sing(recv), n, m);
        if (m.Place != null)
            MethodPlaces.Note(m.Place, m);
        Tell(Sing(recv), n, "added");
        return RSymbol.Get(n);
    }

    public static RClass NewClass(string n, RClass s, bool mod)
    {
        if (s is NetClass)
            throw Err(CTypeError, $"cannot inherit from the .NET class {s.Name} yet");
        if (s is { IsSing: true })
            throw Err(CTypeError, "can't make subclass of singleton class");
        if (s == CClass && s != null)
            throw Err(CTypeError, "can't make subclass of Class");
        var c = new RClass(n, s, mod);
        if (!mod && s != null && s.Class.IsSing)
            Sing(c);
        return c;
    }

    public static void Inherited(RClass c)
    {
        var h = ClassOf(c).Find("inherited").Traced();
        if (h != null)
            h.Call1(c.Super, null, c);
    }

    [CompiledCode(1)]
    public static Value RunBody(Code b, RClass c, Code from)
    {
        UsedCode.Note(b.GetType());
        b.Cref = new Cref(c, from.Cref);
        b.Refs = from.Refs;
        b.DefTarget = c;
        b.Owner = c;
        // class << x has no events in CRuby
        return traced == 0 || c.IsSing ? b.Call0(c, null) : RunTraced(b, c);
    }

    static Value RunTraced(Code body, RClass c)
    {
        var at = Backtrace.SignatureOf(body.GetType());
        if (Traces(TraceEvents.@class))
            Trace(TraceEvents.@class, c, null, at?.File, at?.Line ?? 0);
        try
        {
            return body.Call0(c, null);
        }
        finally
        {
            if (Traces(TraceEvents.end) && !HasEnded(body))
                Trace(TraceEvents.end, c, null, at?.File, at == null ? 0 : Math.Max(at.Line, at.LastLine));
        }
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value Const(ConstSite s, Code home) =>
        Volatile.Read(ref s.Epoch) == ConstEpoch ? s.V : ConstSlow(s, home);

    [MethodImpl(8)]
    static Value ConstSlow(ConstSite s, Code home)
    {
        int e = Volatile.Read(ref ConstEpoch); // before all that it stands for, such as InSeveral
        if (s.InClass is { } known && known.Cref == home.Cref && known.Epoch == e)
            return known.V;
        bool shared = s.Use is { InSeveral: true };
        for (var c = home.Cref; c != null; c = c.P)
            shared |= c.C.IsSing || c.C.HasCopies;
        for (var c = home.Cref; c != null; c = c.P)
            if (TryOwnConst(c.C, s.Name, out var v))
            {
                Used(c.C, s.Name);
                return Remember(v);
            }
        // reopening a .NET namespace does not hide Ruby's own constants
        return Remember(ConstIn(home.Cref?.C is { } k and not NetNamespace ? k : CObject, s.Name));

        Value Remember(Value v)
        {
            if (Volatile.Read(ref undisclosed) > 0)
                return v; // maybe only for this thread
            if (shared)
                s.InClass = new(home.Cref, e, v);
            else
                lock (s)
                    if (e > s.Epoch) // else a slower thread would put an old value next to a new epoch
                    {
                        s.V = v;
                        Volatile.Write(ref s.Epoch, e);
                    }
            return v;
        }
    }

    static bool TryNetConst(RClass c, string n, out Value v)
    {
        v = default;
        return c is NetNamespace s && s.TryResolve(n, out v)
            || c is NetClass t && t.TryResolve(n, out v);
    }

    /// <param name="once">See Used.</param>
    public static bool TryConst(RClass c, string n, out Value v, bool once = true)
    {
        // DotNet::System::String must not find Ruby's String
        if (TryNetConst(c, n, out v))
            return true;
        if (c is NetNamespace)
            return false;
        // an included .NET namespace is searched where any other module would be
        foreach (var a in c.ForConstants())
            if (TryOwnConst(a, n, out v))
            {
                Used(a, n, once);
                return true;
            }
            else if (a is NetNamespace && TryNetConst(a, n, out v))
                return true;
        if (c.IsMod) // not the subclasses of BasicObject
            foreach (var a in CObject.Ancestors())
                if (TryOwnConst(a, n, out v))
                {
                    Used(a, n, once);
                    return true;
                }
        v = default;
        return false;
    }

    /// <summary>What TryConst would find, without loading anything.</summary>
    static bool HasConst(RClass c, string n, bool inherit)
    {
        if (TryNetConst(c, n, out _))
            return true;
        if (c is NetNamespace)
            return false;
        foreach (var a in inherit ? c.ForConstants() : [c])
            if (HasOwnConst(a, n) || a is NetNamespace && TryNetConst(a, n, out _))
                return true;
        return inherit && c.IsMod && CObject.Ancestors().Any(a => HasOwnConst(a, n));
    }

    public static Value ConstIn(Value c, string n) => ConstIn(c, n, true);

    static Value ConstIn(Value c, string n, bool once)
    {
        var k = ModuleOf(c);
        if (TryConst(k, n, out var v, once))
            return v;
        return MissingConst(k.IsSing && k.Attached is not RClass ? k.Real() : k, n, null);
    }

    [CompiledCode(1)]
    public static bool ConstDef(Code h, string n)
    {
        for (var c = h.Cref; c != null; c = c.P)
            if (HasOwnConst(c.C, n))
                return true;
        return HasConst(h.Cref?.C ?? CObject, n, true);
    }

    public static void ConstSetIn(Value c, string n, Value v) => ConstWriteAt(c, n, v, null);

    [CompiledCode(1)]
    public static Value GvGet(string n) => G.TryGetValue(n, out var variable) ? variable.Read() : NoGlobal(n);

    [CompiledCode(1)]
    public static void GvSet(string n, Value v)
    {
        var variable = Global(n);
        variable.Write(n, v);
        if (variable.Traces != null)
            RunTraces(variable, v);
    }

    [CompiledCode(1)]
    public static Value StrLitIn(byte[] b, string enc) =>
        new RString(b.AsSpan().ToArray()) { Enc = enc == "UTF-8" ? REnc.Utf8 : REnc.Find(enc) ?? REnc.Utf8 };

    [CompiledCode(1)]
    public static Value StrLit(byte[] b) => new RString(b.AsSpan().ToArray()).AsLiteral();

    /// <summary>Whether <see cref="PartOrFail"/> has something to do. Most values are Strings and Integers.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool NeedsText(Value v) => v.O is not RString && (v.O != null || ownToS);

    /// <summary>A value in "#{}" before the next one is evaluated, which could change it: the String of its to_s, or the same if it always has the same text.</summary>
    /// <returns>Or the error of the to_s.</returns>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value PartOrFail(Value v)
    {
        if (v.O is RString || !ownToS && (v.O is null or RSymbol or RBig || v.IsFlo || v.IsNil))
            return v;
        if (v.O is not RObject && !ownToS)
            return TextOf(v);
        var text = AskRaw(v, "to_s", Resolve(v, "to_s", true, false));
        return Failed(text) || text.O is RString ? text : NameText.Text(AnyS(v)); // the same String, which later parts may still change
    }

    /// <summary>
    /// Calls the to_s of all parts that are left. Only then their contents are read, because a to_s can still change a String that came before.
    /// </summary>
    /// <returns>The error of a to_s, or anything else.</returns>
    static Value Texts(Value[] parts)
    {
        foreach (ref var v in parts.AsSpan())
            if (NeedsText(v))
            {
                v = PartOrFail(v);
                if (Failed(v))
                    return v;
            }
        return default;
    }

    [CompiledCode(1)]
    public static Value StrCat(Value[] p) => OrThrow(StrCatOrFail(p));

    /// <summary>The same for code that returns errors: one of a to_s is the result.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value StrCatOrFail(Value[] p)
    {
        if (Texts(p) is var error && Failed(error))
            return error;
        if (p.Length > 1 && JoinedParts(p) is { } joined)
            return joined;
        var s = new RString(new byte[32], 0);
        // the first part decides about the encoding, unless it could be in any; a part alone is a literal in the file's encoding
        if (p.Length > 1)
            s.Enc = p[0].O is RString first ? first.Enc : REnc.Ascii;
        Span<byte> digits = stackalloc byte[20];
        foreach (var v in p)
            if (v.O is RString r)
                Part(s, r);
            else if (
                v.O == null
                && !ownToS
                && System.Buffers.Text.Utf8Formatter.TryFormat(v.N, digits, out int n)
            )
                s.Append(digits[..n]);
            else
                Part(s, StrOf(v));
        return s;

        static void Part(RString s, RString part)
        {
            if (s.Enc == REnc.Ascii && part.Enc.AsciiCompatible)
                s.Enc = part.Enc;
            s.With(part);
        }
    }

    static RString JoinedParts(Value[] p)
    {
        long length = 0;
        foreach (var v in p)
        {
            if (NeedsText(v))
                return null;
            length += RString.PartLength(v);
        }
        if (length > MostJoined)
            return null;
        var all = new byte[length];
        byte number = REnc.Ascii.Number;
        int at = 0;
        foreach (var v in p)
            at = RString.PutPart(all, at, v, ref number);
        return RString.OfParts(all, at, number);
    }

    /// <summary>In bytes: a longer String is made step by step, so that no large array is made in vain.</summary>
    const long MostJoined = 1 << 16;

    /// <summary>StrCatOrFail for two parts, which are mostly Strings and Integers that fit together. It needs no array for them, and none that grows.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value StrCat2OrFail(Value a, Value b)
    {
        if (!(NeedsText(a) || NeedsText(b)) && RString.PartLength(a) + RString.PartLength(b) is var length and <= MostJoined)
        {
            var all = new byte[length];
            byte number = REnc.Ascii.Number;
            int at = RString.PutPart(all, 0, a, ref number);
            at = RString.PutPart(all, at, b, ref number);
            if (RString.OfParts(all, at, number) is { } joined)
                return joined;
        }
        return StrCatOrFail([a, b]);
    }

    /// <summary>The same for three.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value StrCat3OrFail(Value a, Value b, Value c)
    {
        if (!(NeedsText(a) || NeedsText(b) || NeedsText(c)) && RString.PartLength(a) + RString.PartLength(b) + RString.PartLength(c) is var length and <= MostJoined)
        {
            var all = new byte[length];
            byte number = REnc.Ascii.Number;
            int at = RString.PutPart(all, 0, a, ref number);
            at = RString.PutPart(all, at, b, ref number);
            at = RString.PutPart(all, at, c, ref number);
            if (RString.OfParts(all, at, number) is { } joined)
                return joined;
        }
        return StrCatOrFail([a, b, c]);
    }

    /// <summary>The same for four.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value StrCat4OrFail(Value a, Value b, Value c, Value d)
    {
        if (!(NeedsText(a) || NeedsText(b) || NeedsText(c) || NeedsText(d)) && RString.PartLength(a) + RString.PartLength(b) + RString.PartLength(c) + RString.PartLength(d) is var length and <= MostJoined)
        {
            var all = new byte[length];
            byte number = REnc.Ascii.Number;
            int at = RString.PutPart(all, 0, a, ref number);
            at = RString.PutPart(all, at, b, ref number);
            at = RString.PutPart(all, at, c, ref number);
            at = RString.PutPart(all, at, d, ref number);
            if (RString.OfParts(all, at, number) is { } joined)
                return joined;
        }
        return StrCatOrFail([a, b, c, d]);
    }

    /// <summary>The length of four parts, or more than MostJoined if one needs its to_s.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static long LengthOfParts(Value a, Value b, Value c, Value d) =>
        NeedsText(a) || NeedsText(b) || NeedsText(c) || NeedsText(d)
            ? MostJoined + 1
            : RString.PartLength(a) + RString.PartLength(b) + RString.PartLength(c) + RString.PartLength(d);

    /// <summary>RString.PutPart for four.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int PutParts(byte[] all, int at, Value a, Value b, Value c, Value d, ref byte number)
    {
        at = RString.PutPart(all, at, a, ref number);
        at = RString.PutPart(all, at, b, ref number);
        at = RString.PutPart(all, at, c, ref number);
        return RString.PutPart(all, at, d, ref number);
    }

    /// <summary>The same for five.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value StrCat5OrFail(Value a, Value b, Value c, Value d, Value e)
    {
        if (!NeedsText(e) && LengthOfParts(a, b, c, d) + RString.PartLength(e) is var length and <= MostJoined)
        {
            var all = new byte[length];
            byte number = REnc.Ascii.Number;
            int at = PutParts(all, 0, a, b, c, d, ref number);
            at = RString.PutPart(all, at, e, ref number);
            if (RString.OfParts(all, at, number) is { } joined)
                return joined;
        }
        return StrCatOrFail([a, b, c, d, e]);
    }

    /// <summary>The same for six.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value StrCat6OrFail(Value a, Value b, Value c, Value d, Value e, Value f)
    {
        if (!(NeedsText(e) || NeedsText(f)) && LengthOfParts(a, b, c, d) + RString.PartLength(e) + RString.PartLength(f) is var length and <= MostJoined)
        {
            var all = new byte[length];
            byte number = REnc.Ascii.Number;
            int at = PutParts(all, 0, a, b, c, d, ref number);
            at = RString.PutPart(all, at, e, ref number);
            at = RString.PutPart(all, at, f, ref number);
            if (RString.OfParts(all, at, number) is { } joined)
                return joined;
        }
        return StrCatOrFail([a, b, c, d, e, f]);
    }

    /// <summary>The same for seven.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value StrCat7OrFail(Value a, Value b, Value c, Value d, Value e, Value f, Value g)
    {
        if (!(NeedsText(e) || NeedsText(f) || NeedsText(g)) && LengthOfParts(a, b, c, d) + RString.PartLength(e) + RString.PartLength(f) + RString.PartLength(g) is var length and <= MostJoined)
        {
            var all = new byte[length];
            byte number = REnc.Ascii.Number;
            int at = PutParts(all, 0, a, b, c, d, ref number);
            at = RString.PutPart(all, at, e, ref number);
            at = RString.PutPart(all, at, f, ref number);
            at = RString.PutPart(all, at, g, ref number);
            if (RString.OfParts(all, at, number) is { } joined)
                return joined;
        }
        return StrCatOrFail([a, b, c, d, e, f, g]);
    }

    /// <summary>The same for eight.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value StrCat8OrFail(Value a, Value b, Value c, Value d, Value e, Value f, Value g, Value h)
    {
        if (LengthOfParts(a, b, c, d) + LengthOfParts(e, f, g, h) is var length and <= MostJoined)
        {
            var all = new byte[length];
            byte number = REnc.Ascii.Number;
            int at = PutParts(all, 0, a, b, c, d, ref number);
            at = PutParts(all, at, e, f, g, h, ref number);
            if (RString.OfParts(all, at, number) is { } joined)
                return joined;
        }
        return StrCatOrFail([a, b, c, d, e, f, g, h]);
    }

    [CompiledCode(1)]
    public static Value ArrLit(Value[] a) => new RArray(a);

    /// <param name="numbers">two characters for each, the lower 16 bits first</param>
    [CompiledCode]
    public static Value IntArrLit(string numbers)
    {
        var all = new Value[numbers.Length / 2];
        for (int i = 0; i < all.Length; i++)
            all[i] = (long)(numbers[2 * i] | numbers[2 * i + 1] << 16);
        return new RArray(all);
    }

    [CompiledCode(1)]
    public static Value RangeLit(Value a, Value b, bool e)
    {
        CheckEnds(a, b);
        return new RRange(a, b, e);
    }

    [CompiledCode(1)]
    public static Value SymOf(Value s) => ToSymbol(S(s));

    static RSymbol ToSymbol(RString s) =>
        s.Valid
            ? RSymbol.Of(s)
            : throw Err(
                EncErr("CompatibilityError").Super,
                $"invalid symbol in encoding {s.Enc.Name} :{InspectStr(s)}"
            );

    /// <summary>These values as an array. For arguments and other small arrays, instead of a[1..] and the like.</summary>
    internal static Value[] Copied(ReadOnlySpan<Value> a) => Joined(a, []);

    /// <summary>
    /// The values of both, one after the other. For arguments and other small arrays, instead of [.. a, .. b]: .NET copies
    /// references with a call, which costs more than a few elements, and in its last tier many times as much on some processors.
    /// </summary>
    internal static Value[] Joined(ReadOnlySpan<Value> a, ReadOnlySpan<Value> b)
    {
        int n = a.Length + b.Length;
        if (n == 0)
            return [];
        var all = new Value[n];
        if (n > 16)
        {
            a.CopyTo(all);
            b.CopyTo(all.AsSpan(a.Length));
            return all;
        }
        for (int i = 0; i < a.Length; i++)
            all[i] = a[i];
        for (int i = 0; i < b.Length; i++)
            all[a.Length + i] = b[i];
        return all;
    }

    [CompiledCode(1)]
    public static Value[] AppArgs(Value[] a, Value v)
    {
        if (a.Length > 0 && a[^1].O is RHash h)
            h.IsKw = false; // not the last argument after all
        return Joined(a, [v]);
    }

    /// <summary>For a list so long that methods of their own make the parts of it: what they put the elements in.</summary>
    sealed class ElementList(int count) : RBasic
    {
        public readonly Value[] All = new Value[count];
    }

    [CompiledCode]
    public static Value ListFor(int count) => new(new ElementList(count));

    [CompiledCode]
    public static Value[] ElementsOf(Value list) => ((ElementList)list.O).All;

    /// <summary>The same for a list with a splat, for which nobody knows the number of elements before.</summary>
    /// <param name="v">An Array with the next part</param>
    [CompiledCode]
    public static Value[] JoinArgs(Value[] a, Value v)
    {
        var more = (RArray)v.O;
        if (a.Length > 0 && a[^1].O is RHash h && more.Count > 0)
            h.IsKw = false; // as in AppArgs
        return Joined(a, more.Now);
    }

    [CompiledCode(1)]
    public static Value[] SplatArgs(Value[] a, Value v)
    {
        var more = ToA(v);
        int n = a.Length;
        a = Joined(a, more.Now);
        if (a.Length > n && a[^1].O is RHash { WasKw: true } h)
        {
            a[^1] = OwnKeywords(h);
        }
        return a;
    }

    [CompiledCode(1)]
    public static RArray ToA(Value v)
    {
        if (v.O is RArray r)
            return r;
        if (v.IsNil)
            return new();
        if (v.O != null && CallIfAnswers(v, "to_a") is { } q)
        {
            if (q.O is RArray z)
                return z;
            if (!q.IsNil)
                throw Err(
                    CTypeError,
                    $"can't convert {Kind(v)} to Array ({Kind(v)}#to_a gives {ClassOf(q).Real().Label})"
                );
        }
        return new([v]);
    }

    public static Value SplatDup(Value v) => new RArray(ToA(v).ToArray());

    [CompiledCode(1)]
    public static RArray Masgn(Value v) => TryAry(v)?.Settled ?? new([v]);

    public static RArray TryAry(Value v)
    {
        if (v.O is RArray r)
            return r;
        if (v.O is not RObject && !anyToAry)
            return null;
        return TryConvert<RArray>(v, "to_ary", "Array")?.O as RArray;
    }

    internal static bool anyToAry; // whether the program defines it anywhere, perhaps in a class of values like nil

    [CompiledCode(1)]
    public static Value HashNew() => new RHash();

    /// <summary>For a literal with so many pairs.</summary>
    [CompiledCode]
    public static Value HashFor(int pairs) => new RHash(pairs);

    /// <summary>HashPut for a key that is a Symbol or an Integer and not there yet.</summary>
    [CompiledCode]
    public static void HashAdd(Value h, Value k, Value v) => Unsafe.As<RHash>(h.O).AddPlain(k, v);

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsHashKept(HashSite site) => Volatile.Read(ref site.Kept) != null;

    /// <summary>A new Hash with what the literal had the first time. Only after IsHashKept.</summary>
    [CompiledCode]
    public static Value HashKept(HashSite site) => new RHash(site.Kept);

    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static void HashKeep(HashSite site, Value h) => Volatile.Write(ref site.Kept, ((RHash)h.O).Kept());

    [CompiledCode(1)]
    public static void HashPut(Value h, Value k, Value v) => ((RHash)h.O).Set(k, v);

    [CompiledCode(1)]
    public static void HashMerge(Value h, Value o)
    {
        if (o.IsNil)
            return;
        foreach (var (k, v) in ToHash(o).Items())
            ((RHash)h.O).Set(k, v);
    }

    [CompiledCode(1)]
    public static Value KwMark(Value h)
    {
        ((RHash)h.O).IsKw = true;
        return h;
    }

    /// <summary>The keywords of a call with nothing but **v: a copy that keeps the class, the default value and compare_by_identity.</summary>
    [CompiledCode]
    public static Value KwOnly(Value v) => v.IsNil ? new RHash { IsKw = true } : OwnKeywords(ToHash(v));

    /// <summary>For an Array literal that ends like the arguments of a call with keywords.</summary>
    [CompiledCode]
    public static Value[] HashInArray(Value[] a)
    {
        if (a is [.., { O: RHash h }])
            h.IsKw = false;
        return a;
    }

    [CompiledCode(1)]
    public static Value[] KwArgs(Value[] a)
    {
        if (a.Length > 0 && a[^1].O is RHash { IsKw: true, Count: 0 })
            return Copied(a.AsSpan(..^1));
        return a;
    }

    // general parameter binding
    [CompiledCode(1)]
    public static Value[] Bind(
        Value[] a,
        Proc blk,
        int req,
        int opt,
        int post,
        bool rest,
        bool kw,
        ref Value kwh
    )
    {
        int n = req + post;
        kwh = default;
        if (
            blk != null
            && !blk.Lambda
            && a.Length == 1
            && (a[0].O != null || anyToAry)
            && (n + opt > 1 || n + opt == 1 && rest)
            && TryAry(a[0]) is { } ar
        )
            a = ar.ToArray();
        if (a.Length > 0 && a[^1].O is RHash { IsKw: true } h)
        {
            if (kw)
            {
                kwh = h.CopyForKeywords();
                a = Copied(a.AsSpan(..^1));
            }
            else
            {
                h.IsKw = false;
                h.WasKw = (h.KeepKw || blk is { KeepKw: true }) && rest && post == 0 && a.Length > n + opt;
            }
        }
        if (kw && kwh.O == null)
            kwh = new RHash();
        if (blk != null && !blk.Lambda)
        {
            if (!rest && a.Length > n + opt)
                a = Copied(a.AsSpan(..(n + opt)));
            if (a.Length < n)
            {
                int l = a.Length;
                Array.Resize(ref a, n);
                for (; l < n; l++)
                    a[l] = Nil;
            }
        }
        else if (a.Length < n || !rest && a.Length > n + opt)
            throw ArgErr(
                a.Length,
                rest ? $"{n}+"
                    : opt > 0 ? $"{n}..{n + opt}"
                    : n
            );
        return a;
    }

    /// <summary>Bind for a method with required keywords, which are named when the number of arguments is wrong.</summary>
    [CompiledCode(15)]
    public static Value[] BindNeeding(Value[] a, Proc blk, int req, int opt, int post, bool rest, string needed, ref Value kwh)
    {
        int given = a.Length > 0 && a[^1].O is RHash { IsKw: true } ? a.Length - 1 : a.Length,
            least = req + post;
        if (blk is null or { Lambda: true } && (given < least || !rest && given > least + opt))
            throw Err(
                CArgumentError,
                $"wrong number of arguments (given {given}, expected {least}{(rest ? "+" : opt > 0 ? $"..{least + opt}" : "")}; "
                    + $"required keyword{(needed.Contains(',') ? "s" : "")}: {needed})"
            );
        var all = Bind(a, blk, req, opt, post, rest, true, ref kwh);
        if (opt > 0) // else they are looked at before any default value runs anyway
            foreach (var name in needed.Split(", "))
                if (!((RHash)kwh.O).Try(RSymbol.Get(name), out _))
                    KwMissingOf(kwh, needed.Replace(" ", ""));
        return all;
    }

    /// <summary>For the parameter **nil</summary>
    [CompiledCode(15)]
    public static void NoKeywords(Value[] a)
    {
        if (a.Length > 0 && a[^1].O is RHash { IsKw: true })
            throw Err(CArgumentError, "no keywords accepted");
    }

    [CompiledCode(1)]
    public static Value RestOf(Value[] a, int from, int post) =>
        new RArray(from < a.Length - post ? Copied(a.AsSpan(from..(a.Length - post))) : []);

    [CompiledCode(1)]
    public static bool KwTake(Value h, string n, out Value v)
    {
        var k = (RHash)h.O;
        if (k.Try(RSymbol.Get(n), out v))
        {
            k.Del(RSymbol.Get(n));
            return true;
        }
        return false;
    }

    [CompiledCode(1)]
    public static void KwMissing(string n) => throw Err(CArgumentError, "missing keyword: :" + n);

    [CompiledCode(1)]
    public static void KwEnd(Value h)
    {
        var k = (RHash)h.O;
        if (k.Count > 0)
            throw Err(
                CArgumentError,
                (k.Count > 1 ? "unknown keywords: " : "unknown keyword: ")
                    + string.Join(", ", k.Items().Select(x => Inspect(x.K)))
            );
    }

    [CompiledCode(1)]
    public static Proc ToProc(Value v)
    {
        if (v.IsNil)
            return null;
        if (v.O is Proc p)
        {
            p.Known = true;
            return p;
        }
        if (v.O is RSymbol s)
            return CodeProc.FromSym(s);
        // unlike in other conversions, a method that exists needs no respond_to?
        if ((ClassOf(v).Find("to_proc") != null ? Send(v, "to_proc") : CallIfAnswers(v, "to_proc")) is not { } converted)
            throw Err(CTypeError, $"no implicit conversion of {Kind(v)} into Proc");
        return converted.O as Proc
            ?? throw Err(CTypeError, $"can't convert {Kind(v)} to Proc ({Kind(v)}#to_proc gives {ClassOf(converted).Real().Label})");
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Value ProcVal(Proc p) => p == null ? Nil : new(p);

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static Proc Yb(Proc p) => p ?? NoBlk();

    static Proc NoBlk() => throw NoBlock("no block given (yield)");

    internal static RubyError NoBlock(string message) => JumpErr(message, "noreason", Nil);

    static RubyError JumpErr(string message, string reason, Value value)
    {
        var e = Err(CLocalJump, message);
        IvPut(e.Exc, "@exit_value", value);
        IvPut(e.Exc, "@reason", RSymbol.Get(reason));
        return e;
    }

    static Code FindSuper(Value self, Code home) => FindSuper(ClassOf(self), home);

    static Code FindSuper(RClass c, Code home) =>
        home.Refs == null && home.Owner is not Refinement
            ? (AfterAlias(c, home) ? c.FindAfter(home.Alias.In, home.Name, home.Repeat) : c.FindAfter(home.CopiedFrom ?? home.Owner, home.Name, home.Repeat))
                ?? (home.Name != null && OnlyBound(c, home) ? c.Find(home.Name) : null)
            : Refinements.Super(c, home);

    /// <summary>
    /// Whether a super in an alias goes on after the module that has the alias, as its method is from one that comes earlier, such as
    /// one that is prepended to it. After that one the alias itself would be next, forever. In a class CRuby does just that.
    /// </summary>
    internal static bool AfterAlias(RClass c, Code home)
    {
        if (home.Alias is not { In: { IsMod: true } place })
            return false;
        var owner = home.CopiedFrom ?? home.Owner;
        if (owner == place)
            return false;
        var all = c.Ancestors();
        int at = Array.IndexOf(all, place);
        return at >= 0 && Array.IndexOf(all, owner, at) < 0;
    }

    /// <summary>
    /// If it is a method of a module that the class does not include. Method#bind gives it to an object all the same, and a super
    /// in it then starts at the object's own class.
    /// </summary>
    internal static bool OnlyBound(RClass c, Code home)
    {
        var owner = home.Owner is Refinement r ? r.Target : home.CopiedFrom ?? home.Owner;
        return owner is { IsMod: true } && !c.Is(owner) && !AfterAlias(c, home);
    }

    [CompiledCode(1)]
    public static Code SuperM(Value self, Code home)
    {
        if (KnownSuper(self, home) is { } known)
            return WithTrace(known, traced == 0 || !IsBuiltIn(home));
        int epoch = Volatile.Read(ref MethodEpoch); // before looking: a change from now on makes what is found stale again
        if (FindSuper(self, home) is { } sm)
        {
            if (sm is LazyCode lz)
                sm = lz.Real();
            SuperCache.Keep(home, ClassOf(self), epoch, sm);
            return WithTrace(sm, traced == 0 || !IsBuiltIn(home));
        }
        if (home.Name == null)
            throw Err(CNoMethodError, "super called outside of method");
        var owner = home.Owner is Refinement r ? r.Target : home.Owner;
        if (!owner.IsMod && !ClassOf(self).Is(owner))
            throw Err(
                CTypeError,
                $"self has wrong type to call super in this context: {ClassOf(self).Real().Label} (expected {Inspect(owner)})"
            );
        if (ClassOf(self).Find("method_missing") is { } mm && !IsFirst(mm, CBasic))
            return new Missing(home.Name, mm, Missing.Reason.Super);
        return new NoSuperMethod(home.Name);
    }

    /// <summary>For a super without an argument list in a block: the block does not know the arguments of a method made of it.</summary>
    [CompiledCode(1)]
    public static void ZSuper(Code home)
    {
        if (home is ProcMethod)
            throw Err(
                CRuntimeError,
                "implicit argument passing of super from method defined by define_method() is not supported."
                    + " Specify all arguments explicitly."
            );
    }

    /// <summary>For a redo before the body of its block. CRuby ends the program with this message when it gets there.</summary>
    [CompiledCode(1)]
    public static void NoRedo() => throw Err(CSyntaxError, "unexpected redo");

    [CompiledCode(1)]
    public static bool SuperDef(Value self, Code home)
    {
        if (home.Refs == null || home.Owner is Refinement)
            return KnownSuper(self, home) != null || FindSuper(self, home) != null;
        // as in CRuby, a method that only a refinement has does not count, although super would call it
        return Refinements.Super(ClassOf(self), home, false) != null;
    }

    [ThreadStatic]
    static int context;
    static int contexts;

    internal static int NewContext() => Interlocked.Increment(ref contexts);

    /// <summary>
    /// Identifies the running fiber, or the thread outside of any. Each has a stack of its own, which no jump can leave.
    /// Numbers are not used again, unlike those of .NET threads.
    /// </summary>
    public static int Context
    {
        [MethodImpl(256)]
        get => context != 0 ? context : context = NewContext();
        internal set => context = value;
    }

    /// <summary>A break in a block: ends the call that the block was given to, or just the block if it is a lambda.</summary>
    [CompiledCode(1)]
    public static Value Break(Proc block, Value v)
    {
        if (block.Lambda)
            return v;
        block = block.CopyOf ?? block;
        if (block.Dead || block.Context != Context)
            throw JumpErr("break from proc-closure", "break", v);
        return new(new UnwObj { Tag = block, V = v });
    }

    /// <summary>A return in a block, to the method or lambda around it.</summary>
    [CompiledCode(1)]
    public static Value Return(Env target, Value v)
    {
        if (target.Dead || target.Context != Context)
            throw JumpErr("unexpected return", "return", v);
        return new(new UnwObj { Tag = target, V = v });
    }

    static readonly object leaving = new();

    /// <summary>What the body of class << self gives to the method around it, to return a value from there.</summary>
    [CompiledCode(7)]
    public static Value LeaveBody(Value v) => new(new UnwObj { Tag = leaving, V = v });

    [CompiledCode(7)]
    public static bool LeavesBody(Value v) => v.O is UnwObj { Tag: var tag } && tag == leaving;

    static readonly object breaking = new(),
        nexting = new();

    /// <summary>The same for a break or next in the body of a class, which belongs to the loop or block around it.</summary>
    [CompiledCode(15)]
    public static Value LeaveLoop(Value v, bool next) => new(new UnwObj { Tag = next ? nexting : breaking, V = v });

    [CompiledCode(15)]
    public static bool LeavesLoop(Value v, bool next) => v.O is UnwObj { Tag: var tag } && tag == (next ? nexting : breaking);

    /// <summary>A return in code given to eval that has no method around it.</summary>
    [CompiledCode(1)]
    public static void NoReturn() => throw JumpErr("unexpected return", "return", Nil);

    /// <summary>A running call of Comparable#==. No throw finds it, because no program has its tag.</summary>
    sealed record EqualFrame(Value A, Value B, EqualFrame Around, CatchFrame Outer) : CatchFrame(EqualTag, Outer)
    {
        public readonly int Depth = Around == null ? 0 : Around.Depth + 1;
    }

    static readonly Value EqualTag = new(new RObject(null));

    /// <summary>Comparable#between?, at once for two Integers or two Floats.</summary>
    [BuiltinFrame("Comparable#between?")]
    sealed class Between : M2
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool? Quick(Value s, Value from, Value to) =>
            BopRedef ? null
            : s.O == null && from.O == null && to.O == null ? s.N >= from.N && s.N <= to.N
            : s.IsFlo && from.IsFlo && to.IsFlo && !double.IsNaN(s.D + from.D + to.D) ? s.D >= from.D && s.D <= to.D
            : null;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw2(Value s, Proc b, Value from, Value to) => Quick(s, from, to) ?? Send(s, "__between?", from, to);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACall2(Value s, Proc b, Value from, Value to) =>
            Quick(s, from, to) ?? await ClassOf(s).Find("__between?").ACall2(s, null, from, to);
    }

    /// <summary>Comparable#==. When &lt;=&gt; asks == about the same two objects again, the outermost call is false.</summary>
    [BuiltinFrame("Comparable#==")]
    sealed class ComparableEqual : M1
    {
        static readonly Site order = new("<=>") { Fcall = true };

        static EqualFrame Enter(Value a, Value b)
        {
            var c = Catches;
            while (c is not (null or EqualFrame))
                c = c.Outer;
            var around = (EqualFrame)c;
            // Far down it looks only now and then, or deeply nested objects would take quadratic time. An endless recursion meets such a call, too.
            if (around != null && (around.Depth < 64 || System.Numerics.BitOperations.IsPow2(around.Depth)) && Running(around, a, b) is { } outermost)
                throw new Unwind(outermost, false);
            var mine = new EqualFrame(a, b, around, Catches);
            Catches = mine;
            return mine;
        }

        static EqualFrame Running(EqualFrame e, Value a, Value b)
        {
            for (bool again = false; ; e = e.Around)
            {
                again |= Same(e.A, a) && Same(e.B, b);
                if (e.Around == null)
                    return again ? e : null;
            }
        }

        static Value Result(Value r, Value a, Value b) => r.O == null ? r.N == 0 : !r.IsNil && SortResult(r, a, b) == 0;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value a, Proc block, Value b)
        {
            if (Same(a, b))
                return true;
            var mine = Enter(a, b);
            Value r;
            try
            {
                r = Un(Look(order, a).Call1(a, null, b));
            }
            catch (Unwind u) when ((object)mine == u.Tag)
            {
                return false;
            }
            finally
            {
                Catches = mine.Outer;
            }
            return Result(r, a, b);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACall1(Value a, Proc block, Value b)
        {
            if (Same(a, b))
                return true;
            var mine = Enter(a, b);
            Value r;
            try
            {
                r = Un(await Look(order, a).ACall1(a, null, b));
            }
            catch (Unwind u) when ((object)mine == u.Tag)
            {
                return false;
            }
            finally
            {
                Catches = mine.Outer;
            }
            return Result(r, a, b);
        }
    }

    [MethodImpl(256)]
    [CompiledCode(1)]
    public static bool IsUnw(Value v) => v.O != null && v.O.GetType() == typeof(UnwObj);

    [CompiledCode(1)]
    public static bool UnwFor(Value v, object tag) => ((UnwObj)v.O).Tag == tag;

    [CompiledCode(1)]
    public static Value UnwVal(Value v) => ((UnwObj)v.O).V;

    [MethodImpl(256)]
    public static Value Un(Value v) => IsUnw(v) ? UnThrow(v) : v;

    /// <summary>
    /// For the jump that a call with <paramref name="given"/> as its block has returned. A method may only return it, too, if
    /// that is the block it was called with itself, or a PackedBlock for it. Otherwise its caller does not expect one, so it has to be thrown.
    /// </summary>
    [CompiledCode]
    public static Value JumpFrom(Value jump, Proc given, Proc own) =>
        given != null && (given == own || given is PackedBlock packed && packed.Of == own) ? jump : UnThrow(jump);

    // Break and Return made sure that the target is running, further down this stack.
    static Value UnThrow(Value v)
    {
        var u = (UnwObj)v.O;
        throw new Unwind(u.Tag, u.V);
    }

    [CompiledCode(1)]
    public static bool UnwindsTo(object e, object tag) => e is Unwind u && u.Tag == tag;

    [CompiledCode(1)]
    public static Value Unwound(object e) => ((Unwind)e).V;

    [StackTraceHidden]
    [CompiledCode(1)]
    public static void Rethrow(Exception e)
    {
        if (e == null)
            return;
        if (e is RubyError { Thrown: false } error)
            error.ThrowNow(true);
        EndThrow(e, false);
        if (e is Unwind)
            throw e; // nobody asks where it has been
        if (e is RubyError known && known.CountThrow())
        {
            known.Caught();
            known.ThrowNow(true);
        }
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e);
    }

    [CompiledCode(1)]
    public static Value ExcVal(Exception e)
    {
        NoteFreeStack();
        var x = ErrorFrom(e);
        CurError = x;
        NoteRescue(x);
        EndThrow(e);
        return x;
    }

    /// <summary>The Ruby object for an exception. Throws Unwind again, which is not an error.</summary>
    static RObject ErrorFrom(Exception e)
    {
        var x = e switch
        {
            RubyError r => r.Exc,
            Unwind => null,
            _ when ErrorOf(e) is { } known => known,
            InvalidCastException or NullReferenceException => MkExc(
                CTypeError,
                "no implicit conversion (" + NameText.Plain(e.Message) + ")"
            ),
            DivideByZeroException => MkExc(CZeroDiv, "divided by 0"),
            Loupe.RxTimeout => MkExc((RClass)CRegexp.K["TimeoutError"].O, e.Message),
            IndexOutOfRangeException => MkExc(CArgumentError, "wrong number of arguments"),
            OutOfMemoryException or OverflowException => MkExc(
                CNoMem ?? CStandardError,
                "failed to allocate memory"
            ),
            IOException or UnauthorizedAccessException => SystemError(e, "- " + NameText.Plain(e.Message)).Exc,
            _ => MkExc(CStandardError, "[internal] " + e.GetType().Name + ": " + NameText.Plain(e.Message)),
        };
        if (x == null)
            Rethrow(e);
        if (e is not RubyError && x is not NetObject)
        {
            FromNet(e, x);
            SetCause(x);
            TraceRaise(x);
        }
        return x;
    }

    /// <summary>Makes an exception $!, for rb_set_errinfo and the like.</summary>
    public static void SetError(Exception e)
    {
        if (e is not Unwind)
            CurError = ErrorFrom(e);
    }

    [CompiledCode(1)]
    public static bool RescueMatch(Value list, Value exc)
    {
        if (list.O is RArray a)
        {
            foreach (var c in a.ToArray())
                if (RescueMatch(c, exc))
                    return true;
            return false;
        }
        return list.O is RClass k
            ? (caseEqRedefined || k.Class != CClass && k.Class != CModule) && k.Class.Find("===") is { } own && !IsFirst(own, CModule)
                ? Truthy(own.Traced().Call1(list, null, exc))
                : ClassOf(exc).Is(k)
            : throw Err(CTypeError, "class or module required for rescue clause");
    }

    [CompiledCode(1)]
    public static bool IsStdErr(Value e) => ClassOf(e).Is(CStandardError);

    /// <summary>A rescue has taken the exception.</summary>
    [CompiledCode]
    public static void Rescued(Value exc)
    {
        ThreadObj.Rescued();
        if (Traces(TraceEvents.rescue))
            Trace(TraceEvents.rescue, Nil, null, null, 0, error: exc.O as RObject);
    }

    public static Value Send(Value r, string n, params Value[] a) =>
        Resolve(r, n, true, false).CallN(r, null, a);

    [CompiledCode(1)]
    public static bool CaseEq(Value pat, Value v)
    {
        // a String, Regexp or class of a class of its own, a singleton class or a subclass, may have another ===
        var o = pat.O;
        if (caseEqRedefined)
            return CallCaseEq(pat, v);
        if (o is RClass k)
            return k.Class == CClass || k.Class == CModule ? ClassOf(v).Is(k) : CallCaseEq(pat, v);
        if (o == null || o is RSymbol || o is RString s && s.Class == CString)
            return Eq(pat, v);
        if (o == NilO || o == TrueO || o == FalseO)
            return o == v.O;
        return o is RRegexp r && r.Class == CRegexp ? RegexpCaseEq(r, v) : Truthy(Send(pat, "===", v));
    }

    static bool CallCaseEq(Value pat, Value v) =>
        pat.O is RClass k && k.Class.Find("===") is { } own && IsFirst(own, CModule) ? ClassOf(v).Is(k) : Truthy(Send(pat, "===", v));

    static bool RegexpCaseEq(RRegexp r, Value v)
    {
        if (v.O is RSymbol ys)
            v = SymStr(ys);
        if ((v.O is RObject ? TryStrItself(v) : v.O) is not RString rs)
        {
            LastMatch = Nil;
            return false;
        }
        return RxMatch(r, rs, 0) != null;
    }

    [CompiledCode(1)]
    public static bool CaseSplat(Value l, Value v)
    {
        foreach (var p in ToA(l).ToArray())
            if (CaseEq(p, v))
                return true;
        return false;
    }

    public static bool MethDef(Value r, string n, bool f)
    {
        var m = ClassOf(r).Find(n);
        return m != null && (f || m.V == Vis.Public) && !m.Unimplemented;
    }

    [CompiledCode(1)]
    public static bool DefdM(Value r, string n, bool f) =>
        f && OwnRespondTo(r) is { } own
            ? AskRespondTo(own, r, n)
            : MethDef(r, n, f)
                || ClassOf(r).Find("respond_to_missing?") is { } q
                    && !IsFirst(q, CKernel)
                    && Truthy(q.Traced().CallN(r, null, [RSymbol.Get(n), f]));

    [CompiledCode(1)]
    public static Value StrV(string s) => shared.GetOrAdd(s, x => new RString(x) { Frozen = true });

    static readonly ConcurrentDictionary<string, RString> shared = new();

    [CompiledCode(15)]
    public static Value FileLit(string s) => new RString(s).AsLiteral();

    [CompiledCode(1)]
    public static void AliasM(Code from, string n, string o) => Alias(DefineeOf(from), n, o);

    [CompiledCode(1)]
    public static RClass SingV(Value v) => Sing(v);

    [CompiledCode(1)]
    public static void SetLambda(Proc p) => p.Lambda = true;

    [CompiledCode(1)]
    public static void UndefM(Code from, string n) => Undefine(DefineeOf(from), n);

    [CompiledCode(1)]
    public static Value BigLit(string s) => Big(BigInteger.Parse(s));

    [CompiledCode(1)]
    public static void NotSupported(string s) => throw Err(CNotImpl, s);
}
