using System.Globalization;
using System.Numerics;
using System.Text;

namespace Boule.Runtime;

/// <summary>Kernel#format and String#%.</summary>
static class Format
{
    static RubyError Bad(string m) => RT.Err(RT.CArgumentError, m);

    public static RString Run(RString fmt, Value[] args)
    {
        if (!fmt.Enc.AsciiCompatible)
            throw RT.Err(
                RT.EncErr("CompatibilityError"),
                $"ASCII incompatible encoding: {fmt.Enc.Name}"
            );
        var o = new RString(new byte[fmt.L + 16], 0) { Enc = fmt.Enc };
        var f = fmt.B.AsSpan(0, fmt.L).ToArray();
        int next = 0,
            i = 0;
        // 0 none yet, 1 sequential, 2 numbered, 3 named: they cannot be mixed
        int mode = 0;
        Value Next()
        {
            if (mode is 2 or 3)
                throw Bad(
                    mode == 2
                        ? $"unnumbered({next + 1}) mixed with numbered"
                        : $"unnumbered({next + 1}) mixed with named"
                );
            mode = 1;
            return next < args.Length ? args[next++] : throw Bad("too few arguments");
        }
        Value Numbered(int n)
        {
            if (mode is 1 or 3)
                throw Bad(
                    mode == 1
                        ? $"numbered({n}) after unnumbered({next})"
                        : $"numbered({n}) after named"
                );
            mode = 2;
            if (n < 1)
                throw Bad($"invalid index - {n}$");
            return n <= args.Length ? args[n - 1] : throw Bad("too few arguments");
        }
        Value Named(string name, char close)
        {
            var shown = (close == '>' ? "<" : "{") + name + close;
            if (mode is 1 or 2)
                throw Bad(
                    mode == 1
                        ? $"named{shown} after unnumbered({next})"
                        : $"named{shown} after numbered"
                );
            mode = 3;
            if (args.Length != 1)
                throw Bad("one hash required");
            var h = RT.TryHash(args[0]) ?? throw Bad("one hash required");
            var key = RSymbol.Get(name);
            if (h.Try(key, out var v))
                return v;
            v = RT.DefaultOf(h, key);
            if (!v.IsNil)
                return v;
            var e = RT.Err(RT.CKeyError, $"key{shown} not found");
            RT.IvPut(e.Exc, "@__key", key);
            RT.IvPut(e.Exc, "@__receiver", h);
            throw e;
        }
        while (i < f.Length)
        {
            int pc = Array.IndexOf(f, (byte)'%', i);
            if (pc < 0)
                pc = f.Length;
            o.Append(f.AsSpan(i, pc - i));
            i = pc + 1;
            if (pc == f.Length)
                break;
            if (i == f.Length)
                throw Bad("incomplete format specifier; use %% (double %) instead");
            var s = new Spec();
            Value? arg = null;
            bool done = false;
            while (!done)
            {
                if (i >= f.Length)
                    throw Bad("malformed format string");
                char c = (char)f[i++];
                switch (c)
                {
                    case ' ':
                        s.Flag();
                        s.Space = true;
                        break;
                    case '#':
                        s.Flag();
                        s.Alt = true;
                        break;
                    case '+':
                        s.Flag();
                        s.Plus = true;
                        break;
                    case '-':
                        s.Flag();
                        s.Left = true;
                        break;
                    case '0':
                        s.Flag();
                        s.Zero = true;
                        break;
                    case >= '1' and <= '9':
                        i--;
                        int n = Number("width");
                        if (f[i] == '$')
                        {
                            i++;
                            if (arg != null)
                                throw Bad($"value given twice - {n}$");
                            arg = Numbered(n);
                        }
                        else
                        {
                            s.Sized();
                            s.Width = n;
                        }
                        break;
                    case '*':
                        s.Sized();
                        s.Width = Star("width");
                        if (s.Width < 0)
                        {
                            s.Left = true;
                            s.Width = s.Width == int.MinValue ? throw Bad("width too big") : -s.Width;
                        }
                        break;
                    case '.':
                        if (s.HasPrec)
                            throw Bad("precision given twice");
                        s.HasPrec = true;
                        if (i < f.Length && f[i] == '*')
                        {
                            i++;
                            s.Prec = Math.Max(-1, Star("precision"));
                            break;
                        }
                        s.Prec = Number("precision");
                        break;
                    case '<':
                    case '{':
                        char close = c == '<' ? '>' : '}';
                        int e = Array.IndexOf(f, (byte)close, i);
                        if (e < 0)
                            throw Bad("malformed name - unmatched parenthesis");
                        var name = NameText.Name(f.AsSpan(i, e - i), fmt.Enc);
                        if (arg != null)
                            throw Bad($"named{(char)c}{name}{close} after <{name}>");
                        arg = Named(name, close);
                        i = e + 1;
                        if (c == '{')
                        {
                            Text(o, RT.StrOf(arg.Value), s);
                            done = true;
                        }
                        break;
                    case '%':
                        if (s.Any)
                            throw Bad("invalid format character - %");
                        o.Append("%"u8);
                        done = true;
                        break;
                    case 'c':
                    {
                        var v = arg ?? Next();
                        var str = RT.TryStr(v);
                        RString ch;
                        if (str != null)
                            ch = str.Sub(0, str.L == 0 ? 0 : str.CharLen(0));
                        else
                        {
                            long code = RT.ToInt(v);
                            if (code < 0)
                                throw Bad("invalid character");
                            ch = new RString(
                                o.Enc.Encode(code)
                                    ?? throw RT.Err(RT.CRangeError, $"{code} out of char range")
                            )
                            {
                                Enc = o.Enc,
                            };
                        }
                        s.Prec = -1;
                        Text(o, ch, s);
                        done = true;
                        break;
                    }
                    case 's':
                        Text(o, RT.StrOf(arg ?? Next()), s);
                        done = true;
                        break;
                    case 'p':
                        Text(o, NameText.Text(RT.Inspect(arg ?? Next())), s);
                        done = true;
                        break;
                    case 'd' or 'i' or 'u':
                        Int(o, Integer(arg ?? Next()), s, 10, c);
                        done = true;
                        break;
                    case 'x' or 'X':
                        Int(o, Integer(arg ?? Next()), s, 16, c);
                        done = true;
                        break;
                    case 'o':
                        Int(o, Integer(arg ?? Next()), s, 8, c);
                        done = true;
                        break;
                    case 'b' or 'B':
                        Int(o, Integer(arg ?? Next()), s, 2, c);
                        done = true;
                        break;
                    case 'f' or 'e' or 'E' or 'g' or 'G' or 'a' or 'A':
                        Float(o, arg ?? Next(), s, c);
                        done = true;
                        break;
                    default:
                        throw Bad("malformed format string" + (c is >= ' ' and <= '~' ? " - %" + c : ""));
                }
            }
        }
        if (mode is 0 or 1 && next < args.Length && !(args.Length == 1 && args[0].O is RHash))
        {
            const string tooMany = "too many arguments for format string";
            if (RT.Truthy(RT.GvGet("$DEBUG")))
                throw Bad(tooMany);
            if (RT.Verbose.O == RT.TrueO)
                RT.Warn(tooMany);
        }
        return o;

        int Number(string what)
        {
            long n = 0;
            for (; i < f.Length && f[i] is >= (byte)'0' and <= (byte)'9'; i++)
                if ((n = n * 10 + f[i] - '0') > int.MaxValue)
                    throw Bad(what + " too big");
            return i < f.Length ? (int)n : throw Bad("malformed format string - %*[0-9]");
        }

        int Star(string what)
        {
            int start = i,
                n = Number(what);
            if (f[i] == '$')
            {
                i++;
                return RT.ToInt(Numbered(n));
            }
            i = start;
            return RT.ToInt(Next());
        }
    }

