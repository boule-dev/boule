// Prism AST -> IL. Invariant: E() starts on an empty evaluation stack, so try-blocks and awaits are legal anywhere.
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Boule.Runtime;

namespace Boule.Verneuil;

using static OpCodes;

public static class Pool
{
    public static object[] Cur;

    public static T Get<T>(int i) => (T)Cur[i];
}

/// <summary>Verneuil: compiles a Prism AST to IL. One sealed class per method and block, each with a sync and an async body.</summary>
public sealed class Compiler
{
    internal static readonly Type V = typeof(Value),
        Rt = typeof(RT);
    static int uid;
    internal ModuleBuilder M;
    readonly List<object> pool = new();
    readonly List<(string, Type)> poolT = new();
    TypeBuilder K;
    internal Dictionary<Node, Scope> Sc = new();
    internal readonly List<TypeBuilder> Types = new();
    internal readonly Dictionary<Node, (TypeBuilder, ConstructorBuilder, FieldBuilder)> Done =
        new();
    public static int Methods;
    public static readonly HashSet<string> Unsup = new();
    internal TypeBuilder KT => K;

    /// <summary>For code that is nested so deep that the compiler, which calls itself for each level, would come to the end of the stack. That would end the process.</summary>
    internal static void NeedStack()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            FailTooDeep();
    }

    internal static void FailTooDeep() => throw RT.Err(RT.CSystemStackError, "stack level too deep");

    internal static MethodInfo R(string n) => Method(Rt, n);

    /// <summary>A method of the runtime for the code to call. Later versions of Boule must keep it; see CompiledCodeAttribute.</summary>
    internal static MethodInfo Method(Type type, string name)
    {
        if (methods.TryGetValue(new(type, name), out var m))
            return m;
        m = type.GetMethod(name) ?? throw new MissingMethodException(type.Name, name);
        return methods[new(type, name)] = Kept(m);
    }

    internal static ConstructorInfo Constructor(Type type, params Type[] parameters) =>
        Kept(type.GetConstructor(parameters) ?? throw new MissingMethodException(type.Name, ".ctor"));

    static T Kept<T>(T member)
        where T : MethodBase =>
        CompiledCodeAttribute.Of(member) != null
            ? member
            : throw new InvalidOperationException(
                $"compiled code may not use {member.DeclaringType.Name}.{member.Name}, which has no [CompiledCode]"
            );

    // a type of our own as the key: for a tuple of two references, .NET would compile the comparer at every start
    readonly record struct MethodName(Type Type, string Name);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<MethodName, MethodInfo> methods = new(); // CompileCache compiles beside the program

    /// <summary>A class can have 65,535 fields. After this many the next constants go to another one.</summary>
    const int MostConstants = 50_000;

    /// <summary>The classes with the constants. The first is K.</summary>
    readonly List<TypeBuilder> holders = [];

    TypeBuilder HolderOf(int constant)
    {
        if (constant / MostConstants == holders.Count)
            holders.Add(holders.Count == 0 ? K : M.DefineType("K$" + n++, TypeAttributes.Public | TypeAttributes.BeforeFieldInit));
        return holders[constant / MostConstants];
    }

    internal FieldBuilder Const(object o)
    {
        var f = HolderOf(pool.Count).DefineField(
            "k" + pool.Count,
            o.GetType(),
            FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.InitOnly
        );
        poolT.Add(("k" + pool.Count, o.GetType()));
        pool.Add(o);
        fields.Add(f);
        return f;
    }

    /// <summary>For the code of an eval that EvalCache keeps, else null.</summary>
    CodeUse use;

    internal ConstSite ConstantHere(string name) => new(name) { Use = use };

    readonly Dictionary<Node, FieldBuilder> once = new();

    /// <summary>The mark of an END { } that has registered its block; the same for both variants of a body.</summary>
    internal FieldBuilder Once(Node n) =>
        once.TryGetValue(n, out var f) ? f : once[n] = Const(Literal(n, () => new FlipSite()));

    readonly Dictionary<Node, FieldBuilder> keptRegexps = new();

    /// <summary>Where a regexp literal is kept, also one with /o; the same for every time that the literal is emitted, such as for Fibers.</summary>
    internal FieldBuilder KeptRegexp(Node n) =>
        keptRegexps.TryGetValue(n, out var f) ? f : keptRegexps[n] = Const(Literal(n, () => new RxLitSite()));

    /// <summary>What was decided about a loop for the first variant of a body, so the second one need not look again.</summary>
    internal readonly Dictionary<Node, TypePlan> TypePlans = new();

    readonly Dictionary<Node, FieldBuilder> loopSites = new();

    /// <summary>The call site of a loop; the same for both variants of a body, so backtraces need only one list of the blocks in it.</summary>
    internal FieldBuilder LoopSite(Node block, string name, bool ofSelf) =>
        loopSites.TryGetValue(block, out var f) ? f : loopSites[block] = Const(InPrelude ? new Site(name) : new Site(name, ofSelf, false, false));

    readonly List<FieldBuilder> fields = new();

    internal TypeBuilder NewType(string name, Type b, bool exactName = false)
    {
        if (!exactName)
            name = new string(name.Select(q => char.IsAsciiLetterOrDigit(q) ? q : '_').ToArray());
        var t = M.DefineType(
            exactName ? name
            : name != "top" || unit != null ? name + "$" + n++
            : library ? File
            : "top",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
            b
        );
        Types.Add(t);
        return t;
    }

    public string File;

    /// <summary>The code has places that tell TracePoint about lines and blocks. Such code has no loops in place of blocks.</summary>
    internal bool Probes;

    /// <summary>For a method that is compiled again because a TracePoint asks for its lines or blocks.</summary>
    internal Compiler WithProbes() => new() { NotesFrames = NotesFrames || RT.HasDebugger, File = File, enc = enc, mod = mod, use = use, ScopedBlocks = ScopedBlocks, KeepsAll = true, variablesAt = variablesAt, Evaluated = Evaluated, Counts = Counts, literals = literals, Probes = true };

    /// <summary>The code of files, classes and evals says when it begins and ends, for a debugger.</summary>
    internal bool NotesFrames { get; private set; }

    /// <summary>Only the methods in the file that call a debugger have probes, and keep all variables in an Env.</summary>
    bool onlyWhereItStops;

    /// <summary>The file mentions TracePoint because it is the debugger, whose own methods are none of the frames that it looks at.</summary>
    internal bool OfDebugger => RT.IsDebugger(File);

    /// <summary>The file is one of the gem debug that Boule comes with, while the library is compiled. Its debug/prelude calls `debugger`.</summary>
    bool IsBundledDebugger => File.StartsWith(RT.BundledGemsPrefix + "gems/debug-", StringComparison.Ordinal);

    /// <summary>Whether a method in the file has probes from the start. The others get them when they are looked up, if something asks for that.</summary>
    /// <remarks>The debugger's own `debugger` stops by a breakpoint in its next line.</remarks>
    internal bool NeedsProbes(DefNode d) => Probes && (OfDebugger ? d.name is "debugger" or "setup_initial_suspend" : NotesFrames || Fn.NeedsProbesAtOnce(d));

    internal string enc = "UTF-8";
    BindObj B;
    internal bool InEval => B != null;

    /// <summary>The code is from a string, so its methods run step by step at first. See StepUnit.</summary>
    internal bool Steps { get; private init; }

    /// <summary>One for the methods in a string that runs step by step itself, or needs no running.</summary>
    internal static Compiler ForSteps(ProgramNode root, string file, BindObj b, CodeUse use, Func<int, string[]> variablesAt) =>
        new()
        {
            File = file,
            use = use,
            enc = root.Encoding,
            Refined = b.Home.Refs != null,
            KeepsAll = root.AsksBlocks,
            variablesAt = variablesAt,
            Steps = true,
            literals = [],
        };

    internal Func<int, string[]> VariablesAtNode => variablesAt;

    Dictionary<Node, object> literals; // for code that runs step by step at first

    /// <summary>The same file in the compile cache, or null. Only for code that runs step by step at first.</summary>
    internal CachedFile Cached { get; private init; }

    /// <summary>What is the same object each time the code runs, step by step or compiled.</summary>
    internal T Literal<T>(Node n, Func<T> make)
    {
        if (literals == null)
            return make();
        lock (literals)
            return (T)(literals.TryGetValue(n, out var known) ? known : literals[n] = make());
    }

    /// <summary>Whether a method with these parameters takes so many arguments, if it takes no keywords.</summary>
    internal static bool Fits(ParametersNode ps, int given)
    {
        if (ps == null)
            return given == 0;
        int least = ps.requireds.Length + ps.posts.Length;
        return given >= least && (ps.rest != null || ps.keyword_rest is ForwardingParameterNode || given <= least + ps.optionals.Length);
    }

    bool keep;
    string via;
    Func<int, string[]> variablesAt; // for code given to eval

    /// <summary>The source of that and its first line, for a debugger.</summary>
    internal Tuple<byte[], int> Evaluated { get; init; }

    /// <summary>Whether the binding gets the variables of a scope.</summary>
    internal bool IsKept(Scope s) => keep && s.N is ProgramNode;

    public static double ParseMs,
        EmitMs;
    public static bool Hit;
    public static bool NoLazy = Environment.GetEnvironmentVariable("BOULE_EAGER") != null;

    /// <param name="wrap">An option for the main program, as encoding; see Loader.Parse</param>
    /// <summary>The program, to parse it again.</summary>
    static (byte[] Source, byte Wrap, string Encoding) main;

    /// <summary>The program, parsed again. Null if it is not from a source file.</summary>
    internal static ProgramNode MainAgain(string file) =>
        main.Source == null ? null : Loader.Parse(main.Source, file, encoding: main.Encoding, wrap: main.Wrap, known: true);

    /// <summary>The local variables that a node can use, by Prism's number of that.</summary>
    /// <param name="ofProgram">The file is the program, which may come from standard input or -e, and with options that change it.</param>
    public static string[] VariablesAt(string file, int node, bool ofProgram) =>
        VariablesAt(
            ofProgram && main.Source != null ? Loader.Parse(main.Source, file, encoding: main.Encoding, wrap: main.Wrap, known: true)
                : RT.IsFile(file) ? Loader.Parse(RT.ReadFile(file), file, known: true) // also a program that runs from a DLL
                : null,
            node,
            []
        );

    internal static string[] VariablesAt(Node root, int node, IEnumerable<string> around)
    {
        string[] found = null;
        void Search(Node n, IEnumerable<string> outer)
        {
            if (n.Id == node)
                found = [.. outer];
            var own = n switch
            {
                BlockNode b => b.locals.Concat(outer),
                LambdaNode l => l.locals.Concat(outer),
                ProgramNode p => p.locals.Concat(outer),
                DefNode d => d.locals,
                ClassNode c => c.locals,
                ModuleNode m => m.locals,
                SingletonClassNode c => c.locals,
                _ => outer,
            };
            n.Kids(k =>
            {
                if (found == null)
                    Search(k, own);
            });
        }
        if (root != null)
            Search(root, around);
        return found ?? [];
    }

    public static Code CompileFile(byte[] src, string file, byte wrap = 0, string encoding = null)
    {
        if (file == Backtrace.MainFile)
            main = (src, wrap, encoding);
        var p = WantsSymbols || RT.WantsProbesIn(file) || CoveredFile.IsSetUp ? null : CompileCache.PlaceFor(src, file, wrap, encoding);
        var cached = p == null ? null : CompileCache.Find(ref p, src, file, wrap, encoding);
        if (cached != null && !cached.CanStep && cached.Load(ref p) is { } saved)
        {
            Hit = true;
            return saved;
        }
        var w = System.Diagnostics.Stopwatch.StartNew();
        var root = Loader.Parse(src, file, encoding: encoding, types: ChecksTypes(file), wrap: wrap);
        bool keepsTop = false;
        if (file == Backtrace.MainFile)
        {
            if (root.Data >= 0)
                RT.DefineData(src, root.Data);
            keepsTop = KeepTopLevel(root, src);
            if (keepsTop)
                p = null;
        }
        ParseMs += w.Elapsed.TotalMilliseconds;
        var counts = CoveragePlan.For(root, file);
        if (counts == null && CompileWithSymbols(root, src, file) is { } withSymbols)
            return withSymbols;
        w.Restart();
        Code c = null;
        if (counts == null && wrap == 0 && !keepsTop)
        {
            var compiler = new Compiler { File = file, enc = root.Encoding, KeepsAll = root.AsksBlocks, Steps = true, literals = [], Cached = cached ??= p == null ? null : new(p, src, file, wrap, encoding) };
            c = StepUnit.ForFile(root, compiler);
            if (c != null)
                compiler.NoteMethods(root);
            if (c == null && RT.MayStep)
                cached?.CannotStep();
            if (cached is { IsThere: true })
            {
                if (c != null)
                    cached.Steps();
                if ((c ??= cached.Load(ref p)) != null)
                {
                    EmitMs += w.Elapsed.TotalMilliseconds;
                    Hit = true;
                    return c;
                }
            }
        }
        lock (typeof(Compiler))
            c ??= Compile(root, file, counts: counts);
        EmitMs += w.Elapsed.TotalMilliseconds;
        if (p != null && !root.HasWarned && root.Data < 0) // those have to be parsed every time
            CompileCache.Save(cached is { IsThere: false } ? cached : new(p, src, file, wrap, encoding));
        return c;
    }

    // Lazy units: a def is registered as (AST, module) and only turned into IL when a call site first resolves to it.
    sealed class Mod
    {
        public ModuleBuilder M { get => field ??= Make(); init; }

        /// <summary>For a file that runs step by step, and perhaps never needs a class. An assembly takes 25 KB, which .NET does not free.</summary>
        public Func<ModuleBuilder> Make { private get; init; }
        public int N;
        public System.Diagnostics.SymbolStore.ISymbolDocumentWriter Doc; // only when a PDB is wanted

        /// <summary>Other files, whose methods have become part of this code.</summary>
        public readonly Dictionary<string, System.Diagnostics.SymbolStore.ISymbolDocumentWriter> Others = new();
        public LateBlocks Late;

        /// <summary>For a DLL, the methods that can become part of others in the same file.</summary>
        public Dictionary<string, List<KnownMethod>> Known;

        /// <summary>The same for attributes.</summary>
        public Attributes Attributes;

        /// <summary>The same for the classes of objects that are not made.</summary>
        public KnownClass.All Classes;

        /// <summary>For a DLL, the classes of methods, some before they are compiled.</summary>
        public Dictionary<DefNode, TypeBuilder> Methods = new();

        /// <summary>For the compile cache: where the methods are. See CachedFile.</summary>
        public List<(int Def, string Names)> Places;
    }

    /// <summary>The methods that can become part of this code, null for those that all files share.</summary>
    internal Dictionary<string, List<KnownMethod>> Known => mod.Known;

    internal KnownClass.All Classes => mod.Classes ?? KnownClass.OfProgram;

    internal Attributes AttributeNames => mod.Attributes ?? Attributes.OfProgram;

    static readonly SelfNode self = new();

    /// <summary>For a typed loop: the object of which a call probably reads an attribute, or null.</summary>
    internal Node ReadsOf(Node n) =>
        n is CallNode { arguments: null, block: null } c
        && !Temporaries.Reads(c.receiver)
        && (c.Flags & (CallNodeFlags.SAFE_NAVIGATION | CallNodeFlags.ATTRIBUTE_WRITE)) == 0
        && IsAttribute(c.name)
            ? c.receiver ?? self
            : null;

    /// <summary>Not if it could be a small method of the program: a loop that is wrong about it would lose more than there is to gain.</summary>
    bool IsAttribute(string name) => AttributeNames.Has(name) && !KnownMethod.For(new CallNode { name = name }, "", Known, small: true).Any();

    /// <summary>For a typed loop: an assignment to a slot, or null.</summary>
    internal SlotChange? ChangeOf(Node n)
    {
        const uint safe = CallNodeFlags.SAFE_NAVIGATION;
        switch (n)
        {
            case CallOperatorWriteNode { binary_operator: "+" or "-" or "*" or "/" } x when (x.Flags & safe) == 0 && x.receiver != null && IsAttribute(x.read_name):
                return new(x.receiver, x.read_name, x.write_name, x.binary_operator, x.value);
            case InstanceVariableOperatorWriteNode { binary_operator: "+" or "-" or "*" or "/" } x:
                return new(null, x.name, x.name, x.binary_operator, x.value);
            case CallNode { receiver: { } r, block: null, arguments: ArgumentsNode { arguments: [not (SplatNode or KeywordHashNode or ForwardingArgumentsNode) and var value] } } x
                when (x.Flags & (safe | CallNodeFlags.ATTRIBUTE_WRITE)) == CallNodeFlags.ATTRIBUTE_WRITE && IsAttribute(x.name[..^1]):
                return new(r, null, x.name, null, value);
            default:
                return null;
        }
    }

    internal string UnitLabel => unitLabel;

    /// <summary>The class of a method, for code that has to recognise it.</summary>
    internal TypeBuilder ClassOf(DefNode d)
    {
        if (!mod.Methods.TryGetValue(d, out var t))
        {
            t = mod.Methods[d] = NewType(d.name, null);
            Types.Remove(t); // whoever compiles the method completes it
        }
        return t;
    }

    /// <summary>A def in code that is left out is never compiled, but something may ask for its class.</summary>
    void CompleteMethods()
    {
        foreach (var t in mod.Methods.Values.Where(t => !t.IsCreated()))
            t.CreateType();
    }

    readonly Dictionary<Node, string> files = new(); // where code is from, if not from File

    /// <summary>Adds the scopes of a method that becomes part of this code.</summary>
    internal void AddCallee(DefNode copy, KnownMethod method)
    {
        var outer = unit;
        unit = copy;
        Walk(copy, null);
        unit = outer;
        (Sc[copy].Label, Sc[copy].Place) = (method.Label, method.Place);
        if (method.File == File)
            return;
        void Search(Node n)
        {
            if (Sc.ContainsKey(n))
                files[n] = method.File;
            n.Kids(Search);
        }
        Search(copy);
    }

    internal void RemoveCallee(DefNode copy)
    {
        void Remove(Node n)
        {
            Sc.Remove(n);
            n.Kids(Remove);
        }
        Remove(copy);
    }

    /// <summary>
    /// For a DLL, the blocks of calls that have become loops. They are only needed if a loop cannot do the same as its call, so they go into an
    /// assembly of their own inside the DLL.
    /// </summary>
    sealed class LateBlocks
    {
        public readonly List<(Compiler From, Node Block, string Name)> All = new();
        public readonly Dictionary<Node, string> Names = new();
    }

    /// <summary>Set when only this block is to be compiled, in the scopes that its method already has.</summary>
    Node late;
    string lateName;

    readonly Dictionary<Node, FieldBuilder> lateBlocks = new();

    /// <summary>Such a block of a program that is compiled from source.</summary>
    internal FieldBuilder LateBlockField(Node block) =>
        lateBlocks.TryGetValue(block, out var f) ? f : lateBlocks[block] = Const(new AstBlock(this, block));

    /// <summary>The name of a class that the DLL gets for such a block.</summary>
    internal string LateBlockName(Node block)
    {
        if (mod.Late.Names.TryGetValue(block, out var name))
            return name;
        name = "late$" + mod.Late.All.Count;
        mod.Late.All.Add((this, block, name));
        return mod.Late.Names[block] = name;
    }

    Compiler ForLateBlock(Node block) =>
        new()
        {
            File = files.GetValueOrDefault(block, File),
            enc = enc,
            mod = mod,
            unit = unit,
            use = use,
            late = block,
            Sc = Sc,
            Plan = Plan,
            Refined = Refined,
            ScopedBlocks = ScopedBlocks,
            KeepsAll = KeepsAll,
            Probes = Probes,
            Counts = Counts,
            literals = literals,
            save = save,
            pdb = pdb,
            library = library,
        };

    public static Proc CompileLateBlock(Compiler from, Node block)
    {
        lock (typeof(Compiler))
        {
            var w = System.Diagnostics.Stopwatch.StartNew();
            var r = (Proc)((Holder)from.ForLateBlock(block).Run(block)).O2;
            EmitMs += w.Elapsed.TotalMilliseconds;
            return r;
        }
    }

    /// <summary>The assembly with these blocks, compressed. Null if there are none.</summary>
    byte[] CompileLateBlocks()
    {
        var blocks = mod.Late.All;
        if (blocks.Count == 0)
            return null;
        var name = sname + ".blocks";
        var (assembly, module) = NewModule(name, mod.Late);
        (module.Known, module.Attributes, module.Methods) = (mod.Known, mod.Attributes, mod.Methods);
        for (int i = 0; i < blocks.Count; i++) // these can have more
        {
            var c = blocks[i].From.ForLateBlock(blocks[i].Block);
            (c.mod, c.lateName) = (module, blocks[i].Name);
            c.Run(blocks[i].Block);
        }
        CompleteMethods();
        var bytes = new MemoryStream();
        // for a program, the smallest size would take longer than everything else together
        var level = library ? System.IO.Compression.CompressionLevel.SmallestSize : System.IO.Compression.CompressionLevel.Fastest;
        using (var packed = new System.IO.Compression.BrotliStream(bytes, level))
            AssemblyWriter.Write((PersistedAssemblyBuilder)assembly, packed, name, pdb, publicReferences: true);
        return bytes.ToArray();
    }

    Mod mod;
    Node unit;
    int n
    {
        get => mod.N;
        set => mod.N = value;
    }
    internal bool Lazy => save == null && !NoLazy;
    internal bool Saving => save != null;

    /// <summary>
    /// All of the code can run where refinements are active, so its calls ask the running method which. Other code does not pay for it.
    /// </summary>
    internal bool Refined;

    /// <summary>The parts of the program that this is true of, if not of all.</summary>
    HashSet<Node> refinedParts;

    /// <summary>The file calls refine or using somewhere, so its blocks keep their own state when they run as class bodies: RT.AsBody.</summary>
    internal bool ScopedBlocks;

    /// <summary>The file asks blocks for their Binding, so all variables around its blocks have to live in an Env: RT.BindingOf.</summary>
    bool KeepsAll;

    /// <summary>A block in this code was asked for its Binding while it ran step by step. So its Env classes have to know all that a Binding needs, also for a return.</summary>
    bool isAsked;

    /// <summary>What to count for the library `coverage`, or null.</summary>
    internal CoveragePlan Counts { get; private set; }

    /// <summary>The nodes that begin with an event of a line, for code with probes, and that line.</summary>
    internal IReadOnlyDictionary<Node, int> EventLines { get; private set; }

    internal bool IsRefined(Node scope) => Refined || refinedParts?.Contains(scope) == true;
    internal TypeBuilder TopT;

    /// <summary>Compiles a method into a DLL, once for both variants of the code around it, and returns the name of its class.</summary>
    internal string SubUnit(DefNode d, string label, string place)
    {
        if (!subUnits.TryGetValue(d, out var name))
        {
            var c = new Compiler
            {
                File = File,
                enc = enc,
                mod = mod,
                unit = d,
                unitLabel = label,
                unitPlace = place,
                save = save,
                debug = debug,
                library = library,
                Refined = IsRefined(d),
                ScopedBlocks = ScopedBlocks,
                KeepsAll = KeepsAll && (!onlyWhereItStops || NeedsProbes(d)),
                variablesAt = variablesAt,
                Evaluated = Evaluated,
                Probes = Probes && (!onlyWhereItStops && !OfDebugger || NeedsProbes(d)),
                NotesFrames = NotesFrames,
            };
            subUnits[d] = name = (string)((Holder)c.Run(d)).O2;
            mod.Places?.Add((d.Id, string.Join(' ', c.keptRegexps.Select(x => $"{x.Key.Id}:{x.Value.Name}").Prepend(c.K.Name).Prepend(name))));
        }
        return name;
    }

    readonly Dictionary<DefNode, string> subUnits = new();

    public static Code CompileUnit(Compiler from, DefNode d, string label, string place, bool refined, bool probes)
    {
        lock (typeof(Compiler))
        {
            var w = System.Diagnostics.Stopwatch.StartNew();
            var mod = from.mod ?? from.NewModule("rb" + uid++, new()).Item2; // see Define
            if (from.use == null) // else the compiler stays, and should not keep all that was needed to make the classes
                from.mod = mod;
            var c = new Compiler
            {
                File = from.File,
                enc = from.enc,
                mod = mod,
                use = from.use,
                unit = d,
                unitLabel = label,
                unitPlace = place,
                Refined = refined,
                ScopedBlocks = from.ScopedBlocks,
                KeepsAll = from.KeepsAll && (!from.onlyWhereItStops || probes) || d.IsAsked,
                isAsked = d.IsAsked,
                variablesAt = from.variablesAt,
                literals = from.literals,
                Evaluated = from.Evaluated,
                Probes = probes,
                NotesFrames = from.NotesFrames,
                Counts = from.Counts,
            };
            var r = (Code)((Holder)c.Run(d)).O2;
            if (!refined && !from.ScopedBlocks && !probes)
                r.Def = d;
            EmitMs += w.Elapsed.TotalMilliseconds;
            return r;
        }
    }

    internal static Code Compile(Node root, string file, bool refined = false, CoveragePlan counts = null, Tuple<byte[], int> evaluated = null)
    {
        var c = new Compiler { File = file, Refined = refined, Counts = counts, Evaluated = evaluated };
        return (Code)((Holder)c.Run(root)).O2;
    }

    /// <param name="keep">The binding is to know the variables of the code afterwards.</param>
    /// <param name="via">The method that was called to run it, as backtraces show it.</param>
    /// <param name="variablesAt">For FrameInfo</param>
    /// <param name="use">See EvalCache.</param>
    internal static Proc CompileEval(ProgramNode root, string file, BindObj b, string via, bool keep, CodeUse use, Func<int, string[]> variablesAt = null, CoveragePlan counts = null, Tuple<byte[], int> evaluated = null)
    {
        var c = new Compiler
        {
            File = file,
            use = use,
            B = b,
            Refined = b.Home.Refs != null,
            via = via,
            keep = b.Extends = keep && root.locals.Length > 0,
            variablesAt = variablesAt,
            Counts = counts,
            Evaluated = evaluated,
            Steps = true,
            literals = [],
        };
        return (Proc)((Holder)c.Run(root)).O2;
    }

    Scope around; // of a block that is compiled alone, because the code around it runs step by step

    /// <summary>A block in code that runs step by step.</summary>
    /// <param name="around">Tells where the variables are.</param>
    /// <param name="b">For code in a string.</param>
    /// <param name="forIsolation">Its Signature has to tell which variables around it are assigned.</param>
    /// <returns>It makes more of its kind, see Proc.AnotherIn.</returns>
    internal static Proc CompileBlock(Compiler from, Node block, Scope around, BindObj b, bool forIsolation, bool asked)
    {
        lock (typeof(Compiler))
        {
            if (forIsolation)
                for (var s = around; s != null; s = s.Block ? s.P : null)
                    if (s.N is Node n and not ProgramNode { locals: [] })
                    {
                        var search = new Compiler { File = from.File, unit = n };
                        search.Walk(n, null);
                        s.Assigned = search.Sc[n].Assigned;
                    }
            var made = from.mod ?? from.NewModule("rb" + uid++, new()).Item2;
            if (from.use == null) // as in CompileUnit
                from.mod = made;
            var c = new Compiler
            {
                File = from.File,
                enc = from.enc,
                mod = made,
                use = from.use,
                B = b,
                around = around,
                variablesAt = from.variablesAt,
                literals = from.literals,
                Steps = from.Steps,
                KeepsAll = asked,
                isAsked = asked,
            };
            return (Proc)((Holder)c.Run(block)).O2;
        }
    }

    /// <summary>As Scope.Defines, for the body of a block.</summary>
    internal static bool DefinesIn(Node n)
    {
        NeedStack();
        switch (n)
        {
            case null or DefNode { receiver: not null } or ClassNode or ModuleNode or SingletonClassNode:
                return false;
            case DefNode or AliasMethodNode or UndefNode:
            case CallNode { receiver: null or SelfNode, name: "eval" or "binding" }:
            case CallNode c when (SetsVisibility(c) ?? MakesMethods(c)) != null || MaySetVisibility(c):
                return true;
        }
        bool any = false;
        n.Kids(k => any = any || DefinesIn(k));
        return any;
    }

    /// <summary>
    /// Runs a string that only defines methods, without compiling it: libraries give class_eval thousands of these, and making .NET classes for each would take
    /// ten times as long as reading it. The methods are compiled when they are called, as always.
    /// </summary>
    /// <param name="units">The methods: those that were made for this tree before, or empty to get them.</param>
    /// <param name="name">For the only method, if not that in the source. See EvalCache.</param>
    /// <returns>The value, or null if the string has to be compiled. Nothing has happened then.</returns>
    internal static Value? Define(
        ProgramNode root, string file, BindObj b, string via, CodeUse use, Func<int, string[]> variablesAt, Dictionary<DefNode, AstUnit> units, string name = null
    )
    {
        if (root is not { locals: [], statements: StatementsNode { body: var all }, Refines: false, MentionsTracePoint: false } || RT.WantsProbes)
            return null;
        List<string> names = [],
            own = [],
            olds = [],
            visibilities = [];
        foreach (var n in all)
            switch (n)
            {
                case DefNode { receiver: null or SelfNode } d:
                    (d.receiver == null ? names : own).Add(name ?? d.name);
                    break;
                case AliasMethodNode { new_name: SymbolNode, old_name: SymbolNode } a:
                    if (!names.Contains(Loader.NameIn(a.old_name)))
                        olds.Add(Loader.NameIn(a.old_name));
                    names.Add(Loader.NameIn(a.new_name));
                    break;
                // eval sets back what it changes
                case CallNode { receiver: null, arguments: null } c when SetsVisibility(c) is { } by && via is not ("Kernel#eval" or "Binding#eval"):
                    visibilities.Add(by);
                    break;
                default:
                    return null;
            }
        if (!RT.DefinesQuietly(b, names, own, olds, visibilities))
            return null;
        if (root.WantsTraces)
            RT.NeedTraces();
        var compiler = ForSteps(root, file, b, use, variablesAt);
        var scope = new Scope { N = root, Block = true, P = b.S };
        var around = b.S;
        while (around.Block && around.P != null)
            around = around.P;
        var value = RT.Nil;
        foreach (var n in all)
            switch (n)
            {
                case DefNode d:
                    var place = compiler.PlaceOf(d, scope);
                    if (!units.TryGetValue(d, out var unit))
                        units[d] = unit = new AstUnit(compiler, d, DefLabel(d, scope), place, compiler.Refined);
                    if (name != null)
                        MethodPlaces.Rename(place, name);
                    var method = RT.Placed(new LazyCode(unit, ArityOf(d.parameters), MaxArgsOf(d.parameters)), place);
                    value = d.receiver == null ? RT.DefM(method, b.Home, null, b.Self, name ?? d.name) : RT.DefS(method, b.Home, b.Self, d.name);
                    break;
                case AliasMethodNode a:
                    RT.AliasM(b.Home, Loader.NameIn(a.new_name), Loader.NameIn(a.old_name));
                    value = RT.Nil;
                    break;
                case CallNode c:
                    RT.SetVisibilityQuietly(b, SetsVisibility(c), around.N is DefNode);
                    value = RT.Nil;
                    break;
            }
        return value;
    }

    /// <summary>
    /// The variable that keeps the argument for a parameter. It gets a name that Ruby code cannot see if the parameter has
    /// none, as in (a, b) or *, or repeats an earlier one, as in (_, _): there Ruby code sees the first.
    /// </summary>
    internal static string ArgumentName(ParametersNode ps, Node of)
    {
        var name = of is MultiTargetNode ? null : PNames(of).First();
        if (name != null && !IsRepeated(ps, of, name))
            return name;
        return of switch
        {
            RestParameterNode => "*",
            KeywordRestParameterNode => "**",
            _ => "*" + Array.IndexOf([.. ps.requireds, .. ps.optionals, .. ps.posts], of),
        };
    }

    /// <summary>Whether an earlier parameter has the same name.</summary>
    internal static bool IsRepeated(ParametersNode ps, Node of, string name)
    {
        Node[] all = [.. ps.requireds, .. ps.optionals, ps.rest, .. ps.posts, .. ps.keywords, ps.keyword_rest, ps.block];
        return all.TakeWhile(p => p != of).Any(p => PNames(p).Contains(name));
    }

    /// <summary>What a super without arguments reads, or a call with *, ** or ... in a block.</summary>
    internal static IEnumerable<string> ArgumentNames(ParametersNode ps)
    {
        foreach (var x in ps.requireds.Concat(ps.optionals).Concat(ps.posts).Append(ps.rest).Append(ps.keyword_rest))
            if (x is not (null or ForwardingParameterNode or NoKeywordsParameterNode or ImplicitRestNode))
                yield return ArgumentName(ps, x);
        foreach (var x in ps.keywords)
        foreach (var n in PNames(x))
            yield return n;
        if (ps.keyword_rest is ForwardingParameterNode)
        {
            yield return "*fwd";
            yield return "**fwd";
        }
    }

    /// <summary>Whether code uses parameters without naming them. x, * = a and in [x, *] do not: there * takes values.</summary>
    static bool ReadsArguments(Node n)
    {
        Node[] parts = n switch
        {
            ArgumentsNode x => x.arguments,
            ArrayNode x => x.elements,
            HashNode x => x.elements,
            KeywordHashNode x => x.elements,
            _ => null, // a super without arguments
        };
        return parts == null
            || parts.Any(x =>
                x is ForwardingArgumentsNode or SplatNode { expression: null } or AssocSplatNode { value: null }
            );
    }

    internal static IEnumerable<string> PNames(Node n)
    {
        if (n == null)
            yield break;
        switch (n)
        {
            case RequiredParameterNode x:
                yield return x.name;
                break;
            case OptionalParameterNode x:
                yield return x.name;
                break;
            case RestParameterNode x:
                yield return x.name;
                break;
            case RequiredKeywordParameterNode x:
                yield return x.name;
                break;
            case OptionalKeywordParameterNode x:
                yield return x.name;
                break;
            case KeywordRestParameterNode x:
                yield return x.name;
                break;
            case BlockParameterNode x:
                yield return x.name;
                break;
            case NumberedParametersNode x:
                for (int i = 1; i <= x.maximum; i++)
                    yield return "_" + i;
                break;
        }
        if (n is ParametersNode or BlockParametersNode or MultiTargetNode or SplatNode)
        {
            var l = new List<Node>();
            n.Kids(l.Add);
            foreach (var k in l)
            foreach (var z in PNames(k))
                yield return z;
        }
    }

    // Ahead-of-time: same compiler, but the assembly is saved and call-site objects are rebuilt by emitted code instead of coming from Pool.
    // marks which build produced a prelude or a cached file
    // (compiler, runtime and regex all take part)
    public static readonly string Stamp =
        "Built_"
        + string.Concat(
            new[] { typeof(Compiler), typeof(RT), typeof(Boule.Loupe.Rx) }.Select(t =>
                t.Module.ModuleVersionId.ToString("N")
            )
        );
    Stream save;
    byte[] data;
    string sname,
        sourcePath;
    bool pdb,
        debug;

    /// <summary>
    /// The file belongs to the standard library. File is its path in there, because only the running program knows where the library is.
    /// </summary>
    internal bool library;
    internal System.Diagnostics.SymbolStore.ISymbolDocumentWriter Doc => mod.Doc;
    internal bool ForStepping => debug;

    /// <summary>The file that is where one of the directories of a path should be, or null</summary>
    public static string FileAbove(string path)
    {
        while ((path = Path.GetDirectoryName(path)) is { Length: > 0 })
            if (System.IO.File.Exists(path))
                return path;
        return null;
    }

    /// <summary>Writes what was built, also into a directory that is not there yet.</summary>
    /// <exception cref="IOException">With a message for the user, if that is not possible</exception>
    public static void WriteOutput(string path, byte[] bytes)
    {
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);
            System.IO.File.WriteAllBytes(path, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var reason = FileAbove(path) is { } file ? $"{file} is a file, not a directory" : Directory.Exists(path) ? "it is a directory" : e.Message;
            throw new IOException($"cannot write {path}: {reason}", e);
        }
    }

    /// <param name="pdb">embed debug symbols</param>
    /// <param name="debug">also tell the JIT not to optimise, so a debugger can show every step and local</param>
    /// <param name="data">for a main program: what it finds in DATA, from the line __END__ on</param>
    /// <param name="sourcePath">where a debugger finds the source, if not at <paramref name="file"/></param>
    public static void CompileTo(
        Node root,
        string file,
        Stream output,
        string name,
        bool pdb = false,
        bool debug = false,
        string sourcePath = null,
        bool refined = false,
        byte[] data = null
    ) =>
        new Compiler
        {
            data = data,
            File = file,
            sourcePath = sourcePath ?? file,
            save = output,
            sname = name,
            pdb = pdb || debug,
            debug = debug,
            Refined = refined,
        }.Run(root);

    /// <summary>The same for the compile cache.</summary>
    /// <param name="places">gets the places of the methods, see <see cref="CachedFile"/></param>
    internal static void CompileTo(Node root, string file, Stream output, string name, List<(int Def, string Names)> places) =>
        new Compiler
        {
            File = file,
            sourcePath = file,
            save = output,
            sname = name,
            placesOfMethods = places,
        }.Run(root);

    List<(int Def, string Names)> placesOfMethods;

    /// <summary>
    /// Compiles the files of the standard library into one assembly. The class of each has the name of the file. A file that needs its
    /// source at run time is left out, so that it is compiled when a program requires it.
    /// </summary>
    /// <returns>What was left out, and why.</returns>
    public static List<(string File, string Problem)> CompileLibrary(IEnumerable<(string File, byte[] Source)> files, Stream output, string name)
    {
        var left = new List<(string, string)>();
        var assembly = new PersistedAssemblyBuilder(new AssemblyName { Name = name }, typeof(object).Assembly);
        var mod = new Mod { M = assembly.DefineDynamicModule(name), Late = new() };
        Compiler For(string file, Mod mod) => new() { File = file, sourcePath = file, save = Stream.Null, sname = name, library = true, mod = mod };
        foreach (var (file, source) in files)
        {
            try
            {
                For(file, null).Run(Loader.Parse(source, file)); // an error must not leave half a file in the assembly
            }
            catch (NotSupportedException e)
            {
                left.Add((file, e.Message));
                continue;
            }
            For(file, mod).Run(Loader.Parse(source, file));
        }
        mod.M.DefineType(Stamp, TypeAttributes.Public).CreateType();
        AssemblyWriter.Write(assembly, output, name, false, publicReferences: true, (LateBlock.ResourceName, For(null, mod).CompileLateBlocks()));
        return left;
    }

    /// <summary>
    /// Whether methods check their arguments and what they return against their RBS types. Applies to files and strings of code compiled
    /// from then on.
    /// </summary>
    public static bool RbsChecks = true;

    /// <summary>Where the files are that do not, although others do: a directory with a / at the end.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> unverified = new();

    public static void LeaveUnchecked(string directory) => unverified[directory] = true;

    /// <summary>The names of gems whose methods do not check their types, although others do. To be set before any code runs.</summary>
    public static readonly HashSet<string> UncheckedGems = [];

    /// <summary>Not those that Boule comes with: they are tested, and calls into them should not cost more.</summary>
    public static bool ChecksTypes(string file)
    {
        const string eval = "(eval at "; // and the file with the call of eval
        if (file.StartsWith(eval, StringComparison.Ordinal))
            file = file[eval.Length..];
        return RbsChecks
            && file != FrameInfo.Prelude
            && !RT.IsInLibrary(file)
            && !unverified.Keys.Any(d => file.StartsWith(d, StringComparison.Ordinal))
            && !(UncheckedGems.Count > 0 && GemDirectories.NameOf(file) is { } gem && UncheckedGems.Contains(gem))
            && !WrongTypes.AreInGemOf(file);
    }

    /// <summary>Set by `boule run --debug`; applies to required files too.</summary>
    public static bool ForDebugger;

    /// <summary>
    /// Whether to compile with symbols but optimised, which is how .NET stack traces learn the Ruby lines. Dynamic assemblies
    /// cannot have symbols, so this gives up compiling methods lazily.
    /// </summary>
    public static bool Symbols;

    internal static bool WantsSymbols => ForDebugger || Symbols;

    /// <summary>
    /// Compiles to a real in-memory assembly with symbols. Null if nobody asked for them or the code cannot be saved.
    /// </summary>
    internal static Code CompileWithSymbols(
        ProgramNode root,
        byte[] src,
        string file,
        int line = 1,
        bool refined = false
    )
    {
        if (!WantsSymbols)
            return null;
        var output = new MemoryStream();
        try
        {
            lock (typeof(Compiler))
                CompileTo(
                    root,
                    file,
                    output,
                    "rb" + uid++,
                    pdb: true,
                    debug: ForDebugger,
                    refined: refined
                );
        }
        // or the code has more strings than fit into one assembly
        catch (Exception e)
            when (e is NotSupportedException or System.Reflection.Metadata.ImageFormatLimitationException)
        {
            return null;
        }
        var assembly = System.Reflection.Assembly.Load(output.ToArray());
        return SavedUnit.WithSource((Code)Activator.CreateInstance(assembly.GetType("top")), () => (src, line));
    }

    void LitNumber(ILGenerator g, Value v)
    {
        if (v.IsFlo)
        {
            g.Emit(Ldc_R8, v.D);
            g.Emit(Newobj, Constructor(typeof(Value), typeof(double)));
        }
        else if (v.O is RObject n)
        {
            RT.PartsOf(n, out var numerator, out var last);
            if (numerator is { } first)
                LitNumber(g, first);
            LitNumber(g, last);
            g.Emit(Call, R(numerator != null ? "RatLit" : "ImaginaryLit"));
        }
        else
        {
            g.Emit(Ldstr, RT.ToS(v));
            g.Emit(Call, R("BigLit"));
        }
    }

    void Lit(ILGenerator g, object o)
    {
        var t = o.GetType();
        switch (o)
        {
            case Site { Core: true } s:
                g.Emit(Ldstr, s.Name);
                g.Emit(Newobj, t.GetConstructor([typeof(string)]));
                break;
            case Site s:
                g.Emit(Ldstr, s.Name);
                foreach (var flag in new[] { s.Fcall, s.Vcall, s.Fresh })
                    g.Emit(flag ? Ldc_I4_1 : Ldc_I4_0);
                g.Emit(Newobj, Constructor(t, typeof(string), typeof(bool), typeof(bool), typeof(bool)));
                break;
            case IvSite s:
                g.Emit(Ldstr, s.Name);
                g.Emit(Newobj, Constructor(t, typeof(string)));
                break;
            case ConstSite s:
                g.Emit(Ldstr, s.Name);
                g.Emit(Newobj, Constructor(t, typeof(string)));
                break;
            case Scope s:
                g.Emit(Ldstr, ScopeText.Of(s));
                g.Emit(Newobj, Constructor(t, typeof(string)));
                break;
            case SavedBlock b:
                g.Emit(Ldstr, b.Name);
                g.Emit(Ldtoken, K);
                g.Emit(Newobj, Constructor(t, typeof(string), typeof(RuntimeTypeHandle)));
                break;
            case KwNames names:
                g.Emit(Ldstr, string.Join(',', names.All));
                g.Emit(Newobj, Constructor(t, typeof(string)));
                break;
            case TypeSite s:
                g.Emit(Ldstr, s.What);
                g.Emit(Ldstr, s.Type);
                g.Emit(Newobj, Constructor(t, typeof(string), typeof(string)));
                break;
            case TemporarySite s:
                g.Emit(Ldstr, s.Variables);
                g.Emit(Newobj, Constructor(t, typeof(string)));
                foreach (var (name, def, variable, own) in s.All)
                {
                    g.Emit(Ldstr, name);
                    if (def != null)
                        g.Emit(Ldtoken, (Type)def);
                    else if (variable != null)
                        g.Emit(Ldstr, variable);
                    else
                        g.Emit(Ldnull);
                    g.Emit(own ? Ldc_I4_1 : Ldc_I4_0);
                    g.Emit(Call, Method(t, def != null ? "WithCode" : "With"));
                }
                break;
            case CaseTable cases:
                g.Emit(Ldstr, cases.Values);
                g.Emit(Newobj, Constructor(t, typeof(string)));
                break;
            case RxLitSite or FlipSite or HashSite:
                g.Emit(Newobj, Constructor(t));
                break;
            case Value v:
                LitNumber(g, v);
                break;
            case RSymbol s:
                g.Emit(Ldstr, s.Name);
                g.Emit(Call, Method(typeof(RSymbol), "Get"));
                break;
            case byte[] b:
                g.Emit(Ldstr, System.Text.Encoding.Latin1.GetString(b));
                g.Emit(Call, R("LatB"));
                break;
            case RString s:
                g.Emit(Ldstr, System.Text.Encoding.Latin1.GetString(s.Sp));
                if (s.Frozen)
                    g.Emit(Ldstr, s.Enc.Name);
                g.Emit(Call, R(s.Frozen ? "FrozenLit" : "LatS"));
                break;
            case RRange r:
                foreach (var end in new[] { r.A, r.B })
                {
                    g.Emit(Ldc_I8, end.IsNil ? 0 : end.N);
                    g.Emit(end.IsNil ? Ldc_I4_0 : Ldc_I4_1);
                }
                g.Emit(r.Ex ? Ldc_I4_1 : Ldc_I4_0);
                g.Emit(Call, R("ConstRange"));
                break;
            default:
                throw new NotSupportedException("cannot persist " + t);
        }
    }

    (AssemblyBuilder, Mod) NewModule(string name, LateBlocks late)
    {
        AssemblyBuilder ab =
            save != null
                ? (AssemblyBuilder)
                    new PersistedAssemblyBuilder(new AssemblyName { Name = name }, typeof(object).Assembly)
                : AssemblyBuilder.DefineDynamicAssembly(
                    new AssemblyName { Name = name },
                    AssemblyBuilderAccess.Run
                );
        var mod = new Mod { M = ab.DefineDynamicModule(name), Late = late };
        if (debug)
            ab.SetCustomAttribute(
                new CustomAttributeBuilder(
                    typeof(System.Diagnostics.DebuggableAttribute).GetConstructor([
                        typeof(System.Diagnostics.DebuggableAttribute.DebuggingModes),
                    ]),
                    [
                        System.Diagnostics.DebuggableAttribute.DebuggingModes.Default
                            | System
                                .Diagnostics
                                .DebuggableAttribute
                                .DebuggingModes
                                .DisableOptimizations,
                    ]
                )
            );
        if (pdb && sourcePath != "")
            mod.Doc = Document(mod.M, sourcePath);
        return (ab, mod);
    }

    static System.Diagnostics.SymbolStore.ISymbolDocumentWriter Document(ModuleBuilder m, string path) =>
        m.DefineDocument(
            System.IO.File.Exists(path) ? Path.GetFullPath(path) : path, // code from a string has any name
            new Guid("4d5b5a3c-0a0d-4a8e-9a54-7c1f2f0a9e01") // "Ruby"; debuggers only use it to pick a highlighter
        );

    /// <summary>The file of a method that has become part of this code, for the PDB.</summary>
    internal System.Diagnostics.SymbolStore.ISymbolDocumentWriter DocumentOf(string path) =>
        mod.Others.TryGetValue(path, out var d) ? d : mod.Others[path] = Document(mod.M, path);

    /// <summary>The methods and classes of a file that can become part of others.</summary>
    void Note(ProgramNode root)
    {
        AttributeNames.Note(root);
        KnownMethod.Note(root, File, mod.Known);
        KnownClass.Note(root, File, Classes, save != null);
    }

    /// <summary>The same for a file that is not compiled itself.</summary>
    void NoteMethods(ProgramNode root)
    {
        lock (typeof(Compiler))
        {
            mod ??= new() { Make = () => NewModule("rb" + uid++, new()).Item2.M, Late = new() };
            Note(root);
        }
    }

    RBasic Run(Node root)
    {
        if (root is ProgramNode { Encoding: var encoding })
            enc = encoding;
        // with -n and -p, the program is the body of a loop, but BEGIN is not
        if (root is ProgramNode { statements: StatementsNode whole })
            foreach (var loop in whole.body.OfType<WhileNode>().ToArray())
                if (loop.statements is StatementsNode inner && inner.body.Any(n => n is PreExecutionNode))
                {
                    whole.body = [.. inner.body.Where(n => n is PreExecutionNode), .. whole.body];
                    inner.body = [.. inner.body.Where(n => n is not PreExecutionNode)];
                }
        if (root is ProgramNode { statements: StatementsNode all } && all.body.Any(n => n is PreExecutionNode))
            all.body = [.. all.body.Where(n => n is PreExecutionNode), .. all.body.Where(n => n is not PreExecutionNode)];
        if (root is ProgramNode { Refines: true } program)
        {
            ScopedBlocks = true;
            // a DLL has no source to compile a method again from, and the file probably imports its own
            if (save != null && RefinedCode.Imports(program))
                Refined = true;
            if (!Refined)
                refinedParts = RefinedCode.In(program);
        }
        if (root is ProgramNode { AsksBlocks: true })
            KeepsAll = true;
        if (root is ProgramNode { MentionsTracePoint: var mentions } && !InPrelude && !library && (mentions || RT.WantsProbes))
            Probes = true;
        if (root is ProgramNode { CallsDebugger: var stops, LoadsDebugger: var loads } && !InPrelude && (!library || stops && IsBundledDebugger) && (stops || loads || RT.WantsProbesIn(File)))
        {
            NotesFrames |= loads || RT.WantsProbesIn(File) && RT.HasDebugger;
            onlyWhereItStops = !NotesFrames && !Probes && !KeepsAll;
            KeepsAll |= stops || NotesFrames;
            Probes = true;
        }
        if (Probes)
            EventLines = CoveragePlan.LinesOf(late ?? root);
        AssemblyBuilder ab = null;
        if (mod == null)
        {
            (ab, mod) = NewModule(save != null ? sname : "rb" + uid++, new());
            mod.Places = placesOfMethods;
        }
        M = mod.M;
        if (late == null)
        {
            K = M.DefineType("K$" + n++, TypeAttributes.Public | TypeAttributes.BeforeFieldInit);
            if (root is ProgramNode methods && CanHaveLoops && !InPrelude)
            {
                if (save != null)
                    (mod.Known, mod.Attributes, mod.Classes) = (new(), new(), new());
                Note(methods);
            }
            FindScopes(root);
        }
        else // many of these can be needed, and each class costs about 0.4 ms, so this one has the constants in it
            K = NewType(lateName ?? "block", null, lateName != null);
        var top = root switch
        {
            DefNode d => Class(root, d.name, d.parameters, d.body),
            ProgramNode p => Class(root, "top", null, p.statements, B == null ? typeof(M0) : typeof(B0)),
            _ => BlockClass(root, true),
        };
        ILGenerator cc = null;
        for (int i = 0; i < fields.Count; i++)
        {
            if (i % MostConstants == 0)
            {
                cc?.Emit(Ret);
                cc = HolderOf(i).DefineTypeInitializer().GetILGenerator();
            }
            if (save != null)
            {
                Lit(cc, pool[i]);
                cc.Emit(Stsfld, fields[i]);
                continue;
            }
            cc.Emit(Ldc_I4, i);
            cc.Emit(Call, typeof(Pool).GetMethod("Get").MakeGenericMethod(poolT[i].Item2));
            cc.Emit(Stsfld, fields[i]);
        }
        cc?.Emit(Ret);
        foreach (var (s, et) in envs)
        {
            var t = et.CreateType();
            if (save != null)
                continue;
            s.Env = t;
            if (isAsked)
                RT.Knows(t, s);
            s.EnvC = t.GetConstructors()[0];
            if (s.EnvP != null)
                s.EnvP = t.GetField("p");
            // not by name: names that are not valid text can be the same there
            var made = t.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static).ToDictionary(f => f.MetadataToken);
            foreach (var k in s.F.Keys.ToList())
                s.F[k] = made[s.F[k].MetadataToken];
        }
        Type tt = null;
        foreach (var t in Types)
        {
            var ct = t.CreateType();
            if (frames.TryGetValue(t, out var info))
                Backtrace.Register(ct, info);
            if (t == top.Item1)
                tt = ct;
        }
        if (root is ProgramNode)
            CompleteMethods();
        var kt = K.CreateType();
        var more = holders.Skip(1).Select(t => t.CreateType()).ToArray();
        if (save != null)
        {
            if (ab != null)
            {
                bool prelude = File == FrameInfo.Prelude;
                if (prelude)
                    M.DefineType(Stamp, TypeAttributes.Public).CreateType();
                else
                    ab.SetCustomAttribute(
                        new CustomAttributeBuilder(
                            Constructor(typeof(CompiledForAttribute), typeof(int)),
                            [CompiledCodeAttribute.Current]
                        )
                    );
                AssemblyWriter.Write(
                    (PersistedAssemblyBuilder)ab,
                    save,
                    sname,
                    pdb,
                    publicReferences: !prelude,
                    (LateBlock.ResourceName, CompileLateBlocks()),
                    (Bootstrap.DataResource, data)
                );
            }
            return new Holder(top.Item1.Name);
        }
        lock (typeof(Pool))
        {
            Pool.Cur = pool.ToArray();
            RuntimeHelpers.RunClassConstructor(kt.TypeHandle);
            foreach (var t in more)
                RuntimeHelpers.RunClassConstructor(t.TypeHandle);
        }
        var ob = (RBasic)null;
        var inst = Activator.CreateInstance(tt);
        if (inst is Proc pq && B != null && around == null)
        {
            if (B.E != null && Sc[root].NextEnv() != null)
                inst.GetType().GetField("e").SetValue(inst, B.E);
            pq.Self = B.Self;
            pq.Home = B.Home;
            pq.OuterBlk = B.Blk;
        }
        return new Holder(inst);
    }

    /// <summary>Finds the scopes in the code and which of their variables closures share, and makes the Env classes for those.</summary>
    void FindScopes(Node root)
    {
        Walk(root, around ?? B?.S);
        foreach (var s in Sc.Values)
            if (s.All || SharedCell(s) != null) // an eval can read them
                CellHome(s).HasCell = true;
        if (KeepsAll)
            foreach (var s in Sc.Values.Where(s => s.Block && s.N is not ForNode))
                CellHome(s).HasCell = true;
        foreach (var s in Sc.Values)
            if (s is { HasCell: true, HasBlocks: true } or { HasCell: true, All: true })
                s.Cap.Add(Cell);
        Plan = new LoopPlan(this, root);
        if (KeepsAll) // a block that becomes a loop is no object that could be asked
            foreach (var block in Sc.Values.Where(s => s.Block && s.N is not ForNode && !Plan.Expands((Node)s.N)))
                for (var s = block.P; s != null && Sc.ContainsValue(s) && !s.All; s = s.Block ? s.P : null)
                    (s.All, s.Tag) = (true, s.Tag || isAsked);
        else if (!InPrelude)
        {
            HashSet<Scope> own = [.. Sc.Values],
                done = [];
            foreach (var block in Sc.Values.Where(s => s.Block && s.N is not ForNode && s.P is { Block: true } && !Plan.Expands((Node)s.N)))
                for (var s = block.P; s is { Block: true } && own.Contains(s) && done.Add(s); s = s.P)
                    KeepHiding(s, own);
        }
        foreach (var s in Sc.Values.ToList())
        {
            if (Probes && KeepsAll) // for TracePoint#binding
                s.All = true;
            if (s.All)
            {
                var (ls, pr) = s.N switch
                {
                    DefNode d => (d.locals, d.parameters),
                    BlockNode b => (b.locals, b.parameters),
                    LambdaNode b => (b.locals, b.parameters),
                    ProgramNode p => (p.locals, (Node)null),
                    ClassNode q => (q.locals, null),
                    ModuleNode q => (q.locals, null),
                    SingletonClassNode q => (q.locals, null),
                    _ => ([], null),
                };
                // in the order of the source, for local_variables
                var captured = s.Cap.ToArray();
                s.Cap.Clear();
                s.Cap.UnionWith(ls.Concat(PNames(pr)).Where(l => l != null && (char.IsLetter(l[0]) || l[0] == '_' || l[0] > 127)));
                s.Cap.UnionWith(captured);
                if (pr is ItParametersNode)
                {
                    s.HasIt = true;
                    s.Cap.Add("it");
                }
                if (s.N is DefNode { parameters: ParametersNode ap }) // for a super in the eval
                    s.Cap.UnionWith(ArgumentNames(ap));
                s.Names = s.Cap.Where(l => l[0] != '*').ToArray();
            }
            if (s.Cap.Count > 0 || s.Tag || s.All)
            {
                var et = M.DefineType(
                    "Env$" + n++,
                    TypeAttributes.Public | TypeAttributes.Sealed,
                    typeof(Env)
                );
                s.Env = et;
                envs.Add((s, et));
                foreach (var v in s.Cap)
                    s.F[v] = et.DefineField((v == "it" && s.HasIt ? "it_" : "v_") + v, typeof(Slot), FieldAttributes.Public);
            }
        }
        foreach (var s in Sc.Values)
            if (s.Env is TypeBuilder et)
            {
                if (s.NextEnv() is { Env: TypeBuilder outer })
                    s.EnvP = et.DefineField("p", outer, FieldAttributes.Public);
                else if (s.NextEnv() != null)
                {
                    // .NET cannot find another dynamic assembly by the name in a field's signature, so an eval inside this
                    // eval could not use a field of the exact type
                    et.SetParent(typeof(EvalEnv));
                    s.EnvP = typeof(EvalEnv).GetField("p");
                }
                s.EnvC = et.DefineDefaultConstructor(MethodAttributes.Public);
            }
        Temporaries.Find(root);
    }

    /// <summary>
    /// A Binding of a block does not have all variables. But it must not have another one of the same name further out instead, so one that hides such a
    /// variable is always there.
    /// </summary>
    void KeepHiding(Scope s, HashSet<Scope> own)
    {
        foreach (var name in LocalsOf(s.N))
            for (var q = s.P; q != null; q = q.Block ? q.P : null)
                if (own.Contains(q) ? q.Cap.Contains(name) || q.All && LocalsOf(q.N).Contains(name) : q.F.ContainsKey(name))
                {
                    s.Cap.Add(name);
                    break;
                }
    }

    static string[] LocalsOf(object n) =>
        n switch
        {
            DefNode x => x.locals,
            BlockNode x => x.locals,
            LambdaNode x => x.locals,
            ProgramNode x => x.locals,
            ClassNode x => x.locals,
            ModuleNode x => x.locals,
            SingletonClassNode x => x.locals,
            _ => [],
        };

    readonly List<(Scope, TypeBuilder)> envs = new();
    internal LoopPlan Plan;
    Temporaries temporaries;
    internal Temporaries Temporaries => temporaries ??= new(this);
    SmallMethods small;
    internal SmallMethods Small => small ??= new(this);

    internal bool InPrelude => File == FrameInfo.Prelude;

    /// <summary>
    /// Not when stepping through the code in a debugger, or for TracePoint. The Binding of an eval and refinements need blocks that know their own state.
    /// </summary>
    internal bool CanHaveLoops => B == null && !debug && !ScopedBlocks && !Probes && Counts == null;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, (FieldInfo, FieldInfo)> lv = new();

    /// <summary>For a node that reads or assigns a local variable: how many blocks further out it is, and its name.</summary>
    internal static (uint Depth, string Name)? VariableOf(Node x)
    {
        var t = x.GetType();
        if (!lv.TryGetValue(t, out var f))
            lv[t] = f = (t.GetField("depth"), t.GetField("name"));
        return f.Item1 == null ? null : ((uint)f.Item1.GetValue(x), (string)f.Item2.GetValue(x));
    }

    void Walk(Node x, Scope s)
    {
        NeedStack();
        if (x is DefNode d)
        {
            if (d.receiver != null && x != unit)
                Walk(d.receiver, s);
            if (d.receiver == null && x != unit)
                NoteDefinition(s);
            if ((Lazy || save != null) && x != unit)
                return;
            var q = New(x, s, false);
            q.HasCell = IsForCaller(d);
            if (d.parameters != null)
                Walk(d.parameters, q);
            if (d.body != null)
                Walk(d.body, q);
            return;
        }
        if (x is ClassNode or ModuleNode or SingletonClassNode)
        {
            var q = New(x, s, false);
            foreach (
                var (k, own) in x switch
                {
                    ClassNode c => new[]
                    {
                        (c.constant_path, false),
                        (c.superclass, false),
                        (c.body, true),
                    },
                    ModuleNode m => [(m.constant_path, false), (m.body, true)],
                    SingletonClassNode m => [(m.expression, false), (m.body, true)],
                    _ => null,
                }
            )
                if (k != null)
                    Walk(k, own ? q : s);
            return;
        }
        if (x is ProgramNode)
        {
            s = New(x, s, s != null);
            s.All = keep;
        }
        if (
            x
            is AliasMethodNode
                or UndefNode
                or CallNode
                {
                    receiver: null or SelfNode,
                    name: "eval" or "binding"
                }
            || x is CallNode setting && ((SetsVisibility(setting) ?? MakesMethods(setting)) != null || MaySetVisibility(setting))
        )
            NoteDefinition(s);
        if (x is CallNode called && (Evaluates(called) is not null || EvaluatesOn(called)))
            for (var q = s; q != null; q = q.Block ? q.P : null)
                (q.All, q.Tag) = (true, true); // the code can also return from here
        if (x is ProgramNode) { }
        else if (x is BlockNode)
            s = New(x, s, true);
        else if (x is PostExecutionNode)
        {
            s = New(x, s, true);
            s.Shares = true;
            if (around != null && s.P == around) // no END, but a part of the code around it, see StepPlan.LoopIn
                s.Blocks = -2;
        }
        else if (x is LambdaNode)
        {
            s = New(x, s, true);
            s.Lam = true;
        }
        else if (x is ForNode loop) // a block without variables of its own
        {
            Walk(loop.collection, s);
            s = New(x, s, true);
            s.Shares = true;
            Walk(loop.index, s);
            if (loop.statements != null)
                Walk(loop.statements, s);
            return;
        }
        if (
            s.Block
            && x
                is ForwardingSuperNode
                    or ArgumentsNode
                    or ArrayNode
                    or HashNode
                    or KeywordHashNode
            && ReadsArguments(x)
        )
        {
            var q = s;
            while (q.Block && q.P != null)
                q = q.P;
            if (q.N is DefNode { parameters: ParametersNode qp })
                foreach (var argument in ArgumentNames(qp))
                {
                    q.Cap.Add(argument);
                    NoteOuter(s, q, argument, false);
                }
        }
        if (x is ReturnNode)
        {
            var q = s;
            while (q.Block && !q.Lam || IsInMethod(q))
            {
                q = q.P;
                q.Tag = true; // a block in between may turn out to be a lambda, or the body of define_method
            }
        }
        if (x is YieldNode && s.Block)
        {
            var q = s;
            while (q.Block && q.P != null)
                q = q.P;
            NoteOuter(s, q, "yield", true);
        }
        if (x is FlipFlopNode flip)
            FlipHome(s).Cap.Add(FlipName(flip));
        if (x is ItLocalVariableReadNode && VariablesAt(s, 0) is var block && block != s) // in a for loop
            block.Cap.Add("it");
        NoteMatch(x, s);
        if (VariableOf(x) is var (depth, name))
        {
            var q = VariablesAt(s, depth);
            bool assigns = x is not LocalVariableReadNode;
            if (q != s)
            {
                q.Cap.Add(name);
                NoteOuter(s, q, name, assigns);
            }
            if (assigns)
                (q.Assigned ??= [])[name] = q.Assigned.ContainsKey(name);
        }
        var ss = s;
        x.Kids(k => Walk(k, ss));
    }

    static void NoteOuter(Scope from, Scope to, string name, bool assigns)
    {
        for (var s = from; s != to; s = s.P)
            if (!s.Shares)
                (s.Outer ??= [])[name] = assigns || s.Outer.GetValueOrDefault(name);
    }

    /// <summary>The words for a Signature that say which variables around it a block uses.</summary>
    static string WithOuter(string parameters, Scope block)
    {
        if (block.Outer == null)
            return parameters;
        var words = new List<string>();
        if (parameters != "")
            words.Add(parameters);
        foreach (var (name, assigns) in block.Outer)
        {
            var home = block.P;
            while (home != null && !(home.Assigned?.ContainsKey(name) == true || PNames(ParametersIn(home)).Contains(name)))
                home = home.Block ? home.P : null;
            bool changes = home?.Assigned?.TryGetValue(name, out bool more) == true && (more || PNames(ParametersIn(home)).Contains(name));
            words.Add((assigns ? Signature.Assigns : changes ? Signature.ReadsChanging : Signature.Reads) + name);
        }
        return string.Join(' ', words);
    }

    static Node ParametersIn(Scope s) =>
        s.N switch
        {
            DefNode d => d.parameters,
            BlockNode b => b.parameters,
            LambdaNode l => l.parameters,
            _ => null,
        };

    const string TopLevel = "*toplevel";

    /// <summary>For a bare private, public, protected or module_function, also through send: which one it is. With `*names`, running it tells whether it is bare.</summary>
    internal static string SetsVisibility(CallNode c) =>
        c is { receiver: null or SelfNode, name: "private" or "public" or "protected" or "module_function", block: null, arguments: ArgumentsNode { arguments: [SplatNode] } } ? c.name
        : OnSelf(c) is ("private" or "public" or "protected" or "module_function", 0) and var (name, _) && c.block == null ? name : null;

    /// <summary>For send(name) and the like, where only running it tells whether that is a bare private.</summary>
    internal static bool MaySetVisibility(CallNode c) =>
        c is { receiver: null or SelfNode, name: "send" or "__send__", block: null, arguments: ArgumentsNode { arguments: [var name] } }
        && name is not (SymbolNode or StringNode or SplatNode or KeywordHashNode or ForwardingArgumentsNode);

    /// <summary>For a call of a method that wants to know where it is called.</summary>
    internal static bool AsksForPlace(CallNode c) =>
        c is { name: "const_set" or "autoload" or "autoload?", block: null, arguments: ArgumentsNode { arguments: { Length: 1 or 2 } given } }
        && (c.Flags & CallNodeFlags.SAFE_NAVIGATION) == 0
        && !given.Any(x => x is SplatNode or KeywordHashNode or ForwardingArgumentsNode or HeldNode);

    /// <summary>For a call that makes methods with the visibility of the code around it: attr_reader, define_method or the like.</summary>
    internal static string MakesMethods(CallNode c) =>
        OnSelf(c) is ("attr" or "attr_reader" or "attr_writer" or "attr_accessor" or "define_method", _) and var (name, _) ? name : null;

    /// <summary>What a call without another receiver calls, also through send, and the number of arguments.</summary>
    internal static (string Name, int Arguments) OnSelf(CallNode c)
    {
        var all = (c.arguments as ArgumentsNode)?.arguments ?? [];
        return c.receiver is not (null or SelfNode) ? default
            : c.name is not ("send" or "__send__") ? (c.name, all.Length)
            : all is [SymbolNode or StringNode, ..] ? (Loader.NameIn(all[0]), all.Length - 1)
            : default;
    }

    /// <summary>Whether it is `block_given?`, also with Kernel in front, which can be another constant if there is no `::`.</summary>
    internal static bool AsksForBlock(CallNode c) =>
        c is { name: "block_given?", arguments: null, block: null } && (c.receiver == null || IsKernel(c.receiver));

    internal static bool IsKernel(Node n) => n is ConstantReadNode { name: "Kernel" } or ConstantPathNode { parent: null, name: "Kernel" };

    /// <summary>
    /// For eval, binding and local_variables, which need the variables around the call: which one it is, and its arguments.
    /// </summary>
    internal static (string Name, Node[] Arguments)? Evaluates(CallNode c)
    {
        var all = (c.arguments as ArgumentsNode)?.arguments ?? [];
        bool ofKernel = IsKernel(c.receiver);
        var (name, rest) = (c.name, all);
        if (c.name is "send" or "__send__" || ofKernel && c.name == "public_send")
        {
            if (all is not [SymbolNode or StringNode, ..])
                return null;
            (name, rest) = (Loader.NameIn(all[0]), all[1..]);
        }
        else if (c.receiver is not null && !ofKernel)
            return null;
        return name is "eval" or "binding" or "local_variables" or TopLevel
            && (c.receiver is null or SelfNode || ofKernel || AsksOther(c))
            && !rest.Any(x => x is SplatNode or KeywordHashNode or ForwardingArgumentsNode)
            ? (ofKernel && name == "eval" ? "Kernel.eval" : name, rest)
            : null;
    }

    /// <summary>Whether it is object.send(:binding), which gives the binding of the caller unless the object has its own method.</summary>
    internal static bool AsksOther(CallNode c) =>
        c is { receiver: not (null or SelfNode), name: "send" or "__send__", block: null, arguments: ArgumentsNode { arguments: [SymbolNode or StringNode] } }
        && Loader.CalledName(c) == "binding"
        && !IsKernel(c.receiver);

    /// <summary>
    /// For a call that may give a string of code to instance_eval or the like: which one, the arguments, and send if it goes through that.
    /// Also for eval where Evaluates leaves it out, as in eval(*a) or object.send(:eval, code), and for a name that the file gives to one of these.
    /// </summary>
    internal static (string Name, Node[] Arguments, string Through)? EvaluatesString(CallNode c)
    {
        if (c.block is not (null or BlockArgumentNode) || (c.arguments as ArgumentsNode)?.arguments is not [_, ..] all)
            return null;
        var (name, rest, through) = (c.name, all, (string)null);
        if (name is "send" or "__send__" or "public_send")
        {
            if (all is not [SymbolNode or StringNode, ..])
                return null;
            (name, rest, through) = (Loader.NameIn(all[0]), all[1..], name);
        }
        var means = through == null ? c.RunsCode ?? name : name;
        return (means == "eval" ? (through != null || c.receiver is null or SelfNode || IsKernel(c.receiver)) && Evaluates(c) == null : RT.RunsCode(means))
            && rest.Length > 0
            && !rest.Any(x => x is KeywordHashNode)
            ? (name, rest, through)
            : null;
    }

    /// <summary>For a call of send where only running it tells whether that is eval or the like. It then knows the code around the call, but not the variables.</summary>
    internal static bool MaySendEval(CallNode c) =>
        c is { name: "send" or "__send__" or "public_send", block: null or BlockArgumentNode, arguments: ArgumentsNode { arguments: [var name, ..] all } }
        && (all.Length > 1 || name is SplatNode)
        && name is not (SymbolNode or StringNode or KeywordHashNode or ForwardingArgumentsNode);

    /// <summary>For method(:eval). CRuby takes what is around the call of the Method, which is nearly always in the same place.</summary>
    internal static bool TakesEval(CallNode c) =>
        c is { receiver: null or SelfNode, name: "method", block: null, arguments: ArgumentsNode { arguments: [SymbolNode or StringNode] all } }
        && Loader.NameIn(all[0]) == "eval";

    /// <summary>Whether that may be a call that gives the variables to such a string, or to a Method of eval. The prelude has no such strings.</summary>
    internal bool EvaluatesOn(CallNode c) => !InPrelude && (EvaluatesString(c) is not null || TakesEval(c));

    internal static bool Mentions(ReadOnlySpan<byte> source, ReadOnlySpan<byte> word)
    {
        // Not IndexOf: .NET has no precompiled code for it, and every program would wait for that.
        for (int i = 0; i <= source.Length - word.Length; i++)
            if (source[i] == word[0] && source.Slice(i, word.Length).SequenceEqual(word))
                return true;
        return false;
    }

    /// <summary>Lets TOPLEVEL_BINDING know the variables of the main program, if that mentions it or a debugger, which looks there in C# code.</summary>
    /// <returns>Whether it does.</returns>
    public static bool KeepTopLevel(ProgramNode main, ReadOnlySpan<byte> source)
    {
        if (!Mentions(source, "TOPLEVEL_BINDING"u8) && !main.LoadsDebugger && !RT.HasDebugger)
            return false;
        ((StatementsNode)main.statements).body =
        [
            new CallNode { Line = 1, Col = 1, EndCol = 2, Flags = CallNodeFlags.VARIABLE_CALL, name = TopLevel },
            .. ((StatementsNode)main.statements).body,
        ];
        return true;
    }

    /// <summary>The scope that keeps whether a flip-flop is on.</summary>
    internal static Scope FlipHome(Scope s)
    {
        while (s.Block && s.N is not ProgramNode)
            s = s.P;
        return s;
    }

    internal static string FlipName(FlipFlopNode n) => "*flip" + n.Start;

    // ---- $~ and $_, see docs/architecture.md

    /// <summary>The name of the variable with the MatchCell of a method.</summary>
    internal const string Cell = "*match";

    /// <summary>The scope that a block shares $~ and $_ with: the method, class body or file around it.</summary>
    internal static Scope CellHome(Scope s)
    {
        while (s.Block && s.P != null && s.N is not ProgramNode)
            s = s.P;
        return s;
    }

    /// <summary>
    /// The scope whose cell an eval shares, null if it needs a new one because its Binding comes from code without one. The eval keeps
    /// the cell in a variable of its own: with many evals in one Binding, each inside the one before, the way to the first is long.
    /// </summary>
    internal static Scope SharedCell(Scope s)
    {
        if (!s.Block || s.N is not ProgramNode)
            return null;
        for (var p = s.P; p != null; p = p.P)
        {
            if (p.F.ContainsKey(Cell))
                return p;
            if (!p.Block)
                return null;
        }
        return null;
    }

    /// <summary>The variables that belong to a method, and what English.rb and the program call them.</summary>
    static readonly HashSet<string> matchVariables =
    [
        "$~", "$_", "$&", "$`", "$'", "$+",
        "$LAST_MATCH_INFO", "$LAST_READ_LINE", "$MATCH", "$PREMATCH", "$POSTMATCH", "$LAST_PAREN_MATCH",
    ];

    internal static bool IsMatchVariable(string name) => matchVariables.Contains(name);

    const uint ForCaller = 1u << 31;

    /// <summary>Whether a method that Boule comes with uses the $~ of its caller, like one in C of CRuby.</summary>
    internal static bool IsForCaller(Node n) => n is DefNode && (n.Flags & ForCaller) != 0;

    /// <summary>Whether code gets at $~ or $_, so that the method around it needs its own.</summary>
    static bool ReadsMatch(Node n) =>
        n switch
        {
            NumberedReferenceReadNode or BackReferenceReadNode or MatchLastLineNode or InterpolatedMatchLastLineNode => true,
            GlobalVariableReadNode x => matchVariables.Contains(x.name),
            GlobalVariableWriteNode x => matchVariables.Contains(x.name),
            GlobalVariableTargetNode x => matchVariables.Contains(x.name),
            GlobalVariableOperatorWriteNode x => matchVariables.Contains(x.name),
            GlobalVariableOrWriteNode x => matchVariables.Contains(x.name),
            GlobalVariableAndWriteNode x => matchVariables.Contains(x.name),
            CallNode { name: "last_match" or "global_variables" } => true,
            CallNode { name: "print", arguments: null } => true, // prints $_
            CallNode { name: "~", receiver: RegularExpressionNode or InterpolatedRegularExpressionNode } => true, // compares with $_
            SymbolNode x => x.unescaped.AsSpan().SequenceEqual("last_match"u8), // for send and method
            StringNode x => x.unescaped.AsSpan().SequenceEqual("last_match"u8),
            _ => false,
        };

    void NoteMatch(Node x, Scope s)
    {
        if (x is AliasGlobalVariableNode { new_name: GlobalVariableReadNode added, old_name: var old })
        {
            if (old is BackReferenceReadNode || old is GlobalVariableReadNode known && matchVariables.Contains(known.name))
                matchVariables.Add(added.name);
        }
        else if (ReadsMatch(x))
            CellHome(s).HasCell = true;
        if (x is CallNode { receiver: ConstantReadNode { name: "Primitive" }, name: "for_caller", arguments: ArgumentsNode { arguments: [_, DefNode d] } })
            d.Flags |= ForCaller;
    }

    /// <summary>Whether a scope is the body of a class << self that a return can leave.</summary>
    internal static bool IsInMethod(Scope s)
    {
        if (s.N is not SingletonClassNode)
            return false;
        for (; s != null; s = s.P)
            if (s.N is DefNode or LambdaNode or BlockNode)
                return true;
            else if (s.N is ClassNode or ModuleNode)
                return false;
        return false;
    }

    /// <summary>The blocks around a definition need their own place for it when they run as the body of a class: RT.AsBody.</summary>
    static void NoteDefinition(Scope s)
    {
        for (; s is { Block: true }; s = s.P)
            s.Defines = true;
    }

    /// <summary>The scope whose variables Prism means by a depth.</summary>
    internal static Scope VariablesAt(Scope s, uint depth)
    {
        while (true)
        {
            while (s.Shares)
                s = s.P;
            if (depth-- == 0)
                return s;
            s = s.P;
        }
    }

    // by reference: a TypeBuilder's hash code changes once the type is created
    readonly Dictionary<TypeBuilder, FrameInfo> frames = new(ReferenceEqualityComparer.Instance);
    string unitLabel, unitPlace;

    /// <summary>The name CRuby shows for a scope in a backtrace.</summary>
    internal static string Label(Scope s) => PlainLabel(s) is var (name, blocks) ? Label(name, blocks) : null;

    /// <summary>The method or the like that a scope is in, and the number of blocks in between.</summary>
    internal static (string Name, int Blocks) PlainLabel(Scope s)
    {
        int blocks = 0;
        // the program node of an eval is transparent: it reports as the scope it runs in
        for (; s.Block && s.P != null; s = s.P)
            if (s.N is not ProgramNode)
                blocks += s.N is PostExecutionNode ? 2 + s.Blocks : 1; // CRuby has one more around the body of END
        return (s.Label
            ?? s.N switch
            {
                ClassNode c => $"<class:{c.name}>",
                ModuleNode m => $"<module:{m.name}>",
                SingletonClassNode => "singleton class",
                DefNode d => d.name,
                _ => "<main>",
            }, blocks + s.Blocks);
    }

    static string Label(string name, int blocks) =>
        blocks switch
        {
            0 => name,
            1 => "block in " + name,
            _ => $"block ({blocks} levels) in {name}",
        };

    /// <summary>The same with what finds the class of the method when the program runs, if the source does not tell.</summary>
    internal static string FrameLabel(Scope s) => MethodPlaces.Join(Label(s), PlaceOf(s));

    internal static string PlaceOf(Scope s)
    {
        while (s.Block && s.P != null)
            s = s.P;
        return s.Place;
    }

    /// <summary>What a method is known by when it runs, if only then its class is certain. Else null.</summary>
    internal string PlaceOf(DefNode d, Scope s) =>
        File == FrameInfo.Prelude || IsCertain(d, s) ? null : PlaceOf(d, File, save != null);

    // A DLL has the files and their positions. In memory the same file can come again with other methods, such as code for module_eval.
    internal static string PlaceOf(DefNode d, string file, bool saved) =>
        saved ? $"{file}:{d.Start}" : places.GetValue(d, _ => "~" + Interlocked.Increment(ref placesMade));

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DefNode, string> places = new();
    static int placesMade;

    /// <summary>Whether DefLabel knows the class: the names of classes around the method are written down up to the whole file.</summary>
    internal static bool IsCertain(DefNode d, Scope s)
    {
        if (d.receiver is not (null or SelfNode))
            return false;
        for (bool first = true; s != null; s = s.P, first = false)
            switch (s.N)
            {
                case ClassNode { constant_path: ConstantPathNode { parent: null } }:
                case ModuleNode { constant_path: ConstantPathNode { parent: null } }:
                    return true;
                case ClassNode { constant_path: ConstantReadNode }:
                case ModuleNode { constant_path: ConstantReadNode }:
                case SingletonClassNode { expression: SelfNode } when first && d.receiver == null:
                    break;
                case ClassNode or ModuleNode: // its first part can be anywhere
                    return s.P is { N: ProgramNode, Block: false };
                case ProgramNode:
                    return !s.Block;
                default:
                    return false;
            }
        return true;
    }

    /// <summary>"Foo::Bar#baz", as far as the source says. A def inside a block only knows its own name.</summary>
    internal static string DefLabel(DefNode d, Scope s)
    {
        var path = new List<string>();
        bool single = d.receiver is SelfNode;
        if (d.receiver is not (null or SelfNode) || s.Block)
            return d.name;
        for (var q = s; q != null && !(path.Count > 0 && path[^1].StartsWith("::")); q = q.P)
            switch (q.N)
            {
                case ClassNode c:
                    path.Add(PathName(c.constant_path));
                    break;
                case ModuleNode m:
                    path.Add(PathName(m.constant_path));
                    break;
                case SingletonClassNode { expression: SelfNode } when path.Count == 0:
                    single = true;
                    break;
                case SingletonClassNode:
                case DefNode:
                    return d.name;
            }
        if (single && path.Count == 0) // of the main object
            return d.name;
        path.Reverse();
        return (path.Count == 0 ? "Object" : string.Join("::", path).TrimStart(':'))
            + (single ? "." : "#")
            + d.name;
    }

    static string PathName(Node n) =>
        n is ConstantPathNode p
            ? (p.parent == null ? "" : PathName(p.parent)) + "::" + p.name
            : (n as ConstantReadNode)?.name ?? "?";

    Scope New(Node x, Scope p, bool b)
    {
        if (b && p != null)
            CellHome(p).HasBlocks = true;
        return Sc[x] = new Scope
        {
            P = p,
            N = x,
            Block = b,
            Refined = p?.Refined == true && x is ForNode || IsRefined(x),
            Label =
                x == unit ? unitLabel
                : x is DefNode d ? DefLabel(d, p)
                : null,
            Place =
                x == unit ? unitPlace
                : x is DefNode method ? PlaceOf(method, p)
                : null,
        };
    }

    static bool Simple(ParametersNode p) =>
        p == null
        || p.optionals.Length == 0
            && p.rest == null
            && p.posts.Length == 0
            && p.keywords.Length == 0
            && p.keyword_rest == null
            && p.requireds.All(r => r is RequiredParameterNode);

    /// <summary>Of a method that gets its arguments as an MOpt does: how many parameters it has. Otherwise 0.</summary>
    internal static int Defaults(Node n) =>
        n is DefNode { parameters: ParametersNode { optionals.Length: > 0, rest: null, posts.Length: 0, keywords.Length: 0, keyword_rest: null } p }
        && p.requireds.Length + p.optionals.Length is <= 3 and var all
        && p.requireds.All(r => r is RequiredParameterNode)
            ? all
            : 0;

    internal (TypeBuilder, ConstructorBuilder, FieldBuilder) Class(
        Node node,
        string name,
        Node prms,
        Node body,
        Type force = null
    )
    {
        if (Done.TryGetValue(node, out var r))
            return r;
        var s = Sc[node];
        Methods++;
        int np = 0;
        ParametersNode ps = null;
        string[] names = null;
        Type bt;
        if (prms is ParametersNode q)
            ps = q;
        else if (prms is BlockParametersNode bp)
            ps = (ParametersNode)bp.parameters;
        else if (prms is NumberedParametersNode nn)
            names = Enumerable.Range(1, nn.maximum).Select(i => "_" + i).ToArray();
        else if (prms is ItParametersNode)
            names = ["it"];
        if (node is ForNode { index: not (MultiTargetNode or SplatNode) })
            names = ["*1"]; // one argument, like |a|; Body assigns it to the variable
        bool simple = Simple(ps) && (node is not ForNode || names != null);
        if (names == null)
            names =
                simple && ps != null
                    ? ps.requireds.Select(z => ArgumentName(ps, z)).ToArray()
                    : [];
        if (names.Length > (s.Block ? 2 : 3))
        {
            simple = false;
            ps ??= new ParametersNode
            {
                requireds = names
                    .Select(z => (Node)new RequiredParameterNode { name = z })
                    .ToArray(),
                optionals = [],
                posts = [],
                keywords = [],
            };
        }
        np = names.Length;
        int most = Defaults(node);
        bt = force
            ?? (
                s.Block
                    ? simple
                        ? new[] { typeof(B0), typeof(B1), typeof(B2) }[np]
                        : typeof(BN)
                    : simple
                        ? new[] { typeof(M0), typeof(M1), typeof(M2), typeof(M3) }[np]
                    : most > 0
                        ? new[] { typeof(MOpt1), typeof(MOpt2), typeof(MOpt3) }[most - 1]
                        : typeof(MN)
            );
        TypeBuilder t;
        if (node == late)
            t = K;
        else if (save != null && node is DefNode method)
            Types.Add(t = ClassOf(method));
        else
            t = NewType(name, bt);
        t.SetParent(bt);
        var cb = t.DefineDefaultConstructor(MethodAttributes.Public);
        if (!simple)
        { // arity
            t = t;
        }
        FieldBuilder ef =
            s.Block && s.NextEnv() is { } pe
                ? t.DefineField("e", pe.Env, FieldAttributes.Public)
                : null;
        Done[node] = r = (t, cb, ef);
        var tables = new List<(int, int)>[2];
        var starts = new List<(int, int)>[2];
        var nodes = new List<(int, int)>[2];
        List<InlineBlock> blocks = null;
        var label = Label(s);
        MethodBuilder large = null; // the ordinary body, if it is large
        Pieces pieces = null;
        foreach (var asy in new[] { false, true })
        {
            var sig = new List<Type> { V, typeof(Proc) };
            if (simple || most > 0)
                for (int i = 0; i < np + most; i++) // one of them is 0
                    sig.Add(V);
            else
                sig.Add(typeof(Value[]));
            // Named after the Ruby method, for debuggers and .NET stack traces; the override is declared explicitly.
            var slot = (asy ? "ACall" : "Raw") + (simple || most > 0 ? (np + most).ToString() : "N");
            var mb = t.DefineMethod(
                label + (asy ? FrameInfo.AsyncSuffix : ""),
                MethodAttributes.Public
                    | MethodAttributes.Virtual
                    | MethodAttributes.HideBySig
                    | MethodAttributes.NewSlot
                    | MethodAttributes.Final,
                asy ? typeof(Task<Value>) : V,
                sig.ToArray()
            );
            t.DefineMethodOverride(mb, bt.GetMethod(slot));
            if (Doc != null)
            {
                mb.DefineParameter(1, ParameterAttributes.None, "self");
                mb.DefineParameter(2, ParameterAttributes.None, "block");
            }
            // An inlined body has no stack frame, so hot code would report wrong lines. Devirtualisation is what matters for
            // speed, and it survives NoInlining.
            mb.SetImplementationFlags(
                MethodImplAttributes.IL
                    | MethodImplAttributes.NoInlining
                    | (asy ? MethodImplAttributes.Async : 0)
            );
            var g = mb.GetILGenerator();
            // Of a method that is much too large .NET makes slow code, needs seconds and gigabytes for it, and at some size it fails. So the body is
            // divided. The async one far sooner: at each call it keeps all that the JIT has not found out to be unused, and in a large method
            // that is everything. If dividing does not help there, it only calls the other body, and Fiber.yield raises a FiberError in that.
            // A debugger and TracePoint want the variables and lines in one method.
            var ordinary = pieces;
            pieces = null;
            if (asy ? large != null : !ForDebugger && !Probes && Pieces.Measures(body))
            {
                Pieces Measured(bool keepsLoops)
                {
                    var all = new Pieces(t, label, body, asy, ordinary, keepsLoops);
                    var measured = new BodyWriter(null);
                    all.Begin(node, measured);
                    new Fn(this, measured, asy, s, ef, all).Body(ps, names, simple, body);
                    all.End(measured);
                    return all;
                }
                pieces = Measured(true);
                if (pieces.HasHugeLoop && pieces.Size > Pieces.MostWithLoop)
                    pieces = Measured(false);
                if (pieces.HasHugeLoop || !pieces.Divide())
                    pieces = null;
                if (pieces == null && asy)
                {
                    for (int i = 0; i <= sig.Count; i++)
                        g.Emit(Ldarg, (short)i);
                    g.Emit(Call, large);
                    g.Emit(Dup);
                    g.Emit(Call, R("ThrowFailed")); // the ordinary body returns an error, the async one throws it
                    g.Emit(Ret);
                    (tables[1], starts[1], nodes[1]) = ([], [], []);
                    break;
                }
            }
            var fn = new Fn(this, new(g), asy, s, ef, pieces);
            tables[asy ? 1 : 0] = fn.Lines;
            nodes[asy ? 1 : 0] = fn.Nodes;
            fn.StartNodes(node);
            fn.Body(ps, names, simple, body);
            if (g.ILOffset > Pieces.Limit || pieces != null)
                large = mb;
            starts[asy ? 1 : 0] = fn.BlockStarts;
            if (!asy)
                blocks = fn.InlineBlocks;
            else if (!blocks.Select(Place).SequenceEqual(fn.InlineBlocks.Select(Place)))
            {
                // the async body has others, since it makes all objects ("Objects that are not made" in docs/architecture.md): they come after those of the ordinary one
                int first = blocks.Count;
                blocks.AddRange(fn.InlineBlocks.Select(b => b.Outer < 0 ? b : b with { Outer = b.Outer + first }));
                starts[1] = [.. fn.BlockStarts.Select(x => (x.Offset, x.Block < 0 ? -1 : x.Block + first))];
            }

            static InlineBlock Place(InlineBlock b) => b with { SiteType = "", SiteField = "" };
            if (pieces != null)
            {
                foreach (var (index, lines) in pieces.Lines)
                    tables[asy ? 1 : 0].AddRange(lines.Select(x => (FrameInfo.OffsetIn(index, x.Offset), x.Line)));
                foreach (var (index, there) in pieces.Nodes)
                    nodes[asy ? 1 : 0].AddRange(there.Select(x => (FrameInfo.OffsetIn(index, x.Offset), x.Node)));
            }
        }
        if (ef != null && File != FrameInfo.Prelude && CellHome(s) is { HasCell: true } home && home != s)
        {
            var mb = t.DefineMethod(
                nameof(Proc.Cell),
                MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Final,
                V,
                []
            );
            t.DefineMethodOverride(mb, Method(typeof(Proc), nameof(Proc.Cell)));
            new Fn(this, new(mb.GetILGenerator()), false, s, ef).ReturnCell(home);
        }
        if (node is DefNode { parameters: ParametersNode named } && TakesNames(named))
        {
            var mb = t.DefineMethod(
                "get_" + nameof(Code.TakesNames),
                MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Final,
                typeof(bool),
                []
            );
            t.DefineMethodOverride(mb, Method(typeof(Code), "get_" + nameof(Code.TakesNames)));
            var g = mb.GetILGenerator();
            g.Emit(Ldc_I4_1);
            g.Emit(Ret);
        }
        var info = (
            FrameLabel(s),
            File == FrameInfo.Prelude
                ? FrameInfo.Encode( // for source_location, and for the loops
                    node is DefNode ? [(0, node.Line)] : [],
                    [],
                    [.. blocks.Select(b => b with { Line = 0, Label = "", File = null, Node = 0 })],
                    starts[0],
                    starts[1]
                )
                : FrameInfo.Encode(tables[0], tables[1], blocks, starts[0], starts[1], nodes[0], nodes[1])
        );
        // that of the body of a class is only for TracePoint
        var signature = File == FrameInfo.Prelude ? null : node switch
        {
            DefNode def => new Signature(File, def.Line, WordsOf(def), def.LastLine) { Covered = Counts?.MethodOf(def) },
            BlockNode block => new Signature(File, block.Line, WithOuter(ParametersOf(prms), s), block.LastLine) { Covered = Counts?.MethodOf(block) },
            LambdaNode lambda => new Signature(File, lambda.OpenLine != 0 ? lambda.OpenLine : lambda.Line, WithOuter(ParametersOf(prms), s), lambda.LastLine) { Covered = Counts?.MethodOf(lambda) },
            ClassNode or ModuleNode or SingletonClassNode => new Signature(File, node.Line, "", LastLineOf(node)),
            _ => null,
        };
        if (Probes && node is ForNode loop)
            signature = new(File, loop.Line, "o", loop.LastLine);
        if (Probes && signature != null)
            signature = signature with { Events = EventsIn(node, EventLines) };
        if (save != null)
        {
            t.SetCustomAttribute(
                new CustomAttributeBuilder(
                    library
                        ? typeof(LibraryFrameAttribute).GetConstructors()[0]
                        : Constructor(typeof(RubyFrameAttribute), typeof(string), typeof(string), typeof(byte[])),
                    [File, NameText.Stored(info.Item1), info.Item2]
                )
            );
            if (signature != null)
            {
                var parameters = NameText.Stored(signature.Parameters);
                t.SetCustomAttribute(
                    signature.Events != null
                        ? new CustomAttributeBuilder(
                            Constructor(typeof(RubySignatureAttribute), typeof(int), typeof(string), typeof(int), typeof(string)),
                            [signature.Line, parameters, signature.LastLine, signature.Events]
                        )
                    : signature.LastLine == signature.Line
                        ? new CustomAttributeBuilder(
                            Constructor(typeof(RubySignatureAttribute), typeof(int), typeof(string)),
                            [signature.Line, parameters]
                        )
                        : new CustomAttributeBuilder(
                            Constructor(typeof(RubySignatureAttribute), typeof(int), typeof(string), typeof(int)),
                            [signature.Line, parameters, signature.LastLine]
                        )
                );
            }
        }
        else
            frames[t] = new FrameInfo(File, info.Item1, info.Item2)
            {
                InEval = B != null,
                EvaluatedIn = B == null ? null : Backtrace.ProgramOf(B.Home),
                EvaluatedBy = node is ProgramNode ? via : null,
                VariablesAt = variablesAt,
                Evaluated = Evaluated,
                Signature = signature,
            };
        return r;
    }

    /// <summary>
    /// In bytes of IL. A `case` with 65 branches that each make four objects is that large. The first call of such a method in a Fiber
    /// took more than 10 s and 600 MB with an async body in one piece.
    /// </summary>
    internal const int LargeMethod = 20_000;

    /// <summary>The parameters of a method, and whether it uses a block.</summary>
    internal static string WordsOf(DefNode method)
    {
        var words = ParametersOf(method.parameters);
        if (UsesBlock(method))
            return words;
        var no = method.NamesakeUsesBlock ? Signature.NoBlockHere : Signature.NoBlock;
        return words == "" ? no : words + " " + no;
    }

    internal static bool UsesBlock(DefNode method)
    {
        static bool Uses(Node n)
        {
            if (n is null or DefNode or ClassNode or ModuleNode or SingletonClassNode)
                return false;
            bool uses = n is YieldNode or BlockParameterNode or ForwardingParameterNode or ForwardingArgumentsNode
                or SuperNode { block: null } or ForwardingSuperNode { block: null };
            n.Kids(k => uses |= Uses(k));
            return uses;
        }
        return Uses(method.parameters) || Uses(method.body);
    }

    /// <summary>The lines in the code that have events, for TracePoint#enable with a target, and a letter for each kind of the others.</summary>
    internal static string EventsIn(Node code, IReadOnlyDictionary<Node, int> lines)
    {
        var found = new SortedSet<int>();
        bool blocks = code is BlockNode or LambdaNode or ForNode,
            rescues = false;
        void Search(Node n)
        {
            if (lines.TryGetValue(n, out int line))
                found.Add(line);
            blocks |= n is BlockNode or LambdaNode or ForNode;
            rescues |= n is RescueNode or RescueModifierNode;
            n.Kids(Search);
        }
        code.Kids(Search);
        return string.Join(' ', found) + (blocks ? " b" : "") + (rescues ? " r" : "");
    }

    static int LastLineOf(Node body) =>
        body switch
        {
            ClassNode c => c.LastLine,
            ModuleNode m => m.LastLine,
            SingletonClassNode c => c.LastLine,
            _ => 0,
        };

    /// <summary>The parameters as Signature encodes them.</summary>
    internal static string ParametersOf(Node prms)
    {
        if (prms is NumberedParametersNode numbered)
            return string.Join(' ', Enumerable.Range(1, numbered.maximum).Select(i => "r_" + i));
        if (prms is ItParametersNode)
            return "r";
        if ((prms as ParametersNode ?? (prms as BlockParametersNode)?.parameters) is not ParametersNode ps)
            return "";
        static string Required(Node p) => p is RequiredParameterNode r ? "r" + r.name : "r"; // or (a, b)
        return string.Join(
            ' ',
            [
                .. ps.requireds.Select(Required),
                .. ps.optionals.Select(p => "o" + ((OptionalParameterNode)p).name),
                .. ps.rest is RestParameterNode rest ? ["s" + (rest.name ?? "*")] : Array.Empty<string>(),
                .. ps.posts.Select(Required),
                .. ps.keywords.OfType<RequiredKeywordParameterNode>().Select(k => "k" + k.name),
                .. ps.keywords.OfType<OptionalKeywordParameterNode>().Select(k => "K" + k.name),
                .. ps.keyword_rest switch
                {
                    KeywordRestParameterNode k => ["S" + (k.name ?? "**")],
                    NoKeywordsParameterNode => ["n"],
                    ForwardingParameterNode => ["s*", "S**", "b&"],
                    _ => Array.Empty<string>(),
                },
                .. ps.block is BlockParameterNode b ? ["b" + (b.name ?? "&")] : Array.Empty<string>(),
            ]
        );
    }

    /// <summary>What a block, a lambda, a for loop or END { } consists of.</summary>
    internal static (Node Parameters, Node Body) PartsOf(Node block) =>
        block switch
        {
            BlockNode x => (x.parameters, x.body),
            LambdaNode x => (x.parameters, x.body),
            ForNode x => (null, x.statements),
            _ => (null, ((PostExecutionNode)block).statements),
        };

    /// <param name="late">Give it a method that makes more of its kind, see LateBlock.</param>
    internal (TypeBuilder, ConstructorBuilder, FieldBuilder) BlockClass(Node block, bool late = false)
    {
        var (parameters, body) = PartsOf(block);
        var made = Class(block, "block", parameters, body);
        if (late)
        {
            var (t, constructor, env) = made;
            var another = t.DefineMethod(
                nameof(Proc.AnotherIn),
                MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Final,
                typeof(Proc),
                [typeof(Env)]
            );
            t.DefineMethodOverride(another, Method(typeof(Proc), nameof(Proc.AnotherIn)));
            var g = another.GetILGenerator();
            g.Emit(Newobj, constructor);
            if (env != null)
            {
                g.Emit(Dup);
                g.Emit(Ldarg_1);
                g.Emit(Castclass, env.FieldType);
                g.Emit(Stfld, env);
            }
            g.Emit(Ret);
        }
        return made;
    }

    internal static int ArityOf(Node prms)
    {
        var ps =
            prms as ParametersNode ?? (prms as BlockParametersNode)?.parameters as ParametersNode;
        if (ps == null)
            return prms is NumberedParametersNode n ? n.maximum
                : prms is ItParametersNode ? 1
                : 0;
        int r = ps.requireds.Length + ps.posts.Length;
        bool rk = ps.keywords.Any(k => k is RequiredKeywordParameterNode);
        return ps.optionals.Length > 0
            || ps.rest != null && ps.rest is not ImplicitRestNode
            || ps.keyword_rest is ForwardingParameterNode
                ? -r - 1 - (rk ? 1 : 0)
            : rk ? r + 1
            : r;
    }

    internal static string NameOf(Node keyword) => keyword is OptionalKeywordParameterNode o ? o.name : ((RequiredKeywordParameterNode)keyword).name;

    /// <summary>Whether a method with these parameters reads its keywords with KwGet, and so takes a KwNames.</summary>
    internal static bool TakesNames(ParametersNode p) =>
        (p.keywords.Length > 0 || p.keyword_rest is KeywordRestParameterNode or ForwardingParameterNode)
        && !p.keywords.Any(k => IsRepeated(p, k, NameOf(k)));

    /// <summary>In place of the names of a call: it has `...`, and only running it tells whether there are names.</summary>
    internal static readonly string[] NamesForwarded = [];

    /// <summary>
    /// The names in f(x, a: 1, b: 2) if they can go to the method without a Hash: no *, ** or ..., and only plain names, each once.
    /// </summary>
    internal static string[] NamesOf(Node[] arguments)
    {
        if (arguments is [.., ForwardingArgumentsNode])
            return NamesForwarded;
        if (arguments.Length > 100) // too many for Pieces to leave them in one
            return null;
        if (arguments is not [.. var others, KeywordHashNode { elements: { Length: > 0 and <= KwNames.Most } pairs }] || others.Any(x => x is SplatNode or ForwardingArgumentsNode))
            return null;
        var names = new string[pairs.Length];
        for (int i = 0; i < names.Length; i++)
        {
            if (pairs[i] is not AssocNode { key: SymbolNode { unescaped: { Length: > 0 } name } } || !name.All(b => char.IsAsciiLetterOrDigit((char)b) || b == '_'))
                return null;
            names[i] = System.Text.Encoding.ASCII.GetString(name);
        }
        return names.Distinct().Count() == names.Length ? names : null;
    }

    /// <summary>See Code.MaxArgs; -1 also when ArityOf says it all.</summary>
    internal static int MaxArgsOf(Node prms) =>
        (prms as ParametersNode ?? (prms as BlockParametersNode)?.parameters) is not ParametersNode ps
            ? -1
        : ps.keywords.Any(k => k is RequiredKeywordParameterNode) ? -2
        : ps.rest == null && ps.optionals.Length > 0
            ? ps.requireds.Length + ps.optionals.Length + ps.posts.Length
        : ps.rest == null && (ps.keywords.Length > 0 || ps.keyword_rest is KeywordRestParameterNode) ? -3
        : -1;
}

