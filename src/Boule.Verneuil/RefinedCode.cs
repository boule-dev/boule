namespace Boule.Verneuil;

/// <summary>
/// Finds the code of a file that refinements can be active in; the rest compiles as usual. `using` in the main program or the body of a
/// class counts for the code after it and for the blocks of that body, also earlier ones. `refine` counts only for its block.
/// </summary>
static class RefinedCode
{
    /// <summary>The scopes that refinements can be active in: the nodes of defs, blocks, class bodies and the program.</summary>
    public static HashSet<Node> In(ProgramNode root)
    {
        var found = new HashSet<Node>(ReferenceEqualityComparer.Instance);
        Body(root, root.statements, found);
        return found;
    }

    /// <summary>Whether the code calls import_methods.</summary>
    public static bool Imports(Node n)
    {
        bool found = n is CallNode c && Loader.CalledName(c) == "import_methods";
        n.Kids(k => found = found || Imports(k));
        return found;
    }

    static bool IsBody(Node n) => n is DefNode or ClassNode or ModuleNode or SingletonClassNode;

    /// <summary>The parts of a class or def that run in the code around it.</summary>
    static Node[] Around(Node n) =>
        n switch
        {
            ClassNode c => [c.constant_path, c.superclass],
            ModuleNode m => [m.constant_path],
            SingletonClassNode s => [s.expression],
            DefNode d => [d.receiver],
            _ => [],
        };

    static bool IsBlock(Node n) => n is BlockNode or LambdaNode or PostExecutionNode;

    static bool IsRefineWithBlock(Node n) => n is CallNode { name: "refine", block: BlockNode };

    static void Body(Node scope, Node body, HashSet<Node> found)
    {
        Node[] parts = body is StatementsNode s ? s.body : [body];
        int first = Array.FindIndex(parts, Activates);
        if (first >= 0)
            found.Add(scope);
        for (int i = 0; i < parts.Length; i++)
            if (first >= 0 && i >= first)
                All(parts[i], found);
            else
                Before(parts[i], first >= 0, found);
    }

    /// <summary>Whether code of this body, not of one inside it, may call `using`, or `refine` other than with a block.</summary>
    static bool Activates(Node n)
    {
        if (n == null)
            return false;
        if (IsBody(n))
            return Around(n).Any(Activates);
        bool found = Loader.CallsRefinementMethod(n) && !IsRefineWithBlock(n);
        n.Kids(k => found = found || !(IsRefineWithBlock(n) && k is BlockNode) && Activates(k));
        return found;
    }

    /// <param name="later">There is a `using` after this in the same body.</param>
    static void Before(Node n, bool later, HashSet<Node> found)
    {
        if (n == null)
            return;
        foreach (var part in Around(n))
            Before(part, later, found);
        switch (n)
        {
            case DefNode d:
                if (Loader.CallsRefinements(d))
                    All(d, found);
                break;
            case ClassNode c:
                Body(c, c.body, found);
                break;
            case ModuleNode m:
                Body(m, m.body, found);
                break;
            case SingletonClassNode m:
                Body(m, m.body, found);
                break;
            case var _ when IsBlock(n) && later: // it may run after the `using`
                All(n, found);
                break;
            default:
                n.Kids(k =>
                {
                    if (IsRefineWithBlock(n) && k is BlockNode)
                        All(k, found);
                    else
                        Before(k, later, found);
                });
                break;
        }
    }

    static void All(Node n, HashSet<Node> found)
    {
        if (n == null)
            return;
        if (IsBody(n) || IsBlock(n))
            found.Add(n);
        n.Kids(k => All(k, found));
    }
}
