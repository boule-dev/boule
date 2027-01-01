using System.Runtime.CompilerServices;

namespace Boule.Runtime;

// For calls such as [a, b].max, [a, b].hash and [1, 2].include?(x), which need no Array as long as the elements are simple. See "Calls on array literals" in
// docs/architecture.md.
public static partial class RT
{
    static readonly string[] onLiterals = ["max", "min", "include?", "hash", "<=>"];
    static Code[] plainOnLiterals; // Boule's own methods

    /// <summary>Which of these methods Array has got another one of, as bits in their order.</summary>
    static int ownOnLiterals;

    static bool MayBeOnLiterals(RClass c, string name) => (c == CArray || c.IsMod) && Array.IndexOf(onLiterals, name) >= 0;

    /// <summary>After a method has come or gone in Array or in a module, or become private there, or a module was prepended to something.</summary>
    static void LookForOwnOnLiterals()
    {
        if (plainOnLiterals == null)
            return;
        for (int i = 0; i < onLiterals.Length; i++)
        {
            // a method in prelude.rb is another object after its first call, and a private one is a copy
            var (plain, now) = (plainOnLiterals[i], CArray.Find(onLiterals[i]));
            if (now == null || now.Origin != plain.Origin || now.V != plain.V)
                Interlocked.Or(ref ownOnLiterals, 1 << i);
        }
    }

    /// <summary>A refinement with such a method counts as another one everywhere, active or not, as in CRuby.</summary>
    static void NoteRefinedOnLiterals(Refinement r, string name)
    {
        // Array finds its own method before those of Enumerable and Kernel. Another module could be prepended to it.
        if (Array.IndexOf(onLiterals, name) is >= 0 and var i && (r.Target == CArray || r.Target is { IsMod: true } m && m != CEnumerable && m != CKernel))
            Interlocked.Or(ref ownOnLiterals, 1 << i);
    }

    /// <summary>
    /// Whether a call on an array literal can do without the Array: the methods for it and for its elements are those of Boule, and no TracePoint waits for
    /// the call.
    /// </summary>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool NeedsNoArray() => ownOnLiterals == 0 && !OwnEq && !IsTracing;

    /// <summary>
    /// Whether [a, b].max (or min) is no call of Array#max. Unlike NeedsNoArray, the elements can have any methods, and a TracePoint hears nothing of it.
    /// </summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static bool MaxIsPlain(bool max) => (ownOnLiterals & (max ? 1 : 2)) == 0;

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
