using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// The block that Enumerable gives to `each`: several yielded values reach the real block as one array, without an array for a
/// single value as `|*x|` would need. No value stays none. With tell, the real block gets a second argument: whether there were several.
/// </summary>
[StackTraceHidden]
sealed class PackedBlock : Proc
{
    readonly Proc to;
    readonly bool tell;

    /// <summary>The real block.</summary>
    internal Proc Of => to;

    internal PackedBlock(Proc to, bool tell)
    {
        (this.to, this.tell) = (to, tell);
        Self = to.Self;
        Home = to.Home;
        OuterBlk = to; // for RT.CellOfCaller
        Arity = -1;
    }

    static Value Pack(Value[] a) =>
        a.Length switch
        {
            1 => a[0],
            _ => new RArray(a),
        };

    Value Pass(Value x, Value many) => tell ? to.Call2(to.Self, null, x, many) : to.Call1(to.Self, null, x);

    Task<Value> APass(Value x, Value many) => tell ? to.ACall2(to.Self, null, x, many) : to.ACall1(to.Self, null, x);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b) => tell ? Pass(RT.Nil, RT.Nil) : to.Call0(to.Self, null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x) => Pass(x, false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y) => Pass(new RArray([x, y]), true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z) => Pass(new RArray([x, y, z]), true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => a.Length == 0 ? Call0(s, b) : Pass(Pack(a), a.Length > 1);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b) =>
        await (tell ? APass(RT.Nil, RT.Nil) : to.ACall0(to.Self, null));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x) => await APass(x, false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y) => await APass(new RArray([x, y]), true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) =>
        await APass(new RArray([x, y, z]), true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) =>
        await (a.Length == 0 ? ACall0(s, b) : APass(Pack(a), a.Length > 1));
}

/// <summary>The block that Enumerable#map gives to `each`: it adds what the real block returns to an Array, and has its arity.</summary>
[StackTraceHidden]
sealed class GatheringBlock : Proc
{
    readonly Proc to;
    readonly RArray all;

    internal GatheringBlock(Proc to, RArray all)
    {
        (this.to, this.all) = (to, all);
        Self = to.Self;
        Home = to.Home;
        OuterBlk = to; // for RT.CellOfCaller
        Arity = to.Arity;
        Lambda = to.Lambda;
    }

    /// <summary>Keywords come as a Hash, as from a block of a C function.</summary>
    static Value Plain(Value last)
    {
        if (last.O is RHash { IsKw: true } h)
            h.IsKw = false;
        return last;
    }

    static Value[] Plain(Value[] a)
    {
        if (a.Length > 0)
            Plain(a[^1]);
        return a;
    }

    Value Add(Value made)
    {
        if (RT.IsUnw(made)) // a break
            return made;
        all.Push(made);
        return RT.Nil;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b) => Add(to.Call0(to.Self, null));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x) => Add(to.Call1(to.Self, null, Plain(x)));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y) => Add(to.Call2(to.Self, null, x, Plain(y)));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z) => Add(to.Call3(to.Self, null, x, y, Plain(z)));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a) => Add(to.CallN(to.Self, null, Plain(a)));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall0(Value s, Proc b) => Add(await to.ACall0(to.Self, null));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall1(Value s, Proc b, Value x) => Add(await to.ACall1(to.Self, null, Plain(x)));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall2(Value s, Proc b, Value x, Value y) => Add(await to.ACall2(to.Self, null, x, Plain(y)));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) => Add(await to.ACall3(to.Self, null, x, y, Plain(z)));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override async Task<Value> ACallN(Value s, Proc b, Value[] a) => Add(await to.ACallN(to.Self, null, Plain(a)));
}
