namespace Boule.Runtime;

/// <summary>
/// The functions that CRuby's transcoders have in C, for what a table cannot do, and what they remember between characters. They go by
/// the names of CRuby's enc/trans.
/// </summary>
sealed class TranscoderState(Transcoder transcoder, byte[] bytes, uint[] words)
{
    const uint Same = 0x01,
        Two = 0x03,
        Three = 0x05,
        Invalid = 0x07,
        Nothing = 0x0A,
        Made = 0x0F;

    // what an ISO-2022-JP text has switched to
    const byte Ascii = 0,
        Jis1978 = 1,
        Jis1983 = 2,
        Katakana = 3;
    const byte Leading1978 = 0x90, // in stateless-ISO-2022-JP
        Leading1983 = 0x92;

    const byte BigEndian = 1,
        LittleEndian = 2;

    byte mode, // one of the above, or whether there was a \r or a quote
        earlier, // the mode before a katakana that waits
        waiting; // a katakana that a sound mark may follow

    /// <summary>For UTF8-MAC: characters that the next one may combine with.</summary>
    readonly List<byte> held = [];

    uint Constant(string name) => transcoder.File.Constants[name];

    /// <summary>What to do with the bytes that were read, as an entry of a table.</summary>
    public uint Choose(ReadOnlySpan<byte> s)
    {
        switch (transcoder.Choose)
        {
            case "fun_si_iso2022jp_decoder":
            case "fun_si_iso2022jp_kddi_decoder":
                return mode == Ascii ? Same
                    : s[0] is < 0x21 or > 0x7E ? Invalid
                    : Constant(transcoder.Choose == "fun_si_iso2022jp_decoder" ? "iso2022jp_decoder_jisx0208_rest" : "iso2022jp_kddi_decoder_jisx0208_rest");
            case "fun_si_cp50221_decoder":
                return mode switch
                {
                    Ascii => s[0] is >= 0xA1 and <= 0xDF ? Made : Same,
                    Katakana => (s[0] & 0x7F) is >= 0x21 and <= 0x5F ? Made : Invalid,
                    Jis1978 => s[0] is >= 0x21 and <= 0x28 or >= 0x30 and <= 0x74 ? Constant("iso2022jp_decoder_jisx0208_rest") : Invalid,
                    _ => s[0] is >= 0x21 and <= 0x28 or 0x2D or >= 0x30 and <= 0x74 or >= 0x79 and <= 0x7C
                        ? Constant("iso2022jp_decoder_jisx0208_rest")
                        : Invalid,
                };
            case "fun_si_from_utf_16":
                switch (mode)
                {
                    case BigEndian:
                        return s[0] is < 0xD8 or > 0xDF ? Made
                            : s[0] <= 0xDB ? Constant("from_UTF_16BE_D8toDB_00toFF")
                            : Invalid;
                    case LittleEndian:
                        return s[1] is < 0xD8 or > 0xDF ? Made
                            : s[1] <= 0xDB ? Constant("from_UTF_16LE_00toFF_D8toDB")
                            : Invalid;
                }
                if (s is [0xFE, 0xFF, ..])
                    mode = BigEndian;
                else if (s is [0xFF, 0xFE, ..])
                    mode = LittleEndian;
                else
                    return Invalid;
                return Nothing;
            case "fun_si_from_utf_32":
                switch (mode)
                {
                    case BigEndian:
                        return IsScalar(s[0], s[1], s[2]) ? Made : Invalid;
                    case LittleEndian:
                        return IsScalar(s[3], s[2], s[1]) ? Made : Invalid;
                }
                if (s is [0, 0, 0xFE, 0xFF, ..])
                    mode = BigEndian;
                else if (s is [0xFF, 0xFE, 0, 0, ..])
                    mode = LittleEndian;
                else
                    return Invalid;
                return Nothing;
            default:
                throw new NotSupportedException(transcoder.Choose);
        }
    }

    static bool IsScalar(byte highest, byte high, byte low) => highest == 0 && (high is > 0 and <= 0x10 || high == 0 && low is < 0xD8 or > 0xDF);

