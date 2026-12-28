using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Text;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>The options of a parser.</summary>
public sealed class JsonParserConfig(RClass c) : RObject(c)
{
    internal override bool SharesWhenFrozen => true;
    internal override IEnumerable<Value> Refers => OnLoad == null ? [DecimalClass] : [DecimalClass, OnLoad];

    internal Proc OnLoad;
    internal Value DecimalClass = Nil;
    internal string DecimalMethod;
    internal bool? AllowDuplicateKey; // null warns
    internal int MaxNesting = 100; // 0 for no limit
    internal bool AllowNan,
        AllowTrailingComma,
        AllowControlCharacters,
        SymbolizeNames,
        Freezes;

    internal void Read(Value options)
    {
        if (options.IsNil)
            return;
        if (options.O is not RHash hash)
            throw Err(CTypeError, $"wrong argument type {ClassOf(options).Real().Label} (expected Hash)");
        foreach (var (key, v) in hash.Items())
        {
            bool on = Truthy(v);
            switch ((key.O as RSymbol)?.Name)
            {
                case "max_nesting":
                    MaxNesting = on ? ToInt(v) : 0;
                    break;
                case "allow_nan":
                    AllowNan = on;
                    break;
                case "allow_trailing_comma":
                    AllowTrailingComma = on;
                    break;
                case "allow_control_characters":
                    AllowControlCharacters = on;
                    break;
                case "symbolize_names":
                    SymbolizeNames = on;
                    break;
                case "freeze":
                    Freezes = on;
                    break;
                case "on_load":
                    OnLoad = on ? (Proc)v.O : null;
                    break;
                case "allow_duplicate_key":
                    AllowDuplicateKey = on;
                    break;
                case "decimal_class" when on:
                    SetDecimalClass(v);
                    break;
            }
        }
    }

    /// <summary>A class that makes its objects with try_convert, with new, or with a method of its own name, like BigDecimal.</summary>
    void SetDecimalClass(Value v)
    {
        foreach (var method in new[] { "try_convert", "new" })
            if (Responds(v, method))
            {
                (DecimalClass, DecimalMethod) = (v, method);
                return;
            }
        if (v.O is not RClass { IsMod: false } c)
            return;
        var name = c.Label;
        int colons = name.LastIndexOf("::", StringComparison.Ordinal);
        DecimalClass = colons < 0 ? CObject.K["Kernel"] : Send(CObject, "const_get", V(name[..colons]));
        DecimalMethod = colons < 0 ? name : name[(colons + 2)..];
    }
}

/// <summary>Reads JSON as parser.c of the json gem does, with the same messages and positions in errors.</summary>
public sealed class JsonReader
{
    const int LongestCachedName = 55;

    // What ends the plain part of a string
    static readonly SearchValues<byte> special = SearchValues.Create([.. Enumerable.Range(0, 32).Select(i => (byte)i), (byte)'"', (byte)'\\']);

    readonly JsonParserConfig config;
    readonly byte[] text;
    readonly int end;
    int at,
        nesting;

    // the values of the arrays and objects that are not complete yet
    Value[] stack = new Value[64];
    int depth;

    // names tend to come again
    readonly (byte[] Name, Value Value)[] names = new (byte[], Value)[64];

    JsonReader(JsonParserConfig config, RString source)
    {
        this.config = config;
        text = source.Sp.ToArray();
        end = text.Length;
    }

    public static Value Parse(JsonParserConfig config, Value source)
    {
        var s = ToStr(source);
        if (s.Enc != REnc.Utf8 && s.Enc != REnc.Binary)
            s = ToStr(Send(s, "encode", CObject.K["Encoding"].O is RClass encoding ? encoding.K["UTF_8"] : Nil));
        var reader = new JsonReader(config, s);
        var result = reader.ReadAny();
        reader.SkipSpace();
        return reader.at >= reader.end ? result : throw reader.Error("unexpected token at end of stream %s");
    }

    byte Peek => at < end ? text[at] : (byte)0;

    bool Next(ReadOnlySpan<byte> word) => text.AsSpan(Math.Min(at, end), Math.Max(0, end - at)).StartsWith(word);

    // Errors

    (long Line, long Column) Position()
    {
        long line = 1,
            column = 0;
        int i = at;
        for (; i >= 0; i--)
        {
            if (i < end && text[i] == '\n')
                break;
            column++;
        }
        for (i--; i >= 0; i--)
            if (text[i] == '\n')
                line++;
        return (line, column);
    }

    static byte[] Bytes(string s) => Encoding.UTF8.GetBytes(s);

    /// <param name="message">With %s for the text where the error is.</param>
    RubyError Error(string message, int? place = null)
    {
        at = place ?? at;
        var (line, column) = Position();
        return Error(Described(message, line, column), line, column);
    }