/// <summary>A value that has to be shareable, see RT.Shareable. Not a node of Prism.</summary>
sealed class ShareableNode : Node
{
    public Node Value;
    public string Name;
    public int How;

    public override void Kids(Action<Node> f) => f(Value);
}

/// <summary>A value that has been computed. Not a node of Prism.</summary>
sealed class HeldNode : Node
{
    public LocalBuilder Value;

    public override void Kids(Action<Node> f) { }
}

sealed partial class Fn
{
    readonly Compiler C;
    readonly BodyWriter g;
    readonly bool A;
    readonly Scope root; // of the method or block that this is the code of
    Scope s; // the same, or a block in it that has become a loop
    readonly FieldBuilder ef;
    LocalBuilder ret;
    Label retL;
    readonly record struct Local(Scope Scope, string Name);

    readonly Dictionary<Local, LocalBuilder> loc = new();
    readonly Stack<LocalBuilder> free = new();
    static readonly Type V = typeof(Value);

    sealed class Ctx
    {
        public bool Loop,
            Ens,
            Rty,
            OfBranches; // around the call of a piece with some branches, see Fn.Branches
        public Label Brk,
            Nxt,
            Redo,
            Entry;
        public LocalBuilder Val, // where the value of a block goes that is part of this method
            Res,
            Pend,
            Caught, // of an ensure or rescue: gets the error before it goes to Entry
            Outer; // $! to restore when leaving, in the code that handles an error
        public Label? Arrive; // where a returned error comes to Entry from
        public int? Depth; // how much of cx is still there after a break, if not all around this
        public List<(int, Label, LocalBuilder)> J = new();
    }

