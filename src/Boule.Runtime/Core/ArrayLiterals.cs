using System.Runtime.CompilerServices;

namespace Boule.Runtime;

// For calls such as [a, b].max, [a, b].hash and [1, 2].include?(x), which need no Array as long as the elements are simple. See "Calls on array literals" in
// docs/architecture.md.
public static partial class RT
{
    static readonly string[] onLiterals = ["max", "min", "include?", "hash", "<=>"];
    static Code[] plainOnLiterals; // Boule's own methods

    /// <summary>Whether Array has got another one of these methods.</summary>
    static bool ownOnLiterals;

    static bool MayBeOnLiterals(RClass c, string name) => (c == CArray || c.IsMod) && Array.IndexOf(onLiterals, name) >= 0;

    /// <summary>After a method has come or gone in Array or in a module, or become private there, or a module was prepended to something.</summary>
    static void LookForOwnOnLiterals()
    {
        if (ownOnLiterals || plainOnLiterals == null)
            return;
        for (int i = 0; i < onLiterals.Length; i++)
            if (CArray.Find(onLiterals[i]) != plainOnLiterals[i])
                ownOnLiterals = true;
    }

    /// <summary>
    /// Whether a call on an array literal can do without the Array: the methods for it and for its elements are those of Boule, and no TracePoint waits for
    /// the call.
    /// </summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool NeedsNoArray() => !ownOnLiterals && !OwnEq && !IsTracing;

    /// <summary>a &lt;=> b as -1, 0 or 1, or <see cref="NotSimple"/> if that might call a method of the program or has no answer.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int OrderOf(Value a, Value b) => a.O == null && b.O == null ? a.N.CompareTo(b.N) : OrderOfOthers(a, b);

    /// <summary>What <see cref="OrderOf"/> and <see cref="EqualTo"/> say if the Array is needed. Compiled code has the number in it.</summary>
    public const int NotSimple = 2;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int OrderOfOthers(Value a, Value b)
    {
        if (ownOrder || !(HoldsNumber(a) && HoldsNumber(b) || a.O is RString s && b.O is RString t && s.Class == CString && t.Class == CString || a.O is RSymbol && b.O is RSymbol))
            return NotSimple;
        var order = Cmp(a, b);
        return order.O == null ? (int)order.N : NotSimple; // with NaN
    }

    /// <summary>element == v as 1 or 0, or <see cref="NotSimple"/>.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int EqualTo(Value element, Value v) =>
        element.O == null && v.O == null ? element.N == v.N ? 1 : 0
        : element.O is RSymbol ? element.O == v.O ? 1 : 0
        : EqualToOther(element, v);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int EqualToOther(Value element, Value v) =>
        element.O == NilO || element.O == TrueO || element.O == FalseO || IsSimple(element) && (IsSimple(v) || v.O == NilO || v.O == TrueO || v.O == FalseO)
            ? IsElement(element, v) ? 1 : 0
            : NotSimple;

    /// <summary>A number, Symbol or String, whose methods == and hash no Ruby code can stand behind.</summary>
    static bool IsSimple(Value v) => HoldsNumber(v) || v.O is RSymbol || v.O is RString && v.O.Class == CString;

    /// <summary>[a, b].hash for up to four elements, of which the last ones can be <see cref="NoElement"/>. Nil if the Array is needed.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static Value HashOfElements(Value a, Value b, Value c, Value d)
    {
        var h = new HashCode();
        return Add(ref h, a) && Add(ref h, b) && Add(ref h, c) && Add(ref h, d) ? (long)HashOfArray(h) : Nil;

        static bool Add(ref HashCode h, Value v)
        {
            if (IsSimple(v))
                h.Add(HashOf(v));
            else
                return v.O == Absent.O;
            return true;
        }
    }

    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Value NoElement() => Absent;

    /// <summary>The hash of an Array from what its elements have added.</summary>
    static int HashOfArray(HashCode elements)
    {
        var h = new HashCode();
        h.Add(elements.ToHashCode());
        return h.ToHashCode();
    }
}
