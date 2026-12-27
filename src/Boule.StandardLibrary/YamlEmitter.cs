namespace Boule.StandardLibrary;

/// <summary>
/// Writes YAML. It follows emitter.c of libyaml 0.2.6, which psych uses in CRuby, so that the text is the same, line by line. Problems are
/// YamlErrors.
/// </summary>
sealed class YamlEmitter
{
    enum State
    {
        StreamStart,
        FirstDocumentStart,
        DocumentStart,
        DocumentContent,
        DocumentEnd,
        FlowSequenceFirstItem,
        FlowSequenceItem,
        FlowMappingFirstKey,
        FlowMappingKey,
        FlowMappingSimpleValue,
        FlowMappingValue,
        BlockSequenceFirstItem,
        BlockSequenceItem,
        BlockMappingFirstKey,
        BlockMappingKey,
        BlockMappingSimpleValue,
        BlockMappingValue,
        End,
    }

    const int BufferSize = 16384;

    /// <summary>Takes a part of the text. Returns false if it could not be written.</summary>
    readonly Func<byte[], bool> write;
    byte[] buffer = new byte[256];
    int length;
    bool utf16,
        bigEndian;

    public bool Canonical;
    int indentation = 2,
        lineWidth;

    /// <summary>How far each level is indented, 2 to 9.</summary>
    public int Indentation
    {
        get => indentation;
        set => indentation = value is > 1 and < 10 ? value : 2;
    }

    /// <summary>Lines are broken behind this column, if they can be. -1 for never, and 0 for the usual 80.</summary>
    public int LineWidth
    {
        get => lineWidth;
        set => lineWidth = Math.Max(value, -1);
    }

    State state;
    readonly Stack<State> states = new();

    // Some events can only be written when the ones after them are known, such as the start of an empty sequence
    readonly List<YamlEvent> events = [];
    readonly Stack<int> indents = new();
    readonly List<(byte[] Handle, byte[] Prefix)> tagDirectives = [];
    int indent,
        flowLevel,
        column;
    bool mappingContext,
        simpleKeyContext,
        afterSpace, // the last character was a space, or an indicator that needs none
        afterIndentation; // only indentation and indicators such as "-" are on this line

    /// <summary>1 after a document without an end, 2 if the next one needs "..." before it, because a scalar would go on.</summary>
    int openEnded;

    // Of the first event
    byte[] anchor;
    bool isAlias;
    byte[] tagHandle,
        tagSuffix;
    Scalar scalar;

    struct Scalar
    {
        public byte[] Text;
        public bool Multiline,
            FlowPlain, // may be plain in a flow collection
            BlockPlain,
            SingleQuoted,
            Block;
        public int Style;
    }

    public YamlEmitter(Func<byte[], bool> write) => this.write = write;

    static YamlError Problem(string problem) => new(problem);

    /// <param name="encoding">as in Psych::Parser::UTF8 and so on</param>
    public void StartStream(int encoding)
    {
        if (state == State.StreamStart)
            (utf16, bigEndian) = (encoding is 2 or 3, encoding == 3);
        Emit(new YamlEvent(YamlEventType.StreamStart));
    }

    public void Emit(YamlEvent e)
    {
        events.Add(e);
        while (!NeedMoreEvents())
        {
            Analyze(events[0]);
            Step(events[0]);
            events.RemoveAt(0);
        }
    }

    bool NeedMoreEvents()
    {
        if (events.Count == 0)
            return true;
        int more = events[0].Type switch
        {
            YamlEventType.DocumentStart => 1,
            YamlEventType.SequenceStart => 2,
            YamlEventType.MappingStart => 3,
            _ => 0,
        };
        if (events.Count > more)
            return false;
        int level = 0;
        foreach (var e in events)
        {
            level += e.Type switch
            {
                YamlEventType.StreamStart or YamlEventType.DocumentStart or YamlEventType.SequenceStart or YamlEventType.MappingStart => 1,
                YamlEventType.StreamEnd or YamlEventType.DocumentEnd or YamlEventType.SequenceEnd or YamlEventType.MappingEnd => -1,
                _ => 0,
            };
            if (level == 0)
                return false;
        }
        return true;
    }

