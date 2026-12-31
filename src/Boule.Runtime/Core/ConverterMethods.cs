using System.Text;

namespace Boule.Runtime;

/// <summary>An Encoding::Converter. Whoever uses the conversion locks this object.</summary>
sealed class ConverterObj(RClass c) : RObject(c)
{
    public Converter Conversion; // null until initialize
    public REnc From,
        To;
}

/// <summary>String#encode and Encoding::Converter, after CRuby's transcode.c.</summary>
public static partial class RT
{
    internal static RClass CConverter;

    // ---- options

    /// <summary>The options of a conversion.</summary>
    internal readonly record struct ConversionOptions(ConversionFlags Flags, RString Replacement, Value Fallback)
    {
        public static readonly ConversionOptions None = new(0, null, Nil);
    }

    internal static ConversionOptions ConversionOptionsFrom(RHash options)
    {
        if (options == null || options.Count == 0)
            return ConversionOptions.None;
        Value Option(string name) => options.Try(RSymbol.Get(name), out var v) ? v : Nil;
        static string Name(Value v) => (v.O as RSymbol)?.Name;

        var invalid = Option("invalid");
        if (!invalid.IsNil && Name(invalid) != "replace")
            throw Err(CArgumentError, "unknown value for invalid character option");
        var undefined = Option("undef");
        if (!undefined.IsNil && Name(undefined) != "replace")
            throw Err(CArgumentError, "unknown value for undefined character option");
        var replacement = Option("replace");
        ConversionFlags flags = 0;
        if (!invalid.IsNil)
            flags |= ConversionFlags.InvalidReplace;
        if (!undefined.IsNil || !replacement.IsNil && invalid.IsNil)
            flags |= ConversionFlags.UndefReplace;
        var xml = Option("xml");
        if (!xml.IsNil)
            flags |=
                ConversionFlags.UndefHexCharref
                | Name(xml) switch
                {
                    "text" => ConversionFlags.XmlText,
                    "attr" => ConversionFlags.XmlAttrContent | ConversionFlags.XmlAttrQuote,
                    var name => throw Err(CArgumentError, "unexpected value for xml option" + (name == null ? "" : ": " + name)),
                };
        flags |= NewlineOptions(Option);

        RString text = null;
        if (!replacement.IsNil)
        {
            text = ToStr(replacement);
            if (!text.Valid)
                throw Err(CArgumentError, $"replacement string is broken: {Dump(text)} as {text.Enc.Name}");
        }
        var fallback = Option("fallback");
        if (!fallback.IsNil && TryHash(fallback) is { } hash)
            fallback = hash;
        else if (fallback.O is not (Proc or MethodObj) && !Responds(fallback, "[]"))
            fallback = Nil;
        return new(flags, text, fallback);
    }

    static ConversionFlags NewlineOptions(Func<string, Value> option)
    {
        ConversionFlags flags = 0;
        bool others = false;
        foreach (
            var (name, flag) in new[]
            {
                ("universal_newline", ConversionFlags.UniversalNewline),
                ("crlf_newline", ConversionFlags.CrlfNewline),
                ("cr_newline", ConversionFlags.CrNewline),
                ("lf_newline", ConversionFlags.LfNewline),
            }
        )
        {
            var v = option(name);
            others |= !v.IsNil;
            if (Truthy(v))
                flags |= flag;
        }
        var newline = option("newline");
        if (newline.IsNil)
            return flags;
        flags = (newline.O as RSymbol)?.Name switch
        {
            "universal" => ConversionFlags.UniversalNewline,
            "crlf" => ConversionFlags.CrlfNewline,
            "cr" => ConversionFlags.CrNewline,
            "lf" => ConversionFlags.LfNewline,
            var name => throw Err(CArgumentError, "unexpected value for newline option" + (name == null ? "" : ": " + name)),
        };
        if (others && Truthy(Verbose))
            Warn(":newline option precedes other newline options");
        return flags;
    }

    /// <summary>The name that a program gives, and the encoding if there is one with that name.</summary>
    static (string Name, REnc Encoding) EncodingArgument(Value v)
    {
        if (v.O is REnc given)
            return (given.Name, given);
        var text = ToStr(v);
        var name = text.ToString();
        if (text.Enc.AsciiCompatible && REnc.Find(name) is { } known)
            return (known.Name, known);
        return name.Contains('\0') ? throw Err(CArgumentError, "string contains null byte") : (name, null);
    }

    // ---- converting a string

