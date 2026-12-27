namespace Boule.StandardLibrary;

/// <summary>A place in YAML text. All three count from 0, and in characters.</summary>
struct YamlMark
{
    public int Index,
        Line,
        Column;
}

sealed class YamlError(string problem, string context = null, YamlMark place = default, long offset = 0) : Exception(problem)
{
    public readonly string Context = context;

    /// <summary>Where the part began that Context names.</summary>
    public readonly YamlMark Place = place;

    /// <summary>Which byte cannot be read. Only for problems with the encoding.</summary>
    public readonly long Offset = offset;
}

/// <summary>Bytes that grow, for the strings that are being read.</summary>
sealed class YamlText
{
    byte[] bytes = new byte[32];
    public int Length;

    public byte First => Length > 0 ? bytes[0] : (byte)0;

    public void Add(byte b)
    {
        if (Length == bytes.Length)
            Array.Resize(ref bytes, 2 * Length);
        bytes[Length++] = b;
    }

    public void Add(ReadOnlySpan<byte> more)
    {
        if (Length + more.Length > bytes.Length)
            Array.Resize(ref bytes, Math.Max(2 * bytes.Length, Length + more.Length));
        more.CopyTo(bytes.AsSpan(Length));
        Length += more.Length;
    }

    /// <summary>Appends another text, which is empty afterwards.</summary>
    public void Take(YamlText other)
    {
        Add(other.bytes.AsSpan(0, other.Length));
        other.Length = 0;
    }

    public byte[] ToArray() => bytes.AsSpan(0, Length).ToArray();
}

/// <summary>
/// Reads YAML. It follows libyaml 0.2.6, which psych uses in CRuby, so that the events, their places and the errors are the same. This part
/// has reader.c, which checks the text, and scanner.c, which splits it into tokens.
/// </summary>
sealed partial class YamlParser
{
    enum T
    {
        StreamStart,
        StreamEnd,
        VersionDirective,
        TagDirective,
        DocumentStart,
        DocumentEnd,
        BlockSequenceStart,
        BlockMappingStart,
        BlockEnd,
        FlowSequenceStart,
        FlowSequenceEnd,
        FlowMappingStart,
        FlowMappingEnd,
        BlockEntry,
        FlowEntry,
        Key,
        Value,
        Alias,
        Anchor,
        Tag,
        Scalar,
    }

    sealed class Token(T type, YamlMark start, YamlMark end)
    {
        public readonly T Type = type;
        public readonly YamlMark Start = start,
            End = end;

        /// <summary>The text of a scalar, the name of an anchor or an alias, or the handle of a tag.</summary>
        public byte[] Text;

        /// <summary>The rest of a tag, or the prefix that a %TAG directive gives to a handle.</summary>
        public byte[] Suffix;
        public int Style,
            Major,
            Minor;
    }

    struct SimpleKey
    {
        public bool Possible,
            Required;
        public int Token; // its number
        public YamlMark Mark;
    }

    const int RawSize = 16384,
        MaxNesting = 1000;

    /// <summary>Gives up to so many bytes of the text, and none at its end.</summary>
    readonly Func<int, ReadOnlyMemory<byte>> read;
    byte[] raw = new byte[RawSize];
    int rawAt,
        rawEnd;
    bool eof;
    long offset; // of rawAt in the whole text

    // The text in UTF-8. It ends with a zero byte, which is no valid character.
    readonly byte[] buffer = new byte[3 * RawSize + 64];
    int at,
        end,
        unread; // characters
    YamlMark mark;

    bool streamStarted,
        streamEnded;
    Token[] tokens = new Token[16];
    int head,
        tail,
        parsed; // the number of the next token
    bool available; // whether the token at head is surely the next one
    int indent = -1,
        flowLevel;
    readonly Stack<int> indents = new();
    bool simpleKeyAllowed;
    readonly List<SimpleKey> simpleKeys = [];

    readonly YamlText text = new(),
        leadingBreak = new(),
        trailingBreaks = new(),
        whitespace = new();

    /// <param name="encoding">as in Psych::Parser::UTF8 and so on, 0 to find out</param>
    public YamlParser(int encoding, Func<int, ReadOnlyMemory<byte>> read) => (Encoding, this.read) = (encoding, read);

    public int Encoding { get; private set; }
    public YamlMark Mark => mark;

    // ---- reader.c

