using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>The parser for lib/boule/syntax.rb. It is the C library of Prism that Boule itself reads its programs with, see PrismLoader.</summary>
static unsafe class Ripper
{
    /// <summary>pm_buffer_t</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct SerializedBuffer
    {
        public nuint Length,
            Capacity;
        public byte* Bytes;
    }

    [DllImport("prism")]
    static extern void pm_serialize_parse(SerializedBuffer* buffer, byte* source, nuint size, byte* options);

    [DllImport("prism")]
    static extern void pm_serialize_lex(SerializedBuffer* buffer, byte* source, nuint size, byte* options);

    [DllImport("prism")]
    static extern byte pm_parse_success_p(byte* source, nuint size, byte* options);

    [DllImport("prism")]
    static extern void pm_buffer_free(SerializedBuffer* buffer);

    internal delegate void Serializer(SerializedBuffer* buffer, byte* source, nuint size, byte* options);

    /// <summary>A copy of the bytes with a zero after them, so that there is always an address and an end.</summary>
    internal static byte[] Terminated(Value v) => [.. ToStr(v).Sp, 0];

    internal static Value Serialize(Serializer serialize, Value code, Value options)
    {
        var source = Terminated(code);
        SerializedBuffer buffer = default;
        fixed (byte* s = source, o = Terminated(options))
            serialize(&buffer, s, (nuint)source.Length - 1, o);
        try
        {
            return new RString(new ReadOnlySpan<byte>(buffer.Bytes, checked((int)buffer.Length)).ToArray()) { Enc = REnc.Binary };
        }
        finally
        {
            pm_buffer_free(&buffer);
        }
    }

    /// <summary>Whether there is no error in the code.</summary>
    internal static bool IsValid(Value code, Value options)
    {
        var source = Terminated(code);
        fixed (byte* s = source, o = Terminated(options))
            return pm_parse_success_p(s, (nuint)source.Length - 1, o) != 0;
    }

    public static void Define()
    {
        var native = Sing((RClass)((RClass)((RClass)CObject.K["Boule"].O).K["Syntax"].O).K["Native"].O);
        Serializer parse = pm_serialize_parse,
            lex = pm_serialize_lex;
        DA(native, "parse", 2, 2, (s, b, a) => Serialize(parse, a[0], a[1]));
        DA(native, "lex", 2, 2, (s, b, a) => Serialize(lex, a[0], a[1]));
        DA(native, "valid?", 2, 2, (s, b, a) => IsValid(a[0], a[1]));
    }
}
