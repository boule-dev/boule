using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Boule.Runtime;

namespace Boule.Verneuil;

public unsafe partial class Loader
{
    [StructLayout(LayoutKind.Sequential)]
    struct Buf
    {
        public nuint L,
            C;
        public byte* V;
    }

    [DllImport("prism")]
    static extern void pm_serialize_parse(Buf* b, byte* src, nuint size, byte* data);

    [DllImport("prism")]
    static extern void pm_buffer_free(Buf* b);

    byte[] d,
        src;
    int p;
    uint cpool;
    bool wantsTraces,
        mentionsTracePoint;

    string[] cc;
    int[] lines;
    int l0;
    List<(int Start, int Length)> comments;
    readonly List<DefNode> defs = [];
    List<Node> regexps; // the literals to check, or null

    /// <summary>Whether string literals are frozen in files that do not say it: --enable=frozen-string-literal</summary>
    public static bool? FrozenStrings;

    /// <param name="comments">Receives where the comments are, in bytes.</param>
    /// <param name="known">The source was compiled before, so there is no need to check it.</param>
    /// <param name="types">Whether each def is to know its RBS types.</param>
    /// <param name="wrap">The options -a, -e, -l, -n and -p, as pm_options_t has them in command_line</param>
    /// <param name="encoding">Of the source, if a comment in it does not say another. UTF-8 if null.</param>
    public static ProgramNode Parse(
        byte[] source,
        string file,
        int line = 1,
        List<(string[] Names, byte Forwarding)> scopes = null,
        List<(int Start, int Length)> comments = null,
        bool known = false,
        string encoding = null,
        bool types = false,
        byte wrap = 0
    )
    {
        var ms = new MemoryStream();
        var bw = new BinaryWriter(ms);
        var fb = Encoding.UTF8.GetBytes(file);
        bw.Write(fb.Length);
        bw.Write(fb);
        bw.Write(line);
        var name = Encoding.ASCII.GetBytes(encoding ?? "");
        bw.Write(name.Length);
        bw.Write(name);
        bw.Write((sbyte)(FrozenStrings switch { true => 1, false => -1, null => 0 }));
        bw.Write(wrap);
        bw.Write(new byte[5]);
        bw.Write(scopes?.Count ?? 0);
        if (scopes != null)
            foreach (var (names, forwarding) in scopes)
            {
                bw.Write(names.Length);
                bw.Write(forwarding);
                foreach (var l in names)
                {
                    var b0 = Encoding.UTF8.GetBytes(l);
                    bw.Write(b0.Length);
                    bw.Write(b0);
                }
            }
        bw.Write(0L);
        var opt = ms.ToArray();
        fixed (byte* od = opt)
            return Parse0(source, file, od, line, comments, known, types && RbsComments.MayBeIn(source));
    }

    static ProgramNode Parse0(
        byte[] source,
        string file,
        byte* od,
        int line,
        List<(int Start, int Length)> comments,
        bool known,
        bool types
    )
    {
        if (types)
            comments ??= [];
        var root = new Loader
        {
            d = Serialize(source, od),
            src = source,
            l0 = line - 1,
            comments = comments,
            regexps = known ? null : [],
        }.Header(file);
        if (types)
            MethodTypes.Attach(
                root,
                source,
                comments,
                // who uses a gem cannot do anything about it
                (at, text) => root.HasWarned |= !known && RT.WarnOfSource($"{file}:{at + line - 1}", text, onlyVerbose: GemDirectories.IsInstalled(file)),
                correct: WrongTypes.CorrectionsIn(file)
            );
        return root;
    }

    static byte[] Serialize(byte[] source, byte* options)
    {
        Buf b = default;
        fixed (byte* s = source.Length == 0 ? new byte[1] : source)
        {
            pm_serialize_parse(&b, s, (nuint)source.Length, options);
            var o = new Span<byte>(b.V, (int)b.L).ToArray();
            pm_buffer_free(&b);
            return o;
        }
    }

