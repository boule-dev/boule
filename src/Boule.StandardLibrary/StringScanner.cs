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

    /// <summary>Where a character begins in a text with these bytes, length and encoding: to look from there on, and not from the start.</summary>
    public (byte[] Bytes, int Length, REnc Encoding, int At) Boundary;

    /// <summary>
    /// Whether ^, \A and lookbehind see the text before the position. Otherwise the text begins there for them.
    /// </summary>
    public bool FixedAnchor;

    public RRegexp Pattern; // of the last match, if it was one

    /// <summary>Whether the last match succeeded. If so, Groups has the start and the end of each group in Text, or -1.</summary>
    public bool Matched;
    public int[] Groups;

    /// <summary>
    /// How many groups there are, with the whole match. Before strscan 3.1.9, a match without a Regexp leaves the number of the Regexp before.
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
        Count = StringScanner.Newer ? 1 : Math.Max(Count, 1);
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

    /// <summary>Whether a gem is in use that is newer than 3.1.8. The methods do then what they do in 3.2.1.</summary>
    internal static bool Newer;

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
        bool within = Newer && s.Text.Enc != REnc.Utf8 && !s.Text.OneByte && IsWithinCharacter(s, at); // no match begins within a character
        if (pattern.O is RRegexp r)
        {
            s.Pattern = r;
            if (within)
                TextFor(r, s.Text); // the same errors
            var groups = within ? null : RT.Scan(r, s.Text, at, here, !s.FixedAnchor);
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
            int found =
                within ? -1
                : here ? s.Text.Sp[at..].StartsWith(part.Sp) ? at : -1
                : Find(s.Text, part, at);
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

    static bool IsWithinCharacter(StringScannerObj s, int at)
    {
        var text = s.Text;
        if (s.Boundary.Bytes != text.B || s.Boundary.Length != text.L || s.Boundary.Encoding != text.Enc || s.Boundary.At > at)
        {
            text.Share(); // who changes bytes then takes another buffer
            s.Boundary = (text.B, text.L, text.Enc, 0);
        }
        int from = s.Boundary.At;
        s.Boundary.At = from + text.Enc.CharacterStart(text.Sp[from..], at - from);
        return s.Boundary.At != at;
    }

    /// <summary>First position from at on where a text is, or -1. Before 3.1.9, that may be within a character.</summary>
    static int Find(RString text, RString part, int at)
    {
        int unit = part.L > 1 && part.L < text.L - at ? text.Enc.MinLength : 1;
        for (int from = at; from <= text.L; )
        {
            int found = text.Sp[from..].IndexOf(part.Sp);
            if (found < 0)
                return -1;
            found += from;
            int head =
                (found - at) % unit is > 0 and var over ? found - over + unit
                : Newer ? NextHead(text, at, found)
                : found;
            if (head == found)
                return found;
            from = head;
        }
        return -1;
    }

    /// <summary>The first position from i on where a character begins, as seen from start</summary>
    static int NextHead(RString text, int start, int i)
    {
        if (text.OneByte)
            return i;
        int head = start + text.Enc.CharacterStart(text.Sp[start..], i - start);
        return head < i ? head + text.CharLen(head) : head;
    }

    /// <summary>The number of characters before the position. Each byte of one that it is within counts as one.</summary>
    static long CharacterPosition(StringScannerObj s)
    {
        int at = Math.Min(s.Position, s.Text.L);
        return (s.Text.OnBoundary(at) ? s.Text : s.Text.Sub(0, at)).CharIndex(at);
    }

    /// <summary>A group as String#to_i reads it, but nil if it begins with no digit.</summary>
    static Value IntegerAt(StringScannerObj s, Value which, int radix)
    {
        int i = s.Matched ? GroupNumber(s, which) : -1;
        if (s.Group(i).O is not RString { L: > 0 } group)
            return Nil;
        var text = group.Sp;
        int at = 0;
        while (at < text.Length && text[at] is (byte)' ' or >= (byte)'\t' and <= (byte)'\r')
            at++;
        bool negative = at < text.Length && text[at] == '-';
        if (negative || at < text.Length && text[at] == '+')
            at++;
        if (at == text.Length)
            return Nil;
        if (text[at] == '0' && at + 1 < text.Length)
        {
            int prefix = (text[at + 1] | 0x20) switch
            {
                'x' => 16,
                'b' => 2,
                'o' => 8,
                'd' => 10,
                _ => 0,
            };
            if (prefix != 0 && (radix <= 0 || prefix == radix))
            {
                at += 2;
                radix = prefix;
            }
            else if (radix <= 0)
                radix = 8;
        }
        radix = radix is 0 or -1 ? 10 : Math.Abs(radix);
        if (radix is 1 or > 36)
            throw Err(CArgumentError, $"invalid radix {radix}");
        if (at == text.Length)
            return Nil;
        int end = at;
        while (end < text.Length && (IsDigit(text[end], radix) || text[end] == '_' && end > at && text[end - 1] != '_'))
            end++;
        if (end == at)
            return at > 0 ? 0L : Nil;
        var number = ParseInteger(new RString(text[at..end].ToArray()), radix, strict: false).Value;
        return negative ? Send(number, "-@") : number;
    }

    static bool IsDigit(byte c, int radix) =>
        (char.IsAsciiDigit((char)c) ? c - '0' : char.IsAsciiLetter((char)c) ? (c | 0x20) - 'a' + 10 : radix) < radix;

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
        Newer = c.K["Version"].O.ToString() is not ("3.1.6" or "3.1.7" or "3.1.8");
        var error = new RClass("StringScanner::Error", CStandardError);
        c.K["Error"] = error;
        if (!Newer)
        {
            if (!CObject.K.ContainsKey("ScanError"))
            {
                CObject.K["ScanError"] = error;
                Send(CObject, "deprecate_constant", RSymbol.Get("ScanError"));
            }
            c.K["Id"] = Frozen(new RString("$Id$"));
            Send(c, "deprecate_constant", RSymbol.Get("Id"));
        }
        D0(Sing(c), "must_C_version", s => s);

        DN(c, "initialize", (self, b, a) =>
        {
            var options = a.Length > 1 ? Options(ref a) : null;
            if (a.Length is 0 or > 2)
                throw ArgErr(a.Length, "1..2");
            var s = (StringScannerObj)self.O;
            s.FixedAnchor = options != null && options.Try(RSymbol.Get("fixed_anchor"), out var anchor) && Truthy(anchor);
            s.Whole = ToStrItself(a[0]);
            if (Newer)
            {
                s.Position = 0;
                s.Forget();
            }
            return self;
        });
        D1(c, "initialize_copy", (self, other) =>
        {
            if (other.O is not StringScannerObj from)
                throw Err(CTypeError, $"wrong argument type {Kind(other)} (expected StringScanner)");
            var s = (StringScannerObj)self.O;
            (s.Whole, s.Position, s.Before) = (from.Whole, from.Position, from.Before);
            (s.Matched, s.Groups, s.Count) = (from.Matched, from.Groups, from.Count);
            if (Newer) // before, a copy knows neither of these in CRuby
                (s.Pattern, s.FixedAnchor) = (from.Pattern, from.FixedAnchor);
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
        D0(c, "charpos", s => CharacterPosition(Scanner(s)));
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
        D0(c, "matched_size", s =>
            Scanner(s) is not { Matched: true } m ? Nil
            : !Newer ? (long)(m.Groups[1] - m.Groups[0])
            : m.Group(0).O is RString matched ? (long)matched.L // the program may have made the text shorter
            : Nil
        );
        D0(c, "pre_match", s => Scanner(s) is { Matched: true } m ? m.Part(0, m.Groups[0]) : Nil);
        D0(c, "post_match", s => Scanner(s) is { Matched: true } m ? m.Part(m.Groups[1], m.Text.L) : Nil);
        D0(c, "size", s => Scanner(s) is { Matched: true } m ? (long)m.Count : Nil);
        D1(c, "[]", (s, a) => Scanner(s) is { Matched: true } m ? m.Group(GroupNumber(m, a)) : Nil);
        if (Newer)
            DA(c, "integer_at", 1, 2, (s, b, a) =>
            {
                int radix = a.Length > 1 ? ToInt(a[1]) : 10;
                return IntegerAt(Scanner(s), a[0], radix);
            });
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
