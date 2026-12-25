// Onigmo-compatible backtracking regex over UTF-8 bytes. Pattern -> AST -> bytecode -> (interpreter | IL once hot).
using System.Buffers;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;

namespace Boule.Loupe;

public sealed class RxError(string m) : Exception(m);

public sealed class CSet
{
    public ulong A0,
        A1;
    public int[] R = []; // R: sorted [lo,hi] pairs covering everything, ASCII duplicated into A0/A1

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

    public CSet Not()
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

    public CSet Fold()
    {
        var o = Rs().ToList();
        foreach (var (a, b) in Rs())
            if (b - a < 5000)
                for (int i = a; i <= b; i++)
                    foreach (var f in RxP.Folds(i))
                        o.Add((f, f));
            else
                foreach (var c in Enumerable.Range(0, 26))
                {
                    if (Has('a' + c))
                        o.Add(('A' + c, 'A' + c));
                    if (Has('A' + c))
                        o.Add(('a' + c, 'a' + c));
                }
        return Of(o);
    }

    static readonly Dictionary<string, CSet> props = new();

    static CSet Scan(string k, Func<int, UnicodeCategory, bool> f)
    {
        lock (props)
        {
            if (props.TryGetValue(k, out var c))
                return c;
            var o = new List<(int, int)>();
            int s = -1;
            for (int i = 0; i <= 0x110000; i++)
            {
                bool h = i < 0x110000 && f(i, CharUnicodeInfo.GetUnicodeCategory(i));
                if (h && s < 0)
                    s = i;
                else if (!h && s >= 0)
                {
                    o.Add((s, i - 1));
                    s = -1;
                }
            }
            return props[k] = Of(o);
        }
    }

    static bool L(UnicodeCategory c) => c <= UnicodeCategory.OtherLetter;

    static bool Mk(UnicodeCategory c) =>
        c is >= UnicodeCategory.NonSpacingMark and <= UnicodeCategory.EnclosingMark;

    static bool W(int i, UnicodeCategory c) =>
        L(c)
        || Mk(c)
        || c
            is UnicodeCategory.DecimalDigitNumber
                or UnicodeCategory.LetterNumber
                or UnicodeCategory.ConnectorPunctuation
        || i is 0x200c or 0x200d && false;

    static readonly string[] cats =
    [
        "Lu",
        "Ll",
        "Lt",
        "Lm",
        "Lo",
        "Mn",
        "Mc",
        "Me",
        "Nd",
        "Nl",
        "No",
        "Zs",
        "Zl",
        "Zp",
        "Cc",
        "Cf",
        "Cs",
        "Co",
        "Pc",
        "Pd",
        "Ps",
        "Pe",
        "Pi",
        "Pf",
        "Po",
        "Sm",
        "Sc",
        "Sk",
        "So",
        "Cn",
    ];
    public static CSet Digit = Of([('0', '9')]),
        Word = Of([('0', '9'), ('a', 'z'), ('A', 'Z'), ('_', '_')]),
        Space = Of([(9, 13), (32, 32)]),
        Hex = Of([('0', '9'), ('a', 'f'), ('A', 'F')]),
        All = Of([(0, 0x10FFFF)]),
        NoNL = Of([(0, 9), (11, 0x10FFFF)]);
    public static CSet UWord => Scan("word", W);