    internal static RubyError NoConverter(string from, string to, ConversionFlags flags) =>
        ConvErr("ConverterNotFoundError", $"code converter not found ({Converter.Describe(from, to, flags)})");

    // Ruby gives these messages no encoding
    static RubyError ConvErr(string name, string message) => new(MkExc(EncErr(name), Bytes8(message)));

    static Converter OpenConverter(string from, string to, in ConversionOptions options)
    {
        var c = Converter.Open(from, to, options.Flags);
        if (c != null && options.Replacement is { } text && !c.SetReplacement(text.Sp, text.Enc.Name))
            c = null;
        return c ?? throw NoConverter(from, to, options.Flags);
    }

    /// <summary>Where a conversion met a character that it cannot convert.</summary>
    internal sealed class BadCharacter
    {
        public RubyError Error; // null if there was none
        public int At,
            Length;
    }

    /// <summary>Transcodes; handles invalid:, undef:, replace:, fallback:, xml: and newline options.</summary>
    public static RString Transcode(RString s, REnc from, REnc to, RHash opt) => Transcode(s, from, to, opt, null);

    /// <param name="bad">If not null, an error is not raised but stored here, and what was converted before is returned.</param>
    internal static RString Transcode(RString s, REnc from, REnc to, RHash opt, BadCharacter bad)
    {
        var options = ConversionOptionsFrom(opt);
        if ((options.Flags & ConversionFlags.DecoratorMask) == 0 && (from == to || from.AsciiCompatible && to.AsciiCompatible && System.Text.Ascii.IsValid(s.Sp)))
            return new(s.Sp.ToArray()) { Enc = to };
        var (source, destination) = from == to ? ("", "") : (from.Name, to.Name);
        return new(Run(s, from, source, destination, options, bad)) { Enc = to };
    }

    /// <summary>transcode_loop: converts the whole string.</summary>
    /// <param name="itself">The String of the program that s is from, which a fallback must not change.</param>
    static byte[] Run(RString s, REnc encoding, string from, string to, in ConversionOptions options, BadCharacter bad, RString itself = null)
    {
        var c = OpenConverter(from, to, options);
        var (input, length) = (s.B, s.L);
        var output = new byte[length + 30];
        int at = 0,
            end = 0;
        while (true)
        {
            var result = c.ConvertAll(input, ref at, length, 0, ref output, ref end);
            if (result == ConversionResult.finished)
                return output.AsSpan(0, end).ToArray();
            if (result == ConversionResult.undefined_conversion && !options.Fallback.IsNil)
            {
                var character = new RString(c.ErrorBytes.ToArray()) { Enc = REnc.Named(c.Failed.Source) };
                var fallback = options.Fallback;
                var other = Send(fallback, fallback.O is Proc or MethodObj ? "call" : "[]", character);
                var text = other.IsNil ? null : ToStr(other);
                if (s.B != input || s.L != length || itself != null && itself.HasChangedSince(s))
                    throw Err(CRuntimeError, "string modified");
                if (text != null)
                {
                    if (!c.Insert(text.Sp, text.Enc.Name))
                        throw Err(CArgumentError, "too big fallback string");
                    continue;
                }
            }
            var error = ConversionError(c);
            if (bad == null)
                throw error;
            bad.Error = error;
            if (encoding.Dummy)
                // it cannot go on in the middle
                (bad.At, bad.Length, end) = (0, length, 0);
            else if (c.FailedFirst)
                (bad.At, bad.Length) = (at - c.ErrorBytes.Length - c.ReadAgain.Length, c.ErrorBytes.Length);
            else
            {
                for (int next = 0; next < at; next += bad.Length)
                    bad.Length = encoding.Len(input, bad.At = next, length, out _);
            }
            return output.AsSpan(0, end).ToArray();
        }
    }

