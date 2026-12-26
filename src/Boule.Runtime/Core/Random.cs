using System.Numerics;

namespace Boule.Runtime;

/// <summary>Random: MT19937, so seeded sequences match CRuby.</summary>
public sealed class RandomObj : RObject
{
    readonly uint[] mt = new uint[624];
    int at;
    public BigInteger Seed;

    public RandomObj(RClass c)
        : base(c)
    {
        Reset(NewSeed());
    }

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

    public uint Next()
    {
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

    /// <summary>0 to limit, inclusive.</summary>
    public BigInteger UpTo(BigInteger limit)
    {
        if (limit.IsZero)
            return 0;
        if (limit <= ulong.MaxValue)
        {
            ulong lim = (ulong)limit,
                mask = lim;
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
                        if (lim < v)
                        {
                            again = true;
                            break;
                        }
                    }
                if (!again)
                    return v;
            }
        }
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

    static void BootRandom()
    {
        var c = Cl("Random", CObject);
        c.K["DEFAULT"] = c;
        static RubyError Bad(Value v) => Err(CArgumentError, $"invalid argument - {Inspect(v)}");
        // Kernel#rand is lenient where Random#rand raises
        static Value Rand(RandomObj r, Value[] a, bool kernel)
        {
            if (a.Length == 0 || kernel && (a[0].IsNil || a[0].O == FalseO))
                return r.Real();
            var x = a[0];
            if (x.O is RRange g)
            {
                if (g.A.IsNil || g.B.IsNil)
                    throw Err(
                        (RClass)((RClass)CObject.K["Errno"].O).K["EDOM"].O,
                        "Numerical argument out of domain"
                    );
                if (g.A.IsFlo || g.B.IsFlo)
                {
                    double lo = KernelFloat(g.A),
                        hi = KernelFloat(g.B);
                    if (hi < lo || g.Ex && hi == lo)
                        return kernel ? Nil : throw Bad(x);
                    return lo + r.Real() * (hi - lo);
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
        DA(m, "random_number", 0, 1, (s, b, a) => Rand(DefaultRandom, a, true));
        D1(m, "bytes", (s, a) => Bytes(DefaultRandom, a));
        D0(m, "seed", s => Big(DefaultRandom.Seed));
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
        var errno = Cl("Errno", null, true);
        var sys = Cl("SystemCallError", CStandardError);
        foreach (
            var n in new[]
            {
                "EDOM",
                "ENOENT",
                "EACCES",
                "EEXIST",
                "EPIPE",
                "EIO",
                "EBADF",
                "EFBIG",
                "ENOSPC",
                "EDQUOT",
                "EINVAL",
                "ENOTDIR",
                "EISDIR",
            }
        )
            errno.K[n] = new RClass("Errno::" + n, sys);
    }
}
