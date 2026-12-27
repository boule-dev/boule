using System.Text;

namespace Boule.Runtime;

public static partial class RT
{
    static readonly string[] DayNames =
        ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    /// <summary>Time#strftime.</summary>
    static byte[] Strftime(TimeObj t, ReadOnlySpan<byte> format)
    {
        var o = new List<byte>(format.Length * 3);
        Strftime(o, t, format, format.Length);
        return [.. o];
    }

    static void Strftime(List<byte> o, TimeObj t, ReadOnlySpan<byte> format, int whole)
    {
        var now = t.Shown;
        for (int p = 0; p < format.Length; p++)
        {
            if (format[p] != '%')
            {
                o.Add(format[p]);
                continue;
            }

            // %[flags][width][E or O]conversion
            int start = p,
                colons = 0;
            long width = 0;
            char pad = '\0'; // 0, space, or that of the conversion
            bool noPadding = false,
                upper = false,
                swap = false;
            char kind = '\0'; // stays if this is no conversion
            while (++p < format.Length)
            {
                char x = (char)format[p];
                if (width > 0 && x is ('-' or '^' or '#' or '_'))
                    break; // flags come first
                if (x == '-')
                    (noPadding, pad) = (true, '\0');
                else if (x == '^')
                    upper = true;
                else if (x == '#')
                    swap = true;
                else if (x == '_')
                    pad = ' ';
                else if (char.IsAsciiDigit(x))
                {
                    if (x == '0')
                        pad = '0';
                    int digit = p;
                    for (width = 0; p < format.Length && char.IsAsciiDigit((char)format[p]); p++)
                        width = Math.Min(width * 10 + format[p] - '0', int.MaxValue + 1L);
                    p--;
                    if (width > int.MaxValue)
                    {
                        (width, p) = (0, digit);
                        break;
                    }
                }
                else if (x == ':')
                {
                    int n = format[p..].IndexOfAnyExcept((byte)':');
                    if (n < 0)
                        n = format.Length - p >= 4 ? 4 : 0;
                    if (n < 1 || n < 4 && format[p + n] != 'z')
                        break;
                    colons = Math.Min(n, 4); // with four, CRuby takes any conversion
                    p += colons - 1;
                }
                else if (x is 'E' or 'O')
                {
                    if (p + 1 < format.Length && (x == 'E' ? "cCxXyY" : "deHkIlmMSuUVwWy").Contains((char)format[p + 1]))
                        continue;
                    break;
                }
                else
                {
                    kind = x == 'z' && colons > 3 ? '\0' : x;
                    break;
                }
            }
            if (p == format.Length)
                throw Err(CArgumentError, $"invalid format: {Encoding.Latin1.GetString(format)}");
            if (width > 1024L * 1024 * whole)
                throw SystemError(34, "- " + Encoding.Latin1.GetString(format)); // ERANGE

            void Number(Int128 n, char usual, int digits)
            {
                if (noPadding)
                    digits = 1;
                else if (width > 0)
                    digits = (int)width;
                bool zeros = (pad == '\0' ? usual : pad) == '0';
                var s = Int128.Abs(n).ToString();
                Ascii(
                    n >= 0 ? s.PadLeft(digits, zeros ? '0' : ' ')
                    : zeros ? "-" + s.PadLeft(digits - 1, '0')
                    : ("-" + s).PadLeft(digits)
                );
            }
            void Ascii(string s)
            {
                foreach (char x in s)
                    o.Add((byte)x);
            }
            void Fill(int length)
            {
                for (long i = length; i < width; i++)
                    o.Add((byte)(pad == '\0' ? ' ' : pad));
            }
            void Word(string s, bool lower = false)
            {
                if (!noPadding)
                    Fill(s.Length);
                Ascii(lower ? s.ToLowerInvariant() : upper ? s.ToUpperInvariant() : s);
            }
            void Several(string parts)
            {
                var inner = new List<byte>();
                Strftime(inner, t, Encoding.ASCII.GetBytes(parts), whole);
                Fill(inner.Count);
                foreach (byte x in inner)
                    o.Add(upper && x is >= (byte)'a' and <= (byte)'z' ? (byte)(x - 32) : x);
            }

            int hour12 = (now.Hour + 11) % 12 + 1;
            if (swap && kind is ('A' or 'a' or 'B' or 'b' or 'h'))
                upper = true;
            switch (kind)
            {
                case 'A':
                    Word(DayNames[now.WeekDay]);
                    break;
                case 'a':
                    Word(DayNames[now.WeekDay][..3]);
                    break;
                case 'B':
                    Word(MonthNames[now.Month - 1]);
                    break;
                case 'b' or 'h':
                    Word(MonthNames[now.Month - 1][..3]);
                    break;
                case 'C':
                    Number(FloorDiv(now.Year, 100), '0', 2);
                    break;
                case 'c':
                    Several("%a %b %e %H:%M:%S %Y");
                    break;
                case 'D' or 'x':
                    Several("%m/%d/%y");
                    break;
                case 'd':
                    Number(now.Day, '0', 2);
                    break;
                case 'e':
                    Number(now.Day, ' ', 2);
                    break;
                case 'F':
                    Several("%Y-%m-%d");
                    break;
                case 'G':
                    long isoYear = IsoWeek(now).Year;
                    Number(isoYear, '0', isoYear >= 0 ? 4 : 5);
                    break;
                case 'g':
                    Number(Mod(IsoWeek(now).Year, 100), '0', 2);
                    break;
                case 'H':
                    Number(now.Hour, '0', 2);
                    break;
                case 'I':
                    Number(hour12, '0', 2);
                    break;
                case 'j':
                    Number(now.YearDay, '0', 3);
                    break;
                case 'k':
                    Number(now.Hour, ' ', 2);
                    break;
                case 'L' or 'N':
                    Ascii(t.At.Digits(width > 0 ? (int)width : kind == 'L' ? 3 : 9));
                    break;
                case 'l':
                    Number(hour12, ' ', 2);
                    break;
                case 'M':
                    Number(now.Minute, '0', 2);
                    break;
                case 'm':
                    Number(now.Month, '0', 2);
                    break;
                case 'n' or 't' or '%':
                    Word(kind == 'n' ? "\n" : kind == 't' ? "\t" : "%");
                    break;
                case 'P' or 'p':
                    Word(now.Hour < 12 ? "AM" : "PM", kind == 'P' ? !upper && !swap : swap);
                    break;
                case 'R':
                    Several("%H:%M");
                    break;
                case 'r':
                    Several("%I:%M:%S %p");
                    break;
                case 'S':
                    Number(now.Second, '0', 2);
                    break;
                case 's':
                    Number(t.At.Seconds, '0', 1);
                    break;
                case 'T' or 'X':
                    Several("%H:%M:%S");
                    break;
                case 'U':
                    Number((now.YearDay + 6 - now.WeekDay) / 7, '0', 2);
                    break;
                case 'u':
                    Number((now.WeekDay + 6) % 7 + 1, '0', 1);
                    break;
                case 'V':
                    Number(IsoWeek(now).Week, '0', 2);
                    break;
                case 'v':
                    Several("%e-%^b-%4Y");
                    break;
                case 'W':
                    Number((now.YearDay + 6 - (now.WeekDay + 6) % 7) / 7, '0', 2);
                    break;
                case 'w':
                    Number(now.WeekDay, '0', 1);
                    break;
                case 'Y':
                    Number(now.Year, '0', now.Year >= 0 ? 4 : 5);
                    break;
                case 'y':
                    Number(Mod(now.Year, 100), '0', 2);
                    break;
                case 'Z':
                    if (ZoneAbbreviation(t) is { L: > 0 } zone)
                        Word(zone.ToString(), swap);
                    break;
                case 'z':
                    Offset();
                    break;
                default: // as it is
                    foreach (byte x in format[start..(p + 1)])
                        o.Add(x);
                    break;
            }

            void Offset()
            {
                bool utc = t.Mode == TimeObj.Modes.Utc;
                long seconds = (long)t.Offset.Round(0, MidpointRounding.AwayFromZero).Seconds; // below a day
                char sign = seconds < 0 || utc && noPadding ? '-' : '+';
                seconds = Math.Abs(seconds);
                int hours = (int)(seconds / 3600),
                    parts = colons switch
                    {
                        0 or 1 => 2,
                        2 => 3,
                        _ => seconds % 3600 == 0 ? 1 : seconds % 60 == 0 ? 2 : 3,
                    };
                var rest = "";
                if (parts > 1)
                    rest += (colons > 0 ? ":" : "") + (seconds / 60 % 60).ToString("D2");
                if (parts > 2)
                    rest += ":" + (seconds % 60).ToString("D2");
                int digits = Math.Max((int)width - rest.Length - 1, 2);
                Ascii(pad == ' ' ? (sign + hours.ToString()).PadLeft(digits + 1) : sign + hours.ToString().PadLeft(digits, '0'));
                Ascii(rest);
            }
        }
    }

    /// <summary>The week as in ISO 8601: it starts on Monday and belongs to the year that has its Thursday.</summary>
    static (long Year, int Week) IsoWeek(Clock now)
    {
        int thursday = now.YearDay + 3 - (now.WeekDay + 6) % 7,
            days = IsLeap(now.Year) ? 366 : 365;
        if (thursday < 1)
            return (now.Year - 1, (thursday + (IsLeap(now.Year - 1) ? 366 : 365) + 6) / 7);
        return thursday > days ? (now.Year + 1, 1) : (now.Year, (thursday + 6) / 7);
    }

    static RString ZoneAbbreviation(TimeObj t)
    {
        var zone = ZoneName(t);
        if (t.Mode != TimeObj.Modes.Zoned)
            return zone.O as RString;
        if (TryStr(zone) is { } name)
            return name;
        var plain = PlainTime(t.At.Seconds);
        return StrOf(
            Responds(zone, "abbr") ? Send(zone, "abbr", plain)
            : Responds(zone, "strftime") ? Send(zone, "strftime", new RString("%Z"), plain)
            : Responds(zone, "name") ? Send(zone, "name")
            : Nil
        );
    }
}
