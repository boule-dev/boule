using System.Numerics;

namespace Boule.Runtime;

/// <summary>Random: MT19937, so seeded sequences match CRuby.</summary>
public sealed class RandomObj : RObject
{
    readonly uint[] mt;
    readonly Value source; // what gives the bytes, if they do not come from MT19937
    int at;
    public BigInteger Seed;

    public RandomObj(RClass c)
        : base(c)
    {
        mt = new uint[624];
        Reset(NewSeed());
    }

    /// <summary>For Random::Formatter: takes its numbers from the method `bytes` of an object such as SecureRandom.</summary>
    internal RandomObj(RClass c, Value source)
        : base(c) => this.source = source;

    public static BigInteger NewSeed() =>
        new(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16), isUnsigned: true);

    public void Reset(BigInteger seed)
    {
        Seed = seed;
        var key = new List<uint>();
        for (var s = BigInteger.Abs(seed); !s.IsZero; s >>= 32)
            key.Add((uint)(s & uint.MaxValue));
        if (key.Count <= 1)
        {
            Fill(key.Count == 0 ? 0 : key[0]);
            at = 624;
            return;
        }
        Fill(19650218);
        int i = 1,
            j = 0;
        for (int k = Math.Max(624, key.Count); k > 0; k--)
        {
            mt[i] = (mt[i] ^ (mt[i - 1] ^ mt[i - 1] >> 30) * 1664525) + key[j] + (uint)j;
            if (++i >= 624)
            {
                mt[0] = mt[623];
                i = 1;
            }
            if (++j >= key.Count)
                j = 0;
        }
        for (int k = 623; k > 0; k--)
        {
            mt[i] = (mt[i] ^ (mt[i - 1] ^ mt[i - 1] >> 30) * 1566083941) - (uint)i;
            if (++i >= 624)
            {
                mt[0] = mt[623];
                i = 1;
            }
        }
        mt[0] = 0x80000000;
        at = 624;
    }

    void Fill(uint s)
    {
        mt[0] = s;
        for (int i = 1; i < 624; i++)
            mt[i] = 1812433253 * (mt[i - 1] ^ mt[i - 1] >> 30) + (uint)i;
    }

    internal RandomObj Copy(RClass c)
    {
        var r = new RandomObj(c, source, mt == null ? null : [.. mt]);
        (r.at, r.Seed) = (at, Seed);
        return r;
    }

    RandomObj(RClass c, Value source, uint[] mt)
        : base(c) => (this.source, this.mt) = (source, mt);

    /// <summary>For Marshal: the state, how many of its numbers are left, and the seed.</summary>
    internal RArray Dump() =>
        new([
            RT.Big(new BigInteger(System.Runtime.InteropServices.MemoryMarshal.AsBytes(mt.AsSpan()), isUnsigned: true)),
            625L - at,
            RT.Big(Seed),
        ]);

    internal void Load(Value[] dump)
    {
        if (dump.Length is 0 or > 3)
            throw RT.Err(RT.CArgumentError, "wrong dump data");
        var state = RT.BI(RT.ToInteger(dump[0]));
        long left = dump.Length > 1 ? RT.ToLong(dump[1]) : 1;
        if (left is < 1 or > 624)
            throw RT.Err(RT.CArgumentError, "wrong value");
        var seed = dump.Length > 2 ? RT.BI(RT.ToInteger(dump[2])) : 0;
        // only the lowest bits count, without the sign. An Integer from damaged data may have many more
        state = BigInteger.Abs(state) & (BigInteger.One << 32 * mt.Length) - 1;
        Array.Clear(mt);
        state.TryWriteBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(mt.AsSpan()), out _, isUnsigned: true);
        at = (int)(625 - left);
        Seed = seed;
    }

    public uint Next()
    {
        if (mt == null)
            return RT.Send(source, "bytes", 4).O is RString { L: 4 } four
                ? BitConverter.ToUInt32(four.B)
                : throw RT.Err(RT.CRangeError, "random data must be 4 bytes");
        if (at >= 624)
        {
            for (int i = 0; i < 624; i++)
            {
                uint y = mt[i] & 0x80000000 | mt[(i + 1) % 624] & 0x7FFFFFFF;
                mt[i] = mt[(i + 397) % 624] ^ y >> 1 ^ ((y & 1) != 0 ? 0x9908B0DF : 0);
            }
            at = 0;
        }
        uint x = mt[at++];
        x ^= x >> 11;
        x ^= x << 7 & 0x9D2C5680;
        x ^= x << 15 & 0xEFC60000;
        return x ^ x >> 18;
    }

    public double Real()
    {
        uint a = Next() >> 5,
            b = Next() >> 6;
        return (a * 67108864.0 + b) * (1.0 / 9007199254740992.0);
    }

    /// <summary>From 0 to 1, where 1 is possible.</summary>
    public double RealTo1()
    {
        ulong x = (ulong)Next() << 32;
        x |= Next();
        return (double)Math.BigMul(x, (1ul << 53) | 1, out _) * (1.0 / 9007199254740992.0);
    }

    public ulong UpTo(ulong limit)
    {
        if (limit == 0)
            return 0;
        ulong mask = limit;
        for (int s = 1; s < 64; s <<= 1)
            mask |= mask >> s;
        while (true)
        {
            ulong v = 0;
            bool again = false;
            for (int i = 1; i >= 0; i--)
                if ((mask >> (i * 32) & uint.MaxValue) != 0)
                {
                    v |= (ulong)Next() << (i * 32);
                    v &= mask;
                    if (limit < v)
                    {
                        again = true;
                        break;
                    }
                }
            if (!again)
                return v;
        }
    }

    /// <summary>0 to limit, inclusive.</summary>
    public BigInteger UpTo(BigInteger limit)
    {
        if (limit.IsZero)
            return 0;
        if (limit <= ulong.MaxValue)
            return UpTo((ulong)limit);
        int words = (int)((limit.GetBitLength() + 31) / 32);
        while (true)
        {
            BigInteger v = 0;
            uint mask = 0;
            bool tight = true,
                again = false;
            for (int i = words - 1; i >= 0; i--)
            {
                uint lim = (uint)(limit >> (32 * i) & uint.MaxValue);
                if (mask == 0)
                {
                    mask = lim;
                    for (int s = 1; s < 32; s <<= 1)
                        mask |= mask >> s;
                }
                else
                    mask = uint.MaxValue;
                uint x = mask == 0 ? 0 : Next() & mask;
                if (tight)
                {
                    if (x > lim)
                    {
                        again = true;
                        break;
                    }
                    tight = x == lim;
                }
                v |= (BigInteger)x << (32 * i);
            }
            if (!again)
                return v;
        }
    }
}

