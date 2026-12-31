using System.Text;

namespace Boule.Runtime;

/// <summary>
/// A conversion through one transcoder after another, with a buffer between two: rb_econv_t in CRuby's transcode.c. Programs see it as
/// Encoding::Converter, and String#encode uses one for a single text.
/// </summary>
sealed class Converter
{
    const int BufferSize = 4096;

    sealed class Element(Transcoder t)
    {
        public readonly TranscoderRun Run = new(t);

        // what the transcoder has made and the next one, or the caller, has not taken yet
        public byte[] Buffer = [];
        public int Start,
            End;
        public ConversionResult Last = ConversionResult.source_buffer_empty;
    }

    readonly List<Element> elements = [];
    int finished; // how many of them have

    /// <summary>It has converted something, so C cannot add decorators any more.</summary>
    bool started;

    // text to convert before the next input
    byte[] pending = [];
    int pendingStart,
        pendingEnd;

    public string Source = "",
        Destination = "";
    public ConversionFlags Flags;

    /// <summary>For what cannot be converted. Null means the usual one.</summary>
    public byte[] Replacement;
    public string ReplacementEncoding;

    /// <summary>How the last call ended, and for an error the step and the bytes that it is about.</summary>
    public ConversionResult Result = ConversionResult.source_buffer_empty;
    TranscoderRun failed;
    int failedLength,
        failedReadAgain; // PutBack and Insert take these bytes away from the step later

    public Transcoder Failed => failed?.Transcoder;
    public ReadOnlySpan<byte> ErrorBytes => failed.Read.AsSpan(0, failedLength);
    public ReadOnlySpan<byte> ReadAgain => failed.Read.AsSpan(failedLength, failedReadAgain);

    /// <summary>Whether the first step failed, so that the error is about bytes of the source.</summary>
    public bool FailedFirst => failed == elements[0].Run;

    public int Count => elements.Count;

    public Transcoder this[int i] => elements[i].Run.Transcoder;

    static bool IsError(ConversionResult result) =>
        result is ConversionResult.invalid_byte_sequence or ConversionResult.incomplete_input or ConversionResult.undefined_conversion;

    // ---- making one

    /// <summary>The names of the decorators in the flags, in their order; null if they do not go together.</summary>
    public static List<string> Decorators(ConversionFlags flags)
    {
        if ((flags & ConversionFlags.DecoratorMask) == 0)
            return [];
        var newline = flags & ConversionFlags.NewlineMask;
        if ((newline & (newline - 1)) != 0)
            return null;
        if ((flags & ConversionFlags.XmlText) != 0 && (flags & ConversionFlags.XmlAttrContent) != 0)
            return null;
        var names = new List<string>();
        foreach (var (flag, name) in decorators)
            if ((flags & flag) != 0)
                names.Add(name);
        return names;
    }

    static readonly (ConversionFlags, string)[] decorators =
    [
        (ConversionFlags.XmlText, "xml_text_escape"),
        (ConversionFlags.XmlAttrContent, "xml_attr_content_escape"),
        (ConversionFlags.XmlAttrQuote, "xml_attr_quote"),
        (ConversionFlags.CrlfNewline, "crlf_newline"),
        (ConversionFlags.CrNewline, "cr_newline"),
        (ConversionFlags.LfNewline, "lf_newline"),
        (ConversionFlags.UniversalNewline, "universal_newline"),
    ];

    /// <summary>A converter between two encodings, or none if both names are empty, with the decorators in the flags. Null if there is no way.</summary>
    public static Converter Open(string from, string to, ConversionFlags flags)
    {
        if (Decorators(flags) is not { } names)
            return null;
        var c = new Converter { Flags = flags };
        if (from != "" || to != "")
        {
            if (Transcoder.Path(from, to) is not { } path)
                return null;
            foreach (var step in path)
                c.elements.Add(new(step));
            (c.Source, c.Destination) = (path[0].Source, path[^1].Destination);
        }
        foreach (var name in names)
            if (!c.Decorate(name))
                return null;
        return c;
    }

    bool Decorate(string name)
    {
        if (Transcoder.Find("", name) is not { } decorator)
            return false;
        // text in an encoding that is not ASCII compatible cannot be changed any more
        bool before = Count > 0 && this[Count - 1] is { IsDecorator: false, Type: Transcoder.Compatibility.Encoder };
        elements.Insert(before ? Count - 1 : Count, new(decorator));
        return true;
    }

