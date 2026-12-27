using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

sealed class YamlParserObj(RClass c) : RObject(c)
{
    public YamlParser Parser; // null before and after a text that has an error
    public bool Parsing;
}

sealed class YamlEmitterObj : RObject
{
    public Value Io;
    public readonly YamlEmitter Emitter;

    public YamlEmitterObj(RClass c)
        : base(c) =>
        Emitter = new YamlEmitter(part => ToInt(Send(Io, "write", new RString(part) { Enc = REnc.Utf8 })) != 0);
}

/// <summary>What psych has in C, which is between libyaml and the Ruby files of psych.</summary>
static class Psych
{
    // ---- Psych::Parser

    static YamlParser Open(Value source)
    {
        if (Responds(source, "read"))
        {
            var outside = Send(source, "external_encoding").O as REnc;
            return new YamlParser(
                outside == REnc.Utf8 || outside == REnc.Ascii ? 1 : Utf16(outside),
                size => Send(source, "read", (long)size) is { IsNil: false } part ? Bytes(ToStr(part), size) : default
            );
        }
        var text = ToStr(source);
        int encoding = Utf16(text.Enc);
        if (encoding == 0)
            (text, encoding) = (ToUtf8(text), 1);
        var rest = Bytes(text);
        return new YamlParser(encoding, size =>
        {
            var part = rest[..Math.Min(size, rest.Length)];
            rest = rest[part.Length..];
            return part;
        });
    }

    static ReadOnlyMemory<byte> Bytes(RString s) => s.B.AsMemory(0, s.L);

    /// <summary>The program's read method may give more than it was asked for. The rest is lost, but no character is cut.</summary>
    static ReadOnlyMemory<byte> Bytes(RString s, int size)
    {
        if (s.L > size)
        {
            if (s.Enc == REnc.Utf8)
                while (size > 0 && (s.B[size] & 0xc0) == 0x80)
                    size--;
            else if (Utf16(s.Enc) != 0)
                size &= ~1;
        }
        return s.B.AsMemory(0, Math.Min(size, s.L));
    }

    static int Utf16(REnc encoding) =>
        encoding?.Name switch
        {
            "UTF-16LE" => 2,
            "UTF-16BE" => 3,
            _ => 0,
        };

    /// <summary>In UTF-8 if that is possible. Otherwise it stays as it is.</summary>
    static RString ToUtf8(RString s) => In(s, REnc.Utf8);

    static RString In(RString s, REnc encoding)
    {
        if (s.Enc == encoding || s.Enc == REnc.Binary)
            return s;
        if (s.Ascii)
            return new RString(s.Sp.ToArray()) { Enc = encoding };
        var before = SaveError();
        try
        {
            return ToStr(Send(s, "encode", encoding));
        }
        catch (RubyError)
        {
            RestoreError(before);
            return s;
        }
    }

    static Value Parse(YamlParserObj self, Value handler, Value source, Value path)
    {
        if (self.Parsing)
            throw Err(Module("Psych", "Exception"), "parser is already parsing, it cannot be reused from a handler callback");
        self.Parsing = true;
        try
        {
            return ParseAll(self, handler, source, path);
        }
        finally
        {
            self.Parsing = false;
        }
    }

    static Value ParseAll(YamlParserObj self, Value handler, Value source, Value path)
    {
        var parser = self.Parser = Open(source);
        var inside = Send(CEncoding, "default_internal").O as REnc;
        Value Text(byte[] text)
        {
            if (text == null)
                return Nil;
            var s = new RString(text) { Enc = REnc.Utf8 };
            return inside == null ? s : In(s, inside);
        }

        while (true)
        {
            YamlEvent e;
            try
            {
                e = parser.Parse();
            }
            catch (YamlError error)
            {
                self.Parser = null;
                throw SyntaxError(error, path);
            }
            Send(handler, "event_location", (long)e.Start.Line, (long)e.Start.Column, (long)e.End.Line, (long)e.End.Column);
            switch (e.Type)
            {
                case YamlEventType.StreamStart:
                    Send(handler, "start_stream", (long)parser.Encoding);
                    break;
                case YamlEventType.StreamEnd:
                    Send(handler, "end_stream");
                    return self;
                case YamlEventType.DocumentStart:
                    var version = e.Version is { } v ? new RArray([(long)v.Major, (long)v.Minor]) : new RArray([]);
                    var tags = new RArray([.. (e.TagDirectives ?? []).Select(x => (Value)new RArray([Text(x.Handle), Text(x.Prefix)]))]);
                    Send(handler, "start_document", version, tags, e.Implicit);
                    break;
                case YamlEventType.DocumentEnd:
                    Send(handler, "end_document", e.Implicit);
                    break;
                case YamlEventType.Alias:
                    Send(handler, "alias", Text(e.Anchor));
                    break;
                case YamlEventType.Scalar:
                    Send(handler, "scalar", Text(e.Value), Text(e.Anchor), Text(e.Tag), e.Implicit, e.QuotedImplicit, (long)e.Style);
                    break;
                case YamlEventType.SequenceStart:
                    Send(handler, "start_sequence", Text(e.Anchor), Text(e.Tag), e.Implicit, (long)e.Style);
                    break;
                case YamlEventType.SequenceEnd:
                    Send(handler, "end_sequence");
                    break;
                case YamlEventType.MappingStart:
                    Send(handler, "start_mapping", Text(e.Anchor), Text(e.Tag), e.Implicit, (long)e.Style);
                    break;
                case YamlEventType.MappingEnd:
                    Send(handler, "end_mapping");
                    break;
            }
        }
    }

