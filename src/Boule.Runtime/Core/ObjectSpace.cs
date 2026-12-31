using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>
/// ObjectSpace::WeakMap. Compares keys by identity. An entry goes away with its key or its value. Numbers are no objects here, so an
/// entry with a number stays as long as the other side does.
/// </summary>
sealed class WeakMapObj(RClass c) : RObject(c)
{
    sealed class Entry(Value v, long order)
    {
        readonly WeakReference<RBasic> reference = RT.IsNumber(v) ? null : new(v.O);
        readonly Value number = RT.IsNumber(v) ? v : default;
        public readonly long Order = order;

        public bool Try(out Value v)
        {
            v = number;
            if (reference == null)
                return true;
            bool alive = reference.TryGetTarget(out var o);
            if (alive)
                v = new Value(o);
            return alive;
        }
    }

    readonly ConditionalWeakTable<RBasic, Entry> objects = [];
    readonly Dictionary<(RBasic, long), (Value Key, Entry Entry)> numbers = [];
    long count;

    static (RBasic, long) Number(Value k) => (k.O, k.N);

    Entry Find(Value k) =>
        RT.IsNumber(k) ? numbers.GetValueOrDefault(Number(k)).Entry
        : objects.TryGetValue(k.O, out var e) ? e
        : null;

    public bool Try(Value k, out Value v)
    {
        v = RT.Nil;
        lock (objects)
            return Find(k) is { } e && e.Try(out v);
    }

    public void Set(Value k, Value v)
    {
        lock (objects)
        {
            var e = new Entry(v, Find(k)?.Order ?? count++);
            if (RT.IsNumber(k))
                numbers[Number(k)] = (k, e);
            else
                objects.AddOrUpdate(k.O, e);
        }
    }

    public void Remove(Value k)
    {
        lock (objects)
            if (RT.IsNumber(k))
                numbers.Remove(Number(k));
            else
                objects.Remove(k.O);
    }

    /// <summary>What is still alive, in the order in which it was added.</summary>
    public List<(Value K, Value V)> Items()
    {
        var found = new List<(long Order, Value K, Value V)>();
        lock (objects)
        {
            foreach (var (k, e) in objects)
                if (e.Try(out var v))
                    found.Add((e.Order, new Value(k), v));
            foreach (var (k, e) in numbers.Values)
                if (e.Try(out var v))
                    found.Add((e.Order, k, v));
        }
        return [.. found.OrderBy(x => x.Order).Select(x => (x.K, x.V))];
    }
}

/// <summary>ObjectSpace::WeakKeyMap. Compares keys with eql?. An entry goes away with its key.</summary>
sealed class WeakKeyMapObj(RClass c) : RObject(c)
{
    readonly Dictionary<int, List<WeakReference<RBasic>>> keys = [];
    readonly ConditionalWeakTable<RBasic, StrongBox<Value>> values = [];
    int added; // since the last look for dead keys

    /// <summary>The key of the map that is equal to this one, or null.</summary>
    public RBasic Find(Value k)
    {
        // eql? may be Ruby code, so it does not run under the lock
        int hash = RT.HashOf(k);
        WeakReference<RBasic>[] candidates;
        lock (keys)
            candidates = keys.TryGetValue(hash, out var list) ? [.. list] : [];
        foreach (var x in candidates)
            if (x.TryGetTarget(out var o) && RT.Eql(k, new Value(o)))
                return o;
        return null;
    }

    public bool Try(Value k, out Value v)
    {
        v = RT.Nil;
        if (Find(k) is not { } own || !values.TryGetValue(own, out var box))
            return false;
        v = box.Value;
        return true;
    }

    public void Set(Value k, Value v)
    {
        if (Find(k) is { } own)
        {
            values.AddOrUpdate(own, new(v));
            return;
        }
        int hash = RT.HashOf(k);
        lock (keys)
        {
            if (++added > 2 * keys.Count + 16)
                Clean();
            if (!keys.TryGetValue(hash, out var list))
                keys[hash] = list = [];
            list.Add(new(k.O));
            values.AddOrUpdate(k.O, new(v));
        }
    }

