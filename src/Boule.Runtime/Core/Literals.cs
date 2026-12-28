using System.Collections.Concurrent;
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
        new(hasFrom ? from : Nil, hasTo ? to : Nil, excludeEnd);

    /// <summary>A literal like 3i.</summary>
    [CompiledCode(2)]
    public static Value ImaginaryLit(Value imaginary) => Send(CObject.K["Complex"], "__make", 0L, imaginary);

    /// <summary>The value of a Regexp literal with interpolation and the option o, or nil if it has not been evaluated yet.</summary>
    [CompiledCode(2)]
    public static Value RxKept(RxLitSite site) => Volatile.Read(ref site.R) is { } r ? r : Nil;

    /// <summary>Keeps the first value for such a literal, and returns it.</summary>
    [CompiledCode(2)]
    public static Value RxKeep(RxLitSite site, Value regexp) =>
        Interlocked.CompareExchange(ref site.R, (RRegexp)regexp.O, null) ?? regexp.O;

    /// <summary>For a constant under # shareable_constant_value.</summary>
    /// <param name="name">The constant, for the error if the value is not shareable.</param>
    /// <param name="how">0: checks the value, 1: freezes it and everything in it, 2: the same with a copy.</param>
    [CompiledCode(2)]
    public static Value Shareable(Value v, string name, int how)
    {
        if (how != 0)
            return MakeShareable(v, how == 2, new(ReferenceEqualityComparer.Instance));
        if (IsShareable(v, new(ReferenceEqualityComparer.Instance)))
            return v;
        unshareable ??= new RClass("Ractor::IsolationError", CStandardError);
        throw Err(unshareable, $"cannot assign unshareable object to {name}");
    }

    static RClass unshareable; // not reachable by its name, because there is no Ractor

    static bool IsShareable(Value v, HashSet<object> seen) =>
        v.O is null or RClass
        || v.O.Frozen && v.O is not Proc && (!seen.Add(v.O) || Parts(v).All(x => IsShareable(x, seen)));

    static Value MakeShareable(Value v, bool copy, HashSet<object> seen)
    {
        if (v.O is null or RClass || !seen.Add(v.O) || IsShareable(v, new(ReferenceEqualityComparer.Instance)))
            return v;
        if (v.O is Proc)
            throw Err(CTypeError, "cannot make a Proc shareable");
        if (copy)
        {
            v = Send(v, "clone");
            if (v.O is RArray a)
                for (int i = 0; a.TryGet(i, out var x); i++)
                    a.TrySet(i, MakeShareable(x, true, seen));
            else if (v.O is RHash h)
            {
                var items = h.Items().ToArray();
                Send(v, "clear");
                foreach (var (key, value) in items)
                    h.Set(MakeShareable(key, true, seen), MakeShareable(value, true, seen));
            }
            else if (v.O is RObject o)
                foreach (var name in o.Shape.Names)
                    IvPut(o, name, MakeShareable(IvAt(o, name), true, seen));
        }
        else
            foreach (var x in Parts(v))
                MakeShareable(x, false, seen);
        return Send(v, "freeze");
    }

    /// <summary>The objects that an object holds.</summary>
    static IEnumerable<Value> Parts(Value v) =>
        v.O switch
        {
            RArray a => a.ToArray(),
            RHash h => h.Items().ToArray().SelectMany(x => new[] { x.Item1, x.Item2 }).Append(h.Def),
            RRange r => [r.A, r.B],
            RObject o => o.Shape.Names.Select(name => IvAt(o, name)),
            _ => [],
        };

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
