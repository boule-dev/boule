using System.Buffers.Binary;

namespace Boule.StandardLibrary.Compression;

/// <summary>What deflate and inflate of zlib return.</summary>
enum ZResult
{
    Ok = 0,
    StreamEnd = 1,
    NeedDict = 2,
    StreamError = -2,
    DataError = -3,
    BufError = -5,
}

/// <summary>When to write what has been read so far.</summary>
enum ZFlush
{
    None = 0,
    Partial = 1,
    Sync = 2,
    Full = 3,
    Finish = 4,
    Block = 5,
    Trees = 6,
}

/// <summary>
/// One direction of zlib 1.4 (https://zlib.net), rewritten in C#: z_stream and what both directions have in common. The output is the
/// same, byte for byte. It is an altered version and not the original software. The licence is in THIRD-PARTY-NOTICES.md.
/// </summary>
abstract class ZCodec
{
    public byte[] Input = [];
    public int NextIn,
        AvailIn;
    public byte[] Output = [];
    public int NextOut,
        AvailOut;
    public long TotalIn,
        TotalOut;

    /// <summary>The checksum of the uncompressed data, or of the dictionary.</summary>
    public uint Adler = 1;

    public int DataType = 2; // unknown
    public string Message;

    public abstract ZResult Run(ZFlush flush);

    public abstract ZResult Reset();

    public abstract ZResult SetDictionary(ReadOnlySpan<byte> dictionary);

    /// <summary>A codec in the same state.</summary>
    public abstract ZCodec Copy();
}

static class Checksum
{
    const uint AdlerBase = 65521;
    const int AdlerMost = 5552; // so many bytes can be added before the sums do not fit any more

    /// <summary>The table for one byte, and for the bytes that are 1 to 7 places before the end.</summary>
    static readonly uint[] crc = CrcTables();

    static uint[] CrcTables()
    {
        var t = new uint[8 * 256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
            t[n] = c;
        }
        for (int n = 256; n < t.Length; n++)
            t[n] = t[t[n - 256] & 0xFF] ^ t[n - 256] >> 8;
        return t;
    }

    public static ReadOnlySpan<uint> CrcTable => crc.AsSpan(0, 256);

    public static uint Crc32(uint sum, ReadOnlySpan<byte> data)
    {
        var t = crc.AsSpan(0, 8 * 256);
        uint c = ~sum;
        for (; data.Length >= 8; data = data[8..])
        {
            uint a = BinaryPrimitives.ReadUInt32LittleEndian(data) ^ c,
                b = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            c =
                t[(int)(7 * 256 + (a & 0xFF))]
                ^ t[(int)(6 * 256 + (a >> 8 & 0xFF))]
                ^ t[(int)(5 * 256 + (a >> 16 & 0xFF))]
                ^ t[(int)(4 * 256 + (a >> 24))]
                ^ t[(int)(3 * 256 + (b & 0xFF))]
                ^ t[(int)(2 * 256 + (b >> 8 & 0xFF))]
                ^ t[(int)(256 + (b >> 16 & 0xFF))]
                ^ t[(int)(b >> 24)];
        }
        foreach (byte x in data)
            c = t[(int)((c ^ x) & 0xFF)] ^ c >> 8;
        return ~c;
    }

    public static uint Adler32(uint sum, ReadOnlySpan<byte> data)
    {
        uint a = sum & 0xFFFF,
            b = sum >> 16;
        while (data.Length > 0)
        {
            var part = data[..Math.Min(data.Length, AdlerMost)];
            data = data[part.Length..];
            foreach (byte x in part)
            {
                a += x;
                b += a;
            }
            a %= AdlerBase;
            b %= AdlerBase;
        }
        return b << 16 | a;
    }

    /// <summary>The Adler-32 of two texts, given that of each and the length of the second one.</summary>
    public static uint CombineAdler32(uint first, uint second, long length)
    {
        if (length < 0)
            return uint.MaxValue;
        ulong rest = (ulong)length % AdlerBase,
            a = first & 0xFFFF,
            b = rest * a % AdlerBase;
        a += (second & 0xFFFF) + AdlerBase - 1;
        b += (first >> 16) + (second >> 16) + AdlerBase - rest;
        return (uint)(b % AdlerBase << 16 | a % AdlerBase);
    }

    /// <summary>The CRC of two texts, given that of each and the length of the second one.</summary>
    public static uint CombineCrc32(uint first, uint second, long length)
    {
        if (length < 0)
            return 0;
        // first times x to the power of 8 * length, both polynomials modulo that of the CRC. The highest bit is x to the power of 0
        uint power = 1u << 31,
            square = 1u << 23; // x to the power of 8
        for (; length > 0; length >>= 1)
        {
            if ((length & 1) != 0)
                power = Times(square, power);
            square = Times(square, square);
        }
        return Times(power, first) ^ second;
    }

    static uint Times(uint a, uint b)
    {
        uint product = 0;
        for (uint bit = 1u << 31; bit != 0; bit >>= 1)
        {
            if ((a & bit) != 0)
                product ^= b;
            b = (b & 1) != 0 ? b >> 1 ^ 0xEDB88320 : b >> 1;
        }
        return product;
    }
}
