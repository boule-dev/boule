namespace Boule.StandardLibrary;

enum YamlEventType
{
    StreamStart,
    StreamEnd,
    DocumentStart,
    DocumentEnd,
    Alias,
    Scalar,
    SequenceStart,
    SequenceEnd,
    MappingStart,
    MappingEnd,
}

/// <summary>What YamlParser gives, and YamlEmitter takes.</summary>
sealed class YamlEvent(YamlEventType type, YamlMark start = default, YamlMark end = default)
{
    public readonly YamlEventType Type = type;
    public readonly YamlMark Start = start,
        End = end;

    // null if there is none. They are in UTF-8.
    public byte[] Anchor,
        Tag,
        Value;

    /// <summary>
    /// Of a document, that its start or end is not written. Of a collection, that its tag may be left out. Of a scalar, that
    /// the tag may be left out if the scalar is plain.
    /// </summary>
    public bool Implicit;

    /// <summary>The tag may be left out if the scalar is quoted.</summary>
    public bool QuotedImplicit;

    /// <summary>Of a scalar 1 plain, 2 single quoted, 3 double quoted, 4 literal, 5 folded. Of a collection 1 block, 2 flow. 0 for any.</summary>
    public int Style;

    public (int Major, int Minor)? Version;
    public List<(byte[] Handle, byte[] Prefix)> TagDirectives;

    public static readonly (byte[] Handle, byte[] Prefix)[] DefaultTagDirectives = [("!"u8.ToArray(), "!"u8.ToArray()), ("!!"u8.ToArray(), "tag:yaml.org,2002:"u8.ToArray())];
}

/// <summary>This part follows parser.c, which makes events of the tokens.</summary>
sealed partial class YamlParser
{
    enum State
    {
        StreamStart,
        ImplicitDocumentStart,
        DocumentStart,
        DocumentContent,
        DocumentEnd,
        BlockNode,
        BlockSequenceFirstEntry,
        BlockSequenceEntry,
        IndentlessSequenceEntry,
        BlockMappingFirstKey,
        BlockMappingKey,
        BlockMappingValue,
        FlowSequenceFirstEntry,
        FlowSequenceEntry,
        FlowSequenceEntryMappingKey,
        FlowSequenceEntryMappingValue,
        FlowSequenceEntryMappingEnd,
        FlowMappingFirstKey,
        FlowMappingKey,
        FlowMappingValue,
        FlowMappingEmptyValue,
        End,
    }

    State state;
    readonly Stack<State> states = new();
    readonly Stack<YamlMark> marks = new(); // where the collections began, for messages
    readonly List<(byte[] Handle, byte[] Prefix)> tagDirectives = [];

    /// <summary>The next event, or null after the last one.</summary>
    public YamlEvent Parse() =>
        streamEnded
            ? null
            : state switch
            {
                State.StreamStart => ParseStreamStart(),
                State.ImplicitDocumentStart => ParseDocumentStart(true),
                State.DocumentStart => ParseDocumentStart(false),
                State.DocumentContent => ParseDocumentContent(),
                State.DocumentEnd => ParseDocumentEnd(),
                State.BlockNode => ParseNode(true, false),
                State.BlockSequenceFirstEntry => ParseBlockSequenceEntry(true),
                State.BlockSequenceEntry => ParseBlockSequenceEntry(false),
                State.IndentlessSequenceEntry => ParseIndentlessSequenceEntry(),
                State.BlockMappingFirstKey => ParseBlockMappingKey(true),
                State.BlockMappingKey => ParseBlockMappingKey(false),
                State.BlockMappingValue => ParseBlockMappingValue(),
                State.FlowSequenceFirstEntry => ParseFlowSequenceEntry(true),
                State.FlowSequenceEntry => ParseFlowSequenceEntry(false),
                State.FlowSequenceEntryMappingKey => ParseFlowSequenceEntryMappingKey(),
                State.FlowSequenceEntryMappingValue => ParseFlowSequenceEntryMappingValue(),
                State.FlowSequenceEntryMappingEnd => ParseFlowSequenceEntryMappingEnd(),
                State.FlowMappingFirstKey => ParseFlowMappingKey(true),
                State.FlowMappingKey => ParseFlowMappingKey(false),
                State.FlowMappingValue => ParseFlowMappingValue(false),
                State.FlowMappingEmptyValue => ParseFlowMappingValue(true),
                _ => null,
            };

