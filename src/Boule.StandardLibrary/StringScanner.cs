using System.Globalization;
using System.Numerics;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

public sealed class StringScannerObj(RClass c) : RObject(c)
{
    /// <summary>The String that the program gave, or null before initialize.</summary>
    public RString Whole;

    /// <summary>Whole as it was when the method began: see <see cref="RString.Settled"/>.</summary>
    public RString Text;
    public int Position,
        Before; // the position before the last match

    /// <summary>
    /// Whether ^, \A and lookbehind see the text before the position. Otherwise the text begins there for them.
    /// </summary>
    public bool FixedAnchor;

    public RRegexp Pattern; // of the last match, if it was one

    /// <summary>Whether the last match succeeded. If so, Groups has the start and the end of each group in Text, or -1.</summary>
    public bool Matched;
    public int[] Groups;

    /// <summary>
    /// How many groups there are, with the whole match. A match without a Regexp leaves the number of the Regexp before.
    /// </summary>
    public int Count;

    public int Rest => Text.L - Position;
    public bool AtEnd => Position >= Text.L;

    public void Forget()
    {
        Matched = false;
        Pattern = null;
    }

    public void MatchedPart(int from, int length)
    {
        Count = Math.Max(Count, 1);
        Groups = new int[2 * Count];
        Array.Fill(Groups, -1);
        (Groups[0], Groups[1]) = (from, from + length);
        Matched = true;
    }

    /// <summary>A part of the text, as far as it is there: the program may have changed it since the match.</summary>
    public Value Part(int from, int to) => from > Text.L ? Nil : new(Text.Sub(from, Math.Max(from, Math.Min(to, Text.L))));

    public Value Group(int i) => i < 0 || i >= Count || Groups[2 * i] < 0 ? Nil : Part(Groups[2 * i], Groups[2 * i + 1]);
}

/// <summary>StringScanner. It follows strscan.c.</summary>
static class StringScanner
{
    const int Shown = 5; // how many bytes inspect shows on each side

    static StringScannerObj Scanner(Value v)
    {
        var s = (StringScannerObj)v.O;
        if (s.Text != s.Whole || s.Text == null || RT.Threads)
            s.Text = s.Whole?.SettledAfter(s.Text);
        return s.Text != null ? s : throw Err(CArgumentError, "uninitialized StringScanner object");
    }

    /// <summary>Looks for a pattern at the position, or from there on.</summary>
    /// <param name="moves">Whether the position moves behind the match.</param>
    /// <param name="text">Whether the result is the text up to the end of the match, and not its length.</param>
    static Value Scan(Value self, Value pattern, bool moves, bool text, bool here)
    {
        var s = Scanner(self);
        s.Forget();
        if (s.Rest < 0)
            return Nil;
        int at = s.Position;
        if (pattern.O is RRegexp r)
        {
            s.Pattern = r;
            var groups = RT.Scan(r, s.Text, at, here, !s.FixedAnchor);
            s.Count = r.X.NG + 1;
            if (groups == null)
                return Nil;
            s.Groups = groups;
            s.Matched = true;
        }
        else
        {
            var part = ToStr(pattern);
            REnc.Need(s.Text, part);
            int found = here ? s.Text.Sp[at..].StartsWith(part.Sp) ? at : -1 : s.Text.Find(part, at);
            if (found < 0)
                return Nil;
            s.MatchedPart(found, part.L);
        }
        s.Before = at;
        int end = s.Groups[1];
        if (moves)
            s.Position = end;
        return text ? s.Part(at, end) : (long)(end - at);
    }

    /// <summary>Takes the next bytes as a match.</summary>
    static StringScannerObj Take(StringScannerObj s, int length)
    {
        s.Before = s.Position;
        s.MatchedPart(s.Position, length);
        s.Position += length;
        return s;
    }