    static RString EncodeStr(RString s, Value[] a, RString itself = null)
    {
        var options = ConversionOptionsFrom(Options(ref a));
        if (a.Length > 2)
            throw ArgErr(a.Length, "0..2");
        var flags = options.Flags;
        bool replacesInvalid = (flags & ConversionFlags.InvalidMask) != 0;
        Value wanted;
        if (a.Length > 0)
            wanted = a[0];
        else
        {
            if (DefaultInternal == null && flags == 0)
                return Like(s, s.Sp.ToArray(), s.Enc);
            wanted = DefaultInternal ?? s.Enc;
            // CRuby adds the flag of undef: replace to that of xml: here, which makes no difference
            flags |= ConversionFlags.InvalidReplace | ConversionFlags.UndefReplace;
        }
        var (toName, to) = EncodingArgument(wanted);
        var (fromName, from) = a.Length > 1 && !a[1].IsNil ? EncodingArgument(a[1]) : (s.Enc.Name, s.Enc);
        var text = s;
        if ((flags & ConversionFlags.DecoratorMask) == 0)
        {
            if (from != null && from == to)
            {
                if (replacesInvalid)
                {
                    var whole = s.Enc == from ? s : new RString(s.Sp.ToArray()) { Enc = from };
                    if (Scrub(whole, options.Replacement is { } r ? r : Nil, null) is { } clean)
                        return Like(s, clean.Sp.ToArray(), to);
                }
                return Like(s, s.Sp.ToArray(), a.Length > 1 && !a[1].IsNil ? to : s.Enc);
            }
            if (from is { AsciiCompatible: true } && to is { AsciiCompatible: true } && s.Ascii)
                return Like(s, s.Sp.ToArray(), to);
            if (fromName.Equals(toName, StringComparison.OrdinalIgnoreCase))
                return Like(s, s.Sp.ToArray(), a.Length > 1 && !a[1].IsNil ? to ?? REnc.Binary : s.Enc);
        }
        else
        {
            if (from is { AsciiCompatible: false } && to is { AsciiCompatible: false })
            {
                text = new RString(from.ToUtf8(s.Sp) ?? s.Sp.ToArray()) { Enc = REnc.Utf8 };
                (fromName, from) = ("UTF-8", REnc.Utf8);
            }
            if (fromName.Equals(toName, StringComparison.OrdinalIgnoreCase))
                fromName = toName = "";
        }
        var converted = Run(text, from, fromName, toName, options with { Flags = flags }, null, text == s ? itself : null);
        return Like(s, converted, to ?? REnc.Named(toName));
    }

    /// <summary>A new string of the class of s, which may be a subclass.</summary>
    static RString Like(RString s, byte[] bytes, REnc encoding) => new(bytes) { Enc = encoding, Class = s.Class.Real() };

    // ---- errors

    static RString Bytes8(ReadOnlySpan<byte> bytes) => new(bytes.ToArray()) { Enc = REnc.Binary };

    static RString Bytes8(string name) => Bytes8(Encoding.UTF8.GetBytes(name));

    /// <summary>What the last call of a converter failed with, or null.</summary>
    internal static RubyError ConversionError(Converter c)
    {
        if (c.Failed is not { } step)
            return null;
        var bytes = Bytes8(c.ErrorBytes);
        RubyError e;
        if (c.Result == ConversionResult.undefined_conversion)
        {
            bool utf8 = step.Source.Equals("UTF-8", StringComparison.OrdinalIgnoreCase);
            var what =
                utf8 && Rune.DecodeFromUtf8(bytes.Sp, out var rune, out int n) == System.Buffers.OperationStatus.Done && n == bytes.L
                    ? $"U+{rune.Value:X4}"
                    : Dump(bytes).ToString();
            e = ConvErr(
                "UndefinedConversionError",
                step.Source == c.Source && step.Destination == c.Destination
                    ? $"{what} from {step.Source} to {step.Destination}"
                    : $"{what} to {step.Destination} in conversion from {c.Source}{string.Concat(c.Stops.Select(x => " to " + x))}"
            );
            if (REnc.Find(step.Source) is { } own)
                bytes.Enc = own;
            IvPut(e.Exc, "@__error_char", bytes);
        }
        else
        {
            bool incomplete = c.Result == ConversionResult.incomplete_input;
            var next = c.ReadAgain.IsEmpty || incomplete ? null : Bytes8(c.ReadAgain);
            e = ConvErr(
                "InvalidByteSequenceError",
                incomplete ? $"incomplete {Dump(bytes)} on {step.Source}"
                    : next == null ? $"{Dump(bytes)} on {step.Source}"
                    : $"{Dump(bytes)} followed by {Dump(next)} on {step.Source}"
            );
            IvPut(e.Exc, "@__error_bytes", bytes);
            IvPut(e.Exc, "@__readagain_bytes", next == null ? Nil : next);
            IvPut(e.Exc, "@__incomplete_input", incomplete);
        }
        IvPut(e.Exc, "@__source_encoding_name", Bytes8(step.Source));
        IvPut(e.Exc, "@__destination_encoding_name", Bytes8(step.Destination));
        if (REnc.Find(step.Source) is { } source)
            IvPut(e.Exc, "@__source_encoding", source);
        if (REnc.Find(step.Destination) is { } destination)
            IvPut(e.Exc, "@__destination_encoding", destination);
        return e;
    }