    /// <summary>Whether a program, which may have mistakes, has a line __END__ that ends it.</summary>
    public static bool HasData(byte[] source) => new Loader { d = Serialize(source, null), src = source }.Start().Data >= 0;

    int B() => d[p++];

    uint U()
    {
        uint r = 0;
        int s = 0;
        for (; ; )
        {
            byte b = d[p++];
            r |= (uint)(b & 127) << s;
            if (b < 128)
                return r;
            s += 7;
        }
    }

    uint U4()
    {
        var r = BitConverter.ToUInt32(d, p);
        p += 4;
        return r;
    }

    void Skip4() => p += 4;

    void Loc()
    {
        U();
        U();
    }

    void OLoc()
    {
        if (d[p++] != 0)
            Loc();
    }

    byte[] FStr()
    {
        if (B() == 1)
        {
            int o = (int)U(),
                l = (int)U();
            return src.AsSpan(o, l).ToArray();
        }
        return Str();
    }

    byte[] Str()
    {
        int n = (int)U();
        var r = d.AsSpan(p, n).ToArray();
        p += n;
        return r;
    }

    double Dbl()
    {
        var r = BitConverter.ToDouble(d, p);
        p += 8;
        return r;
    }

    BigInteger Int()
    {
        bool neg = B() != 0;
        int n = (int)U();
        BigInteger r = 0;
        for (int i = 0; i < n; i++)
            r |= (BigInteger)U() << (32 * i);
        return neg ? -r : r;
    }

    const int MostLevels = 20_000;
    int depth;

    Node N()
    {
        // as many as CRuby can do at least; with more, collecting garbage takes minutes, as it looks through the whole stack each time
        if (++depth > MostLevels)
            Compiler.FailTooDeep();
        Compiler.NeedStack();
        var n = N(B());
        depth--;
        return n;
    }

    Node ON()
    {
        if (d[p] == 0)
        {
            p++;
            return null;
        }
        return N();
    }

    Node[] NA()
    {
        var r = new Node[U()];
        for (int i = 0; i < r.Length; i++)
            r[i] = N();
        return r;
    }

    string[] CA()
    {
        var r = new string[U()];
        for (int i = 0; i < r.Length; i++)
            r[i] = C();
        return r;
    }

    string C()
    {
        uint i = U();
        if (i == 0)
            return null;
        if (cc[i - 1] != null)
            return cc[i - 1];
        int o = (int)(cpool + (i - 1) * 8);
        uint st = BitConverter.ToUInt32(d, o);
        int len = (int)BitConverter.ToUInt32(d, o + 4);
        var s =
            (st & 0x80000000) != 0
                ? Text(d.AsSpan((int)(st & 0x7fffffff), len))
                : Text(src.AsSpan((int)st, len));
        if (s is "backtrace" or "backtrace_locations" or "full_message" or "$@")
            wantsTraces = true;
        mentionsTracePoint |= s is "TracePoint" or "set_trace_func";
        return cc[i - 1] = string.Intern(s);
    }

    int Index(int offset)
    {
        int i = lines.AsSpan().BinarySearch(offset);
        return i < 0 ? ~i - 1 : i;
    }

    // line of an optional location, or 0
    int LocLine(out int end)
    {
        end = 0;
        return d[p++] == 0 ? 0 : GivenLocLine(out end);
    }

    int GivenLocLine() => GivenLocLine(out _);

    int GivenLocLine(out int end)
    {
        int start = (int)U();
        end = start + (int)U();
        return Index(start) + 1 + l0;
    }

    int LastLineOf(Node n) => Index(n.Start + n.Len - 1) + 1 + l0;

    /// <summary>Where a call ends for the library `coverage`: without its block, and as in CRuby also without empty parentheses.</summary>
    int EndOfCall(CallNode n, int message)
    {
        int closing = 0;
        if (d[p++] != 0)
            GivenLocLine(out closing);
        int arguments = n.arguments is { } x ? Math.Max(closing, x.Start + x.Len) : 0;
        return message == 0 ? closing : Math.Max(arguments, message);
    }