    /// <summary>For C: adds a decorator to one that has not converted anything yet.</summary>
    public bool Decorate(string name, bool first)
    {
        if (started)
            return false;
        if (!first)
            return Decorate(name);
        if (Transcoder.Find("", name) is not { } decorator)
            return false;
        bool after = Count > 0 && this[0] is { IsDecorator: false, Type: Transcoder.Compatibility.Decoder };
        elements.Insert(after ? 1 : 0, new(decorator));
        return true;
    }

    /// <summary>For C: leaves the ends of lines alone from now on.</summary>
    public void LeaveNewlines()
    {
        foreach (var name in Decorators(Flags & ConversionFlags.NewlineMask) ?? [])
            elements.RemoveAll(x => x.Run.Transcoder is { IsDecorator: true } t && t.Destination == name);
        Flags &= ~ConversionFlags.NewlineMask;
    }

    /// <summary>Adds steps at the end. False if there is no way.</summary>
    public bool Add(string from, string to)
    {
        Transcoder[] path = from == "" ? Transcoder.Find(from, to) is { } one ? [one] : null : Transcoder.Path(from, to);
        if (path == null)
            return false;
        foreach (var step in path)
            elements.Add(new(step));
        return true;
    }

    Transcoder Last => elements.FindLast(x => !x.Run.Transcoder.IsDecorator)?.Run.Transcoder;

    // ---- converting

    /// <summary>Converts as much as possible, and handles errors as the flags say.</summary>
    public ConversionResult Convert(byte[] input, ref int inputAt, int inputEnd, byte[] to, ref int toAt, int toEnd, ConversionFlags flags)
    {
        started = true;
        while (true)
        {
            var result = ConvertOnce(input, ref inputAt, inputEnd, to, ref toAt, toEnd, flags);
            bool goesOn = false;
            if (result is ConversionResult.invalid_byte_sequence or ConversionResult.incomplete_input)
                goesOn = (Flags & ConversionFlags.InvalidMask) == ConversionFlags.InvalidReplace && InsertReplacement();
            else if (result == ConversionResult.undefined_conversion)
                goesOn = (Flags & ConversionFlags.UndefMask) switch
                {
                    ConversionFlags.UndefReplace => InsertReplacement(),
                    ConversionFlags.UndefHexCharref => InsertReferences(),
                    _ => false,
                };
            if (!goesOn)
                return result;
        }
    }

    /// <summary>Moves bytes that were left in a buffer to the output. False if there is not enough room.</summary>
    static bool Move(byte[] from, ref int start, int end, byte[] to, ref int toAt, int toEnd)
    {
        int n = Math.Min(end - start, toEnd - toAt);
        from.AsSpan(start, n).CopyTo(to.AsSpan(toAt));
        start += n;
        toAt += n;
        return start == end;
    }

    ConversionResult ConvertOnce(byte[] input, ref int inputAt, int inputEnd, byte[] to, ref int toAt, int toEnd, ConversionFlags flags)
    {
        failed = null;
        if (Count == 0)
            return Result = Copy(input, ref inputAt, inputEnd, to, ref toAt, toEnd, flags);
        bool some = false,
            afterOutput = (flags & ConversionFlags.AfterOutput) != 0;
        var last = elements[^1];
        if (last.Start != last.End)
        {
            if (!Move(last.Buffer, ref last.Start, last.End, to, ref toAt, toEnd))
                return Result = ConversionResult.destination_buffer_full;
            last.Start = last.End = 0;
            some = true;
        }
        ConversionResult result;
        int at = -1;
        if (pendingStart != pendingEnd)
        {
            result = Through(
                pending,
                ref pendingStart,
                pendingEnd,
                to,
                ref toAt,
                toEnd,
                flags & ~ConversionFlags.AfterOutput | ConversionFlags.PartialInput,
                out at
            );
            if (result != ConversionResult.source_buffer_empty)
                return End(result, at);
        }
        if (some && afterOutput && inputAt != inputEnd)
        {
            result = Through(input, ref inputAt, inputAt, to, ref toAt, toEnd, flags, out at);
            if (result == ConversionResult.source_buffer_empty)
                result = ConversionResult.after_output;
        }
        else if (afterOutput || Count == 1)
            result = Through(input, ref inputAt, inputEnd, to, ref toAt, toEnd, flags, out at);
        else
            // one character after the other, so that an error comes after the output of everything before it
            do
                result = Through(input, ref inputAt, inputEnd, to, ref toAt, toEnd, flags | ConversionFlags.AfterOutput, out at);
            while (result == ConversionResult.after_output);
        return End(result, at);
    }

