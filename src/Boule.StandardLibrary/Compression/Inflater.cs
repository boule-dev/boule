using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Boule.StandardLibrary.Compression;

/// <summary>Follows inflate.c, inftrees.c and inffast.c. It stops wherever the input ends or the output is full, and goes on from there.</summary>
sealed class Inflater : ZCodec
{
    enum Mode
    {
        Header,
        GzipFlags,
        GzipTime,
        GzipSystem,
        GzipExtraLength,
        GzipExtra,
        GzipName,
        GzipComment,
        GzipCrc,
        DictionaryId,
        Dictionary,
        Block,
        BlockAtOnce, // even if inflate is to stop at blocks
        Stored,
        CopyStarts,
        Copy,
        Table,
        LengthLengths,
        CodeLengths,
        SymbolsStart,
        Symbol,
        LengthExtra,
        Distance,
        DistanceExtra,
        Match,
        Literal,
        Check,
        Length,
        Done,
        Bad,
        Sync,
    }

    /// <summary>
    /// An entry of a decoding table. Op is 0 for a literal; 16 plus the number of extra bits for a length or distance; 64 for a code that
    /// does not exist; 96 for the end of the block; otherwise the number of bits that index the table at Value.
    /// </summary>
    readonly record struct Code(byte Op, byte Bits, ushort Value);

    enum Kind
    {
        CodeLengths,
        Literals,
        Distances,
    }

    const int MostEntries = 854 + 594;

    static readonly ushort[] lengthBase =
        [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258, 0, 0],
        distanceBase =
        [
            1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769,
            1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577, 0, 0,
        ];
    static readonly byte[] lengthOp =
        [16, 16, 16, 16, 16, 16, 16, 16, 17, 17, 17, 17, 18, 18, 18, 18, 19, 19, 19, 19, 20, 20, 20, 20, 21, 21, 21, 21, 16, 64, 64],
        distanceOp =
        [
            16, 16, 16, 16, 17, 17, 18, 18, 19, 19, 20, 20, 21, 21, 22, 22, 23, 23, 24, 24,
            25, 25, 26, 26, 27, 27, 28, 28, 29, 29, 64, 64,
        ],
        lengthsOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    static readonly Code[] fixedLiterals = new Code[512],
        fixedDistances = new Code[32];

    static Inflater()
    {
        var lengths = new ushort[288];
        for (int n = 0; n < 288; n++)
            lengths[n] = (ushort)(n is < 144 or >= 280 ? 8 : n < 256 ? 9 : 7);
        int bits = 9,
            at = 0;
        MakeTable(Kind.Literals, lengths, fixedLiterals, ref at, ref bits);
        bits = 5;
        at = 0;
        MakeTable(Kind.Distances, Enumerable.Repeat((ushort)5, 32).ToArray(), fixedDistances, ref at, ref bits);
    }

    Mode mode;
    bool last; // block
    readonly int givenWrap,
        givenBits;
    int wrap; // bits: 1 for zlib, 2 for gzip, 4 to compare the checksum
    bool haveDictionary;
    int flags; // of gzip; 0 for zlib, -1 before the header
    uint check;
    uint total; // output, modulo 2**32

    int windowBits; // 0 to take what the header says
    byte[] window;
    int windowSize, // 0 until it is used
        windowHave,
        windowNext;

    ulong hold; // input bits that were read but not used yet
    int bits;

    int length, // or a literal, or how much is left to copy
        offset,
        extra;
    Code[] literalCodes,
        distanceCodes,
        table = new Code[MostEntries];
    int literalStart, // index of the table
        distanceStart,
        literalBits,
        distanceBits;
    int literalCount,
        distanceCount,
        lengthCount,
        have; // lengths that were read, or bytes of a marker that were found
    ushort[] lengths = new ushort[320];

    Inflater(int wrap, int windowBits)
    {
        (givenWrap, givenBits) = (wrap, windowBits);
        Adler = 0; // and it stays so without a header
        Reset();
    }

