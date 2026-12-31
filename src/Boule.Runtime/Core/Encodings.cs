using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>A Ruby encoding: how to split bytes into characters. Transcoder has the tables to get to other encodings.</summary>
public sealed class REnc : RObject
{
    public enum Shape8
    {
        Single,
        Utf8,
        Utf16,
        Utf32,
        Table, // the bytes of a character are described by a table
    }

    public readonly string Name;
    public string[] Aliases { get; private set; }
    public readonly Shape8 Kind;
    public readonly bool BigEndian,
        Dummy,
        AsciiCompatible;

    /// <summary>Whether the numbers of its characters are Unicode code points.</summary>
    public readonly bool Unicode;

    /// <summary>How many bytes a character has at most.</summary>
    public readonly int MaxLength;

    /// <summary>
    /// For Shape8.Table: the states of a small machine, separated by |, with the bytes that each accepts, as ranges in hexadecimal. A
    /// character ends there, or goes on with the state after the colon. They are those of CRuby's enc/*.c.
    /// </summary>
    readonly string states;
    sbyte[] machine;

    const sbyte End = -1,
        Wrong = -2;

    REnc(string name, Shape8 kind, bool big, bool dummy, string[] aliases, string states, int max)
        : base(RT.CEncoding)
    {
        Frozen = true;
        Name = name;
        Kind = kind;
        Aliases = aliases;
        BigEndian = big;
        Dummy = dummy;
        this.states = states;
        MaxLength = max;
        AsciiCompatible = !dummy && kind is not (Shape8.Utf16 or Shape8.Utf32);
        Unicode = kind is Shape8.Utf8 or Shape8.Utf16 or Shape8.Utf32 || states == Cesu8;
    }

    public static readonly List<REnc> All = new();

    /// <summary>Strings store these numbers. They start at 1.</summary>
    internal static readonly REnc[] ByNumber = new REnc[256];
    internal byte Number;

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, REnc> byName = new(StringComparer.OrdinalIgnoreCase);
    public static REnc Utf8,
        Binary,
        Ascii;

    static REnc Add(string name, Shape8 kind = Shape8.Single, bool big = false, bool dummy = false, string states = null, int max = 1, string[] aliases = null)
    {
        if (All.Count == byte.MaxValue)
            throw RT.Err((RClass)RT.CObject.K["EncodingError"].O, "too many encoding (> 256)");
        var e = new REnc(name, kind, big, dummy, aliases ?? [], states, max);
        ByNumber[e.Number = checked((byte)(All.Count + 1))] = e;
        All.Add(e);
        byName[name] = e;
        foreach (var a in e.Aliases)
            byName[a] = e;
        return e;
    }

    const string EucJp = "00-7F A1-FE:1 8E:1 8F:2|A1-FE|A1-FE:1",
        ShiftJis = "00-7F A1-DF 81-9F:1 E0-FC:1|40-7E 80-FC",
        Big5 = "00-7F A1-FE:1|40-7E A1-FE",
        EucKr = "00-7F A1-FE:1|A1-FE",
        EmacsMule = "00-7F 81-8F:1 90-99:2 9A-9B:3 9C:4 9D:5|A0-FF|A0-FF:1|E0-EF:1|F0-F4:2|F5-FE:2",
        Cesu8 = "00-7F C2-DF:1 E0:2 E1-EC:3 ED:4 EE-EF:3|80-BF|A0-BF:1|80-BF:1|80-9F:1 A0-AF:5|80-BF:6|ED:7|B0-BF:1";