    ConversionResult End(ConversionResult result, int at)
    {
        if (IsError(result))
        {
            failed = elements[at].Run;
            (failedLength, failedReadAgain) = (failed.Recognized, failed.ReadAgain);
        }
        return Result = result;
    }

    /// <summary>The conversion without any step.</summary>
    ConversionResult Copy(byte[] input, ref int inputAt, int inputEnd, byte[] to, ref int toAt, int toEnd, ConversionFlags flags)
    {
        bool afterOutput = (flags & ConversionFlags.AfterOutput) != 0;
        if (pendingStart != pendingEnd)
        {
            if (!Move(pending, ref pendingStart, pendingEnd, to, ref toAt, toEnd))
                return ConversionResult.destination_buffer_full;
            pendingStart = pendingEnd = 0;
            if (afterOutput)
                return ConversionResult.after_output;
        }
        if (afterOutput && inputAt < inputEnd && toAt < toEnd)
        {
            to[toAt++] = input[inputAt++];
            return ConversionResult.after_output;
        }
        return !Move(input, ref inputAt, inputEnd, to, ref toAt, toEnd) ? ConversionResult.destination_buffer_full
            : (flags & ConversionFlags.PartialInput) != 0 ? ConversionResult.source_buffer_empty
            : ConversionResult.finished;
    }

    /// <summary>rb_trans_conv: runs the steps until nothing moves any more or one has something to report.</summary>
    /// <param name="at">Which step the result is from, or -1.</param>
    ConversionResult Through(byte[] input, ref int inputAt, int inputEnd, byte[] to, ref int toAt, int toEnd, ConversionFlags flags, out int at)
    {
        if (elements[0].Last == ConversionResult.after_output)
            elements[0].Last = ConversionResult.source_buffer_empty;
        int start = Count;
        while (start > 0 && elements[start - 1].Last is ConversionResult.destination_buffer_full or ConversionResult.source_buffer_empty)
            start--;
        if (start == 0 && elements[^1].Last == ConversionResult.destination_buffer_full && (flags & ConversionFlags.AfterOutput) != 0)
        {
            int none = 0;
            var result = Through([], ref none, 0, to, ref toAt, toEnd, flags & ~ConversionFlags.AfterOutput | ConversionFlags.PartialInput, out at);
            return result == ConversionResult.source_buffer_empty ? ConversionResult.after_output : result;
        }
        int reports;
        do
        {
            reports = Sweep(input, ref inputAt, inputEnd, to, ref toAt, toEnd, flags, start);
            start = reports + 1;
        } while (reports != -1 && reports != Count - 1);

        for (at = Count - 1; at >= 0; at--)
        {
            var result = elements[at].Last;
            if (result == ConversionResult.source_buffer_empty)
                continue;
            if (IsError(result) || result == ConversionResult.after_output)
                elements[at].Last = ConversionResult.source_buffer_empty;
            return result;
        }
        return ConversionResult.source_buffer_empty;
    }

    /// <summary>trans_sweep. Returns the step that has something to report, or -1.</summary>
    int Sweep(byte[] input, ref int inputAt, int inputEnd, byte[] to, ref int toAt, int toEnd, ConversionFlags flags, int start)
    {
        bool moves = true;
        while (moves)
        {
            moves = false;
            for (int i = start; i < Count; i++)
            {
                var element = elements[i];
                var before = i == 0 ? null : elements[i - 1];
                bool isLast = i == Count - 1;
                if (!isLast)
                {
                    if (element.Buffer.Length == 0)
                        element.Buffer = new byte[BufferSize];
                    MoveToFront(element.Buffer, ref element.Start, ref element.End);
                }
                var own = flags;
                if (finished != i)
                    own |= ConversionFlags.PartialInput;
                if (i == 0 && (flags & ConversionFlags.AfterOutput) != 0)
                {
                    start = 1;
                    flags &= ~ConversionFlags.AfterOutput;
                }
                if (i != 0)
                    own &= ~ConversionFlags.AfterOutput;
                ref int from = ref inputAt;
                if (before != null)
                    from = ref before.Start;
                ref int into = ref toAt;
                if (!isLast)
                    into = ref element.End;
                var (oldFrom, oldInto) = (from, into);
                var result = element.Last = element.Run.Convert(
                    before?.Buffer ?? input,
                    ref from,
                    before?.End ?? inputEnd,
                    isLast ? to : element.Buffer,
                    ref into,
                    isLast ? toEnd : element.Buffer.Length,
                    own
                );
                moves |= oldFrom != from || oldInto != into;
                if (IsError(result) || result == ConversionResult.after_output)
                    return i;
                if (result == ConversionResult.finished)
                    finished = i + 1;
            }
        }
        return -1;
    }

