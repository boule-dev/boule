using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>What a method written in C# does in a Fiber, where the Ruby code that it calls can suspend.</summary>
delegate Task<Value> Waiting(Value self, Proc block, Value[] arguments);

/// <summary>
///     Methods written in C# that call Ruby code. A Fiber cannot suspend while they are on the stack, so in a Fiber they work differently: some have
///     a second, async version. Others, such as Array#inspect, ask the objects for all they need first, and use the answers when they run.
/// </summary>
public static partial class RT
{
    /// <summary>Gives a method its version for Fibers.</summary>
    static void InFiber(RClass c, string name, Waiting waiting, [CallerMemberName] string by = null)
    {
        var method = OwnMethod(c, name);
        method.Waiting = waiting;
        BuiltinFrames.Add(method, by, waiting);
    }

    /// <summary>One of ours, whatever the program has put in its place.</summary>
    static Code OwnMethod(RClass c, string name) => c.M.IsSealed && c.M.Original(name, out var m) ? m : c.M[name];

    /// <summary>The method does its work as always, but what it asks objects for has been asked before.</summary>
    /// <param name="needed">Whether something can suspend. Gets the first argument, too.</param>
    /// <param name="ask">An async lambda of its own for each method, as the backtrace shows that as the method.</param>
    static void InFiber(RClass c, string name, Func<Value, Value, bool> needed, Ask ask, [CallerMemberName] string by = null)
    {
        var method = OwnMethod(c, name);
        method.Needed = needed;
        method.Waiting = async (s, b, a) =>
        {
            var answers = new Asked();
            await Begun(ask(answers, s, a));
            return Answered(answers, method, s, b, a);
        };
        BuiltinFrames.Add(method, by, ask);

        static Value Answered(Asked answers, Code method, Value s, Proc b, Value[] a) => Using(answers, () => method.CallN(s, b, a));
    }

    /// <summary>The same for a whole async version.</summary>
    static void InFiber(RClass c, string name, Func<Value, Value, bool> needed, Waiting waiting, [CallerMemberName] string by = null)
    {
        InFiber(c, name, waiting, by);
        OwnMethod(c, name).Needed = needed;
    }

    /// <summary>
    /// For the Task of a delegate, before an await. If it has failed already, the await throws the error again with a copy of all that .NET has noted about its way.
    /// In a deep recursion each level does that, so after a few times the error begins a new trace here.
    /// </summary>
    [StackTraceHidden]
    internal static T Begun<T>(T task)
        where T : Task
    {
        if (task.IsFaulted)
            switch (task.Exception.InnerException)
            {
                case RubyError e when e.CountThrow():
                    e.Caught();
                    e.ThrowNow(false);
                    break;
                case Unwind u:
                    throw u; // nobody asks where it has been
            }
        return task;
    }

    internal delegate Task Ask(Asked answers, Value self, Value[] arguments);

    static T Using<T>(Asked answers, Func<T> run)
    {
        if (answers.None)
            return run();
        var before = known;
        known = answers;
        try
        {
            return run();
        }
        finally
        {
            known = before;
        }
    }

    [ThreadStatic]
    static Asked known;

    /// <summary>What methods of objects have returned, in the order of the calls.</summary>
    internal sealed class Asked
    {
        Dictionary<(object, string), Queue<Value>> all;

        internal bool None => all == null;

        internal async Task<Value> Ask(Value v, string name, Code method)
        {
            var answer = await method.ACall0(v, null);
            all ??= [];
            if (!all.TryGetValue((v.O, name), out var queue))
                all[(v.O, name)] = queue = [];
            queue.Enqueue(answer);
            return answer;
        }

        internal bool Try(Value v, string name, out Value answer)
        {
            answer = default;
            if (!all.TryGetValue((v.O, name), out var queue))
                return false;
            return queue.TryDequeue(out answer); // each answer is for one call. Other code may run meanwhile and ask the same object
        }
    }

    /// <summary>Calls a method without arguments, unless a Fiber has done that already.</summary>
    static Value AskNow(Value v, string name, Code method) => OrThrow(AskRaw(v, name, method));

    static Value AskRaw(Value v, string name, Code method) =>
        known != null && known.Try(v, name, out var answer) ? answer : method.Traced().Raw0(v, null);