    /// <summary>Returns null if zlib does not know this number.</summary>
    /// <param name="windowBits">Negative if there is no header, plus 16 for that of gzip, plus 32 for either.</param>
    public static Inflater Create(int windowBits)
    {
        int wrap = 0;
        if (windowBits < 0)
        {
            if (windowBits < -15)
                return null;
            windowBits = -windowBits;
        }
        else
        {
            wrap = (windowBits >> 4) + 5;
            if (windowBits < 48)
                windowBits &= 15;
        }
        return windowBits != 0 && windowBits is < 8 or > 15 ? null : new(wrap, windowBits);
    }

    public override ZResult Reset()
    {
        if (windowBits != givenBits)
            window = null;
        (windowBits, wrap) = (givenBits, givenWrap);
        (windowSize, windowHave, windowNext) = (0, 0, 0);
        (TotalIn, TotalOut, total, Message, DataType) = (0, 0, 0, null, 0);
        if (wrap != 0)
            Adler = (uint)wrap & 1;
        (mode, last, haveDictionary, flags) = (Mode.Header, false, false, -1);
        (hold, bits) = (0, 0);
        return ZResult.Ok;
    }

    public override ZCodec Copy()
    {
        var c = (Inflater)MemberwiseClone();
        c.window = (byte[])window?.Clone();
        c.table = (Code[])table.Clone();
        if (literalCodes == table)
            c.literalCodes = c.table;
        if (distanceCodes == table)
            c.distanceCodes = c.table;
        c.lengths = (ushort[])lengths.Clone();
        return c;
    }

    public override ZResult SetDictionary(ReadOnlySpan<byte> dictionary)
    {
        if (wrap != 0 && mode != Mode.Dictionary)
            return ZResult.StreamError;
        if (mode == Mode.Dictionary && Checksum.Adler32(1, dictionary) != check)
            return ZResult.DataError;
        UpdateWindow(dictionary);
        haveDictionary = true;
        return ZResult.Ok;
    }

    /// <summary>Looks for the marker that a full flush writes, 00 00 FF FF, and goes on after it.</summary>
    public ZResult Synchronize()
    {
        if (AvailIn == 0 && bits < 8)
            return ZResult.BufError;
        if (mode != Mode.Sync)
        {
            mode = Mode.Sync;
            DropToByte();
            Span<byte> held = stackalloc byte[8];
            int n = 0;
            for (; bits >= 8; bits -= 8)
            {
                held[n++] = (byte)hold;
                hold >>= 8;
            }
            have = 0;
            Search(held[..n]);
        }
        int skipped = Search(Input.AsSpan(NextIn, AvailIn));
        AvailIn -= skipped;
        NextIn += skipped;
        TotalIn += skipped;
        if (have != 4)
            return ZResult.DataError;
        var (wasFlags, totalIn, totalOut) = (flags, TotalIn, TotalOut);
        Reset();
        (flags, TotalIn, TotalOut) = (wasFlags, totalIn, totalOut);
        wrap = flags == -1 ? 0 : wrap & ~4; // the checksum cannot be right any more
        if (windowBits == 0)
            (window, windowBits) = (null, 15);
        mode = Mode.Block;
        return ZResult.Ok;

        int Search(ReadOnlySpan<byte> data)
        {
            int next = 0;
            for (; next < data.Length && have < 4; next++)
                if (data[next] == (have < 2 ? 0 : 0xFF))
                    have++;
                else
                    have = data[next] != 0 ? 0 : 4 - have;
            return next;
        }
    }

    public bool AtSyncPoint => mode == Mode.Stored && bits == 0;

    void DropToByte()
    {
        hold >>= bits & 7;
        bits -= bits & 7;
    }

    /// <summary>Keeps the last output, for matches in what comes next.</summary>
    void UpdateWindow(ReadOnlySpan<byte> output)
    {
        window ??= new byte[1 << windowBits];
        if (windowSize == 0)
            (windowSize, windowNext, windowHave) = (window.Length, 0, 0);
        if (output.Length >= windowSize)
        {
            output[^windowSize..].CopyTo(window);
            (windowNext, windowHave) = (0, windowSize);
            return;
        }
        int first = Math.Min(windowSize - windowNext, output.Length);
        output[..first].CopyTo(window.AsSpan(windowNext));
        output[first..].CopyTo(window);
        windowNext = (windowNext + output.Length) % windowSize;
        windowHave = Math.Min(windowHave + output.Length, windowSize);
    }

