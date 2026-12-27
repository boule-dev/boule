using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text;

namespace Boule.Runtime;

/// <summary>
/// One direct conversion between two encodings, or a decorator such as crlf_newline, whose source is "". The tables are CRuby's own:
/// tools/generate-transcoders.rb makes Transcoders.bin and describes it. Nothing is read before the first conversion, and then only
/// the tables that it needs.
/// </summary>
sealed class Transcoder
{
    public enum Compatibility
    {
        Converter, // ASCII compatible on both sides
        Decoder, // from an encoding that is not
        Encoder, // to an encoding that is not
    }

    /// <summary>The tables of one file in enc/trans. Several transcoders share them.</summary>
    public sealed class Tables(string name, int offset, int packed, int byteCount, int wordCount)
    {
        public readonly string Name = name;

        /// <summary>Where a function of this file goes on in the tables.</summary>
        public readonly Dictionary<string, uint> Constants = [];

        sealed record Loaded(byte[] Bytes, uint[] Words);

        Loaded loaded;

        // two threads may both load it, which gives the same
        public (byte[] Bytes, uint[] Words) Content
        {
            get
            {
                var l = Volatile.Read(ref loaded);
                if (l == null)
                    Volatile.Write(ref loaded, l = Load());
                return (l.Bytes, l.Words);
            }
        }

        Loaded Load()
        {
            using var file = Open();
            file.Position = tablesStart + offset;
            var some = new byte[packed];
            file.ReadExactly(some);
            using var all = new DeflateStream(new MemoryStream(some), CompressionMode.Decompress);
            var bytes = new byte[byteCount];
            all.ReadExactly(bytes);
            var planes = new byte[wordCount * 4];
            all.ReadExactly(planes);
            var words = new uint[wordCount];
            for (int i = 0; i < words.Length; i++)
                words[i] =
                    planes[i]
                    | (uint)planes[wordCount + i] << 8
                    | (uint)planes[2 * wordCount + i] << 16
                    | (uint)planes[3 * wordCount + i] << 24;
            return new(bytes, words);
        }
    }

    public readonly string Source,
        Destination;
    public readonly Tables File;
    public readonly uint Start; // the first table
    public readonly int Unit, // the input comes in units of so many bytes
        MaxOutput;
    public readonly Compatibility Type;

    /// <summary>Names of the functions in C that make the output, choose the next table, and end the output.</summary>
    public readonly string Output,
        OutputWithInfo,
        Choose,
        Finish;

    Transcoder(Tables file, string[] fields)
    {
        File = file;
        (Source, Destination) = (fields[0] == "-" ? "" : fields[0], fields[1]);
        Start = uint.Parse(fields[2]);
        Unit = int.Parse(fields[3]);
        MaxOutput = int.Parse(fields[5]);
        Type = (Compatibility)int.Parse(fields[6]);
        foreach (var function in fields.AsSpan(7))
            if (function.StartsWith("fun_sio"))
                OutputWithInfo = function;
            else if (function.StartsWith("fun_si"))
                Choose = function;
            else if (function.StartsWith("fun_so"))
                Output = function;
            else
                Finish = function;
    }

    public bool IsDecorator => Source == "";

    static Stream Open() => typeof(Transcoder).Assembly.GetManifestResourceStream("Transcoders.bin");

    static int tablesStart;

    /// <summary>From the source to the destinations, in the order of CRuby, which decides between paths of the same length.</summary>
    static Dictionary<string, List<Transcoder>> all;