    static RubyError Error(byte[] message, long line, long column)
    {
        var error = (RObject)Send(JsonClass("ParserError"), "new", new RString(message)).O;
        IvPut(error, "@line", line);
        IvPut(error, "@column", column);
        return new RubyError(error);
    }

    internal static RClass JsonClass(string name) => (RClass)((RClass)CObject.K["JSON"].O).K[name].O;

    byte[] Described(string message, long line, long column)
    {
        byte[] here = "EOF"u8.ToArray();
        if (at < end)
        {
            var rest = text.AsSpan(at, end - at);
            int length = rest[..Math.Min(32, rest.Length)].IndexOfAny("\0\n \t\r"u8);
            if (length < 0)
                length = Math.Min(32, rest.Length);
            if (length == 0)
                here = (rest.IndexOf((byte)0) is >= 0 and var zero ? rest[..zero] : rest).ToArray();
            else
            {
                // no part of a character at the end
                while (length > 0 && rest[length - 1] is >= 0x80 and < 0xC0)
                    length--;
                if (length > 0 && rest[length - 1] >= 0xC0)
                    length--;
                here = [(byte)'\'', .. rest[..length], (byte)'\''];
            }
        }
        int hole = message.IndexOf("%s", StringComparison.Ordinal);
        byte[] what = hole < 0 ? Bytes(message) : [.. Bytes(message[..hole]), .. here, .. Bytes(message[(hole + 2)..])];
        return [.. what, .. Bytes($" at line {line} column {column}")];
    }

    // Space and comments

    void SkipSpace()
    {
        while (at < end)
            switch (text[at])
            {
                case (byte)' '
                or (byte)'\n'
                or (byte)'\t'
                or (byte)'\r':
                    at++;
                    break;
                case (byte)'/':
                    SkipComment();
                    break;
                default:
                    return;
            }
    }

    void SkipComment()
    {
        int start = at++;
        switch (Peek)
        {
            case (byte)'/':
                int line = text.AsSpan(at, end - at).IndexOf((byte)'\n');
                at = line < 0 ? end : at + line + 1;
                break;
            case (byte)'*':
                at++;
                int close = text.AsSpan(at, end - at).IndexOf("*/"u8);
                at = close >= 0 ? at + close + 2 : throw Error("unterminated comment, expected closing '*/'", start);
                break;
            default:
                throw Error("unexpected token %s", start);
        }
    }

    // Values

    Value Loaded(Value v) => config.OnLoad is { } p ? p.Call1(p.Self, null, v) : v;

    void Push(Value v)
    {
        if (depth == stack.Length)
            Array.Resize(ref stack, depth * 2);
        stack[depth++] = v;
    }

    Value ReadAny()
    {
        SkipSpace();
        switch (Peek)
        {
            case (byte)'n' when Next("null"u8):
                at += 4;
                return Loaded(Nil);
            case (byte)'t' when Next("true"u8):
                at += 4;
                return Loaded(true);
            case (byte)'f' when Next("false"u8):
                at += 5;
                return Loaded(false);
            case (byte)'N' when config.AllowNan && Next("NaN"u8):
                at += 3;
                return Loaded(double.NaN);
            case (byte)'I' when config.AllowNan && Next("Infinity"u8):
                at += 8;
                return Loaded(double.PositiveInfinity);
            case (byte)'n'
            or (byte)'t'
            or (byte)'f'
            or (byte)'N'
            or (byte)'I':
                throw Error("unexpected token %s");
            case (byte)'-' when Next("-Infinity"u8):
                if (!config.AllowNan)
                    throw Error("unexpected token %s");
                at += 9;
                return Loaded(double.NegativeInfinity);
            case (byte)'-'
            or (>= (byte)'0' and <= (byte)'9'):
                return Loaded(ReadNumber());
            case (byte)'"':
                return ReadString(false);
            case (byte)'[':
                return ReadArray();
            case (byte)'{':
                return ReadObject();
            case 0:
                throw Error("unexpected end of input");
            default:
                throw Error("unexpected character: %s");
        }
    }

    void Enter()
    {
        nesting++;
        if (config.MaxNesting != 0 && nesting > config.MaxNesting)
            throw Err(JsonClass("NestingError"), $"nesting of {nesting} is too deep");
        Chk();
    }

    Value ReadArray()
    {
        at++;
        SkipSpace();
        int first = depth;
        if (Peek != ']')
        {
            Enter();
            Push(ReadAny());
            while (true)
            {
                SkipSpace();
                if (Peek == ']')
                    break;
                if (Peek != ',')
                    throw Error("expected ',' or ']' after array value");
                at++;
                if (config.AllowTrailingComma)
                {
                    SkipSpace();
                    if (Peek == ']')
                        break;
                }
                Push(ReadAny());
            }
            nesting--;
        }
        at++;
        var array = new RArray(stack[first..depth]) { Frozen = config.Freezes };
        depth = first;
        return Loaded(array);
    }

