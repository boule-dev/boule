using System.Buffers;
using System.Text;

namespace Boule.Runtime;

/// <summary>A Ruby encoding: how to split bytes into characters, and how to get to Unicode and back.</summary>
public sealed class REnc : RObject
{
    public enum Shape8
    {
        Single,
        Utf8,
        Utf16,
        Utf32,
        EucJp,
        ShiftJis,
        Double, // two-byte sets with lead bytes 0x81-0xFE
    }

    public readonly string Name;
    public readonly string[] Aliases;
    public readonly Shape8 Kind;
    public readonly bool BigEndian,
        Dummy,
        AsciiCompatible,
        Unicode;
    readonly string netName;
    System.Text.Encoding net;

    REnc(string name, Shape8 kind, string netName, bool big, bool dummy, params string[] aliases)
        : base(RT.CEncoding)
    {
        Name = name;
        Kind = kind;
        Aliases = aliases;
        BigEndian = big;
        Dummy = dummy;
        this.netName = netName;
        AsciiCompatible = !dummy && kind is not (Shape8.Utf16 or Shape8.Utf32);
        Unicode = kind is Shape8.Utf8 or Shape8.Utf16 or Shape8.Utf32;
    }

    public static readonly List<REnc> All = new();
    static readonly Dictionary<string, REnc> byName = new(StringComparer.OrdinalIgnoreCase);
    public static REnc Utf8,
        Binary,
        Ascii;

    static REnc Add(
        string name,
        Shape8 kind = Shape8.Single,
        string net = null,
        bool big = false,
        bool dummy = false,
        params string[] aliases
    )
    {
        var e = new REnc(name, kind, net ?? name, big, dummy, aliases);
        All.Add(e);
        byName[name] = e;
        foreach (var a in aliases)
            byName[a] = e;
        return e;
    }

    /// <summary>Creates the encoding objects. CEncoding must exist.</summary>
    public static void Boot()
    {
        Binary = Add("ASCII-8BIT", aliases: ["BINARY"]);
        Utf8 = Add("UTF-8", Shape8.Utf8, aliases: ["CP65001"]);
        Ascii = Add("US-ASCII", net: "us-ascii", aliases: ["ASCII", "ANSI_X3.4-1968", "646"]);
        Add("Big5", Shape8.Double, "big5", aliases: ["CP950"]);
        Add("GBK", Shape8.Double, "gb2312", aliases: ["CP936"]);
        Add("GB2312", Shape8.Double, "gb2312", aliases: ["EUC-CN", "eucCN"]);
        Add("GB18030", Shape8.Double, "gb18030");
        Add("EUC-KR", Shape8.Double, "euc-kr", aliases: ["eucKR"]);
        Add("CP949", Shape8.Double, "ks_c_5601-1987");
        Add("EUC-TW", Shape8.Double, "x-euc-tw", aliases: ["eucTW"]);
        Add("EUC-JP", Shape8.EucJp, "euc-jp", aliases: ["eucJP"]);
        Add("Emacs-Mule", Shape8.Single, "none");
        Add("stateless-ISO-2022-JP", Shape8.Single);
        Add("Shift_JIS", Shape8.ShiftJis, "shift_jis");
        Add(
            "Windows-31J",
            Shape8.ShiftJis,
            "shift_jis",
            aliases: ["CP932", "csWindows31J", "SJIS", "PCK"]
        );
        for (int i = 1; i <= 16; i++)
            if (i != 12)
                Add("ISO-8859-" + i, net: "iso-8859-" + i, aliases: ["ISO8859-" + i]);
        foreach (var n in new[] { 1250, 1251, 1252, 1253, 1254, 1255, 1256, 1257, 1258 })
            Add("Windows-" + n, net: "windows-" + n, aliases: ["CP" + n]);
        foreach (
            var n in new[]
            {
                437,
                720,
                737,
                775,
                850,
                852,
                855,
                857,
                860,
                861,
                862,
                863,
                864,
                865,
                866,
                869,
            }
        )
            Add(
                (n is 850 or 852 or 855 ? "CP" : "IBM") + n,
                net: "cp" + n,
                aliases: [(n is 850 or 852 or 855 ? "IBM" : "CP") + n]
            );
        Add("Windows-874", net: "windows-874", aliases: ["CP874"]);
        Add("TIS-620", net: "windows-874");
        Add("KOI8-R", net: "koi8-r", aliases: ["CP878"]);
        Add("KOI8-U", net: "koi8-u");
        Add("macRoman", net: "macintosh");
        Add("UTF-16LE", Shape8.Utf16, "utf-16");
        Add("UTF-16BE", Shape8.Utf16, "utf-16BE", big: true, aliases: ["UCS-2BE"]);
        Add("UTF-32LE", Shape8.Utf32, "utf-32", aliases: ["UCS-4LE"]);
        Add("UTF-32BE", Shape8.Utf32, "utf-32BE", big: true, aliases: ["UCS-4BE"]);
        Add("UTF-16", Shape8.Single, "utf-16BE", dummy: true);
        Add("UTF-32", Shape8.Single, "utf-32BE", dummy: true);
        Add("UTF-7", Shape8.Single, "utf-7", dummy: true, aliases: ["CP65000"]);
        Add("ISO-2022-JP", Shape8.Single, "iso-2022-jp", dummy: true, aliases: ["ISO2022-JP"]);
        Add("UTF8-MAC", Shape8.Utf8, "utf-8", aliases: ["UTF-8-MAC", "UTF-8-HFS"]);
        foreach (var e in All)
        {
            foreach (var n in e.Aliases.Prepend(e.Name))
            {
                var c = n.Replace('-', '_').Replace('.', '_');
                if (!char.IsLetter(c[0]))
                    continue;
                RT.CEncoding.K[char.ToUpperInvariant(c[0]) + c[1..]] = e;
                RT.CEncoding.K[c.ToUpperInvariant()] = e;
            }
        }
    }