    /// <summary>Puts what stands for a character into o, and returns the number of bytes.</summary>
    /// <param name="info">The table entry, which has a number for some functions.</param>
    public int Output(ReadOnlySpan<byte> s, uint info, byte[] o)
    {
        switch ((info & 0x1F) == Made ? transcoder.Output : transcoder.OutputWithInfo)
        {
            case "fun_so_from_utf_16be":
                return FromUtf16(s[0], s[1], s, 2, 3, o);
            case "fun_so_from_utf_16le":
                return FromUtf16(s[1], s[0], s, 3, 2, o);
            case "fun_so_from_utf_16":
                return mode == BigEndian ? FromUtf16(s[0], s[1], s, 2, 3, o) : FromUtf16(s[1], s[0], s, 3, 2, o);
            case "fun_so_to_utf_16be":
                return ToUtf16(CodePoint(s), true, o);
            case "fun_so_to_utf_16le":
                return ToUtf16(CodePoint(s), false, o);
            case "fun_so_to_utf_16":
                if (mode != 0)
                    return ToUtf16(CodePoint(s), true, o);
                mode = 1;
                (o[0], o[1]) = (0xFE, 0xFF);
                return 2 + ToUtf16(CodePoint(s), true, o.AsSpan(2));
            case "fun_so_from_utf_32be":
                return ToUtf8((uint)(s[1] << 16 | s[2] << 8 | s[3]), o);
            case "fun_so_from_utf_32le":
                return ToUtf8((uint)(s[2] << 16 | s[1] << 8 | s[0]), o);
            case "fun_so_from_utf_32":
                return ToUtf8((uint)(mode == BigEndian ? s[1] << 16 | s[2] << 8 | s[3] : s[2] << 16 | s[1] << 8 | s[0]), o);
            case "fun_so_to_utf_32be":
                return ToUtf32(CodePoint(s), true, o);
            case "fun_so_to_utf_32le":
                return ToUtf32(CodePoint(s), false, o);
            case "fun_so_to_utf_32":
                if (mode != 0)
                    return ToUtf32(CodePoint(s), true, o);
                mode = 1;
                (o[0], o[1], o[2], o[3]) = (0, 0, 0xFE, 0xFF);
                return 4 + ToUtf32(CodePoint(s), true, o.AsSpan(4));

            case "fun_so_from_cesu_8":
                return ToUtf8((uint)(((s[1] & 0x0F) << 16 | (s[2] & 0x3F) << 10 | (s[4] & 0x0F) << 6 | s[5] & 0x3F) + 0x10000), o);
            case "fun_so_to_cesu_8":
            {
                uint c = CodePoint(s);
                int n = ToUtf8((c >> 10) + 0xD7C0, o);
                return n + ToUtf8((c & 0x3FF) + 0xDC00, o.AsSpan(n));
            }

            case "fun_so_from_gb18030":
                return ToUtf8((uint)((((s[0] - 0x90) * 10 + s[1] - 0x30) * 126 + s[2] - 0x81) * 10 + s[3] - 0x30 + 0x10000), o);
            case "fun_so_to_gb18030":
                return ToGb18030(CodePoint(s) - 0x10000, 0x90, o);
            case "fun_sio_from_gb18030":
            {
                uint difference = info >> 8;
                return ToUtf8(
                    (difference & 0x20000) != 0
                        ? (uint)(((s[0] * 10 + s[1]) * 126 + s[2]) * 10 + s[3]) - difference - 0x170000
                        : (uint)(s[0] * 256 + s[1] + 24055) - difference,
                    o
                );
            }
            case "fun_sio_to_gb18030":
            {
                uint difference = info >> 8,
                    c = CodePoint(s) + difference;
                if ((difference & 0x20000) != 0)
                    // the number that the four bytes give, counted from 81 30 81 30
                    return ToGb18030(c + 0x170000 - (((0x81 * 10 + 0x30) * 126 + 0x81) * 10 + 0x30), 0x81, o);
                c -= 24055;
                (o[0], o[1]) = ((byte)(c >> 8), (byte)c);
                return 2;
            }

            case "fun_so_eucjp2sjis":
            {
                if (s[0] == 0x8E)
                {
                    o[0] = s[1];
                    return 1;
                }
                int odd = s[0] & 1,
                    low = s[1] - odd * 94 - 3;
                o[0] = (byte)((s[0] + odd >> 1) + (s[0] < 0xDF ? 0x30 : 0x70));
                o[1] = (byte)(low >= 0x7F ? low + 1 : low);
                return 2;
            }
            case "fun_so_sjis2eucjp":
            {
                if (s.Length == 1)
                {
                    (o[0], o[1]) = (0x8E, s[0]);
                    return 2;
                }
                int high = (s[0] >= 0xE0 ? s[0] - 64 : s[0]) * 2 - 0x61,
                    low = s[1] + (s[1] < 0x80 ? 0x61 : 0x60);
                if (low > 0xFE)
                {
                    low -= 94;
                    high++;
                }
                (o[0], o[1]) = ((byte)high, (byte)low);
                return 2;
            }

            case "fun_so_iso2022jp_decoder":
            case "fun_so_iso2022jp_kddi_decoder":
                if (s[0] == 0x1B)
                {
                    if (s[1] != '(')
                        mode = s[^1] == '@' ? Jis1978 : s[^1] == 'B' ? Jis1983 : mode;
                    else if (s[^1] is (byte)'B' or (byte)'J')
                        mode = Ascii;
                    return 0;
                }
                o[0] = mode == Jis1978 ? Leading1978 : Leading1983;
                o[1] = (byte)(s[0] | 0x80);
                o[2] = (byte)(s[1] | 0x80);
                return 3;
            case "fun_so_iso2022jp_encoder":
            case "fun_so_iso2022jp_kddi_encoder":
                return s.Length == 1 ? Switched(Ascii, s, o, 0) : Switched(s[0] == Leading1978 ? Jis1978 : Jis1983, s[1..], o, 0);
            case "fun_so_stateless_iso2022jp_to_eucjp":
                (o[0], o[1]) = (s[1], s[2]);
                return 2;
            case "fun_so_eucjp_to_stateless_iso2022jp":
                (o[0], o[1], o[2]) = (Leading1983, s[0], s[1]);
                return 3;
            case "fun_so_cp50221_decoder":
                switch (s[0])
                {
                    case 0x1B when s[1] == '(':
                        mode = s[^1] is (byte)'B' or (byte)'J' ? Ascii : s[^1] == 'I' ? Katakana : mode;
                        return 0;
                    case 0x1B:
                        mode = s[^1] == '@' ? Jis1978 : s[^1] == 'B' ? Jis1983 : mode;
                        return 0;
                    case 0x0E:
                        mode = Katakana;
                        return 0;
                    case 0x0F:
                        mode = Ascii;
                        return 0;
                }
                if (mode == Katakana || mode == Ascii && s[0] is >= 0xA1 and <= 0xDF)
                    (o[0], o[1]) = (0x8E, (byte)(s[0] | 0x80));
                else
                    (o[0], o[1]) = ((byte)(s[0] | 0x80), (byte)(s[1] | 0x80));
                return 2;
            case "fun_so_cp5022x_encoder":
                return ToCp5022x(s, o, 0);
            case "fun_so_cp50220_encoder":
                return ToCp50220(s, o);

            case "fun_so_from_utf8_mac":
                return FromUtf8Mac(s, o);

            case "fun_so_universal_newline":
            {
                int n = 0;
                bool afterCr = mode != 0;
                mode = 0;
                if (s[0] == '\n')
                {
                    o[0] = (byte)'\n';
                    return 1;
                }
                if (afterCr)
                    o[n++] = (byte)'\n';
                if (s[0] == '\r')
                    mode = 1;
                else
                    o[n++] = s[0];
                return n;
            }
            case "fun_so_escape_xml_attr_quote":
            {
                int n = 0;
                if (mode == 0)
                    o[n++] = (byte)'"';
                mode = 1;
                o[n++] = s[0];
                return n;
            }
            default:
                throw new NotSupportedException(transcoder.Output);
        }
    }

