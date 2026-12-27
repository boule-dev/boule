using System.Buffers.Binary;
using System.Numerics;

namespace Boule.StandardLibrary;

/// <summary>The functions of SHA-2 (FIPS 180-4) that .NET lacks: those that begin with other numbers and give only a part of the result.</summary>
abstract class BlockHashing(int length, int blockLength) : Hashing
{
    byte[] block = new byte[blockLength];
    int filled;
    protected ulong Total;

    public override int Length => length;
    public override int BlockLength => blockLength;

    protected abstract void Take(ReadOnlySpan<byte> block);

    public override void Add(ReadOnlySpan<byte> bytes)
    {
        Total += (ulong)bytes.Length;
        while (bytes.Length > 0)
        {
            int count = Math.Min(blockLength - filled, bytes.Length);
            bytes[..count].CopyTo(block.AsSpan(filled));
            bytes = bytes[count..];
            if ((filled += count) == blockLength)
            {
                Take(block);
                filled = 0;
            }
        }
    }

    /// <summary>Adds the bit that marks the end, zeros up to the end of a block, and there how many bits there were.</summary>
    protected void AddEnd()
    {
        ulong bits = Total * 8;
        Add([0x80]);
        int room = blockLength - filled;
        var end = new byte[room >= blockLength / 8 ? room : room + blockLength];
        BinaryPrimitives.WriteUInt64BigEndian(end.AsSpan(end.Length - 8), bits);
        Add(end);
    }

    protected void Restart()
    {
        filled = 0;
        Total = 0;
    }

    public override Hashing Copy()
    {
        var copy = (BlockHashing)MemberwiseClone();
        copy.block = [.. block];
        copy.CopyState();
        return copy;
    }

    protected abstract void CopyState();
}

sealed class Sha224 : BlockHashing
{
    static readonly uint[] start =
        [0xc1059ed8, 0x367cd507, 0x3070dd17, 0xf70e5939, 0xffc00b31, 0x68581511, 0x64f98fa7, 0xbefa4fa4];

    uint[] state = [.. start];

    public Sha224()
        : base(28, 64) { }

    protected override void Take(ReadOnlySpan<byte> block)
    {
        Span<uint> w = stackalloc uint[64];
        for (int i = 0; i < 16; i++)
            w[i] = BinaryPrimitives.ReadUInt32BigEndian(block[(i * 4)..]);
        for (int i = 16; i < 64; i++)
        {
            uint a = w[i - 15], b = w[i - 2];
            w[i] = w[i - 16] + w[i - 7] + (uint.RotateRight(a, 7) ^ uint.RotateRight(a, 18) ^ a >> 3) + (uint.RotateRight(b, 17) ^ uint.RotateRight(b, 19) ^ b >> 10);
        }
        var s = state;
        var (a0, b0, c0, d0, e0, f0, g0, h0) = (s[0], s[1], s[2], s[3], s[4], s[5], s[6], s[7]);
        for (int i = 0; i < 64; i++)
        {
            uint one = h0 + (uint.RotateRight(e0, 6) ^ uint.RotateRight(e0, 11) ^ uint.RotateRight(e0, 25)) + (e0 & f0 ^ ~e0 & g0) + (uint)(Sha512Part.K[i] >> 32) + w[i];
            uint two = (uint.RotateRight(a0, 2) ^ uint.RotateRight(a0, 13) ^ uint.RotateRight(a0, 22)) + (a0 & b0 ^ a0 & c0 ^ b0 & c0);
            (h0, g0, f0, e0, d0, c0, b0, a0) = (g0, f0, e0, d0 + one, c0, b0, a0, one + two);
        }
        uint[] sum = [a0, b0, c0, d0, e0, f0, g0, h0];
        for (int i = 0; i < 8; i++)
            s[i] += sum[i];
    }

    public override byte[] Finish()
    {
        AddEnd();
        var result = new byte[32];
        for (int i = 0; i < 8; i++)
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(i * 4), state[i]);
        state = [.. start];
        Restart();
        return result[..Length];
    }

    protected override void CopyState() => state = [.. state];
}

/// <summary>SHA-512/224 and SHA-512/256</summary>
sealed class Sha512Part : BlockHashing
{
    readonly ulong[] start;
    ulong[] state;

    /// <summary>The upper halves of the first 64 are those of SHA-256: the cube roots of the first primes.</summary>
    internal static readonly ulong[] K = Roots(80, 3);

    /// <summary>The first 64 bits after the point of the square or cube roots of the first primes</summary>
    static ulong[] Roots(int count, int power)
    {
        var found = new List<ulong>();
        for (int n = 2; found.Count < count; n++)
        {
            bool prime = true;
            for (int d = 2; d * d <= n; d++)
                prime &= n % d != 0;
            if (!prime)
                continue;
            BigInteger wanted = (BigInteger)n << 64 * power, low = 0, high = (BigInteger)1 << 72;
            while (high - low > 1)
            {
                var middle = low + high >> 1;
                if (BigInteger.Pow(middle, power) <= wanted)
                    low = middle;
                else
                    high = middle;
            }
            found.Add((ulong)(low & ulong.MaxValue));
        }
        return [.. found];
    }