    Value ReadObject()
    {
        int start = at++;
        SkipSpace();
        int first = depth;
        if (Peek != '}')
        {
            Enter();
            if (Peek != '"')
                throw Error("expected object key, got %s");
            ReadPair("expected ':' after object key");
            while (true)
            {
                SkipSpace();
                if (Peek == '}')
                    break;
                if (Peek != ',')
                    throw Error("expected ',' or '}' after object value, got: %s");
                at++;
                SkipSpace();
                if (config.AllowTrailingComma && Peek == '}')
                    break;
                if (Peek != '"')
                    throw Error("expected object key, got: %s");
                ReadPair("expected ':' after object key, got: %s");
            }
            nesting--;
        }
        int after = at + 1;
        var hash = new RHash();
        for (int i = first; i < depth; i += 2)
            hash.Set(stack[i], stack[i + 1]);
        if (hash.Count < (depth - first) / 2 && config.AllowDuplicateKey != true)
        {
            at = start; // where the message says it is
            TellDuplicateKey(first);
        }
        hash.Frozen = config.Freezes;
        (at, depth) = (after, first);
        return Loaded(hash);
    }

    void ReadPair(string noColon)
    {
        Push(ReadString(true));
        SkipSpace();
        if (Peek != ':')
            throw Error(noColon);
        at++;
        Push(ReadAny());
    }

    void TellDuplicateKey(int first)
    {
        var seen = new RHash();
        int i = first;
        for (; !seen.Has(stack[i]); i += 2)
            seen.Set(stack[i], true);
        var key = Inspect(stack[i].O is RSymbol symbol ? V(symbol.Name) : stack[i]);
        var (line, column) = Position();
        if (config.AllowDuplicateKey == false)
            throw Error([.. Bytes("duplicate key " + key), .. Described("", line, column)], line, column);
        Send(
            CObject.K["JSON"],
            "deprecation_warning",
            V(
                $"detected duplicate key {key} in JSON object. This will raise an error in json 3.0 unless enabled via "
                    + $"`allow_duplicate_key: true` at line {line} column {column}"
            )
        );
    }

    // Numbers

    int SkipDigits()
    {
        int start = at;
        while (at < end && (uint)(text[at] - '0') <= 9)
            at++;
        return at - start;
    }

