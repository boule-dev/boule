namespace Boule.Verneuil;

/// <summary>
/// About how many operators and instance variables one call of a method runs. In a method of middle size, all of them become calls unless it is
/// divided (Pieces). But then each call makes an array for the variables of all pieces, which is only worth it if much of the method runs: not
/// for a `case` with many branches, and not if it mostly returns at the start.
/// </summary>
static class Work
{
    /// <summary>
    /// With this much, dividing gains more than the array costs. Measured: one operator that is a call takes 2 to 5 ns longer, the array 50 to 250 ns.
    /// </summary>
    const int Much = 90;

    // a loop runs its body more than once, nobody knows how often
    const int Rounds = 10;

    public static bool IsMuch(Node body) => Of(body) >= Much;

    static double Of(Node n)
    {
        switch (n)
        {
            case null or DefNode or ClassNode or ModuleNode or SingletonClassNode or BlockNode or LambdaNode or RescueNode:
                return 0;
            case StatementsNode x:
                double all = 0,
                    reached = 1;
                foreach (var s in x.body)
                {
                    all += reached * Of(s);
                    if (MayLeave(s))
                        reached /= 2;
                }
                return all;
            case IfNode x:
                return Of(x.predicate) + (Of(x.statements) + Of(x.subsequent)) / 2;
            case UnlessNode x:
                return Of(x.predicate) + (Of(x.statements) + Of(x.else_clause)) / 2;
            case AndNode x:
                return Of(x.left) + Of(x.right) / 2;
            case OrNode x:
                return Of(x.left) + Of(x.right) / 2;
            case CaseNode x:
                return Of(x.predicate) + OneOf(x.conditions, x.else_clause);
            case CaseMatchNode x:
                return Of(x.predicate) + OneOf(x.conditions, x.else_clause);
            case WhenNode x:
                return Of(x.statements);
            case InNode x:
                return Of(x.statements);
            case WhileNode or UntilNode:
                return Rounds * Kids(n);
            case CallNode { receiver: not null } x when char.IsAsciiLetter(x.name[0]) || x.name[0] is '_' or > '\x7f':
                return Kids(n);
            case CallNode { receiver: null }:
                return Kids(n);
            case CallNode or LocalVariableOperatorWriteNode or CallOperatorWriteNode:
                return 1 + Kids(n);
            case InstanceVariableReadNode or InstanceVariableWriteNode or InstanceVariableAndWriteNode or InstanceVariableOrWriteNode:
                return 1 + Kids(n);
            case InstanceVariableOperatorWriteNode or IndexOperatorWriteNode or IndexAndWriteNode or IndexOrWriteNode:
                return 2 + Kids(n);
            default:
                return Kids(n);
        }
    }

    static double Kids(Node n)
    {
        double all = 0;
        n.Kids(k => all += Of(k));
        return all;
    }

    static double OneOf(Node[] branches, Node otherwise) => (branches.Sum(Of) + Of(otherwise)) / (branches.Length + (otherwise == null ? 0 : 1));

    /// <summary>Whether a statement can end the method, so that those after it are not reached each time.</summary>
    static bool MayLeave(Node n) =>
        n switch
        {
            ReturnNode => true,
            IfNode x => MayLeave(x.statements) || MayLeave(x.subsequent),
            UnlessNode x => MayLeave(x.statements) || MayLeave(x.else_clause),
            ElseNode x => MayLeave(x.statements),
            StatementsNode x => x.body.Any(MayLeave),
            AndNode x => MayLeave(x.right),
            OrNode x => MayLeave(x.right),
            CaseNode x => x.conditions.Any(MayLeave) || MayLeave(x.else_clause),
            CaseMatchNode x => x.conditions.Any(MayLeave) || MayLeave(x.else_clause),
            WhenNode x => MayLeave(x.statements),
            InNode x => MayLeave(x.statements),
            _ => false,
        };
}