    void ReadRaw()
    {
        if (rawAt == 0 && rawEnd == RawSize || eof)
            return;
        Buffer.BlockCopy(raw, rawAt, raw, 0, rawEnd - rawAt);
        rawEnd -= rawAt;
        rawAt = 0;
        var more = read(RawSize - rawEnd);
        if (more.Length > raw.Length - rawEnd) // from the read method of the program
            throw new YamlError("input error", offset: offset);
        more.CopyTo(raw.AsMemory(rawEnd));
        rawEnd += more.Length;
        eof = more.Length == 0;
    }

    void FindEncoding()
    {
        while (!eof && rawEnd - rawAt < 3)
            ReadRaw();
        ReadOnlySpan<byte> start = raw.AsSpan(rawAt, rawEnd - rawAt);
        int length;
        (Encoding, length) =
            start.StartsWith((ReadOnlySpan<byte>)[0xff, 0xfe]) ? (2, 2)
            : start.StartsWith((ReadOnlySpan<byte>)[0xfe, 0xff]) ? (3, 2)
            : start.StartsWith((ReadOnlySpan<byte>)[0xef, 0xbb, 0xbf]) ? (1, 3)
            : (1, 0);
        rawAt += length;
        offset += length;
    }

    /// <summary>Makes sure that so many characters are in the buffer, or all that are left.</summary>
    void Need(int count)
    {
        if (unread < count)
            Fill(count);
    }

    void Fill(int count)
    {
        if (eof && rawAt == rawEnd)
            return;
        if (Encoding == 0)
            FindEncoding();
        Buffer.BlockCopy(buffer, at, buffer, 0, end - at);
        end -= at;
        at = 0;
        for (bool first = true; unread < count; first = false)
        {
            if (!first || rawAt == rawEnd)
                ReadRaw();
            while (rawAt < rawEnd && (Encoding == 1 ? DecodeUtf8() : DecodeUtf16(Encoding == 3)))
                unread++;
            if (eof)
            {
                buffer[end++] = 0;
                unread++;
                return;
            }
        }
    }

    /// <summary>Takes one character. Returns false if the rest of it has yet to be read.</summary>
    bool DecodeUtf8()
    {
        int b = raw[rawAt];
        if (b is >= 0x20 and <= 0x7e or 0x0a)
        {
            buffer[end++] = (byte)b;
            rawAt++;
            offset++;
            return true;
        }
        int width = Width((byte)b);
        if (width == 0)
            throw new YamlError("invalid leading UTF-8 octet", offset: offset);
        if (width > rawEnd - rawAt)
            return eof ? throw new YamlError("incomplete UTF-8 octet sequence", offset: offset) : false;
        int code = width == 1 ? b : b & (0xff >> (width + 1));
        for (int i = 1; i < width; i++)
        {
            int next = raw[rawAt + i];
            if ((next & 0xc0) != 0x80)
                throw new YamlError("invalid trailing UTF-8 octet", offset: offset + i);
            code = code << 6 | next & 0x3f;
        }
        if (width == 2 && code < 0x80 || width == 3 && code < 0x800 || width == 4 && code < 0x10000)
            throw new YamlError("invalid length of a UTF-8 sequence", offset: offset);
        if (code is >= 0xd800 and <= 0xdfff or > 0x10ffff)
            throw new YamlError("invalid Unicode character", offset: offset);
        Put(code, width);
        return true;
    }

    bool DecodeUtf16(bool bigEndian)
    {
        int Unit(int i) => bigEndian ? raw[rawAt + i] << 8 | raw[rawAt + i + 1] : raw[rawAt + i] | raw[rawAt + i + 1] << 8;
        if (rawEnd - rawAt < 2)
            return eof ? throw new YamlError("incomplete UTF-16 character", offset: offset) : false;
        int code = Unit(0);
        if ((code & 0xfc00) == 0xdc00)
            throw new YamlError("unexpected low surrogate area", offset: offset);
        if ((code & 0xfc00) != 0xd800)
        {
            Put(code, 2);
            return true;
        }
        if (rawEnd - rawAt < 4)
            return eof ? throw new YamlError("incomplete UTF-16 surrogate pair", offset: offset) : false;
        int low = Unit(2);
        if ((low & 0xfc00) != 0xdc00)
            throw new YamlError("expected low surrogate area", offset: offset + 2);
        Put(0x10000 + ((code & 0x3ff) << 10) + (low & 0x3ff), 4);
        return true;
    }