    static Value ScanInteger(Value self, bool hex)
    {
        var s = Scanner(self);
        s.Forget();
        if (!s.Text.Enc.AsciiCompatible)
            throw Err(EncErr("CompatibilityError"), $"ASCII incompatible encoding: {s.Text.Enc.Label}");
        if (s.Rest <= 0)
            return Nil;
        var rest = s.Text.Sp[s.Position..];
        bool negative = rest[0] == '-';
        int from = negative || rest[0] == '+' ? 1 : 0;
        if (hex && rest.Length >= from + 3 && rest[from] == '0' && rest[from + 1] == 'x' && char.IsAsciiHexDigit((char)rest[from + 2]))
            from += 2;
        int to = from;
        while (to < rest.Length && (hex ? char.IsAsciiHexDigit((char)rest[to]) : char.IsAsciiDigit((char)rest[to])))
            to++;
        if (to == from)
            return Nil;
        var digits = System.Text.Encoding.ASCII.GetString(rest[from..to]);
        Value number;
        if (digits.Length <= 15)
        {
            long small = long.Parse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture);
            number = negative ? -small : small;
        }
        else
        {
            var big = BigInteger.Parse("0" + digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture);
            number = Big(negative ? -big : big);
        }
        Take(s, to);
        return number;
    }

    static int GroupNumber(StringScannerObj s, Value which)
    {
        if (which.O is RSymbol or RString)
        {
            var name = which.O is RString given ? given.ToString() : ToS(which);
            if (s.Pattern == null || !s.Pattern.X.Names.TryGetValue(name, out var numbers))
                throw Err(CIndexError, $"undefined group name reference: {name}");
            int last = numbers.FindLast(n => s.Groups[2 * n] >= 0);
            return last > 0 ? last : numbers[^1];
        }
        long i = ToLong(which);
        if (i < 0)
            i += s.Count;
        return i < 0 || i >= s.Count ? -1 : (int)i;
    }

    static string Dump(ReadOnlySpan<byte> bytes) => Str(Send(new(new RString(bytes.ToArray()) { Enc = REnc.Binary }), "dump"));

    static string Inspect(StringScannerObj s)
    {
        var name = s.Class.Real().Label;
        if (s.Whole == null)
            return $"#<{name} (uninitialized)>";
        s = Scanner(s);
        if (s.AtEnd)
            return $"#<{name} fin>";
        var before = s.Text.Sp[..s.Position];
        var after = s.Text.Sp[s.Position..];
        string left =
            before.Length == 0 ? ""
            : before.Length > Shown ? Dump([.. "..."u8, .. before[^Shown..]]) + " "
            : Dump(before) + " ";
        string right = after.Length > Shown ? Dump([.. after[..Shown], .. "..."u8]) : Dump(after);
        return $"#<{name} {s.Position}/{s.Text.L} {left}@ {right}>";
    }

    public static void Define()
    {
        var c = LibraryClass("StringScanner", CObject);
        c.Allocator = c => new StringScannerObj(c);
        var error = new RClass("StringScanner::Error", CStandardError);
        c.K["Error"] = error;
        if (!CObject.K.ContainsKey("ScanError"))
        {
            CObject.K["ScanError"] = error;
            Send(CObject, "deprecate_constant", RSymbol.Get("ScanError"));
        }
        c.K["Version"] = Frozen(new RString("3.1.6"));
        c.K["Id"] = Frozen(new RString("$Id$"));
        Send(c, "deprecate_constant", RSymbol.Get("Id"));
        D0(Sing(c), "must_C_version", s => s);

        DN(c, "initialize", (self, b, a) =>
        {
            var options = a.Length > 1 ? Options(ref a) : null;
            if (a.Length is 0 or > 2)
                throw ArgErr(a.Length, "1..2");
            var s = (StringScannerObj)self.O;
            s.FixedAnchor = options != null && options.Try(RSymbol.Get("fixed_anchor"), out var anchor) && Truthy(anchor);
            s.Whole = ToStrItself(a[0]);
            return Nil;
        });
        D1(c, "initialize_copy", (self, other) =>
        {
            if (other.O is not StringScannerObj from)
                throw Err(CTypeError, $"wrong argument type {Kind(other)} (expected StringScanner)");
            var s = (StringScannerObj)self.O;
            (s.Whole, s.Position, s.Before) = (from.Whole, from.Position, from.Before);
            (s.Matched, s.Groups, s.Count) = (from.Matched, from.Groups, from.Count);
            // like in CRuby, a copy knows neither the pattern nor fixed_anchor
            return self;
        });

        // the text and the position
        D0(c, "string", s => Scanner(s).Whole);
        D1(c, "string=", (self, a) =>
        {
            var s = (StringScannerObj)self.O;
            s.Whole = ToStrItself(a);
            s.Position = 0;
            s.Forget();
            return a;
        });
        D1(c, "concat", (s, a) =>
        {
            Send(Scanner(s).Whole, "<<", ToStrItself(a));
            return s;
        });
        Also(c, "concat", "<<");
        D0(c, "pos", s => (long)Scanner(s).Position);
        D1(c, "pos=", (self, a) =>
        {
            var s = Scanner(self);
            long i = ToLong(a);
            if (i < 0)
                i += s.Text.L;
            if (i < 0 || i > s.Text.L)
                throw Err(CRangeError, "index out of range");
            s.Position = (int)i;
            return i;
        });
        Also(c, "pos", "pointer");
        Also(c, "pos=", "pointer=");
        D0(c, "charpos", s => (long)Scanner(s).Text.CharIndex(Math.Min(Scanner(s).Position, Scanner(s).Text.L)));
        D0(c, "reset", self =>
        {
            var s = Scanner(self);
            s.Position = 0;
            s.Forget();
            return self;
        });
        D0(c, "terminate", self =>
        {
            var s = Scanner(self);
            s.Position = s.Text.L;
            s.Forget();
            return self;
        });
        D0(c, "unscan", self =>
        {
            var s = Scanner(self);
            if (!s.Matched)
                throw Err(error, "unscan failed: previous match record not exist");
            s.Position = s.Before;
            s.Forget();
            return self;
        });
        D0(c, "beginning_of_line?", self =>
        {
            var s = Scanner(self);
            return s.Position > s.Text.L ? Nil : s.Position == 0 || s.Text.B[s.Position - 1] == '\n';
        });
        Also(c, "beginning_of_line?", "bol?");
        D0(c, "eos?", s => Scanner(s).AtEnd);
        D0(c, "rest?", s => !Scanner(s).AtEnd);
        D0(c, "rest", s => Scanner(s).Part(Math.Min(Scanner(s).Position, Scanner(s).Text.L), Scanner(s).Text.L));
        D0(c, "rest_size", s => (long)Math.Max(0, Scanner(s).Rest));
        D0(c, "fixed_anchor?", s => Scanner(s).FixedAnchor);
        D0(c, "inspect", s => NameText.Text(Inspect((StringScannerObj)s.O)));

        // matching here
        D1(c, "scan", (s, a) => Scan(s, a, moves: true, text: true, here: true));
        D1(c, "match?", (s, a) => Scan(s, a, moves: false, text: false, here: true));
        D1(c, "skip", (s, a) => Scan(s, a, moves: true, text: false, here: true));
        D1(c, "check", (s, a) => Scan(s, a, moves: false, text: true, here: true));
        DA(c, "scan_full", 3, 3, (s, b, a) => Scan(s, a[0], Truthy(a[1]), Truthy(a[2]), here: true));

        // matching from here on
        D1(c, "scan_until", (s, a) => Scan(s, a, moves: true, text: true, here: false));
        D1(c, "exist?", (s, a) => Scan(s, a, moves: false, text: false, here: false));
        D1(c, "skip_until", (s, a) => Scan(s, a, moves: true, text: false, here: false));
        D1(c, "check_until", (s, a) => Scan(s, a, moves: false, text: true, here: false));
        DA(c, "search_full", 3, 3, (s, b, a) => Scan(s, a[0], Truthy(a[1]), Truthy(a[2]), here: false));

        // characters, bytes and numbers
        D0(c, "getch", self =>
        {
            var s = Scanner(self);
            s.Forget();
            return s.AtEnd ? Nil : Take(s, Math.Min(s.Text.CharLen(s.Position), s.Rest)).Group(0);
        });
        D0(c, "get_byte", self =>
        {
            var s = Scanner(self);
            s.Forget();
            return s.AtEnd ? Nil : Take(s, 1).Group(0);
        });
        D0(c, "scan_byte", self =>
        {
            var s = Scanner(self);
            s.Forget();
            return s.AtEnd ? Nil : (long)s.Text.B[Take(s, 1).Before];
        });
        D0(c, "peek_byte", s => Scanner(s).AtEnd ? Nil : (long)Scanner(s).Text.B[Scanner(s).Position]);
        D1(c, "peek", (self, a) =>
        {
            var s = Scanner(self);
            long length = ToLong(a);
            if (s.AtEnd)
                return s.Part(s.Text.L, s.Text.L);
            if (length < 0)
                throw Err(CArgumentError, "negative string size (or size too big)");
            return s.Part(s.Position, s.Position + (int)Math.Min(length, s.Rest));
        });
        D0(c, "scan_base10_integer", s => ScanInteger(s, hex: false));
        D0(c, "scan_base16_integer", s => ScanInteger(s, hex: true));
        c.M["scan_base10_integer"].V = c.M["scan_base16_integer"].V = Vis.Private;

        // the last match
        D0(c, "matched?", s => Scanner(s).Matched);
        D0(c, "matched", s => Scanner(s) is { Matched: true } m ? m.Group(0) : Nil);
        D0(c, "matched_size", s => Scanner(s) is { Matched: true } m ? (long)(m.Groups[1] - m.Groups[0]) : Nil);
        D0(c, "pre_match", s => Scanner(s) is { Matched: true } m ? m.Part(0, m.Groups[0]) : Nil);
        D0(c, "post_match", s => Scanner(s) is { Matched: true } m ? m.Part(m.Groups[1], m.Text.L) : Nil);
        D0(c, "size", s => Scanner(s) is { Matched: true } m ? (long)m.Count : Nil);
        D1(c, "[]", (s, a) => Scanner(s) is { Matched: true } m ? m.Group(GroupNumber(m, a)) : Nil);
        DN(c, "values_at", (s, b, a) =>
            Scanner(s) is { Matched: true } m ? new RArray([.. a.Select(x => m.Group(GroupNumber(m, x)))]) : Nil
        );
        D0(c, "captures", s =>
            Scanner(s) is { Matched: true } m ? new RArray([.. Enumerable.Range(1, m.Count - 1).Select(m.Group)]) : Nil
        );
        D0(c, "named_captures", self =>
        {
            var s = Scanner(self);
            var all = new RHash();
            foreach (var (name, numbers) in s.Pattern?.X.Names ?? [])
            {
                var key = Frozen(new RString(name));
                key.Enc = REnc.Binary; // like in CRuby
                all.Set(key, s.Matched ? s.Group(numbers.FindLast(n => s.Groups[2 * n] >= 0) is > 0 and var n ? n : numbers[^1]) : Nil);
            }
            return all;
        });
    }
}