    struct Spec
    {
        public Spec() { }

        public bool Space,
            Alt,
            Plus,
            Left,
            Zero;
        public bool HasPrec; // also a negative one, which does not count
        public int Width = -1,
            Prec = -1;

        public readonly bool Any => Space || Alt || Plus || Left || Zero || Width >= 0 || HasPrec;

        public readonly void Flag()
        {
            if (Width >= 0 || HasPrec)
                throw Bad($"flag after {(Width >= 0 ? "width" : "precision")}");
        }

        public readonly void Sized()
        {
            if (Width >= 0 || HasPrec)
                throw Bad(Width >= 0 ? "width given twice" : "width after precision");
        }
    }

    static void Text(RString o, RString t, Spec s)
    {
        if (s.Prec >= 0 && t.Chars() > s.Prec)
            t = t.Sub(0, t.ByteOff(s.Prec));
        int pad = s.Width - t.Chars();
        if (!s.Left)
            Spaces(o, pad);
        RT.StrAppend(o, t);
        if (s.Left)
            Spaces(o, pad);
    }

    static void Spaces(RString o, int n, char c = ' ')
    {
        if (n > 0)
            o.Append(Encoding.ASCII.GetBytes(new string(c, n)));
    }

    static BigInteger Integer(Value v)
    {
        if (v.IsFlo)
            return double.IsFinite(v.D)
                ? new BigInteger(Math.Floor(v.D))
                : throw RT.Err(RT.CFloatDomain, RT.FloS(v.D));
        return RT.BigOf(RT.KernelInteger(v));
    }

