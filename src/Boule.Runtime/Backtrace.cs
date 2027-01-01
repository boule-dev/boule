using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>Attached by Verneuil to every method and block in a saved assembly. In-memory code registers the same data directly.</summary>
[AttributeUsage(AttributeTargets.Class)]
[method: CompiledCode(1)]
public class RubyFrameAttribute(string file, string label, byte[] lines) : Attribute
{
    public virtual FrameInfo Info => new(file, NameText.Restored(label), lines);
}

/// <summary>The same for a file of the standard library, with its path in there.</summary>
public sealed class LibraryFrameAttribute(string file, string label, byte[] lines) : RubyFrameAttribute(file, label, lines)
{
    readonly string label = label;
    readonly byte[] lines = lines;
    readonly string file = file;
    public override FrameInfo Info => new(RT.InLibrary(file), NameText.Restored(label), lines);
}

/// <summary>Attached to the same classes, except those of the prelude: what `parameters` and `source_location` answer.</summary>
[AttributeUsage(AttributeTargets.Class)]
[method: CompiledCode(9)]
public sealed class RubySignatureAttribute(int line, string parameters) : Attribute
{
    [CompiledCode]
    public RubySignatureAttribute(int line, string parameters, int lastLine)
        : this(line, parameters) => LastLine = lastLine;

    [CompiledCode]
    public RubySignatureAttribute(int line, string parameters, int lastLine, string events)
        : this(line, parameters, lastLine) => Events = events;

    /// <summary>See Signature.</summary>
    public string Events { get; }

    /// <summary>0 if it is the first line, and in a DLL from before this was saved.</summary>
    public int LastLine { get; }
    public int Line => line;
    public string Parameters => NameText.Restored(parameters);
}

/// <summary>A block, or a method with a yield, that became part of the method around it. Backtraces still show both.</summary>
/// <param name="Outer">The index of the one around it, -1 if there is none.</param>
/// <param name="Line">Where the call is.</param>
/// <param name="Label">The block. Empty for &amp;:name, which has no frame of its own, and for the additions of sum.</param>
/// <param name="SiteType">The class with the call site. Empty for a method of the program and for what it yields to.</param>
/// <param name="SiteField">Its field.</param>
/// <param name="File">Where the code in it is from, if not from the file of the method around.</param>
/// <param name="Node">Prism's number of the call.</param>
public readonly record struct InlineBlock(int Outer, int Line, string Label, string SiteType, string SiteField, string File = null, int Node = 0);

/// <summary>Shows a method written in C# in backtraces. Its Raw methods must not be inlined, or they have no frame.</summary>
[AttributeUsage(AttributeTargets.Class)]
sealed class BuiltinFrameAttribute(string label) : Attribute
{
    public FrameInfo Info => new(FrameInfo.Prelude, label, null);
}

/// <summary>Where a compiled body came from: file, label and an IL offset to line table for its sync and async variants.</summary>
/// <param name="label">With what MethodPlaces.Join adds.</param>
public sealed class FrameInfo(string file, string label, byte[] lines)
{
    /// <summary>The name prelude.rb is compiled under. Its frames borrow the caller's position, like CRuby's C methods.</summary>
    public const string Prelude = "prelude";

    /// <summary>Ends the name of a body's async variant, the one Fibers run.</summary>
    public const string AsyncSuffix = " (fiber)";

    // A large body calls other methods, each with a piece of the code. Their lines are in the same table: the offsets of a piece begin at
    // its index times 1 << PieceBits.
    const int PieceBits = 18;
    public const int MaxPieces = 1 << 31 - PieceBits,
        MaxPieceSize = 1 << PieceBits;

    /// <summary>Ends the name of a piece.</summary>
    /// <param name="index">Beginning with 1.</param>
    public static string PieceSuffix(int index, bool async) => $"{(async ? AsyncPiece : SyncPiece)}{index})";

    const string AsyncPiece = " (fiber ",
        SyncPiece = " (part ";

    public static int OffsetIn(int piece, int offset) => piece << PieceBits | offset;

    /// <summary>Whether a method is the async variant of a body or a piece of that. For a piece, its index, else 0.</summary>
    internal static bool IsAsync(string method, out int piece)
    {
        piece = 0;
        if (!method.EndsWith(')'))
            return false;
        if (method.EndsWith(AsyncSuffix) || IsPiece(AsyncPiece, out piece))
            return true;
        IsPiece(SyncPiece, out piece);
        return false;

        bool IsPiece(string kind, out int index)
        {
            index = 0;
            return method.LastIndexOf(kind, StringComparison.Ordinal) is >= 0 and var at
                && int.TryParse(method.AsSpan(at + kind.Length, method.Length - at - kind.Length - 1), out index);
        }
    }

    public readonly string File = PackedGems.Locate(file),
        Label = MethodPlaces.Split(label).Label,
        Place = MethodPlaces.Split(label).Place;
    (int Offset, int Line)[] sync,
        async;

    // where each InlineBlock starts and ends: from an offset on, the code belongs to the block with this index, -1 for none
    (int Offset, int Block)[] syncBlocks,
        asyncBlocks;
    InlineBlock[] blocks;

    // the calls from an offset on belong to the node with this number, which Prism gives it when it parses the file. Null in DLLs of older versions
    (int Offset, int Node)[] syncNodes,
        asyncNodes;

    public bool Internal => File == Prelude;

    /// <summary>Whether the async body only calls the ordinary one, as in a very large method. It has no lines then.</summary>
    public bool OnlyCalls
    {
        get
        {
            if (Internal || Builtin)
                return false;
            if (Volatile.Read(ref sync) == null)
                Decode();
            return async.Length == 0 && sync.Length > 0;
        }
    }

    /// <summary>A method in C#, where one Call method may call another.</summary>
    public bool Builtin => lines == null && LineOf == null;

    /// <summary>For code that runs step by step: the line of a node. The number of the node stands for an offset then.</summary>
    internal Func<int, int> LineOf { get; init; }

    /// <summary>Of that, the number of its own node.</summary>
    internal int FirstNode { get; init; }

    /// <summary>Code given to eval</summary>
    public bool InEval;

    /// <summary>For that, the file with the variables that it sees.</summary>
    public string EvaluatedIn;