    void Pos(Node n)
    {
        n.Id = (int)U();
        n.Start = (int)U();
        n.Len = (int)U();
        int i = Index(n.Start);
        n.Line = i + 1 + l0;
        n.Col = n.Start - lines[i] + 1;
        int end = n.Start + n.Len,
            eol = i + 1 < lines.Length ? lines[i + 1] - 1 : src.Length;
        if (n is RegularExpressionNode or MatchLastLineNode)
            regexps?.Add(n);
        n.EndCol = Math.Max(n.Col + 1, Math.Min(end, eol) - lines[i] + 1);
    }

    /// <summary>Reads what comes before the errors.</summary>
    /// <returns>Data is where __END__ is, or -1</returns>
    (string Encoding, int Data) Start()
    {
        p = 9;
        var sourceEncoding = Encoding.ASCII.GetString(Str());
        U();
        lines = new int[U()];
        for (int i = 0; i < lines.Length; i++)
            lines[i] = (int)U();
        for (uint n = U(); n > 0; n--)
        {
            U();
            int start = (int)U(),
                length = (int)U();
            comments?.Add((start, length));
        }
        for (uint n = U(); n > 0; n--)
        {
            Loc();
            Loc();
        }
        int data = -1;
        if (B() != 0)
        {
            data = (int)U();
            U();
        }
        return (sourceEncoding, data);
    }

    REnc encoding; // of the source

    /// <summary>A name in the source.</summary>
    string Text(Span<byte> name) => NameText.Name(name, encoding);

    ProgramNode Header(string file)
    {
        var (sourceEncoding, data) = Start();
        var errors = new SyntaxErrors(
            src,
            lines,
            l0 + 1,
            file,
            REnc.Find(sourceEncoding) ?? REnc.Utf8
        );
        for (uint n = U(); n > 0; n--)
        {
            U();
            errors.Add(Encoding.UTF8.GetString(Str()), (int)U(), (int)U(), B());
        }
        bool hasWarned = false;
        for (uint n = U(); n > 0; n--)
        {
            U();
            var text = Encoding.UTF8.GetString(Str());
            int line = Index((int)U()) + 1 + l0;
            U();
            bool onlyVerbose = B() != 0;
            if (regexps != null)
                hasWarned |= RT.WarnOfSource($"{file}:{line}", text, onlyVerbose);
        }
        if (errors.Error() is { } error)
            throw error;
        cpool = U4();
        cc = new string[U()];
        this.encoding = REnc.Find(sourceEncoding) ?? REnc.Utf8;
        var root = (ProgramNode)N();
        (root.Encoding, root.Data, root.WantsTraces, root.MentionsTracePoint, root.LineStarts) = (sourceEncoding, data, wantsTraces, mentionsTracePoint, lines);
        foreach (var n in regexps ?? [])
            hasWarned |= RT.CheckLiteral(
                (n as RegularExpressionNode)?.unescaped ?? ((MatchLastLineNode)n).unescaped,
                sourceEncoding,
                Fn.RxF(n.Flags),
                file,
                n.Line
            );
        root.HasWarned = hasWarned;
        BlocksOfNamesakes.Mark(root, defs);
        // the names alone are cheap to look for, and most files have none
        root.Refines =
            (Contains("using"u8) || Contains("refine"u8) || Contains("import_methods"u8)) && CallsRefinements(root);
        if (Contains("eval"u8) && Contains("alias"u8))
            NoteAliases(root);
        root.AsksBlocks = (Contains("binding"u8) || Contains("set_trace_func"u8)) && AsksBlocks(root);
        if (Contains("debug"u8) || Contains("binding"u8))
        {
            root.CallsDebugger = CallsDebugger(root);
            root.LoadsDebugger = Contains("debug"u8) && LoadsDebugger(root);
        }
        return root;
    }