    // ---- Encoding::Converter

    static void BootConverter()
    {
        foreach (var name in new[] { "source_encoding_name", "destination_encoding_name", "source_encoding", "destination_encoding" })
        {
            var variable = "@__" + name;
            D0(EncErr("UndefinedConversionError"), name, s => IvAt(s, variable));
            D0(EncErr("InvalidByteSequenceError"), name, s => IvAt(s, variable));
        }
        D0(EncErr("UndefinedConversionError"), "error_char", s => IvAt(s, "@__error_char"));
        D0(EncErr("InvalidByteSequenceError"), "error_bytes", s => IvAt(s, "@__error_bytes"));
        D0(EncErr("InvalidByteSequenceError"), "readagain_bytes", s => IvAt(s, "@__readagain_bytes"));
        D0(EncErr("InvalidByteSequenceError"), "incomplete_input?", s => IvAt(s, "@__incomplete_input"));

        var c = CConverter = new RClass("Encoding::Converter", CObject) { Allocator = k => new ConverterObj(k) };
        CEncoding.K["Converter"] = c;
        foreach (
            var (name, flag) in new[]
            {
                ("INVALID_MASK", ConversionFlags.InvalidMask),
                ("INVALID_REPLACE", ConversionFlags.InvalidReplace),
                ("UNDEF_MASK", ConversionFlags.UndefMask),
                ("UNDEF_REPLACE", ConversionFlags.UndefReplace),
                ("UNDEF_HEX_CHARREF", ConversionFlags.UndefHexCharref),
                ("PARTIAL_INPUT", ConversionFlags.PartialInput),
                ("AFTER_OUTPUT", ConversionFlags.AfterOutput),
                ("UNIVERSAL_NEWLINE_DECORATOR", ConversionFlags.UniversalNewline),
                ("LF_NEWLINE_DECORATOR", ConversionFlags.LfNewline),
                ("CRLF_NEWLINE_DECORATOR", ConversionFlags.CrlfNewline),
                ("CR_NEWLINE_DECORATOR", ConversionFlags.CrNewline),
                ("XML_TEXT_DECORATOR", ConversionFlags.XmlText),
                ("XML_ATTR_CONTENT_DECORATOR", ConversionFlags.XmlAttrContent),
                ("XML_ATTR_QUOTE_DECORATOR", ConversionFlags.XmlAttrQuote),
            }
        )
            c.K[name] = (long)flag;

        D1(Sing(c), "asciicompat_encoding", (s, a) =>
            Transcoder.AsciiCompatibleName(EncodingArgument(a).Name) is { } name ? REnc.Named(name) : Nil
        );
        DK(Sing(c), "search_convpath", (s, b, a) =>
        {
            var (from, to, options) = ConverterArguments(a);
            if (Converter.Open(from.Name, to.Name, options.Flags) is not { } found)
                throw NoConverter(from.Name, to.Name, options.Flags);
            return ConversionPath(found);
        });
        DK(c, "initialize", (s, b, a) =>
        {
            var self = (ConverterObj)s.O;
            if (self.Conversion != null)
                throw Err(CTypeError, "already initialized");
            if (a.Length == 1 && TryAry(a[0]) is { } path)
                OpenByPath(self, path);
            else
            {
                var (from, to, options) = ConverterArguments(a);
                var made = OpenConverter(from.Name, to.Name, options);
                if (from.Name != "" && to.Name != "")
                    (self.From, self.To) = (from.Encoding ?? REnc.Named(from.Name), to.Encoding ?? REnc.Named(to.Name));
                else
                    (self.From, self.To) = (from.Encoding, to.Encoding);
                self.Conversion = made;
            }
            return s;
        });
        D0(c, "inspect", s =>
        {
            var name = s.O.Class.Real().Label;
            return new RString(
                ((ConverterObj)s.O).Conversion is { } x
                    ? $"#<{name}: {Converter.Describe(x.Source, x.Destination, x.Flags)}>"
                    : $"#<{name}: uninitialized>"
            );
        });
        D0(c, "convpath", s => ConversionPath(Initialized(s)));
        D0(c, "source_encoding", s => Initialized(s) != null && ((ConverterObj)s.O).From is { } e ? e : Nil);
        D0(c, "destination_encoding", s => Initialized(s) != null && ((ConverterObj)s.O).To is { } e ? e : Nil);
        DK(c, "primitive_convert", (s, b, a) => PrimitiveConvert(s, b, a));
        D1(c, "convert", (s, a) => ConvertPart(s, ToStr(a).Sp.ToArray(), ConversionFlags.PartialInput, ConversionResult.source_buffer_empty));
        D0(c, "finish", s => ConvertPart(s, [], 0, ConversionResult.finished));
        D0(c, "primitive_errinfo", s =>
        {
            var x = Initialized(s);
            lock (s.O)
                return new RArray(
                    x.Failed is { } step
                        ? [RSymbol.Get(x.Result.ToString()), Bytes8(step.Source), Bytes8(step.Destination), Bytes8(x.ErrorBytes), Bytes8(x.ReadAgain)]
                        : [RSymbol.Get(x.Result.ToString()), Nil, Nil, Nil, Nil]
                );
        });
        D1(c, "insert_output", (s, a) =>
        {
            var x = Initialized(s);
            var name = x.InsertEncoding;
            var text = EncodeStr(ToStr(a), [name == "" ? REnc.Binary : REnc.Named(name)]);
            lock (s.O)
                if (!x.Insert(text.Sp, name))
                    throw Err(CArgumentError, "too big string");
            return Nil;
        });
        DA(c, "putback", 0, 1, (s, b, a) =>
        {
            var x = Initialized(s);
            int most = a.Length == 0 || a[0].IsNil ? int.MaxValue : ToInt(a[0]);
            if (most < 0)
                throw Err(CArgumentError, "negative string size (or size too big)");
            lock (s.O)
                return new RString(x.PutBack(most)) { Enc = ((ConverterObj)s.O).From ?? REnc.Binary };
        });
        D0(c, "last_error", s =>
        {
            var x = Initialized(s);
            lock (s.O)
                return ConversionError(x) is { } e ? e.Exc : Nil;
        });
        D0(c, "replacement", s =>
        {
            var x = Initialized(s);
            lock (s.O)
            {
                var (text, name) = x.CurrentReplacement();
                return new RString(text.ToArray()) { Enc = REnc.Find(name) ?? REnc.Binary };
            }
        });
        D1(c, "replacement=", (s, a) =>
        {
            var x = Initialized(s);
            var text = ToStr(a);
            lock (s.O)
                if (!x.SetReplacement(text.Sp, text.Enc.Name))
                    throw Err(EncErr("UndefinedConversionError"), "replacement character setup failed");
            return a;
        });
        D1(c, "==", (s, a) =>
        {
            var x = Initialized(s);
            return a.O is not ConverterObj other ? Nil : other.Conversion != null && x.SameAs(other.Conversion);
        });
    }