    readonly List<Ctx> cx = new();
    Label failL; // the end of the method, for an error: it is not checked like a result
    Label? leaveL; // where a returned error leaves the method from
    LocalBuilder failedAt; // the place in the IL of the call that returned it
    Label redoL; // start of the body, after the parameters
    int redoAt = -1;
    static readonly ConstructorInfo VL = Compiler.Constructor(V, typeof(long)),
        VO = Compiler.Constructor(V, typeof(RBasic)),
        VD = Compiler.Constructor(V, typeof(double));
    static readonly MethodInfo Aw = typeof(AsyncHelpers)
        .GetMethods()
        .First(m =>
            m.Name == "Await"
            && m.IsGenericMethod
            && m.GetParameters()[0].ParameterType.Name == "Task`1"
        )
        .MakeGenericMethod(V);

    public Fn(Compiler c, BodyWriter writer, bool a, Scope sc, FieldBuilder e, Pieces divided = null)
    {
        C = c;
        ownFile = c.File;
        g = writer;
        pieces = divided;
        A = a;
        s = root = sc;
        ef = e;
        here[sc] = own = new Here { Lazy = divided == null && c.Plan.HasLazyEnv(sc) }; // the pieces need the same one
    }

    public readonly List<(int Offset, int Line)> Lines = new();
    public List<(int Offset, int Node)> Nodes => g.Nodes;

    /// <summary>The first node is that of the method or block itself, which FrameInfo.Node gives.</summary>
    public void StartNodes(Node n) => g.Nodes.Add((0, g.Node = n.Id));

    int line;

    /// <summary>
    /// Everything emitted from here on belongs to this line. The nop gives the line an offset of its own; <see cref="BodyWriter"/>
    /// makes sure that the JIT maps the calls back to it.
    /// </summary>
    void Mark(int at, Node n = null)
    {
        if (at == 0 || at == line)
            return;
        line = at;
        Lines.Add((g.ILOffset, at));
        // a PDB can hold no larger lines or columns
        if (C.Doc is { } doc && at < 0xfeefee)
        {
            if (FileHere is { } other)
                doc = C.DocumentOf(other);
            // the compiler's own nodes have no columns
            if (at == (n?.Line ?? 0) && n.EndCol is > 0 and < 0x10000)
                g.MarkSequencePoint(doc, at, n.Col, at, n.EndCol);
            // the place of a call in an expression over several lines: right for stack traces, an extra stop for a debugger
            else if (!C.ForStepping)
                g.MarkSequencePoint(doc, at, 1, at, 2);
        }
        g.Emit(Nop);
    }

    // ---- small helpers
    LocalBuilder T() => free.Count > 0 ? free.Pop() : g.DeclareLocal(V);

    void Fr(params LocalBuilder[] l)
    {
        foreach (var x in l)
            free.Push(x);
    }

    LocalBuilder ET(Node n)
    {
        E(n);
        var t = T();
        g.Emit(Stloc, t);
        return t;
    }

    void L(LocalBuilder l) => g.Emit(Ldloc, l);

    void St(LocalBuilder l) => g.Emit(Stloc, l);

    void R(string n) => g.Emit(Call, Compiler.R(n));

    /// <summary>In a Fiber: runs the file of an autoload before something finds the constant, so that the file can suspend the Fiber.</summary>
    void LoadConst(string waits, Action waitsArgs, string load, Action loadArgs)
    {
        if (!A || C.InPrelude)
            return;
        var ready = g.DefineLabel();
        waitsArgs();
        R(waits);
        g.Emit(Brfalse, ready);
        loadArgs();
        R(load);
        g.Emit(Call, Aw);
        g.Emit(Pop);
        g.MarkLabel(ready);
    }

    void Nl() => R("get_Nil");

    void Placed(string place)
    {
        if (place == null)
            return;
        Str(place);
        R("Placed");
    }

    void I(int i) => g.Emit(Ldc_I4, i);

    void Self()
    {
        if (callee?.Temporary is { } object_)
            Load(object_);
        else if (callee != null)
            L(callee.Self);
        else
            g.Emit(Ldarg_1);
    }

    void Home()
    {
        if (callee is { Home: null })
        {
            g.Emit(Ldsfld, callee.Site);
            I(callee.Method);
            R("CodeOf");
            return;
        }
        if (callee != null)
        {
            L(callee.Home);
            return;
        }
        g.Emit(Ldarg_0);
        if (root.Block)
            R("BlockHome");
    }

    void Refs()
    {
        Home();
        g.Emit(Call, Compiler.Method(typeof(Code), "get_Refs"));
    }

    /// <summary>Calls a method of RT, or its variant that also takes the active refinements.</summary>
    void RIn(string n)
    {
        if (!s.Refined)
        {
            R(n);
            return;
        }
        Refs();
        R(n + "In");
    }