    void Clean()
    {
        added = 0;
        foreach (var (hash, list) in keys.ToArray())
        {
            list.RemoveAll(x => !x.TryGetTarget(out _));
            if (list.Count == 0)
                keys.Remove(hash);
        }
    }

    public void Remove(RBasic own, Value k)
    {
        int hash = RT.HashOf(k);
        lock (keys)
        {
            values.Remove(own);
            if (keys.TryGetValue(hash, out var list))
                list.RemoveAll(x => !x.TryGetTarget(out var o) || o == own);
        }
    }

    public void Clear()
    {
        lock (keys)
        {
            keys.Clear();
            values.Clear();
        }
    }

    public int Count
    {
        get
        {
            lock (keys)
                return keys.Values.Sum(list => list.Count(x => x.TryGetTarget(out _)));
        }
    }
}

/// <summary>GC::Profiler: what .NET tells about each collection. That has no number of objects.</summary>
static class GcProfiler
{
    internal readonly record struct Record(double Start, double Seconds, long Used, long Total);

    static readonly List<Record> records = []; // lock it
    static long last; // its number
    static double before; // seconds that the ones before took
    static volatile bool on;

    public static bool On => on;

    static double Paused => GC.GetTotalPauseDuration().TotalSeconds;

    static double running, // seconds counted until it was disabled
        since;

    public static double Seconds
    {
        get
        {
            lock (records)
                return running + (on ? Paused - since : 0) - before;
        }
    }

    public static void Enable()
    {
        lock (records)
        {
            if (on)
                return;
            on = true;
            since = Paused;
            last = GC.GetGCMemoryInfo(GCKind.Any).Index;
        }
        _ = new Watch();
    }

    public static void Disable()
    {
        lock (records)
        {
            Note();
            if (on)
                running += Paused - since;
            on = false;
        }
    }

    public static void Clear()
    {
        lock (records)
        {
            Note();
            records.Clear();
            before = running + (on ? Paused - since : 0);
        }
    }

    public static Record[] Records()
    {
        lock (records)
        {
            Note();
            return [.. records];
        }
    }

    /// <summary>After GC.start. For other collections, a Watch does this.</summary>
    public static void Collected()
    {
        if (!on)
            return;
        lock (records)
            Note();
    }

    /// <summary>Adds the last collection, unless it is known.</summary>
    static void Note()
    {
        if (!on)
            return;
        var info = GC.GetGCMemoryInfo(GCKind.Any);
        if (info.Index <= last)
            return;
        last = info.Index;
        double seconds = info.PauseDurations[0].TotalSeconds + (info.PauseDurations.Length > 1 ? info.PauseDurations[1].TotalSeconds : 0),
            started = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds - seconds;
        records.Add(new(Math.Max(0, started), seconds, info.HeapSizeBytes, info.TotalCommittedBytes));
    }

    /// <summary>Nothing refers to it, so each collection finds it, and .NET runs this soon after.</summary>
    sealed class Watch
    {
        ~Watch()
        {
            if (!on || Environment.HasShutdownStarted)
                return;
            lock (records)
                Note();
            _ = new Watch();
        }
    }
}

/// <summary>GC and ObjectSpace. Finding every object is not possible here, but classes and modules know each other.</summary>
public static partial class RT
{
    // GC.measure_total_time = false: .NET measures anyway, so this only leaves out what passes meanwhile
    static bool gcMeasures = true;
    static TimeSpan gcNotMeasured,
        gcMeasuredUntil;

    static long MeasuredGcTime() =>
        (long)((gcMeasures ? GC.GetTotalPauseDuration() : gcMeasuredUntil) - gcNotMeasured).TotalNanoseconds;

