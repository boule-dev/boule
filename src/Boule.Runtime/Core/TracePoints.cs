using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>The events of TracePoint. The names are those in Ruby.</summary>
[Flags]
enum TraceEvents
{
    None = 0,
    line = 1,
    call = 1 << 1,
    @return = 1 << 2,
    c_call = 1 << 3,
    c_return = 1 << 4,
    b_call = 1 << 5,
    b_return = 1 << 6,
    @class = 1 << 7,
    end = 1 << 8,
    raise = 1 << 9,
    rescue = 1 << 10,
    thread_begin = 1 << 11,
    thread_end = 1 << 12,
    fiber_switch = 1 << 13,
    script_compiled = 1 << 14,

    OfMethods = call | @return,
    OfBuiltIns = c_call | c_return,
    OfThreads = thread_begin | thread_end,
    NotYet = line | b_call | b_return,
}

sealed class TracePointObj(RClass c) : RObject(c)
{
    internal TraceEvents Events;
    internal Proc Block;
    internal volatile bool On;

    /// <summary>The only thread whose events count, or null.</summary>
    internal ThreadObj Thread;

    /// <summary>What the only method whose events count has in common with its copies, or null. See Code.Origin.</summary>
    internal object Target;
}

/// <summary>What happens in a thread while the blocks of TracePoints run for it. One for each thread, used again for each event.</summary>
sealed class TraceState
{
    /// <summary>None if no block of a TracePoint runs.</summary>
    internal readonly ThreadObj Thread = ThreadObj.Current;
    internal TraceEvents Event;
    internal Value Self,
        Result;
    internal Code Method;
    internal RObject Error;
    internal RString Script;

    // Null and 0 if only the stack tells, which takes long and which few blocks ask for
    internal string File;
    internal int Line;
    internal RubyFrame? Frame;
}

/// <summary>
/// Takes the place of a method at call sites while a TracePoint wants to know of calls. Lookup makes it, and forgets it when that is over,
/// so nothing is slower without a TracePoint. Loops and methods that became part of their callers see another method and make the ordinary call.
/// </summary>
[StackTraceHidden]
sealed class TracedCode : Code
{
    internal readonly Code Real;
    readonly TraceEvents before,
        after;
    readonly string file;
    readonly int line,
        lastLine;