    /// <summary>An event without anything else, that ends a collection for example, and takes the token.</summary>
    YamlEvent TakeAs(YamlEventType type, Token token)
    {
        Next();
        return new YamlEvent(type, token.Start, token.End);
    }

    YamlEvent EndCollection(YamlEventType type, Token token)
    {
        state = states.Pop();
        marks.Pop();
        return TakeAs(type, token);
    }

    /// <summary>A node that is left out.</summary>
    static YamlEvent Empty(YamlMark place) => new(YamlEventType.Scalar, place, place) { Value = [], Implicit = true, Style = 1 };

    /// <summary>A node, after which the parser is in another state.</summary>
    YamlEvent NodeThen(State then, bool block, bool indentlessSequence = false)
    {
        states.Push(then);
        return ParseNode(block, indentlessSequence);
    }

    YamlEvent EmptyThen(State then, YamlMark place)
    {
        state = then;
        return Empty(place);
    }

    YamlEvent ParseStreamStart()
    {
        var token = Peek();
        state = State.ImplicitDocumentStart;
        Next();
        return new YamlEvent(YamlEventType.StreamStart, token.Start, token.Start);
    }

    YamlEvent ParseDocumentStart(bool isImplicit)
    {
        var token = Peek();
        if (!isImplicit)
            while (token.Type == T.DocumentEnd)
            {
                Next();
                token = Peek();
            }
        if (token.Type == T.StreamEnd)
        {
            state = State.End;
            return TakeAs(YamlEventType.StreamEnd, token);
        }
        if (isImplicit && token.Type is not (T.VersionDirective or T.TagDirective or T.DocumentStart))
        {
            ReadDirectives(out _, out _);
            states.Push(State.DocumentEnd);
            state = State.BlockNode;
            return new YamlEvent(YamlEventType.DocumentStart, token.Start, token.Start) { Implicit = true };
        }
        var start = token.Start;
        ReadDirectives(out var version, out var directives);
        token = Peek();
        if (token.Type != T.DocumentStart)
            throw new YamlError("did not find expected <document start>");
        states.Push(State.DocumentEnd);
        state = State.DocumentContent;
        Next();
        return new YamlEvent(YamlEventType.DocumentStart, start, token.End) { Version = version, TagDirectives = directives };
    }

    YamlEvent ParseDocumentContent()
    {
        var token = Peek();
        return token.Type is T.VersionDirective or T.TagDirective or T.DocumentStart or T.DocumentEnd or T.StreamEnd
            ? EmptyThen(states.Pop(), token.Start)
            : ParseNode(true, false);
    }

    YamlEvent ParseDocumentEnd()
    {
        var token = Peek();
        bool ended = token.Type == T.DocumentEnd;
        if (ended)
            Next();
        tagDirectives.Clear();
        state = State.DocumentStart;
        return new YamlEvent(YamlEventType.DocumentEnd, token.Start, ended ? token.End : token.Start) { Implicit = !ended };
    }