    /// <summary>Creates the encoding objects, in the order of CRuby. CEncoding must exist.</summary>
    public static void Boot()
    {
        static void Single(params ReadOnlySpan<string> names)
        {
            foreach (var name in names)
                Add(name);
        }
        static void Same(string prefix, string alias, params ReadOnlySpan<string> numbers)
        {
            foreach (var n in numbers)
                Add(prefix + n, aliases: [alias + n]);
        }
        static void Table(string name, string states, int max, params string[] aliases) =>
            Add(name, Shape8.Table, states: states, max: max, aliases: aliases);
        static void Utf8Like(string name, params string[] aliases) => Add(name, Shape8.Utf8, max: 4, aliases: aliases);

        Binary = Add("ASCII-8BIT", aliases: ["BINARY"]);
        Utf8 = Add("UTF-8", Shape8.Utf8, max: 4, aliases: ["CP65001"]);
        Ascii = Add("US-ASCII", aliases: ["ASCII", "ANSI_X3.4-1968", "646"]);
        Add("UTF-16BE", Shape8.Utf16, big: true, max: 4, aliases: ["UCS-2BE"]);
        Add("UTF-16LE", Shape8.Utf16, max: 4);
        Add("UTF-32BE", Shape8.Utf32, big: true, max: 4, aliases: ["UCS-4BE"]);
        Add("UTF-32LE", Shape8.Utf32, max: 4, aliases: ["UCS-4LE"]);
        Add("UTF-16", dummy: true);
        Add("UTF-32", dummy: true);
        Utf8Like("UTF8-MAC", "UTF-8-MAC", "UTF-8-HFS");
        Table("EUC-JP", EucJp, 3, "eucJP");
        Table("Windows-31J", ShiftJis, 2, "CP932", "csWindows31J", "SJIS", "PCK");
        Table("Big5", Big5, 2);
        Table("Big5-HKSCS", Big5, 2, "Big5-HKSCS:2008");
        Table("Big5-UAO", Big5, 2);
        Table("CESU-8", Cesu8, 6);
        Table("CP949", "00-80 81-FE:1|41-5A 61-7A 81-FE", 2);
        Table("Emacs-Mule", EmacsMule, 4);
        Table("EUC-KR", EucKr, 2, "eucKR");
        Table("EUC-TW", "00-7F A1-FE:1 8E:2|A1-FE|A1-B0:3|A1-FE:1", 4, "eucTW");
        Table("GB18030", "00-7F 81-FE:1|40-7E 80-FE 30-39:2|81-FE:3|30-39", 4);
        Table("GBK", "00-80 81-FE:1|40-7E 80-FE", 2, "CP936");
        Same("ISO-8859-", "ISO8859-", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "13", "14", "15", "16");
        Add("KOI8-R", aliases: ["CP878"]);
        Single("KOI8-U");
        Table("Shift_JIS", ShiftJis, 2);
        Same("Windows-", "CP", "1250", "1251", "1252", "1253", "1254", "1257");
        Same("IBM", "CP", "437", "720", "737", "775");
        Same("CP", "IBM", "850");
        Single("IBM852", "CP852", "IBM855", "CP855");
        Same("IBM", "CP", "857", "860", "861", "862", "863", "864", "865", "866", "869");
        Same("Windows-", "CP", "1258");
        Single("GB1988", "macCentEuro", "macCroatian", "macCyrillic", "macGreek", "macIceland");
        Single("macRoman", "macRomania", "macThai", "macTurkish", "macUkraine");
        Table("CP950", Big5, 2);
        Table("CP951", Big5, 2);
        Add("IBM037", dummy: true, aliases: ["ebcdic-cp-us"]);
        Table("stateless-ISO-2022-JP", EmacsMule, 4);
        Table("eucJP-ms", EucJp, 3, "euc-jp-ms");
        Table("CP51932", EucJp, 3);
        Table("EUC-JIS-2004", EucJp, 3, "EUC-JISX0213");
        Table("GB2312", EucKr, 2, "EUC-CN", "eucCN");
        Table("GB12345", EucKr, 2);
        Add("ISO-2022-JP", dummy: true, aliases: ["ISO2022-JP"]);
        Add("ISO-2022-JP-2", dummy: true, aliases: ["ISO2022-JP2"]);
        Add("CP50220", dummy: true);
        Add("CP50221", dummy: true);
        Same("Windows-", "CP", "1256", "1255");
        Single("TIS-620");
        Same("Windows-", "CP", "874");
        Table("MacJapanese", ShiftJis, 2, "MacJapan");
        Add("UTF-7", dummy: true, aliases: ["CP65000"]);
        Utf8Like("UTF8-DoCoMo");
        Table("SJIS-DoCoMo", ShiftJis, 2);
        Utf8Like("UTF8-KDDI");
        Table("SJIS-KDDI", ShiftJis, 2);
        Add("ISO-2022-JP-KDDI", dummy: true);
        Table("stateless-ISO-2022-JP-KDDI", EmacsMule, 4);
        Utf8Like("UTF8-SoftBank");
        Table("SJIS-SoftBank", ShiftJis, 2);
        foreach (var e in All)
        {
            AddConstants(e.Name, e);
            foreach (var name in e.Aliases)
                AddConstants(name, e);
        }
    }