    static Converter Initialized(Value s) =>
        (s.O as ConverterObj)?.Conversion ?? throw Err(CTypeError, "uninitialized encoding converter");

    /// <summary>The arguments of Encoding::Converter.new and search_convpath, except for a path.</summary>
    static ((string Name, REnc Encoding) From, (string Name, REnc Encoding) To, ConversionOptions) ConverterArguments(Value[] a)
    {
        int count = a.Length;
        var keywords = Keywords(ref a);
        CheckCount(a, 2, 3);
        var options = ConversionOptions.None;
        if (a.Length == 3 && !a[2].IsNil)
        {
            if (keywords is { Count: > 0 })
                throw ArgErr(count, "2..3");
            options = options with { Flags = (ConversionFlags)ToInt(a[2]) };
        }
        else
            options = ConversionOptionsFrom(keywords);
        return (EncodingArgument(a[0]), EncodingArgument(a[1]), options);
    }

    static RArray ConversionPath(Converter c)
    {
        var steps = new Value[c.Count];
        for (int i = 0; i < steps.Length; i++)
            steps[i] = c[i].IsDecorator ? new RString(c[i].Destination) : new RArray([REnc.Named(c[i].Source), REnc.Named(c[i].Destination)]);
        return new(steps);
    }

    static void OpenByPath(ConverterObj self, RArray path)
    {
        var c = new Converter();
        bool first = true;
        foreach (var step in path.Settled.ToArray())
        {
            (string Name, REnc Encoding) from = ("", null),
                to;
            if (TryAry(step) is { } pair)
            {
                if (pair.Settled.ToArray() is not [var source, var destination])
                    throw Err(CArgumentError, "not a 2-element array in convpath");
                (from, to) = (EncodingArgument(source), EncodingArgument(destination));
            }
            else
                to = (ToStr(step).ToString(), null);
            if (from.Name == "" || to.Name == "")
            {
                if (!c.Add(from.Name, to.Name))
                    throw Err(CArgumentError, $"decoration failed: {to.Name}");
                continue;
            }
            int before = c.Count;
            if (!c.Add(from.Name, to.Name))
                throw Err(CArgumentError, $"adding conversion failed: {from.Name} to {to.Name}");
            if (first)
                (first, self.From, c.Source) = (false, from.Encoding ?? REnc.Named(from.Name), c[before].Source);
            (self.To, c.Destination) = (to.Encoding ?? REnc.Named(to.Name), c[c.Count - 1].Destination);
        }
        self.Conversion = c;
    }

