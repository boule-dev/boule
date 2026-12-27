using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>Ruby blocks, procs and lambdas as .NET delegates of up to four parameters.</summary>
static class BlockDelegates
{
    sealed record Shape(Type[] Params, Type Returns, Type Target, MethodInfo Method);

    static readonly ConcurrentDictionary<Type, Shape> shapes = new();

    public static bool IsDelegate(Type t) => typeof(MulticastDelegate).IsAssignableFrom(t.BaseType);

    public static MethodInfo Invoke(Type t) => t.GetMethod("Invoke");

    /// <summary>
    /// How well a block fits, the lower the better, or a negative number. Nothing says what a Ruby block returns, so of overloads that
    /// differ in that, one that takes anything goes first.
    /// </summary>
    public static int Cost(Proc p, Type t)
    {
        if (shapes.GetOrAdd(t, Find) is not { Method: not null } s)
            return -1;
        // one made from a method leaves it to that
        var (arity, max) = p is CodeProc { C: { } m } ? (m.Arity, m.MaxArgs) : (p.Arity, p.MaxArgs);
        int given = s.Params.Length,
            wants = arity >= 0 ? arity : ~arity;
        if (p.Lambda && (given < wants || arity >= 0 && given > wants || arity < 0 && max > 0 && given > max))
            return -1;
        // |k, v| takes a pair apart rather than asking for its position too
        if (!p.Lambda && given > 0 && wants > 1 && IsPair(s.Params[0]))
            wants = 1;
        var r = s.Returns;
        return Math.Abs(given - wants)
            + (
                r == typeof(object) || r == typeof(bool) || r == typeof(RubyValue) || r == typeof(RubyKey) ? 0
                : r == typeof(void) ? 1
                : 2
            );
    }

    public static Delegate Make(Proc p, Type t)
    {
        RT.Threads = ThreadObj.Foreign = true; // .NET may call it on any thread
        var s = shapes[t];
        return s.Method.CreateDelegate(t, Activator.CreateInstance(s.Target, p));
    }

    /// <summary>Ruby takes these apart like an Array of their parts.</summary>
    public static bool IsPair(Type t) =>
        t.IsGenericType && t.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
        || typeof(ITuple).IsAssignableFrom(t);

    static Shape Find(Type t)
    {
        var m = Invoke(t);
        Type[] ps = [.. m.GetParameters().Select(p => p.ParameterType)];
        var r = m.ReturnType;
        if (ps.Length > 4 || ps.Append(r).Any(x => x.IsByRef || x.IsPointer || x.IsByRefLike))
            return new(ps, r, null, null);
        var of = new Type[5];
        for (int i = 0; i < 4; i++)
            of[i] = i < ps.Length ? ps[i] : typeof(object);
        of[4] = r == typeof(void) ? typeof(object) : r;
        var target = typeof(BlockCall<,,,,>).MakeGenericType(of);
        return new(ps, r, target, target.GetMethod((r == typeof(void) ? "Do" : "Get") + ps.Length));
    }
}

/// <summary>The target of such a delegate. One that has fewer parameters does not use the last types.</summary>
[StackTraceHidden]
sealed class BlockCall<A, B, C, D, R>(Proc block)
{
    public R Get0() => To(Run([]));

    public R Get1(A a) => To(Run([RT.ToRuby(a)]));

    public R Get2(A a, B b) => To(Run([RT.ToRuby(a), RT.ToRuby(b)]));

    public R Get3(A a, B b, C c) => To(Run([RT.ToRuby(a), RT.ToRuby(b), RT.ToRuby(c)]));

    public R Get4(A a, B b, C c, D d) => To(Run([RT.ToRuby(a), RT.ToRuby(b), RT.ToRuby(c), RT.ToRuby(d)]));

    public void Do0() => Run([]);

    public void Do1(A a) => Run([RT.ToRuby(a)]);

    public void Do2(A a, B b) => Run([RT.ToRuby(a), RT.ToRuby(b)]);

    public void Do3(A a, B b, C c) => Run([RT.ToRuby(a), RT.ToRuby(b), RT.ToRuby(c)]);

    public void Do4(A a, B b, C c, D d) => Run([RT.ToRuby(a), RT.ToRuby(b), RT.ToRuby(c), RT.ToRuby(d)]);

    Value Run(Value[] args) =>
        HostCall.Run(
            (block, args),
            [StackTraceHidden]
            static (x) =>
                x.args.Length == 1
                    ? x.block.Call1(x.block.Self, null, x.args[0])
                    : x.block.CallN(x.block.Self, null, x.args)
        );

    static R To(Value v)
    {
        if (typeof(R) == typeof(bool))
            return (R)(object)RT.Truthy(v);
        if (typeof(R) == typeof(RubyKey))
            return (R)(object)new RubyKey(v);
        if (typeof(R) == typeof(object))
            return (R)Any(v);
        if (typeof(R) == typeof(IEnumerable<object>))
            switch (v.O)
            {
                case RArray a:
                    return (R)(object)Array.ConvertAll(a.ToArray(), Any);
                case RHash h:
                    return (R)(object)h.Items().Select(x => (object)new KeyValuePair<object, object>(Any(x.Item1), Any(x.Item2))).ToArray();
            }
        if (RT.TryToNet(v, typeof(R), out var o) >= 0)
            return (R)o;
        HostCall.Run(v, static v =>
            throw RT.Err(
                RT.CTypeError,
                $"the block returned {(v.IsNil ? "nil" : RT.ClassOf(v).Real().Label)}, which is not a {typeof(R)}"
            )
        );
        return default;
    }

    // a Symbol that comes back to Ruby must still be one
    static object Any(Value v) => v.O is RSymbol ? new RubyValue(v) : RT.ToNet(v);
}

/// <summary>
/// What a block returns to a method of LINQ that only compares it, as for OrderBy. It compares the way Ruby does, so numbers of any
/// size and Ruby's own objects can be keys.
/// </summary>
readonly struct RubyKey(Value v) : IEquatable<RubyKey>, IComparable<RubyKey>, IComparable
{
    public readonly Value Inner = v;

    public int CompareTo(RubyKey other) =>
        (int)HostCall.Run((Inner, other.Inner), static x => (long)RT.CmpI(x.Item1, x.Item2)).N;

    public int CompareTo(object other) => CompareTo((RubyKey)other);

    public bool Equals(RubyKey other) =>
        RT.Truthy(HostCall.Run((Inner, other.Inner), static x => RT.Eql(x.Item1, x.Item2)));

    public override bool Equals(object other) => other is RubyKey k && Equals(k);

    public override int GetHashCode() => (int)HostCall.Run(Inner, static v => (long)RT.HashOf(v)).N;
}
