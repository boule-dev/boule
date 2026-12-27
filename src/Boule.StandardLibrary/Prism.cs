using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;
using static Boule.StandardLibrary.Ripper;

namespace Boule.StandardLibrary;

/// <summary>The functions of the C library Prism for lib/prism/ffi.rb. Boule itself reads its programs with the same library, see PrismLoader.</summary>
static unsafe class Prism
{
    [DllImport("prism")]
    static extern nint pm_version();

    [DllImport("prism")]
    static extern void pm_serialize_parse(SerializedBuffer* buffer, byte* source, nuint size, byte* options);

    [DllImport("prism")]
    static extern void pm_serialize_parse_comments(SerializedBuffer* buffer, byte* source, nuint size, byte* options);

    [DllImport("prism")]
    static extern void pm_serialize_lex(SerializedBuffer* buffer, byte* source, nuint size, byte* options);

    [DllImport("prism")]
    static extern void pm_serialize_parse_lex(SerializedBuffer* buffer, byte* source, nuint size, byte* options);

    [DllImport("prism")]
    static extern byte pm_parse_success_p(byte* source, nuint size, byte* options);

    [DllImport("prism")]
    static extern int pm_string_query_local(byte* source, nuint length, byte* encoding);

    [DllImport("prism")]
    static extern int pm_string_query_constant(byte* source, nuint length, byte* encoding);

    [DllImport("prism")]
    static extern int pm_string_query_method_name(byte* source, nuint length, byte* encoding);

    static Value Query(long kind, Value text, Value encoding)
    {
        var source = Terminated(text);
        int result;
        fixed (byte* s = source, e = Terminated(encoding))
        {
            var length = (nuint)source.Length - 1;
            result = kind switch
            {
                0 => pm_string_query_local(s, length, e),
                1 => pm_string_query_constant(s, length, e),
                _ => pm_string_query_method_name(s, length, e),
            };
        }
        return result < 0 ? throw Err(CArgumentError, "Invalid or non ascii-compatible encoding") : result > 0;
    }

    public static void Define()
    {
        var library = Sing((RClass)((RClass)CObject.K["Prism"].O).K["Library"].O);
        D0(library, "version", s => new RString(Marshal.PtrToStringUTF8(pm_version())));
        Serializer parse = pm_serialize_parse,
            comments = pm_serialize_parse_comments,
            lex = pm_serialize_lex,
            parseLex = pm_serialize_parse_lex;
        DA(library, "serialize_parse", 2, 2, (s, b, a) => Serialize(parse, a[0], a[1]));
        DA(library, "serialize_parse_comments", 2, 2, (s, b, a) => Serialize(comments, a[0], a[1]));
        DA(library, "serialize_lex", 2, 2, (s, b, a) => Serialize(lex, a[0], a[1]));
        DA(library, "serialize_parse_lex", 2, 2, (s, b, a) => Serialize(parseLex, a[0], a[1]));
        DA(library, "parse_success", 2, 2, (s, b, a) =>
        {
            var source = Terminated(a[0]);
            fixed (byte* p = source, o = Terminated(a[1]))
                return pm_parse_success_p(p, (nuint)source.Length - 1, o) != 0;
        });
        DA(library, "query", 3, 3, (s, b, a) => Query(ToLong(a[0]), a[1], a[2]));
    }
}
