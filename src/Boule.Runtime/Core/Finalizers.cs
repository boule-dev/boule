using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>ObjectSpace.define_finalizer. The blocks run on a thread of their own, because .NET's finalizer thread must never wait.</summary>
static class Finalizers
{
    /// <summary>The blocks of one object, which also know its id once it is gone.</summary>
    sealed class Task(long id)
    {
        public readonly long Id = id;
        public readonly List<Value> Blocks = [];

        /// <summary>One of the blocks is running. What it defines for its own object is dropped, or the program might never end.</summary>
        public volatile bool Runs;

        /// <summary>Whoever takes them runs them, and nobody else.</summary>
        public Value[] Take()
        {
            lock (Blocks)
            {
                Value[] blocks = [.. Blocks];
                Blocks.Clear();
                return blocks;
            }
        }
    }

    sealed class Watch
    {
        public readonly Task Task;
        long number;

        public Watch(long id)
        {
            Task = new(id);
            Open();
        }

        /// <summary>So that the end runs its blocks, also if it has already been at this object.</summary>
        public void Open()
        {
            lock (Task)
                if (!Task.Runs && !open.ContainsKey(number)) // they count from 1
                    open[number = Interlocked.Increment(ref last)] = Task;
        }

        ~Watch() => due.Add(number);
    }

    static readonly ConditionalWeakTable<RBasic, Watch> watched = new();

    /// <summary>What has not run yet, by the order of the objects. The keys of `watched` do not tell: a dead object is no longer there.</summary>
    static readonly ConcurrentDictionary<long, Task> open = new();
    static readonly BlockingCollection<long> due = [];
    static readonly Lock running = new();
    static long last;
    static int started;

    /// <returns>The one that is there, if it is equal.</returns>
    public static Value Add(RBasic o, Value block)
    {
        RT.Threads = true;
        if (Interlocked.Exchange(ref started, 1) == 0)
            new Thread(Run) { IsBackground = true, Name = "Ruby finalizers" }.Start();
        var watch = watched.GetValue(o, static o => new(RT.IdOf(o)));
        var blocks = watch.Task.Blocks;
        Value[] before;
        lock (blocks)
            before = [.. blocks];
        foreach (var known in before)
            if (known.O == block.O || RT.Truthy(RT.Send(known, "==", block)))
                return known;
        lock (blocks)
            blocks.Add(block);
        watch.Open();
        return block;
    }

    /// <summary>For dup and clone.</summary>
    public static void Copy(RBasic from, RBasic to)
    {
        if (started == 0 || !watched.TryGetValue(from, out var watch))
            return;
        Value[] blocks;
        lock (watch.Task.Blocks)
            blocks = [.. watch.Task.Blocks];
        foreach (var block in blocks)
            Add(to, block);
    }

    public static void Remove(RBasic o)
    {
        if (watched.TryGetValue(o, out var watch))
            watch.Task.Take();
    }

    /// <summary>Runs those of the objects that are left when the program ends, the oldest first. Their blocks can define others.</summary>
    internal static void RunAtEnd()
    {
        if (started == 0)
            return;
        Signals.EndByInterrupt();
        // One that the other thread is in the middle of may delete a file. One that never returns must not hold up the end
        bool alone = running.TryEnter(1000);
        try
        {
            while (!open.IsEmpty)
                foreach (long number in open.Keys.Order())
                    RunOne(number);
        }
        finally
        {
            if (alone)
                running.Exit();
        }
    }

    static void Run()
    {
        RT.EnterFromHost();
        foreach (long number in due.GetConsumingEnumerable())
            lock (running)
                RunOne(number);
    }

    static void RunOne(long number)
    {
        if (!open.TryRemove(number, out var task))
            return;
        task.Runs = true;
        foreach (var block in task.Take())
            try
            {
                RT.Un(RT.Send(block, "call", task.Id));
            }
            catch (Exception e)
            {
                RT.ReportFinalizer(block, e);
            }
        task.Take();
        task.Runs = false;
    }
}

public static partial class RT
{
    /// <summary>Prints an error that nobody can rescue, because the code runs for .NET or C. The program goes on.</summary>
    internal static void ReportUncaught(Exception e) => WriteError(ErrorOf(e) != null ? e : new RubyError((RObject)ExcVal(e).O));

    internal static void ReportFinalizer(Value block, Exception e)
    {
        if (Verbose.IsNil)
            return;
        string place = ProgramPlace(); // none at the end of the program
        if (place == "" && Backtrace.MainFile is { } file)
            place = file + ": ";
        SendWarning($"{place}warning: Exception in finalizer {Inspect(block)}\n");
        if (ErrorOf(e) is { } error && IsSignal(error)) // which ReportUncaught leaves out, since it ends a program
            ReportError(Backtrace.Report(error));
        else
            ReportUncaught(e);
    }

    internal static void CopyFinalizers(RBasic from, RBasic to) => Finalizers.Copy(from, to);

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
            return new RArray([0, Finalizers.Add(Watched(a[0]), call)]) { Frozen = true };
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
