// Onigmo-compatible backtracking regex over UTF-8 bytes. Pattern -> AST -> bytecode -> (interpreter | IL once hot).
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Boule.Loupe;

public sealed class RxError(string m) : Exception(m);

/// <summary>A match took longer than the timeout.</summary>
public sealed class RxTimeout() : Exception("regexp match timeout");

public sealed class CSet
{
    public ulong A0,
        A1;
    public int[] R = []; // R: sorted [lo,hi] pairs covering everything, ASCII duplicated into A0/A1

    /// <summary>The characters of [[:alpha:]] and [[:digit:]] in Unicode.</summary>
    public static CSet Letters => field ??= UnicodeProperties.Bracket("alpha");
    public static CSet Digits => field ??= UnicodeProperties.Bracket("digit");

    public static CSet Of(IEnumerable<(int, int)> rs)
    {
        var l = rs.Where(x => x.Item1 <= x.Item2).OrderBy(x => x.Item1).ToList();
        var o = new List<int>();
        foreach (var (a, b) in l)
        {
            if (o.Count > 0 && a <= o[^1] + 1)
                o[^1] = Math.Max(o[^1], b);
            else
            {
                o.Add(a);
                o.Add(b);
            }
        }
        var c = new CSet { R = o.ToArray() };
        for (int i = 0; i < 128; i++)
            if (c.Bin(i))
            {
                if (i < 64)
                    c.A0 |= 1UL << i;
                else
                    c.A1 |= 1UL << (i - 64);
            }
        return c;
    }

    bool Bin(int c)
    {
        int lo = 0,
            hi = R.Length / 2 - 1;
        while (lo <= hi)
        {
            int m = (lo + hi) >> 1;
            if (c < R[2 * m])
                hi = m - 1;
            else if (c > R[2 * m + 1])
                lo = m + 1;
            else
                return true;
        }
        return false;
    }

    public bool Has(int c) => (uint)c < 128 ? ((c < 64 ? A0 : A1) >> (c & 63) & 1) != 0 : Bin(c);

    public IEnumerable<(int, int)> Rs()
    {
        for (int i = 0; i < R.Length; i += 2)
            yield return (R[i], R[i + 1]);
    }

    // the large ones come from UnicodeProperties and are used again
    CSet not,
        fold;

    public CSet Not() => not ??= Inverted();

    CSet Inverted()
    {
        var o = new List<(int, int)>();
        int p = 0;
        foreach (var (a, b) in Rs())
        {
            if (a > p)
                o.Add((p, a - 1));
            p = b + 1;
        }
        if (p <= 0x10FFFF)
            o.Add((p, 0x10FFFF));
        return Of(o);
    }

    public CSet Or(CSet x) => Of(Rs().Concat(x.Rs()));

    public CSet And(CSet x) => Not().Or(x.Not()).Not();

    public bool Ascii => R.Length == 0 || R[^1] < 128;

    public CSet Fold() => fold ??= Folded();

    /// <summary>The same for a class in brackets.</summary>
    /// <param name="crossing">
    /// The characters that also stand for those on the other side of the end of ASCII, such as s for U+017F. In CRuby those of \w and [[:ascii:]]
    /// do not.
    /// </param>
    public CSet Fold(CSet crossing)
    {
        if (ReferenceEquals(crossing, this))
            return Fold();
        var wrong = new List<(int, int)>();
        foreach (int c in crossingFolds)
            if (!Has(c) && !RxP.Folds(c).Any(x => Has(x) && (x < 128 == c < 128 || crossing.Has(x))))
                wrong.Add((c, c));
        return wrong.Count == 0 ? Fold() : Fold().And(Of(wrong).Not());
    }

    static readonly int[] crossingFolds = ['K', 'k', 0x212A, 'S', 's', 0x17F];

    CSet Folded()
    {
        var o = Rs().ToList();
        if (o.Sum(r => r.Item2 - r.Item1 + 1) < 1000)
            foreach (var (a, b) in Rs())
                for (int i = a; i <= b; i++)
                    foreach (var f in RxP.Folds(i))
                        o.Add((f, f));
        else
            foreach (var (c, others) in RxP.AllFolds)
                if (Has(c))
                    foreach (int f in others)
                        if (!Has(f))
                            o.Add((f, f));
        return Of(o);
    }

    public static CSet Digit = Of([('0', '9')]),
        Word = Of([('0', '9'), ('a', 'z'), ('A', 'Z'), ('_', '_')]),
        Space = Of([(9, 13), (32, 32)]),
        Hex = Of([('0', '9'), ('a', 'f'), ('A', 'F')]),
        None = Of([]),
        All = Of([(0, 0x10FFFF)]),
        NoNL = Of([(0, 9), (11, 0x10FFFF)]);
    public static CSet UWord => UnicodeProperties.Word;

    /// <summary>Only its ASCII characters</summary>
    public CSet InAscii() => And(ascii);

    static readonly CSet ascii = Of([(0, 127)]);
}

abstract class RN
{
    public virtual int Min => 0;
}

sealed class RLit(byte[] b, int ch) : RN
{
    public byte[] B = b;
    public int Ch = ch;
    public override int Min => B.Length;
}

sealed class RSet(CSet s) : RN
{
    public CSet S = s;
    public override int Min => 1;
}

sealed class RCat(List<RN> l) : RN
{
    public List<RN> L = l;
    public override int Min => L.Sum(x => x.Min);
}

sealed class RAlt(List<RN> l) : RN
{
    public List<RN> L = l;
    public override int Min => L.Min(x => x.Min);
}

sealed class RRep(RN x, int lo, int hi, int mode) : RN
{
    public RN X = x;
    public int Lo = lo,
        Hi = hi,
        Mode = mode;
    public override int Min => Math.Min(1000, X.Min * Math.Min(Lo, 1000));
} /*0 greedy 1 lazy 2 possessive*/

sealed class RGrp(int n, RN x) : RN
{
    public int N = n;
    public RN X = x;
    public override int Min => X.Min;
}

sealed class RLook(RN x, int k) : RN
{
    public RN X = x;
    public int K = k;
} /*0 (?= 1 (?! 2 (?<= 3 (?<! 4 (?>*/

sealed class RAnc(char k) : RN
{
    public char K = k;
}

sealed class RRef(object id, bool ic, int? level = null) : RN
{
    public object Id = id;
    public bool IC = ic;

    /// <summary>For \k<name+1>: the group as captured that many levels of recursion further in</summary>
    public int? Level = level;
    public int[] Ns;
}

sealed class RCall(object id) : RN
{
    public object Id = id;
}

sealed class RCond(object id, RN a, RN b) : RN
{
    public bool TooMany; // alternatives; an unknown group is reported first
    public object Id = id;
    public RN A = a,
        B = b;
    public override int Min => Math.Min(A.Min, B.Min);
}

sealed class RAbs(RN x) : RN
{
    public RN X = x;
}

/// <summary>
/// What bytes written as \xE3 mean in a pattern: the code point of the character they encode, NeedsMore if they are only the start
/// of one, or Invalid.
/// </summary>
public delegate int RxBytes(ReadOnlySpan<byte> bytes);

sealed class RxP
{
    public const int NeedsMore = -1,
        Invalid = -2;

    static int Utf8(ReadOnlySpan<byte> bytes) =>
        Rune.DecodeFromUtf8(bytes, out var c, out _) switch
        {
            OperationStatus.Done => c.Value,
            OperationStatus.NeedMoreData => NeedsMore,
            _ => Invalid,
        };

    readonly int[] s;
    int p;
    bool ic,
        ml,
        ex;
    public int NG;
    public readonly Dictionary<string, List<int>> Names = new();
    readonly bool named; // then ( ) does not capture
    readonly RxBytes bytes;

    /// <summary>(?a) is 'a', (?u) is 'u', and (?d), the default, is 'd'.</summary>
    char range = 'd';

    /// <summary>Whether the pattern has a group without a name, or refers to one by its number</summary>
    public bool Numbered;
    public bool Refers; // to what a group captured, so that a round of a loop can depend on the one before it

    static class FT
    {
        public static readonly Dictionary<int, int[]> T;

        static FT()
        {
            T = Mk();
        }
    }

    static Dictionary<int, int[]> Mk()
    {
        var g = new Dictionary<int, List<int>>();
        for (int i = 0; i < 0x1E944; i++)
        {
            if (i is >= 0xD800 and < 0xE000)
                continue;
            var r = new Rune(i);
            if (
                !Rune.IsLetter(r)
                && i is not (0x345 or >= 0x2160 and <= 0x217f or >= 0x24b6 and <= 0x24e9)
            )
                continue;
            int k = Rune.ToLowerInvariant(Rune.ToUpperInvariant(r)).Value;
            if (i == 0x17f)
                k = 's';
            if (i == 0x212a)
                k = 'k';
            if (i == 0x3c2)
                k = 0x3c3;
            if (!g.TryGetValue(k, out var l))
                g[k] = l = new();
            l.Add(i);
        }
        var d = new Dictionary<int, int[]>();
        foreach (var l in g.Values)
            if (l.Count > 1)
                foreach (var c in l)
                    d[c] = l.Where(z => z != c).ToArray();
        // two characters for the same text, and letters of Unicode 17 that .NET may not know
        (int, int)[] more = [(0x390, 0x1FD3), (0x3B0, 0x1FE3), (0xFB05, 0xFB06), (0xA7CE, 0xA7CF), (0xA7D2, 0xA7D3), (0xA7D4, 0xA7D5)];
        foreach (var (one, other) in more.Concat(Enumerable.Range(0x16EA0, 25).Select(c => (c, c + 27))))
            (d[one], d[other]) = ([other], [one]);
        return d;
    }

    /// <summary>The characters that have others for upper and lower case, and those</summary>
    public static Dictionary<int, int[]> AllFolds => FT.T;

    /// <summary>For most patterns, so that they need not wait until FT has looked at all characters</summary>
    static readonly int[][] asciiFolds =
    [
        .. Enumerable
            .Range(0, 128)
            .Select(c =>
                (char)c switch
                {
                    'K' or 'k' => [c ^ 32, 0x212A], // KELVIN SIGN
                    'S' or 's' => [c ^ 32, 0x17F], // LATIN SMALL LETTER LONG S
                    var x => char.IsAsciiLetter(x) ? [c ^ 32] : (int[])[],
                }
            ),
    ];

    public static int[] Folds(int c)
    {
        if (c < 128)
            return asciiFolds[c];
        return FT.T.TryGetValue(c, out var f) ? f : [];
    }

    public RxP(string src, int fl, RxBytes bytes = null, bool named = false)
    {
        this.bytes = bytes ?? Utf8;
        this.named = named;
        s = src.EnumerateRunes().Select(r => r.Value).ToArray();
        ic = (fl & 1) != 0;
        ex = (fl & 2) != 0;
        ml = (fl & 4) != 0;
    }

    int Pk(int o = 0) => p + o < s.Length ? s[p + o] : -1;

    bool Eat(int c)
    {
        if (Pk() == c)
        {
            p++;
            return true;
        }
        return false;
    }

    bool Is(string t)
    {
        for (int i = 0; i < t.Length; i++)
            if (Pk(i) != t[i])
                return false;
        p += t.Length;
        return true;
    }

    public RN Parse()
    {
        var r = Alt();
        if (p < s.Length)
            throw new RxError("unmatched close parenthesis");
        return r;
    }

    RN Alt()
    {
        bool a = ic,
            b = ml,
            c = ex;
        char d = range;
        var l = new List<RN> { Cat() };
        while (Eat('|'))
            l.Add(Cat());
        (ic, ml, ex, range) = (a, b, c, d);
        return l.Count == 1 ? l[0] : new RAlt(l);
    }

    static byte[] U8(int c)
    {
        if (c is >= 0xD800 and < 0xE000)
            return [(byte)(0xE0 | c >> 12), (byte)(0x80 | c >> 6 & 63), (byte)(0x80 | c & 63)];
        Span<byte> b = stackalloc byte[4];
        int n = new Rune(c).EncodeToUtf8(b);
        return b[..n].ToArray();
    }

    RN Ch(int c) =>
        ic && Folds(c).Length > 0 ? new RSet(CSet.Of([(c, c)]).Fold()) : new RLit(U8(c), 1);

    RN Cat()
    {
        var l = new List<RN>();
        while (p < s.Length && Pk() != '|' && Pk() != ')')
        {
            if (ex)
            {
                if (Pk() is ' ' or '\n' or '\t' or '\r' or '\f' or '\v')
                {
                    p++;
                    continue;
                }
                if (Pk() == '#')
                {
                    while (p < s.Length && s[p] != '\n')
                        p++;
                    continue;
                }
            }
            var a = Atom();
            if (a == null)
                continue;
            if (before != null)
                l.AddRange(before);
            before = null;
            a = Quant(a);
            l.Add(a);
        }
        var o = new List<RN>();
        foreach (var x in l)
            if (x is RLit y && o.Count > 0 && o[^1] is RLit z)
                o[^1] = new RLit([.. z.B, .. y.B], z.Ch + y.Ch);
            else
                o.Add(x);
        return o.Count == 1 ? o[0] : new RCat(o);
    }

    IEnumerable<RN> before; // the characters of \u{...} before the last