    /// <summary>Whether an operator can be computed inline. IfRefined has to come before it.</summary>
    void Fits(string n) => R(s.Refined ? n + "In" : n);

    /// <summary>Jumps if a refinement could have changed what an operator does.</summary>
    void IfRefined(Label slow)
    {
        if (!s.Refined)
            return;
        var fast = g.DefineLabel();
        g.Emit(Call, Compiler.Method(typeof(Refinements), "NoOperators"));
        g.Emit(Brtrue, fast);
        Refs();
        g.Emit(Call, Compiler.Method(typeof(Refinements), "PlainOperators"));
        g.Emit(Brfalse, slow);
        g.MarkLabel(fast);
    }

    void Blk()
    {
        if (callee != null)
        {
            MakeBlock();
            return;
        }
        if (root.Block)
        {
            g.Emit(Ldarg_0);
            R("BlockOuter");
        }
        else
            g.Emit(Ldarg_2);
    }

    /// <summary>What `block_given?` answers.</summary>
    void HasBlock()
    {
        Blk();
        g.Emit(Ldnull);
        g.Emit(Cgt_Un);
        R("Bool");
    }

    void K(object o) => g.Emit(Ldsfld, Measures ? null : C.Const(o));

    /// <summary>K for an object that several places share. The field is null while only the size is measured.</summary>
    void KeptIn(FieldBuilder field) => g.Emit(Ldsfld, field);

    void Str(string x) => g.Emit(Ldstr, x);

    void Inv(Type t, int n)
    {
        g.Emit(Callvirt, Compiler.Method(t, (A ? "ACall" : "Raw") + (n < 0 ? "N" : n.ToString())));
        if (A)
            g.Emit(Call, Aw);
        else
            CheckFailed();
        if (keeps == null || t != typeof(Code))
            return;
        var end = g.DefineLabel();
        L(keeps);
        keeps = null;
        g.Emit(Brfalse, end);
        KeepMatch();
        g.MarkLabel(end);
    }

    void Sym(string n)
    {
        K(RSymbol.Get(n));
        g.Emit(Newobj, VO);
    }

    static bool IsConstV(Node n) =>
        n
            is NilNode
                or TrueNode
                or FalseNode
                or IntegerNode
                or SelfNode
                or LocalVariableReadNode
                or SymbolNode;

    // ---- RBS types
    MethodTypes Types => (s.N as DefNode)?.Types;

    /// <param name="of">What messages call the parameter.</param>
    /// <param name="each">It is a * or **, and the type that of each argument.</param>
    void Check(Node parameter, string of, LocalBuilder v, bool each = false)
    {
        if (Types?.Of(parameter) is { } type)
            Check(type, of, v, each);
    }

    void Check(string type, string of, LocalBuilder v, bool each = false)
    {
        var fits = g.DefineLabel();
        if (!each)
            CheckHere(type, v, fits);
        L(v);
        K(new TypeSite(of, type));
        Home();
        Self();
        R(each ? "CheckTypes" : "CheckType");
        g.MarkLabel(fits);
    }

    /// <summary>What can be seen from the value alone, so that no site has to be loaded.</summary>
    void CheckHere(string type, LocalBuilder v, Label fits)
    {
        var tests = type.Split('\n')[1..];
        void Holds(string method)
        {
            L(v);
            R(method);
            g.Emit(Brtrue, fits);
        }
        if (tests.Contains("CInteger") || tests.Contains("C::Integer"))
            Holds("HoldsInteger");
        if (tests.Contains("CFloat") || tests.Contains("C::Float"))
            Holds("HoldsFloat");
    }

    void CheckReturned(LocalBuilder v)
    {
        if (Types is not { Returns: { } returns })
            return;
        Mark(((DefNode)s.N).Line, s.N as Node);
        Check(returns, "", v);
    }

    void LoadEnv(Scope t)
    {
        if (here.TryGetValue(t, out var h))
        {
            if (h.Lazy)
                NeedEnv(t, h);
            L(h.Env);
            return;
        }
        var c = root.NextEnv();
        g.Emit(Ldarg_0);
        g.Emit(Ldfld, ef);
        while (c != t)
        {
            int steps = 0;
            for (; c != t && c.EnvP.DeclaringType == typeof(EvalEnv); steps++)
                c = c.NextEnv();
            if (steps > 0)
            {
                I(steps);
                g.Emit(Call, typeof(EvalEnv).GetMethod("Climb"));
                g.Emit(Castclass, c.Env);
                continue;
            }
            var link = c.EnvP;
            g.Emit(Ldfld, link);
            c = c.NextEnv();
        }
    }

    Scope At(uint d) => Compiler.VariablesAt(s, d);

    /// <summary>Whether a variable that closures share may still be a local of this method: until the first of them is made.</summary>
    bool IsLazy(Scope q, out Here h) => here.TryGetValue(q, out h) && h.Lazy;

    void LdL(string n, uint d)
    {
        if (TypedVariable(n, d) is { } plain)
        {
            L(typed.Locals[plain].Value);
            Wrap(plain.Type);
            return;
        }
        LdL(n, At(d));
    }

    void LdL(string n, Scope q)
    {
        if (TemporaryOf(n, q) is { } object_)
            Load(object_);
        else if (q.F.TryGetValue(n, out var f))
        {
            if (IsLazy(q, out var h))
            {
                var inEnv = g.DefineLabel();
                var end = g.DefineLabel();
                var v = T();
                L(h.Env);
                g.Emit(Brtrue, inEnv);
                L(Decl(n, q));
                St(v);
                g.Emit(Br, end);
                g.MarkLabel(inEnv);
                L(h.Env);
                g.Emit(Ldflda, f);
                R("GetSlot");
                St(v);
                g.MarkLabel(end);
                L(v);
                Fr(v);
                return;
            }
            LoadEnv(q);
            g.Emit(Ldflda, f);
            R("GetSlot");
        }
        else if (pieces != null)
            LoadVariable(pieces.PlaceOf(q, n));
        else
            L(Loc(n, q));
    }

    LocalBuilder Loc(string n, Scope q) =>
        loc.TryGetValue(new(q, n), out var l) ? l : throw new Exception("local " + n);

    void StL(string n, uint d, LocalBuilder v)
    {
        if (TypedVariable(n, d) != null)
            throw new InvalidOperationException($"TypePlan has missed an assignment to {n}, line {line}");
        var q = At(d);
        if (TemporaryOf(n, q) is { } object_)
        {
            L(v);
            StoreObject(object_);
        }
        else if (q.F.TryGetValue(n, out var f))
        {
            var end = g.DefineLabel();
            if (IsLazy(q, out var h))
            {
                var inEnv = g.DefineLabel();
                L(h.Env);
                g.Emit(Brtrue, inEnv);
                L(v);
                St(Decl(n, q));
                g.Emit(Br, end);
                g.MarkLabel(inEnv);
                L(h.Env);
            }
            else
                LoadEnv(q);
            g.Emit(Ldflda, f);
            L(v);
            R("SetSlot");
            g.MarkLabel(end);
        }
        else if (pieces != null)
            StoreVariable(pieces.PlaceOf(q, n), v);
        else
        {
            L(v);
            St(Decl(n, q));
        }
    }

    LocalBuilder Decl(string n, Scope q)
    {
        if (loc.TryGetValue(new(q, n), out var l))
            return l;
        l = loc[new(q, n)] = g.DeclareLocal(V);
        if (C.Doc != null && !Measures && n != Compiler.Cell && !(n[0] == '*' && n.Length > 1 && char.IsDigit(n[1])))
            l.SetLocalSymInfo(n);
        return l;
    }

    /// <param name="error">What $! becomes at the target, for one inside of the code that handles an error.</param>
    void JumpOut(int depth, Label t, LocalBuilder error = null)
    {
        KeepInPlace(); // their ends are not on the way
        LocalBuilder outer = null;
        for (int i = cx.Count - 1; i >= Math.Max(depth, around); i--)
        {
            outer = cx[i].Outer ?? outer;
            if (cx[i].Ens)
            {
                if (outer != null)
                    RestoreError(outer);
                cx[i].J.Add((depth, t, error));
                I(cx[i].J.Count);
                St(cx[i].Pend);
                g.Emit(Leave, cx[i].Entry);
                return;
            }
        }
        if (exits != null && depth <= around)
        {
            if (outer != null)
                RestoreError(outer);
            LeavePiece(depth, t, error);
            return;
        }
        if ((error ?? outer) is { } last)
            RestoreError(last);
        g.Emit(Leave, t);
    }

    /// <summary>Remembers $!, which has its old value again once an error is handled.</summary>
    LocalBuilder SaveError()
    {
        var outer = T();
        R("SaveError");
        St(outer);
        return outer;
    }

    void RestoreError(LocalBuilder outer)
    {
        L(outer);
        R("RestoreError");
    }

    // ---- function prologue
    bool checksCalls; // the depth of the stack is checked before each call, not at the start of the body

    /// <summary>
    /// Whether nothing in the code calls a method, except operators, and those are built in for most operands. Then the check of the stack
    /// at the start would be a large part of the time, and is needed only where an operator turns out to be a method. Loops are
    /// left out, as they could check many times. All that is allowed here must do its calls through Look.
    /// </summary>
    static bool OnlyBasics(Node n)
    {
        switch (n)
        {
            case null:
                return true;
            case CallNode { receiver: not null, block: null, arguments: ArgumentsNode { arguments: var args } } c
                when (c.Flags & CallNodeFlags.SAFE_NAVIGATION) == 0
                    && (args.Length == 1 && (c.name == "[]" || Cmp.ContainsKey(c.name) || Ari.ContainsKey(c.name))
                        || args.Length == 2 && c.name == "[]=" && (c.Flags & CallNodeFlags.ATTRIBUTE_WRITE) != 0):
            case StatementsNode or ParenthesesNode or ArgumentsNode or ElseNode:
            case NilNode or TrueNode or FalseNode or SelfNode or IntegerNode or FloatNode or SymbolNode or StringNode or ArrayNode:
            case LocalVariableReadNode or LocalVariableWriteNode or LocalVariableOperatorWriteNode or ItLocalVariableReadNode:
            case InstanceVariableReadNode or InstanceVariableWriteNode or InstanceVariableOperatorWriteNode:
            case IfNode or UnlessNode or AndNode or OrNode:
                bool only = true;
                n.Kids(k => only = only && OnlyBasics(k));
                return only;
            default:
                return false;
        }
    }

    public void Body(ParametersNode ps, string[] names, bool simple, Node body)
    {
        ret = g.DeclareLocal(V);
        retL = g.DefineLabel();
        failL = g.DefineLabel();
        var locals = LocalsOf(s);
        Mark((s.N as Node)?.Line ?? 0, s.N as Node);
        if (s.N is ProgramNode { WantsTraces: true })
            R("NeedTraces");
        // Blocks and files too: they can recurse without any def in between
        checksCalls = simple && OnlyBasics(body);
        if (!checksCalls)
            CheckStack(
                body is BeginNode { rescue_clause: not null } or BeginNode { ensure_clause: not null }
                    // A program has many of them, and each runs once, so the time for .NET to compile the way out counts: a branch makes it add counters, too
                    || s.N is ClassNode or ModuleNode or SingletonClassNode
            );
        if (s.Env != null)
        {
            own.Env = g.DeclareLocal(s.Env);
            if (C.Doc != null && !Measures)
                own.Env.SetLocalSymInfo("captured"); // locals shared with blocks
            if (own.Lazy)
                g.Emit(Ldnull);
            else
                NewEnv(s);
            St(own.Env);
        }
        if (pieces != null)
        {
            shared = g.DeclareLocal(typeof(Value[]));
            I(pieces.Places);
            g.Emit(Newarr, V);
            St(shared);
            L(shared);
            Nl();
            g.Emit(Call, fill);
            SetExit(0);
        }
        foreach (var l in locals.Concat(names).Concat(s.F.Keys.Where(k => k.StartsWith("*flip"))).Distinct())
        {
            if (s.F.ContainsKey(l) && !own.Lazy)
                continue; // a new Slot is nil
            if (pieces != null)
            {
                pieces.PlaceOf(s, l);
                continue;
            }
            if (simple && names.Contains(l))
            {
                Decl(l, s);
                continue;
            }
            Nl();
            var t = T();
            St(t);
            StL(l, 0, t);
            Fr(t);
        }
        if (s.HasCell)
        {
            if (Compiler.SharedCell(s) is { } shared)
                LdL(Compiler.Cell, shared);
            else
            {
                bool ofCaller = Compiler.IsForCaller(s.N as Node);
                I(ofCaller ? 1 : 0);
                g.Emit(ofCaller ? Ldarg_2 : Ldnull);
                R("NewCell");
            }
            var t = T();
            St(t);
            StL(Compiler.Cell, 0, t);
            Fr(t);
        }
        if (C.IsKept(s))
        {
            g.Emit(Ldnull); // the code may run again for another one
            L(own.Env);
            K(s);
            g.Emit(Call, typeof(RT).GetMethod("Extend"));
        }
        if (s.N is BlockNode { FirstCall: { } firstCall })
        {
            g.Emit(Ldarg_0);
            I(firstCall);
            R("IsRecorded");
            St(isRecorded = g.DeclareLocal(typeof(bool)));
        }
        BeginTrace();
        // a default value can contain a block that returns, too
        void Run()
        {
            if (simple && s.N is ForNode one)
            {
                var t = T();
                g.Emit(Ldarg_3);
                St(t);
                Assign(one.index, t);
                Fr(t);
            }
            else if (simple)
                for (int i = 0; i < names.Length; i++)
                {
                    var t = T();
                    g.Emit(Ldarg, i + 3);
                    St(t);
                    if (ps != null)
                        Check(ps.requireds[i], names[i], t);
                    StL(names[i], 0, t);
                    Fr(t);
                }
            else if (s.N is ForNode loop)
            {
                g.Emit(Ldarg_3);
                I(loop.index is MultiTargetNode or SplatNode ? 1 : 0);
                R("ForItem");
                var t = T();
                St(t);
                if (loop.index is SplatNode)
                {
                    L(t);
                    R("Masgn");
                    g.Emit(Newobj, VO);
                    St(t);
                }
                Assign(loop.index, t);
                Fr(t);
            }
            else
                Params(ps);
            if (ps?.block is BlockParameterNode { name: { } bn } && !Compiler.IsRepeated(ps, ps.block, bn))
            {
                g.Emit(Ldarg_2);
                R("ProcVal");
                var t = T();
                St(t);
                Check(ps.block, "&" + bn, t);
                StL(bn, 0, t);
                Fr(t);
            }
            CountCall();
            TraceStart(body);
            redoL = g.DefineLabel();
            redoAt = cx.Count;
            g.MarkLabel(redoL);
            E(body);
            St(ret);
        }
        if (s.Tag)
        {
            var ok = g.DefineLabel();
            var outer = retL;
            retL = ok;
            JumpTarget(() => L(own.Env), own.Lazy ? "KillEnv" : "KillE", ret, ok, Run);
            retL = outer;
            var dn = g.DefineLabel();
            L(ret);
            R("IsUnw");
            g.Emit(Brfalse, dn);
            L(ret);
            L(own.Env);
            R("UnwFor");
            g.Emit(Brfalse, dn);
            L(ret);
            R("UnwVal");
            St(ret);
            NoteReturn();
            g.MarkLabel(dn);
        }
        else
            Run();
        g.MarkLabel(retL);
        CheckReturned(ret);
        g.MarkLabel(failL);
        EndTrace();
        KeepUntilTheEnd();
        L(ret);
        g.Emit(Ret);
        LeaveWithError();
    }

    /// <summary>After the end: where an error goes that a call returned and nothing here takes.</summary>
    void LeaveWithError()
    {
        if (leaveL is not { } from)
            return;
        g.MarkLabel(from);
        g.Emit(Ldarg_0);
        L(failedAt);
        R("Leave");
        St(ret);
        g.Emit(Br, failL);
    }

    /// <summary>
    /// Emits code that an Unwind to <paramref name="tag"/> can end, with its value as the result. A filter picks that one, so
    /// all others pass without being caught and thrown again: a deep stack would make that slow. However the code ends, the
    /// tag is dead afterwards.
    /// </summary>
    void JumpTarget(Action tag, string kill, LocalBuilder result, Label end, Action code)
    {
        var outer = SaveError();
        cx.Add(new Ctx());
        g.BeginExceptionBlock();
        g.BeginExceptionBlock();
        code();
        g.Emit(Leave, end);
        g.BeginExceptFilterBlock();
        tag();
        R("UnwindsTo");
        g.BeginCatchBlock(null);
        R("Unwound");
        St(result);
        RestoreError(outer);
        g.Emit(Leave, end);
        g.EndExceptionBlock();
        g.BeginFinallyBlock();
        tag();
        R(kill);
        g.EndExceptionBlock();
        cx.RemoveAt(cx.Count - 1);
        Fr(outer);
        g.MarkLabel(end);
    }

    void Params(ParametersNode p)
    {
        int rq = p.requireds.Length,
            op = p.optionals.Length,
            po = p.posts.Length;
        bool fwd = p.keyword_rest is ForwardingParameterNode,
            rest = p.rest != null,
            comma = p.rest is ImplicitRestNode, // |a, |
            kw = p.keywords.Length > 0 || p.keyword_rest is KeywordRestParameterNode;
        bool apiece = Compiler.Defaults(s.N as Node) > 0; // not in an array, see MOpt
        var a = apiece ? null : g.DeclareLocal(typeof(Value[]));
        var kh = g.DeclareLocal(V);
        bool named = s.N is DefNode && Compiler.TakesNames(p);
        if (p.keyword_rest is NoKeywordsParameterNode)
        {
            g.Emit(Ldarg_3);
            R("NoKeywords");
        }
        var needed = p.keywords.OfType<RequiredKeywordParameterNode>().Select(k => k.name).ToArray();
        if (!apiece)
            g.Emit(Ldarg_3);
        if (apiece) { }
        else if (fwd)
        {
            var forwarded = T();
            I(rq);
            I(op);
            g.Emit(Ldloca, forwarded);
            R("BindForwarding");
            StL("*fwd", 0, forwarded);
            Fr(forwarded);
            Nl();
            St(kh);
            StL("**fwd", 0, kh); // only old DLLs keep the keywords there
        }
        else if (named)
        {
            I(rq);
            I(op);
            I(po);
            I(rest ? 1 : 0);
            Str(string.Join(',', needed));
            g.Emit(Ldloca, kh);
            R("BindNamed");
        }
        else
            BindAll();
        if (!apiece)
            St(a);
        void BindAll()
        {
        if (s.Block)
            g.Emit(Ldarg_0);
        else
            g.Emit(Ldnull);
        I(rq);
        I(op);
        I(po);
        if (comma)
        { // takes an array apart, but lets a lambda take no more arguments
            g.Emit(Ldarg_0);
            R("BlockIsLambda");
            I(0);
            g.Emit(Ceq);
        }
        else
            I(rest ? 1 : 0);
        if (needed.Length > 0)
            Str(string.Join(", ", needed));
        else
            I(kw ? 1 : 0);
        g.Emit(Ldloca, kh);
        R(needed.Length > 0 ? "BindNeeding" : "Bind");
        }
        var apart = new List<(Node Target, LocalBuilder Value)>(); // comes last, so default values see nil
        void El(Action ix, Node target)
        {
            if (apiece)
                ix();
            else
            {
                L(a);
                ix();
                g.Emit(Ldelem, V);
            }
            var t = T();
            St(t);
            Check(target, target is MultiTargetNode ? "(...)" : Compiler.ArgumentName(p, target), t);
            if (target is not MultiTargetNode || !s.Block) // a super in a method can ask for it
                StL(Compiler.ArgumentName(p, target), 0, t);
            if (target is MultiTargetNode)
                apart.Add((target, t));
            else
                Fr(t);
        }
        // Keywords that are missing or unknown are errors before any default value runs, so those that can do or see anything come later.
        var later = new List<(OptionalKeywordParameterNode Default, string Name, LocalBuilder Given)>();
        bool early = p.optionals.Any(o => !IsHarmless(((OptionalParameterNode)o).value)) && kw;
        if (early)
            Keywords();
        void Keywords()
        {
            foreach (var k in p.keywords.OrderBy(k => k is OptionalKeywordParameterNode))
            {
                var nm = k is OptionalKeywordParameterNode ok
                    ? ok.name
                    : ((RequiredKeywordParameterNode)k).name;
                var t = T();
                var have = g.DefineLabel();
                if (named)
                {
                    g.Emit(Ldarg_3);
                    g.Emit(Ldloca, kh);
                }
                else
                    L(kh);
                Str(nm);
                g.Emit(Ldloca, t);
                R(named ? "KwGet" : "KwTake");
                LocalBuilder given = null;
                if (k is OptionalKeywordParameterNode { value: var value } && !IsHarmless(value) && !Compiler.IsRepeated(p, k, nm))
                {
                    given = g.DeclareLocal(typeof(bool));
                    g.Emit(Dup);
                    g.Emit(Stloc, given);
                }
                if (Types?.Of(k) != null)
                {
                    var no = g.DefineLabel();
                    g.Emit(Brfalse, no);
                    Check(k, nm + ":", t);
                    g.Emit(Br, have);
                    g.MarkLabel(no);
                }
                else
                    g.Emit(Brtrue, have);
                if (given != null)
                {
                    later.Add(((OptionalKeywordParameterNode)k, nm, given));
                    Nl();
                    St(t);
                }
                else if (k is OptionalKeywordParameterNode o)
                {
                    E(o.value);
                    St(t);
                }
                else if (named)
                {
                    KeywordsOf();
                    Str(string.Join(',', p.keywords.SkipWhile(q => q != k).OfType<RequiredKeywordParameterNode>().Select(q => q.name)));
                    R("KwMissingIn");
                }
                else if (p.keywords.SkipWhile(q => q != k).OfType<RequiredKeywordParameterNode>().Skip(1).ToArray() is { Length: > 0 } more)
                { // name all that are missing
                    L(kh);
                    Str(nm + "," + string.Join(",", more.Select(q => q.name)));
                    R("KwMissingOf");
                }
                else
                {
                    Str(nm);
                    R("KwMissing");
                }
                g.MarkLabel(have);
                if (!Compiler.IsRepeated(p, k, nm))
                    StL(nm, 0, t);
                Fr(t);
            }
            void KeywordsOf()
            {
                g.Emit(Ldarg_3);
                L(kh);
            }
            var known = string.Join(',', p.keywords.Select(Compiler.NameOf));
            if (p.keyword_rest is KeywordRestParameterNode kr)
            {
                if (named)
                {
                    KeywordsOf();
                    Str(known);
                    R("KwRest");
                    St(kh);
                }
                Check(kr, "**" + kr.name, kh, each: true);
                StL(Compiler.ArgumentName(p, kr), 0, kh);
            }
            else if (named && !fwd)
            {
                KeywordsOf();
                Str(known);
                R("KwDone");
            }
            else if (kw)
            {
                L(kh);
                R("KwEnd");
            }
        }
        for (int i = 0; i < rq; i++)
        {
            int k = i;
            El(
                () =>
                {
                    if (apiece)
                        g.Emit(Ldarg, (short)(k + 3));
                    else
                        I(k);
                },
                p.requireds[i]
            );
        }
        for (int i = 0; i < op; i++)
        {
            var o = (OptionalParameterNode)p.optionals[i];
            var no = g.DefineLabel();
            var end = g.DefineLabel();
            int k = rq + i;
            if (apiece)
            {
                g.Emit(Ldarg, (short)(k + 3));
                R("IsAbsent");
                g.Emit(Brtrue, no);
                g.Emit(Ldarg, (short)(k + 3));
            }
            else
            {
                L(a);
                g.Emit(Ldlen);
                g.Emit(Conv_I4);
                I(rq + po + i);
                g.Emit(Ble, no);
                L(a);
                I(k);
                g.Emit(Ldelem, V);
            }
            var t = T();
            St(t);
            Check(o, o.name, t); // but not the default value
            var own = Compiler.ArgumentName(p, o);
            if (own != o.name)
            { // like CRuby, only the default value goes to the earlier parameter of that name
                StL(own, 0, t);
                g.Emit(Br, end);
                g.MarkLabel(no);
                Nl();
                St(t);
                StL(own, 0, t);
                E(o.value);
                St(t);
                StL(o.name, 0, t);
                g.MarkLabel(end);
                Fr(t);
                continue;
            }
            g.Emit(Br, end);
            g.MarkLabel(no);
            E(o.value);
            St(t);
            g.MarkLabel(end);
            StL(o.name, 0, t);
            Fr(t);
        }
        if (p.rest is RestParameterNode r)
        {
            L(a);
            I(rq + op);
            I(po);
            R("RestOf");
            var t = T();
            St(t);
            Check(r, "*" + r.name, t, each: true);
            StL(Compiler.ArgumentName(p, r), 0, t);
            Fr(t);
        }
        for (int i = 0; i < po; i++)
        {
            int k = po - i;
            El(
                () =>
                {
                    L(a);
                    g.Emit(Ldlen);
                    g.Emit(Conv_I4);
                    I(k);
                    g.Emit(Sub);
                },
                p.posts[i]
            );
        }
        if (!early)
            Keywords();
        foreach (var (default_, name, given) in later)
        {
            var have = g.DefineLabel();
            g.Emit(Ldloc, given);
            g.Emit(Brtrue, have);
            var t = T();
            E(default_.value);
            St(t);
            StL(name, 0, t);
            Fr(t);
            g.MarkLabel(have);
        }
        foreach (var (target, value) in apart)
        {
            Assign(target, value);
            Fr(value);
        }
    }

    // ---- statements / expressions
    /// <summary>Code whose value nobody uses.</summary>
    void S(Node n)
    {
        if (pieces == null || n == null)
            Drop(n);
        else if (pieces.IsCut(n))
        {
            CallPiece(n);
            g.Emit(Pop);
        }
        else
            Measure(n, () => Drop(n));
    }

    void Drop(Node n)
    {
        int outer = g.Node;
        g.Node = n?.Id ?? outer;
        if (n != null)
            Mark(n.Line, n);
        Announce(n);
        Arrive(n);
        switch (n)
        {
            case not null when typed is { IsTyped: true } && TypedStatement(n):
                break;
            case StatementsNode x:
                foreach (var y in Parts(x))
                    S(y);
                break;
            case BeginNode x when typed != null && TypePlan.IsPlain(x):
                S(x.statements);
                break;
            case ElseNode x when typed != null:
                S(x.statements);
                break;
            case IfNode x when typed != null:
                If(x, x.predicate, x.statements, x.subsequent);
                break;
            case UnlessNode x when typed != null:
                If(x, x.predicate, x.else_clause, x.statements);
                break;
            case ParenthesesNode { body: { } x }:
                S(x);
                break;
            case LocalVariableWriteNode { depth: 0 } x when TemporaryOf(x.name, s) is { } object_:
                Into(object_, x.value, true);
                break;
            case MultiWriteNode x:
                Multi(x, false);
                break;
            case DefinedNode: // not even the receivers in it are asked
                break;
            default:
                E(n);
                g.Emit(Pop);
                break;
        }
        Arrive(n, Spot.After);
        g.Node = outer;
        announced = null;
    }

    void Nope(Node n)
    {
        lock (Compiler.Unsup)
            Compiler.Unsup.Add(n.GetType().Name);
        Str("unsupported syntax: " + n.GetType().Name + " (line " + n.Line + ")");
        R("NotSupported");
        Nl();
    }

    void Stmts(Node[] b)
    {
        if (b.Length == 0)
        {
            Nl();
            return;
        }
        for (int i = 0; i < b.Length - 1; i++)
            S(b[i]);
        E(b[^1]);
    }

    void E(Node n)
    {
        if (pieces == null || n == null)
            Value(n);
        else if (pieces.IsCut(n))
            CallPiece(n);
        else
            Measure(n, () => Value(n));
    }

    void Value(Node n)
    {
        Compiler.NeedStack();
        int outer = g.Node;
        if (n != null && !(inPath && n is ConstantPathNode or ConstantReadNode))
            g.Node = n.Id;
        var around = inPath;
        inPath = IsPath(n);
        ValueOf(n);
        inPath = around;
        g.Node = outer;
    }

    /// <summary>The parts of A::B::C belong to the whole, because CRuby finds such a constant at once.</summary>
    bool inPath;

    internal static bool IsPath(Node n) => n is ConstantPathNode { parent: null or ConstantReadNode } || n is ConstantPathNode { parent: ConstantPathNode p } && IsPath(p);