    static RubyError SyntaxError(YamlError e, Value path)
    {
        static Value Message(string s) => s == null ? Nil : new RString(s) { Enc = REnc.Ascii };
        var error = Send(
            Module("Psych", "SyntaxError"),
            "new",
            path,
            e.Place.Line + 1L,
            e.Place.Column + 1L,
            e.Offset,
            Message(e.Message),
            Message(e.Context)
        );
        return new RubyError((RObject)error.O);
    }

    // ---- Psych::Emitter

    static void Emit(Value self, YamlEvent e) => Try(self, x => x.Emit(e));

    static void Try(Value self, Action<YamlEmitter> action)
    {
        try
        {
            action(((YamlEmitterObj)self.O).Emitter);
        }
        catch (YamlError e)
        {
            throw Err(CRuntimeError, e.Message);
        }
    }

    static T Check<T>(Value v, string name)
        where T : class => v.O as T ?? throw WrongType(v, name);

    static RubyError WrongType(Value v, string name) =>
        Err(CTypeError, $"wrong argument type {(v.IsNil ? "nil" : ClassOf(v).Real().Label)} (expected {name})");

    static byte[] Utf8Bytes(RString s)
    {
        s = ToUtf8(s);
        // libyaml does not take it, and CRuby then goes on with an event that has not been filled in
        if (!System.Text.Unicode.Utf8.IsValid(s.Sp))
            throw Err(CArgumentError, "invalid byte sequence in UTF-8");
        return s.Sp.ToArray();
    }

    /// <summary>A string of C, for tags and anchors.</summary>
    static byte[] Name(RString s)
    {
        var bytes = Utf8Bytes(s);
        return bytes.AsSpan().Contains((byte)0) ? throw Err(CArgumentError, "string contains null byte") : bytes;
    }

    static byte[] NameOrNull(Value v) => v.IsNil ? null : Name(Check<RString>(v, "String"));

    /// <summary>psych hands nil to libyaml as if it were true.</summary>
    static bool Flag(Value v) => v.O != FalseO;

    static Value StartDocument(Value self, Value version, Value tags, Value isImplicit)
    {
        var e = new YamlEvent(YamlEventType.DocumentStart) { Implicit = Flag(isImplicit), TagDirectives = [] };
        if (Check<RArray>(version, "Array").ToArray() is { Length: > 0 } numbers)
            e.Version = (ToInt(numbers[0]), ToInt(numbers.Length > 1 ? numbers[1] : Nil));
        if (Truthy(tags))
            foreach (var pair in Check<RArray>(tags, "Array").ToArray())
            {
                if (Check<RArray>(pair, "Array").ToArray() is not [var handle, var prefix, ..])
                    throw Err(CRuntimeError, "tag tuple must be of length 2");
                e.TagDirectives.Add((Name(ToStr(handle)), Name(ToStr(prefix))));
            }
        Emit(self, e);
        return self;
    }

    static Value StartCollection(Value self, YamlEventType type, Value[] a)
    {
        Emit(self, new YamlEvent(type) { Anchor = NameOrNull(a[0]), Tag = NameOrNull(a[1]), Implicit = Flag(a[2]), Style = ToInt(a[3]) });
        return self;
    }