    /// <summary>For the outermost body of that, the method that ran it, such as Kernel#eval</summary>
    public string EvaluatedBy;

    /// <summary>For code given to eval: the local variables that a node can use, by Prism's number of that.</summary>
    public Func<int, string[]> VariablesAt;

    /// <summary>The source of that and its first line, if there is a debugger.</summary>
    public Tuple<byte[], int> Evaluated;

    /// <summary>For a method or block, unless it is in the prelude.</summary>
    public Signature Signature;

    public static byte[] Encode(
        List<(int Offset, int Line)> sync,
        List<(int Offset, int Line)> async,
        List<InlineBlock> blocks = null,
        List<(int Offset, int Block)> syncBlocks = null,
        List<(int Offset, int Block)> asyncBlocks = null,
        List<(int Offset, int Node)> syncNodes = null,
        List<(int Offset, int Node)> asyncNodes = null
    )
    {
        var s = new MemoryStream();
        var w = new BinaryWriter(s);
        void Table(List<(int, int)> table)
        {
            w.Write7BitEncodedInt(table.Count);
            int o = 0,
                l = 0;
            foreach (var (offset, line) in table)
            {
                w.Write7BitEncodedInt(offset - o);
                w.Write7BitEncodedInt((line - l) << 1 ^ (line - l) >> 31);
                (o, l) = (offset, line);
            }
        }
        Table(sync);
        Table(async);
        if (blocks is { Count: > 0 } || syncNodes != null)
        {
            blocks ??= [];
            w.Write7BitEncodedInt(blocks.Count);
            foreach (var b in blocks)
            {
                w.Write7BitEncodedInt(b.Outer + 1);
                w.Write7BitEncodedInt(b.Line);
                w.Write(NameText.Stored(b.Label));
                w.Write(b.SiteType);
                w.Write(b.SiteField);
            }
            Table(syncBlocks);
            Table(asyncBlocks);
            if (syncNodes != null || blocks.Any(b => b.File != null))
                foreach (var b in blocks)
                    w.Write(b.File ?? "");
            if (syncNodes != null)
            {
                Table(syncNodes);
                Table(asyncNodes);
                foreach (var b in blocks)
                    w.Write7BitEncodedInt(b.Node);
            }
        }
        return s.ToArray();
    }

    void Decode()
    {
        var r = new BinaryReader(new MemoryStream(lines));
        (int, int)[] Table()
        {
            var t = new (int, int)[r.Read7BitEncodedInt()];
            int o = 0,
                l = 0;
            for (int i = 0; i < t.Length; i++)
            {
                o += r.Read7BitEncodedInt();
                int z = r.Read7BitEncodedInt();
                l += (int)((uint)z >> 1) ^ -(z & 1);
                t[i] = (o, l);
            }
            return t;
        }
        var first = Table();
        async = Table();
        if (r.BaseStream.Position < lines.Length)
        {
            var all = new InlineBlock[r.Read7BitEncodedInt()];
            for (int i = 0; i < all.Length; i++)
            {
                var (outer, line) = (r.Read7BitEncodedInt() - 1, r.Read7BitEncodedInt());
                all[i] = new(outer, line, NameText.Restored(r.ReadString()), r.ReadString(), r.ReadString());
            }
            syncBlocks = Table();
            asyncBlocks = Table();
            if (r.BaseStream.Position < lines.Length)
                for (int i = 0; i < all.Length; i++)
                    if (r.ReadString() is { Length: > 0 } from)
                        all[i] = all[i] with { File = from };
            if (r.BaseStream.Position < lines.Length)
            {
                (syncNodes, asyncNodes) = (Table(), Table());
                for (int i = 0; i < all.Length; i++)
                    all[i] = all[i] with { Node = r.Read7BitEncodedInt() };
            }
            blocks = all;
        }
        Volatile.Write(ref sync, first);
    }

    /// <summary>The blocks around an offset that are part of this body, innermost first.</summary>
    internal IEnumerable<InlineBlock> BlocksAt(bool isAsync, int offset)
    {
        if (LineOf != null)
            yield break;
        if (Volatile.Read(ref sync) == null)
            Decode();
        int at = -1;
        foreach (var (from, block) in (isAsync ? asyncBlocks : syncBlocks) ?? [])
        {
            if (from > offset)
                break;
            at = block;
        }
        for (; at >= 0; at = blocks[at].Outer)
            yield return blocks[at];
    }

    public int LineAt(bool isAsync, int offset)
    {
        if (LineOf != null)
            return LineOf(offset == 0 ? FirstNode : offset);
        if (Volatile.Read(ref sync) == null)
            Decode();
        var t = isAsync ? async : sync;
        int line = t.Length > 0 ? t[0].Line : 0;
        foreach (var e in t)
        {
            if (e.Offset > offset)
                break;
            line = e.Line;
        }
        return line;
    }

    /// <summary>The number of the node with the call at an offset, 0 if it is not known.</summary>
    internal int NodeAt(bool isAsync, int offset)
    {
        if (LineOf != null)
            return offset;
        if (Volatile.Read(ref sync) == null)
            Decode();
        int node = 0;
        foreach (var e in (isAsync ? asyncNodes : syncNodes) ?? [])
        {
            if (e.Offset > offset)
                break;
            node = e.Node;
        }
        return node;
    }

    /// <summary>Where the method, block or file begins, 0 if that is not known.</summary>
    internal int FirstLine => Signature?.Line ?? (Builtin ? 0 : LineAt(false, 0));

    /// <summary>The number of the node of the method or block.</summary>
    internal int Node
    {
        get
        {
            if (LineOf != null)
                return FirstNode;
            if (Volatile.Read(ref sync) == null)
                Decode();
            return syncNodes is [var first, ..] ? first.Node : 0;
        }
    }
}

/// <param name="Node">Prism's number of the call, 0 if it is not known.</param>
/// <param name="InEval">The file is only a name.</param>
public readonly record struct RubyFrame(string File, int Line, string Label, int Node = 0, bool InEval = false)
{
    /// <summary>Null if the code is from a method that became part of another one.</summary>
    internal FrameInfo Info { get; init; }

    /// <summary>One that Boule comes with, which has the place of its caller.</summary>
    internal bool BuiltIn { get; init; }

    public override string ToString() => Line == 0 ? $"{File}:in '{Label}'" : $"{File}:{Line}:in '{Label}'";
}