    RN Quant(RN a)
    {
        for (; ; )
        {
            if (ex)
                while (Pk() is ' ' or '\n' or '\t')
                    p++;
            int lo,
                hi;
            bool iv = false;
            int sv = p;
            if (Eat('*'))
            {
                lo = 0;
                hi = -1;
            }
            else if (Eat('+'))
            {
                lo = 1;
                hi = -1;
            }
            else if (Eat('?'))
            {
                lo = 0;
                hi = 1;
            }
            else if (Pk() == '{')
            {
                p++;
                int d = Num(),
                    e;
                if (Eat(','))
                {
                    e = Num();
                    if (d < 0 && e < 0 || !Eat('}'))
                    {
                        p = sv;
                        return a;
                    }
                    hi = e < 0 ? -1 : e;
                }
                else
                {
                    if (d < 0 || !Eat('}'))
                    {
                        p = sv;
                        return a;
                    }
                    hi = d;
                }
                lo = Math.Max(d, 0);
                if (lo > 100000 || hi > 100000)
                    throw new RxError("too big number for repeat range");
                iv = true;
            }
            else
                return a;
            int mode = 0;
            if (iv && hi == lo && Pk() == 63)
            {
                p++;
                a = new RRep(new RRep(a, lo, hi, 0), 0, 1, 0);
                continue;
            }
            if (Eat('?'))
                mode = 1;
            else if (!iv && Eat('+'))
                mode = 2;
            if (hi >= 0 && lo > hi)
                throw new RxError("upper is smaller than lower in repeat range");
            if (lo == 1 && hi == 1)
                continue;
            if (a is RAnc)
            {
                if (lo == 0)
                {
                    a = new RRep(a, lo, 1, mode);
                }
                continue;
            }
            a = Repeat(a, lo, hi, mode);
        }
    }

    static readonly string[] operators = ["?", "*", "+", "??", "*?", "+?"];

    /// <summary>
    /// What CRuby makes of (?:a?)* and the like, by the numbers of the inner and the outer operator: the inner one alone (-), another
    /// operator, both as they are (=), or (?:a+)?? (!).
    /// </summary>
    static readonly string[][] nested =
    [
        ["-", "*", "*", "??", "*?", "="],
        ["-", "-", "-", "!", "!", "-"],
        ["*", "*", "-", "=", "!", "-"],
        ["-", "*?", "*?", "-", "*?", "*?"],
        ["-", "-", "-", "-", "-", "-"],
        ["=", "=", "=", "*?", "*?", "-"],
    ];

    static int Operator(int lo, int hi, int mode) =>
        mode == 2 ? -1
        : (lo, hi) switch
        {
            (0, 1) => 3 * mode,
            (0, -1) => 3 * mode + 1,
            (1, -1) => 3 * mode + 2,
            _ => -1,
        };

    RN withOptions; // the last group with options. A repetition of it stays apart from one inside, as another Regexp in #{} needs it

    RN Repeat(RN x, int lo, int hi, int mode)
    {
        if (x is not RRep y || x == withOptions || Operator(y.Lo, y.Hi, y.Mode) is not (>= 0 and var inner))
            return new RRep(x, lo, hi, mode);
        int outer = Operator(lo, hi, mode);
        if (outer < 0)
            return new RRep(x, lo, hi > 1 && mode == 0 && inner is (1 or 2) ? Math.Max(lo, 1) : hi, mode);
        var made = nested[inner][outer];
        if (made == "-")
            Warn($"regular expression has redundant nested repeat operator '{operators[inner]}'");
        else if (made != "=")
            Warn(
                $"nested repeat operator '{operators[inner]}' and '{operators[outer]}' was replaced with "
                    + $"'{(made == "!" ? "+ and ??" : made)}' in regular expression"
            );
        return made switch
        {
            "-" => x,
            "=" => new RRep(x, lo, hi, mode),
            "!" => new RRep(new RRep(y.X, 1, -1, 0), 0, 1, 1),
            _ => new RRep(y.X, 0, made[0] == '?' ? 1 : -1, made.Length - 1),
        };
    }

    int Num()
    {
        int st = p,
            v = 0;
        while (Pk() is >= '0' and <= '9')
            v = Math.Min(1000000, v * 10 + s[p++] - '0');
        return p == st ? -1 : v;
    }

    string Until(int c)
    {
        var b = new StringBuilder();
        while (p < s.Length && s[p] != c)
            b.Append(new Rune(s[p++]).ToString());
        if (!Eat(c))
            throw new RxError("invalid character property name {" + b + "}");
        return b.ToString();
    }

    static bool IsDigit(int c) => c is >= '0' and <= '9';

    static RxError BadName(string name) => new($"invalid group name <{name}>");

    RxError BadNameFrom(int start) => BadName(string.Concat(s[start..].Select(x => new Rune(x))));

    /// <summary>The name of a group between &lt; or ' and its counterpart.</summary>
    /// <param name="level">For \k and conditions: receives n for a name that ends in +n or -n.</param>
    /// <returns>A string, or an int for a number that is not relative</returns>
    object Name(int open, bool reference, Action<int> level = null)
    {
        int close = open == '<' ? '>' : '\'',
            start = p;
        var b = new StringBuilder();
        while (Pk() >= 0 && Pk() != close && Pk() != ')' && !(level != null && b.Length > 0 && Pk() is '+' or '-'))
            b.Append(new Rune(s[p++]).ToString());
        var name = b.ToString();
        if (name == "")
            throw new RxError("group name is empty");
        if (level != null && Pk() is '+' or '-')
        {
            int sign = s[p++] == '-' ? -1 : 1;
            int n = Num();
            if (n < 0)
                throw BadNameFrom(start);
            level(sign * n);
        }
        if (!Eat(close))
            throw level != null ? BadNameFrom(start) : BadName(name);
        if (!IsDigit(name[0]) && name[0] != '-')
            return name;
        if (!reference || !int.TryParse(name, out int number) || number == 0)
            throw level != null ? BadNameFrom(start) : BadName(name);
        if (number < 0 && (number += NG + 1) <= 0)
            throw new RxError("invalid backref number/name");
        return Number(number);
    }

    object Number(int n)
    {
        if (named)
            throw new RxError("numbered backref/call is not allowed. (use name)");
        Numbered = true;
        return n;
    }

    RN Atom()
    {
        int c = s[p++];
        switch (c)
        {
            case '.':
                return new RSet(ml ? CSet.All : CSet.NoNL);
            case '^':
                return new RAnc('^');
            case '$':
                return new RAnc('$');
            case '[':
            {
                var (k, crossing, not) = Cls();
                if (ic)
                    k = k.R is [var one, var same] && one == same && !not ? k.Fold() : k.Fold(crossing); // one character is a literal
                return new RSet(not ? k.Not() : k);
            }
            case '(':
                return Grp();
            case '\\':
                return Esc();
            case '*':
            case '+':
            case '?':
                throw new RxError("target of repeat operator is not specified");
            default:
                if (c == ']' && p > 1)
                    Warn("regular expression has ']' without escape");
                return Ch(c);
        }
    }

    RN Grp()
    {
        RN Close(RN x)
        {
            if (!Eat(')'))
                throw new RxError("end pattern with unmatched parenthesis");
            return x;
        }
        if (!Eat('?'))
        {
            if (named)
                return Close(Alt());
            Numbered = true;
            int n = ++NG;
            return Close(new RGrp(n, Alt()));
        }
        if (Eat('#'))
        {
            while (p < s.Length && s[p] != ')')
            {
                if (s[p] == '\\')
                    p++;
                p++;
            }
            return Eat(')') ? null : throw new RxError("end pattern in group");
        }
        if (Eat(':'))
            return Close(Alt());
        if (Eat('='))
            return Close(new RLook(Alt(), 0));
        if (Eat('!'))
            return Close(new RLook(Alt(), 1));
        if (Eat('>'))
            return Close(new RLook(Alt(), 4));
        if (Eat('~'))
            return Close(new RAbs(Alt()));
        if (Is("<="))
            return Close(new RLook(Alt(), 2));
        if (Is("<!"))
            return Close(new RLook(Alt(), 3));
        if (Pk() is '<' or '\'')
        {
            var nm = (string)Name(s[p++], false);
            int n = ++NG;
            if (!Names.TryGetValue(nm, out var l))
                Names[nm] = l = new();
            l.Add(n);
            return Close(new RGrp(n, Alt()));
        }
        if (Eat('('))
        {
            object id;
            if (IsDigit(Pk()))
            {
                int n = Num();
                if (Pk() != ')' || n == 0)
                    throw BadName(n.ToString());
                id = Number(n); // the group may come later
            }
            else if (Pk() is '<' or '\'')
            {
                id = Name(s[p++], true, _ => { });
                if (id is string known && !Names.ContainsKey(known))
                    throw new RxError($"undefined name <{known}> reference");
            }
            else
                throw new RxError("invalid conditional pattern");
            if (!Eat(')'))
                throw new RxError("undefined group option");
            var x = Alt();
            Refers = true;
            return Close(
                x is RAlt a ? new RCond(id, a.L[0], a.L[1]) { TooMany = a.L.Count > 2 } : new RCond(id, x, new RCat([]))
            );
        }
        bool on = true;
        bool i = ic,
            m = ml,
            e = ex;
        char r = range;
        for (; ; )
        {
            int c = p < s.Length ? s[p++] : -1;
            switch (c)
            {
                case '-':
                    on = false;
                    break;
                case 'i':
                    i = on;
                    break;
                case 'm':
                    m = on;
                    break;
                case 'x':
                    e = on;
                    break;
                case 'a':
                case 'u':
                case 'd':
                    if (!on)
                        throw new RxError("undefined group option");
                    r = (char)c;
                    break;
                case ')':
                    // isolated option applies to rest of enclosing group, alternation included
                    (ic, ml, ex, range) = (i, m, e, r);
                    return withOptions = AltRest();
                case ':':
                {
                    var sv = (ic, ml, ex, range);
                    (ic, ml, ex, range) = (i, m, e, r);
                    var x = Alt();
                    (ic, ml, ex, range) = sv;
                    return withOptions = Close(x);
                }
                default:
                    throw new RxError("undefined group option");
            }
        }
    }

    RN AltRest()
    {
        var l = new List<RN> { Cat() };
        while (Eat('|'))
            l.Add(Cat());
        return l.Count == 1 ? l[0] : new RAlt(l);
    }

    /// <summary>A byte that is not ASCII, together with the escaped bytes after it that belong to the same character</summary>
    int Raw(int first)
    {
        var b = new List<byte> { (byte)first };
        for (; ; )
        {
            int c = bytes(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(b));
            if (c >= 0)
                return c;
            if (c == Invalid || Pk() != '\\')
                throw new RxError(c == Invalid ? "invalid multibyte escape" : "too short escaped multibyte character");
            p++;
            b.Add((byte)Byte(p < s.Length ? s[p++] : -1));
        }
    }

    /// <summary>The byte that \x, an octal number, \c, \C- or \M- stands for; c is the character after the backslash.</summary>
    int Byte(int c)
    {
        switch (c)
        {
            case 'x':
            {
                int v = 0,
                    n = 0;
                for (; n < 2 && Pk() is >= 0 and < 128 && char.IsAsciiHexDigit((char)Pk()); n++)
                    v = v * 16 + Convert.ToInt32(((char)s[p++]).ToString(), 16);
                return n > 0 ? v : throw new RxError("invalid hex escape");
            }
            case >= '0' and <= '7':
            {
                int v = c - '0';
                for (int n = 1; n < 3 && Pk() is >= '0' and <= '7'; n++)
                    v = v * 8 + s[p++] - '0';
                return v < 256 ? v : throw new RxError("invalid escape code");
            }
            case 'c':
                return Modified("control") & 0x9f;
            case 'C':
                if (!Eat('-'))
                    throw new RxError("too short control escape");
                return Modified("control") & 0x9f;
            case 'M':
                if (!Eat('-'))
                    throw new RxError("too short meta escape");
                return Modified("meta") | 0x80;
            default:
                throw new RxError("invalid multibyte escape");
        }
    }

    int Modified(string kind)
    {
        int c = p < s.Length && s[p] < 128 ? s[p++] : throw new RxError($"too short {kind} escape");
        return c == '\\' ? EscCh(p < s.Length ? s[p++] : -1, true, true) : c & 255;
    }

    static int Scalar(int c) => c is > 0x10FFFF or >= 0xD800 and < 0xE000 ? throw new RxError("invalid Unicode range") : c;

    /// <param name="asByte">Inside \c or \M-, where it does not make a character yet</param>
    int EscCh(int c, bool cls, bool asByte = false)
    {
        switch (c)
        {
            case 'n':
                return 10;
            case 't':
                return 9;
            case 'r':
                return 13;
            case 'f':
                return 12;
            case 'v':
                return 11;
            case 'a':
                return 7;
            case 'e':
                return 27;
            case 'x' or 'c' or 'C' or 'M':
            {
                int v = Byte(c);
                return v < 128 || asByte ? v : Raw(v);
            }
            case 'u':
            {
                int w = 0;
                for (int i = 0; i < 4; i++)
                {
                    if (!Uri.IsHexDigit((char)Math.Max(0, Pk())))
                        throw new RxError("invalid Unicode escape");
                    w = w * 16 + Convert.ToInt32(((char)s[p++]).ToString(), 16);
                }
                return Scalar(w);
            }
            case >= '0' and <= '7' when cls || c == '0':
            {
                int v = Byte(c);
                return v < 128 || asByte ? v : Raw(v);
            }
            default:
                if (c is >= 0 and < 128 && char.IsAsciiLetter((char)c) && (cls || c is not ('g' or 'k')))
                    Warn($"Unknown escape \\{(char)c} is ignored", true);
                return c;
        }
    }

    /// <summary>The characters of \u{...}, after the u.</summary>
    List<int> UnicodeList()
    {
        void Spaces()
        {
            while (Pk() is ' ' or (>= '\t' and <= '\r'))
                p++;
        }

        p++;
        var list = new List<int>();
        for (Spaces(); Pk() is >= 0 and < 128 && char.IsAsciiHexDigit((char)Pk()); Spaces())
        {
            int start = p,
                code = 0;
            while (Pk() is >= 0 and < 128 && char.IsAsciiHexDigit((char)Pk()))
                code = p - start < 6 ? code << 4 | Convert.ToInt32(((char)s[p++]).ToString(), 16) : throw new RxError("invalid Unicode range");
            list.Add(Scalar(code));
        }
        return list.Count > 0 && Eat('}') ? list : throw new RxError("invalid Unicode list");
    }