    static string Digits(BigInteger v, int radix)
    {
        if (radix == 10)
            return v.ToString(CultureInfo.InvariantCulture);
        if (v.IsZero)
            return "0";
        var b = new StringBuilder();
        int bits =
            radix == 16 ? 4
            : radix == 8 ? 3
            : 1;
        for (; !v.IsZero; v >>= bits)
            b.Insert(0, "0123456789abcdef"[(int)(v & (radix - 1))]);
        return b.ToString();
    }

    static void Int(RString o, BigInteger v, Spec s, int radix, char c)
    {
        string sign = "",
            prefix = "",
            body;
        char fill = '0';
        bool twos = false;
        if (radix != 10 && v.Sign < 0 && !s.Plus && !s.Space)
        {
            // two's complement with an infinite run of the top digit, shown as "..f"
            twos = true;
            int bits =
                radix == 16 ? 4
                : radix == 8 ? 3
                : 1;
            int n = (int)(v.GetBitLength() / bits) + 1;
            body = Digits((BigInteger.One << (n * bits)) + v, radix);
            fill =
                radix == 16 ? 'f'
                : radix == 8 ? '7'
                : '1';
            body = fill + body.TrimStart(fill);
        }
        else
        {
            sign =
                v.Sign < 0 ? "-"
                : s.Plus ? "+"
                : s.Space ? " "
                : "";
            body = Digits(BigInteger.Abs(v), radix);
        }
        if (s.Alt)
            prefix = c switch
            {
                'x' => "0x",
                'X' => "0X",
                'b' => "0b",
                'B' => "0B",
                'o' => twos ? "" : "0",
                _ => "",
            };
        if (v.IsZero && c != 'o')
            prefix = "";
        if (c == 'o' && s.Alt && (v.IsZero))
            prefix = "";
        // two dots stand for the endless run of leading digits and count towards the width
        string Dots(int want) =>
            ".." + (body.Length + 2 < want ? new string(fill, want - 2 - body.Length) : "") + body;
        if (s.Prec == 0 && v.IsZero)
            body =
                prefix == "0" ? ""
                : c == 'o' && s.Alt ? "0"
                : "";
        else if (s.Prec >= 0)
        {
            int want = s.Prec;
            if (c == 'o' && prefix == "0")
            {
                if (body.Length < want)
                    prefix = "";
            }
            body = twos ? Dots(want) : body.PadLeft(want, '0');
        }
        else if (s.Zero && !s.Left)
        {
            int want = s.Width - sign.Length - prefix.Length;
            body = twos ? Dots(want) : body.PadLeft(Math.Max(0, want), '0');
        }
        else if (twos)
            body = ".." + body;
        if (c == 'X')
            body = body.ToUpperInvariant();
        Padded(o, sign + prefix + body, s);
    }