    uint Sum(uint sum, ReadOnlySpan<byte> data) => flags != 0 ? Checksum.Crc32(sum, data) : Checksum.Adler32(sum, data);

    /// <summary>Reads until there are n bits. False if the input ends before.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool Need(int n)
    {
        while (bits < n)
        {
            if (AvailIn == 0)
                return false;
            hold += (ulong)Input[NextIn++] << bits;
            AvailIn--;
            bits += 8;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int Peek(int n) => (int)hold & (1 << n) - 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Drop(int n)
    {
        hold >>= n;
        bits -= n;
    }

    int Take(int n)
    {
        int x = Peek(n);
        Drop(n);
        return x;
    }

    void DropAll() => (hold, bits) = (0, 0);

    /// <summary>The checksum of the gzip header, if it has one.</summary>
    void AddToHeaderSum(ReadOnlySpan<byte> data)
    {
        if ((flags & 0x200) != 0 && (wrap & 4) != 0)
            check = Checksum.Crc32(check, data);
    }

    void EndHeaderField(int bytes, Mode next)
    {
        Span<byte> field = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(field, hold);
        AddToHeaderSum(field[..bytes]);
        DropAll();
        mode = next;
    }

    /// <summary>Skips a text in the header that ends with a zero. False if the input ends before.</summary>
    bool SkipText()
    {
        var rest = Input.AsSpan(NextIn, AvailIn);
        int end = rest.IndexOf((byte)0);
        int n = end < 0 ? rest.Length : end + 1;
        AddToHeaderSum(rest[..n]);
        NextIn += n;
        AvailIn -= n;
        return end >= 0;
    }

    void Fail(string message) => (Message, mode) = (message, Mode.Bad);

    /// <summary>Reads the next code. False if the input ends before.</summary>
    bool Next(Code[] codes, int start, int indexBits, out Code code)
    {
        while ((code = codes[start + Peek(indexBits)]).Bits > bits)
            if (!Need(bits + 1))
                return false;
        if (code.Op != 0 && (code.Op & 0xF0) == 0)
        {
            var first = code;
            while (first.Bits + (code = codes[start + first.Value + (Peek(first.Bits + first.Op) >> first.Bits)]).Bits > bits)
                if (!Need(bits + 1))
                    return false;
            Drop(first.Bits);
        }
        Drop(code.Bits);
        return true;
    }

    public override ZResult Run(ZFlush flush)
    {
        int inputBefore = AvailIn,
            outputBefore = AvailOut,
            outputStart = NextOut; // of what the checksum does not count yet
        if (mode == Mode.Block)
            mode = Mode.BlockAtOnce;
        var result = ZResult.Ok;
        while (true)
            switch (mode)
            {
                case Mode.Header:
                    if (wrap == 0)
                    {
                        mode = Mode.BlockAtOnce;
                        break;
                    }
                    if (!Need(16))
                        goto Leave;
                    if ((wrap & 2) != 0 && hold == 0x8B1F)
                    {
                        if (windowBits == 0)
                            windowBits = 15;
                        check = Checksum.Crc32(0, [0x1F, 0x8B]);
                        DropAll();
                        mode = Mode.GzipFlags;
                        break;
                    }
                    if ((wrap & 1) == 0 || ((Peek(8) << 8) + (int)(hold >> 8)) % 31 != 0)
                    {
                        Fail("incorrect header check");
                        break;
                    }
                    if (Peek(4) != 8)
                    {
                        Fail("unknown compression method");
                        break;
                    }
                    Drop(4);
                    int size = Peek(4) + 8;
                    if (size > 15 || windowBits != 0 && size > windowBits)
                    {
                        Fail("invalid window size");
                        break;
                    }
                    if (windowBits == 0)
                        windowBits = size;
                    flags = 0;
                    Adler = check = 1;
                    mode = (hold & 0x200) != 0 ? Mode.DictionaryId : Mode.Block;
                    DropAll();
                    break;
                case Mode.GzipFlags:
                    if (!Need(16))
                        goto Leave;
                    flags = (int)hold;
                    if ((flags & 0xFF) != 8)
                        Fail("unknown compression method");
                    else if ((flags & 0xE000) != 0)
                        Fail("unknown header flags set");
                    else
                        EndHeaderField(2, Mode.GzipTime);
                    break;
                case Mode.GzipTime:
                    if (!Need(32))
                        goto Leave;
                    EndHeaderField(4, Mode.GzipSystem);
                    break;
                case Mode.GzipSystem:
                    if (!Need(16))
                        goto Leave;
                    EndHeaderField(2, Mode.GzipExtraLength);
                    break;
                case Mode.GzipExtraLength:
                    length = 0;
                    if ((flags & 0x400) != 0)
                    {
                        if (!Need(16))
                            goto Leave;
                        length = (int)hold;
                        EndHeaderField(2, Mode.GzipExtra);
                    }
                    mode = Mode.GzipExtra;
                    break;
                case Mode.GzipExtra:
                    int skipped = Math.Min(length, AvailIn);
                    AddToHeaderSum(Input.AsSpan(NextIn, skipped));
                    AvailIn -= skipped;
                    NextIn += skipped;
                    length -= skipped;
                    if (length > 0)
                        goto Leave;
                    mode = Mode.GzipName;
                    break;
                case Mode.GzipName:
                    if ((flags & 0x800) != 0 && !SkipText())
                        goto Leave;
                    mode = Mode.GzipComment;
                    break;
                case Mode.GzipComment:
                    if ((flags & 0x1000) != 0 && !SkipText())
                        goto Leave;
                    mode = Mode.GzipCrc;
                    break;
                case Mode.GzipCrc:
                    if ((flags & 0x200) != 0)
                    {
                        if (!Need(16))
                            goto Leave;
                        if ((wrap & 4) != 0 && hold != (check & 0xFFFF))
                        {
                            Fail("header crc mismatch");
                            break;
                        }
                        DropAll();
                    }
                    Adler = check = 0;
                    mode = Mode.Block;
                    break;
                case Mode.DictionaryId:
                    if (!Need(32))
                        goto Leave;
                    Adler = check = BinaryPrimitives.ReverseEndianness((uint)hold);
                    DropAll();
                    mode = Mode.Dictionary;
                    break;
                case Mode.Dictionary:
                    if (!haveDictionary)
                    {
                        TotalIn += inputBefore - AvailIn;
                        return ZResult.NeedDict;
                    }
                    Adler = check = 1;
                    mode = Mode.Block;
                    break;

                case Mode.Block:
                    if (flush is ZFlush.Block or ZFlush.Trees)
                        goto Leave;
                    goto case Mode.BlockAtOnce;
                case Mode.BlockAtOnce:
                    if (last)
                    {
                        DropToByte();
                        mode = Mode.Check;
                        break;
                    }
                    if (!Need(3))
                        goto Leave;
                    last = Take(1) != 0;
                    switch (Take(2))
                    {
                        case 0:
                            mode = Mode.Stored;
                            break;
                        case 1:
                            (literalCodes, literalStart, literalBits) = (fixedLiterals, 0, 9);
                            (distanceCodes, distanceStart, distanceBits) = (fixedDistances, 0, 5);
                            mode = Mode.SymbolsStart;
                            if (flush == ZFlush.Trees)
                                goto Leave;
                            break;
                        case 2:
                            mode = Mode.Table;
                            break;
                        default:
                            Fail("invalid block type");
                            break;
                    }
                    break;
                case Mode.Stored:
                    DropToByte();
                    if (!Need(32))
                        goto Leave;
                    if ((hold & 0xFFFF) != (hold >> 16 ^ 0xFFFF))
                    {
                        Fail("invalid stored block lengths");
                        break;
                    }
                    length = (int)hold & 0xFFFF;
                    DropAll();
                    mode = Mode.CopyStarts;
                    if (flush == ZFlush.Trees)
                        goto Leave;
                    break;
                case Mode.CopyStarts:
                    mode = Mode.Copy;
                    break;
                case Mode.Copy:
                    if (length == 0)
                    {
                        mode = Mode.Block;
                        break;
                    }
                    int copied = Math.Min(length, Math.Min(AvailIn, AvailOut));
                    if (copied == 0)
                        goto Leave;
                    Input.AsSpan(NextIn, copied).CopyTo(Output.AsSpan(NextOut));
                    AvailIn -= copied;
                    NextIn += copied;
                    AvailOut -= copied;
                    NextOut += copied;
                    length -= copied;
                    break;

                case Mode.Table:
                    if (!Need(14))
                        goto Leave;
                    literalCount = Take(5) + 257;
                    distanceCount = Take(5) + 1;
                    lengthCount = Take(4) + 4;
                    if (literalCount > 286 || distanceCount > 30)
                    {
                        Fail("too many length or distance symbols");
                        break;
                    }
                    have = 0;
                    mode = Mode.LengthLengths;
                    break;
                case Mode.LengthLengths:
                    while (have < lengthCount)
                    {
                        if (!Need(3))
                            goto Leave;
                        lengths[lengthsOrder[have++]] = (ushort)Take(3);
                    }
                    while (have < 19)
                        lengths[lengthsOrder[have++]] = 0;
                    int next = 0;
                    literalBits = 7;
                    (literalCodes, literalStart) = (table, 0);
                    if (!MakeTable(Kind.CodeLengths, lengths.AsSpan(0, 19), table, ref next, ref literalBits))
                    {
                        Fail("invalid code lengths set");
                        break;
                    }
                    have = 0;
                    mode = Mode.CodeLengths;
                    break;
                case Mode.CodeLengths:
                    if (!ReadCodeLengths())
                        goto Leave;
                    if (mode == Mode.Bad)
                        break;
                    if (lengths[256] == 0)
                    {
                        Fail("invalid code -- missing end-of-block");
                        break;
                    }
                    next = 0;
                    literalBits = 9;
                    (literalCodes, literalStart) = (table, 0);
                    if (!MakeTable(Kind.Literals, lengths.AsSpan(0, literalCount), table, ref next, ref literalBits))
                    {
                        Fail("invalid literal/lengths set");
                        break;
                    }
                    distanceBits = 6;
                    (distanceCodes, distanceStart) = (table, next);
                    if (!MakeTable(Kind.Distances, lengths.AsSpan(literalCount, distanceCount), table, ref next, ref distanceBits))
                    {
                        Fail("invalid distances set");
                        break;
                    }
                    mode = Mode.SymbolsStart;
                    if (flush == ZFlush.Trees)
                        goto Leave;
                    break;

                case Mode.SymbolsStart:
                    mode = Mode.Symbol;
                    break;
                case Mode.Symbol:
                    if (AvailIn >= 8 && AvailOut >= 258 && bits < 8)
                    {
                        RunFast(outputBefore);
                        break;
                    }
                    if (!Next(literalCodes, literalStart, literalBits, out var code))
                        goto Leave;
                    length = code.Value;
                    if (code.Op == 0)
                        mode = Mode.Literal;
                    else if ((code.Op & 32) != 0)
                        mode = Mode.Block;
                    else if ((code.Op & 64) != 0)
                        Fail("invalid literal/length code");
                    else
                        (extra, mode) = (code.Op & 15, Mode.LengthExtra);
                    break;
                case Mode.LengthExtra:
                    if (!Need(extra))
                        goto Leave;
                    length += Take(extra);
                    mode = Mode.Distance;
                    break;
                case Mode.Distance:
                    if (!Next(distanceCodes, distanceStart, distanceBits, out code))
                        goto Leave;
                    if ((code.Op & 64) != 0)
                    {
                        Fail("invalid distance code");
                        break;
                    }
                    (offset, extra, mode) = (code.Value, code.Op & 15, Mode.DistanceExtra);
                    break;
                case Mode.DistanceExtra:
                    if (!Need(extra))
                        goto Leave;
                    offset += Take(extra);
                    mode = Mode.Match;
                    break;
                case Mode.Match:
                    if (AvailOut == 0)
                        goto Leave;
                    int written = outputBefore - AvailOut,
                        part = Math.Min(length, AvailOut);
                    if (offset > written)
                    {
                        int back = offset - written; // so far before the output, that is, in the window
                        if (back > windowHave)
                        {
                            Fail("invalid distance too far back");
                            break;
                        }
                        int from = windowNext - back;
                        if (from < 0)
                        {
                            from += windowSize;
                            back = windowSize - from;
                        }
                        part = Math.Min(part, back);
                        window.AsSpan(from, part).CopyTo(Output.AsSpan(NextOut));
                    }
                    else
                        CopyMatch(Output, NextOut, offset, part);
                    AvailOut -= part;
                    NextOut += part;
                    length -= part;
                    if (length == 0)
                        mode = Mode.Symbol;
                    break;
                case Mode.Literal:
                    if (AvailOut == 0)
                        goto Leave;
                    Output[NextOut++] = (byte)length;
                    AvailOut--;
                    mode = Mode.Symbol;
                    break;

                case Mode.Check:
                    if (wrap != 0)
                    {
                        if (!Need(32))
                            goto Leave;
                        CountOutput();
                        if ((wrap & 4) != 0 && (flags != 0 ? (uint)hold : BinaryPrimitives.ReverseEndianness((uint)hold)) != check)
                        {
                            Fail("incorrect data check");
                            break;
                        }
                        DropAll();
                    }
                    mode = Mode.Length;
                    break;
                case Mode.Length:
                    if (wrap != 0 && flags != 0)
                    {
                        if (!Need(32))
                            goto Leave;
                        if ((wrap & 4) != 0 && (uint)hold != total)
                        {
                            Fail("incorrect length check");
                            break;
                        }
                        DropAll();
                    }
                    mode = Mode.Done;
                    break;
                case Mode.Done:
                    result = ZResult.StreamEnd;
                    goto Leave;
                case Mode.Bad:
                    result = ZResult.DataError;
                    goto Leave;
                default:
                    return ZResult.StreamError;
            }

        Leave:
        if (
            windowSize != 0
            || outputBefore != AvailOut && mode < Mode.Bad && (mode < Mode.Check || flush != ZFlush.Finish)
        )
            UpdateWindow(Output.AsSpan(outputStart, NextOut - outputStart));
        int read = inputBefore - AvailIn;
        TotalIn += read;
        CountOutput();
        DataType = bits + (last ? 64 : 0) + (mode == Mode.Block ? 128 : 0) + (mode is Mode.SymbolsStart or Mode.CopyStarts ? 256 : 0);
        if ((read == 0 && outputBefore == AvailOut || flush == ZFlush.Finish) && result == ZResult.Ok)
            result = ZResult.BufError;
        return result;

        void CountOutput()
        {
            int n = NextOut - outputStart;
            TotalOut += n;
            total += (uint)n;
            if ((wrap & 4) != 0 && n > 0)
                Adler = check = Sum(check, Output.AsSpan(outputStart, n));
            outputStart = NextOut;
        }
    }

    /// <summary>The lengths of the codes for literals and distances, which are written with codes too. False if the input ends before.</summary>
    bool ReadCodeLengths()
    {
        while (have < literalCount + distanceCount)
        {
            Code code;
            while ((code = literalCodes[literalStart + Peek(literalBits)]).Bits > bits)
                if (!Need(bits + 1))
                    return false;
            if (code.Value < 16)
            {
                Drop(code.Bits);
                lengths[have++] = code.Value;
                continue;
            }
            var (size, least) =
                code.Value == 16 ? (2, 3)
                : code.Value == 17 ? (3, 3)
                : (7, 11);
            if (!Need(code.Bits + size))
                return false;
            Drop(code.Bits);
            if (code.Value == 16 && have == 0)
            {
                Fail("invalid bit length repeat");
                return true;
            }
            ushort repeated = code.Value == 16 ? lengths[have - 1] : (ushort)0;
            int times = least + Take(size);
            if (have + times > literalCount + distanceCount)
            {
                Fail("invalid bit length repeat");
                return true;
            }
            lengths.AsSpan(have, times).Fill(repeated);
            have += times;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void CopyMatch(Span<byte> output, int at, int distance, int length)
    {
        if (distance >= length)
            output.Slice(at - distance, length).CopyTo(output[at..]);
        else if (distance == 1)
            output.Slice(at, length).Fill(output[at - 1]);
        else
        {
            // what is there already repeats
            var to = output.Slice(at - distance, distance + length);
            for (int done = distance; done < to.Length; done *= 2)
                to[..Math.Min(done, to.Length - done)].CopyTo(to[done..]);
        }
    }

    /// <summary>Decodes without asking each time whether there is enough input and output.</summary>
    /// <param name="outputBefore">How much room there was when Run began.</param>
    void RunFast(int outputBefore)
    {
        var input = Input.AsSpan(0, NextIn + AvailIn);
        var output = Output.AsSpan(0, NextOut + AvailOut);
        int at = NextIn,
            lastAt = input.Length - 8,
            to = NextOut,
            first = NextOut + AvailOut - outputBefore,
            lastTo = output.Length - 258;
        var hold = this.hold;
        int bits = this.bits;
        var codes = literalCodes.AsSpan(literalStart);
        var distances = distanceCodes.AsSpan(distanceStart);
        int mask = (1 << literalBits) - 1,
            distanceMask = (1 << distanceBits) - 1;
        do
        {
            // a length and a distance take up to 48 bits
            hold |= BinaryPrimitives.ReadUInt64LittleEndian(input[at..]) << bits;
            at += 63 - bits >> 3;
            bits |= 56;
            var code = codes[(int)hold & mask];
            if (code.Op == 0)
            {
                hold >>= code.Bits;
                bits -= code.Bits;
                output[to++] = (byte)code.Value;
                code = codes[(int)hold & mask];
                if (code.Op == 0)
                {
                    hold >>= code.Bits;
                    bits -= code.Bits;
                    output[to++] = (byte)code.Value;
                    continue; // there may not be enough bits for a length now
                }
                continue;
            }
            if ((code.Op & 0xF0) == 0)
            {
                hold >>= code.Bits;
                bits -= code.Bits;
                code = codes[code.Value + ((int)hold & (1 << code.Op) - 1)];
            }
            hold >>= code.Bits;
            bits -= code.Bits;
            if (code.Op == 0)
            {
                output[to++] = (byte)code.Value;
                continue;
            }
            if ((code.Op & 64) != 0)
            {
                if ((code.Op & 32) != 0)
                    mode = Mode.Block;
                else
                    Fail("invalid literal/length code");
                break;
            }
            int extra = code.Op & 15,
                length = code.Value + ((int)hold & (1 << extra) - 1);
            hold >>= extra;
            bits -= extra;

            code = distances[(int)hold & distanceMask];
            if ((code.Op & 0xF0) == 0)
            {
                hold >>= code.Bits;
                bits -= code.Bits;
                code = distances[code.Value + ((int)hold & (1 << code.Op) - 1)];
            }
            hold >>= code.Bits;
            bits -= code.Bits;
            if ((code.Op & 64) != 0)
            {
                Fail("invalid distance code");
                break;
            }
            extra = code.Op & 15;
            int distance = code.Value + ((int)hold & (1 << extra) - 1);
            hold >>= extra;
            bits -= extra;

            int before = distance - (to - first);
            if (before > 0)
            {
                // it starts in the window
                if (before > windowHave)
                {
                    Fail("invalid distance too far back");
                    break;
                }
                int from = windowNext - before;
                if (from < 0)
                {
                    int end = Math.Min(-from, length);
                    window.AsSpan(windowSize + from, end).CopyTo(output[to..]);
                    to += end;
                    length -= end;
                    before -= end;
                    from = 0;
                }
                int some = Math.Min(before, length);
                window.AsSpan(from, some).CopyTo(output[to..]);
                to += some;
                length -= some;
                if (length == 0)
                    continue;
            }
            CopyMatch(output, to, distance, length);
            to += length;
        } while (at <= lastAt && to <= lastTo);

        at -= bits >> 3; // give back what was not used
        bits &= 7;
        this.bits = bits;
        this.hold = hold & (1ul << bits) - 1;
        AvailIn = input.Length - at;
        NextIn = at;
        AvailOut = output.Length - to;
        NextOut = to;
    }

    // ---- tables

    /// <summary>
    /// Makes a table for these lengths of codes: the first bits are an index, and longer codes go on in a table after it. Returns false if
    /// the lengths do not go together.
    /// </summary>
    /// <param name="at">Where to put it; afterwards, its end.</param>
    /// <param name="bits">How many bits the index should have; afterwards, how many it has.</param>
    static bool MakeTable(Kind kind, ReadOnlySpan<ushort> lengths, Code[] to, ref int at, ref int bits)
    {
        Span<int> counts = stackalloc int[16];
        counts.Clear();
        foreach (int n in lengths)
            counts[n]++;
        int longest = 15;
        while (longest > 0 && counts[longest] == 0)
            longest--;
        if (longest == 0)
        {
            // no code: an error only if one is used
            to[at++] = new(64, 1, 0);
            to[at++] = new(64, 1, 0);
            bits = 1;
            return true;
        }
        int shortest = 1;
        while (shortest < longest && counts[shortest] == 0)
            shortest++;
        int root = Math.Clamp(bits, shortest, longest);
        int left = 1;
        for (int n = 1; n <= 15; n++)
        {
            left = (left << 1) - counts[n];
            if (left < 0)
                return false; // too many
        }
        if (left > 0 && (kind == Kind.CodeLengths || longest != 1))
            return false; // too few

        Span<int> offsets = stackalloc int[16];
        offsets[1] = 0;
        for (int n = 1; n < 15; n++)
            offsets[n + 1] = offsets[n] + counts[n];
        Span<ushort> sorted = stackalloc ushort[320];
        for (int symbol = 0; symbol < lengths.Length; symbol++)
            if (lengths[symbol] != 0)
                sorted[offsets[lengths[symbol]]++] = (ushort)symbol;

        int match =
            kind == Kind.CodeLengths ? 20
            : kind == Kind.Literals ? 257
            : 0;
        int huffman = 0, // the code, starting with its last bit
            length = shortest,
            table = at,
            indexBits = root,
            drop = 0, // bits that led to this table
            low = -1,
            used = 1 << root,
            mask = used - 1;
        for (int i = 0; ; )
        {
            int symbol = sorted[i];
            Code here =
                symbol + 1 < match ? new(0, (byte)(length - drop), (ushort)symbol)
                : symbol < match ? new(96, (byte)(length - drop), 0)
                : kind == Kind.Literals ? new(lengthOp[symbol - match], (byte)(length - drop), lengthBase[symbol - match])
                : new(distanceOp[symbol], (byte)(length - drop), distanceBase[symbol]);
            int size = 1 << indexBits;
            for (int n = huffman >> drop; n < size; n += 1 << length - drop)
                to[table + n] = here;

            int step = 1 << length - 1;
            while ((huffman & step) != 0)
                step >>= 1;
            huffman = step == 0 ? 0 : (huffman & step - 1) + step;
            i++;
            if (--counts[length] == 0)
            {
                if (length == longest)
                    break;
                length = lengths[sorted[i]];
            }
            if (length > root && (huffman & mask) != low)
            {
                if (drop == 0)
                    drop = root;
                table += size;
                indexBits = length - drop;
                left = 1 << indexBits;
                while (indexBits + drop < longest)
                {
                    left -= counts[indexBits + drop];
                    if (left <= 0)
                        break;
                    indexBits++;
                    left <<= 1;
                }
                used += 1 << indexBits;
                low = huffman & mask;
                to[at + low] = new((byte)indexBits, (byte)root, (ushort)(table - at));
            }
        }
        if (huffman != 0)
            to[table + huffman] = new(64, (byte)(length - drop), 0); // there is only one code
        at += used;
        bits = root;
        return true;
    }
}
