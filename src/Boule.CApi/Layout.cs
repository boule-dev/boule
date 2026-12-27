using System.Runtime.CompilerServices;
using Boule.Runtime;

namespace Boule.CApi;

/// <summary>How ruby.h of CRuby 4.0 sees an object: struct RBasic, the flags in it and struct RTypedData.</summary>
static unsafe class Layout
{
    const ulong Frozen = 1 << 11;
    const int EncodingShift = 22; // RUBY_ENCODING_SHIFT

    const int TypeAt = 24, // of struct RTypedData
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
            DataObject => 12,
            RClass c => c.IsMod ? 3u : 2u,
            RBig => 10,
            BoxedFloat => 4,
            RRegexp => 6,
            RStruct => 9,
            IoObj => 11,
            _ => 1,
        };
        return o.Frozen ? type | Frozen : type;
    }

    internal static nint DataOf(byte* slot) => *(nint*)(slot + DataAt);

    internal static nint TypeOf(byte* slot) => *(nint*)(slot + TypeAt);

    internal static void SetData(byte* slot, nint type, nint data)
    {
        *(nint*)(slot + TypeAt) = type;
        *(nint*)(slot + DataAt) = data;
    }
}

/// <summary>A Float that a VALUE cannot hold.</summary>
sealed class BoxedFloat(double d) : RBasic(RT.CFloat)
{
    internal readonly double D = d;
}

/// <summary>Encodings have numbers in C. Those of the first three are fixed.</summary>
static class Encodings
{
    internal static int IndexOf(REnc e) =>
        e == null || e == REnc.Utf8 ? 1
        : e == REnc.Binary ? 0
        : e == REnc.Ascii ? 2
        : 3 + REnc.All.IndexOf(e);

    internal static REnc At(int i) =>
        i switch
        {
            0 => REnc.Binary,
            1 => REnc.Utf8,
            2 => REnc.Ascii,
            _ => REnc.All[i - 3],
        };
}