    public Sha512Part(int bits)
        : base(bits / 8, 128)
    {
        // as the standard says: the hash of the name, by SHA-512 with other first numbers
        state = Roots(8, 2);
        for (int i = 0; i < 8; i++)
            state[i] ^= 0xa5a5a5a5a5a5a5a5;
        start = [.. state];
        Add(System.Text.Encoding.ASCII.GetBytes($"SHA-512/{bits}"));
        var first = Whole();
        for (int i = 0; i < 8; i++)
            start[i] = BinaryPrimitives.ReadUInt64BigEndian(first.AsSpan(i * 8));
        state = [.. start];
    }

    protected override void Take(ReadOnlySpan<byte> block)
    {
        Span<ulong> w = stackalloc ulong[80];
        for (int i = 0; i < 16; i++)
            w[i] = BinaryPrimitives.ReadUInt64BigEndian(block[(i * 8)..]);
        for (int i = 16; i < 80; i++)
        {
            ulong a = w[i - 15], b = w[i - 2];
            w[i] = w[i - 16] + w[i - 7] + (ulong.RotateRight(a, 1) ^ ulong.RotateRight(a, 8) ^ a >> 7) + (ulong.RotateRight(b, 19) ^ ulong.RotateRight(b, 61) ^ b >> 6);
        }
        var s = state;
        var (a0, b0, c0, d0, e0, f0, g0, h0) = (s[0], s[1], s[2], s[3], s[4], s[5], s[6], s[7]);
        for (int i = 0; i < 80; i++)
        {
            ulong one = h0 + (ulong.RotateRight(e0, 14) ^ ulong.RotateRight(e0, 18) ^ ulong.RotateRight(e0, 41)) + (e0 & f0 ^ ~e0 & g0) + K[i] + w[i];
            ulong two = (ulong.RotateRight(a0, 28) ^ ulong.RotateRight(a0, 34) ^ ulong.RotateRight(a0, 39)) + (a0 & b0 ^ a0 & c0 ^ b0 & c0);
            (h0, g0, f0, e0, d0, c0, b0, a0) = (g0, f0, e0, d0 + one, c0, b0, a0, one + two);
        }
        ulong[] sum = [a0, b0, c0, d0, e0, f0, g0, h0];
        for (int i = 0; i < 8; i++)
            s[i] += sum[i];
    }

    byte[] Whole()
    {
        AddEnd();
        var result = new byte[64];
        for (int i = 0; i < 8; i++)
            BinaryPrimitives.WriteUInt64BigEndian(result.AsSpan(i * 8), state[i]);
        state = [.. start];
        Restart();
        return result;
    }

    public override byte[] Finish() => Whole()[..Length];

    protected override void CopyState() => state = [.. state];
}

/// <summary>SHA-3 (FIPS 202). .NET has it only where the system does.</summary>
sealed class Sha3(int bits) : BlockHashing(bits / 8, 200 - bits / 4)
{
    ulong[] a = new ulong[25];

    protected override void Take(ReadOnlySpan<byte> block)
    {
        for (int i = 0; i < block.Length / 8; i++)
            a[i] ^= BinaryPrimitives.ReadUInt64LittleEndian(block[(i * 8)..]);
        Span<ulong> b = stackalloc ulong[25], c = stackalloc ulong[5];
        int register = 1; // makes the numbers of the last step
        for (int round = 0; round < 24; round++)
        {
            for (int x = 0; x < 5; x++)
                c[x] = a[x] ^ a[x + 5] ^ a[x + 10] ^ a[x + 15] ^ a[x + 20];
            for (int i = 0; i < 25; i++)
                a[i] ^= c[(i + 4) % 5] ^ ulong.RotateLeft(c[(i + 1) % 5], 1);
            b[0] = a[0];
            for (int t = 0, x = 1, y = 0; t < 24; t++)
            {
                int to = (2 * x + 3 * y) % 5;
                b[y + 5 * to] = ulong.RotateLeft(a[x + 5 * y], (t + 1) * (t + 2) / 2 % 64);
                (x, y) = (y, to);
            }
            for (int y = 0; y < 25; y += 5)
                for (int x = 0; x < 5; x++)
                    a[y + x] = b[y + x] ^ ~b[y + (x + 1) % 5] & b[y + (x + 2) % 5];
            for (int j = 0; j < 7; j++)
            {
                if ((register & 1) != 0)
                    a[0] ^= 1UL << (1 << j) - 1;
                register = register << 1 ^ (register >> 7) * 0x171;
            }
        }
    }

    public override byte[] Finish()
    {
        // 6 after the data and 0x80 at the end of the block, which may be the same byte
        var end = new byte[BlockLength - (int)(Total % (ulong)BlockLength)];
        end[0] = 6;
        end[^1] |= 0x80;
        Add(end);
        var result = new byte[Length];
        for (int i = 0; i < Length; i++)
            result[i] = (byte)(a[i / 8] >> i % 8 * 8);
        a = new ulong[25];
        Restart();
        return result;
    }

    protected override void CopyState() => a = [.. a];
}
