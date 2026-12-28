using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Boule.StandardLibrary.Compression;

namespace Boule.StandardLibrary;

/// <summary>
/// BLAKE3 with its usual 32 bytes, by its specification. The data is cut into chunks, which are the leaves of a binary tree. Each node gives a value of 8
/// words, and the root gives the result.
/// </summary>
sealed class Blake3 : Hashing
{
    const int Block = 64,
        Chunk = 1024,
        Words = 8,
        Lanes = 8; // chunks that are mixed at once

    [Flags]
    enum Kind : uint
    {
        ChunkStart = 1,
        ChunkEnd = 2,
        Parent = 4,
        Root = 8,
    }

    static ReadOnlySpan<uint> Start => [0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19];

    // which word of the block each of the 7 rounds adds
    static ReadOnlySpan<byte> Order =>
        [
            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
            2, 6, 3, 10, 7, 0, 4, 13, 1, 11, 12, 5, 9, 14, 15, 8,
            3, 4, 10, 12, 13, 2, 7, 14, 6, 5, 9, 0, 11, 15, 8, 1,
            10, 7, 12, 9, 14, 3, 13, 15, 4, 0, 11, 2, 5, 8, 1, 6,
            12, 13, 9, 11, 15, 10, 14, 8, 7, 2, 5, 3, 0, 1, 6, 4,
            9, 14, 11, 5, 8, 12, 15, 1, 13, 3, 0, 10, 2, 6, 4, 7,
            11, 15, 5, 0, 1, 9, 8, 6, 14, 10, 2, 12, 3, 4, 7, 13,
        ];

    // of the chunk that is not complete
    readonly uint[] value = Start.ToArray();
    readonly byte[] waiting = new byte[Block]; // the last block, also if it is full, because the end of a chunk is marked
    int filled;
    int blocks; // before that one
    long chunks; // before this one

    // of the subtrees on the left that have no partner yet, the largest first. Each has as many chunks as one of the bits of `chunks`
    readonly uint[] subtrees = new uint[Words * 54];
    int depth;

    public override int Length => 32;

    public override int BlockLength => Block;

