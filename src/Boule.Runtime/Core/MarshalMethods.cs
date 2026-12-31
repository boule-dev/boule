using System.Buffers.Binary;
using System.Numerics;

namespace Boule.Runtime;

/// <summary>The methods with which objects of builtin classes dump and load themselves.</summary>
public static partial class RT
{
    /// <summary>For C: how objects are written as those of another class, and made again from one of these.</summary>
    internal sealed record Disguise(RClass Class, Func<Value, Value> Dump, Func<Value, Value, Value> Load);

    static (Func<RClass, bool> Fits, Disguise Disguise)[] disguises = [];

    internal static void MarshalAs(Func<RClass, bool> fits, Disguise disguise) => disguises = [(fits, disguise), .. disguises];

    static Disguise DisguiseOf(RClass c) => disguises.Length == 0 ? null : disguises.FirstOrDefault(x => x.Fits(c)).Disguise;

    const int FirstDumpedYear = 1900,
        LastDumpedYear = FirstDumpedYear + 0xffff;

    static void BootMarshalMethods()
    {
        static void Hide(RClass c, string name) => c.M[name].V = Vis.Private;

        DA(CTime, "_dump", 0, 1, (s, b, a) => DumpTime((TimeObj)s.O));
        Hide(CTime, "_dump");
        D1(Sing(CTime), "_load", (s, a) => LoadTime((RClass)s.O, a));
        Hide(Sing(CTime), "_load");

        var random = (RClass)CObject.K["Random"].O;
        D0(random, "marshal_dump", s => ((RandomObj)s.O).Dump());
        Hide(random, "marshal_dump");
        D1(random, "marshal_load", (s, a) =>
        {
            Fz(s.O);
            var state = a.O as RArray ?? throw Err(CTypeError, $"wrong argument type {Named(a)} (expected Array)");
            ((RandomObj)s.O).Load(state.ToArray());
            return s;
        });
        Hide(random, "marshal_load");

        DA(CEncoding, "_dump", 0, 1, (s, b, a) => AsciiStr(((REnc)s.O).Name));
        D1(Sing(CEncoding), "_load", (s, a) => a);
    }

    // ---- Time. Eight bytes in UTC, and more in instance variables of the String

    /// <summary>Always the same String for a name, so that it is in the data only once.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, RString> dumpedZones = new();

    static RString DumpTime(TimeObj t)
    {
        var at = t.At;
        var utc = ClockOf(at.Seconds);
        long year = Math.Clamp(utc.Year, FirstDumpedYear, LastDumpedYear),
            beyond = Math.Abs(utc.Year - year);
        var (micro, nano) = Math.DivRem(at.Nanoseconds, 1000);
        var o = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(
            o,
            1U << 31
                | (t.Mode == TimeObj.Modes.Utc ? 1U << 30 : 0)
                | (uint)(year - FirstDumpedYear) << 14
                | (uint)(utc.Month - 1) << 10
                | (uint)utc.Day << 5
                | (uint)utc.Hour
        );
        BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(4), (uint)utc.Minute << 26 | (uint)utc.Second << 20 | (uint)micro);
        if (beyond != 0)
        {
            var more = new BigInteger(beyond).ToByteArray(isUnsigned: true);
            o = [.. o, (byte)(more.Length + 5), .. more];
        }
        Value s = new RString(o) { Enc = REnc.Binary };
        void Set(string name, Value v) => IvSetSlow(new IvSite(name), s, v);