public static partial class RT
{
    [ThreadStatic]
    static RandomObj random;

    static RandomObj DefaultRandom => random ??= new RandomObj((RClass)CObject.K["Random"].O);

    /// <summary>A number from 0 to n - 1 for shuffle and sample. The generator is their argument `random:`, or nil.</summary>
    static long DrawBelow(long n, Value generator)
    {
        if (generator.IsNil)
            return (long)DefaultRandom.UpTo((ulong)(n - 1));
        var rand = ClassOf(generator).Find("rand");
        if (rand is not { V: Vis.Public })
            rand = MissingOr(generator, "rand", false, false, rand);
        long r = ToLong(rand.Traced().CallN(generator, null, [n]));
        return r >= 0 && r < n
            ? r
            : throw Err(CRangeError, $"random number too {(r < 0 ? "small" : "big")} {r}");
    }

    static void BootRandom()
    {
        var c = Cl("Random", CObject);
        c.K["DEFAULT"] = c;
        static RubyError Bad(Value v) => Err(CArgumentError, $"invalid argument - {Inspect(v)}");
        static RubyError NoSuchNumber() => Err((RClass)((RClass)CObject.K["Errno"].O).K["EDOM"].O, "Numerical argument out of domain");
        // Kernel#rand is lenient where Random#rand raises
        static Value Rand(RandomObj r, Value[] a, bool kernel)
        {
            if (a.Length == 0 || kernel && (a[0].IsNil || a[0].O == FalseO))
                return r.Real();
            var x = a[0];
            if (x.O is RRange g)
            {
                if (g.A.IsNil || g.B.IsNil)
                    throw NoSuchNumber();
                if (!IsI(g.A) || !IsI(g.B))
                {
                    var number = Between(r, g);
                    return number.IsNil && !kernel ? throw Bad(x) : number;
                }
                var from = BI(ToInteger(g.A));
                var span = BI(ToInteger(g.B)) - from - (g.Ex ? 1 : 0);
                if (span.Sign < 0)
                    return kernel ? Nil : throw Bad(x);
                return Big(from + r.UpTo(span));
            }
            if (x.IsFlo && !kernel)
                return x.D > 0 && double.IsFinite(x.D) ? r.Real() * x.D : throw Bad(x);
            if (!kernel && x.IsNil)
                throw Bad(x);
            var n = BI(ToInteger(x));
            if (kernel)
                n = BigInteger.Abs(n);
            if (n.IsZero && kernel)
                return r.Real();
            return n.Sign > 0 ? Big(r.UpTo(n - 1)) : throw Bad(x);
        }
        // for limits of any class with - and +
        static Value Between(RandomObj r, RRange g)
        {
            if (!Responds(g.B, "-"))
                throw NoConversion(g, "Integer");
            var size = Send(g.B, "-", g.A);
            Value v;
            if (size.IsFlo || !Responds(size, "to_int"))
            {
                double most = KernelFloat(size),
                    middle = 0;
                if (double.IsNaN(most))
                    throw NoSuchNumber();
                bool wide = double.IsInfinity(most); // too far apart for a Float
                if (wide)
                {
                    double from = KernelFloat(g.A) / 2,
                        to = KernelFloat(g.B) / 2;
                    if (!double.IsFinite(from) || !double.IsFinite(to))
                        throw NoSuchNumber();
                    (most, middle) = (to - from, to + from);
                }
                if (most < 0 || g.Ex && most == 0)
                    return Nil;
                double part = most == 0 ? 0 : g.Ex ? r.Real() : r.RealTo1();
                if (wide)
                    return (part - 0.5) * most * 2 + middle;
                if (IsN(g.A))
                    return part * most + DD(g.A);
                v = part * most;
            }
            else
            {
                var most = BI(ToInteger(size)) - (g.Ex ? 1 : 0);
                if (most.Sign < 0)
                    return Nil;
                v = Big(r.UpTo(most));
            }
            return Send(g.A, "+", v);
        }
        static Value Bytes(RandomObj r, Value n)
        {
            var o = new byte[ToLong(n)];
            for (int i = 0; i < o.Length; i += 4)
            {
                uint x = r.Next();
                for (int k = 0; k < 4 && i + k < o.Length; k++)
                    o[i + k] = (byte)(x >> 8 * k);
            }
            return new RString(o) { Enc = REnc.Binary };
        }
        RandomObj R(Value s) => (RandomObj)s.O;
        DA(c, "initialize", 0, 1, (s, b, a) =>
        {
            if (a.Length > 0)
                R(s).Reset(BI(ToInteger(a[0])));
            return Nil;
        });
        DA(c, "rand", 0, 1, (s, b, a) => Rand(R(s), a, false));
        D1(c, "bytes", (s, a) => Bytes(R(s), a));
        D0(c, "seed", s => Big(R(s).Seed));
        D1(c, "==", (s, a) => a.O is RandomObj o && o.Seed == R(s).Seed);
        var m = Sing(c);
        DA(m, "rand", 0, 1, (s, b, a) => Rand(DefaultRandom, a, false));

        var formatter = new RClass("Random::Formatter", null, true);
        c.K["Formatter"] = formatter;
        c.Inc.Add(formatter);
        m.Inc.Add(formatter);
        // unlike Random#rand, it gives a Float for limits that make no sense
        static Value Number(Value s, Value[] a)
        {
            var r = s.O as RandomObj ?? (s.O == CObject.K["Random"].O ? DefaultRandom : new RandomObj(CObject, s));
            var x = a.Length > 0 ? a[0] : Nil;
            if (x.O is RString)
                throw Err(CArgumentError, $"invalid argument - {ToS(x)}");
            bool sensible = x switch
            {
                { IsNil: true } => false,
                { IsFlo: true } => x.D > 0 && double.IsFinite(x.D),
                { O: RRange g } => Truthy(Send(g.A, g.Ex ? "<" : "<=", g.B)),
                _ => BI(ToInteger(x)).Sign > 0,
            };
            return sensible ? Rand(r, [x], false) : r.Real();
        }
        foreach (var n in new[] { "random_number", "rand" })
            DA(formatter, n, 0, 1, (s, b, a) => Number(s, a));
        D1(m, "bytes", (s, a) => Bytes(DefaultRandom, a));
        D0(m, "seed", s => Big(DefaultRandom.Seed));
        D1(m, "urandom", (s, a) =>
            ToLong(a) is >= 0 and var n
                ? new RString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(checked((int)n))) { Enc = REnc.Binary }
                : throw Err(CArgumentError, "negative string size (or size too big)"));
        D0(m, "new_seed", s => Big(RandomObj.NewSeed()));
        FN srand = (s, b, a) =>
        {
            var old = DefaultRandom.Seed;
            DefaultRandom.Reset(a.Length > 0 ? BI(ToInteger(a[0])) : RandomObj.NewSeed());
            return Big(old);
        };
        DA(m, "srand", 0, 1, srand);
        DA(CKernel, "srand", 0, 1, srand);
        DA(CKernel, "rand", 0, 1, (s, b, a) => Rand(DefaultRandom, a, true));
    }
}