    static void Padded(RString o, string t, Spec s)
    {
        if (!s.Left)
            Spaces(o, s.Width - t.Length);
        o.Append(Encoding.ASCII.GetBytes(t));
        if (s.Left)
            Spaces(o, s.Width - t.Length);
    }

    static void Float(RString o, Value v, Spec s, char c)
    {
        double d;
        if (c == 'f' && RT.IsInteger(v))
        {
            // exact, however large
            var big = RT.BigOf(v);
            var t = BigInteger.Abs(big).ToString(CultureInfo.InvariantCulture);
            int p = s.Prec < 0 ? 6 : s.Prec;
            Signed(
                o,
                big.Sign < 0,
                p > 0 ? t + "." + new string('0', p) : t + (s.Alt ? "." : ""),
                s,
                true
            );
            return;
        }
        d = RT.KernelFloat(v);
        bool neg = double.IsNegative(d) && !double.IsNaN(d);
        if (!double.IsFinite(d))
        {
            s.Prec = -1;
            Signed(o, neg, double.IsNaN(d) ? "NaN" : "Inf", s, false);
            return;
        }
        d = Math.Abs(d);
        string body = char.ToLowerInvariant(c) switch
        {
            'f' => Fixed(d, s.Prec < 0 ? 6 : s.Prec, s.Alt),
            'e' => Exp(d, s.Prec < 0 ? 6 : s.Prec, s.Alt),
            'g' => General(d, s.Prec < 0 ? 6 : Math.Max(1, s.Prec), s.Alt),
            _ => Hex(d, s.Prec, s.Alt),
        };
        if (char.IsUpper(c))
            body = body.ToUpperInvariant();
        Signed(o, neg, body, s, true, char.ToLowerInvariant(c) == 'a' ? body[..2] : "");
    }

    static void Signed(RString o, bool neg, string body, Spec s, bool zeros, string prefix = "")
    {
        var sign =
            neg ? "-"
            : s.Plus ? "+"
            : s.Space ? " "
            : "";
        if (zeros && s.Zero && !s.Left)
            body =
                prefix
                + body[prefix.Length..]
                    .PadLeft(Math.Max(0, s.Width - sign.Length - prefix.Length), '0');
        Padded(o, sign + body, s);
    }

    /// <summary>
    /// CRuby rounds the shortest decimal form, ties to even: "%.2f" % 2.675 is 2.68 although the double is just below.
    /// Returns the value scaled by 10^p, or null when the shortest form has no digits to drop.
    /// </summary>
    static BigInteger? Rounded(double d, int p)
    {
        // integers and other values that need no rounding
        if (d < 1e15 && d * 8 == Math.Floor(d * 8) && p >= 3 || d == Math.Floor(d) && d < 1e15)
            return null;
        var r = d.ToString("R", CultureInfo.InvariantCulture);
        int e = r.IndexOf('E'),
            exp = e < 0 ? 0 : int.Parse(r[(e + 1)..], CultureInfo.InvariantCulture);
        var m = e < 0 ? r : r[..e];
        int dot = m.IndexOf('.');
        if (dot >= 0)
        {
            exp -= m.Length - dot - 1;
            m = m.Remove(dot, 1);
        }
        int drop = -exp - p;
        if (drop <= 0)
            return null;
        var div = BigInteger.Pow(10, drop);
        var q = BigInteger.DivRem(
            BigInteger.Parse(m, CultureInfo.InvariantCulture),
            div,
            out var rest
        );
        int c = (rest * 2).CompareTo(div);
        return c > 0 || c == 0 && !q.IsEven ? q + 1 : q;
    }