    /// <param name="width">how many bytes of raw it takes</param>
    void Put(int code, int width)
    {
        if (
            code
            is not (0x09 or 0x0a or 0x0d or (>= 0x20 and <= 0x7e) or 0x85 or (>= 0xa0 and <= 0xd7ff) or (>= 0xe000 and <= 0xfffd) or >= 0x10000)
        )
            throw new YamlError("control characters are not allowed", offset: offset);
        rawAt += width;
        offset += width;
        end += new System.Text.Rune(code).EncodeToUtf8(buffer.AsSpan(end));
    }

    // ---- what is at the position

    /// <summary>The length of a character in UTF-8 by its first byte, or 0.</summary>
    internal static int Width(byte b) =>
        b < 0x80 ? 1
        : b < 0xc0 ? 0
        : b < 0xe0 ? 2
        : b < 0xf0 ? 3
        : b < 0xf8 ? 4
        : 0;

    byte Now => buffer[at];

    byte At(int i) => buffer[at + i];

    internal static bool IsAlpha(byte b) => char.IsAsciiLetterOrDigit((char)b) || b is (byte)'_' or (byte)'-';

    static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

    static bool IsBlank(byte b) => b is (byte)' ' or (byte)'\t';

    /// <summary>The end of a line: CR, LF, NEL, LS or PS.</summary>
    bool IsBreak(int i = 0) =>
        At(i) switch
        {
            (byte)'\r' or (byte)'\n' => true,
            0xc2 => At(i + 1) == 0x85,
            0xe2 => At(i + 1) == 0x80 && At(i + 2) is 0xa8 or 0xa9,
            _ => false,
        };

    bool IsBreakOrEnd => Now == 0 || IsBreak();

    bool IsBlankOrEnd(int i = 0) => IsBlank(At(i)) || At(i) == 0 || IsBreak(i);

    bool IsDocumentIndicator(char c) => mark.Column == 0 && Now == c && At(1) == c && At(2) == c && IsBlankOrEnd(3);

    void Skip()
    {
        mark.Index++;
        mark.Column++;
        unread--;
        at += Width(Now);
    }

    void SkipLine() => ReadLine(null);

    void Read(YamlText to)
    {
        int width = Width(Now);
        if (width == 1)
            to.Add(Now);
        else
            to.Add(buffer.AsSpan(at, width));
        Skip();
    }

    void ReadLine(YamlText to)
    {
        int width = Width(Now),
            characters = 1;
        if (Now == '\r' && At(1) == '\n')
            width = characters = 2;
        if (Now == 0xe2)
            to?.Add(buffer.AsSpan(at, width));
        else
            to?.Add((byte)'\n');
        mark.Index += characters;
        mark.Column = 0;
        mark.Line++;
        unread -= characters;
        at += width;
    }

    void SkipBlanks()
    {
        Need(1);
        while (IsBlank(Now))
        {
            Skip();
            Need(1);
        }
    }

    void SkipComment()
    {
        if (Now == '#')
            while (!IsBreakOrEnd)
            {
                Skip();
                Need(1);
            }
    }

    /// <summary>The rest of a line that must have nothing but a comment.</summary>
    void SkipRest(string context, YamlMark start)
    {
        SkipBlanks();
        SkipComment();
        if (!IsBreakOrEnd)
            throw Problem(context, start, "did not find expected comment or line break");
        if (IsBreak())
        {
            Need(2);
            SkipLine();
        }
    }

    // ---- scanner.c

    static YamlError Problem(string context, YamlMark place, string problem) => new(problem, context, place);

    /// <summary>The next token, which stays the next one.</summary>
    Token Peek()
    {
        if (!available)
            FetchMore();
        return tokens[head];
    }

    void Next()
    {
        available = false;
        parsed++;
        streamEnded = tokens[head].Type == T.StreamEnd;
        tokens[head++] = null;
    }

    void Add(Token token)
    {
        if (tail == tokens.Length)
        {
            var from = tokens;
            if (tail - head > tokens.Length / 2)
                tokens = new Token[2 * tokens.Length];
            Array.Copy(from, head, tokens, 0, tail - head);
            (head, tail) = (0, tail - head);
        }
        tokens[tail++] = token;
    }

    void Add(T type, YamlMark start) => Add(new Token(type, start, mark));

    /// <param name="number">the number of the token that comes behind it</param>
    void Insert(int number, Token token)
    {
        Add(token);
        int i = head + number - parsed;
        Array.Copy(tokens, i, tokens, i + 1, tail - 1 - i);
        tokens[i] = token;
    }

    void FetchMore()
    {
        while (true)
        {
            bool need = head == tail;
            if (!need)
            {
                // A token that may be a simple key gets a KEY token before it if a ':' follows
                DropStaleKeys();
                foreach (var key in simpleKeys)
                    need |= key.Possible && key.Token == parsed;
            }
            if (!need)
                break;
            Fetch();
        }
        available = true;
    }