    public static REnc Find(string name) =>
        name.ToLowerInvariant() switch
        {
            "locale" or "external" or "filesystem" => Utf8,
            "internal" => RT.Send(RT.CEncoding, "default_internal").O as REnc ?? Binary,
            _ => byName.GetValueOrDefault(name),
        };

    public string Label => this == Binary ? "BINARY (ASCII-8BIT)" : Name;

    /// <summary>The .NET encoding with exception fallbacks, or null when .NET has none.</summary>
    public System.Text.Encoding Net
    {
        get
        {
            if (net != null)
                return net;
            var ef = EncoderFallback.ExceptionFallback;
            var df = DecoderFallback.ExceptionFallback;
            try
            {
                net = Kind switch
                {
                    Shape8.Utf8 => new UTF8Encoding(false, true),
                    Shape8.Utf16 => new UnicodeEncoding(BigEndian, false, true),
                    Shape8.Utf32 => new UTF32Encoding(BigEndian, false, true),
                    _ when netName.StartsWith("cp") && int.TryParse(netName[2..], out int page) =>
                        CodePagesEncodingProvider.Instance.GetEncoding(page, ef, df),
                    _ => CodePagesEncodingProvider.Instance.GetEncoding(netName, ef, df)
                        ?? System.Text.Encoding.GetEncoding(netName, ef, df),
                };
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
                return null;
            }
            return net;
        }
    }

