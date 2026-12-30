using System.Buffers.Binary;
using System.Text;

namespace Boule.Runtime;

/// <summary>What a time zone says about one moment. Offset is in seconds, positive to the east.</summary>
public readonly record struct ZonePeriod(int Offset, bool Dst, string Name);

/// <summary>
/// A time zone of the system. Not a .NET TimeZoneInfo, which has no abbreviations such as "EST", rounds old offsets to
/// minutes and does not know TZ=JST-9; that is only used where there are no zone files, as on Windows.
/// </summary>
public abstract class TimeZone
{
    /// <param name="utc">Not so large that adding a few days would overflow.</param>
    protected abstract ZonePeriod At(long utc);

    public ZonePeriod At(Int128 utc) => At(Near(utc, out _));

    /// <summary>
    /// The same if it is not too large. Otherwise a moment that all zones treat like the given one, as the calendar repeats itself after 400 years.
    /// </summary>
    static long Near(Int128 utc, out Int128 left)
    {
        const long far = 1L << 61;
        if (utc < far && utc > -far)
        {
            left = 0;
            return (long)utc;
        }
        long near = (long)(utc % RT.SecondsIn400Years) + (utc > 0 ? 1 : -1) * 1000 * RT.SecondsIn400Years;
        left = utc - near;
        return near;
    }

    static Tuple<string, TimeZone> known; // one object, for threads

    // makes .NET copy the environment, after which asking for a variable is 10 times as fast; every local time asks for TZ
    static TimeZone() => Environment.GetEnvironmentVariables();

    /// <summary>The zone that the environment variable TZ names, or else that of the system.</summary>
    public static TimeZone Local
    {
        get
        {
            var name = Environment.GetEnvironmentVariable("TZ");
            if (known is { } last && last.Item1 == name)
                return last.Item2;
            var zone = Load(name);
            if (OperatingSystem.IsMacOS())
                zone = new MacZone(zone);
            known = new(name, zone);
            return zone;
        }
    }

    static TimeZone Load(string name)
    {
        if (name == null)
            return OperatingSystem.IsWindows() ? new NetZone(TimeZoneInfo.Local) : Read("/etc/localtime") ?? (TimeZone)Rule.Utc; // the C library takes UTC, too
        if (ThisSystem.Musl && Rule.Parse(name) is { } first) // before a file with such a name, as for EST5EDT
            return first;
        name = name.TrimStart(':');
        if (name == "")
            return Rule.Utc;
        var directory = Environment.GetEnvironmentVariable("TZDIR") ?? (OperatingSystem.IsWindows() ? null : "/usr/share/zoneinfo");
        if (directory != null && !name.Split('/').Contains("..") && Read(Path.Combine(directory, name)) is { } zone)
            return zone;
        if (Rule.Parse(name) is { } rule)
            return rule;
        return TimeZoneInfo.TryFindSystemTimeZoneById(name, out var net) ? new NetZone(net) : Rule.Broken(name);
    }