    static Dictionary<string, List<Transcoder>> All
    {
        get
        {
            var known = Volatile.Read(ref all);
            if (known != null)
                return known;
            using var file = Open();
            var length = new byte[4];
            file.ReadExactly(length);
            var index = new byte[BinaryPrimitives.ReadInt32LittleEndian(length)];
            file.ReadExactly(index);
            tablesStart = 4 + index.Length;
            known = new(StringComparer.OrdinalIgnoreCase);
            Tables tables = null;
            foreach (var line in Encoding.ASCII.GetString(index).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.Split(' ');
                if (fields[0] == "file")
                {
                    tables = new(fields[1], int.Parse(fields[2]), int.Parse(fields[3]), int.Parse(fields[4]), int.Parse(fields[5]));
                    foreach (var constant in fields.AsSpan(6))
                        tables.Constants[constant[..constant.IndexOf('=')]] = uint.Parse(constant.AsSpan(constant.IndexOf('=') + 1));
                    continue;
                }
                var one = new Transcoder(tables, fields);
                if (!known.TryGetValue(one.Source, out var from))
                    known[one.Source] = from = [];
                from.Add(one);
            }
            Volatile.Write(ref all, known);
            return known;
        }
    }

    /// <summary>The direct conversion, or null.</summary>
    public static Transcoder Find(string from, string to)
    {
        if (All.TryGetValue(from, out var some))
            foreach (var one in some)
                if (one.Destination.Equals(to, StringComparison.OrdinalIgnoreCase))
                    return one;
        return null;
    }

    static readonly ConcurrentDictionary<(string, string), Transcoder[]> paths = new();

    /// <summary>The shortest way from one encoding to another, or null if there is none or they are the same.</summary>
    public static Transcoder[] Path(string from, string to) => paths.TryGetValue((from, to), out var known) ? known : Search(from, to);

    static Transcoder[] Search(string from, string to)
    {
        if (from.Equals(to, StringComparison.OrdinalIgnoreCase))
            return null;
        var reached = new Dictionary<string, Transcoder>(StringComparer.OrdinalIgnoreCase) { [from] = null };
        var next = new Queue<string>([from]);
        while (next.TryDequeue(out var at))
        {
            if (Find(at, to) is { } last)
            {
                var path = new List<Transcoder>();
                for (var step = last; step != null; step = reached[step.Source])
                    path.Insert(0, step);
                Transcoder[] found = [.. path];
                if (found[0].Source == from && last.Destination == to)
                    paths[(from, to)] = found; // but not for every other way to write the names
                return found;
            }
            if (All.TryGetValue(at, out var some))
                foreach (var one in some)
                    if (reached.TryAdd(one.Destination, one))
                        next.Enqueue(one.Destination);
        }
        return null;
    }

    /// <summary>The encoding in which text is handled that belongs to one that is not ASCII compatible, or null.</summary>
    public static string AsciiCompatibleName(string name) =>
        All.TryGetValue(name, out var some) && some is [{ IsDecorator: false, Type: Compatibility.Decoder } only] ? only.Destination : null;
}

/// <summary>What stopped a conversion. The names are those of the symbols in Ruby.</summary>
enum ConversionResult
{
    invalid_byte_sequence,
    undefined_conversion,
    destination_buffer_full,
    source_buffer_empty,
    finished,
    after_output,
    incomplete_input,
}

[Flags]
enum ConversionFlags
{
    InvalidMask = 0x0F,
    InvalidReplace = 0x02,
    UndefMask = 0xF0,
    UndefReplace = 0x20,
    UndefHexCharref = 0x30,
    ErrorMask = 0xFF,
    UniversalNewline = 0x100,
    CrlfNewline = 0x1000,
    CrNewline = 0x2000,
    LfNewline = 0x4000,
    XmlText = 0x8000,
    XmlAttrContent = 0x10000,
    XmlAttrQuote = 0x100000,
    NewlineMask = UniversalNewline | CrlfNewline | CrNewline | LfNewline,
    DecoratorMask = NewlineMask | XmlText | XmlAttrContent | XmlAttrQuote,

    // for a single call
    PartialInput = 0x20000,
    AfterOutput = 0x40000,
}

/// <summary>
/// A conversion with one transcoder, which can stop and go on anywhere: transcode_restartable0 in CRuby's transcode.c. Its SUSPEND
/// is a jump to Stop here, with the step to go on with.
/// </summary>
sealed class TranscoderRun
{
    enum Step
    {
        Next, // character
        More, // bytes of the same character
        Invalid,
        Function, // that makes output
        Emit,
        Finish,
        Finished,
    }