    internal TracedCode(Code m, bool builtIn)
    {
        Real = m;
        (before, after) = builtIn ? (TraceEvents.c_call, TraceEvents.c_return) : (TraceEvents.call, TraceEvents.@return);
        if (!builtIn && RT.SignatureOf(m) is { } at)
            (file, line, lastLine) = (at.File, at.Line, Math.Max(at.Line, at.LastLine));
        (Name, Owner, CopiedFrom, Alias, V) = (m.Name, m.Owner, m.CopiedFrom, m.Alias, m.V);
        (Arity, MaxArgs, Cref, Refs) = (m.Arity, m.MaxArgs, m.Cref, m.Refs);
        (UsesMatch, OnlyReadsMatch, TakesCell) = (m.UsesMatch, m.OnlyReadsMatch, m.TakesCell);
        SameAs(m);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Enter(Value self)
    {
        if (RT.Traces(before))
            RT.Trace(before, self, Real, file, line);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Leave(Value self, Value result)
    {
        if (RT.Traces(after))
            RT.Trace(after, self, Real, file, lastLine, RT.IsUnw(result) ? RT.Nil : result);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Call0(Value s, Proc b)
    {
        Enter(s);
        var r = RT.Nil;
        try
        {
            return r = Real.Call0(s, b);
        }
        finally
        {
            Leave(s, r);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Call1(Value s, Proc b, Value x)
    {
        Enter(s);
        var r = RT.Nil;
        try
        {
            return r = Real.Call1(s, b, x);
        }
        finally
        {
            Leave(s, r);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Call2(Value s, Proc b, Value x, Value y)
    {
        Enter(s);
        var r = RT.Nil;
        try
        {
            return r = Real.Call2(s, b, x, y);
        }
        finally
        {
            Leave(s, r);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Call3(Value s, Proc b, Value x, Value y, Value z)
    {
        Enter(s);
        var r = RT.Nil;
        try
        {
            return r = Real.Call3(s, b, x, y, z);
        }
        finally
        {
            Leave(s, r);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value CallN(Value s, Proc b, Value[] a)
    {
        Enter(s);
        var r = RT.Nil;
        try
        {
            return r = Real.CallN(s, b, a);
        }
        finally
        {
            Leave(s, r);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b)
    {
        Enter(s);
        var r = RT.Nil;
        try
        {
            return r = await Real.ACall0(s, b);
        }
        finally
        {
            Leave(s, r);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x)
    {
        Enter(s);
        var r = RT.Nil;
        try
        {
            return r = await Real.ACall1(s, b, x);
        }
        finally
        {
            Leave(s, r);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y)
    {
        Enter(s);
        var r = RT.Nil;
        try
        {
            return r = await Real.ACall2(s, b, x, y);
        }
        finally
        {
            Leave(s, r);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z)
    {
        Enter(s);
        var r = RT.Nil;
        try
        {
            return r = await Real.ACall3(s, b, x, y, z);
        }
        finally
        {
            Leave(s, r);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
    {
        Enter(s);
        var r = RT.Nil;
        try
        {
            return r = await Real.ACallN(s, b, a);
        }
        finally
        {
            Leave(s, r);
        }
    }
}

/// <summary>TracePoint.</summary>
public static partial class RT
{
    /// <summary>The method that runs a string of code, such as Kernel#eval, given its name in backtraces.</summary>
    static Code EvaluatorOf(string via) =>
        via?.Split('#') is [var c, var name] && TryOwnConst(CObject, c, out var v) && v.O is RClass k && k.M.TryGetValue(name, out var m) ? m : null;

    /// <summary>All events that some TracePoint waits for. None nearly always, so this is all that anybody else looks at.</summary>
    static TraceEvents traced;

    /// <summary>The TracePoints that are on, the newest first. Replaced, never changed.</summary>
    static volatile TracePointObj[] tracePoints = [];
    static readonly Lock tracePointsLock = new();

    [ThreadStatic]
    static TraceState traceState;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Traces(TraceEvents e) => (traced & e) != 0;

    /// <summary>Runs the blocks for an event. Only to be called if Traces says that there can be any.</summary>
    /// <param name="file">Null if the stack has to tell the place.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Trace(TraceEvents e, Value self, Code method, string file, int line, Value? result = null, RObject error = null, RString script = null)
    {
        var state = traceState ??= new();
        // The block itself does not cause events. And if it had no room it would raise another error in each method that a SystemStackError leaves
        if (state.Event != 0 || !HasRoom())
            return;
        // The block must not change what the program sees: $!, $~, $_ and what is on its way to the method that is about to start
        var (outerError, match, lastLineRead, hasLine, cell, callersCell, from) = (CurError, lastM, lastLine, hasLastLine, usedCell, CallersCell, call);
        (state.Self, state.Method, state.File, state.Line, state.Result) = (self, method, file, line, result ?? Nil);
        (state.Error, state.Script, state.Frame) = (error, script, null);
        state.Event = e;
        CurError = null;
        try
        {
            var all = tracePoints;
            foreach (var t in all)
                if (t.Target == null)
                    RunTrace(t, state, e, method);
            foreach (var t in all) // as in CRuby, after those for everything
                if (t.Target != null)
                    RunTrace(t, state, e, method);
        }
        finally
        {
            state.Event = 0;
            (state.Self, state.Method, state.Result, state.Error, state.Script) = (default, null, default, null, null);
            (CurError, lastM, lastLine, hasLastLine, usedCell, CallersCell, call) = (outerError, match, lastLineRead, hasLine, cell, callersCell, from);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void RunTrace(TracePointObj t, TraceState state, TraceEvents e, Code method)
    {
        if (
            (t.Events & e) != 0
            && t.On
            && (t.Thread == null || t.Thread == state.Thread)
            && (t.Target == null || method != null && t.Target == method.Origin)
        )
            Un(t.Block.Call1(t.Block.Self, null, new(t)));
    }

    /// <summary>Whether a method counts as one in C, whose calls are c_call: it is C# or from prelude.rb, or attr_reader and the like made it.</summary>
    static bool IsBuiltIn(Code m) => m is AttrR or AttrW || SignatureOf(m) == null;

    /// <summary>What a call has to use for a method that was looked up.</summary>
    /// <param name="fromProgram">The program calls it, not a method that Boule comes with. Only then do built-in methods count.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Code WithTrace(Code m, bool fromProgram) =>
        (traced & (TraceEvents.OfMethods | TraceEvents.OfBuiltIns)) == 0 ? m : TracedIfWanted(m, fromProgram);

    /// <summary>What a method in C# has to use for a method that it found itself, without a call site.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Code Traced(this Code m) => WithTrace(m, false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Code TracedIfWanted(Code m, bool fromProgram)
    {
        if (m is null or TracedCode or NoSuchMethod or NoSuperMethod or Missing || m.Internal || m is Boule.Runtime.Send or ProcCall || m.Owner == CTracePoint || m.Owner is { IsSing: true } s && s.Attached == CTracePoint)
            return m;
        bool builtIn = IsBuiltIn(m);
        // With this method the gem power_assert finds out whether it can work. It would also need RubyVM::InstructionSequence and events for
        // operators. Without it, test-unit uses assertions of its own, but only if power_assert says so
        if (builtIn && m.Name == "__id__")
            return m;
        return builtIn ? fromProgram && Traces(TraceEvents.OfBuiltIns) ? new TracedCode(m, true) : m
            : Traces(TraceEvents.OfMethods) ? new TracedCode(m, false)
            : m;
    }

    static RClass CTracePoint;

    /// <summary>Switches a TracePoint on or off.</summary>
    /// <returns>Whether it was on.</returns>
    static bool SetTrace(TracePointObj t, bool on)
    {
        lock (tracePointsLock)
        {
            if (t.On == on)
                return on;
            t.On = on;
            var others = tracePoints.Where(x => x != t);
            tracePoints = on ? [t, .. others] : [.. others];
            var before = traced;
            traced = tracePoints.Aggregate(TraceEvents.None, (all, x) => all | x.Events);
            // Call sites have to look again. Those that looked while this ran notice that the epoch is another one
            if (((before ^ traced) & (TraceEvents.OfMethods | TraceEvents.OfBuiltIns)) != 0)
                Invalidate(null);
            return !on;
        }
    }

    static TraceState TraceNow => traceState is { Event: not 0 } now ? now : throw Err(CRuntimeError, "access from outside");

    static TraceState TraceOf(TraceEvents events) =>
        TraceNow is var now && (now.Event & events) != 0 ? now : throw Err(CRuntimeError, "not supported by this event");

    /// <summary>Where it happened.</summary>
    static RubyFrame? PlaceOf(TraceState now)
    {
        if ((now.Event & TraceEvents.OfThreads) != 0)
            return null;
        if (now.File != null)
            return new(now.File, now.Line, null);
        if (now.Frame == null)
        {
            var frames = Backtrace.CallersOf(nameof(Trace));
            // raise is over for CRuby when the event comes
            now.Frame = frames.FirstOrDefault(f => now.Event != TraceEvents.raise || f.Label != "Kernel#raise");
        }
        return now.Frame is { File: not null } known ? known : null;
    }

    /// <summary>The method around the place of an event that has none of its own, such as raise: its name, and the class it is in.</summary>
    static (string Name, RClass In) MethodAround(TraceState now)
    {
        if ((now.Event & (TraceEvents.OfThreads | TraceEvents.@class | TraceEvents.end)) != 0 || PlaceOf(now) is not { Label: { } label })
            return default;
        label = label[(label.LastIndexOf(" in ") is >= 0 and var at ? at + 4 : 0)..];
        if (label.StartsWith('<'))
            return default;
        int hash = label.IndexOf('#'),
            dot = label.IndexOf('.'),
            end = hash > 0 ? hash : dot;
        if (end <= 0 || !char.IsUpper(label[0]))
            return (label, null);
        var c = CObject;
        foreach (var part in label[..end].Split("::"))
            if (!(TryOwnConst(c, part, out var v) && v.O is RClass inner))
                return (label[(end + 1)..], null);
            else
                c = inner;
        return (label[(end + 1)..], hash > 0 ? c : Sing(c));
    }

    static string InspectTrace(TracePointObj t)
    {
        if (traceState is not { Event: not 0 } now)
            return t.On ? "#<TracePoint:enabled>" : "#<TracePoint:disabled>";
        if ((now.Event & TraceEvents.OfThreads) != 0)
            return $"#<TracePoint:{now.Event} {Inspect(now.Self)}>";
        var method = (now.Event & (TraceEvents.OfMethods | TraceEvents.OfBuiltIns)) != 0 ? $" '{now.Method.Name}'" : "";
        var place = PlaceOf(now);
        return $"#<TracePoint:{now.Event}{method} {place?.File}:{place?.Line ?? 0}>";
    }

    static TraceEvents EventsNamed(Value v)
    {
        if (v.O is not (RSymbol or RString))
        {
            if (!Responds(v, "to_sym"))
                throw Err(CTypeError, $"no implicit conversion of {Kind(v)} into Symbol");
            var name = Send(v, "to_sym");
            v = name.O is RSymbol ? name : throw Err(CTypeError, $"can't convert {Kind(v)} to Symbol ({Kind(v)}#to_sym gives {ClassOf(name).Real().Label})");
        }
        var events = ToS(v) switch
        {
            "a_call" => TraceEvents.call | TraceEvents.b_call | TraceEvents.c_call,
            "a_return" => TraceEvents.@return | TraceEvents.b_return | TraceEvents.c_return,
            var s when s is not (nameof(TraceEvents.None) or nameof(TraceEvents.OfMethods) or nameof(TraceEvents.OfBuiltIns) or nameof(TraceEvents.OfThreads) or nameof(TraceEvents.NotYet))
                && Enum.IsDefined(typeof(TraceEvents), s) => Enum.Parse<TraceEvents>(s),
            var s => throw Err(CArgumentError, "unknown event: " + s),
        };
        return events;
    }

    static TracePointObj NewTrace(Value c, Proc block, Value[] names)
    {
        var events = names.Aggregate(TraceEvents.None, (all, x) => all | EventsNamed(x));
        if (names.Length == 0)
            events = (TraceEvents)(((int)TraceEvents.script_compiled << 1) - 1);
        if (block == null)
            throw Err(CArgumentError, "must be called with a block");
        if ((events & TraceEvents.NotYet) != 0)
            throw Err(CNotImpl, $"TracePoint does not support these events yet: {events & TraceEvents.NotYet}");
        return new((RClass)c.O) { Events = events, Block = block };
    }

    /// <summary>What TracePoint#enable does before it runs its block.</summary>
    /// <param name="thread">True if the program does not say.</param>
    static bool EnableTrace(TracePointObj t, Value target, Value line, Value thread, bool withBlock)
    {
        if (!line.IsNil)
            throw target.IsNil ? Err(CArgumentError, "only target_line is specified")
                : Err(CArgumentError, "target_line is specified, but line event is not specified");
        if (thread.O == TrueO)
            thread = withBlock && target.IsNil ? new(ThreadObj.Current) : Nil;
        else if (!thread.IsNil && thread.O is not ThreadObj)
            throw Err(CTypeError, $"wrong argument type {ClassOf(thread).Real().Label} (expected VM/thread)");
        if (!target.IsNil)
        {
            if (t.On)
                throw Err(CArgumentError, "can't nest-enable a targeting TracePoint");
            var origin = target.O switch
            {
                MethodObj m when !IsBuiltIn(m.Code) => m.Code.Origin,
                Proc p and not CodeProc => p,
                _ => throw Err(CArgumentError, "specified target is not supported"),
            };
            if (origin is Proc || (t.Events & TraceEvents.OfMethods) == 0)
                throw Err(CArgumentError, "can not enable any hooks");
            t.Target = origin;
        }
        else if (t is { On: true, Target: not null })
            throw Err(CArgumentError, "can't nest-enable a targeting TracePoint");
        if (!t.On)
            t.Thread = thread.O as ThreadObj;
        return SetTrace(t, true);
    }

    static bool DisableTrace(TracePointObj t, bool withBlock)
    {
        if (withBlock && t.Target != null)
            throw Err(CArgumentError, "can't disable a targeting TracePoint in a block");
        bool was = SetTrace(t, false);
        if (!withBlock)
            (t.Target, t.Thread) = (null, null);
        return was;
    }

    static void BootTracePoints()
    {
        var c = CTracePoint = Cl("TracePoint", CObject);
        c.Allocator = k => throw Err(CTypeError, $"allocator undefined for {k.Label}");
        static TracePointObj T(Value v) => (TracePointObj)v.O;
        DN(Sing(c), "new", (s, b, a) => NewTrace(s, b, a));
        DN(Sing(c), "trace", (s, b, a) =>
        {
            var t = NewTrace(s, b, a);
            SetTrace(t, true);
            return t;
        });

        var prim = Sing((RClass)CObject.K["Primitive"].O);
        // Rational(x, exception: false) has no events for the errors that it hides, but a method of the program can raise others
        DN(prim, "hide_raises", (s, b, a) =>
        {
            bool before = hidesRaises;
            hidesRaises |= a.All(x => x.O is not RObject);
            return before;
        });
        D1(prim, "show_raises", (s, a) => hidesRaises = Truthy(a));

        // for the methods with a block in prelude.rb
        DN(prim, "enable_trace", (s, b, a) => EnableTrace(T(a[0]), a[1], a[2], a[3], Truthy(a[4])));
        DN(prim, "disable_trace", (s, b, a) => DisableTrace(T(a[0]), Truthy(a[1])));
        D1(prim, "resume_trace", (s, a) => SetTrace(T(a), true));
        D0(prim, "allow_trace", s =>
        {
            if (traceState is not { Event: not 0 } now)
                throw Err(CRuntimeError, "No need to allow reentrance.");
            traceState = null;
            return new Holder(now);
        });
        D1(prim, "forbid_trace", (s, a) =>
        {
            traceState = (TraceState)((Holder)a.O).O2;
            return Nil;
        });

        D0(c, "enabled?", s => T(s).On);
        D0(c, "inspect", s => V(InspectTrace(T(s))));
        D0(c, "event", s => RSymbol.Get(TraceNow.Event.ToString()));
        D0(c, "path", s => PlaceOf(TraceNow) is { } at ? V(at.File) : Nil);
        D0(c, "lineno", s => (long)(PlaceOf(TraceNow)?.Line ?? 0));
        D0(c, "method_id", s => (TraceNow.Method?.Name ?? MethodAround(TraceNow).Name) is { } n ? RSymbol.Get(n) : Nil);
        D0(c, "callee_id", s => (TraceNow.Method is { } m ? m.Alias?.Name ?? m.Name : MethodAround(TraceNow).Name) is { } n ? RSymbol.Get(n) : Nil);
        D0(c, "defined_class", s => (TraceNow.Method is { } m ? m.CopiedFrom ?? m.Owner : MethodAround(TraceNow).In) is { } k ? k : Nil);
        D0(c, "self", s =>
            (TraceNow.Event & (TraceEvents.raise | TraceEvents.rescue | TraceEvents.fiber_switch)) == 0
                ? TraceNow.Self
                : throw Err(CNotImpl, $"TracePoint#self is not known for {TraceNow.Event}")
        );
        // The variables of a method are not kept where a Binding could find them. nil is what CRuby gives for c_call
        D0(c, "binding", s =>
        {
            _ = TraceNow;
            return Nil;
        });
        D0(c, "parameters", s => Pairs(ParametersOf(TraceOf(TraceEvents.OfMethods | TraceEvents.OfBuiltIns).Method)));
        D0(c, "return_value", s => TraceOf(TraceEvents.@return | TraceEvents.c_return).Result);
        D0(c, "raised_exception", s => TraceOf(TraceEvents.raise | TraceEvents.rescue).Error);
        D0(c, "eval_script", s => TraceOf(TraceEvents.script_compiled).Script is { } script ? script : Nil);
        D0(c, "instruction_sequence", s =>
        {
            TraceOf(TraceEvents.script_compiled);
            throw Err(CNotImpl, "Boule compiles to .NET IL and has no RubyVM::InstructionSequence");
        });
    }
}