    void Fetch()
    {
        Need(1);
        if (!streamStarted)
        {
            simpleKeys.Add(default);
            simpleKeyAllowed = streamStarted = true;
            Add(T.StreamStart, mark);
            return;
        }
        SkipToToken();
        DropStaleKeys();
        Unroll(mark.Column);
        Need(4);
        switch (Now)
        {
            case 0:
                FetchStreamEnd();
                return;
            case (byte)'%' when mark.Column == 0:
                Unroll(-1);
                RemoveKey();
                simpleKeyAllowed = false;
                Add(ScanDirective());
                return;
            case (byte)'-' when IsDocumentIndicator('-'):
                FetchDocumentIndicator(T.DocumentStart);
                return;
            case (byte)'.' when IsDocumentIndicator('.'):
                FetchDocumentIndicator(T.DocumentEnd);
                return;
            case (byte)'[':
                FetchFlowStart(T.FlowSequenceStart);
                return;
            case (byte)'{':
                FetchFlowStart(T.FlowMappingStart);
                return;
            case (byte)']':
                FetchFlowEnd(T.FlowSequenceEnd);
                return;
            case (byte)'}':
                FetchFlowEnd(T.FlowMappingEnd);
                return;
            case (byte)',':
                RemoveKey();
                simpleKeyAllowed = true;
                FetchIndicator(T.FlowEntry);
                return;
            case (byte)'-' when IsBlankOrEnd(1):
                if (flowLevel == 0)
                    StartBlock(T.BlockSequenceStart, "block sequence entries are not allowed in this context");
                RemoveKey();
                simpleKeyAllowed = true;
                FetchIndicator(T.BlockEntry);
                return;
            case (byte)'?' when flowLevel > 0 || IsBlankOrEnd(1):
                if (flowLevel == 0)
                    StartBlock(T.BlockMappingStart, "mapping keys are not allowed in this context");
                RemoveKey();
                simpleKeyAllowed = flowLevel == 0;
                FetchIndicator(T.Key);
                return;
            case (byte)':' when flowLevel > 0 || IsBlankOrEnd(1):
                FetchValue();
                return;
            case (byte)'*':
                Add(StartsKey().ScanAnchor(T.Alias));
                return;
            case (byte)'&':
                Add(StartsKey().ScanAnchor(T.Anchor));
                return;
            case (byte)'!':
                Add(StartsKey().ScanTag());
                return;
            case (byte)'|' or (byte)'>' when flowLevel == 0:
                RemoveKey();
                simpleKeyAllowed = true;
                Add(ScanBlockScalar(Now == '|'));
                return;
            case (byte)'\'' or (byte)'"':
                Add(StartsKey().ScanFlowScalar(Now == '\''));
                return;
        }
        bool indicator = IsBlankOrEnd() || "-?:,[]{}#&*!|>'\"%@`".Contains((char)Now);
        if (!indicator || Now == '-' && !IsBlank(At(1)) || flowLevel == 0 && Now is (byte)'?' or (byte)':' && !IsBlankOrEnd(1))
            Add(StartsKey().ScanPlainScalar());
        else
            throw Problem("while scanning for the next token", mark, "found character that cannot start any token");
    }

    /// <summary>A simple key is on one line and has up to 1024 characters.</summary>
    void DropStaleKeys()
    {
        foreach (ref var key in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(simpleKeys))
            if (key.Possible && (key.Mark.Line < mark.Line || key.Mark.Index + 1024 < mark.Index))
            {
                if (key.Required)
                    throw MissingColon(key);
                key.Possible = false;
            }
    }

    static YamlError MissingColon(SimpleKey key) => Problem("while scanning a simple key", key.Mark, "could not find expected ':'");

    /// <summary>The next token may be a simple key, or the start of one.</summary>
    YamlParser StartsKey(bool allowed = false)
    {
        bool required = flowLevel == 0 && indent == mark.Column;
        if (simpleKeyAllowed)
        {
            RemoveKey();
            simpleKeys[^1] = new SimpleKey
            {
                Possible = true,
                Required = required,
                Token = parsed + tail - head,
                Mark = mark,
            };
        }
        simpleKeyAllowed = allowed;
        return this;
    }

    void RemoveKey()
    {
        ref var key = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(simpleKeys)[^1];
        if (key.Possible && key.Required)
            throw MissingColon(key);
        key.Possible = false;
    }

