using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>A Date or DateTime. It does not change after initialize.</summary>
public sealed class DateObj(RClass c) : RObject(c)
{
    internal override bool SharesWhenFrozen => true;

    public const int DaySeconds = 86400;

    public long Day; // the Julian day number, in UTC
    public int Seconds, // of the day, in UTC
        Offset; // from UTC, in seconds
    public Value Nanoseconds = 0; // of the second: an Integer or a Rational
    public double Start = Calendar.Italy;

    StrongBox<Calendar.Civil> shown; // the date in the calendar, once asked for

    public void Set(long day, int seconds, Value nanoseconds, int offset, double start)
    {
        Fz(this);
        if (nanoseconds.O is RObject && Truthy(Send(Send(nanoseconds, "denominator"), "==", 1)))
            nanoseconds = Send(nanoseconds, "numerator");
        (Day, Seconds, Nanoseconds, Offset, Start, shown) = (day, seconds, nanoseconds, offset, start, null);
    }

    public bool IsWholeDay => Seconds == 0 && Offset == 0 && Nanoseconds is { O: null, N: 0 };

    long LocalSeconds => Seconds + Offset;
    public long LocalDay => Day + Calendar.Div(LocalSeconds, DaySeconds);
    int OfDay => (int)Calendar.Mod(LocalSeconds, DaySeconds);

    public Calendar.Civil Civil => (shown ??= new(Calendar.CivilOf(LocalDay, Start))).Value;

    public int Hour => OfDay / 3600;
    public int Minute => OfDay / 60 % 60;
    public int Second => OfDay % 60;
    public int WeekDay => (int)Calendar.Mod(LocalDay + 1, 7);
    public int YearDay => Calendar.OrdinalOf(LocalDay, Start).Day;
    public (long Year, int Week, int Day) Commercial => Calendar.CommercialOf(LocalDay, Start);

    public int Week(int firstDay) => Calendar.WeekOf(LocalDay, firstDay, Start).Week;

    public bool Julian => Day < Start;

    public bool Leap => Calendar.CivilOf(Calendar.DayOf(Civil.Year, 3, 1, Start) - 1, Start).Day == 29;

    public BigInteger SinceEpoch => (BigInteger)(Day - Calendar.Epoch) * DaySeconds + Seconds;

    public BigInteger Milliseconds =>
        SinceEpoch * 1000 + ToLong(Nanoseconds.O == null ? Nanoseconds.N / 1_000_000 : Send(Nanoseconds, "div", 1_000_000));

    /// <summary>The first digits of the fraction of the second.</summary>
    public string Fraction(int digits)
    {
        if (Nanoseconds.O == null)
        {
            string s = Nanoseconds.N.ToString("D9");
            return digits <= 9 ? s[..digits] : s.PadRight(digits, '0');
        }
        var n = Send(Send(Nanoseconds, "*", Big(BigInteger.Pow(10, digits))), "div", 1_000_000_000);
        return ToS(n).ToString().PadLeft(digits, '0');
    }

    public string Zone => $"{(Offset < 0 ? '-' : '+')}{Math.Abs(Offset) / 3600:D2}:{Math.Abs(Offset) / 60 % 60:D2}";

    public int Compare(DateObj other)
    {
        int c = Day.CompareTo(other.Day);
        if (c == 0)
            c = Seconds.CompareTo(other.Seconds);
        return c != 0 ? c : (int)ToLong(Send(Nanoseconds, "<=>", other.Nanoseconds));
    }
}

/// <summary>
/// The Julian calendar before a day, called the start, and the Gregorian calendar from it on. Days are Julian day numbers. A
/// date that does not exist, such as 30 February or one that the change of the calendar left out, gives null. Negative
/// months, weeks and days count from the end. It follows date_core.c, but calculates with integers only.
/// </summary>
public static class Calendar
{
    public const double Italy = 2299161;
    public const long Epoch = 2440588; // 1 January 1970

    const long LastYear = 1_000_000_000_000_000; // so that a long is enough for all steps

    public readonly record struct Civil(long Year, int Month, int Day);

    public static long Div(long a, long b) => a >= 0 ? a / b : (a + 1) / b - 1;

    public static long Mod(long a, long b) => a - Div(a, b) * b;

    static void Check(long year)
    {
        if (Math.Abs(year) > LastYear)
            throw Err(CRangeError, "year too big to convert into a date");
    }

    public static void CheckDay(BigInteger day)
    {
        if (BigInteger.Abs(day) > LastYear * 365)
            throw Err(CRangeError, "day too big to convert into a date");
    }

