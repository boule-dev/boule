using System.Collections.Concurrent;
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

    /// <summary>No event of Ruby: the probes note the frames, for a debugger.</summary>
    frames = 1 << 15,

    OfMethods = call | @return,
    OfBuiltIns = c_call | c_return,
    OfThreads = thread_begin | thread_end,
    OfBlocks = b_call | b_return,

    /// <summary>Only code with probes has these.</summary>
    OfProbes = line | OfBlocks,

    /// <summary>What a TracePoint for one method or block can wait for.</summary>
    OfTargets = OfProbes | OfMethods | rescue,
}

sealed class TracePointObj(RClass c) : RObject(c)
{
    internal TraceEvents Events;
    internal Proc Block;

    /// <summary>What it waits for while it is on, otherwise null.</summary>
    internal volatile TraceWait Now;
    internal bool On => Now != null;

    /// <summary>The only thread whose events count, or null. For TraceWait.</summary>
    internal ThreadObj Thread;

    /// <summary>The only method or block whose events count, or null. For TraceWait.</summary>
    internal TraceTarget Target;
}

/// <summary>
/// A TracePoint that is on. Never changed, because other threads can still use it after `disable`: they must not see it with the target of
/// another `enable`, or without one.
/// </summary>
sealed record TraceWait(TracePointObj Point, TraceEvents Events, TraceTarget Target, ThreadObj Thread);

/// <summary>The code whose events a TracePoint waits for: a method or a block, and all that is written inside it.</summary>
/// <param name="Method">What a method has in common with its copies, see Code.Origin. Null for a block.</param>
/// <param name="Line">The only line whose events count, or 0.</param>
/// <param name="Around">For code that a debugger has found in the source: how many blocks there are around it.</param>
sealed record TraceTarget(object Method, Type Block, Signature Place, int Line, int? Around = null)
{
    readonly ConcurrentDictionary<Type, bool> known = new();
    readonly int depth = Around ?? (Block == null ? 0 : DepthOf(Block));

    internal bool Has(Code method) => Method != null && method?.Origin == Method;

    /// <summary>Whether a debugger has found it in the source. Only the probes of a method tell that it is the one.</summary>
    internal bool IsPlace => Around != null;

    /// <summary>Whether a method has some of the code, which a debugger only knows by its place.</summary>
    internal bool IsIn(Code method)
    {
        if (!IsPlace)
            return Has(method);
        if (RT.SignatureOf(method) is not { } at || at.File != Place.File)
            return false;
        var (first, last) = Line != 0 ? (Line, Line) : (Place.Line, Math.Max(Place.Line, Place.LastLine));
        return at.Line <= last && first <= Math.Max(at.Line, at.LastLine);
    }

    /// <param name="body">The Code or Proc with a probe.</param>
    internal bool HasBody(object body) => body is Code method && Has(method) || Has(body.GetType());

    /// <summary>Whether the code of a class is inside. Which class it is in does not tell, because a method with probes has other ones.</summary>
    bool Has(Type code) =>
        code == Block
        || known.GetOrAdd(code, t => Backtrace.SignatureOf(t) is { } at && Has(at.File, at.Line, at.LastLine) && (at.Line != Place.Line || at.LastLine != Place.LastLine || DepthOf(t) > depth));

    /// <summary>Whether its line, if there is one, is between the first and the last of a method or block.</summary>
    internal bool HasLineIn(object body) => Line == 0 || Backtrace.SignatureOf(body.GetType()) is { } at && at.Line <= Line && Line <= Math.Max(at.Line, at.LastLine);

    internal bool Has(string file, int first, int last) => file == Place.File && first >= Place.Line && Math.Max(first, last) <= Math.Max(Place.Line, Place.LastLine);

    /// <summary>How many blocks there are around it, for those that begin and end in the same line.</summary>
    internal static int DepthOf(Type code)
    {
        var label = Backtrace.Find(code)?.Label ?? "";
        return label.StartsWith("block (") ? int.Parse(label.AsSpan(7, label.IndexOf(' ', 7) - 7))
            : label.StartsWith("block in ") ? 1
            : 0;
    }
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