    /// <summary>Converter#convert and finish.</summary>
    static RString ConvertPart(Value s, byte[] input, ConversionFlags flags, ConversionResult wanted)
    {
        var x = Initialized(s);
        lock (s.O)
        {
            int at = 0;
            var result = x.ConvertAll(input, ref at, input.Length, flags, out var output);
            if (ConversionError(x) is { } error)
                throw error;
            return result == wanted
                ? new RString(output) { Enc = ((ConverterObj)s.O).To ?? REnc.Binary }
                : throw Err(CArgumentError, "converter already finished");
        }
    }

    static Value PrimitiveConvert(Value s, Proc b, Value[] a)
    {
        var x = Initialized(s);
        int count = a.Length;
        var keywords = Keywords(ref a);
        CheckCount(a, 2, 5);
        Value At(int i) => i < a.Length ? a[i] : Nil;
        long offset = At(2).IsNil ? -1 : ToLong(At(2)),
            size = At(3).IsNil ? -1 : ToLong(At(3));
        ConversionFlags flags = 0;
        if (!At(4).IsNil)
        {
            if (keywords is { Count: > 0 })
                throw ArgErr(count, "2..5");
            flags = (ConversionFlags)ToInt(At(4));
        }
        else if (keywords != null)
        {
            if (keywords.Try(RSymbol.Get("partial_input"), out var partial) && Truthy(partial))
                flags |= ConversionFlags.PartialInput;
            if (keywords.Try(RSymbol.Get("after_output"), out var after) && Truthy(after))
                flags |= ConversionFlags.AfterOutput;
        }

        // the program's own strings, which this changes
        var into = ToStrItself(a[1]);
        var from = a[0].IsNil ? null : ToStrItself(a[0]);
        Fz(into);
        if (from == into)
            throw Err(CArgumentError, "cannot convert into the source string");
        if (offset < 0 && !At(2).IsNil)
            throw Err(CArgumentError, "negative output_byteoffset");
        if (offset > into.L)
            throw Err(CArgumentError, "output_byteoffset too big");
        if (size < 0 && !At(3).IsNil)
            throw Err(CArgumentError, "negative output_bytesize");
        if (size > long.MaxValue - Math.Max(offset, 0))
            throw Err(CArgumentError, "output_byteoffset+output_bytesize too big");

        var source = from?.Settled;
        var (input, length) = source == null ? ([], 0) : (source.B, source.L);
        int end = 0,
            read = 0;
        byte[] output;
        ConversionResult result;
        lock (s.O)
        {
            // the size is often a generous guess, so the buffer grows up to it
            int most = size < 0 ? Array.MaxLength : (int)Math.Min(size, Array.MaxLength);
            // after_output depends on every call of Convert, and CRuby makes only one if there is a size
            output = new byte[size >= 0 && (flags & ConversionFlags.AfterOutput) != 0 ? most : Math.Min(most, length + 30)];
            while (
                (result = x.Convert(input, ref read, length, output, ref end, output.Length, flags)) == ConversionResult.destination_buffer_full
                && output.Length < most
            )
                Array.Resize(ref output, (int)Math.Min(most, output.Length * 2L));
        }

        // each in one step, and what other threads append to the source meanwhile stays
        var encoding = ((ConverterObj)s.O).To ?? into.Enc;
        if (into.Enc == encoding && (offset < 0 || offset == into.L))
            into.Append(output.AsSpan(0, end));
        else
            into.Update(now => new([.. now.Sp[..(offset < 0 ? now.L : (int)Math.Min(offset, now.L))], .. output.AsSpan(0, end)]) { Enc = encoding });
        if (read > 0)
        {
            Fz(from);
            from.Update(now => now.New(now.Sp[Math.Min(read, now.L)..].ToArray()));
        }
        return RSymbol.Get(result.ToString());
    }
}