    RN Esc()
    {
        if (p >= s.Length)
            throw new RxError("too short escape sequence");
        int c = s[p++];
        switch (c)
        {
            case 'A':
            case 'z':
            case 'Z':
            case 'G':
            case 'K':
                return new RAnc((char)c);
            case 'b':
                return new RAnc(range == 'a' ? 'w' : 'b');
            case 'B':
                return new RAnc(range == 'a' ? 'W' : 'B');
            case 'd' or 'D' or 'w' or 'W' or 's' or 'S' or 'h' or 'H':
                return new RSet(Type(c));
            case 'R':
                return new RLook(
                    new RAlt([
                        new RLit([13, 10], 2),
                        new RSet(CSet.Of([(10, 13), (0x85, 0x85), (0x2028, 0x2029)])),
                    ]),
                    4
                );
            case 'X':
                return new RLook(Grapheme.Value, 4);
            case 'p':
            case 'P':
                return Property(c, ic) is { } property ? new RSet(property) : Ch(c);
            case 'k' when Pk() is '<' or '\'':
            {
                int? level = null;
                var id = Name(s[p++], true, n => level = n);
                Refers = true;
                return new RRef(id, ic, level);
            }
            case 'g' when Pk() is '<' or '\'':
            {
                int q = s[p++];
                if (Pk() == '0' && Pk(1) == (q == '<' ? '>' : '\''))
                {
                    p += 2;
                    return new RCall(0);
                }
                if (Pk() == '+' && IsDigit(Pk(1)))
                {
                    p++;
                    return new RCall(NG + (int)Name(q, true));
                }
                return new RCall(Name(q, true));
            }
            case >= '1' and <= '9':
            {
                int sv = p;
                p--;
                int n = Num();
                if (n <= 9 || n <= NG)
                {
                    Refers = true;
                    return new RRef(Number(n), ic);
                }
                p = sv;
                if (c <= '7')
                {
                    int v = Byte(c);
                    return Ch(v < 128 ? v : Raw(v));
                }
                return Ch(c);
            }
            case 'u' when Pk() == '{':
            {
                var all = UnicodeList();
                before = all.Count == 1 ? null : all[..^1].Select(Ch);
                return Ch(all[^1]); // what follows repeats only this one
            }
            default:
                return Ch(EscCh(c, false));
        }
    }

    /// <summary>\d, \w and so on. Only (?u) makes them match more than ASCII.</summary>
    CSet Type(int c)
    {
        bool all = range == 'u';
        var set = (c | 32) switch
        {
            'd' => all ? UnicodeProperties.Find("digit") : CSet.Digit,
            'w' => all ? CSet.UWord : CSet.Word,
            's' => all ? UnicodeProperties.Find("space") : CSet.Space,
            _ => CSet.Hex,
        };
        return char.IsAsciiLetterUpper((char)c) ? set.Not() : set;
    }

    /// <summary>An extended grapheme cluster (UAX 29)</summary>
    static readonly Lazy<RN> Grapheme = new(() =>
    {
        static string P(string value) => @"\p{Grapheme_Cluster_Break=" + value + "}";
        const string joining = @"[\p{InCB=Extend}\p{InCB=Linker}]*";
        return new RxP(
            $@"\r\n|[{P("Control")}\r\n]|{P("Prepend")}*(?:"
                + $@"{P("L")}*(?:{P("V")}+|{P("LV")}{P("V")}*|{P("LVT")}){P("T")}*|{P("L")}+|{P("T")}+|\p{{Regional_Indicator}}{{2}}"
                + $@"|\p{{Extended_Pictographic}}(?:{P("Extend")}*\u200D\p{{Extended_Pictographic}})*"
                + $@"|\p{{InCB=Consonant}}(?:{joining}\p{{InCB=Linker}}{joining}\p{{InCB=Consonant}})+"
                + $@"|[^{P("Control")}\r\n])[{P("Extend")}{P("SpacingMark")}\u200D]*|(?m:.)",
            0
        ).Parse();
    });

    /// <summary>\p{...} or \P{...}; null for only the letter, which stands for itself.</summary>
    /// <param name="folded">Whether case is ignored before a negation, as it is outside of brackets.</param>
    CSet Property(int letter, bool folded = false)
    {
        if (!Eat('{'))
        {
            Warn($"invalid Unicode Property \\{(char)letter}");
            return null;
        }
        bool neg = letter == 'P';
        if (Eat('^'))
            neg = !neg;
        var name = Until('}');
        var c = UnicodeProperties.Find(name) ?? throw new RxError("invalid character property name {" + name + "}");
        if (folded && c != UnicodeProperties.Ascii)
            c = c.Fold();
        return neg ? c.Not() : c;
    }

    /// <summary>A character class, after its first bracket. It reads what CRuby reads, also where that is surprising.</summary>
    /// <returns>The characters, those of them that CSet.Fold is told of (only if case is ignored), and whether the class stands for all others</returns>
    (CSet Set, CSet Crossing, bool Not) Cls()
    {
        bool neg = Eat('^');
        CSet and = null, // what was before the last &&
            crossingAnd = null;
        var set = new List<(int, int)>();
        List<(int, int)> crossing = null; // null as long as it is the same as set
        var state = Place.Start;
        bool type = false; // the last item was a type such as \d
        int last = 0; // a character that may begin a range; it is not in the set yet

        void Add(int from, int to)
        {
            if (!duplicate && set.Any(x => x.Item1 <= to && from <= x.Item2))
                Duplicate();
            set.Add((from, to));
            crossing?.Add((from, to));
        }

        void AddSet(CSet c, CSet crosses)
        {
            if (ic && crosses != c)
                crossing ??= [.. set];
            set.AddRange(c.Rs());
            crossing?.AddRange(crosses.Rs());
        }

        void Duplicate()
        {
            duplicate = true;
            Warn("character class has duplicated range", true);
        }

        void One(int c)
        {
            if (state == Place.Range)
            {
                if (last > c)
                    throw new RxError("empty range in char class");
                Add(last, c);
                state = Place.AfterRange;
            }
            else
            {
                if (state == Place.Item && !type)
                    Add(last, last);
                if (state != Place.Item)
                    state = Place.Item;
            }
            last = c;
            type = false;
        }

        void Many(CSet c, bool crosses = true)
        {
            if (state == Place.Range)
                throw new RxError("char-class value at end of range");
            var ranges = c.Rs();
            if (state == Place.Item && !type)
                Add(last, last);
            if (!duplicate && ranges.Any(x => x.Item1 < 128 && set.Any(y => y.Item1 <= Math.Min(x.Item2, 127) && x.Item1 <= y.Item2)))
                Duplicate();
            AddSet(c, crosses ? c : CSet.None);
            state = Place.Item;
            type = true;
        }

        void Unescaped(char c) => Warn($"character class has '{c}' without escape");

        if (Pk() == ']')
        {
            int end = p + 1;
            while (end < s.Length && s[end] != ']')
                end += s[end] == '\\' ? 2 : 1;
            if (end >= s.Length)
                throw new RxError("empty char-class");
            Unescaped(']');
            p++;
            One(']');
        }
        for (; ; )
        {
            if (p >= s.Length)
                throw new RxError("premature end of char-class");
            int c = s[p++];
            if (c == ']')
                break;
            switch (c)
            {
                case '-':
                    bool end = Pk() == ']',
                        before = Pk() == '&' && Pk(1) == '&';
                    if (state == Place.Item && !end && !before)
                    {
                        if (type)
                            throw new RxError("unmatched range specifier in char-class");
                        state = Place.Range;
                        break;
                    }
                    if (state == Place.Start ? Pk() == '-' || and != null : state == Place.Range || !end)
                        Unescaped('-');
                    One('-');
                    break;
                case '[' when Pk() == ':' && PosixEnd() is var close and > 0:
                    bool not = Pk(1) == '^';
                    var name = string.Concat(s[(p + (not ? 2 : 1))..close].Select(x => new Rune(x)));
                    if (UnicodeProperties.Bracket(name) is { } known)
                    {
                        if (range == 'a')
                            known = known.InAscii();
                        p = close + 2;
                        Many(not ? known.Not() : known, range != 'a' && name is not ("word" or "ascii"));
                        break;
                    }
                    if (name.Length <= 20 && !name.Contains(':'))
                        throw new RxError("invalid POSIX bracket type");
                    Unescaped('[');
                    One('[');
                    break;
                case '[':
                    var (inner, innerCrossing, others) = Cls();
                    if (others)
                        (inner, innerCrossing) = (inner.Not(), innerCrossing.Not());
                    AddSet(inner, innerCrossing);
                    break;
                case '&' when Eat('&'):
                    if (state == Place.Item && !type)
                        Add(last, last);
                    (and, crossingAnd) = Both();
                    set.Clear();
                    crossing = null;
                    state = Place.Start;
                    break;
                case '\\':
                    int d = p < s.Length ? s[p++] : throw new RxError("too short escape sequence");
                    if (d is 'd' or 'D' or 'w' or 'W' or 's' or 'S' or 'h' or 'H')
                        Many(Type(d), d is not ('w' or 'W'));
                    else if (d is 'p' or 'P' && Property(d) is { } property)
                        Many(property, property != UnicodeProperties.Ascii && property != UnicodeProperties.Ascii.Not());
                    else if (d == 'u' && Pk() == '{')
                        foreach (int x in UnicodeList())
                            One(x);
                    else
                        One(d == 'b' ? 8 : EscCh(d, true));
                    break;
                default:
                    One(c);
                    break;
            }
        }
        if (state == Place.Item && !type)
            Add(last, last);
        var (r, crossingR) = Both();
        return (r, crossingR, neg);

        // everything so far
        (CSet, CSet) Both()
        {
            var a = CSet.Of(set);
            var b = crossing == null ? a : CSet.Of(crossing);
            if (and == null)
                return (a, b);
            var all = and.And(a);
            return (all, crossingAnd == and && a == b ? all : crossingAnd.And(b));
        }
    }

    /// <summary>Where the :] of a [: is, or 0</summary>
    int PosixEnd()
    {
        for (int i = p + 1; i + 1 < s.Length && s[i] != ']'; i++)
            if (s[i] == ':' && s[i + 1] == ']')
                return i;
            else if (s[i] == '\\')
                i++;
        return 0;
    }

    /// <summary>Where the parser is in a character class.</summary>
    enum Place
    {
        Start,
        Item, // after a character or type
        Range, // after a - that makes a range
        AfterRange,
    }

    bool duplicate;

    /// <summary>What to warn of, and whether only if $VERBOSE is true.</summary>
    public readonly List<(string Text, bool Verbose)> Warnings = [];

    void Warn(string text, bool verbose = false) => Warnings.Add((text, verbose));
}

enum Op : byte
{
    Lit,
    Byte,
    Set,
    Any,
    Split,
    Jmp,
    Save,
    GEnd,
    Star,
    Anc,
    Atom,
    Cut,
    Look,
    LookEnd,
    NegBeg,
    NegEnd,
    Back,
    Ref,
    RefAt,
    Call,
    Ret,
    Cond,
    EStart,
    EEnd,
    CInit,
    CInc,
    CLoop,
    Abs,
    Keep,
    Match,
    Fail,
}

sealed class In
{
    public Op O;
    public int A,
        B,
        C;
    public byte[] Bs;
    public CSet S;
    public int[] Ns,
        Own;
    public Rx Sub;
}

public delegate int RxFn(Rx r, RxM m, byte[] s, int len, int p, int[] g);

public sealed class RxM
{
    public int[] St = new int[256];
    public int Sp;
    public int P,
        From,
        Origin, // where the text begins for ^, \A, \b and lookbehind
        Steps;
    public ulong[] Memo; // states that were tried, a bit for each instruction and position
    public HashSet<(long, ulong, int, long)> Seen; // and those that need more to tell them apart
    public bool Remembers;
    int entries;

    // What came of the states that were tried in a body that captures nothing, see Rx.pure. As long as such a state is not over, there
    // is a mark for it on the stack. A mark that is left when the body has matched is of a state that led there.
    internal const int Marks = int.MinValue / 2; // marks are below this, int.MinValue is something else
    const int Listed = int.MinValue + 1; // its place in marked follows
    public ulong[] Won; // those that led to the end, like Memo
    public Dictionary<long, int> Ends; // where that was, for (?>...)
    public Dictionary<(long, ulong, int, long), int> SeenEnds; // for Seen
    List<(long, ulong, int, long)> marked;

    // For a*+ and the like, which leave nothing on the stack: how much they may still go over, and then how far each goes
    internal int Free;
    Dictionary<int, int[]> runs; // for each such instruction and place, 1 more than the end

    /// <summary>When to give up, as Stopwatch counts.</summary>
    public long Deadline;
    int ticks;

    public bool Limited => Deadline != long.MaxValue;

    public void CheckTime()
    {
        if (Limited && Stopwatch.GetTimestamp() > Deadline)
            throw new RxTimeout();
    }

    /// <summary>Now and then looks at the clock.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Tick()
    {
        if ((++ticks & 1023) == 0)
            CheckTime();
    }

    public void Mark(int pc, int p) => Push(int.MinValue + 2 + pc, p);

    public void Mark((long, ulong, int, long) state)
    {
        (marked ??= []).Add(state);
        Push(Listed, marked.Count - 1);
    }

    /// <summary>The body that began at this height of the stack has matched, up to p.</summary>
    void Note(int h, int p, int len, bool ends)
    {
        for (int i = h; i < Sp; i += 2)
        {
            int a = St[i];
            if (a >= Marks || a == int.MinValue)
                continue;
            if (a == Listed)
            {
                (SeenEnds ??= [])[marked[St[i + 1]]] = p;
                continue;
            }
            long k = (long)(a - int.MinValue - 2) * (len + 1) + St[i + 1];
            (Won ??= new ulong[Memo.Length])[k >> 6] |= 1UL << (int)(k & 63);
            if (ends)
                (Ends ??= [])[k] = p;
        }
    }

    /// <summary>Goes on to the end of a run of characters in the set, and does not go over the same run again and again.</summary>
    public int Run(int pc, byte[] s, int p, int len, CSet c)
    {
        if (Free <= 0)
            return KnownRun(pc, s, p, len, c);
        int q = RxH.Star(this, s, p, len, c, -1);
        Free -= q - p;
        return q;
    }

