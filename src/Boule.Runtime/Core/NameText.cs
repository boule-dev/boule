namespace Boule.Runtime;

/// <summary>
/// Names of methods, variables, constants and symbols are .NET strings, but in Ruby they are bytes in an encoding, and é in ISO-8859-1 is another name than
/// é in UTF-8. So in a name in another encoding than UTF-8, each byte of a character that is not ASCII stands as two chars: a low surrogate with the number of the encoding
/// and a high one with the byte. No valid text has them in this order, but a .NET string can: one that begins in the middle of an emoji and ends in the
/// middle of another. So text from outside goes through `new RString(text)` or Plain, which make U+FFFD of them, and only names and messages about them
/// go through Text. ASCII stays as it is, so "@" + name and name + "=" work with any name.
/// </summary>
public static class NameText
{
    const char Low = '\uDC00',
        High = '\uD800';

    /// <summary>
    /// The numbers of the encodings in names. They are in the DLLs that programs were compiled to, so they never change: add a new encoding at the end, whatever
    /// its place in Encoding.list is.
    /// </summary>
    internal static readonly string[] Encodings =
    [
        "ASCII-8BIT", "UTF-8", "US-ASCII", "UTF-16BE", "UTF-16LE", "UTF-32BE", "UTF-32LE", "UTF-16", "UTF-32", "UTF8-MAC", "EUC-JP",
        "Windows-31J", "Big5", "Big5-HKSCS", "Big5-UAO", "CESU-8", "CP949", "Emacs-Mule", "EUC-KR", "EUC-TW", "GB18030", "GBK",
        "ISO-8859-1", "ISO-8859-2", "ISO-8859-3", "ISO-8859-4", "ISO-8859-5", "ISO-8859-6", "ISO-8859-7", "ISO-8859-8", "ISO-8859-9",
        "ISO-8859-10", "ISO-8859-11", "ISO-8859-13", "ISO-8859-14", "ISO-8859-15", "ISO-8859-16", "KOI8-R", "KOI8-U", "Shift_JIS",
        "Windows-1250", "Windows-1251", "Windows-1252", "Windows-1253", "Windows-1254", "Windows-1257", "IBM437", "IBM720", "IBM737",
        "IBM775", "CP850", "IBM852", "CP852", "IBM855", "CP855", "IBM857", "IBM860", "IBM861", "IBM862", "IBM863", "IBM864", "IBM865",
        "IBM866", "IBM869", "Windows-1258", "GB1988", "macCentEuro", "macCroatian", "macCyrillic", "macGreek", "macIceland", "macRoman",
        "macRomania", "macThai", "macTurkish", "macUkraine", "CP950", "CP951", "IBM037", "stateless-ISO-2022-JP", "eucJP-ms", "CP51932",
        "EUC-JIS-2004", "GB2312", "GB12345", "ISO-2022-JP", "ISO-2022-JP-2", "CP50220", "CP50221", "Windows-1256", "Windows-1255",
        "TIS-620", "Windows-874", "MacJapanese", "UTF-7", "UTF8-DoCoMo", "SJIS-DoCoMo", "UTF8-KDDI", "SJIS-KDDI", "ISO-2022-JP-KDDI",
        "stateless-ISO-2022-JP-KDDI", "UTF8-SoftBank", "SJIS-SoftBank",
    ];

    static class Numbers // made when a name needs it, as the encodings have to exist
    {
        internal static readonly REnc[] Encoding = [.. Encodings.Select(REnc.Find)];
        internal static readonly Dictionary<REnc, int> Of = Enumerable.Range(0, Encoding.Length).ToDictionary(i => Encoding[i]);
    }

    /// <summary>A String with a name in it, or a message about one, in the encoding of the name.</summary>
    public static RString Text(string text) => Encoded(text) is var (bytes, encoding) ? new RString(bytes) { Enc = encoding } : new RString(text);

    /// <summary>Text from outside, which is never a name in another encoding, for a place that takes names.</summary>
    internal static string Plain(string text) =>
        text.AsSpan().ContainsAnyInRange(Low, '\uDFFF') && HasForeign(text)
            ? System.Text.Encoding.UTF8.GetString(System.Text.Encoding.UTF8.GetBytes(text))
            : text;

    public static string Name(RString s) => s.Enc == REnc.Utf8 || s.Ascii ? s.ToString() : Name(s.Sp, s.Enc);

