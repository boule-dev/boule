using System.Buffers.Binary;
using System.Numerics;

namespace Boule.StandardLibrary;

/// <summary>RIPEMD-160, by its description of 1996 (Dobbertin, Bosselaers, Preneel).</summary>
sealed class RipeMD160 : Hashing
{
    const int Block = 64;

    // which word of the block each of the 80 steps adds, and by how much it rotates, for the left and the right line
    static ReadOnlySpan<byte> LeftWords =>
        [
            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
            7, 4, 13, 1, 10, 6, 15, 3, 12, 0, 9, 5, 2, 14, 11, 8,
            3, 10, 14, 4, 9, 15, 8, 1, 2, 7, 0, 6, 13, 11, 5, 12,
            1, 9, 11, 10, 0, 8, 12, 4, 13, 3, 7, 15, 14, 5, 6, 2,
            4, 0, 5, 9, 7, 12, 2, 10, 14, 1, 3, 8, 11, 6, 15, 13,
        ];

    static ReadOnlySpan<byte> RightWords =>
        [
            5, 14, 7, 0, 9, 2, 11, 4, 13, 6, 15, 8, 1, 10, 3, 12,
            6, 11, 3, 7, 0, 13, 5, 10, 14, 15, 8, 12, 4, 9, 1, 2,
            15, 5, 1, 3, 7, 14, 6, 9, 11, 8, 12, 2, 10, 0, 4, 13,
            8, 6, 4, 1, 3, 11, 15, 0, 5, 12, 2, 13, 9, 7, 10, 14,
            12, 15, 10, 4, 1, 5, 8, 7, 6, 2, 13, 14, 0, 3, 9, 11,
        ];

    static ReadOnlySpan<byte> LeftShifts =>
        [
            11, 14, 15, 12, 5, 8, 7, 9, 11, 13, 14, 15, 6, 7, 9, 8,
            7, 6, 8, 13, 11, 9, 7, 15, 7, 12, 15, 9, 11, 7, 13, 12,
            11, 13, 6, 7, 14, 9, 13, 15, 14, 8, 13, 6, 5, 12, 7, 5,
            11, 12, 14, 15, 14, 15, 9, 8, 9, 14, 5, 6, 8, 6, 5, 12,
            9, 15, 5, 11, 6, 8, 13, 12, 5, 12, 13, 14, 11, 8, 5, 6,
        ];

    static ReadOnlySpan<byte> RightShifts =>
        [
            8, 9, 9, 11, 13, 15, 15, 5, 7, 7, 8, 11, 14, 14, 12, 6,
            9, 13, 15, 7, 12, 8, 9, 11, 7, 7, 12, 7, 6, 15, 13, 11,
            9, 7, 15, 11, 8, 6, 6, 14, 12, 13, 5, 14, 13, 13, 7, 5,
            15, 5, 8, 11, 14, 14, 6, 14, 6, 9, 12, 9, 12, 5, 15, 8,
            8, 5, 12, 9, 12, 5, 14, 6, 8, 13, 6, 5, 15, 13, 11, 11,
        ];

    static ReadOnlySpan<uint> LeftConstants => [0, 0x5a827999, 0x6ed9eba1, 0x8f1bbcdc, 0xa953fd4e];

    static ReadOnlySpan<uint> RightConstants => [0x50a28be6, 0x5c4dd124, 0x6d703ef3, 0x7a6d76e9, 0];

    uint[] state = Start();
    readonly byte[] waiting = new byte[Block]; // the start of a block
    long total; // bytes

    static uint[] Start() => [0x67452301, 0xefcdab89, 0x98badcfe, 0x10325476, 0xc3d2e1f0];

    public override int Length => 20;

    public override int BlockLength => Block;

    public override void Add(ReadOnlySpan<byte> bytes)
    {
        int have = (int)(total % Block);
        total += bytes.Length;
        if (have + bytes.Length < Block)
        {
            bytes.CopyTo(waiting.AsSpan(have));
            return;
        }
        if (have > 0)
        {
            bytes[..(Block - have)].CopyTo(waiting.AsSpan(have));
            bytes = bytes[(Block - have)..];
            Mix(waiting);
        }
        for (; bytes.Length >= Block; bytes = bytes[Block..])
            Mix(bytes);
        bytes.CopyTo(waiting);
    }

    public override byte[] Finish()
    {
        long bits = total * 8;
        int have = (int)(total % Block);
        var end = new byte[(have < 56 ? 56 : 120) - have + 8];
        end[0] = 0x80;
        BinaryPrimitives.WriteInt64LittleEndian(end.AsSpan(end.Length - 8), bits);
        Add(end);
        var result = new byte[Length];
        for (int i = 0; i < state.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4 * i), state[i]);
        state = Start();
        total = 0;
        return result;
    }

    public override Hashing Copy()
    {
        var copy = new RipeMD160 { state = [.. state], total = total };
        waiting.CopyTo(copy.waiting, 0);
        return copy;
    }

    void Mix(ReadOnlySpan<byte> block)
    {
        Span<uint> words = stackalloc uint[16];
        for (int i = 0; i < words.Length; i++)
            words[i] = BinaryPrimitives.ReadUInt32LittleEndian(block[(4 * i)..]);
        var (a, b, c, d, e) = Line(words, LeftWords, LeftShifts, LeftConstants, right: false);
        var (f, g, h, i2, j) = Line(words, RightWords, RightShifts, RightConstants, right: true);
        (state[0], state[1], state[2], state[3], state[4]) = (
            state[1] + c + i2,
            state[2] + d + j,
            state[3] + e + f,
            state[4] + a + g,
            state[0] + b + h
        );
    }

    (uint, uint, uint, uint, uint) Line(
        ReadOnlySpan<uint> words,
        ReadOnlySpan<byte> order,
        ReadOnlySpan<byte> shifts,
        ReadOnlySpan<uint> constants,
        bool right
    )
    {
        var (a, b, c, d, e) = (state[0], state[1], state[2], state[3], state[4]);
        for (int i = 0; i < 80; i++)
        {
            int round = i / 16;
            uint mixed = (right ? 4 - round : round) switch
            {
                0 => b ^ c ^ d,
                1 => (b & c) | (~b & d),
                2 => (b | ~c) ^ d,
                3 => (b & d) | (c & ~d),
                _ => b ^ (c | ~d),
            };
            uint next = BitOperations.RotateLeft(a + mixed + words[order[i]] + constants[round], shifts[i]) + e;
            (a, e, d, c, b) = (e, d, BitOperations.RotateLeft(c, 10), b, next);
        }
        return (a, b, c, d, e);
    }
}