    /// <summary>What comes after the last character.</summary>
    public int Finish(byte[] o)
    {
        int n = 0;
        switch (transcoder.Finish)
        {
            case "universal_newline_finish":
                if (mode != 0)
                    o[n++] = (byte)'\n';
                mode = 0;
                return n;
            case "escape_xml_attr_quote_finish":
                if (mode == 0)
                    o[n++] = (byte)'"';
                o[n++] = (byte)'"';
                mode = 0;
                return n;
            case "finish_iso2022jp_encoder":
            case "finish_iso2022jp_kddi_encoder":
                return SwitchTo(Ascii, o, 0);
            case "finish_cp50220_encoder":
                if (mode == Katakana && waiting != 0)
                {
                    var wide = Wide(waiting);
                    mode = earlier;
                    n = SwitchTo(Jis1983, o, 0);
                    o[n++] = wide[0];
                    o[n++] = wide[1];
                }
                return SwitchTo(Ascii, o, n);
            case "from_utf8_mac_finish":
                return Release(o, 0);
            default:
                throw new NotSupportedException(transcoder.Finish);
        }
    }

    // ---- Unicode

    static uint CodePoint(ReadOnlySpan<byte> s) =>
        (uint)(
            s[0] < 0x80 ? s[0]
            : s[0] < 0xE0 ? (s[0] & 0x1F) << 6 | s[1] & 0x3F
            : s[0] < 0xF0 ? (s[0] & 0x0F) << 12 | (s[1] & 0x3F) << 6 | s[2] & 0x3F
            : (s[0] & 0x07) << 18 | (s[1] & 0x3F) << 12 | (s[2] & 0x3F) << 6 | s[3] & 0x3F
        );