    void StartBlock(T type, string notAllowed)
    {
        if (!simpleKeyAllowed)
            throw Problem(null, mark, notAllowed);
        Roll(mark.Column, -1, type, mark);
    }

    /// <summary>Begins a block if the column is further to the right than the current one.</summary>
    /// <param name="number">the token before which the block begins, or -1 for here</param>
    void Roll(int column, int number, T type, YamlMark place)
    {
        if (flowLevel > 0 || indent >= column)
            return;
        indents.Push(indent);
        if (indents.Count >= MaxNesting)
            throw Problem("while increasing block level", mark, "exceeded maximum nesting depth");
        indent = column;
        var token = new Token(type, place, place);
        if (number < 0)
            Add(token);
        else
            Insert(number, token);
    }

    void Unroll(int column)
    {
        if (flowLevel == 0)
            while (indent > column)
            {
                Add(T.BlockEnd, mark);
                indent = indents.Pop();
            }
    }

    void FetchIndicator(T type)
    {
        var start = mark;
        Skip();
        Add(type, start);
    }

    void FetchStreamEnd()
    {
        if (mark.Column != 0)
        {
            mark.Column = 0;
            mark.Line++;
        }
        Unroll(-1);
        RemoveKey();
        simpleKeyAllowed = false;
        Add(T.StreamEnd, mark);
    }

    void FetchDocumentIndicator(T type)
    {
        Unroll(-1);
        RemoveKey();
        simpleKeyAllowed = false;
        var start = mark;
        Skip();
        Skip();
        Skip();
        Add(type, start);
    }

    void FetchFlowStart(T type)
    {
        StartsKey(simpleKeyAllowed);
        simpleKeys.Add(default);
        if (indents.Count >= MaxNesting - flowLevel)
            throw Problem("while increasing flow level", mark, "exceeded maximum nesting depth");
        flowLevel++;
        simpleKeyAllowed = true;
        FetchIndicator(type);
    }

    void FetchFlowEnd(T type)
    {
        RemoveKey();
        if (flowLevel > 0)
        {
            flowLevel--;
            simpleKeys.RemoveAt(simpleKeys.Count - 1);
        }
        simpleKeyAllowed = false;
        FetchIndicator(type);
    }

    void FetchValue()
    {
        var key = simpleKeys[^1];
        if (key.Possible)
        {
            Insert(key.Token, new Token(T.Key, key.Mark, key.Mark));
            Roll(key.Mark.Column, key.Token, T.BlockMappingStart, key.Mark);
            simpleKeys[^1] = key with { Possible = false };
            simpleKeyAllowed = false;
        }
        else
        {
            if (flowLevel == 0)
                StartBlock(T.BlockMappingStart, "mapping values are not allowed in this context");
            simpleKeyAllowed = flowLevel == 0;
        }
        FetchIndicator(T.Value);
    }

    void SkipToToken()
    {
        while (true)
        {
            Need(1);
            if (mark.Column == 0 && Now == 0xef && At(1) == 0xbb && At(2) == 0xbf)
                Skip();
            Need(1);
            while (Now == ' ' || Now == '\t' && (flowLevel > 0 || !simpleKeyAllowed))
            {
                Skip();
                Need(1);
            }
            SkipComment();
            if (!IsBreak())
                return;
            Need(2);
            SkipLine();
            if (flowLevel == 0)
                simpleKeyAllowed = true;
        }
    }

    Token ScanDirective()
    {
        const string context = "while scanning a directive";
        var start = mark;
        Skip();
        Need(1);
        text.Length = 0;
        while (IsAlpha(Now))
        {
            Read(text);
            Need(1);
        }
        if (text.Length == 0)
            throw Problem(context, start, "could not find expected directive name");
        if (!IsBlankOrEnd())
            throw Problem(context, start, "found unexpected non-alphabetical character");
        Token token;
        switch (System.Text.Encoding.ASCII.GetString(text.ToArray()))
        {
            case "YAML":
                SkipBlanks();
                int major = ScanVersion(start);
                if (Now != '.')
                    throw Problem("while scanning a %YAML directive", start, "did not find expected digit or '.' character");
                Skip();
                int minor = ScanVersion(start);
                token = new Token(T.VersionDirective, start, mark) { Major = major, Minor = minor };
                break;
            case "TAG":
                SkipBlanks();
                var handle = ScanTagHandle(true, start);
                Need(1);
                if (!IsBlank(Now))
                    throw Problem("while scanning a %TAG directive", start, "did not find expected whitespace");
                SkipBlanks();
                var prefix = ScanTagUri(true, true, null, start);
                Need(1);
                if (!IsBlankOrEnd())
                    throw Problem("while scanning a %TAG directive", start, "did not find expected whitespace or line break");
                token = new Token(T.TagDirective, start, mark) { Text = handle, Suffix = prefix };
                break;
            default:
                throw Problem(context, start, "found unknown directive name");
        }
        SkipRest(context, start);
        return token;
    }

