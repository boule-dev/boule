using System.Reflection;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>A program, a class, a method or a block in the source, with the events in it as CRuby has them in its instructions. Verneuil finds them.</summary>
/// <param name="Type">As RubyVM::InstructionSequence#type in the gem debug names it: top, class, method or block.</param>
/// <param name="Column">In bytes, from 0, as the one of the end.</param>
/// <param name="Depth">How many blocks it is in, with itself.</param>
/// <param name="Parameters">Those with a name.</param>
/// <param name="Events">For each line, such as RUBY_EVENT_LINE. Not those of what is inside.</param>
public sealed record CodePart(string Type, int Line, int Column, int LastLine, int LastColumn, int Depth, string[] Parameters, SortedDictionary<int, List<string>> Events, List<CodePart> Inside);

/// <summary>What a debugger knows of a method, block or file that runs. Made by the probes in compiled code while one is loaded.</summary>
/// <param name="Code">The class of the Code or Proc.</param>
sealed class DebugFrame(Type code)
{
    internal readonly Type Code = code;

    /// <summary>The Code or Proc, or null if the code has no probes, or has not come to one since the debugger was loaded.</summary>
    internal object Body;
    internal Value Self;
    internal Proc Given;
    internal Env Variables;

    internal void Set(object body, Value self, Proc given, Env variables) => (Body, Self, Given, Variables) = (body, self, given, variables);
}

/// <summary>In place of a RubyVM::InstructionSequence, for the gem debug only.</summary>
sealed class CodeSequence(RClass c, string file, bool inEval) : RObject(c)
{
    internal readonly string File = file;
    internal readonly bool InEval = inEval;

    /// <summary>The source, if it is not the file: that of an eval.</summary>
    internal (byte[] Text, int Line)? Source;

    /// <summary>Which part of the file it is. All of it if null.</summary>
    internal (int Line, int LastLine, int Depth)? Place;
    internal bool IsProgram;

    /// <summary>Those of the method or block, in case the source is not there.</summary>
    internal string[] Parameters = [];
    CodePart part;

    /// <summary>Read from the source when somebody asks, which is seldom: most files that are loaded have no breakpoint.</summary>
    internal CodePart Part => part ??= Find();

    /// <summary>A SyntaxError is for the caller.</summary>
    internal void Parse() => part = Read();

    CodePart Read() => RT.Host.PartsOf(Source?.Text, File, Source?.Line ?? 1, IsProgram);

    CodePart Find()
    {
        CodePart root;
        try
        {
            root = Read();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or RubyError)
        {
            root = new("top", 1, 0, 1, 0, 0, [], [], []); // the file is gone or has changed
        }
        if (Place is not { } at)
            return root;
        return Search(root) ?? new(at.Depth > 0 ? "block" : "method", at.Line, 0, at.LastLine, 0, at.Depth, Parameters, [], []);

        CodePart Search(CodePart p)
        {
            if (p.Line == at.Line && p.LastLine == at.LastLine && p.Depth == at.Depth && p.Type != "top")
                return p;
            foreach (var x in p.Inside)
                if (x.Line <= at.Line && x.LastLine >= at.LastLine && Search(x) is { } found)
                    return found;
            return null;
        }
    }

    /// <summary>Whether it is the same code. What runs is only known by its lines, so two blocks in one line can be mixed up.</summary>
    internal bool Is(CodeSequence other) =>
        File == other.File && InEval == other.InEval && (Part, other.Part) is var (a, b)
        && (a.Type, a.Line, a.Column, a.LastLine, a.LastColumn, a.Depth) == (b.Type, b.Line, b.Column, b.LastLine, b.LastColumn, b.Depth)
        && (Source?.Text ?? []).AsSpan().SequenceEqual(other.Source?.Text ?? []);

    internal CodeSequence Of(CodePart inside) => new(Class, File, InEval) { Source = Source, IsProgram = IsProgram, part = inside, Place = (inside.Line, inside.LastLine, inside.Depth) };
}

/// <summary>What the gem debug needs, see "The gem debug" in docs/architecture.md and boule/debug_gem.rb.</summary>
public static partial class RT
{
    /// <summary>
    /// The gem has been loaded. From then on all code that is compiled, and each method that is called, gets probes, which note the frames.
    /// </summary>
    public static bool HasDebugger => debuggerFiles != null;

    /// <summary>The directory of the gem's files, with a slash.</summary>
    static volatile string debuggerFiles;

    /// <summary>What Boule adds to the gem, which is part of the debugger, too.</summary>
    static string DebuggerHelper => InLibrary("boule/debug_gem.rb");

    static RClass CCodeSequence;

    /// <summary>Whether a file gets probes because of the debugger. The debugger itself does not, nor what Boule comes with.</summary>
    static bool IsDebugged(string file) => HasDebugger && !IsDebugger(file) && !IsInLibrary(file);

