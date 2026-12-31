using System.Numerics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

using static RT;

/// <summary>
/// The names of the keywords in a call such as f(x, a: 1, b: 2), as its last argument, after their values. Only methods that say so with
/// <see cref="Code.TakesNames"/> get one; for all others the call makes a Hash. No program ever sees it.
/// </summary>
public sealed class KwNames : RBasic
{
    public readonly string[] All;

    /// <summary>As many as KwGet can mark in a Value.</summary>
    public const int Most = 64;

    /// <param name="names">With a comma between them. They are different ones.</param>
    [CompiledCode]
    public KwNames(string names) => All = names.Split(',');

    /// <summary>Where the values begin, in the arguments of the call.</summary>
    internal int Start(Value[] given) => given.Length - 1 - All.Length;

    RSymbol[] symbols;

    internal RHash ToHash(Value[] given)
    {
        var keys = symbols ??= Array.ConvertAll(All, RSymbol.Get);
        var h = new RHash { IsKw = true };
        int start = Start(given);
        for (int i = 0; i < keys.Length; i++)
            h.Set(keys[i], given[start + i]);
        return h;
    }
}

public static partial class RT
{
    /// <summary>The arguments of a call with keywords, for the method that it has found.</summary>
    /// <param name="a">The arguments, the values of the keywords, and room for one more.</param>
    [CompiledCode]
    public static Value[] Named(Code m, Value[] a, KwNames names)
    {
        a[^1] = new(names);
        return m.TakesNames ? a : WithHash(a, names);
    }

    static Value[] WithHash(Value[] a, KwNames names) => Joined(a.AsSpan(0, names.Start(a)), [names.ToHash(a)]);

    /// <summary>For a method that passes its arguments on, and so says TakesNames itself.</summary>
    internal static Value[] NamedFor(Code m, Value[] a) => a.Length > 0 && a[^1].O is KwNames names && m is not { TakesNames: true } ? WithHash(a, names) : a;

    /// <summary>
    /// Bind for a method with keywords. It leaves them where they are, for KwGet and the others here, which get the same arguments.
    /// </summary>
    /// <param name="needed">The required ones, or "".</param>
    /// <param name="keywords">A KwNames with a bit for each that KwGet has read, a Hash with the number of these, or nothing.</param>
    [CompiledCode]
    public static Value[] BindNamed(Value[] given, int req, int opt, int post, bool rest, string needed, ref Value keywords)
    {
        int n = given.Length,
            least = req + post;
        keywords = default;
        if (n > 0)
            if (given[n - 1].O is KwNames names)
            {
                keywords = new(names);
                n = names.Start(given);
            }
            else if (given[n - 1].O is RHash { IsKw: true } h)
            {
                keywords = new(h);
                n--;
            }
        if (n < least || !rest && n > least + opt)
            throw Err(
                CArgumentError,
                $"wrong number of arguments (given {n}, expected {least}{(rest ? "+" : opt > 0 ? $"..{least + opt}" : "")}"
                    + (needed == "" ? ")" : $"; required keyword{(needed.Contains(',') ? "s" : "")}: {needed.Replace(",", ", ")})")
            );
        if (opt > 0 && needed != "") // else they are looked at before any default value runs anyway
            foreach (var name in needed.Split(','))
                if (!HasKeyword(given, keywords, name))
                    KwMissingIn(given, keywords, needed);
        // the first ones are read by index only, so what follows does no harm
        return n == given.Length || opt == 0 && post == 0 && !rest ? given : Copied(given.AsSpan(0, n));
    }

    static bool HasKeyword(Value[] given, Value keywords, string name) => KwGet(given, ref keywords, name, out _);

    /// <summary>Returns false if the call does not have the keyword.</summary>
    [CompiledCode]
    public static bool KwGet(Value[] given, ref Value keywords, string name, out Value v)
    {
        if (keywords.O is KwNames names)
        {
            var all = names.All;
            for (int i = 0; i < all.Length; i++)
                if (all[i] == name)
                {
                    v = given[names.Start(given) + i];
                    keywords.N |= 1L << i;
                    return true;
                }
        }
        else if (keywords.O is RHash h && h.Try(RSymbol.Get(name), out v))
        {
            keywords.N++;
            return true;
        }
        v = default;
        return false;
    }

    /// <summary>For keywords that are not there.</summary>
    /// <param name="names">Those that have to be, with a comma between them.</param>
    [CompiledCode]
    public static void KwMissingIn(Value[] given, Value keywords, string names)
    {
        var missing = names.Split(',').Where(n => !HasKeyword(given, keywords, n)).ToArray();
        throw Err(CArgumentError, $"missing keyword{(missing.Length > 1 ? "s" : "")}: {string.Join(", ", missing.Select(n => ":" + n))}");
    }

    /// <summary>The error for keywords that the method does not have.</summary>
    /// <param name="names">Those that it has, with a comma between them.</param>
    [CompiledCode]
    public static void KwDone(Value[] given, Value keywords, string names)
    {
        if (keywords.O == null || (keywords.O is KwNames all ? BitOperations.PopCount((ulong)keywords.N) == all.All.Length : ((RHash)keywords.O).Count == keywords.N))
            return;
        KwEnd(KwRest(given, keywords, names));
    }

    /// <summary>For **rest: all keywords but these.</summary>
    [CompiledCode]
    public static Value KwRest(Value[] given, Value keywords, string names)
    {
        if (keywords.O == null)
            return new RHash();
        var known = names == "" ? [] : names.Split(',');
        if (keywords.O is RHash h && (known.Length == 0 || !h.IsOrdinary))
        {
            var some = h.CopyForKeywords();
            foreach (var name in known)
                some.Del(RSymbol.Get(name));
            return some;
        }
        var rest = new RHash();
        if (keywords.O is KwNames all)
        {
            int start = all.Start(given);
            for (int i = 0; i < all.All.Length; i++)
                if ((keywords.N >> i & 1) == 0)
                    rest.Set(RSymbol.Get(all.All[i]), given[start + i]);
        }
        else
            foreach (var (k, v) in ((RHash)keywords.O).Items())
                if (k.O is not RSymbol s || Array.IndexOf(known, s.Name) < 0)
                    rest.Set(k, v);
        return rest;
    }
}
