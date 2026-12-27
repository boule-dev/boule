using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Boule.StandardLibrary.Compression;

/// <summary>Follows deflate.c. The Huffman codes are in DeflaterBlocks.cs.</summary>
sealed partial class Deflater : ZCodec
{
    enum Status
    {
        Start, // the header is still to be written
        Busy,
        Finished,
    }

    enum Progress
    {
        NeedMore, // input or output
        BlockDone,
        FinishStarted, // needs only more output
        FinishDone,
    }

    const int MinMatch = 3,
        MaxMatch = 258,
        MinLookahead = MaxMatch + MinMatch + 1,
        TooFar = 4096; // a match of three bytes that is farther away takes more bits than the bytes

    /// <summary>How hard each level looks for matches.</summary>
    static readonly (int Good, int Lazy, int Nice, int Chain, bool Slow)[] levels =
    [
        (0, 0, 0, 0, false),
        (4, 4, 8, 4, false),
        (4, 5, 16, 8, false),
        (4, 6, 32, 32, false),
        (4, 4, 16, 16, true),
        (8, 16, 32, 32, true),
        (8, 16, 128, 128, true),
        (8, 32, 128, 256, true),
        (32, 128, 258, 1024, true),
        (32, 258, 258, 4096, true),
    ];

    const int Filtered = 1,
        HuffmanOnly = 2,
        Rle = 3,
        Fixed = 4;

    int level,
        strategy;
    Status status;
    int wrap; // 0 nothing, 1 zlib, 2 gzip; negative once the end has been written
    int lastFlush;

    readonly int windowBits,
        windowSize,
        hashBits,
        hashShift;
    byte[] window; // twice windowSize
    ushort[] previous, // for each position in the window, the one before it with the same hash
        head; // for each hash, the last position
    int hash,
        matchLength,
        previousMatch,
        start, // of the string that is being looked at
        matchStart,
        lookahead,
        previousLength,
        blockStart,
        insert; // so many bytes before start are not in the hash table yet
    bool matchAvailable;

    byte[] pending;
    int pendingOut,
        pendingCount;
    readonly int pendingSize;

    Deflater(int level, int strategy, int wrap, int windowBits, int memoryLevel)
    {
        (this.level, this.strategy, this.wrap, this.windowBits) = (level, strategy, wrap, windowBits);
        windowSize = 1 << windowBits;
        hashBits = memoryLevel + 7;
        hashShift = (hashBits + MinMatch - 1) / MinMatch;
        // from the pool, because a short text would take longer to clear them than to compress. A power of two is what the pool gives
        window = ArrayPool<byte>.Shared.Rent(2 * windowSize);
        previous = ArrayPool<ushort>.Shared.Rent(windowSize);
        head = ArrayPool<ushort>.Shared.Rent(1 << hashBits);
        int symbols = 1 << memoryLevel + 6;
        (distances, literals) = (ArrayPool<ushort>.Shared.Rent(symbols), ArrayPool<byte>.Shared.Rent(symbols));
        pendingSize = 4 * symbols;
        pending = ArrayPool<byte>.Shared.Rent(pendingSize + 16);
        Reset();
    }

    /// <summary>Gives the memory back. After this the Deflater must not be used.</summary>
    public void Release()
    {
        foreach (var bytes in new[] { window, literals, pending })
            ArrayPool<byte>.Shared.Return(bytes);
        foreach (var numbers in new[] { previous, head, distances })
            ArrayPool<ushort>.Shared.Return(numbers);
        (window, literals, pending, previous, head, distances) = (null, null, null, null, null, null);
    }

    /// <summary>Returns null if zlib does not know these numbers.</summary>
    /// <param name="windowBits">Negative to write no header, plus 16 to write that of gzip.</param>
    public static Deflater Create(int level, int windowBits, int memoryLevel, int strategy)
    {
        if (level == -1)
            level = 6;
        int wrap = 1;
        if (windowBits < 0)
        {
            if (windowBits < -15)
                return null;
            (wrap, windowBits) = (0, -windowBits);
        }
        else if (windowBits > 15)
            (wrap, windowBits) = (2, windowBits - 16);
        if (
            memoryLevel is < 1 or > 9
            || windowBits is < 8 or > 15
            || windowBits == 8 && wrap != 1
            || level is < 0 or > 9
            || strategy is < 0 or > Fixed
        )
            return null;
        return new(level, strategy, wrap, Math.Max(windowBits, 9), memoryLevel);
    }