    public static string Name(ReadOnlySpan<byte> text, REnc encoding)
    {
        if (encoding == REnc.Utf8 || encoding.AsciiCompatible && System.Text.Ascii.IsValid(text))
            return System.Text.Encoding.UTF8.GetString(text);
        var name = new System.Text.StringBuilder(text.Length * 2);
        var bytes = text.ToArray();
        char number = (char)(Low + Numbers.Of[encoding]);
        for (int i = 0; i < bytes.Length; )
        {
            int end = i + encoding.Len(bytes, i, bytes.Length, out _);
            if (end == i + 1 && bytes[i] < 0x80 && encoding.AsciiCompatible)
                name.Append((char)bytes[i++]);
            else // with its last bytes, which are ASCII in Shift_JIS and others
                for (; i < end; i++)
                    name.Append(number).Append((char)(High + bytes[i]));
        }
        return name.ToString();
    }

    /// <summary>The text of a name in another encoding than UTF-8, otherwise null.</summary>
    internal static RString Of(string name) => Encoded(name) is var (bytes, encoding) ? new RString(bytes) { Enc = encoding, Frozen = true } : null;

    /// <summary>
    /// The bytes of a text with a name in another encoding than UTF-8, otherwise null. A message about the name is in that encoding, too, unless it has
    /// other characters that are not ASCII. Then it is in UTF-8.
    /// </summary>
    internal static (byte[] Bytes, REnc Encoding)? Encoded(string text)
    {
        if (!text.AsSpan().ContainsAnyInRange(Low, '\uDFFF') || !HasForeign(text))
            return null;
        var bytes = new List<byte>(text.Length);
        REnc encoding = null;
        for (int i = 0; i < text.Length; i++)
            if (IsForeign(text, i) && Numbers.Encoding[text[i] - Low] is var e && (encoding ?? e) == e)
            {
                encoding = e;
                bytes.Add((byte)(text[++i] - High));
            }
            else if (text[i] < 0x80)
                bytes.Add((byte)text[i]);
            else
                return (System.Text.Encoding.UTF8.GetBytes(Mixed(text)), REnc.Utf8);
        return ([.. bytes], encoding);
    }

    const char Mark = '\uFDD0'; // not a character

    /// <summary>For what a DLL stores in UTF-8, where surrogates are lost: the same with Mark and two letters for each such byte.</summary>
    public static string Stored(string text)
    {
        if (!text.AsSpan().ContainsAnyInRange(Low, '\uDFFF') || !HasForeign(text))
            return text;
        var s = new System.Text.StringBuilder(text.Length * 2);
        for (int i = 0; i < text.Length; i++)
            if (IsForeign(text, i))
                s.Append(Mark).Append((char)(0x100 + text[i] - Low)).Append((char)(0x100 + text[++i] - High));
            else
                s.Append(text[i]);
        return s.ToString();
    }

    internal static string Restored(string stored)
    {
        if (!stored.Contains(Mark))
            return stored;
        var s = new System.Text.StringBuilder(stored.Length);
        for (int i = 0; i < stored.Length; i++)
            if (stored[i] == Mark && i + 2 < stored.Length)
                s.Append((char)(Low + stored[++i] - 0x100)).Append((char)(High + stored[++i] - 0x100));
            else
                s.Append(stored[i]);
        return s.ToString();
    }

    static bool IsForeign(string text, int i) =>
        text[i] >= Low && text[i] < Low + Encodings.Length && i + 1 < text.Length && text[i + 1] is >= High and <= (char)(High + 255);

    static bool HasForeign(string text)
    {
        for (int i = 0; i < text.Length; i++)
            if (IsForeign(text, i))
                return true;
            else if (char.IsHighSurrogate(text[i]))
                i++;
        return false;
    }

    /// <summary>As Unicode, for places that need .NET's text.</summary>
    public static string Shown(string text) =>
        text.AsSpan().ContainsAnyInRange(Low, '\uDFFF') && HasForeign(text) ? Mixed(text) : text;

    static string Mixed(string text)
    {
        var shown = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; )
            if (IsForeign(text, i))
            {
                int end = i + 2;
                while (end < text.Length && text[end] == text[i] && IsForeign(text, end))
                    end += 2;
                shown.Append(Of(text[i..end]).ToString());
                i = end;
            }
            else
            {
                int n = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
                shown.Append(text, i, n);
                i += n;
            }
        return shown.ToString();
    }
}
