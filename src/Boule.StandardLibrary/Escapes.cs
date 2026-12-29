using System.Buffers;
using System.Globalization;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>
/// For lib/cgi/escape.so.rb and lib/erb/escape.rb: escaping for HTML and URLs, as in CRuby's ext/cgi/escape and ext/erb/escape. All of it is about bytes
/// of ASCII, so a string in an encoding such as UTF-16 is left to the Ruby code of cgi/escape.rb: the answer is nil then.
/// </summary>
static class Escapes
{
    static readonly SearchValues<byte> html = SearchValues.Create("'&\"<>"u8),
        plain = SearchValues.Create("0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ-._~"u8);

    static RString With(ArrayBufferWriter<byte> bytes, RString from) => new(bytes.WrittenSpan.ToArray()) { Enc = from.Enc };

    /// <summary>Null if nothing needs it.</summary>
    static RString Html(RString s)
    {
        var rest = s.Sp;
        int at = rest.IndexOfAny(html);
        if (at < 0)
            return null;
        var to = new ArrayBufferWriter<byte>(rest.Length + rest.Length / 4 + 16);
        for (; at >= 0; at = rest.IndexOfAny(html))
        {
            to.Write(rest[..at]);
            to.Write(rest[at] switch
            {
                (byte)'\'' => "&#39;"u8,
                (byte)'&' => "&amp;"u8,
                (byte)'"' => "&quot;"u8,
                (byte)'<' => "&lt;"u8,
                _ => "&gt;"u8,
            });
            rest = rest[(at + 1)..];
        }
        to.Write(rest);
        return With(to, s);
    }

    /// <summary>What is after a &amp;, up to the semicolon.</summary>
    /// <param name="limit">The first character that the encoding does not have.</param>
    /// <returns>The character, or -1 if this is no reference to one.</returns>
    static long Referred(ReadOnlySpan<byte> name, long limit)
    {
        if (name.SequenceEqual("apos"u8))
            return '\'';
        if (name.SequenceEqual("amp"u8))
            return '&';
        if (name.SequenceEqual("quot"u8))
            return '"';
        if (name.SequenceEqual("gt"u8))
            return '>';
        if (name.SequenceEqual("lt"u8))
            return '<';
        if (name is not [(byte)'#', _, ..])
            return -1;
        bool hexadecimal = name[1] is (byte)'x' or (byte)'X';
        var digits = name[(hexadecimal ? 2 : 1)..];
        long character = 0;
        foreach (byte b in digits)
        {
            if (!(hexadecimal ? char.IsAsciiHexDigit((char)b) : char.IsAsciiDigit((char)b)))
                return -1;
            character = character * (hexadecimal ? 16 : 10) + Digit(b);
            if (character >= limit)
                return -1;
        }
        return digits.IsEmpty ? -1 : character;
    }

    static int Digit(byte b) => char.IsAsciiDigit((char)b) ? b - '0' : (b | 0x20) - 'a' + 10;

    static RString FromHtml(RString s)
    {
        long limit = s.Enc == REnc.Utf8 ? 0x10ffff : s.Enc.Name == "ISO-8859-1" ? 256 : 128;
        var rest = s.Sp;
        ArrayBufferWriter<byte> to = null;
        int from = 0;
        while (rest[from..].IndexOf((byte)'&') is >= 0 and var next)
        {
            int at = from + next,
                length = rest[(at + 1)..].IndexOfAnyExcept(name);
            from = at + 1;
            long character = length >= 0 && rest[at + 1 + length] == ';' ? Referred(rest.Slice(at + 1, length), limit) : -1;
            if (character < 0)
                continue;
            to ??= new(rest.Length);
            to.Write(rest[..at]);
            if (limit > 256)
                WriteUtf8(to, (uint)character);
            else
                to.Write([(byte)character]);
            rest = rest[(at + length + 2)..];
            from = 0;
        }
        if (to == null)
            return null;
        to.Write(rest);
        return With(to, s);
    }

