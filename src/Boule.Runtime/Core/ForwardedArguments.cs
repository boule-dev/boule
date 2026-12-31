namespace Boule.Runtime;

using static RT;

/// <summary>What `...` in the parameters of a method stands for. No program ever sees it.</summary>
/// <param name="all">The arguments of the call as they came, perhaps with a Hash of keywords or a KwNames at the end. Nobody changes them.</param>
/// <param name="from">The first one that belongs to it.</param>
sealed class ForwardedArguments(Value[] all, int from) : RBasic
{
    internal ReadOnlySpan<Value> Values => all.AsSpan(from);
}

public static partial class RT
{
    /// <summary>For a method with `...`: the arguments for its other parameters.</summary>
    /// <param name="given">All arguments.</param>
    /// <param name="opt">How many parameters have default values.</param>
    [CompiledCode]
    public static Value[] BindForwarding(Value[] given, int req, int opt, out Value rest)
    {
        int n = given.Length == 0 ? 0
            : given[^1].O is KwNames names ? names.Start(given)
            : given[^1].O is RHash { IsKw: true } ? given.Length - 1
            : given.Length;
        if (n < req)
            throw ArgErr(n, $"{req}+");
        rest = new(new ForwardedArguments(given, Math.Min(n, req + opt)));
        // the length tells which parameters with default values are there; the others are read by index only
        return opt == 0 || n == given.Length ? given : Copied(given.AsSpan(0, n));
    }

    /// <summary>The arguments of a call with `...`. A KwNames can be at the end, so NamedOrHash has to follow.</summary>
    /// <param name="before">Those before it, or null.</param>
    /// <param name="keywords">Nil, unless the method is from an old DLL and this is an eval in it. Then rest is an Array.</param>
    [CompiledCode]
    public static Value[] Forward(Value[] before, Value rest, Value keywords)
    {
        if (rest.O is not ForwardedArguments forwarded)
        {
            var all = SplatArgs(before ?? [], rest);
            return keywords.O is RHash { Count: > 0 } given ? AppArgs(all, OwnKeywords(given)) : all;
        }
        var values = forwarded.Values;
        if (values.Length > 0 && before is [.., { O: RHash h }])
            h.IsKw = false; // as in AppArgs
        // a copy each time, as the method that gets them can change the array and the Hash
        var a = before == null ? Copied(values) : Joined(before, values);
        if (values.Length > 0 && a[^1].O is RHash { IsKw: true } kw)
            a[^1] = OwnKeywords(kw);
        return a;
    }

    internal static RHash OwnKeywords(RHash given)
    {
        var h = given.CopyForKeywords();
        h.IsKw = true;
        return h;
    }

    /// <summary>What a method gets of arguments that can have a KwNames at the end.</summary>
    /// <param name="m">Null if it is not known: then keywords are in a Hash.</param>
    [CompiledCode]
    public static Value[] NamedOrHash(Code m, Value[] a) => NamedFor(m, a);
}
