using System.Numerics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>What a clock and a calendar show. WeekDay is 0 for Sunday; YearDay counts from 1.</summary>
public readonly record struct Clock(
    long Year,
    int Month,
    int Day,
    int Hour,
    int Minute,
    int Second,
    int WeekDay,
    int YearDay
);

public sealed class TimeObj(RClass c) : RObject(c)
{
    public enum Modes
    {
        Local,
        Utc,
        Fixed, // a given offset
        Zoned, // an object given as the time zone
    }

    /// <summary>What the time zone says about the moment. Name is only that of the local zone.</summary>
    sealed record Reading(Instant Offset, bool Dst, string Name, Clock Shown);

    Reading reading; // null until the program asks for it, as the local zone may still change before that

    Reading Read
    {
        get
        {
            if (reading is { } known)
                return known;
            var now = TimeZone.Local.At(At.Seconds);
            return reading = ReadAt(new(now.Offset, 0), now.Dst, now.Name);
        }
    }

    Reading ReadAt(Instant offset, bool dst, string name) =>
        new(offset, dst, name, RT.ClockOf((At + offset).Seconds));

    Instant? at; // null after allocate

    public Instant At
    {
        get => at ?? throw RT.Err(RT.CTypeError, "uninitialized " + Class.Real().Name);
        private set => at = value;
    }

    public Modes Mode { get; private set; }

    /// <summary>The time zone object; or for a given offset the String to show as the zone, if Marshal.load found one.</summary>
    public Value Zone { get; private set; }

    public Instant Offset => Read.Offset;
    public bool Dst => Read.Dst;
    public string Name => Read.Name;
    public Clock Shown => Read.Shown;

    /// <param name="settle">Read the local zone now, not when the program asks for it. When is as in CRuby.</param>
    public void SetLocal(Instant at, bool settle = false)
    {
        RT.Fz(this);
        (At, Mode, Zone, reading) = (at, Modes.Local, default, null);
        if (settle)
            _ = Read;
    }

    public void SetUtc(Instant at) => Set(at, Modes.Utc, default);

    public void SetFixed(Instant at, Instant offset, RString name = null)
    {
        Set(at, Modes.Fixed, offset);
        if (name != null)
            Zone = name;
    }

    public void SetZoned(Instant at, Instant offset, Value zone, bool dst)
    {
        Set(at, Modes.Zoned, offset, dst);
        Zone = zone;
    }

    void Set(Instant at, Modes mode, Instant offset, bool dst = false)
    {
        RT.Fz(this);
        (At, Mode, Zone) = (at, mode, default);
        reading = ReadAt(offset, dst, null);
    }

    public void SetTo(TimeObj t)
    {
        RT.Fz(this);
        (At, Mode, Zone, reading) = (t.At, t.Mode, t.Zone, t.reading);
    }
}

public static partial class RT
{
    internal static RClass CTime;

    // ---- the calendar, Gregorian for all years, as in Ruby

    internal static long FloorDiv(long a, long b) => a >= 0 ? a / b : (a + 1) / b - 1;

    internal static long Mod(long a, long b) => a - FloorDiv(a, b) * b;