    static void DefineEmitter(RClass c)
    {
        static YamlEmitter Of(Value v) => ((YamlEmitterObj)v.O).Emitter;
        c.Allocator = k => new YamlEmitterObj(k);
        DA(c, "initialize", 1, 2, (s, b, a) =>
        {
            if (a.Length > 1)
            {
                Of(s).LineWidth = ToInt(Send(a[1], "line_width"));
                Of(s).Indentation = ToInt(Send(a[1], "indentation"));
                Of(s).Canonical = Send(a[1], "canonical").O == TrueO;
            }
            ((YamlEmitterObj)s.O).Io = a[0];
            return s;
        });
        c.M["initialize"].V = Vis.Private;
        D1(c, "start_stream", (s, encoding) =>
        {
            if (encoding.O != null)
                throw WrongType(encoding, "Integer");
            Try(s, x => x.StartStream((int)encoding.N));
            return s;
        });
        DA(c, "start_document", 3, 3, (s, b, a) => StartDocument(s, a[0], a[1], a[2]));
        D1(c, "end_document", (s, isImplicit) =>
        {
            Emit(s, new YamlEvent(YamlEventType.DocumentEnd) { Implicit = Flag(isImplicit) });
            return s;
        });
        DA(c, "scalar", 6, 6, (s, b, a) =>
        {
            Emit(
                s,
                new YamlEvent(YamlEventType.Scalar)
                {
                    Value = Utf8Bytes(Check<RString>(a[0], "String")),
                    Anchor = NameOrNull(a[1]),
                    Tag = NameOrNull(a[2]),
                    Implicit = Flag(a[3]),
                    QuotedImplicit = Flag(a[4]),
                    Style = ToInt(a[5]),
                }
            );
            return s;
        });
        DA(c, "start_sequence", 4, 4, (s, b, a) => StartCollection(s, YamlEventType.SequenceStart, a));
        DA(c, "start_mapping", 4, 4, (s, b, a) => StartCollection(s, YamlEventType.MappingStart, a));
        foreach (
            var (name, type) in new[]
            {
                ("end_stream", YamlEventType.StreamEnd),
                ("end_sequence", YamlEventType.SequenceEnd),
                ("end_mapping", YamlEventType.MappingEnd),
            }
        )
            D0(c, name, s =>
            {
                Emit(s, new YamlEvent(type));
                return s;
            });
        D1(c, "alias", (s, anchor) =>
        {
            Emit(s, new YamlEvent(YamlEventType.Alias) { Anchor = NameOrNull(anchor) });
            return s;
        });
        D0(c, "canonical", s => Of(s).Canonical);
        D1(c, "canonical=", (s, v) =>
        {
            Of(s).Canonical = v.O == TrueO;
            return v;
        });
        D0(c, "indentation", s => (long)Of(s).Indentation);
        D1(c, "indentation=", (s, v) =>
        {
            Of(s).Indentation = ToInt(v);
            return v;
        });
        D0(c, "line_width", s => (long)Of(s).LineWidth);
        D1(c, "line_width=", (s, v) =>
        {
            Of(s).LineWidth = ToInt(v);
            return v;
        });
    }

    // ---- the rest

    static RClass Module(params string[] path)
    {
        var at = CObject;
        foreach (var name in path)
            at = (RClass)at.K[name].O;
        return at;
    }

    /// <summary>The class or module with a name, which is not looked for in parents or with const_missing.</summary>
    static Value ClassAt(RString path)
    {
        var name = path.ToString();
        if (name == "" || name[0] == '#')
            throw Err(CArgumentError, $"can't retrieve anonymous class {name}");
        Value at = CObject;
        for (int i = 0; i < name.Length; )
        {
            int end = name.IndexOf(':', i),
                next = end < 0 ? name.Length : end + 2;
            var part = end < 0 ? name[i..] : name[i..end];
            if (end >= 0 && !name.AsSpan(end).StartsWith("::"))
                throw Err(CArgumentError, $"undefined class/module {name[..end]}");
            if (part == "" || !TryOwnConst((RClass)at.O, part, out at))
                throw Err(CArgumentError, $"undefined class/module {name[..next]}");
            if (at.O is not RClass)
                throw Err(CTypeError, $"{name} does not refer to class/module");
            i = next;
        }
        return at;
    }

    public static void Define()
    {
        D0(Sing(Module("Psych")), "libyaml_version", s => new RArray([0L, 2L, 6L]));

        var parser = Module("Psych", "Parser");
        parser.Allocator = c => new YamlParserObj(c);
        DA(parser, "_native_parse", 3, 3, (s, b, a) => Parse((YamlParserObj)s.O, a[0], a[1], a[2]));
        parser.M["_native_parse"].V = Vis.Private;
        D0(parser, "mark", s =>
        {
            var mark = ((YamlParserObj)s.O).Parser?.Mark ?? default;
            return Send(Module("Psych", "Parser", "Mark"), "new", (long)mark.Index, (long)mark.Line, (long)mark.Column);
        });

        DefineEmitter(Module("Psych", "Emitter"));

        var toRuby = Module("Psych", "Visitors", "ToRuby");
        DA(toRuby, "build_exception", 2, 2, (s, b, a) =>
        {
            var e = Send(a[0], "allocate");
            IvPut((RObject)e.O, "@__msg", a[1]);
            return e;
        });
        toRuby.M["build_exception"].V = Vis.Private;
        var loader = Module("Psych", "ClassLoader");
        D1(loader, "path2class", (s, path) => ClassAt(ToStr(path)));
        loader.M["path2class"].V = Vis.Private;
    }
}
