using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Boule.StandardLibrary.Compression;

/// <summary>Follows trees.c: how the literals and matches of a block are written as Huffman codes.</summary>
partial class Deflater
{
    const int MaxBits = 15,
        Literals = 256,
        EndOfBlock = 256,
        LiteralCodes = Literals + 1 + 29,
        DistanceCodes = 30,
        LengthCodes = 19,
        HeapSize = 2 * LiteralCodes + 1;

    /// <summary>Codes for a set of symbols, or the frequencies that lead to them.</summary>
    /// <param name="extra">How many bits follow the codes from extraBase on.</param>
    /// <param name="count">The number of symbols.</param>
    sealed class Tree(int size, byte[] extra, int extraBase, int count, int longest, Tree standard)
    {
        public ushort[] Codes = new ushort[size], // or frequencies
            Lengths = new ushort[size]; // or parents
        public readonly byte[] Extra = extra;
        public readonly int ExtraBase = extraBase,
            Count = count,
            Longest = longest;
        public readonly Tree Standard = standard;
        public int Last; // the last symbol that occurs

        public Tree Copy()
        {
            var t = (Tree)MemberwiseClone();
            (t.Codes, t.Lengths) = ((ushort[])Codes.Clone(), (ushort[])Lengths.Clone());
            return t;
        }
    }