    /// <summary>The month is 1 to 12, but the day may lie outside of it.</summary>
    public static long DayOf(long year, int month, int day, double start)
    {
        if (month <= 2)
        {
            year--;
            month += 12;
        }
        long century = Div(year, 100),
            gregorian = 2 - century + Div(century, 4),
            julianDay = Div(1461 * (year + 4716), 4) + 306001 * (month + 1) / 10000 + day - 1524;
        return julianDay + gregorian < start ? julianDay : julianDay + gregorian;
    }

    public static Civil CivilOf(long day, double start)
    {
        long a = day;
        if (day >= start)
        {
            long century = Div(4 * day - 7468865, 146097);
            a = day + 1 + century - Div(century, 4);
        }
        long b = a + 1524,
            c = Div(20 * b - 2442, 7305),
            d = Div(1461 * c, 4);
        int e = (int)((b - d) * 10000 / 306001),
            month = e <= 13 ? e - 1 : e - 13;
        return new(month > 2 ? c - 4716 : c - 4715, month, (int)(b - d - 306001 * e / 10000));
    }

    static long? Exact(long year, int month, int day, double start)
    {
        if (month is < 1 or > 12 || day is < 1 or > 31)
            return null;
        long found = DayOf(year, month, day, start);
        return CivilOf(found, start) == new Civil(year, month, day) ? found : null;
    }

    /// <summary>The first day of the year. The change of the calendar may have left out some days.</summary>
    static long FirstOf(long year, double start)
    {
        for (int day = 1; ; day++)
            if (Exact(year, 1, day, start) is { } found)
                return found;
    }

    static long LastOf(long year, int month, double start)
    {
        for (int day = 31; ; day--)
            if (Exact(year, month, day, start) is { } found)
                return found;
    }

    public static long? FromCivil(long year, int month, int day, double start)
    {
        Check(year);
        if (month < 0)
            month += 13;
        if (month is < 1 or > 12)
            return null;
        if (day >= 0)
            return Exact(year, month, day, start);
        if (day < -31)
            return null;
        long found = LastOf(year, month, start) + day + 1;
        var there = CivilOf(found, start);
        return there.Year == year && there.Month == month ? Exact(year, month, there.Day, start) : null;
    }

    public static (long Year, int Day) OrdinalOf(long day, double start)
    {
        long year = CivilOf(day, start).Year;
        return (year, (int)(day - FirstOf(year, start)) + 1);
    }

    public static long? FromOrdinal(long year, int day, double start)
    {
        Check(year);
        long found = day < 0 ? LastOf(year, 12, start) + day + 1 : FirstOf(year, start) + day - 1;
        return day != 0 && OrdinalOf(found, start).Year == year ? found : null;
    }

    /// <summary>The Monday of the first week, which is the one with 4 January.</summary>
    static long FirstMonday(long year, double start)
    {
        long fourth = FirstOf(year, start) + 3;
        return fourth - Mod(fourth, 7);
    }

    public static (long Year, int Week, int Day) CommercialOf(long day, double start)
    {
        long year = CivilOf(day - 3, start).Year,
            monday = FirstMonday(year + 1, start);
        if (day >= monday)
            year++;
        else
            monday = FirstMonday(year, start);
        return (year, (int)Div(day - monday, 7) + 1, (int)Mod(day, 7) + 1);
    }

    public static long? FromCommercial(long year, int week, int day, double start)
    {
        Check(year);
        if (day < 0)
            day += 8;
        if (week < 0)
        {
            var there = CommercialOf(FirstMonday(year + 1, start) + week * 7L, start);
            if (there.Year != year)
                return null;
            week = there.Week;
        }
        long found = FirstMonday(year, start) + 7 * (week - 1L) + day - 1;
        return CommercialOf(found, start) == (year, week, day) ? found : null;
    }

    /// <summary>The day before week 1, which begins with the first Sunday (0) or Monday (1) of the year.</summary>
    static long FirstWeek(long year, int firstDay, double start)
    {
        long seventh = FirstOf(year, start) + 6;
        return seventh - Mod(seventh - firstDay + 1, 7) - 7;
    }

    public static (long Year, int Week, int Day) WeekOf(long day, int firstDay, double start)
    {
        long year = CivilOf(day, start).Year,
            since = day - FirstWeek(year, firstDay, start);
        return (year, (int)Div(since, 7), (int)Mod(since, 7));
    }

    public static long? FromWeek(long year, int week, int day, int firstDay, double start)
    {
        Check(year);
        if (day < 0)
            day += 7;
        if (week < 0)
        {
            var there = WeekOf(FirstWeek(year + 1, firstDay, start) + 7 + firstDay + week * 7L, firstDay, start);
            if (there.Year != year)
                return null;
            week = there.Week;
        }
        long found = FirstWeek(year, firstDay, start) + 7L * week + day;
        return WeekOf(found, firstDay, start) == (year, week, day) ? found : null;
    }
}