    void ValueOf(Node n)
    {
        if (n != null)
            Mark(n.Line, n);
        if (n != announced)
            Count(n);
        announced = null;
        switch (n)
        {
            case null:
            case NilNode:
                Nl();
                break;
            case StatementsNode x:
                Stmts(Parts(x));
                break;
            case RationalNode x:
                K(C.Literal(x, () => Number(x)));
                break;
            case ImaginaryNode x:
                K(C.Literal(x, () => Number(x)));
                break;
            case ParenthesesNode x:
                E(x.body);
                break;
            case SelfNode:
                Self();
                break;
            case TrueNode:
                I(1);
                R("Bool");
                break;
            case FalseNode:
                I(0);
                R("Bool");
                break;
            case IntegerNode x:
                if (x.value >= long.MinValue && x.value <= long.MaxValue)
                {
                    g.Emit(Ldc_I8, (long)x.value);
                    g.Emit(Newobj, VL);
                }
                else
                {
                    K(C.Literal(x, () => Number(x)));
                }
                break;
            case FloatNode x:
                g.Emit(Ldc_R8, x.value);
                g.Emit(Newobj, VD);
                break;
            case StringNode x:
                if ((x.Flags & StringFlags.FROZEN) != 0) // # frozen_string_literal: true
                {
                    FrozenLiteral(x);
                    break;
                }
                var enc = EncodingOf(x);
                K(x.unescaped);
                if (enc == "UTF-8" && (x.Flags & StringFlags.MUTABLE) == 0) // # frozen_string_literal: false
                    R("StrLit");
                else
                {
                    Str(enc);
                    R("StrLitIn");
                }
                break;
            case SymbolNode x:
                Sym(Nm(x));
                break;
            case InterpolatedStringNode { parts: [StringNode first, ..] } x // "a" "b"
                when x.parts.All(q => q is StringNode && q.Flags == first.Flags):
                E(
                    new StringNode
                    {
                        Line = x.Line,
                        Flags =
                            (first.Flags & ~(StringFlags.FROZEN | StringFlags.MUTABLE)) // the parser marks each part as frozen
                            | ((x.Flags & InterpolatedStringNodeFlags.FROZEN) != 0 ? StringFlags.FROZEN : 0)
                            | ((x.Flags & InterpolatedStringNodeFlags.MUTABLE) != 0 ? StringFlags.MUTABLE : 0),
                        unescaped = x.parts.SelectMany(q => ((StringNode)q).unescaped).ToArray(),
                    }
                );
                break;
            case InterpolatedStringNode x:
                Interp(x.parts);
                break;
            case InterpolatedSymbolNode x:
                Interp(x.parts);
                R("SymOf");
                break;
            case EmbeddedStatementsNode x:
                E(x.statements);
                break;
            case EmbeddedVariableNode x:
                E(x.variable);
                break;
            // data for the DLL instead of code for the JIT: the parsers that Ragel generates have tables of 200,000 numbers
            case ArrayNode { elements.Length: >= 16 } x when Array.TrueForAll(x.elements, IsSmallInteger):
                g.Emit(
                    Ldstr,
                    string.Concat(x.elements.Select(e => (int)((IntegerNode)e).value).SelectMany(i => new[] { (char)i, (char)(i >> 16) }))
                );
                R("IntArrLit");
                break;
            case ArrayNode x:
                if (x.elements is [.., KeywordHashNode last]) // [a: 1] has a Hash, which must not become keywords in a call with *
                {
                    last.Flags |= InArray;
                    Args(x.elements);
                    R("HashInArray");
                }
                else
                    Args(x.elements);
                R("ArrLit");
                break;
            case HashNode x:
                Hash(x.elements, false);
                break;
            case KeywordHashNode x:
                Hash(x.elements, true, (x.Flags & InArray) == 0);
                break;
            case RangeNode { left: null or NilNode or IntegerNode, right: null or NilNode or IntegerNode } x
                when Fixnum(x.left) is { } from && Fixnum(x.right) is { } to: // the same object each time
                K(C.Literal(x, () => new RRange(from, to, (x.Flags & RangeFlags.EXCLUDE_END) != 0)));
                g.Emit(Newobj, VO);
                break;
            case RangeNode x:
            {
                var a = ET(x.left);
                var b = ET(x.right);
                L(a);
                L(b);
                I((x.Flags & RangeFlags.EXCLUDE_END) != 0 ? 1 : 0);
                R("RangeLit");
                Fr(b, a);
                break;
            }
            case LocalVariableReadNode x:
                LdL(x.name, x.depth);
                break;
            case ItLocalVariableReadNode:
                LdL("it", 0);
                break;
            case InstanceVariableReadNode x:
                Iv(x.name);
                break;
            case GlobalVariableReadNode x:
                UseMatchFor(x.name);
                Str(x.name);
                R("GvGet");
                break;
            case ClassVariableReadNode x:
                Home();
                Str(x.name);
                R("CvGet");
                break;
            case ConstantReadNode { name: "Primitive" } when C.InPrelude || C.library || C.File.StartsWith(RT.Library + "/", StringComparison.Ordinal):
                g.Emit(Call, typeof(RT).GetMethod(nameof(RT.PrimitiveModule))); // not from Method, which wants a member that programs can use
                break;
            case ConstantReadNode x:
                // one field for both, as in a DLL each has an object of its own
                var constant = Measures ? null : C.Const(C.ConstantHere(x.name));
                Action args = () =>
                {
                    KeptIn(constant);
                    Home();
                };
                LoadConst("ConstWaits", args, "LoadConst", args);
                KeptIn(constant);
                Home();
                R("Const");
                break;
            case ConstantPathNode x:
                if (x.parent == null)
                {
                    R("TopConsts");
                }
                else
                    E(x.parent);
                var site = Measures ? null : C.Const(C.ConstantHere(x.name));
                if (A && !C.InPrelude)
                {
                    var module = T();
                    g.Emit(Stloc, module);
                    LoadConst(
                        "ConstAtWaits",
                        () =>
                        {
                            KeptIn(site);
                            L(module);
                        },
                        "LoadConstAt",
                        () =>
                        {
                            L(module);
                            Str(x.name);
                        }
                    );
                    L(module);
                    free.Push(module);
                }
                KeptIn(site);
                R("ConstAtSite");
                break;
            case LocalVariableWriteNode x:
                W(x, x.value);
                break;
            case InstanceVariableWriteNode x:
                W(x, x.value);
                break;
            case GlobalVariableWriteNode x:
                W(x, x.value);
                break;
            case ClassVariableWriteNode x:
                W(x, x.value);
                break;
            case ConstantWriteNode x:
                W(x, x.value);
                break;
            case ConstantPathWriteNode x:
                Prepare(x.target);
                W(x.target, x.value);
                break;
            case MultiWriteNode x:
                Multi(x, true);
                break;
            case LocalVariableOperatorWriteNode x:
                OpW(() => LdL(x.name, x.depth), x, x.binary_operator, x.value);
                break;
            case InstanceVariableOperatorWriteNode x:
                OpW(() => Iv(x.name), x, x.binary_operator, x.value);
                break;
            case GlobalVariableOperatorWriteNode x:
                OpW(
                    () =>
                    {
                        UseMatchFor(x.name);
                        Str(x.name);
                        R("GvGet");
                    },
                    x,
                    x.binary_operator,
                    x.value
                );
                break;
            case ClassVariableOperatorWriteNode x:
                OpW(
                    () =>
                    {
                        Home();
                        Str(x.name);
                        R("CvGet");
                    },
                    x,
                    x.binary_operator,
                    x.value
                );
                break;
            case LocalVariableOrWriteNode x:
                Lg(() => LdL(x.name, x.depth), x, x.value, true);
                break;
            case LocalVariableAndWriteNode x:
                Lg(() => LdL(x.name, x.depth), x, x.value, false);
                break;
            case InstanceVariableOrWriteNode x:
                Lg(() => Iv(x.name), x, x.value, true);
                break;
            case InstanceVariableAndWriteNode x:
                Lg(() => Iv(x.name), x, x.value, false);
                break;
            case GlobalVariableOrWriteNode x:
                Lg(
                    () =>
                    {
                        UseMatchFor(x.name);
                        Str(x.name);
                        R("GvPeek");
                    },
                    x,
                    x.value,
                    true
                );
                break;
            case ConstantOrWriteNode x:
            {
                var no = g.DefineLabel();
                var end = g.DefineLabel();
                Home();
                Str(x.name);
                R("ConstDef");
                g.Emit(Brfalse, no);
                K(C.ConstantHere(x.name));
                Home();
                R("Const");
                var t = T();
                St(t);
                L(t);
                R("Truthy");
                g.Emit(Brtrue, end);
                g.MarkLabel(no);
                E(x.value);
                St(t);
                Assign(x, t);
                g.MarkLabel(end);
                L(t);
                Fr(t);
                break;
            }
            case ClassVariableOrWriteNode x:
            {
                var no = g.DefineLabel();
                var end = g.DefineLabel();
                var t = T();
                Home();
                Str(x.name);
                R("CvDef");
                g.Emit(Brfalse, no);
                Home();
                Str(x.name);
                R("CvGet");
                St(t);
                L(t);
                R("Truthy");
                g.Emit(Brtrue, end);
                g.MarkLabel(no);
                E(x.value);
                St(t);
                Assign(x, t);
                g.MarkLabel(end);
                L(t);
                Fr(t);
                break;
            }
            case IndexOperatorWriteNode x:
                IdxW(x.receiver, x.arguments, x.value, x.binary_operator, 0);
                break;
            case IndexOrWriteNode x:
                IdxW(x.receiver, x.arguments, x.value, null, 1);
                break;
            case IndexAndWriteNode x:
                IdxW(x.receiver, x.arguments, x.value, null, 2);
                break;
            case CallOperatorWriteNode x:
                AttW(x, x.receiver, x.read_name, x.write_name, x.value, x.binary_operator, 0);
                break;
            case CallOrWriteNode x:
                AttW(x, x.receiver, x.read_name, x.write_name, x.value, null, 1);
                break;
            case CallAndWriteNode x:
                AttW(x, x.receiver, x.read_name, x.write_name, x.value, null, 2);
                break;
            case IfNode x:
                If(x, x.predicate, x.statements, x.subsequent, false);
                break;
            case UnlessNode x:
                If(x, x.predicate, x.statements, x.else_clause, true);
                break;
            case ElseNode x:
                E(x.statements);
                break;
            case WhileNode x:
                Loop(x, x.predicate, x.statements, false, (x.Flags & LoopFlags.BEGIN_MODIFIER) != 0);
                break;
            case UntilNode x:
                Loop(x, x.predicate, x.statements, true, (x.Flags & LoopFlags.BEGIN_MODIFIER) != 0);
                break;
            case ForNode x when C.Plan.Expands(x):
                Loop(TypePlan.CallOf(x));
                break;
            case ForNode x:
                CallE(new CallNode { Line = x.Line, receiver = x.collection, name = "each", block = x });
                break;
            case AndNode or OrNode:
            {
                bool or = n is OrNode;
                var (l, r) = n is AndNode a
                    ? (a.left, a.right)
                    : (((OrNode)n).left, ((OrNode)n).right);
                var end = g.DefineLabel();
                var t = ET(l);
                L(t);
                R("Truthy");
                g.Emit(or ? Brtrue : Brfalse, end);
                E(r);
                St(t);
                g.MarkLabel(end);
                L(t);
                Fr(t);
                break;
            }
            case CaseNode x:
                Case(x);
                break;
            case CallNode x:
                if (x is { name: "+@", receiver: StringNode { Flags: var flags } literal } && (flags & StringFlags.FROZEN) == 0)
                    literal.Flags |= StringFlags.MUTABLE; // then String#+@ returns it instead of a copy
                CallE(x);
                break;
            case YieldNode x:
                Yield(x);
                break;
            case SuperNode x:
                Super(x.arguments, x.block, false);
                break;
            case ForwardingSuperNode x:
                Super(null, x.block, true);
                break;
            case ReturnNode x:
                RetN(x);
                break;
            case NextNode x:
                if (LoopIx() is >= 0 and var ix && cx[ix].Val == null)
                {
                    if (x.arguments != null)
                        S(x.arguments);
                    JumpOut(ix + 1, cx[ix].Nxt);
                    Dead();
                }
                else
                {
                    ArgV(x.arguments);
                    NextV();
                }
                break;
            case BreakNode x:
                ArgV(x.arguments);
                BreakV();
                break;
            case ArgumentsNode x:
                ArgV(x);
                break;
            case RedoNode:
            {
                KeepAllVariables();
                R("Poll");
                if (LoopIx() is >= 0 and var i)
                    JumpOut(i + 1, cx[i].Redo);
                else if (redoAt >= 0)
                    JumpOut(redoAt, redoL);
                else
                    R("NoRedo"); // in the default value of a parameter: the body has not begun
                Dead();
                break;
            }
            case RetryNode:
            {
                int i = cx.FindLastIndex(c => c.Rty);
                KeepAllVariables();
                R("Poll");
                JumpOut(i + 1, cx[i].Entry, cx[i].Outer);
                Dead();
                break;
            }
            case BeginNode x:
                Begin(x);
                break;
            case RescueModifierNode x:
                Rescue(() => E(x.expression), null, x.rescue_expression, null);
                break;
            case DefNode x when C.Lazy || C.Saving:
            {
                // import_methods can take it from a module, and then its calls must see refinements
                bool importable = C.Saving && x.receiver == null && C.File != FrameInfo.Prelude && (s.Block || s.N is ModuleNode);
                LocalBuilder rv = x.receiver != null ? ET(x.receiver) : null;
                var place = C.PlaceOf(x, s);
                if (C.Lazy)
                    K(new AstUnit(C, x, Compiler.DefLabel(x, s), place, C.IsRefined(x), C.NeedsProbes(x)));
                else
                {
                    Str(C.SubUnit(x, Compiler.DefLabel(x, s), place));
                    g.Emit(Ldtoken, C.KT);
                    I(
                        C.File == FrameInfo.Prelude ? SavedUnit.NotImportable
                        : !importable ? SavedUnit.ForTracing - x.Start
                        : C.IsRefined(x) ? SavedUnit.SeesRefinements
                        : x.Start
                    );
                }
                I(Compiler.ArityOf(x.parameters));
                I(Compiler.MaxArgsOf(x.parameters));
                g.Emit(
                    Newobj,
                    C.Lazy
                        ? typeof(LazyCode).GetConstructor([typeof(LazyUnit), typeof(int), typeof(int)])
                        : Compiler.Constructor(
                            typeof(LazyCode),
                            typeof(string),
                            typeof(RuntimeTypeHandle),
                            typeof(int),
                            typeof(int),
                            typeof(int)
                        )
                );
                Placed(place);
                Home();
                if (rv != null)
                {
                    L(rv);
                    Str(x.name);
                    R("DefS");
                    Fr(rv);
                }
                else
                {
                    if (s.Block)
                        g.Emit(Ldarg_0);
                    else
                        g.Emit(Ldnull);
                    Self();
                    Str(x.name);
                    R("DefM");
                }
                break;
            }
            case DefNode x:
            {
                var (t, c, _) = C.Class(x, x.name, x.parameters, x.body);
                if (x.receiver != null)
                {
                    var rv = ET(x.receiver);
                    g.Emit(Newobj, c);
                    Ar(x.parameters);
                    Placed(C.PlaceOf(x, s));
                    Home();
                    L(rv);
                    Str(x.name);
                    R("DefS");
                    Fr(rv);
                }
                else
                {
                    g.Emit(Newobj, c);
                    Ar(x.parameters);
                    Placed(C.PlaceOf(x, s));
                    Home();
                    if (s.Block)
                        g.Emit(Ldarg_0);
                    else
                        g.Emit(Ldnull);
                    Self();
                    Str(x.name);
                    R("DefM");
                }
                break;
            }
            case ClassNode x:
                Open(x, x.constant_path, x.name, x.superclass, x.body, false);
                break;
            case ModuleNode x:
                Open(x, x.constant_path, x.name, null, x.body, true);
                break;
            case SingletonClassNode x:
            {
                var c = C.Class(x, "sclass", null, x.body, typeof(M0)).Item2;
                var t = ET(x.expression);
                g.Emit(Newobj, c);
                L(t);
                R("SingV");
                Home();
                R("RunBody");
                Fr(t);
                LeaveBody(x.body, Compiler.IsInMethod(new Scope { N = x, P = s }));
                break;
            }
            case LambdaNode x:
                MkProc(x);
                g.Emit(Dup);
                R("SetLambda");
                R("ProcVal");
                break;
            case AliasMethodNode x:
                Home();
                NmE(x.new_name);
                NmE(x.old_name);
                R("AliasM");
                Nl();
                break;
            case UndefNode x:
                foreach (var y in x.names)
                {
                    Home();
                    NmE(y);
                    R("UndefM");
                }
                Nl();
                break;
            case DefinedNode x:
                Defd(x.value);
                break;
            case RegularExpressionNode x:
                g.Emit(Ldsfld, Measures ? null : C.KeptRegexp(n));
                if (C.enc == "UTF-8" || System.Text.Ascii.IsValid(x.unescaped) && !x.unescaped.AsSpan().Contains((byte)'\\'))
                {
                    Str(System.Text.Encoding.UTF8.GetString(x.unescaped));
                    I(RxF(x.Flags));
                    R("RxOnce");
                }
                else
                {
                    Str(System.Text.Encoding.Latin1.GetString(x.unescaped));
                    Str(C.enc);
                    I(RxF(x.Flags));
                    R("RxOnceIn");
                }
                break;
            case InterpolatedRegularExpressionNode x when (x.Flags & RegularExpressionFlags.ONCE) != 0:
            {
                var kept = C.KeptRegexp(x);
                var t = T();
                var end = g.DefineLabel();
                g.Emit(Ldsfld, kept);
                R("RxKept");
                St(t);
                L(t);
                R("Truthy");
                g.Emit(Brtrue, end);
                Parts(x.parts, ListNode.Of.RegexpParts);
                I(RxF(x.Flags));
                R("RxDyn");
                St(t);
                g.Emit(Ldsfld, kept);
                L(t);
                R("RxKeep");
                St(t);
                g.MarkLabel(end);
                L(t);
                Fr(t);
                break;
            }
            case InterpolatedRegularExpressionNode x:
                Parts(x.parts, ListNode.Of.RegexpParts);
                I(RxF(x.Flags));
                R("RxDyn");
                break;
            case MatchLastLineNode x:
                MatchLastLine(x, new RegularExpressionNode { Line = x.Line, Flags = x.Flags, unescaped = x.unescaped });
                break;
            case InterpolatedMatchLastLineNode x:
                MatchLastLine(x, new InterpolatedRegularExpressionNode { Line = x.Line, Flags = x.Flags, parts = x.parts });
                break;
            case XStringNode x:
                Command(x, new StringNode { Line = x.Line, Flags = StringFlags.FROZEN, unescaped = x.unescaped });
                break;
            case InterpolatedXStringNode x:
                Command(x, new InterpolatedStringNode { Line = x.Line, parts = x.parts });
                break;
            case ShareableConstantNode { Flags: 0 } x:
                E(x.write);
                break;
            case ShareableConstantNode x:
                WriteShareable(x);
                break;
            case HeldNode x:
                L(x.Value);
                break;
            case PlaceNode x:
                LoadPlace(x.Place);
                break;
            case ListNode x:
                ListPiece(x);
                break;
            case NoBranchNode x:
                JumpOut(x.Depth, x.Next);
                Dead();
                break;
            case ShareableNode x:
                E(x.Value);
                Str(x.Name);
                I(x.How);
                R("Shareable");
                break;
            case NumberedReferenceReadNode { number: 0 }: // too large, as the parser has warned
                Nl();
                break;
            case NumberedReferenceReadNode x:
                UseMatch();
                I((int)x.number);
                R("NthRef");
                break;
            case AliasGlobalVariableNode x:
                Str(x.new_name is GlobalVariableReadNode alias ? alias.name : ((BackReferenceReadNode)x.new_name).name);
                Str(x.old_name is GlobalVariableReadNode known ? known.name : ((BackReferenceReadNode)x.old_name).name);
                R("GvAlias");
                Nl();
                break;
            case BackReferenceReadNode x:
                UseMatch();
                Str(x.name);
                R("BackRef");
                break;
            case MatchWriteNode x:
            {
                E(x.call);
                var r = T();
                St(r);
                foreach (LocalVariableTargetNode t in x.targets)
                {
                    Str(t.name);
                    R("NamedRef");
                    var v = T();
                    St(v);
                    StL(t.name, t.depth, v);
                    Fr(v);
                }
                L(r);
                Fr(r);
                break;
            }
            case CaseMatchNode x:
            {
                var v = ET(x.predicate);
                var res = T();
                var end = g.DefineLabel();
                var kept = Keep(v);
                var why = x.conditions.Length == 1 && x.else_clause == null ? T() : null;
                var none = x.else_clause as NoBranchNode;
                if (none != null)
                {
                    LoadPlace(none.Kept.Value);
                    St(kept);
                }
                var groups = pieces?.Divided(x);
                if (groups != null)
                    StorePlace(pieces.PlaceFor(x, "value"), v);
                foreach (var b in groups ?? x.conditions)
                {
                    if (b is not InNode i)
                    {
                        int place = pieces.PlaceFor(x, "deconstructed");
                        StorePlace(place, kept);
                        Branches(b, x, res, end);
                        LoadPlace(place);
                        St(kept);
                        continue;
                    }
                    Measure(i, () =>
                    {
                        var no = g.DefineLabel();
                        PatWhy(i.pattern, v, no, why);
                        CountBranch(i, 0);
                        E(i.statements);
                        St(res);
                        g.Emit(Br, end);
                        g.MarkLabel(no);
                    });
                }
                if (none != null)
                    StorePlace(none.Kept.Value, kept);
                CountBranch(x, 0);
                if (x.else_clause != null)
                {
                    E(x.else_clause);
                    St(res);
                }
                else
                {
                    Mark(x.Line, x);
                    NoPat(v, why);
                    Nl();
                    St(res);
                }
                g.MarkLabel(end);
                L(res);
                deconstructed.Remove(v);
                Fr(kept, res, v);
                break;
            }
            case MatchPredicateNode x:
            {
                var v = ET(x.value);
                var no = g.DefineLabel();
                var end = g.DefineLabel();
                var r = T();
                var kept = Keep(v);
                PatWhy(x.pattern, v, no, null);
                deconstructed.Remove(v);
                Fr(kept);
                I(1);
                R("Bool");
                St(r);
                g.Emit(Br, end);
                g.MarkLabel(no);
                I(0);
                R("Bool");
                St(r);
                g.MarkLabel(end);
                L(r);
                Fr(r, v);
                break;
            }
            case MatchRequiredNode x:
            {
                var v = ET(x.value);
                var no = g.DefineLabel();
                var end = g.DefineLabel();
                var why = T();
                var kept = Keep(v);
                PatWhy(x.pattern, v, no, why);
                deconstructed.Remove(v);
                Fr(kept);
                g.Emit(Br, end);
                g.MarkLabel(no);
                Mark(x.Line, x);
                NoPat(v, why);
                g.MarkLabel(end);
                Nl();
                Fr(v);
                break;
            }
            case FlipFlopNode x:
            {
                // CRuby keeps this for each call of the method, and blocks in it share it
                var home = Compiler.FlipHome(s);
                var state = home.F[Compiler.FlipName(x)];
                void Set(int on)
                {
                    LoadEnv(home);
                    g.Emit(Ldflda, state);
                    I(on);
                    R("Bool");
                    R("SetSlot");
                }
                var on = g.DefineLabel();
                var no = g.DefineLabel();
                var end = g.DefineLabel();
                var chk = g.DefineLabel();
                var r = T();
                LoadEnv(home);
                g.Emit(Ldflda, state);
                R("GetSlot");
                R("Truthy");
                g.Emit(Brtrue, chk);
                Cond(Bound(x.left), no);
                Set(1);
                if ((x.Flags & RangeFlags.EXCLUDE_END) != 0)
                    g.Emit(Br, on);
                g.MarkLabel(chk);
                Cond(Bound(x.right), on);
                Set(0);
                g.MarkLabel(on);
                I(1);
                R("Bool");
                St(r);
                g.Emit(Br, end);
                g.MarkLabel(no);
                I(0);
                R("Bool");
                St(r);
                g.MarkLabel(end);
                L(r);
                Fr(r);
                break;
            }
            case GlobalVariableAndWriteNode x:
                Lg(
                    () =>
                    {
                        UseMatchFor(x.name);
                        Str(x.name);
                        R("GvGet");
                    },
                    x,
                    x.value,
                    false
                );
                break;
            case ClassVariableAndWriteNode x:
                Lg(
                    () =>
                    {
                        Home();
                        Str(x.name);
                        R("CvGet");
                    },
                    x,
                    x.value,
                    false
                );
                break;
            case ConstantOperatorWriteNode x:
                OpW(
                    () =>
                    {
                        K(C.ConstantHere(x.name));
                        Home();
                        R("Const");
                    },
                    x,
                    x.binary_operator,
                    x.value
                );
                break;
            case ConstantAndWriteNode x:
                Lg(
                    () =>
                    {
                        K(C.ConstantHere(x.name));
                        Home();
                        R("Const");
                    },
                    x,
                    x.value,
                    false
                );
                break;
            case ForwardingArgumentsNode:
                E(Argument("*fwd"));
                break;
            case ConstantPathOrWriteNode x:
                CPW((ConstantPathNode)x.target, x.value, null, 1);
                break;
            case ConstantPathAndWriteNode x:
                CPW((ConstantPathNode)x.target, x.value, null, 2);
                break;
            case ConstantPathOperatorWriteNode x:
                CPW((ConstantPathNode)x.target, x.value, x.binary_operator, 0);
                break;
            case PostExecutionNode x:
                MkProc(x);
                g.Emit(Ldsfld, C.Once(x));
                R("AtExitOnce");
                break;
            case SourceLineNode:
                g.Emit(Ldc_I8, (long)n.Line);
                g.Emit(Newobj, VL);
                break;
            case SourceEncodingNode:
                Str(C.enc);
                R("SrcEnc");
                break;
            case SourceFileNode when PackedGems.IsPlaceholder(C.File):
                Str(C.File + "/-"); // the directory of that is the file itself, where it really is
                R("DirOf");
                break;
            case SourceFileNode:
                FileName();
                R((n.Flags & StringFlags.FROZEN) != 0 ? "StrV" : "FileLit");
                break;
            case PreExecutionNode x:
                E(x.statements);
                break;
            case ImplicitNode x:
                E(x.value);
                break;
            case BlockArgumentNode x:
                E(x.expression);
                break;
            default:
                Nope(n);
                break;
        }
    }

    internal static Value Number(Node n) =>
        n switch
        {
            RationalNode x => RT.RatLit(RT.BigLit(x.numerator.ToString()), RT.BigLit(x.denominator.ToString())),
            ImaginaryNode x => RT.ImaginaryLit(Number(x.numeric)),
            FloatNode x => new(x.value),
            IntegerNode x => RT.BigLit(x.value.ToString()),
            _ => throw new NotSupportedException(n.GetType().Name),
        };

    /// <summary>The value of a literal under # shareable_constant_value: literal, where all that is not a literal gets checked.</summary>
    static Node LiteralParts(Node n, string name)
    {
        switch (n)
        {
            case ArrayNode { elements: var elements } when !elements.Any(x => x is SplatNode or KeywordHashNode):
                return new ArrayNode { Line = n.Line, elements = elements.Select(x => LiteralParts(x, name)).ToArray() };
            case HashNode { elements: var pairs } when pairs.All(x => x is AssocNode):
                return new HashNode
                {
                    Line = n.Line,
                    elements =
                    [
                        .. pairs
                            .Cast<AssocNode>()
                            .Select(x => new AssocNode
                            {
                                Line = x.Line,
                                key = LiteralParts(x.key, name),
                                value = LiteralParts(x.value, name),
                            }),
                    ],
                };
            case StringNode or InterpolatedStringNode or XStringNode or InterpolatedXStringNode:
                return n;
            default:
                return new ShareableNode { Line = n.Line, Value = n, Name = name };
        }
    }

    static string ConstantName(Node n) =>
        n switch
        {
            ConstantReadNode x => x.name,
            ConstantPathNode x => (x.parent == null ? "" : ConstantName(x.parent)) + "::" + x.name,
            _ => "...",
        };

    /// <summary>An assignment to a constant under # shareable_constant_value.</summary>
    void WriteShareable(ShareableConstantNode x)
    {
        Node Of(Node value, string name)
        {
            bool literal = (x.Flags & ShareableConstantNodeFlags.LITERAL) != 0;
            return new ShareableNode
            {
                Line = value.Line,
                Name = name,
                Value = literal ? LiteralParts(value, name) : value,
                How = (x.Flags & ShareableConstantNodeFlags.EXPERIMENTAL_COPY) != 0 ? 2 : 1,
            };
        }
        switch (x.write)
        {
            case ConstantWriteNode w:
                w.value = Of(w.value, w.name);
                break;
            case ConstantOrWriteNode w:
                w.value = Of(w.value, w.name);
                break;
            case ConstantAndWriteNode w:
                w.value = Of(w.value, w.name);
                break;
            case ConstantPathWriteNode w:
                w.value = Of(w.value, ConstantName(w.target));
                break;
            case ConstantPathOrWriteNode w:
                w.value = Of(w.value, ConstantName(w.target));
                break;
            case ConstantPathAndWriteNode w:
                w.value = Of(w.value, ConstantName(w.target));
                break;
        }
        x.Flags = 0; // a body can be compiled twice
        E(x.write);
    }

    /// <summary>One between two integers.</summary>
    internal static RRange RangeOf(RangeNode x) => new(Fixnum(x.left).Value, Fixnum(x.right).Value, (x.Flags & RangeFlags.EXCLUDE_END) != 0);

    /// <summary>The value of an Integer literal of up to 64 bits, or of nil. Otherwise null.</summary>
    internal static Value? Fixnum(Node n) =>
        n switch
        {
            null or NilNode => RT.Nil,
            IntegerNode i when i.value >= long.MinValue && i.value <= long.MaxValue => new Value((long)i.value),
            _ => (Value?)null,
        };

    /// <summary>`command`, which calls the method named `.</summary>
    void Command(Node n, Node command) =>
        CallE(
            new CallNode
            {
                Line = n.Line,
                Flags = CallNodeFlags.IGNORE_VISIBILITY,
                name = "`",
                arguments = new ArgumentsNode { arguments = [command] },
            }
        );

    /// <summary>A regular expression alone in a condition, which is compared with $_.</summary>
    void MatchLastLine(Node n, Node regexp) =>
        CallE(
            new CallNode
            {
                Line = n.Line,
                receiver = regexp,
                name = "=~",
                arguments = new ArgumentsNode { arguments = [new GlobalVariableReadNode { Line = n.Line, name = "$_" }] },
            }
        );

    internal static int RxF(uint f) =>
        ((f & RegularExpressionFlags.IGNORE_CASE) != 0 ? 1 : 0)
        | ((f & RegularExpressionFlags.EXTENDED) != 0 ? 2 : 0)
        | ((f & RegularExpressionFlags.MULTI_LINE) != 0 ? 4 : 0)
        | ((f & RegularExpressionFlags.ASCII_8BIT) != 0 ? 32 : 0)
        // Regexp::FIXEDENCODING, and which one
        | ((f & RegularExpressionFlags.EUC_JP) != 0 ? 16 | 1 << 8 : 0)
        | ((f & RegularExpressionFlags.WINDOWS_31J) != 0 ? 16 | 2 << 8 : 0)
        | ((f & RegularExpressionFlags.UTF_8) != 0 ? 16 | 3 << 8 : 0)
        // prism found a byte such as \xff in a file in US-ASCII
        | ((f & RegularExpressionFlags.FORCED_BINARY_ENCODING) != 0 ? 4 << 8 : 0);

    void Dead() => Nl();

    string Nm(Node n) =>
        NameText.Name(
            ((SymbolNode)n).unescaped,
            (n.Flags & SymbolFlags.FORCED_BINARY_ENCODING) != 0 ? REnc.Binary
                : (n.Flags & SymbolFlags.FORCED_UTF8_ENCODING) != 0 ? REnc.Utf8
                : REnc.Find(C.enc) ?? REnc.Utf8
        );

    void NmE(Node n)
    {
        if (n is SymbolNode)
            Str(Nm(n));
        else
        {
            var t = ET(n);
            L(t);
            R("Str");
            Fr(t);
        }
    }

    void Ar(Node p)
    {
        g.Emit(Dup);
        I(Compiler.ArityOf(p));
        g.Emit(Stfld, typeof(Code).GetField("Arity"));
        if (Compiler.MaxArgsOf(p) is var max and not -1)
        {
            g.Emit(Dup);
            I(max);
            g.Emit(Stfld, typeof(Code).GetField("MaxArgs"));
        }
    }

    void Iv(string n)
    {
        if (callee?.Temporary is { } object_ && ReadVariable(object_, n))
            return;
        K(new IvSite(n));
        Self();
        R("IvGet");
    }

    int LoopIx() => cx.FindLastIndex(c => c.Loop);

    void ArgV(Node a)
    {
        var x = (a as ArgumentsNode)?.arguments;
        if (x == null || x.Length == 0)
            Nl();
        else if (x.Length == 1 && x[0] is not SplatNode)
            E(x[0]);
        else
        {
            Args(x);
            R("ArrLit");
        }
    }

    /// <summary>Whether a return in the code leaves it.</summary>
    static bool Returns(Node n)
    {
        if (n is ReturnNode)
            return true;
        bool found = false;
        if (n is not (null or LambdaNode or DefNode or ClassNode or ModuleNode))
            n.Kids(k => found = found || Returns(k));
        return found;
    }

    /// <summary>What a break or next in a block or loop does with the value on the stack.</summary>
    void BreakV()
    {
        if (LoopIx() is >= 0 and var i)
        {
            St(cx[i].Res);
            JumpOut(cx[i].Depth ?? i + 1, cx[i].Brk);
        }
        else
        {
            if (root.Block)
            {
                var t = T();
                St(t);
                Leaves(t);
                NoteReturn();
                g.Emit(Ldarg_0);
                L(t);
                R("Break");
                Fr(t);
            }
            else
            {
                I(0);
                R("LeaveLoop");
            }
            St(ret);
            JumpOut(0, retL);
        }
        Dead();
    }

    void NextV()
    {
        if (LoopIx() is >= 0 and var i)
        {
            if (cx[i].Val != null)
                St(cx[i].Val);
            else
                g.Emit(Pop);
            JumpOut(i + 1, cx[i].Nxt);
        }
        else
        {
            if (InClassBody)
            {
                I(1);
                R("LeaveLoop");
            }
            St(ret);
            JumpOut(0, retL);
        }
        Dead();
    }

    bool InClassBody => !root.Block && root.N is ClassNode or ModuleNode or SingletonClassNode;

    /// <summary>
    /// After the body of a class, whose value is on the stack: goes on with a return, break or next in it, which is one in the code
    /// around the class.
    /// </summary>
    void LeaveBody(Node body, bool returns)
    {
        returns = returns && Returns(body);
        bool breaks = body != null && HasBreak(body),
            nexts = body != null && HasNext(body);
        if (!returns && !breaks && !nexts)
            return;
        var result = T();
        St(result);
        void Leave(Action test, Action leave)
        {
            var goesOn = g.DefineLabel();
            L(result);
            test();
            g.Emit(Brfalse, goesOn);
            L(result);
            R("UnwVal");
            leave();
            g.MarkLabel(goesOn);
        }
        if (returns)
            Leave(() => R("LeavesBody"), RetV);
        if (breaks)
            Leave(() => { I(0); R("LeavesLoop"); }, BreakV);
        if (nexts)
            Leave(() => { I(1); R("LeavesLoop"); }, NextV);
        L(result);
        Fr(result);
    }

    void RetN(ReturnNode x)
    {
        if (callee?.Into is { } into && x.arguments is ArgumentsNode { arguments: [not (SplatNode or KeywordHashNode) and var only] })
        {
            Into(into, only, true);
            JumpOut(callee.Depth, callee.End);
            Dead();
            return;
        }
        ArgV(x.arguments);
        if (returns != null)
        {
            I(x.Line);
            St(lineNow);
            NoteReturn();
        }
        RetV();
    }

    /// <summary>Returns the value on the stack.</summary>
    void RetV()
    {
        if (callee != null)
        {
            if (callee.Into is { } into)
                StoreObject(into);
            else
                St(callee.Result);
            JumpOut(callee.Depth, callee.End);
            Dead();
            return;
        }
        if (!root.Block && Compiler.IsInMethod(root))
            R("LeaveBody");
        if (!root.Block || root.Lam)
        {
            St(ret);
            JumpOut(0, retL);
            Dead();
            return;
        }
        St(ret);
        var nl = g.DefineLabel();
        g.Emit(Ldarg_0);
        R("BlockIsLambda");
        g.Emit(Brfalse, nl);
        JumpOut(0, retL);
        g.MarkLabel(nl);
        var given = T();
        L(ret);
        St(given);
        if (started != null) // the event of this block does not have the value
        {
            Nl();
            St(ret);
        }
        // to the nearest lambda around it, else to the method
        var target = g.DeclareLocal(typeof(Env));
        var found = g.DefineLabel();
        var q = root.P;
        // like CRuby, code in a block of the main program can end the program, but not by way of eval
        bool stray = false;
        for (Scope at = root; at.Block && !at.Lam; at = at.P)
            if (at.N is ProgramNode && at.P is { Block: true, N: not ProgramNode })
                stray = true;
        for (; q.Block && !q.Lam; q = q.P)
        {
            LoadEnv(q);
            St(target);
            L(target);
            R("EnvIsLambda");
            g.Emit(Brtrue, found);
        }
        bool leavesBody = Compiler.IsInMethod(q);
        if (q.N is ClassNode or ModuleNode or SingletonClassNode && !leavesBody || stray && q.N is ProgramNode || q.Rebuilt)
            R("NoReturn");
        if (q.Rebuilt && q.Env == null)
            g.Emit(Ldnull);
        else
            LoadEnv(q);
        St(target);
        if (leavesBody)
        {
            L(given);
            R("LeaveBody");
            St(given);
        }
        g.MarkLabel(found);
        L(target);
        L(given);
        Fr(given);
        R("Return");
        St(ret);
        JumpOut(0, retL);
        Dead();
    }

    void W(Node target, Node val)
    {
        var t = ET(val);
        Assign(target, t);
        L(t);
        Fr(t);
    }

    void Assign(Node n, LocalBuilder v)
    {
        switch (n)
        {
            case LocalVariableWriteNode x:
                StL(x.name, x.depth, v);
                break;
            case LocalVariableTargetNode x:
                StL(x.name, x.depth, v);
                break;
            case LocalVariableOperatorWriteNode x:
                StL(x.name, x.depth, v);
                break;
            case LocalVariableOrWriteNode x:
                StL(x.name, x.depth, v);
                break;
            case LocalVariableAndWriteNode x:
                StL(x.name, x.depth, v);
                break;
            case RequiredParameterNode x:
                StL(x.name, 0, v);
                break;
            case InstanceVariableWriteNode x:
                IvS(x.name, v);
                break;
            case InstanceVariableTargetNode x:
                IvS(x.name, v);
                break;
            case InstanceVariableOperatorWriteNode x:
                IvS(x.name, v);
                break;
            case InstanceVariableOrWriteNode x:
                IvS(x.name, v);
                break;
            case InstanceVariableAndWriteNode x:
                IvS(x.name, v);
                break;
            case GlobalVariableWriteNode x:
                Gs(x.name, v);
                break;
            case GlobalVariableTargetNode x:
                Gs(x.name, v);
                break;
            case GlobalVariableOperatorWriteNode x:
                Gs(x.name, v);
                break;
            case GlobalVariableOrWriteNode x:
                Gs(x.name, v);
                break;
            case ClassVariableWriteNode x:
                Cs(x.name, v);
                break;
            case ClassVariableOperatorWriteNode x:
                Cs(x.name, v);
                break;
            case ClassVariableOrWriteNode x:
                Cs(x.name, v);
                break;
            case ClassVariableTargetNode x:
                Cs(x.name, v);
                break;
            case ConstantWriteNode x:
                Home();
                Str(x.name);
                L(v);
                Place(n);
                R("ConstWrite");
                break;
            case ConstantOrWriteNode x:
                Home();
                Str(x.name);
                L(v);
                Place(n);
                R("ConstWrite");
                break;
            case ConstantTargetNode x:
                Home();
                Str(x.name);
                L(v);
                Place(n);
                R("ConstWrite");
                break;
            case ConstantPathNode x:
                AssignIn(x, x.parent, x.name, v);
                break;
            case GlobalVariableAndWriteNode x:
                Gs(x.name, v);
                break;
            case ClassVariableAndWriteNode x:
                Cs(x.name, v);
                break;
            case ConstantOperatorWriteNode x:
                Home();
                Str(x.name);
                L(v);
                Place(n);
                R("ConstWrite");
                break;
            case ConstantAndWriteNode x:
                Home();
                Str(x.name);
                L(v);
                Place(n);
                R("ConstWrite");
                break;
            case ConstantPathTargetNode x:
                AssignIn(x, x.parent, x.name, v);
                break;
            case MultiTargetNode x:
            {
                var a = g.DeclareLocal(typeof(RArray));
                L(v);
                R("Masgn");
                St(a);
                Destr(a, x.lefts, x.rest, x.rights);
                break;
            }
            case SplatNode x:
                if (x.expression != null)
                    Assign(x.expression, v);
                break;
            case ImplicitRestNode:
                break;
            case IndexTargetNode x:
            {
                if (!ready.ContainsKey(x))
                    Prepare(x);
                ready.Remove(x, out var to);
                if (OnlyIndex(x) != null)
                {
                    Aset(to.Receiver, to.Arguments, v, x.receiver is SelfNode);
                    Fr(to.Receiver, to.Arguments);
                    break;
                }
                L(to.Arguments);
                L(v);
                R("AppArgs");
                St(to.Arguments);
                Look("[]=", to.Receiver, x.receiver is SelfNode);
                L(to.Receiver);
                g.Emit(Ldnull);
                L(to.Arguments);
                Inv(typeof(Code), -1);
                g.Emit(Pop);
                Fr(to.Receiver);
                break;
            }
            case CallTargetNode x:
            {
                if (!ready.ContainsKey(x))
                    Prepare(x);
                ready.Remove(x, out var to);
                var skip = SkipIfNil(x, to.Receiver);
                Assign(x.name, to.Receiver, x.receiver is SelfNode, v);
                g.MarkLabel(skip);
                Fr(to.Receiver);
                break;
            }
            default:
                Nope(n);
                g.Emit(Pop);
                break;
        }
    }

    /// <summary>Where a constant is written, for messages that say so later.</summary>
    void Place(Node n) => FileName($":{n.Line}");

    void FileName(string after = "")
    {
        Str(C.File + after);
        if (C.library)
            g.Emit(Call, typeof(RT).GetMethod("InLibrary"));
    }

    /// <summary>Assigns a constant written as parent::name or ::name.</summary>
    void AssignIn(Node n, Node parent, string name, LocalBuilder v)
    {
        if (ready.Remove(n, out var module))
        {
            L(module.Receiver);
            Fr(module.Receiver);
        }
        else if (parent == null)
            R("TopConsts");
        else
            E(parent);
        Str(name);
        L(v);
        Place(n);
        R("ConstWriteAt");
    }

    /// <summary>What targets of an assignment consist of, if it was evaluated before the value; see Prepare.</summary>
    readonly Dictionary<Node, (LocalBuilder Receiver, LocalBuilder Arguments)> ready = new();