    public static CSet Prop(string n, bool err = true)
    {
        var k = n.ToLowerInvariant().Replace("_", "").Replace(" ", "").Replace("-", "");
        switch (k)
        {
            case "alpha":
            case "alphabetic":
                return Scan("alpha", (i, c) =>
                    L(c)
                    || c is UnicodeCategory.LetterNumber
                    || Mk(c)
                        && c != UnicodeCategory.EnclosingMark
                        && !(i is >= 0x300 and <= 0x344 or >= 0x346 and <= 0x36f)
                );
            case "digit":
                return Scan("nd", (i, c) => c == UnicodeCategory.DecimalDigitNumber);
            case "alnum":
                return Prop("alpha").Or(Prop("digit"));
            case "upper":
            case "uppercase":
                return Scan("up", (i, c) =>
                    c == UnicodeCategory.UppercaseLetter || i is >= 0x2160 and <= 0x216f
                );
            case "lower":
            case "lowercase":
                return Scan("lo", (i, c) =>
                    c == UnicodeCategory.LowercaseLetter || i is 0xaa or 0xba
                );
            case "space":
            case "whitespace":
                return Scan("sp", (i, c) =>
                    i is >= 9 and <= 13 or 0x85
                    || c
                        is >= UnicodeCategory.SpaceSeparator
                            and <= UnicodeCategory.ParagraphSeparator
                );
            case "blank":
                return Scan("bl", (i, c) => i == 9 || c == UnicodeCategory.SpaceSeparator);
            case "word":
                return UWord;
            case "punct":
                return Scan("pu", (i, c) =>
                    c
                        is >= UnicodeCategory.ConnectorPunctuation
                            and <= UnicodeCategory.OtherPunctuation
                    || i is '$' or '+' or '<' or '=' or '>' or '^' or '`' or '|' or '~'
                );
            case "cntrl":
                return Scan("cc", (i, c) => c == UnicodeCategory.Control);
            case "xdigit":
                return Hex;
            case "ascii":
                return Of([(0, 127)]);
            case "any":
                return All;
            case "graph":
                return Scan("gr", (i, c) =>
                    c
                        is not (
                            UnicodeCategory.Control
                            or UnicodeCategory.Surrogate
                            or UnicodeCategory.OtherNotAssigned
                            or >= UnicodeCategory.SpaceSeparator
                            and <= UnicodeCategory.ParagraphSeparator
                        )
                    && i != 0x85
                );
            case "print":
                return Scan("pr", (i, c) =>
                    c
                        is not (
                            UnicodeCategory.Control
                            or UnicodeCategory.Surrogate
                            or UnicodeCategory.OtherNotAssigned
                            or UnicodeCategory.LineSeparator
                            or UnicodeCategory.ParagraphSeparator
                        )
                );
            case "hiragana":
                return Of([
                    (0x3041, 0x3096),
                    (0x309d, 0x309f),
                    (0x1b001, 0x1b11f),
                    (0x1f200, 0x1f200),
                ]);
            case "katakana":
                return Of([
                    (0x30a1, 0x30fa),
                    (0x30fd, 0x30ff),
                    (0x31f0, 0x31ff),
                    (0x32d0, 0x32fe),
                    (0x3300, 0x3357),
                    (0xff66, 0xff6f),
                    (0xff71, 0xff9d),
                ]);
            case "han":
                return Of([
                    (0x2e80, 0x2e99),
                    (0x2e9b, 0x2ef3),
                    (0x2f00, 0x2fd5),
                    (0x3005, 0x3005),
                    (0x3007, 0x3007),
                    (0x3021, 0x3029),
                    (0x3038, 0x303b),
                    (0x3400, 0x4dbf),
                    (0x4e00, 0x9fff),
                    (0xf900, 0xfa6d),
                    (0xfa70, 0xfad9),
                    (0x20000, 0x323af),
                ]);
            case "latin":
                return Scan("lat", (i, c) =>
                    L(c)
                    && (
                        i < 0x250 && i != 0xb5
                        || i is >= 0x1e00 and <= 0x1eff or >= 0xff21 and <= 0xff5a
                    )
                );
            case "greek":
                return Scan("grk", (i, c) =>
                    L(c) && i is >= 0x370 and <= 0x3ff or >= 0x1f00 and <= 0x1ffe
                );
            case "cyrillic":
                return Scan("cyr", (i, c) => i is >= 0x400 and <= 0x52f);
        }
        for (int i = 0; i < cats.Length; i++)
            if (cats[i].ToLowerInvariant() == k)
            {
                int z = i;
                return Scan("c" + k, (_, c) => (int)c == z);
            }
        if (k.Length == 1 && "lmnzcps".Contains(k))
            return Scan("g" + k, (_, c) => cats[(int)c][0] == char.ToUpper(k[0]));
        string[] lg =
        [
            "letter",
            "l",
            "mark",
            "m",
            "number",
            "n",
            "separator",
            "z",
            "other",
            "c",
            "punctuation",
            "p",
            "symbol",
            "s",
        ];
        int j = Array.IndexOf(lg, k);
        if (j >= 0 && j % 2 == 0)
            return Prop(lg[j + 1]);
        if (err)
            throw new RxError("invalid character property name {" + n + "}");
        return null;
    }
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

sealed class RRef(object id, bool ic) : RN
{
    public object Id = id;
    public bool IC = ic;
    public int[] Ns;
}

sealed class RCall(object id) : RN
{
    public object Id = id;
}

sealed class RCond(object id, RN a, RN b) : RN
{
    public object Id = id;
    public RN A = a,
        B = b;
    public override int Min => Math.Min(A.Min, B.Min);
}

sealed class RAbs(RN x) : RN
{
    public RN X = x;
}

sealed class RxP
{
    readonly int[] s;
    int p;
    bool ic,
        ml,
        ex;
    public int NG;
    public readonly Dictionary<string, List<int>> Names = new();
    readonly bool named;
    bool au = false;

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
        return d;
    }