    /// <summary>Windows-31J becomes Windows_31J and WINDOWS_31J, as set_encoding_const does it.</summary>
    static void AddConstants(string name, REnc e)
    {
        if (char.IsAsciiDigit(name[0]))
            return;
        var valid = name.Replace('-', '_').Replace('.', '_').Replace(':', '_');
        // eucJP becomes EucJP, but euc-jp-ms only EUC_JP_MS
        if (name.AsSpan().ContainsAnyInRange('A', 'Z'))
            RT.CEncoding.K[char.ToUpperInvariant(valid[0]) + valid[1..]] = e;
        RT.CEncoding.K[valid.ToUpperInvariant()] = e;
    }

    public static REnc Find(string name) =>
        byName.TryGetValue(name, out var e) ? e
        : name.Equals("locale", StringComparison.OrdinalIgnoreCase) ? RT.LocaleEncoding
        : name.Equals("filesystem", StringComparison.OrdinalIgnoreCase) && OperatingSystem.IsWindows() ? Utf8
        : name.Equals("external", StringComparison.OrdinalIgnoreCase) || name.Equals("filesystem", StringComparison.OrdinalIgnoreCase)
            ? RT.DefaultExternal
        : name.Equals("internal", StringComparison.OrdinalIgnoreCase) ? RT.DefaultInternal
        : null;

    /// <summary>The encoding with this name, made if there is none: some transcoders lead to what is only a name.</summary>
    internal static REnc Named(string name)
    {
        if (Find(name) is { } known)
            return known;
        lock (All)
            return Find(name) ?? Add(name, dummy: true);
    }

    /// <summary>For C.</summary>
    internal static REnc AddDummy(string name)
    {
        lock (All)
        {
            var e = Add(name, dummy: true);
            AddConstants(name, e);
            return e;
        }
    }

    /// <summary>For C.</summary>
    internal void AddAlias(string name)
    {
        lock (All)
        {
            Aliases = [.. Aliases, name];
            byName[name] = this;
            AddConstants(name, this);
        }
    }

    public string Label => this == Binary ? "BINARY (ASCII-8BIT)" : Name;

    // ---- to UTF-8 and back, for the parts of the runtime that work with Unicode

    /// <summary>A text of this encoding in UTF-8, or null if it cannot be converted.</summary>
    public byte[] ToUtf8(ReadOnlySpan<byte> text) =>
        Kind == Shape8.Utf8 ? System.Text.Unicode.Utf8.IsValid(text) ? text.ToArray() : null
        : AsciiCompatible && System.Text.Ascii.IsValid(text) ? text.ToArray()
        : Converter.ConvertAll(Name, "UTF-8", text);

    /// <summary>A text in UTF-8 in this encoding, or null if it cannot be converted.</summary>
    public byte[] FromUtf8(ReadOnlySpan<byte> text) =>
        Kind == Shape8.Utf8 || AsciiCompatible && System.Text.Ascii.IsValid(text) ? text.ToArray() : Converter.ConvertAll("UTF-8", Name, text);

