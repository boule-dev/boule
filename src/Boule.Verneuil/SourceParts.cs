using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>Finds the methods, blocks and classes in a source and the lines where CRuby has events, so that a debugger knows where it can stop.</summary>
static class SourceParts
{
    const string LineEvent = "RUBY_EVENT_LINE",
        Call = "RUBY_EVENT_CALL",
        Return = "RUBY_EVENT_RETURN",
        BlockCall = "RUBY_EVENT_B_CALL",
        BlockReturn = "RUBY_EVENT_B_RETURN",
        Class = "RUBY_EVENT_CLASS",
        End = "RUBY_EVENT_END";

    /// <param name="source">Null for a file.</param>
    public static CodePart Of(byte[] source, string file, int line, bool ofProgram)
    {
        var root =
            source != null ? Loader.Parse(source, file, line, known: true)
            : ofProgram && Compiler.MainAgain(file) is { } main ? main
            : Loader.Parse(RT.ReadFile(file), file, known: true);
        var lines = CoveragePlan.Of(root, line).Lines;
        int last = Math.Max(line, root.LineStarts.Length + line - 1);
        var all = new CodePart("top", line, 0, last, 0, 0, [], [], []);
        Search(root, all);
        return all;

        void Search(Node n, CodePart around)
        {
            if (lines.TryGetValue(n, out int at))
                Add(around, at, LineEvent);
            var outside = n switch // evaluated before it begins
            {
                DefNode d => d.receiver,
                ClassNode c => c.superclass,
                SingletonClassNode c => c.expression,
                ForNode f => f.collection,
                _ => null,
            };
            var inside = n switch
            {
                DefNode d => New(n, "method", d.Line, d.LastLine, 0, d.parameters),
                ClassNode c => New(n, "class", c.Line, c.LastLine, 0),
                ModuleNode m => New(n, "class", m.Line, m.LastLine, 0),
                SingletonClassNode c => New(n, "class", c.Line, c.LastLine, 0),
                BlockNode b => New(n, "block", b.Line, b.LastLine, around.Depth + 1, b.parameters),
                LambdaNode l => New(n, "block", l.OpenLine != 0 ? l.OpenLine : l.Line, l.LastLine, around.Depth + 1, l.parameters),
                ForNode f => New(n, "block", f.Line, f.LastLine, around.Depth + 1),
                _ => around,
            };
            if (inside != around)
                around.Inside.Add(inside);
            n.Kids(k => Search(k, k == outside ? around : inside));
            if (inside == around || n is SingletonClassNode) // CRuby has no events for the start and end of `class << x`
                return;
            var (first, end) = n is DefNode ? (Call, Return) : inside.Type == "class" ? (Class, End) : (BlockCall, BlockReturn);
            // CRuby gives the first instruction the event of the start, and the last one, which has the last line, that of the end
            int start = FirstLine(BodyOf(n)) is not 0 and var body ? body : inside.Line;
            Add(inside, start, first);
            Add(inside, inside.LastLine, end);
        }

        // not one in a default value
        int FirstLine(Node n)
        {
            int at = 0;
            if (n == null || lines.TryGetValue(n, out at))
                return at;
            n.Kids(k => at = at != 0 ? at : FirstLine(k));
            return at;
        }

        CodePart New(Node n, string type, int line, int last, int depth, Node parameters = null) =>
            new(type, line, ColumnOf(n is LambdaNode ? n.Start + 2 : n.Start), Math.Max(line, last), ColumnOf(n.Start + n.Len), depth, [.. Names(parameters)], [], []);

        int ColumnOf(int at)
        {
            int i = Array.BinarySearch(root.LineStarts, at);
            return at - root.LineStarts[i >= 0 ? i : Math.Max(~i - 1, 0)];
        }

        static void Add(CodePart part, int line, string name)
        {
            if (!part.Events.TryGetValue(line, out var known))
                part.Events[line] = known = [];
            if (!known.Contains(name))
                known.Add(name);
        }
    }

    static Node BodyOf(Node n) =>
        n switch
        {
            DefNode d => d.body,
            ClassNode c => c.body,
            ModuleNode m => m.body,
            BlockNode b => b.body,
            LambdaNode l => l.body,
            ForNode f => f.statements,
            _ => null,
        };

    /// <summary>The parameters that have a name of their own.</summary>
    static IEnumerable<string> Names(Node parameters) =>
        Signature.NamesIn(Compiler.ParametersOf(parameters));
}