    YamlEvent ParseNode(bool block, bool indentlessSequence)
    {
        var token = Peek();
        if (token.Type == T.Alias)
        {
            state = states.Pop();
            Next();
            return new YamlEvent(YamlEventType.Alias, token.Start, token.End) { Anchor = token.Text };
        }

        YamlMark start = token.Start,
            end = token.Start;
        Token anchor = null,
            tag = null;
        // One of each, in any order
        while (token.Type == T.Anchor && anchor == null || token.Type == T.Tag && tag == null)
        {
            if (token.Type == T.Anchor)
                anchor = token;
            else
                tag = token;
            end = token.End;
            Next();
            token = Peek();
        }
        var name = tag == null ? null : FullTag(tag, start);
        bool isImplicit = name is null or [];

        YamlEvent Node(YamlEventType type, State then, int style)
        {
            state = then;
            return new YamlEvent(type, start, token.End) { Anchor = anchor?.Text, Tag = name, Implicit = isImplicit, Style = style };
        }

        switch (token.Type)
        {
            case T.BlockEntry when indentlessSequence:
                return Node(YamlEventType.SequenceStart, State.IndentlessSequenceEntry, 1);
            case T.Scalar:
                var scalar = Node(YamlEventType.Scalar, states.Pop(), token.Style);
                scalar.Value = token.Text;
                scalar.Implicit = token.Style == 1 && name == null || name is [(byte)'!'];
                scalar.QuotedImplicit = !scalar.Implicit && name == null;
                Next();
                return scalar;
            case T.FlowSequenceStart:
                return Node(YamlEventType.SequenceStart, State.FlowSequenceFirstEntry, 2);
            case T.FlowMappingStart:
                return Node(YamlEventType.MappingStart, State.FlowMappingFirstKey, 2);
            case T.BlockSequenceStart when block:
                return Node(YamlEventType.SequenceStart, State.BlockSequenceFirstEntry, 1);
            case T.BlockMappingStart when block:
                return Node(YamlEventType.MappingStart, State.BlockMappingFirstKey, 1);
        }
        if (anchor == null && name == null)
            throw Problem(block ? "while parsing a block node" : "while parsing a flow node", start, "did not find expected node content");
        state = states.Pop();
        return new YamlEvent(YamlEventType.Scalar, start, end)
        {
            Anchor = anchor?.Text,
            Tag = name,
            Value = [],
            Implicit = isImplicit,
            Style = 1,
        };
    }

    byte[] FullTag(Token tag, YamlMark start)
    {
        if (tag.Text.Length == 0)
            return tag.Suffix;
        foreach (var (handle, prefix) in tagDirectives)
            if (handle.AsSpan().SequenceEqual(tag.Text))
                return [.. prefix, .. tag.Suffix];
        throw Problem("while parsing a node", start, "found undefined tag handle");
    }

    /// <summary>For the token that begins a block or flow collection.</summary>
    void Begin()
    {
        marks.Push(Peek().Start);
        Next();
    }

    YamlEvent ParseBlockSequenceEntry(bool first)
    {
        if (first)
            Begin();
        var token = Peek();
        if (token.Type == T.BlockEnd)
            return EndCollection(YamlEventType.SequenceEnd, token);
        if (token.Type != T.BlockEntry)
            throw Problem("while parsing a block collection", marks.Pop(), "did not find expected '-' indicator");
        Next();
        return Peek().Type is T.BlockEntry or T.BlockEnd
            ? EmptyThen(State.BlockSequenceEntry, token.End)
            : NodeThen(State.BlockSequenceEntry, true);
    }

    /// <summary>A sequence as a value in a mapping, with its "-" in the column of the key.</summary>
    YamlEvent ParseIndentlessSequenceEntry()
    {
        var token = Peek();
        if (token.Type != T.BlockEntry)
        {
            state = states.Pop();
            return new YamlEvent(YamlEventType.SequenceEnd, token.Start, token.Start);
        }
        Next();
        return Peek().Type is T.BlockEntry or T.Key or T.Value or T.BlockEnd
            ? EmptyThen(State.IndentlessSequenceEntry, token.End)
            : NodeThen(State.IndentlessSequenceEntry, true);
    }

    YamlEvent ParseBlockMappingKey(bool first)
    {
        if (first)
            Begin();
        var token = Peek();
        if (token.Type == T.BlockEnd)
            return EndCollection(YamlEventType.MappingEnd, token);
        if (token.Type != T.Key)
            throw Problem("while parsing a block mapping", marks.Pop(), "did not find expected key");
        Next();
        return Peek().Type is T.Key or T.Value or T.BlockEnd
            ? EmptyThen(State.BlockMappingValue, token.End)
            : NodeThen(State.BlockMappingValue, true, true);
    }

    YamlEvent ParseBlockMappingValue()
    {
        var token = Peek();
        if (token.Type != T.Value)
            return EmptyThen(State.BlockMappingKey, token.Start);
        Next();
        return Peek().Type is T.Key or T.Value or T.BlockEnd
            ? EmptyThen(State.BlockMappingKey, token.End)
            : NodeThen(State.BlockMappingKey, true, true);
    }

