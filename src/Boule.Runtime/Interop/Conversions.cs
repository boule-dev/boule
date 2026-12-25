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
            RubyProxy p => p.Self,
            Value v => v,
            string s => new RString(s),
            bool b => b,
            Enum e => new NetObject(NetClass.For(e.GetType()), e),
            int i => i,
            long i => i,
            double d => d,
            float d => d,
            char c => new RString(c.ToString()),
            byte i => i,
            sbyte i => i,
            short i => i,
            ushort i => i,
            uint i => i,
            ulong i => Big(i),
            BigInteger i => Big(i),
            ValueType => new NetObject(NetClass.For(o.GetType()), o),
            _ => wrappers.GetValue(o, static x => new NetObject(NetClass.For(x.GetType()), x)),
        };

    /// <summary>What a value becomes when .NET only asks for an object.</summary>
    internal static object ToNet(Value v) =>
        v.O switch
        {
            null => v.N,
            RString s => s.ToString(),
            RSymbol y => y.Name,
            RBig b => b.V,
            NetObject n => n.Target,
            _ => v.IsNil ? null
                : v.IsFlo ? v.D
                : v.O == TrueO ? true
                : v.O == FalseO ? false
                : new RubyValue(v),
        };

    /// <summary>Converts to a given .NET type. Returns the cost, or a negative number when there is no conversion.</summary>
    internal static int TryToNet(Value v, Type t, out object result)
    {
        result = null;
        if (t.IsByRef || t.IsByRefLike || t.IsPointer)
            return NoWay;
        if (t == typeof(RubyValue))
        {
            result = new RubyValue(v);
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
                return NoWay;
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
            case RString s when t == typeof(byte[]):
                result = s.Sp.ToArray();
                return 4;
            case RString s when t == typeof(char) && s.ToString() is { Length: 1 } one:
                result = one[0];
                return 2;
            case RArray a when ElementType(t) is { } item:
            {
                var copy = Array.CreateInstance(item, a.L);
                int worst = 0;
                for (int i = 0; i < a.L; i++)
                {
                    int c = TryToNet(a.A[i], item, out var x);
                    if (c < 0)
                        return NoWay;
                    copy.SetValue(x, i);
                    worst = Math.Max(worst, c);
                }
                result =
                    t.IsArray || t.IsInterface ? copy
                    : Activator.CreateInstance(t, copy); // List<T>
                return 1 + worst;
            }
            case RHash h when DictionaryType(t) is { } d:
            {
                var copy = (IDictionary)Activator.CreateInstance(d);
                var of = d.GetGenericArguments();
                foreach (var (k, x) in h.Items())
                {
                    if (
                        TryToNet(k, of[0], out var key) < 0
                        || key == null
                        || TryToNet(x, of[1], out var item) < 0
                    )
                        return NoWay;
                    copy[key] = item;
                }
                result = copy;
                return 1;
            }
        }
        var plain = ToNet(v);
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

    static Type ElementType(Type t)
    {
        if (t.IsArray)
            return t.GetArrayRank() == 1 ? t.GetElementType() : null;
        if (!t.IsGenericType || t.GetGenericArguments() is not [var item])
            return null;
        return t.GetGenericTypeDefinition() == typeof(List<>)
            || t.IsInterface && t.IsAssignableFrom(item.MakeArrayType())
            ? item
            : null;
    }

    static Type DictionaryType(Type t)
    {
        if (!t.IsGenericType || t.GetGenericArguments() is not { Length: 2 } of)
            return null;
        var d = typeof(Dictionary<,>).MakeGenericType(of);
        return t.IsAssignableFrom(d) ? d : null;
    }
}