    static string Fixed(double d, int p, bool alt)
    {
        string t;
        if (Rounded(d, p) is { } n)
        {
            t = n.ToString(CultureInfo.InvariantCulture).PadLeft(p + 1, '0');
            if (p > 0)
                t = t.Insert(t.Length - p, ".");
        }
        else
            t = d.ToString("F" + p, CultureInfo.InvariantCulture);
        return t + (alt && p == 0 ? "." : "");
    }

    static string Exp(double d, int p, bool alt)
    {
        string t = null;
        if (d != 0)
        {
            int x = (int)Math.Floor(Math.Log10(d));
            if (d.ToString("E16", CultureInfo.InvariantCulture) is var es)
                x = int.Parse(es[(es.IndexOf('E') + 1)..], CultureInfo.InvariantCulture);
            if (Rounded(d, p - x) is { } n)
            {
                var g = n.ToString(CultureInfo.InvariantCulture);
                if (g.Length > p + 1)
                {
                    x++;
                    g = g[..(p + 1)];
                }
                t =
                    g[..1]
                    + (p > 0 ? "." + g[1..] : "")
                    + "e"
                    + (x < 0 ? "-" : "+")
                    + Math.Abs(x).ToString("00");
            }
        }
        if (t != null)
            return alt && p == 0 ? t.Insert(1, ".") : t;
        t = d.ToString(
            (p == 0 ? "0" : "0." + new string('0', p)) + "e+00",
            CultureInfo.InvariantCulture
        );
        if (p > 14)
        {
            t = d.ToString("E" + p, CultureInfo.InvariantCulture).ToLowerInvariant();
            int e = t.IndexOf('e');
            t = t[..(e + 2)] + int.Parse(t[(e + 2)..]).ToString("00");
        }
        return alt && p == 0 ? t.Insert(1, ".") : t;
    }

    static string General(double d, int p, bool alt)
    {
        if (d == 0)
            return alt ? "0." + new string('0', p - 1) : "0";
        var e = Exp(d, p - 1, false);
        int x = int.Parse(e[(e.IndexOf('e') + 1)..], CultureInfo.InvariantCulture);
        string t;
        if (x < -4 || x >= p)
        {
            int at = e.IndexOf('e');
            var m = e[..at];
            if (!alt && m.Contains('.'))
                m = m.TrimEnd('0').TrimEnd('.');
            else if (alt && !m.Contains('.'))
                m += ".";
            t = m + e[at..];
        }
        else
        {
            t = Fixed(d, p - 1 - x, alt);
            if (!alt && t.Contains('.'))
                t = t.TrimEnd('0').TrimEnd('.');
        }
        return t;
    }

    static string Hex(double d, int p, bool alt)
    {
        if (d == 0)
            return "0x0"
                + (
                    p > 0 ? "." + new string('0', p)
                    : alt ? "."
                    : ""
                )
                + "p+0";
        long bits = BitConverter.DoubleToInt64Bits(d);
        int exp = (int)(bits >> 52 & 0x7FF);
        long m = bits & 0xFFFFFFFFFFFFF;
        if (exp == 0)
        {
            exp = 1;
            while ((m & 0x10000000000000) == 0)
            {
                m <<= 1;
                exp--;
            }
            m &= 0xFFFFFFFFFFFFF;
        }
        long lead = 1;
        exp -= 1023;
        string h;
        if (p is >= 0 and < 13)
        {
            int drop = (13 - p) * 4;
            long all = lead << 52 | m,
                half = 1L << (drop - 1),
                rest = all & ((1L << drop) - 1);
            all >>= drop;
            if (rest > half || rest == half && (all & 1) == 1)
                all++;
            lead = all >> (p * 4);
            h = p == 0 ? "" : (all & ((1L << (p * 4)) - 1)).ToString("x" + p);
        }
        else
        {
            h = m.ToString("x13");
            h = p < 0 ? h.TrimEnd('0') : h.PadRight(p, '0');
        }
        return $"0x{lead}{(h != "" || alt ? "." : "")}{h}p{(exp < 0 ? "-" : "+")}{Math.Abs(exp)}";
    }
}