    int KnownRun(int pc, byte[] s, int p, int len, CSet c)
    {
        ref var ends = ref CollectionsMarshal.GetValueRefOrAddDefault(runs ??= [], pc, out _);
        ends ??= new int[len + 1];
        int q = p;
        while (ends[q] == 0)
        {
            int l = 1;
            if (q >= len || !c.Has(RxH.Ch(s, q, len, ref l)))
                break;
            q += l;
        }
        int end = ends[q] != 0 ? ends[q] - 1 : q;
        ends.AsSpan(p, q - p + 1).Fill(end + 1);
        return end;
    }

    public void CountRound() => Steps--;

    /// <summary>For a loop in a lookaround or (?>...), what it went over counts as steps: Cut forgets the ways that it leaves.</summary>
    public static int StarInside(RxM m, byte[] s, int p, int len, CSet c, int back)
    {
        int q = RxH.Star(m, s, p, len, c, back);
        m.Steps -= q - p;
        return q;
    }

    /// <summary>Numbers an entry into (?>...) or a lookaround, once tried states are remembered.</summary>
    public void Enter(int[] g, int register)
    {
        if (Remembers)
            SetR(g, register, ++entries);
    }

    public long IS;
    public List<(int Ret, int Par, int[] Sv)> Fr = new();
    public int Cur = -1;

    [ThreadStatic]
    static RxM cache;

    public static RxM Rent()
    {
        var m = cache ?? new();
        cache = null;
        m.Sp = 0;
        m.Cur = -1;
        m.Fr.Clear();
        m.Memo = null;
        m.Seen = null;
        m.Won = null;
        m.Ends = null;
        m.SeenEnds = null;
        m.marked = null;
        m.runs = null;
        m.Remembers = false;
        m.IS = 0;
        m.Origin = 0;
        m.Steps = int.MinValue;
        return m;
    }

    public void Back() => cache = this;

    public int[] Grow()
    {
        Array.Resize(ref St, St.Length * 2);
        return St;
    }

    public void Push(int a, int b)
    {
        if (Sp + 2 > St.Length)
            Grow();
        St[Sp++] = a;
        St[Sp++] = b;
    }

    public void GEnd(int[] g, int n, int t, int p)
    {
        SetR(g, 2 * n, g[t]);
        SetR(g, 2 * n + 1, p);
    }

    public void SetR(int[] g, int r, int v)
    {
        Push(~r, g[r]);
        g[r] = v;
    }

    // drop choice points above h but keep capture-undo records; the body matched up to p, which matters if ends is true
    public void Cut(int h, int p, int len, bool ends)
    {
        if (Remembers)
            Note(h, p, len, ends);
        int w = h;
        for (int i = h; i < Sp; i += 2)
            if (St[i] is < 0 and (>= Marks or int.MinValue))
            {
                St[w] = St[i];
                St[w + 1] = St[i + 1];
                w += 2;
            }
        Sp = w;
    }

    public void Unwind(int h, int[] g, int len)
    {
        if (Remembers)
            Note(h, 0, len, false);
        while (Sp > h)
        {
            int b = St[--Sp],
                a = St[--Sp];
            if (a < 0)
                Undo(a, b, g);
        }
    }

    public void Undo(int a, int b, int[] g)
    {
        if (a == int.MinValue)
            Cur = b;
        else if (a >= Marks)
            g[~a] = b;
    }
}

public sealed class Rx
{
    internal In[] Code;
    public int NG;
    int nr;
    public Dictionary<string, List<int>> Names;
    public string Src;
    public int Fl;
    byte[] pre,
        behind; // what stands before each match, from a (?<=...) at the start
    SearchValues<byte> first;
    bool anchA,
        simple;
    int hits;
    RxFn fn;
    public static int Tier = int.TryParse(
        Environment.GetEnvironmentVariable("BOULE_REGEX_TIER"),
        out int t
    )
        ? t
        : 200;

    /// <summary>For tests: remember from the first step on what was tried, not only when a match takes long.</summary>
    static readonly bool rememberAll = Environment.GetEnvironmentVariable("BOULE_REGEX_REMEMBER") == "1";

    static long FreeSteps(int len) => rememberAll ? -1 : len * 4L + 2000;

    /// <summary>How long a match may take, as Stopwatch counts; 0 for no limit. Timeout is for this one.</summary>
    public static long DefaultTimeout;
    public long Timeout { get; private set; }

    /// <summary>The same pattern with a timeout of its own.</summary>
    public Rx WithTimeout(long timeout)
    {
        var x = (Rx)MemberwiseClone();
        x.Timeout = timeout;
        return x;
    }

    long Deadline => (Timeout > 0 ? Timeout : DefaultTimeout) is > 0 and var t ? Stopwatch.GetTimestamp() + t : long.MaxValue;

    public static int Compiled;
    readonly List<In> c = new();
    readonly Dictionary<int, int> gpc = new();
    readonly List<(In, object)> calls = new();
    RN root;
    readonly bool refers;
    readonly Dictionary<int, RGrp> grps = new();

    public Rx(string src, int fl, RxBytes bytes = null)
    {
        Src = src;
        Fl = fl;
        var ps = new RxP(src, fl, bytes);
        root = ps.Parse();
        if (ps.Numbered && ps.Names.Count > 0) // groups without a name do not count then
        {
            ps = new RxP(src, fl, bytes, true);
            root = ps.Parse();
        }
        NG = ps.NG;
        Names = ps.Names;
        refers = ps.Refers;
        if (ps.Warnings.Count > 0)
            Warnings = ps.Warnings;
        Init();
    }

    /// <summary>What to warn of when a program makes this pattern, and whether only if $VERBOSE is true; often null.</summary>
    public readonly List<(string Text, bool Verbose)> Warnings;

    Rx(RN x, int ng, Dictionary<string, List<int>> nm)
    {
        root = x;
        NG = ng;
        Names = nm;
        Src = "";
        Init();
    }

    int[] Res(object id)
    {
        if (id is int i)
        {
            if (i > NG || i < 0)
                throw new RxError("invalid backref number/name");
            return [i];
        }
        if (Names.TryGetValue((string)id, out var l))
            return l.ToArray();
        throw new RxError($"undefined name <{id}> reference");
    }

    bool rec,
        keeps; // it has a \K

    void Init()
    {
        nr = 2 * (NG + 1);
        Find(root);
        E(Op.Save, 0);
        Gen(root);
        E(Op.Save, 1);
        if (keeps)
            E(Op.Keep);
        E(Op.Match);
        if (calls.Count > 0)
        {
            rec = true;
            var need = new Queue<int>();
            int G(object id)
            {
                if (id is int number && number > NG)
                    throw new RxError($"undefined group <{number}> reference");
                if (Res(id) is not [var n])
                    throw new RxError($"multiplex definition name <{id}> call");
                if (!gpc.ContainsKey(n))
                {
                    gpc[n] = -1;
                    need.Enqueue(n);
                }
                return n;
            }
            var done = 0;
            while (true)
            {
                for (; done < calls.Count; done++)
                    calls[done].Item1.B = G(calls[done].Item2);
                if (need.Count == 0)
                    break;
                int n = need.Dequeue();
                gpc[n] = c.Count;
                if (n == 0)
                    Gen(root);
                else
                    Gen(grps[n]);
                E(Op.Ret);
            }
            foreach (var (i, _) in calls)
                i.A = gpc[i.B];
            foreach (int n in gpc.Keys)
                if (Recursion(n == 0 ? root : grps[n].X, n, [], true) != 0)
                    throw new RxError("never ending recursion");
        }
        Code = c.ToArray();
        // Whether the rest can match depends on nothing but the place in the pattern and in the text, and on what State tells
        simple =
            !rec
            && Watch()
            && Code.All(i =>
                i.O
                    is Op.Lit
                        or Op.Byte
                        or Op.Set
                        or Op.Any
                        or Op.Split
                        or Op.Jmp
                        or Op.Save
                        or Op.GEnd
                        or Op.Star
                        or Op.Match
                        or Op.Anc
                        or Op.EStart
                        or Op.EEnd
                        or Op.Atom
                        or Op.Cut
                        or Op.Look
                        or Op.LookEnd
                        or Op.NegBeg
                        or Op.NegEnd
                        or Op.Back
                        or Op.CInit
                        or Op.CInc
                        or Op.CLoop
                        or Op.Abs
                        or Op.Keep
            );
        Linear &= simple;
        var fb = new bool[256];
        if (root is RLit l0)
        {
            pre = l0.B;
        }
        else if (root is RCat { L.Count: > 0 } rc && rc.L[0] is RLit l1)
            pre = l1.B;
        if (
            root is RAnc { K: 'A' }
            || root is RCat { L.Count: > 0 } r2 && r2.L[0] is RAnc { K: 'A' }
        )
            anchA = true;
        if (root is RCat { L.Count: > 0 } r3 && r3.L[0] is RLook { K: 2, X: RLit { B: { Length: > 0 and <= 100 } before } } && (before[0] & 0xC0) != 0x80)
            behind = before; // not if it is long: to look for it can take text times length, and the timeout does not stop that
        if (pre == null && First(root, fb) && fb.Count(z => z) < 200)
            first = SearchValues.Create(
                Enumerable.Range(0, 256).Where(i => fb[i]).Select(i => (byte)i).ToArray()
            );
    }

    void Find(RN x)
    {
        switch (x)
        {
            case RGrp g:
                grps[g.N] = g;
                Find(g.X);
                break;
            case RCat a:
                a.L.ForEach(Find);
                break;
            case RAlt a:
                a.L.ForEach(Find);
                break;
            case RRep r:
                Find(r.X);
                break;
            case RLook k:
                Find(k.X);
                break;
            case RCond k:
                Find(k.A);
                Find(k.B);
                break;
            case RAbs a:
                Find(a.X);
                break;
        }
    }

    static bool First(RN x, bool[] f)
    {
        bool unknown()
        {
            Array.Fill(f, true);
            return false;
        }
        switch (x)
        {
            case RLit l:
                f[l.B[0]] = true;
                return true;
            case RSet s:
                foreach (var (a, b) in s.S.Rs())
                {
                    for (int i = a; i <= Math.Min(b, 127); i++)
                        f[i] = true;
                }
                if (s.S.Rs().Any(r => r.Item2 > 127))
                    f.AsSpan(0x80).Fill(true);
                return true;
            case RCat c:
                foreach (var y in c.L)
                {
                    if (y is RAnc { K: 'K' } or RLook { K: not 4 })
                    {
                        if (y is RAnc)
                            return unknown();
                        continue;
                    }
                    if (y is RAnc)
                        continue;
                    if (First(y, f))
                        return true;
                    if (y is not (RRep or RGrp or RAlt or RLook { K: 4 }) || y.Min > 0 || bad(y))
                        return unknown();
                }
                return false;
            case RAlt a:
            {
                bool r = true;
                foreach (var y in a.L)
                    r &= First(y, f);
                if (!r && a.L.Any(bad))
                    Array.Fill(f, true);
                return r;
            }
            case RGrp g:
                return First(g.X, f);
            case RRep r:
            {
                bool k = First(r.X, f);
                if (!k && bad(r.X))
                    Array.Fill(f, true);
                return k && r.Lo > 0;
            }
            case RLook { K: 4 } k:
                return First(k.X, f);
            default:
                Array.Fill(f, true);
                return false;
        }
    }

    static bool bad(RN x) =>
        x switch
        {
            RRef or RCall or RCond or RAbs or RAnc { K: 'K' } => true,
            RCat c => c.L.Any(bad),
            RAlt a => a.L.Any(bad),
            RGrp g => bad(g.X),
            RRep r => bad(r.X),
            RLook k => bad(k.X),
            _ => false,
        };

    In E(Op o, int a = 0, int b = 0, int cc = 0)
    {
        var i = new In
        {
            O = o,
            A = a,
            B = b,
            C = cc,
        };
        c.Add(i);
        if (c.Count > 200000)
            throw new RxError("too big");
        return i;
    }

    /// <summary>The fewest and most characters that something in a look-behind can match.</summary>
    /// <param name="not">For (?<!...), which cannot contain groups</param>
    static (int, int) CharLen(RN x, bool not)
    {
        switch (x)
        {
            case RLit l:
                return (l.Ch, l.Ch);
            case RSet:
                return (1, 1);
            case RCat k:
            {
                int a = 0,
                    b = 0;
                foreach (var y in k.L)
                {
                    var (q, w) = CharLen(y, not);
                    a += q;
                    b += w;
                }
                return (a, b);
            }
            case RAlt k:
            {
                var z = k.L.Select(y => CharLen(y, not)).ToList();
                return (z.Min(v => v.Item1), z.Max(v => v.Item2));
            }
            case RGrp g when !not:
                return CharLen(g.X, not);
            case RRep { Lo: var lo, Hi: var hi } r when hi == lo:
            {
                var (q, w) = CharLen(r.X, not);
                return (q * lo, w * lo);
            }
            case RAnc or RLook { K: 2 or 3 }:
                return (0, 0);
            default:
                throw new RxError("invalid pattern in look-behind");
        }
    }