    /// <summary>The text as a .NET string, or null if it cannot be converted.</summary>
    internal string Decode(ReadOnlySpan<byte> text)
    {
        if (Kind is Shape8.Utf16 or Shape8.Utf32)
            try
            {
                return (
                    Kind == Shape8.Utf16 ? new UnicodeEncoding(BigEndian, false, true) : (Encoding)new UTF32Encoding(BigEndian, false, true)
                ).GetString(text);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
        return ToUtf8(text) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;
    }

    int[] letters;

    /// <summary>
    /// The Unicode code points of all bytes (-1 if there is none), for the encodings with one byte per character whose letters have a case
    /// for CRuby. Null for all others.
    /// </summary>
    internal int[] Letters
    {
        get
        {
            if (Kind != Shape8.Single || Dummy || !(Name.StartsWith("ISO-8859-") || Name is "Windows-1250" or "Windows-1251" or "Windows-1252" or "Windows-1253" or "Windows-1254" or "Windows-1257"))
                return null;
            var known = Volatile.Read(ref letters);
            if (known == null)
            {
                known = new int[256];
                for (int i = 0; i < 256; i++)
                    known[i] = Decode([(byte)i]) is { Length: 1 } text ? text[0] : -1;
                Volatile.Write(ref letters, known);
            }
            return known;
        }
    }

    // ---- characters

    sbyte[] Machine
    {
        get
        {
            var known = Volatile.Read(ref machine);
            if (known != null)
                return known;
            var all = states.Split('|');
            known = new sbyte[all.Length * 256];
            known.AsSpan().Fill(Wrong);
            for (int state = 0; state < all.Length; state++)
                foreach (var part in all[state].Split(' '))
                {
                    int colon = part.IndexOf(':');
                    var range = colon < 0 ? part : part[..colon];
                    int from = System.Convert.ToInt32(range[..2], 16),
                        to = System.Convert.ToInt32(range[^2..], 16);
                    known.AsSpan(state * 256 + from, to - from + 1).Fill(colon < 0 ? End : (sbyte)(part[colon + 1] - '0'));
                }
            Volatile.Write(ref machine, known);
            return known;
        }
    }

    /// <summary>Length of the character at i, 0 if it is broken, or -1 if more bytes could complete it.</summary>
    int Precise(ReadOnlySpan<byte> b)
    {
        switch (Kind)
        {
            case Shape8.Utf8:
                return Rune.DecodeFromUtf8(b, out _, out int n) switch
                {
                    OperationStatus.Done => n,
                    OperationStatus.NeedMoreData => -1,
                    _ => 0,
                };
            case Shape8.Utf16:
                if (b.Length < 2)
                    return -1;
                byte high = b[BigEndian ? 0 : 1];
                if (high is < 0xD8 or > 0xDF)
                    return 2;
                if (high > 0xDB)
                    return 0;
                int next = BigEndian ? 2 : 3;
                return b.Length <= next ? -1
                    : b[next] is < 0xDC or > 0xDF ? 0
                    : b.Length < 4 ? -1
                    : 4;
            case Shape8.Utf32:
                return b.Length < 4 ? -1
                    : Raw(b[..4]) is <= 0x10FFFF and var code && Rune.IsValid((int)code) ? 4
                    : 0;
            case Shape8.Table:
                var m = Machine;
                int state = 0;
                for (int i = 0; i < b.Length; i++)
                    if ((state = m[state * 256 + b[i]]) < 0)
                        return state == End ? i + 1 : 0;
                return -1;
            default:
                return this != Ascii || b[0] < 0x80 ? 1 : 0;
        }
    }

    /// <summary>The length of the character at the start, -1 if it is broken, or -1 - n if at least n more bytes could complete it. As Onigmo.</summary>
    internal int CharacterLength(ReadOnlySpan<byte> b)
    {
        int n = b.IsEmpty ? -1 : Precise(b);
        if (n >= 0)
            return n > 0 ? n : -1;
        if (b.IsEmpty)
            return -1 - MinLength;
        return b.Length - 1 - Kind switch
        {
            Shape8.Utf8 => b[0] >= 0xF0 ? 4 : b[0] >= 0xE0 ? 3 : 2,
            Shape8.Utf16 => b.Length < 2 ? 2 : 4,
            Shape8.Utf32 => 4,
            _ => b.Length + Missing(b),
        };
    }

    /// <summary>The least number of bytes that complete a character which starts with these.</summary>
    int Missing(ReadOnlySpan<byte> b)
    {
        var m = Machine;
        int state = 0;
        foreach (byte x in b)
            state = m[state * 256 + x];
        HashSet<int> states = [state];
        for (int n = 1; ; n++)
        {
            HashSet<int> next = [];
            foreach (int s in states)
                foreach (int to in m.AsSpan(s * 256, 256))
                    if (to == End)
                        return n;
                    else if (to >= 0)
                        next.Add(to);
            states = next;
        }
    }

    /// <summary>Where the character starts that the byte at `at` belongs to.</summary>
    internal int CharacterStart(ReadOnlySpan<byte> b, int at)
    {
        if (at <= 0 || Kind == Shape8.Single || at >= b.Length && MinLength == 1)
            return at;
        int i = at;
        switch (Kind)
        {
            case Shape8.Utf8:
                while (i > 0 && (b[i] & 0xC0) == 0x80)
                    i--;
                return i;
            case Shape8.Utf16:
                i &= ~1;
                // not even CRuby looks whether the first half is there
                int first = BigEndian ? i : i + 1;
                return i >= 2 && first < b.Length && b[first] is >= 0xDC and <= 0xDF ? i - 2 : i;
            case Shape8.Utf32:
                return i & ~3;
            default:
                // a byte below 0x30 is always a character, never a part of one
                for (i = AsciiCompatible ? b[..at].LastIndexOfAnyInRange((byte)0, (byte)0x2F) + 1 : 0; ; )
                {
                    int length = CharacterLength(b[i..]);
                    if (length < -1 || i + Math.Max(1, length) > at) // the rest is the start of one character
                        return i;
                    i += Math.Max(1, length);
                }
        }
    }

    /// <summary>The bytes that a character has at least; the length of all is a multiple of it.</summary>
    public int MinLength =>
        Kind switch
        {
            Shape8.Utf16 => 2,
            Shape8.Utf32 => 4,
            _ => 1,
        };

    /// <summary>Length of the character at i. Never 0 and never past end; ok is false for a broken one.</summary>
    public int Len(byte[] b, int i, int end, out bool ok)
    {
        if (b[i] < 0x80 && AsciiCompatible)
        {
            ok = true;
            return 1;
        }
        int n = Precise(b.AsSpan(i, end - i));
        ok = n > 0;
        return ok ? n : Math.Min(MinLength, end - i);
    }

    /// <summary>Whether the character at i is not complete, but more bytes could make it so.</summary>
    public bool IsCut(byte[] b, int i, int end) => (b[i] >= 0x80 || !AsciiCompatible) && Precise(b.AsSpan(i, end - i)) < 0;

    /// <summary>
    /// How many bytes belong together where a character is broken: as many as could have been the start of one, so that E3 81 before
    /// an "a" is one error in UTF-8, and not two.
    /// </summary>
    public int BrokenLength(byte[] b, int i, int end)
    {
        int unit = MinLength,
            all = Math.Min(MaxLength, end - i);
        if (IsCut(b, i, end))
            return end - i;
        if (all > unit * 2)
            for (int n = all - unit; n > unit; n -= unit)
                if (IsCut(b, i, i + n))
                    return n;
        return Math.Min(unit, end - i);
    }

    /// <summary>The length of a character, or of what belongs together where it is broken.</summary>
    internal int UnitLength(byte[] b, int i, int end) => Len(b, i, end, out bool ok) is var n && ok ? n : BrokenLength(b, i, end);

    /// <summary>How many bytes at the end are the start of a character that is not complete.</summary>
    /// <param name="start">Where a character starts.</param>
    public int CutTail(byte[] b, int start, int end)
    {
        if (Kind == Shape8.Single)
            return 0;
        int i = start;
        if (Kind == Shape8.Utf8)
        {
            i = end - 1;
            while (i > start && end - i < 4 && (b[i] & 0xC0) == 0x80)
                i--;
            return i >= start && IsCut(b, i, end) ? end - i : 0;
        }
        for (; i < end; i += Len(b, i, end, out _))
            if (IsCut(b, i, end))
                return end - i;
        return 0;
    }

    long Raw(ReadOnlySpan<byte> b)
    {
        long v = 0;
        for (int k = 0; k < b.Length; k++)
            v = v << 8 | b[BigEndian || Kind is not (Shape8.Utf16 or Shape8.Utf32) ? k : b.Length - 1 - k];
        return v;
    }

    /// <summary>The number String#ord returns: a Unicode code point, or the character's bytes read as one integer.</summary>
    public long Code(byte[] b, int i, int n)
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
            case Shape8.Table when Unicode:
                return n switch
                {
                    2 => (b[i] & 0x1F) << 6 | b[i + 1] & 0x3F,
                    3 => (b[i] & 0x0F) << 12 | (b[i + 1] & 0x3F) << 6 | b[i + 2] & 0x3F,
                    6 => 0x10000 + ((b[i + 1] & 0x0F) << 16 | (b[i + 2] & 0x3F) << 10 | (b[i + 4] & 0x0F) << 6 | b[i + 5] & 0x3F),
                    _ => b[i],
                };
            default:
                return Raw(b.AsSpan(i, n));
        }
    }

    /// <summary>The bytes of a character code, or null when this encoding has no such character.</summary>
    public byte[] Encode(long code)
    {
        if (code < 0 || code > uint.MaxValue)
            return null;
        if (Unicode)
        {
            if (code > 0x10FFFF || !Rune.IsValid((int)code))
                return null;
            var text = new Rune((int)code).ToString();
            return Kind switch
            {
                Shape8.Utf8 => Encoding.UTF8.GetBytes(text),
                Shape8.Utf16 => (BigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode).GetBytes(text),
                Shape8.Utf32 => new UTF32Encoding(BigEndian, false).GetBytes(text),
                _ => FromUtf8(Encoding.UTF8.GetBytes(text)),
            };
        }
        var l = new List<byte>();
        for (int s = 24; s >= 0; s -= 8)
            if (code >> s != 0 || s == 0)
                l.Add((byte)(code >> s));
        var a = l.ToArray();
        return Len(a, 0, a.Length, out bool ok) == a.Length && ok ? a : null;
    }

    /// <summary>The encoding two strings can be combined in, or null.</summary>
    public static REnc Compatible(RString a, RString b)
    {
        var (x, y) = (a.Enc, b.Enc);
        if (x == y || b.L == 0)
            return x;
        if (a.L == 0)
            return x.AsciiCompatible && b.Ascii ? x : y;
        if (!x.AsciiCompatible || !y.AsciiCompatible)
            return null;
        return b.Ascii ? x
            : a.Ascii ? y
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
        D0(CEncoding, "names", s => new RArray([.. E(s).Aliases.Prepend(E(s).Name).Concat(Roles(E(s))).Select(n => (Value)AsciiStr(n))]));
        D0(CEncoding, "dummy?", s => E(s).Dummy);
        D0(CEncoding, "ascii_compatible?", s => E(s).AsciiCompatible);
        var c = Sing(CEncoding);
        D0(c, "list", s => new RArray(REnc.All.Select(e => (Value)e).ToArray()));
        D0(c, "name_list", s => new RArray(
            [.. REnc.All.SelectMany(e => e.Aliases.Prepend(e.Name)).Concat(["locale", "external", "filesystem", "internal"]).Select(n => (Value)AsciiStr(n))]
        ));
        D0(c, "aliases", s =>
        {
            var h = new RHash();
            foreach (var e in REnc.All)
            foreach (var a in e.Aliases)
                h.Set(AsciiStr(a), AsciiStr(e.Name));
            foreach (var role in new[] { "locale", "external", "filesystem", "internal" })
                if (REnc.Find(role) is { } e)
                    h.Set(AsciiStr(role), AsciiStr(e.Name));
            return h;
        });
        D1(c, "find", (s, a) =>
        {
            if (a.O is not REnc)
                a = new RString(EncodingName(a)); // `to_str` is called only once
            return a.O is RString name && name.ToString().Equals("internal", StringComparison.OrdinalIgnoreCase) && REnc.Find("internal") == null ? Nil : ToEnc(a);
        });
        D0(c, "locale_charmap", s => AsciiStr(localeCharmap.Value));
        DA(c, "compatible?", 2, 2, (s, b, a) => CompatibleEnc(a[0], a[1]) is { } e ? e : Nil);
        DefaultExternal = REnc.Utf8;
        DefaultInternal = null;
        D0(c, "default_external", s => DefaultExternal);
        D1(c, "default_external=", (s, a) =>
            a.IsNil
                ? throw Err(CArgumentError, "default external can not be nil")
                : DefaultExternal = ToEnc(a)
        );
        D0(c, "default_internal", s => DefaultInternal is { } enc ? enc : Nil);
        D1(c, "default_internal=", (s, a) =>
        {
            DefaultInternal = a.IsNil ? null : ToEnc(a);
            return a;
        });
        CEncoding.K["UNICODE_VERSION"] = new RString("17.0.0") { Enc = REnc.Ascii, Frozen = true };
        BootConverter();
    }

    /// <summary>Encoding.default_external and default_internal, which may be null.</summary>
    internal static REnc DefaultExternal,
        DefaultInternal;

    static IEnumerable<string> Roles(REnc e) => new[] { "locale", "external", "filesystem", "internal" }.Where(role => REnc.Find(role) == e);

    // ---- the locale. Unlike in CRuby, it does not decide about default_external, which is UTF-8 without a locale, too

    internal static REnc LocaleEncoding => REnc.Find(localeCharmap.Value) ?? REnc.Ascii;

    static readonly Lazy<string> localeCharmap = new(() =>
    {
        if (OperatingSystem.IsWindows())
            return "CP" + (GetConsoleCP() is not 0 and var page ? page : GetACP());
        bool mac = OperatingSystem.IsMacOS();
        try
        {
            nint locale = newlocale(mac ? 2 : 1, "", 0); // LC_CTYPE_MASK
            if (locale == 0)
                return mac ? "US-ASCII" : "ANSI_X3.4-1968"; // it is not installed, so C stays
            var name = Marshal.PtrToStringAnsi(nl_langinfo_l(mac ? 0 : 14, locale)); // CODESET
            freelocale(locale);
            return name;
        }
        catch (EntryPointNotFoundException)
        {
            return "UTF-8";
        }
    });

    [DllImport("kernel32")]
    static extern uint GetACP();

    /// <summary>The code page of the console, or 0 without one.</summary>
    [DllImport("kernel32")]
    static extern uint GetConsoleCP();

    [DllImport("libc")]
    static extern nint newlocale(int mask, string name, nint based);

    [DllImport("libc")]
    static extern nint nl_langinfo_l(int item, nint locale);

    [DllImport("libc")]
    static extern void freelocale(nint locale);

    /// <summary>The encoding that a byte order mark at the start of a text stands for, or null, and the length of the mark.</summary>
    internal static (REnc Enc, int Length) ByteOrderMark(ReadOnlySpan<byte> text) =>
        text switch
        {
            [0xEF, 0xBB, 0xBF, ..] => (REnc.Utf8, 3),
            [0xFF, 0xFE, 0, 0, ..] => (REnc.Find("UTF-32LE"), 4),
            [0xFF, 0xFE, ..] => (REnc.Find("UTF-16LE"), 2),
            [0xFE, 0xFF, ..] => (REnc.Find("UTF-16BE"), 2),
            [0, 0, 0xFE, 0xFF, ..] => (REnc.Find("UTF-32BE"), 4),
            _ => (null, 0),
        };

    /// <summary>Makes \r\n and \r into \n.</summary>
    internal static byte[] UniversalNewlines(ReadOnlySpan<byte> text)
    {
        if (!text.Contains((byte)'\r'))
            return text.ToArray();
        var lines = new List<byte>(text.Length);
        for (int i = 0; i < text.Length; i++)
            if (text[i] != '\r')
                lines.Add(text[i]);
            else if (i + 1 == text.Length || text[i + 1] != '\n')
                lines.Add((byte)'\n');
        return [.. lines];
    }

    /// <summary>Makes \r\n into \n, as the C library of Windows does. Other \r stay.</summary>
    internal static byte[] WithoutReturns(ReadOnlySpan<byte> text)
    {
        var lines = new byte[text.Length];
        int length = 0;
        while (true)
        {
            int at = text.IndexOf("\r\n"u8);
            var part = at < 0 ? text : text[..at];
            part.CopyTo(lines.AsSpan(length));
            length += part.Length;
            if (at < 0)
                return length == lines.Length ? lines : lines[..length];
            text = text[(at + 1)..];
        }
    }

    /// <summary>Makes \n into \r\n, also if there is a \r before it.</summary>
    internal static byte[] WithReturns(ReadOnlySpan<byte> text, REnc enc)
    {
        byte[] end = enc.AsciiCompatible ? [(byte)'\n'] : enc.Encode('\n'),
            both = enc.AsciiCompatible ? [(byte)'\r', (byte)'\n'] : [.. enc.Encode('\r'), .. end];
        var lines = new byte[text.Length + text.Count((byte)'\n') * end.Length];
        int length = 0,
            from = 0;
        while (from < text.Length)
        {
            int at = text[from..].IndexOf(end);
            // not between two characters of several bytes
            for (int next; at >= 0 && at % end.Length != 0; at = next < 0 ? -1 : at + 1 + next)
                next = text[(from + at + 1)..].IndexOf(end);
            var part = at < 0 ? text[from..] : text.Slice(from, at);
            part.CopyTo(lines.AsSpan(length));
            length += part.Length;
            if (at < 0)
                break;
            both.CopyTo(lines, length);
            length += both.Length;
            from += at + end.Length;
        }
        return length == lines.Length ? lines : lines[..length];
    }

    internal static REnc CompatibleEnc(Value a, Value b)
    {
        if (a.O is RString x && b.O is RString y)
            return REnc.Compatible(x, y);
        static REnc E(Value v) => v.O as REnc ?? (v.O as RString ?? (v.O is RSymbol n ? SymStr(n) : null))?.Enc ?? (v.O as RRegexp)?.Enc;
        REnc p = E(a),
            q = E(b);
        if (p == null || q == null)
            return null;
        if (p == q || b.O is RString { L: 0 })
            return p;
        if (!p.AsciiCompatible || !q.AsciiCompatible)
            return null;
        // only the content of a String counts, not that of a Symbol or Regexp
        if (b.O is not RString && q == REnc.Ascii)
            return p;
        if (a.O is not RString && p == REnc.Ascii)
            return q;
        return (a.O as RString ?? b.O as RString) is { Ascii: true } ? q : null;
    }

    public static REnc ToEnc(Value v)
    {
        if (v.O is REnc e)
            return e;
        var n = EncodingName(v);
        return REnc.Find(n) ?? throw Err(CArgumentError, "unknown encoding name - " + n);
    }

    static string EncodingName(Value v)
    {
        var name = ToStr(v);
        CheckEncodingName(name);
        if (name.Sp.Contains((byte)0))
            throw Err(CArgumentError, "invalid encoding name (NUL byte)");
        return name.ToString();
    }

    static void CheckEncodingName(RString name)
    {
        if (!name.Enc.AsciiCompatible)
            throw Err(CArgumentError, "invalid encoding name (non ASCII)");
    }

    public static RString AsciiStr(string s) => new(s) { Enc = REnc.Ascii };

    /// <summary>A symbol's text as a string: US-ASCII when it can be.</summary>
    public static RString SymStr(RSymbol y)
    {
        if (y.Text is { } text)
            return text.Sub(0, text.L);
        var s = new RString(y.Name);
        if (s.Ascii)
            s.Enc = REnc.Ascii;
        return s;
    }
}