    void Step(YamlEvent e)
    {
        switch (state)
        {
            case State.StreamStart:
                EmitStreamStart(e);
                break;
            case State.FirstDocumentStart or State.DocumentStart:
                EmitDocumentStart(e, state == State.FirstDocumentStart);
                break;
            case State.DocumentContent:
                states.Push(State.DocumentEnd);
                EmitNode(e, false);
                break;
            case State.DocumentEnd:
                EmitDocumentEnd(e);
                break;
            case State.FlowSequenceFirstItem or State.FlowSequenceItem:
                EmitFlowSequenceItem(e, state == State.FlowSequenceFirstItem);
                break;
            case State.FlowMappingFirstKey or State.FlowMappingKey:
                EmitFlowMappingKey(e, state == State.FlowMappingFirstKey);
                break;
            case State.FlowMappingSimpleValue or State.FlowMappingValue:
                if (state == State.FlowMappingSimpleValue)
                    WriteIndicator(":", false);
                else
                {
                    BreakLongLine();
                    WriteIndicator(":", true);
                }
                states.Push(State.FlowMappingKey);
                EmitNode(e, true);
                break;
            case State.BlockSequenceFirstItem or State.BlockSequenceItem:
                EmitBlockSequenceItem(e, state == State.BlockSequenceFirstItem);
                break;
            case State.BlockMappingFirstKey or State.BlockMappingKey:
                EmitBlockMappingKey(e, state == State.BlockMappingFirstKey);
                break;
            case State.BlockMappingSimpleValue or State.BlockMappingValue:
                if (state == State.BlockMappingSimpleValue)
                    WriteIndicator(":", false);
                else
                {
                    WriteIndent();
                    WriteIndicator(":", true, indentation: true);
                }
                states.Push(State.BlockMappingKey);
                EmitNode(e, true);
                break;
            default:
                throw Problem("expected nothing after STREAM-END");
        }
    }

    void EmitStreamStart(YamlEvent e)
    {
        openEnded = 0;
        if (e.Type != YamlEventType.StreamStart)
            throw Problem("expected STREAM-START");
        if (lineWidth >= 0 && lineWidth <= indentation * 2)
            lineWidth = 80;
        if (lineWidth < 0)
            lineWidth = int.MaxValue;
        indent = -1;
        column = 0;
        afterSpace = afterIndentation = true;
        if (utf16)
        {
            Reserve();
            "\ufeff"u8.CopyTo(buffer.AsSpan(length));
            length += 3;
        }
        state = State.FirstDocumentStart;
    }

    void EmitDocumentStart(YamlEvent e, bool first)
    {
        if (e.Type == YamlEventType.StreamEnd)
        {
            if (openEnded == 2)
            {
                WriteIndicator("...", true);
                openEnded = 0;
                WriteIndent();
            }
            Flush();
            state = State.End;
            return;
        }
        if (e.Type != YamlEventType.DocumentStart)
            throw Problem("expected DOCUMENT-START or STREAM-END");

        if (e.Version is { } v && (v.Major != 1 || v.Minor is not (1 or 2)))
            throw Problem("incompatible %YAML directive");
        var directives = e.TagDirectives ?? [];
        foreach (var (handle, prefix) in directives)
        {
            CheckTagDirective(handle, prefix);
            if (!AddTagDirective(handle, prefix))
                throw Problem("duplicate %TAG directive");
        }
        foreach (var (handle, prefix) in YamlEvent.DefaultTagDirectives)
            AddTagDirective(handle, prefix);

        bool isImplicit = e.Implicit && first && !Canonical;
        if ((e.Version != null || directives.Count > 0) && openEnded > 0)
        {
            WriteIndicator("...", true);
            WriteIndent();
        }
        openEnded = 0;
        if (e.Version != null)
        {
            isImplicit = false;
            WriteIndicator("%YAML", true);
            WriteIndicator(e.Version?.Minor == 1 ? "1.1" : "1.2", true);
            WriteIndent();
        }
        foreach (var (handle, prefix) in directives)
        {
            isImplicit = false;
            WriteIndicator("%TAG", true);
            WriteWord(handle);
            WriteTagContent(prefix, true);
            WriteIndent();
        }
        if (!isImplicit)
        {
            WriteIndent();
            WriteIndicator("---", true);
            if (Canonical)
                WriteIndent();
        }
        state = State.DocumentContent;
    }