/// <summary>What is known about where an exception was raised. Turned into Ruby frames only when somebody asks.</summary>
public sealed class Trace : RBasic
{
    // A stack taken at the raise covers every caller. An exception's own trace covers raise to rescue and costs nothing extra.
    internal CallStack Captured;

    /// <summary>For an exception of .NET, the stack where it became one of Ruby. For a SystemStackError, the one where it was rescued.</summary>
    internal CallStack Rescued;
    readonly List<Exception> thrown = new();

    /// <summary>The .NET exception has been caught, so when it is seen again somebody has thrown it anew.</summary>
    public bool Over;
    RArray result;

    /// <summary>A method or block that was called with a wrong number of arguments, so its body did not begin.</summary>
    internal object Called;

    public RArray Array =>
        result ??= new RArray(Lines().Select(x => (Value)x).ToArray());

    /// <summary>The lines for a report. They are the ones of the Array as long as no program has seen that.</summary>
    internal List<string> LinesUnlessSeen() => result == null ? Lines() : null;

    /// <summary>A recursion that came to the end of the stack has the same few lines hundreds of thousands of times.</summary>
    List<string> Lines()
    {
        var known = new Dictionary<RubyFrame, string>();
        var lines = new List<string>(Frames().Count);
        foreach (var f in Frames())
        {
            if (!known.TryGetValue(f, out var line))
                known[f] = line = f.ToString();
            lines.Add(line);
        }
        return lines;
    }

    List<RubyFrame> frames;
    RArray locations;

    /// <summary>Always the same Array, which the program may change.</summary>
    internal RArray Locations => locations ??= RT.Locations(Frames());

    /// <summary>Several threads may raise one error object, while others read its backtrace.</summary>
    internal void Add(Exception e)
    {
        lock (thrown)
            thrown.Add(e);
    }

    public List<RubyFrame> Frames()
    {
        if (frames != null)
            return frames;
        Exception[] each;
        lock (thrown)
            each = [.. thrown];
        var raw = Captured == null ? [] : Backtrace.Raw(Captured);
        var own = new List<Backtrace.Entry>();
        foreach (var e in each)
        {
            var part = e is RubyError error ? error.Entries() : Backtrace.Raw(new(new(e, false), null, null) { Steps = StepFrame.LeftBy(e) }, true);
            if (own.Count == 0)
                own = part;
            else
            {
                // re-raised: carry on outwards from the activation that rescued it
                int at = part.FindIndex(x => x.Info == own[^1].Info);
                if (at >= 0)
                    own.AddRange(part.Skip(at + 1));
            }
        }
        if (Rescued != null && own.Count > 0 && Backtrace.Raw(Rescued) is var around)
            own.AddRange(around.Skip(around.FindIndex(x => x.Info == own[^1].Info) is >= 0 and var from ? from + 1 : around.Count));
        var all = Backtrace.ToRuby(own.Count > raw.Count ? own : raw);
        if (Called != null && Backtrace.FrameOf(Called, all) is { } first)
            all.Insert(0, first);
        return frames = all;
    }
}

public sealed class LocationObj : RObject
{
    public RubyFrame Frame;

    public LocationObj(RubyFrame f)
        : base(RT.CLocation)
    {
        Frame = f;
    }
}

public static class Backtrace
{
    public readonly record struct Entry(FrameInfo Info, Type Body, bool Async, int Offset);

    static readonly ConcurrentDictionary<Type, FrameInfo> infos = new();

    /// <summary>
    /// Set by compiled code that mentions backtrace, full_message or $@. Until then raise skips the stack walk (7 us and up)
    /// and relies on the exception's own trace, which is complete for errors nobody rescues.
    /// </summary>
    public static bool Wanted;

    public static string MainFile;

    /// <summary>How many lines of a trace a report shows after the first, from --backtrace-limit. All if negative.</summary>
    public static int Limit = -1;

    public static void Register(Type t, FrameInfo info) => infos[t] = info;

    internal static FrameInfo Find(Type t) =>
        t == null || !t.IsSealed || !(t.IsSubclassOf(typeof(Code)) || t.IsSubclassOf(typeof(Proc)))
            ? null
            : infos.GetOrAdd(
                t,
                static x =>
                    x.GetCustomAttribute<RubyFrameAttribute>()?.Info
                    ?? x.GetCustomAttribute<BuiltinFrameAttribute>()?.Info
            );

    /// <summary>The same for a method, block or other body.</summary>
    internal static FrameInfo InfoOf(object body) => body is ISteps steps ? steps.Info : Find(body.GetType());

    /// <summary>The file and line where a block begins, or null.</summary>
    internal static string PlaceOf(Proc block) => InfoOf(block) is { Builtin: false } i ? $"{i.File}:{i.LineAt(false, 0)}" : null;

    /// <summary>Where a compiled method or block is and its parameters. Null if Boule comes with it.</summary>
    public static Signature SignatureOf(Type t)
    {
        if (Find(t) is not { Internal: false } info)
            return null;
        if (info.Signature != null)
            return info.Signature;
        var saved = t.GetCustomAttribute<RubySignatureAttribute>();
        return info.Signature = new(info.File, saved?.Line ?? info.LineAt(false, 0), saved?.Parameters, saved?.LastLine ?? 0, saved?.Events);
    }

    /// <summary>The same for code around a string for eval: the file with that.</summary>
    public static string ProgramOf(Code c) =>
        c == null ? MainFile
        : InfoOf(c is ProcMethod { Block: var block } ? block : c) is { } info ? info.InEval ? info.EvaluatedIn : info.File
        : MainFile;

    /// <summary>The line of a method in prelude.rb, 0 for others.</summary>
    internal static int LineInPrelude(Code m) => Find(m.GetType()) is { Internal: true, Builtin: false } info ? info.LineAt(false, 0) : 0;

    /// <summary>The file that running code comes from.</summary>
    internal static string FileOf(Code c) => InfoOf(c is ProcMethod { Block: var block } ? block : c)?.File;

