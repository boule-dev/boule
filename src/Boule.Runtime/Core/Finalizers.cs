using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>ObjectSpace.define_finalizer. The blocks run on a thread of their own, because .NET's finalizer thread must never wait.</summary>
static class Finalizers
{
    sealed class Watch(long id)
    {
        public readonly List<Value> Blocks = [];

        ~Watch()
        {
            lock (Blocks)
                foreach (var block in Blocks)
                    due.Add((block, id));
        }
    }

    static readonly ConditionalWeakTable<RBasic, Watch> watched = new();
    static readonly BlockingCollection<(Value Block, long Id)> due = [];
    static int started;

    /// <returns>The one that is there, if it is equal.</returns>
    public static Value Add(RBasic o, Value block)
    {
        RT.Threads = true;
        if (Interlocked.Exchange(ref started, 1) == 0)
            new Thread(Run) { IsBackground = true, Name = "Ruby finalizers" }.Start();
        var blocks = watched.GetValue(o, static o => new(RT.IdOf(o))).Blocks;
        Value[] before;
        lock (blocks)
            before = [.. blocks];
        foreach (var known in before)
            if (known.O == block.O || RT.Truthy(RT.Send(known, "==", block)))
                return known;
        lock (blocks)
            blocks.Add(block);
        return block;
    }

    /// <summary>For dup and clone.</summary>
    public static void Copy(RBasic from, RBasic to)
    {
        if (started == 0 || !watched.TryGetValue(from, out var watch))
            return;
        Value[] blocks;
        lock (watch.Blocks)
            blocks = [.. watch.Blocks];
        foreach (var block in blocks)
            Add(to, block);
    }

    public static void Remove(RBasic o)
    {
        if (watched.TryGetValue(o, out var watch))
            lock (watch.Blocks)
                watch.Blocks.Clear();
    }

    static void Run()
    {
        RT.EnterFromHost();
        foreach (var (block, id) in due.GetConsumingEnumerable())
            try
            {
                RT.Un(RT.Send(block, "call", id));
            }
            catch (Exception e)
            {
                RT.ReportUncaught(e);
            }
    }
}

public static partial class RT
{
    /// <summary>Prints an error that nobody can rescue, because the code runs for .NET or C. The program goes on.</summary>
    internal static void ReportUncaught(Exception e) => WriteError(ErrorOf(e) != null ? e : new RubyError((RObject)ExcVal(e).O));

    /// <summary>The object_id of anything but a number, nil, true and false.</summary>
    internal static long IdOf(object o) => RuntimeHelpers.GetHashCode(o) * 8L;

    static void DefineFinalizers(RClass space)
    {
        static bool Immediate(Value v) => v.O is null or RSymbol || v.IsFlo || v.IsNil || v.O == TrueO || v.O == FalseO;
        static RBasic Watched(Value v)
        {
            if (Immediate(v))
                throw Err(CArgumentError, $"cannot define finalizer for {ClassOf(v).Name}");
            Fz(v.O);
            return v.O;
        }
        DA(space, "define_finalizer", 1, 2, (s, b, a) =>
        {
            var call = a.Length > 1 ? a[1] : b ?? throw Err(CArgumentError, "tried to create Proc object without a block");
            if (!Responds(call, "call"))
                throw Err(CArgumentError, $"wrong type argument {ClassOf(call).Name} (should be callable)");
            return new RArray([0, Finalizers.Add(Watched(a[0]), call)]);
        });
        DA(space, "undefine_finalizer", 1, 1, (s, b, a) =>
        {
            if (Immediate(a[0]))
                throw FrozenErr(a[0]);
            Fz(a[0].O);
            Finalizers.Remove(a[0].O);
            return a[0];
        });
    }
}
