using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>What compiled code uses for literals and for other syntax that needs little of the runtime.</summary>
public static partial class RT
{
    /// <summary>A String literal under # frozen_string_literal: true, or `command`: the same object each time.</summary>
    /// <param name="bytes">One character for each byte.</param>
    [CompiledCode(2)]
    public static RString FrozenLit(string bytes, string encoding) =>
        frozenLiterals.GetOrAdd(
            (bytes, encoding),
            static x => Intern(new(Encoding.Latin1.GetBytes(x.Item1)) { Enc = REnc.Find(x.Item2) ?? REnc.Utf8, Frozen = true })
        );

    // equal ones are one object in the whole program
    static readonly ConcurrentDictionary<(string, string), RString> frozenLiterals = new();

    /// <summary>A Range literal between two numbers, or without a begin or an end.</summary>
    [CompiledCode(2)]
    public static RRange ConstRange(long from, bool hasFrom, long to, bool hasTo, bool excludeEnd) =>
        Known(hasFrom ? from : Nil, hasTo ? to : Nil, excludeEnd) ?? new(hasFrom ? from : Nil, hasTo ? to : Nil, excludeEnd);

    [ThreadStatic]
    static List<RRange> knownRanges;

    static RRange Known(Value from, Value to, bool open)
    {
        if (knownRanges is not { } all || all.Find(r => r.A.O == from.O && r.A.N == from.N && r.B.O == to.O && r.B.N == to.N && r.Ex == open) is not { } range)
            return null;
        all.Remove(range);
        return range;
    }

    /// <summary>Makes the literals of compiled code, before it runs for the first time.</summary>
    /// <param name="ranges">Those that the code already had while it ran step by step.</param>
    internal static void MakeLiterals(Type holder, List<RRange> ranges)
    {
        knownRanges = ranges;
        try
        {
            RuntimeHelpers.RunClassConstructor(holder.TypeHandle);
        }
        finally
        {
            knownRanges = null;
        }
    }

    // The compiler makes these numbers too, also while it saves a file on another thread. So nothing here calls a method, which the program may have
    // replaced, and the classes are those from the start, whatever the constants are now.
    static RClass rational,
        complex;

    /// <summary>After the prelude, before the program.</summary>
    public static void BootNumberLiterals() => (rational, complex) = ((RClass)CObject.K["Rational"].O, (RClass)CObject.K["Complex"].O);

    internal static bool IsRational(Value v) => v.O is RObject x && x.Class == rational;

    /// <summary>A literal like 3r or 2.5r.</summary>
    /// <param name="d">Greater than 0</param>
    [CompiledCode(1)]
    public static Value RatLit(Value n, Value d)
    {
        var (over, under) = (BI(n), BI(d));
        var common = BigInteger.GreatestCommonDivisor(over, under);
        return NumberOf(rational, "@__n", Big(over / common), "@__d", Big(under / common));
    }

    /// <summary>A literal like 3i.</summary>
    [CompiledCode(2)]
    public static Value ImaginaryLit(Value imaginary) => NumberOf(complex, "@__r", 0L, "@__i", imaginary);

    static Value NumberOf(RClass c, string first, Value a, string second, Value b)
    {
        var number = RObject.New(c);
        IvPut(number, first, a);
        IvPut(number, second, b);
        number.Frozen = true;
        return number;
    }

    /// <summary>The parts of such a literal, for the compiler.</summary>
    /// <param name="n">Null if it is imaginary.</param>
    public static void PartsOf(RObject number, out Value? n, out Value last)
    {
        bool isRational = number.Class == rational;
        n = isRational ? IvAt(number, "@__n") : default(Value?);
        last = IvAt(number, isRational ? "@__d" : "@__i");
    }

    /// <summary>The value of a Regexp literal with interpolation and the option o, or nil if it has not been evaluated yet.</summary>
    [CompiledCode(2)]
    public static Value RxKept(RxLitSite site) => (Volatile.Read(ref site.R) ?? (site.Same is { } same ? Volatile.Read(ref same.R) : null)) is { } r ? r : Nil;

    /// <summary>Keeps the first value for such a literal, and returns it.</summary>
    [CompiledCode(2)]
    public static Value RxKeep(RxLitSite site, Value regexp) =>
        site.Same is { } same && RxKeep(same, regexp) is var known && known.O != regexp.O ? RxKeep(site, known) : Interlocked.CompareExchange(ref site.R, (RRegexp)regexp.O, null) ?? regexp.O;

    /// <summary>For a constant under # shareable_constant_value.</summary>
    /// <param name="name">The constant, for the error if the value is not shareable.</param>
    /// <param name="how">0: checks the value, 1: freezes it and everything in it, 2: the same with a copy.</param>
    [CompiledCode(2)]
    public static Value Shareable(Value v, string name, int how)
    {
        if (how != 0)
            return Sharing.MakeShareable(how == 2 ? Messages.Copy(v) : v);
        if (Sharing.IsShareable(v))
            return v;
        throw Err(RactorError("IsolationError"), $"cannot assign unshareable object to {name}");
    }

    /// <summary>Whether "a".freeze can give the same String each time, because the program has no String#freeze of its own.</summary>
    /// <param name="active">The refinements of the code with the literal, or null.</param>
    [CompiledCode(20)]
    public static bool FreezesLiterals(Refinements active) => !freezeDefined || !OwnStringFreeze(active);

    static bool OwnStringFreeze(Refinements active)
    {
        // a freeze of Object or of an included module comes after CRuby's String#freeze
        foreach (var c in CString.Ancestors())
        {
            if (c.M.TryGetValue("freeze", out var m) && m != stringFreeze)
                return true;
            if (c == CString)
                break;
        }
        return active?.FindRefined(CString, "freeze") != null;
    }

    /// <summary>For `when *list` in a case without a subject.</summary>
    [CompiledCode(2)]
    public static bool AnyTruthy(Value list)
    {
        foreach (var x in ToA(list).ToArray())
            if (Truthy(x))
                return true;
        return false;
    }

    /// <summary>A required keyword was not given.</summary>
    /// <param name="given">The keywords that were given, without those that parameters have taken already.</param>
    /// <param name="names">That keyword and the required ones after it, with commas between them.</param>
    [CompiledCode(2)]
    public static void KwMissingOf(Value given, string names)
    {
        var missing = names.Split(',').Where(n => !((RHash)given.O).Try(RSymbol.Get(n), out _)).ToArray();
        throw Err(
            CArgumentError,
            $"missing keyword{(missing.Length > 1 ? "s" : "")}: {string.Join(", ", missing.Select(n => ":" + n))}"
        );
    }
}