    [UnsafeAccessor(
        UnsafeAccessorKind.Method,
        Name = "get_IsLastFrameFromForeignExceptionStackTrace"
    )]
    static extern bool Rethrown(StackFrame f);

    // builtins that run other Ruby files, by the name of the C# method in RT
    static readonly Dictionary<string, FrameInfo> natives = new()
    {
        [nameof(RT.Require)] = new(FrameInfo.Prelude, "Kernel#require", null),
        [nameof(RT.ReqRel)] = new(FrameInfo.Prelude, "Kernel#require_relative", null),
        [nameof(RT.Load)] = new(FrameInfo.Prelude, "Kernel#load", null),
        [nameof(RT.EvalByPublicSend)] = new(FrameInfo.Prelude, "Kernel#public_send", null),
        ["RequireAsync"] = new(FrameInfo.Prelude, "Kernel#require", null),
        [nameof(RT.ReqRelAsync)] = new(FrameInfo.Prelude, "Kernel#require_relative", null),
        ["LoadAsync"] = new(FrameInfo.Prelude, "Kernel#load", null),
        [nameof(RT.DivSlow)] = new(FrameInfo.Prelude, "Integer#/", null),
        [nameof(RT.ModSlow)] = new(FrameInfo.Prelude, "Integer#%", null),
    };

    static bool canTellRethrows = true;

    static bool IsAsync(MethodBase m) => FrameInfo.IsAsync(m.Name, out _);

    /// <summary>What keeps the running Fiber from suspending, if it is a method or block that is too large. Null if it is C#.</summary>
    internal static string TooLargeToSuspend() =>
        new StackTrace(1, false).GetFrames().Select(f => f.GetMethod()).FirstOrDefault(m => m != null && IsAsync(m)) is { } m
        && Find(m.DeclaringType) is { OnlyCalls: true } info
            ? info.Label
            : null;

    /// <summary>The Ruby activations in a .NET stack trace, innermost first, up to the enclosing Fiber's start.</summary>
    /// <param name="below">Leaves out all up to this method of RT.</param>
    /// <param name="fibers">How many Fibers to leave out before.</param>
    /// <param name="innermost">Stops at the first method or block of a program.</param>
    internal static List<Entry> Raw(CallStack stack, bool fromException = false, string below = null, int fibers = 0, bool innermost = false) =>
        Walk(stack, false, fromException, below, fibers, innermost).First();

    /// <param name="oneByOne">Each is worked out only when it is asked for, but the list is used again. Otherwise there is one list with all, which is faster.</param>
    static IEnumerable<List<Entry>> Walk(CallStack stack, bool oneByOne, bool fromException = false, string below = null, int fibers = 0, bool innermost = false)
    {
        var scheduled = stack.Scheduled;
        var r = new List<Entry>();
        FrameInfo last = null;
        int dispatchers = 0,
            steps = 0;
        bool seam = false,
            inPiece = false; // then the next frame of the same body is what called the piece
        foreach (var f in !stack.Waits ? stack.Frames(oneByOne) : WithWaiting())
        {
            if (oneByOne && r.Count > 0)
            {
                yield return r;
                r.Clear();
            }
            var m = f.GetMethod();
            var t = m?.DeclaringType;
            (FrameInfo Info, int At)? step = t == typeof(StepFrame) && m.Name == nameof(StepFrame.Run) && steps < stack.Steps.Length ? stack.Steps[steps++] : null;
            if (below != null)
            {
                if (t == typeof(RT) && m.Name == below)
                    below = null;
                continue;
            }
            if (t == typeof(FiberObj) && m.Name == nameof(FiberObj.Step) && fibers-- == 0)
                break;
            if (fibers > 0)
                continue;
            if (step is var (stepping, node))
            {
                if (stepping == null)
                    continue;
                r.Add(new(last = stepping, null, false, node));
                if (innermost)
                    break;
                seam = inPiece = false;
            }
            else if (t == typeof(RT) && natives.TryGetValue(m.Name, out var native))
                r.Add(new(last = native, null, false, 0));
            else if (t == typeof(RT) && m.Name == nameof(RT.RunScheduled) && scheduled != null)
            {
                r.Add(new(last = new(FrameInfo.Prelude, LabelOf(scheduled.Method), null), null, false, 0));
                scheduled = scheduled.Outer;
            }
            else if (m != null && (Find(t) ?? BuiltinFrames.Of(m)) is { } info && FrameInfo.IsAsync(m.Name, out int piece) is var async && !(async && info.OnlyCalls))
            {
                // ensure and unmatched rescue rethrow, which lists the same activation twice
                if (!((seam || inPiece || info.Builtin) && last == info))
                    r.Add(new(last = info, t, async, FrameInfo.OffsetIn(piece, f.GetILOffset())));
                if (innermost && !info.Internal)
                    break;
                seam = false;
                inPiece = piece > 0;
            }
            if (fromException && canTellRethrows)
                try
                {
                    seam |= Rethrown(f);
                }
                catch (MissingMethodException)
                {
                    canTellRethrows = false;
                }
        }
        // the body whose rescue or ensure has caught it: .NET saw only that part of it
        for (; fromException && steps < stack.Steps.Length; steps++)
            if (stack.Steps[steps].Info != null)
                r.Add(new(stack.Steps[steps].Info, null, false, stack.Steps[steps].At));
        yield return r;

        IEnumerable<StackFrame> WithWaiting()
        {
            foreach (var f in stack.Frames(oneByOne))
            {
                yield return f;
                if (dispatchers < stack.Waiting.Count && WaitingCallers.IsDispatcher(f.GetMethod()))
                    foreach (var caller in new StackTrace(stack.Waiting[dispatchers++], false).GetFrames())
                        yield return caller;
            }
        }
    }

