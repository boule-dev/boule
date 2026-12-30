namespace Boule.Verneuil;

/// <summary>
/// Values of a `case` in a row, perhaps of several branches, that are literals. To compare with one of them has no effect, and always the same result, so
/// a table (CaseTable) can tell which is the first that fits.
/// </summary>
sealed class LiteralRun
{
    public readonly List<Node> Values = [];

    /// <summary>The branch of each value, or the piece with that branch.</summary>
    public readonly List<Node> Branches = [];

    /// <summary>The value or piece after the last one, or null if there is none.</summary>
    public Node Next;

    /// <param name="branches">Of a `case`. Some can be pieces (see Pieces). One in which all values are literals has a table of its own for them</param>
    /// <returns>The runs by their first value. Even for one value the table is faster than RT.CaseEq</returns>
    public static Dictionary<Node, LiteralRun> In(Node[] branches)
    {
        var found = new Dictionary<Node, LiteralRun>();
        var run = new LiteralRun();
        foreach (var b in branches)
            if (b is WhenNode w)
                foreach (var c in w.conditions)
                    if (IsLiteral(c))
                    {
                        run.Values.Add(c);
                        run.Branches.Add(w);
                    }
                    else
                        End(c);
            else if (ValuesIn(b) is var values && values.All(IsLiteral))
                foreach (var c in values)
                {
                    run.Values.Add(c);
                    run.Branches.Add(b);
                }
            else
                End(b);
        End(null);
        return found;

        void End(Node next)
        {
            run.Next = next;
            if (run.Values.Count > 0)
                found[run.Values[0]] = run;
            run = new();
        }
    }

    /// <summary>All that a branch, or a piece with branches, compares with.</summary>
    public static IEnumerable<Node> ValuesIn(Node n) => n is WhenNode w ? w.conditions : ((CaseNode)n).conditions.SelectMany(ValuesIn);

    static bool IsLiteral(Node n) => n is SymbolNode or StringNode || n is IntegerNode i && i.value >= long.MinValue && i.value <= long.MaxValue;
}