    void Gen(RN x)
    {
        switch (x)
        {
            case RLit l:
                if (l.B.Length == 1)
                    E(Op.Byte, l.B[0]);
                else
                    E(Op.Lit).Bs = l.B;
                break;
            case RSet s:
                E(
                    s.S == CSet.NoNL || s.S == CSet.All ? Op.Any : Op.Set,
                    s.S == CSet.All ? 1 : 0
                ).S = s.S;
                break;
            case RCat k:
                for (int i = 0; i < k.L.Count; i++)
                {
                    if (
                        k.L[i] is RRep { X: RSet or RLit { Ch: 1 } } r
                        && r.Mode == 0
                        && r.Hi < 0
                        && Disjoint(r.X, k.L, i + 1)
                    )
                        Gen(new RRep(r.X, r.Lo, r.Hi, 2));
                    else
                        Gen(k.L[i]);
                }
                break;
            case RAlt k:
            {
                var ends = new List<In>();
                for (int i = 0; i < k.L.Count; i++)
                {
                    if (i < k.L.Count - 1)
                    {
                        var sp = E(Op.Split, c.Count + 1);
                        Gen(k.L[i]);
                        ends.Add(E(Op.Jmp));
                        sp.B = c.Count;
                    }
                    else
                        Gen(k.L[i]);
                }
                foreach (var e in ends)
                    e.A = c.Count;
                break;
            }
            case RGrp g:
            {
                if (!gtmp.TryGetValue(g.N, out int tr))
                    gtmp[g.N] = tr = nr++;
                E(Op.Save, tr);
                open.Push(g.N);
                Gen(g.X);
                open.Pop();
                E(Op.GEnd, g.N, tr);
                break;
            }
            case RRep r:
                Rep(r);
                break;
            case RAnc { K: 'K' }:
                keeps = true;
                E(Op.Save, 0);
                break;
            case RAnc a:
                E(Op.Anc, a.K);
                break;
            case RLook k:
            {
                int rg = nr;
                nr += 3;
                if (k.K == 4)
                {
                    E(Op.Atom, rg);
                    Gen(k.X);
                    E(Op.Cut, rg);
                    break;
                }
                bool neg = (k.K & 1) != 0;
                In nb = null;
                if (neg)
                    nb = E(Op.NegBeg, rg);
                else
                    E(Op.Look, rg);
                if (k.K >= 2)
                {
                    var alts =
                        k.X is RAlt al ? al.L
                        : k.X is RGrp { X: RAlt } ? [k.X]
                        : [k.X];
                    void one(RN y)
                    {
                        var (a, b) = CharLen(y, neg);
                        if (a != b)
                            throw new RxError("invalid pattern in look-behind");
                        if (a > 0)
                            E(Op.Back, a);
                        Gen(y);
                    }
                    var ends = new List<In>();
                    for (int i = 0; i < alts.Count; i++)
                    {
                        if (i < alts.Count - 1)
                        {
                            var sp = E(Op.Split, c.Count + 1);
                            one(alts[i]);
                            ends.Add(E(Op.Jmp));
                            sp.B = c.Count;
                        }
                        else
                            one(alts[i]);
                    }
                    foreach (var e in ends)
                        e.A = c.Count;
                }
                else
                    Gen(k.X);
                if (neg)
                {
                    E(Op.NegEnd, rg);
                    nb.B = c.Count;
                }
                else
                    E(Op.LookEnd, rg);
                break;
            }
            case RRef r:
            {
                var i = E(r.Level == null ? Op.Ref : Op.RefAt, r.IC ? 1 : 0, r.Level ?? 0);
                i.Ns = Res(r.Id);
                // inside the group itself it starts where the group started this time, but ends where it ended before
                i.Own = i.Ns.Select(n => open.Contains(n) && gtmp.TryGetValue(n, out int start) ? start : 2 * n).ToArray();
                break;
            }
            case RCall k:
                calls.Add((E(Op.Call), k.Id));
                break;
            case RCond k:
            {
                var i = E(Op.Cond);
                i.Ns = Res(k.Id);
                if (k.TooMany)
                    throw new RxError("invalid conditional pattern");
                Gen(k.A);
                var j = E(Op.Jmp);
                i.B = c.Count;
                Gen(k.B);
                j.A = c.Count;
                break;
            }
            case RAbs a:
                E(Op.Abs).Sub = new Rx(a.X, NG, Names);
                break;
            default:
                throw new RxError("?" + x);
        }
    }

    readonly Dictionary<int, int> gtmp = new();
    readonly Stack<int> open = new();

    /// <summary>The groups that can make another round of a loop worthwhile although it did not move.</summary>
    static IEnumerable<int> GroupsIn(RN x) =>
        x switch
        {
            RGrp g => GroupsIn(g.X).Prepend(g.N),
            RCat a => a.L.SelectMany(GroupsIn),
            RAlt a => a.L.SelectMany(GroupsIn),
            RRep r => GroupsIn(r.X),
            RLook { K: 4 } k => GroupsIn(k.X), // not those in (?=...), or CRuby would never end either
            RCond k => GroupsIn(k.A).Concat(GroupsIn(k.B)),
            RAbs a => GroupsIn(a.X),
            _ => [],
        };

    const int Certain = 1, // every way through it calls the group again
        AtOnce = 3; // and there is one that has not moved before

    /// <summary>
    /// Whether a group calls itself without end: subexp_inf_recursive_check in Onigmo's regcomp.c. 0 if there is a way out.
    /// </summary>
    /// <param name="inside">The groups around x that were entered on the way, by a call or not.</param>
    /// <param name="start">Nothing before x has to match a character.</param>
    int Recursion(RN x, int group, HashSet<int> inside, bool start)
    {
        int Enter(int n, RN body)
        {
            if (n == group)
                return start ? AtOnce : Certain;
            if (!inside.Add(n))
                return 0;
            int r = Recursion(body, group, inside, start);
            inside.Remove(n);
            return r;
        }
        switch (x)
        {
            case RCat a:
            {
                int all = 0;
                foreach (var y in a.L)
                {
                    int r = Recursion(y, group, inside, start);
                    if (r == AtOnce)
                        return r;
                    all |= r;
                    start = start && y.Min == 0;
                }
                return all;
            }
            case RAlt a:
            {
                int all = Certain;
                foreach (var y in a.L)
                {
                    int r = Recursion(y, group, inside, start);
                    if (r == AtOnce)
                        return r;
                    all &= r;
                }
                return all;
            }
            case RRep r:
                return Recursion(r.X, group, inside, start) is var n && n == Certain && r.Lo == 0 ? 0 : n;
            case RLook k:
                return Recursion(k.X, group, inside, start);
            case RGrp g:
                return Enter(g.N, g.X);
            case RCall k:
                return Res(k.Id)[0] is var called && called == 0 ? Enter(0, root) : Enter(called, grps[called].X);
            default:
                return 0;
        }
    }

    int[] watched = []; // groups that decide whether a loop goes on after a round that did not move
    (int Register, int[] Groups)[][] around; // the loops with such a check, and the watched groups, that an instruction is in

    // For an instruction in (?>...) or a lookaround, the register with the number of this entry into it; -1 elsewhere. What is
    // left out there would have ended the search inside, so it must not carry over to the next entry.
    int[] inside;

    // For an instruction in the body of (?>...) or a lookaround that is pure, because it captures nothing: where the body ends; -1
    // elsewhere. Whether and where such a body matches depends on nothing outside, so what is tried in it is known in all entries.
    int[] bodyEnd,
        bodyStart;

    /// <summary>Whether the time for a match grows only as the text does.</summary>
    public bool Linear { get; private set; }

    // The counted loops that an instruction is in: the register with the count, and from when on more makes no difference
    (int Register, int Most)[][] counting;

    /// <summary>Prepares State.</summary>
    /// <returns>false if there would be too much for one number</returns>
    bool Watch()
    {
        Linear = !Array.Exists(Code, i => i.O == Op.Abs);
        if (Array.Exists(Code, i => i.O is Op.Atom or Op.Look or Op.NegBeg))
        {
            inside = new int[Code.Length];
            var entered = new Stack<int>([-1]);
            bodyEnd = new int[Code.Length];
            bodyStart = new int[Code.Length];
            Array.Fill(bodyEnd, -1);
            var starts = new Stack<int>();
            for (int k = 0; k < Code.Length; k++)
            {
                inside[k] = entered.Peek();
                if (Code[k].O is Op.Atom or Op.Look or Op.NegBeg)
                {
                    entered.Push(Code[k].A + 2);
                    starts.Push(k + 1);
                }
                else if (Code[k].O is Op.Cut or Op.LookEnd or Op.NegEnd)
                {
                    entered.Pop();
                    int start = starts.Pop();
                    var body = Code[start..k];
                    if (Array.Exists(body, i => i.O is Op.Save or Op.GEnd or Op.Abs))
                        Linear &= !Array.Exists(body, i => i is { O: Op.Star, A: not 2 } or { O: Op.CLoop } || i.O == Op.Jmp && i.A <= Array.IndexOf(Code, i));
                    else
                        for (int j = start; j <= k; j++)
                            if (bodyEnd[j] < 0) // not in one inside
                                (bodyStart[j], bodyEnd[j]) = (start, k);
                }
            }
        }
        if (Array.Exists(Code, i => i.O == Op.CInit))
        {
            counting = new (int, int)[Code.Length][];
            var loops = new List<(int Register, int Most, int End, int At)>();
            for (int k = 0; k < Code.Length; k++)
            {
                loops.RemoveAll(o => o.End == k);
                counting[k] = loops.Where(o => o.At >= From(k)).Select(o => (o.Register, o.Most)).ToArray();
                if (counting[k].Length > 3)
                    return false;
                if (Code[k].O == Op.CInit)
                {
                    var loop = Array.Find(Code, i => i.O == Op.CLoop && i.A == Code[k].A);
                    loops.Add((loop.A, loop.C < 0 ? loop.B : int.MaxValue, loop.Ns[1], k));
                }
            }
        }
        if (!Code.Any(i => i.O == Op.EEnd))
            return true;
        watched = Code.Where(i => i is { O: Op.EEnd, Ns: not null }).SelectMany(i => i.Ns).Distinct().ToArray();
        around = new (int, int[])[Code.Length][];
        var open = new List<(int Register, int[] Groups, int At)>();
        for (int k = 0; k < Code.Length; k++)
        {
            var i = Code[k];
            around[k] = open.Where(o => o.At >= From(k)).Select(o => (o.Register, o.Groups)).ToArray();
            if (i.O == Op.EStart)
                open.Add((i.A, Array.Find(Code, e => e.O == Op.EEnd && e.A == i.A)?.Ns ?? [], k));
            else if (i.O == Op.Save && Array.Exists(Code, e => e.O == Op.GEnd && e.B == i.A && watched.Contains(e.A)))
                open.Add((i.A, [], k));
            else if (i.O is Op.EEnd or Op.GEnd)
                open.RemoveAll(o => o.Register == (i.O == Op.EEnd ? i.A : i.B));
        }
        return watched.Length + around.Max(a => a.Length) <= 31;

        // what an instruction in a pure body depends on begins there
        int From(int k) => bodyEnd != null && bodyEnd[k] >= 0 ? bodyStart[k] : 0;
    }

    const int New = -1,
        Failed = -2;

    /// <summary>
    /// Whether the match has been at this place in the pattern and in the text before, and notes it. In a pure body that led to its
    /// end the result is where the body ended.
    /// </summary>
    int Tried(RxM m, int pc, int p, int len, int[] g)
    {
        m.Remembers = true;
        long k = (long)pc * (len + 1) + p;
        bool pure = bodyEnd != null && bodyEnd[pc] >= 0;
        int entry = !pure && inside != null && inside[pc] >= 0 ? g[inside[pc]] : 0;
        ulong state = around != null ? State(m, pc, p, g) : 0;
        long counts = 0;
        if (counting != null)
            foreach (var (register, most) in counting[pc])
                counts = counts << 20 | (long)(Math.Min(g[register], most) + 1); // at most 100000
        if (state != 0 || entry != 0 || counts != 0)
        {
            var all = (k, state, entry, counts);
            if (!(m.Seen ??= []).Add(all))
                return pure && m.SeenEnds != null && m.SeenEnds.TryGetValue(all, out int there) ? there : Failed;
            if (pure)
                m.Mark(all);
            return New;
        }
        var memo = m.Memo ??= new ulong[((long)Code.Length * (len + 1) >> 6) + 1];
        ref ulong bits = ref memo[k >> 6];
        ulong bit = 1UL << (int)(k & 63);
        if ((bits & bit) != 0)
            return !pure || m.Won == null || (m.Won[k >> 6] & bit) == 0 ? Failed
                : Code[bodyEnd[pc]].O == Op.Cut ? m.Ends[k]
                : p; // it makes no difference where a lookaround ends
        bits |= bit;
        if (pure)
            m.Mark(pc, p);
        return New;
    }

    /// <summary>
    /// What else the rest of the match depends on, besides the place in the pattern and in the text: whether the loops around it
    /// have moved in this round, and what the check at the end of a round will see of the groups.
    /// </summary>
    ulong State(RxM m, int pc, int p, int[] g)
    {
        ulong state = 0;
        foreach (int n in bodyEnd != null && bodyEnd[pc] >= 0 ? [] : watched)
        {
            int to = g[2 * n + 1];
            state = state << 2 | (to < 0 || to != g[2 * n] ? 0u : to == p ? 1u : 2u);
        }
        foreach (var (register, groups) in around[pc])
            state = state << 2 | (g[register] != p ? 0u : groups.Length == 0 ? 1u : (uint)(2 + Captured(m, register, groups, p, g)));
        return state;
    }

    static bool Disjoint(RN x, List<RN> l, int i)
    {
        var a = new bool[256];
        var b = new bool[256];
        First(x, a);
        bool def = false;
        for (; i < l.Count; i++)
        {
            if (
                l[i]
                    is RAnc { K: '^' or '$' or 'b' or 'B' or 'w' or 'W' or 'K' or 'Z' or 'G' }
                        or RLook
                        or RRef
                        or RCall
                        or RCond
                        or RAbs
                || bad(l[i])
            )
                return false;
            if (l[i] is RAnc)
                continue;
            if (First(l[i], b))
            {
                def = true;
                break;
            }
        }
        if (!def && false)
            return false;
        for (int j = 0; j < 256; j++)
            if (a[j] && b[j])
                return false;
        return def;
    }