    /// <summary>
    /// Whether a method of the prelude does its work with another one that CRuby does not call, as when none? calls any?. Then only the first is shown.
    /// </summary>
    static bool StandsFor(string caller, string called, bool builtin)
    {
        if (builtin)
            return called is "Integer#/" or "Integer#%" && caller.StartsWith("Integer#");
        static bool Iterates(string label) => label.StartsWith("Array#") || label.StartsWith("Hash#") || label.StartsWith("Enumerable#") || label.StartsWith("Enumerator#");
        if (called == "Array#+")
            return caller is not ("Array#sum" or "Hash#sum" or "Enumerable#sum" or "Enumerable#inject" or "Enumerable#reduce"); // they add what the program gives them
        if (called == "String#upto")
            return caller == "Range#each";
        if (called == "Enumerable#sort_by")
            return caller is "Enumerable#min_by" or "Enumerable#max_by"; // with a number
        return Iterates(caller)
            && Iterates(called)
            && called[(called.IndexOf('#') + 1)..]
                is not ("each" or "each_pair" or "inspect" or "to_s" or "to_a" or "to_ary" or "to_h" or "sort_by" or "==" or "eql?" or "hash" or "<=>" or "join");
    }

    /// <summary>What Array#sort_by does after its block has given the keys. It has no line of its own.</summary>
    internal const string SortKeys = "Array#__sort_keys";

    /// <summary>Innermost first. Hash and Array have some methods of Enumerable, to make them faster.</summary>
    static string[] InCRuby(string label, bool sorts) =>
        label switch
        {
            "Hash#collect" or "Hash#count" or "Hash#find" or "Hash#map" or "Hash#partition" => ["Hash#each", "Enumerable" + label[4..]],
            "Hash#sum" => ["Enumerable#sum"], // in one go
            "Array#sort_by" => sorts ? ["Enumerable#sort_by"] : ["Array#each", "Enumerable#sort_by"],
            _ => [label],
        };

    static readonly ConcurrentDictionary<(Type Body, string Type, string Field), Site> loops = new();

    static Site SiteOf(Type body, InlineBlock b) =>
        loops.GetOrAdd((body, b.SiteType, b.SiteField), static x => (Site)x.Body.Assembly.GetType(x.Type).GetField(x.Field).GetValue(null));

    public static List<RubyFrame> ToRuby(List<Entry> entries) => Shown([entries], false).First();

    /// <param name="oneByOne">As for Walk.</param>
    static IEnumerable<List<RubyFrame>> Shown(IEnumerable<List<Entry>> parts, bool oneByOne)
    {
        var r = new List<RubyFrame>();
        var pending = new List<string>(); // prelude frames waiting for the position of their caller
        var places = new Dictionary<Entry, (int Line, int Node, string Label, InlineBlock[] Blocks)>(); // a deep recursion has few
        bool sorts = false;
        foreach (var entries in parts)
        foreach (var e in entries)
        {
            IEnumerable<string> LoopsOf(InlineBlock b) =>
                b.SiteType == "" ? [] : RT.LoopFrames(SiteOf(e.Body, b));
            if (e.Info.Internal)
            {
                if (!e.Info.Builtin)
                    foreach (var b in e.Info.BlocksAt(e.Async, e.Offset))
                        pending.AddRange(LoopsOf(b));
                var name = e.Info.Label;
                sorts |= name == SortKeys;
                if (name == "Range#sum" && pending is [.., "Enumerable#sum"]) // CRuby's one is not seen if it leaves the work to that of Enumerable
                {
                    if (pending is not [.., "Range#each", _])
                        pending.Insert(pending.Count - 1, "Range#each"); // which has ended here before the first +
                    continue;
                }
                if (name.StartsWith("block ") || name.Contains("__") || name[0] == '<' || BuiltinFrames.Hidden.Contains(name))
                    continue;
                if (pending.Count > 0 && (pending[^1] == name && e.Info.Builtin || StandsFor(name, pending[^1], e.Info.Builtin)))
                    pending.RemoveAt(pending.Count - 1);
                pending.AddRange(InCRuby(name, sorts));
                sorts = false;
                continue;
            }
            if (!places.TryGetValue(e, out var place))
                places[e] = place = (
                    e.Info.LineAt(e.Async, e.Offset),
                    e.Info.NodeAt(e.Async, e.Offset),
                    InFile(MethodPlaces.Shown(e.Info.Label, e.Info.Place, e.Body?.Assembly), e.Info),
                    [.. e.Info.BlocksAt(e.Async, e.Offset)]
                );
            var (line, node, own, blocks) = place;
            void Add(string label, string file)
            {
                var info = file == null ? e.Info : null;
                file ??= e.Info.File;
                foreach (var p in pending)
                    r.Add(new(file, line, p, node, e.Info.InEval) { Info = info, BuiltIn = true });
                pending.Clear();
                r.Add(new(file, line, label, node, e.Info.InEval) { Info = info });
            }
            foreach (var b in blocks)
            {
                if (b.Label != "")
                    Add(InFile(MethodPlaces.Shown(b.Label, e.Body.Assembly), e.Info), b.File);
                pending.AddRange(LoopsOf(b));
                (line, node) = (b.Line, b.Node);
            }
            Add(own, null);
            if (e.Info.EvaluatedBy is { } via)
                pending.Add(via);
            if (oneByOne)
            {
                yield return r;
                r.Clear();
            }
        }
        yield return r;
    }

    /// <summary>The program and the files that it requires have the same label until here.</summary>
    static string InFile(string label, FrameInfo info) =>
        label.EndsWith("<main>") && (info.InEval ? info.EvaluatedIn : info.File) != MainFile ? label.Replace("<main>", "<top (required)>") : label;

    /// <summary>The frame of a method or block that did not begin.</summary>
    /// <param name="callers">One that Boule comes with is shown at the place of its caller.</param>
    internal static RubyFrame? FrameOf(object called, List<RubyFrame> callers)
    {
        if (InfoOf(called) is { Internal: false, Builtin: false } info)
            return new(
                info.File,
                SignatureOf(called.GetType())?.Line ?? info.LineAt(false, 0),
                InFile(MethodPlaces.Shown(info.Label, info.Place, called.GetType().Assembly), info),
                info.Node
            );
        return called is Code { Name: not null, Owner: not null } method && callers is [var caller, ..]
            ? new(caller.File, caller.Line, LabelOf(method), caller.Node)
            : null;
    }

    internal static string LabelOf(Code method) =>
        method.Owner is { } owner ? LabelOf(owner, method.Name) : method.Name;