    static void CheckTagDirective(byte[] handle, byte[] prefix)
    {
        if (handle.Length == 0)
            throw Problem("tag handle must not be empty");
        if (handle[0] != '!')
            throw Problem("tag handle must start with '!'");
        if (handle[^1] != '!')
            throw Problem("tag handle must end with '!'");
        foreach (var b in handle.AsSpan(1..Math.Max(1, handle.Length - 1)))
            if (!YamlParser.IsAlpha(b))
                throw Problem("tag handle must contain alphanumerical characters only");
        if (prefix.Length == 0)
            throw Problem("tag prefix must not be empty");
    }

    bool AddTagDirective(byte[] handle, byte[] prefix)
    {
        foreach (var (known, _) in tagDirectives)
            if (known.AsSpan().SequenceEqual(handle))
                return false;
        tagDirectives.Add((handle, prefix));
        return true;
    }

    void EmitDocumentEnd(YamlEvent e)
    {
        if (e.Type != YamlEventType.DocumentEnd)
            throw Problem("expected DOCUMENT-END");
        WriteIndent();
        if (!e.Implicit)
        {
            WriteIndicator("...", true);
            openEnded = 0;
            WriteIndent();
        }
        else if (openEnded == 0)
            openEnded = 1;
        Flush();
        state = State.DocumentStart;
        tagDirectives.Clear();
    }

    void BreakLongLine()
    {
        if (Canonical || column > lineWidth)
            WriteIndent();
    }

    /// <summary>What comes before an item or the end of a flow collection. Returns whether it was the end.</summary>
    bool EmitFlow(YamlEvent e, bool first, YamlEventType end, string open, string close)
    {
        if (first)
        {
            WriteIndicator(open, true, space: true);
            IncreaseIndent(true, false);
            flowLevel++;
        }
        if (e.Type != end)
        {
            if (!first)
                WriteIndicator(",", false);
            BreakLongLine();
            return false;
        }
        flowLevel--;
        indent = indents.Pop();
        if (Canonical && !first)
        {
            WriteIndicator(",", false);
            WriteIndent();
        }
        WriteIndicator(close, false);
        state = states.Pop();
        return true;
    }

    void EmitFlowSequenceItem(YamlEvent e, bool first)
    {
        if (EmitFlow(e, first, YamlEventType.SequenceEnd, "[", "]"))
            return;
        states.Push(State.FlowSequenceItem);
        EmitNode(e, false);
    }

    void EmitFlowMappingKey(YamlEvent e, bool first)
    {
        if (EmitFlow(e, first, YamlEventType.MappingEnd, "{", "}"))
            return;
        bool simple = !Canonical && IsSimpleKey();
        if (!simple)
            WriteIndicator("?", true);
        states.Push(simple ? State.FlowMappingSimpleValue : State.FlowMappingValue);
        EmitNode(e, true, simple);
    }

    void EmitBlockSequenceItem(YamlEvent e, bool first)
    {
        if (first)
            IncreaseIndent(false, mappingContext && !afterIndentation);
        if (e.Type == YamlEventType.SequenceEnd)
        {
            indent = indents.Pop();
            state = states.Pop();
            return;
        }
        WriteIndent();
        WriteIndicator("-", true, indentation: true);
        states.Push(State.BlockSequenceItem);
        EmitNode(e, false);
    }

    void EmitBlockMappingKey(YamlEvent e, bool first)
    {
        if (first)
            IncreaseIndent(false, false);
        if (e.Type == YamlEventType.MappingEnd)
        {
            indent = indents.Pop();
            state = states.Pop();
            return;
        }
        WriteIndent();
        bool simple = IsSimpleKey();
        if (!simple)
            WriteIndicator("?", true, indentation: true);
        states.Push(simple ? State.BlockMappingSimpleValue : State.BlockMappingValue);
        EmitNode(e, true, simple);
    }

    void IncreaseIndent(bool flow, bool indentless)
    {
        indents.Push(indent);
        if (indent < 0)
            indent = flow ? indentation : 0;
        else if (!indentless)
            indent += indentation;
    }