    /// <summary>The method, if it can suspend: one of the program, or one of ours that calls those.</summary>
    static Code WaitingMethod(Value v, string name) =>
        v.O is null or RString or RSymbol or RBig || v.IsFlo || v.IsNil || v.O == TrueO || v.O == FalseO ? null
        : ClassOf(v).Find(name) is { } m && (m.Frame == null || m.Waiting != null) ? m.Traced()
        : null;

    /// <summary>WaitingMethod for &lt;=&gt;, which a String or a number can have of the program, too.</summary>
    static Code WaitingOrder(Value v) =>
        !ownOrder && !(v.O is RString && v.O.Class != CString) ? WaitingMethod(v, "<=>")
        : ClassOf(v).Find("<=>") is { } m && (m.Frame == null || m.Waiting != null) ? m.Traced()
        : null;

    /// <summary>Whether AskInspect has something to do, for most arrays and hashes in less time.</summary>
    static bool InspectsInRuby(Value v, int depth = 0)
    {
        if (depth > 20)
            return true;
        if (v.O is RArray a)
        {
            foreach (var x in a.Now)
                if (x.O is not (null or RString) && InspectsInRuby(x, depth + 1))
                    return true;
            return WaitingMethod(v, "inspect") is { Frame: null };
        }
        if (v.O is not RHash h)
            return WaitingMethod(v, "inspect") != null;
        foreach (var (key, value) in h.Items())
            if (InspectsInRuby(key, depth + 1) || InspectsInRuby(value, depth + 1))
                return true;
        return WaitingMethod(v, "inspect") is { Frame: null };
    }

    /// <summary>For inspect: asks all objects in this one.</summary>
    static async Task AskInspect(Asked answers, Value v, bool itself = false)
    {
        if (WaitingMethod(v, "inspect") is not { } m || v.O is RClass)
            return;
        Chk();
        var o = v.O;
        if (!itself && m.Frame == null)
        {
            await answers.Ask(v, "inspect", m);
            return;
        }
        if (o is not (RArray or RHash or RRange or RStruct) && !IsFirst(m, CKernel))
            return;
        RArray chosen = null;
        if (IsFirst(m, CKernel) && ClassOf(v).Find("instance_variables_to_inspect") is { } choice && !IsFirst(choice, CKernel))
        {
            if (o is not RObject { Shape.Names.Length: > 0 })
                return;
            var answer = await answers.Ask(v, "instance_variables_to_inspect", choice);
            chosen = answer.O as RArray;
            if (chosen == null && !answer.IsNil)
                return; // an error
        }
        using var inspecting = new Inspecting(o);
        if (inspecting.Already)
            return;
        switch (o)
        {
            case RArray a:
                for (int i = 0; a.TryGet(i, out var x); i++)
                    if (WaitingMethod(x, "inspect") != null)
                        await AskInspect(answers, x);
                break;
            case RHash h:
                foreach (var (key, value) in h.Items().ToArray())
                {
                    if (WaitingMethod(key, "inspect") != null)
                        await AskInspect(answers, key);
                    if (WaitingMethod(value, "inspect") != null)
                        await AskInspect(answers, value);
                }
                break;
            case RRange r:
                await AskInspect(answers, r.A);
                await AskInspect(answers, r.B);
                break;
            case RStruct s:
                for (int i = 0; i < s.Fields.Members.Length; i++)
                    await AskInspect(answers, s.Slot(i).Get());
                break;
            case RObject:
                foreach (var name in chosen == null ? ShownVariables(v) : Chosen(ShownVariables(v), chosen))
                    await AskInspect(answers, IvAt(o, name));
                break;
        }
    }

    /// <summary>Whether what C# asks before to_s can give another object, which has to happen at its time.</summary>
    static bool Converts(Value v) =>
        v.O is RObject
        && ClassOf(v) is var c
        && (c.Find("to_str") != null || c.Find("to_ary") != null || c.Find("respond_to_missing?") is { } own && !IsFirst(own, CKernel));

    static bool JoinsInRuby(Value v, int depth = 0)
    {
        foreach (var x in ((RArray)v.O).Now)
            if (x.O is RArray ? depth > 20 || JoinsInRuby(x, depth + 1) : WaitingMethod(x, "to_s") != null)
                return true;
        return false;
    }