    // the kinds of table entries, see transcode_data.h
    const uint Same = 0x01, One = 0x02, Two = 0x03, Three = 0x05, Four = 0x06, Invalid = 0x07, Undefined = 0x09, Nothing = 0x0A,
        Choice = 0x0D, Made = 0x0F, Text = 0x11, Gb4 = 0x12, MadeWithInfo = 0x13;

    public readonly Transcoder Transcoder;
    readonly byte[] bytes;
    readonly uint[] words;
    readonly TranscoderState state;

    Step step;
    bool finishing;
    uint table,
        info;

    /// <summary>The bytes of a character that is not complete or wrong, then those that are to be read again.</summary>
    public readonly byte[] Read = new byte[16];
    public int Recognized,
        ReadAgain;

    byte[] output = new byte[16];
    int emitted,
        length;

    public TranscoderRun(Transcoder t)
    {
        Transcoder = t;
        (bytes, words) = t.File.Content;
        if (t.Output != null || t.Choose != null)
            state = new(t, bytes, words);
    }

    public ConversionResult Convert(byte[] input, ref int inputAt, int inputEnd, byte[] to, ref int toAt, int toEnd, ConversionFlags flags)
    {
        if (ReadAgain > 0)
        {
            var again = Read.AsSpan(Recognized, ReadAgain).ToArray();
            int at = 0;
            ReadAgain = 0;
            var result = Go(again, ref at, again.Length, to, ref toAt, toEnd, flags | ConversionFlags.PartialInput);
            if (result != ConversionResult.source_buffer_empty)
            {
                again.AsSpan(at).CopyTo(Read.AsSpan(Recognized + ReadAgain));
                ReadAgain += again.Length - at;
                return result;
            }
        }
        return Go(input, ref inputAt, inputEnd, to, ref toAt, toEnd, flags);
    }