    void EmitNode(YamlEvent e, bool mapping, bool simpleKey = false)
    {
        (mappingContext, simpleKeyContext) = (mapping, simpleKey);
        switch (e.Type)
        {
            case YamlEventType.Alias:
                WriteAnchor();
                if (simpleKey)
                    Put(' '); // otherwise the ':' would belong to the name
                state = states.Pop();
                break;
            case YamlEventType.Scalar:
                SelectStyle(e);
                WriteAnchor();
                WriteTag();
                IncreaseIndent(true, false);
                WriteScalar();
                indent = indents.Pop();
                state = states.Pop();
                break;
            case YamlEventType.SequenceStart:
                WriteAnchor();
                WriteTag();
                state = InFlow(e, YamlEventType.SequenceEnd) ? State.FlowSequenceFirstItem : State.BlockSequenceFirstItem;
                break;
            case YamlEventType.MappingStart:
                WriteAnchor();
                WriteTag();
                state = InFlow(e, YamlEventType.MappingEnd) ? State.FlowMappingFirstKey : State.BlockMappingFirstKey;
                break;
            default:
                throw Problem("expected SCALAR, SEQUENCE-START, MAPPING-START, or ALIAS");
        }
    }

    bool InFlow(YamlEvent e, YamlEventType end) => flowLevel > 0 || Canonical || e.Style == 2 || IsEmpty(end);

    bool IsEmpty(YamlEventType end) => events.Count > 1 && events[1].Type == end;

    /// <summary>Whether the first event is a key that can do without "?".</summary>
    bool IsSimpleKey()
    {
        int size = anchor?.Length ?? 0;
        switch (events[0].Type)
        {
            case YamlEventType.Alias:
                break;
            case YamlEventType.Scalar:
                if (scalar.Multiline)
                    return false;
                size += scalar.Text.Length;
                break;
            case YamlEventType.SequenceStart when IsEmpty(YamlEventType.SequenceEnd):
            case YamlEventType.MappingStart when IsEmpty(YamlEventType.MappingEnd):
                break;
            default:
                return false;
        }
        return size + (tagHandle?.Length ?? 0) + (tagSuffix?.Length ?? 0) <= 128;
    }

    void SelectStyle(YamlEvent e)
    {
        bool noTag = tagHandle == null && tagSuffix == null;
        if (noTag && !e.Implicit && !e.QuotedImplicit)
            throw Problem("neither tag nor implicit flags are specified");
        int style = e.Style == 0 ? 1 : e.Style;
        if (Canonical || simpleKeyContext && scalar.Multiline)
            style = 3;
        if (
            style == 1
            && (
                !(flowLevel > 0 ? scalar.FlowPlain : scalar.BlockPlain)
                || scalar.Text.Length == 0 && (flowLevel > 0 || simpleKeyContext)
                || noTag && !e.Implicit
            )
        )
            style = 2;
        if (style == 2 && !scalar.SingleQuoted || style is 4 or 5 && (!scalar.Block || flowLevel > 0 || simpleKeyContext))
            style = 3;
        if (noTag && !e.QuotedImplicit && style != 1)
            tagHandle = "!"u8.ToArray();
        scalar.Style = style;
    }

    // ---- what an event has

    void Analyze(YamlEvent e)
    {
        anchor = tagHandle = tagSuffix = null;
        scalar = default;
        if (e.Type is not (YamlEventType.Alias or YamlEventType.Scalar or YamlEventType.SequenceStart or YamlEventType.MappingStart))
            return;
        isAlias = e.Type == YamlEventType.Alias;
        if (e.Anchor != null || isAlias)
        {
            var what = isAlias ? "alias" : "anchor";
            if (e.Anchor is null or [])
                throw Problem($"{what} value must not be empty");
            foreach (var b in e.Anchor)
                if (!YamlParser.IsAlpha(b))
                    throw Problem($"{what} value must contain alphanumerical characters only");
            anchor = e.Anchor;
        }
        if (e.Tag != null && (Canonical || !e.Implicit && !e.QuotedImplicit))
            AnalyzeTag(e.Tag);
        if (e.Type == YamlEventType.Scalar)
            AnalyzeScalar(e.Value);
    }

    void AnalyzeTag(byte[] tag)
    {
        if (tag.Length == 0)
            throw Problem("tag value must not be empty");
        foreach (var (handle, prefix) in tagDirectives)
            if (prefix.Length < tag.Length && tag.AsSpan().StartsWith(prefix))
            {
                (tagHandle, tagSuffix) = (handle, tag[prefix.Length..]);
                return;
            }
        tagSuffix = tag;
    }

    static byte At(byte[] s, int i) => i < s.Length ? s[i] : (byte)0;