    YamlEvent ParseFlowSequenceEntry(bool first)
    {
        if (first)
            Begin();
        var token = Peek();
        if (token.Type != T.FlowSequenceEnd && !first)
        {
            if (token.Type != T.FlowEntry)
                throw Problem("while parsing a flow sequence", marks.Pop(), "did not find expected ',' or ']'");
            Next();
            token = Peek();
        }
        if (token.Type == T.FlowSequenceEnd)
            return EndCollection(YamlEventType.SequenceEnd, token);
        if (token.Type != T.Key)
            return NodeThen(State.FlowSequenceEntry, false);
        // [a: 1] has a mapping with one pair
        state = State.FlowSequenceEntryMappingKey;
        Next();
        return new YamlEvent(YamlEventType.MappingStart, token.Start, token.End) { Implicit = true, Style = 2 };
    }

    YamlEvent ParseFlowSequenceEntryMappingKey()
    {
        var token = Peek();
        if (token.Type is not (T.Value or T.FlowEntry or T.FlowSequenceEnd))
            return NodeThen(State.FlowSequenceEntryMappingValue, false);
        if (token.Type == T.FlowSequenceEnd)
            return EmptyThen(State.FlowSequenceEntryMappingValue, token.Start);
        Next();
        return EmptyThen(State.FlowSequenceEntryMappingValue, token.End);
    }

    YamlEvent ParseFlowSequenceEntryMappingValue()
    {
        var token = Peek();
        if (token.Type == T.Value)
        {
            Next();
            token = Peek();
            if (token.Type is not (T.FlowEntry or T.FlowSequenceEnd))
                return NodeThen(State.FlowSequenceEntryMappingEnd, false);
        }
        return EmptyThen(State.FlowSequenceEntryMappingEnd, token.Start);
    }

    YamlEvent ParseFlowSequenceEntryMappingEnd()
    {
        var token = Peek();
        state = State.FlowSequenceEntry;
        return new YamlEvent(YamlEventType.MappingEnd, token.Start, token.Start);
    }

    YamlEvent ParseFlowMappingKey(bool first)
    {
        if (first)
            Begin();
        var token = Peek();
        if (token.Type != T.FlowMappingEnd && !first)
        {
            if (token.Type != T.FlowEntry)
                throw Problem("while parsing a flow mapping", marks.Pop(), "did not find expected ',' or '}'");
            Next();
            token = Peek();
        }
        if (token.Type == T.FlowMappingEnd)
            return EndCollection(YamlEventType.MappingEnd, token);
        if (token.Type != T.Key)
            return NodeThen(State.FlowMappingEmptyValue, false);
        Next();
        token = Peek();
        return token.Type is T.Value or T.FlowEntry or T.FlowMappingEnd
            ? EmptyThen(State.FlowMappingValue, token.Start)
            : NodeThen(State.FlowMappingValue, false);
    }

    /// <param name="empty">the key had no "?" and no ":"</param>
    YamlEvent ParseFlowMappingValue(bool empty)
    {
        var token = Peek();
        if (!empty && token.Type == T.Value)
        {
            Next();
            token = Peek();
            if (token.Type is not (T.FlowEntry or T.FlowMappingEnd))
                return NodeThen(State.FlowMappingKey, false);
        }
        return EmptyThen(State.FlowMappingKey, token.Start);
    }

    void ReadDirectives(out (int, int)? version, out List<(byte[], byte[])> directives)
    {
        version = null;
        directives = [];
        Token token;
        while ((token = Peek()).Type is T.VersionDirective or T.TagDirective)
        {
            if (token.Type == T.VersionDirective)
            {
                if (version != null)
                    throw new YamlError("found duplicate %YAML directive");
                if (token.Major != 1 || token.Minor is not (1 or 2))
                    throw new YamlError("found incompatible YAML document");
                version = (token.Major, token.Minor);
            }
            else
            {
                if (!AddTagDirective(token.Text, token.Suffix))
                    throw new YamlError("found duplicate %TAG directive");
                directives.Add((token.Text, token.Suffix));
            }
            Next();
        }
        foreach (var (handle, prefix) in YamlEvent.DefaultTagDirectives)
            AddTagDirective(handle, prefix);
    }

    /// <summary>Returns false if the handle has one already, which stays.</summary>
    bool AddTagDirective(byte[] handle, byte[] prefix)
    {
        foreach (var (known, _) in tagDirectives)
            if (known.AsSpan().SequenceEqual(handle))
                return false;
        tagDirectives.Add((handle, prefix));
        return true;
    }
}
