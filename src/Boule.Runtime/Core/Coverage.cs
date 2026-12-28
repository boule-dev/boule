namespace Boule.Runtime;

/// <summary>A place in a file: lines from 1, columns in bytes from 0.</summary>
public readonly record struct CodePlace(int Line, int Column, int LastLine, int LastColumn);

/// <summary>A branch, as "then", with the number of its counter.</summary>
public readonly record struct CoveredBranch(string Kind, CodePlace Place, int Counter);

/// <summary>What has branches, as "if".</summary>
public sealed record CoveredCondition(string Kind, CodePlace Place, List<CoveredBranch> Branches);

/// <summary>A def or block that can become a method.</summary>
public sealed class CoveredMethod(CoveredFile file, CodePlace place)
{
    public readonly CoveredFile File = file;
    public readonly CodePlace Place = place;

    /// <summary>What was called last, and its counter.</summary>
    internal (Code Method, long[] Count) Last
    {
        get => last is { } l ? (l.Item1, l.Item2) : default;
        set => last = new(value.Method, value.Count);
    }

    volatile Tuple<Code, long[]> last; // one object, so that threads see both or none
}

/// <summary>
/// What the library `coverage` has counted for a file. The code that was compiled from the file has this object in it, so if the file is
/// loaded again, that is a new one. See "Coverage" in docs/architecture.md.
/// </summary>
public sealed class CoveredFile
{
    /// <summary>What to count, with the numbers of CRuby. If it is nothing, the result has the lines without a name for them.</summary>
    [Flags]
    public enum Modes
    {
        Lines = 1,
        Branches = 2,
        Methods = 4,
        Once = 8, // together with Lines: only which lines have run
        Eval = 16,
    }

    const long NoCode = -1; // for a line without a statement

    static readonly Lock changes = new();
    static Dictionary<string, CoveredFile> files; // null if nothing is set up
    static volatile bool runs;
    static bool oldForm;

    public static Modes Mode { get; private set; }

    /// <summary>Whether code compiled now is to count.</summary>
    public static bool IsSetUp => files != null;

    /// <summary>The same for the source of an eval.</summary>
    public static bool CoversEval => IsSetUp && (Mode & Modes.Eval) != 0;

    /// <summary>Whether to remember the methods that are defined.</summary>
    internal static bool NotesMethods => IsSetUp && (Mode & Modes.Methods) != 0;

    internal static bool CountsMethods => runs && (Mode & Modes.Methods) != 0;

    long[] lines = [];
    readonly List<(CoveredCondition, long[] Counters)> conditions = []; // each code that was compiled has an array
    readonly List<int> ran = []; // for Once, in the order they ran

    readonly List<Code> methods = [];
    readonly Dictionary<(RClass, string, CodePlace), long[]> calls = [];

    // ---- for the compiler

    /// <summary>A file that is being loaded, or that an eval names.</summary>
    /// <param name="isEval">It adds to the file if there is one.</param>
    public static CoveredFile Of(string path, int lineCount, bool isEval)
    {
        lock (changes)
        {
            if (files == null)
                return null;
            if (isEval && files.TryGetValue(path, out var known))
                return known;
            var lines = new long[Math.Max(lineCount, 0)];
            Array.Fill(lines, NoCode);
            return files[path] = new() { lines = lines };
        }
    }

    /// <summary>The file with this path, or null.</summary>
    public static CoveredFile Known(string path)
    {
        lock (changes)
            return files?.GetValueOrDefault(path);
    }

    /// <summary>Says what code there is to count.</summary>
    /// <param name="counters">For the branches of the conditions</param>
    public void Add(IEnumerable<int> statements, IEnumerable<CoveredCondition> more, long[] counters)
    {
        lock (changes)
        {
            if ((Mode & Modes.Lines) != 0)
                foreach (int line in statements)
                    if (line > 0 && line <= lines.Length)
                        lines[line - 1] = 0;
            if ((Mode & Modes.Branches) != 0)
                conditions.AddRange(more.Select(c => (c, counters)));
        }
    }

    // ---- while the program runs

    /// <summary>As in CRuby, where coverage is a kind of event, what the block of a TracePoint does is not counted.</summary>
    static bool Counts => runs && !RT.InTraceBlock;

    public static void CountLine(CoveredFile file, int line)
    {
        if (!Counts)
            return;
        var lines = file.lines;
        if ((uint)(line - 1) < (uint)lines.Length && lines[line - 1] != NoCode)
            Interlocked.Increment(ref lines[line - 1]);
    }

    /// <param name="seen">The places of the code that have run</param>
    public static void CountLineOnce(CoveredFile file, int line, bool[] seen, int place)
    {
        if (!Counts || Volatile.Read(ref seen[place]))
            return;
        lock (changes)
            if (!seen[place])
            {
                file.ran.Add(line);
                seen[place] = true;
            }
    }

