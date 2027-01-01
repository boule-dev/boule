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

    /// <summary>
    /// A call with a block as a loop, or as the code of the method that it probably finds, and as a call for when that would not do the same.
    /// </summary>
    /// <param name="from">If the call passes on the block of the method that it is in, which has become part of this one.</param>
    void Loop(CallNode c, Callee from = null)
    {
        var block = from?.Given ?? c.block;
        Node key = from == null ? block : c; // both calls have the same block
        int at = c.MsgLine != 0 ? c.MsgLine : c.Line;
        bool own = c.receiver == null || (c.Flags & CallNodeFlags.IGNORE_VISIBILITY) != 0;
        if (c.receiver == null)
            Self();
        else
            E(c.receiver);
        var r = Shared(key, "receiver");
        St(r);
        var ts = ((c.arguments as ArgumentsNode)?.arguments ?? [])
            .Select(
                (n, i) =>
                {
                    E(n);
                    var t = Shared(key, "argument" + i);
                    St(t);
                    return t;
                }
            )
            .ToArray();
        Mark(at);
        var kind = RT.LoopMethods.GetValueOrDefault(c.name);
        bool isLoop = from != null || C.Plan.IsLoop(block);
        var site = C.LoopSite(key, c.name, own);
        var method = from == null ? C.Plan.CalleeOf(block) : null;
        if (!isLoop || pieces != null)
        {
            var value = Shared(key, "result");
            CallMethod(c, pieces == null ? method : null, site, own, r, ts, value);
            L(value);
            FreeShared(ts);
            FreeShared(value, r);
            return;
        }

        // the addresses of these are taken, so the JIT would keep them in memory: the loop uses copies
        bool hash = LoopPlan.TakesHash(c, block);
        LocalBuilder a0 = g.DeclareLocal(typeof(RArray)),
            h0 = hash ? g.DeclareLocal(typeof(RHash)) : null,
            i0 = Long(),
            n0 = Long();
        LocalBuilder a = Shared(key, "a", typeof(RArray)),
            h = hash ? Shared(key, "h", typeof(RHash)) : null,
            i = Shared(key, "i", typeof(long)),
            n = Shared(key, "n", typeof(long)),
            res = Shared(key, "result");
        // the typed version of a loop around this one leaves the call to the ordinary version
        bool leaves = typed is { IsTyped: true } && typed.Plan.IsPlace(block);
        var call = leaves ? Exit(block, Spot.Call) : g.DefineLabel();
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
        if (hash)
            g.Emit(Ldloca, h0);
        g.Emit(Ldloca, i0);
        g.Emit(Ldloca, n0);
        R(hash ? "LoopStartHash" : "LoopStart");
        g.Emit(Brfalse, call);
        foreach (var (source, to) in new[] { (h0, h), (a0, a), (i0, i), (n0, n) })
        {
            if (source == null)
                continue;
            L(source);
            St(to);
        }
        // so it cannot be an Array
        bool integers = kind is LoopKind.Times or LoopKind.Upto || TypePlan.IsRange(c.receiver);
        void Emit() => new BlockLoop(this, block, kind, at, site, integers, a, h, i, n, res, from).Emit(r, ts);
        if (hash)
            g.BeginExceptionBlock();
        if (block is BlockArgumentNode)
            Emit();
        else
            Twice(block, c, Emit);
        if (hash)
        {
            g.BeginFinallyBlock();
            L(h);
            R("LoopEnd");
            g.EndExceptionBlock();
        }
        if (leaves)
        {
            L(res);
            return;
        }
        g.Emit(Br, end);

        g.MarkLabel(call);
        Arrive(block, Spot.Call);
        if (from == null)
            CallMethod(c, method, site, own, r, ts, res);
        else
        {
            MakeBlock();
            var p = g.DeclareLocal(typeof(Proc));
            St(p);
            GuardBlock(
                from,
                () =>
                {
                    CallFound(c, site, own, r, p, ts);
                    Prop(null);
                }
            );
            St(res);
        }
        g.MarkLabel(end);
        L(res);
        FreeShared(ts);
        FreeShared(res, r);
    }

    /// <summary>The loop itself.</summary>
    /// <param name="integers">It is known to go over integers.</param>
    /// <param name="a">The Array, null for integers.</param>
    /// <param name="h">The Hash, null for anything else, and without a local if it cannot be one.</param>
    /// <param name="i">The index in there, or the integer.</param>
    /// <param name="n">The integer to stop at.</param>
    /// <param name="res">Gets the value of the call.</param>
    /// <param name="from">The method with the call, if the block is not from there but was given to it.</param>
    sealed class BlockLoop(
        Fn f,
        Node block,
        LoopKind kind,
        int line,
        FieldBuilder site,
        bool integers,
        LocalBuilder a,
        LocalBuilder h,
        LocalBuilder i,
        LocalBuilder n,
        LocalBuilder res,
        Callee from
    )
    {
        readonly BodyWriter g = f.g;
        readonly Node[] both = h == null ? null : LoopPlan.KeyAndValue(block, kind);
        LocalBuilder key,
            value; // of an entry, or the first two values of an element

        /// <summary>Puts the element on the stack as one value.</summary>
        void Whole(LocalBuilder x)
        {
            if (h != null)
                f.L(h);
            f.L(x);
            if (h == null)
                return;
            f.L(key);
            f.L(value);
            f.R("LoopElement");
        }

        /// <summary>Gets the next value, and leaves on the stack whether there is one.</summary>
        void Next(LocalBuilder x)
        {
            if (h != null)
            {
                f.L(h);
                f.L(i);
                f.R("LoopSeek");
                f.St(i);
                LocalBuilder[] to = [x, key, value],
                    all = [.. to.Select(_ => g.DeclareLocal(V))];
                var some = g.DeclareLocal(typeof(bool));
                f.L(a);
                f.L(h);
                f.L(i);
                f.L(n);
                foreach (var l in all)
                    g.Emit(Ldloca, l);
                f.R("LoopPair");
                f.St(some);
                for (int j = 0; j < 3; j++)
                {
                    f.L(all[j]);
                    f.St(to[j]);
                }
                f.L(some);
                return;
            }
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
                Brk = from?.Left ?? g.DefineLabel(),
                Depth = from?.Depth,
                Nxt = g.DefineLabel(),
                Redo = g.DefineLabel(),
                Res = from?.Result ?? res,
                Val = f.Shared(block, "block value"),
            };
            var x = f.Shared(block, "x");
            LocalBuilder all = null, // the result of map and the like
                count = null,
                index = null,
                sum = null, // what inject has so far
                summing = null;
            Label top = g.DefineLabel(),
                done = g.DefineLabel(),
                over = from == null ? c.Brk : g.DefineLabel();

            void Stop(Action result)
            {
                result();
                f.St(res);
                g.Emit(Br, over);
            }
            if (h != null)
                (key, value) = (f.Shared(block, "key"), f.Shared(block, "value"));

            void Keep()
            {
                f.L(all);
                if (h != null && kind is LoopKind.Select or LoopKind.Reject)
                {
                    f.L(h);
                    f.L(i);
                    f.L(x);
                    f.R("LoopKeep");
                    return;
                }
                f.L(kind is LoopKind.Select or LoopKind.Reject ? x : c.Val);
                f.R("LoopPush");
            }
            void Answer(bool yes)
            {
                f.I(yes ? 1 : 0);
                f.R("Bool");
            }

            switch (kind)
            {
                case LoopKind.Select or LoopKind.Reject when h != null:
                    all = f.Shared(block, "all", typeof(RBasic));
                    f.L(receiver);
                    f.L(h);
                    f.R("LoopResult");
                    f.St(all);
                    break;
                case LoopKind.Map or LoopKind.Select or LoopKind.Reject or LoopKind.FilterMap:
                    all = f.Shared(block, "all", typeof(RArray));
                    f.R("LoopArray");
                    f.St(all);
                    break;
                case LoopKind.Sum:
                    summing = f.Shared(block, "summing", typeof(Summing));
                    f.L(a);
                    if (arguments.Length > 0)
                        f.L(arguments[0]);
                    else
                    {
                        f.LoadLong(0);
                        g.Emit(Newobj, VL);
                    }
                    f.R("LoopSumming");
                    f.St(summing);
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
                        Whole(x);
                    }
                    f.St(sum);
                    break;
            }

            g.MarkLabel(top);
            Next(x);
            g.Emit(Brfalse, done);
            List<LocalBuilder> given;
            if (kind == LoopKind.EachKey)
                given = [key];
            else if (kind == LoopKind.Entries)
            {
                f.L(i);
                g.Emit(Newobj, VL);
                f.St(x);
                given = [x];
            }
            else if (kind is LoopKind.EachValue or LoopKind.TransformValues)
                given = [value];
            else if (both != null)
                given = [key, value];
            else
            {
                if (h != null)
                {
                    Whole(x);
                    f.St(x);
                }
                given = [x];
            }
            if (kind == LoopKind.EachWithObject)
                given.Add(arguments[0]);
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
            if (block is BlockArgumentNode { expression: var name })
                f.CallNamed(f.Nm(name), line, site, c, given, TypePlan.IsUsed(kind));
            else
            {
                // the same as long, for parameters that are typed
                var numbers = given.Select(l => l == x ? i : l == index ? count : null).ToArray();
                f.Outside(from, () => f.InPlace(block, line, site, c, given, both, numbers, TypePlan.IsUsed(kind)));
            }
            switch (kind)
            {
                case LoopKind.Map:
                    Keep();
                    break;
                case LoopKind.Sum:
                {
                    // for backtraces + is a part of the loop, like a block that has no frame of its own
                    int around = f.inBlock;
                    f.InlineBlocks.Add(new(around, line, "", site.DeclaringType.Name, site.Name, f.FileHere, g.Node));
                    f.StartBlock(f.InlineBlocks.Count - 1);
                    f.L(summing);
                    f.L(c.Val);
                    f.R("LoopAdd");
                    f.StartBlock(around);
                    break;
                }
                case LoopKind.TransformValues:
                    f.L(h);
                    f.L(i);
                    f.L(c.Val);
                    f.R("LoopSetValue");
                    break;
                case LoopKind.Select or LoopKind.FilterMap:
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
                    When(c.Val, true, () => Stop(() => Whole(x)));
                    break;
            }
            f.Increase(i);
            g.Emit(Br, top);

            g.MarkLabel(done);
            switch (kind)
            {
                case LoopKind.TransformValues:
                    f.L(h);
                    g.Emit(Newobj, VO);
                    break;
                case LoopKind.EachWithObject:
                    f.L(arguments[0]);
                    break;
                case LoopKind.Map or LoopKind.Select or LoopKind.Reject or LoopKind.FilterMap:
                    f.L(all);
                    g.Emit(Newobj, VO);
                    break;
                case LoopKind.Sum:
                    f.L(summing);
                    f.R("LoopSummed");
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
            g.MarkLabel(over);
            f.FreeShared(c.Val, x);
            foreach (var t in new[] { index, sum, key, value })
                if (t != null)
                    f.FreeShared(t);
        }
    }

    /// <summary>The code of a block as part of this method. Its value goes to c.Val.</summary>
    /// <param name="site">Of the call that gives the block its values. Null if that is a yield.</param>
    /// <param name="given">The arguments.</param>
    /// <param name="targets">Where these go if that is known already, else null.</param>
    /// <param name="numbers">The same as long, for parameters that are typed.</param>
    /// <param name="used">Whether anybody wants that.</param>
    void InPlace(
        Node block,
        int at,
        FieldBuilder site,
        Ctx c,
        List<LocalBuilder> given,
        Node[] targets,
        LocalBuilder[] numbers,
        bool used
    )
    {
        var body = block is ForNode { statements: var all } ? all : ((BlockNode)block).body;
        var (outer, around) = (s, inBlock);
        s = C.Sc[block];
        if (!here.TryGetValue(s, out var h))
            here[s] = h = new Here { Lazy = s.Env != null };
        InlineBlocks.Add(new(around, at, Compiler.FrameLabel(s), site?.DeclaringType.Name ?? "", site?.Name ?? "", FileHere, g.Node));
        StartBlock(InlineBlocks.Count - 1);
        line = 0;
        int node = g.Node;
        g.Node = block.Id;
        Mark(block.Line, block);
        if (h.Lazy) // each round has variables of its own
        {
            h.Env ??= g.DeclareLocal(s.Env);
            g.Emit(Ldnull);
            St(h.Env);
        }
        var shape = LoopPlan.Parameters(block);
        if (block is BlockNode b)
            foreach (var l in b.locals.Except(Enumerable.Range(0, shape.Required.Length).Select(shape.NameOf)))
            {
                Nl();
                St(Decl(l, s));
                if (TypedVariable(l, 0) is { } v)
                    Unset(v);
            }
        LocalBuilder parts = null;
        if (targets == null && given.Count == 1 && shape.TakesApart)
        {
            parts = g.DeclareLocal(typeof(RArray));
            L(given[0]);
            R("Masgn");
            St(parts);
        }
        targets ??= shape.Required;
        for (int i = 0; i < targets.Length; i++)
        {
            var (name, depth) = targets[i] switch
            {
                RequiredParameterNode p => (p.name, 0u),
                LocalVariableTargetNode p => (p.name, p.depth),
                _ => default,
            };
            if (name != null && parts == null && TypedVariable(name, depth) is { } v)
            {
                L(numbers[i]);
                Set(v);
                continue;
            }
            LocalBuilder one;
            if (parts != null)
            {
                L(parts);
                I(i);
                R("ArrAt");
                St(one = T());
            }
            else if (i < given.Count)
                one = given[i];
            else
            {
                Nl();
                St(one = T());
            }
            Assign(targets[i], one);
            if (parts != null || i >= given.Count)
                Fr(one);
        }
        for (int i = 0; i < shape.Optionals.Length; i++)
        {
            var o = shape.Optionals[i];
            Label missing = g.DefineLabel(),
                end = g.DefineLabel();
            var one = T();
            L(parts);
            R("LoopParts");
            I(targets.Length + i);
            g.Emit(Ble, missing);
            L(parts);
            I(targets.Length + i);
            R("ArrAt");
            St(one);
            g.Emit(Br, end);
            g.MarkLabel(missing);
            E(o.value);
            St(one);
            g.MarkLabel(end);
            StL(o.name, 0, one);
            Fr(one);
        }
        if (shape.Rest?.name is { } rest)
        {
            L(parts);
            I(targets.Length + shape.Optionals.Length);
            R("LoopRest");
            g.Emit(Newobj, VO);
            var one = T();
            St(one);
            StL(rest, 0, one);
            Fr(one);
        }
        cx.Add(c);
        g.MarkLabel(c.Redo);
        Poll(); // once in each round, also after next and if there is nothing in the block
        if (used)
        {
            E(body);
            St(c.Val);
        }
        else if (body != null)
            S(body);
        g.MarkLabel(c.Nxt);
        KeepVariables(s);
        cx.RemoveAt(cx.Count - 1);
        s = outer;
        StartBlock(around);
        line = 0;
        g.Node = node;
        Mark(at);
    }

    /// <summary>What the Proc of &:name does: calls that method of the first argument with the others.</summary>
    void CallNamed(string name, int at, FieldBuilder site, Ctx c, List<LocalBuilder> given, bool used)
    {
        var around = inBlock;
        InlineBlocks.Add(new(around, at, "", site.DeclaringType.Name, site.Name, FileHere, g.Node));
        StartBlock(InlineBlocks.Count - 1);
        Poll();
        if (given.Count == 2 && (Cmp.ContainsKey(name) || Ari.ContainsKey(name)))
            Bin(name, given[0], given[1], false);
        else
        {
            if (checksCalls)
                CheckStack();
            K(new Site(name, false, false, false)); // not even a protected method of self's own class
            L(given[0]);
            Nl();
            R("LookFrom");
            L(given[0]);
            g.Emit(Ldnull);
            foreach (var x in given.Skip(1))
                L(x);
            Inv(typeof(Code), given.Count - 1);
        }
        if (used)
            St(c.Val);
        else
            g.Emit(Pop);
        StartBlock(around);
    }
}