    static bool IsBreak(byte[] s, int i) =>
        At(s, i) switch
        {
            (byte)'\r' or (byte)'\n' => true,
            0xc2 => At(s, i + 1) == 0x85,
            0xe2 => At(s, i + 1) == 0x80 && At(s, i + 2) is 0xa8 or 0xa9,
            _ => false,
        };

    static bool IsBlankOrEnd(byte[] s, int i) => At(s, i) is (byte)' ' or (byte)'\t' or 0 || IsBreak(s, i);

    static bool IsPrintable(byte[] s, int i) =>
        s[i] switch
        {
            0x0a or (>= 0x20 and <= 0x7e) or (> 0xc2 and < 0xed) or 0xee => true,
            0xc2 => At(s, i + 1) >= 0xa0,
            0xed => At(s, i + 1) < 0xa0,
            // not U+FEFF, U+FFFE and U+FFFF
            0xef => (At(s, i + 1), At(s, i + 2)) is not ((0xbb, 0xbf) or (0xbf, 0xbe or 0xbf)),
            _ => false,
        };

    /// <summary>Finds the styles in which a scalar can be written.</summary>
    void AnalyzeScalar(byte[] s)
    {
        if (s.Length == 0)
        {
            scalar = new Scalar { Text = s, BlockPlain = true, SingleQuoted = true };
            return;
        }
        bool start = s.AsSpan().StartsWith("---"u8) || s.AsSpan().StartsWith("..."u8);
        bool blockIndicators = start,
            flowIndicators = start,
            breaks = false,
            special = false,
            breakSpace = false, // a space after the end of a line
            spaceBreak = false,
            afterSpace = false,
            afterBreak = false,
            afterBlank = true;
        for (int i = 0; i < s.Length; )
        {
            var c = (char)s[i];
            int next = i + YamlParser.Width(s[i]);
            switch (c)
            {
                case ',' or '[' or ']' or '{' or '}':
                    flowIndicators = true;
                    blockIndicators |= i == 0;
                    break;
                case '&' or '*' or '!' or '|' or '>' or '\'' or '"' or '%' or '@' or '`' when i == 0:
                    flowIndicators = blockIndicators = true;
                    break;
                case '?' or ':':
                    flowIndicators = true;
                    blockIndicators |= (c == ':' || i == 0) && IsBlankOrEnd(s, next);
                    break;
                case '#' when afterBlank:
                case '-' when i == 0 && IsBlankOrEnd(s, next):
                    flowIndicators = blockIndicators = true;
                    break;
            }
            special |= !IsPrintable(s, i);
            bool space = c == ' ',
                lineEnd = IsBreak(s, i);
            breaks |= lineEnd;
            breakSpace |= space && afterBreak;
            spaceBreak |= lineEnd && afterSpace;
            (afterSpace, afterBreak) = (space, lineEnd);
            afterBlank = IsBlankOrEnd(s, i);
            i = next;
        }
        bool around = s[0] == ' ' || IsBreak(s, 0) || afterSpace || afterBreak, // spaces or ends of lines
            quoted = around || breakSpace || spaceBreak || special || breaks;
        scalar = new Scalar
        {
            Text = s,
            Multiline = breaks,
            FlowPlain = !quoted && !flowIndicators,
            BlockPlain = !quoted && !blockIndicators,
            SingleQuoted = !breakSpace && !spaceBreak && !special,
            Block = !afterSpace && !spaceBreak && !special,
        };
    }

    // ---- writing

    /// <summary>Makes room for one character and a bit more.</summary>
    void Reserve()
    {
        if (length + 5 < buffer.Length)
            return;
        if (buffer.Length < BufferSize)
            Array.Resize(ref buffer, buffer.Length * 4);
        else
            Flush();
    }

    void Flush()
    {
        if (length == 0)
            return;
        var part = buffer.AsSpan(0, length).ToArray();
        if (utf16)
            part = System.Text.Encoding.Convert(System.Text.Encoding.UTF8, bigEndian ? System.Text.Encoding.BigEndianUnicode : System.Text.Encoding.Unicode, part);
        length = 0;
        if (!write(part))
            throw Problem("write error");
    }

    void Put(char c)
    {
        Reserve();
        buffer[length++] = (byte)c;
        column++;
    }

    void PutBreak()
    {
        Put('\n');
        column = 0;
    }