    void Rep(RRep r)
    {
        if (r.Mode == 2)
        {
            if (r.X is RSet or RLit { Ch: 1 } && r.Hi < 0)
            {
                One(r, 2);
                return;
            }
            int rg = nr;
            nr += 3;
            E(Op.Atom, rg);
            Rep(new RRep(r.X, r.Lo, r.Hi, 0));
            E(Op.Cut, rg);
            return;
        }
        if (r.Hi == 0)
            return;
        if ((r.X is RSet || r.X is RLit { Ch: 1 }) && r.Mode == 0 && r.Hi < 0)
        {
            One(r, 0);
            return;
        }
        bool nul = r.X.Min == 0;
        int size = Size(r.X);
        if (r.Lo * size > 400 || r.Hi > 0 && (r.Hi - r.Lo) * size > 400 && r.Hi - r.Lo > 1)
        {
            int k = nr;
            nr += 2;
            E(Op.CInit, k);
            In lz = null;
            if (r.Mode == 1)
            {
                var j = E(Op.Jmp, c.Count + 2);
                lz = E(Op.CInc, k);
                lz.B = c.Count + 1;
            }
            int top = c.Count;
            var ci = E(Op.CLoop, k, r.Lo, r.Hi);
            ci.Ns = [r.Mode, 0, lz != null ? top - 1 : 0];
            if (nul)
                E(Op.EStart, k + 1);
            Gen(r.X);
            In ee = null;
            if (nul)
                ee = E(Op.EEnd, k + 1);
            E(Op.Jmp, top);
            ci.Ns[1] = c.Count;
            if (ee != null)
            {
                ee.B = c.Count;
                ee.C = r.Hi < 0 ? 2 : 1;
                ee.Own = [r.Lo];
                if (r.Hi < 0 && refers)
                    ee.Ns = GroupsIn(r.X).ToArray();
            }
            return;
        }
        for (int i = 0; i < r.Lo; i++)
            Gen(r.X);
        void split(Action body, Action<In> fix)
        {
            var sp = E(Op.Split);
            sp.A = c.Count;
            body();
            fix(sp);
        }
        if (r.Hi < 0)
        {
            int top = c.Count;
            var sp = E(Op.Split);
            int ek = -1;
            if (nul)
            {
                ek = nr;
                nr++;
                E(Op.EStart, ek);
            }
            Gen(r.X);
            In e = null;
            if (nul)
            {
                e = E(Op.EEnd, ek);
                e.Ns = GroupsIn(r.X).ToArray();
            }
            E(Op.Jmp, top);
            int end = c.Count;
            if (e != null)
                e.B = end;
            if (r.Mode == 1)
            {
                sp.A = end;
                sp.B = top + 1;
            }
            else
            {
                sp.A = top + 1;
                sp.B = end;
            }
        }
        else
        {
            var sps = new List<(In, int)>();
            for (int i = r.Lo; i < r.Hi; i++)
            {
                var sp = E(Op.Split);
                sps.Add((sp, c.Count));
                int ek = -1;
                In e = null;
                if (nul && r.Hi - r.Lo > 1)
                {
                    ek = nr++;
                    E(Op.EStart, ek);
                }
                Gen(r.X);
                if (ek >= 0)
                {
                    e = E(Op.EEnd, ek);
                    if (refers)
                        e.Ns = GroupsIn(r.X).ToArray();
                    sps.Add((e, -1));
                }
            }
            foreach (var (sp, b) in sps)
            {
                if (b < 0)
                {
                    sp.B = c.Count;
                    continue;
                }
                if (r.Mode == 1)
                {
                    sp.A = c.Count;
                    sp.B = b;
                }
                else
                {
                    sp.A = b;
                    sp.B = c.Count;
                }
            }
        }
    }

    void One(RRep r, int mode)
    {
        for (int i = 0; i < r.Lo; i++)
            Gen(r.X);
        var st = E(Op.Star, mode);
        if (r.X is RSet s)
            st.S = s.S;
        else
        {
            var l = (RLit)r.X;
            st.S = CSet.Of([(Dec(l.B), Dec(l.B))]);
        }
    }

    static int Dec(byte[] b)
    {
        int l = 1;
        return RxH.Ch(b, 0, b.Length, ref l);
    }

    static int Size(RN x) =>
        x switch
        {
            RCat k => k.L.Sum(Size),
            RAlt k => k.L.Sum(Size) + 2 * k.L.Count,
            RGrp g => 2 + Size(g.X),
            RRep r => Math.Min(1000, Size(r.X) * Math.Max(1, Math.Max(r.Lo, r.Hi))),
            RLook k => 2 + Size(k.X),
            _ => 1,
        };

    // ---- search
    internal RN Root => root;
    RxNet net;
    bool netTried;
    public static string Engine = Environment.GetEnvironmentVariable("BOULE_REGEX_ENGINE")
        ?? "onig";
    public static long NetUsed,
        OwnUsed;
    public bool NetOK
    {
        get
        {
            if (!netTried)
            {
                net = RxNet.Try(this);
                netTried = true;
            }
            return net != null;
        }
    }

    public int[] Match(byte[] s, int len, int start, bool ascii = false)
    {
        if (Engine != "onig" && ascii && NetOK)
        {
            NetUsed++;
            return net.Match(s, len, start);
        }
        OwnUsed++;
        var g = new int[nr];
        return Search(s, len, start, g) ? g : null;
    }

    /// <summary>Like Match, in a text that begins at start, although there is something before it.</summary>
    public int[] MatchRest(byte[] s, int len, int start)
    {
        var g = new int[nr];
        return Search(s, len, start, g, start) ? g : null;
    }

    void CountUse()
    {
        if (fn == null && ++hits >= Tier)
        {
            fn = RxIL.Compile(this);
            Interlocked.Increment(ref Compiled);
        }
    }

    public bool Search(byte[] s, int len, int start, int[] g, int origin = 0)
    {
        var m = RxM.Rent();
        m.From = start;
        m.Origin = origin;
        m.Deadline = Deadline;
        m.Free = (int)Math.Min(FreeSteps(len), int.MaxValue);
        CountUse();
        try
        {
            int p = start,
                tries = 0,
                whole = start; // if it starts within a character, the bytes before this are characters of their own
            while (whole < len && (s[whole] & 0xC0) == 0x80)
                whole++;
            for (; ; )
            {
                if (behind != null)
                {
                    int from = Math.Max(p - behind.Length, origin);
                    int i = s.AsSpan(from, len - from).IndexOf(behind);
                    if (i < 0)
                        return false;
                    p = from + i + behind.Length;
                    // the text can stand in many places where nothing that can follow it does
                    int skip = p < len && first != null ? s.AsSpan(p, len - p).IndexOfAny(first) : 0;
                    if (skip < 0)
                        return false;
                    if (skip == 0 && p < len && p > whole && (s[p] & 0xC0) == 0x80)
                        skip = 1;
                    if (skip > 0)
                    {
                        p += skip;
                        if ((++tries & 63) == 0)
                            m.CheckTime();
                        continue;
                    }
                }
                else if (pre != null)
                {
                    int i = s.AsSpan(p, len - p).IndexOf(pre);
                    if (i < 0)
                        return false;
                    p += i;
                }
                else if (first != null)
                {
                    int i = s.AsSpan(p, len - p).IndexOfAny(first);
                    if (i < 0)
                        return false;
                    p += i;
                }
                if (Try(m, s, len, p, g))
                    return true;
                if ((++tries & 63) == 0)
                    m.CheckTime();
                if (anchA && p >= 0 || p >= len)
                    return false;
                p++;
                while (p < len && p > whole && (s[p] & 0xC0) == 0x80)
                    p++;
            }
        }
        finally
        {
            m.Back();
        }
    }

    /// <summary>A match that starts exactly at p, in a text that begins at origin; or null.</summary>
    /// <param name="from">Where the search has started, for \G. By default at p.</param>
    public int[] MatchAt(byte[] s, int len, int p, int origin = 0, int from = -1)
    {
        // what a scanner tries mostly fails here
        if (pre != null ? !s.AsSpan(p, len - p).StartsWith(pre) : first != null && (p >= len || !first.Contains(s[p])))
            return null;
        CountUse();
        var g = new int[nr];
        return MatchAt(s, len, p, g, origin, Deadline, from) ? g : null;
    }

    bool MatchAt(byte[] s, int len, int p, int[] g, int origin, long deadline, int from = -1)
    {
        var m = RxM.Rent();
        m.From = from < 0 ? p : from;
        m.Origin = origin;
        m.Deadline = deadline;
        m.Free = (int)Math.Min(FreeSteps(len), int.MaxValue);
        try
        {
            return Try(m, s, len, p, g);
        }
        finally
        {
            m.Back();
        }
    }

    public int NR => nr;

    bool Try(RxM m, byte[] s, int len, int p, int[] g)
    {
        Array.Fill(g, -1);
        m.Sp = 0;
        m.Cur = -1;
        if (fn != null)
        {
            if (!simple && !m.Limited)
                m.Steps = int.MaxValue;
            else if (m.Steps == int.MinValue)
                m.Steps = (int)Math.Min(FreeSteps(len), int.MaxValue); // then the interpreter goes on, which remembers and looks at the clock
            int q = m.Steps <= 0 ? 2 : fn(this, m, s, len, p, g);
            if (q < 2)
                return q == 1;
            Array.Fill(g, -1);
            m.Sp = 0;
        }
        return Interp(m, s, len, p, g);
    }

    bool Interp(RxM m, byte[] s, int len, int p, int[] g)
    {
        int pc = 0;
        long steps = m.IS;
        long limit = FreeSteps(len); // from then on, nothing is tried twice
        var taken = (-1, -1);
        var code = Code;
        for (; ; )
        {
            var i = code[pc];
            bool ok = true;
            switch (i.O)
            {
                case Op.Byte:
                    if (p < len && s[p] == i.A)
                    {
                        p++;
                        pc++;
                    }
                    else
                        ok = false;
                    break;
                case Op.Lit:
                    if (s.AsSpan(p, len - p).StartsWith(i.Bs))
                    {
                        p += i.Bs.Length;
                        pc++;
                    }
                    else
                        ok = false;
                    break;
                case Op.Any:
                    if (p < len && (i.A == 1 || s[p] != 10))
                    {
                        p += RxH.Len(s, p, len);
                        pc++;
                    }
                    else
                        ok = false;
                    break;
                case Op.Set:
                {
                    if (p >= len)
                    {
                        ok = false;
                        break;
                    }
                    int l = 1;
                    if (i.S.Has(RxH.Ch(s, p, len, ref l)))
                    {
                        p += l;
                        pc++;
                    }
                    else
                        ok = false;
                    break;
                }
                case Op.Split:
                    m.Push(i.B, p);
                    pc = i.A;
                    break;
                case Op.Jmp:
                    // Before another round. What was just taken from the stack is noted already
                    if (steps > limit && simple && i.A < pc && (pc, p) != taken && Tried(m, pc, p, len, g) is var was && was != New)
                    {
                        ok = was != Failed;
                        if (ok)
                            (pc, p) = (bodyEnd[pc], was);
                        break;
                    }
                    if (i.A < pc && inside != null && inside[pc] >= 0)
                        steps++; // Cut forgets the ways that this leaves
                    pc = i.A;
                    break;
                case Op.Save:
                    m.SetR(g, i.A, p);
                    pc++;
                    break;
                case Op.GEnd:
                    m.GEnd(g, i.A, i.B, p);
                    pc++;
                    break;
                case Op.Star when steps > limit && simple && i.A != 2:
                {
                    // one character at a time, to stop where another way has been
                    int before;
                    do
                    {
                        m.Push(pc + 1, p);
                        int l = 1;
                        before = Failed;
                        if (p >= len || !i.S.Has(RxH.Ch(s, p, len, ref l)))
                            break;
                        p += l;
                        before = Tried(m, pc, p, len, g);
                    } while (before == New);
                    ok = before != Failed;
                    if (ok)
                        (pc, p) = (bodyEnd[pc], before);
                    break;
                }
                case Op.Star when i.A == 2:
                    p = m.Run(pc, s, p, len, i.S);
                    pc++;
                    break;
                case Op.Star:
                {
                    int start = p;
                    p = RxH.Star(m, s, p, len, i.S, pc + 1);
                    if (inside != null && inside[pc] >= 0)
                        steps += p - start; // see StarInside
                    pc++;
                    break;
                }
                case Op.Match:
                    return true;
                case Op.Ret:
                {
                    if (m.Cur < 0)
                    {
                        ok = false;
                        break;
                    }
                    var f = m.Fr[m.Cur];
                    for (int k = 2 * (NG + 1); k < nr; k++)
                        if (g[k] != f.Sv[k - 2 * (NG + 1)])
                            m.SetR(g, k, f.Sv[k - 2 * (NG + 1)]);
                    m.Push(int.MinValue, m.Cur);
                    m.Cur = f.Par;
                    pc = f.Ret;
                    break;
                }
                case Op.Call:
                    if (m.Fr.Count > 200000)
                        throw new RxError("Stack overflow in regexp matcher");
                    m.Push(int.MinValue, m.Cur);
                    m.Fr.Add((pc + 1, m.Cur, g[(2 * (NG + 1))..]));
                    m.Cur = m.Fr.Count - 1;
                    pc = i.A;
                    break;
                default:
                {
                    int n = Slow(m, i, pc, s, len, ref p, g);
                    if (n < 0)
                        ok = false;
                    else
                        pc = n;
                    break;
                }
            }
            if (!ok)
            {
                for (; ; )
                {
                    if (m.Sp == 0)
                    {
                        m.IS = steps;
                        return false;
                    }
                    int b = m.St[--m.Sp],
                        a = m.St[--m.Sp];
                    if (a < 0)
                    {
                        m.Undo(a, b, g);
                        continue;
                    }
                    m.Tick();
                    if (simple && ++steps > limit && Tried(m, a, b, len, g) is var was && was != New)
                    {
                        if (was == Failed)
                            continue;
                        (pc, p) = (bodyEnd[a], was);
                        break;
                    }
                    p = b;
                    pc = a;
                    taken = (a, b);
                    break;
                }
            }
        }
    }

