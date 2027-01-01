using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Boule.Runtime;

namespace Boule.CApi;

/// <summary>
/// The objects that C knows, each by the address of a slot in native memory. An object keeps its slot for as long as it lives, whoever keeps it
/// alive. docs/architecture.md has the rules, "Objects in C".
/// </summary>
static unsafe class Handles
{
    // A slot begins like CRuby's struct RBasic, and for a DataObject like RTypedData or RData, because macros of ruby.h read those fields. The rest is ours.
    internal const int Size = 64;
    const int Flags = 0,
        Klass = 8,
        Born = 16, // when C first saw the object, by clock. A DataObject has it itself: C may write dmark here
        Pin = 40, // the GCHandle that keeps the bytes of a string in place
        Index = 48, // where Held has it
        Round = 52, // the last one that kept it
        Handle = 56; // a weak GCHandle

    const int ChunkSize = 1 << 18; // also its alignment
    static readonly HashSet<nint> chunks = [];
    static byte* fresh,
        end;
    static readonly Stack<nint> free = new();
    static readonly List<nint> used = [];

    /// <summary>Slots by the identity of the object, with open addressing. An object has no field for this: every program would pay for it.</summary>
    static nint[] table = new nint[1024];
    static int swept; // slots in use after the last sweep

    [MethodImpl(256)]
    static ref T At<T>(byte* slot, int offset)
        where T : unmanaged => ref *(T*)(slot + offset);

    [MethodImpl(256)]
    static RBasic Target(byte* slot) => Unsafe.As<RBasic>(GCHandle.FromIntPtr(At<nint>(slot, Handle)).Target);

    // ---- calls into C

    /// <summary>One call of a C function by the program.</summary>
    sealed class Frame
    {
        public ExtensionCode Code;
        public int Start; // its part of Held
        public long Began; // by clock

        /// <summary>C was called again meanwhile, by the same thread.</summary>
        public bool Nested;

        /// <summary>The thread had the lock before, and keeps it: the API ran Ruby code without an Outside, or this is during Collect.</summary>
        public bool HadLock;

        public long Left = long.MaxValue; // when it called Ruby code; not while C runs

        /// <summary>What nothing else keeps alive any more, but C may have in a variable. With the number for `passed`.</summary>
        public Dictionary<RBasic, int> Extra;
    }

    /// <summary>What a thread has in C.</summary>
    sealed class Context
    {
        /// <summary>Every object that C has seen since the outermost call, so that its variables can refer to it.</summary>
        public (RBasic Object, nint Slot)[] Held = new (RBasic, nint)[256];
        public int Count;
        public readonly List<Frame> Frames = [new Frame()];
        public int Depth;
        public readonly Thread Thread = Thread.CurrentThread;
    }

    [ThreadStatic]
    static Context current;

    /// <summary>Whether this thread runs a dfree.</summary>
    [ThreadStatic]
    internal static bool Frees;

    static readonly List<Context> contexts = [];
    static int callers; // threads that are in C, or in Ruby code that C called

    /// <summary>Counts calls into C and back. A call that was already suspended when C first saw an object cannot have it in a variable.</summary>
    static long clock;

    /// <summary>
    /// When a thread last used a struct that another one had used before. Two calls that pass something to each other through a struct both have to use one, and the
    /// second does it while the first is running or later.
    /// </summary>
    static long shared = -1;

    /// <summary>What C has seen in calls that are over. It may have stored any of it, which its mark functions will tell.</summary>
    static readonly List<RBasic> recent = [];
    static int round = 1;
    static long recentBytes;

    /// <summary>
    /// What was in Extra of calls that are over, which may have stored it. The number says how many times in a row the mark functions did not mention it, and C
    /// did not use it either. With several threads there is always another call that could have it, and after that one the next, so this must end.
    /// </summary>
    static readonly Dictionary<RBasic, int> passed = new(ReferenceEqualityComparer.Instance);
    const int MostPassed = 2;

    /// <summary>A function of an extension is called. Only the thread that has the lock may use this class.</summary>
    internal static void Enter(ExtensionCode code)
    {
        bool had = ExtensionLock.Take();
        var c = current ?? Begin();
        if (ChecksLock)
            CheckLeft(c);
        if (c.Depth == c.Frames.Count)
            c.Frames.Add(new Frame());
        clock++;
        if (c.Depth == 0)
            callers++;
        else
            c.Frames[c.Depth - 1].Nested = true;
        var f = c.Frames[c.Depth++];
        (f.Code, f.Start, f.Began, f.Left, f.Nested, f.HadLock) = (code, c.Count, clock, long.MaxValue, false, had);
    }