    /// <summary>For Array#join.</summary>
    static async Task AskText(Asked answers, RArray a, HashSet<object> inside = null)
    {
        if (!(inside ??= new(ReferenceEqualityComparer.Instance)).Add(a))
            return;
        for (int i = 0; a.TryGet(i, out var x); i++)
            if (x.O is RArray inner)
                await AskText(answers, inner, inside);
            else if (WaitingMethod(x, "to_s") is { } m && !Converts(x))
                await answers.Ask(x, "to_s", m);
        inside.Remove(a);
    }

    static bool PutsInRuby(Value v, int depth = 0) =>
        v.O is not RArray a ? WaitingMethod(v, "to_s") != null : depth > 20 || a.Now.ToArray().Any(x => PutsInRuby(x, depth + 1));

    /// <summary>puts, which writes each element before it asks the next one.</summary>
    /// <param name="puts">The usual method, for values that need nothing asked.</param>
    static async Task<Value> PutsAsync(Code puts, Value s, Value[] values)
    {
        var inside = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var x in values)
            await Put(x);
        return Nil;

        async Task Put(Value v)
        {
            if (!PutsInRuby(v))
            {
                await Write(puts, s, [v]);
                return;
            }
            if (v.O is not RArray a)
                a = v.O is RObject and not RClass and not NetObject ? TryConvert<RArray>(v, "to_ary", "Array")?.O as RArray : null;
            if (a == null)
            {
                var text = WaitingMethod(v, "to_s") is { } m ? await m.ACall0(v, null) : Nil;
                await Write(puts, s, [text.O is RString ? text : V(AnyS(v))]);
            }
            else if (!inside.Add(a))
                await Write(puts, s, [V("[...]")]);
            else
            {
                for (int i = 0; a.TryGet(i, out var x); i++)
                    await Put(x);
                inside.Remove(a);
            }
        }
    }

    /// <summary>Calls puts or print. If it is that of an IO, the scheduler can wait for the file.</summary>
    static async Task<Value> Write(Code method, Value s, Value[] a, Asked answers = null)
    {
        return method.UsesFile && SchedulerNow is { IsNil: false } scheduler ? await WithFile(scheduler, s, run) : run();

        Value run() => answers == null ? method.CallN(s, null, a) : Using(answers, () => method.CallN(s, null, a));
    }

    /// <summary>print, in the same way.</summary>
    static async Task<Value> PrintAsync(Value to, Value[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0 && GvGet("$,") is { IsNil: false } between)
                await One(between);
            await One(values[i]);
        }
        if (GvGet("$\\") is { IsNil: false } last)
            await One(last);
        return Nil;

        async Task One(Value v)
        {
            var write = Resolve(to, "write", true, false);
            if (write.Frame != null && WaitingMethod(v, "to_s") is { } m)
            {
                var text = await m.ACall0(v, null);
                v = text.O is RString ? text : V(AnyS(v));
            }
            await write.ACall1(to, null, v);
        }
    }

    /// <summary>For a key of a Hash.</summary>
    /// <param name="itself">To run Array#hash, not a method of the program that may have called it.</param>
    static async Task AskHash(Asked answers, Value v, HashSet<object> inside = null, bool itself = false)
    {
        var m = itself ? null : WaitingMethod(v, "hash");
        if (v.O is not RArray a || m is { Frame: null })
        {
            if (m != null)
                await answers.Ask(v, "hash", m);
            return;
        }
        if (!(inside ??= new(ReferenceEqualityComparer.Instance)).Add(a))
            return;
        for (int i = 0; a.TryGet(i, out var x); i++)
            if (HashesInRuby(x))
                await AskHash(answers, x, inside);
        inside.Remove(a);
    }

    static async Task AskHashes(Asked answers, Value[] keys)
    {
        foreach (var k in keys)
            if (HashesInRuby(k))
                await AskHash(answers, k);
    }

    /// <summary>Whether to look for a key calls its method hash, and that can suspend.</summary>
    static bool AsksForHash(RHash h, Value key) => h.Count > 0 && HashesInRuby(key) && !h.ById;

    /// <summary>A value in "#{}": calls to_s if that can suspend. StrCat does the rest.</summary>
    [CompiledCode]
    public static async Task<Value> PartAsync(Value v)
    {
        if (WaitingMethod(v, "to_s") is not { } m)
            return v;
        var text = await m.ACall0(v, null);
        return text.O is RString ? text : V(AnyS(v));
    }

    /// <summary>Whether pattern === v can suspend.</summary>
    /// <param name="splat">Or that of an element of the pattern.</param>
    [CompiledCode]
    public static bool CaseWaits(Value pattern, bool splat)
    {
        if (splat)
            return true;
        if (pattern.O is null or RString or RSymbol or RRegexp)
            return false;
        if (pattern.O is Proc)
            return true;
        var c = ClassOf(pattern);
        int epoch = MethodEpoch;
        ref var known = ref neverWait[RuntimeHelpers.GetHashCode(c) % neverWait.Length];
        if (known is { } last && last.Class == c && last.Epoch == epoch)
            return false;
        if (WaitingMethod(pattern, "===") != null)
            return true;
        known = new(c, epoch);
        return false;
    }

    /// <summary>Classes found to have a === that cannot suspend, as looking for a method takes longer than most of them. Each has one place where it can be.</summary>
    static readonly NeverWaits[] neverWait = new NeverWaits[64];

    sealed record NeverWaits(RClass Class, int Epoch);

    /// <summary>pattern === v, or for the elements of a list.</summary>
    /// <param name="cell">For $~, or nil.</param>
    [CompiledCode]
    public static async Task<Value> CaseAsync(Value pattern, Value v, Refinements active, Value cell, bool splat)
    {
        if (splat)
        {
            foreach (var x in ToA(pattern).ToArray())
                if (Truthy(await CaseAsync(x, v, active, cell, false)))
                    return true;
            return false;
        }
        if (pattern.O is not (null or RString or RSymbol or RRegexp) && active?.FindRefined(ClassOf(pattern), "===") == null)
        {
            if (pattern.O is Proc { } p && ClassOf(pattern).Find("===").Owner == CProc)
                return Truthy(Un(await p.ACallN(p.Self, null, [v])));
            if (WaitingMethod(pattern, "===") is { } m)
                return Truthy(await m.ACall1(pattern, null, v));
        }
        return cell.O is MatchCell ? CaseEqFor(pattern, v, active, cell)
            : active == null ? CaseEq(pattern, v)
            : CaseEqIn(pattern, v, active);
    }

    static async Task<Value> InClassAsync(RClass c, Proc b, Value[] a) => Un(await AsBody(b, c).ACallN(c, null, a));

    /// <summary>For a method that makes a class, and runs the block in it as the last thing.</summary>
    static async Task<Value> ThenInClass(Code method, Value s, Proc b, Value[] a)
    {
        var made = method.CallN(s, null, a);
        if (b != null && made.O is RClass c)
            await InClassAsync(c, b, [c]);
        return made;
    }

    static async Task<int> CompareAsync(Value a, Value b)
    {
        // Array#<=> itself goes on below
        if (a.O is not RHash && WaitingOrder(a) is { } m && (m.Frame == null || a.O is not RArray))
            return SortResult(Un(await m.ACall1(a, null, b)), a, b);
        return a.O is RArray && ComparesInRuby(a) ? SortResult(await OrderAsync(a, b), a, b) : CmpI(a, b);
    }

    /// <summary>a &lt;=&gt; b for an Array a, as Cmp.</summary>
    static async Task<Value> OrderAsync(Value a, Value b)
    {
        Chk();
        var x = (RArray)a.O;
        if (b.O is not RArray y)
            return OwnMethod(CArray, "<=>").Call1(a, null, b);
        if (x == y)
            return 0L;
        using var running = new Running(x, y, 1);
        if (!running.Already)
            for (int i = 0; x.TryGet(i, out var p) && y.TryGet(i, out var q); i++)
            {
                var m = Resolve(p, "<=>", true, false);
                var order = p.O is RArray && m.Frame != null ? await OrderAsync(p, q) : Un(await m.ACall1(p, null, q));
                if (order.O != null || order.N != 0)
                    return order;
            }
        return (long)x.Count.CompareTo(y.Count);
    }

    /// <summary>
    ///     MergeSort with the same calls in the same order. It compares with the block, or else with &lt;=&gt;. No delegate does that, as awaiting
    ///     one takes more time than most comparisons.
    /// </summary>
    /// <param name="keys">If given, a has indexes of these, which it compares.</param>
    static async Task MergeSortAsync(Value[] a, Proc block, Value[] keys = null)
    {
        if (a.Length < 2)
            return;
        var t = new Value[a.Length];
        await Go(0, a.Length);

        async Task<int> Compared(Value p, Value q) =>
            block != null ? SortResult(Un(await block.ACall2(block.Self, null, p, q)), p, q)
            : keys != null ? await CompareAsync(keys[p.N], keys[q.N])
            : await CompareAsync(p, q);

        async Task Go(int lo, int hi)
        {
            if (hi - lo < 8)
            {
                for (int i = lo + 1; i < hi; i++)
                {
                    var x = a[i];
                    int j = i;
                    for (; j > lo && await Compared(a[j - 1], x) > 0; j--)
                        a[j] = a[j - 1];
                    a[j] = x;
                }
                return;
            }
            int m = (lo + hi) / 2;
            await Go(lo, m);
            await Go(m, hi);
            if (await Compared(a[m - 1], a[m]) <= 0)
                return;
            Array.Copy(a, lo, t, lo, hi - lo);
            for (int i = lo, l = lo, r = m; i < hi; i++)
                a[i] = r >= hi || l < m && await Compared(t[l], t[r]) <= 0 ? t[l++] : t[r++];
        }
    }

    /// <summary>Whether the elements have a &lt;=&gt; that can suspend. The first ones tell: what is sorted is mostly of one kind.</summary>
    static bool ComparesInRuby(Value v, int depth = 0)
    {
        foreach (var x in ((RArray)v.O).Now)
            if (x.O is RArray a ? depth > 20 || (a.Class != CArray || ownOrder) && WaitingOrder(x) is { Frame: null } || ComparesInRuby(x, depth + 1) : (x.O != null || ownOrder) && WaitingOrder(x) is { } m && !IsFirst(m, CKernel))
                return true;
        return false;
    }

    static volatile bool readyForFibers;

    /// <summary>For the first Fiber, as most programs have none and this takes time.</summary>
    internal static void PrepareForFibers()
    {
        if (readyForFibers)
            return;
        lock (defining)
        {
            if (!readyForFibers)
                DefineForFibers();
            readyForFibers = true;
        }
    }

    static readonly object defining = new();

    static void DefineForFibers()
    {
        // Hash
        InFiber(CHash, "default", async (s, b, a) =>
            a.Length > 0 && Hs(s).DefP is { } p ? Un(await p.ACall2(p.Self, null, s, a[0])) : a.Length > 0 ? HashDefault(Hs(s), a[0]) : Hs(s).Def);
        InFiber(CHash, "values_at", async (s, b, a) =>
        {
            var r = new Value[a.Length];
            for (int i = 0; i < a.Length; i++)
                r[i] = await ElementAsync(Hs(s), a[i]);
            return new RArray(r);
        });
        InFiber(CHash, "dig", async (s, b, a) =>
        {
            var v = s.O is RHash h ? await ElementAsync(h, a[0]) : await Resolve(s, "[]", true, false).ACall1(s, null, a[0]);
            return a.Length == 1 || v.IsNil ? v
                : Responds(v, "dig") ? await Resolve(v, "dig", true, false).ACallN(v, null, a[1..])
                : throw Err(CTypeError, $"{Named(v)} does not have #dig method");
        });
        static bool finds(Value s, Value key) => AsksForHash(Hs(s), key);
        InFiber(CHash, "include?", finds, async (answers, s, a) => await AskHash(answers, a[0]));
        InFiber(CHash, "key?", finds, async (answers, s, a) => await AskHash(answers, a[0]));
        InFiber(CHash, "has_key?", finds, async (answers, s, a) => await AskHash(answers, a[0]));
        InFiber(CHash, "member?", finds, async (answers, s, a) => await AskHash(answers, a[0]));
        InFiber(CHash, "__del", finds, async (answers, s, a) => await AskHash(answers, a[0]));
        InFiber(CHash, "__get", finds, async (answers, s, a) => await AskHash(answers, a[0]));
        Waiting slice = async (s, b, a) =>
        {
            Value r = Hs(s).Like();
            foreach (var k in a)
            {
                Value v = default;
                if (AsksForHash(Hs(s), k) ? await WithHash(k, () => Hs(s).Try(k, out v)) : Hs(s).Try(k, out v))
                    await HashPutAsync(r, k, v);
            }
            return r;
        };
        InFiber(CHash, "slice", static (s, _) => Hs(s) is { Count: > 0, ById: false }, slice);
        InFiber(CHash, "except", static (s, _) => Hs(s) is { Count: > 0, ById: false }, async (answers, s, a) => await AskHashes(answers, a));
        InFiber(CHash, "invert", static (s, _) => Hs(s).Items().Any(x => HashesInRuby(x.Item2)),
            async (answers, s, a) => await AskHashes(answers, [.. Hs(s).Items().Select(x => x.Item2)]));
        InFiber(CHash, "__update", static (s, o) => o.O is RHash from && !Hs(s).ById && !s.O.Frozen && from.Items().Any(x => HashesInRuby(x.Item1)),
            async (answers, s, a) => await AskHashes(answers, [.. Hs(a[0]).Items().Select(x => x.Item1)]));
        InFiber(CArray, "hash", static (s, _) => ElementsHashInRuby(s), async (answers, s, a) => await AskHash(answers, s, itself: true));

        // Set
        static bool holds(Value s, Value x) => AsksForHash(SetOf(s), x);
        static bool takes(Value s, Value x) => HashesInRuby(x) && SetOf(s) is { ById: false } && !s.O.Frozen;
        InFiber(CSet, "add", takes, async (answers, s, a) => await AskHash(answers, a[0]));
        InFiber(CSet, "<<", takes, async (answers, s, a) => await AskHash(answers, a[0]));
        InFiber(CSet, "add?", takes, async (answers, s, a) => await AskHash(answers, a[0]));
        // nothing: prelude.rb adds the elements one by one then
        InFiber(CSet, "__add_all", static (s, o) => o.O is RArray && !SetOf(s).ById && HashesInRuby(o), async (Value s, Proc b, Value[] a) => Nil);
        InFiber(Sing(CSet), "[]", static (s, x) => true, async (answers, s, a) => await AskHashes(answers, a));
        InFiber(CSet, "delete", holds, async (answers, s, a) => await AskHash(answers, a[0]));
        InFiber(CSet, "delete?", holds, async (answers, s, a) => await AskHash(answers, a[0]));
        InFiber(CSet, "include?", holds, async (answers, s, a) => await AskHash(answers, a[0]));
        InFiber(CSet, "member?", holds, async (answers, s, a) => await AskHash(answers, a[0]));
        InFiber(CSet, "===", holds, async (answers, s, a) => await AskHash(answers, a[0]));

        // text
        static bool inspects(Value s, Value _) => InspectsInRuby(s);
        InFiber(CArray, "inspect", inspects, async (answers, s, a) => await AskInspect(answers, s, true));
        InFiber(CArray, "to_s", inspects, async (answers, s, a) => await AskInspect(answers, s, true));
        InFiber(CHash, "inspect", inspects, async (answers, s, a) => await AskInspect(answers, s, true));
        InFiber(CHash, "to_s", inspects, async (answers, s, a) => await AskInspect(answers, s, true));
        InFiber(CStruct, "inspect", inspects, async (answers, s, a) => await AskInspect(answers, s, true));
        InFiber(CStruct, "to_s", inspects, async (answers, s, a) => await AskInspect(answers, s, true));
        InFiber(CData, "inspect", inspects, async (answers, s, a) => await AskInspect(answers, s, true));
        InFiber(CData, "to_s", inspects, async (answers, s, a) => await AskInspect(answers, s, true));
        InFiber(CRange, "inspect", inspects, async (answers, s, a) => await AskInspect(answers, s, true));
        InFiber(CKernel, "inspect", inspects, async (answers, s, a) => await AskInspect(answers, s, true));
        InFiber(CArray, "join", static (s, _) => JoinsInRuby(s), async (answers, s, a) =>
        {
            if (a.Length == 0 || a[0].O is RString || a[0].IsNil)
                await AskText(answers, (RArray)s.O);
        });
        Code puts = OwnMethod(CKernel, "puts"),
            print = OwnMethod(CKernel, "print"),
            inspectAll = OwnMethod(CKernel, "p"),
            putsTo = OwnMethod(CIO, "puts"),
            printTo = OwnMethod(CIO, "print");
        InFiber(CKernel, "puts", async (s, b, a) =>
        {
            var to = Stdout();
            if (!Array.Exists(a, x => PutsInRuby(x)))
                return await Write(puts, s, a);
            return to.OwnPuts && to.Object.O != s.O
                ? await ThenNil(Resolve(to.Object, "puts", true, false).ACallN(to.Object, null, a))
                : await PutsAsync(puts, s, a);
        });
        InFiber(CIO, "puts", async (s, b, a) => Array.Exists(a, x => PutsInRuby(x)) ? await PutsAsync(putsTo, s, a) : await Write(putsTo, s, a));
        static bool textInRuby(Value v) => WaitingMethod(v, "to_s") != null;
        InFiber(CKernel, "print", async (s, b, a) => Array.Exists(a, textInRuby) ? await PrintAsync(Stdout().Object, a) : await Write(print, s, a));
        InFiber(CIO, "print", async (s, b, a) => Array.Exists(a, textInRuby) ? await PrintAsync(s, a) : await Write(printTo, s, a));
        InFiber(CKernel, "p", async (s, b, a) =>
        {
            if (!Array.Exists(a, x => InspectsInRuby(x)))
                return await Write(inspectAll, s, a);
            foreach (var x in a) // one after the other, as what an object is asked for can print something itself
            {
                var answers = new Asked();
                await AskInspect(answers, x);
                await Write(inspectAll, s, [x], answers);
            }
            return a.Length == 1 ? a[0] : new RArray(a);
        });
        InFiber(CKernel, "String", async (s, b, a) =>
        {
            if (a.Length != 1 || WaitingMethod(a[0], "to_s") is not { } m || Converts(a[0]))
                return OwnMethod(CKernel, "String").CallN(s, b, a);
            var text = await m.ACall0(a[0], null);
            return text.O is RString ? text
                : throw Err(CTypeError, $"can't convert {Named(a[0])} to String ({Named(a[0])}#to_s gives {ClassOf(text).Real().Label})");
        });
        Waiting message = async (s, b, a) =>
        {
            return await Resolve(s, "to_s", true, false).ACall0(s, null);
        };
        InFiber(CException, "message", static (s, _) => WaitingMethod(s, "to_s") != null, message);

        // sorting
        static bool compares(Value s, Value _) => ComparesInRuby(s);
        Waiting sort = async (s, b, a) => await SortAsync(s);
        InFiber(CArray, "__sort", compares, sort);
        Waiting compareArrays = async (s, b, a) => await OrderAsync(s, a[0]);
        InFiber(CArray, "<=>", static (s, o) => o.O is RArray && ComparesInRuby(s), compareArrays);
        Waiting sortItself = async (s, b, a) =>
        {
            var sorted = (RArray)(await SortAsync(s)).O;
            MutA(s).Update(_ => sorted.ToArray());
            return s;
        };
        InFiber(CArray, "__sort!", compares, sortItself);
        InFiber(CArray, "__sortb", async (s, b, a) =>
        {
            var x = Copy(Ar(s));
            await MergeSortAsync(x, b);
            return new RArray(x);
        });
        Waiting sortKeys = async (s, b, a) =>
        {
            Value[] x = Copy(Ar(s)),
                keys = Copy(Ar(a[0]));
            if (keys.Length != x.Length)
                throw Err(CRuntimeError, "array modified during sort_by");
            var order = Enumerable.Range(0, x.Length).Select(i => new Value((long)i)).ToArray();
            await MergeSortAsync(order, null, keys);
            return ArrOf(order.Select(i => x[i.N]));
        };
        InFiber(CArray, "__sort_keys", static (s, keys) => ComparesInRuby(keys), sortKeys);
        Waiting minmax = async (s, b, a) =>
        {
            var all = Ar(s);
            var m = all.Get(0);
            long want = a[0].N;
            if (want == 3)
                return await BothAsync(all);
            for (int i = 1; all.TryGet(i, out var v); i++)
                if (want is 1 or -1 ? Math.Sign(await CompareAsync(v, m)) == want : Math.Sign(await CompareAsync(m, v)) == want / -2)
                    m = v;
            return m;
        };
        InFiber(CArray, "__minmax", compares, minmax);
        static async Task<Value> BothAsync(RArray all)
        {
            Value low = Nil,
                high = Nil;
            for (int i = 0; all.TryGet(i, out var p); i += 2)
            {
                var q = p;
                if (all.TryGet(i + 1, out var next) && await CompareAsync(p, next) is not 0 and var way)
                    (p, q) = way < 0 ? (p, next) : (next, p);
                if (i == 0 || await CompareAsync(p, low) < 0)
                    low = p;
                if (i == 0 || await CompareAsync(q, high) > 0)
                    high = q;
            }
            return ArrOf([low, high]);
        }

        // blocks in a class
        foreach (var name in new[] { "class_eval", "module_eval" })
            InFiber(CModule, name, async (s, b, a) => await InClassAsync((RClass)s.O, b, [s]));
        foreach (var name in new[] { "class_exec", "module_exec" })
            InFiber(CModule, name, async (s, b, a) => await InClassAsync((RClass)s.O, b ?? throw Err(CLocalJump, "no block given"), a));
        Code newClass = OwnMethod(Sing(CClass), "new"),
            newModule = OwnMethod(Sing(CModule), "new"),
            define = OwnMethod(Sing(CData), "define");
        InFiber(Sing(CClass), "new", async (s, b, a) => await ThenInClass(newClass, s, b, a));
        InFiber(Sing(CData), "define", async (s, b, a) => await ThenInClass(define, s, b, a));
        var plainInitialize = OwnMethod(CModule, "initialize");
        InFiber(Sing(CModule), "new", async (s, b, a) =>
            ((RClass)s.O).Find("initialize") == plainInitialize ? await ThenInClass(newModule, s, b, a) : newModule.CallN(s, b, a));

        static async Task<Value> SortAsync(Value s)
        {
            var x = Copy(Ar(s));
            await MergeSortAsync(x, null);
            return new RArray(x);
        }

        static async Task<Value> ThenNil(Task<Value> task)
        {
            await task;
            return Nil;
        }
    }

    /// <summary>Whether a Hash calls a method for the hash of a key that can suspend.</summary>
    [CompiledCode]
    public static bool HashesInRuby(Value key) => key.O is RArray ? HashesInRuby(key, 0) : WaitingMethod(key, "hash") != null;

    static bool HashesInRuby(Value key, int depth) =>
        key.O.Class != CArray && WaitingMethod(key, "hash") is { Frame: null } || ElementsHashInRuby(key, depth);

    static bool ElementsHashInRuby(Value key, int depth = 0)
    {
        foreach (var x in ((RArray)key.O).Now)
            if (x.O is RArray ? depth > 20 || HashesInRuby(x, depth + 1) : x.O != null && WaitingMethod(x, "hash") != null)
                return true;
        return false;
    }

    /// <summary>Runs something that needs the hash of a key.</summary>
    static async Task<T> WithHash<T>(Value key, Func<T> run)
    {
        var answers = new Asked();
        await AskHash(answers, key);
        return Using(answers, run);
    }

    /// <summary>Hash#[]</summary>
    static async Task<Value> ElementAsync(RHash h, Value key)
    {
        Value v = default;
        bool found = false;
        if (!AsksForHash(h, key))
            found = h.Try(key, out v);
        else
            found = await WithHash(key, () => h.Try(key, out v));
        return found ? v
            : OwnDefault(h) is { } m ? await m.ACall1(h, null, key)
            : h.DefP is { } p ? Un(await p.ACall2(p.Self, null, h, key))
            : h.Def;
    }

    /// <summary>HashPut for a key with its own method hash.</summary>
    [CompiledCode]
    public static async Task<Value> HashPutAsync(Value h, Value key, Value v) =>
        await WithHash(key, () =>
        {
            HashPut(h, key, v);
            return h;
        });
}