    /// <summary>Whether a file belongs to the debugger that has been loaded.</summary>
    public static bool IsDebugger(string file) => debuggerFiles is { } directory && file.StartsWith(directory, StringComparison.Ordinal);

    /// <summary>The files of the gem that ask for RubyVM or ObjectSpace.each_iseq.</summary>
    static bool IsDebugGem(string file) =>
        (
            file.EndsWith("/debug/session.rb", StringComparison.Ordinal)
            || HasDebugger && (file.EndsWith("/debug/source_repository.rb", StringComparison.Ordinal) || file.EndsWith("/debug/breakpoint.rb", StringComparison.Ordinal))
        )
        && File.Exists(DirName(file) + "/thread_client.rb");

    static void LoadDebugGem(string file)
    {
        RequireFile(DebuggerHelper);
        Send(ConstAt(new Value(CObject), "Boule"), "__load_debug", V(file));
    }

    // ---- frames

    static Code HomeOf(DebugFrame f) => f.Body as Code ?? ((Proc)f.Body).Home;

    static List<DebugFrame> FramesNow(object starting, out bool made)
    {
        var fiber = FiberObj.Now;
        made = fiber.Frames == null;
        if (!made)
            return fiber.Frames;
        // What runs already. Code with probes says more about itself when it comes to the next line
        var frames = Backtrace.Raw(CallStack.Now()).Where(e => !e.Info.Internal && e.Body != null && IsDebugged(e.Info.File)).Select(e => new DebugFrame(e.Body)).Reverse().ToList();
        if (fiber.Stopping is { } stopping && frames.FindLastIndex(f => f.Code == stopping.Code) is >= 0 and var at)
            frames[at] = stopping;
        fiber.Stopping = null;
        if (starting != null && (frames.Count == 0 || frames[^1].Code != starting.GetType()))
            frames.Add(new(starting.GetType()));
        return fiber.Frames = frames;
    }

    /// <summary>When a method, a block, a class or a file begins.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void PushFrame(object body, Value self, Proc given, Env variables)
    {
        if (FiberObj.Now.Frames is { } frames)
            frames.Add(new(body.GetType()) { Body = body, Self = self, Given = given, Variables = variables });
        else
            FramesNow(body, out _)[^1].Set(body, self, given, variables);
    }

    /// <summary>A method that runs several times at once has other variables each time.</summary>
    static bool IsOf(DebugFrame f, object body, Env variables) => f.Body == body && f.Variables == variables;