    /// <summary>The body of a class that has told of its `end` itself.</summary>
    internal object Ended;
    internal RObject Error;
    internal RString Script;

    /// <summary>For script_compiled, the name of the file.</summary>
    internal string Loaded;

    /// <summary>The Code or Proc whose first line comes next and does not count.</summary>
    internal object Begun;

    // Null and 0 if only the body or the stack tells, which takes longer and which few blocks ask for
    internal string File;
    internal int Line;
    internal RubyFrame? Frame;

    // For code with probes
    internal object Body; // the Code or Proc
    internal Env Variables;
    internal Proc Given;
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
    public override Value Raw0(Value s, Proc b)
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
    public override Value Raw1(Value s, Proc b, Value x)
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
    public override Value Raw2(Value s, Proc b, Value x, Value y)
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
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z)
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
    public override Value RawN(Value s, Proc b, Value[] a)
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
    static volatile TraceWait[] tracePoints = [];
    /// <summary>The line of a breakpoint, if no TracePoint waits for the events of other lines. Otherwise 0.</summary>
    static volatile int onlyLine;
    static readonly Lock tracePointsLock = new();

    [ThreadStatic]
    static TraceState traceState;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool Traces(TraceEvents e) => (traced & e) != 0;

    /// <summary>Whether this thread runs the block of a TracePoint.</summary>
    internal static bool InTraceBlock => traced != 0 && traceState is { Event: not 0 };

    /// <summary>Runs the blocks for an event. Only to be called if Traces says that there can be any.</summary>
    /// <param name="file">Null if the stack has to tell the place.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void Trace(TraceEvents e, Value self, Code method, string file, int line, Value? result = null, RObject error = null, RString script = null,
        object body = null, Env variables = null, Proc given = null)
    {
        var state = traceState ??= new();
        // The block itself does not cause events. And if it had no room it would raise another error in each method that a SystemStackError leaves
        if (state.Event != 0 || !HasRoom())
            return;
        // The block must not change what the program sees: $!, $~, $_ and what is on its way to the method that is about to start
        var (outerError, match, lastLineRead, hasLine, cell, callersCell, from) = (CurError, lastM, lastLine, hasLastLine, usedCell, CallersCell, call);
        (state.Self, state.Method, state.File, state.Line, state.Result) = (self, method, file, line, result ?? Nil);
        (state.Error, state.Script, state.Frame) = (error, script, null);
        (state.Body, state.Variables, state.Given) = (body, variables, given);
        if (e == TraceEvents.script_compiled)
            (state.Loaded, state.File) = (file, null);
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
            (state.Self, state.Method, state.Result, state.Error, state.Script, state.Loaded) = (default, null, default, null, null, null);
            (state.Body, state.Variables, state.Given) = (null, null, null);
            (CurError, lastM, lastLine, hasLastLine, usedCell, CallersCell, call) = (outerError, match, lastLineRead, hasLine, cell, callersCell, from);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void RunTrace(TraceWait t, TraceState state, TraceEvents e, Code method)
    {
        if (
            (t.Events & e) != 0
            && t.Point.Now == t
            && (t.Thread == null || t.Thread == state.Thread)
            && (t.Target == null || IsWithin(t.Target, state))
        )
            Un(t.Point.Block.Call1(t.Point.Block.Self, null, new(t.Point)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsWithin(TraceTarget target, TraceState now) =>
        target.Line != 0 ? now.Event == TraceEvents.line && now.Line == target.Line && target.HasBody(now.Body)
        : (now.Event & TraceEvents.OfMethods) != 0 && target.Has(now.Method) || (
            now.Body != null ? target.HasBody(now.Body)
            : (now.Event & (TraceEvents.@class | TraceEvents.end)) != 0 ? target.Has(now.File, now.Line, now.Line)
            : now.Event == TraceEvents.rescue && PlaceOf(now) is { } at && target.Has(at.File, at.Line, at.Line)
        );

    // ---- probes in compiled code

    /// <summary>Whether to call the methods below.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Tracing() => traced != 0;

    /// <summary>Whether code that is about to be compiled needs probes, even if it does not mention TracePoint itself.</summary>
    public static bool WantsProbes => Traces(TraceEvents.OfProbes) && tracePoints.Any(t => t.Target == null && (t.Events & TraceEvents.OfProbes) != 0);

    /// <summary>The same for a file, which a debugger may want them for.</summary>
    public static bool WantsProbesIn(string file) => WantsProbes || IsDebugged(file);

    /// <summary>The main program is ready. A library from the command line may wait for it.</summary>
    /// <param name="source">That of -e.</param>
    public static void CompiledMain(byte[] source)
    {
        if (Traces(TraceEvents.script_compiled))
            Trace(TraceEvents.script_compiled, Main, null, Backtrace.MainFile, 0, script: source == null ? null : new RString(source, -1) { Enc = REnc.Utf8 });
    }

    /// <summary>Before the first statement of a line.</summary>
    /// <param name="body">The Code or Proc.</param>
    /// <param name="given">The block of the method. Not used if the body is a Proc.</param>
    /// <param name="variables">Null if a Binding could not find them.</param>
    [CompiledCode]
    public static void TraceLine(int line, Value self, object body, Proc given, Env variables)
    {
        if (Traces(TraceEvents.frames))
            NoteFrame(body, self, given, variables);
        if (Traces(TraceEvents.line) && (onlyLine == 0 || onlyLine == line) && !HasJustBegun(body))
            Trace(TraceEvents.line, self, MethodOf(body), null, line, body: body, variables: variables, given: given);
    }

    /// <summary>Before TraceStart in a block. If it is a method, too, the first event is `call`.</summary>
    /// <param name="atFirstLine">Whether that is at the first line of the body. It is not if there are default values, which CRuby computes at the line where the block begins.</param>
    [CompiledCode]
    public static void TraceMethodStart(bool atFirstLine, Value self, object body, Proc given, Env variables)
    {
        if (!IsMethod(body))
            return;
        if (Traces(TraceEvents.frames))
            PushFrame(body, self, given, variables);
        if (!Traces(TraceEvents.call))
            return;
        bool before = TracesLinesOf(body);
        Trace(TraceEvents.call, self, MethodOf(body), null, 0, body: body, variables: variables, given: given);
        if (atFirstLine && !before && TracesAllLines)
            (traceState ??= new()).Begun = body;
    }

    /// <summary>When a method or block has its arguments.</summary>
    [CompiledCode]
    public static void TraceStart(Value self, object body, Proc given, Env variables)
    {
        if (Traces(TraceEvents.frames) && !IsMethod(body))
            PushFrame(body, self, given, variables);
        var e = body is Proc ? TraceEvents.b_call : TraceEvents.call;
        if (!Traces(e))
            return;
        bool before = TracesLinesOf(body);
        Trace(e, self, MethodOf(body), null, 0, body: body, variables: variables, given: given);
        if (!before && TracesAllLines)
            (traceState ??= new()).Begun = body;
    }

    /// <summary>Whether a TracePoint waits for lines of a method or block. As in CRuby, one for a single line, such as a breakpoint, switches on the events of all of them.</summary>
    static bool TracesLinesOf(object body) =>
        TracesAllLines || Traces(TraceEvents.line) && tracePoints.Any(t => t.Target is { } target && (t.Events & TraceEvents.line) != 0 && target.HasBody(body) && target.HasLineIn(body));

    static bool TracesAllLines => Traces(TraceEvents.line) && tracePoints.Any(t => t.Target == null && (t.Events & TraceEvents.line) != 0);

    /// <summary>
    /// A TracePoint for lines that begins during the event `call` does not get the first line of the method: in CRuby both events belong to the same instruction.
    /// Without this, a debugger that stops at a method would stop at the same place again.
    /// </summary>
    static bool HasJustBegun(object body)
    {
        if (traceState is not { Begun: { } begun } now)
            return false;
        now.Begun = null;
        return begun == body;
    }

    /// <summary>When a method or block ends, in whatever way.</summary>
    /// <param name="line">Where an error, a jump or a `return` ended it, 0 if it ran to its end.</param>
    [CompiledCode]
    public static void TraceEnd(Value result, int line, Value self, object body, Proc given, Env variables)
    {
        var e = body is not Proc ? TraceEvents.@return : IsMethod(body) ? TraceEvents.@return | TraceEvents.b_return : TraceEvents.b_return;
        if (Traces(e))
            foreach (var one in (ReadOnlySpan<TraceEvents>)[TraceEvents.b_return, TraceEvents.@return])
                if ((e & one) != 0 && Traces(one))
                    Trace(one, self, MethodOf(body), null, line, IsUnw(result) ? Nil : result, body: body, variables: variables, given: given);
        if (Traces(TraceEvents.frames))
            PopFrame(body);
    }

    /// <summary>Whether a block is the body of a method that define_method made, which has the events of both.</summary>
    static bool IsMethod(object block) => block is Proc { Home: ProcMethod { Block: var body } } && body.GetType() == block.GetType();

    /// <summary>The method that code belongs to. Null in the body of a class and outside of methods.</summary>
    static Code MethodOf(object body)
    {
        var home = body as Code ?? (body as Proc)?.Home;
        return home is ProcMethod || home is { Name: not null, Owner: not null } ? home : null;
    }

    static readonly ConditionalWeakTable<LazyUnit, LazyUnit> withProbes = new();

    /// <summary>The method with probes, if some TracePoint needs them and there is source for it.</summary>
    static Code Probed(Code m)
    {
        if (m is KeepKw { Method: var marked } k)
        {
            var probed = Probed(marked);
            if (SignatureOf(probed).Events == null)
                return m;
            // The method inside sends the events, so it has to know what only the one around it knows
            if (probed == marked)
                probed = marked.Clone();
            (probed.Alias, probed.KeepsKw) = (k.Alias, true);
            return k.With(probed);
        }
        if (m.Source is not { } unit || !NeedsProbes(m, unit) || withProbes.GetValue(unit, u => u.ForTracePoint() ?? u) is var other && other == unit)
            return m;
        return m.CompiledFrom(other);
    }

    static bool NeedsProbes(Code m, LazyUnit unit)
    {
        // The debugger steps with a TracePoint for all lines, but its own methods are none of the frames that it looks at. One that is the target has to have them,
        // and for `trace object` they need a binding
        bool ofDebugger = false;
        if (HasDebugger && SignatureOf(m)?.File is { } file)
        {
            if (IsDebugged(file))
                return true;
            ofDebugger = IsDebugger(file) || file == DebuggerHelper;
            // These stop by a breakpoint in their next line. When the gem comes from a DLL of the library they were compiled without probes
            if (ofDebugger && m.Name is ("debugger" or "setup_initial_suspend"))
                return true;
        }
        // the compiler has left them out in the debugger's files, also in those from the cache, which do not say that they mention TracePoint
        const TraceEvents All = TraceEvents.OfProbes | TraceEvents.OfMethods;
        var wanted = unit.WantsProbes || ofDebugger ? All : TraceEvents.OfProbes;
        // a debugger needs the frame of a method that it stops in
        return tracePoints.Any(t => t.Target == null ? (t.Events & wanted) != 0 && (!ofDebugger || (t.Events & TraceEvents.call) != 0) : (t.Events & (HasDebugger ? All : wanted)) != 0 && t.Target.IsIn(m));
    }

    /// <summary>Whether a method counts as one in C, whose calls are c_call: it is C# or from prelude.rb, or attr_reader and the like made it.</summary>
    internal static bool IsBuiltIn(Code m) => m is AttrR or AttrW || SignatureOf(m) == null;

    const TraceEvents ChangesCalls = TraceEvents.OfMethods | TraceEvents.OfBuiltIns | TraceEvents.OfProbes | TraceEvents.frames;

    /// <summary>Whether calls can have events now.</summary>
    internal static bool IsTracing => (traced & ChangesCalls) != 0;

    /// <summary>What a call has to use for a method that was looked up.</summary>
    /// <param name="fromProgram">The program calls it, not a method that Boule comes with. Only then do built-in methods count.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Code WithTrace(Code m, bool fromProgram) =>
        (traced & ChangesCalls) == 0 ? m : TracedIfWanted(m, fromProgram);

    /// <summary>What a method in C# has to use for a method that it found itself, without a call site.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Code Traced(this Code m) => WithTrace(m, false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Code TracedIfWanted(Code m, bool fromProgram)
    {
        if (m is null or TracedCode or NoSuchMethod or NoSuperMethod or Missing || m.Internal || m is Boule.Runtime.Send or ProcCall || m.Owner == CTracePoint || m.Owner is { IsSing: true } s && s.Attached == CTracePoint)
            return m;
        bool builtIn = IsBuiltIn(m);
        // With this method the gem power_assert finds out whether TracePoint can do what it needs. Versions that boule/power_assert.rb does not know must not start
        if (builtIn && m.Name == "__id__" && !HasPowerAssert)
            return m;
        if (!builtIn && Traces(TraceEvents.OfProbes | TraceEvents.OfMethods | TraceEvents.frames))
            m = Probed(m);
        return builtIn ? fromProgram && Traces(TraceEvents.OfBuiltIns) ? new TracedCode(m, true) : m
            : SignatureOf(m).Events != null ? m // it tells itself
            : Traces(TraceEvents.OfMethods) && !IsHiddenDebugger(m) ? new TracedCode(m, false)
            : m;
    }

    /// <summary>
    /// Whether a method belongs to the gem debug and no TracePoint waits for its calls. The debugger's own thread runs together with the program here, so a TracePoint for all
    /// returns, such as that of `watch`, would run in both at once. In CRuby only one of them runs, and the gem leaves out its own files anyway.
    /// </summary>
    static bool IsHiddenDebugger(Code m) =>
        HasDebugger && SignatureOf(m)?.File is { } file && (IsDebugger(file) || file == DebuggerHelper)
        && !tracePoints.Any(t => t.Target == null ? (t.Events & TraceEvents.call) != 0 : t.Target.Has(m));

    static RClass CTracePoint;

    /// <summary>Switches a TracePoint on or off.</summary>
    /// <returns>Whether it was on.</returns>
    static bool SetTrace(TracePointObj t, bool on)
    {
        lock (tracePointsLock)
        {
            if (t.On == on)
                return on;
            var others = tracePoints.Where(x => x.Point != t);
            t.Now = on ? new(t, t.Events, t.Target, t.Thread) : null;
            tracePoints = on ? [t.Now, .. others] : [.. others];
            var before = traced;
            traced = tracePoints.Aggregate(HasDebugger ? TraceEvents.frames : TraceEvents.None, (all, x) => all | x.Events);
            var lines = tracePoints.Where(x => (x.Events & TraceEvents.line) != 0).Select(x => x.Target?.Line ?? 0).Distinct().ToArray();
            onlyLine = lines is [var one] ? one : 0;
            // Call sites have to look again. Those that looked while this ran notice that the epoch is another one
            if (((before ^ traced) & ChangesCalls) != 0 || (t.Events & TraceEvents.OfProbes) != 0) // others may have wanted them for one method
                Invalidate(null);
            return !on;
        }
    }

    internal static TraceState TraceNow => traceState is { Event: not 0 } now ? now : throw Err(CRuntimeError, "access from outside");

    static TraceState TraceOf(TraceEvents events) =>
        TraceNow is var now && (now.Event & events) != 0 ? now : throw Err(CRuntimeError, "not supported by this event");

    /// <summary>
    /// Puts the line of a `return` or `end` into the backtrace that its block asks for. The probe is in a `finally`, where .NET does not know the place in the code.
    /// </summary>
    internal static void PlaceReturn(List<RubyFrame> frames)
    {
        if (traceState is not { Event: TraceEvents.@return or TraceEvents.b_return or TraceEvents.end, Body: { } body } now)
            return;
        var info = Backtrace.Find(body.GetType());
        int i = frames.FindIndex(f => f.Info == info && !f.BuiltIn);
        if (i >= 0)
            frames[i] = frames[i] with { Line = LineOf(now) };
    }

    /// <summary>Where it happened.</summary>
    static RubyFrame? PlaceOf(TraceState now)
    {
        if ((now.Event & TraceEvents.OfThreads) != 0)
            return null;
        if (now.File == null && now.Body != null && Backtrace.SignatureOf(now.Body.GetType()) is { } at)
        {
            now.File = at.File;
            if (now.Line == 0)
                now.Line = (now.Event & (TraceEvents.call | TraceEvents.b_call)) != 0 ? at.Line : Math.Max(at.Line, at.LastLine);
        }
        if (now.File != null)
            return new(now.File, now.Line, null);
        if (now.Frame == null)
        {
            var frames = Backtrace.CallersOf(nameof(Trace));
            // raise is over for CRuby when the event comes
            now.Frame = frames.FirstOrDefault(f => now.Event != TraceEvents.raise || f.Label != "Kernel#raise");
        }
        // the main program is compiled before anything runs
        return now.Frame is { File: not null } known ? known
            : now.Event == TraceEvents.script_compiled && Backtrace.MainFile is { } main ? new(main, 0, null)
            : null;
    }

    /// <summary>The method around the place of an event that has none of its own, such as raise: its name, and the class it is in.</summary>
    static (string Name, RClass In) MethodAround(TraceState now)
    {
        return now.Body != null || (now.Event & (TraceEvents.OfThreads | TraceEvents.@class | TraceEvents.end)) != 0 || PlaceOf(now) is not { Label: { } label } ? default : ClassIn(label);
    }

    /// <summary>The method that a label in a backtrace names, and the class it is in.</summary>
    static (string Name, RClass In) ClassIn(string label)
    {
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
        var inside = now is { Event: TraceEvents.line, Method: { } m } ? $" in '{m.Name}'" : "";
        return $"#<TracePoint:{now.Event}{method} {place?.File}:{place?.Line ?? 0}{inside}>";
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
            var s when s is not (nameof(TraceEvents.None) or nameof(TraceEvents.OfMethods) or nameof(TraceEvents.OfBuiltIns) or nameof(TraceEvents.OfThreads) or nameof(TraceEvents.OfBlocks)
                    or nameof(TraceEvents.OfProbes) or nameof(TraceEvents.OfTargets) or nameof(TraceEvents.frames))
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
        return new((RClass)c.O) { Events = events, Block = block };
    }

    /// <summary>What TracePoint#enable does before it runs its block.</summary>
    /// <param name="thread">True if the program does not say.</param>
    static bool EnableTrace(TracePointObj t, Value target, Value line, Value thread, bool withBlock)
    {
        if (!line.IsNil && target.IsNil)
            throw Err(CArgumentError, "only target_line is specified");
        if (thread.O == TrueO)
            thread = withBlock && target.IsNil ? new(ThreadObj.Current) : Nil;
        else if (!thread.IsNil && thread.O is not ThreadObj)
            throw Err(CTypeError, $"wrong argument type {ClassOf(thread).Real().Label} (expected VM/thread)");
        if (!target.IsNil)
        {
            if (t.On)
                throw Err(CArgumentError, "can't nest-enable a targeting TracePoint");
            if (!line.IsNil && (t.Events & TraceEvents.line) == 0)
                throw Err(CArgumentError, "target_line is specified, but line event is not specified");
            t.Target = TargetOf(t.Events, target, line.IsNil ? null : ToLong(line));
        }
        else if (t is { On: true, Target: not null })
            throw Err(CArgumentError, "can't nest-enable a targeting TracePoint");
        if (!t.On)
            t.Thread = thread.O as ThreadObj;
        return SetTrace(t, true);
    }

    static TraceTarget TargetOf(TraceEvents events, Value of, long? line)
    {
        if (of.O is CodeSequence s)
            return new(null, null, new(s.File, s.Part.Line, "", s.Part.LastLine), (int)(line ?? 0), s.Part.Depth - 1);
        var code = (of.O as MethodObj)?.Code;
        if (code is KeepKw { Method: var marked })
            code = marked;
        var block = of.O as Proc ?? (code as ProcMethod)?.Block;
        if (code != null ? IsBuiltIn(code) : block is null or CodeProc)
            throw Err(CArgumentError, "specified target is not supported");
        var at = code != null && block == null ? code.Source?.ForTracePoint()?.Signature ?? SignatureOf(code) : SignatureOf(block);
        if (at.Events == null && (events & TraceEvents.OfProbes) != 0)
            throw Err(CNotImpl, block != null ? "this block was compiled without events; lambda, proc and blocks outside of methods have them in a file that mentions TracePoint"
                : "there is no source to compile this method with events from");
        var parts = (at.Events ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var possible = code != null ? TraceEvents.OfMethods : TraceEvents.None;
        if (parts.Contains("b"))
            possible |= TraceEvents.OfBlocks;
        if (parts.Contains("r") || at.Events == null)
            possible |= TraceEvents.rescue;
        if (line is { } l ? parts.Contains(l.ToString()) : parts.Any(p => char.IsDigit(p[0])))
            possible |= TraceEvents.line;
        if ((events & possible) == 0)
            throw Err(CArgumentError, "can not enable any hooks");
        return new(code?.Origin, block?.GetType(), at, (int)(line ?? 0));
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

    /// <summary>The TracePoint that calls the Proc of set_trace_func, or null.</summary>
    static TracePointObj traceFunction;
    static readonly Lock traceFunctionLock = new();

    static Value SetTraceFunction(Value function)
    {
        if (!function.IsNil && function.O is not Proc)
            throw Err(CTypeError, "trace_func needs to be Proc");
        lock (traceFunctionLock)
        {
            if (traceFunction != null)
                SetTrace(traceFunction, false);
            traceFunction = null;
            if (function.O is not Proc f)
                return function;
            var events = TraceEvents.line | TraceEvents.OfMethods | TraceEvents.OfBuiltIns | TraceEvents.@class | TraceEvents.end | TraceEvents.raise;
            traceFunction = new(CTracePoint) { Events = events, Block = new TraceFunction(f) };
            SetTrace(traceFunction, true);
            return function;
        }
    }

    /// <summary>The block of a TracePoint that calls a Proc as set_trace_func has to.</summary>
    [StackTraceHidden]
    sealed class TraceFunction(Proc function) : BN
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value self, Proc b, Value[] a)
        {
            var now = TraceNow;
            var at = PlaceOf(now);
            var c = ClassOfTrace(now);
            return function.CallN(function.Self, null, [
                V(now.Event.ToString().Replace('_', '-')),
                at is { } place ? V(place.File) : Nil,
                (long)LineOf(now),
                NameOfTrace(now),
                BindingOf(now),
                c.O is RClass { IsSing: true } own ? own.Attached : c,
            ]);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Task<Value> ACallN(Value self, Proc b, Value[] a) => Task.FromResult(CallN(self, b, a));
    }

    internal static int LineOf(TraceState now) => now is { Body: not null, Line: > 0 and var line } ? line : PlaceOf(now)?.Line ?? 0;

    internal static Value NameOfTrace(TraceState now) => (now.Method?.Name ?? MethodAround(now).Name) is { } n ? RSymbol.Get(n) : Nil;

    internal static Value ClassOfTrace(TraceState now) => (now.Method is { } m ? m.CopiedFrom ?? m.Owner : MethodAround(now).In) is { } k ? k : Nil;

    internal static Value PathOfTrace(TraceState now) => PlaceOf(now) is { } at ? V(at.File) : Nil;

    internal static Value CalleeOfTrace(TraceState now) =>
        (now.Method is { } m ? m.Alias?.Name ?? m.Name : MethodAround(now).Name) is { } n ? RSymbol.Get(n) : Nil;

    /// <param name="must">Raises an error if it is not known, and does not return nil.</param>
    internal static Value SelfOfTrace(TraceState now, bool must = true) =>
        (now.Event & (TraceEvents.raise | TraceEvents.rescue | TraceEvents.fiber_switch)) == 0 ? now.Self
        : RaisingFrame(now) is { } f ? f.Self
        : !must ? Nil
        : throw Err(CNotImpl, $"TracePoint#self is not known for {now.Event}");

    internal static Value ResultOfTrace() => TraceOf(TraceEvents.@return | TraceEvents.c_return | TraceEvents.b_return).Result;

    internal static Value ErrorOfTrace() => TraceOf(TraceEvents.raise | TraceEvents.rescue).Error;

    /// <summary>The method or block that raises or rescues an error. Only a debugger's frames tell.</summary>
    static DebugFrame RaisingFrame(TraceState now) =>
        HasDebugger && (now.Event & (TraceEvents.raise | TraceEvents.rescue)) != 0 && FiberObj.Now.Frames is [.., { Body: not null } f] ? f : null;

    /// <summary>Only code with probes tells where its variables are. nil is what CRuby gives for c_call.</summary>
    static Value BindingOf(TraceState now)
    {
        if (now.Body == null)
            return RaisingFrame(now) is { } f ? MkBind(f.Variables, ScopeOf(f.Variables) ?? new Scope { Rebuilt = true }, f.Self, HomeOf(f), f.Body is Proc of ? of.OuterBlk : f.Given, PlaceOf(now)?.File, LineOf(now)) : Nil;
        var home = now.Body as Code ?? ((Proc)now.Body).Home;
        return MkBind(now.Variables, ScopeOf(now.Variables) ?? new Scope { Rebuilt = true }, now.Self, home, now.Body is Proc p ? p.OuterBlk : now.Given, PlaceOf(now)?.File, now.Line);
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

        D1(CKernel, "set_trace_func", (s, a) => SetTraceFunction(a));

        var prim = Sing(CPrimitive);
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
        D0(c, "path", s => PathOfTrace(TraceNow));
        D0(c, "lineno", s => (long)LineOf(TraceNow));
        D0(c, "method_id", s => NameOfTrace(TraceNow));
        D0(c, "callee_id", s => CalleeOfTrace(TraceNow));
        D0(c, "defined_class", s => ClassOfTrace(TraceNow));
        D0(c, "self", s => SelfOfTrace(TraceNow));
        D0(c, "binding", s => BindingOf(TraceNow));
        D0(c, "parameters", s =>
        {
            var now = TraceOf(TraceEvents.OfMethods | TraceEvents.OfBuiltIns | TraceEvents.OfBlocks);
            return Pairs(
                now.Method is { KeepsKw: true } marked && (now.Body is not Proc || IsMethod(now.Body)) ? ParametersOf(new KeepKw(marked))
                : now.Body is Proc p ? ParametersOf(p, p.Lambda)
                : ParametersOf(now.Method));
        });
        D0(c, "return_value", s => ResultOfTrace());
        D0(c, "raised_exception", s => ErrorOfTrace());
        D0(c, "eval_script", s => TraceOf(TraceEvents.script_compiled).Script is { } script ? script : Nil);
        D0(c, "instruction_sequence", s =>
        {
            if (LoadedSequence(TraceOf(TraceEvents.script_compiled)) is { } loaded && HasDebugger)
                return loaded;
            throw Err(CNotImpl, "Boule compiles to .NET IL and has no RubyVM::InstructionSequence");
        });
    }
}