    public static int[] Folds(int c)
    {
        if (c < 128 && !char.IsAsciiLetter((char)c))
            return [];
        return FT.T.TryGetValue(c, out var f) ? f : [];
    }

    public RxP(string src, int fl)
    {
        s = src.EnumerateRunes().Select(r => r.Value).ToArray();
        ic = (fl & 1) != 0;
        ex = (fl & 2) != 0;
        ml = (fl & 4) != 0;
        named = HasNamed();
    }

    bool HasNamed()
    {
        bool cl = false;
        for (int i = 0; i + 2 < s.Length; i++)
        {
            if (s[i] == '\\')
            {
                i++;
                continue;
            }
            if (s[i] == '[')
                cl = true;
            else if (s[i] == ']')
                cl = false;
            else if (
                !cl
                && s[i] == '('
                && s[i + 1] == '?'
                && (
                    s[i + 2] == '<' && i + 3 < s.Length && s[i + 3] is not ('=' or '!')
                    || s[i + 2] == '\''
                )
            )
                return true;
        }
        return false;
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
        var l = new List<RN> { Cat() };
        while (Eat('|'))
            l.Add(Cat());
        (ic, ml, ex) = (a, b, c);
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
            {
                (lo, hi) = (hi, lo);
                if (iv)
                    mode = 2;
            }
            if (a is RAnc)
            {
                if (lo == 0)
                {
                    a = new RRep(a, lo, 1, mode);
                }
                continue;
            }
            a = new RRep(a, lo, hi, mode);
        }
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
            throw new RxError("invalid group name <>");
        return b.ToString();
    }

    static object Id(string n) => int.TryParse(n, out int i) ? i : n;

    object Rel(object o, string raw)
    {
        if (o is int i && raw[0] == '-')
            return NG + 1 + i;
        if (o is int j && raw[0] == '+')
            return NG + j;
        return o;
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
                var k = Cls();
                return new RSet(ic ? k.Fold() : k);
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
            Close(null);
            return null;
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
            int q = s[p++];
            var nm = Until(q == '<' ? '>' : '\'');
            if (nm == "" || char.IsDigit(nm[0]))
                throw new RxError($"invalid group name <{nm}>");
            int n = ++NG;
            if (!Names.TryGetValue(nm, out var l))
                Names[nm] = l = new();
            l.Add(n);
            return Close(new RGrp(n, Alt()));
        }
        if (Eat('('))
        {
            int q = Pk();
            string nm;
            if (q is '<' or '\'')
            {
                p++;
                nm = Until(q == '<' ? '>' : '\'');
                Close(null);
            }
            else
                nm = Until(')');
            var id = Id(nm);
            var x = Alt();
            if (x is RAlt { L.Count: > 2 })
                throw new RxError("invalid conditional pattern");
            return Close(
                x is RAlt a ? new RCond(id, a.L[0], a.L[1]) : new RCond(id, x, new RCat([]))
            );
        }
        bool on = true;
        bool i = ic,
            m = ml,
            e = ex;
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
                    au = c == 'u';
                    break;
                case ')':
                    (ic, ml, ex) = (i, m, e);

                    { // isolated option applies to rest of enclosing group, alternation included
                        var r = AltRest();
                        return r;
                    }
                case ':':
                {
                    var sv = (ic, ml, ex);
                    (ic, ml, ex) = (i, m, e);
                    var x = Alt();
                    (ic, ml, ex) = sv;
                    return Close(x);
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

    int EscCh(int c, bool cls)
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
            case 'x':
            {
                int v = 0,
                    n = 0;
                while (n < 2 && Uri.IsHexDigit((char)Math.Max(0, Pk())))
                {
                    v = v * 16 + Convert.ToInt32(((char)s[p++]).ToString(), 16);
                    n++;
                }
                if (n == 0)
                    throw new RxError("invalid hex escape");
                return v;
            }
            case 'u':
            {
                if (Eat('{'))
                {
                    int v = 0;
                    while (Pk() != '}' && Pk() != ' ' && p < s.Length)
                        v = v * 16 + Convert.ToInt32(((char)s[p++]).ToString(), 16);
                    if (Pk() == ' ')
                    {
                        while (Pk() == ' ')
                            p++;
                        if (Pk() != '}')
                        {
                            s[p - 1] = '{';
                            p -= 1;
                            multi = true;
                        }
                        else
                            p++;
                    }
                    else
                        p++;
                    return v;
                }
                int w = 0;
                for (int i = 0; i < 4; i++)
                {
                    if (!Uri.IsHexDigit((char)Math.Max(0, Pk())))
                        throw new RxError("invalid Unicode escape");
                    w = w * 16 + Convert.ToInt32(((char)s[p++]).ToString(), 16);
                }
                return w;
            }
            case 'c':
                return s[p++] & 31;
            case 'C':
                p++;
                return s[p++] & 31;
            case >= '0' and <= '7' when cls || c == '0':
            {
                int v = c - '0',
                    n = 1;
                while (n < 3 && Pk() is >= '0' and <= '7')
                {
                    v = v * 8 + s[p++] - '0';
                    n++;
                }
                return v;
            }
            default:
                return c;
        }
    }

    bool multi;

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
            case 'b':
            case 'B':
            case 'G':
            case 'K':
                return new RAnc((char)c);
            case 'd':
                return new RSet(au ? CSet.Prop("digit") : CSet.Digit);
            case 'D':
                return new RSet((au ? CSet.Prop("digit") : CSet.Digit).Not());
            case 'w':
                return new RSet(au ? CSet.UWord : CSet.Word);
            case 'W':
                return new RSet((au ? CSet.UWord : CSet.Word).Not());
            case 's':
                return new RSet(CSet.Space);
            case 'S':
                return new RSet(CSet.Space.Not());
            case 'h':
                return new RSet(CSet.Hex);
            case 'H':
                return new RSet(CSet.Hex.Not());
            case 'R':
                return new RLook(
                    new RAlt([
                        new RLit([13, 10], 2),
                        new RSet(CSet.Of([(10, 13), (0x85, 0x85), (0x2028, 0x2029)])),
                    ]),
                    4
                );
            case 'X':
                return new RAnc('X');
            case 'p':
            case 'P':
                return new RSet(ic ? PropC(c == 'P').Fold() : PropC(c == 'P'));
            case 'k':
            {
                int q = s[p++];
                if (q is not ('<' or '\''))
                    throw new RxError("invalid backref number/name");
                var n = Until(q == '<' ? '>' : '\'');
                return new RRef(Rel(Id(n), n), ic);
            }
            case 'g':
            {
                int q = s[p++];
                if (q is not ('<' or '\''))
                    throw new RxError("undefined group option");
                var n = Until(q == '<' ? '>' : '\'');
                return new RCall(Rel(Id(n), n));
            }
            case >= '1' and <= '9':
            {
                int sv = p;
                p--;
                int n = Num();
                if (!named && (n <= 9 || n <= NG))
                    return new RRef(n, ic);
                p = sv;
                if (c <= '7')
                {
                    int v = c - '0',
                        k = 1;
                    while (k < 3 && Pk() is >= '0' and <= '7')
                    {
                        v = v * 8 + s[p++] - '0';
                        k++;
                    }
                    return Ch(v);
                }
                return Ch(c);
            }
            default:
            {
                int v = EscCh(c, false);
                if (c == 'u' && multi)
                {
                    multi = false;
                    var l = new List<RN> { Ch(v) };
                    while (true)
                    {
                        p++;
                        int w = 0;
                        while (Pk() != '}' && Pk() != ' ')
                            w = w * 16 + Convert.ToInt32(((char)s[p++]).ToString(), 16);
                        l.Add(Ch(w));
                        if (Eat('}'))
                            break;
                    }
                    return new RCat(l);
                }
                if (c == 'x' && v >= 128)
                {
                    var b = new List<byte> { (byte)v };
                    while (Pk() == '\\' && Pk(1) == 'x')
                    {
                        p += 2;
                        b.Add((byte)EscCh('x', false));
                    }
                    return new RLit(b.ToArray(), 1);
                }
                return Ch(v);
            }
        }
    }

    CSet PropC(bool neg)
    {
        if (!Eat('{'))
            throw new RxError("invalid character property name {p}");
        if (Eat('^'))
            neg = !neg;
        var c = CSet.Prop(Until('}'));
        return neg ? c.Not() : c;
    }

    CSet Cls()
    {
        bool neg = Eat('^');
        CSet acc = null;
        var cur = new List<(int, int)>();
        bool first = true;
        for (; ; )
        {
            if (p >= s.Length)
                throw new RxError("premature end of char-class");
            int c = s[p++];
            if (c == ']' && !first)
                break;
            if (c == ']' && first && !s.Skip(p).Contains(']'))
                throw new RxError("empty char-class");
            first = false;
            if (c == '[' && Pk() == ':')
            {
                int e = p;
                while (e + 1 < s.Length && !(s[e] == ':' && s[e + 1] == ']' && e > p))
                    e++;
                if (e + 1 < s.Length)
                {
                    bool n = Pk(1) == '^';
                    var nm = string.Concat(s[(p + (n ? 2 : 1))..e].Select(z => (char)z));
                    var q = nm
                        is "alpha"
                            or "digit"
                            or "alnum"
                            or "upper"
                            or "lower"
                            or "space"
                            or "blank"
                            or "punct"
                            or "cntrl"
                            or "xdigit"
                            or "graph"
                            or "print"
                            or "word"
                            or "ascii"
                        ? CSet.Prop(nm)
                        : null;
                    if (q != null)
                    {
                        p = e + 2;
                        cur.AddRange((n ? q.Not() : q).Rs());
                        continue;
                    }
                }
            }
            if (c == '[')
            {
                cur.AddRange(Cls().Rs());
                continue;
            }
            if (c == '&' && Pk() == '&')
            {
                p++;
                var x = CSet.Of(cur);
                acc = acc == null ? x : acc.And(x);
                cur.Clear();
                continue;
            }
            if (c == '\\')
            {
                int d = s[p++];
                CSet k = d switch
                {
                    'd' => CSet.Digit,
                    'D' => CSet.Digit.Not(),
                    'w' => CSet.Word,
                    'W' => CSet.Word.Not(),
                    's' => CSet.Space,
                    'S' => CSet.Space.Not(),
                    'h' => CSet.Hex,
                    'H' => CSet.Hex.Not(),
                    'p' or 'P' => PropC(d == 'P'),
                    'R' => CSet.Of([('R', 'R')]),
                    _ => null,
                };
                if (k != null)
                {
                    cur.AddRange(k.Rs());
                    continue;
                }
                c = d == 'b' ? 8 : EscCh(d, true);
                if (multi)
                {
                    multi = false;
                    cur.Add((c, c));
                    while (true)
                    {
                        p++;
                        int w = 0;
                        while (Pk() != '}' && Pk() != ' ')
                            w = w * 16 + Convert.ToInt32(((char)s[p++]).ToString(), 16);
                        cur.Add((w, w));
                        if (Eat('}'))
                            break;
                    }
                    continue;
                }
            }
            if (Pk() == '-' && Pk(1) != ']' && Pk(1) >= 0 && Pk(1) != '[')
            {
                int sv = p;
                p++;
                int d = s[p++];
                if (d == '\\')
                {
                    d = s[p++];
                    if (d is 'd' or 'w' or 's' or 'h' or 'D' or 'W' or 'S' or 'H' or 'p')
                    {
                        p = sv;
                        cur.Add((c, c));
                        continue;
                    }
                    d = d == 'b' ? 8 : EscCh(d, true);
                }
                if (d < c)
                    throw new RxError("empty range in char class");
                cur.Add((c, d));
            }
            else
                cur.Add((c, c));
        }
        var r = CSet.Of(cur);
        if (acc != null)
            r = acc.And(r);
        return neg ? (ic ? r.Fold() : r).Not() : r;
    }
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
    public int[] Ns;
    public Rx Sub;
}