    /// <summary>Writes the character at the position and goes to the next one.</summary>
    void Write(byte[] s, ref int i)
    {
        Reserve();
        for (int width = YamlParser.Width(s[i]); width > 0; width--)
            buffer[length++] = s[i++];
        column++;
    }

    void WriteBreak(byte[] s, ref int i)
    {
        Write(s, ref i);
        column = 0;
    }

    void WriteIndent()
    {
        int to = Math.Max(indent, 0);
        if (!afterIndentation || column > to || column == to && !afterSpace)
            PutBreak();
        while (column < to)
            Put(' ');
        afterSpace = afterIndentation = true;
    }

    /// <param name="needsSpace">whether a space must be before it</param>
    /// <param name="space">whether no space is needed after it</param>
    /// <param name="indentation">whether a block may begin on the same line after it</param>
    void WriteIndicator(string indicator, bool needsSpace, bool space = false, bool indentation = false)
    {
        if (needsSpace && !afterSpace)
            Put(' ');
        foreach (var c in indicator)
            Put(c);
        afterSpace = space;
        afterIndentation &= indentation;
    }

    /// <summary>The handle of a tag, or the name of an anchor.</summary>
    void WriteWord(byte[] word, bool needsSpace = true)
    {
        if (needsSpace && !afterSpace)
            Put(' ');
        for (int i = 0; i < word.Length; )
            Write(word, ref i);
        afterSpace = afterIndentation = false;
    }

    void WriteAnchor()
    {
        if (anchor == null)
            return;
        WriteIndicator(isAlias ? "*" : "&", true);
        WriteWord(anchor, false);
    }

    void WriteTag()
    {
        if (tagHandle != null)
        {
            WriteWord(tagHandle);
            if (tagSuffix != null)
                WriteTagContent(tagSuffix, false);
        }
        else if (tagSuffix != null)
        {
            WriteIndicator("!<", true);
            WriteTagContent(tagSuffix, false);
            WriteIndicator(">", false);
        }
    }

    void WriteTagContent(byte[] s, bool needsSpace)
    {
        if (needsSpace && !afterSpace)
            Put(' ');
        foreach (var b in s)
            if (YamlParser.IsAlpha(b) || ";/?:@&=+$,.~*'()[]".Contains((char)b))
                Put((char)b);
            else
            {
                Put('%');
                Put("0123456789ABCDEF"[b >> 4]);
                Put("0123456789ABCDEF"[b & 15]);
            }
        afterSpace = afterIndentation = false;
    }

    void WriteScalar()
    {
        switch (scalar.Style)
        {
            case 1:
                WritePlain(scalar.Text, !simpleKeyContext);
                break;
            case 2:
                WriteSingleQuoted(scalar.Text, !simpleKeyContext);
                break;
            case 3:
                WriteDoubleQuoted(scalar.Text, !simpleKeyContext);
                break;
            case 4:
                WriteLiteral(scalar.Text);
                break;
            default:
                WriteFolded(scalar.Text);
                break;
        }
    }

    void WritePlain(byte[] s, bool mayBreak)
    {
        if (!afterSpace && (s.Length > 0 || flowLevel > 0))
            Put(' ');
        WriteFlowText(s, mayBreak, false);
        afterSpace = afterIndentation = false;
    }

    void WriteSingleQuoted(byte[] s, bool mayBreak)
    {
        WriteIndicator("'", true);
        if (WriteFlowText(s, mayBreak, true))
            WriteIndent();
        WriteIndicator("'", false);
        afterSpace = afterIndentation = false;
    }

    /// <summary>Returns whether the last character was the end of a line.</summary>
    bool WriteFlowText(byte[] s, bool mayBreak, bool quoted)
    {
        bool spaces = false,
            breaks = false;
        for (int i = 0; i < s.Length; )
            if (s[i] == ' ')
            {
                if (mayBreak && !spaces && column > lineWidth && At(s, i + 1) != ' ' && !(quoted && (i == 0 || i == s.Length - 1)))
                {
                    WriteIndent();
                    i++;
                }
                else
                    Write(s, ref i);
                spaces = true;
            }
            else if (IsBreak(s, i))
            {
                if (!breaks && s[i] == '\n')
                    PutBreak();
                WriteBreak(s, ref i);
                afterIndentation = breaks = true;
            }
            else
            {
                if (breaks)
                    WriteIndent();
                if (quoted && s[i] == '\'')
                    Put('\'');
                Write(s, ref i);
                afterIndentation = spaces = breaks = false;
            }
        return breaks;
    }