    /// <summary>At each line, in case the code began before the debugger was loaded, or something ended without saying so.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void NoteFrame(object body, Value self, Proc given, Env variables)
    {
        if (FiberObj.Now.Frames is not { Count: > 0 } frames || !IsOf(frames[^1], body, variables))
            FindFrame(body, self, given, variables);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void FindFrame(object body, Value self, Proc given, Env variables)
    {
        var frames = FramesNow(body, out _);
        int i = frames.FindLastIndex(f => IsOf(f, body, variables));
        if (i < 0)
            i = frames.FindLastIndex(f => f.Body == null && f.Code == body.GetType());
        if (i < 0)
        {
            i = frames.Count;
            frames.Add(new(body.GetType()));
        }
        frames.RemoveRange(i + 1, frames.Count - i - 1);
        frames[i].Set(body, self, given, variables);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void PopFrame(object body)
    {
        if (FiberObj.Now.Frames is not { } frames)
            return;
        int i = frames.Count - 1;
        while (i >= 0 && frames[i].Body != body)
            i--;
        if (i == frames.Count - 1 && i >= 0)
            frames.RemoveAt(i);
        else if (i >= 0)
            frames.RemoveRange(i, frames.Count - i);
    }

    /// <summary>Before a statement that calls `debugger` or the like, because that may load the debugger.</summary>
    [CompiledCode]
    public static void MayStop(Value self, object body, Proc given, Env variables)
    {
        if (!HasDebugger)
            FiberObj.Now.Stopping = new(body.GetType()) { Body = body, Self = self, Given = given, Variables = variables };
    }

    /// <summary>When the code of a file, a class or an eval begins, which has no event for that.</summary>
    [CompiledCode]
    public static void EnterFrame(Value self, object body, Proc given, Env variables)
    {
        if (Traces(TraceEvents.frames))
            PushFrame(body, self, given, variables);
    }

    /// <summary>When it ends, in whatever way.</summary>
    [CompiledCode]
    public static void LeaveFrame(Value self, object body, Proc given, Env variables)
    {
        if (!Traces(TraceEvents.frames))
            return;
        // Here and not in RunTraced, so that the debugger still finds the variables
        if (Traces(TraceEvents.end) && body is Code { Owner: { IsSing: false } } && Backtrace.Find(body.GetType()) is { Label: { } label } && (label.StartsWith("<class:") || label.StartsWith("<module:")))
        {
            Trace(TraceEvents.end, self, null, null, 0, body: body, variables: variables, given: given);
            traceState.Ended = body;
        }
        PopFrame(body);
    }

    static bool HasEnded(object body)
    {
        if (traceState is not { Ended: { } ended } now)
            return false;
        now.Ended = null;
        return ended == body;
    }

    // ---- what the gem's C code does in CRuby

    static readonly ConditionalWeakTable<FrameInfo, CodeSequence> sequences = new();

    /// <summary>The files that were loaded since the debugger is there, or that somebody asked for.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, CodeSequence> sequencesOfFiles = new();

    static CodeSequence SequenceOf(Type code) =>
        Backtrace.Find(code) is not { Internal: false } info ? null
        : sequences.GetValue(info, _ =>
        {
            bool inEval = info.InEval || info.Evaluated != null;
            var s = new CodeSequence(CCodeSequence, info.File, inEval) { IsProgram = info.File == Backtrace.MainFile && !inEval };
            if (info.Evaluated is { } source)
                s.Source = (source.Item1, source.Item2);
            if (!info.Label.StartsWith('<') || info.Label.Contains("class:") || info.Label.Contains("module:") || info.Label.Contains("singleton class"))
            {
                var at = Backtrace.SignatureOf(code);
                s.Place = (at.Line, Math.Max(at.Line, at.LastLine), TraceTarget.DepthOf(code));
                s.Parameters = [.. Signature.NamesIn(at.Parameters ?? "")];
            }
            return s;
        });

    /// <summary>That of a file which has been loaded, or null.</summary>
    static CodeSequence SequenceOf(string path)
    {
        if (sequencesOfFiles.TryGetValue(path, out var known))
            return known;
        bool isMain = Backtrace.MainFile is { } main && (main == path || !IsUnnamed(main) && main is not ("-e" or "-") && RealFile(main) == path);
        lock (loadLock)
        {
            SyncFeatures();
            if (!isMain && !featureFiles.Contains(path))
                return null;
        }
        return sequencesOfFiles[path] = new(CCodeSequence, isMain ? Backtrace.MainFile : path, false) { IsProgram = isMain };
    }

    /// <summary>For the event script_compiled.</summary>
    static CodeSequence LoadedSequence(TraceState now)
    {
        if (now.Loaded == null)
            return null;
        var s = new CodeSequence(CCodeSequence, now.Loaded, now.Script != null) { IsProgram = now.Script == null && now.Loaded == Backtrace.MainFile };
        if (now.Script is { } script)
            s.Source = (script.Sp.ToArray(), now.Line);
        else
            sequencesOfFiles[AbsoluteFile(s) ?? s.File] = s;
        return s;
    }

    static string AbsoluteFile(CodeSequence s) => s.InEval || s.File is "-e" or "-" ? null : RealFile(s.File);

    /// <summary>What rb_debug_inspector_open gives in CRuby, without what the debugger itself runs.</summary>
    static RArray CaptureFrames(RClass frameInfo, string without)
    {
        var known = FramesNow(null, out _);
        var all = Backtrace.Current(0);
        var r = new List<Value>();
        int below = known.Count;
        foreach (var f in all)
        {
            if (without != null && RealFile(f.File).StartsWith(without, StringComparison.Ordinal))
                continue;
            // irb leaves this one out by the place that it has in CRuby, <internal:prelude>, and `next` would look for the next line in it
            if (f is { BuiltIn: true, Label: "Binding#irb" })
                continue;
            DebugFrame at = null;
            if (!f.BuiltIn && f.Info != null)
            {
                int i = below - 1;
                while (i >= 0 && Backtrace.Find(known[i].Code) != f.Info)
                    i--;
                if (i >= 0)
                    (at, below) = (known[i], i);
            }
            Value self = Nil,
                binding = Nil,
                sequence = Nil,
                c = Nil;
            if (at != null)
            {
                sequence = SequenceOf(at.Code) is { } s ? s : Nil;
                if (at.Body != null)
                {
                    self = at.Self;
                    if (at.Variables != null || at.Body is Code)
                        binding = MkBind(at.Variables, ScopeOf(at.Variables) ?? new Scope { Rebuilt = true }, self, HomeOf(at), at.Body is Proc p ? p.OuterBlk : at.Given, f.File, f.Line);
                    c = MethodOf(at.Body) is { } m ? (m.CopiedFrom ?? m.Owner) : Nil;
                }
            }
            if (c.IsNil && ClassIn(f.Label).In is { } named)
            {
                c = named;
                if (at?.Body == null && named.IsSing)
                    self = named.Attached;
            }
            // a method in C has the depth of its caller here, which makes no difference: nothing stops there
            r.Add(Send(new(frameInfo), "new", new LocationObj(f), self, binding, sequence, c, (long)((at != null ? below + 1 : Math.Max(below, 1)) + FramesOfEnumerator)));
        }
        // While a library from the command line loads, nothing is around it, but the gem looks at the innermost frame, which is deeper than the program
        if (r.Count == 0)
            r.Add(Send(new(frameInfo), "new", new LocationObj(new RubyFrame(null, 0, "Kernel#require") { BuiltIn = true }), Nil, Nil, Nil, new(CKernel), 2));
        return new([.. r]);
    }

    [ThreadStatic]
    static int moreFrames;

    /// <summary>
    /// How many frames CRuby has in C at the beginning of a Fiber that Enumerator#next has made: Enumerator#each, and for Enumerator.new { } Enumerator::Generator#each.
    /// Without them `next` at a call of Enumerator#next would take the code in there for a method further out, and stop.
    /// </summary>
    static int FramesOfEnumerator => FiberObj.Now is { SharesMatch: true } f ? f.Frames is [{ Body: Proc }, ..] ? 2 : 1 : 0;

    static void BootDebugger()
    {
        // The directory of the gem's files, and the class that stands for RubyVM::InstructionSequence
        DA(Sing(CPrimitive), "start_debugger", 2, 2, (_, _, a) =>
        {
            CCodeSequence = (RClass)a[1].O;
            CCodeSequence.Allocator = k => throw Err(CTypeError, $"allocator undefined for {k.Label}");
            DefineSequence(CCodeSequence);
            lock (tracePointsLock)
            {
                debuggerFiles = RealPath(ToS(a[0])) + "/";
                traced |= TraceEvents.frames;
                Invalidate(null);
            }
            return Nil;
        });
    }

    static void DefineSequence(RClass c)
    {
        static CodeSequence S(Value v) => (CodeSequence)v.O;
        static Value File(string file) => file == null ? Nil : V(file);
        var prim = Sing(CPrimitive);
        // In C#, so that they have no frames of their own
        D1(prim, "define_frame_methods", (_, gem) =>
        {
            var info = (RClass)ConstAt(gem, "FrameInfo").O;
            D1(Sing(gem.O), "capture_frames", (_, a) => CaptureFrames(info, a.IsNil ? null : ToS(a)));
            // the gem takes 3 away, for this method and the two blocks between it and the program
            D0(Sing(gem.O), "frame_depth", _ => FramesNow(null, out bool _).Count + 3L + moreFrames + FramesOfEnumerator);
            return Nil;
        });
        // for methods of the gem that call frame_depth from one method further in, and know it
        D1(prim, "more_frames", (_, n) =>
        {
            moreFrames += ToInt(n);
            return Nil;
        });
        DA(prim, "sequence_of_source", 2, 2, (_, _, a) =>
        {
            var made = new CodeSequence(CCodeSequence, ToS(a[1]), true) { Source = (((RString)a[0].O).Sp.ToArray(), 1) };
            made.Parse();
            return made;
        });
        D1(prim, "sequence_of_file", (_, a) => SequenceOf(ToS(a)) is { } s ? s : Nil);
        D1(prim, "sequence_of_block", (_, a) => SequenceOf(a.O.GetType()) is { } s ? s : Nil);

        D0(c, "path", s => V(S(s).File));
        D0(c, "absolute_path", s => File(AbsoluteFile(S(s))));
        D0(c, "type", s => RSymbol.Get(S(s).Part.Type));
        D0(c, "first_lineno", s => S(s) is { Place: null, Source: null } ? 0L : (long)S(s).Part.Line); // CRuby's files begin at line 0
        D0(c, "first_line", s => (long)S(s).Part.Line);
        D0(c, "last_line", s => (long)S(s).Part.LastLine);
        D0(c, "code_location", s => S(s).Part is var x ? new RArray([(long)x.Line, (long)x.Column, (long)x.LastLine, (long)x.LastColumn]) : Nil);
        D1(c, "same_iseq?", (s, a) => a.O is CodeSequence other && S(s).Is(other));
        D0(c, "parameters_symbols", s => new RArray([.. S(s).Part.Parameters.Select(x => (Value)RSymbol.Get(x))]));
        D0(c, "children", s => new RArray([.. S(s).Part.Inside.Select(x => (Value)S(s).Of(x))]));
        // for each line, the names of the events
        D0(c, "events", s =>
        {
            var r = new RHash();
            foreach (var (line, events) in S(s).Part.Events)
                r.Set((long)line, new RArray([.. events.Select(x => (Value)RSymbol.Get(x))]));
            return r;
        });
        // the source, if it is no file
        D0(c, "eval_source", s => S(s).Source is { } source ? new RString(source.Text, -1) { Enc = REnc.Utf8 } : Nil);
        D0(c, "eval_line", s => (long)(S(s).Source?.Line ?? 1));
    }
}