    ConversionResult Go(byte[] input, ref int inputAt, int inputEnd, byte[] to, ref int toAt, int toEnd, ConversionFlags flags)
    {
        bool partial = (flags & ConversionFlags.PartialInput) != 0,
            afterOutput = (flags & ConversionFlags.AfterOutput) != 0;
        var (bytes, words) = (this.bytes, this.words);
        int p = inputAt,
            start = p, // of the character, or of the part of it in this input
            o = toAt,
            again = 0;
        ConversionResult result;
        byte b;
        switch (step)
        {
            case Step.More:
                goto More;
            case Step.Invalid:
                goto Wrong;
            case Step.Function:
                goto Function;
            case Step.Emit:
                goto Emit;
            case Step.Finish:
                goto Finish;
            case Step.Finished:
                goto Finished;
        }

        Next:
        start = p;
        Recognized = 0;
        table = Transcoder.Start;
        if (afterOutput && toAt != o)
        {
            (result, step) = (ConversionResult.after_output, Step.Next);
            goto Stop;
        }
        if (p >= inputEnd)
        {
            if (!partial)
                goto Finish;
            (result, step) = (ConversionResult.source_buffer_empty, Step.Next);
            goto Stop;
        }
        b = input[p++];

        Follow:
        {
            uint range = words[table >> 2],
                infos = words[(table >> 2) + 1];
            byte min = bytes[range];
            info = b < min || b > bytes[range + 1] ? Invalid : words[(infos >> 2) + bytes[range + 2 + b - min]];
        }

        Handle:
        switch (info & 0x1F)
        {
            case Same:
                if (p - start == 1 && Recognized == 0 && o < toEnd)
                {
                    to[o++] = input[start];
                    goto Next;
                }
                length = Recognized + p - start;
                Character(input, start, p).CopyTo(output);
                goto Output;
            case Nothing:
                goto Next;
            case One:
                output[0] = (byte)(info >> 8);
                length = 1;
                goto Output;
            case Two:
                output[0] = (byte)(info >> 8);
                output[1] = (byte)(info >> 16);
                length = 2;
                goto Output;
            case Three:
                output[0] = (byte)(info >> 8);
                output[1] = (byte)(info >> 16);
                output[2] = (byte)(info >> 24);
                length = 3;
                goto Output;
            case Four:
                output[0] = (byte)(info >> 5 & 0x07 | 0xF0);
                output[1] = (byte)(info >> 8);
                output[2] = (byte)(info >> 16);
                output[3] = (byte)(info >> 24);
                length = 4;
                goto Output;
            case Gb4:
                output[0] = (byte)(info >> 8);
                output[1] = (byte)(info >> 24 & 0x0F | 0x30);
                output[2] = (byte)(info >> 16);
                output[3] = (byte)(info >> 28 & 0x0F | 0x30);
                length = 4;
                goto Output;
            case Text:
                length = bytes[info >> 6] + 4;
                if (output.Length < length)
                    output = new byte[length];
                bytes.AsSpan((int)(info >> 6) + 1, length).CopyTo(output);
                goto Output;
            case Choice:
                info = state.Choose(Character(input, start, p));
                goto Handle;
            case Made:
            case MadeWithInfo:
                goto Function;
            case Invalid:
                goto Wrong;
            case Undefined:
                (result, step) = (ConversionResult.undefined_conversion, Step.Next);
                goto Stop;
            default:
                if ((info & 3) != 0)
                    throw new InvalidDataException("unknown transcoding instruction");
                goto More;
        }

        More:
        if (afterOutput && toAt != o)
        {
            (result, step) = (ConversionResult.after_output, Step.More);
            goto Stop;
        }
        if (p >= inputEnd)
        {
            (result, step) = partial ? (ConversionResult.source_buffer_empty, Step.More) : (ConversionResult.incomplete_input, Step.Next);
            goto Stop;
        }
        b = input[p++];
        table = info;
        goto Follow;

        Function:
        if (o >= toEnd)
        {
            (result, step) = (ConversionResult.destination_buffer_full, Step.Function);
            goto Stop;
        }
        length = state.Output(Character(input, start, p), info, output);

        Output:
        emitted = 0;
        Emit:
        while (emitted < length)
        {
            if (o >= toEnd)
            {
                (result, step) = (ConversionResult.destination_buffer_full, Step.Emit);
                goto Stop;
            }
            to[o++] = output[emitted++];
        }
        if (!finishing)
            goto Next;

        Finished:
        (result, step) = (ConversionResult.finished, Step.Finished);
        goto Stop;

        Finish:
        if (Transcoder.Finish == null)
            goto Finished;
        if (o >= toEnd)
        {
            (result, step) = (ConversionResult.destination_buffer_full, Step.Finish);
            goto Stop;
        }
        length = state.Finish(output);
        finishing = true;
        goto Output;

        Wrong:
        {
            int unit = Transcoder.Unit,
                all = Recognized + p - start;
            if (all <= unit)
            {
                if (all < unit && afterOutput && toAt != o)
                {
                    (result, step) = (ConversionResult.after_output, Step.Invalid);
                    goto Stop;
                }
                if (partial && Recognized + inputEnd - start < unit)
                {
                    p = inputEnd;
                    (result, step) = (ConversionResult.source_buffer_empty, Step.Invalid);
                    goto Stop;
                }
                p = Recognized + inputEnd - start <= unit ? inputEnd : start + unit - Recognized;
            }
            else
                again = all - (all - 1) / unit * unit; // the last byte, or unit, may start the next character
        }
        (result, step) = (ConversionResult.invalid_byte_sequence, Step.Next);

        Stop:
        input.AsSpan(start, p - start).CopyTo(Read.AsSpan(Recognized));
        inputAt = p;
        toAt = o;
        Recognized += p - start;
        if (again > 0)
        {
            Recognized -= again;
            ReadAgain = again;
        }
        return result;
    }

    /// <summary>All bytes of the character, of which some may have come with an earlier input.</summary>
    ReadOnlySpan<byte> Character(byte[] input, int start, int end)
    {
        if (Recognized == 0)
            return input.AsSpan(start, end - start);
        input.AsSpan(start, end - start).CopyTo(Read.AsSpan(Recognized));
        return Read.AsSpan(0, Recognized + end - start);
    }
}
