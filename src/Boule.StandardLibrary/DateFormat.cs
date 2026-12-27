using System.Numerics;
using System.Text;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>Date#strftime. It follows date_strftime.c, which differs from Time#strftime in some details.</summary>
static class DateFormat
{
    internal static readonly string[] Days = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"],
        Months =
        [
            "January",
            "February",
            "March",
            "April",
            "May",
            "June",
            "July",
            "August",
            "September",
            "October",
            "November",
            "December",
        ];

    public static byte[] Format(DateObj d, ReadOnlySpan<byte> format)
    {
        // CRuby doubles the size of its buffer until it is 1024 times as long as the format
        long limit = 1024;
        while (limit < 1024L * format.Length)
            limit *= 2;
        var o = new List<byte>();
        if (!Write(o, d, format, limit) || o.Count >= limit)
            throw SystemError(34, "- " + Encoding.Latin1.GetString(format)); // ERANGE
        return [.. o];
    }

    /// <summary>Writes the date and returns whether all widths are below the limit.</summary>
    static bool Write(List<byte> o, DateObj d, ReadOnlySpan<byte> format, long limit)
    {
        for (int p = 0; p < format.Length; p++)
        {
            if (format[p] != '%')
            {
                o.Add(format[p]);
                continue;
            }
            int start = p,
                colons = 0;
            long width = -1;
            char padding = '\0';
            bool left = false,
                upper = false,
                lower = false,
                swap = false,
                modified = false; // by E, O or colons, after which no flag may follow
            char kind;
            while (true)
            {
                kind = ++p < format.Length ? (char)format[p] : '\0';
                char next = p + 1 < format.Length ? (char)format[p + 1] : '\0';
                if (kind is '_' or '-' or '^' or '#' or '0' && (width > 0 || modified))
                    kind = '?';
                if (kind == '_')
                    padding = ' ';
                else if (kind == '-')
                    left = true;
                else if (kind == '^')
                    upper = true;
                else if (kind == '#')
                    swap = true;
                else if (kind is >= '0' and <= '9')
                {
                    if (kind == '0')
                        padding = '0';
                    for (width = 0; p < format.Length && format[p] is >= (byte)'0' and <= (byte)'9'; p++)
                        width = width * 10 + format[p] - '0';
                    p--;
                    if (width > limit)
                        return false;
                }
                else if (kind == 'E' && "cCxXyY".Contains(next) || kind == 'O' && "deHkIlmMSuUVwWy".Contains(next))
                    modified = true;
                else if (kind == ':')
                {
                    int count = 1;
                    while (p + count < format.Length && format[p + count] == ':')
                        count++;
                    if (p + count == format.Length || format[p + count] != 'z')
                        break;
                    modified = true;
                    colons = count;
                    p += count - 1;
                }
                else
                    break;
            }
            if (kind == '\0')
                p--;

            void Number(BigInteger n, char usual, int digits)
            {
                if (left)
                    digits = 1;
                else if (width > 0)
                    digits = (int)width;
                bool zeros = (padding == '\0' ? usual : padding) == '0';
                string s = BigInteger.Abs(n).ToString();
                Add(
                    n.Sign >= 0 ? s.PadLeft(digits, zeros ? '0' : ' ')
                    : zeros ? "-" + s.PadLeft(digits - 1, '0')
                    : ("-" + s).PadLeft(digits)
                );
            }
            void Add(string s)
            {
                foreach (char x in s)
                    o.Add((byte)x);
            }
            void Fill(int length)
            {
                for (long i = length; !left && i < width; i++)
                    o.Add((byte)(padding == '\0' ? ' ' : padding));
            }
            void Word(string s)
            {
                Fill(s.Length);
                Add(upper ? s.ToUpperInvariant() : lower ? s.ToLowerInvariant() : s);
            }
            bool Several(ReadOnlySpan<byte> parts)
            {
                var inner = new List<byte>();
                if (!Write(inner, d, parts, limit))
                    return false;
                Fill(inner.Count);
                foreach (byte x in inner)
                    o.Add(upper && x is >= (byte)'a' and <= (byte)'z' ? (byte)(x - 32) : x);
                return true;
            }

            int hour = d.Hour,
                hour12 = (hour + 11) % 12 + 1;
            bool fits = true;
            switch (kind)
            {
                case 'A' or 'a':
                    upper |= swap;
                    Word(kind == 'A' ? Days[d.WeekDay] : Days[d.WeekDay][..3]);
                    break;
                case 'B' or 'b' or 'h':
                    upper |= swap;
                    Word(kind == 'B' ? Months[d.Civil.Month - 1] : Months[d.Civil.Month - 1][..3]);
                    break;
                case 'C':
                    Number(Calendar.Div(d.Civil.Year, 100), '0', 2);
                    break;
                case 'c':
                    fits = Several("%a %b %e %H:%M:%S %Y"u8);
                    break;
                case 'D' or 'x':
                    fits = Several("%m/%d/%y"u8);
                    break;
                case 'd':
                    Number(d.Civil.Day, '0', 2);
                    break;
                case 'e':
                    Number(d.Civil.Day, ' ', 2);
                    break;
                case 'F':
                    fits = Several("%Y-%m-%d"u8);
                    break;
                case 'G' or 'Y':
                    long year = kind == 'G' ? d.Commercial.Year : d.Civil.Year;
                    Number(year, '0', year >= 0 ? 4 : 5);
                    break;
                case 'g' or 'y':
                    Number(Calendar.Mod(kind == 'g' ? d.Commercial.Year : d.Civil.Year, 100), '0', 2);
                    break;
                case 'H':
                    Number(hour, '0', 2);
                    break;
                case 'I':
                    Number(hour12, '0', 2);
                    break;
                case 'j':
                    Number(d.YearDay, '0', 3);
                    break;
                case 'k':
                    Number(hour, ' ', 2);
                    break;
                case 'L' or 'N':
                    Add(d.Fraction(width > 0 ? (int)width : kind == 'L' ? 3 : 9));
                    break;
                case 'l':
                    Number(hour12, ' ', 2);
                    break;
                case 'M':
                    Number(d.Minute, '0', 2);
                    break;
                case 'm':
                    Number(d.Civil.Month, '0', 2);
                    break;
                case 'n' or 't' or '%':
                    Word(kind == 'n' ? "\n" : kind == 't' ? "\t" : "%");
                    break;
                case 'P' or 'p':
                    lower = kind == 'p' ? swap : !swap && !upper;
                    upper &= !lower;
                    Word(hour < 12 ? "AM" : "PM");
                    break;
                case 'Q':
                    Number(d.Milliseconds, '0', 1);
                    break;
                case 'R':
                    fits = Several("%H:%M"u8);
                    break;
                case 'r':
                    fits = Several("%I:%M:%S %p"u8);
                    break;
                case 'S':
                    Number(d.Second, '0', 2);
                    break;
                case 's':
                    Number(d.SinceEpoch, '0', 1);
                    break;
                case 'T' or 'X':
                    fits = Several("%H:%M:%S"u8);
                    break;
                case 'U' or 'W':
                    Number(d.Week(kind == 'U' ? 0 : 1), '0', 2);
                    break;
                case 'u':
                    Number(d.Commercial.Day, '0', 1);
                    break;
                case 'V':
                    Number(d.Commercial.Week, '0', 2);
                    break;
                case 'v':
                    fits = Several("%e-%^b-%Y"u8);
                    break;
                case 'w':
                    Number(d.WeekDay, '0', 1);
                    break;
                case 'Z':
                    Word(d.Zone);
                    break;
                case 'z' when colons <= 3:
                    Offset();
                    break;
                case '+':
                    fits = Several("%a %b %e %H:%M:%S %Z %Y"u8);
                    break;
                default: // as it is
                    foreach (byte x in format[start..(p + 1)])
                        o.Add(x);
                    break;
            }
            if (!fits)
                return false;

            void Offset()
            {
                int seconds = Math.Abs(d.Offset),
                    hours = seconds / 3600,
                    parts = colons switch
                    {
                        0 or 1 => 2,
                        2 => 3,
                        _ => seconds % 3600 == 0 ? 1 : seconds % 60 == 0 ? 2 : 3,
                    };
                string rest = "";
                if (parts > 1)
                    rest += $"{(colons > 0 ? ":" : "")}{seconds / 60 % 60:D2}";
                if (parts > 2)
                    rest += $":{seconds % 60:D2}";
                int digits = Math.Max((int)width - rest.Length - 1, left && hours < 10 ? 1 : 2);
                string shown = hours.ToString(),
                    sign = d.Offset < 0 ? "-" : "+";
                Add(padding == ' ' ? (sign + shown).PadLeft(digits + 1) : sign + shown.PadLeft(digits, '0'));
                Add(rest);
            }
        }
        return true;
    }
}