    /// <summary>Length of the character at i. Never 0 and never past end; ok is false for a broken one.</summary>
    public int Len(byte[] b, int i, int end, out bool ok)
    {
        ok = true;
        byte c = b[i];
        switch (Kind)
        {
            case Shape8.Utf8:
                if (c < 0x80)
                    return 1;
                var st = Rune.DecodeFromUtf8(b.AsSpan(i, end - i), out _, out int n);
                if (st == OperationStatus.Done)
                    return n;
                ok = false;
                return 1;
            case Shape8.Utf16:
                if (end - i < 2)
                {
                    ok = false;
                    return end - i;
                }
                byte hi = b[BigEndian ? i : i + 1];
                if (hi is < 0xD8 or > 0xDF)
                    return 2;
                if (
                    hi < 0xDC
                    && end - i >= 4
                    && b[BigEndian ? i + 2 : i + 3] is >= 0xDC and <= 0xDF
                )
                    return 4;
                ok = false;
                return hi < 0xDC && end - i < 4 ? end - i : 2;
            case Shape8.Utf32:
                if (end - i < 4)
                {
                    ok = false;
                    return end - i;
                }
                ok = Rune.IsValid(Raw(b, i, 4));
                return 4;
            case Shape8.EucJp:
                if (c < 0x80)
                    return 1;
                int want =
                    c == 0x8F ? 3
                    : c == 0x8E || c is >= 0xA1 and <= 0xFE ? 2
                    : 0;
                return Multi(b, i, end, want, x => x is >= 0xA1 and <= 0xFE, out ok);
            case Shape8.ShiftJis:
                if (c < 0x80 || c is >= 0xA1 and <= 0xDF)
                    return 1;
                return Multi(
                    b,
                    i,
                    end,
                    c is >= 0x81 and <= 0xFC && c != 0xA0 ? 2 : 0,
                    x => x is >= 0x40 and <= 0xFC and not 0x7F,
                    out ok
                );
            case Shape8.Double:
                return c < 0x80
                    ? 1
                    : Multi(b, i, end, c is >= 0x81 and <= 0xFE ? 2 : 0, x => x >= 0x40, out ok);
            default:
                ok = this != Ascii || c < 0x80;
                return 1;
        }
    }

    static int Multi(byte[] b, int i, int end, int want, Func<byte, bool> trail, out bool ok)
    {
        ok = false;
        if (want == 0)
            return 1;
        for (int k = 1; k < want; k++)
        {
            if (i + k >= end || !trail(b[i + k]))
                return 1;
        }
        ok = true;
        return want;
    }

    int Raw(byte[] b, int i, int n)
    {
        int v = 0;
        for (int k = 0; k < n; k++)
            v =
                v << 8
                | b[
                    BigEndian || Kind is not (Shape8.Utf16 or Shape8.Utf32) ? i + k : i + n - 1 - k
                ];
        return v;
    }

    /// <summary>The number String#ord returns: a Unicode code point, or the character's bytes read as one integer.</summary>
    public int Code(byte[] b, int i, int n)
    {
        switch (Kind)
        {
            case Shape8.Utf8:
                Rune.DecodeFromUtf8(b.AsSpan(i, n), out var r, out _);
                return r.Value;
            case Shape8.Utf16 when n == 4:
                int hi = b[BigEndian ? i : i + 1] << 8 | b[BigEndian ? i + 1 : i],
                    lo = b[BigEndian ? i + 2 : i + 3] << 8 | b[BigEndian ? i + 3 : i + 2];
                return 0x10000 + ((hi - 0xD800) << 10) + (lo - 0xDC00);
            default:
                return Raw(b, i, n);
        }
    }

    /// <summary>The bytes of a character code, or null when this encoding has no such character.</summary>
    public byte[] Encode(long code)
    {
        if (code < 0 || code > uint.MaxValue)
            return null;
        switch (Kind)
        {
            case Shape8.Utf8:
            case Shape8.Utf16:
            case Shape8.Utf32:
                return code <= 0x10FFFF && Rune.IsValid((int)code)
                    ? Net.GetBytes(new Rune((int)code).ToString())
                    : null;
            default:
                if (code < 0x100)
                    return
                        Kind != Shape8.Single
                            && code >= 0x80
                            && !(Kind == Shape8.ShiftJis && code is >= 0xA1 and <= 0xDF)
                        || this == Ascii && code >= 0x80
                        ? null
                        : [(byte)code];
                if (Kind == Shape8.Single)
                    return null;
                var l = new List<byte>();
                for (int s = 24; s >= 0; s -= 8)
                    if (code >> s != 0)
                        l.Add((byte)(code >> s));
                var a = l.ToArray();
                return Len(a, 0, a.Length, out bool ok) == a.Length && ok ? a : null;
        }
    }

    /// <summary>The encoding two strings can be combined in, or null.</summary>
    public static REnc Compatible(RString a, RString b)
    {
        if (a.Enc == b.Enc)
            return a.Enc;
        if (b.L == 0)
            return a.Enc;
        if (a.L == 0)
            return a.Enc.AsciiCompatible && b.Ascii ? a.Enc : b.Enc;
        if (!a.Enc.AsciiCompatible || !b.Enc.AsciiCompatible)
            return null;
        return b.Ascii ? a.Enc
            : a.Ascii ? b.Enc
            : null;
    }