    /// <summary>The i of a[i] = v, which can be assigned without an array of arguments. Null if there are more, or a splat or the like.</summary>
    static Node OnlyIndex(IndexTargetNode x) =>
        x is { block: null, arguments: ArgumentsNode { arguments: [not (SplatNode or KeywordHashNode or ForwardingArgumentsNode) and var index] } } ? index : null;

    /// <summary>
    /// Evaluates the receivers and arguments in the targets of an assignment, which comes before the value. Assign uses the result.
    /// </summary>
    void Prepare(Node n)
    {
        switch (n)
        {
            case CallTargetNode x:
                ready[x] = (ET(x.receiver), null);
                break;
            case IndexTargetNode x:
            {
                var r = ET(x.receiver);
                if (OnlyIndex(x) is { } index)
                {
                    ready[x] = (r, ET(index));
                    break;
                }
                Args((x.arguments as ArgumentsNode)?.arguments ?? []);
                var a = g.DeclareLocal(typeof(Value[]));
                St(a);
                ready[x] = (r, a);
                break;
            }
            case ConstantPathTargetNode { parent: { } module }:
                ready[n] = (ET(module), null);
                break;
            case ConstantPathNode { parent: { } module }:
                ready[n] = (ET(module), null);
                break;
            case SplatNode { expression: { } x }:
                Prepare(x);
                break;
            case MultiTargetNode x:
                Prepare(x.lefts, x.rest, x.rights);
                break;
        }
    }

    void Prepare(Node[] lefts, Node rest, Node[] rights)
    {
        foreach (var x in lefts)
            Prepare(x);
        if (rest != null)
            Prepare(rest);
        foreach (var x in rights)
            Prepare(x);
    }

    /// <summary>For a &amp;. in front of a target: where to go on if the receiver is nil.</summary>
    Label SkipIfNil(Node n, LocalBuilder receiver)
    {
        var skip = g.DefineLabel();
        if ((n.Flags & CallNodeFlags.SAFE_NAVIGATION) != 0)
        {
            L(receiver);
            R("IsNil");
            g.Emit(Brtrue, skip);
        }
        return skip;
    }

    void IvS(string n, LocalBuilder v)
    {
        if (callee?.Temporary is { } object_ && WriteVariable(object_, n, v))
            return;
        K(new IvSite(n));
        Self();
        L(v);
        R("IvSet");
    }

    void Gs(string n, LocalBuilder v)
    {
        UseMatchFor(n);
        Str(n);
        L(v);
        R("GvSet");
        if (Compiler.IsMatchVariable(n))
            KeepMatch();
    }

    void Cs(string n, LocalBuilder v)
    {
        Home();
        Str(n);
        L(v);
        R("CvSet");
    }

    void Destr(LocalBuilder a, Node[] l, Node rest, Node[] r)
    {
        var t = T();
        for (int i = 0; i < l.Length; i++)
        {
            L(a);
            I(i);
            R("ArrAt");
            St(t);
            Assign(l[i], t);
        }
        if (rest != null)
        {
            L(a);
            I(l.Length);
            I(r.Length);
            R("ArrMid");
            St(t);
            Assign(rest, t);
        }
        for (int i = 0; i < r.Length; i++)
        {
            L(a);
            I(l.Length);
            I(i);
            I(r.Length);
            R("ArrPost");
            St(t);
            Assign(r[i], t);
        }
        Fr(t);
    }

    void Multi(MultiWriteNode x, bool used)
    {
        Prepare(x.lefts, x.rest, x.rights);
        if (
            x.rest == null
            && x.value is ArrayNode av
            && av.elements.Length == x.lefts.Length
            && !av.elements.Any(e => e is SplatNode or KeywordHashNode)
            && !x.lefts.Any(l => l is MultiTargetNode)
        )
        {
            var ts = av.elements.Select(ET).ToArray();
            for (int i = 0; i < ts.Length; i++)
                Assign(x.lefts[i], ts[i]);
            if (used)
            {
                Arr(ts.Length, i => L(ts[i]), ts.Select(_ => true).ToArray());
                R("ArrLit");
            }
            Fr(ts);
            return;
        }
        var v = ET(x.value);
        var a = g.DeclareLocal(typeof(RArray));
        L(v);
        R("Masgn");
        St(a);
        Destr(a, x.lefts, x.rest, x.rights);
        if (used)
            L(v);
        Fr(v);
    }

    void OpW(Action load, Node target, string op, Node val)
    {
        load();
        var a = T();
        St(a);
        var b = ET(val);
        Bin(op, a, b, false);
        St(a);
        Assign(target, a);
        L(a);
        Fr(b, a);
    }

    void Lg(Action load, Node target, Node val, bool or)
    {
        var end = g.DefineLabel();
        load();
        var t = T();
        St(t);
        L(t);
        R("Truthy");
        g.Emit(or ? Brtrue : Brfalse, end);
        E(val);
        St(t);
        Assign(target, t);
        g.MarkLabel(end);
        L(t);
        Fr(t);
    }

    void IdxW(Node rc, Node args, Node val, string op, int m)
    {
        var r = ET(rc);
        var a = (args as ArgumentsNode)?.arguments ?? [];
        if (a is not [not (SplatNode or ForwardingArgumentsNode or KeywordHashNode)])
        {
            IdxWN(r, a, val, op, m, rc is SelfNode);
            return;
        }
        var i = ET(a[0]);
        var c = T();
        Aref(r, i, rc is SelfNode);
        St(c);
        var end = g.DefineLabel();
        if (m != 0)
        {
            L(c);
            R("Truthy");
            g.Emit(m == 1 ? Brtrue : Brfalse, end);
        }
        var b = ET(val);
        if (op != null)
            Bin(op, c, b, false);
        else
            L(b);
        St(c);
        Aset(r, i, c, rc is SelfNode);
        g.MarkLabel(end);
        L(c);
        Fr(b, c, i, r);
    }

    /// <summary>The same for any number of arguments.</summary>
    void IdxWN(LocalBuilder r, Node[] args, Node val, string op, int m, bool self)
    {
        var a = g.DeclareLocal(typeof(Value[]));
        Args(args);
        St(a);
        Look("[]", r, self);
        L(r);
        g.Emit(Ldnull);
        L(a);
        Inv(typeof(Code), -1);
        var c = T();
        St(c);
        var end = g.DefineLabel();
        if (m != 0)
        {
            L(c);
            R("Truthy");
            g.Emit(m == 1 ? Brtrue : Brfalse, end);
        }
        var b = ET(val);
        if (op != null)
            Bin(op, c, b, false);
        else
            L(b);
        St(c);
        L(a);
        L(c);
        R("AppArgs");
        St(a);
        Look("[]=", r, self);
        L(r);
        g.Emit(Ldnull);
        L(a);
        Inv(typeof(Code), -1);
        g.Emit(Pop);
        g.MarkLabel(end);
        L(c);
        Fr(b, c, r);
    }

    void AttW(Node at, Node rc, string rd, string wr, Node val, string op, int m)
    {
        var r = ET(rc);
        bool fc = rc is SelfNode;
        var c = T();
        Nl();
        St(c);
        var end = SkipIfNil(at, r);
        Read(rd, r, fc, false, c);
        if (m != 0)
        {
            L(c);
            R("Truthy");
            g.Emit(m == 1 ? Brtrue : Brfalse, end);
        }
        var b = ET(val);
        if (op != null)
            Bin(op, c, b, false);
        else
            L(b);
        St(c);
        Assign(wr, r, fc, c);
        g.MarkLabel(end);
        L(c);
        Fr(b, c, r);
    }

    /// <summary>
    /// Whether this has the same value before and after the to_s of another one: a literal, self, or a local variable that no block or eval can change.
    /// An instance variable does not, since that to_s can be a method of the same object.
    /// </summary>
    bool StaysTheSame(Node n) =>
        n switch
        {
            EmbeddedStatementsNode x => x.statements is null or StatementsNode { body: [] } || x.statements is StatementsNode { body: [var only] } && StaysTheSame(only),
            LocalVariableReadNode x => !At(x.depth).F.ContainsKey(x.name),
            StringNode => true,
            _ => IsConstV(n),
        };

    /// <summary>What goes into a string, unless it is a literal.</summary>
    void Part(Node n, bool changes)
    {
        E(n);
        if (s.Refined)
            RIn("Part");
        if (A && (n is SelfNode || !IsLit(n))) // here the call can suspend, in StrCat it cannot
        {
            g.NeedPlace(); // the statement begins with the array, and the JIT makes one of its own for that
            R("PartAsync");
            g.Emit(Call, Aw);
        }
        // to_s is due before the next part is evaluated: either can change what the other sees. Where neither can, StrCat calls it
        if (n is StringNode || !changes)
            return;
        var t = T();
        var ready = g.DefineLabel();
        St(t);
        L(t);
        R("NeedsText");
        g.Emit(Brfalse, ready);
        L(t);
        R("PartOrFail");
        if (A)
        {
            St(t);
            L(t);
            R("ThrowFailed");
        }
        else
        {
            CheckFailed();
            St(t);
        }
        g.MarkLabel(ready);
        L(t);
        Fr(t);
    }

    void Interp(Node[] ps)
    {
        if (C.enc != "UTF-8")
        {
            // literal parts are in the encoding of the file, and one that is empty gives it to a value that is alone
            if (ps is [not StringNode])
                ps = [new StringNode { Line = ps[0].Line, unescaped = [] }, .. ps];
            Parts(ps, ListNode.Of.RegexpParts);
            Join();
            return;
        }
        if (ps.Length is >= 2 and <= 8)
        {
            FewParts(ps);
            return;
        }
        Parts(ps, ListNode.Of.Strings);
        Join();
    }

    /// <summary>Makes a String of parts without an array for them.</summary>
    void FewParts(Node[] ps)
    {
        // the last ones that stay the same whatever a to_s does
        int fixedFrom = ps.Length;
        while (fixedFrom > 0 && StaysTheSame(ps[fixedFrom - 1]))
            fixedFrom--;
        // over several lines, each to_s is called here, so that an error has the line of its value
        bool manyLines = ps.Any(p => p.Line != ps[0].Line);
        var values = new LocalBuilder[ps.Length];
        for (int i = 0; i < ps.Length; i++)
        {
            if (ps[i] is StringNode)
                continue;
            int at = i;
            Mark(ps[i].Line, ps[i]); // for its to_s, which is called here
            Measure(ps[i], () => Part(ps[at], manyLines || at + 1 < fixedFrom));
            St(values[i] = T());
        }
        Mark(ps[0].Line); // for an error of joining them
        for (int i = 0; i < ps.Length; i++)
            if (ps[i] is StringNode text)
                Kept(text);
            else
                L(values[i]);
        R($"StrCat{ps.Length}OrFail");
        Fr(values.Where(v => v != null).ToArray());
        if (A || ThrowsErrors)
        {
            g.Emit(Dup);
            R("ThrowFailed");
        }
        else
            CheckFailed();
    }

    /// <summary>A literal in "#{}", which the program never gets.</summary>
    void Kept(StringNode n)
    {
        K(new RString(n.unescaped));
        g.Emit(Newobj, VO);
    }

    /// <summary>Makes a String of the array of parts, which calls their to_s.</summary>
    void Join()
    {
        if (A || ThrowsErrors)
        {
            R("StrCat");
            return;
        }
        R("StrCatOrFail");
        CheckFailed();
    }

    void Parts(Node[] ps, ListNode.Of kind) => Listed(ps, kind, (some, list) => SomeParts(some, kind, list, null));

    /// <param name="list">The list that has these.</param>
    /// <param name="to">For a piece, after which others can follow: puts them there, from its place on.</param>
    void SomeParts(Node[] ps, ListNode.Of kind, ListNode list, LocalBuilder to)
    {
        bool piece = to != null;
        bool IsKept(Node n) => kind == ListNode.Of.Strings && n is StringNode;
        // the last ones that stay the same whatever a to_s does
        int fixedFrom = piece ? ps.Length + 1 : ps.Length;
        while (!piece && fixedFrom > 0 && StaysTheSame(ps[fixedFrom - 1]))
            fixedFrom--;
        void One(Node n, int i) =>
            Measure(n, () =>
            {
                if (IsKept(n))
                    Kept((StringNode)n);
                else
                    Part(n, i + 1 < fixedFrom);
            });
        if (piece)
            Fill(ps, list.Start, to, One, IsKept);
        else if (ps.Any(p => p is ListNode))
            InParts(ps, list, One, IsKept);
        else
            Arr(ps.Length, i => One(ps[i], i), ps.Select(IsKept).ToArray());
    }

    /// <summary>An array for elements that pieces put there. They find it in the place for the list.</summary>
    /// <param name="all">Pieces, and maybe elements between them.</param>
    void InParts(Node[] all, ListNode list, Action<Node, int> one, Func<Node, bool> isDirect)
    {
        var to = g.DeclareLocal(typeof(Value[]));
        var v = T();
        I(list.Elements.Length);
        R("ListFor");
        St(v);
        StorePlace(pieces.PlaceFor(list, "value"), v);
        L(v);
        R("ElementsOf");
        St(to);
        Fr(v);
        Fill(all, 0, to, one, isDirect);
        L(to);
    }