    static void MeasureGcTime(bool measure)
    {
        if (measure == gcMeasures)
            return;
        var now = GC.GetTotalPauseDuration();
        if (measure)
            gcNotMeasured += now - gcMeasuredUntil;
        else
            gcMeasuredUntil = now;
        gcMeasures = measure;
    }

    /// <summary>A method that .NET cannot have. respond_to? says that it is not there, as for others in CRuby that a system does not have.</summary>
    internal static void Impossible(RClass c, string why, params string[] names)
    {
        foreach (var name in names)
        {
            DN(c, name, (s, b, a) => throw Err(CNotImpl, $"{name}() function is unimplemented on this machine: {why}"));
            c.M[name].Unimplemented = true;
        }
    }

    static void BootGcProfiler(RClass gc)
    {
        var c = new RClass("GC::Profiler", null, true);
        gc.K["Profiler"] = c;
        var own = Sing(c);
        D0(own, "enabled?", s => GcProfiler.On);
        D0(own, "enable", s =>
        {
            GcProfiler.Enable();
            return Nil;
        });
        D0(own, "disable", s =>
        {
            GcProfiler.Disable();
            return Nil;
        });
        D0(own, "clear", s =>
        {
            GcProfiler.Clear();
            return Nil;
        });
        D0(own, "total_time", s => GcProfiler.Seconds);
        D0(own, "raw_data", s =>
        {
            if (!GcProfiler.On)
                return Nil;
            return new RArray([
                .. GcProfiler.Records().Select(x =>
                {
                    var h = new RHash();
                    h.Set(RSymbol.Get("GC_TIME"), x.Seconds);
                    h.Set(RSymbol.Get("GC_INVOKE_TIME"), x.Start);
                    h.Set(RSymbol.Get("HEAP_USE_SIZE"), x.Used);
                    h.Set(RSymbol.Get("HEAP_TOTAL_SIZE"), x.Total);
                    return (Value)h;
                }),
            ]);
        });
        static string result()
        {
            if (!GcProfiler.On || GcProfiler.Records() is not { Length: > 0 } records)
                return "";
            var text = new StringBuilder($"GC {records.Length} invokes.\n");
            text.Append("Index    Invoke Time(sec)       Use Size(byte)     Total Size(byte)                    GC Time(ms)\n");
            for (int i = 0; i < records.Length; i++)
            {
                var x = records[i];
                text.Append(CultureInfo.InvariantCulture, $"{i + 1, 5} {x.Start, 19:F3} {x.Used, 20} {x.Total, 20} {x.Seconds * 1000, 30:F20}\n");
            }
            return text.ToString();
        }
        D0(own, "result", s => V(result()));
        DA(own, "report", 0, 1, (s, b, a) =>
        {
            Send(a.Length > 0 && !a[0].IsNil ? a[0] : GvGet("$stdout"), "write", V(result()));
            return Nil;
        });
    }

    static bool gcDisabled; // only remembered
    static Value gcStress;

    /// <summary>These have no identity in .NET.</summary>
    internal static bool IsNumber(Value v) => v.O == null || v.IsFlo;

    static Value GcStat(Value[] a)
    {
        var h = new RHash();
        void Add(string name, long n)
        {
            h.Set(RSymbol.Get(name), n);
        }
        Add("count", GC.CollectionCount(0));
        Add("time", (long)GC.GetTotalPauseDuration().TotalMilliseconds);
        Add("minor_gc_count", GC.CollectionCount(0) - GC.CollectionCount(GC.MaxGeneration));
        Add("major_gc_count", GC.CollectionCount(GC.MaxGeneration));
        // .NET counts bytes, not objects, and those of a thread about every 8 KB. CRuby's smallest slots have 40.
        long allocated = GC.GetTotalAllocatedBytes() / 40;
        Add("total_allocated_objects", allocated);
        Add("total_freed_objects", Math.Max(0, allocated - GC.GetTotalMemory(false) / 40));
        if (a.Length == 0 || a[0].IsNil)
            return h;
        if (a[0].O is RHash given)
        {
            foreach (var (k, v) in h.Items())
                given.Set(k, v);
            return given;
        }
        if (a[0].O is not RSymbol name)
            throw Err(CTypeError, "non-hash or symbol given");
        return h.Try(name, out var n) ? n : throw Err(CArgumentError, "unknown key: " + name.Name);
    }