    /// <summary>What a reference to a character consists of.</summary>
    static readonly SearchValues<byte> name = SearchValues.Create("#0123456789abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ"u8);

    /// <summary>Also halves of surrogate pairs, as in CRuby.</summary>
    static void WriteUtf8(ArrayBufferWriter<byte> to, uint c)
    {
        byte Next(int shift) => (byte)(0x80 | c >> shift & 0x3f);
        if (c < 0x80)
            to.Write([(byte)c]);
        else if (c < 0x800)
            to.Write([(byte)(0xc0 | c >> 6), Next(0)]);
        else if (c < 0x10000)
            to.Write([(byte)(0xe0 | c >> 12), Next(6), Next(0)]);
        else
            to.Write([(byte)(0xf0 | c >> 18), Next(12), Next(6), Next(0)]);
    }

    static RString Url(RString s, bool plus)
    {
        var rest = s.Sp;
        int at = rest.IndexOfAnyExcept(plain);
        if (at < 0)
            return null;
        var to = new ArrayBufferWriter<byte>(rest.Length + rest.Length / 2 + 16);
        for (; at >= 0; at = rest.IndexOfAnyExcept(plain))
        {
            to.Write(rest[..at]);
            byte b = rest[at];
            if (plus && b == ' ')
                to.Write("+"u8);
            else
                to.Write([(byte)'%', (byte)HexDigit(b >> 4), (byte)HexDigit(b & 15)]);
            rest = rest[(at + 1)..];
        }
        to.Write(rest);
        return With(to, s);
    }

    static char HexDigit(int digit) => "0123456789ABCDEF"[digit];

    static RString FromUrl(RString s, bool plus)
    {
        var rest = s.Sp;
        ArrayBufferWriter<byte> to = null;
        int from = 0;
        while ((plus ? rest[from..].IndexOfAny((byte)'%', (byte)'+') : rest[from..].IndexOf((byte)'%')) is >= 0 and var next)
        {
            int at = from + next,
                length = 1;
            byte b = (byte)' ';
            if (rest[at] == '%')
            {
                if (at + 3 > rest.Length)
                    break;
                if (!char.IsAsciiHexDigit((char)rest[at + 1]) || !char.IsAsciiHexDigit((char)rest[at + 2]))
                {
                    from = at + 1;
                    continue;
                }
                b = (byte)(Digit(rest[at + 1]) << 4 | Digit(rest[at + 2]));
                length = 3;
            }
            to ??= new(rest.Length);
            to.Write(rest[..at]);
            to.Write([b]);
            rest = rest[(at + length)..];
            from = 0;
        }
        if (to == null)
            return null;
        to.Write(rest);
        return With(to, s);
    }

    public static void Define()
    {
        var c = new RClass("Escapes", null, true);
        CPrimitive.K["Escapes"] = c;
        var own = Sing(c);
        Value Changed(Value v, Func<RString, RString> change) => ToStr(v) is { Enc.AsciiCompatible: true } s ? change(s) is { } changed ? changed : Send(v, "dup") : Nil;
        D1(own, "html", (_, v) => Changed(v, Html));
        D1(own, "from_html", (_, v) => Changed(v, FromHtml));
        DA(own, "url", 2, 2, (_, b, a) => Changed(a[0], s => Url(s, Truthy(a[1]))));
        // with the encoding that the result should have, if its bytes are valid there
        DA(own, "from_url", 3, 3, (_, b, a) =>
        {
            var changed = Changed(a[0], s => FromUrl(s, Truthy(a[2])));
            if (changed.IsNil)
                return Nil;
            var before = Send(changed, "encoding");
            Send(changed, "force_encoding", a[1]);
            return Truthy(Send(changed, "valid_encoding?")) ? changed : Send(changed, "force_encoding", before);
        });
        D1(own, "html_or_same", (_, v) => ToStr(v) is { Enc.AsciiCompatible: true } s ? Html(s) is { } changed ? changed : v : Nil);
    }
}