    /// <summary>How many functions of C this thread is in.</summary>
    internal static int Depth => current.Depth;

    /// <summary>Whether this thread runs C now, and not in rb_nogvl. C can ask that in a thread that Ruby does not know.</summary>
    internal static bool InC => Frees || current is { Depth: > 0 } c && c.Frames[c.Depth - 1].Left == long.MaxValue;

    /// <summary>The extension that is running: every call of the API comes from it.</summary>
    internal static ExtensionCode Code => current.Frames[current.Depth - 1].Code;

    [MethodImpl(8)]
    static Context Begin()
    {
        contexts.RemoveAll(c => !c.Thread.IsAlive);
        contexts.Add(current = new Context());
        return current;
    }

    /// <summary>C has returned, and its result has been converted.</summary>
    internal static void Exit()
    {
        SeenString.Forget();
        var c = current;
        var f = c.Frames[--c.Depth];
        bool had = f.HadLock; // Collect can use the frame again
        for (int i = f.Start; i < c.Count; i++)
        {
            var o = c.Held[i].Object;
            if (Remember(o, (byte*)c.Held[i].Slot) && o is RString s)
                recentBytes += s.L;
            c.Held[i] = default;
        }
        c.Count = f.Start;
        if (f.Extra != null)
            foreach (var (o, times) in f.Extra) // C can have stored it before it returned
                AddOnce(passed, o, times);
        f.Extra = null;
        if (c.Depth == 0)
            callers--;
        try
        {
            if (wanted)
            {
                wanted = false;
                Collect(true);
            }
            else if (
                recent.Count >= recentLimit
                || recentBytes > 64 << 20
                || deaths >= 256
                || NativeMemoryUse.IsOver
                || pinnedBytes > pinnedLimit
                || --untilLook <= 0 && IsTime()
                || Stress
            )
                Collect(false);
        }
        finally
        {
            SeenString.Forget(); // Collect runs C as well
            if (!had)
                ExtensionLock.Release();
        }
    }

    static bool wanted;

    /// <summary>For GC.start: frees all that is dead, also what C has seen a moment ago.</summary>
    internal static void CollectAll()
    {
        Enter(null);
        wanted = true;
        Exit();
    }

    static int collections;

    /// <summary>
    /// .NET has collected since the last time, so there may be dead objects. A struct can own something scarce, such as a connection to a database, that nobody
    /// counts. Not if there are many structs and little is new: each is asked.
    /// </summary>
    static bool IsTime()
    {
        untilLook = 64;
        return GC.CollectionCount(0) != collections && (recent.Count + deaths) * 8L >= data.Count;
    }

    static int untilLook; // calls

    static void AddOnce(Dictionary<RBasic, int> all, RBasic o, int times)
    {
        ref int now = ref CollectionsMarshal.GetValueRefOrAddDefault(all, o, out bool known);
        if (!known || times < now)
            now = times;
    }

    static bool Remember(RBasic o, byte* slot)
    {
        if (At<int>(slot, Round) == round)
            return false;
        At<int>(slot, Round) = round;
        recent.Add(o);
        return true;
    }

    /// <summary>C calls something that can run Ruby code: other threads may enter C meanwhile.</summary>
    internal static void Leave()
    {
        var c = current;
        // A free function runs in Collect, after a function of C has returned: the one around that is in Ruby code already, or there is none
        if (c.Depth > 0 && !Frees)
            c.Frames[c.Depth - 1].Left = ++clock;
        SeenString.Forget();
        ExtensionLock.Release();
    }

    internal static void Return()
    {
        ExtensionLock.Take();
        var c = current;
        if (c.Depth > 0 && !Frees)
            c.Frames[c.Depth - 1].Left = long.MaxValue;
    }

    // ---- objects and slots

    /// <summary>The slot of an object that C gets to see.</summary>
    [MethodImpl(256)]
    internal static byte* Of(RBasic o)
    {
        if (ChecksLock)
            CheckLock();
        var slot = Find(o);
        if (slot == null)
            slot = Add(o);
        Hold(o, slot);
        return slot;
    }