    internal const string NoSlots = ".NET does not keep objects in slots by type";

    /// <summary>All objects that are a kind of c, as each_object has them: without numbers, Symbols, nil, true and false.</summary>
    internal static RArray ObjectsOfKind(RClass c)
    {
        var found = ClassesOfKind(c);
        if (!c.Is(CModule)) // the runtime knows its classes, so for them it need not walk
            foreach (var o in HeapWalk.Objects())
                if (ClassOf(new(o)) is var its && its.Is(c) && !its.Is(CPrimitive))
                    found.Push(new Value(o));
        return found;
    }

    /// <summary>All classes and modules that are a kind of c.</summary>
    internal static RArray ClassesOfKind(RClass c)
    {
        var seen = new HashSet<RClass>(ReferenceEqualityComparer.Instance);
        var found = new RArray();
        var next = new Stack<RClass>();
        var ours = CPrimitive; // for prelude.rb, not for programs
        void Visit(RClass x)
        {
            if (x is NetClass or NetNamespace || x == ours || x.IsSing && x.Attached == ours || !seen.Add(x))
                return;
            next.Push(x);
            // the singleton classes of other classes are an implementation detail
            if (!(x.IsSing && x.Attached is RClass { IsMod: false }) && ClassOf(x).Is(c))
                found.Push(x);
        }
        Visit(CBasic);
        foreach (var m in RClass.LaterModules())
            Visit(m);
        while (next.TryPop(out var x))
        {
            foreach (var sub in x.Subclasses(true))
                Visit(sub);
            foreach (var (_, v) in x.K)
                if (v.O is RClass inner)
                    Visit(inner);
        }
        return found;
    }

    static string InspectWeakMap(Value s)
    {
        string Show(Value v) => IsNumber(v) || v.O is not RObject and not RString and not RArray and not RHash ? Inspect(v) : AnyS(v);
        var entries = ((WeakMapObj)s.O).Items().Select(x => $"{Show(x.K)} => {Show(x.V)}").ToArray();
        return entries.Length == 0 ? AnyS(s) : $"{AnyS(s)[..^1]}: {string.Join(", ", entries)}>";
    }

    /// <summary>Set when C extensions are used: collects, and frees the structs of dead objects.</summary>
    internal static Action CollectInC;