public static partial class RT
{
    public static BigInteger BigOf(Value v) => BI(v);

    public static bool IsInteger(Value v) => IsI(v);

    public static RHash TryHash(Value v) =>
        v.O as RHash ?? TryConvert<RHash>(v, "to_hash", "Hash")?.O as RHash;

    /// <summary>ToStr, or null if this is no String.</summary>
    public static RString TryStr(Value v) => TryStrItself(v)?.Settled;

    static RString TryStrItself(Value v) =>
        v.O as RString ?? TryConvert<RString>(v, "to_str", "String")?.O as RString;

    /// <summary>to_s, falling back to the default form when it does not return a String. Only for reading, like ToStr.</summary>
    public static RString StrOf(Value v) => (RString)OrThrow(TextOf(v)).O;

    /// <summary>The same as a Raw method returns it: always a String, or the error of a to_s.</summary>
    static Value TextOf(Value v)
    {
        if (v.O is RString s)
            return s.Settled;
        if (v.O is RSymbol y && !ownToS)
            return SymStr(y);
        if (v.O is RObject || ownToS)
        {
            var r = AskRaw(v, "to_s", Resolve(v, "to_s", true, false));
            return Failed(r) ? r : (r.O as RString)?.Settled ?? NameText.Text(AnyS(v));
        }
        var t = NameText.Text(ToS(v));
        if (t.Ascii)
            t.Enc = REnc.Ascii;
        return t;
    }

    /// <summary>Kernel#Integer without options.</summary>
    public static Value KernelInteger(Value v)
    {
        if (IsI(v))
            return v;
        if (v.IsFlo)
            return ToInteger(v);
        if (v.IsNil)
            throw Err(CTypeError, "can't convert nil into Integer");
        if (v.O is RString)
        {
            var s = ToStr(v);
            return ParseInteger(s, 0, true)
                ?? throw Err(CArgumentError, $"invalid value for Integer(): {InspectStr(s)}");
        }
        try
        {
            if (CallIfAnswers(v, "to_int") is { } whole && IsI(whole))
                return whole;
        }
        catch (RubyError) { } // CRuby tries the others then
        if (TryStr(v) is { } t)
            return KernelInteger(t);
        var r = CallIfAnswers(v, "to_i") ?? throw Err(CTypeError, $"can't convert {Named(v)} into Integer");
        return IsI(r) ? r : throw Err(CTypeError, $"can't convert {Named(v)} to Integer ({Named(v)}#to_i gives {ClassOf(r).Real().Label})");
    }

    /// <summary>Kernel#Float without options.</summary>
    public static double KernelFloat(Value v)
    {
        if (v.O == null || v.IsFlo || v.O is RBig)
            return DD(v);
        if (v.IsNil)
            throw Err(CTypeError, "can't convert nil into Float");
        if (v.O is RString)
        {
            var s = ToStr(v);
            return ParseFloat(s, true)?.D
                ?? throw Err(CArgumentError, $"invalid value for Float(): {InspectStr(s)}");
        }
        if (v.O is RObject && CallIfAnswers(v, "to_f") is { } r)
            return r.IsFlo
                ? r.D
                : throw Err(
                    CTypeError,
                    $"can't convert {Named(v)} to Float ({Named(v)}#to_f gives {ClassOf(r).Real().Label})"
                );
        throw Err(CTypeError, $"can't convert {Named(v)} into Float");
    }
}