    /// <summary>The object that C means.</summary>
    [MethodImpl(256)]
    internal static RBasic Object(ulong value)
    {
        if (ChecksLock)
            CheckLock();
        var o = Target((byte*)value);
        if (o is null)
            Gone(value);
        if (o is DataObject || RT.Threads) // with threads, `passed` has to know what C uses
            Hold(o, (byte*)value);
        return o;
    }

    /// <summary>Also a program with one thread, which takes no lock, shows with this where the API converts a VALUE inside an Outside.</summary>
    static void CheckLock()
    {
        if (!InC && marks == null)
            Environment.FailFast("a VALUE is converted while other threads may be in C");
    }

    /// <summary>Ruby code runs inside an Outside. Otherwise a thread that it waits for could not use C.</summary>
    static void CheckLeft(Context c)
    {
        if (c.Depth > 0 && !Frees && marks == null && c.Frames[c.Depth - 1].Left == long.MaxValue)
            Environment.FailFast("the API ran Ruby code without giving the lock away");
    }

    static void Gone(ulong value) =>
        throw new InvalidOperationException($"a C extension used the object 0x{value:x} after the last reference to it was gone");

    [MethodImpl(256)]
    static void Hold(RBasic o, byte* slot)
    {
        var c = current;
        uint i = At<uint>(slot, Index);
        if (i < (uint)c.Count && c.Held[i].Object == o)
            return;
        Hold(c, o, slot);
    }

    [MethodImpl(8)]
    static void Hold(Context c, RBasic o, byte* slot)
    {
        if (c.Count == c.Held.Length)
            Array.Resize(ref c.Held, c.Count * 2);
        At<int>(slot, Index) = c.Count;
        c.Held[c.Count++] = (o, (nint)slot);
        if (o is DataObject d && d.User != c.Thread.ManagedThreadId)
        {
            if (d.User != 0)
                shared = clock;
            d.User = c.Thread.ManagedThreadId;
        }
        // What Ruby code can change without C's knowledge. An object gets it anew in each call
        Describe(slot, o);
    }

    /// <summary>C, or Ruby code that it called, has changed something that the flags tell.</summary>
    internal static void Refresh(byte* slot) => Describe(slot, Target(slot));

    static void Describe(byte* slot, RBasic o)
    {
        ulong own = o is DataObject ? At<ulong>(slot, Flags) & Layout.UserFlags : 0;
        At<ulong>(slot, Flags) = Layout.FlagsOf(o) | own;
        At<nint>(slot, Klass) = OfClass(o.Class);
    }

    static RClass lastClass;
    static nint lastClassSlot;

    /// <summary>A class lives as long as its objects, so nobody has to hold it for them.</summary>
    static nint OfClass(RClass k)
    {
        if (k == lastClass)
            return lastClassSlot;
        var slot = Find(k);
        if (slot == null)
        {
            slot = Add(k);
            At<ulong>(slot, Flags) = Layout.FlagsOf(k);
            if (k.Class != null)
                At<nint>(slot, Klass) = OfClass(k.Class);
        }
        lastClass = k;
        return lastClassSlot = (nint)slot;
    }

    static byte* Find(RBasic o)
    {
        var t = table;
        for (int i = RuntimeHelpers.GetHashCode(o) & t.Length - 1; ; i = i + 1 & t.Length - 1)
        {
            var slot = (byte*)t[i];
            if (slot == null || Target(slot) == o)
                return slot;
        }
    }

    [MethodImpl(8)]
    static byte* Add(RBasic o)
    {
        // Not while Collect goes through `data`: a mark function that raises makes an exception
        if (marks == null && used.Count >= Math.Max(8192, 2 * swept))
            Sweep();
        if (used.Count * 2 >= table.Length)
            Rebuild(table.Length * 2);
        byte* slot;
        if (free.TryPop(out var p))
        {
            slot = (byte*)p;
            var handle = GCHandle.FromIntPtr(At<nint>(slot, Handle));
            handle.Target = o;
            At<ulong>(slot, Flags) = 0;
        }
        else
        {
            if (fresh == end)
            {
                fresh = (byte*)NativeMemory.AlignedAlloc(ChunkSize, ChunkSize);
                NativeMemory.Clear(fresh, ChunkSize);
                end = fresh + ChunkSize;
                chunks.Add((nint)fresh);
            }
            slot = fresh;
            fresh += Size;
            // also finds an object that waits for its finalizer: C can still have it, and then it lives on
            At<nint>(slot, Handle) = GCHandle.ToIntPtr(GCHandle.Alloc(o, GCHandleType.WeakTrackResurrection));
        }
        used.Add((nint)slot);
        Insert(table, slot, o);
        if (o is DataObject d)
        {
            d.Slot = slot;
            d.Born = clock;
            data.Add((nint)slot);
        }
        else
            At<long>(slot, Born) = clock;
        return slot;
    }