    Value ReadNumber()
    {
        int start = at;
        bool negative = Peek == '-',
            whole = true;
        if (negative)
            at++;
        byte first = Peek;
        int digits = SkipDigits();
        if (first == '0' && digits > 1 || digits == 0)
            throw Error("invalid number: %s", start);
        if (Peek == '.')
        {
            whole = false;
            at++;
            if (SkipDigits() == 0)
                throw Error("invalid number: %s", start);
        }
        if ((Peek | 0x20) == 'e')
        {
            whole = false;
            at++;
            if (Peek is (byte)'-' or (byte)'+')
                at++;
            if (SkipDigits() == 0)
                throw Error("invalid number: %s", start);
        }
        var number = text.AsSpan(start, at - start);
        if (whole)
        {
            if (digits > 18)
                return Big(BigInteger.Parse(number, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
            long n = 0;
            foreach (byte digit in number[(negative ? 1 : 0)..])
                n = n * 10 + (digit - '0');
            return negative ? -n : n;
        }
        if (config.DecimalMethod != null)
            return Send(config.DecimalClass, config.DecimalMethod, new RString(number.ToArray()) { Enc = REnc.Binary });
        return double.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    // Strings

    Value ReadString(bool name)
    {
        int start = ++at;
        bool escapes = false;
        while (true)
        {
            int more = at < end ? text.AsSpan(at, end - at).IndexOfAny(special) : -1;
            if (more < 0)
            {
                at = Math.Max(at, end);
                throw Error("unexpected end of input, expected closing \"");
            }
            at += more;
            if (text[at] == '"')
                break;
            if (text[at] == '\\')
            {
                escapes = true;
                at++;
            }
            else if (!config.AllowControlCharacters)
                throw Error("invalid ASCII control character in string: %s");
            at++;
        }
        var value =
            escapes ? Text(Unescape(start, at), name)
            : name ? Name(text.AsSpan(start, at - start))
            : Text(text[start..at], false);
        at++;
        return Loaded(value);
    }

    Value Name(ReadOnlySpan<byte> name)
    {
        if (name.Length is 0 or > LongestCachedName)
            return Text(name.ToArray(), true);
        ref var known = ref names[(name[0] * 31 + name[^1] * 7 + name.Length) % names.Length];
        if (known.Name == null || !name.SequenceEqual(known.Name))
        {
            var bytes = name.ToArray();
            known = (bytes, Text(bytes, true));
        }
        return known.Value;
    }

    Value Text(byte[] bytes, bool name)
    {
        var s = new RString(bytes);
        if (name && config.SymbolizeNames)
            return SymOf(s);
        s.Frozen = name || config.Freezes;
        return config.Freezes ? Intern(s) : s;
    }

    int HexDigits(int from, int stop)
    {
        int code = 0;
        if (from > stop - 4)
            throw Error("incomplete unicode character escape sequence at %s", from - 2);
        for (int i = from; i < from + 4; i++)
            code = char.IsAsciiHexDigit((char)text[i])
                ? code << 4 | Convert.ToInt32(((char)text[i]).ToString(), 16)
                : throw Error("incomplete unicode character escape sequence at %s", from - 2);
        return code;
    }

    byte[] Unescape(int start, int stop)
    {
        var result = new byte[stop - start]; // an escape is never shorter than what it means
        int length = 0,
            plain = start, // from here on nothing is copied yet
            i = start;
        while (text.AsSpan(i, stop - i).IndexOf((byte)'\\') is >= 0 and var distance)
        {
            i += distance;
            text.AsSpan(plain, i - plain).CopyTo(result.AsSpan(length));
            length += i - plain;
            byte c = text[++i];
            switch (c)
            {
                case (byte)'"'
                or (byte)'/':
                    plain = i++;
                    break;
                case (byte)'\\'
                or (byte)'n'
                or (byte)'r'
                or (byte)'t'
                or (byte)'b'
                or (byte)'f':
                    result[length++] = c switch
                    {
                        (byte)'n' => 10,
                        (byte)'r' => 13,
                        (byte)'t' => 9,
                        (byte)'b' => 8,
                        (byte)'f' => 12,
                        _ => c,
                    };
                    plain = ++i;
                    break;
                case (byte)'u':
                    int code = HexDigits(i + 1, stop);
                    i += 5;
                    if ((code & 0xFC00) == 0xD800)
                    {
                        if (i > stop - 6 || !text.AsSpan(i, 2).SequenceEqual("\\u"u8))
                            throw Error("incomplete surrogate pair at %s", plain);
                        int low = HexDigits(i + 2, stop);
                        if ((low & 0xFC00) != 0xDC00)
                            throw Error("invalid surrogate pair at %s", plain);
                        code = 0x10000 + ((code & 0x3FF) << 10 | low & 0x3FF);
                        i += 6;
                    }
                    length += Utf8(code, result.AsSpan(length));
                    plain = i;
                    break;
                default:
                    throw Error(
                        c >= 0x20 || config.AllowControlCharacters ? "invalid escape character in string: %s"
                            : c == '\n' ? "Invalid unescaped newline character (\\n) in string: %s"
                            : "invalid ASCII control character in string: %s",
                        i - 1
                    );
            }
        }
        text.AsSpan(plain, stop - plain).CopyTo(result.AsSpan(length));
        return result[..(length + stop - plain)];
    }

    /// <summary>Also half of a surrogate pair, which .NET would refuse.</summary>
    static int Utf8(int code, Span<byte> to)
    {
        if (code < 0x80)
        {
            to[0] = (byte)code;
            return 1;
        }
        int more =
            code < 0x800 ? 1
            : code < 0x10000 ? 2
            : 3;
        for (int i = more; i > 0; i--, code >>= 6)
            to[i] = (byte)(0x80 | code & 0x3F);
        to[0] = (byte)((0xFF00 >> (more + 1)) & 0xFF | code);
        return more + 1;
    }
}

/// <summary>What parser.so defines. JSON.parse and the rest are the Ruby files of the json gem.</summary>
static class JsonParser
{
    public static void Define()
    {
        var ext = (RClass)((RClass)CObject.K["JSON"].O).K["Ext"].O;
        var c = (RClass)ext.K["ParserConfig"].O;
        c.Allocator = k => new JsonParserConfig(k);
        D1(c, "initialize", (s, options) =>
        {
            Fz(s.O);
            ((JsonParserConfig)s.O).Read(options);
            return s;
        });
        D1(c, "parse", (s, source) => JsonReader.Parse((JsonParserConfig)s.O, source));
        DA(Sing((RClass)ext.K["Parser"].O), "parse", 2, 2, (_, b, a) =>
        {
            var config = new JsonParserConfig(c);
            config.Read(a[1]);
            return JsonReader.Parse(config, a[0]);
        });
    }
}