    int ScanVersion(YamlMark start)
    {
        const string context = "while scanning a %YAML directive";
        int value = 0,
            length = 0;
        Need(1);
        while (IsDigit(Now))
        {
            if (++length > 9)
                throw Problem(context, start, "found extremely long version number");
            value = value * 10 + Now - '0';
            Skip();
            Need(1);
        }
        return length > 0 ? value : throw Problem(context, start, "did not find expected version number");
    }

    Token ScanAnchor(T type)
    {
        var start = mark;
        Skip();
        Need(1);
        text.Length = 0;
        while (IsAlpha(Now))
        {
            Read(text);
            Need(1);
        }
        if (text.Length == 0 || !IsBlankOrEnd() && !"?:,]}%@`".Contains((char)Now))
            throw Problem(
                type == T.Anchor ? "while scanning an anchor" : "while scanning an alias",
                start,
                "did not find expected alphabetic or numeric character"
            );
        return new Token(type, start, mark) { Text = text.ToArray() };
    }

    Token ScanTag()
    {
        const string context = "while scanning a tag";
        byte[] handle = [],
            suffix;
        var start = mark;
        Need(2);
        if (At(1) == '<')
        {
            Skip();
            Skip();
            suffix = ScanTagUri(true, false, null, start);
            if (Now != '>')
                throw Problem(context, start, "did not find the expected '>'");
            Skip();
        }
        else
        {
            handle = ScanTagHandle(false, start);
            if (handle.Length > 1 && handle[^1] == '!')
                suffix = ScanTagUri(false, false, null, start);
            else
            {
                suffix = ScanTagUri(false, false, handle, start);
                handle = "!"u8.ToArray();
                if (suffix.Length == 0) // the tag is only "!"
                    (handle, suffix) = (suffix, handle);
            }
        }
        Need(1);
        if (!IsBlankOrEnd() && !(flowLevel > 0 && Now == ','))
            throw Problem(context, start, "did not find expected whitespace or line break");
        return new Token(T.Tag, start, mark) { Text = handle, Suffix = suffix };
    }

    byte[] ScanTagHandle(bool directive, YamlMark start)
    {
        Need(1);
        if (Now != '!')
            throw Problem(directive ? "while scanning a tag directive" : "while scanning a tag", start, "did not find expected '!'");
        text.Length = 0;
        do
        {
            Read(text);
            Need(1);
        } while (IsAlpha(Now));
        if (Now == '!')
            Read(text);
        else if (directive && text.Length > 1)
            throw Problem("while parsing a tag directive", start, "did not find expected '!'");
        return text.ToArray();
    }

    /// <param name="all">whether the characters that mean something in a flow collection may be in it</param>
    /// <param name="head">what was taken for a handle, but is the start of the tag</param>
    byte[] ScanTagUri(bool all, bool directive, byte[] head, YamlMark start)
    {
        int length = head?.Length ?? 0;
        text.Length = 0;
        if (length > 1)
            text.Add(head.AsSpan(1));
        Need(1);
        while (IsAlpha(Now) || ";/?:@&=+$.%!~*'()".Contains((char)Now) && Now != 0 || all && Now is (byte)',' or (byte)'[' or (byte)']')
        {
            if (Now == '%')
                ScanUriEscapes(directive, start);
            else
                Read(text);
            length++;
            Need(1);
        }
        if (length == 0)
            throw Problem(directive ? "while parsing a %TAG directive" : "while parsing a tag", start, "did not find expected tag URI");
        var tag = text.ToArray();
        int zero = tag.AsSpan().IndexOf((byte)0); // it is a string of C
        return zero < 0 ? tag : tag[..zero];
    }

    void ScanUriEscapes(bool directive, YamlMark start)
    {
        YamlError Wrong(string problem) => Problem(directive ? "while parsing a %TAG directive" : "while parsing a tag", start, problem);
        int width = 0;
        do
        {
            Need(3);
            if (Now != '%' || !char.IsAsciiHexDigit((char)At(1)) || !char.IsAsciiHexDigit((char)At(2)))
                throw Wrong("did not find URI escaped octet");
            var octet = (byte)(Hex(At(1)) << 4 | Hex(At(2)));
            if (width == 0)
            {
                width = Width(octet);
                if (width == 0)
                    throw Wrong("found an incorrect leading UTF-8 octet");
            }
            else if ((octet & 0xc0) != 0x80)
                throw Wrong("found an incorrect trailing UTF-8 octet");
            text.Add(octet);
            Skip();
            Skip();
            Skip();
        } while (--width > 0);
    }

