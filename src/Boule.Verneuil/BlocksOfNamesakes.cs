namespace Boule.Verneuil;

/// <summary>
/// CRuby does not warn that a method ignores its block if any method of that name uses one, as the caller may not know which it gets. For CRuby, that is any
/// method it has compiled, also one that never gets defined, like one of two in an if and its else.
/// </summary>
static class BlocksOfNamesakes
{
    /// <param name="defs">All in the program.</param>
    internal static void Mark(ProgramNode program, List<DefNode> defs)
    {
        var names = new HashSet<string>();
        bool repeats = false;
        foreach (var d in defs)
            repeats |= !names.Add(d.name);
        if (!repeats)
            return;
        HashSet<Node> skipped = null;
        foreach (var same in defs.GroupBy(d => d.name))
        {
            if (!same.Skip(1).Any())
                continue;
            var uses = same.ToLookup(Compiler.UsesBlock);
            if (!uses[true].Any() || !uses[false].Any())
                continue;
            if (skipped == null)
                AddSkipped(program, false, skipped = []);
            if (uses[true].All(skipped.Contains))
                continue;
            foreach (var d in uses[false])
                d.NamesakeUsesBlock = true;
        }
    }

    /// <summary>Those in branches that CRuby does not compile, because the condition is a literal.</summary>
    static void AddSkipped(Node n, bool skips, HashSet<Node> all)
    {
        if (skips && n is DefNode)
            all.Add(n);
        var (condition, then, otherwise) = n switch
        {
            IfNode x => (x.predicate, x.statements, x.subsequent),
            UnlessNode x => (x.predicate, x.else_clause, x.statements),
            _ => default,
        };
        var never = IsAlways(condition) switch
        {
            true => otherwise,
            false => then,
            null => null,
        };
        n.Kids(k => AddSkipped(k, skips || k == never, all));
    }

    static bool? IsAlways(Node condition) =>
        condition switch
        {
            ParenthesesNode { body: StatementsNode { body: [var x] } } => IsAlways(x),
            FalseNode or NilNode => false,
            TrueNode or SourceLineNode or IntegerNode or FloatNode or RationalNode or ImaginaryNode or SymbolNode or StringNode or RegularExpressionNode => true,
            _ => null,
        };
}
