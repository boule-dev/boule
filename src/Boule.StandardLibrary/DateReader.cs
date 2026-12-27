using System.Numerics;
using System.Text;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>Date._strptime. It follows date_strptime.c.</summary>
sealed class DateReader
{
    readonly RString text;
    readonly RHash found = new();
    int at;
    Value century = Nil;
    int? afternoon; // 12 for PM, 0 for AM

    DateReader(RString s) => text = s;

    /// <summary>The parts of the date as a Hash, or nil if the text is not in the format.</summary>
    public static Value Read(RString text, RString format)
    {
        foreach (var (s, name) in new[] { (text, "string"), (format, "format") })
            if (!s.Enc.AsciiCompatible)
                throw Err(CArgumentError, name + " should have ASCII compatible encoding");
        var r = new DateReader(text);
        if (!r.Read(format.Sp))
            return Nil;
        if (r.at < text.L)
            r.Set("leftover", new(text.Sub(r.at, text.L)));
        if (!r.century.IsNil)
            foreach (string name in new[] { "cwyear", "year" })
                if (r.Get(name) is { IsNil: false } year)
                    r.Set(name, Big(BI(year) + BI(r.century) * 100));
        if (r.afternoon is { } later && r.Get("hour") is { IsNil: false } hour)
            r.Set("hour", hour.N % 12 + later);
        return r.found;
    }

    void Set(string name, Value v) => found.Set(RSymbol.Get(name), v);

    Value Get(string name) => found.Try(RSymbol.Get(name), out var v) ? v : Nil;

    char Now => at < text.L ? (char)text.B[at] : '\0';

    static bool IsSpace(byte b) => b is (byte)' ' or >= 9 and <= 13;

    static bool IsDigit(int b) => b is >= '0' and <= '9';

    /// <summary>Whether the format goes on with digits, so that a number before it must not take them.</summary>
    static bool DigitsFollow(ReadOnlySpan<byte> format)
    {
        if (format.IsEmpty)
            return false;
        if (format[0] != '%')
            return IsDigit(format[0]);
        format = format[1..];
        if (format is [(byte)'E' or (byte)'O', ..])
            format = format[1..];
        return !format.IsEmpty && (IsDigit(format[0]) || "CDdeFGgHIjkLlMmNQRrSsTUuVvWwXxYy".Contains((char)format[0]));
    }

    bool Digits(int most, out BigInteger n)
    {
        int start = at;
        while (at < text.L && at - start < most && IsDigit(text.B[at]))
            at++;
        n = at > start ? BigInteger.Parse(Encoding.ASCII.GetString(text.B, start, at - start)) : 0;
        return at > start;
    }

    bool Number(string name, int digits, int from, int to, bool mayHaveSpace = false)
    {
        if (mayHaveSpace && Now == ' ')
        {
            at++;
            digits--;
        }
        if (!Digits(digits, out var n) || n < from || n > to)
            return false;
        Set(name, Big(n));
        return true;
    }

    bool Name(string[] names, string part, int first)
    {
        for (int i = 0; i < names.Length; i++)
            foreach (string name in new[] { names[i], names[i][..3] })
                if (text.L - at >= name.Length && Ascii.EqualsIgnoreCase(text.Sp.Slice(at, name.Length), name))
                {
                    at += name.Length;
                    Set(part, i + first);
                    return true;
                }
        return false;
    }

    bool Sign(bool plus = true)
    {
        if (Now != '-' && !(plus && Now == '+'))
            return false;
        return text.B[at++] == '-';
    }

    bool Read(ReadOnlySpan<byte> format)
    {
        for (int p = 0; p < format.Length; p++)
        {
            if (IsSpace(format[p]))
            {
                while (at < text.L && IsSpace(text.B[at]))
                    at++;
                continue;
            }
            if (at >= text.L)
                return false;
            if (format[p] != '%')
            {
                if (text.B[at++] != format[p])
                    return false;
                continue;
            }
            char kind = p + 1 < format.Length ? (char)format[p + 1] : '\0',
                next = p + 2 < format.Length ? (char)format[p + 2] : '\0';
            if (kind is 'E' or 'O')
            {
                if (!(kind == 'E' ? "cCxXyY" : "deHImMSuUVwWy").Contains(next) || next == '\0')
                {
                    if (Now != '%')
                        return false;
                    at++;
                    continue; // the letter stands for itself
                }
                p++;
                kind = next;
            }
            else if (kind == ':')
            {
                int colons = 1;
                while (colons < 3 && p + 1 + colons < format.Length && format[p + 1 + colons] == ':')
                    colons++;
                if (p + 1 + colons >= format.Length || format[p + 1 + colons] != 'z')
                    return false;
                p += colons;
                kind = 'z';
            }
            p++;
            if (!Part(kind, p < format.Length ? format[(p + 1)..] : default))
                return false;
        }
        return true;
    }

