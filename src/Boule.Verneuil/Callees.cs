using System.Reflection.Emit;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

// Methods that become part of the method that calls them: those with a yield, together with the block (LoopPlan decides which), and small ones
// (SmallMethods)
sealed partial class Fn
{
    /// <summary>The method whose code is being emitted, if it is not the one that this all belongs to.</summary>
    Callee callee;

    sealed class Callee
    {
        /// <summary>As backtraces show the method.</summary>
        public string Label;

        /// <summary>The method that this one has become part of, if that is not the one of the Fn either.</summary>
        public Callee Outer;

        /// <summary>The block of the call, null if it has none.</summary>
        public Node Given;

        /// <summary>The call in the method that passes the block on, if it does not yield itself.</summary>
        public CallNode Pass;
        public LocalBuilder Self,
            Home,
            Result;

        /// <summary>Self, if it is an object that is not made. Then there is no Home: it is this method of the site.</summary>
        public TemporaryObject Temporary;
        public FieldBuilder Site;
        public int Method;

        /// <summary>Where the result goes instead, if that is such an object.</summary>
        public TemporaryObject Into;

        /// <summary>Where a return goes, and where a break in the block does, past the check of what the method returns.</summary>
        public Label End,
            Left;

        /// <summary>How much of cx is around the call.</summary>
        public int Depth;

        /// <summary>The scope and the file with the call.</summary>
        public Scope Outside;
        public string OutsideFile;

        /// <summary>The block as an object, which is only needed for a call that gets it. Each has a new one.</summary>
        public LocalBuilder Block;

        /// <summary>It has just been made, for the next call.</summary>
        public bool HasBlock;
        public bool Breaks;
    }

    readonly string ownFile;

    /// <summary>The file of the code here, null if it is the one of this method.</summary>
    string FileHere => C.File == ownFile ? null : C.File;

    void CallFound(CallNode c, FieldBuilder site, bool own, LocalBuilder r, LocalBuilder p, LocalBuilder[] ts, LocalBuilder method = null)
    {
        if (method != null)
            L(method);
        else
        {
            g.Emit(Ldsfld, site);
            L(r);
            LookFrom(own);
        }
        if (p != null && !C.InPrelude)
        {
            L(p);
            I(ShapeOf(c.arguments is ArgumentsNode { arguments: var all } ? all : [], c.block));
            R("Given");
        }
        GiveCell();
        L(r);
        if (p == null)
            g.Emit(Ldnull);
        else
            L(p);
        foreach (var t in ts)
            L(t);
        Inv(typeof(Code), ts.Length);
    }

    /// <summary>The small method that a call without a block probably finds, if its code is to be here.</summary>
    LoopPlan.Callee SmallMethod(CallNode c)
    {
        if (!SmallMethods.On || s.Refined || checksCalls || pieces != null)
            return null;
        var around = new List<string>();
        for (var o = callee; o != null; o = o.Outer)
            around.Add(o.Label);
        var method = root;
        while (method.Block && method.P != null)
            method = method.P;
        return C.Small.For(c, (Node)root.N, Compiler.Label(method), cx.Any(x => x.Loop), around);
    }

    /// <summary>A call: as the code of the method, if there is one, else as an ordinary call.</summary>
    void CallMethod(CallNode c, LoopPlan.Callee method, FieldBuilder site, bool own, LocalBuilder r, LocalBuilder[] ts, LocalBuilder result)
    {
        var end = g.DefineLabel();
        LocalBuilder found = null;
        if (method != null)
        {
            var other = g.DefineLabel();
            found = g.DeclareLocal(typeof(Code));
            g.Emit(Ldsfld, site);
            L(r);
            LookFrom(own);
            St(found);
            Compare(found, method.Method);
            g.Emit(Brfalse, other);
            MethodInPlace(c, method, found, r, [.. ts.Select(t => new Operand(t, null, false))], result);
            g.Emit(Br, end);
            g.MarkLabel(other);
        }
        var p = BlkArg(c.block, out bool brk, late: !C.InPrelude);
        Guard(p, brk, () => CallFound(c, site, own, r, p, ts, found));
        St(result);
        g.MarkLabel(end);
    }

    /// <summary>Whether a call has found the method that the code here is from.</summary>
    void Compare(LocalBuilder found, KnownMethod method)
    {
        L(found);
        if (C.Saving)
            g.Emit(Isinst, C.ClassOf(method.Def));
        else
        {
            K(method.Def);
            g.Emit(Call, typeof(RT).GetMethod(nameof(RT.Runs)));
        }
    }