    /// <summary>Also for a surrogate, which CESU-8 needs.</summary>
    static int ToUtf8(uint c, Span<byte> o)
    {
        if (c < 0x80)
        {
            o[0] = (byte)c;
            return 1;
        }
        if (c < 0x800)
        {
            o[0] = (byte)(0xC0 | c >> 6);
            o[1] = (byte)(0x80 | c & 0x3F);
            return 2;
        }
        if (c < 0x10000)
        {
            o[0] = (byte)(0xE0 | c >> 12);
            o[1] = (byte)(0x80 | c >> 6 & 0x3F);
            o[2] = (byte)(0x80 | c & 0x3F);
            return 3;
        }
        o[0] = (byte)(0xF0 | c >> 18);
        o[1] = (byte)(0x80 | c >> 12 & 0x3F);
        o[2] = (byte)(0x80 | c >> 6 & 0x3F);
        o[3] = (byte)(0x80 | c & 0x3F);
        return 4;
    }

    static int FromUtf16(byte high, byte low, ReadOnlySpan<byte> s, int nextHigh, int nextLow, byte[] o)
    {
        uint c = (uint)(high << 8 | low);
        if ((c & 0xF800) == 0xD800)
            c = ((c & 0x3FF) << 10 | (uint)(s[nextHigh] & 0x03) << 8 | s[nextLow]) + 0x10000;
        return ToUtf8(c, o);
    }

    static int ToUtf16(uint c, bool big, Span<byte> o)
    {
        if (c < 0x10000)
        {
            (o[0], o[1]) = big ? ((byte)(c >> 8), (byte)c) : ((byte)c, (byte)(c >> 8));
            return 2;
        }
        ToUtf16((c >> 10) + 0xD7C0, big, o);
        ToUtf16((c & 0x3FF) + 0xDC00, big, o[2..]);
        return 4;
    }

    static int ToUtf32(uint c, bool big, Span<byte> o)
    {
        for (int i = 0; i < 4; i++)
            o[big ? 3 - i : i] = (byte)(c >> 8 * i);
        return 4;
    }

    static int ToGb18030(uint number, int first, byte[] o)
    {
        o[3] = (byte)(0x30 + number % 10);
        number /= 10;
        o[2] = (byte)(0x81 + number % 126);
        number /= 126;
        o[1] = (byte)(0x30 + number % 10);
        o[0] = (byte)(first + number / 10);
        return 4;
    }

    // ---- ISO-2022-JP and its relatives

    int SwitchTo(byte wanted, byte[] o, int n)
    {
        if (mode == wanted)
            return n;
        mode = wanted;
        o[n++] = 0x1B;
        (o[n], o[n + 1]) = wanted switch
        {
            Ascii => ((byte)'(', (byte)'B'),
            Katakana => ((byte)'(', (byte)'I'),
            Jis1978 => ((byte)'$', (byte)'@'),
            _ => ((byte)'$', (byte)'B'),
        };
        return n + 2;
    }