    static int Hex(byte b) => b <= '9' ? b - '0' : (b | 0x20) - 'a' + 10;

    Token ScanBlockScalar(bool literal)
    {
        const string context = "while scanning a block scalar";
        int chomping = 0,
            increment = 0;
        var start = mark;
        text.Length = leadingBreak.Length = trailingBreaks.Length = 0;
        void Chomping()
        {
            if (Now is (byte)'+' or (byte)'-')
            {
                chomping = Now == '+' ? 1 : -1;
                Skip();
                Need(1);
            }
        }
        Skip();
        Need(1);
        Chomping();
        if (IsDigit(Now))
        {
            if (Now == '0')
                throw Problem(context, start, "found an indentation indicator equal to 0");
            increment = Now - '0';
            Skip();
            Need(1);
            if (chomping == 0)
                Chomping();
        }
        SkipRest(context, start);

        var end = mark;
        int column = increment == 0 ? 0 : Math.Max(indent, 0) + increment; // where the text begins, 0 if that is not yet known
        ScanBreaks(ref column, start, ref end);
        Need(1);
        bool leadingBlank = false;
        while (mark.Column == column && Now != 0)
        {
            bool blank = IsBlank(Now);
            if (!literal && leadingBreak.First == '\n' && !leadingBlank && !blank)
            {
                if (trailingBreaks.Length == 0)
                    text.Add((byte)' ');
                leadingBreak.Length = 0;
            }
            else
                text.Take(leadingBreak);
            text.Take(trailingBreaks);
            leadingBlank = blank;
            while (!IsBreakOrEnd)
            {
                Read(text);
                Need(1);
            }
            Need(2);
            if (Now != 0)
                ReadLine(leadingBreak);
            ScanBreaks(ref column, start, ref end);
        }
        if (chomping != -1)
            text.Take(leadingBreak);
        if (chomping == 1)
            text.Take(trailingBreaks);
        return new Token(T.Scalar, start, end) { Text = text.ToArray(), Style = literal ? 4 : 5 };
    }

    /// <summary>Indentation and empty lines in a block scalar. Finds the column of the text if it is not known.</summary>
    void ScanBreaks(ref int column, YamlMark start, ref YamlMark end)
    {
        int max = 0;
        end = mark;
        while (true)
        {
            Need(1);
            while ((column == 0 || mark.Column < column) && Now == ' ')
            {
                Skip();
                Need(1);
            }
            max = Math.Max(max, mark.Column);
            if ((column == 0 || mark.Column < column) && Now == '\t')
                throw Problem("while scanning a block scalar", start, "found a tab character where an indentation space is expected");
            if (!IsBreak())
                break;
            Need(2);
            ReadLine(trailingBreaks);
            end = mark;
        }
        if (column == 0)
            column = Math.Max(max, Math.Max(indent + 1, 1));
    }

    Token ScanFlowScalar(bool single)
    {
        const string context = "while scanning a quoted scalar";
        var quote = single ? '\'' : '"';
        var start = mark;
        text.Length = leadingBreak.Length = trailingBreaks.Length = whitespace.Length = 0;
        Skip();
        while (true)
        {
            Need(4);
            if (IsDocumentIndicator('-') || IsDocumentIndicator('.'))
                throw Problem(context, start, "found unexpected document indicator");
            if (Now == 0)
                throw Problem(context, start, "found unexpected end of stream");
            bool leadingBlanks = false;
            while (!IsBlankOrEnd())
            {
                if (single && Now == '\'' && At(1) == '\'')
                {
                    text.Add((byte)'\'');
                    Skip();
                    Skip();
                }
                else if (Now == quote)
                    break;
                else if (!single && Now == '\\' && IsBreak(1))
                {
                    Need(3);
                    Skip();
                    SkipLine();
                    leadingBlanks = true;
                    break;
                }
                else if (!single && Now == '\\')
                    ScanEscape(start);
                else
                    Read(text);
                Need(2);
            }
            Need(1);
            if (Now == quote)
                break;
            ScanWhitespace(ref leadingBlanks);
            if (leadingBlanks)
                Fold();
            else
                text.Take(whitespace);
        }
        Skip();
        return new Token(T.Scalar, start, mark) { Text = text.ToArray(), Style = single ? 2 : 3 };
    }