/// <summary>What Date and DateTime do most often. The rest is in date_core.so.rb.</summary>
static class Date
{
    static DateObj D(Value v) => (DateObj)v.O;

    static double Start(Value v) =>
        v.O == null ? v.N
        : v.IsFlo ? v.D
        : v.IsNil || v.O is RString ? throw Err(CTypeError, $"no implicit conversion to float from {(v.IsNil ? "nil" : "string")}")
        : Send(v, "to_f").D;

    /// <summary>The start, or the default one with a warning if it is no day on which the calendar can change.</summary>
    static double ValidStart(Value v)
    {
        double start = Start(v);
        if (double.IsInfinity(start) || start is >= 2298874 and <= 2426355)
            return start;
        Verbosely("invalid start is ignored");
        return Calendar.Italy;
    }

    static void Verbosely(string message)
    {
        if (Truthy(Verbose))
            Warn(message);
    }

    static DateObj Create(RClass c, Value day, Value seconds, Value nanoseconds, Value offset, Value start)
    {
        var d = new DateObj(c);
        Set(d, day, seconds, nanoseconds, offset, start);
        return d;
    }

    static void Set(DateObj d, Value day, Value seconds, Value nanoseconds, Value offset, Value start)
    {
        if (day.O is RBig)
            Calendar.CheckDay(BI(day));
        long n = ToLong(day);
        Calendar.CheckDay(n);
        d.Set(n, ToInt(seconds), nanoseconds, ToInt(offset), Start(start));
    }

    static Value Text(byte[] s) => new RString(s) { Enc = REnc.Ascii };

    static Value Text(string s) => new RString(s) { Enc = REnc.Ascii };