    /// <param name="result">Null if nobody wants it, or if it goes into another object.</param>
    /// <param name="on">Self, if it is an object that is not made.</param>
    /// <param name="index">The number of the method in its site.</param>
    void MethodInPlace(CallNode c, LoopPlan.Callee method, LocalBuilder home, LocalBuilder r, Operand[] ts, LocalBuilder result, TemporaryObject on = null, int index = 0, TemporaryObject into = null)
    {
        var d = method.Def;
        var (at, around, outer) = (line, inBlock, callee);
        callee = new()
        {
            Label = method.Method.Label,
            Outer = outer,
            Given = c.block,
            Pass = method.Pass,
            Self = r,
            Home = home,
            Temporary = on,
            Site = on?.SiteField,
            Method = index,
            Into = into,
            Result = result,
            End = g.DefineLabel(),
            Left = g.DefineLabel(),
            Depth = cx.Count,
            Outside = s,
            OutsideFile = C.File,
            Breaks = (c.block as BlockNode)?.body is { } body && HasBreak(body),
        };
        var me = callee;
        s = C.Sc[d];
        C.File = method.Method.File;
        InlineBlocks.Add(new(around, at, MethodPlaces.Join(method.Method.Label, method.Method.Place), "", "", FileHere, g.Node));
        StartBlock(InlineBlocks.Count - 1);
        line = 0;
        int node = g.Node;
        g.Node = d.Id;
        Mark(d.Line, d);
        if (!here.TryGetValue(s, out var h))
            here[s] = h = new Here { Lazy = s.Env != null };
        if (h.Lazy)
        {
            h.Env ??= g.DeclareLocal(s.Env);
            g.Emit(Ldnull);
            St(h.Env);
        }
        var ps = d.parameters as ParametersNode;
        var required = (ps?.requireds ?? []).Select(p => ((RequiredParameterNode)p).name).ToArray();
        foreach (var l in d.locals.Except(required))
        {
            Nl();
            St(Decl(l, s));
        }
        // the types are known by the parameters of the def that this is a copy of
        var typed = method.Method.Def.parameters as ParametersNode;
        for (int i = 0; i < required.Length; i++)
        {
            if (ts[i].Object is { } object_)
            {
                temporaries[new(s, required[i])] = object_;
                continue;
            }
            Check(typed.requireds[i], required[i], ts[i].Value);
            StL(required[i], 0, ts[i].Value);
        }
        for (int i = 0; i < (ps?.optionals.Length ?? 0); i++)
        {
            var o = (OptionalParameterNode)ps.optionals[i];
            bool isGiven = required.Length + i < ts.Length;
            var given = isGiven ? ts[required.Length + i].Value : ET(o.value);
            if (isGiven)
                Check(typed.optionals[i], o.name, given);
            StL(o.name, 0, given);
            if (!isGiven)
                Fr(given);
        }
        if (into != null)
            Into(into, d.body, true);
        else if (result == null)
            S(d.body);
        else
        {
            E(d.body);
            St(result);
        }
        g.MarkLabel(me.End);
        if (into != null)
            into.Sure = false;
        if (result != null)
            CheckReturned(result);
        g.MarkLabel(me.Left);
        KeepVariables(s);
        KeepSelf(me);
        (s, callee, C.File) = (me.Outside, outer, me.OutsideFile);
        StartBlock(around);
        line = 0;
        g.Node = node;
        Mark(at);
    }

    /// <summary>Emits code of the method around a callee.</summary>
    void Outside(Callee from, Action code)
    {
        if (from == null)
        {
            code();
            return;
        }
        var (scope, file) = (s, C.File);
        (callee, s, C.File) = (null, from.Outside, from.OutsideFile);
        code();
        (callee, s, C.File) = (from, scope, file);
    }

    void YieldInPlace(YieldNode y, Node[] arguments)
    {
        var me = callee;
        var given = arguments.Select(ET).ToList();
        Mark(y.Line);
        var at = line;
        var c = new Ctx
        {
            Loop = true,
            Brk = me.Left,
            Depth = me.Depth,
            Nxt = g.DefineLabel(),
            Redo = g.DefineLabel(),
            Res = me.Result,
            Val = T(),
        };
        Outside(me, () => InPlace(me.Given, at, null, c, given, null, new LocalBuilder[given.Count], true));
        L(c.Val);
        Fr(c.Val);
        Fr([.. given]);
    }

    /// <summary>Puts the block that a callee was given on the stack, as an object for a call.</summary>
    void MakeBlock()
    {
        var me = callee;
        Outside(me, () => MkProc(me.Given, late: true));
        me.Block ??= g.DeclareLocal(typeof(Proc));
        me.HasBlock = true;
        St(me.Block);
        L(me.Block);
    }

    /// <summary>Emits a call that has this object, and what a break in there does: it leaves the callee.</summary>
    void GuardBlock(Callee me, Action call)
    {
        me.HasBlock = false;
        if (!me.Breaks)
        {
            call();
            return;
        }
        LocalBuilder value = T(),
            left = g.DeclareLocal(typeof(bool));
        Label end = g.DefineLabel(),
            on = g.DefineLabel();
        I(1);
        St(left);
        JumpTarget(
            () => L(me.Block),
            "KillP",
            value,
            end,
            () =>
            {
                call();
                St(value);
                I(0);
                St(left);
            }
        );
        L(left);
        g.Emit(Brfalse, on);
        L(value);
        St(me.Result);
        JumpOut(me.Depth, me.Left);
        g.MarkLabel(on);
        L(value);
        Fr(value);
    }
}
