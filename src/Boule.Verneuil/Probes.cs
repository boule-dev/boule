using System.Reflection.Emit;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

/// <summary>What code with probes tells TracePoint. See "TracePoint" in docs/architecture.md.</summary>
sealed partial class Fn
{
    int probed; // the line of the last probe. As in CRuby, only the first of the statements in a line has one
    LocalBuilder lineNow, // where the code is, for a return event that is not at its end
        returns, // whether a return is ending it
        started,
        leaves; // the value of a break in a block

    /// <summary>Prism marks the nodes that can begin a line: statements, or the condition of an if.</summary>
    internal static bool BeginsLine(Node n) => (n.Flags & 1) != 0 && n.Line > 0;

    /// <summary>
    /// Whether a method of a file that mentions TracePoint gets probes before a TracePoint is on: because it may run already when that happens,
    /// or because it makes a Proc that can be a target. The others get them when they are looked up, and are as fast as in other files until then.
    /// </summary>
    internal static bool NeedsProbesAtOnce(Node n)
    {
        bool found =
            n is ConstantReadNode { name: "TracePoint" } or ConstantPathNode { name: "TracePoint" } or LambdaNode
                or CallNode { name: "enable" or "disable" }
                or CallNode { name: "proc" or "lambda" or "new" or "define_method", block: BlockNode };
        n.Kids(k => found = found || NeedsProbesAtOnce(k));
        return found;
    }

    void Probe(Node n)
    {
        if (!C.Probes || n == null)
            return;
        // CRuby has it before the loop, not each time the condition is asked
        if (HasOwnLines(n))
            return;
        if (n is WhileNode or UntilNode && !BeginsLine(n))
            n = n is WhileNode w ? w.predicate : ((UntilNode)n).predicate;
        if (!BeginsLine(n) || n.Line == probed)
            return;
        probed = n.Line;
        if (lineNow != null)
        {
            I(probed);
            St(lineNow);
        }
        Trace("TraceLine", () => I(FirstLine(n)));
    }

    /// <summary>Whether the first thing it does is a statement with an event of its own.</summary>
    static bool HasOwnLines(Node n) =>
        n switch
        {
            BeginNode or ParenthesesNode or PreExecutionNode => true,
            LocalVariableWriteNode { value: BeginNode or ParenthesesNode } or InstanceVariableWriteNode { value: BeginNode or ParenthesesNode } => true,
            IfNode x => IsLiteral(x.predicate),
            UnlessNode x => IsLiteral(x.predicate),
            _ => false,
        };

    /// <summary>CRuby has no code for these if nobody uses the value, so no event either.</summary>
    static bool HasNoCode(Node n) => IsLiteral(n) || n is SelfNode or LocalVariableReadNode;

    static bool IsLiteral(Node n) => n is NilNode or TrueNode or FalseNode or IntegerNode or FloatNode or SymbolNode or StringNode;

    /// <summary>The line of what runs first: in an array over several lines, that of its first element.</summary>
    internal static int FirstLine(Node n) =>
        n switch
        {
            // this one is made only once and then copied
            ArrayNode or HashNode when IsConstant(n) => n.Line,
            ArrayNode { elements: [var first, ..] } => FirstLine(first),
            HashNode { elements: [AssocNode { key: var key }, ..] } => FirstLine(key),
            CallNode { receiver: ArrayNode or HashNode } x => FirstLine(x.receiver),
            LocalVariableWriteNode { value: ArrayNode or HashNode or CallNode } x => FirstLine(x.value),
            InstanceVariableWriteNode { value: ArrayNode or HashNode or CallNode } x => FirstLine(x.value),
            ReturnNode { arguments: ArgumentsNode { arguments: [ArrayNode or HashNode] } x } => FirstLine(x.arguments[0]),
            _ => n.Line,
        };

    static bool IsConstant(Node n) =>
        n switch
        {
            ArrayNode x => x.elements.All(IsConstant),
            HashNode x => x.elements.All(e => e is AssocNode a && IsConstant(a.key) && IsConstant(a.value)),
            _ => IsLiteral(n) && n is not StringNode,
        };

    /// <summary>Calls a method of RT if there is a TracePoint.</summary>
    void Trace(string name, Action values)
    {
        var none = g.DefineLabel();
        R("Tracing");
        g.Emit(Brfalse, none);
        values();
        Self();
        g.Emit(Ldarg_0);
        g.Emit(Ldarg_2);
        LoadEnvHere();
        R(name);
        g.MarkLabel(none);
    }

    /// <summary>The variables, or null if this code has none that a Binding could find.</summary>
    void LoadEnvHere()
    {
        if (own.Env != null && !own.Lazy)
            L(own.Env);
        else if (s.Block && ef != null)
        {
            g.Emit(Ldarg_0);
            g.Emit(Ldfld, ef);
        }
        else
            g.Emit(Ldnull);
    }

    bool HasOwnEvents => C.Probes && (s.N is DefNode || s.Block && s.N is not ProgramNode);

    void BeginTrace()
    {
        if (!HasOwnEvents)
            return;
        started = g.DeclareLocal(typeof(int));
        I(0);
        St(started);
        if (pieces == null) // these have no locals in common
        {
            lineNow = g.DeclareLocal(typeof(int));
            returns = g.DeclareLocal(typeof(int));
            I(0);
            St(returns);
            I(((Node)s.N).Line);
            St(lineNow);
        }
        Nl();
        St(ret);
        if (pieces == null && s.Block)
        {
            leaves = g.DeclareLocal(V);
            Nl();
            St(leaves);
        }
        g.BeginExceptionBlock();
    }

    /// <summary>For the event of a block that ends by a break, which has its value. By a return it has nil, as in CRuby.</summary>
    void Leaves(LocalBuilder value)
    {
        if (leaves == null)
            return;
        L(value);
        St(leaves);
    }

    void TraceStart()
    {
        if (started == null)
            return;
        I(1);
        St(started);
        Trace("TraceStart", () => { });
    }

    /// <summary>The line of the event is the one where the code is, not the end.</summary>
    void NoteReturn()
    {
        if (returns == null)
            return;
        I(1);
        St(returns);
    }

    void EndTrace()
    {
        if (started == null)
            return;
        if (returns != null)
        {
            var known = g.DefineLabel();
            L(returns);
            g.Emit(Brtrue, known);
            I(0);
            St(lineNow);
            g.MarkLabel(known);
        }
        g.BeginFinallyBlock();
        var none = g.DefineLabel();
        L(started);
        g.Emit(Brfalse, none);
        Trace("TraceEnd", () =>
        {
            L(ret);
            if (leaves != null)
            {
                var plain = g.DefineLabel();
                L(ret);
                R("IsUnw");
                g.Emit(Brfalse, plain);
                g.Emit(Pop);
                L(leaves);
                g.MarkLabel(plain);
            }
            if (lineNow != null)
                L(lineNow);
            else
                I(0);
        });
        g.MarkLabel(none);
        g.EndExceptionBlock();
    }
}