    /// <summary>"Foo#bar" or "Foo.bar", or only the name if the class has none that stays.</summary>
    internal static string LabelOf(RClass owner, string name) =>
        (owner.IsSing ? owner.Attached as RClass : owner) is { Name: { } c, HasTemporaryName: false } ? $"{c}{(owner.IsSing ? '.' : '#')}{name}" : name;

    /// <summary>What LabelOf puts before the name of a method, or "".</summary>
    public static string ClassLabel(RClass owner) => LabelOf(owner, "");

    /// <summary>The Ruby code that has led to the call of a method of RT.</summary>
    internal static List<RubyFrame> CallersOf(string method)
    {
        var stack = CallStack.Now();
        return ToRuby(Raw(stack, below: method));
    }

    // Skipping .NET frames by number would skip Ruby ones, too, once the JIT has inlined some
    public static List<RubyFrame> Current(int skip)
    {
        var stack = CallStack.Now();
        var frames = ToRuby(Raw(stack));
        if (RT.InTraceBlock)
            RT.PlaceReturn(frames);
        return frames.Skip(skip).ToList();
    }

    /// <summary>
    /// The same frames, each worked out only when it is asked for: most who ask want the first few of a stack that can have hundreds.
    /// </summary>
    internal static IEnumerable<RubyFrame> Current()
    {
        if (RT.InTraceBlock)
        {
            foreach (var f in Current(0))
                yield return f;
            yield break;
        }
        foreach (var some in Shown(Walk(CallStack.Now(), true), true))
        foreach (var f in some)
            yield return f;
    }

    /// <summary>The innermost of them, or null.</summary>
    internal static RubyFrame? Here()
    {
        foreach (var f in Current())
            return f;
        return null;
    }

    /// <summary>The innermost method or block of a program, and in front of it what it called of Boule's own.</summary>
    internal static List<RubyFrame> Innermost() => ToRuby(Raw(CallStack.Now(), innermost: true));

    /// <summary>What a Fiber waits in, or runs.</summary>
    internal static List<RubyFrame> Of(FiberObj f)
    {
        if (f.Current)
            return Current(0);
        bool foreign = f.Thread != ThreadObj.Current; // then it can go on at any moment
        if (!foreign && f.IsOnStack(out int above, out var place))
        {
            var stack = place == null ? CallStack.AllFor(f) : place.Ask(() => CallStack.AllFor(f), Timeout.Infinite);
            return ToRuby(Raw(stack, fibers: above));
        }
        const int tries = 3,
            time = 10; // ms
        for (int i = 0; i < tries && f.Stack is { } own; i++) // it waits below C
            if (own.OfWaiting(f, foreign ? time : Timeout.Infinite) is { } stack)
                return ToRuby(Raw(stack));
        return f.Suspended is { IsCompleted: false } body ? ToRuby(Raw(new(WaitingCallers.OfSuspended(body, f.Cont), null, f.Scheduled))) : [];
    }

    /// <summary>The report CRuby prints for an exception nobody rescued, with its causes.</summary>
    /// <param name="options">for detailed_message, which a program may define; highlight is one of them</param>
    /// <param name="bottom">the message comes last</param>
    public static string Report(RObject e, RHash options = null, bool bottom = false)
    {
        var b = new StringBuilder();
        List<string> trace = null;
        for (var seen = new HashSet<RObject>(); e != null && seen.Add(e); e = RT.CauseOf(e))
        {
            var known = RT.LinesOf(e) ?? RT.BacktraceOf(e)?.ToArray().Select(RT.Reported).ToList();
            if (trace != null && known != null && RT.EndsAtRescue(e))
                Complete(known, trace);
            trace = known;
            Report(e, trace, b, options, bottom);
        }
        return b.ToString();
    }

    /// <summary>
    /// The trace of a cause ends with the method that rescued it. That method was running when the next error was raised, so the trace
    /// of that one tells the rest.
    /// </summary>
    static void Complete(List<string> trace, List<string> next)
    {
        static string Method(string line) => line[(line.IndexOf(":in ") + 1)..];
        if (trace.Count > 0 && next.FindIndex(x => Method(x) == Method(trace[^1])) is >= 0 and var at)
            trace.AddRange(next.Skip(at + 1));
    }

    /// <summary>A message with the name of the class, as Exception#detailed_message gives it.</summary>
    public static string Detailed(string message, RClass c, bool highlight)
    {
        var name = c.Real().Label;
        if (message == "")
        {
            var instead = c == RT.CRuntimeError ? "unhandled exception" : name; // not if the object has a singleton class
            return highlight ? $"\e[1;4m{instead}\e[m" : instead;
        }
        int nl = message.IndexOf('\n');
        var first = nl < 0 ? message : message[..nl];
        var rest = nl < 0 || nl == message.Length - 1 ? "" : message[nl..]; // the end of the only line does not count
        var shown = name[0] == '#' ? "" : highlight ? $" (\e[1;4m{name}\e[m\e[1m)" : $" ({name})"; // not if the class has no name
        if (!highlight)
            return first + shown + rest;
        var lines = rest.Split('\n').Skip(1).Select(x => x == "" ? "\n" : $"\n\e[1m{x}\e[m");
        return $"\e[1m{first}{shown}{(shown == "" ? "" : "\e[m")}" + string.Concat(lines); // CRuby leaves it bold without a name
    }

    static void Report(RObject e, List<string> bt, StringBuilder b, RHash options, bool bottom)
    {
        bool ended = options == null; // nobody rescued it
        if (options == null)
        {
            options = new RHash();
            options.Set(RSymbol.Get("highlight"), RT.ErrorsOnTerminal);
        }
        var given = new RHash { IsKw = true };
        given.CopyTable(options);
        bool highlight = RT.Truthy(options.Try(RSymbol.Get("highlight"), out var h) ? h : RT.Nil);
        string place = bt is { Count: > 0 } ? bt[0] : Current(0) is [var here, ..] ? $"{here.File}:{here.Line}:in 'full_message'" : MainFile ?? "boule",
            message = $"{place}: {Message()}\n";

        string Message()
        {
            RT.PrepareMessage(e);
            try
            {
                if (RT.DetailedMessage(e, given) is { L: > 0 } text)
                    return RT.Reported(text);
            }
            catch (Exception) when (ended) // the program's own method failed
            { }
            return Detailed("", e.Class, highlight);
        }

        if (bottom)
        {
            b.Append(highlight ? "\e[1mTraceback\e[m" : "Traceback").Append(" (most recent call last):\n");
            int width = ((bt?.Count ?? 1) - 1).ToString().Length;
            for (int i = (bt?.Count ?? 0) - 1; i > 0; i--)
                b.Append('\t').Append(i.ToString().PadLeft(width)).Append(": from ").Append(bt[i]).Append('\n');
            b.Append(message);
            return;
        }
        b.Append(message);
        const int head = 8,
            tail = 4;
        int n = bt?.Count ?? 0;
        if (Limit >= 0 && n > Limit + 2)
        {
            for (int i = 1; i <= Limit; i++)
                b.Append("\tfrom ").Append(bt[i]).Append('\n');
            b.Append("\t ... ").Append(n - Limit - 1).Append(" levels...\n");
            return;
        }
        bool cut = e.Class.Is(RT.CSystemStackError) && n > head + tail + 5;
        for (int i = 1; i < n; i++)
        {
            if (cut && i == head + 1)
            {
                b.Append("\t ... ").Append(n - i - tail).Append(" levels...\n");
                i = n - tail;
            }
            b.Append("\tfrom ").Append(bt[i]).Append('\n');
        }
    }
}

public static partial class RT
{
    public static RClass CLocation;
    const string TraceVar = "@__bt";