    public static REnc Need(RString a, RString b) =>
        Compatible(a, b)
        ?? throw RT.Err(
            RT.EncErr("CompatibilityError"),
            $"incompatible character encodings: {a.Enc.Label} and {b.Enc.Label}"
        );
}

public static partial class RT
{
    public static RClass CEncoding;

    public static RClass EncErr(string name) => (RClass)CEncoding.K[name].O;

    static void BootEncoding()
    {
        CEncoding = Cl("Encoding", CObject);
        var ee = CObject.K["EncodingError"].O as RClass;
        foreach (
            var n in new[]
            {
                "CompatibilityError",
                "UndefinedConversionError",
                "InvalidByteSequenceError",
                "ConverterNotFoundError",
            }
        )
            CEncoding.K[n] = new RClass("Encoding::" + n, ee);
        REnc.Boot();
        // string literals made before this point have no encoding yet
        RString.DefaultEnc = REnc.Utf8;
        REnc E(Value v) => (REnc)v.O;
        D0(CEncoding, "name", s => AsciiStr(E(s).Name));
        D0(CEncoding, "to_s", s => AsciiStr(E(s).Name));
        D0(CEncoding, "inspect", s =>
            V($"#<Encoding:{E(s).Label}{(E(s).Dummy ? " (dummy)" : "")}>")
        );
        D0(CEncoding, "names", s => new RArray(
            E(s)
                .Aliases.Prepend(E(s).Name)
                .Concat(E(s) == REnc.Utf8 ? ["locale", "external", "filesystem"] : [])
                .Select(n => (Value)AsciiStr(n))
                .ToArray()
        ));
        D0(CEncoding, "dummy?", s => E(s).Dummy);
        D0(CEncoding, "ascii_compatible?", s => E(s).AsciiCompatible);
        var c = Sing(CEncoding);
        D0(c, "list", s => new RArray(REnc.All.Select(e => (Value)e).ToArray()));
        D0(c, "name_list", s => new RArray(
            REnc.All.SelectMany(e => e.Aliases.Prepend(e.Name))
                .Select(n => (Value)AsciiStr(n))
                .ToArray()
        ));
        D0(c, "aliases", s =>
        {
            var h = new RHash();
            foreach (var e in REnc.All)
            foreach (var a in e.Aliases)
                h.Set(AsciiStr(a), AsciiStr(e.Name));
            h.Set(AsciiStr("locale"), AsciiStr("UTF-8"));
            h.Set(AsciiStr("external"), AsciiStr("UTF-8"));
            return h;
        });
        D1(c, "find", (s, a) => ToEnc(a));
        DA(c, "compatible?", 2, 2, (s, b, a) => CompatibleEnc(a[0], a[1]) is { } e ? e : Nil);
        Value external = REnc.Utf8,
            inner = Nil;
        D0(c, "default_external", s => external);
        D1(c, "default_external=", (s, a) =>
            a.IsNil
                ? throw Err(CArgumentError, "default external can not be nil")
                : external = ToEnc(a)
        );
        D0(c, "default_internal", s => inner);
        D1(c, "default_internal=", (s, a) => inner = a.IsNil ? a : ToEnc(a));
    }

    static REnc CompatibleEnc(Value a, Value b)
    {
        static RString S(Value v) => v.O as RString ?? (v.O is RSymbol y ? SymStr(y) : null);
        if (S(a) is { } x && S(b) is { } y)
            return REnc.Compatible(x, y);
        REnc E(Value v) => v.O as REnc ?? S(v)?.Enc ?? (v.O as RRegexp)?.Enc;
        REnc p = E(a),
            q = E(b);
        if (p == null || q == null)
            return null;
        if (p == q)
            return p;
        if (!p.AsciiCompatible || !q.AsciiCompatible)
            return null;
        if (S(b) is { Ascii: true })
            return p;
        if (S(a) is { Ascii: true })
            return q;
        return q == REnc.Ascii ? p
            : p == REnc.Ascii ? q
            : null;
    }

