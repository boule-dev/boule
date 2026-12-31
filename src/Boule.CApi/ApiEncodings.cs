using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.CApi;

// Characters in the memory of C, and modes such as "r:utf-8". c/boule.c has the functions with an rb_encoding
public static unsafe partial class Api
{
    static ReadOnlySpan<byte> Bytes(long p, long n) => new((byte*)p, checked((int)n));

    /// <summary>The length of the character at p, or what Onigmo returns for one that is broken or cut off.</summary>
    public static int boule_enc_length(long p, c_long n, int i)
    {
        var e = Encodings.At(i);
        return e.CharacterLength(Bytes(p, Math.Min(n, e.MaxLength)));
    }

    /// <summary>The code of the character at p.</summary>
    public static int boule_enc_code(long p, c_long n, int i)
    {
        var e = Encodings.At(i);
        var b = Bytes(p, Math.Min(n, e.MaxLength)).ToArray();
        if (b.Length == 0)
            return 0;
        int length = e.Len(b, 0, b.Length, out bool valid);
        return valid ? (int)e.Code(b, 0, length) : b[0];
    }

    /// <summary>
    /// The number of bytes that a character has, or what Onigmo returns if there is no such character. As there, half of a surrogate pair counts as one.
    /// </summary>
    /// <param name="to">Where they go, or 0.</param>
    public static int boule_enc_put(int code, long to, int i)
    {
        const int invalid = -400,
            tooBig = -401;
        var e = Encodings.At(i);
        long c = (uint)code;
        var bytes = e.Encode(c) ?? e.Kind switch
        {
            REnc.Shape8.Utf8 when c <= 0xFFFF => [(byte)(0xE0 | c >> 12), (byte)(0x80 | c >> 6 & 0x3F), (byte)(0x80 | c & 0x3F)],
            REnc.Shape8.Utf8 when c >= 0xFFFFFFFE => [(byte)c],
            REnc.Shape8.Utf16 when c <= 0xFFFF => InOrder(e, (byte)(c >> 8), (byte)c),
            REnc.Shape8.Utf16 => [.. InOrder(e, (byte)(0xD8 + (c >> 18) - 1), (byte)(c >> 10)), .. InOrder(e, (byte)(0xDC | c >> 8 & 3), (byte)c)],
            REnc.Shape8.Utf32 => InOrder(e, (byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c),
            REnc.Shape8.Single when c <= 0xFF => [(byte)c],
            _ => null,
        };
        if (bytes == null)
            return e.Unicode && c > 0x10FFFF ? tooBig : invalid;
        if (to != 0)
            bytes.CopyTo(new Span<byte>((void*)to, bytes.Length));
        return bytes.Length;
    }

    static byte[] InOrder(REnc e, params byte[] bytes)
    {
        if (!e.BigEndian)
            System.Array.Reverse(bytes);
        return bytes;
    }

    /// <summary>Where the character starts that the byte at `at` belongs to.</summary>
    public static long boule_enc_start(long start, long at, long end, int i) => start + Encodings.At(i).CharacterStart(Bytes(start, end - start), (int)(at - start));

    static readonly string[] ctypes = ["", "alpha", "blank", "cntrl", "digit", "graph", "lower", "print", "punct", "space", "upper", "xdigit", "word", "alnum", "ascii"];
    static readonly Value?[] ctypeRegexps = new Value?[ctypes.Length];

    /// <summary>Whether a character belongs to a class of Onigmo (ONIGENC_CTYPE_x), as [[:alpha:]] and the others say.</summary>
    public static int boule_enc_ctype(int code, int type, int i)
    {
        if (type == 0)
            return code == '\n' ? 1 : 0;
        if ((uint)type >= ctypes.Length || TextOf(code, i) is not { } text)
            return 0;
        var regexp = ctypeRegexps[type] ??= Send(CRegexp, "new", new RString($"[[:{ctypes[type]}:]]"));
        return Truthy(Send(regexp, "match?", text)) ? 1 : 0;
    }

    /// <summary>A String with the character, in UTF-8 for UTF-16 and UTF-32, which no Regexp fits. Null if there is none.</summary>
    static RString TextOf(int code, int i)
    {
        var e = Encodings.At(i);
        if (!e.AsciiCompatible)
            (e, i) = (REnc.Utf8, Encodings.IndexOf(REnc.Utf8));
        return e.Encode((uint)code) is { } bytes ? new RString(bytes) { Enc = e } : null;
    }

    /// <summary>Writes the character at p as it is compared without case, and returns its new length.</summary>
    public static int boule_enc_fold(long p, c_long n, long to, int i)
    {
        var e = Encodings.At(i);
        var bytes = Bytes(p, n);
        if (n == 1 && e.AsciiCompatible && bytes[0] < 0x80)
        {
            *(byte*)to = (byte)(bytes[0] is >= (byte)'A' and <= (byte)'Z' ? bytes[0] + 32 : bytes[0]);
            return 1;
        }
        var s = new RString(bytes.ToArray()) { Enc = e };
        if (Truthy(Send(s, "valid_encoding?")))
            s = (RString)Send(s, "downcase", RSymbol.Get("fold")).O;
        s = s.Settled;
        var folded = s.B.AsSpan(0, s.L);
        folded.CopyTo(new Span<byte>((void*)to, folded.Length));
        return folded.Length;
    }

    /// <summary>Another name for an encoding, or a dummy one if the original is 0. -1 if there is no such encoding.</summary>
    public static int boule_enc_add(long name, long original)
    {
        var n = Text(name);
        if (REnc.Find(n) != null)
            throw Err(CArgumentError, $"encoding {n} is already registered");
        if (original == 0)
            return Encodings.IndexOf(REnc.AddDummy(n));
        if (REnc.Find(Text(original)) is not { } e)
            return -1;
        e.AddAlias(n);
        return Encodings.IndexOf(e);
    }

    public static int boule_enc_dummy(int i) => Encodings.At(i).Dummy ? 1 : 0;

    public static long boule_enc_character(int code, int i) => Invoke(ToC((long)(uint)code), "chr", boule_encoding(i));

    /// <summary>The encoding for both together, or -1.</summary>
    public static int boule_enc_compatible(long a, long b, int must)
    {
        var (x, y) = (ToRuby(a), ToRuby(b));
        if (CompatibleEnc(x, y) is { } e)
            return Encodings.IndexOf(e);
        string Label(long v) => rb_enc_get_index(v) is >= 0 and var i ? Encodings.At(i).Label : "(null)";
        return must == 0 ? -1 : throw Err(EncErr("CompatibilityError"), $"incompatible character encodings: {Label(a)} and {Label(b)}");
    }

    /// <summary>For rb_io_extract_modeenc: how to open a file, from a mode and options.</summary>
    /// <param name="mode">Where the mode is. The one of the options goes there, too.</param>
    /// <param name="result">Gets FMODE_x, the encodings for rb_io_encoding (-1 for none), ECONV_x, and whether the flags take the place of the mode.</param>
    /// <returns>The options for rb_econv_open_opts, or nil.</returns>
    public static long boule_open_mode(long mode, long options, long result)
    {
        const int readable = 1,
            writable = 2,
            binary = 4,
            append = 0x40,
            create = 0x80,
            exclusive = 0x400,
            truncate = 0x800,
            text = 0x1000,
            skipMark = 0x100000;
        var given = ToRuby(*(long*)mode);
        var all = options == Qnil ? null : Hash(options);
        OpenMode m;
        using (new Outside())
        {
            if (!given.IsNil && TryStr(given) == null)
                given = ToInteger(given);
            m = OpenMode.Of(all, given);
        }
        Value Option(string name) => all != null && all.Try(RSymbol.Get(name), out var v) ? v : Nil;
        if (given.IsNil)
            given = Option("mode");
        *(long*)mode = ToC(given);

        int flags = m.FlagsOr(0);
        bool Has(int flag) => flag != 0 && (flags & flag) == flag;
        int f = Has(ReadWrite) ? readable | writable : Has(WriteOnly) ? writable : readable;
        f |= (Has(RT.Append) ? append : 0) | (Has(Create) ? create : 0) | (Has(Exclusive) ? exclusive : 0) | (Has(Truncate) ? truncate : 0);
        // the option flags hides what the mode says about text
        bool byFlags = !Option("flags").IsNil,
            isBinary = byFlags ? Truthy(Option("binmode")) : m.Binary;
        f |= (isBinary ? binary : 0) | (m.Marked && !byFlags ? skipMark : 0);

        var (outer, inner) = (m.External ?? DefaultExternal, m.Internal ?? DefaultInternal);
        bool converts = outer != REnc.Binary && inner != null && (inner != outer || m.Marked);
        var (one, two) = converts ? (inner, outer) : (m.External == null && inner != outer ? null : outer, null);

        int conversion = (f & readable) != 0 && m.Chosen == null && (byFlags ? Truthy(Option("textmode")) : m.Universal) ? Newlines["universal"] : 0;
        conversion = Conversion(Option, conversion);
        if ((f & (readable | binary)) == readable && two == null && !(one ?? DefaultExternal).AsciiCompatible)
            throw Err(CArgumentError, "ASCII incompatible encoding needs binmode");
        if (!isBinary && (conversion & AnyNewline) != 0)
            f |= text;
        var to = (int*)result;
        (to[0], to[1], to[2], to[3]) = (f, one == null ? -1 : Encodings.IndexOf(one), two == null ? -1 : Encodings.IndexOf(two), conversion);
        to[4] = byFlags ? 1 : 0;
        if (Option("replace").IsNil)
            return Qnil;
        var replace = new RHash();
        replace.Set(RSymbol.Get("replace"), ToRuby(rb_str_new_frozen(ToC(Option("replace")))));
        replace.Frozen = true;
        return ToC(replace);
    }

    const int AnyNewline = 0x7f00;
    static readonly Dictionary<string, int> Newlines = new() { ["universal"] = 0x100, ["crlf"] = 0x1000, ["cr"] = 0x2000, ["lf"] = 0x4000 };

    /// <summary>The numbers of the options for converting text. OpenMode has checked those for line ends.</summary>
    static int Conversion(Func<string, Value> option, int flags)
    {
        const int invalidReplace = 2,
            undefReplace = 0x20,
            undefReference = 0x30,
            xmlText = 0x8000,
            xmlAttribute = 0x110000;
        foreach (var (name, called, bit) in new[] { ("invalid", "invalid", invalidReplace), ("undef", "undefined", undefReplace) })
            if (option(name) is { IsNil: false } v)
                flags |= v.O is RSymbol { Name: "replace" } ? bit : throw Err(CArgumentError, $"unknown value for {called} character option");
        if (!option("replace").IsNil && (flags & invalidReplace) == 0)
            flags |= undefReplace;
        if (option("xml") is { IsNil: false } xml)
            flags |= undefReference | (xml.O as RSymbol)?.Name switch
            {
                "text" => xmlText,
                "attr" => xmlAttribute,
                var other => throw Err(CArgumentError, "unexpected value for xml option" + (other == null ? "" : ": " + other)),
            };
        if (option("newline").O is RSymbol newline)
            return flags & ~AnyNewline | Newlines[newline.Name];
        bool some = false;
        int chosen = 0;
        foreach (var (name, bit) in Newlines)
            if (option(name + "_newline") is { IsNil: false } on)
                (some, chosen) = (true, chosen | (Truthy(on) ? bit : 0));
        return some ? flags & ~AnyNewline | chosen : flags;
    }
}