    public static void Define()
    {
        var c = LibraryClass("Date", CObject);
        c.Allocator = k => new DateObj(k);
        Send(c, "include", CObject.K["Comparable"]);
        var own = Sing(c);

        // making a date
        DA(own, "__new", 5, 5, (k, b, a) => Create((RClass)k.O, a[0], a[1], a[2], a[3], a[4]));
        DA(c, "__set", 5, 5, (self, b, a) =>
        {
            Set(D(self), a[0], a[1], a[2], a[3], a[4]);
            return self;
        });
        DA(c, "__set_civil", 4, 4, (self, b, a) => SetCivil(D(self), a));
        DA(own, "__try_civil", 4, 4, (k, b, a) => new DateObj((RClass)k.O) is var d && SetCivil(d, a) ? d : Nil);
        DA(own, "__civil", 4, 4, (_, b, a) => Day(Calendar.FromCivil(ToLong(a[0]), ToInt(a[1]), ToInt(a[2]), Start(a[3]))));
        DA(own, "__ordinal", 3, 3, (_, b, a) => Day(Calendar.FromOrdinal(ToLong(a[0]), ToInt(a[1]), Start(a[2]))));
        DA(own, "__commercial", 4, 4, (_, b, a) =>
            Day(Calendar.FromCommercial(ToLong(a[0]), ToInt(a[1]), ToInt(a[2]), Start(a[3])))
        );
        DA(own, "__week", 5, 5, (_, b, a) =>
            Day(Calendar.FromWeek(ToLong(a[0]), ToInt(a[1]), ToInt(a[2]), ToInt(a[3]), Start(a[4])))
        );
        D1(own, "__start", (_, start) => ValidStart(start));
        D1(own, "__warn", (_, message) =>
        {
            Verbosely(ToStr(message).ToString());
            return Nil;
        });
        DA(own, "__strptime", 2, 2, (_, b, a) => DateReader.Read(ToStr(a[0]), ToStr(a[1])));
        D1(c, "initialize_copy", (self, a) =>
        {
            if (a.O is not DateObj from)
                throw Err(CTypeError, $"wrong argument type {ClassOf(a).Name} (expected Date)");
            D(self).Set(from.Day, from.Seconds, from.Nanoseconds, from.Offset, from.Start);
            return self;
        });

        // what it is made of
        D0(c, "__day", d => D(d).Day);
        D0(c, "__seconds", d => (long)D(d).Seconds);
        D0(c, "__nanoseconds", d => D(d).Nanoseconds);
        D0(c, "__offset", d => (long)D(d).Offset);
        D0(c, "__local_seconds", d => D(d) is var x ? (long)(x.Hour * 3600 + x.Minute * 60 + x.Second) : Nil);
        D0(c, "start", d => D(d).Start);
        D0(c, "jd", d => D(d).LocalDay);
        D0(c, "mjd", d => D(d).LocalDay - 2400001);
        D0(c, "ld", d => D(d).LocalDay - 2299160);
        D0(c, "year", d => D(d).Civil.Year);
        D0(c, "mon", d => (long)D(d).Civil.Month);
        D0(c, "mday", d => (long)D(d).Civil.Day);
        D0(c, "yday", d => (long)D(d).YearDay);
        D0(c, "wday", d => (long)D(d).WeekDay);
        D0(c, "cwyear", d => D(d).Commercial.Year);
        D0(c, "cweek", d => (long)D(d).Commercial.Week);
        D0(c, "cwday", d => (long)D(d).Commercial.Day);
        D0(c, "hour", d => (long)D(d).Hour);
        D0(c, "min", d => (long)D(d).Minute);
        D0(c, "sec", d => (long)D(d).Second);
        foreach (var (name, alias) in new[] { ("mon", "month"), ("mday", "day"), ("min", "minute"), ("sec", "second") })
            Also(c, name, alias);
        foreach (string name in new[] { "hour", "min", "minute", "sec", "second" })
            c.M[name].V = Vis.Private;
        for (int i = 0; i < 7; i++)
        {
            int day = i;
            D0(c, CultureInfo.InvariantCulture.DateTimeFormat.DayNames[i].ToLowerInvariant() + "?", d => D(d).WeekDay == day);
        }
        D0(c, "julian?", d => D(d).Julian);
        D0(c, "gregorian?", d => !D(d).Julian);
        D0(c, "leap?", d => D(d).Leap);

        // calculating and comparing
        D1(c, "+", (self, n) => n.O == null ? Later(D(self), n.N) : Send(self, "__add", n));
        D1(c, "-", (self, n) => n.O == null && n.N != long.MinValue ? Later(D(self), -n.N) : Send(self, "__subtract", n));
        D1(c, "<=>", (self, x) => x.O is DateObj other ? D(self).Compare(other) : Send(self, "__compare", x));
        D1(c, "===", (self, x) => x.O is DateObj other ? D(self).LocalDay == other.LocalDay : Send(self, "__same_day", x));
        D1(c, "eql?", (self, x) => x.O is DateObj other && D(self).Compare(other) == 0);
        D0(c, "hash", d => (long)HashCode.Combine(D(d).Day, D(d).Seconds, HashOf(D(d).Nanoseconds)));

        // text
        DA(c, "strftime", 0, 1, (self, b, a) =>
        {
            if (a.Length == 0)
                return Send(self, "to_s");
            var format = ToStr(a[0]);
            return format.Enc.AsciiCompatible
                ? new RString(DateFormat.Format(D(self), format.Sp)) { Enc = format.Enc }
                : throw Err(CArgumentError, "format should have ASCII compatible encoding");
        });
        D1(c, "__strftime", (self, format) => Text(DateFormat.Format(D(self), ToStr(format).Sp)));
        D0(c, "to_s", d => Text(DateFormat.Format(D(d), "%Y-%m-%d"u8)));

        var withTime = LibraryClass("DateTime", c);
        foreach (string name in new[] { "hour", "min", "minute", "sec", "second" })
        {
            Def(withTime, name, c.M[name].Clone());
            withTime.M[name].V = Vis.Public;
        }
        D0(withTime, "to_s", d => Text(DateFormat.Format(D(d), "%Y-%m-%dT%H:%M:%S%:z"u8)));
        D0(withTime, "zone", d => Text(D(d).Zone));
        return;

        // The usual case, with Integers for a date that exists. Everything else is left to date_core.so.rb.
        static bool SetCivil(DateObj d, Value[] a)
        {
            if (Array.Exists(a, v => v.O != null) || a[3].N is < 2298874 or > 2426355 || Math.Abs(a[0].N) > 1_000_000)
                return false;
            if (a[1].N is < -12 or > 12 || a[2].N is < -31 or > 31)
                return false;
            if (Calendar.FromCivil(a[0].N, (int)a[1].N, (int)a[2].N, a[3].N) is not { } day)
                return false;
            d.Set(day, 0, 0, 0, a[3].N);
            return true;
        }

        static Value Day(long? day) => day is { } found ? found : Nil;

        static Value Later(DateObj d, long days)
        {
            Calendar.CheckDay((BigInteger)d.Day + days);
            var later = new DateObj(d.Class.Real());
            later.Set(d.Day + days, d.Seconds, d.Nanoseconds, d.Offset, d.Start);
            return later;
        }
    }
}
