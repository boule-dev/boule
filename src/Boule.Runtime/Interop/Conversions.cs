using System.Collections;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>Conversions between Ruby values and .NET objects, for both directions of interop.</summary>
public static partial class RT
{
    /// <summary>Costs of a conversion; the overload with the lowest sum wins. Exact matches cost 0.</summary>
    const int NoWay = -1,
        AsRubyValue = 8,
        ByInterface = 9,
        AsObject = 10;

    // One wrapper per object, so instance variables and equal? survive a round trip through .NET.
    static readonly ConditionalWeakTable<object, NetObject> wrappers = new();

    /// <summary>Simple values are converted, everything else is passed by reference in a wrapper.</summary>
    public static Value ToRuby(object o) =>
        o switch
        {
            null => Nil,
            RubyValue v => v.Inner,
            RubyKey k => k.Inner,
            RubyString s => Held(s),
            RubyProxy p => p.Self,
            IRubyContainer c => c.Source,
            Value v => v,
            string s => NetString(s),
            bool b => b,
            Enum e => Struct(e),
            int i => i,
            long i => i,
            double d => d,
            float d => d,
            char c => NetString(c.ToString()),
            byte i => i,
            sbyte i => i,
            short i => i,
            ushort i => i,
            uint i => i,
            ulong i => Big(i),
            BigInteger i => Big(i),
            ValueType => Struct(o),
            _ => wrappers.GetValue(o, static x => new NetObject(NetClass.For(x.GetType()), x)),
        };

    static NetObject Struct(object o)
    {
        var c = NetClass.For(o.GetType());
        var made = new NetObject(c, o);
        if (c.Passing == NetPassing.Shared)
        {
            made.Frozen = true;
            made.Word |= SharedBit; // nobody else knows it yet
        }
        return made;
    }

    // For Strings that .NET passed as a RubyString. A collection of any objects must not get a copy back.
    static readonly ConditionalWeakTable<RString, RubyString> held = new();

    static RString Held(RubyString s)
    {
        var inner = s.Inner;
        if (!inner.Held)
        {
            held.TryAdd(inner, s);
            inner.SetHeld();
        }
        return inner;
    }

    internal static RubyString Holder(RString s) => s.Held && held.TryGetValue(s, out var known) ? known : new(s);

    /// <summary>A .NET string cannot change, so its String is frozen: no change to it gets lost unnoticed.</summary>
    static RString NetString(string s) => new(s) { Frozen = true, FromNet = true };

    /// <summary>What a value becomes when .NET only asks for an object.</summary>
    internal static object ToNet(Value v) =>
        v.O switch
        {
            null => v.N,
            RString { Held: true } s => Holder(s),
            RString s => s.ToString(),
            RSymbol y => y.Name,
            RBig b => b.V,
            NetObject n => n.Target,
            _ => v.IsNil ? null
                : v.IsFlo ? v.D
                : v.O == TrueO ? true
                : v.O == FalseO ? false
                : Give(v),
        };

    static RubyValue Give(Value v)
    {
        Threads = ThreadObj.Foreign = true; // .NET may use it on any thread
        return new(v);
    }

    /// <summary>Converts to a given .NET type. Returns the cost, or a negative number when there is no conversion.</summary>
    internal static int TryToNet(Value v, Type t, out object result)
    {
        result = null;
        if (t.IsByRef || t.IsByRefLike || t.IsPointer)
            return NoWay;
        if (t == typeof(RubyValue))
        {
            result = Give(v);
            return AsRubyValue;
        }
        if (t == typeof(object))
        {
            result = ToNet(v);
            return AsObject;
        }
        if (v.IsNil)
            return !t.IsValueType || Nullable.GetUnderlyingType(t) != null ? 0 : NoWay;
        t = Nullable.GetUnderlyingType(t) ?? t;

        if (v.O is NetObject n)
        {
            if (!t.IsInstanceOfType(n.Target))
            {
                // an IEnumerable<int> is not one, since its elements need boxing
                if (t != typeof(IEnumerable<object>) || n.Target is not IEnumerable all)
                    return NoWay;
                result = all.Cast<object>();
                return AsObject + 1; // the object itself goes first
            }
            result = n.Target;
            if (t.IsInterface)
                return ByInterface;
            int distance = 0;
            for (var k = n.Target.GetType(); k != t && distance < ByInterface; k = k.BaseType)
                distance++;
            return distance;
        }
        if (IsN(v) && !t.IsEnum && NumberToNet(v, t, out result) is >= 0 and var cost)
            return cost;
        switch (v.O)
        {
            case MethodObj { Bound: true } m when BlockDelegates.IsDelegate(t):
                return TryToNet(m.ToProc(), t, out result);
            case Proc p when BlockDelegates.IsDelegate(t):
            {
                int fit = BlockDelegates.Cost(p, t);
                if (fit >= 0)
                    result = BlockDelegates.Make(p, t);
                return fit;
            }
            case RString s when t == typeof(RubyString):
                result = Holder(s);
                return 0;
            case RString s when t == typeof(byte[]):
                result = s.Sp.ToArray();
                return 4;
            case RString s when t == typeof(char) && s.ToString() is { Length: 1 } one:
                result = one[0];
                return 2;
            case RArray a when ElementType(t) is { } item:
            {
                // an interface gets the Array itself; a type that has its own storage can only get a copy
                var all = a.Now;
                var copy = t.IsInterface ? null : Array.CreateInstance(item, all.Length);
                int worst = 0;
                for (int i = 0; i < all.Length; i++)
                {
                    int c = FitsAs(all[i], item, copy, i);
                    if (c < 0)
                        return NoWay;
                    worst = Math.Max(worst, c);
                }
                result =
                    copy == null ? RubyContainer.View(a, item)
                    : t.IsArray ? copy
                    : Activator.CreateInstance(t, copy); // List<T>
                // of IEnumerable<long> and IEnumerable<long?>, the first
                return 1 + worst + (Nullable.GetUnderlyingType(item) != null ? 1 : 0);
            }
            case RHash h when DictionaryTypes(t) is { } of:
            {
                var copy = t.IsInterface ? null : (IDictionary)Activator.CreateInstance(t);
                foreach (var (k, x) in h.Items())
                {
                    if (
                        TryToNet(k, of[0], out var key) < 0
                        || key == null
                        || TryToNet(x, of[1], out var item) < 0
                    )
                        return NoWay;
                    if (copy != null)
                        copy[key] = item;
                }
                result = copy ?? RubyContainer.View(h, of[0], of[1]);
                return PairType(t) == null ? 1 : 2; // a dictionary goes first
            }
        }
        var plain = v.O is RString text ? text.ToString() : ToNet(v);
        if (plain is RubyValue || !t.IsInstanceOfType(plain))
            return NoWay;
        result = plain;
        return t == plain.GetType() ? (v.O is RSymbol ? 1 : 0) : ByInterface;
    }

