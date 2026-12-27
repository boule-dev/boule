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
    public override Value Call0(Value s, Proc b) => tell ? Pass(RT.Nil, RT.Nil) : to.Call0(to.Self, null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Call1(Value s, Proc b, Value x) => Pass(x, false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Call2(Value s, Proc b, Value x, Value y) => Pass(new RArray([x, y]), true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Call3(Value s, Proc b, Value x, Value y, Value z) => Pass(new RArray([x, y, z]), true);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value CallN(Value s, Proc b, Value[] a) => a.Length == 0 ? Call0(s, b) : Pass(Pack(a), a.Length > 1);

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