    public override ZResult Reset()
    {
        (TotalIn, TotalOut, Message, DataType) = (0, 0, null, 2);
        (pendingOut, pendingCount) = (0, 0);
        wrap = Math.Abs(wrap);
        status = Status.Start;
        Adler = wrap == 2 ? 0u : 1;
        lastFlush = -2;
        StartBits();

        Array.Clear(head);
        (start, blockStart, lookahead, insert, hash) = (0, 0, 0, 0, 0);
        (matchLength, previousLength, matchAvailable) = (MinMatch - 1, MinMatch - 1, false);
        return ZResult.Ok;
    }

    public override ZCodec Copy()
    {
        var c = (Deflater)MemberwiseClone();
        c.window = (byte[])window.Clone();
        c.previous = (ushort[])previous.Clone();
        c.head = (ushort[])head.Clone();
        c.pending = (byte[])pending.Clone();
        c.CopyTrees();
        return c;
    }

    public ZResult SetParameters(int level, int strategy)
    {
        if (level == -1)
            level = 6;
        if (level is < 0 or > 9 || strategy is < 0 or > Fixed)
            return ZResult.StreamError;
        if ((strategy != this.strategy || Way(level) != Way(this.level)) && lastFlush != -2)
        {
            var result = Run(ZFlush.Block);
            if (result == ZResult.StreamError)
                return result;
            if (AvailIn > 0 || start - blockStart + lookahead > 0)
                return ZResult.BufError;
        }
        if (this.level != level)
        {
            if (this.level == 0 && matches != 0)
            {
                if (matches == 1)
                    SlideHash();
                else
                    Array.Clear(head);
                matches = 0;
            }
            this.level = level;
        }
        this.strategy = strategy;
        return ZResult.Ok;

        static int Way(int level) => level == 0 ? 0 : levels[level].Slow ? 2 : 1;
    }

    public override ZResult SetDictionary(ReadOnlySpan<byte> dictionary)
    {
        int wrap = this.wrap;
        if (wrap == 2 || wrap == 1 && status != Status.Start || lookahead > 0 || wrap == 0 && start != blockStart)
            return ZResult.StreamError;
        if (wrap == 1)
            Adler = Checksum.Adler32(Adler, dictionary);
        this.wrap = 0; // the dictionary does not count for the checksum of the data
        if (dictionary.Length >= windowSize)
        {
            if (wrap == 0)
            {
                Array.Clear(head);
                (start, blockStart, insert) = (0, 0, 0);
            }
            dictionary = dictionary[^windowSize..];
        }
        var (input, next, available) = (Input, NextIn, AvailIn);
        (Input, NextIn, AvailIn) = (dictionary.ToArray(), 0, dictionary.Length);
        FillWindow();
        while (lookahead >= MinMatch)
        {
            int at = start,
                end = start + lookahead - (MinMatch - 1);
            for (; at < end; at++)
                Insert(at);
            start = at;
            lookahead = MinMatch - 1;
            FillWindow();
        }
        start += lookahead;
        blockStart = start;
        insert = lookahead;
        lookahead = 0;
        (matchLength, previousLength, matchAvailable) = (MinMatch - 1, MinMatch - 1, false);
        // as in zlib, TotalIn now counts the dictionary
        (Input, NextIn, AvailIn) = (input, next, available);
        this.wrap = wrap;
        return ZResult.Ok;
    }

    static int Rank(int flush) => flush * 2 - (flush > 4 ? 9 : 0);