    static int NumberToNet(Value v, Type t, out object result)
    {
        result = null;
        if (v.IsFlo)
        {
            // a Float never silently loses its fraction, and decimal has no infinities
            if (t == typeof(double))
                result = v.D;
            else if (t == typeof(float))
                result = (float)v.D;
            else if (t == typeof(decimal) && Math.Abs(v.D) < 7.9e28)
                result = (decimal)v.D;
            return result == null ? NoWay
                : t == typeof(double) ? 0
                : 2;
        }
        var i = BI(v);
        try
        {
            (result, int cost) = Type.GetTypeCode(t) switch
            {
                TypeCode.Int64 => ((object)(long)i, 0),
                TypeCode.Int32 => ((int)i, 1),
                TypeCode.UInt64 => ((ulong)i, 2),
                TypeCode.UInt32 => ((uint)i, 2),
                TypeCode.Int16 => ((short)i, 3),
                TypeCode.UInt16 => ((ushort)i, 3),
                TypeCode.Byte => ((byte)i, 3),
                TypeCode.SByte => ((sbyte)i, 3),
                TypeCode.Double => ((double)i, 5),
                TypeCode.Decimal => ((decimal)i, 6),
                TypeCode.Single => ((float)i, 7),
                _ => t == typeof(BigInteger) ? (i, 4) : (null, NoWay),
            };
            return cost;
        }
        catch (OverflowException)
        {
            return NoWay;
        }
    }

    /// <summary>The element type if an Array can be passed as this type.</summary>
    internal static Type ElementType(Type t)
    {
        if (t.IsArray)
            return t.GetArrayRank() == 1 ? t.GetElementType() : null;
        if (t == typeof(IList) || t == typeof(ICollection) || t == typeof(IEnumerable))
            return typeof(object);
        if (!t.IsGenericType || t.GetGenericArguments() is not [var item])
            return null;
        return t.GetGenericTypeDefinition() == typeof(List<>)
            || t.IsInterface && t.IsAssignableFrom(typeof(IList<>).MakeGenericType(item))
            || t.GetGenericTypeDefinition() is var g
                && (g == typeof(IReadOnlyList<>) || g == typeof(IReadOnlyCollection<>))
            ? item
            : null;
    }

    /// <summary>The cost of converting one element, which goes into an array if there is one.</summary>
    static int FitsAs(Value v, Type t, Array into, int i)
    {
        if (into == null && t == typeof(object))
            return AsObject;
        if (into == null && t == typeof(string) && v.O is RString)
            return 0;
        int cost = TryToNet(v, t, out var x);
        if (cost >= 0)
            into?.SetValue(x, i);
        return cost;
    }

    /// <summary>The key and value types if a Hash can be passed as this type.</summary>
    internal static Type[] DictionaryTypes(Type t)
    {
        if (t == typeof(IDictionary))
            return [typeof(object), typeof(object)];
        if (PairType(t) is { } pair)
            return pair.GetGenericArguments();
        if (!t.IsGenericType || t.GetGenericArguments() is not { Length: 2 } of)
            return null;
        var g = t.GetGenericTypeDefinition();
        return g == typeof(Dictionary<,>) || g == typeof(IDictionary<,>) || g == typeof(IReadOnlyDictionary<,>)
            ? of
            : null;
    }

    /// <summary>The KeyValuePair type if this is an interface for the pairs of a dictionary, not for a dictionary.</summary>
    static Type PairType(Type t)
    {
        if (t == typeof(IEnumerable) || t == typeof(ICollection))
            return typeof(KeyValuePair<object, object>);
        if (!t.IsInterface || !t.IsGenericType || t.GetGenericArguments() is not [{ IsGenericType: true } item])
            return null;
        var g = t.GetGenericTypeDefinition();
        return item.GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
            && (g == typeof(IEnumerable<>) || g == typeof(ICollection<>) || g == typeof(IReadOnlyCollection<>))
            ? item
            : null;
    }
}