public delegate int RxFn(Rx r, RxM m, byte[] s, int len, int p, int[] g);

public sealed class RxM
{
    public int[] St = new int[256];
    public int Sp;
    public int P,
        From,
        Steps;
    public ulong[] Memo;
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
        m.IS = 0;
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

    // drop choice points above h but keep capture-undo records
    public void Cut(int h)
    {
        int w = h;
        for (int i = h; i < Sp; i += 2)
            if (St[i] < 0)
            {
                St[w] = St[i];
                St[w + 1] = St[i + 1];
                w += 2;
            }
        Sp = w;
    }

    public void Unwind(int h, int[] g)
    {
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
        else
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
    byte[] pre;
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
    public static int Compiled;
    readonly List<In> c = new();
    readonly Dictionary<int, int> gpc = new();
    readonly List<(In, object)> calls = new();
    RN root;
    readonly Dictionary<int, RGrp> grps = new();

    public Rx(string src, int fl)
    {
        Src = src;
        Fl = fl;
        var ps = new RxP(src, fl);
        root = ps.Parse();
        NG = ps.NG;
        Names = ps.Names;
        Init();
    }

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

    bool rec;

    void Init()
    {
        nr = 2 * (NG + 1);
        Find(root);
        E(Op.Save, 0);
        Gen(root);
        E(Op.Save, 1);
        E(Op.Match);
        if (calls.Count > 0)
        {
            rec = true;
            var need = new Queue<int>();
            int G(object id)
            {
                int n = Res(id)[^1];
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
        }
        Code = c.ToArray();
        simple =
            !rec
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
            );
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
                    if (b > 127)
                        for (int i = 0x80; i < 256; i++)
                            f[i] = true;
                }
                return true;
            case RCat c:
                foreach (var y in c.L)
                {
                    if (y is RAnc { K: 'K' } or RLook { K: not 4 })
                    {
                        if (y is RAnc)
                            return false;
                        continue;
                    }
                    if (y is RAnc)
                        continue;
                    if (First(y, f))
                        return true;
                    if (y is not RRep and not RGrp and not RAlt)
                        return false;
                    if (y.Min > 0)
                        return false;
                    if (bad(y))
                        return false;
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
            RRef or RCall or RCond or RAbs or RAnc { K: 'X' or 'K' } => true,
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

    static (int, int) CharLen(RN x)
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
                    var (q, w) = CharLen(y);
                    a += q;
                    b += w;
                }
                return (a, b);
            }
            case RAlt k:
            {
                var z = k.L.Select(CharLen).ToList();
                return (z.Min(v => v.Item1), z.Max(v => v.Item2));
            }
            case RGrp g:
                return CharLen(g.X);
            case RRep { Lo: var lo, Hi: var hi } r when hi == lo:
            {
                var (q, w) = CharLen(r.X);
                return (q * lo, w * lo);
            }
            case RAnc or RLook { K: not 4 }:
                return (0, 0);
            case RLook k:
                return CharLen(k.X);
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
                Gen(g.X);
                E(Op.GEnd, g.N, tr);
                break;
            }
            case RRep r:
                Rep(r);
                break;
            case RAnc { K: 'K' }:
                E(Op.Save, 0);
                break;
            case RAnc a:
                E(Op.Anc, a.K);
                break;
            case RLook k:
            {
                int rg = nr;
                nr += 2;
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
                        var (a, b) = CharLen(y);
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
                var i = E(Op.Ref, r.IC ? 1 : 0);
                i.Ns = Res(r.Id);
                break;
            }
            case RCall k:
                calls.Add((E(Op.Call), k.Id));
                break;
            case RCond k:
            {
                var i = E(Op.Cond);
                i.Ns = Res(k.Id);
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
                    is RAnc { K: '^' or '$' or 'b' or 'B' or 'K' or 'Z' or 'X' or 'G' }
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
            nr += 2;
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
                ee.B = top;
            if (ee != null)
                ee.C = 1;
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
                e = E(Op.EEnd, ek);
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

    public bool Search(byte[] s, int len, int start, int[] g)
    {
        var m = RxM.Rent();
        m.From = start;
        if (fn == null && ++hits >= Tier)
        {
            fn = RxIL.Compile(this);
            Interlocked.Increment(ref Compiled);
        }
        try
        {
            int p = start;
            for (; ; )
            {
                if (pre != null)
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
                if (anchA && p >= 0 || p >= len)
                    return false;
                p++;
                while (p < len && (s[p] & 0xC0) == 0x80)
                    p++;
            }
        }
        finally
        {
            m.Back();
        }
    }

    public bool MatchAt(byte[] s, int len, int p, int[] g)
    {
        var m = RxM.Rent();
        m.From = p;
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
            if (!simple)
                m.Steps = int.MaxValue;
            else if (m.Steps == int.MinValue)
                m.Steps = len * 4 + 2000;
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
        var memo = m.Memo;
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
                case Op.Star:
                    p = RxH.Star(m, s, p, len, i.S, i.A == 2 ? -1 : pc + 1);
                    pc++;
                    break;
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
                    m.Push(int.MinValue, m.Cur);
                    for (int k = 2 * (NG + 1); k < nr; k++)
                        if (g[k] != f.Sv[k - 2 * (NG + 1)])
                            m.SetR(g, k, f.Sv[k - 2 * (NG + 1)]);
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
                        m.Memo = memo;
                        return false;
                    }
                    int b = m.St[--m.Sp],
                        a = m.St[--m.Sp];
                    if (a < 0)
                    {
                        m.Undo(a, b, g);
                        continue;
                    }
                    if (simple && ++steps > len * 4 + 2000)
                    {
                        memo ??= new ulong[((long)code.Length * (len + 1) >> 6) + 1];
                        long k = (long)a * (len + 1) + b;
                        if ((memo[k >> 6] >> (int)(k & 63) & 1) != 0)
                            continue;
                        memo[k >> 6] |= 1UL << (int)(k & 63);
                    }
                    p = b;
                    pc = a;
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
                return RxH.Anc((char)i.A, s, ref p, len, m.From) ? pc + 1 : -1;
            case Op.Atom:
                m.SetR(g, i.A, m.Sp + 2);
                return pc + 1;
            case Op.Cut:
                m.Cut(g[i.A]);
                return pc + 1;
            case Op.Look:
                m.SetR(g, i.A + 1, p);
                m.SetR(g, i.A, m.Sp + 2);
                return pc + 1;
            case Op.LookEnd:
                m.Cut(g[i.A]);
                p = g[i.A + 1];
                return pc + 1;
            case Op.NegBeg:
                m.SetR(g, i.A, m.Sp + 2);
                m.Push(i.B, p);
                return pc + 1;
            case Op.NegEnd:
                m.Unwind(g[i.A], g);
                return -1;
            case Op.Back:
            {
                int q = p;
                for (int k = 0; k < i.A; k++)
                {
                    if (q == 0)
                        return -1;
                    q--;
                    while (q > 0 && (s[q] & 0xC0) == 0x80)
                        q--;
                }
                p = q;
                return pc + 1;
            }
            case Op.Ref:
            {
                for (int k = i.Ns.Length - 1; k >= 0; k--)
                {
                    int a = g[2 * i.Ns[k]],
                        b = g[2 * i.Ns[k] + 1];
                    if (a < 0 || b < 0)
                        continue;
                    var w = s.AsSpan(a, b - a);
                    if (i.A == 0)
                    {
                        if (s.AsSpan(p, len - p).StartsWith(w))
                        {
                            p += w.Length;
                            return pc + 1;
                        }
                    }
                    else
                    {
                        int x = a,
                            y = p;
                        bool e = true;
                        while (x < b)
                        {
                            if (y >= len)
                            {
                                e = false;
                                break;
                            }
                            int l1 = 1,
                                l2 = 1;
                            int c1 = RxH.Ch(s, x, len, ref l1),
                                c2 = RxH.Ch(s, y, len, ref l2);
                            if (c1 != c2 && !RxP.Folds(c1).Contains(c2))
                            {
                                e = false;
                                break;
                            }
                            x += l1;
                            y += l2;
                        }
                        if (e)
                        {
                            p = y;
                            return pc + 1;
                        }
                    }
                }
                return -1;
            }
            case Op.Cond:
                foreach (var n in i.Ns)
                    if (g[2 * n + 1] >= 0)
                        return pc + 1;
                return i.B;
            case Op.EStart:
                m.SetR(g, i.A, p);
                return pc + 1;
            case Op.EEnd:
                return g[i.A] == p && i.C == 0 ? i.B : pc + 1;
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
                        if (i.Sub.MatchAt(s, end, q, sg))
                            return true;
                    }
                    return false;
                }
                if (hit(p))
                    return -1;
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

    internal bool HasLazyCounter => Code.Any(i => i.O == Op.CLoop && i.Ns[0] == 1);
    internal bool Rec => rec;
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
        return 0x110000 + b;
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

    static bool W(byte[] s, int p, int len)
    {
        if (p < 0 || p >= len)
            return false;
        int l = 1;
        int c = Ch(s, p, len, ref l);
        return c < 128 ? CSet.Word.Has(c) : CSet.UWord.Has(c);
    }

    static int Prev(byte[] s, int p)
    {
        p--;
        while (p > 0 && (s[p] & 0xC0) == 0x80)
            p--;
        return p;
    }

    public static bool Anc(char k, byte[] s, ref int p, int len, int from)
    {
        switch (k)
        {
            case '^':
                return p == 0 || s[p - 1] == 10 && p < len;
            case '$':
                return p == len || s[p] == 10;
            case 'A':
                return p == 0;
            case 'z':
                return p == len;
            case 'Z':
                return p == len || p == len - 1 && s[p] == 10;
            case 'G':
                return p == from;
            case 'b':
                return W(s, Prev(s, p), len) != W(s, p, len);
            case 'B':
                return W(s, Prev(s, p), len) == W(s, p, len);
            case 'X':
            {
                if (p >= len)
                    return false;
                var str = Encoding.UTF8.GetString(s, p, Math.Min(len - p, 256));
                p += Encoding.UTF8.GetByteCount(StringInfo.GetNextTextElement(str));
                return true;
            }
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
                    case 'b':
                        b.Append("\\b");
                        return true;
                    case 'B':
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
                    g.Emit(OpCodes.Ldarg_2);
                    g.Emit(OpCodes.Ldloc, p);
                    g.Emit(OpCodes.Ldarg_3);
                    g.Emit(OpCodes.Ldarg_0);
                    g.Emit(OpCodes.Ldfld, CodeF);
                    I(k);
                    g.Emit(OpCodes.Ldelem_Ref);
                    g.Emit(OpCodes.Ldfld, typeof(In).GetField("S"));
                    I(i.A == 2 ? -1 : k + 1);
                    g.Emit(OpCodes.Call, typeof(RxH).GetMethod("Star"));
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