    // ops shared by interpreter and emitted IL: returns next pc or -1 to fail
    internal int Slow(RxM m, In i, int pc, byte[] s, int len, ref int p, int[] g)
    {
        switch (i.O)
        {
            case Op.Anc:
                return RxH.Anc((char)i.A, s, p, len, m.From, m.Origin) ? pc + 1 : -1;
            case Op.Atom:
                m.Enter(g, i.A + 2);
                m.SetR(g, i.A, m.Sp + 2);
                return pc + 1;
            case Op.Cut:
                m.Cut(g[i.A], p, len, true);
                return pc + 1;
            case Op.Look:
                m.Enter(g, i.A + 2);
                m.SetR(g, i.A + 1, p);
                m.SetR(g, i.A, m.Sp + 2);
                return pc + 1;
            case Op.LookEnd:
                m.Cut(g[i.A], p, len, false);
                p = g[i.A + 1];
                return pc + 1;
            case Op.NegBeg:
                m.Enter(g, i.A + 2);
                m.SetR(g, i.A, m.Sp + 2);
                m.Push(i.B, p);
                return pc + 1;
            case Op.NegEnd:
                m.Unwind(g[i.A], g, len);
                return -1;
            case Op.Back:
            {
                int q = p;
                for (int k = 0; k < i.A; k++)
                {
                    q = RxH.Prev(s, q, m.Origin);
                    if (q < 0)
                        return -1;
                }
                p = q;
                return pc + 1;
            }
            case Op.Ref:
            {
                for (int k = i.Ns.Length - 1; k >= 0; k--)
                {
                    int a = g[i.Own[k]],
                        b = g[2 * i.Ns[k] + 1];
                    if (a < 0 || b < 0)
                        continue;
                    if (b <= a)
                        return pc + 1;
                    if (Again(s, a, b, ref p, len, i.A != 0))
                        return pc + 1;
                }
                return -1;
            }
            case Op.RefAt:
            {
                var (a, b) = CapturedAt(m, i, g);
                return a >= 0 && Again(s, a, b, ref p, len, i.A != 0) ? pc + 1 : -1;
            }
            case Op.Cond:
                foreach (var n in i.Ns)
                    if (g[2 * n + 1] >= 0)
                        return pc + 1;
                return i.B;
            case Op.Keep:
                if (g[0] > p) // \K in a lookahead
                    m.SetR(g, 0, p);
                return pc + 1;
            case Op.EStart:
                m.SetR(g, i.A, p);
                return pc + 1;
            case Op.EEnd:
                if (g[i.A] != p || i.C == 1)
                    return pc + 1;
                if (i.C == 2 && g[i.A - 1] < i.Own[0]) // with a count, which has the register before
                    return pc + 1;
                return i.Ns is { Length: > 0 } groups ? Captured(m, i.A, groups, p, g) switch { 0 => pc + 1, 1 => i.B, _ => -1 } : i.B;
            case Op.CInit:
                m.SetR(g, i.A, 0);
                return pc + 1;
            case Op.CInc:
                m.SetR(g, i.A, g[i.A] + 1);
                return i.B;
            case Op.CLoop:
            {
                int n = g[i.A];
                if (n < i.B)
                {
                    m.SetR(g, i.A, n + 1);
                    return pc + 1;
                }
                if (i.C >= 0 && n >= i.C)
                    return i.Ns[1];
                if (i.Ns[0] == 1)
                {
                    m.Push(i.Ns[2], p);
                    return i.Ns[1];
                }
                m.Push(i.Ns[1], p);
                m.SetR(g, i.A, n + 1);
                return pc + 1;
            }
            case Op.Abs:
            {
                int e = p,
                    p0 = p;
                var sg = new int[i.Sub.NR];
                int lim = p;
                bool hit(int end)
                {
                    for (int q = p0; q <= end; q++)
                    {
                        if (q < len && q > p0 && (s[q] & 0xC0) == 0x80)
                            continue;
                        if (i.Sub.MatchAt(s, end, q, sg, m.Origin, m.Deadline))
                            return true;
                    }
                    return false;
                }
                if (hit(p)) // CRuby allows nothing at all, but only at the end of the text
                    return p == len ? pc + 1 : -1;
                while (lim < len)
                {
                    int nx = lim + RxH.Len(s, lim, len);
                    if (hit(nx))
                        break;
                    m.Push(pc + 1, lim);
                    lim = nx;
                }
                p = lim;
                return pc + 1;
            }
            case Op.Fail:
                return -1;
            default:
                throw new RxError("op " + i.O);
        }
    }

    /// <summary>Whether what lies between a and b comes again at p, which then moves behind it.</summary>
    static bool Again(byte[] s, int a, int b, ref int p, int len, bool ignoreCase)
    {
        if (!ignoreCase)
        {
            if (!s.AsSpan(p, len - p).StartsWith(s.AsSpan(a, b - a)))
                return false;
            p += b - a;
            return true;
        }
        int y = p;
        for (int x = a; x < b; )
        {
            if (y >= len)
                return false;
            int l1 = 1,
                l2 = 1;
            int c1 = RxH.Ch(s, x, len, ref l1),
                c2 = RxH.Ch(s, y, len, ref l2);
            if (c1 != c2 && !RxP.Folds(c1).Contains(c2))
                return false;
            x += l1;
            y += l2;
        }
        p = y;
        return true;
    }

    /// <summary>
    /// After a round of a loop that did not move: 1 if it is over, 0 if a group captured something new, so that a back-reference
    /// can match now, or -1 to give this way up. The groups are those in the loop; the stack has what they were before.
    /// </summary>
    static int Captured(RxM m, int start, int[] groups, int p, int[] g)
    {
        int k = m.Sp - 2;
        while (k >= 0 && m.St[k] != ~start)
            k -= 2;
        int result = 1;
        for (k += 2; k >= 2 && k + 2 < m.Sp; k += 2)
        {
            int r = ~m.St[k];
            if (r < 2 || (r & 1) != 0 || m.St[k + 2] != ~(r + 1) || Array.IndexOf(groups, r / 2) < 0)
                continue;
            int from = m.St[k + 1],
                to = m.St[k + 3];
            if (to < 0 || from != to)
                return 0;
            if (to != p)
                result = -1;
        }
        return result;
    }

    /// <summary>
    /// What a group captured last at another level of recursion. Going back over the stack undoes the assignments in thought:
    /// each entry has the value from before it.
    /// </summary>
    static (int, int) CapturedAt(RxM m, In i, int[] g)
    {
        int level = 0,
            frame = m.Cur;
        var now = new Dictionary<int, int>();
        for (int k = m.Sp - 2; k >= 0; k -= 2)
        {
            int a = m.St[k],
                before = m.St[k + 1];
            if (a >= 0)
                continue;
            if (a == int.MinValue)
            {
                level += frame >= 0 && m.Fr[frame].Par == before ? -1 : 1;
                frame = before;
                continue;
            }
            int r = ~a;
            if (r < 2 || Array.IndexOf(i.Ns, r / 2) < 0)
                continue;
            int value = now.TryGetValue(r, out int v) ? v : g[r];
            now[r] = before;
            if (level == i.B && (r & 1) != 0 && value >= 0)
                return (now.GetValueOrDefault(r - 1, g[r - 1]), value);
        }
        return (-1, -1);
    }

    internal bool HasLazyCounter => Code.Any(i => i.O == Op.CLoop && i.Ns[0] == 1);
    internal bool Rec => rec;
    internal bool IsInside(int pc) => inside != null && inside[pc] >= 0;
}

public static class RxH
{
    [MethodImpl(256)]
    public static int Len(byte[] s, int p, int len)
    {
        byte b = s[p];
        return b < 0x80 ? 1 : LenS(s, p, len);
    }

    static int LenS(byte[] s, int p, int len)
    {
        int l = 1;
        Ch(s, p, len, ref l);
        return l;
    }

    public static int Ch(byte[] s, int p, int len, ref int l)
    {
        byte b = s[p];
        if (b < 0x80)
        {
            l = 1;
            return b;
        }
        if (Rune.DecodeFromUtf8(s.AsSpan(p, len - p), out var r, out int n) == OperationStatus.Done)
        {
            l = n;
            return r.Value;
        }
        l = 1;
        // From within a character, StringScanner sees each byte as a character that is in no class but the negated ones: nothing in Unicode is there.
        return (b & 0xC0) == 0x80 ? 0xE1000 + b : 0x110000 + b;
    }

    public static int Star(RxM m, byte[] s, int p, int len, CSet c, int back)
    {
        ulong a0 = c.A0,
            a1 = c.A1;
        if (back < 0)
        {
            while (p < len)
            {
                byte b = s[p];
                if (b < 128)
                {
                    if (((b < 64 ? a0 : a1) >> (b & 63) & 1) == 0)
                        break;
                    p++;
                }
                else
                {
                    int l = 1;
                    if (!c.Has(Ch(s, p, len, ref l)))
                        break;
                    p += l;
                }
            }
            return p;
        }
        var st = m.St;
        int sp = m.Sp;
        while (p < len)
        {
            byte b = s[p];
            int l = 1;
            if (b < 128)
            {
                if (((b < 64 ? a0 : a1) >> (b & 63) & 1) == 0)
                    break;
            }
            else if (!c.Has(Ch(s, p, len, ref l)))
                break;
            if (sp + 2 > st.Length)
                st = m.Grow();
            st[sp] = back;
            st[sp + 1] = p;
            sp += 2;
            p += l;
        }
        m.Sp = sp;
        return p;
    }

    static bool W(byte[] s, int p, int len, bool ascii)
    {
        if (p < 0 || p >= len)
            return false;
        if (ascii)
            return CSet.Word.Has(s[p]);
        int l = 1;
        int c = Ch(s, p, len, ref l);
        return c < 128 ? CSet.Word.Has(c) : CSet.UWord.Has(c);
    }

    /// <summary>Where the character before p starts, or -1.</summary>
    internal static int Prev(byte[] s, int p, int origin)
    {
        if (p == origin)
            return -1;
        int start = p - 1;
        while (start > origin && (s[start] & 0xC0) == 0x80)
            start--;
        return (s[start] & 0xC0) == 0x80 ? p - 1 : start; // the text can begin within a character
    }

    public static bool Anc(char k, byte[] s, int p, int len, int from, int origin)
    {
        switch (k)
        {
            case '^':
                return p == origin || s[p - 1] == 10 && p < len;
            case '$':
                return p == len || s[p] == 10;
            case 'A':
                return p == origin;
            case 'z':
                return p == len;
            case 'Z':
                return p == len || p == len - 1 && s[p] == 10;
            case 'G':
                return p == from;
            case 'b' or 'w':
                return W(s, Prev(s, p, origin), len, k == 'w') != W(s, p, len, k == 'w');
            case 'B' or 'W':
                return W(s, Prev(s, p, origin), len, k == 'W') == W(s, p, len, k == 'W');
        }
        return false;
    }
}

// Second engine: System.Text.RegularExpressions, generated from the same AST. Only for ASCII subjects, only for constructs with identical semantics.
sealed class RxNet
{
    System.Text.RegularExpressions.Regex rx;
    int ng;

    [ThreadStatic]
    static char[] buf;

    [ThreadStatic]
    static string last;

    [ThreadStatic]
    static byte[] lastB;

    [ThreadStatic]
    static int lastL;