    /// <param name="at">Where the first of them goes.</param>
    /// <param name="isDirect">Elements whose code calls nothing.</param>
    void Fill(Node[] all, int at, LocalBuilder to, Action<Node, int> one, Func<Node, bool> isDirect)
    {
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] is ListNode piece)
            {
                piece.Start = at;
                S(piece);
                at += piece.Count;
                continue;
            }
            LocalBuilder v = null;
            if (!isDirect(all[i]))
            {
                one(all[i], i);
                St(v = T());
            }
            L(to);
            I(at++);
            if (v != null)
                L(v);
            else
                one(all[i], i);
            g.Emit(Stelem, V);
            if (v != null)
                Fr(v);
        }
    }

    /// <summary>An array for elements one after the other, of which some are a splat, and for pieces with some of them.</summary>
    void Joined(Node[] all, Action<Node, int> one)
    {
        var l = g.DeclareLocal(typeof(Value[]));
        I(0);
        g.Emit(Newarr, V);
        St(l);
        foreach (var (x, i) in all.Select((x, i) => (x, i)))
        {
            if (x is SplatNode sp)
                E(sp.expression ?? Argument("*"));
            else if (x is ListNode)
                E(x);
            else
                one(x, i);
            var t = T();
            St(t);
            L(l);
            L(t);
            R(x is SplatNode ? "SplatArgs" : x is ListNode ? "JoinArgs" : "AppArgs");
            St(l);
            Fr(t);
        }
        L(l);
    }

    void Arr(int n, Action<int> el, bool[] direct = null)
    {
        var ts = new LocalBuilder[n];
        for (int i = 0; i < n; i++)
            if (direct == null || !direct[i])
            {
                el(i);
                ts[i] = T();
                St(ts[i]);
            }
        I(n);
        g.Emit(Newarr, V);
        for (int i = 0; i < n; i++)
        {
            g.Emit(Dup);
            I(i);
            if (ts[i] != null)
                L(ts[i]);
            else
                el(i);
            g.Emit(Stelem, V);
        }
        Fr(ts.Where(t => t != null).ToArray());
    }

    /// <summary>Reads a parameter of the method around this code, also one without a name.</summary>
    LocalVariableReadNode Argument(string name)
    {
        uint depth = 0;
        for (var q = s; q.Block; q = q.P)
        {
            if (q.Shares)
                continue;
            if (q.F.ContainsKey(name) || (pieces?.Has(q, name) ?? loc.ContainsKey(new(q, name))))
                break; // a block can have a * of its own
            depth++;
        }
        return new LocalVariableReadNode { name = name, depth = depth };
    }

    void Args(Node[] a)
    {
        if (a is [.. var before, ForwardingArgumentsNode])
        {
            var all = Forwarding(before);
            g.Emit(Ldnull);
            L(all);
            R("NamedOrHash");
            return;
        }
        Listed(a, ListNode.Of.Arguments, SomeArgs);
        if (a.Any(x => x is SplatNode or KeywordHashNode))
            R("KwArgs");
    }

    /// <summary>The arguments of a call with `...`, for NamedOrHash.</summary>
    LocalBuilder Forwarding(Node[] before)
    {
        LocalBuilder given = g.DeclareLocal(typeof(Value[])),
            all = g.DeclareLocal(typeof(Value[]));
        if (before.Length == 0)
            g.Emit(Ldnull);
        else
            Args(before);
        St(given);
        var rest = ET(Argument("*fwd"));
        var keywords = ET(Argument("**fwd"));
        L(given);
        L(rest);
        L(keywords);
        R("Forward");
        St(all);
        Fr(keywords, rest);
        return all;
    }

    /// <param name="list">The list that has these, or is divided into them. Null if it cannot be.</param>
    void SomeArgs(Node[] a, ListNode list)
    {
        if (list is { IsPlain: true } && a.Any(x => x is ListNode))
            InParts(a, list, (x, _) => E(x), IsLit);
        else if (a.Any(x => x is SplatNode or KeywordHashNode or ListNode))
            Joined(a, (x, _) => E(x));
        else
            Arr(a.Length, i => E(a[i]), a.Select(IsLit).ToArray());
    }

    /// <summary>
    /// Args for a call. If it has names (Compiler.NamesOf), only their values come with the arguments, and Named has to follow when the method is
    /// known.
    /// </summary>
    void Args(Node[] a, string[] names)
    {
        if (names == null)
        {
            Args(a);
            return;
        }
        if (names == Compiler.NamesForwarded)
        {
            L(Forwarding(a[..^1]));
            return;
        }
        Node[] all = [.. a[..^1], .. ((KeywordHashNode)a[^1]).elements.Select(e => ((AssocNode)e).value)];
        var ts = all.Select(ET).ToArray();
        I(all.Length + 1);
        g.Emit(Newarr, V);
        for (int i = 0; i < ts.Length; i++)
        {
            g.Emit(Dup);
            I(i);
            L(ts[i]);
            g.Emit(Stelem, V);
        }
        Fr(ts);
    }

    /// <summary>With the method on the stack: keeps it, for the arguments that come later.</summary>
    LocalBuilder MethodFor(string[] names)
    {
        if (names == null)
            return null;
        var m = g.DeclareLocal(typeof(Code));
        g.Emit(Dup);
        St(m);
        return m;
    }

    /// <summary>The arguments for the method, made by Args with these names.</summary>
    void ArgsFor(LocalBuilder method, LocalBuilder a, string[] names)
    {
        if (names != null)
            L(method);
        L(a);
        if (names == null)
            return;
        if (names == Compiler.NamesForwarded)
        {
            R("NamedOrHash");
            return;
        }
        K(new KwNames(string.Join(',', names)));
        R("Named");
    }

    static bool IsSmallInteger(Node n) => n is IntegerNode x && x.value >= int.MinValue && x.value <= int.MaxValue;

    static bool IsLit(Node n) =>
        n is NilNode or IntegerNode or FloatNode or SymbolNode or TrueNode or FalseNode or SelfNode;

    /// <summary>A default value that does the same whether it runs before or after others, and that nothing notices.</summary>
    static bool IsHarmless(Node n) =>
        IsLit(n) || n is StringNode or ArrayNode { elements.Length: 0 } or HashNode { elements.Length: 0 };

    /// <summary>For a KeywordHashNode: its Hash is the last element of an Array, not the keywords of a call.</summary>
    const uint InArray = 1u << 31;

    /// <param name="call">Whether these are keywords of a call, where a single **hash keeps more than its elements.</param>
    void Hash(Node[] el, bool kw, bool call = false)
    {
        if (call && el is [AssocSplatNode only])
        {
            E(only.value ?? Argument("**"));
            R("KwOnly");
            return;
        }
        var h = T();
        bool distinct = HasDistinctKeys(el),
            constant = el.Length > 1 && Array.TrueForAll(el, x => x is AssocNode a && IsConstant(a.key, true) && IsConstant(a.value, false));
        var kept = g.DefineLabel();
        FieldBuilder site = null;
        if (constant)
        {
            site = Measures ? null : C.Const(new HashSite());
            var first = g.DefineLabel();
            KeptIn(site);
            R("IsHashKept");
            g.Emit(Brfalse, first);
            KeptIn(site);
            R("HashKept");
            St(h);
            g.Emit(Br, kept);
            g.MarkLabel(first);
        }
        if (el.Length > 0 && Array.TrueForAll(el, x => x is AssocNode))
        {
            I(el.Length);
            R("HashFor");
        }
        else
            R("HashNew");
        St(h);
        Listed(el, ListNode.Of.Pairs, (some, list) =>
        {
            if (some.Any(x => x is ListNode))
                StorePlace(pieces.PlaceFor(list, "value"), h);
            Pairs(some, h, distinct);
        });
        if (constant)
        {
            KeptIn(site);
            L(h);
            R("HashKeep");
        }
        g.MarkLabel(kept);
        L(h);
        if (kw)
            R("KwMark");
        Fr(h);
    }

    /// <summary>Whether this is the same object each time, or as the key of a Hash could be: that has a frozen copy of a String.</summary>
    static bool IsConstant(Node n, bool isKey) =>
        n is NilNode or IntegerNode or FloatNode or SymbolNode or TrueNode or FalseNode || n is StringNode s && (isKey || (s.Flags & StringFlags.FROZEN) != 0);

    /// <summary>Whether all keys are Symbols and small Integers, and no two are the same.</summary>
    bool HasDistinctKeys(Node[] pairs)
    {
        var seen = new HashSet<object>();
        return Array.TrueForAll(pairs, x => x is AssocNode { key: var k } && (k is SymbolNode s ? seen.Add(Nm(s)) : IsSmallInteger(k) && seen.Add((long)((IntegerNode)k).value)));
    }

    void Pairs(Node[] all, LocalBuilder h, bool distinct = false)
    {
        foreach (var e in all)
        {
            if (e is ListNode)
                S(e);
            else
                Measure(e, () => Pair(e));
        }
        void Pair(Node e)
        {
            if (e is AssocNode a)
            {
                var k = ET(a.key);
                var v = ET(a.value);
                L(h);
                L(k);
                L(v);
                if (A && !(a.key is StringNode || a.key is not SelfNode && IsLit(a.key)))
                {
                    Label plain = g.DefineLabel(),
                        end = g.DefineLabel();
                    L(k);
                    R("HashesInRuby");
                    g.Emit(Brfalse, plain);
                    R("HashPutAsync");
                    g.Emit(Call, Aw);
                    g.Emit(Pop);
                    g.Emit(Br, end);
                    g.MarkLabel(plain);
                    R("HashPut");
                    g.MarkLabel(end);
                }
                else
                    R(distinct ? "HashAdd" : "HashPut");
                Fr(v, k);
            }
            else
            {
                var v = ET(((AssocSplatNode)e).value ?? Argument("**"));
                L(h);
                L(v);
                R("HashMerge");
                Fr(v);
            }
        }
    }

    void CPW(ConstantPathNode t, Node val, string op, int m)
    {
        var p = T();
        if (t.parent == null)
        {
            R("TopConsts");
        }
        else
            E(t.parent);
        St(p);
        var cur = T();
        L(p);
        Str(t.name);
        R(m == 1 ? "ConstTry" : "ConstAt");
        St(cur);
        var end = g.DefineLabel();
        if (m != 0)
        {
            L(cur);
            R("Truthy");
            g.Emit(m == 1 ? Brtrue : Brfalse, end);
        }
        var b = ET(val);
        if (op != null)
            Bin(op, cur, b, false);
        else
            L(b);
        St(cur);
        L(p);
        Str(t.name);
        L(cur);
        Place(t);
        R("ConstWriteAt");
        g.MarkLabel(end);
        L(cur);
        Fr(b, cur, p);
    }

    /// <summary>Gets what the error says about the failed comparison, if there is only one pattern. Otherwise null.</summary>
    LocalBuilder mismatch;

    void PatWhy(Node n, LocalBuilder v, Label no, LocalBuilder why)
    {
        var outer = mismatch;
        mismatch = why;
        Pat(n, v, no);
        mismatch = outer;
    }

    void NoPat(LocalBuilder v, LocalBuilder why)
    {
        L(v);
        if (why != null)
            L(why);
        else
            Nl();
        R("NoPatWhy");
        if (why != null)
            Fr(why);
    }

    /// <summary>Goes to no if the bool on the stack is not what the pattern needs.</summary>
    /// <param name="message">The text for the error, see RT.PatMiss.</param>
    void Need(bool wanted, Label no, string message, LocalBuilder a = null, LocalBuilder b = null)
    {
        if (mismatch == null)
        {
            g.Emit(wanted ? Brfalse : Brtrue, no);
            return;
        }
        var ok = g.DefineLabel();
        g.Emit(wanted ? Brtrue : Brfalse, ok);
        Missed(message, a, b);
        g.Emit(Br, no);
        g.MarkLabel(ok);
    }

    void Missed(string message, LocalBuilder a, LocalBuilder b)
    {
        if (mismatch == null)
            return;
        Str(message);
        foreach (var x in new[] { a, b })
            if (x == null)
                Nl();
            else
                L(x);
        R("PatMiss");
        St(mismatch);
    }

    void Guard(Node condition, bool wanted, Label no)
    {
        var failed = g.DefineLabel();
        var ok = g.DefineLabel();
        Cond(condition, wanted ? failed : ok);
        if (wanted)
            g.Emit(Br, ok);
        g.MarkLabel(failed);
        Missed("guard clause does not return true", null, null);
        g.Emit(Br, no);
        g.MarkLabel(ok);
    }

    void Pat(Node n, LocalBuilder v, Label no)
    {
        switch (n)
        {
            case ParenthesesNode p:
                Pat(p.body, v, no);
                break;
            case StatementsNode { body.Length: 1 } q:
                Pat(q.body[0], v, no);
                break;
            case IfNode x:
                Pat(x.statements, v, no);
                Guard(x.predicate, true, no);
                break;
            case UnlessNode x:
                Pat(x.statements, v, no);
                Guard(x.predicate, false, no);
                break;
            case LocalVariableTargetNode or MultiTargetNode:
                Assign(n, v);
                break;
            case ImplicitNode x:
                Pat(x.value, v, no);
                break;
            case CapturePatternNode x:
                Pat(x.value, v, no);
                Assign(x.target, v);
                break;
            case AlternationPatternNode x:
            {
                var alt = g.DefineLabel();
                var ok = g.DefineLabel();
                Pat(x.left, v, alt);
                g.Emit(Br, ok);
                g.MarkLabel(alt);
                Pat(x.right, v, no);
                g.MarkLabel(ok);
                break;
            }
            case PinnedVariableNode x:
                PEq(x.variable, v, no);
                break;
            case PinnedExpressionNode x:
                PEq(x.expression, v, no);
                break;
            case ArrayPatternNode x:
            {
                PConst(x.constant, v, no);
                var a = g.DeclareLocal(typeof(RArray));
                PatArr(v, a, x.requireds.Length + x.posts.Length, x.rest != null, no);
                var t = T();
                for (int i = 0; i < x.requireds.Length; i++)
                {
                    L(a);
                    I(i);
                    R("ArrAt");
                    St(t);
                    Pat(x.requireds[i], t, no);
                }
                if (x.rest is SplatNode { expression: { } e })
                {
                    L(a);
                    I(x.requireds.Length);
                    I(x.posts.Length);
                    R("ArrMid");
                    St(t);
                    Assign(e, t);
                }
                for (int i = 0; i < x.posts.Length; i++)
                {
                    L(a);
                    I(x.requireds.Length);
                    I(i);
                    I(x.posts.Length);
                    R("ArrPost");
                    St(t);
                    Pat(x.posts[i], t, no);
                }
                Fr(t);
                break;
            }
            case FindPatternNode x:
            {
                PConst(x.constant, v, no);
                var a = g.DeclareLocal(typeof(RArray));
                var i = g.DeclareLocal(typeof(int));
                int k = x.requireds.Length;
                PatArr(v, a, k, true, no);
                I(0);
                St(i);
                var top = g.DefineLabel();
                var nx = g.DefineLabel();
                var ok = g.DefineLabel();
                g.MarkLabel(top);
                L(i);
                I(k);
                g.Emit(Add);
                L(a);
                R("ArrLen");
                g.Emit(Cgt);
                Need(false, no, "{0} does not match to find pattern", v);
                var t = T();
                for (int j = 0; j < k; j++)
                {
                    L(a);
                    L(i);
                    I(j);
                    g.Emit(Add);
                    R("ArrAt");
                    St(t);
                    Pat(x.requireds[j], t, nx);
                }
                if (x.left is SplatNode { expression: { } e })
                {
                    L(a);
                    I(0);
                    L(a);
                    R("ArrLen");
                    L(i);
                    g.Emit(Sub);
                    R("ArrMid");
                    St(t);
                    Assign(e, t);
                }
                if (x.right is SplatNode { expression: { } e2 })
                {
                    L(a);
                    L(i);
                    I(k);
                    g.Emit(Add);
                    I(0);
                    R("ArrMid");
                    St(t);
                    Assign(e2, t);
                }
                Fr(t);
                g.Emit(Br, ok);
                g.MarkLabel(nx);
                L(i);
                I(1);
                g.Emit(Add);
                St(i);
                g.Emit(Br, top);
                g.MarkLabel(ok);
                break;
            }
            case HashPatternNode x:
            {
                PConst(x.constant, v, no);
                var h = T();
                var keys = x.elements.OfType<AssocNode>().Select(e => Nm(e.key)).ToArray();
                L(v);
                Arr(keys.Length, i => Sym(keys[i]), keys.Select(_ => true).ToArray());
                bool all = x.rest is AssocSplatNode { value: not null } or NoKeywordsParameterNode || keys.Length == 0 && x.rest == null;
                I(all ? 1 : 0);
                RIn("PatHash");
                St(h);
                L(h);
                R("IsNil");
                Need(false, no, "{0} does not respond to #deconstruct_keys", v);
                var t = T();
                foreach (var e in x.elements.OfType<AssocNode>())
                {
                    L(h);
                    Str(Nm(e.key));
                    g.Emit(Ldloca, t);
                    R("PatKey");
                    if (mismatch == null)
                        g.Emit(Brfalse, no);
                    else
                    {
                        var found = g.DefineLabel();
                        g.Emit(Brtrue, found);
                        Sym(Nm(e.key));
                        St(t);
                        Missed("key not found: {1}", h, t);
                        g.Emit(Br, no);
                        g.MarkLabel(found);
                    }
                    if (e.value is ImplicitNode { value: LocalVariableTargetNode lt })
                        Assign(lt, t);
                    else if (e.value != null)
                        Pat(e.value, t, no);
                }
                if (x.rest is AssocSplatNode { value: { } rv })
                {
                    L(h);
                    Arr(keys.Length, i => Sym(keys[i]), keys.Select(_ => true).ToArray());
                    R("PatRest");
                    St(t);
                    Assign(rv, t);
                }
                else if (
                    x.rest is NoKeywordsParameterNode
                    || x.elements.Length == 0 && x.rest == null
                )
                {
                    L(h);
                    I(keys.Length);
                    R("PatOnly");
                    if (keys.Length > 0 && mismatch != null)
                    {
                        L(h);
                        Arr(keys.Length, i => Sym(keys[i]), keys.Select(_ => true).ToArray());
                        R("PatRest");
                        St(t);
                    }
                    Need(true, no, keys.Length > 0 ? "rest of {0} is not empty" : "{0} is not empty", keys.Length > 0 ? t : h);
                }
                Fr(t, h);
                break;
            }
            default:
                PEq(n, v, no);
                break;
        }
    }

    /// <summary>What deconstruct returned for the subject of a case, which only the first pattern asks for.</summary>
    readonly Dictionary<LocalBuilder, LocalBuilder> deconstructed = new();

    LocalBuilder Keep(LocalBuilder v)
    {
        var kept = deconstructed[v] = T();
        Nl();
        St(kept);
        return kept;
    }

    /// <summary>Puts the elements of v into a, if there are as many as the pattern wants.</summary>
    void PatArr(LocalBuilder v, LocalBuilder a, int count, bool more, Label no)
    {
        if (!deconstructed.TryGetValue(v, out var kept) && mismatch != null)
        {
            kept = T();
            Nl();
            St(kept);
        }
        L(v);
        if (kept != null)
        {
            g.Emit(Ldloca, kept);
            if (s.Refined)
                Refs();
            else
                g.Emit(Ldnull);
            R("Deconstruct");
            St(a);
            L(a);
        }
        I(count);
        I(more ? 1 : 0);
        if (kept != null)
            R("PatFits");
        else
        {
            RIn("PatArr");
            St(a);
            L(a);
        }
        Need(true, no, $"{{0}} length mismatch (given {{size}}, expected {count}{(more ? "+" : "")})", v, kept);
    }

    void PConst(Node c, LocalBuilder v, Label no)
    {
        if (c != null)
            PEq(c, v, no);
    }

    void PEq(Node c, LocalBuilder v, Label no)
    {
        var t = ET(c);
        L(t);
        L(v);
        Compare("CaseEq");
        Need(true, no, "{0} === {1} does not return true", t, v);
        Fr(t);
    }

    // ---- control flow
    static readonly Dictionary<string, string> Cmp = new()
    {
        ["<"] = "Lt",
        ["<="] = "Le",
        [">"] = "Gt",
        [">="] = "Ge",
        ["=="] = "Eq",
        ["!="] = "Ne",
    };
    static readonly Dictionary<string, string> Ari = new()
    {
        ["+"] = "Add",
        ["-"] = "Sub",
        ["*"] = "Mul",
        ["/"] = "Div",
        ["%"] = "Mod",
        ["&"] = "And",
        ["|"] = "Or",
        ["^"] = "Xor",
        ["<<"] = "Shl",
        [">>"] = "Shr",
    };

    /// <summary>An Integer literal in a flip-flop stands for a line number of the input.</summary>
    static Node Bound(Node n) =>
        n is not IntegerNode ? n
        : new CallNode
        {
            Line = n.Line,
            Col = n.Col,
            EndCol = n.EndCol,
            receiver = n,
            name = "==",
            arguments = new ArgumentsNode { arguments = [new GlobalVariableReadNode { name = "$." }] },
        };

    /// <summary>Whether ! in front of this can only be the one of BasicObject, unless true, false or nil have their own.</summary>
    static bool IsPlainNot(Node n) =>
        n switch
        {
            ParenthesesNode { body: StatementsNode { body: [var x] } } => IsPlainNot(x),
            AndNode x => IsPlainNot(x.left) && IsPlainNot(x.right),
            OrNode x => IsPlainNot(x.left) && IsPlainNot(x.right),
            CallNode { receiver: not null, block: null } x => Cmp.ContainsKey(x.name) || x.name is "nil?" or "is_a?" or "==" or "!=",
            DefinedNode => true,
            _ => false,
        };

    void Cond(Node n, Label no)
    {
        Announce(n);
        Condition(n, no);
        announced = null;
    }

    void Condition(Node n, Label no)
    {
        Arrive(n);
        if (typed is { IsTyped: true } && TypedCondition(n, no))
            return;
        if (n is ParenthesesNode p && p.body is StatementsNode { body.Length: 1 } q)
        {
            Cond(q.body[0], no);
            return;
        }
        if (n is AndNode a)
        {
            Cond(a.left, no);
            Cond(a.right, no);
            return;
        }
        if (n is OrNode o)
        {
            var alt = g.DefineLabel();
            var ok = g.DefineLabel();
            Cond(o.left, alt);
            g.Emit(Br, ok);
            g.MarkLabel(alt);
            Cond(o.right, no);
            g.MarkLabel(ok);
            return;
        }
        if (n is TrueNode)
            return;
        if (n is CallNode { name: "!", receiver: { } nr, Reported: false } && !s.Refined && (C.File == FrameInfo.Prelude || IsPlainNot(nr)))
        {
            var ok = g.DefineLabel();
            Cond(nr, ok);
            g.Emit(Br, no);
            g.MarkLabel(ok);
            return;
        }
        if (
            n
                is CallNode
                {
                    receiver: not null,
                    block: null,
                    arguments: ArgumentsNode { arguments.Length: 1 } ar,
                    Reported: false
                } c
            && Cmp.TryGetValue(c.name, out var op)
            && ar.arguments[0] is not (SplatNode or KeywordHashNode)
            && (c.Flags & CallNodeFlags.SAFE_NAVIGATION) == 0
        )
        {
            var x = ET(c.receiver);
            var y = ET(ar.arguments[0]);
            var l1 = g.DefineLabel();
            var l2 = g.DefineLabel();
            var ok = g.DefineLabel();
            Mark(c.MsgLine != 0 ? c.MsgLine : c.Line);
            int outer = g.Node;
            g.Node = c.Id;
            IfRefined(l2);
            L(x);
            L(y);
            Fits("BothFix");
            g.Emit(Brfalse, l1);
            L(x);
            L(y);
            R(op + "Fix");
            g.Emit(Brfalse, no);
            g.Emit(Br, ok);
            g.MarkLabel(l1);
            L(x);
            L(y);
            Fits("BothNum");
            g.Emit(Brfalse, l2);
            L(x);
            L(y);
            R(op + "Flo");
            g.Emit(Brfalse, no);
            g.Emit(Br, ok);
            g.MarkLabel(l2);
            Look(c.name, x, c.receiver is SelfNode);
            L(x);
            g.Emit(Ldnull);
            L(y);
            Inv(typeof(Code), 1);
            R("Truthy");
            g.Emit(Brfalse, no);
            g.Node = outer;
            g.MarkLabel(ok);
            Fr(y, x);
            return;
        }
        E(n);
        R("Truthy");
        g.Emit(Brfalse, no);
    }

    /// <summary>If nobody uses the value.</summary>
    void If(Node of, Node p, Node then, Node otherwise)
    {
        Label no = g.DefineLabel(),
            end = g.DefineLabel();
        Cond(p, no);
        CountBranch(of, 0);
        S(then);
        g.Emit(Br, end);
        g.MarkLabel(no);
        CountBranch(of, 1);
        S(otherwise);
        g.MarkLabel(end);
    }

    void If(Node of, Node p, Node a, Node b, bool neg)
    {
        var no = g.DefineLabel();
        var end = g.DefineLabel();
        var t = T();
        Cond(p, no);
        CountBranch(of, 0);
        E(neg ? b : a);
        St(t);
        g.Emit(Br, end);
        g.MarkLabel(no);
        CountBranch(of, 1);
        E(neg ? a : b);
        St(t);
        g.MarkLabel(end);
        L(t);
        Fr(t);
    }

    void Loop(Node loop, Node p, Node body, bool until, bool post)
    {
        LocalBuilder result = null;
        Twice(loop, null, () => result = LoopOnce(loop, p, body, until, post));
        L(result);
        FreeShared(result);
    }

    /// <summary>Returns where the value is.</summary>
    LocalBuilder LoopOnce(Node loop, Node p, Node body, bool until, bool post)
    {
        var c = new Ctx
        {
            Loop = true,
            Brk = g.DefineLabel(),
            Nxt = g.DefineLabel(),
            Redo = g.DefineLabel(),
            Res = Shared(loop, "result"),
        };
        Nl();
        St(c.Res);
        cx.Add(c);
        var top = g.DefineLabel();
        if (!post)
            g.Emit(Br, c.Nxt);
        g.MarkLabel(top);
        g.MarkLabel(c.Redo);
        if (MayBeEndless(p, until))
            KeepAllVariables();
        Poll();
        CountBranch(loop, 0);
        if (body != null)
            S(body);
        g.MarkLabel(c.Nxt);
        var stop = g.DefineLabel();
        var go = g.DefineLabel();
        if (until)
        {
            Cond(p, top);
        }
        else
        {
            Cond(p, stop);
            g.Emit(Br, top);
            g.MarkLabel(stop);
        }
        cx.RemoveAt(cx.Count - 1);
        g.MarkLabel(c.Brk);
        return c.Res;
    }

    void Case(CaseNode x)
    {
        var end = g.DefineLabel();
        var res = T();
        var p = x.predicate != null ? ET(x.predicate) : null;
        var groups = pieces?.Divided(x);
        if (groups != null && p != null)
            StorePlace(pieces.PlaceFor(x, "value"), p);
        var runs = p == null || s.Refined ? [] : LiteralRun.In(groups ?? x.conditions);
        var bodies = new Dictionary<Node, Label>(); // of the branches in the runs, and the calls of pieces there
        var after = new Dictionary<Node, Label>();
        var last = g.DefineLabel();
        foreach (var b in groups ?? x.conditions)
            if (b is WhenNode w)
                Measure(w, () => When(w));
            else
            {
                if (after.TryGetValue(b, out var here))
                    g.MarkLabel(here);
                if (runs.Count > 0 && LiteralRun.ValuesIn(b).FirstOrDefault() is { } first && runs.TryGetValue(first, out var run))
                    Jump(run);
                g.MarkLabel(Body(b));
                Branches(b, x, res, end);
            }
        void When(WhenNode w)
        {
            var body = Body(w);
            var nx = g.DefineLabel();
            foreach (var c in w.conditions)
            {
                var no = g.DefineLabel();
                if (after.TryGetValue(c, out var here))
                    g.MarkLabel(here);
                if (runs.TryGetValue(c, out var run))
                    Jump(run);
                if (c is SplatNode sp)
                {
                    var t = ET(sp.expression);
                    L(t);
                    if (p == null)
                        R("AnyTruthy");
                    else
                    {
                        L(p);
                        Compare("CaseSplat");
                    }
                    g.Emit(Brfalse, no);
                    Fr(t);
                }
                else if (p == null)
                    Cond(c, no);
                else
                {
                    var t = ET(c);
                    L(t);
                    L(p);
                    Compare("CaseEq");
                    g.Emit(Brfalse, no);
                    Fr(t);
                }
                g.Emit(Br, body);
                g.MarkLabel(no);
            }
            g.Emit(Br, nx);
            g.MarkLabel(body);
            CountBranch(w, 0);
            E(w.statements);
            St(res);
            g.Emit(Br, end);
            g.MarkLabel(nx);
        }
        Label Body(Node w) => bodies.TryGetValue(w, out var l) ? l : bodies[w] = g.DefineLabel();
        // goes to the right branch, or on with comparing if RT.FindCase cannot tell
        void Jump(LiteralRun run)
        {
            K(Measures ? "" : new CaseTable(CaseTable.Describe(run.Values.Select(ValueOf))));
            L(p);
            R("FindCase");
            var none = run.Next == null ? last : after[run.Next] = g.DefineLabel();
            g.Emit(Switch, [.. run.Branches.Select(Body), none]);
        }
        object ValueOf(Node n) =>
            n switch
            {
                IntegerNode i => (long)i.value,
                SymbolNode => Nm(n),
                _ => (((StringNode)n).unescaped, EncodingOf((StringNode)n)),
            };
        g.MarkLabel(last);
        CountBranch(x, 0);
        E(x.else_clause);
        St(res);
        g.MarkLabel(end);
        L(res);
        if (p != null)
            Fr(p);
        Fr(res);
    }

    void Begin(BeginNode x)
    {
        if (x.ensure_clause is EnsureNode en)
        {
            Ensure(() => Inner(x), en.statements);
            return;
        }
        Inner(x);
    }

    void Inner(BeginNode x)
    {
        if (x.rescue_clause == null)
        {
            E(x.statements);
            return;
        }
        Rescue(() => E(x.statements), (RescueNode)x.rescue_clause, null, x.else_clause);
    }

    void Ensure(Action body, Node ens)
    {
        var c = new Ctx
        {
            Ens = true,
            Entry = g.DefineLabel(),
            Pend = g.DeclareLocal(typeof(int)),
        };
        var ex = g.DeclareLocal(typeof(Exception));
        var res = T();
        var outer = SaveError();
        I(0);
        St(c.Pend);
        g.Emit(Ldnull);
        St(ex);
        c.Caught = ex;
        cx.Add(c);
        g.BeginExceptionBlock();
        body();
        St(res);
        g.Emit(Leave, c.Entry);
        g.BeginCatchBlock(typeof(Exception));
        St(ex);
        g.Emit(Leave, c.Entry);
        g.EndExceptionBlock();
        cx.RemoveAt(cx.Count - 1);
        Arrivals(c);
        g.MarkLabel(c.Entry);
        var sv = T();
        L(ret);
        St(sv);
        if (ens != null)
        {
            var failed = g.DefineLabel();
            L(ex);
            g.Emit(Brfalse, failed);
            L(ex);
            L(outer);
            R("SetErrorOrRestore");
            g.MarkLabel(failed);
            cx.Add(new Ctx { Outer = outer });
            S(ens);
            cx.RemoveAt(cx.Count - 1);
        }
        L(sv);
        St(ret);
        Fr(sv);
        GoOn(ex);
        for (int i = 0; i < c.J.Count; i++)
        {
            var nx = g.DefineLabel();
            L(c.Pend);
            I(i + 1);
            g.Emit(Bne_Un, nx);
            JumpOut(c.J[i].Item1, c.J[i].Item2, c.J[i].Item3);
            g.MarkLabel(nx);
        }
        L(res);
        Fr(res, outer);
    }

    /// <summary>Tells TracePoint that a rescue has taken an exception, at the line of the first statement in it as in CRuby.</summary>
    void Rescued(LocalBuilder error, Node rescue, Node first)
    {
        if (C.InPrelude) // what Boule's own methods do inside is nobody's event
            return;
        while (first is StatementsNode { body.Length: > 0 } or BeginNode { statements: not null })
            first = first is StatementsNode x ? x.body[0] : ((BeginNode)first).statements;
        Mark((first ?? rescue).Line);
        L(error);
        R("Rescued");
        Mark(rescue.Line);
    }

    void Rescue(Action body, RescueNode rn, Node mod, Node els)
    {
        var outer = SaveError();
        var rty = new Ctx { Rty = true, Entry = g.DefineLabel(), Outer = outer };
        var ex = g.DeclareLocal(typeof(Exception));
        var res = T();
        var handled = g.DefineLabel();
        var H = g.DefineLabel();
        var El = g.DefineLabel();
        var end = g.DefineLabel();
        g.MarkLabel(rty.Entry);
        var taker = new Ctx { Caught = ex, Entry = H };
        cx.Add(taker);
        g.BeginExceptionBlock();
        body();
        St(res);
        g.Emit(Leave, El);
        g.BeginCatchBlock(typeof(Exception));
        St(ex);
        g.Emit(Leave, H);
        g.EndExceptionBlock();
        cx.RemoveAt(cx.Count - 1);
        Arrivals(taker);
        g.MarkLabel(H);
        cx.Add(rty);
        if (!A && !ThrowsErrors) // ExcVal would throw it
        {
            var error = g.DefineLabel();
            L(ex);
            R("IsThrow");
            g.Emit(Brfalse, error);
            GoOn(ex);
            g.MarkLabel(error);
        }
        var ev = T();
        L(ex);
        R("ExcVal");
        St(ev);
        if (mod != null)
        {
            var no = g.DefineLabel();
            L(ev);
            R("IsStdErr");
            g.Emit(Brfalse, no);
            Rescued(ev, mod, mod);
            E(mod);
            St(res);
            g.Emit(Br, handled);
            g.MarkLabel(no);
        }
        for (var r = rn; r != null; r = (RescueNode)r.subsequent)
        {
            var hit = g.DefineLabel();
            var no = g.DefineLabel();
            if (r.exceptions.Length == 0)
            {
                L(ev);
                R("IsStdErr");
                g.Emit(Brtrue, hit);
            }
            foreach (var c in r.exceptions)
            {
                var t = ET(c is SplatNode sp ? sp.expression : c);
                if (c is SplatNode)
                {
                    L(t);
                    R("ToA");
                    g.Emit(Newobj, VO);
                    St(t);
                }
                L(t);
                L(ev);
                RIn("RescueMatch");
                g.Emit(Brtrue, hit);
                Fr(t);
            }
            g.Emit(Br, no);
            g.MarkLabel(hit);
            Rescued(ev, r, r.reference == null ? r.statements : null);
            if (r.reference != null)
                Assign(r.reference, ev);
            E(r.statements);
            St(res);
            g.Emit(Br, handled);
            g.MarkLabel(no);
        }
        GoOn(ex);
        g.MarkLabel(handled);
        RestoreError(outer);
        g.Emit(Br, end);
        cx.RemoveAt(cx.Count - 1);
        g.MarkLabel(El);
        if (els != null)
        {
            E(els);
            St(res);
        }
        g.MarkLabel(end);
        L(res);
        Fr(ev, res, outer);
    }

    void Open(Node x, Node path, string name, Node sup, Node body, bool mod)
    {
        var c = C.Class(x, "class_" + name, null, body, typeof(M0)).Item2;
        var par = (path as ConstantPathNode)?.parent;
        LocalBuilder p = par != null ? ET(par) : null;
        if (path is ConstantPathNode { parent: null })
        {
            p = T();
            R("TopConsts");
            St(p);
        }
        LocalBuilder sv = sup != null ? ET(sup) : null;
        g.Emit(Newobj, c);
        if (p != null)
            L(p);
        else
            Nl();
        I(p != null ? 1 : 0);
        Home();
        Str(name);
        if (sv != null)
            L(sv);
        else
            Nl();
        I(sv != null ? 1 : 0);
        I(mod ? 1 : 0);
        Place(x);
        R("OpenClassAt");
        Home();
        R("RunBody");
        if (p != null)
            Fr(p);
        if (sv != null)
            Fr(sv);
        LeaveBody(body, false);
    }

    void Defd(Node v)
    {
        void O(string x)
        {
            Str(x);
            R("StrV");
        }
        void If(Action t, string x)
        {
            var no = g.DefineLabel();
            var end = g.DefineLabel();
            var r = T();
            t();
            g.Emit(Brfalse, no);
            O(x);
            St(r);
            g.Emit(Br, end);
            g.MarkLabel(no);
            Nl();
            St(r);
            g.MarkLabel(end);
            L(r);
            Fr(r);
        }
        // The code can go to the label for nil.
        void Safe(Action<Label> a)
        {
            var r = T();
            var no = g.DefineLabel();
            var done = g.DefineLabel();
            var outer = SaveError();
            var ex = g.DeclareLocal(typeof(Exception));
            var h = g.DefineLabel();
            var end = g.DefineLabel();
            var c = new Ctx { Caught = ex, Entry = h };
            cx.Add(c);
            g.BeginExceptionBlock();
            a(no);
            St(r);
            g.Emit(Br, done);
            g.MarkLabel(no);
            Nl();
            St(r);
            g.MarkLabel(done);
            g.Emit(Leave, end);
            g.BeginCatchBlock(typeof(Exception));
            St(ex);
            g.Emit(Leave, h);
            g.EndExceptionBlock();
            cx.RemoveAt(cx.Count - 1);
            Arrivals(c);
            g.MarkLabel(h);
            L(ex);
            R("ExcVal");
            g.Emit(Pop);
            RestoreError(outer);
            Nl();
            St(r);
            g.MarkLabel(end);
            L(r);
            Fr(r, outer);
        }
        // Goes to no if something in n is not defined.
        void Check(Node n, Label no)
        {
            switch (n)
            {
                case ArgumentsNode or ArrayNode or HashNode or KeywordHashNode or AssocNode or AssocSplatNode:
                    n.Kids(x => Check(x, no));
                    break;
                case SplatNode { expression: { } x }:
                    Check(x, no);
                    break;
                case ImplicitNode x:
                    Check(x.value, no);
                    break;
                case BlockArgumentNode:
                    break;
                default:
                    Defd(n);
                    R("Truthy");
                    g.Emit(Brfalse, no);
                    break;
            }
        }
        // The value of a receiver, every call in it made once. Goes to no if something in it is not defined.
        LocalBuilder Receiver(Node n, Label no)
        {
            if (n is not CallNode { receiver: not null } x)
            {
                Check(n, no);
                return ET(n);
            }
            var from = Receiver(x.receiver, no);
            if (x.arguments != null)
                Check(x.arguments, no);
            Responds(from, x);
            g.Emit(Brfalse, no);
            var call = new CallNode
            {
                Line = x.Line,
                MsgLine = x.MsgLine,
                Flags = x.Flags,
                receiver = new HeldNode { Line = x.receiver.Line, Value = from },
                name = x.name,
                arguments = x.arguments,
                block = x.block,
            };
            C.Counts?.StandsFor(call, x);
            var value = ET(call);
            Fr(from);
            return value;
        }
        void Responds(LocalBuilder r, CallNode x)
        {
            L(r);
            Str(x.name);
            if (s.Refined)
            {
                I(0);
                RIn("DefdM");
            }
            else
            {
                Self();
                R("MethodDefined");
            }
        }
        switch (v)
        {
            case null:
                O("nil");
                break;
            case ParenthesesNode { body: StatementsNode { body.Length: 1 } pb } when (v.Flags & ParenthesesNodeFlags.MULTIPLE_STATEMENTS) == 0:
                Defd(pb.body[0]);
                break;
            case ParenthesesNode { body: null }:
            case BeginNode { statements: null, rescue_clause: null, else_clause: null, ensure_clause: null }:
                O("nil");
                break;
            case BeginNode { statements: StatementsNode { body: [var only] }, rescue_clause: null, else_clause: null, ensure_clause: null }:
                Defd(only);
                break;
            case CallNode { block: BlockNode } or SuperNode { block: BlockNode } or ForwardingSuperNode { block: BlockNode }:
                O("expression");
                break;
            case TrueNode:
                O("true");
                break;
            case FalseNode:
                O("false");
                break;
            case NilNode:
                O("nil");
                break;
            case ConstantPathNode x when x.parent == null:
                If(
                    () =>
                    {
                        R("TopConsts");
                        Str(x.name);
                        R("ConstAtDefined");
                    },
                    "constant"
                );
                break;
            case ConstantPathNode x:
                Safe(no =>
                {
                    var from = Receiver(x.parent, no);
                    L(from);
                    Str(x.name);
                    R("ConstAtDefined");
                    Fr(from);
                    g.Emit(Brfalse, no);
                    O("constant");
                });
                break;
            case NumberedReferenceReadNode or BackReferenceReadNode:
                If(
                    () =>
                    {
                        E(v);
                        R("Truthy");
                    },
                    "global-variable"
                );
                break;
            case ClassVariableReadNode x:
                If(
                    () =>
                    {
                        Home();
                        Str(x.name);
                        R("CvDef");
                    },
                    "class variable"
                );
                break;
            case ArrayNode or HashNode:
                Safe(no =>
                {
                    Check(v, no);
                    O("expression");
                });
                break;
            case CallNode { receiver: null } x when x.arguments != null:
                Safe(no =>
                {
                    Check(x.arguments, no);
                    Self();
                    Str(x.name);
                    I(1);
                    RIn("DefdM");
                    g.Emit(Brfalse, no);
                    O("method");
                });
                break;
            case CallNode { receiver: not null } x:
                Safe(no =>
                {
                    var from = Receiver(x.receiver, no);
                    if (x.arguments != null)
                        Check(x.arguments, no);
                    Responds(from, x);
                    Fr(from);
                    g.Emit(Brfalse, no);
                    O("method");
                });
                break;
            case LocalVariableReadNode:
                O("local-variable");
                break;
            case InstanceVariableReadNode x:
                If(
                    () =>
                    {
                        Self();
                        Str(x.name);
                        R("IvDef");
                    },
                    "instance-variable"
                );
                break;
            case ConstantReadNode x:
                If(
                    () =>
                    {
                        Home();
                        Str(x.name);
                        R("ConstDef");
                    },
                    "constant"
                );
                break;
            case CallNode { receiver: null } x:
                If(
                    () =>
                    {
                        Self();
                        Str(x.name);
                        I(1);
                        RIn("DefdM");
                    },
                    "method"
                );
                break;
            case YieldNode:
                If(Blk, "yield");
                break;
            case SelfNode:
                O("self");
                break;
            case SuperNode or ForwardingSuperNode:
                If(
                    () =>
                    {
                        Self();
                        Home();
                        R("SuperDef");
                    },
                    "super"
                );
                break;
            case GlobalVariableReadNode x:
                If(
                    () =>
                    {
                        UseMatchFor(x.name);
                        Str(x.name);
                        R("GvDef");
                    },
                    "global-variable"
                );
                break;
            default:
                O(v.GetType().Name.EndsWith("WriteNode") ? "assignment" : "expression");
                break;
        }
    }

    // ---- calls
    readonly HashSet<Node> visible = new(), // calls whose result goes through DefinedHere
        attributes = new(); // and those for AttributesHere

    /// <summary>What prelude.rb asks an object of the program to do. All its other calls are its own business; see Site.Core.</summary>
    static readonly HashSet<string> AskedOf =
    [
        "each",
        "==",
        "!=",
        "===",
        "=~",
        "<=>",
        "eql?",
        "hash",
        "succ",
        "match",
        "write",
        "to_s",
        "inspect",
        "respond_to?",
        "instance_exec",
    ];

    // ---- $~ and $_

    /// <summary>Whether this code uses a MatchCell.</summary>
    bool HasCell => Compiler.CellHome(s).HasCell;

    /// <summary>Puts it on the stack.</summary>
    void LoadCell()
    {
        LdL(Compiler.Cell, Compiler.CellHome(s));
        if (root.Block) // it may run in another thread
            R("CellHere");
    }

    /// <summary>The body of Proc.Cell.</summary>
    public void ReturnCell(Scope home)
    {
        LoadEnv(home);
        g.Emit(Ldflda, home.F[Compiler.Cell]);
        R("GetSlot");
        g.Emit(Ret);
    }

    void UseMatch()
    {
        if (!HasCell)
            return;
        LoadCell();
        R("UseMatch");
    }

    void UseMatchFor(string variable)
    {
        if (Compiler.IsMatchVariable(variable))
            UseMatch();
    }

    void KeepMatch()
    {
        if (!HasCell)
            return;
        LoadCell();
        R("KeepMatch");
    }

    /// <summary>Whether the call that comes next has to be followed by KeepMatch; null if it cannot need that.</summary>
    LocalBuilder keeps;

    /// <summary>Gives the method on the stack the cell, if it is one that needs it. Inv does the rest.</summary>
    void GiveCell()
    {
        if (keeps != null)
            throw new InvalidOperationException("a call between the lookup and the call of a method");
        if (!HasCell)
            return;
        keeps = g.DeclareLocal(typeof(bool));
        var ready = g.DefineLabel();
        g.Emit(Dup);
        R("NeedsCell");
        St(keeps);
        L(keeps);
        g.Emit(Brfalse, ready);
        g.Emit(Dup);
        LoadCell();
        R("UseCell");
        St(keeps);
        g.MarkLabel(ready);
    }

    /// <summary>CaseEq or CaseSplat, for the pattern and the value on the stack.</summary>
    void Compare(string how)
    {
        if (!A)
        {
            CompareHere(how);
            return;
        }
        LocalBuilder v = T(),
            pattern = T();
        Label here = g.DefineLabel(),
            end = g.DefineLabel();
        int splat = how == "CaseSplat" ? 1 : 0;
        St(v);
        St(pattern);
        L(pattern);
        I(splat);
        R("CaseWaits");
        g.Emit(Brfalse, here);
        L(pattern);
        L(v);
        if (s.Refined)
            Refs();
        else
            g.Emit(Ldnull);
        if (HasCell)
            LoadCell();
        else
            Nl();
        I(splat);
        R("CaseAsync");
        g.Emit(Call, Aw);
        R("Truthy");
        g.Emit(Br, end);
        g.MarkLabel(here);
        L(pattern);
        L(v);
        CompareHere(how);
        g.MarkLabel(end);
        Fr(v, pattern);
    }

    void CompareHere(string how)
    {
        if (!HasCell)
        {
            RIn(how);
            return;
        }
        if (s.Refined)
            Refs();
        else
            g.Emit(Ldnull);
        LoadCell();
        R(how + "For");
    }

    void Look(string n, LocalBuilder r, bool fcall, bool vcall = false, bool fresh = false)
    {
        if (checksCalls)
            CheckStack();
        K(C.File == FrameInfo.Prelude && !AskedOf.Contains(n) ? new Site(n) : new Site(n, fcall, vcall, fresh));
        L(r);
        if (s.Refined)
        {
            Home();
            if (!fcall) // whether it may call a protected method depends on self
                Self();
            R(fcall ? "LookIn" : "LookInFrom");
        }
        else
            LookFrom(fcall);
        if (!Cmp.ContainsKey(n) && !Ari.ContainsKey(n)) // no such operator sets $~
            GiveCell();
    }

    void Send1(string n, LocalBuilder r, LocalBuilder a, bool fc)
    {
        Look(n, r, fc);
        L(r);
        g.Emit(Ldnull);
        L(a);
        Inv(typeof(Code), 1);
    }

    void Bin(string op, LocalBuilder a, LocalBuilder b, bool fc)
    {
        if (Cmp.TryGetValue(op, out var cm))
        {
            Fast(a, b, cm, true, () => Send1(op, a, b, fc));
        }
        else if (Ari.TryGetValue(op, out var ar))
            Fast(a, b, ar, false, () => Send1(op, a, b, fc));
        else
            Send1(op, a, b, fc);
    }

    void Fast(LocalBuilder a, LocalBuilder b, string op, bool cmp, Action slow)
    {
        var l1 = g.DefineLabel();
        var l2 = g.DefineLabel();
        var end = g.DefineLabel();
        var r = T();
        IfRefined(l2);
        L(a);
        L(b);
        Fits("BothFix");
        g.Emit(Brfalse, l1);
        L(a);
        L(b);
        R(op + "Fix");
        if (cmp)
            R("Bool");
        St(r);
        g.Emit(Br, end);
        g.MarkLabel(l1);
        if (cmp || op is "Add" or "Sub" or "Mul" or "Div")
        {
            L(a);
            L(b);
            Fits("BothNum");
            g.Emit(Brfalse, l2);
            L(a);
            L(b);
            R(op + "Flo");
            if (cmp)
                R("Bool");
            St(r);
            g.Emit(Br, end);
        }
        else if (op == "Shl")
        {
            L(a);
            Fits("IsArr");
            g.Emit(Brfalse, l2);
            L(a);
            L(b);
            R("ArrPush");
            St(r);
            g.Emit(Br, end);
        }
        g.MarkLabel(l2);
        slow();
        St(r);
        g.MarkLabel(end);
        L(r);
        Fr(r);
    }

    void Aref(LocalBuilder r, LocalBuilder i, bool self)
    {
        var sl = g.DefineLabel();
        var end = g.DefineLabel();
        var t = T();
        IfRefined(sl);
        L(r);
        L(i);
        Fits("IsAref");
        g.Emit(Brfalse, sl);
        L(r);
        L(i);
        R("ArefFix");
        St(t);
        g.Emit(Br, end);
        g.MarkLabel(sl);
        Send1("[]", r, i, self);
        St(t);
        g.MarkLabel(end);
        L(t);
        Fr(t);
    }

    void Aset(LocalBuilder r, LocalBuilder i, LocalBuilder v, bool self)
    {
        var sl = g.DefineLabel();
        var end = g.DefineLabel();
        IfRefined(sl);
        L(r);
        L(i);
        Fits("IsAref");
        g.Emit(Brfalse, sl);
        L(r);
        L(i);
        L(v);
        R("AsetFix");
        g.Emit(Br, end);
        g.MarkLabel(sl);
        Look("[]=", r, self);
        L(r);
        g.Emit(Ldnull);
        L(i);
        L(v);
        Inv(typeof(Code), 2);
        g.Emit(Pop);
        g.MarkLabel(end);
    }

    /// <param name="late">It is seldom needed, so its class is not compiled or loaded before that.</param>
    void MkProc(Node b, bool late = false)
    {
        if (late && (C.Lazy || C.Saving))
        {
            if (C.Lazy)
                g.Emit(Ldsfld, C.LateBlockField(b));
            else
                K(new SavedBlock(C.LateBlockName(b), default));
            if (C.Sc[b].NextEnv() is { } around)
                LoadEnv(around);
            else
                g.Emit(Ldnull);
            R("NewLateBlock");
        }
        else
        {
            var (_, c, e) = C.BlockClass(b);
            g.Emit(Newobj, c);
            if (e != null)
            {
                g.Emit(Dup);
                LoadEnv(C.Sc[b].NextEnv());
                g.Emit(Stfld, e);
            }
        }
        var pr = Compiler.PartsOf(b).Parameters;
        if (b is ForNode loop)
        {
            I(loop.index is MultiTargetNode or SplatNode ? 2 : 1);
            I(-1);
        }
        else
        {
            I(Compiler.ArityOf(pr));
            I(Compiler.MaxArgsOf(pr));
        }
        Self();
        Home();
        if (callee != null && (Compiler.PartsOf(b).Body is not { } body || !HasRet(body))) // then it does not use the block of the method
            g.Emit(Ldnull);
        else
            Blk();
        R(C.ScopedBlocks || C.Sc[b].Refined || C.Sc[b].Defines ? "InitProcIn" : "InitProc");
    }

    /// <summary>Code with probes throws errors for its events, and a debugger stops at a throw, where it has to find the method.</summary>
    bool ThrowsErrors => HasOwnEvents || IsOnlyFrame || Compiler.ForDebugger;

    /// <summary>
    /// Raises a SystemStackError if the stack is full. That error leaves hundreds of thousands of methods, which takes .NET seconds if it is thrown.
    /// </summary>
    /// <param name="throws">Throws it: for a method with a rescue or ensure around all it does. Its caller most often is one, too, or the next, and then the throw ends there. The way out
    /// for a result would make the frame a fifth larger, as long as .NET has not optimised the method, and so the recursion less deep.</param>
    void CheckStack(bool throws = false)
    {
        if (A || ThrowsErrors || throws)
        {
            R("Chk");
            return;
        }
        var ok = g.DefineLabel();
        R("StackIsFull");
        g.Emit(Brfalse, ok);
        FailHere();
        g.MarkLabel(ok);
    }

    /// <summary>
    /// After a call: an error that it returned goes to the ensure or rescue around this, or out of the method. See "Errors as results" in docs/architecture.md.
    /// </summary>
    void CheckFailed()
    {
        var t = T();
        St(t);
        if (ThrowsErrors)
        {
            L(t);
            R("ThrowFailed");
            L(t);
            Fr(t);
            return;
        }
        // as little as possible here, since a method can have hundreds of calls
        var ok = g.DefineLabel();
        L(t);
        R("Failed");
        g.Emit(Brfalse, ok);
        FailHere();
        g.MarkLabel(ok);
        L(t);
        Fr(t);
    }

    /// <summary>Goes to the ensure or rescue around this, or out of the method, with the error that is on its way.</summary>
    void FailHere()
    {
        I(FrameInfo.OffsetIn(index, g.ILOffset));
        St(failedAt ??= g.DeclareLocal(typeof(int)));
        g.Emit(Leave, Handler() is { } c ? c.Arrive ??= g.DefineLabel() : leaveL ??= g.DefineLabel());
    }

    /// <summary>Comes right before the label Entry of an ensure or rescue. Nothing else gets here.</summary>
    void Arrivals(Ctx c)
    {
        if (c.Arrive is not { } from)
            return;
        g.MarkLabel(from);
        g.Emit(Ldarg_0);
        L(failedAt);
        R("Arrive");
        St(c.Caught);
    }

    /// <summary>The ensure or rescue in this method that an error comes to first.</summary>
    Ctx Handler() => cx.FindLast(c => c.Caught != null);

    /// <summary>The value on the stack stands for the error.</summary>
    void LeaveFailed()
    {
        St(ret);
        g.Emit(Leave, failL);
    }

    /// <summary>At the end of an ensure or a rescue: goes on with the exception, if there is one.</summary>
    void GoOn(LocalBuilder ex)
    {
        if (A || ThrowsErrors)
        {
            L(ex);
            R("Rethrow");
            return;
        }
        var none = g.DefineLabel();
        L(ex);
        g.Emit(Brfalse, none);
        L(ex);
        R("LeaveAgain");
        GoOnWithError();
        g.MarkLabel(none);
    }

    /// <summary>To the next ensure or rescue, or out of this method, with the value on the stack that stands for the error. Its place is known already.</summary>
    void GoOnWithError()
    {
        if (Handler() is { } c)
        {
            g.Emit(Pop);
            R("ArriveAgain");
            St(c.Caught);
            g.Emit(Leave, c.Entry);
        }
        else
            LeaveFailed();
    }

    /// <param name="p">The block of the call, if a break in it can end the call.</param>
    /// <param name="other">A block that the call got with &amp;, which need not be the one of this method.</param>
    void Prop(LocalBuilder p, LocalBuilder other = null)
    {
        var t = T();
        St(t);
        var ok = g.DefineLabel();
        L(t);
        R("IsUnw");
        g.Emit(Brfalse, ok);
        if (p != null)
        {
            var up = g.DefineLabel();
            L(t);
            L(p);
            R("UnwFor");
            g.Emit(Brfalse, up);
            L(t);
            R("UnwVal");
            St(t);
            g.Emit(Br, ok);
            g.MarkLabel(up);
        }
        if (callee is { Block: not null, Breaks: true } m) // out of the block that it was given
        {
            var on = g.DefineLabel();
            L(t);
            L(m.Block);
            R("UnwFor");
            g.Emit(Brfalse, on);
            L(t);
            R("UnwVal");
            St(m.Result);
            JumpOut(m.Depth, m.Left);
            g.MarkLabel(on);
        }
        if (other != null)
        {
            // whoever called this method looks for a jump only if the block came from there
            L(t);
            L(other);
            if (callee != null)
                g.Emit(Ldnull);
            else
                Blk();
            R("JumpFrom");
            St(t);
        }
        var sv = T();
        L(t);
        St(ret);
        Fr(sv);
        JumpOut(0, retL);
        g.MarkLabel(ok);
        L(t);
        Fr(t);
    }

    static bool HasRet(Node n)
    {
        // a yield, or a block handed on, can carry an outer break or return through this one
        if (n is ReturnNode or YieldNode or SuperNode or ForwardingSuperNode or BlockArgumentNode)
            return true;
        if (n is CallNode c && (Compiler.EvaluatesString(c) != null || Compiler.Evaluates(c) != null))
            return true;
        if (n is LambdaNode or PostExecutionNode or DefNode or ClassNode or ModuleNode)
            return false;
        bool r = false;
        n.Kids(k => r |= HasRet(k));
        return r;
    }

    internal static bool HasBreak(Node n) => Has<BreakNode>(n);

    static bool HasNext(Node n) => Has<NextNode>(n);

    /// <summary>Whether there is a break or next that belongs to a loop or block around the node.</summary>
    static bool Has<T>(Node n)
        where T : Node
    {
        if (n is T)
            return true;
        if (n is BlockNode or LambdaNode or PostExecutionNode or DefNode or WhileNode or UntilNode or ForNode)
            return false;
        bool r = false;
        n.Kids(k => r |= Has<T>(k));
        return r;
    }

    bool unw,
        foreign; // the block came with &

    /// <summary>The number of arguments and whether the block is passed on with &amp;, as one number. -1 if a splat decides the arguments.</summary>
    internal static int ShapeOf(Node[] arguments, Node block)
    {
        if (arguments.Any(x => x is SplatNode or ForwardingArgumentsNode || x is KeywordHashNode h && h.elements.Any(e => e is AssocSplatNode)))
            return -1;
        return arguments.Sum(x => x is KeywordHashNode h ? 100 * h.elements.Length : 1) * 2 + (block is BlockArgumentNode ? 1 : 0);
    }

    LocalBuilder BlkArg(Node b, out bool brk, bool literalOnly = false, bool late = false)
    {
        brk = false;
        unw = b != null;
        foreign = b is BlockArgumentNode { expression: not null };
        if (b == null)
            return null;
        var p = g.DeclareLocal(typeof(Proc));
        if (b is BlockNode or ForNode)
        {
            var body = b is BlockNode bn ? bn.body : ((ForNode)b).statements;
            brk = body != null && HasBreak(body);
            unw = brk || body != null && HasRet(body);
            MkProc(b, late);
        }
        else
        {
            var ba = (BlockArgumentNode)b;
            if (ba.expression == null)
            {
                Blk();
            }
            else
            {
                E(ba.expression);
                RIn("ToProc");
                if (literalOnly)
                    R("NotLiteral");
            }
            unw = true; // the expression can have calls with blocks of its own
            foreign = ba.expression != null;
        }
        St(p);
        return p;
    }

    void Guard(LocalBuilder p, bool brk, Action call, bool sup = false)
    {
        if (callee is { HasBlock: true })
        {
            GuardBlock(callee, () => Guard(p, brk, call, sup));
            return;
        }
        bool u = unw || sup && p == null;
        var other = foreign ? p : null;
        if (!brk)
        {
            call();
            if (u)
                Prop(null, other);
            return;
        }
        var r = T();
        var end = g.DefineLabel();
        JumpTarget(
            () => L(p),
            "KillP",
            r,
            end,
            () =>
            {
                call();
                St(r);
            }
        );
        L(r);
        Fr(r);
        Prop(p);
    }

    /// <summary>Makes a Binding of what is here.</summary>
    void Bind(int line)
    {
        if (s.Env != null)
            L(own.Env);
        else if (s.NextEnv() is { } outer)
            LoadEnv(outer);
        else
            g.Emit(Ldnull);
        K(s);
        Self();
        Home();
        Blk();
        FileName();
        I(line);
        g.Emit(Call, typeof(RT).GetMethod("MkBind"));
    }

    /// <summary>The same without the variables, which can then stay where they are.</summary>
    void BindPlace(int line)
    {
        Self();
        Home();
        Blk();
        FileName();
        I(line);
        var (label, blocks) = Compiler.PlainLabel(s);
        Str(MethodPlaces.Join(label, Compiler.PlaceOf(s)));
        I(blocks);
        R("PlaceForEval");
    }

    /// <summary>\u forces UTF-8 and \x can force binary, whatever the file's encoding comment says.</summary>
    string EncodingOf(StringNode x) =>
        (x.Flags & StringFlags.FORCED_UTF8_ENCODING) != 0 ? "UTF-8"
        : (x.Flags & StringFlags.FORCED_BINARY_ENCODING) != 0 ? "BINARY"
        : C.enc;

    /// <summary>The same frozen String each time.</summary>
    void FrozenLiteral(StringNode x)
    {
        K(RT.FrozenLit(System.Text.Encoding.Latin1.GetString(x.unescaped), EncodingOf(x)));
        g.Emit(Newobj, VO);
    }

    /// <summary>The literal in "a".freeze, or null for other calls.</summary>
    static StringNode FrozenByCall(CallNode c) =>
        c is { name: "freeze", receiver: StringNode literal, arguments: null, block: null } && (c.Flags & CallNodeFlags.SAFE_NAVIGATION) == 0
            ? literal
            : null;

    /// <summary>Calls to freeze that are being compiled as ordinary calls.</summary>
    readonly HashSet<CallNode> ordinaryFreeze = [];

    bool InMethod
    {
        get
        {
            var method = s;
            while (method.Block && method.P != null)
                method = method.P;
            return method.N is DefNode;
        }
    }

    /// <summary>Computes the receiver and the arguments of a call, in this order.</summary>
    /// <returns>The same call with them.</returns>
    CallNode Holding(CallNode c, out LocalBuilder[] held)
    {
        var all = new List<LocalBuilder>();
        Node Hold(Node n)
        {
            if (n is null or SelfNode)
                return n;
            all.Add(ET(n));
            return new HeldNode { Line = n.Line, Value = all[^1] };
        }
        var receiver = Hold(c.receiver);
        var given = (ArgumentsNode)c.arguments;
        var inner = new CallNode
        {
            Line = c.Line,
            MsgLine = c.MsgLine,
            Flags = c.Flags,
            receiver = receiver,
            name = c.name,
            arguments = new ArgumentsNode { Line = given.Line, Flags = given.Flags, arguments = [.. given.arguments.Select(Hold)] },
        };
        held = [.. all];
        return inner;
    }

    /// <summary>
    /// Finds the calls in the block of an assertion, whose values the gem power_assert shows. Only blocks with the usual names have them, because each call costs a
    /// check. All have them, not only when the gem is there, since a test file is often compiled before it requires the gem.
    /// </summary>
    internal static void FindReported(CallNode c, string file, bool inEval)
    {
        bool isAssertion =
            c is { receiver: null, name: "assert" or "is_asserted_by" }
            // made by the gem, of an assertion that is a String
            || inEval && RT.HasPowerAssert && c is { receiver: ConstantReadNode { name: "Proc" }, name: "new" };
        if (isAssertion && c.block is BlockNode { parameters: null, body: { } body } block && file != FrameInfo.Prelude && block.FirstCall == null)
        {
            Note(body);
            block.FirstCall = LineOfCall(body);
        }

        // The gem does not show what happens in a block further in, nor in a loop, which stays fast like this
        static void Note(Node n)
        {
            if (n is CallNode call)
                call.Reported = true;
            n.Kids(k =>
            {
                if (k is not (BlockNode or LambdaNode or DefNode or ClassNode or ModuleNode or SingletonClassNode or WhileNode or UntilNode or ForNode))
                    Note(k);
            });
        }

        // The line of what calls a method first, or 0. The gem shows this line if it gets no value, such as when the first call raises.
        static int LineOfCall(Node n)
        {
            if (n is BlockNode or LambdaNode or DefNode or DefinedNode)
                return 0;
            int line = 0;
            n.Kids(k => line = line != 0 ? line : LineOfCall(k));
            bool calls =
                n
                is CallNode
                    or CallAndWriteNode
                    or CallOrWriteNode
                    or CallOperatorWriteNode
                    or IndexAndWriteNode
                    or IndexOrWriteNode
                    or IndexOperatorWriteNode
                    or LocalVariableOperatorWriteNode
                    or InstanceVariableOperatorWriteNode
                    or ClassVariableOperatorWriteNode
                    or GlobalVariableOperatorWriteNode
                    or ConstantOperatorWriteNode
                    or ConstantPathOperatorWriteNode
                    or MatchPredicateNode
                    or MatchRequiredNode
                    or MatchWriteNode
                    or CaseNode
                    or CaseMatchNode
                    or ForNode
                    or SuperNode
                    or ForwardingSuperNode
                    or XStringNode
                    or InterpolatedXStringNode;
            return line != 0 || !calls ? line : n is CallNode { MsgLine: not 0 and var own } ? own : n.Line;
        }
    }

    /// <summary>In the block of an assertion: whether it is the one whose calls the gem wants now.</summary>
    LocalBuilder isRecorded;

    /// <summary>Those that are being compiled, without the report.</summary>
    readonly HashSet<Node> reporting = new();

    void Report(CallNode c, LocalBuilder result)
    {
        // Not when the block is expanded in another method, as the gem did not call it then, nor in a piece of a very large one, whose message is the code alone
        if (s != root || isRecorded == null)
            return;
        var none = g.DefineLabel();
        L(isRecorded);
        g.Emit(Brfalse, none);
        L(result);
        Str(c.name);
        I(c.MsgLine != 0 ? c.MsgLine : c.Line);
        R("Record");
        g.MarkLabel(none);
    }

    void CallE(CallNode c)
    {
        if (c.Reported && (c.Flags & CallNodeFlags.SAFE_NAVIGATION) == 0 && reporting.Add(c))
        {
            CallE(c);
            reporting.Remove(c); // the node can be compiled again
            var result = T();
            St(result);
            Report(c, result);
            L(result);
            Fr(result);
            return;
        }
        if (c.block != null)
            FindReported(c, C.File, C.InEval);
        // CRuby makes no new String for "a".freeze, unless the program has its own String#freeze
        if (FrozenByCall(c) is { } literal && ordinaryFreeze.Add(c))
        {
            Label call = g.DefineLabel(),
                end = g.DefineLabel();
            var frozen = T();
            if (s.Refined)
                Refs();
            else
                g.Emit(Ldnull);
            R("FreezesLiterals");
            g.Emit(Brfalse, call);
            FrozenLiteral(literal);
            St(frozen);
            g.Emit(Br, end);
            g.MarkLabel(call);
            CallE(c);
            St(frozen);
            g.MarkLabel(end);
            L(frozen);
            Fr(frozen);
            ordinaryFreeze.Remove(c); // the node can be compiled again, in another version of a loop
            return;
        }
        if (callee != null && c == callee.Pass)
        {
            Loop(c, callee);
            return;
        }
        if (C.Plan.Expands(c.block) && !(c.block is BlockArgumentNode && s.Refined))
        {
            Loop(c);
            return;
        }
        int at = c.MsgLine != 0 ? c.MsgLine : c.Line; // operands may sit on other lines
        var av = (c.arguments as ArgumentsNode)?.arguments ?? [];
        bool plain = !av.Any(x => x is SplatNode or KeywordHashNode or ForwardingArgumentsNode);
        var original = c;
        if (av.Length > 0 && av[^1] is ForwardingArgumentsNode && c.block == null)
            c = new CallNode
            {
                Line = c.Line,
                Flags = c.Flags,
                receiver = c.receiver,
                name = c.name,
                arguments = c.arguments,
                block = new BlockArgumentNode(),
            };
        bool safe = (c.Flags & CallNodeFlags.SAFE_NAVIGATION) != 0,
            attr = (c.Flags & CallNodeFlags.ATTRIBUTE_WRITE) != 0,
            fc = c.receiver == null || (c.Flags & CallNodeFlags.IGNORE_VISIBILITY) != 0,
            vc = (c.Flags & CallNodeFlags.VARIABLE_CALL) != 0;
        if (c is { receiver: ConstantReadNode { name: "Module" } or ConstantPathNode { parent: null, name: "Module" }, name: "nesting", block: null } && av.Length == 0)
        {
            E(c.receiver);
            Home();
            R("Nesting");
            return;
        }
        if (c is { receiver: ConstantReadNode { name: "Module" } or ConstantPathNode { parent: null, name: "Module" }, name: "constants", block: null } && av.Length == 0)
        {
            E(c.receiver);
            Home();
            R("ConstantsHere");
            return;
        }
        if (C.File != FrameInfo.Prelude && Compiler.AsksForPlace(c))
        {
            var inner = Holding(c, out var held);
            Home();
            Place(c);
            R("CallFrom");
            CallE(inner);
            R("CallDone");
            Fr(held);
            return;
        }
        // CRuby notes where attributes are defined, for Method#source_location
        if (
            c is { receiver: null or SelfNode, name: "attr" or "attr_reader" or "attr_writer" or "attr_accessor", block: null, arguments: not null }
            && C.File != FrameInfo.Prelude
            && attributes.Add(c)
        )
        {
            CallE(c);
            Self();
            Str(c.name);
            Home();
            I(c.Line);
            R("AttributesHere");
            return;
        }
        if (
            Compiler.MakesMethods(c) is { } maker
            && !(s.N is DefNode && !s.Block)
            && visible.Add(c)
        )
        {
            CallE(c);
            Self();
            Str(maker);
            Home();
            R("DefinedHere");
            return;
        }
        if (Compiler.SetsVisibility(c) is { } visibility && C.File != FrameInfo.Prelude && visible.Add(c))
        {
            CallE(c); // the class can have a method of its own with that name
            Self();
            Str(visibility);
            Home();
            I(!InMethod ? 2 : s.Block ? 1 : 0);
            R("VisibilityAround");
            return;
        }
        if (OnArrayLiteral(c) || OnTemporary(c))
            return;
        if (Compiler.MaySetVisibility(c) && av[0] is not HeldNode && !InMethod && C.File != FrameInfo.Prelude)
        {
            var inner = Holding(c, out var held);
            CallE(inner);
            Self();
            L(held[^1]);
            Home();
            R("VisibilityBySend");
            Fr(held);
            return;
        }
        // Not `Kernel`, which can be a constant of the program: that is decided where it is called
        if (Compiler.AsksForBlock(c) && c.receiver is not ConstantReadNode)
        {
            HasBlock();
            return;
        }
        if (
            c.block == null
            && (c.receiver is ConstantPathNode { parent: null, name: "Kernel" } && av.Length == 0 ? (c.name, 0) : Compiler.OnSelf(c))
                is ("__callee__" or "__method__", 0) and var (which, _)
        )
        {
            Home();
            R(which == "__callee__" ? "CalleeName" : "MethName");
            return;
        }
        if (c.receiver != null && c.block == null && plain && !safe)
        {
            if (c.name == "!" && av.Length == 0)
            {
                E(c.receiver);
                if (s.Refined)
                {
                    RIn("Not");
                    return;
                }
                if (C.File != FrameInfo.Prelude)
                {
                    R("Not");
                    return;
                }
                R("Truthy");
                I(0);
                g.Emit(Ceq);
                R("Bool");
                return;
            }
            if (av.Length == 1 && (Cmp.ContainsKey(c.name) || Ari.ContainsKey(c.name)))
            {
                var a = ET(c.receiver);
                var b = ET(av[0]);
                Mark(at);
                Bin(c.name, a, b, fc);
                Fr(b, a);
                return;
            }
            if (av.Length == 1 && c.name == "[]")
            {
                var a = ET(c.receiver);
                var b = ET(av[0]);
                Mark(at);
                Aref(a, b, fc);
                Fr(b, a);
                return;
            }
            // `a.[]=(i, x)` gives what the method returns
            if (av.Length == 2 && c.name == "[]=" && attr)
            {
                var a = ET(c.receiver);
                var b = ET(av[0]);
                var v = ET(av[1]);
                Mark(at);
                Aset(a, b, v, fc);
                L(v);
                Fr(v, b, a);
                return;
            }
        }
        if (Compiler.AsksOther(c))
        {
            var asked = ET(c.receiver);
            var after = g.DefineLabel();
            if (safe)
            {
                var go = g.DefineLabel();
                L(asked);
                R("IsNil");
                g.Emit(Brfalse, go);
                CountBranch(original, 1);
                Nl();
                g.Emit(Br, after);
                g.MarkLabel(go);
                CountBranch(original, 0);
            }
            L(asked);
            Bind(c.Line);
            g.Emit(Call, typeof(RT).GetMethod("BindingThrough"));
            g.MarkLabel(after);
            Fr(asked);
            return;
        }
        if (Compiler.TakesEval(c) && !C.InPrelude)
        {
            Self();
            Bind(c.Line);
            R("MethodToEval");
            return;
        }
        if (Compiler.Evaluates(c) is var (how, given))
        {
            Args(given);
            Bind(c.Line);
            Str(how);
            g.Emit(Call, typeof(RT).GetMethod(A ? "EvalHereAsync" : "EvalHere"));
            if (A)
                g.Emit(Call, Aw);
            if (how is "eval" or "Kernel.eval")
                Prop(null);
            return;
        }
        if (c.receiver == null && c.name == "__dir__")
        {
            FileName();
            if (C.InEval)
                g.Emit(Call, typeof(RT).GetMethod("DirOfEval"));
            else
                R("DirOf");
            return;
        }
        if (c.receiver == null && c.name == "require_relative" && av.Length == 1)
        {
            var t = ET(av[0]);
            Self();
            FileName();
            L(t);
            if (C.InEval)
                g.Emit(Call, typeof(RT).GetMethod("ReqRelOfEvalBy"));
            else if (A)
            {
                R("ReqRelByAsync");
                g.Emit(Call, Aw);
            }
            else
                R("ReqRelBy");
            Fr(t);
            return;
        }
        var r = T();
        if (c.receiver == null)
            Self();
        else
            E(c.receiver);
        St(r);
        var done = g.DefineLabel();
        var res = T();
        bool fresh =
            c.name is "send" or "__send__" or "public_send" && av.Length > 0 && Loader.NameIn(av[0]) == "using";
        if (safe)
        {
            var go = g.DefineLabel();
            L(r);
            R("IsNil");
            g.Emit(Brfalse, go);
            CountBranch(original, 1);
            Nl();
            St(res);
            g.Emit(Br, done);
            g.MarkLabel(go);
            CountBranch(original, 0);
        }
        if (
            c is { receiver: ConstantReadNode { name: "Kernel" }, block: null, name: "__method__" or "__callee__" or "block_given?" }
            && av.Length == 0
        )
        {
            // `Kernel === ::Kernel` is false when `Kernel` is another constant, of the program
            var own = g.DefineLabel();
            L(r);
            R("TopConsts");
            Str("Kernel");
            R("ConstAt");
            R("CaseEq");
            g.Emit(Brfalse, own);
            if (c.name == "block_given?")
                HasBlock();
            else
            {
                Home();
                R(c.name == "__callee__" ? "CalleeName" : "MethName");
            }
            St(res);
            g.Emit(Br, done);
            g.MarkLabel(own);
        }
        bool evaluates = C.EvaluatesOn(c), // perhaps, if there is no block
            sends = !C.InPrelude && Compiler.MaySendEval(c);
        // Runs the string of code if it is a call of eval or the like, and goes to the label then
        void Evaluate(LocalBuilder p, Action arguments, Action sent, Label called)
        {
            var other = g.DefineLabel();
            var (name, _, through) = sends ? (null, null, c.name) : Compiler.EvaluatesString(c).Value;
            LocalBuilder found = null;
            if (sends)
            {
                found = g.DeclareLocal(typeof(string));
                sent();
                St(found);
                L(found);
                g.Emit(Brfalse, other);
            }
            void Names()
            {
                L(r);
                if (sends)
                    L(found);
                else
                    Str(name);
                if (through == null)
                    g.Emit(Ldnull);
                else
                    Str(through);
            }
            if (p != null)
            {
                L(p);
                g.Emit(Brtrue, other);
            }
            Names();
            R("IsEvalOn");
            g.Emit(Brfalse, other);
            Names();
            arguments();
            if (sends)
                BindPlace(c.Line);
            else
                Bind(c.Line);
            R("EvalOn");
            Prop(null);
            St(res);
            g.Emit(Br, called);
            g.MarkLabel(other);
        }
        if (plain && av.Length <= 3 && !evaluates)
        {
            var ts = av.Select(ET).ToArray();
            var p = BlkArg(c.block, out bool brk, s.Refined && c.name == "refine");
            Mark(at);
            var called = g.DefineLabel();
            if (sends)
                Evaluate(p, () => Arr(ts.Length, i => L(ts[i])), () =>
                {
                    L(ts[0]);
                    R("SentEval");
                }, called);
            if (c.block == null && !attr && !fresh && SmallMethod(c) is { } small)
                CallMethod(c, small, C.Const(new Site(c.name, fc, vc, false)), fc, r, ts, res);
            else if (c.block == null && !fresh && !attr && ts.Length == 0)
                Read(c.name, r, fc, vc, res);
            else if (c.block == null && attr && ts.Length == 1)
            {
                Assign(c.name, r, fc, ts[0]);
                L(ts[0]);
                St(res);
            }
            else
            {
                Guard(p, brk, () =>
                {
                    Look(c.name, r, fc, vc, fresh);
                    if (p != null && C.File != FrameInfo.Prelude)
                    {
                        L(p);
                        I(ShapeOf(av, c.block));
                        R("Given");
                    }
                    L(r);
                    if (p == null)
                        g.Emit(Ldnull);
                    else
                        L(p);
                    foreach (var t in ts)
                        L(t);
                    Inv(typeof(Code), ts.Length);
                });
                if (attr)
                {
                    g.Emit(Pop);
                    L(ts[^1]);
                }
                St(res);
            }
            g.MarkLabel(called);
            Fr(ts);
        }
        else
        {
            var names = evaluates || sends || attr ? null : Compiler.NamesOf(av);
            Args(av, names);
            var a = g.DeclareLocal(typeof(Value[]));
            St(a);
            LocalBuilder written = null;
            if (attr)
            {
                written = T();
                L(a);
                L(a);
                g.Emit(Ldlen);
                g.Emit(Conv_I4);
                I(1);
                g.Emit(Sub);
                g.Emit(Ldelem, V);
                St(written);
            }
            var p = BlkArg(c.block, out bool brk, s.Refined && c.name == "refine");
            Mark(at);
            var called = g.DefineLabel();
            if (evaluates || sends)
                Evaluate(p, () => L(a), () =>
                {
                    L(a);
                    R("SentEvalIn");
                }, called);
            Guard(p, brk, () =>
            {
                Look(c.name, r, fc, vc, fresh);
                var found = MethodFor(names);
                if (p != null && C.File != FrameInfo.Prelude)
                {
                    L(p);
                    I(ShapeOf(av, c.block));
                    R("Given");
                }
                L(r);
                if (p == null)
                    g.Emit(Ldnull);
                else
                    L(p);
                ArgsFor(found, a, names);
                Inv(typeof(Code), -1);
            });
            if (attr)
            {
                g.Emit(Pop);
                L(written);
                Fr(written);
            }
            St(res);
            g.MarkLabel(called);
        }
        if (safe && original.Reported)
            Report(original, res);
        g.MarkLabel(done);
        L(res);
        Fr(res, r);
    }

    void Yield(YieldNode y)
    {
        var av = (y.arguments as ArgumentsNode)?.arguments ?? [];
        if (callee != null)
        {
            YieldInPlace(y, av);
            return;
        }
        var p = g.DeclareLocal(typeof(Proc));
        if (av.Length <= 3 && !av.Any(x => x is SplatNode or KeywordHashNode))
        {
            var ts = av.Select(ET).ToArray();
            Mark(y.Line);
            Blk();
            R("Yb");
            St(p);
            L(p);
            L(p);
            R("BlockSelf");
            g.Emit(Ldnull);
            foreach (var t in ts)
                L(t);
            Inv(typeof(Proc), ts.Length);
            Fr(ts);
            Prop(null);
        }
        else
        {
            Args(av);
            var a = g.DeclareLocal(typeof(Value[]));
            St(a);
            Mark(y.Line);
            Blk();
            R("Yb");
            St(p);
            L(p);
            L(p);
            R("BlockSelf");
            g.Emit(Ldnull);
            L(a);
            Inv(typeof(Proc), -1);
            Prop(null);
        }
    }

    void Super(Node args, Node block, bool fwd)
    {
        Node[] av;
        if (!fwd)
            av = (args as ArgumentsNode)?.arguments ?? [];
        else
        {
            if (s.Block)
            {
                Home();
                R("ZSuper");
            }
            var q = s;
            uint d = 0;
            while (q.Block)
            {
                if (!q.Shares)
                    d++;
                q = q.P;
            }
            var ps = (q.N as DefNode)?.parameters as ParametersNode;
            Node Lv(string n) => new LocalVariableReadNode { name = n, depth = d };
            var l = new List<Node>();
            if (ps != null)
            {
                foreach (var x in ps.requireds)
                    l.Add(Lv(Compiler.ArgumentName(ps, x)));
                foreach (var x in ps.optionals)
                    l.Add(Lv(Compiler.ArgumentName(ps, x)));
                if (ps.rest is RestParameterNode)
                    l.Add(
                        new SplatNode
                        {
                            expression = Lv(Compiler.ArgumentName(ps, ps.rest)),
                        }
                    );
                foreach (var x in ps.posts)
                    l.Add(Lv(Compiler.ArgumentName(ps, x)));
                // in CRuby's order
                var kv = new List<Node>();
                if (ps.keyword_rest is KeywordRestParameterNode)
                    kv.Add(
                        new AssocSplatNode
                        {
                            value = Lv(Compiler.ArgumentName(ps, ps.keyword_rest)),
                        }
                    );
                foreach (var k in ps.keywords.OrderBy(k => k is OptionalKeywordParameterNode))
                {
                    var nm = k is OptionalKeywordParameterNode o
                        ? o.name
                        : ((RequiredKeywordParameterNode)k).name;
                    kv.Add(
                        new AssocNode
                        {
                            key = new SymbolNode
                            {
                                unescaped = RT.SymStr(RSymbol.Get(nm)).Sp.ToArray(),
                            },
                            value = Lv(nm),
                        }
                    );
                }
                if (kv.Count > 0)
                    l.Add(new KeywordHashNode { elements = kv.ToArray() });
                if (ps.keyword_rest is ForwardingParameterNode)
                    l.Add(new ForwardingArgumentsNode());
            }
            av = l.ToArray();
        }
        void B(LocalBuilder p)
        {
            if (p != null)
                L(p);
            else
                Blk();
        }
        if (
            av.Length <= 3
            && !av.Any(x => x is SplatNode or KeywordHashNode or ForwardingArgumentsNode)
        )
        {
            var ts = av.Select(ET).ToArray();
            var p = BlkArg(block, out bool brk);
            Guard(
                p,
                brk,
                () =>
                {
                    Self();
                    Home();
                    R("SuperM");
                    GiveCell();
                    Self();
                    B(p);
                    foreach (var t in ts)
                        L(t);
                    Inv(typeof(Code), ts.Length);
                },
                true
            );
            Fr(ts);
        }
        else
        {
            var names = Compiler.NamesOf(av);
            Args(av, names);
            var a = g.DeclareLocal(typeof(Value[]));
            St(a);
            var p = BlkArg(block, out bool brk);
            Guard(
                p,
                brk,
                () =>
                {
                    Self();
                    Home();
                    R("SuperM");
                    GiveCell();
                    var found = MethodFor(names);
                    Self();
                    B(p);
                    ArgsFor(found, a, names);
                    Inv(typeof(Code), -1);
                },
                true
            );
        }
    }
}