    static ZoneFile Read(string path)
    {
        try
        {
            return File.Exists(path) ? ZoneFile.Parse(File.ReadAllBytes(path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The moment at which clocks show local, given as seconds as if it were UTC.</summary>
    /// <param name="dst">Whether to take the first of two such moments, when clocks are set back. CRuby takes the second one if it is not told.</param>
    public Int128 ToUtc(Int128 local, bool dst) => ToUtc(Near(local, out var left), dst) + left;

    long ToUtc(long local, bool dst)
    {
        const long Day = 86400;
        // no zone changes its offset twice within these two days, or not so that it matters
        var before = At(local - Day);
        var after = At(local + Day);
        long early = local - before.Offset,
            late = local - after.Offset;
        if (early == late)
            return early;
        bool earlyFits = At(early).Offset == before.Offset,
            lateFits = At(late).Offset == after.Offset;
        if (earlyFits && lateFits)
            return dst ? Math.Min(early, late) : Math.Max(early, late);
        // neither fits a time that was skipped when clocks were set forward
        return lateFits ? late : early;
    }

    sealed class NetZone(TimeZoneInfo zone) : TimeZone
    {
        protected override ZonePeriod At(long utc)
        {
            var at = DateTimeOffset.FromUnixTimeSeconds(
                Math.Clamp(utc, DateTimeOffset.MinValue.ToUnixTimeSeconds() + 86400, DateTimeOffset.MaxValue.ToUnixTimeSeconds() - 86400)
            );
            bool dst = zone.IsDaylightSavingTime(at);
            return new((int)zone.GetUtcOffset(at).TotalSeconds, dst, dst ? zone.DaylightName : zone.StandardName);
        }
    }

    /// <summary>
    /// CRuby does not ask the C library of macOS about times that need more than 32 bits. For those before 1901 it takes
    /// what the zone had in 1970.
    /// </summary>
    sealed class MacZone(TimeZone zone) : TimeZone
    {
        protected override ZonePeriod At(long utc) => zone.At(utc < int.MinValue ? 0 : utc);
    }

    /// <summary>A compiled zone file (RFC 9636).</summary>
    sealed class ZoneFile : TimeZone
    {
        long[] changes;
        byte[] kinds; // of the period after each change
        ZonePeriod[] periods;
        ZonePeriod first; // before all changes
        Rule rest; // after them; may be null

        public static ZoneFile Parse(byte[] b)
        {
            try
            {
                if (!b.AsSpan().StartsWith("TZif"u8))
                    return null;
                int start = 0,
                    size = 4;
                if (b[4] >= (byte)'2') // the same follows once more with 64-bit times
                    (start, size) = (Length(b, 0, 4), 8);
                var z = new ZoneFile();
                int[] n = Counts(b, start);
                var (changes, types, letters) = (n[3], n[4], n[5]);
                int p = start + 44;
                z.changes = new long[changes];
                for (int i = 0; i < changes; i++, p += size)
                    z.changes[i] =
                        size == 8 ? BinaryPrimitives.ReadInt64BigEndian(b.AsSpan(p))
                        : BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(p));
                z.kinds = b[p..(p + changes)];
                p += changes;
                int names = p + 6 * types;
                z.periods = new ZonePeriod[types];
                for (int i = 0; i < types; i++, p += 6)
                {
                    int name = names + b[p + 5];
                    z.periods[i] = new(
                        BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(p)),
                        b[p + 4] != 0,
                        Encoding.ASCII.GetString(b, name, Array.IndexOf(b, (byte)0, name) - name)
                    );
                }
                z.first = Array.Find(z.periods, x => !x.Dst) is { Name: not null } standard ? standard : z.periods[0];
                if (size == 8)
                {
                    var end = b.AsSpan(start + Length(b, start, 8));
                    if (end.Length > 2 && end[0] == '\n')
                        z.rest = Rule.Parse(Encoding.ASCII.GetString(end[1..]).Split('\n')[0]);
                }
                return z;
            }
            catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException)
            {
                return null; // cut off
            }
        }

        // how many: UT indicators, standard indicators, leap seconds, changes, periods, bytes of names
        static int[] Counts(byte[] b, int start) =>
            [.. Enumerable.Range(0, 6).Select(i => BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(start + 20 + 4 * i)))];

        static int Length(byte[] b, int start, int size) =>
            Counts(b, start) is var n ? 44 + n[3] * (size + 1) + n[4] * 6 + n[5] + n[2] * (size + 4) + n[1] + n[0] : 0;

        protected override ZonePeriod At(long utc)
        {
            if (changes.Length == 0 || utc >= changes[^1])
                return rest?.At(utc) ?? (changes.Length == 0 ? first : periods[kinds[^1]]);
            int i = Array.BinarySearch(changes, utc);
            if (i < 0)
                i = ~i - 1; // the last change before
            return i < 0 ? first : periods[kinds[i]];
        }
    }

    /// <summary>A zone written out as in POSIX, such as EST5EDT,M3.2.0,M11.1.0.</summary>
    sealed class Rule : TimeZone
    {
        ZonePeriod standard,
            summer; // no Name if there is none
        Change start,
            end;

        /// <summary>When clocks change: Kind is M (day Day of week Week of Month), J (1 to 365, never February 29) or 0 (0 to 365).</summary>
        readonly record struct Change(char Kind, int Month, int Week, int Day, int Time)
        {
            /// <summary>Seconds since 1970 on the clock before the change.</summary>
            public long In(long year)
            {
                long first = RT.DaysFrom1970(year, 1, 1),
                    day;
                if (Kind == 'M')
                {
                    day = RT.DaysFrom1970(year, Month, 1);
                    day += RT.Mod(Day - RT.WeekDay(day), 7) + 7 * (Week - 1);
                    if (day >= (Month == 12 ? RT.DaysFrom1970(year + 1, 1, 1) : RT.DaysFrom1970(year, Month + 1, 1)))
                        day -= 7; // week 5 is the last one
                }
                else
                    day = Kind == 'J' && !(RT.IsLeap(year) && Day >= 60) ? first + Day - 1 : first + Day;
                return day * 86400 + Time;
            }
        }