    public override void Add(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            if (filled == Block)
            {
                if ((blocks + 1) * Block == Chunk)
                    EndChunk();
                else
                {
                    Compress(value, waiting, chunks, Block, blocks == 0 ? Kind.ChunkStart : 0, value);
                    blocks++;
                    filled = 0;
                }
            }
            // the last chunk has to wait, since it may be the root
            if (filled == 0 && blocks == 0 && bytes.Length > Lanes * Chunk && Vector256.IsHardwareAccelerated)
            {
                AddChunks(bytes[..(Lanes * Chunk)]);
                bytes = bytes[(Lanes * Chunk)..];
                continue;
            }
            int n = Math.Min(Block - filled, bytes.Length);
            bytes[..n].CopyTo(waiting.AsSpan(filled));
            filled += n;
            bytes = bytes[n..];
        }
    }

    void EndChunk()
    {
        Compress(value, waiting, chunks, Block, Kind.ChunkEnd, value);
        AddSubtree();
        blocks = filled = 0;
    }

    /// <summary>Puts the value of a complete chunk into the tree.</summary>
    void AddSubtree()
    {
        chunks++;
        // two subtrees of the same size become one
        Span<uint> pair = stackalloc uint[2 * Words];
        for (long n = chunks; (n & 1) == 0; n >>= 1)
        {
            depth--;
            Pair(depth, value, pair);
            Compress(Start, MemoryMarshal.AsBytes(pair), 0, Block, Kind.Parent, value);
        }
        value.CopyTo(subtrees, depth++ * Words);
        Start.CopyTo(value);
    }

    /// <summary>Several complete chunks at once: each vector has the same word of all of them.</summary>
    void AddChunks(ReadOnlySpan<byte> bytes)
    {
        Span<Vector256<uint>> values = stackalloc Vector256<uint>[Words];
        Span<Vector256<uint>> m = stackalloc Vector256<uint>[16];
        Span<Vector256<uint>> v = stackalloc Vector256<uint>[16];
        for (int i = 0; i < Words; i++)
            values[i] = Vector256.Create(Start[i]);
        // the numbers of the chunks, of which the upper halves may differ
        var low = Vector256.Create((uint)chunks) + Vector256<uint>.Indices;
        var high = Vector256.Create((uint)(chunks >> 32)) - Vector256.LessThan(low, Vector256.Create((uint)chunks));
        var words = MemoryMarshal.Cast<byte, uint>(bytes);
        for (int at = 0; at < Chunk / 4; at += m.Length)
        {
            for (int i = 0; i < m.Length; i++)
            {
                int k = at + i;
                const int next = Chunk / 4;
                m[i] = Vector256.Create(
                    words[k],
                    words[k + next],
                    words[k + 2 * next],
                    words[k + 3 * next],
                    words[k + 4 * next],
                    words[k + 5 * next],
                    words[k + 6 * next],
                    words[k + 7 * next]
                );
            }
            values.CopyTo(v);
            for (int i = 0; i < 4; i++)
                v[8 + i] = Vector256.Create(Start[i]);
            v[12] = low;
            v[13] = high;
            v[14] = Vector256.Create((uint)Block);
            v[15] = Vector256.Create((uint)((at == 0 ? Kind.ChunkStart : 0) | (at == Chunk / 4 - m.Length ? Kind.ChunkEnd : 0)));
            for (var order = Order; !order.IsEmpty; order = order[16..])
            {
                for (int i = 0; i < 4; i++)
                    Mix(ref v[i], ref v[4 + i], ref v[8 + i], ref v[12 + i], m[order[2 * i]], m[order[2 * i + 1]]);
                for (int i = 0; i < 4; i++)
                    Mix(ref v[i], ref v[4 + (i + 1) % 4], ref v[8 + (i + 2) % 4], ref v[12 + (i + 3) % 4], m[order[8 + 2 * i]], m[order[9 + 2 * i]]);
            }
            for (int i = 0; i < Words; i++)
                values[i] = v[i] ^ v[i + Words];
        }
        for (int lane = 0; lane < Lanes; lane++)
        {
            for (int i = 0; i < Words; i++)
                value[i] = values[i][lane];
            AddSubtree();
        }
    }

    /// <summary>The block of a parent node.</summary>
    void Pair(int left, ReadOnlySpan<uint> right, Span<uint> pair)
    {
        subtrees.AsSpan(left * Words, Words).CopyTo(pair);
        right[..Words].CopyTo(pair[Words..]);
    }

    public override byte[] Finish()
    {
        waiting.AsSpan(filled).Clear();
        var kind = Kind.ChunkEnd | (blocks == 0 ? Kind.ChunkStart : 0);
        Compress(value, waiting, chunks, filled, depth == 0 ? kind | Kind.Root : kind, value);
        Span<uint> pair = stackalloc uint[2 * Words];
        while (depth > 0)
        {
            depth--;
            Pair(depth, value, pair);
            Compress(Start, MemoryMarshal.AsBytes(pair), 0, Block, depth == 0 ? Kind.Parent | Kind.Root : Kind.Parent, value);
        }
        var result = new byte[Length];
        for (int i = 0; i < Words; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4 * i), value[i]);
        Start.CopyTo(value);
        blocks = filled = 0;
        chunks = 0;
        return result;
    }

    public override Hashing Copy()
    {
        var copy = new Blake3
        {
            filled = filled,
            blocks = blocks,
            chunks = chunks,
            depth = depth,
        };
        value.CopyTo(copy.value, 0);
        waiting.CopyTo(copy.waiting, 0);
        subtrees.AsSpan(0, depth * Words).CopyTo(copy.subtrees);
        return copy;
    }

    /// <summary>Mixes a block into a value. The state is a square of 4 x 4 words, and each vector is a row of it.</summary>
    static void Compress(ReadOnlySpan<uint> value, ReadOnlySpan<byte> block, long chunk, int length, Kind kind, Span<uint> result)
    {
        Span<uint> m = stackalloc uint[16];
        for (int i = 0; i < m.Length; i++)
            m[i] = BinaryPrimitives.ReadUInt32LittleEndian(block[(4 * i)..]);
        var a = Vector128.Create(value);
        var b = Vector128.Create(value[4..]);
        var c = Vector128.Create(Start);
        var d = Vector128.Create((uint)chunk, (uint)(chunk >> 32), (uint)length, (uint)kind);
        for (var order = Order; !order.IsEmpty; order = order[16..])
        {
            // the columns, then the diagonals, which are moved into the columns for that
            Mix(ref a, ref b, ref c, ref d, Four(m, order), Four(m, order[1..]));
            b = Vector128.Shuffle(b, Vector128.Create(1u, 2, 3, 0));
            c = Vector128.Shuffle(c, Vector128.Create(2u, 3, 0, 1));
            d = Vector128.Shuffle(d, Vector128.Create(3u, 0, 1, 2));
            Mix(ref a, ref b, ref c, ref d, Four(m, order[8..]), Four(m, order[9..]));
            b = Vector128.Shuffle(b, Vector128.Create(3u, 0, 1, 2));
            c = Vector128.Shuffle(c, Vector128.Create(2u, 3, 0, 1));
            d = Vector128.Shuffle(d, Vector128.Create(1u, 2, 3, 0));
        }
        (a ^ c).CopyTo(result);
        (b ^ d).CopyTo(result[4..]);
    }

    static Vector128<uint> Four(ReadOnlySpan<uint> m, ReadOnlySpan<byte> order) => Vector128.Create(m[order[0]], m[order[2]], m[order[4]], m[order[6]]);

    static void Mix(ref Vector128<uint> a, ref Vector128<uint> b, ref Vector128<uint> c, ref Vector128<uint> d, Vector128<uint> x, Vector128<uint> y)
    {
        a += b + x;
        d = Rotate(d ^ a, 16);
        c += d;
        b = Rotate(b ^ c, 12);
        a += b + y;
        d = Rotate(d ^ a, 8);
        c += d;
        b = Rotate(b ^ c, 7);
    }

    static Vector128<uint> Rotate(Vector128<uint> x, int right) => x >>> right | x << (32 - right);

    static void Mix(ref Vector256<uint> a, ref Vector256<uint> b, ref Vector256<uint> c, ref Vector256<uint> d, Vector256<uint> x, Vector256<uint> y)
    {
        a += b + x;
        d = Rotate(d ^ a, 16);
        c += d;
        b = Rotate(b ^ c, 12);
        a += b + y;
        d = Rotate(d ^ a, 8);
        c += d;
        b = Rotate(b ^ c, 7);
    }

    static Vector256<uint> Rotate(Vector256<uint> x, int right) => x >>> right | x << (32 - right);
}

/// <summary>The checksum of gzip and PNG, with the highest byte first</summary>
sealed class Crc32Hashing : Hashing
{
    uint sum;

    public override int Length => 4;

    public override int BlockLength => 8;

    public override void Add(ReadOnlySpan<byte> bytes) => sum = Checksum.Crc32(sum, bytes);

    public override byte[] Finish()
    {
        var result = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(result, sum);
        sum = 0;
        return result;
    }

    public override Hashing Copy() => new Crc32Hashing { sum = sum };
}