/// <summary>A def that has been parsed but not yet compiled.</summary>
public sealed class AstUnit(Compiler compiler, DefNode def, string label, string place, bool refined, bool probes = false) : LazyUnit
{
    Code made;

    /// <summary>Threads that call the method for the first time at once get the same code: what it keeps, such as a Regexp, is there once.</summary>
    protected override Code Load()
    {
        if (made == null && !probes && !refined && compiler.Cached?.Find(def, place, compiler) is { } saved)
            Interlocked.CompareExchange(ref made, saved, null);
        lock (typeof(Compiler)) // not one of its own: whoever compiles can ask for other methods
            return made ??= Compiler.CompileUnit(compiler, def, label, place, refined, probes);
    }

    protected internal override Signature Signature =>
        compiler.File == FrameInfo.Prelude ? null
        : signature ??= new(compiler.File, def.Line, Compiler.WordsOf(def), def.LastLine, probes ? Compiler.EventsIn(def, CoveragePlan.LinesOf(def)) : null) { Covered = compiler.Counts?.MethodOf(def) };

    Signature signature;

    bool? steps;

    private protected override bool CanStep =>
        steps ??= compiler.Steps && !refined && !probes && compiler.Counts == null && !Compiler.NoLazy && StepCheck.AllowsMethod(def);

    StepPlan plan;

    StepPlan Plan => plan ??= new(StepUnit.ForMethods(compiler), def, null, null, label, place);

    internal override FrameInfo StepInfo => Plan.Info;

    /// <param name="arguments">If their number is wrong, the compiled method has to say that.</param>
    private protected override StepFrame StepsFor(Code method, Value self, Proc block, Value[] arguments) =>
        !Compiler.Fits(def.parameters as ParametersNode, arguments.Length) ? null
            : new Stepper(Plan, null)
            {
                Self = self,
                Home = method,
                Block = block,
                Arguments = arguments,
            };

    protected internal override bool WantsProbes => compiler.Probes;

    protected internal override LazyUnit ForTracePoint() =>
        probes ? this
        : compiler.InPrelude ? null
        : new AstUnit(compiler.WithProbes(), def, label, place, refined, true);

    protected internal override LazyUnit ForRefinements() => refined ? this : new AstUnit(compiler, def, label, place, true, probes);
}

/// <summary>The block of a call that has become a loop, not yet compiled.</summary>
public sealed class AstBlock(Compiler compiler, Node block) : LateBlock
{
    Proc made;

    protected override Proc Load()
    {
        lock (typeof(Compiler)) // as in AstUnit
            return made ??= Compiler.CompileLateBlock(compiler, block);
    }
}

public sealed class CompilerHost : ICompilerHost
{
    public Code CompileFile(byte[] source, string file) => Compiler.CompileFile(source, file);

    public IEnumerable<int> StatementsOf(string file)
    {
        var plan = CoveragePlan.Of(Loader.Parse(RT.ReadFile(file), file), 1);
        return plan.Lines.Values.Concat(plan.Never).Distinct();
    }

    public Code LibraryFile(string file) => Bootstrap.LibraryFile(file);

    public void ReadScope(Scope scope, string text, Env variables) => ScopeText.Read(scope, text, variables);

    public int CompileAhead(IEnumerable<string> files) => CompileCache.Ahead(files);

    public Code CompileString(byte[] source, string encoding, string file, int line, bool refined)
    {
        var root = Loader.Parse(source, file, line, [([], 0)], encoding: encoding, types: Compiler.ChecksTypes(file));
        CheckYields(root, source, file, false);
        var counts = CoveragePlan.For(root, file, line, isEval: true);
        if (counts == null && !RT.HasDebugger && Compiler.CompileWithSymbols(root, source, file, line, refined) is { } withSymbols)
            return withSymbols;
        lock (typeof(Compiler))
            return Compiler.Compile(root, file, refined, counts, ForDebugger(source, line));
    }

    static Tuple<byte[], int> ForDebugger(byte[] source, int line) => RT.HasDebugger ? new(source, line) : null;

    public string[] VariablesAt(string file, int node, bool ofProgram) => Compiler.VariablesAt(file, node, ofProgram);

    public CodePart PartsOf(byte[] source, string file, int line, bool ofProgram) => SourceParts.Of(source, file, line, ofProgram);

    public LazyUnit CompileMethod(byte[] source, string file, int line, int start, string label)
    {
        DefNode found = null;
        void Search(Node n)
        {
            if (n is DefNode d && d.Start == start)
                found = d;
            if (found == null)
                n.Kids(Search);
        }
        var root = Loader.Parse(source, file, line, known: true, types: Compiler.ChecksTypes(file));
        Search(root);
        return new AstUnit(new Compiler { File = file, enc = root.Encoding }, found, label, null, true);
    }

    public Proc CompileEval(byte[] source, string encoding, string file, int line, BindObj binding, string via, bool keep, out Value literal)
    {
        var known = EvalCache.Find(source, encoding, file, line, binding, via, keep);
        if (known?.Again(file, binding, via, out var again, out literal) == true)
            return again;
        // Prism wants the enclosing scopes outermost first, plus an empty one for the eval itself.
        var scopes = RT.Chain(binding.S).Select(q => (q.HasIt ? q.Names.Where(n => n != "it").ToArray() : q.Names, Forwarding(q.N))).Append(([], 0)).ToList();
        var root = Loader.Parse(source, file, line, scopes, encoding: encoding, types: Compiler.ChecksTypes(file));
        var around = binding.S;
        while (around.Block && around.P != null)
            around = around.P;
        CheckYields(root, source, file, around.N is DefNode || around.Rebuilt);
        if (RT.IsCut(binding))
            CheckHidden(root, file, binding);
        // not what Boule itself evaluates; and instance_eval and the like count without a file name, too
        var counts = via == null ? null
            : CoveragePlan.For(root, file, line, isEval: true, named: via is not ("Kernel#eval" or "Binding#eval") || !file.StartsWith("(eval at "));
        // for a TracePoint it needs a line event
        if (counts == null && !RT.WantsProbes && root is { locals: [], statements: StatementsNode { body: [var only] } } && Literal(only) is { } value)
        {
            literal = value;
            return null;
        }
        literal = default;
        string[] VariablesAt(int node)
        {
            var again = Loader.Parse(source, file, line, scopes, encoding: encoding, known: true);
            return Compiler.VariablesAt(again, node, scopes.SelectMany(s => s.Item1));
        }
        if (counts != null || known?.CanKeep(root) == false)
            known = null;
        var units = new Dictionary<DefNode, AstUnit>();
        if (counts == null && Compiler.Define(root, file, binding, via, known?.Use, VariablesAt, units) is { } defined)
        {
            known?.Keep(root, VariablesAt, units);
            literal = defined;
            return null;
        }
        // one that comes again is worth compiling
        if (
            known == null && counts == null && !(keep && root.locals.Length > 0)
            && StepUnit.For(root, Compiler.ForSteps(root, file, binding, null, VariablesAt), binding, via, VariablesAt, around.N is DefNode) is { } steps
        )
        {
            binding.Extends = false;
            return steps;
        }
        Proc code;
        lock (typeof(Compiler))
            code = Compiler.CompileEval(root, file, binding, via, keep, known?.Use, VariablesAt, counts, ForDebugger(source, line));
        known?.Keep(code, binding.Extends);
        return code;
    }

    /// <summary>
    /// The value of a literal, or null if it is something else, or one that this leaves to the compiler. Data that was saved as Ruby
    /// code, such as that of SimpleCov, has thousands of small ones, and it takes long to compile each.
    /// </summary>
    static Value? Literal(Node n)
    {
        switch (n)
        {
            case NilNode:
                return RT.Nil;
            case TrueNode:
                return true;
            case FalseNode:
                return false;
            case IntegerNode x when x.value >= long.MinValue && x.value <= long.MaxValue:
                return (long)x.value;
            case SymbolNode x when System.Text.Ascii.IsValid(x.unescaped):
                return RSymbol.Get(System.Text.Encoding.ASCII.GetString(x.unescaped));
            case ArrayNode x:
                var all = new Value[x.elements.Length];
                for (int i = 0; i < all.Length; i++)
                    if (Literal(x.elements[i]) is { } element)
                        all[i] = element;
                    else
                        return null;
                return new RArray(all);
            default:
                return null;
        }
    }

    /// <summary>The parameters without a name that code inside a method can pass on, as Prism wants them.</summary>
    static byte Forwarding(object scope)
    {
        if (scope is not DefNode { parameters: ParametersNode ps })
            return 0;
        if (ps.keyword_rest is ForwardingParameterNode)
            return 8;
        return (byte)(
            (ps.rest is RestParameterNode { name: null } ? 1 : 0)
            | (ps.keyword_rest is KeywordRestParameterNode { name: null } ? 2 : 0)
            | (ps.block is BlockParameterNode { name: null } ? 4 : 0)
        );
    }

    /// <summary>Code in the block of a Ractor, or in one from Ractor.shareable_proc, cannot get at the variables around the block with eval.</summary>
    static void CheckHidden(Node root, string file, BindObj binding)
    {
        var around = RT.Chain(binding.S);
        Check(root, 0);

        void Check(Node n, int blocks)
        {
            if (n is DefNode or ClassNode or ModuleNode or SingletonClassNode)
                return;
            if (Compiler.VariableOf(n) is var (depth, name) && depth > blocks && RT.IsHidden(binding, around[^((int)depth - blocks)], name))
                throw new RubyError(RT.SyntaxError(new RString($"{file}:{n.Line}: can not access variable '{name}' from isolated Proc"), file));
            n.Kids(k => Check(k, n is BlockNode or LambdaNode ? blocks + 1 : blocks));
        }
    }

    /// <summary>Prism does this for files, but it does not know what is around code for eval.</summary>
    static void CheckYields(Node root, byte[] source, string file, bool inMethod)
    {
        if (Compiler.Mentions(source, "yield"u8))
            Check(root, inMethod);

        void Check(Node n, bool inMethod)
        {
            if (n is YieldNode && !inMethod)
                throw new RubyError(RT.SyntaxError(new RString($"{file}:{n.Line}: Invalid yield"), file));
            var outside = n switch // the rest is a scope of its own
            {
                DefNode d => d.receiver,
                ClassNode c => c.superclass,
                SingletonClassNode c => c.expression,
                _ => null,
            };
            bool inside = n is DefNode || inMethod && n is not (ClassNode or ModuleNode or SingletonClassNode);
            if (n is DefinedNode x)
                CheckDefined(x.value);
            else
                n.Kids(k => Check(k, k == outside ? inMethod : inside));

            // only what a method is called on, or a constant is looked up in, is evaluated
            void CheckDefined(Node of)
            {
                if (of is ParenthesesNode { body: StatementsNode { body: [var only] } })
                    CheckDefined(only);
                else if (((of as CallNode)?.receiver ?? (of as ConstantPathNode)?.parent) is { } receiver)
                    Check(receiver, inside);
            }
        }
    }
}