    int Switched(byte wanted, ReadOnlySpan<byte> s, byte[] o, int n)
    {
        n = SwitchTo(wanted, o, n);
        foreach (byte b in s)
            o[n++] = (byte)(b & 0x7F);
        return n;
    }

    int ToCp5022x(ReadOnlySpan<byte> s, byte[] o, int n) =>
        s.Length == 1 ? Switched(Ascii, s, o, n)
        : s[0] == 0x8E ? Switched(Katakana, s.Slice(1, 1), o, n)
        : Switched(Jis1983, s[..2], o, n);

    /// <summary>The full width characters in JIS X 0208 for the katakana A1 to DF of JIS X 0201.</summary>
    static ReadOnlySpan<byte> WideKatakana =>
        "!#!V!W!\"!&%r%!%#%%%'%)%c%e%g%C!<%\"%$%&%(%*%+%-%/%1%3%5%7%9%;%=%?%A%D%F%H%J%K%L%M%N%O%R%U%X%[%^%_%`%a%b%d%f%h%i%j%k%l%m%o%s!+!,"u8;

    static ReadOnlySpan<byte> Wide(byte katakana) => WideKatakana.Slice((katakana - 0xA1) * 2, 2);

    /// <summary>Makes katakana wide. One that a sound mark may follow waits for the next character, to become one with it.</summary>
    int ToCp50220(ReadOnlySpan<byte> s, byte[] o)
    {
        int n = 0;
        bool isKatakana = s.Length == 2 && s[0] == 0x8E;
        if (mode == Katakana && waiting != 0)
        {
            byte before = waiting;
            var wide = Wide(before);
            waiting = 0;
            mode = earlier;
            n = SwitchTo(Jis1983, o, n);
            o[n++] = wide[0];
            int mark = !isKatakana ? 0 : s[1] == 0xDE ? 1 : s[1] == 0xDF && before is >= 0xCA and <= 0xCE ? 2 : 0;
            o[n++] = (byte)(wide[1] + mark);
            if (mark != 0)
                return n;
        }
        if (!isKatakana)
            return ToCp5022x(s, o, n);
        switch (s[1])
        {
            case >= 0xA1 and <= 0xB5 or >= 0xC5 and <= 0xC9 or >= 0xCF and <= 0xDF:
                return Switched(Jis1983, Wide(s[1]), o, n);
            case > 0xDF: // not defined
                waiting = 0;
                return Switched(Katakana, s.Slice(1, 1), o, n);
        }
        waiting = s[1];
        earlier = mode;
        mode = Katakana;
        return n;
    }

    // ---- UTF8-MAC, which has letters and their accents apart

    int Release(byte[] o, int n)
    {
        held.CopyTo(o, n);
        n += held.Count;
        held.Clear();
        return n;
    }

    int FromUtf8Mac(ReadOnlySpan<byte> s, byte[] o)
    {
        int n = 0;
        if (s.Length is 1 or 4)
            n = Release(o, 0);
        if (s.Length == 4)
        {
            s.CopyTo(o.AsSpan(n));
            return n + 4;
        }
        held.AddRange(s);
        if (held.Count < 3 || held.Count == 3 && held[0] >= 0xE0)
            return n; // only one character
        uint info = Constant("from_utf8_mac_nfc2");
        foreach (byte b in held)
        {
            uint range = words[info >> 2],
                infos = words[(info >> 2) + 1];
            info = b < bytes[range] || b > bytes[range + 1] ? Invalid : words[(infos >> 2) + bytes[range + 2 + b - bytes[range]]];
            if ((info & 3) != 0)
                break;
        }
        if ((info & 0x1F) is Two or Three)
        {
            held.Clear();
            for (int i = 1; i <= ((info & 0x1F) == Three ? 3 : 2); i++)
                held.Add((byte)(info >> 8 * i));
            return n;
        }
        int first = 1;
        while (first < held.Count && (held[first] & 0xC0) == 0x80)
            first++;
        held.CopyTo(0, o, n, first);
        held.RemoveRange(0, first);
        return n + first;
    }
}
