using System.Numerics;
using System.Runtime.CompilerServices;
using Boule.Runtime;

namespace Boule.CApi;

/// <summary>How ruby.h of CRuby 4.0 sees an object: struct RBasic, the flags in it and struct RTypedData.</summary>
static unsafe class Layout
{
    const ulong Frozen = 1 << 11,
        Shareable = 1 << 8,
        Singleton = 1 << 13; // RUBY_FL_SINGLETON

    /// <summary>FL_USER0 to 19, which an extension can use as it likes in its own objects.</summary>
    internal const ulong UserFlags = 0xFFFFF000;
    const int EncodingShift = 22; // RUBY_ENCODING_SHIFT

    /// <summary>T_DATA with a type (RUBY_TYPED_FL_IS_TYPED_DATA): struct RTypedData and not struct RData.</summary>
    internal const uint TypedData = 12 | 1 << 6;

    const int MarkAt = 16, // of struct RData
        TypeAt = 24, // of struct RTypedData. In struct RData dfree is there
        DataAt = 32;

    /// <summary>Whether a VALUE is an address, and not an Integer, a Symbol, nil and so on.</summary>
    [MethodImpl(256)]
    internal static bool IsObject(ulong value) => (value & 7) == 0 && value != 0;

    internal static ulong FlagsOf(RBasic o)
    {
        ulong type = o switch
        {
            RString s => 5 | (ulong)Encodings.IndexOf(s.Enc) << EncodingShift,
            RArray => 7,
            RHash => 8,
            DataObject d => d.Untyped ? 12 : TypedData,
            RClass c => c.IsMod ? 3 : c.IsSing ? 2 | Singleton : 2,
            RBig => 10,
            BoxedFloat => 4,
            RMatch => 13,
            RRegexp => 6,
            RStruct or RRange => 9,
            IoObj => 11,
            _ => OthersOf(o),
        };
        if (o.KnownShareable)
            type |= Shareable;
        return o.Frozen ? type | Frozen : type;
    }

    static readonly RClass rational = (RClass)RT.CObject.K["Rational"].O,
        complex = (RClass)RT.CObject.K["Complex"].O,
        enumerator = (RClass)RT.CObject.K["Enumerator"].O;
    static readonly object env = RT.CObject.K["ENV"].O;

    /// <summary>What CRuby writes in C with a struct is T_DATA. In Boule these have a class of C# or are written in Ruby.</summary>
    static ulong OthersOf(RBasic o) =>
        o is not RObject { IsPlain: true } ? TypedData
        : o.Class.Is(rational) ? 15u
        : o.Class.Is(complex) ? 14u
        : o.Class.Is(enumerator) || o == env ? TypedData
        : 1u;

    /// <summary>rb_type</summary>
    internal static int TypeOf(ulong value) =>
        IsObject(value) ? (int)*(ulong*)value & 0x1f
        : (value & 1) != 0 ? 0x15
        : value switch { 0 => 0x13, 4 => 0x11, 0x14 => 0x12, _ => (value & 3) == 2 ? 4 : 0x14 };

    /// <summary>Most Floats fit into a VALUE: CRuby's "flonum" has three bits of the exponent less.</summary>
    internal static bool TryFlonum(double d, out ulong value)
    {
        ulong bits = BitConverter.DoubleToUInt64Bits(d);
        value = bits == 0 ? 0x8000000000000002 : BitOperations.RotateLeft(bits, 3) & ~3UL | 2;
        return bits == 0 || bits != 0x3000000000000000 && ((bits >> 60) & 7) is 3 or 4;
    }

    internal static double Flonum(ulong value) =>
        value == 0x8000000000000002 ? 0.0 : BitConverter.UInt64BitsToDouble(BitOperations.RotateRight(2 - (value >> 63) | value & ~3UL, 3));

    internal static nint DataOf(byte* slot) => *(nint*)(slot + DataAt);

    internal static nint MarkOf(byte* slot) => *(nint*)(slot + MarkAt);

    internal static nint TypeOf(byte* slot) => *(nint*)(slot + TypeAt);

    internal static void SetData(byte* slot, nint type, nint data)
    {
        *(nint*)(slot + TypeAt) = type;
        *(nint*)(slot + DataAt) = data;
    }

    /// <summary>The same without a type.</summary>
    internal static void SetData(byte* slot, nint mark, nint free, nint data)
    {
        *(nint*)(slot + MarkAt) = mark;
        SetData(slot, free, data);
    }
}

/// <summary>A Float that a VALUE cannot hold.</summary>
sealed class BoxedFloat(double d) : RBasic(RT.CFloat)
{
    internal readonly double D = d;

    /// <summary>Not equal to itself, so C can only recognize it by its VALUE. json does.</summary>
    static readonly BoxedFloat nan = new(BitConverter.UInt64BitsToDouble(0x7FF8000000000000)),
        negativeNaN = new(BitConverter.UInt64BitsToDouble(0xFFF8000000000000));

    /// <summary>The one for Float::NAN, or for what has a sign, such as 0.0 / 0 on x64.</summary>
    internal static BoxedFloat NaN(double x) => double.IsNegative(x) ? negativeNaN : nan;
}

/// <summary>Encodings have numbers in C, the same as in CRuby.</summary>
static class Encodings
{
    internal static int IndexOf(REnc e) => REnc.All.IndexOf(e ?? REnc.Utf8);

    internal static REnc At(int i) => REnc.All[i];
}