    bool Part(char kind, ReadOnlySpan<byte> rest)
    {
        BigInteger n;
        bool negative;
        switch (kind)
        {
            case 'A' or 'a':
                return Name(DateFormat.Days, "wday", 0);
            case 'B' or 'b' or 'h':
                return Name(DateFormat.Months, "mon", 1);
            case 'C':
                if (!Digits(DigitsFollow(rest) ? 2 : int.MaxValue, out n))
                    return false;
                century = Big(n);
                return true;
            case 'c':
                return Read("%a %b %e %H:%M:%S %Y"u8);
            case 'D' or 'x':
                return Read("%m/%d/%y"u8);
            case 'd' or 'e':
                return Number("mday", 2, 1, 31, mayHaveSpace: true);
            case 'F':
                return Read("%Y-%m-%d"u8);
            case 'G':
                if (!Digits(DigitsFollow(rest) ? 4 : int.MaxValue, out n))
                    return false;
                Set("cwyear", Big(n));
                return true;
            case 'g' or 'y':
                string year = kind == 'g' ? "cwyear" : "year";
                if (!Number(year, 2, 0, 99))
                    return false;
                if (century.IsNil)
                    century = Get(year).N >= 69 ? 19 : 20;
                return true;
            case 'H' or 'k':
                return Number("hour", 2, 0, 24, mayHaveSpace: true);
            case 'I' or 'l':
                return Number("hour", 2, 1, 12, mayHaveSpace: true);
            case 'j':
                return Number("yday", 3, 1, 366);
            case 'L' or 'N':
                negative = Sign();
                int start = at;
                if (!Digits(DigitsFollow(rest) ? kind == 'L' ? 3 : 9 : int.MaxValue, out n))
                    return false;
                Set("sec_fraction", Fraction(negative ? -n : n, BigInteger.Pow(10, at - start)));
                return true;
            case 'M':
                return Number("min", 2, 0, 59);
            case 'm':
                return Number("mon", 2, 1, 12);
            case 'n' or 't':
                return Read(" "u8);
            case 'P' or 'p':
                return HalfOfDay();
            case 'Q':
                negative = Sign(plus: false);
                if (!Digits(int.MaxValue, out n))
                    return false;
                Set("seconds", Fraction(negative ? -n : n, 1000));
                return true;
            case 'R':
                return Read("%H:%M"u8);
            case 'r':
                return Read("%I:%M:%S %p"u8);
            case 'S':
                return Number("sec", 2, 0, 60);
            case 's':
                negative = Sign(plus: false);
                if (!Digits(int.MaxValue, out n))
                    return false;
                Set("seconds", Big(negative ? -n : n));
                return true;
            case 'T' or 'X':
                return Read("%H:%M:%S"u8);
            case 'U':
                return Number("wnum0", 2, 0, 53);
            case 'W':
                return Number("wnum1", 2, 0, 53);
            case 'u':
                return Number("cwday", 1, 1, 7);
            case 'V':
                return Number("cweek", 2, 1, 53);
            case 'v':
                return Read("%e-%b-%Y"u8);
            case 'w':
                return Number("wday", 1, 0, 6);
            case 'Y':
                negative = Sign();
                if (!Digits(DigitsFollow(rest) ? 4 : int.MaxValue, out n))
                    return false;
                Set("year", Big(negative ? -n : n));
                return true;
            case 'Z' or 'z':
                return Zone();
            case '+':
                return Read("%a %b %e %H:%M:%S %Z %Y"u8);
            default: // it stands for itself
                if (Now != '%')
                    return false;
                at++;
                if (kind == '%' || kind == '\0')
                    return true;
                if (Now != kind)
                    return false;
                at++;
                return true;
        }
    }

    static Value Fraction(BigInteger n, BigInteger d) => RatLit(Big(n), Big(d));

    /// <summary>AM, PM, a.m. or p.m.</summary>
    bool HalfOfDay()
    {
        char Lower(int i) => at + i < text.L ? char.ToLowerInvariant((char)text.B[at + i]) : '\0';
        if (Lower(0) is not ('a' or 'p') || !(Lower(1) == 'm' || Lower(1) == '.' && Lower(2) == 'm' && Lower(3) == '.'))
            return false;
        afternoon = Lower(0) == 'p' ? 12 : 0;
        at += Lower(1) == '.' ? 4 : 2;
        return true;
    }

    bool Zone()
    {
        var rest = new RString(text.Sp[at..].ToArray()) { Enc = REnc.Ascii };
        if (Send(Send(CObject.K["Boule"], "const_get", RSymbol.Get("DateParser")), "leading_zone", rest).O is not RArray { Now: [var zone, var offset] })
            return false;
        int length = ((RString)zone.O).L;
        Set("zone", new(text.Sub(at, at + length)));
        Set("offset", offset);
        at += length;
        return true;
    }
}
