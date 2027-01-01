using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Boule.Loupe;

namespace Boule.Runtime;

/// <summary>
/// Loupe only knows UTF-8. Text in another encoding is converted for it, character by character, so that positions can be converted
/// back. A byte that is no character, such as those of a binary string, becomes a code point that no text can contain.
/// </summary>
readonly struct RxText
{
    const int NoCharacter = 0xE1000, // of one byte; Unicode has nothing in this area, so no class like \w matches it
        NoCharacters = 0x40000; // of more

    public readonly byte[] B;
    public readonly int L;
    readonly bool ascii;
    readonly Places places; // null if B is the original text

    RxText(byte[] b, int l, bool ascii, Places places = null)
    {
        this.ascii = ascii;
        B = b;
        L = l;
        this.places = places;
    }

    /// <param name="original">For each byte of B, and for its end, where its character is in the original text</param>
    sealed class Places(int[] original, int length, int originalLength)
    {
        int[] starts;

        public int InOriginal(int place) => original[place];

        /// <summary>The first place in B that is not before this one of the original text.</summary>
        public int Of(int place)
        {
            if (place <= 0)
                return 0; // most matches in a text that is new each time ask for nothing else
            if (place > originalLength)
                return length + 1;
            return (starts ??= Starts())[place]; // two threads would make the same
        }

        int[] Starts()
        {
            var all = new int[originalLength + 1];
            int i = length;
            for (int place = originalLength; place > 0; place--)
            {
                while (original[i - 1] >= place)
                    i--;
                all[place] = i;
            }
            return all;
        }
    }

    public static RxText Of(RString s)
    {
        if (s.Ascii || s.Enc.Kind == REnc.Shape8.Utf8)
            return new(s.B, s.L, s.Ascii);
        if (s.L < 64)
            return Convert(s);
        // a program that looks for one match after another comes with the same text each time, mostly in the same buffer
        bool shares = s.TryShare(); // from now on, who changes bytes takes another buffer
        if (last != null && last.TryGetTarget(out var known) && known.Enc == s.Enc && known.Length == s.L)
        {
            if (shares && known.Bytes == s.B)
                return known.Text;
            if (known.Bytes.AsSpan(0, s.L).SequenceEqual(s.Sp))
            {
                if (shares)
                    known.Bytes = s.B;
                return known.Text;
            }
        }
        var text = Convert(s);
        last = new(new(s.Enc, text) { Bytes = shares ? s.B : s.Sp.ToArray(), Length = s.L });
        return text;
    }

    /// <summary>Bytes that are UTF-8 or only ASCII, up to a length.</summary>
    internal static RxText Plain(byte[] b, int length) => new(b, length, false);

    sealed class Converted(REnc enc, RxText text)
    {
        public readonly REnc Enc = enc;
        public readonly RxText Text = text;

        /// <summary>Nobody changes those up to Length.</summary>
        public byte[] Bytes;
        public int Length;
    }

    [ThreadStatic]
    static WeakReference<Converted> last;

    static RxText Convert(RString s)
    {
        var b = new byte[s.L * 4];
        var places = new int[b.Length + 1];
        int end = 0;
        for (int i = 0; i < s.L; )
        {
            int n = s.Enc.Len(s.B, i, s.L, out _);
            int length = Put(CodePoint(s.Enc, s.B.AsSpan(i, n)), b.AsSpan(end));
            places.AsSpan(end, length).Fill(i);
            end += length;
            i += n;
        }
        places[end] = s.L;
        return new(b, end, false, new(places, end, s.L));
    }

    static int Put(int c, Span<byte> to) => new Rune(c).EncodeToUtf8(to);

    /// <summary>The Unicode code point of a character.</summary>
    static int CodePoint(REnc e, ReadOnlySpan<byte> character)
    {
        uint code = 0;
        foreach (byte b in character)
            code = code << 8 | b;
        return code < 128 ? (int)code : codePoints.GetOrAdd((e, code, character.Length), static x => Decode(x.Item1, x.Item2, x.Item3));
    }

    static readonly ConcurrentDictionary<(REnc, uint, int), int> codePoints = new();

    static int Decode(REnc e, uint code, int length)
    {
        if (e != REnc.Binary && e != REnc.Ascii)
        {
            var bytes = new byte[length];
            for (int i = length; i-- > 0; code >>= 8)
                bytes[i] = (byte)code;
            if (e.Decode(bytes) is { } text && Rune.TryGetRuneAt(text, 0, out var c) && c.Utf16SequenceLength == text.Length)
                return c.Value;
            foreach (byte b in bytes)
                code = code << 8 | b;
        }
        return length == 1 ? NoCharacter + (int)(code & 0xFF) : NoCharacters + (int)(code & 0x7FFFF);
    }

    /// <summary>What the bytes of an escape such as \xA4\xA2 mean in a pattern with this encoding; null for UTF-8.</summary>
    public static RxBytes Escapes(REnc e)
    {
        if (e.Kind == REnc.Shape8.Utf8)
            return null;
        return bytes =>
        {
            var b = bytes.ToArray();
            if (e.Len(b, 0, b.Length, out bool ok) == b.Length && ok || e == REnc.Ascii)
                return CodePoint(e, b);
            return e.IsCut(b, 0, b.Length) ? -1 : -2; // needs more, or invalid
        };
    }

    public override string ToString() => Encoding.UTF8.GetString(B, 0, L);

    /// <summary>Matches from a position in the original text, and returns positions there, or null.</summary>
    public int[] Match(Rx x, int from)
    {
        if (places == null)
            return x.Match(B, L, from, ascii);
        return Original(x, x.Match(B, L, places.Of(from)));
    }

    /// <param name="from">Where the search has started</param>
    public int[] MatchAt(Rx x, int at, int origin, int from) =>
        places == null ? x.MatchAt(B, L, at, origin, from) : Original(x, x.MatchAt(B, L, places.Of(at), places.Of(origin), places.Of(from)));

    /// <summary>Like Match, but what is before that position does not belong to the text.</summary>
    public int[] MatchRest(Rx x, int from) => Original(x, x.MatchRest(B, L, places == null ? from : places.Of(from)));

    /// <summary>Like Match, in a text that begins at origin.</summary>
    internal int[] Search(Rx x, int from, int origin)
    {
        var g = new int[x.NR];
        return places == null
            ? x.Search(B, L, from, g, origin) ? g : null
            : Original(x, x.Search(B, L, places.Of(from), g, places.Of(origin)) ? g : null);
    }

    int[] Original(Rx x, int[] g)
    {
        if (g != null && places != null)
            for (int i = 0; i < 2 * (x.NG + 1); i++)
                if (g[i] >= 0)
                    g[i] = places.InOriginal(g[i]);
        return g;
    }
}