    /// <summary>Whether a debugger can stop there: `debugger`, `binding.break` and the like. Also irb, which can start one.</summary>
    internal static bool CallsDebugger(Node n)
    {
        bool found = n is CallNode { receiver: null, name: "debugger" } or CallNode { receiver: CallNode { receiver: null, name: "binding" }, name: "break" or "b" or "irb" };
        n.Kids(k => found = found || CallsDebugger(k));
        return found;
    }

    /// <summary>Whether it requires the gem debug, which has to know all of a file that runs already.</summary>
    static bool LoadsDebugger(Node n)
    {
        bool found = n is CallNode { receiver: null, name: "require", arguments: ArgumentsNode { arguments: [StringNode library] } } && NameIn(library) is "debug" or "debug/session" or "debug/start" or "debug/open" or "debug/open_nonstop";
        n.Kids(k => found = found || LoadsDebugger(k));
        return found;
    }

    bool Contains(ReadOnlySpan<byte> name) => Compiler.Mentions(src, name);

    internal static bool CallsRefinementMethod(Node n)
    {
        if (n is not CallNode c)
            return false;
        return CalledName(c) is "refine" or "using" or "import_methods"
            // with a binding, it lasts longer than the eval
            || c.name == "eval" && c.arguments is ArgumentsNode { arguments: var args } && args.Any(MentionsUsing);
    }

    /// <summary>The name of the called method, also for send with a literal. Null if send gets another name.</summary>
    internal static string CalledName(CallNode c) =>
        c.name is "send" or "__send__" or "public_send" && c.arguments is ArgumentsNode { arguments: [var first, ..] }
            ? NameIn(first)
            : c.name;

    internal static bool CallsRefinements(Node n)
    {
        bool found = CallsRefinementMethod(n);
        n.Kids(k => found = found || CallsRefinements(k));
        return found;
    }

    /// <summary>Whether it calls `binding` on something, which may be a block. Without a receiver it is Kernel's. set_trace_func gives one to its Proc.</summary>
    static bool AsksBlocks(Node n)
    {
        bool found = n is CallNode { receiver: not (null or SelfNode) } c && CalledName(c) == "binding" && (Compiler.Evaluates(c) == null || Compiler.AsksOther(c))
            || n is BlockArgumentNode { expression: SymbolNode name } && NameIn(name) == "binding"
            || n is CallNode { name: "set_trace_func" };
        n.Kids(k => found = found || AsksBlocks(k));
        return found;
    }

    /// <summary>Marks the calls of names that the file gives to eval and the like.</summary>
    static void NoteAliases(Node root)
    {
        var known = new Dictionary<string, string>();
        void Search(Node n)
        {
            var (name, of) = n switch
            {
                AliasMethodNode a => (a.new_name, a.old_name),
                CallNode { name: "alias_method", arguments: ArgumentsNode { arguments: [var a, var b] } } => (a, b),
                _ => default,
            };
            if (of != null && NameIn(name) is { } made && NameIn(of) is { } old && RT.RunsCode(old))
                known[made] = old;
            n.Kids(Search);
        }
        void Mark(Node n)
        {
            if (n is CallNode c && known.TryGetValue(c.name, out var old))
                c.RunsCode = old;
            n.Kids(Mark);
        }
        Search(root);
        if (known.Count > 0)
            Mark(root);
    }

    /// <summary>The value of a String or Symbol literal, otherwise null.</summary>
    internal static string NameIn(Node n) =>
        n switch
        {
            SymbolNode s => Encoding.UTF8.GetString(s.unescaped),
            StringNode s => Encoding.UTF8.GetString(s.unescaped),
            _ => null,
        };

    static bool MentionsUsing(Node n)
    {
        bool found = NameIn(n)?.Contains("using") == true;
        n.Kids(k => found = found || MentionsUsing(k));
        return found;
    }
}