    static void BootObjectSpace()
    {
        var gc = Cl("GC", null, true);
        Value Collect(Value s, Proc b, Value[] a)
        {
            if (CollectInC is { } collect)
                collect();
            else
                GC.Collect();
            GcProfiler.Collected();
            return Nil;
        }
        gcStress = false;
        DN(Sing(gc), "start", Collect);
        DN(gc, "garbage_collect", Collect);
        D0(Sing(gc), "count", s => (long)GC.CollectionCount(0));
        DA(Sing(gc), "stat", 0, 1, (s, b, a) => GcStat(a));
        D0(Sing(gc), "total_time", s => MeasuredGcTime());
        D0(Sing(gc), "measure_total_time", s => gcMeasures);
        D1(Sing(gc), "measure_total_time=", (s, a) =>
        {
            MeasureGcTime(Truthy(a));
            return a;
        });
        DA(Sing(gc), "config", 0, 1, (s, b, a) =>
        {
            var name = RSymbol.Get("implementation");
            if (a.Length > 0 && !a[0].IsNil)
                if (a[0].O is not RHash changes)
                    throw Err(CArgumentError, "ArgumentError");
                else if (changes.Try(name, out _))
                    throw Err(CArgumentError, "Attempting to set read-only key \"Implementation\"");
            var config = new RHash(); // nothing that a program can change
            config.Set(name, V(".NET"));
            return config;
        });
        Impossible(
            Sing(gc),
            ".NET decides itself when to move objects, and does not tell which",
            "auto_compact", "auto_compact=", "latest_compact_info", "verify_compaction_references"
        );
        Impossible(Sing(gc), ".NET has no heaps for objects of one size", "stat_heap");
        BootGcProfiler(gc);
        D0(Sing(gc), "enable", s => Interlocked.Exchange(ref gcDisabled, false));
        D0(Sing(gc), "disable", s => Interlocked.Exchange(ref gcDisabled, true));
        D0(Sing(gc), "stress", s => gcStress);
        D1(Sing(gc), "stress=", (s, a) => gcStress = a);
        D0(Sing(gc), "compact", s =>
        {
            CollectInC?.Invoke();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
            return Nil;
        });

        var space = Cl("ObjectSpace", null, true);
        DN(Sing(space), "garbage_collect", Collect);
        DefineFinalizers(Sing(space));
        Impossible(Sing(space), NoSlots, "count_objects");
        Impossible(Sing(space), "Boule does not find objects by their id", "_id2ref");
        D1(Sing(space), "__objects", (s, a) =>
        {
            MakeAllObjects();
            return ObjectsOfKind(a.O as RClass ?? throw Err(CTypeError, "class or module required"));
        });

        var w = new RClass("ObjectSpace::WeakMap", CObject) { Allocator = c => new WeakMapObj(c) };
        space.K["WeakMap"] = w;
        w.Inc.Add(CEnumerable);
        static WeakMapObj Map(Value v) => (WeakMapObj)v.O;
        D1(w, "[]", (s, k) => Map(s).Try(k, out var v) ? v : Nil);
        DA(w, "[]=", 2, 2, (s, b, a) =>
        {
            Map(s).Set(a[0], a[1]);
            return a[1];
        });
        D1(w, "key?", (s, k) => Map(s).Try(k, out _));
        Also(w, "key?", "include?", "member?");
        D1(w, "__delete", (s, k) =>
        {
            Map(s).Remove(k);
            return Nil;
        });
        D0(w, "size", s => (long)Map(s).Items().Count);
        Also(w, "size", "length");
        D0(w, "keys", s => new RArray([.. Map(s).Items().Select(x => x.K)]));
        D0(w, "values", s => new RArray([.. Map(s).Items().Select(x => x.V)]));
        D0(w, "__pairs", s => new RArray([.. Map(s).Items().Select(x => (Value)new RArray([x.K, x.V]))]));
        D0(w, "inspect", s => V(InspectWeakMap(s)));

        var m = new RClass("ObjectSpace::WeakKeyMap", CObject) { Allocator = c => new WeakKeyMapObj(c) };
        space.K["WeakKeyMap"] = m;
        static WeakKeyMapObj Keys(Value v) => (WeakKeyMapObj)v.O;
        D1(m, "[]", (s, k) => Keys(s).Try(k, out var v) ? v : Nil);
        DA(m, "[]=", 2, 2, (s, b, a) =>
        {
            if (IsNumber(a[0]) || a[0].IsNil || a[0].O == TrueO || a[0].O == FalseO || a[0].O is RSymbol)
                throw Err(CArgumentError, "WeakKeyMap keys must be garbage collectable");
            Keys(s).Set(a[0], a[1]);
            return a[1];
        });
        D1(m, "key?", (s, k) => Keys(s).Find(k) != null);
        D1(m, "getkey", (s, k) => Keys(s).Find(k) is { } own ? new Value(own) : Nil);
        D1(m, "__delete", (s, k) =>
        {
            if (Keys(s).Find(k) is { } own)
                Keys(s).Remove(own, k);
            return Nil;
        });
        D0(m, "clear", s =>
        {
            Keys(s).Clear();
            return s;
        });
        D0(m, "inspect", s => V($"{AnyS(s)[..^1]} size={Keys(s).Count}>"));
    }
}
