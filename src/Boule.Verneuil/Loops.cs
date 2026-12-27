using System.Reflection.Emit;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

// Calls whose block becomes part of the method around them; LoopPlan decides which
sealed partial class Fn
{
    /// <summary>A scope whose variables are locals of this method.</summary>
    sealed class Here
    {
        public LocalBuilder Env;

        /// <summary>Env is null until something needs it; until then variables that closures share are locals, too.</summary>
        public bool Lazy;
    }

    readonly Dictionary<Scope, Here> here = new();
    readonly Here own; // of the root

    public readonly List<InlineBlock> InlineBlocks = new();
    public readonly List<(int Offset, int Block)> BlockStarts = new();
    int inBlock = -1;

    void StartBlock(int index)
    {
        inBlock = index;
        BlockStarts.Add((g.ILOffset, index));
    }

    /// <summary>Puts a new Env for a scope on the stack.</summary>
    void NewEnv(Scope t)
    {
        g.Emit(Newobj, t.EnvC);
        if (t.EnvP != null)
        {
            g.Emit(Dup);
            if (t == root)
            {
                g.Emit(Ldarg_0);
                g.Emit(Ldfld, ef);
            }
            else
                LoadEnv(t.NextEnv());
            g.Emit(Stfld, t.EnvP);
        }
        if (t == root && t.Tag && t.Block)
        {
            g.Emit(Dup);
            g.Emit(Ldarg_0);
            R("SetEnvLambda");
        }
    }

    /// <summary>Makes a lazy Env unless there is one. From here on, the variables are in there.</summary>
    void NeedEnv(Scope t, Here h)
    {
        var have = g.DefineLabel();
        L(h.Env);
        g.Emit(Brtrue, have);
        var made = g.DeclareLocal(t.Env);
        NewEnv(t);
        St(made);
        foreach (var (n, f) in t.F)
        {
            L(made);
            g.Emit(Ldflda, f);
            L(Decl(n, t));
            R("SetSlot");
        }
        L(made);
        St(h.Env);
        g.MarkLabel(have);
    }

    void LoadLong(long n) => g.Emit(Ldc_I8, n);

    LocalBuilder Long(long? n = null)
    {
        var l = g.DeclareLocal(typeof(long));
        if (n is { } value)
        {
            LoadLong(value);
            St(l);
        }
        return l;
    }

    void Increase(LocalBuilder i)
    {
        L(i);
        LoadLong(1);
        g.Emit(Add);
        St(i);
    }

    /// <summary>A call with a block as a loop, and as a call for when that would not do the same.</summary>
    void Loop(CallNode c)
    {
        int at = c.MsgLine > 0 ? c.MsgLine : c.Line;
        bool own = c.receiver == null || (c.Flags & CallNodeFlags.IGNORE_VISIBILITY) != 0;
        if (c.receiver == null)
            Self();
        else
            E(c.receiver);
        var r = Shared(c.block, "receiver");
        St(r);
        var ts = ((c.arguments as ArgumentsNode)?.arguments ?? [])
            .Select(
                (n, i) =>
                {
                    E(n);
                    var t = Shared(c.block, "argument" + i);
                    St(t);
                    return t;
                }
            )
            .ToArray();
        Mark(at);
        var kind = RT.LoopMethods[c.name];
        var site = C.LoopSite(c.block, c.name, own);

        // the addresses of these are taken, so the JIT would keep them in memory: the loop uses copies
        LocalBuilder a0 = g.DeclareLocal(typeof(RArray)),
            i0 = Long(),
            n0 = Long();
        LocalBuilder a = Shared(c.block, "a", typeof(RArray)),
            i = Shared(c.block, "i", typeof(long)),
            n = Shared(c.block, "n", typeof(long)),
            res = Shared(c.block, "result");
        // the typed version of a loop around this one leaves the call to the ordinary version
        bool leaves = typed is { IsTyped: true } && typed.Plan.IsPlace(c.block);
        var call = leaves ? Exit(c.block, Spot.Call) : g.DefineLabel();
        var end = g.DefineLabel();
        g.Emit(Ldsfld, site);
        L(r);
        Self();
        if (ts.Length > 0)
            L(ts[0]);
        else
            Nl();
        I((int)kind);
        g.Emit(Ldloca, a0);
        g.Emit(Ldloca, i0);
        g.Emit(Ldloca, n0);
        R("LoopStart");
        g.Emit(Brfalse, call);
        foreach (var (from, to) in new[] { (a0, a), (i0, i), (n0, n) })
        {
            L(from);
            St(to);
        }
        // so it cannot be an Array
        bool integers = kind is LoopKind.Times or LoopKind.Upto || TypePlan.IsRange(c.receiver);
        Twice(c.block, c, () => new BlockLoop(this, c.block, kind, at, site, integers, a, i, n, res).Emit(r, ts));
        if (leaves)
        {
            L(res);
            return;
        }
        g.Emit(Br, end);

        g.MarkLabel(call);
        Arrive(c.block, Spot.Call);
        var p = BlkArg(c.block, out bool brk, late: true);
        Guard(
            p,
            brk,
            () =>
            {
                g.Emit(Ldsfld, site);
                L(r);
                if (!own)
                    Self();
                R(own ? "Look" : "LookFrom");
                L(r);
                L(p);
                foreach (var t in ts)
                    L(t);
                Inv(typeof(Code), ts.Length);
            }
        );
        St(res);
        g.MarkLabel(end);
        L(res);
        FreeShared(ts);
        FreeShared(res, r);
    }