        foreach (var name in t.Shape.Names)
            Set(name, IvAt(t, name));
        var rest = new Instant(0, nano, at.Rest);
        if (nano != 0 || at.Rest != null)
        {
            // in nanoseconds
            var (over, under) = rest.Ratio;
            over *= 1_000_000_000;
            var common = BigInteger.GreatestCommonDivisor(over, under);
            Set("nano_num", Big(over / common));
            Set("nano_den", Big(under / common));
        }
        if (nano != 0) // for Ruby 1.9.1: its three digits
        {
            byte[] digits = [(byte)(nano / 100 << 4 | nano / 10 % 10), (byte)(nano % 10 << 4)];
            Set("submicro", new RString(digits[1] == 0 ? digits[..1] : digits) { Enc = REnc.Binary });
        }
        if (t.Mode != TimeObj.Modes.Utc)
            Set("offset", NumberOf(t.Offset));
        var zone = ZoneName(t);
        if (t.Mode == TimeObj.Modes.Zoned && zone.O is not RString)
            zone = Send(zone, "name");
        else if (t.Mode is TimeObj.Modes.Utc or TimeObj.Modes.Local)
            zone = dumpedZones.GetOrAdd(ToS(zone), name => new RString(name) { Enc = REnc.Ascii, Frozen = true });
        Set("zone", zone);
        return (RString)s.O;
    }

    static Value LoadTime(RClass c, Value data)
    {
        var t = (TimeObj)Alloc(c).O;
        var its = new Dictionary<string, Value>(OtherIv(data, all => all.ToArray()) ?? []);
        Value Take(string name) => its.Remove(name, out var v) ? v : Nil;
        var (nanoOver, nanoUnder, submicro) = (Take("nano_num"), Take("nano_den"), Take("submicro"));
        var (offset, zone, extended) = (Take("offset"), Take("zone"), Take("year"));
        foreach (var (variable, v) in its)
            IvPut(t, variable, v);

        var s = ToStr(data).Sp.ToArray();
        RubyError Differs() => Err(CTypeError, "marshaled time format differ");
        if (s.Length < 8)
            throw Differs();
        uint p = BinaryPrimitives.ReadUInt32LittleEndian(s),
            q = BinaryPrimitives.ReadUInt32LittleEndian(s.AsSpan(4));
        if (p >> 31 == 0) // from a very old Ruby: seconds and microseconds
        {
            t.SetLocal(new Instant(p, 0) + Instant.Of(q, 1_000_000));
            return t;
        }

        BigInteger year = extended.IsNil ? (p >> 14 & 0xffff) + FirstDumpedYear : BI(ToInteger(extended));
        if (s.Length > 8)
        {
            int n = (sbyte)s[8],
                from = 9;
            if (n is > 0 and <= 4) // the length itself is longer than a byte; nobody has such a year
                throw Differs();
            n = n > 4 ? n - 5 : n == 0 ? 0 : -1;
            if (n < 0 || n > s.Length - from)
                throw Differs();
            var beyond = new BigInteger(s.AsSpan(from, n), isUnsigned: true);
            year = year == FirstDumpedYear ? year - beyond : year + beyond;
        }
        if (BigInteger.Abs(year) > long.MaxValue / 2)
            throw Err(CRangeError, "year too big to load");
        int month = (int)(p >> 10 & 15);
        if (month >= 12)
            (month, year) = (month - 12, year + 1);
        var seconds =
            MidnightOf((long)year, month + 1, (int)(p >> 5 & 31))
            + (p & 31) * 3600
            + (q >> 26) * 60
            + (q >> 20 & 63);
        var at = new Instant(seconds, 0) + Instant.Of(q & 0xfffff, 1_000_000);
        if (!nanoOver.IsNil)
        {
            var under = Exact(nanoUnder).Ratio;
            if (under.Over.IsZero)
                throw Err(CZeroDiv, "divided by 0");
            var over = Exact(nanoOver).Ratio;
            at += Instant.Of(over.Over * under.Under * under.Over.Sign, over.Under * BigInteger.Abs(under.Over) * 1_000_000_000);
        }
        else if (!submicro.IsNil)
        {
            int nano = 0,
                unit = 100;
            foreach (int digit in StrOf(submicro).Sp.ToArray().Take(2).SelectMany(x => new[] { x >> 4, x & 15 }).Take(3))
            {
                if (digit >= 10)
                    break;
                nano += digit * unit;
                unit /= 10;
            }
            at += new Instant(0, nano);
        }

        var name = (zone.O as RString)?.Settled;
        if (name != null && name.Sp.Contains((byte)0))
            name = null;
        if (p >> 30 == 3)
            t.SetUtc(at);
        else if (OffsetIn(offset) is { } known)
            t.SetFixed(at, known, name == null ? null : new RString(name.Sp.ToArray()) { Enc = name.Enc, Frozen = true });
        else
            t.SetLocal(at);
        if (name != null && Rescued(() => FindTimeZone(t, name)) is { } found && !found.IsNil && found.O is not RString)
            SetInZone(t, at, found);
        return t;
    }

    static Instant? OffsetIn(Value v) =>
        v.IsNil ? null
        : Rescued(() => RationalOf(ValidOffset(Exact(v)))) is { } valid ? Exact(valid)
        : null;

    /// <summary>What it returns; null after a StandardError.</summary>
    static Value? Rescued(Func<Value> f)
    {
        try
        {
            return f();
        }
        catch (RubyError e) when (!e.FromOutside && e.Exc.Class.Is(CStandardError))
        {
            return null;
        }
    }
}