    [CompiledCode(1)]
    public static void NeedTraces() => Backtrace.Wanted = true;

    /// <summary>What detailed_message returns if that is a String or has to_str. Null also if the program has undefined it.</summary>
    internal static RString DetailedMessage(RObject e, RHash options)
    {
        if (ClassOf(e).Find("detailed_message") == null && ClassOf(e).Find("method_missing") is { } any && IsFirst(any, CBasic))
            return null;
        return TryStr(Send(e, "detailed_message", options));
    }

    /// <summary>Text for a report, which <see cref="RawText"/> turns into the same bytes again.</summary>
    internal static string Reported(Value v) => v.O is RString && ToStr(v) is var s && (s.Enc.Kind == REnc.Shape8.Utf8 || s.Enc == REnc.Binary || s.Enc == REnc.Ascii) ? RawText.Of(s) : ToS(v);

    static bool Highlight(RHash options, bool otherwise)
    {
        if (options == null || !options.Try(RSymbol.Get("highlight"), out var v) || v.IsNil)
            return otherwise;
        return v.O == TrueO || (v.O == FalseO ? false : throw Err(CArgumentError, $"expected true or false as highlight: {Inspect(v)}"));
    }

    /// <summary>Goes on with an exception that has been caught because it could not pass functions of C.</summary>
    [DoesNotReturn]
    internal static void ThrowAgain(Exception e)
    {
        if (e is RubyError r)
        {
            // a new trace: if it went on with the old one, .NET would copy it each time
            r.Caught();
            r.ThrowNow(false);
        }
        if (e is Unwind)
            throw e;
        ExceptionDispatchInfo.Throw(e);
    }

    internal static void NoteRaise(RObject e, RubyError thrown)
    {
        NoteTrace(e, thrown);
        TraceRaise(e);
    }

    /// <summary>The errors of this thread are only how a method finds out that it has to return nil.</summary>
    [ThreadStatic]
    static bool hidesRaises;

    /// <summary>For TracePoint. Not if the stack has overflowed, as there is no room for more calls.</summary>
    static void TraceRaise(RObject e)
    {
        if (Traces(TraceEvents.raise) && !hidesRaises && !e.Class.Is(CSystemStackError))
            Trace(TraceEvents.raise, Nil, null, null, 0, error: e);
    }

    static void NoteTrace(RObject e, RubyError thrown)
    {
        if (e.Frozen)
            return;
        var old = IvAt(e, TraceVar).O;
        if (old is Trace t)
            t.Add(thrown);
        else if (old == NilO)
        {
            t = new Trace();
            t.Add(thrown);
            // walking a stack that has just overflowed would take seconds
            if (Backtrace.Wanted && !e.Class.Is(CSystemStackError))
                t.Captured = CallStack.Now();
            IvPut(e, TraceVar, t);
        }
    }

    /// <summary>The callers of the method that rescues a SystemStackError. Now there are few enough to look at.</summary>
    static void NoteRescue(RObject e)
    {
        if (Backtrace.Wanted && e.Class.Is(CSystemStackError) && IvAt(e, TraceVar).O is Trace { Captured: null, Rescued: null } t)
            t.Rescued = CallStack.Now();
    }

    static RObject FromNet(Exception e, RObject x)
    {
        var t = new Trace();
        t.Add(e);
        if (Backtrace.Wanted)
            t.Rescued = CallStack.Now();
        IvPut(x, TraceVar, t);
        return x;
    }

    /// <summary>Whether the callers of the method that rescued an exception are missing in its trace.</summary>
    internal static bool EndsAtRescue(RObject e) => IvAt(e, TraceVar).O is Trace { Captured: null };

    /// <summary>Exception#backtrace: null when the exception was never raised.</summary>
    public static RArray BacktraceOf(RObject e) =>
        IvAt(e, TraceVar).O switch
        {
            Trace t => t.Array,
            RArray a when a.ToArray() is [{ O: LocationObj }, ..] places => new RArray([.. places.Select(x => V(ToS(x)))]),
            RArray a => a,
            _ => null,
        };

    /// <summary>The same for a report, without the Array, if no program has seen that.</summary>
    internal static List<string> LinesOf(RObject e) => (IvAt(e, TraceVar).O as Trace)?.LinesUnlessSeen();