    public static REnc ToEnc(Value v)
    {
        if (v.O is REnc e)
            return e;
        var n = ToStr(v).ToString();
        return REnc.Find(n) ?? throw Err(CArgumentError, "unknown encoding name - " + n);
    }

    public static RString AsciiStr(string s) => new(s) { Enc = REnc.Ascii };

    /// <summary>A symbol's text as a string: US-ASCII when it can be.</summary>
    public static RString SymStr(RSymbol y)
    {
        var s = new RString(y.Name);
        if (s.Ascii)
            s.Enc = REnc.Ascii;
        return s;
    }

    /// <summary>Transcodes; handles invalid:, undef:, replace:, fallback:, xml: and newline options.</summary>
    public static RString Transcode(RString s, REnc from, REnc to, RHash opt)
    {
        Value O(string k) => opt != null && opt.Try(RSymbol.Get(k), out var v) ? v : Nil;
        bool badReplace = O("invalid").O == RSymbol.Get("replace"),
            undefReplace = O("undef").O == RSymbol.Get("replace");
        var xml = O("xml");
        if (!xml.IsNil && xml.O is not RSymbol { Name: "text" or "attr" })
            throw Err(CArgumentError, $"unexpected value for xml option: {Inspect(xml)}");
        if (from == REnc.Binary && s.Ascii)
            from = REnc.Ascii;
        var fallback = undefReplace && !O("replace").IsNil ? Nil : O("fallback");
        var replacement = O("replace").IsNil ? null : ToStr(O("replace"));
        if (
            from.Net == null
            || to.Net == null
            || from.Dummy && from.Name is "UTF-7"
            || to.Dummy && to.Name is "UTF-7"
        )
            throw Err(
                EncErr("ConverterNotFoundError"),
                $"code converter not found ({from.Name} to {to.Name})"
            );
        var o = new MemoryStream();
        void Put(string t) => o.Write(to.Net.GetBytes(t));
        void Replace()
        {
            if (replacement != null)
                o.Write(
                    replacement.Enc == to || replacement.Ascii && to.AsciiCompatible
                        ? replacement.Sp
                        : Transcode(replacement, replacement.Enc, to, null).Sp
                );
            else
                Put(to.Unicode ? "\uFFFD" : "?");
        }
        if (to.Name is "UTF-16" or "UTF-32")
            Put("\uFEFF");
        if (from.Dummy)
        {
            Put(from.Net.GetString(s.Sp));
            return new RString(o.ToArray()) { Enc = to };
        }
        if (xml.O == RSymbol.Get("attr"))
            Put("\"");
        for (int i = 0; i < s.L; )
        {
            int n = from.Len(s.B, i, s.L, out bool ok);
            string u = null;
            bool undefined = false;
            if (ok)
                try
                {
                    u =
                        from == REnc.Binary && s.B[i] >= 0x80
                            ? null
                            : from.Net.GetString(s.B, i, n);
                    undefined = u == null;
                }
                catch (DecoderFallbackException)
                {
                    undefined = true;
                }
            if (!ok)
            {
                if (from.Kind == REnc.Shape8.Utf8 && n == 1)
                    n = BadPrefix(s, i);
                if (!badReplace)
                    throw InvalidBytes(s, i, n, from, to);
                Replace();
                i += n;
                continue;
            }
            if (
                u != null
                && !xml.IsNil
                && u is "&" or "<" or ">" or "\""
                && (u != "\"" || xml.O == RSymbol.Get("attr"))
            )
            {
                Put(
                    u switch
                    {
                        "&" => "&amp;",
                        "<" => "&lt;",
                        ">" => "&gt;",
                        _ => "&quot;",
                    }
                );
                i += n;
                continue;
            }
            if (!undefined)
                try
                {
                    Put(u);
                    i += n;
                    continue;
                }
                catch (EncoderFallbackException) { }
            var ch = s.Sub(i, i + n);
            if (!fallback.IsNil)
            {
                var by = fallback.O is Proc ? "call" : "[]";
                if (!Responds(fallback, by))
                    throw Undefined(ch, u, from, to);
                var r = Send(fallback, by, ch);
                if (r.IsNil)
                    throw Undefined(ch, u, from, to);
                var rs = ToStr(r);
                try
                {
                    o.Write(rs.Enc == to || rs.Ascii ? rs.Sp : Transcode(rs, rs.Enc, to, null).Sp);
                }
                catch (RubyError e) when (e.Exc.Class == EncErr("UndefinedConversionError"))
                {
                    throw Err(CArgumentError, "too big fallback string");
                }
            }
            else if (!xml.IsNil && u != null)
                Put($"&#x{Rune.GetRuneAt(u, 0).Value:X};");
            else if (undefReplace)
                Replace();
            else
                throw Undefined(ch, u, from, to);
            i += n;
        }
        if (xml.O == RSymbol.Get("attr"))
            Put("\"");
        var res = new RString(o.ToArray()) { Enc = to };
        var nl = O("newline");
        if (Truthy(O("universal_newline")) || nl.O == RSymbol.Get("universal"))
            res.Set(
                Encoding.Latin1.GetBytes(
                    Encoding.Latin1.GetString(res.Sp).Replace("\r\n", "\n").Replace('\r', '\n')
                )
            );
        else if (Truthy(O("crlf_newline")) || nl.O == RSymbol.Get("crlf"))
            res.Set(
                Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(res.Sp).Replace("\n", "\r\n"))
            );
        else if (Truthy(O("cr_newline")) || nl.O == RSymbol.Get("cr"))
            res.Set(
                Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(res.Sp).Replace('\n', '\r'))
            );
        return res;
    }

    // how many bytes of a broken UTF-8 sequence belong together ("\xE3\x81" + "a" is one error, not two)
    static int BadPrefix(RString s, int i)
    {
        Rune.DecodeFromUtf8(s.B.AsSpan(i, s.L - i), out _, out int n);
        return Math.Max(1, n);
    }

    static string Hex(ReadOnlySpan<byte> b)
    {
        var t = new StringBuilder("\"");
        foreach (var x in b)
            t.Append("\\x").Append(x.ToString("X2"));
        return t.Append('"').ToString();
    }

    static RubyError InvalidBytes(RString s, int i, int n, REnc from, REnc to)
    {
        var bad = Hex(s.B.AsSpan(i, n));
        var after = i + n < s.L ? $" followed by {Hex(s.B.AsSpan(i + n, 1))}" : "";
        if (after != "" && s.B[i + n] is >= 0x20 and < 0x7F)
            after = $" followed by \"{(char)s.B[i + n]}\"";
        var needMore =
            i + n >= s.L && from.Kind == REnc.Shape8.Utf8 && s.B[i] >= 0xC2 && s.B[i] <= 0xF4;
        var e = Err(
            EncErr("InvalidByteSequenceError"),
            needMore ? $"incomplete {bad} on {from.Name}" : $"{bad}{after} on {from.Name}"
        );
        IvPut(e.Exc, "@source_encoding_name", AsciiStr(from.Name));
        IvPut(e.Exc, "@destination_encoding_name", AsciiStr(to.Name));
        IvPut(e.Exc, "@error_bytes", s.Sub(i, i + n));
        return e;
    }

    static RubyError Undefined(RString ch, string u, REnc from, REnc to)
    {
        var what = u != null && from.Unicode ? $"U+{Rune.GetRuneAt(u, 0).Value:X4}" : Hex(ch.Sp);
        var path =
            from == REnc.Binary
            || from.Unicode && from != REnc.Utf8
            || from == REnc.Utf8
            || to == REnc.Utf8
                ? $"from {from.Name} to {to.Name}"
                : $"to UTF-8 in conversion from {from.Name} to UTF-8 to {to.Name}";
        if (from != REnc.Utf8 && u != null && from.Unicode)
            path = $"from UTF-8 to {to.Name}";
        var e = Err(EncErr("UndefinedConversionError"), $"{what} {path}");
        IvPut(e.Exc, "@error_char", ch);
        IvPut(e.Exc, "@source_encoding_name", AsciiStr(from.Name));
        IvPut(e.Exc, "@destination_encoding_name", AsciiStr(to.Name));
        return e;
    }
}
