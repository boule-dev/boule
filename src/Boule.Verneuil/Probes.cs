using System.Reflection.Emit;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

/// <summary>What code with probes tells TracePoint. See "TracePoint" in docs/architecture.md.</summary>
sealed partial class Fn
{
    LocalBuilder lineNow, // where the code is, for a return event that is not at its end
        returns, // whether a return is ending it
        started,
        leaves; // the value of a break in a block

    /// <summary>
    /// Whether a method of a file that mentions TracePoint or set_trace_func gets probes before a TracePoint is on: because it may run already when that happens,
    /// or because it makes a Proc that can be a target. The others get them when they are looked up, and are as fast as in other files until then.
    /// </summary>
    internal static bool NeedsProbesAtOnce(Node n) => NeedsProbesForTrace(n) || Loader.CallsDebugger(n);

    static bool NeedsProbesForTrace(Node n)
    {
        bool found =
            n is ConstantReadNode { name: "TracePoint" } or ConstantPathNode { name: "TracePoint" } or LambdaNode
                or CallNode { name: "enable" or "disable" or "set_trace_func" }
                or CallNode { name: "proc" or "lambda" or "new" or "define_method", block: BlockNode };
        n.Kids(k => found = found || NeedsProbesForTrace(k));
        return found;
    }

    /// <summary>The event of a line, if CRuby has one for this node.</summary>
    void Probe(Node n)
    {
        if (!C.Probes || !C.EventLines.TryGetValue(n, out int line))
            return;
        if (lineNow != null)
        {
            I(n.Line);
            St(lineNow);
        }
        if (!C.OfDebugger && Loader.CallsDebugger(n))
        {
            Origin();
            R("MayStop");
        }
        Trace("TraceLine", () => I(line));
    }

    /// <summary>Calls a method of RT if there is a TracePoint.</summary>
    void Trace(string name, Action values)
    {
        var none = g.DefineLabel();
        R("Tracing");
        g.Emit(Brfalse, none);
        values();
        Origin();
        R(name);
        g.MarkLabel(none);
    }

    /// <summary>Self, the Code or Proc, the block and the variables.</summary>
    void Origin()
    {
        Self();
        g.Emit(Ldarg_0);
        g.Emit(Ldarg_2);
        LoadEnvHere();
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

    /// <summary>A file, a class or an eval, whose start and end only a debugger wants to know.</summary>
    bool IsOnlyFrame => C.Probes && C.NotesFrames && !HasOwnEvents;

    void BeginTrace()
    {
        if (!HasOwnEvents && !IsOnlyFrame)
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

    /// <param name="body">Its first line is the one that a backtrace has during the event, as in CRuby. Those that a debugger shows start there, too.</param>
    void TraceStart(Node body)
    {
        if (started == null)
            return;
        I(1);
        St(started);
        if (HasOwnEvents && s.Block)
        {
            bool hasDefaults = HasDefaults((Node)s.N);
            Mark(hasDefaults ? ((Node)s.N).Line : FirstLine(body));
            Trace("TraceMethodStart", () => I(hasDefaults ? 0 : 1));
        }
        Mark(FirstLine(body));
        Trace(IsOnlyFrame ? "EnterFrame" : "TraceStart", () => { });
    }

    static bool HasDefaults(Node block) =>
        ((block as BlockNode)?.parameters ?? (block as LambdaNode)?.parameters) is BlockParametersNode { parameters: ParametersNode all }
        && (all.optionals.Length > 0 || all.keywords.Any(k => k is OptionalKeywordParameterNode));

    /// <summary>The line of the first event in it, or 0.</summary>
    int FirstLine(Node n)
    {
        int at = 0;
        if (n == null || C.EventLines.TryGetValue(n, out at))
            return at;
        n.Kids(k => at = at != 0 ? at : FirstLine(k));
        return at;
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
        if (IsOnlyFrame)
            Trace("LeaveFrame", () => { });
        else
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