    static void MoveToFront(byte[] buffer, ref int start, ref int end)
    {
        if (start == 0)
            return;
        buffer.AsSpan(start, end - start).CopyTo(buffer);
        (start, end) = (0, end - start);
    }

    /// <summary>Converts a text as a whole, or gives null if that is impossible.</summary>
    public static byte[] ConvertAll(string from, string to, ReadOnlySpan<byte> text)
    {
        if (Open(from, to, 0) is not { } c)
            return null;
        var input = text.ToArray();
        int at = 0;
        var result = c.ConvertAll(input, ref at, input.Length, 0, out var output);
        return result == ConversionResult.finished ? output : null;
    }

    /// <summary>Converts into a buffer that grows.</summary>
    public ConversionResult ConvertAll(byte[] input, ref int inputAt, int inputEnd, ConversionFlags flags, out byte[] output)
    {
        var o = new byte[inputEnd - inputAt + 30];
        int end = 0;
        var result = ConvertAll(input, ref inputAt, inputEnd, flags, ref o, ref end);
        output = o.AsSpan(0, end).ToArray();
        return result;
    }

    public ConversionResult ConvertAll(byte[] input, ref int inputAt, int inputEnd, ConversionFlags flags, ref byte[] output, ref int end)
    {
        ConversionResult result;
        while ((result = Convert(input, ref inputAt, inputEnd, output, ref end, output.Length, flags)) == ConversionResult.destination_buffer_full)
            Array.Resize(ref output, checked((output.Length + 16) * 2));
        return result;
    }

    // ---- putting something into the output

    /// <summary>The encoding for InsertOutput: that of the output, or the last one before it that is ASCII compatible. "" if there is no conversion.</summary>
    public string InsertEncoding => Last is not { } t ? "" : t.Type == Transcoder.Compatibility.Encoder ? t.Source : t.Destination;

    /// <summary>Puts text into the output, as if the last character read had been it. False if it cannot be converted.</summary>
    public bool Insert(ReadOnlySpan<byte> text, string encoding)
    {
        if (text.IsEmpty)
            return true;
        if (!InsertEncoding.Equals(encoding, StringComparison.OrdinalIgnoreCase))
        {
            if (ConvertAll(encoding, InsertEncoding, text) is not { } converted)
                return false;
            text = converted;
        }
        if (Count == 0)
        {
            Append(ref pending, ref pendingStart, ref pendingEnd, text);
            return true;
        }
        var last = elements[^1];
        if (last.Run.Transcoder.Type != Transcoder.Compatibility.Encoder)
        {
            Append(ref last.Buffer, ref last.Start, ref last.End, text);
            return true;
        }
        // before what the last step has still to read
        byte[] all = [.. text, .. last.Run.Read.AsSpan(last.Run.Recognized, last.Run.ReadAgain)];
        last.Run.ReadAgain = 0;
        if (Count == 1)
            Append(ref pending, ref pendingStart, ref pendingEnd, all);
        else
        {
            var before = elements[^2];
            if (before.Buffer.Length == 0)
                before.Buffer = new byte[BufferSize];
            Append(ref before.Buffer, ref before.Start, ref before.End, all);
        }
        return true;
    }

    static void Append(ref byte[] buffer, ref int start, ref int end, ReadOnlySpan<byte> text)
    {
        if (buffer.Length - end < text.Length)
        {
            MoveToFront(buffer, ref start, ref end);
            if (buffer.Length - end < text.Length)
                Array.Resize(ref buffer, end + text.Length);
        }
        text.CopyTo(buffer.AsSpan(end));
        end += text.Length;
    }