    static readonly byte[] lengthExtra = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0],
        distanceExtra = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13],
        lengthsExtra = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 3, 7],
        lengthsOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    static readonly byte[] lengthCode = new byte[256], // for a length minus 3
        distanceCode = new byte[512]; // for a distance minus 1 below 256, and from 256 on for a 128th of it
    static readonly int[] lengthBase = new int[29],
        distanceBase = new int[DistanceCodes];
    static readonly Tree standardLiterals = new(LiteralCodes + 2, lengthExtra, Literals + 1, LiteralCodes, MaxBits, null),
        standardDistances = new(DistanceCodes, distanceExtra, 0, DistanceCodes, MaxBits, null);

    static Deflater()
    {
        int at = 0;
        for (int code = 0; code < 28; code++)
        {
            lengthBase[code] = at;
            lengthCode.AsSpan(at, 1 << lengthExtra[code]).Fill((byte)code);
            at += 1 << lengthExtra[code];
        }
        lengthCode[255] = 28;
        at = 0;
        for (int code = 0; code < DistanceCodes; code++)
        {
            distanceBase[code] = at;
            int size = 1 << distanceExtra[code];
            if (code < 16)
                distanceCode.AsSpan(at, size).Fill((byte)code);
            else
                distanceCode.AsSpan(256 + (at >> 7), size >> 7).Fill((byte)code);
            at += size;
        }
        for (int n = 0; n < LiteralCodes + 2; n++)
            standardLiterals.Lengths[n] = (ushort)(n is < 144 or >= 280 ? 8 : n < 256 ? 9 : 7);
        standardDistances.Lengths.AsSpan().Fill(5);
        Span<int> counts = stackalloc int[MaxBits + 1];
        foreach (var t in new[] { standardLiterals, standardDistances })
        {
            counts.Clear();
            foreach (int length in t.Lengths)
                counts[length]++;
            GiveCodes(t, t.Codes.Length - 1, counts);
        }
    }

    Tree literalTree = new(HeapSize, lengthExtra, Literals + 1, LiteralCodes, MaxBits, standardLiterals),
        distanceTree = new(2 * DistanceCodes + 1, distanceExtra, 0, DistanceCodes, MaxBits, standardDistances),
        lengthsTree = new(2 * LengthCodes + 1, lengthsExtra, 0, LengthCodes, 7, null); // for the lengths of the codes in the other two

    // the literals and matches of this block. A literal has the distance 0
    ushort[] distances;
    byte[] literals;
    int symbolCount,
        matches;
    long bestLength, // of the block in bits, with codes of its own and with the standard ones
        standardLength;

    ulong bits; // not written yet
    int bitCount;

    int[] heap = new int[HeapSize]; // while a tree is being made
    byte[] depth = new byte[HeapSize];
    int heapLength,
        heapEnd;

    void CopyTrees()
    {
        (literalTree, distanceTree, lengthsTree) = (literalTree.Copy(), distanceTree.Copy(), lengthsTree.Copy());
        (distances, literals) = ((ushort[])distances.Clone(), (byte[])literals.Clone());
        (heap, depth) = (new int[HeapSize], new byte[HeapSize]);
    }

    void StartBits()
    {
        (bits, bitCount) = (0, 0);
        StartBlock();
    }

    void StartBlock()
    {
        literalTree.Codes.AsSpan(0, LiteralCodes).Clear();
        distanceTree.Codes.AsSpan(0, DistanceCodes).Clear();
        lengthsTree.Codes.AsSpan(0, LengthCodes).Clear();
        literalTree.Codes[EndOfBlock] = 1;
        (bestLength, standardLength, symbolCount, matches) = (0, 0, 0, 0);
    }

    // ---- bits

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Send(int value, int length)
    {
        bits |= (ulong)(uint)value << bitCount;
        bitCount += length;
        if (bitCount >= 32)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(PendingEnd, (uint)bits);
            pendingCount += 4;
            bits >>= 32;
            bitCount -= 32;
        }
    }

    void FlushBits()
    {
        for (; bitCount >= 8; bitCount -= 8)
        {
            pending[pendingOut + pendingCount++] = (byte)bits;
            bits >>= 8;
        }
    }

    /// <summary>Goes on at the start of a byte.</summary>
    void AlignBits()
    {
        if (bitCount > 0)
            bitCount = bitCount + 7 & ~7;
        FlushBits();
    }

    void StoredBlock(ReadOnlySpan<byte> data, bool last)
    {
        Send(last ? 1 : 0, 3);
        AlignBits();
        BinaryPrimitives.WriteUInt16LittleEndian(PendingEnd, (ushort)data.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(PendingEnd[2..], (ushort)~data.Length);
        pendingCount += 4;
        data.CopyTo(PendingEnd);
        pendingCount += data.Length;
    }

    /// <summary>An empty block, so that inflate can write all that it was given.</summary>
    void AlignBlock()
    {
        Send(1 << 1, 3);
        Send(standardLiterals.Codes[EndOfBlock], standardLiterals.Lengths[EndOfBlock]);
        FlushBits();
    }

    // ---- symbols

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int DistanceCode(int distance) => distance < 256 ? distanceCode[distance] : distanceCode[256 + (distance >> 7)];

    /// <summary>Returns whether the block is full.</summary>
    bool AddLiteral(byte c)
    {
        distances[symbolCount] = 0;
        literals[symbolCount++] = c;
        literalTree.Codes[c]++;
        return symbolCount == literals.Length - 1;
    }

    /// <summary>Returns whether the block is full.</summary>
    /// <param name="length">Minus 3.</param>
    bool AddMatch(int distance, int length)
    {
        distances[symbolCount] = (ushort)distance;
        literals[symbolCount++] = (byte)length;
        literalTree.Codes[lengthCode[length] + Literals + 1]++;
        distanceTree.Codes[DistanceCode(distance - 1)]++;
        return symbolCount == literals.Length - 1;
    }

    /// <param name="stored">Whether the window still has the data.</param>
    void WriteBlock(bool stored, int length, bool last)
    {
        if (DataType == 2)
            DataType = FindDataType();
        MakeTree(literalTree);
        MakeTree(distanceTree);
        CountLengths(literalTree);
        CountLengths(distanceTree);
        MakeTree(lengthsTree);
        int lastLength = LengthCodes - 1;
        while (lastLength >= 3 && lengthsTree.Lengths[lengthsOrder[lastLength]] == 0)
            lastLength--;
        bestLength += 3 * (lastLength + 1) + 5 + 5 + 4;
        long best = bestLength + 3 + 7 >> 3,
            standard = standardLength + 3 + 7 >> 3;
        if (standard <= best || strategy == Fixed)
            best = standard;

        if (stored && length + 4 <= best)
            StoredBlock(window.AsSpan(blockStart, length), last);
        else if (standard == best)
        {
            Send((1 << 1) + (last ? 1 : 0), 3);
            WriteSymbols(standardLiterals, standardDistances);
        }
        else
        {
            Send((2 << 1) + (last ? 1 : 0), 3);
            Send(literalTree.Last + 1 - 257, 5);
            Send(distanceTree.Last, 5);
            Send(lastLength + 1 - 4, 4);
            for (int i = 0; i <= lastLength; i++)
                Send(lengthsTree.Lengths[lengthsOrder[i]], 3);
            SendLengths(literalTree);
            SendLengths(distanceTree);
            WriteSymbols(literalTree, distanceTree);
        }
        StartBlock();
        if (last)
            AlignBits();
    }

    void WriteSymbols(Tree literalTree, Tree distanceTree)
    {
        for (int i = 0; i < symbolCount; i++)
        {
            int distance = distances[i],
                c = literals[i];
            if (distance == 0)
            {
                Send(literalTree.Codes[c], literalTree.Lengths[c]);
                continue;
            }
            int code = lengthCode[c];
            Send(literalTree.Codes[code + Literals + 1], literalTree.Lengths[code + Literals + 1]);
            if (lengthExtra[code] is > 0 and var extra)
                Send(c - lengthBase[code], extra);
            code = DistanceCode(--distance);
            Send(distanceTree.Codes[code], distanceTree.Lengths[code]);
            if (distanceExtra[code] is > 0 and var more)
                Send(distance - distanceBase[code], more);
        }
        Send(literalTree.Codes[EndOfBlock], literalTree.Lengths[EndOfBlock]);
    }

    /// <summary>0 for binary data, 1 for text.</summary>
    int FindDataType()
    {
        var seen = literalTree.Codes;
        for (int c = 0; c < 32; c++)
            if ((0xF3FFC07F >> c & 1) != 0 && seen[c] != 0)
                return 0;
        return seen[9] != 0 || seen[10] != 0 || seen[13] != 0 || seen.AsSpan(32, Literals - 32).ContainsAnyExcept((ushort)0) ? 1 : 0;
    }

    // ---- trees

    static void GiveCodes(Tree t, int last, ReadOnlySpan<int> counts)
    {
        Span<int> next = stackalloc int[MaxBits + 1];
        int code = 0;
        for (int length = 1; length <= MaxBits; length++)
            next[length] = code = code + counts[length - 1] << 1;
        for (int n = 0; n <= last; n++)
        {
            int length = t.Lengths[n];
            if (length == 0)
                continue;
            int from = next[length]++,
                reversed = 0;
            for (int i = 0; i < length; i++)
                reversed |= (from >> i & 1) << length - 1 - i;
            t.Codes[n] = (ushort)reversed;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool Smaller(ushort[] frequencies, int n, int m) =>
        frequencies[n] < frequencies[m] || frequencies[n] == frequencies[m] && depth[n] <= depth[m];

    void MoveDown(ushort[] frequencies, int at)
    {
        int moving = heap[at];
        for (int child = at << 1; child <= heapLength; child <<= 1)
        {
            if (child < heapLength && Smaller(frequencies, heap[child + 1], heap[child]))
                child++;
            if (Smaller(frequencies, moving, heap[child]))
                break;
            heap[at] = heap[child];
            at = child;
        }
        heap[at] = moving;
    }

    /// <summary>Turns the frequencies into lengths and codes, and adds up the size of the block.</summary>
    void MakeTree(Tree t)
    {
        var frequencies = t.Codes;
        int last = -1;
        (heapLength, heapEnd) = (0, HeapSize);
        for (int n = 0; n < t.Count; n++)
            if (frequencies[n] != 0)
            {
                heap[++heapLength] = last = n;
                depth[n] = 0;
            }
            else
                t.Lengths[n] = 0;
        // there must be at least two codes
        while (heapLength < 2)
        {
            int n = heap[++heapLength] = last < 2 ? ++last : 0;
            frequencies[n] = 1;
            depth[n] = 0;
            bestLength--;
            if (t.Standard != null)
                standardLength -= t.Standard.Lengths[n];
        }
        t.Last = last;
        for (int n = heapLength / 2; n >= 1; n--)
            MoveDown(frequencies, n);

        int node = t.Count;
        do
        {
            int n = heap[1];
            heap[1] = heap[heapLength--];
            MoveDown(frequencies, 1);
            int m = heap[1];
            heap[--heapEnd] = n;
            heap[--heapEnd] = m;
            frequencies[node] = (ushort)(frequencies[n] + frequencies[m]);
            depth[node] = (byte)(Math.Max(depth[n], depth[m]) + 1);
            t.Lengths[n] = t.Lengths[m] = (ushort)node;
            heap[1] = node++;
            MoveDown(frequencies, 1);
        } while (heapLength >= 2);
        heap[--heapEnd] = heap[1];

        Span<int> counts = stackalloc int[MaxBits + 1];
        counts.Clear();
        GiveLengths(t, counts);
        GiveCodes(t, last, counts);
    }

    void GiveLengths(Tree t, Span<int> counts)
    {
        int tooLong = 0;
        t.Lengths[heap[heapEnd]] = 0; // the root
        int h;
        for (h = heapEnd + 1; h < HeapSize; h++)
        {
            int n = heap[h],
                length = t.Lengths[t.Lengths[n]] + 1;
            if (length > t.Longest)
            {
                length = t.Longest;
                tooLong++;
            }
            t.Lengths[n] = (ushort)length;
            if (n > t.Last)
                continue; // not a leaf
            counts[length]++;
            int extra = n >= t.ExtraBase ? t.Extra[n - t.ExtraBase] : 0;
            long frequency = t.Codes[n];
            bestLength += frequency * (length + extra);
            if (t.Standard != null)
                standardLength += frequency * (t.Standard.Lengths[n] + extra);
        }
        if (tooLong == 0)
            return;
        do
        {
            int length = t.Longest - 1;
            while (counts[length] == 0)
                length--;
            counts[length]--;
            counts[length + 1] += 2;
            counts[t.Longest]--;
            tooLong -= 2;
        } while (tooLong > 0);
        for (int length = t.Longest; length != 0; length--)
            for (int n = counts[length]; n != 0; )
            {
                int m = heap[--h];
                if (m > t.Last)
                    continue;
                if (t.Lengths[m] != length)
                {
                    bestLength += (length - t.Lengths[m]) * (long)t.Codes[m];
                    t.Lengths[m] = (ushort)length;
                }
                n--;
            }
    }

    /// <summary>The lengths of the codes are written with codes too: 16 repeats the last one, 17 and 18 stand for zeros.</summary>
    void CountLengths(Tree t)
    {
        t.Lengths[t.Last + 1] = ushort.MaxValue;
        foreach (var (symbol, count) in LengthsOf(t))
            lengthsTree.Codes[symbol] += (ushort)(symbol < 16 ? count : 1);
    }

    void SendLengths(Tree t)
    {
        foreach (var (symbol, count) in LengthsOf(t))
            if (symbol < 16)
                for (int i = 0; i < count; i++)
                    Send(lengthsTree.Codes[symbol], lengthsTree.Lengths[symbol]);
            else
            {
                Send(lengthsTree.Codes[symbol], lengthsTree.Lengths[symbol]);
                Send(count - (symbol == 18 ? 11 : 3), lengthsExtra[symbol]);
            }
    }

    static IEnumerable<(int Symbol, int Count)> LengthsOf(Tree t)
    {
        int before = -1,
            next = t.Lengths[0],
            count = 0,
            most = next == 0 ? 138 : 7,
            least = next == 0 ? 3 : 4;
        for (int n = 0; n <= t.Last; n++)
        {
            int length = next;
            next = t.Lengths[n + 1];
            if (++count < most && length == next)
                continue;
            if (count < least)
                yield return (length, count);
            else if (length != 0)
            {
                if (length != before)
                {
                    yield return (length, 1);
                    count--;
                }
                yield return (16, count);
            }
            else
                yield return (count <= 10 ? 17 : 18, count);
            count = 0;
            before = length;
            (most, least) =
                next == 0 ? (138, 3)
                : length == next ? (6, 3)
                : (7, 4);
        }
    }
}