public static partial class RT
{
    // the options of a Regexp, beside those that Rx knows
    const int EmbeddedOptions = 7,
        FixedEncoding = 16,
        NoEncoding = 32;

    // what the compiler adds to them for the options e, s and u, and for bytes in a file in US-ASCII
    static readonly string[] literalEncodings = [null, "EUC-JP", "Windows-31J", "UTF-8", "BINARY"];

    static readonly ConcurrentDictionary<(string, int, REnc), Rx> patterns = new();

    /// <param name="source">In UTF-8</param>
    public static RRegexp MkRx(string source, int options) => NewRegexp(new RString(source), options);

    static RubyError BadRegexp(string message, RString source, int options) =>
        Err(CRegexpError, $"{message}: {Str(RegexpInspect(source, source.Enc, options & EmbeddedOptions))}");

    public static RRegexp NewRegexp(RString source, int options)
    {
        var enc = source.Enc;
        if ((options & NoEncoding) != 0 && enc != REnc.Binary)
        {
            if (!source.Ascii)
                throw BadRegexp("/.../n has a non escaped non ASCII character in non ASCII-8BIT script", source, options);
            enc = REnc.Binary;
        }
        if (enc.Dummy)
            throw BadRegexp("can't make regexp with dummy encoding", source, options);
        if (!source.Valid)
            throw BadRegexp("invalid multibyte character", source, options);
        var text = RxText.Of(source).ToString();
        REnc needed;
        try
        {
            needed = IsPlain(source.Sp, enc) ? null : NeededEncoding(text, enc);
        }
        catch (RxError e)
        {
            throw BadRegexp(e.Message, source, options);
        }
        if (needed != null)
        {
            if (needed != enc && (options & FixedEncoding) != 0 || needed != REnc.Binary && (options & NoEncoding) != 0)
                throw BadRegexp("incompatible character encoding", source, options);
            enc = needed;
        }
        else if ((options & FixedEncoding) == 0)
            enc = REnc.Ascii;
        if (needed != null)
            options |= FixedEncoding;
        try
        {
            // the escapes only depend on the encoding if there are any, that is, if one is needed
            var x = patterns.GetOrAdd(
                (text, options & EmbeddedOptions, needed == null || needed.Kind == REnc.Shape8.Utf8 ? null : needed),
                static k => new Rx(k.Item1, k.Item2, k.Item3 == null ? null : RxText.Escapes(k.Item3))
            );
            return new RRegexp(x)
            {
                Source = source.Frozen ? source : new RString(source.Sp.ToArray()) { Enc = source.Enc, Frozen = true },
                Enc = enc,
                Options = options & (EmbeddedOptions | FixedEncoding | NoEncoding),
                IsFixed = (options & FixedEncoding) != 0,
            };
        }
        catch (RxError e)
        {
            throw BadRegexp(e.Message, source, options);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or FormatException)
        {
            throw BadRegexp("invalid regexp", source, options);
        }
    }