    public (byte[] Text, string Encoding) CurrentReplacement()
    {
        if (Replacement == null)
            (Replacement, ReplacementEncoding) = InsertEncoding switch
            {
                "" => ("?"u8.ToArray(), ""),
                var e when e.Equals("UTF-8", StringComparison.OrdinalIgnoreCase) => ("\uFFFD"u8.ToArray(), "UTF-8"),
                _ => ("?"u8.ToArray(), "US-ASCII"),
            };
        return (Replacement, ReplacementEncoding);
    }

    /// <summary>False if it cannot be converted.</summary>
    public bool SetReplacement(ReadOnlySpan<byte> text, string encoding)
    {
        var wanted = InsertEncoding;
        if (wanted == "" || wanted.Equals(encoding, StringComparison.OrdinalIgnoreCase))
            wanted = encoding;
        if ((wanted == encoding ? text.ToArray() : ConvertAll(encoding, wanted, text)) is not { } converted)
            return false;
        (Replacement, ReplacementEncoding) = (converted, wanted);
        return true;
    }

    bool InsertReplacement()
    {
        var (text, encoding) = CurrentReplacement();
        return Insert(text, encoding);
    }

    /// <summary>Inserts the characters that failed as XML references, such as &amp;#x3042;.</summary>
    bool InsertReferences()
    {
        var text = Failed.Source.Equals("UTF-32BE", StringComparison.OrdinalIgnoreCase)
            ? ErrorBytes.ToArray()
            : ConvertAll(Failed.Source, "UTF-32BE", ErrorBytes);
        if (text == null || text.Length % 4 != 0)
            return false;
        for (int i = 0; i < text.Length; i += 4)
            if (!Insert(Encoding.ASCII.GetBytes($"&#x{text[i] << 24 | text[i + 1] << 16 | text[i + 2] << 8 | text[i + 3]:X};"), "US-ASCII"))
                return false;
        return true;
    }

    /// <summary>How many bytes PutBack can give.</summary>
    public int CanPutBack => Count == 0 ? 0 : elements[0].Run.ReadAgain;

    /// <summary>Takes bytes back that the first step has read but not converted, at most so many.</summary>
    public byte[] PutBack(int most)
    {
        if (Count == 0)
            return [];
        var first = elements[0].Run;
        int n = Math.Min(most, first.ReadAgain);
        var bytes = first.Read.AsSpan(first.Recognized + first.ReadAgain - n, n).ToArray();
        first.ReadAgain -= n;
        return bytes;
    }

    // ---- for people

    public static string Describe(string from, string to, ConversionFlags flags)
    {
        var o = from == "" || to == "" ? from + to : $"{from} to {to}";
        var names = new List<string>();
        foreach (var (flag, name) in shown)
            if ((flags & flag) != 0)
                names.Add(name);
        if (names.Count > 0)
            o += (o == "" ? "" : " with ") + string.Join(',', names);
        return o == "" ? "no-conversion" : o;
    }

    static readonly (ConversionFlags, string)[] shown =
    [
        (ConversionFlags.UniversalNewline, "universal_newline"),
        (ConversionFlags.CrlfNewline, "crlf_newline"),
        (ConversionFlags.CrNewline, "cr_newline"),
        (ConversionFlags.LfNewline, "lf_newline"),
        (ConversionFlags.XmlText, "xml_text"),
        (ConversionFlags.XmlAttrContent, "xml_attr_content"),
        (ConversionFlags.XmlAttrQuote, "xml_attr_quote"),
    ];

    public bool SameAs(Converter o) =>
        (Source, Destination, Flags, ReplacementEncoding) == (o.Source, o.Destination, o.Flags, o.ReplacementEncoding)
        && (Replacement == null ? o.Replacement == null : o.Replacement != null && Replacement.AsSpan().SequenceEqual(o.Replacement))
        && elements.Select(x => x.Run.Transcoder).SequenceEqual(o.elements.Select(x => x.Run.Transcoder));

    /// <summary>All encodings that the steps lead through, for the message of an error.</summary>
    public IEnumerable<string> Stops => elements.Select(x => x.Run.Transcoder).Where(x => !x.IsDecorator).Select(x => x.Destination);
}