    void WriteDoubleQuoted(byte[] s, bool mayBreak)
    {
        bool spaces = false;
        WriteIndicator("\"", true);
        for (int i = 0; i < s.Length; )
            if (!IsPrintable(s, i) || IsBreak(s, i) || s[i] is (byte)'"' or (byte)'\\')
            {
                System.Text.Rune.DecodeFromUtf8(s.AsSpan(i), out var c, out _);
                WriteEscape(c.Value);
                i += YamlParser.Width(s[i]);
                spaces = false;
            }
            else if (s[i] == ' ')
            {
                if (mayBreak && !spaces && column > lineWidth && i > 0 && i < s.Length - 1)
                {
                    WriteIndent();
                    if (s[i + 1] == ' ')
                        Put('\\');
                    i++;
                }
                else
                    Write(s, ref i);
                spaces = true;
            }
            else
            {
                Write(s, ref i);
                spaces = false;
            }
        WriteIndicator("\"", false);
        afterSpace = afterIndentation = false;
    }

    void WriteEscape(int code)
    {
        Put('\\');
        char name = code switch
        {
            0 => '0',
            7 => 'a',
            8 => 'b',
            9 => 't',
            10 => 'n',
            11 => 'v',
            12 => 'f',
            13 => 'r',
            27 => 'e',
            '"' or '\\' => (char)code,
            0x85 => 'N',
            0xa0 => '_',
            0x2028 => 'L',
            0x2029 => 'P',
            <= 0xff => 'x',
            <= 0xffff => 'u',
            _ => 'U',
        };
        Put(name);
        if (name is 'x' or 'u' or 'U')
            foreach (var digit in code.ToString(name == 'x' ? "X2" : name == 'u' ? "X4" : "X8"))
                Put(digit);
    }

    /// <summary>What stands behind "|" or ">": the indentation if it cannot be seen, and what to do with the ends of lines at the end.</summary>
    void WriteBlockHints(byte[] s)
    {
        if (At(s, 0) == ' ' || IsBreak(s, 0))
            WriteIndicator(indentation.ToString(), false);
        openEnded = 0;
        int last = Before(s.Length);
        if (last < 0 || !IsBreak(s, last))
            WriteIndicator("-", false);
        else if (last == 0 || IsBreak(s, Before(last)))
        {
            WriteIndicator("+", false);
            openEnded = 2;
        }

        int Before(int i)
        {
            do
                i--;
            while (i > 0 && (s[i] & 0xc0) == 0x80);
            return i;
        }
    }

    void StartBlockScalar(string indicator, byte[] s)
    {
        WriteIndicator(indicator, true);
        WriteBlockHints(s);
        PutBreak();
        afterSpace = afterIndentation = true;
    }

    void WriteLiteral(byte[] s)
    {
        bool breaks = true;
        StartBlockScalar("|", s);
        for (int i = 0; i < s.Length; )
            if (IsBreak(s, i))
            {
                WriteBreak(s, ref i);
                afterIndentation = breaks = true;
            }
            else
            {
                if (breaks)
                    WriteIndent();
                Write(s, ref i);
                afterIndentation = breaks = false;
            }
    }

    void WriteFolded(byte[] s)
    {
        bool breaks = true,
            leadingSpaces = true;
        StartBlockScalar(">", s);
        for (int i = 0; i < s.Length; )
            if (IsBreak(s, i))
            {
                if (!breaks && !leadingSpaces && s[i] == '\n')
                {
                    int next = i;
                    while (IsBreak(s, next))
                        next += YamlParser.Width(s[next]);
                    if (!IsBlankOrEnd(s, next))
                        PutBreak();
                }
                WriteBreak(s, ref i);
                afterIndentation = breaks = true;
            }
            else
            {
                if (breaks)
                {
                    WriteIndent();
                    leadingSpaces = s[i] is (byte)' ' or (byte)'\t';
                }
                if (!breaks && s[i] == ' ' && At(s, i + 1) != ' ' && column > lineWidth)
                {
                    WriteIndent();
                    i++;
                }
                else
                    Write(s, ref i);
                afterIndentation = breaks = false;
            }
    }
}