    /// <summary>The loop itself.</summary>
    /// <param name="integers">It is known to go over integers.</param>
    /// <param name="a">The Array, null for integers.</param>
    /// <param name="i">The index in there, or the integer.</param>
    /// <param name="n">The integer to stop at.</param>
    /// <param name="res">Gets the value of the call.</param>
    sealed class BlockLoop(
        Fn f,
        Node block,
        LoopKind kind,
        int line,
        FieldBuilder site,
        bool integers,
        LocalBuilder a,
        LocalBuilder i,
        LocalBuilder n,
        LocalBuilder res
    )
    {
        readonly ILGenerator g = f.g;

        /// <summary>Gets the next value, and leaves on the stack whether there is one.</summary>
        void Next(LocalBuilder x)
        {
            if (kind == LoopKind.EachIndex)
            {
                f.L(i);
                g.Emit(Newobj, VL);
                f.St(x);
                f.L(a);
                f.L(i);
                f.R("LoopIndex");
                return;
            }
            if (integers)
            {
                f.L(i);
                g.Emit(Newobj, VL);
                f.St(x);
                f.L(i);
                f.L(n);
                g.Emit(Clt);
                return;
            }
            var next = g.DeclareLocal(V);
            f.L(a);
            f.L(i);
            f.L(n);
            g.Emit(Ldloca, next);
            f.R("LoopNext");
            f.L(next);
            f.St(x);
        }

        /// <summary>Emits code for when a value is truthy, or for when it is not.</summary>
        void When(LocalBuilder value, bool truthy, Action then)
        {
            var not = g.DefineLabel();
            f.L(value);
            f.R("Truthy");
            g.Emit(truthy ? Brfalse : Brtrue, not);
            then();
            g.MarkLabel(not);
        }

        public void Emit(LocalBuilder receiver, LocalBuilder[] arguments)
        {
            var c = new Ctx
            {
                Loop = true,
                Brk = g.DefineLabel(),
                Nxt = g.DefineLabel(),
                Redo = g.DefineLabel(),
                Res = res,
                Val = f.Shared(block, "block value"),
            };
            var x = f.Shared(block, "x");
            LocalBuilder all = null, // the result of map and the like
                count = null,
                index = null,
                sum = null; // what inject has so far
            Label top = g.DefineLabel(),
                done = g.DefineLabel();

            void Stop(Action result)
            {
                result();
                f.St(res);
                g.Emit(Br, c.Brk);
            }
            void Keep()
            {
                f.L(all);
                f.L(kind is LoopKind.Map or LoopKind.Sum ? c.Val : x);
                f.R("LoopPush");
            }
            void Answer(bool yes)
            {
                f.I(yes ? 1 : 0);
                f.R("Bool");
            }

            switch (kind)
            {
                case LoopKind.Map or LoopKind.Select or LoopKind.Reject or LoopKind.Sum:
                    all = f.Shared(block, "all", typeof(RArray));
                    f.R("LoopArray");
                    f.St(all);
                    break;
                case LoopKind.EachWithIndex or LoopKind.Count:
                    count = f.Shared(block, "count", typeof(long));
                    f.LoadLong(0);
                    f.St(count);
                    break;
                case LoopKind.Inject:
                    sum = f.Shared(block, "sum");
                    if (arguments.Length > 0)
                        f.L(arguments[0]);
                    else // starts with the first element, if there is one
                    {
                        f.Nl();
                        f.St(sum);
                        Next(x);
                        g.Emit(Brfalse, done);
                        f.Increase(i);
                        f.L(x);
                    }
                    f.St(sum);
                    break;
            }

            g.MarkLabel(top);
            Next(x);
            g.Emit(Brfalse, done);
            var given = new List<LocalBuilder> { x };
            if (kind == LoopKind.EachWithIndex)
            {
                index = f.Shared(block, "index");
                f.L(count);
                g.Emit(Newobj, VL);
                f.St(index);
                given.Add(index);
            }
            if (kind == LoopKind.Inject)
                given.Insert(0, sum);
            f.InPlace(block, line, site, c, given, kind == LoopKind.EachWithIndex ? [i, count] : [i], TypePlan.IsUsed(kind));
            switch (kind)
            {
                case LoopKind.Map or LoopKind.Sum:
                    Keep();
                    break;
                case LoopKind.Select:
                    When(c.Val, true, Keep);
                    break;
                case LoopKind.Reject:
                    When(c.Val, false, Keep);
                    break;
                case LoopKind.EachWithIndex:
                    f.Increase(count);
                    break;
                case LoopKind.Count:
                    When(c.Val, true, () => f.Increase(count));
                    break;
                case LoopKind.Inject:
                    f.L(c.Val);
                    f.St(sum);
                    break;
                case LoopKind.Any:
                    When(c.Val, true, () => Stop(() => Answer(true)));
                    break;
                case LoopKind.All:
                    When(c.Val, false, () => Stop(() => Answer(false)));
                    break;
                case LoopKind.Find:
                    When(c.Val, true, () => Stop(() => f.L(x)));
                    break;
            }
            f.Increase(i);
            g.Emit(Br, top);

            g.MarkLabel(done);
            switch (kind)
            {
                case LoopKind.Map or LoopKind.Select or LoopKind.Reject:
                    f.L(all);
                    g.Emit(Newobj, VO);
                    break;
                case LoopKind.Sum:
                    f.L(all);
                    if (arguments.Length > 0)
                        f.L(arguments[0]);
                    else
                    {
                        f.LoadLong(0);
                        g.Emit(Newobj, VL);
                    }
                    f.R("LoopSum");
                    break;
                case LoopKind.Inject:
                    f.L(sum);
                    break;
                case LoopKind.Any or LoopKind.All:
                    Answer(kind == LoopKind.All);
                    break;
                case LoopKind.Count:
                    f.L(count);
                    g.Emit(Newobj, VL);
                    break;
                case LoopKind.Find:
                    f.Nl();
                    break;
                default:
                    f.L(receiver);
                    break;
            }
            f.St(res);
            g.MarkLabel(c.Brk);
            f.FreeShared(c.Val, x);
            foreach (var t in new[] { index, sum })
                if (t != null)
                    f.FreeShared(t);
        }
    }