    public static RxNet Try(Rx r)
    {
        var b = new StringBuilder();
        if (!Gen(r.Root, b, false))
            return null;
        try
        {
            var o =
                System.Text.RegularExpressions.RegexOptions.CultureInvariant
                | System.Text.RegularExpressions.RegexOptions.ExplicitCapture;
            o |=
                Rx.Engine == "nb"
                    ? System.Text.RegularExpressions.RegexOptions.NonBacktracking
                    : System.Text.RegularExpressions.RegexOptions.Compiled;
            return new RxNet { rx = new(b.ToString(), o), ng = r.NG };
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    static void C(StringBuilder b, int c) => b.Append("\\x").Append(c.ToString("x2"));

    static void Set(StringBuilder b, CSet s)
    {
        b.Append('[');
        bool any = false;
        for (int i = 0; i < 128; )
        {
            if (!s.Has(i))
            {
                i++;
                continue;
            }
            int j = i;
            while (j < 127 && s.Has(j + 1))
                j++;
            C(b, i);
            if (j > i)
            {
                b.Append('-');
                C(b, j);
            }
            any = true;
            i = j + 1;
        }
        if (!any)
            b.Append("^\\x00-\\uffff");
        b.Append(']');
    }

    static bool Gen(RN x, StringBuilder b, bool loop)
    {
        switch (x)
        {
            case RLit l:
                foreach (var c in l.B)
                {
                    if (c > 127)
                    {
                        b.Append("(?!)");
                    }
                    else
                        C(b, c);
                }
                return true;
            case RSet s:
                Set(b, s.S);
                return true;
            case RCat k:
                b.Append("(?:");
                foreach (var y in k.L)
                    if (!Gen(y, b, loop))
                        return false;
                b.Append(')');
                return true;
            case RAlt k:
                b.Append("(?:");
                for (int i = 0; i < k.L.Count; i++)
                {
                    if (i > 0)
                        b.Append('|');
                    if (!Gen(k.L[i], b, loop))
                        return false;
                }
                b.Append(')');
                return true;
            case RGrp g:
                b.Append("(?<").Append(g.N).Append('>');
                if (!Gen(g.X, b, loop))
                    return false;
                b.Append(')');
                return true;
            case RRep r:
                if (r.X.Min == 0)
                    return false;
                b.Append(r.Mode == 2 ? "(?>(?:" : "(?:");
                if (!Gen(r.X, b, true))
                    return false;
                b.Append(')').Append('{').Append(r.Lo).Append(',');
                if (r.Hi >= 0)
                    b.Append(r.Hi);
                b.Append('}');
                if (r.Mode == 1)
                    b.Append('?');
                if (r.Mode == 2)
                    b.Append(')');
                return true;
            case RLook k:
                if (k.K >= 2 && k.K < 4)
                    return false;
                if (k.K == 1 && Cap(k.X))
                    return false;
                b.Append(
                    k.K == 0 ? "(?="
                    : k.K == 1 ? "(?!"
                    : "(?>"
                );
                if (!Gen(k.X, b, loop))
                    return false;
                b.Append(')');
                return true;
            case RAnc a:
                switch (a.K)
                {
                    case '^':
                        b.Append("(?:(?<![\\s\\S])|(?<=\\n)(?=[\\s\\S]))");
                        return true;
                    case '$':
                        b.Append("(?=\\n|\\z)");
                        return true;
                    case 'A':
                        b.Append("\\A");
                        return true;
                    case 'z':
                        b.Append("\\z");
                        return true;
                    case 'Z':
                        b.Append("(?=\\n?\\z)");
                        return true;
                    case 'b' or 'w':
                        b.Append("\\b");
                        return true;
                    case 'B' or 'W':
                        b.Append("\\B");
                        return true;
                }
                return false;
            case RRef { IC: false, Ns: null, Id: int n }:
                if (loop)
                    return false;
                b.Append("(?:\\k<").Append(n).Append(">)");
                return true;
            default:
                return false;
        }
    }

    static bool Cap(RN x) =>
        x switch
        {
            RGrp => true,
            RCat c => c.L.Any(Cap),
            RAlt c => c.L.Any(Cap),
            RRep r => Cap(r.X),
            RLook k => Cap(k.X),
            _ => false,
        };

    public int[] Match(byte[] s, int len, int start)
    {
        if (ng == 0)
        {
            if (lastB != s || lastL != len || start == 0 || last != null)
            {
                if (buf == null || buf.Length < len)
                    buf = new char[len * 2 + 64];
                Encoding.Latin1.GetChars(s, 0, len, buf, 0);
                lastB = s;
                lastL = len;
                last = null;
            }
            foreach (var v in rx.EnumerateMatches(buf.AsSpan(0, len), start))
                return [v.Index, v.Index + v.Length];
            return null;
        }
        if (lastB != s || lastL != len || start == 0 || last == null)
        {
            last = Encoding.Latin1.GetString(s, 0, len);
            lastB = s;
            lastL = len;
        }
        var m = rx.Match(last, start);
        if (!m.Success)
            return null;
        var g = new int[2 * ng + 2];
        g[0] = m.Index;
        g[1] = m.Index + m.Length;
        for (int i = 1; i <= ng; i++)
        {
            var q = m.Groups[i];
            if (q.Success)
            {
                g[2 * i] = q.Index;
                g[2 * i + 1] = q.Index + q.Length;
            }
            else
                g[2 * i] = g[2 * i + 1] = -1;
        }
        return g;
    }
}

static class RxIL
{
    static readonly MethodInfo Slow = typeof(Rx).GetMethod(
        "Slow",
        BindingFlags.NonPublic | BindingFlags.Instance
    );
    static readonly FieldInfo St = typeof(RxM).GetField("St"),
        Sp = typeof(RxM).GetField("Sp"),
        CodeF = typeof(Rx).GetField("Code", BindingFlags.NonPublic | BindingFlags.Instance);

    public static RxFn Compile(Rx r)
    {
        if (r.Rec || r.Code.Length > 2000)
            return null;
        var dm = new DynamicMethod(
            "rx",
            typeof(int),
            [typeof(Rx), typeof(RxM), typeof(byte[]), typeof(int), typeof(int), typeof(int[])],
            typeof(Rx).Module,
            true
        );
        var g = dm.GetILGenerator();
        var code = r.Code;
        var lb = code.Select(_ => g.DefineLabel()).ToArray();
        var fail = g.DefineLabel();
        var p = g.DeclareLocal(typeof(int));
        var a = g.DeclareLocal(typeof(int));
        var b = g.DeclareLocal(typeof(int));
        var ch = g.DeclareLocal(typeof(int));
        var n = g.DeclareLocal(typeof(int));
        var len1 = g.DeclareLocal(typeof(int));
        void I(int v) => g.Emit(OpCodes.Ldc_I4, v);
        g.Emit(OpCodes.Ldarg, 4);
        g.Emit(OpCodes.Stloc, p);
        void Push(Action x, Action y)
        {
            g.Emit(OpCodes.Ldarg_1);
            x();
            y();
            g.Emit(OpCodes.Call, typeof(RxM).GetMethod("Push"));
        }
        void EndChk()
        {
            g.Emit(OpCodes.Ldloc, p);
            g.Emit(OpCodes.Ldarg_3);
            g.Emit(OpCodes.Bge, fail);
        }
        void Cur()
        {
            g.Emit(OpCodes.Ldarg_2);
            g.Emit(OpCodes.Ldloc, p);
            g.Emit(OpCodes.Ldelem_U1);
        }
        void Adv()
        {
            g.Emit(OpCodes.Ldloc, p);
            g.Emit(OpCodes.Add);
            g.Emit(OpCodes.Stloc, p);
        }
        for (int k = 0; k < code.Length; k++)
        {
            g.MarkLabel(lb[k]);
            var i = code[k];
            switch (i.O)
            {
                case Op.Byte:
                    EndChk();
                    Cur();
                    I(i.A);
                    g.Emit(OpCodes.Bne_Un, fail);
                    I(1);
                    Adv();
                    break;
                case Op.Lit:
                    g.Emit(OpCodes.Ldloc, p);
                    I(i.Bs.Length);
                    g.Emit(OpCodes.Add);
                    g.Emit(OpCodes.Ldarg_3);
                    g.Emit(OpCodes.Bgt, fail);
                    for (int j = 0; j < i.Bs.Length; j++)
                    {
                        g.Emit(OpCodes.Ldarg_2);
                        g.Emit(OpCodes.Ldloc, p);
                        I(j);
                        g.Emit(OpCodes.Add);
                        g.Emit(OpCodes.Ldelem_U1);
                        I(i.Bs[j]);
                        g.Emit(OpCodes.Bne_Un, fail);
                    }
                    I(i.Bs.Length);
                    Adv();
                    break;
                case Op.Any:
                    EndChk();
                    if (i.A == 0)
                    {
                        Cur();
                        I(10);
                        g.Emit(OpCodes.Beq, fail);
                    }
                    g.Emit(OpCodes.Ldarg_2);
                    g.Emit(OpCodes.Ldloc, p);
                    g.Emit(OpCodes.Ldarg_3);
                    g.Emit(OpCodes.Call, typeof(RxH).GetMethod("Len"));
                    Adv();
                    break;
                case Op.Set:
                {
                    EndChk();
                    var na = g.DefineLabel();
                    var hi = g.DefineLabel();
                    var done = g.DefineLabel();
                    Cur();
                    g.Emit(OpCodes.Stloc, ch);
                    g.Emit(OpCodes.Ldloc, ch);
                    I(128);
                    g.Emit(OpCodes.Bge, na);
                    g.Emit(OpCodes.Ldloc, ch);
                    I(64);
                    g.Emit(OpCodes.Bge, hi);
                    void T(ulong m)
                    {
                        g.Emit(OpCodes.Ldc_I8, (long)m);
                        g.Emit(OpCodes.Ldloc, ch);
                        I(63);
                        g.Emit(OpCodes.And);
                        g.Emit(OpCodes.Shr_Un);
                        g.Emit(OpCodes.Ldc_I8, 1L);
                        g.Emit(OpCodes.And);
                        g.Emit(OpCodes.Brfalse, fail);
                        I(1);
                        Adv();
                        g.Emit(OpCodes.Br, done);
                    }
                    T(i.S.A0);
                    g.MarkLabel(hi);
                    T(i.S.A1);
                    g.MarkLabel(na);
                    g.Emit(OpCodes.Ldarg_0);
                    g.Emit(OpCodes.Ldfld, CodeF);
                    I(k);
                    g.Emit(OpCodes.Ldelem_Ref);
                    g.Emit(OpCodes.Ldfld, typeof(In).GetField("S"));
                    g.Emit(OpCodes.Ldarg_2);
                    g.Emit(OpCodes.Ldloc, p);
                    g.Emit(OpCodes.Ldarg_3);
                    g.Emit(OpCodes.Ldloca, len1);
                    g.Emit(OpCodes.Call, typeof(RxH).GetMethod("Ch"));
                    g.Emit(OpCodes.Call, typeof(CSet).GetMethod("Has"));
                    g.Emit(OpCodes.Brfalse, fail);
                    g.Emit(OpCodes.Ldloc, len1);
                    Adv();
                    g.MarkLabel(done);
                    break;
                }
                case Op.Split:
                    Push(() => I(i.B), () => g.Emit(OpCodes.Ldloc, p));
                    if (i.A != k + 1)
                        g.Emit(OpCodes.Br, lb[i.A]);
                    break;
                case Op.Jmp:
                    if (i.A < k && r.IsInside(k))
                    {
                        g.Emit(OpCodes.Ldarg_1);
                        g.Emit(OpCodes.Call, typeof(RxM).GetMethod("CountRound"));
                    }
                    g.Emit(OpCodes.Br, lb[i.A]);
                    break;
                case Op.Save:
                    g.Emit(OpCodes.Ldarg_1);
                    g.Emit(OpCodes.Ldarg, 5);
                    I(i.A);
                    g.Emit(OpCodes.Ldloc, p);
                    g.Emit(OpCodes.Call, typeof(RxM).GetMethod("SetR"));
                    break;
                case Op.GEnd:
                    g.Emit(OpCodes.Ldarg_1);
                    g.Emit(OpCodes.Ldarg, 5);
                    I(i.A);
                    I(i.B);
                    g.Emit(OpCodes.Ldloc, p);
                    g.Emit(OpCodes.Call, typeof(RxM).GetMethod("GEnd"));
                    break;
                case Op.Star:
                    g.Emit(OpCodes.Ldarg_1);
                    if (i.A == 2)
                        I(k);
                    g.Emit(OpCodes.Ldarg_2);
                    g.Emit(OpCodes.Ldloc, p);
                    g.Emit(OpCodes.Ldarg_3);
                    g.Emit(OpCodes.Ldarg_0);
                    g.Emit(OpCodes.Ldfld, CodeF);
                    I(k);
                    g.Emit(OpCodes.Ldelem_Ref);
                    g.Emit(OpCodes.Ldfld, typeof(In).GetField("S"));
                    if (i.A != 2)
                        I(k + 1);
                    g.Emit(
                        OpCodes.Call,
                        i.A == 2 ? typeof(RxM).GetMethod("Run")
                            : r.IsInside(k) ? typeof(RxM).GetMethod("StarInside")
                            : typeof(RxH).GetMethod("Star")
                    );
                    g.Emit(OpCodes.Stloc, p);
                    break;
                case Op.Match:
                    I(1);
                    g.Emit(OpCodes.Ret);
                    break;
                default:
                    g.Emit(OpCodes.Ldarg_0);
                    g.Emit(OpCodes.Ldarg_1);
                    g.Emit(OpCodes.Ldarg_0);
                    g.Emit(OpCodes.Ldfld, CodeF);
                    I(k);
                    g.Emit(OpCodes.Ldelem_Ref);
                    I(k);
                    g.Emit(OpCodes.Ldarg_2);
                    g.Emit(OpCodes.Ldarg_3);
                    g.Emit(OpCodes.Ldloca, p);
                    g.Emit(OpCodes.Ldarg, 5);
                    g.Emit(OpCodes.Call, Slow);
                    g.Emit(OpCodes.Stloc, n);
                    g.Emit(OpCodes.Ldloc, n);
                    I(0);
                    g.Emit(OpCodes.Blt, fail);
                    if (i.O is Op.Cond or Op.EEnd or Op.CInc)
                    {
                        g.Emit(OpCodes.Ldloc, n);
                        I(i.B);
                        g.Emit(OpCodes.Beq, lb[i.B]);
                    }
                    if (i.O == Op.CLoop)
                    {
                        g.Emit(OpCodes.Ldloc, n);
                        I(i.Ns[1]);
                        g.Emit(OpCodes.Beq, lb[i.Ns[1]]);
                    }
                    break;
            }
        }
        g.MarkLabel(fail);
        var und = g.DefineLabel();
        var go = g.DefineLabel();
        g.Emit(OpCodes.Ldarg_1);
        g.Emit(OpCodes.Ldfld, Sp);
        g.Emit(OpCodes.Brtrue, go);
        I(0);
        g.Emit(OpCodes.Ret);
        g.MarkLabel(go);
        g.Emit(OpCodes.Ldarg_1);
        g.Emit(OpCodes.Ldarg_1);
        g.Emit(OpCodes.Ldfld, Sp);
        I(2);
        g.Emit(OpCodes.Sub);
        g.Emit(OpCodes.Stfld, Sp);
        void StAt(int o, LocalBuilder t)
        {
            g.Emit(OpCodes.Ldarg_1);
            g.Emit(OpCodes.Ldfld, St);
            g.Emit(OpCodes.Ldarg_1);
            g.Emit(OpCodes.Ldfld, Sp);
            I(o);
            g.Emit(OpCodes.Add);
            g.Emit(OpCodes.Ldelem_I4);
            g.Emit(OpCodes.Stloc, t);
        }
        StAt(0, a);
        StAt(1, b);
        g.Emit(OpCodes.Ldloc, a);
        I(0);
        g.Emit(OpCodes.Blt, und);
        var stf = typeof(RxM).GetField("Steps");
        var okk = g.DefineLabel();
        g.Emit(OpCodes.Ldarg_1);
        g.Emit(OpCodes.Ldarg_1);
        g.Emit(OpCodes.Ldfld, stf);
        I(1);
        g.Emit(OpCodes.Sub);
        g.Emit(OpCodes.Stfld, stf);
        g.Emit(OpCodes.Ldarg_1);
        g.Emit(OpCodes.Ldfld, stf);
        I(0);
        g.Emit(OpCodes.Bgt, okk);
        I(2);
        g.Emit(OpCodes.Ret);
        g.MarkLabel(okk);
        g.Emit(OpCodes.Ldloc, b);
        g.Emit(OpCodes.Stloc, p);
        g.Emit(OpCodes.Ldloc, a);
        g.Emit(OpCodes.Switch, lb);
        I(0);
        g.Emit(OpCodes.Ret);
        g.MarkLabel(und);
        g.Emit(OpCodes.Ldarg_1);
        g.Emit(OpCodes.Ldloc, a);
        g.Emit(OpCodes.Ldloc, b);
        g.Emit(OpCodes.Ldarg, 5);
        g.Emit(OpCodes.Call, typeof(RxM).GetMethod("Undo"));
        g.Emit(OpCodes.Br, fail);
        return dm.CreateDelegate<RxFn>();
    }
}