        public static readonly Rule Utc = Broken("UTC");

        /// <summary>What the C library makes of a name it does not know: UTC under that name, or on macOS and with musl under its own.</summary>
        public static Rule Broken(string name)
        {
            if (OperatingSystem.IsMacOS() || ThisSystem.Musl)
                name = "UTC";
            int n = name.TakeWhile(char.IsAsciiLetter).Count();
            return new() { standard = new(0, false, n >= 3 ? name[..n] : "") };
        }

        public static Rule Parse(string text)
        {
            var s = new Reader(text);
            var rule = new Rule();
            if (s.Name() is not { } name || s.Seconds() is not { } west)
                return null;
            rule.standard = new(-west, false, name);
            if (s.Done)
                return rule;
            if (s.Name() is not { } summerName)
                return null;
            int summerWest = s.Done || s.Peek == ',' ? west - 3600 : s.Seconds() ?? int.MaxValue;
            if (summerWest == int.MaxValue)
                return null;
            rule.summer = new(-summerWest, true, summerName);
            if (s.Done)
                s = new(ThisSystem.Musl ? ",0/0,0/0" : ",M3.2.0,M11.1.0"); // with musl it is always summer
            if (s.Change() is not { } start || s.Change() is not { } end || !s.Done)
                return null;
            (rule.start, rule.end) = (start, end);
            return rule;
        }

        protected override ZonePeriod At(long utc)
        {
            if (summer.Name == null)
                return standard;
            // like the C library: no summer time before 1970. musl has it in all years
            long year = Math.Max(ThisSystem.Musl ? long.MinValue : 1970, RT.CivilDate(RT.FloorDiv(utc + standard.Offset, 86400)).Year);
            long from = start.In(year) - standard.Offset,
                to = end.In(year) - summer.Offset;
            // the one of macOS has standard time until the first change in 1970, also where that ends the summer
            if (year == 1970 && OperatingSystem.IsMacOS() && utc < Math.Min(from, to))
                return standard;
            return (from < to ? from <= utc && utc < to : utc < to || from <= utc) ? summer : standard;
        }

        ref struct Reader(string text)
        {
            int p;
            public readonly bool Done => p == text.Length;
            public readonly char Peek => Done ? '\0' : text[p];

            bool Skip(char c)
            {
                if (Peek != c)
                    return false;
                p++;
                return true;
            }

            public string Name()
            {
                bool quoted = Skip('<');
                int from = p;
                while (char.IsAsciiLetter(Peek) || quoted && (char.IsAsciiDigit(Peek) || Peek is '+' or '-'))
                    p++;
                var name = text[from..p];
                return name.Length < 3 || quoted && !Skip('>') ? null : name;
            }

            int? Number()
            {
                int from = p;
                while (char.IsAsciiDigit(Peek) && p - from < 4)
                    p++;
                return p == from ? null : int.Parse(text.AsSpan(from, p - from));
            }

            /// <summary>[+-]h[:m[:s]]</summary>
            public int? Seconds()
            {
                int sign = Skip('-') ? -1 : 1;
                if (sign == 1)
                    Skip('+');
                if (Number() is not { } n || n > 167)
                    return null;
                n *= 3600;
                foreach (int unit in new[] { 60, 1 })
                    if (!Skip(':'))
                        break;
                    else if (Number() is { } more and < 60)
                        n += more * unit;
                    else
                        return null;
                return sign * n;
            }

            public Change? Change()
            {
                if (!Skip(','))
                    return null;
                char kind = Skip('M') ? 'M' : Skip('J') ? 'J' : '0';
                int month = 0,
                    week = 0;
                if (kind == 'M')
                {
                    if (Number() is not ({ } m and >= 1 and <= 12) || !Skip('.'))
                        return null;
                    if (Number() is not ({ } w and >= 1 and <= 5) || !Skip('.'))
                        return null;
                    (month, week) = (m, w);
                }
                if (Number() is not { } day || day > (kind == 'M' ? 6 : 365))
                    return null;
                int time = 7200;
                if (Skip('/'))
                {
                    if (Seconds() is not { } given)
                        return null;
                    time = given;
                }
                return new(kind, month, week, day, time);
            }
        }
    }
}