    /// <summary>Blanks and ends of lines inside a scalar. Blanks beside the end of a line do not count.</summary>
    /// <param name="plain">where a plain scalar began, in which tabs must not be used as indentation</param>
    void ScanWhitespace(ref bool leadingBlanks, YamlMark? plain = null)
    {
        while (true)
        {
            if (IsBlank(Now))
            {
                if (leadingBlanks && plain is { } start && mark.Column < indent + 1 && Now == '\t')
                    throw Problem("while scanning a plain scalar", start, "found a tab character that violates indentation");
                if (leadingBlanks)
                    Skip();
                else
                    Read(whitespace);
            }
            else if (IsBreak())
            {
                Need(2);
                if (leadingBlanks)
                    ReadLine(trailingBreaks);
                else
                {
                    whitespace.Length = 0;
                    ReadLine(leadingBreak);
                    leadingBlanks = true;
                }
            }
            else
                return;
            Need(1);
        }
    }

    /// <summary>One end of a line becomes a space. Of several, all but the first one stay.</summary>
    void Fold()
    {
        if (leadingBreak.First == '\n')
        {
            leadingBreak.Length = 0;
            if (trailingBreaks.Length == 0)
                text.Add((byte)' ');
        }
        text.Take(leadingBreak);
        text.Take(trailingBreaks);
    }

    void ScanEscape(YamlMark start)
    {
        const string context = "while parsing a quoted scalar";
        int code = At(1) switch
            {
                (byte)'0' => 0,
                (byte)'a' => 7,
                (byte)'b' => 8,
                (byte)'t' or (byte)'\t' => 9,
                (byte)'n' => 10,
                (byte)'v' => 11,
                (byte)'f' => 12,
                (byte)'r' => 13,
                (byte)'e' => 27,
                (byte)' ' or (byte)'"' or (byte)'/' or (byte)'\\' => At(1),
                (byte)'N' => 0x85,
                (byte)'_' => 0xa0,
                (byte)'L' => 0x2028,
                (byte)'P' => 0x2029,
                (byte)'x' or (byte)'u' or (byte)'U' => -1,
                _ => throw Problem(context, start, "found unknown escape character"),
            },
            length =
                code >= 0 ? 0
                : At(1) == 'x' ? 2
                : At(1) == 'u' ? 4
                : 8;
        Skip();
        Skip();
        if (length > 0)
        {
            Need(length);
            uint value = 0;
            for (int i = 0; i < length; i++)
            {
                if (!char.IsAsciiHexDigit((char)At(i)))
                    throw Problem(context, start, "did not find expected hexdecimal number");
                value = value << 4 | (uint)Hex(At(i));
            }
            if (value is >= 0xd800 and <= 0xdfff or > 0x10ffff)
                throw Problem(context, start, "found invalid Unicode character escape code");
            code = (int)value;
            for (int i = 0; i < length; i++)
                Skip();
        }
        Span<byte> bytes = stackalloc byte[4];
        text.Add(bytes[..new System.Text.Rune(code).EncodeToUtf8(bytes)]);
    }

    Token ScanPlainScalar()
    {
        YamlMark start = mark,
            end = mark;
        bool leadingBlanks = false;
        text.Length = leadingBreak.Length = trailingBreaks.Length = whitespace.Length = 0;
        while (true)
        {
            Need(4);
            if (IsDocumentIndicator('-') || IsDocumentIndicator('.') || Now == '#')
                break;
            while (!IsBlankOrEnd())
            {
                if (flowLevel > 0 && Now == ':' && At(1) is (byte)',' or (byte)'?' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}')
                    throw Problem("while scanning a plain scalar", start, "found unexpected ':'");
                if (Now == ':' && IsBlankOrEnd(1) || flowLevel > 0 && Now is (byte)',' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}')
                    break;
                if (leadingBlanks)
                {
                    Fold();
                    leadingBlanks = false;
                }
                else if (whitespace.Length > 0)
                    text.Take(whitespace);
                Read(text);
                end = mark;
                Need(2);
            }
            if (!IsBlank(Now) && !IsBreak())
                break;
            Need(1);
            ScanWhitespace(ref leadingBlanks, start);
            if (flowLevel == 0 && mark.Column < indent + 1)
                break;
        }
        if (leadingBlanks)
            simpleKeyAllowed = true;
        return new Token(T.Scalar, start, end) { Text = text.ToArray(), Style = 1 };
    }
}