    internal static bool IsLeap(long year) => year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);

    internal static int WeekDay(long daysFrom1970) => (int)Mod(daysFrom1970 + 4, 7);

    const long DaysTo1970 = 719468; // from March 1 of the year 0

    /// <summary>The day may lie outside its month.</summary>
    internal static long DaysFrom1970(long year, int month, int day)
    {
        if (month <= 2) // years that begin in March end with the leap day
            year--;
        long age = FloorDiv(year, 400),
            ofAge = year - age * 400;
        int months = (month + 9) % 12;
        return age * 146097 + ofAge * 365 + ofAge / 4 - ofAge / 100 + (153 * months + 2) / 5 + day - 1 - DaysTo1970;
    }

    internal static (long Year, int Month, int Day) CivilDate(long daysFrom1970)
    {
        long days = daysFrom1970 + DaysTo1970,
            age = FloorDiv(days, 146097);
        int ofAge = (int)(days - age * 146097),
            year = (ofAge - ofAge / 1460 + ofAge / 36524 - ofAge / 146096) / 365,
            ofYear = ofAge - (365 * year + year / 4 - year / 100),
            months = (5 * ofYear + 2) / 153,
            month = months < 10 ? months + 3 : months - 9;
        return (age * 400 + year + (month <= 2 ? 1 : 0), month, ofYear - (153 * months + 2) / 5 + 1);
    }

    internal const long SecondsIn400Years = 146097L * 86400; // then the calendar repeats itself, and the days of the week as well

    internal static Clock ClockOf(Int128 seconds)
    {
        if (seconds < 1L << 62 && seconds > -(1L << 62))
            return ClockOf((long)seconds);
        var ages = seconds / SecondsIn400Years;
        var clock = ClockOf((long)(seconds - ages * SecondsIn400Years));
        return clock with { Year = clock.Year + (long)ages * 400 };
    }

    static Clock ClockOf(long seconds)
    {
        long days = FloorDiv(seconds, 86400);
        int ofDay = (int)(seconds - days * 86400);
        var (year, month, day) = CivilDate(days);
        return new(
            year,
            month,
            day,
            ofDay / 3600,
            ofDay / 60 % 60,
            ofDay % 60,
            WeekDay(days),
            (int)(days - DaysFrom1970(year, 1, 1)) + 1
        );
    }

    /// <summary>In seconds since 1970, in UTC. For any year, but Instant cannot hold all of them.</summary>
    static Int128 MidnightOf(long year, int month, int day)
    {
        long ages = year / 400;
        return (Int128)ages * SecondsIn400Years + DaysFrom1970(year - ages * 400, month, day) * 86400;
    }

    // ---- numbers

    /// <summary>An exact value of a number; null if it is none.</summary>
    static Instant? ExactOrNot(Value v)
    {
        if (v.O == null)
            return Instant.Of(v.N, 1);
        if (v.O is RBig)
            return Instant.Of(BI(v), 1);
        if (v.IsFlo)
        {
            if (!double.IsFinite(v.D))
                ToInteger(v); // raises the error
            long bits = BitConverter.DoubleToInt64Bits(v.D),
                digits = bits & (1L << 52) - 1;
            int power = (int)(bits >> 52 & 0x7ff);
            if (power == 0)
                power = 1;
            else
                digits |= 1L << 52;
            power -= 1075;
            var over = (BigInteger)(bits < 0 ? -digits : digits);
            return power >= 0 ? Instant.Of(over << power, 1) : Instant.Of(over, BigInteger.One << -power);
        }
        if (v.O is not RObject)
            return null;
        if (Responds(v, "to_r"))
        {
            if (!Responds(v, "to_int")) // a Time, for example
                return null;
            var r = Send(v, "to_r");
            return IsI(r) ? ExactOrNot(r) : Instant.Of(BI(Send(r, "numerator")), BI(Send(r, "denominator")));
        }
        return Responds(v, "to_int") ? ExactOrNot(ToInteger(v)) : null;
    }

    static Instant Exact(Value v) =>
        ExactOrNot(v) ?? throw Err(CTypeError, $"can't convert {ClassOf(v).Real().Name} into an exact number");

    static Value RationalOf(Instant v)
    {
        var (over, under) = v.Ratio;
        return Send(Main, "Rational", Big(over), Big(under));
    }

    /// <summary>An Integer if it is whole.</summary>
    static Value NumberOf(Instant v) => v.IsWhole ? Big(v.Seconds) : RationalOf(v);

    static double FloatOf(Instant v)
    {
        var (over, under) = v.Ratio;
        var g = BigInteger.GreatestCommonDivisor(over, under);
        (over, under) = (over / g, under / g);
        return BigInteger.Abs(over) < 1L << 62 && under < 1L << 62 ? (double)(long)over / (long)under
            : Send(RationalOf(v), "to_f").D;
    }

    // ---- time zones

    static readonly Instant Day = new(86400, 0);

    static Instant ValidOffset(Instant offset) =>
        offset.CompareTo(Day) < 0 && (-offset).CompareTo(Day) < 0
            ? offset
            : throw Err(CArgumentError, "utc_offset out of range");

    /// <summary>What the argument of getlocal, in: and the like means. An offset of null is UTC itself.</summary>
    /// <returns>False for a String that is no offset.</returns>
    static bool OffsetOf(Value v, out Instant? offset)
    {
        offset = null;
        if (TryStr(v) is not { } text)
        {
            offset = Exact(v);
            return true;
        }
        var s = text.Enc.AsciiCompatible ? text.ToString() : "";
        if (s == "Z" || s.Equals("UTC", StringComparison.OrdinalIgnoreCase))
            return true;
        if (s.Length == 1) // military time zones
        {
            int hours = s[0] switch
            {
                >= 'A' and <= 'I' => s[0] - 'A' + 1,
                >= 'K' and <= 'M' => s[0] - 'A',
                >= 'N' and <= 'Y' => 'M' - s[0],
                _ => 0,
            };
            offset = new(hours * 3600, 0);
            return hours != 0;
        }
        // +HH, +HHMM, +HHMMSS, +HH:MM or +HH:MM:SS
        if (s.Length is not (3 or 5 or 6 or 7 or 9) || s[0] is not ('+' or '-'))
            return false;
        bool colons = s.Length is 6 or 9;
        int seconds = 0,
            unit = 3600;
        for (int i = 1; i < s.Length; i += 2, unit /= 60)
        {
            if (i > 1 && colons && s[i++] != ':')
                return false;
            if (!char.IsAsciiDigit(s[i]) || !char.IsAsciiDigit(s[i + 1]) || i > 1 && s[i] > '5')
                return false;
            seconds += ((s[i] - '0') * 10 + s[i + 1] - '0') * unit;
        }
        if (s[0] == '-' && seconds == 0)
            return true; // -00:00
        offset = new(s[0] == '-' ? -seconds : seconds, 0);
        return true;
    }

    static RubyError BadOffset(Value v) =>
        Err(
            CArgumentError,
            $"\"+HH:MM\", \"-HH:MM\", \"UTC\" or \"A\"..\"I\",\"K\"..\"Z\" expected for utc_offset: {ToS(v)}"
        );

    static bool MayBeZone(Value v) => !v.IsNil && !IsI(v) && v.O is not RString;

    static Value FindTimeZone(TimeObj t, Value name) =>
        Responds(t.Class.Real(), "find_timezone") ? Send(t.Class.Real(), "find_timezone", name) : Nil;

    /// <summary>A Time for the methods of time zone objects, which reads as UTC.</summary>
    static TimeObj PlainTime(Int128 seconds)
    {
        var t = new TimeObj(CTime);
        t.SetUtc(new(seconds, 0));
        return t;
    }

    static Int128 SecondsIn(Value v) =>
        v.O is TimeObj t ? t.At.Seconds
        : Instant.Of(BI(ToInteger(IsI(v) ? v : Send(v, "to_i"))), 1).Seconds;

    static bool ZoneIsDst(Value zone, TimeObj plain) => Responds(zone, "dst?") && Truthy(Send(zone, "dst?", plain));

    /// <summary>Shows a moment in a time zone object; false if it is none.</summary>
    static bool SetInZone(TimeObj t, Instant at, Value zone)
    {
        if (!Responds(zone, "utc_to_local"))
            return false;
        var plain = PlainTime(at.Seconds);
        var local = Send(zone, "utc_to_local", plain);
        var seconds = SecondsIn(local);
        if (local.O is TimeObj { Mode: TimeObj.Modes.Fixed } shown)
            seconds += shown.Offset.Seconds;
        t.SetZoned(at, ValidOffset(new(seconds - at.Seconds, 0)), zone, ZoneIsDst(zone, plain));
        return true;
    }

    /// <summary>The moment when clocks in a time zone object show local; false if it is none.</summary>
    static bool SetFromZone(TimeObj t, Instant local, Value zone)
    {
        if (!Responds(zone, "local_to_utc"))
            return false;
        var plain = PlainTime(local.Seconds);
        var offset = ValidOffset(new(local.Seconds - SecondsIn(Send(zone, "local_to_utc", plain)), 0));
        t.SetZoned(local - offset, offset, zone, ZoneIsDst(zone, plain));
        return true;
    }

    /// <summary>For getlocal, localtime and in:.</summary>
    static void SetIn(TimeObj t, Instant at, Value zone)
    {
        if (MayBeZone(zone) && SetInZone(t, at, zone))
            return;
        if (!OffsetOf(zone, out var offset))
        {
            var found = FindTimeZone(t, zone);
            if (found.IsNil || !SetInZone(t, at, found))
                throw BadOffset(zone);
        }
        else if (offset is { } given)
            t.SetFixed(at, ValidOffset(given));
        else
            t.SetUtc(at);
    }

    /// <summary>Another moment, shown in the same way.</summary>
    static TimeObj Alike(TimeObj t, Instant at)
    {
        var r = new TimeObj(CTime);
        if (t.Mode == TimeObj.Modes.Utc)
            r.SetUtc(at);
        else if (t.Mode == TimeObj.Modes.Fixed)
            r.SetFixed(at, t.Offset, t.Zone.O as RString);
        else if (t.Mode == TimeObj.Modes.Local || !SetInZone(r, at, t.Zone))
            r.SetLocal(at);
        return r;
    }

    static Value ZoneName(TimeObj t) =>
        t.Mode switch
        {
            TimeObj.Modes.Utc => AsciiStr("UTC"),
            TimeObj.Modes.Zoned => t.Zone,
            TimeObj.Modes.Fixed => t.Zone.O is RString name ? name : Nil,
            _ => AsciiStr(t.Name),
        };

    // ---- the parts of a time as arguments

    /// <summary>A moment as clocks show it. Fraction is the part below a second.</summary>
    record struct Wall(long Year, int Month = 1, int Day = 1, int Hour = 0, int Minute = 0, int Second = 0)
    {
        public Instant Fraction;

        /// <summary>As if the clocks showed UTC.</summary>
        public readonly Instant At
        {
            get
            {
                static void Check(int value, int first, int last, string name)
                {
                    if (value < first || value > last)
                        throw Err(CArgumentError, $"{name} out of range");
                }
                Check(Month, 1, 12, "mon");
                Check(Day, 1, 31, "mday");
                Check(Hour, 0, 24, "hour");
                Check(Minute, 0, Hour == 24 ? 0 : 59, "min");
                Check(Second, 0, Hour == 24 ? 0 : 60, "sec");
                if (Fraction.Seconds != 0)
                    throw Err(CArgumentError, "subsecx out of range");
                return new Instant(MidnightOf(Year, Month, Day) + Hour * 3600 + Minute * 60 + Second, 0) + Fraction; // + checks the range
            }
        }
    }

    static Value IntegerIn(Value v) =>
        v.O is RString && ToStr(v) is var s
            ? ParseInteger(s, 10, true) ?? throw Err(CArgumentError, $"invalid value for Integer(): {InspectStr(s)}")
            : v;

    /// <summary>An argument that must fit into so many bits.</summary>
    static int Field(Value v, int bits, int whenNil = 0)
    {
        if (v.IsNil)
            return whenNil;
        long n = ToLong(IntegerIn(v));
        return n >= 0 && n < 1 << bits ? (int)n : throw Err(CArgumentError, "argument out of range");
    }

    static readonly string[] MonthNames =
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

    static int MonthField(Value v)
    {
        if (!v.IsNil && !IsI(v) && TryStr(v) is { } s)
        {
            var name = s.ToString();
            int i = Array.FindIndex(MonthNames, m => m.AsSpan(0, 3).Equals(name, StringComparison.OrdinalIgnoreCase));
            if (i >= 0)
                return i + 1;
            v = s;
        }
        return Field(v, 4, 1);
    }

    /// <summary>From year, month, day, hour, minute and second, which may have a fraction.</summary>
    static Wall WallOf(Value[] a)
    {
        Value Arg(int i) => i < a.Length ? a[i] : Nil;
        if (a[0].IsNil)
            throw NoConversion(a[0], "Integer");
        var w = new Wall(ToLong(IntegerIn(a[0])), MonthField(Arg(1)), Field(Arg(2), 5, 1), Field(Arg(3), 5), Field(Arg(4), 6));
        var second = Arg(5);
        if (second.IsNil)
            return w;
        if (second.O is RString)
            return w with { Second = Field(second, 6) };
        var exact = Exact(second);
        return w with { Second = Field(Big(exact.Seconds), 6), Fraction = exact.Subsecond };
    }

    /// <summary>Time.utc and Time.local: with an argument for microseconds, or the ten that to_a returns.</summary>
    static TimeObj TimeFromParts(Value s, Value[] a, bool utc)
    {
        bool dst = false;
        Wall w;
        if (a.Length == 10)
        {
            dst = Truthy(a[8]);
            w = WallOf([a[5], a[4], a[3], a[2], a[1], a[0]]);
        }
        else if (a.Length is 0 or > 8)
            throw ArgErr(a.Length, "1..8");
        else if (a.Length == 7 && !a[6].IsNil)
        {
            w = WallOf(a[..5]);
            var (over, under) = Exact(IntegerIn(a[6])).Ratio;
            w = w with { Second = Field(a[5], 6), Fraction = Instant.Of(over, under * 1_000_000) };
        }
        else
            w = WallOf(a[..Math.Min(a.Length, 6)]);
        var t = new TimeObj((RClass)s.O);
        SetLocalOrUtc(t, w.At, utc, dst);
        return t;
    }

    static void SetLocalOrUtc(TimeObj t, Instant shown, bool utc, bool dst)
    {
        if (utc)
            t.SetUtc(shown);
        else
            t.SetLocal(shown with { Seconds = TimeZone.Local.ToUtc(shown.Seconds, dst) }, true);
    }

    /// <summary>Time.new with the parts of a time.</summary>
    static void SetFromWall(TimeObj t, Wall w, Value zone)
    {
        bool dst = zone.O is RSymbol { Name: "dst" };
        if (dst || zone.IsNil || zone.O is RSymbol { Name: "std" })
        {
            SetLocalOrUtc(t, w.At, false, dst);
            return;
        }
        if (MayBeZone(zone) && SetFromZone(t, w.At, zone))
            return;
        if (!OffsetOf(zone, out var offset))
        {
            var found = FindTimeZone(t, zone);
            if (found.IsNil || !SetFromZone(t, w.At, found))
                throw BadOffset(zone);
        }
        else if (offset is { } given)
            t.SetFixed(w.At - ValidOffset(given), given);
        else
            t.SetUtc(w.At);
    }

    /// <summary>Time.new("2000-12-31 23:59:59.5 +0900")</summary>
    static void SetFromText(TimeObj t, RString text, Value zone, Value precision)
    {
        static RubyError Bad(string message) => Err(CArgumentError, message);
        if (!text.Enc.AsciiCompatible)
            throw Bad("time string should have ASCII compatible encoding");
        if (text.Sp.Contains((byte)0))
            throw Bad("string contains null byte");
        long digits = precision.IsNil ? long.MaxValue : ToLong(precision);
        if (digits < 0)
            digits = long.MaxValue;
        var s = text.ToString();
        int p = 0;
        char Peek(int i = 0) => p + i < s.Length ? s[p + i] : '\0';
        static bool Space(char c) => c is ' ' or (>= '\t' and <= '\r');
        int Run() => s.AsSpan(p).IndexOfAnyExceptInRange('0', '9') is >= 0 and var n ? n : s.Length - p;

        if (s == "" || Space(s[0]) || Space(s[^1]))
            throw Bad($"can't parse: {InspectStr(text)}");
        bool minus = Peek() == '-';
        if (Peek() is '+' or '-')
            p++;
        int yearDigits = Run();
        if (yearDigits == 0)
            throw Bad($"can't parse: {InspectStr(text)}");
        if (yearDigits < 4)
            throw Bad($"year must be 4 or more digits: {s.Substring(p, yearDigits)}");
        if (!long.TryParse(s.AsSpan(p, yearDigits), out long year))
            throw Err(CRangeError, "argument out of Time range");
        p += yearDigits;
        var w = new Wall(minus ? -year : year);
        if (p == s.Length)
        {
            SetFromWall(t, w, zone);
            return;
        }

        int Two(string name, int bits)
        {
            p++; // the character before
            if (Run() != 2)
            {
                var after = s[p - 1] is '-' or ':' ? $" after '{s[p - 1]}'" : "";
                throw Bad($"two digits {name} is expected{after}: {s.AsSpan(p - 1, Math.Min(s.Length - p, 10) + 1)}");
            }
            int n = (s[p] - '0') * 10 + s[p + 1] - '0';
            p += 2;
            return n < 1 << bits ? n : throw Bad($"{name} out of range");
        }
        bool hasTime = false;
        if (Peek() == '-')
        {
            w.Month = Two("mon", 4);
            if (Peek() == '-')
            {
                w.Day = Two("mday", 5);
                if (Peek() is ' ' or 'T' && char.IsAsciiDigit(Peek(1)))
                {
                    int time = p + 1;
                    string SoFar() => s[time..Math.Min(p + 1, s.Length)];
                    void Colon(string before, string after)
                    {
                        if (Peek() == '.')
                            throw Bad($"fraction {before} is not supported: {SoFar()}");
                        if (Peek() != ':')
                            throw Bad($"missing {after} part: {SoFar()}");
                    }
                    hasTime = true;
                    w.Hour = Two("hour", 5);
                    Colon("hour", "min");
                    w.Minute = Two("min", 6);
                    Colon("min", "sec");
                    w.Second = Two("sec", 6);
                    if (Peek() == '.')
                    {
                        p++;
                        int all = Run(),
                            n = (int)Math.Min(all, digits);
                        if (n == 0)
                            throw Bad($"subsecond expected after dot: {SoFar()}");
                        w.Fraction = Instant.Of(BigInteger.Parse(s.AsSpan(p, n)), BigInteger.Pow(10, n));
                        p += all;
                    }
                }
            }
        }
        var rest = s[p..].TrimStart(' ', '\t', '\n', '\v', '\f', '\r');
        int end = rest.AsSpan().IndexOfAny(" \t\n\v\f\r");
        if (end >= 0)
            throw Bad($"can't parse at: {rest[end..].TrimStart()}");
        if (rest != "")
            zone = new RString(rest);
        else if (!hasTime)
            throw Bad("no time information");
        SetFromWall(t, w, zone);
    }

    /// <summary>A method that takes keyword arguments, which it gets apart from the others.</summary>
    /// <param name="scheduled">What it does in a Fiber with a scheduler, which comes first, instead of waiting.</param>
    sealed class WithKeywords(
        string[] known,
        Func<Value, Value[], Func<string, Value?>, Value> f,
        Func<Value, Value, Value[], Func<string, Value?>, Task<Value>> scheduled = null
    ) : Code
    {
        internal override Delegate Frame => f;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a)
        {
            var option = Options(ref a);
            return f(s, a, option);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override async Task<Value> ACallN(Value s, Proc b, Value[] a)
        {
            if (scheduled == null || SchedulerNow is not { IsNil: false } scheduler)
                return CallN(s, b, a);
            var option = Options(ref a);
            return await scheduled(scheduler, s, a, option);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Task<Value> ACall0(Value s, Proc b) => ACallN(s, b, []);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Task<Value> ACall1(Value s, Proc b, Value x) => ACallN(s, b, [x]);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Task<Value> ACall2(Value s, Proc b, Value x, Value y) => ACallN(s, b, [x, y]);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Task<Value> ACall3(Value s, Proc b, Value x, Value y, Value z) => ACallN(s, b, [x, y, z]);

        Func<string, Value?> Options(ref Value[] a)
        {
            RHash given = null;
            if (a.Length > 0 && a[^1].O is RHash { IsKw: true } h)
            {
                given = h;
                a = a[..^1];
                var unknown = h.Items().Where(x => !(x.K.O is RSymbol y && known.Contains(y.Name))).ToArray();
                if (unknown.Length > 0)
                    throw Err(
                        CArgumentError,
                        $"unknown keyword{(unknown.Length > 1 ? "s" : "")}: "
                            + string.Join(", ", unknown.Select(x => Inspect(x.K)))
                    );
            }
            return name => given != null && given.Try(RSymbol.Get(name), out var v) ? v : (Value?)null;
        }
    }

    static void DK(
        RClass c,
        string name,
        string[] known,
        Func<Value, Value[], Func<string, Value?>, Value> f,
        Func<Value, Value, Value[], Func<string, Value?>, Task<Value>> scheduled = null,
        [CallerMemberName] string by = null
    )
    {
        var method = new WithKeywords(known, f, scheduled);
        DefOwn(c, name, method, by);
        if (scheduled != null)
            BuiltinFrames.Add(method, by, scheduled);
    }

    static void BootTime()
    {
        var c = CTime = Cl("Time", CObject);
        c.Inc.Add((RClass)CObject.K["Comparable"].O);
        static TimeObj T(Value v) => (TimeObj)v.O;

        // ---- making one
        DK(c, "initialize", ["in", "precision"], (s, a, option) =>
        {
            if (a.Length > 7)
                throw ArgErr(a.Length, "0..7");
            var t = T(s);
            var zone = option("in") ?? Nil;
            if (a.Length == 7 && !a[6].IsNil)
                zone = zone.IsNil ? a[6]
                    : throw Err(CArgumentError, "timezone argument given as positional and keyword arguments");
            if (a.Length == 0)
                SetNow(t, zone);
            else if (a.Length == 1 && !IsI(a[0]) && !a[0].IsNil && TryStr(a[0]) is { } text)
                SetFromText(t, text, zone, option("precision") ?? 9L);
            else
                SetFromWall(t, WallOf(a[..Math.Min(a.Length, 6)]), zone);
            return s;
        });
        static void SetNow(TimeObj t, Value zone)
        {
            if (zone.IsNil)
                t.SetLocal(Now);
            else
                SetIn(t, Now, zone);
        }
        D1(c, "initialize_copy", (s, a) =>
        {
            T(s).SetTo(a.O as TimeObj ?? throw Err(CTypeError, "initialize_copy should take same class object"));
            return s;
        });
        var sing = Sing(c);
        DK(sing, "now", ["in"], (s, a, option) =>
        {
            if (a.Length > 0)
                throw ArgErr(a.Length, 0);
            var t = new TimeObj((RClass)s.O);
            SetNow(t, option("in") ?? Nil);
            return t;
        });
        DK(sing, "at", ["in"], (s, a, option) =>
        {
            if (a.Length is 0 or > 3)
                throw ArgErr(a.Length, "1..3");
            var t = new TimeObj((RClass)s.O);
            if (a.Length == 1 && a[0].O is TimeObj other)
                t.SetTo(other);
            else if (a.Length == 1)
                t.SetLocal(Exact(a[0]));
            else
            {
                int scale =
                    a.Length == 2 ? 1_000_000
                    : (a[2].O as RSymbol)?.Name switch
                    {
                        "millisecond" => 1000,
                        "usec" or "microsecond" => 1_000_000,
                        "nsec" or "nanosecond" => 1_000_000_000,
                        _ => throw Err(CArgumentError, $"unexpected unit: {ToS(a[2])}"),
                    };
                var seconds = Exact(a[0]);
                var (over, under) = Exact(a[1]).Ratio;
                t.SetLocal(seconds + Instant.Of(over, under * scale));
            }
            if (option("in") is { IsNil: false } zone)
                SetIn(t, t.At, zone);
            return t;
        });
        DN(sing, "utc", (s, b, a) => TimeFromParts(s, a, true));
        Also(sing, "utc", "gm");
        DN(sing, "local", (s, b, a) => TimeFromParts(s, a, false));
        Also(sing, "local", "mktime");

        // ---- its parts
        void Get(string names, Func<TimeObj, Value> f)
        {
            var all = names.Split(' ');
            D0(c, all[0], s => f(T(s)));
            Also(c, all[0], all[1..]);
        }
        Get("year", t => t.Shown.Year);
        Get("month mon", t => (long)t.Shown.Month);
        Get("day mday", t => (long)t.Shown.Day);
        Get("hour", t => (long)t.Shown.Hour);
        Get("min", t => (long)t.Shown.Minute);
        Get("sec", t => (long)t.Shown.Second);
        Get("wday", t => (long)t.Shown.WeekDay);
        Get("yday", t => (long)t.Shown.YearDay);
        for (int i = 0; i < 7; i++)
        {
            int day = i;
            Get(DayNames[i].ToLowerInvariant() + "?", t => t.Shown.WeekDay == day);
        }
        Get("nsec tv_nsec", t => (long)t.At.Nanoseconds);
        Get("usec tv_usec", t => (long)(t.At.Nanoseconds / 1000));
        Get("subsec", t => NumberOf(t.At.Subsecond));
        Get("to_i tv_sec", t => Big(t.At.Seconds));
        Get("to_f", t => FloatOf(t.At));
        Get("to_r", t => RationalOf(t.At));
        Get("isdst dst?", t => t.Dst);
        Get("utc_offset gmtoff gmt_offset", t => NumberOf(t.Offset));
        Get("utc? gmt?", t => t.Mode == TimeObj.Modes.Utc);
        Get("zone", ZoneName);
        static Value[] Parts(TimeObj t) =>
            [
                (long)t.Shown.Second,
                (long)t.Shown.Minute,
                (long)t.Shown.Hour,
                (long)t.Shown.Day,
                (long)t.Shown.Month,
                t.Shown.Year,
                (long)t.Shown.WeekDay,
                (long)t.Shown.YearDay,
                t.Dst,
                ZoneName(t),
            ];
        Get("to_a", t => new RArray(Parts(t)));
        D1(c, "deconstruct_keys", (s, a) =>
        {
            if (!a.IsNil && a.O is not RArray)
                throw Err(CTypeError, $"wrong argument type {ClassOf(a).Real().Name} (expected Array or nil)");
            var parts = Parts(T(s));
            Value[] all =
            [
                parts[5], parts[4], parts[3], parts[7], parts[6], parts[2], parts[1], parts[0],
                NumberOf(T(s).At.Subsecond), parts[8], parts[9],
            ];
            string[] names = ["year", "month", "day", "yday", "wday", "hour", "min", "sec", "subsec", "dst", "zone"];
            var h = new RHash();
            if (a.O is RArray wanted)
            {
                foreach (var key in wanted.Now)
                    if (key.O is RSymbol y && Array.IndexOf(names, y.Name) is >= 0 and var i)
                        h.Set(key, all[i]);
            }
            else
                for (int i = 0; i < names.Length; i++)
                    h.Set(RSymbol.Get(names[i]), all[i]);
            return h;
        });

        // ---- the same moment elsewhere
        DA(c, "localtime", 0, 1, (s, b, a) =>
        {
            if (a.Length > 0 && !a[0].IsNil)
                SetIn(T(s), T(s).At, a[0]);
            else if (T(s).Mode != TimeObj.Modes.Local)
                T(s).SetLocal(T(s).At, true);
            return s;
        });
        D0(c, "utc", s =>
        {
            if (T(s).Mode != TimeObj.Modes.Utc)
                T(s).SetUtc(T(s).At);
            return s;
        });
        Also(c, "utc", "gmtime");
        DA(c, "getlocal", 0, 1, (s, b, a) =>
        {
            var t = new TimeObj(s.O is TimeObj x ? x.Class.Real() : c);
            if (a.Length > 0 && !a[0].IsNil)
                SetIn(t, T(s).At, a[0]);
            else
                t.SetLocal(T(s).At, true);
            return t;
        });
        Get("getutc getgm", t =>
        {
            var r = new TimeObj(t.Class.Real());
            r.SetUtc(t.At);
            return r;
        });

        // ---- arithmetic
        D1(c, "+", (s, a) =>
            a.O is TimeObj ? throw Err(CTypeError, "time + time?") : Alike(T(s), T(s).At + Exact(a)));
        D1(c, "-", (s, a) => a.O is TimeObj t ? FloatOf(T(s).At - t.At) : Alike(T(s), T(s).At - Exact(a)));
        foreach (
            var (name, mode) in new[]
            {
                ("round", MidpointRounding.AwayFromZero),
                ("floor", MidpointRounding.ToNegativeInfinity),
                ("ceil", MidpointRounding.ToPositiveInfinity),
            }
        )
            DA(c, name, 0, 1, (s, b, a) =>
            {
                long digits = a.Length == 0 || a[0].IsNil ? 0 : ToLong(a[0]);
                if (digits < 0)
                    throw Err(CArgumentError, "negative ndigits given");
                return Alike(T(s), T(s).At.Round((int)Math.Min(digits, int.MaxValue), mode));
            });
        D1(c, "<=>", (s, a) =>
        {
            if (a.O is TimeObj t)
                return (long)Math.Sign(T(s).At.CompareTo(t.At));
            // the other way round, unless that is where we come from
            var r = Guarded(s.O, s.O, 102, Nil, () => Send(a, "<=>", s));
            return r.IsNil ? Nil
                : r.O == null ? (long)-Math.Sign(r.N)
                : Truthy(Send(r, ">", 0L)) ? -1L
                : Truthy(Send(r, "<", 0L)) ? 1L
                : 0L;
        });
        D1(c, "eql?", (s, a) => a.O is TimeObj t && t.At == T(s).At);
        Get("hash", t => (long)t.At.GetHashCode());

        // ---- as text
        D1(c, "strftime", (s, a) =>
        {
            var format = ToStr(a);
            if (!format.Enc.AsciiCompatible)
                throw Err(CArgumentError, "format should have ASCII compatible encoding");
            return new RString(Strftime(T(s), format.Sp)) { Enc = format.Enc };
        });
        static RString Text(TimeObj t, string format) =>
            new(Strftime(t, System.Text.Encoding.ASCII.GetBytes(format))) { Enc = REnc.Ascii };
        static string Zone(TimeObj t) => t.Mode == TimeObj.Modes.Utc ? "UTC" : "%z";
        Get("to_s", t => Text(t, "%Y-%m-%d %H:%M:%S " + Zone(t)));
        Get("ctime asctime", t => Text(t, "%a %b %e %T %Y"));
        Get("inspect", t =>
        {
            var fraction = t.At.IsWhole ? ""
                : t.At.Rest == null ? "." + t.At.Digits(9).TrimEnd('0')
                : " " + ToS(RationalOf(t.At.Subsecond));
            var zone = Zone(t);
            if (t.Offset.Round(0, MidpointRounding.AwayFromZero).Seconds % 60 != 0)
                zone = Text(t, "%::z").ToString().Replace(":", "");
            return Text(t, $"%Y-%m-%d %H:%M:%S{fraction} {zone}");
        });
        DA(c, "xmlschema", 0, 1, (s, b, a) =>
        {
            var t = T(s);
            long digits = a.Length == 0 ? 0 : ToLong(a[0]);
            var fraction = digits > 0 ? "." + t.At.Digits((int)digits) : "";
            var year = t.Shown.Year < 0 ? "-" + (-t.Shown.Year).ToString("D4") : t.Shown.Year.ToString("D4");
            return Text(t, $"{year}-%m-%dT%H:%M:%S{fraction}{(t.Mode == TimeObj.Modes.Utc ? "Z" : "%:z")}");
        });
        Also(c, "xmlschema", "iso8601");
    }
}