    static void Insert(nint[] t, byte* slot, RBasic o)
    {
        int i = RuntimeHelpers.GetHashCode(o) & t.Length - 1;
        while (t[i] != 0)
            i = i + 1 & t.Length - 1;
        t[i] = (nint)slot;
    }

    static void Rebuild(int size)
    {
        var t = new nint[size];
        foreach (var slot in used)
            if (Target((byte*)slot) is { } o)
                Insert(t, (byte*)slot, o);
        table = t;
    }

    /// <summary>Takes back the slots of objects that .NET has collected.</summary>
    static void Sweep()
    {
        int n = 0;
        pinnedBytes = 0;
        foreach (var p in CollectionsMarshal.AsSpan(used))
        {
            var slot = (byte*)p;
            var (handle, pin) = (At<nint>(slot, Handle), At<nint>(slot, Pin)); // making one takes longer than all the rest
            var bytes = pin == 0 ? default : GCHandle.FromIntPtr(pin);
            if (Target(slot) != null)
            {
                used[n++] = p;
                if (pin != 0)
                    pinnedBytes += Unsafe.As<byte[]>(bytes.Target)?.Length ?? 0; // null: from who had the slot before
                continue;
            }
            if (pin != 0)
                bytes.Target = null;
            NativeMemory.Clear(slot, Size);
            (At<nint>(slot, Handle), At<nint>(slot, Pin)) = (handle, pin);
            free.Push(p);
        }
        CollectionsMarshal.SetCount(used, n);
        data.RemoveAll(p => Target((byte*)p) == null); // before something else gets the slot
        swept = n;
        Rebuild(Math.Max(1024, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)n * 4)));
    }

    // ---- bytes of strings

    const long LeastPinned = 64 << 20;

    /// <summary>What the pins keep, also after the string has died, until the next sweep.</summary>
    static long pinnedBytes,
        pinnedLimit = LeastPinned;

    /// <summary>
    /// The address of a string's bytes, with a zero after them. It stays valid until the string gets other bytes or dies, as in CRuby: C may keep
    /// it for as long as it keeps the string.
    /// </summary>
    internal static byte* Bytes(byte* slot, RString s) => Pinned(slot, s.BytesInPlace());

    internal static byte* Pinned(byte* slot, byte[] all)
    {
        ref nint pin = ref At<nint>(slot, Pin);
        if (pin == 0)
            pin = GCHandle.ToIntPtr(GCHandle.Alloc(null, GCHandleType.Pinned));
        var handle = GCHandle.FromIntPtr(pin);
        var before = Unsafe.As<byte[]>(handle.Target);
        if (before != all)
        {
            handle.Target = all;
            pinnedBytes += all.Length - (before?.Length ?? 0);
        }
        return (byte*)handle.AddrOfPinnedObject();
    }

    // ---- what the structs of C mention

    static readonly List<nint> data = [];
    static readonly ConcurrentQueue<DataObject> died = new();
    static int deaths; // since the last look at them
    const int LeastSlots = 65536,
        MostTimes = 2; // slotLimit: then the program waits for .NET
    static int recentLimit = 4096,
        slotLimit = LeastSlots;

    /// <summary>For tests: check that nothing here is used while other threads may be in C, and that they may be there while Ruby code runs. .NET compiles the checks away if it is false.</summary>
    static readonly bool ChecksLock = Environment.GetEnvironmentVariable("BOULE_CAPI_STRESS") == "1";

    /// <summary>For tests: look at everything after every call.</summary>
    internal static bool Stress = ChecksLock;

    /// <summary>Addresses of variables of C, from rb_gc_register_address.</summary>
    static readonly List<nint> variables = [];
    static RBasic[] roots = [];
    static readonly HashSet<RBasic> permanent = new(ReferenceEqualityComparer.Instance);

    internal static void AddVariable(nint address) => variables.Add(address);

    internal static void RemoveVariable(nint address) => variables.Remove(address);

    internal static void KeepForever(RBasic o) => permanent.Add(o);

    /// <summary>The object of a VALUE, for something in .NET that keeps it alive.</summary>
    internal static RBasic PeekForMark(ulong value) => Target((byte*)value);

    static List<RBasic> marks;

    /// <summary>What the mark functions have mentioned, until it is in all the objects: C can have moved it from one struct to another.</summary>
    static readonly List<(DataObject Object, RBasic[] Marked)> found = [];

    /// <summary>A mark function mentions a VALUE.</summary>
    internal static void Mark(ulong value)
    {
        if (Layout.IsObject(value) && Target((byte*)value) is { } o)
            marks.Add(o);
    }

    /// <summary>The same for a number that may be no VALUE at all.</summary>
    internal static void MarkMaybe(ulong value)
    {
        if (PeekMaybe(value) != null)
            Mark(value);
    }

    /// <summary>The object, if the number is the VALUE of one.</summary>
    internal static RBasic PeekMaybe(ulong value) =>
        Layout.IsObject(value) && value % Size == 0 && chunks.Contains((nint)(value & ~(ulong)(ChunkSize - 1))) && At<nint>((byte*)value, Handle) != 0
            ? Target((byte*)value)
            : null;

    /// <summary>Puts what the struct mentions into marks.</summary>
    static void Ask(DataObject d)
    {
        var mark = d.Untyped ? Layout.MarkOf(d.Slot) : d.Mark;
        if (mark == 0 || Layout.DataOf(d.Slot) is not (not 0 and var at))
            return;
        if (d.HasPlaces)
            for (var place = (nint*)mark; *place != -1; place++)
                Mark(*(ulong*)(at + *place));
        else
            d.Code.Call(mark, at);
    }

    /// <summary>The objects that a struct mentions now. Marked has those of some time ago.</summary>
    internal static RBasic[] ReferencesOf(DataObject d)
    {
        if (d.Slot == null)
            return [];
        CallFrame.Enter(null, null);
        Enter(d.Code);
        var others = marks; // not null if a mark function asks
        try
        {
            marks = [];
            Ask(d);
            return [.. marks];
        }
        finally
        {
            marks = others;
            Exit();
            CallFrame.Exit();
            GC.KeepAlive(d); // else its struct may be freed meanwhile
        }
    }

    internal static void Died(DataObject d)
    {
        died.Enqueue(d);
        Interlocked.Increment(ref deaths);
    }

    /// <summary>
    /// Asks all mark functions which objects their structs mention. Until now everything that C has seen since the last time was kept; now only
    /// what they mention is. It costs as much as there are objects of C, so it happens after about as many new ones.
    /// </summary>
    /// <param name="all">Whether to look for dead objects at once.</param>
    static void Collect(bool all)
    {
        if (marks != null)
            return; // a mark or free function called back
        collections = GC.CollectionCount(0);
        List<DataObject> dying = [];
        Exception error = null;
        int count = current.Count;
        try
        {
            marks = [];
            dying = Dying();
            int n = 0,
                total = 0,
                known = data.Count;
            for (int i = 0; i < known; i++) // what a mark function makes comes after these
            {
                var p = data[i];
                var slot = (byte*)p;
                if (Target(slot) is not DataObject d || d.Slot != slot)
                    continue;
                data[n++] = p;
                if (At<int>(slot, Round) == round)
                    d.Returns = 0;
                marks.Clear();
                try
                {
                    Ask(d);
                }
                catch (Exception e)
                {
                    error ??= e;
                    marks.AddRange(d.Marked); // it has not said all
                }
                found.Add((d, marks.Count == 0 ? [] : [.. marks]));
                total += marks.Count;
            }
            data.RemoveRange(n, known - n);
            marks.Clear();
            foreach (var v in variables)
                Mark(*(ulong*)v);
            Forget(count);

            // from here on, nothing of the extensions runs until all is in place
            int extra = callers > 0 ? KeepForFrames() : 0;
            roots = [.. marks];
            foreach (var (d, marked) in found)
                d.Marked = marked;
            found.Clear();
            PassOn(dying);
            recent.Clear();
            passed.Clear();
            recentBytes = 0;
            FindUsed(dying);
            round++; // what dies from here on has not been seen since
            Bury(dying);

            bool full = all || NativeMemoryUse.IsOver || pinnedBytes > pinnedLimit || used.Count > MostTimes * (long)slotLimit;
            if (full || used.Count > slotLimit && !IsCollecting())
            {
                // .NET sees neither the slots nor the structs, only a few small objects, so it would wait far too long
                int generation = full ? GC.MaxGeneration : 1;
                GC.Collect(generation);
                GC.WaitForPendingFinalizers();
                dying = Dying();
                PassOn(dying);
                FindUsed(dying);
                bool some = dying.Count > 0;
                Bury(dying);
                if (some)
                    GC.Collect(generation); // what only those mentioned
                Sweep();
                if (full)
                {
                    Limit(used.Count);
                    NativeMemoryUse.Collected(extra > 0);
                    pinnedLimit = Math.Max(LeastPinned, 2 * pinnedBytes);
                }
                // Calls of several threads keep things for so long that they are old when they die. Without a look at those, the limit would double each time
                else if (used.Count > slotLimit / 2)
                    CollectMeanwhile();
            }
            if (!full)
                CloseGaps();
            recentLimit = Math.Max(4096, data.Count - extra + total); // those will be gone soon
        }
        finally
        {
            marks = null;
            found.Clear();
            // these two only do something if this has failed
            Forget(count);
            foreach (var d in dying)
                d.Dying = false;
            Bury(dying);
        }
        if (error != null)
            RT.ThrowAgain(error);
    }

    /// <summary>
    /// Has .NET look for old dead objects while the program goes on. Waiting for it would stop all threads, for half a second in a Rails application.
    /// </summary>
    static void CollectMeanwhile()
    {
        (asked, inBackground, lastFull, usedThen) = (true, true, LastFull, used.Count);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
    }

    static bool asked; // for a collection that nobody has seen the end of
    static long lastFull; // the last one before it
    static int usedThen; // slots in use when it was asked for: those that came later may be dead, too, but .NET has not looked at them

    /// <summary>The number of the last collection of all generations that is over. If .NET does none in the background, it does what it is asked for at once.</summary>
    static long LastFull => Math.Max(GC.GetGCMemoryInfo(GCKind.Background).Index, GC.GetGCMemoryInfo(GCKind.FullBlocking).Index);

    /// <summary>Whether CollectMeanwhile has asked for a collection that .NET has not done yet, or only now. Then this takes back the slots, and no other is needed.</summary>
    static bool IsCollecting()
    {
        if (!asked)
            return false;
        if (LastFull == lastFull)
            return true;
        Sweep();
        Limit(Math.Min(used.Count, usedThen));
        return true;
    }

    /// <summary>
    /// A collection in the background moves nothing, so the memory of .NET would grow while about the same objects are in use. When the last one has left more gaps than
    /// objects, this waits for a collection that closes them.
    /// </summary>
    static void CloseGaps()
    {
        if (!inBackground)
            return;
        var info = GC.GetGCMemoryInfo(GCKind.Background);
        if (info.Index < GC.GetGCMemoryInfo(GCKind.FullBlocking).Index || info.FragmentedBytes <= Math.Max(mostGaps, info.HeapSizeBytes / 2))
            return;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        Sweep();
        Limit(used.Count);
        inBackground = false;
        mostGaps = Math.Max(LeastGaps, 2 * GC.GetGCMemoryInfo(GCKind.FullBlocking).FragmentedBytes);
    }

    static bool inBackground; // whether CollectMeanwhile has asked for a collection since the gaps were closed. A program without that is left to .NET
    const long LeastGaps = 32 << 20;
    static long mostGaps = LeastGaps; // some cannot be closed, because objects next to them must stay where they are

    /// <summary>After a sweep that followed a collection of all generations: what is left, <paramref name="count"/>, is in use, so the next one can wait until there is twice as much.</summary>
    static void Limit(int count)
    {
        asked = false;
        slotLimit = Math.Max(LeastSlots, 2 * count);
    }

    /// <summary>
    /// Gives the suspended calls all that C has seen or dropped since the last time, unless a struct still mentions it. Returns how much they have now.
    /// Not a part of Collect: there, .NET would keep all of `mentioned` alive while it collects.
    /// </summary>
    [MethodImpl(8)]
    static int KeepForFrames()
    {
        FindSeen();
        KeepForFrames(roots, marks);
        foreach (var (d, marked) in found)
            KeepForFrames(d.Marked, marked);
        // What is mentioned now goes to the calls only when the structs drop it or die. Those that C cannot have read do not count: they can have died long ago, and
        // PassOn does not know then that these calls have it
        var mentioned = new HashSet<RBasic>(marks, ReferenceEqualityComparer.Instance);
        foreach (var (d, marked) in found)
            if (!d.Dying && d.LastSeen == clock)
                mentioned.UnionWith(marked);
        foreach (var o in recent)
            if (!mentioned.Contains(o))
                KeepForFrames(o, 1);
        foreach (var (o, times) in passed)
            if (times < MostPassed && !mentioned.Contains(o) && Find(o) is var slot && slot != null && At<int>(slot, Round) != round)
                KeepForFrames(o, times + 1);
        int all = 0;
        foreach (var c in contexts)
            for (int i = 0; i < c.Depth; i++)
                all += c.Frames[i].Extra?.Count ?? 0;
        return all;
    }

    /// <summary>
    /// C code that is in the middle of a call can have an object in a variable that it took from a struct. If the struct does not mention it
    /// any more, the call keeps it.
    /// </summary>
    static void KeepForFrames(RBasic[] before, List<RBasic> now) => KeepForFrames(before, CollectionsMarshal.AsSpan(now));

    static void KeepForFrames(RBasic[] before, ReadOnlySpan<RBasic> now)
    {
        if (before.Length == 0 || before.AsSpan().SequenceEqual(now))
            return;
        var still = new HashSet<RBasic>(now.Length, ReferenceEqualityComparer.Instance);
        foreach (var o in now)
            still.Add(o);
        foreach (var o in before)
            if (!still.Contains(o))
                KeepForFrames(o, 1);
    }

    /// <param name="until">Not for calls that began later.</param>
    /// <param name="nestedOnly">Only for calls during which their thread called C again.</param>
    static void KeepForFrames(RBasic o, int times, long until = long.MaxValue, bool nestedOnly = false)
    {
        var slot = Find(o);
        if (slot == null)
            return; // it was freed
        long born = o is DataObject { Born: var b } ? b : At<long>(slot, Born);
        foreach (var c in contexts)
            for (int i = 0; i < c.Depth; i++)
            {
                var f = c.Frames[i];
                if (born > f.Left || f.Began > until || nestedOnly && !f.Nested)
                    continue;
                AddOnce(f.Extra ??= new(ReferenceEqualityComparer.Instance), o, times);
                if (o is DataObject d)
                    d.LastSeen = clock;
            }
    }

    /// <summary>
    /// Finds the structs that C can have read since the last time: those that it has seen, and what they mention. Not all that any struct mentions, since .NET
    /// has not found all dead ones yet.
    /// </summary>
    static void FindSeen()
    {
        var next = new Stack<DataObject>();
        void Look(RBasic o)
        {
            if (o is DataObject d && d.LastSeen != clock)
            {
                d.LastSeen = clock;
                next.Push(d);
            }
        }
        foreach (var o in recent)
            Look(o);
        foreach (var o in passed.Keys)
            Look(o);
        foreach (var o in roots)
            Look(o);
        foreach (var c in contexts)
        {
            for (int i = 0; i < c.Count; i++)
                Look(c.Held[i].Object);
            for (int i = 0; i < c.Depth; i++)
                if (c.Frames[i].Extra is { } extra)
                    foreach (var o in extra.Keys)
                        Look(o);
        }
        while (next.TryPop(out var d))
            foreach (var o in d.Marked.AsSpan())
                Look(o);
    }

    /// <summary>
    /// What dead structs mention goes to the calls that are suspended: one can have read it from another struct, before C moved it to the one that is dead now. That takes
    /// a second call which moved it, by the same thread or by one that uses the same structs, and the first has begun before C could use the dead struct for the last time.
    /// For all other calls this would only keep what is dead, and with several threads there is always some call.
    /// Dead structs can mention each other, and then they return because of this. That must end as well.
    /// </summary>
    static void PassOn(List<DataObject> dying)
    {
        var began = long.MaxValue;
        var nested = false;
        foreach (var c in contexts)
            if (c.Depth > 0)
                (began, nested) = (Math.Min(began, c.Frames[0].Began), nested || c.Frames[0].Nested);
        // A call that has been running for long can pass something to one that has only begun.
        var all = shared >= began;
        if (!all && !nested)
            return;
        foreach (var d in dying)
            if (d.LastSeen >= began && d.Returns < MostPassed)
                foreach (var o in d.Marked)
                    KeepForFrames(o, 1, d.LastSeen, nestedOnly: !all);
    }

    /// <summary>
    /// The data objects that .NET has found dead. Those that died together can refer to each other, and a mark function reads the structs of others, so
    /// they have to be here together.
    /// </summary>
    static List<DataObject> Dying()
    {
        deaths = 0;
        var all = new List<DataObject>();
        int n = died.Count;
        // When n stays the same, the finalizers of all that died with one of the first n have run
        for (int before = 0, tries = 0; n != before; tries++)
        {
            if (tries == 10)
                return all; // the next time will do
            before = n;
            GC.WaitForPendingFinalizers();
            n = died.Count;
        }
        while (n-- > 0 && died.TryDequeue(out var d))
        {
            d.Dying = true;
            all.Add(d);
        }
        return all;
    }

    /// <summary>
    /// Some of them are not dead: C has found one again, through a pointer that does not keep it alive, or a suspended call can have it in a variable. Those and all
    /// that they mention are not Dying any more. A mark function can read the structs of what it mentions.
    /// </summary>
    static void FindUsed(List<DataObject> dying)
    {
        if (dying.Count == 0)
            return;
        var used = new Stack<DataObject>();
        void Look(RBasic o)
        {
            if (o is DataObject { Dying: true } d)
            {
                d.Dying = false;
                used.Push(d);
            }
        }
        foreach (var d in dying)
            if (At<int>(d.Slot, Round) == round)
                Look(d);
        foreach (var c in contexts)
        {
            for (int i = 0; i < c.Count; i++)
                Look(c.Held[i].Object);
            for (int i = 0; i < c.Depth; i++)
                if (c.Frames[i].Extra is { } extra)
                    foreach (var o in extra.Keys)
                        Look(o);
        }
        foreach (var o in roots)
            Look(o);
        foreach (var p in data)
            if (Target((byte*)p) is DataObject { Dying: false } d)
                foreach (var o in d.Marked)
                    Look(o);
        while (used.TryPop(out var d))
            foreach (var o in d.Marked)
                Look(o);
    }

    /// <summary>Calls the free functions of data objects that are gone.</summary>
    /// <param name="dying">Those that are not Dying any more are used again. They come here a second time when they are really dead.</param>
    static void Bury(List<DataObject> dying)
    {
        Exception error = null;
        int count = current.Count;
        foreach (var d in dying)
        {
            if (!d.Dying)
            {
                d.Returns++;
                GC.ReRegisterForFinalize(d);
                continue;
            }
            d.Dying = false;
            var at = Layout.DataOf(d.Slot);
            nint release = d.Untyped ? Layout.TypeOf(d.Slot) : d.Free;
            var handle = GCHandle.FromIntPtr(At<nint>(d.Slot, Handle));
            handle.Target = null; // the next sweep gets the slot
            d.Slot = null;
            d.Marked = [];
            if (at == 0 || release == 0)
                continue;
            try
            {
                if (release == -1)
                    NativeMemoryUse.Free(at);
                else
                {
                    Frees = true;
                    SharedMemory.SetFreeing(true);
                    d.Code.Call(release, at);
                }
            }
            catch (Exception e)
            {
                error ??= e; // the others have to be freed nevertheless
            }
            finally
            {
                Frees = false;
                SharedMemory.SetFreeing(false);
            }
        }
        dying.Clear();
        Forget(count);
        if (error != null)
            RT.ThrowAgain(error);
    }

    /// <summary>What a mark or free function has seen is in none of its variables any more.</summary>
    static void Forget(int count)
    {
        var c = current;
        Array.Clear(c.Held, count, c.Count - count);
        c.Count = count;
    }

    /// <summary>For tests: slots in use, also those of dead objects that nobody has looked for.</summary>
    internal static int InUse => used.Count;

    /// <summary>For tests and ObjectSpace: slots in use, data objects.</summary>
    internal static (int Slots, int Data) Counts()
    {
        Sweep();
        return (used.Count, data.Count);
    }
}