    /// <summary>The code of a block as part of this method. Its value goes to c.Val.</summary>
    /// <param name="given">The arguments.</param>
    /// <param name="numbers">The same as long, for parameters that are typed.</param>
    /// <param name="used">Whether anybody wants that.</param>
    void InPlace(Node block, int at, FieldBuilder site, Ctx c, List<LocalBuilder> given, LocalBuilder[] numbers, bool used)
    {
        var body = block is ForNode { statements: var all } ? all : ((BlockNode)block).body;
        var (outer, around) = (s, inBlock);
        s = C.Sc[block];
        if (!here.TryGetValue(s, out var h))
            here[s] = h = new Here { Lazy = s.Env != null };
        InlineBlocks.Add(new(around, at, Compiler.Label(s), C.KT.Name, site.Name));
        StartBlock(InlineBlocks.Count - 1);
        line = 0;
        Mark(block.Line, block);
        if (h.Lazy) // each round has variables of its own
        {
            h.Env ??= g.DeclareLocal(s.Env);
            g.Emit(Ldnull);
            St(h.Env);
        }
        if (block is ForNode { index: LocalVariableTargetNode index } && TypedVariable(index.name, index.depth) is { } one)
        {
            L(numbers[0]);
            Set(one);
        }
        else if (block is ForNode loop)
            Assign(loop.index, given[0]);
        else
        {
            var b = (BlockNode)block;
            var names = LoopPlan.Parameters(b);
            foreach (var l in b.locals.Except(names))
            {
                Nl();
                St(Decl(l, s));
                if (TypedVariable(l, 0) is { } v)
                    Unset(v);
            }
            LocalBuilder parts = null;
            if (given.Count == 1 && names.Length > 1)
            {
                parts = g.DeclareLocal(typeof(RArray));
                L(given[0]);
                R("Masgn");
                St(parts);
            }
            for (int i = 0; i < names.Length; i++)
            {
                if (TypedVariable(names[i], 0) is { } v)
                {
                    L(numbers[i]);
                    Set(v);
                    continue;
                }
                if (parts != null)
                {
                    L(parts);
                    I(i);
                    R("ArrAt");
                }
                else if (i < given.Count)
                    L(given[i]);
                else
                    Nl();
                St(Decl(names[i], s));
            }
        }
        cx.Add(c);
        g.MarkLabel(c.Redo);
        R("Poll"); // once in each round, also after next and if there is nothing in the block
        if (used)
        {
            E(body);
            St(c.Val);
        }
        else if (body != null)
            S(body);
        g.MarkLabel(c.Nxt);
        cx.RemoveAt(cx.Count - 1);
        s = outer;
        StartBlock(around);
        line = 0;
        Mark(at);
    }
}