    /// <summary>The encoding that a pattern can only be in, because of characters or escapes that are not ASCII; null for any.</summary>
    static REnc NeededEncoding(string pattern, REnc enc)
    {
        REnc needed = enc.AsciiCompatible ? null : enc;
        bool property = false;
        void Need(REnc e, string otherwise)
        {
            if (needed != null && needed != e)
                throw new RxError(otherwise);
            needed = e;
        }
        for (int i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] >= 128)
                Need(enc, "non ASCII character in UTF-8 regexp");
            if (pattern[i] != '\\' || ++i == pattern.Length)
                continue;
            var rest = pattern.AsSpan(i + 1);
            switch (pattern[i])
            {
                case >= (char)128:
                    Need(enc, "non ASCII character in UTF-8 regexp");
                    break;
                case 'x' when Digits(rest, 2, 16) >= 128:
                case >= '0' and <= '7' when Digits(pattern.AsSpan(i), 3, 8) >= 128:
                case 'M':
                    if (enc != REnc.Ascii)
                        Need(enc, "escaped non ASCII character in UTF-8 regexp");
                    break;
                case 'u' when rest is ['{', ..]:
                    foreach (var code in rest[1..].ToString().Split('}')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        if (Digits(code, 8, 16) >= 128)
                            Need(REnc.Utf8, "UTF-8 character in non UTF-8 regexp");
                    break;
                case 'u' when Digits(rest, 4, 16) >= 128:
                    Need(REnc.Utf8, "UTF-8 character in non UTF-8 regexp");
                    break;
                case 'p' or 'P':
                    property = true;
                    break;
            }
        }
        return needed ?? (property ? enc : null);
    }

    /// <summary>Whether it is easy to see that NeededEncoding would be null.</summary>
    static bool IsPlain(ReadOnlySpan<byte> pattern, REnc enc) =>
        enc.AsciiCompatible && System.Text.Ascii.IsValid(pattern) && !pattern.Contains((byte)'\\');

    static long Digits(ReadOnlySpan<char> s, int most, int radix)
    {
        long n = 0;
        foreach (char c in s[..Math.Min(most, s.Length)])
        {
            int digit = char.IsAsciiHexDigit(c) ? Convert.ToInt32(c.ToString(), 16) : radix;
            if (digit >= radix)
                break;
            n = n * radix + digit;
        }
        return n;
    }

    /// <summary>A literal with some of the options n, e, s and u, or in a file with an encoding of its own.</summary>
    static RRegexp RegexpLiteral(RString source, int options)
    {
        if (literalEncodings[options >> 8 & 7] is { } name)
            source.Enc = REnc.Find(name);
        return NewRegexp(source, options & 255);
    }

    static RRegexp PlainLiteral(RString source, int options)
    {
        using var _ = Allocations.ForLiteral();
        return RegexpLiteral(source, options);
    }

    /// <summary>Warns of what looks wrong in the pattern.</summary>
    static RRegexp Warned(RRegexp r)
    {
        foreach (var (text, verbose) in r.X.Warnings ?? [])
            if (!verbose || Truthy(Verbose))
                Warn(WarningOf(r, text));
        return r;
    }

    internal static string WarningOf(RRegexp r, string text) =>
        text.Length + r.Source.Sp.Length * 4 + 4 >= 256 // CRuby's buffer
            ? text
            : $"{text}: {Str(RegexpInspect(r.Source, r.Source.Enc, 0))}";

    /// <summary>Checks a literal while its file is compiled: a mistake in it is a SyntaxError.</summary>
    /// <returns>Whether there was a warning.</returns>
    public static bool CheckLiteral(byte[] source, string encoding, int options, string file, int line)
    {
        try
        {
            var literal = RegexpLiteral(new RString(source) { Enc = REnc.Find(encoding) ?? REnc.Utf8 }, options);
            bool warned = false;
            foreach (var (text, verbose) in literal.X.Warnings ?? [])
                warned |= WarnOfSource($"{file}:{line}", WarningOf(literal, text), verbose);
            return warned;
        }
        catch (RubyError e) when (e.Exc.Class == CRegexpError)
        {
            throw new RubyError(SyntaxError(new RString($"{file}:{line}: {ToS(Send(e.Exc, "message"))}"), file));
        }
    }

    [CompiledCode(1)]
    public static Value RxOnce(RxLitSite s, string x, int f) =>
        Volatile.Read(ref s.R) ?? RxKeep(s, s.Same is { } same ? RxOnce(same, x, f) : PlainLiteral(new RString(x), f));

    /// <summary>A literal in a file that is not in UTF-8.</summary>
    /// <param name="bytes">One character for each byte.</param>
    [CompiledCode(6)]
    public static Value RxOnceIn(RxLitSite s, string bytes, string encoding, int f) =>
        Volatile.Read(ref s.R)
        ?? RxKeep(
            s,
            s.Same is { } same ? RxOnceIn(same, bytes, encoding, f) : PlainLiteral(new RString(Encoding.Latin1.GetBytes(bytes)) { Enc = REnc.Find(encoding) ?? REnc.Utf8 }, f)
        );

    /// <summary>A literal with interpolation.</summary>
    [CompiledCode(1)]
    public static Value RxDyn(Value[] parts, int f)
    {
        OrThrow(Texts(parts));
        var source = new RString(new byte[32], 0) { Enc = REnc.Ascii };
        REnc needed = null;
        foreach (var p in parts)
        {
            var part = StrOf(p);
            var enc = part.Enc;
            if ((f & NoEncoding) != 0 && enc != REnc.Binary)
            {
                if (!part.Ascii)
                    throw Err(CArgumentError, "/.../n has a non escaped non ASCII character in non ASCII-8BIT script");
                enc = REnc.Binary;
            }
            if (!part.Valid)
                throw BadRegexp("invalid multibyte character", part, 0);
            try
            {
                if (!IsPlain(part.Sp, enc) && NeededEncoding(RxText.Of(part).ToString(), enc) is { } e)
                {
                    if (needed != null && needed != e)
                        throw Err(CRegexpError, $"encoding mismatch in dynamic regexp : {needed.Label} and {e.Label}");
                    needed = e;
                }
            }
            catch (RxError e)
            {
                throw BadRegexp(e.Message, part, 0);
            }
            if (source.L == 0)
                source.Enc = enc;
            source.Append(part.Sp);
        }
        if (needed != null)
            source.Enc = needed;
        return Warned(RegexpLiteral(source, f));
    }

    /// <summary>The Regexp that String#match and match? use.</summary>
    static RRegexp PatternOf(Value v) =>
        v.O as RRegexp
        ?? (TryStr(v) is { } source ? Warned(NewRegexp(source, 0)) : throw NoPattern(v));

    static RubyError NoPattern(Value v) => Err(CTypeError, $"wrong argument type {Kind(v)} (expected Regexp)");

    static void NeedValid(RString s, int range = 0)
    {
        if ((range == 0 ? !s.Valid : range == 3) && s.Enc != REnc.Binary)
            throw Err(CArgumentError, $"invalid byte sequence in {s.Enc.Name}");
    }

    /// <summary>The text of s, after checking that r can be applied to it.</summary>
    internal static RxText TextFor(RRegexp r, RString s)
    {
        NeedFitting(r, s);
        return RxText.Of(s);
    }

    /// <param name="range">RangeForC, or 0</param>
    static void NeedFitting(RRegexp r, RString s, int range = 0)
    {
        if (!r.IsText)
            NeedValid(s, range);
        if (r.X == null)
            throw Err(CTypeError, "uninitialized Regexp");
        if (r.Enc != s.Enc && !((range == 0 ? s.Ascii : range == 1) && (r.Enc == REnc.Ascii || r.Enc.AsciiCompatible)))
        {
            if (!s.Enc.AsciiCompatible || r.IsFixed)
                throw Err(
                    EncErr("CompatibilityError"),
                    $"incompatible encoding regexp match ({r.Enc.Label} regexp with {s.Enc.Label} string)"
                );
            if ((r.Options & NoEncoding) != 0 && s.Enc != REnc.Binary)
                Warn($"historical binary regexp match /.../n against {s.Enc.Label} string");
        }
    }

    /// <summary>Checks that r can be applied to s, and says which encoding both have then.</summary>
    internal static REnc CommonEncoding(RRegexp r, RString s)
    {
        int range = s.RangeForC;
        NeedFitting(r, s, range);
        return r.IsFixed || range == 1 && r.Enc == REnc.Ascii ? r.Enc : s.Enc;
    }

    /// <summary>For C: the groups of a match in some bytes, or null.</summary>
    /// <param name="known">A String that these bytes may belong to. Then they are not copied.</param>
    /// <param name="global">Where \G matches.</param>
    /// <param name="here">Whether the match has to begin at start. If not, global has to be the same as start.</param>
    internal static unsafe int[] MatchInMemory(Rx x, byte* text, int length, REnc enc, RString known, int global, int start, bool here)
    {
        bool plain = enc.Kind == REnc.Shape8.Utf8;
        // an ASCII String has the encoding of the regexp here, mostly US-ASCII
        if (known?.B is { Length: > 0 } b && (known.Enc == enc || enc.AsciiCompatible && known.RangeForC == 1))
        {
            long before = text - (byte*)System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(b, 0); // C has the address, so it stays there
            bool ascii = known.Enc != enc;
            if (before >= 0 && before + length <= known.L && (plain || ascii || before + length == known.L))
                return In(plain || ascii ? RxText.Plain(b, (int)before + length) : RxText.Of(known), (int)before);
        }
        var copy = new ReadOnlySpan<byte>(text, length).ToArray();
        return In(plain ? RxText.Plain(copy, length) : RxText.Of(new RString(copy) { Enc = enc }), 0);

        int[] In(RxText all, int origin)
        {
            var g = here ? all.MatchAt(x, origin + start, origin, origin + global) : all.Search(x, origin + start, origin);
            if (g == null)
                return null;
            g = g[..(2 * (x.NG + 1))];
            for (int i = 0; i < g.Length; i++)
                if (g[i] >= 0)
                    g[i] -= origin;
            return g;
        }
    }

    public static RMatch RxMatch(RRegexp r, RString s, int from, bool set = true)
    {
        var text = TextFor(r, s);
        var g = from < 0 || from > s.L ? null : text.Match(r.X, from);
        var m = g == null ? null : new RMatch(r, s, g);
        if (set)
            lastM = m;
        return m;
    }

    /// <summary>A match that starts exactly there.</summary>
    static RMatch MatchAt(RRegexp r, RString s, int at, int from) => TextFor(r, s).MatchAt(r.X, at, 0, from) is { } g ? new(r, s, g) : null;

    /// <summary>For StringScanner: the groups of a match from a position on, or null.</summary>
    /// <param name="here">Whether it must start exactly there.</param>
    /// <param name="alone">Whether the text begins there for ^, \A, \b and lookbehind.</param>
    internal static int[] Scan(RRegexp r, RString s, int at, bool here, bool alone)
    {
        var text = TextFor(r, s);
        return here ? text.MatchAt(r.X, at, alone ? at : 0, at)
            : alone ? text.MatchRest(r.X, at)
            : text.Match(r.X, at);
    }

    static RRegexp ToRx(Value v) =>
        v.O as RRegexp
        ?? (v.O is RString s ? OfText(s.Settled) : throw NoPattern(v));

    static RRegexp OfText(RString s)
    {
        var r = NewRegexp(EscRx(s), 0);
        r.IsText = true;
        return r;
    }

    /// <summary>Regexp.escape</summary>
    static RString EscRx(RString s)
    {
        var o = new RString(new byte[s.L + 8], 0) { Enc = s.Ascii ? REnc.Ascii : s.Enc };
        if (!s.Enc.AsciiCompatible)
            return Transcoded(EscRx(Transcoded(s, REnc.Utf8)), s.Enc);
        for (int i = 0; i < s.L; )
        {
            int n = s.CharLen(i);
            if (n == 1)
            {
                byte c = s.B[i];
                int letter = " \n\t\r\f\v".IndexOf((char)c);
                if (letter >= 0)
                    o.Append([(byte)'\\', (byte)" ntrfv"[letter]]);
                else if (@".*?+^$|\()[]{}-#".Contains((char)c))
                    o.Append([(byte)'\\', c]);
                else
                    o.Append([c]);
            }
            else
                o.Append(s.B.AsSpan(i, n));
            i += n;
        }
        o.Touch();
        return o;
    }

    static RString Transcoded(RString s, REnc to) => (RString)Send(s, "encode", to).O;

    static string RxOpt(int f) => ((f & 4) != 0 ? "m" : "") + ((f & 1) != 0 ? "i" : "") + ((f & 2) != 0 ? "x" : "");

    /// <summary>The source with everything escaped that cannot be printed.</summary>
    /// <param name="shown">For a reader of UTF-8, who gets characters of other encodings by their code</param>
    static void Printable(RString o, ReadOnlySpan<byte> source, REnc enc, char end, bool shown)
    {
        var s = source.ToArray();
        for (int i = 0; i < s.Length; )
        {
            int n = enc.Len(s, i, s.Length, out bool ok);
            byte c = s[i];
            if (shown && ok && c >= 128 && enc != REnc.Binary && enc.Kind != REnc.Shape8.Utf8)
                o.Append(Encoding.ASCII.GetBytes(n == 1 ? $"\\x{c:X2}" : $"\\x{{{Convert.ToHexString(s, i, n)}}}"));
            else if (n > 1 || c >= 128 && ok && (enc != REnc.Binary || !shown))
                o.Append(s.AsSpan(i, n));
            else if (c == '\\' && i + 1 < s.Length)
            {
                n += enc.Len(s, i + 1, s.Length, out _);
                if (n == 2 && s[i + 1] == end && end == '/')
                    o.Append("\\/"u8);
                else
                    o.Append(s.AsSpan(i, n));
            }
            else if (c == end)
                o.Append([(byte)'\\', c]);
            else if (c is >= 32 and < 127 or >= 9 and <= 13)
                o.Append([c]);
            else
                o.Append(Encoding.ASCII.GetBytes($"\\x{c:X2}"));
            i += n;
        }
        o.Touch();
    }

    static RString RegexpInspect(RString source, REnc enc, int options)
    {
        var o = new RString(new byte[source.L + 8], 0) { Enc = enc.AsciiCompatible ? enc : REnc.Ascii };
        o.Append("/"u8);
        Printable(o, source.Sp, enc, '/', true);
        o.Append(Encoding.ASCII.GetBytes("/" + RxOpt(options) + ((options & NoEncoding) != 0 ? "n" : "")));
        o.Touch();
        return o;
    }

    /// <summary>Regexp#to_s: a source that is a group with options of its own, and nothing else, does not get another around it.</summary>
    static RString RxToS(RRegexp r)
    {
        var source = r.Source.Sp;
        int options = r.Options & EmbeddedOptions;
        for (int own = options; source.Length >= 4 && source.StartsWith("(?"u8); )
        {
            int i = 2,
                rest = own;
            static int Option(byte c) => c switch { (byte)'i' => 1, (byte)'x' => 2, (byte)'m' => 4, _ => 0 };
            for (; i < source.Length && Option(source[i]) is var on and not 0; i++)
                rest |= on;
            if (i < source.Length && source[i] == '-')
                for (i++; i < source.Length && Option(source[i]) is var off and not 0; i++)
                    rest &= ~off;
            if (i < source.Length && source[i] == ')')
            {
                options = own = rest;
                source = source[(i + 1)..];
                continue;
            }
            if (i < source.Length && source[i] == ':' && source[^1] == ')')
                try
                {
                    var inner = new RString(source[(i + 1)..^1].ToArray()) { Enc = r.Source.Enc };
                    NewRegexp(inner, rest);
                    source = inner.Sp;
                    options = rest;
                    break;
                }
                catch (RubyError) { }
            source = r.Source.Sp;
            options = r.Options & EmbeddedOptions;
            break;
        }
        var on1 = RxOpt(options);
        var off1 = string.Concat("mix".Where(c => !on1.Contains(c)));
        var o = new RString(new byte[source.Length + 16], 0) { Enc = r.Enc.AsciiCompatible ? r.Enc : REnc.Ascii };
        o.Append(Encoding.ASCII.GetBytes($"(?{on1}{(off1 == "" ? "" : "-" + off1)}:"));
        Printable(o, source, r.Enc, '/', false);
        o.Append(")"u8);
        o.Touch();
        return o;
    }

    static RRegexp Union(Value[] all)
    {
        all = Array.ConvertAll(all, v => v.O is RRegexp or RString or RSymbol ? v : TryConvert<RRegexp>(v, "to_regexp", "Regexp") ?? v);
        if (all.Length == 0)
            return MkRx("(?!)", 0);
        if (all.Length == 1)
            return ToRx(all[0].O is RSymbol y ? SymStr(y) : all[0].O is RRegexp ? all[0] : ToStr(all[0]));
        REnc needed = null,
            wide = null;
        bool ascii = false;
        static REnc Same(REnc known, REnc e) =>
            known == null || known == e ? e : throw Err(CArgumentError, $"incompatible encodings: {known.Label} and {e.Label}");
        var parts = new List<(RString Text, bool IsRegexp)>();
        foreach (var v in all)
        {
            var part = v.O is RRegexp r ? RxToS(r) : ToStr(v);
            var enc = v.O is RRegexp q ? q.Enc : part.Enc;
            if (!enc.AsciiCompatible)
                wide = Same(wide, enc);
            else if (v.O is RRegexp x ? x.IsFixed : !part.Ascii)
                needed = Same(needed, enc);
            else
                ascii = true;
            if (wide != null && ascii)
                throw Err(CArgumentError, $"ASCII incompatible encoding: {wide.Label}");
            if (wide != null && needed != null)
                throw Err(CArgumentError, $"incompatible encodings: {wide.Label} and {needed.Label}");
            parts.Add((part, v.O is RRegexp));
        }
        var source = new RString(new byte[64], 0) { Enc = REnc.Ascii };
        foreach (var (part, isRegexp) in parts)
        {
            if (source.L > 0)
                source.Append(wide == null ? "|"u8 : wide.Encode('|'));
            source.Append((isRegexp ? part : EscRx(part)).Sp);
        }
        source.Enc = wide ?? needed ?? REnc.Binary;
        return NewRegexp(source, 0);
    }

    /// <summary>The name of a group, in the encoding of the regexp. The pattern itself is in UTF-8.</summary>
    static Value GroupName(RRegexp r, string name) =>
        System.Text.Ascii.IsValid(name) || r.Enc.FromUtf8(Encoding.UTF8.GetBytes(name)) is not { } bytes ? V(name) : new RString(bytes) { Enc = r.Enc };

    static bool SameRegexp(RRegexp a, RRegexp b) =>
        a == b
        || a.IsFixed == b.IsFixed
            && (a.Options & EmbeddedOptions) == (b.Options & EmbeddedOptions)
            && a.Enc == b.Enc
            && a.Source.Sp.SequenceEqual(b.Source.Sp);

    // ---- timeouts, which Loupe counts as Stopwatch does and CRuby in nanoseconds

    /// <summary>For a timeout in seconds, or nil: how long that is, or 0 for no limit.</summary>
    static long TimeoutOf(Value v)
    {
        if (v.IsNil)
            return 0;
        if (!ClassOf(v).Is(CNumeric))
            throw Err(CTypeError, v.O is RString ? "no implicit conversion to float from string" : $"can't convert {Named(v)} into Float");
        double seconds = KernelFloat(v);
        if (seconds <= 0)
            throw Err(CArgumentError, $"invalid timeout: {Str(Send(v, "to_s"))}");
        return (long)Math.Clamp(seconds * Stopwatch.Frequency, 1, long.MaxValue / 4);
    }

    static Value TimeoutValue(long timeout) => timeout == 0 ? Nil : (double)timeout / Stopwatch.Frequency;

    /// <summary>Takes timeout: off the arguments; null if it isn't there. A Hash in braces is the argument for the options.</summary>
    static Value? TimeoutOption(ref Value[] a)
    {
        if (a.Length == 0 || a[^1].O is not RHash { IsKw: true } options)
            return null;
        a = a[..^1];
        Value? timeout = null;
        foreach (var (key, value) in options.Items())
            timeout = key.O == RSymbol.Get("timeout") ? value : throw Err(CArgumentError, $"unknown keyword: {Str(Inspect(key))}");
        return timeout;
    }

    static int RegexpOptions(Value v)
    {
        if (v.O is not RString s)
            return v.O == null && !v.IsFlo ? (int)v.N & (EmbeddedOptions | FixedEncoding | NoEncoding) : Truthy(v) ? 1 : 0;
        int options = 0;
        foreach (char c in s.ToString())
            options |= c switch
            {
                'i' => 1,
                'x' => 2,
                'm' => 4,
                _ => throw Err(CArgumentError, $"unknown regexp option: {s}"),
            };
        return options;
    }

    static void DefineRegexp()
    {
        CRegexp = Cl("Regexp", CObject);
        CMatch = Cl("MatchData", CObject);
        CRegexpError = Cl("RegexpError", CStandardError);
        CRegexp.K["IGNORECASE"] = 1L;
        CRegexp.K["EXTENDED"] = 2L;
        CRegexp.K["MULTILINE"] = 4L;
        CRegexp.K["FIXEDENCODING"] = (long)FixedEncoding;
        CRegexp.K["NOENCODING"] = (long)NoEncoding;
        var X = CRegexp;
        static RRegexp R(Value v) => v.O is RRegexp { X: not null } r ? r : throw Err(CTypeError, "uninitialized Regexp");
        static RRegexp Create(Value[] a)
        {
            var timeout = TimeoutOption(ref a);
            var r = Untimed(a);
            if (timeout is { IsNil: false } t)
                r.X = r.X.WithTimeout(TimeoutOf(t));
            return r;
        }
        static RRegexp Untimed(Value[] a)
        {
            if (a.Length is 0 or > 2)
                throw ArgErr(a.Length, "1..2");
            if (a[0].O is RRegexp given)
            {
                if (a.Length > 1)
                    Warn("flags ignored");
                return NewRegexp(R(given).Source, given.Options);
            }
            return Warned(NewRegexp(ToStr(a[0]), a.Length > 1 ? RegexpOptions(a[1]) : 0));
        }
        DK(X, "initialize", (s, b, a) =>
        {
            var r = (RRegexp)s.O;
            Fz(r);
            if (r.X != null)
                throw Err(CTypeError, "already initialized regexp");
            var made = Create(a);
            (r.X, r.Source, r.Enc, r.Options, r.IsFixed) = (made.X, made.Source, made.Enc, made.Options, made.IsFixed);
            return s;
        });
        X.M["initialize"].V = Vis.Private;
        FN create = (s, b, a) =>
        {
            var c = (RClass)s.O;
            RRegexp r;
            if (c.Find("initialize").Owner == CRegexp)
                (r = Create(a)).Frozen = false;
            else
            {
                r = new(null) { Enc = REnc.Binary, Frozen = false };
                r.Class = c;
                c.Find("initialize").CallN(r, b, a);
            }
            r.Class = c;
            return r;
        };
        DK(Sing(X), "new", create);
        DK(Sing(X), "compile", create);
        X.Allocator = c => new RRegexp(null) { Class = c, Enc = REnc.Binary, Frozen = false };
        var timeoutError = new RClass("Regexp::TimeoutError", CRegexpError);
        CRegexp.K["TimeoutError"] = timeoutError;
        D0(Sing(X), "timeout", s => TimeoutValue(Rx.DefaultTimeout));
        D1(Sing(X), "timeout=", (s, a) =>
        {
            Rx.DefaultTimeout = TimeoutOf(a);
            return a;
        });
        D0(X, "timeout", s => TimeoutValue(R(s).X.Timeout));
        DK(Sing(X), "linear_time?", (s, b, a) => Create(a).X.Linear);
        F1 escape = (s, a) => EscRx(a.O is RSymbol y ? SymStr(y) : ToStr(a));
        D1(Sing(X), "escape", escape);
        D1(Sing(X), "quote", escape);
        DN(Sing(X), "union", (s, b, a) =>
        {
            Value[] all = a.Length == 1 && TryAry(a[0]) is { } list ? list.ToArray() : a;
            var r = Union(all);
            if (all.Length != 1 || all[0].O != r)
                r.Frozen = false;
            return r;
        });
        DN(Sing(X), "last_match", (s, b, a) =>
            a.Length == 0 ? LastMatch
            : LastMatch.IsNil ? Nil
            : ((RMatch)lastM).Grp(GIdx((RMatch)lastM, a[0]))
        );
        D1(X, "=~", (s, a) =>
        {
            if (a.IsNil)
            {
                lastM = null;
                return Nil;
            }
            var m = RxMatch(R(s), Subj(a), 0);
            return m == null ? Nil : (long)m.CO(m.G[0]);
        });
        // text, position, where the search has started
        DA(X, "__match_at", 3, 3, (s, b, a) => MatchAt(R(s), Subj(a[0]), (int)a[1].N, (int)a[2].N) is { } m ? m : Nil);
        DN(X, "__match", (s, b, a) =>
        {
            if (a[0].IsNil)
            {
                lastM = null;
                return Nil;
            }
            var q = Subj(a[0]);
            long p = a.Length > 1 ? ToLong(a[1]) : 0;
            int n = q.Chars();
            if (p < 0)
                p += n;
            var m = p < 0 ? null : RxMatch(R(s), q, q.ByteOff((int)Math.Min(p, n))); // unlike match?
            if (m == null)
            {
                lastM = null;
                return Nil;
            }
            return m;
        });
        DA(X, "match?", 1, 2, (s, b, a) =>
        {
            long at = a.Length > 1 ? ToLong(a[1]) : 0;
            if (a[0].IsNil)
                return false;
            var q = Subj(a[0]);
            if (at != 0)
            {
                int n = q.Chars();
                if (at < 0)
                    at += n;
                if (at < 0 || at > n)
                    return false;
                at = q.ByteOff((int)at);
            }
            return RxMatch(R(s), q, (int)at, false) != null;
        });
        D1(X, "===", (s, a) => RegexpCaseEq((RRegexp)s.O, a));
        UseMatchOfCaller(X, "=~", "__match", "===");
        ReadMatchOfCaller(Sing(X), "last_match");
        D0(X, "source", s => new RString(R(s).Source.Sp.ToArray()) { Enc = R(s).Enc });
        D0(X, "options", s => (long)R(s).Options);
        D0(X, "casefold?", s => (R(s).Options & 1) != 0);
        D0(X, "encoding", s => ((RRegexp)s.O).Enc);
        D0(X, "fixed_encoding?", s => R(s).IsFixed);
        D0(X, "to_s", s => RxToS(R(s)));
        D0(X, "inspect", s => RegexpInspect(R(s).Source, R(s).Enc, R(s).Options));
        F1 eq = (s, a) => s.O == a.O || a.O is RRegexp { X: not null } q && SameRegexp(q, R(s));
        D1(X, "==", eq);
        D1(X, "eql?", eq);
        D0(X, "hash", s => (long)HashCode.Combine(R(s).X.Src, R(s).Options & EmbeddedOptions));
        D0(X, "names", s => new RArray(R(s).X.Names.Keys.Select(n => GroupName(R(s), n)).ToArray()));
        D0(X, "named_captures", s =>
        {
            var h = new RHash();
            foreach (var (k, l) in R(s).X.Names)
                h.Set(GroupName(R(s), k), new RArray(l.Select(i => (Value)(long)i).ToArray()));
            return h;
        });
        D0(X, "__net?", s => R(s).X.NetOK);
    }
}