    public override ZResult Run(ZFlush flush)
    {
        if (flush is < ZFlush.None or > ZFlush.Block || status == Status.Finished && flush != ZFlush.Finish)
            return Fail(ZResult.StreamError);
        if (AvailOut == 0)
            return Fail(ZResult.BufError);
        int before = lastFlush;
        lastFlush = (int)flush;
        if (pendingCount > 0)
        {
            FlushPending();
            if (AvailOut == 0)
            {
                lastFlush = -1;
                return ZResult.Ok;
            }
        }
        else if (AvailIn == 0 && Rank((int)flush) <= Rank(before) && flush != ZFlush.Finish)
            return Fail(ZResult.BufError);
        if (status == Status.Finished && AvailIn > 0)
            return Fail(ZResult.BufError);

        if (status == Status.Start)
        {
            status = Status.Busy;
            WriteHeader();
            if (pendingCount > 0)
            {
                lastFlush = -1;
                return ZResult.Ok;
            }
        }

        if (AvailIn > 0 || lookahead > 0 || flush != ZFlush.None && status != Status.Finished)
        {
            var progress =
                level == 0 ? Store(flush)
                : strategy == HuffmanOnly ? WithoutMatches(flush)
                : strategy == Rle ? Runs(flush)
                : levels[level].Slow ? Slow(flush)
                : Fast(flush);
            if (progress is Progress.FinishStarted or Progress.FinishDone)
                status = Status.Finished;
            if (progress is Progress.NeedMore or Progress.FinishStarted)
            {
                if (AvailOut == 0)
                    lastFlush = -1;
                return ZResult.Ok;
            }
            if (progress == Progress.BlockDone)
            {
                if (flush == ZFlush.Partial)
                    AlignBlock();
                else if (flush != ZFlush.Block)
                {
                    StoredBlock([], false);
                    if (flush == ZFlush.Full)
                    {
                        Array.Clear(head); // what comes can be read without what came before
                        if (lookahead == 0)
                            (start, blockStart, insert) = (0, 0, 0);
                    }
                }
                FlushPending();
                if (AvailOut == 0)
                {
                    lastFlush = -1;
                    return ZResult.Ok;
                }
            }
        }
        if (flush != ZFlush.Finish)
            return ZResult.Ok;
        if (wrap <= 0)
            return ZResult.StreamEnd;
        if (wrap == 2)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(PendingEnd, Adler);
            BinaryPrimitives.WriteUInt32LittleEndian(PendingEnd[4..], (uint)TotalIn);
            pendingCount += 8;
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(PendingEnd, Adler);
            pendingCount += 4;
        }
        FlushPending();
        wrap = -wrap;
        return pendingCount > 0 ? ZResult.Ok : ZResult.StreamEnd;
    }

    ZResult Fail(ZResult result)
    {
        Message = result == ZResult.BufError ? "buffer error" : "stream error";
        return result;
    }

    Span<byte> PendingEnd => pending.AsSpan(pendingOut + pendingCount);

    void WriteHeader()
    {
        if (wrap == 1)
        {
            int effort =
                strategy >= HuffmanOnly || level < 2 ? 0
                : level < 6 ? 1
                : level == 6 ? 2
                : 3;
            int header = 8 + (windowBits - 8 << 4) << 8 | effort << 6 | (start != 0 ? 0x20 : 0);
            header += 31 - header % 31;
            BinaryPrimitives.WriteUInt16BigEndian(PendingEnd, (ushort)header);
            pendingCount += 2;
            if (start != 0)
            {
                BinaryPrimitives.WriteUInt32BigEndian(PendingEnd, Adler);
                pendingCount += 4;
            }
            Adler = 1;
        }
        else if (wrap == 2)
        {
            byte effort = (byte)(level == 9 ? 2 : strategy >= HuffmanOnly || level < 2 ? 4 : 0);
            // the last one is the system, as zlib has it
            byte system = OperatingSystem.IsWindows() ? (byte)10 : OperatingSystem.IsMacOS() ? (byte)19 : (byte)3;
            ReadOnlySpan<byte> header = [31, 139, 8, 0, 0, 0, 0, 0, effort, system];
            header.CopyTo(PendingEnd);
            pendingCount += header.Length;
            Adler = 0;
        }
        FlushPending();
    }

    void FlushPending()
    {
        FlushBits();
        int n = Math.Min(pendingCount, AvailOut);
        if (n == 0)
            return;
        pending.AsSpan(pendingOut, n).CopyTo(Output.AsSpan(NextOut));
        Wrote(n);
        pendingOut += n;
        pendingCount -= n;
        if (pendingCount == 0)
            pendingOut = 0;
    }

    void Wrote(int n)
    {
        NextOut += n;
        AvailOut -= n;
        TotalOut += n;
    }

    int Read(Span<byte> to)
    {
        int n = Math.Min(AvailIn, to.Length);
        if (n == 0)
            return 0;
        var data = Input.AsSpan(NextIn, n);
        data.CopyTo(to);
        if (wrap == 1)
            Adler = Checksum.Adler32(Adler, data);
        else if (wrap == 2)
            Adler = Checksum.Crc32(Adler, data);
        NextIn += n;
        AvailIn -= n;
        TotalIn += n;
        return n;
    }

    // ---- the window

    void SlideHash()
    {
        Slide(head, windowSize);
        Slide(previous, windowSize);

        static void Slide(ushort[] positions, int by)
        {
            var vector = new System.Numerics.Vector<ushort>((ushort)by);
            var all = System.Runtime.InteropServices.MemoryMarshal.Cast<ushort, System.Numerics.Vector<ushort>>(positions.AsSpan());
            for (int i = 0; i < all.Length; i++)
                all[i] = System.Numerics.Vector.Max(all[i], vector) - vector;
            for (int i = all.Length * System.Numerics.Vector<ushort>.Count; i < positions.Length; i++)
                positions[i] = (ushort)Math.Max(positions[i] - by, 0);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int NextHash(int hash, byte c) => (hash << hashShift ^ c) & head.Length - 1;

    /// <summary>Adds the string at this position. Returns where the last one with the same hash is.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int Insert(int at)
    {
        hash = NextHash(hash, window[at + (MinMatch - 1)]);
        ref ushort last = ref head[hash];
        int before = last;
        previous[at & previous.Length - 1] = last;
        last = (ushort)at;
        return before;
    }

    /// <summary>Reads until there is enough to look for a match, or no more input.</summary>
    void FillWindow()
    {
        do
        {
            int room = window.Length - lookahead - start;
            if (start >= windowSize + (windowSize - MinLookahead))
            {
                window.AsSpan(windowSize, windowSize - room).CopyTo(window);
                matchStart -= windowSize;
                start -= windowSize;
                blockStart -= windowSize;
                insert = Math.Min(insert, start);
                SlideHash();
                room += windowSize;
            }
            if (AvailIn == 0)
                break;
            lookahead += Read(window.AsSpan(start + lookahead, room));
            if (lookahead + insert >= MinMatch)
            {
                int at = start - insert;
                hash = NextHash(window[at], window[at + 1]);
                while (insert > 0)
                {
                    Insert(at++);
                    insert--;
                    if (lookahead + insert < MinMatch)
                        break;
                }
            }
        } while (lookahead < MinLookahead && AvailIn > 0);
    }

    /// <summary>Sets matchStart to the longest match that is longer than previousLength, and returns its length.</summary>
    int LongestMatch(int candidate)
    {
        var (good, _, nice, chain, _) = levels[level];
        int best = previousLength;
        if (previousLength >= good)
            chain >>= 2;
        nice = Math.Min(nice, lookahead);
        int limit = Math.Max(start - (windowSize - MinLookahead), 0),
            mask = previous.Length - 1;
        var window = this.window.AsSpan();
        var previousPositions = previous;
        var scan = window.Slice(start, Math.Min(MaxMatch, lookahead));
        ushort first = BitConverter.ToUInt16(scan),
            last = End(window, start, best);
        do
        {
            if (End(window, candidate, best) != last || BitConverter.ToUInt16(window[candidate..]) != first)
                continue;
            int length = scan.CommonPrefixLength(window.Slice(candidate, scan.Length));
            if (length > best)
            {
                matchStart = candidate;
                best = length;
                if (length >= nice)
                    break;
                last = End(window, start, best);
            }
        } while ((candidate = previousPositions[candidate & mask]) > limit && --chain != 0);
        return Math.Min(best, lookahead);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ushort End(Span<byte> window, int at, int best) => BitConverter.ToUInt16(window[(at + best - 1)..]);
    }

    // ---- ways to compress

    /// <summary>Ends the block. False if the output is full; then what to return depends on whether this was the last one.</summary>
    bool FlushBlock(bool last)
    {
        WriteBlock(blockStart >= 0, start - blockStart, last);
        blockStart = start;
        FlushPending();
        return AvailOut > 0;
    }

    Progress End(ZFlush flush, int unhashed)
    {
        insert = unhashed;
        if (flush == ZFlush.Finish)
            return !FlushBlock(true) && (pendingCount > 0 || wrap != 0) ? Progress.FinishStarted : Progress.FinishDone;
        if (symbolCount > 0 && !FlushBlock(false))
            return Progress.NeedMore;
        return Progress.BlockDone;
    }

    /// <summary>Copies without compressing, straight from the input to the output if possible.</summary>
    Progress Store(ZFlush flush)
    {
        const int most = 65535;
        int least = Math.Min(pendingSize - 5, windowSize),
            have,
            left;
        bool last = false;
        int used = AvailIn;
        do
        {
            have = bitCount + 42 >> 3; // for the header
            if (AvailOut < have)
                break;
            have = AvailOut - have;
            left = start - blockStart;
            int length = (int)Math.Min(Math.Min(most, (long)left + AvailIn), have);
            bool all = length >= left && length - left == AvailIn;
            if (length < least && (length == 0 && flush != ZFlush.Finish || flush == ZFlush.None || !all))
                break;
            last = flush == ZFlush.Finish && all;
            StoredBlock([], last);
            BinaryPrimitives.WriteUInt16LittleEndian(pending.AsSpan(pendingOut + pendingCount - 4), (ushort)length);
            BinaryPrimitives.WriteUInt16LittleEndian(pending.AsSpan(pendingOut + pendingCount - 2), (ushort)~length);
            FlushPending();
            left = Math.Min(left, length);
            if (left > 0)
            {
                window.AsSpan(blockStart, left).CopyTo(Output.AsSpan(NextOut));
                Wrote(left);
                blockStart += left;
                length -= left;
            }
            if (length > 0)
            {
                Read(Output.AsSpan(NextOut, length));
                Wrote(length);
            }
        } while (!last);

        // the window gets what was copied, for later matches
        used -= AvailIn;
        if (used > 0)
        {
            if (used >= windowSize)
            {
                matches = 2; // clear the hash
                Input.AsSpan(NextIn - windowSize, windowSize).CopyTo(window);
                insert = start = windowSize;
            }
            else
            {
                if (window.Length - start <= used)
                    SlideStored();
                Input.AsSpan(NextIn - used, used).CopyTo(window.AsSpan(start));
                start += used;
                insert += Math.Min(used, windowSize - insert);
            }
            blockStart = start;
        }
        if (last)
            return Progress.FinishDone;
        if (flush is not (ZFlush.None or ZFlush.Finish) && AvailIn == 0 && start == blockStart)
            return Progress.BlockDone;

        have = window.Length - start;
        if (AvailIn > have && blockStart >= windowSize)
        {
            blockStart -= windowSize;
            SlideStored();
            have += windowSize;
        }
        have = Math.Min(have, AvailIn);
        if (have > 0)
        {
            Read(window.AsSpan(start, have));
            start += have;
            insert += Math.Min(have, windowSize - insert);
        }
        have = Math.Min(pendingSize - (bitCount + 42 >> 3), most);
        least = Math.Min(have, windowSize);
        left = start - blockStart;
        if (left >= least || (left > 0 || flush == ZFlush.Finish) && flush != ZFlush.None && AvailIn == 0 && left <= have)
        {
            int length = Math.Min(left, have);
            last = flush == ZFlush.Finish && AvailIn == 0 && length == left;
            StoredBlock(window.AsSpan(blockStart, length), last);
            blockStart += length;
            FlushPending();
        }
        return last ? Progress.FinishStarted : Progress.NeedMore;
    }

    void SlideStored()
    {
        start -= windowSize;
        window.AsSpan(windowSize, start).CopyTo(window);
        if (matches < 2)
            matches++; // the hash has to be moved or cleared
        insert = Math.Min(insert, start);
    }

    /// <summary>False if more input is needed first.</summary>
    bool Look(ZFlush flush, int needed)
    {
        if (lookahead < needed)
        {
            FillWindow();
            return lookahead >= needed || flush != ZFlush.None;
        }
        return true;
    }

    /// <summary>Takes each match at once.</summary>
    Progress Fast(ZFlush flush)
    {
        int farthest = windowSize - MinLookahead,
            mostInserted = levels[level].Lazy;
        while (true)
        {
            if (!Look(flush, MinLookahead))
                return Progress.NeedMore;
            if (lookahead == 0)
                break;
            int candidate = lookahead >= MinMatch ? Insert(start) : 0;
            if (candidate != 0 && start - candidate <= farthest)
                matchLength = LongestMatch(candidate);
            bool full;
            if (matchLength >= MinMatch)
            {
                full = AddMatch(start - matchStart, matchLength - MinMatch);
                lookahead -= matchLength;
                if (matchLength <= mostInserted && lookahead >= MinMatch)
                {
                    int end = start + matchLength;
                    while (++start < end)
                        Insert(start);
                    matchLength = 0;
                }
                else
                {
                    start += matchLength;
                    matchLength = 0;
                    hash = NextHash(window[start], window[start + 1]);
                }
            }
            else
            {
                full = AddLiteral(window[start]);
                lookahead--;
                start++;
            }
            if (full && !FlushBlock(false))
                return Progress.NeedMore;
        }
        return End(flush, Math.Min(start, MinMatch - 1));
    }

    /// <summary>Takes a match only if the next position has no longer one.</summary>
    Progress Slow(ZFlush flush)
    {
        int farthest = windowSize - MinLookahead,
            lazy = levels[level].Lazy;
        while (true)
        {
            if (!Look(flush, MinLookahead))
                return Progress.NeedMore;
            if (lookahead == 0)
                break;
            int candidate = lookahead >= MinMatch ? Insert(start) : 0;
            (previousLength, previousMatch) = (matchLength, matchStart);
            matchLength = MinMatch - 1;
            if (candidate != 0 && previousLength < lazy && start - candidate <= farthest)
            {
                matchLength = LongestMatch(candidate);
                if (matchLength <= 5 && (strategy == Filtered || matchLength == MinMatch && start - matchStart > TooFar))
                    matchLength = MinMatch - 1;
            }
            if (previousLength >= MinMatch && matchLength <= previousLength)
            {
                int last = start + lookahead - MinMatch;
                bool full = AddMatch(start - 1 - previousMatch, previousLength - MinMatch);
                lookahead -= previousLength - 1;
                int end = start + previousLength - 1;
                while (++start < end)
                    if (start <= last)
                        Insert(start);
                previousLength = 0;
                matchAvailable = false;
                matchLength = MinMatch - 1;
                if (full && !FlushBlock(false))
                    return Progress.NeedMore;
            }
            else if (matchAvailable)
            {
                if (AddLiteral(window[start - 1]))
                    FlushBlock(false);
                start++;
                lookahead--;
                if (AvailOut == 0)
                    return Progress.NeedMore;
            }
            else
            {
                matchAvailable = true;
                start++;
                lookahead--;
            }
        }
        if (matchAvailable)
        {
            AddLiteral(window[start - 1]);
            matchAvailable = false;
        }
        return End(flush, Math.Min(start, MinMatch - 1));
    }

    /// <summary>Only matches at a distance of one.</summary>
    Progress Runs(ZFlush flush)
    {
        while (true)
        {
            if (!Look(flush, MaxMatch + 1))
                return Progress.NeedMore;
            if (lookahead == 0)
                break;
            matchLength = 0;
            if (lookahead >= MinMatch && start > 0)
            {
                var scan = window.AsSpan(start, Math.Min(MaxMatch, lookahead));
                int other = scan.IndexOfAnyExcept(window[start - 1]);
                matchLength = other < 0 ? scan.Length : other;
            }
            bool full;
            if (matchLength >= MinMatch)
            {
                full = AddMatch(1, matchLength - MinMatch);
                lookahead -= matchLength;
                start += matchLength;
                matchLength = 0;
            }
            else
            {
                full = AddLiteral(window[start]);
                lookahead--;
                start++;
            }
            if (full && !FlushBlock(false))
                return Progress.NeedMore;
        }
        return End(flush, 0);
    }

    Progress WithoutMatches(ZFlush flush)
    {
        while (true)
        {
            if (!Look(flush, 1))
                return Progress.NeedMore;
            if (lookahead == 0)
                break;
            matchLength = 0;
            bool full = AddLiteral(window[start]);
            lookahead--;
            start++;
            if (full && !FlushBlock(false))
                return Progress.NeedMore;
        }
        return End(flush, 0);
    }
}