    static void BootBacktrace()
    {
        var x = CException;
        D0(x, "backtrace", s => BacktraceOf((RObject)s.O) is { } a ? a : Nil);
        D0(x, "backtrace_locations", s =>
            IvAt(s, TraceVar).O switch
            {
                Trace t => t.Locations,
                RArray given when given.Get(0).O is LocationObj => given,
                _ => Nil,
            }
        );
        D1(x, "set_backtrace", (s, a) =>
        {
            Value v = a.O is RString ? new RArray([a]) : a;
            if (
                !v.IsNil
                && (
                    v.O is not RArray l
                    || l.ToArray() is var places && !places.All(i => i.O is RString) && !places.All(i => i.O is LocationObj)
                )
            )
                throw Err(
                    CTypeError,
                    "backtrace must be an Array of String or an Array of Thread::Backtrace::Location"
                );
            IvPut((RObject)s.O, TraceVar, v);
            return v;
        });
        D0(Sing(x), "to_tty?", s => ErrorsOnTerminal);
        DA(x, "full_message", 0, 1, (s, b, a) =>
        {
            var options = new RHash();
            if (Options(ref a) is { } given)
                options.CopyTable(given);
            bool highlight = Highlight(options, ErrorsOnTerminal);
            var order = options.Try(RSymbol.Get("order"), out var o) ? o : Nil;
            bool bottom =
                !order.IsNil
                && Str(order) switch
                {
                    "top" => false,
                    "bottom" => true,
                    _ => throw Err(CArgumentError, $"expected :top or :bottom as order: {Inspect(order)}"),
                };
            options.Del(RSymbol.Get("order"));
            options.Set(RSymbol.Get("highlight"), highlight);
            return V(Backtrace.Report((RObject)s.O, options, bottom));
        });

        var bt = new RClass("Thread::Backtrace", CObject);
        CLocation = new RClass("Thread::Backtrace::Location", CObject);
        ((RClass)CObject.K["Thread"].O).K["Backtrace"] = bt;
        bt.K["Location"] = CLocation;
        D0(Sing(bt), "limit", s => (long)Backtrace.Limit);
        RubyFrame F(Value s) => ((LocationObj)s.O).Frame;
        D0(CLocation, "path", s => F(s).File is { } file ? V(file) : Nil);
        D0(CLocation, "absolute_path", s => F(s) is { InEval: true } or { File: null or "-e" or "-" } ? Nil : V(RealFile(F(s).File)));
        D0(CLocation, "lineno", s => (long)F(s).Line);
        D0(CLocation, "label", s => V(F(s).Label));
        static string BaseLabel(string l)
        {
            l = l[(l.LastIndexOf(" in ") is >= 0 and var i ? i + 4 : 0)..];
            return l[0] == '<' ? l : l[(l.LastIndexOfAny(['#', '.']) + 1)..];
        }
        D0(CLocation, "base_label", s => V(BaseLabel(F(s).Label)));
        D0(CLocation, "to_s", s => V(F(s).ToString()));
        D0(CLocation, "inspect", s => V(Inspect(V(F(s).ToString()))));

        // The compiler knows these four by name. This is for Kernel.__method__, method(:__dir__) and the like.
        static Value MethodNow(Value s) =>
            Backtrace.Here() is { } f && BaseLabel(f.Label) is var name && name[0] != '<' ? RSymbol.Get(name) : Nil;
        D0(CKernel, "__method__", MethodNow);
        D0(CKernel, "__callee__", MethodNow);
        D0(CKernel, "__dir__", s => Backtrace.Here() is not { File: var file } ? Nil : IsUnnamed(file) ? Nil : DirOf(file));
        D1(CKernel, "require_relative", (s, a) =>
            Backtrace.Here() is not { File: var file } || IsUnnamed(file) ? ReqRelOfEval("(eval at ", a) : ReqRel(file, a));

        DN(CKernel, "caller", (s, b, a) =>
            Slice(null, a, 1) is { } l
                ? new RArray(l.Select(f => V(f.ToString())).ToArray())
                : Nil
        );
        DN(CKernel, "caller_locations", (s, b, a) =>
            Slice(null, a, 1) is { } l ? Locations(l) : Nil
        );
        // for Thread.each_caller_location in prelude.rb: the program can stop it at any frame
        var prim = Sing(CPrimitive);
        DN(prim, "callers", (s, b, a) =>
        {
            var (start, length) = Part(null, a, 1, 1);
            return new Holder(Backtrace.Current().Skip((int)Math.Min(start + 1, int.MaxValue)).Take((int)Math.Min(length, int.MaxValue)).GetEnumerator());
        });
        D1(prim, "next_caller", (s, a) =>
            (IEnumerator<RubyFrame>)((Holder)a.O).O2 is var all && all.MoveNext() ? new LocationObj(all.Current) : Nil);
    }

    internal static RArray Locations(List<RubyFrame> l) =>
        new(l.Select(f => (Value)new LocationObj(f)).ToArray());

    /// <summary>What the arguments of caller ask for: from where, and how many.</summary>
    /// <param name="l">Null for the frames of this moment.</param>
    /// <param name="own">How many of these to leave out at the top.</param>
    static (long Start, long Length) Part(List<RubyFrame> l, Value[] a, int skip, int own = 0)
    {
        long start = skip,
            length = long.MaxValue;
        if (a.Length > 0 && a[0].O is RRange r)
        {
            start = r.A.IsNil ? 0 : Int(r.A);
            if (!r.B.IsNil)
            {
                long end = Int(r.B);
                if (end < 0)
                    end += (l ?? Backtrace.Current(0)).Count - own;
                length = Math.Max(0, end - start + (r.Ex ? 0 : 1));
            }
        }
        else if (a.Length > 0)
            start = Int(a[0]);
        if (a.Length > 1 && !a[1].IsNil)
            length = Int(a[1]);
        if (start < 0 || length < 0)
            throw Err(
                CArgumentError,
                $"negative {(start < 0 ? "level" : "size")} ({(start < 0 ? start : length)})"
            );
        return (start, length);
    }

    static List<RubyFrame> Slice(List<RubyFrame> l, Value[] a, int skip)
    {
        var (start, length) = Part(l, a, skip);
        if (length == 0 && a.Length > 1) // CRuby looks at the size first
            return [];
        var found = new List<RubyFrame>();
        long at = 0;
        foreach (var f in l ?? (length == long.MaxValue ? Backtrace.Current(0) : Backtrace.Current()))
        {
            if (at++ < start)
                continue;
            if (found.Count >= length)
                break;
            found.Add(f);
        }
        return at < start ? null : found;
    }
}