    public static void CountBranch(long[] counters, int number)
    {
        if (Counts)
            Interlocked.Increment(ref counters[number]);
    }

    public static void CountCall(CoveredMethod method, Code running)
    {
        if (!Counts || running?.Owner == null)
            return;
        var (last, count) = method.Last;
        if (last != running)
        {
            var key = (OwnerOf(running), running.Name, method.Place);
            lock (method.File.calls)
                count = System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(method.File.calls, key, out _) ??= new long[1];
            method.Last = (running, count);
        }
        Interlocked.Increment(ref count[0]);
    }

    /// <summary>
    /// The class that the result names. One that only changed the visibility of an inherited method does not own it for this.
    /// One that gave it another name does, but not if the method is from a module.
    /// </summary>
    static RClass OwnerOf(Code method)
    {
        var owner = method.CopiedFrom ?? method.Owner;
        return method.Alias is { } alias && owner is { IsMod: false } ? alias.In : owner;
    }

    /// <summary>For a block that define_method has made a method of.</summary>
    internal static void CountBlock(ProcMethod method)
    {
        if (RT.SignatureOf(method)?.Covered is { } covered)
            CountCall(covered, method);
    }

    /// <summary>A method has been defined.</summary>
    internal static void Note(Code method)
    {
        if (RT.SignatureOf(method)?.Covered is { } covered)
            lock (covered.File.calls)
                covered.File.methods.Add(method);
    }

    // ---- the library

    public static string State => files == null ? "idle" : runs ? "running" : "suspended";

    static RubyError Problem(string text) => RT.Err(RT.CRuntimeError, text);

    /// <param name="mode">0 for the lines in the old form.</param>
    public static void SetUp(Modes mode)
    {
        lock (changes)
        {
            if (files != null)
                throw Problem("coverage measurement is already setup");
            oldForm = mode == 0;
            Mode = oldForm ? Modes.Lines : mode;
            files = [];
        }
    }

    public static void Resume()
    {
        lock (changes)
            runs = files == null ? throw Problem("coverage measurement is not set up yet")
                : runs ? throw Problem("coverage measurement is already running")
                : true;
    }

    public static void Suspend()
    {
        lock (changes)
            runs = runs ? false : throw Problem("coverage measurement is not running");
    }

    public static RHash Result(bool stop, bool clear)
    {
        lock (changes)
        {
            if (files == null)
                throw Problem("coverage measurement is not enabled");
            var all = new RHash();
            foreach (var (path, file) in files)
            {
                all.Set(new RString(path) { Frozen = true }, file.Result());
                if (clear)
                    file.Clear();
            }
            if (stop)
            {
                runs = false;
                files = null;
            }
            all.Frozen = true;
            return all;
        }
    }

    Value Result()
    {
        bool once = (Mode & Modes.Once) != 0;
        var numbers = once
            ? new RArray([.. ran.Select(n => (Value)(long)n)])
            : new RArray([.. lines.Select(n => n == NoCode ? RT.Nil : (Value)n)]);
        numbers.Frozen = true;
        if (oldForm)
            return numbers;
        var all = new RHash();
        if ((Mode & Modes.Lines) != 0)
            all.Set(RSymbol.Get(once ? "oneshot_lines" : "lines"), numbers);
        if ((Mode & Modes.Branches) != 0)
            all.Set(RSymbol.Get("branches"), BranchResult());
        if ((Mode & Modes.Methods) != 0)
            all.Set(RSymbol.Get("methods"), MethodResult());
        return all;
    }

    RHash BranchResult()
    {
        var all = new RHash();
        long id = 0;
        RArray Key(string kind, CodePlace p) => new([RSymbol.Get(kind), id++, .. Numbers(p)]);
        foreach (var (condition, counters) in conditions)
        {
            var branches = new RHash();
            all.Set(Key(condition.Kind, condition.Place), branches);
            foreach (var branch in condition.Branches)
                branches.Set(Key(branch.Kind, branch.Place), counters[branch.Counter]);
        }
        return all;
    }

    static Value[] Numbers(CodePlace p) => [(long)p.Line, (long)p.Column, (long)p.LastLine, (long)p.LastColumn];

    RHash MethodResult()
    {
        var all = new RHash();
        lock (calls)
        {
            foreach (var m in methods)
                if (RT.SignatureOf(m) is { Covered: { } covered })
                    calls.TryAdd((OwnerOf(m), m.Name, covered.Place), new long[1]);
            foreach (var ((owner, name, place), count) in calls)
                if (place.Line > 0)
                    all.Set(new RArray([owner, RSymbol.Get(name), .. Numbers(place)]), count[0]);
        }
        return all;
    }

    void Clear()
    {
        for (int i = 0; i < lines.Length; i++)
            if (lines[i] != NoCode)
                lines[i] = 0;
        foreach (var (_, counters) in conditions)
            Array.Clear(counters);
        ran.Clear();
        lock (calls)
            foreach (var count in calls.Values)
                count[0] = 0;
    }
}
