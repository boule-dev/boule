using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>JSON::State: how the text is made, and how deep the object is that is being written.</summary>
public sealed class JsonState(RClass c) : RObject(c)
{
    // null if empty
    internal RString Indent,
        Space,
        SpaceBefore,
        ObjectNewline,
        ArrayNewline;
    internal Proc AsJson;
    internal long MaxNesting = 100, // 0 for no limit
        Depth,
        BufferLength = 1024;
    internal bool? AllowDuplicateKey; // null warns
    internal bool AllowNan,
        AsciiOnly,
        ScriptSafe,
        Strict;

    internal void CopyFrom(JsonState o)
    {
        (Indent, Space, SpaceBefore, ObjectNewline, ArrayNewline) = (o.Indent, o.Space, o.SpaceBefore, o.ObjectNewline, o.ArrayNewline);
        (AsJson, MaxNesting, Depth, BufferLength, AllowDuplicateKey) = (o.AsJson, o.MaxNesting, o.Depth, o.BufferLength, o.AllowDuplicateKey);
        (AllowNan, AsciiOnly, ScriptSafe, Strict) = (o.AllowNan, o.AsciiOnly, o.ScriptSafe, o.Strict);
    }

    internal static RString Text(Value v)
    {
        if (!Truthy(v))
            return null;
        var s = JsonWriter.CheckString(v);
        return s.L == 0 ? null
            : s.Frozen ? s
            : Frozen(s.Copy());
    }

    internal static long Number(Value v) => Truthy(v) ? ToLong(v) : 0;

    internal static Proc ToProc(Value v) =>
        v.O as Proc
        ?? (Responds(v, "to_proc") ? Send(v, "to_proc").O as Proc : null)
        ?? throw Err(CTypeError, $"wrong argument type {ClassOf(v).Real().Label} (expected Proc)");

    internal void SetBufferLength(Value v)
    {
        if (v.O != null)
            throw Err(CTypeError, $"wrong argument type {ClassOf(v).Real().Label} (expected Integer)");
        if (v.N > 0)
            BufferLength = v.N;
    }

    internal void Configure(Value options)
    {
        if (!Truthy(options))
            return;
        if (options.O is not RHash hash)
            throw Err(CTypeError, $"wrong argument type {ClassOf(options).Real().Label} (expected Hash)");
        foreach (var (key, v) in hash.Items())
            switch ((key.O as RSymbol)?.Name)
            {
                case "indent":
                    Indent = Text(v);
                    break;
                case "space":
                    Space = Text(v);
                    break;
                case "space_before":
                    SpaceBefore = Text(v);
                    break;
                case "object_nl":
                    ObjectNewline = Text(v);
                    break;
                case "array_nl":
                    ArrayNewline = Text(v);
                    break;
                case "max_nesting":
                    MaxNesting = Number(v);
                    break;
                case "allow_nan":
                    AllowNan = Truthy(v);
                    break;
                case "ascii_only":
                    AsciiOnly = Truthy(v);
                    break;
                case "depth":
                    Depth = Number(v);
                    break;
                case "buffer_initial_length":
                    SetBufferLength(v);
                    break;
                case "script_safe"
                or "escape_slash":
                    ScriptSafe = Truthy(v);
                    break;
                case "strict":
                    Strict = Truthy(v);
                    break;
                case "allow_duplicate_key":
                    AllowDuplicateKey = Truthy(v);
                    break;
                case "as_json":
                    AsJson = Truthy(v) ? ToProc(v) : null;
                    break;
            }
    }
}

/// <summary>Writes JSON as generator.c of the json gem does.</summary>
sealed class JsonWriter
{
    const int IoBuffer = 16383;

    // What must be escaped in a string that is not made safe for scripts or for ASCII
    static readonly SearchValues<byte> special = SearchValues.Create([.. Enumerable.Range(0, 32).Select(i => (byte)i), (byte)'"', (byte)'\\']);

    JsonState state;
    bool ownState; // to_json may have been given this one, so it can change it
    long depth;
    readonly Value io;
    byte[] text;
    int length;

    // Only for several threads. Data that needs no method of the program is written as a whole in CRuby, so the text comes from copies
    // of the Arrays and Hashes. Once such a method was called, which can change them, their elements are read again.
    readonly List<RHash> open = [];
    int calls;

    JsonWriter(JsonState state, Value io)
    {
        (this.state, this.io, depth) = (state, io, state.Depth);
        text = new byte[Math.Clamp(state.BufferLength, 64, 1 << 20)];
    }

    /// <param name="io">Where to write the text, or nil or false to return it.</param>
    internal static Value Generate(JsonState state, Value o, Value io)
    {
        var writer = new JsonWriter(state, io);
        writer.Write(o);
        return writer.Finish();
    }

    /// <summary>For the to_json of a String and so on, which does so also for subclasses.</summary>
    internal static Value Generate(JsonState state, Action<JsonWriter> write)
    {
        var writer = new JsonWriter(state, Nil);
        write(writer);
        return writer.Finish();
    }

    Value Finish()
    {
        if (!Truthy(io))
            return new RString(text, length);
        Flush();
        Send(io, "flush");
        return io;
    }

    void Flush()
    {
        if (length > 0)
            Send(io, "write", new RString(text[..length]));
        length = 0;
    }

    Span<byte> Reserve(int n)
    {
        if (n > text.Length - length)
        {
            if (Truthy(io))
                if (text.Length < IoBuffer)
                    Array.Resize(ref text, IoBuffer);
                else
                    Flush();
            if (n > text.Length - length)
                Array.Resize(ref text, Math.Max(checked(length + n), (int)Math.Min(text.Length * 2L, Array.MaxLength)));
        }
        return text.AsSpan(length);
    }

    void Add(ReadOnlySpan<byte> s)
    {
        s.CopyTo(Reserve(s.Length));
        length += s.Length;
    }

    void Add(char c)
    {
        Reserve(1)[0] = (byte)c;
        length++;
    }

    void Add(RString s)
    {
        if (s != null)
            Add(s.Sp);
    }

    void AddIndent()
    {
        if (state.Indent != null)
            for (long i = 0; i < depth; i++)
                Add(state.Indent.Sp);
    }

    // Errors

    static RubyError Error(Value o, string message) => Error(o, V(message));

    static RubyError Error(Value o, Value message)
    {
        var error = (RObject)Send(JsonReader.JsonClass("GeneratorError"), "new", message).O;
        IvPut(error, "@invalid_object", o);
        return new RubyError(error);
    }

    internal static RString CheckString(Value v) =>
        v.O as RString
        ?? throw Err(
            CTypeError,
            $"wrong argument type {(v.IsNil || v.O is RBasic && !Truthy(v) || v.O == ((Value)true).O ? Inspect(v) : ClassOf(v).Real().Label)} (expected String)"
        );

    void Enter()
    {
        depth++;
        if (depth > state.MaxNesting && state.MaxNesting != 0)
            throw Err(
                JsonReader.JsonClass("NestingError"),
                $"nesting of {--depth} is too deep. Did you try to serialize objects with circular references?"
            );
        Chk();
    }

    // Values

    /// <summary>Calls a method, during which the Hashes that are being written cannot get new keys if Ruby code runs.</summary>
    Value Call(Value o, string method, params Value[] args)
    {
        if (!Threads || RunsNoRuby(o, method))
            return Send(o, method, args);
        return Outside(() => Send(o, method, args));
    }

    Value Outside(Func<Value> call)
    {
        calls++;
        int locked = 0;
        try
        {
            for (; locked < open.Count; locked++)
                open[locked].BeginIteration();
            return call();
        }
        finally
        {
            while (locked > 0)
                open[--locked].EndIteration();
        }
    }

    static bool RunsNoRuby(Value o, string method) =>
        o.O is not (RArray or RHash)
        && (method != "to_json" || JsonGenerator.IsOwn(ClassOf(o).Find(method)))
        && ClassOf(o).Find("to_s") is { } text
        && IsBuiltIn("to_s", text);

    Value AsJson(Value o, bool key)
    {
        var p = state.AsJson;
        return !Threads ? p.Call2(p.Self, null, o, key) : Outside(() => p.Call2(p.Self, null, o, key));
    }

    void Write(Value o)
    {
        bool converted = false;
        while (true)
        {
            if (o.O == null || o.O is RBig)
            {
                WriteInteger(o);
                return;
            }
            if (o.IsFlo)
            {
                WriteFloat(o);
                return;
            }
            if (o.IsNil)
            {
                Add("null"u8);
                return;
            }
            var c = o.O.Class;
            switch (o.O)
            {
                case RString s when c == CString:
                    var now = s.Settled;
                    if (Fits(now) || converted)
                    {
                        WriteString(now);
                        return;
                    }
                    o = Encoded(s, false, false);
                    converted = true;
                    continue;
                case RSymbol symbol:
                    if (state.Strict)
                        WriteAnyString(new RString(symbol.Name));
                    else
                        WriteOther(o);
                    return;
                case RHash hash when c == CHash:
                    WriteHash(hash);
                    return;
                case RArray array when c == CArray:
                    WriteArray(array);
                    return;
                case RStruct when c == JsonReader.JsonClass("Fragment"):
                    Add(CheckString(Call(o, "[]", 0L)));
                    return;
            }
            if (o.O == ((Value)true).O || o.O == ((Value)false).O)
            {
                Add(Truthy(o) ? "true"u8 : "false"u8);
                return;
            }
            if (!state.Strict)
            {
                WriteOther(o);
                return;
            }
            if (state.AsJson == null || converted)
                throw Error(o, ToS(ClassOf(o)) + " not allowed in JSON");
            o = AsJson(o, false);
            converted = true;
        }
    }

    void WriteOther(Value o)
    {
        if (!Responds(o, "to_json"))
        {
            WriteAnyString(CheckString(Call(o, "to_s")));
            return;
        }
        if (!ownState)
        {
            var own = new JsonState(JsonGenerator.State);
            own.CopyFrom(state);
            (state, ownState) = (own, true);
        }
        state.Depth = depth;
        Add(CheckString(Call(o, "to_json", state)));
    }

    internal void WriteInteger(Value o)
    {
        if (o.O != null)
        {
            Add(CheckString(Send(o, "to_s")));
            return;
        }
        Utf8Formatter.TryFormat(o.N, Reserve(20), out int written);
        length += written;
    }

    internal void WriteFloat(Value o)
    {
        double x = o.D;
        if (double.IsFinite(x))
        {
            AddFloat(x);
            return;
        }
        if (!state.AllowNan)
        {
            if (state.Strict && state.AsJson != null && AsJson(o, false) is var other && !(other.IsFlo && other.D.Equals(x)))
            {
                Enter();
                Write(other);
                depth--;
                return;
            }
            throw Error(o, ToS(o) + " not allowed in JSON");
        }
        Add(CheckString(Send(o, "to_s")));
    }

    /// <summary>The shortest digits that give the same Float again. Other than Float#to_s it writes 1e+20 and 100000000000000000.0.</summary>
    void AddFloat(double x)
    {
        if (x == 0)
        {
            Add(double.IsNegative(x) ? "-0.0"u8 : "0.0"u8);
            return;
        }
        if (x < 0)
        {
            Add('-');
            x = -x;
        }
        Span<byte> number = stackalloc byte[32],
            digits = stackalloc byte[32];
        x.TryFormat(number, out int size, "R", CultureInfo.InvariantCulture);
        number = number[..size];
        // the value is digits * 10**scale
        int scale = 0,
            count = 0;
        if (number.IndexOf((byte)'E') is >= 0 and var e)
        {
            Utf8Parser.TryParse(number[(e + (number[e + 1] == '+' ? 2 : 1))..], out scale, out _);
            number = number[..e];
        }
        bool fraction = false;
        foreach (byte digit in number)
            if (digit == '.')
                fraction = true;
            else
            {
                if (count > 0 || digit != '0')
                    digits[count++] = digit;
                if (fraction)
                    scale--;
            }
        while (digits[count - 1] == '0')
        {
            count--;
            scale++;
        }
        digits = digits[..count];

        int exponent = scale + count - 1;
        if (scale >= 0 && exponent < 15)
        {
            Add(digits);
            for (; scale > 0; scale--)
                Add('0');
            Add(".0"u8);
        }
        else if (scale < 0 && (scale > -7 || Math.Abs(exponent) < 10))
        {
            int whole = count + scale;
            if (whole > 0)
                Add(digits[..whole]);
            else
                Add('0');
            Add('.');
            for (int i = whole; i < 0; i++)
                Add('0');
            Add(digits[Math.Max(0, whole)..]);
        }
        else
        {
            Add((char)digits[0]);
            if (count > 1)
            {
                Add('.');
                Add(digits[1..]);
            }
            Add('e');
            Add(exponent < 0 ? '-' : '+');
            Utf8Formatter.TryFormat(Math.Abs(exponent), Reserve(8), out int written);
            length += written;
        }
    }

    internal void WriteArray(RArray array)
    {
        Enter();
        var all = Threads ? array.Settled : array;
        if (all.Count == 0)
        {
            Add("[]"u8);
            depth--;
            return;
        }
        Add('[');
        Add(state.ArrayNewline);
        int seen = calls;
        for (int i = 0; (calls == seen ? all : array).TryGet(i, out var x); i++) // to_json can change it
        {
            if (i > 0)
            {
                Add(',');
                Add(state.ArrayNewline);
            }
            AddIndent();
            Write(x);
        }
        depth--;
        if (state.ArrayNewline != null)
        {
            Add(state.ArrayNewline);
            AddIndent();
        }
        Add(']');
    }

    internal void WriteHash(RHash hash)
    {
        Enter();
        var all = hash.Now;
        if (all.Count == 0)
        {
            Add("{}"u8);
            depth--;
            return;
        }
        Add('{');
        bool first = true,
            mixed = false;
        int kind = 0;
        bool shared = all != hash;
        int seen = calls;
        if (shared)
            open.Add(hash);
        else
            hash.BeginIteration();
        try
        {
            for (int i = -1; (i = all.NextIndex(i)) >= 0; )
            {
                var (key, value) = all.At(i);
                if (calls != seen && shared && !hash.Try(key, out value))
                    continue; // deleted meanwhile
                if (!first)
                    Add(',');
                Add(state.ObjectNewline);
                if (state.Indent != null)
                    AddIndent();
                var original = key;
                bool converted = false;
                if (state.Strict && key.O is not (RString or RSymbol))
                {
                    if (state.AsJson != null)
                        (key, converted) = (AsJson(key, true), true);
                    if (key.O is not (RString or RSymbol))
                        throw Error(key, ToS(ClassOf(key)) + " not allowed as object key in JSON");
                    if (first)
                        kind = KindOfKey(original);
                }
                else if (first)
                    kind = KindOfKey(key);
                if (!mixed && key.O is RString or RSymbol && KindOfKey(key) != kind)
                {
                    mixed = true;
                    if (state.AllowDuplicateKey != true)
                        Send(CObject.K["JSON"], "on_mixed_keys_hash", hash, state.AllowDuplicateKey == false);
                }
                first = false;

                var name =
                    key.O is RSymbol symbol ? new RString(symbol.Name)
                    : key.O is RString s && s.Class == CString ? s
                    : KeyText(key);
                var text = Encoded(name, converted, true);
                if (text.O is RString plain && plain.Class == CString)
                    WriteString(plain);
                else
                    Write(text);
                Add(state.SpaceBefore);
                Add(':');
                Add(state.Space);
                if (calls != seen)
                    value = shared ? hash.Try(original, out var now) ? now : value : hash.ValueAt(i);
                Write(value);
            }
        }
        finally
        {
            if (shared)
                open.RemoveAt(open.Count - 1);
            else
                hash.EndIteration();
        }
        depth--;
        if (state.ObjectNewline != null)
        {
            Add(state.ObjectNewline);
            AddIndent();
        }
        Add('}');
    }

    static int KindOfKey(Value key) =>
        key.O is RString ? 1
        : key.O is RSymbol ? 2
        : 0;

    RString KeyText(Value key)
    {
        var text = Call(key, "to_s");
        var c = ClassOf(key).Real().Label;
        return text.O as RString ?? throw Err(CTypeError, $"can't convert {c} to String ({c}#to_s gives {ClassOf(text).Real().Label})");
    }

    // Strings

    static bool Fits(RString s) => s.Ascii || s.Valid && s.Enc == REnc.Utf8;

    /// <summary>The string in UTF-8, or what as_json makes of it.</summary>
    Value Encoded(RString s, bool converted, bool key)
    {
        var now = s.Settled;
        if (Fits(now))
            return now; // only to be written
        if (!converted && state.Strict && state.AsJson != null && AsJson(s, false) is var other && other.O != s)
        {
            if (other.O is RString text)
                return Fits(text) ? text : throw Error(s, "source sequence is illegal/malformed utf-8");
            return key ? throw Error(other, ToS(ClassOf(other)) + " not allowed as object key in JSON") : other;
        }
        if (s.Enc == REnc.Binary)
        {
            var utf8 = new RString(s.Sp.ToArray());
            if (utf8.Valid)
            {
                Warn("JSON.generate: UTF-8 string passed as BINARY, this will raise an encoding error in json 3.0");
                return utf8;
            }
        }
        try
        {
            return Send(s, "encode", ((RClass)CObject.K["Encoding"].O).K["UTF_8"]);
        }
        catch (RubyError e) when (e.Exc.Class.Is((RClass)CObject.K["StandardError"].O))
        {
            var outer = SaveError();
            SetErrorOrRestore(e, outer); // the cause of the other one
            try
            {
                throw Error(s, Send(e.Exc, "message"));
            }
            finally
            {
                RestoreError(outer);
            }
        }
    }

    internal void WriteAnyString(RString s)
    {
        var text = Encoded(s, false, false);
        if (text.O is RString plain)
            WriteString(plain);
        else
            Write(text);
    }

    void WriteString(RString s)
    {
        s = s.Settled;
        if (!s.Valid)
            throw Error(s, "source sequence is illegal/malformed utf-8");
        Add('"');
        var rest = (ReadOnlySpan<byte>)s.Sp;
        if (state.AsciiOnly)
            AddAscii(rest);
        else
            while (true)
            {
                int plain = state.ScriptSafe ? SafeForScripts(rest) : rest.IndexOfAny(special);
                if (plain < 0)
                {
                    Add(rest);
                    break;
                }
                Add(rest[..plain]);
                if (rest[plain] == 0xE2)
                {
                    Add(rest[plain + 2] == 0xA8 ? "\\u2028"u8 : "\\u2029"u8);
                    plain += 2;
                }
                else
                    AddEscaped(rest[plain]);
                rest = rest[(plain + 1)..];
            }
        Add('"');
    }

    /// <summary>Where the first byte is that is not safe, or -1. JavaScript once took U+2028 and U+2029 for line ends.</summary>
    static int SafeForScripts(ReadOnlySpan<byte> s)
    {
        for (int i = 0; i < s.Length; i++)
            if (s[i] < 0x20 || s[i] is (byte)'"' or (byte)'\\' or (byte)'/')
                return i;
            else if (s[i] == 0xE2 && s[i + 1] == 0x80 && s[i + 2] is 0xA8 or 0xA9)
                return i;
        return -1;
    }

    void AddAscii(ReadOnlySpan<byte> s)
    {
        Span<char> units = stackalloc char[2];
        while (s.Length > 0)
        {
            Rune.DecodeFromUtf8(s, out var rune, out int size);
            if (size > 1)
            {
                foreach (char unit in units[..rune.EncodeToUtf16(units)])
                    AddCode(unit);
            }
            else if (s[0] < 0x20 || s[0] is (byte)'"' or (byte)'\\' || s[0] == '/' && state.ScriptSafe)
                AddEscaped(s[0]);
            else
                Add((char)s[0]);
            s = s[size..];
        }
    }

    void AddEscaped(byte c)
    {
        char letter = c switch
        {
            (byte)'\b' => 'b',
            (byte)'\f' => 'f',
            (byte)'\n' => 'n',
            (byte)'\r' => 'r',
            (byte)'\t' => 't',
            >= 0x20 => (char)c,
            _ => '\0',
        };
        if (letter == '\0')
        {
            AddCode(c);
            return;
        }
        Add('\\');
        Add(letter);
    }

    void AddCode(int unit)
    {
        Add("\\u"u8);
        for (int shift = 12; shift >= 0; shift -= 4)
            Add("0123456789abcdef"[unit >> shift & 15]);
    }
}

/// <summary>What generator.so defines.</summary>
static class JsonGenerator
{
    /// <summary>The class JSON::State.</summary>
    internal static RClass State;

    static RClass methods;

    internal static bool IsOwn(Code toJson) => methods.K.Values.Any(m => m.O == toJson?.Owner);

    static JsonState S(Value v) => (JsonState)v.O;

    static JsonState StateOf(Value v) =>
        v.O is JsonState state ? state
        : v.O is RHash ? S(Send(State, "new", v))
        : new JsonState(State);

    public static void Define()
    {
        var generator = (RClass)((RClass)((RClass)CObject.K["JSON"].O).K["Ext"].O).K["Generator"].O;
        State = (RClass)generator.K["State"].O;
        DefineState(State);
        methods = (RClass)generator.K["GeneratorMethods"].O;

        void ToJson(string name, Func<Value, Value, Value> generate) =>
            DA((RClass)methods.K[name].O, "to_json", 0, 1, (s, b, a) => generate(s, a.Length > 0 ? a[0] : Nil));
        ToJson("Object", (s, state) =>
        {
            var text = JsonWriter.CheckString(Send(s, "to_s"));
            return JsonWriter.Generate(StateOf(state), w => w.WriteAnyString(text));
        });
        ToJson("Hash", (s, state) => JsonWriter.Generate(StateOf(state), w => w.WriteHash((RHash)s.O)));
        ToJson("Array", (s, state) => JsonWriter.Generate(StateOf(state), w => w.WriteArray((RArray)s.O)));
        ToJson("Integer", (s, state) => JsonWriter.Generate(StateOf(state), w => w.WriteInteger(s)));
        ToJson("Float", (s, state) => JsonWriter.Generate(StateOf(state), w => w.WriteFloat(s)));
        ToJson("String", (s, state) => JsonWriter.Generate(StateOf(state), w => w.WriteAnyString((RString)s.O)));
        ToJson("TrueClass", (_, _) => V("true"));
        ToJson("FalseClass", (_, _) => V("false"));
        ToJson("NilClass", (_, _) => V("null"));
    }

    static void DefineState(RClass c)
    {
        c.Allocator = k => new JsonState(k);
        D1(Sing(c), "from_state", (_, v) => StateOf(v));
        DA(Sing(c), "generate", 3, 3, (_, b, a) =>
        {
            var state = new JsonState(c);
            state.Configure(a[1]);
            return JsonWriter.Generate(state, a[0], a[2]);
        });
        DA(c, "generate", 1, 2, (s, b, a) => JsonWriter.Generate(S(s), a[0], a.Length > 1 ? a[1] : Nil));
        D1(c, "_configure", (s, options) =>
        {
            Fz(s.O);
            S(s).Configure(options);
            return s;
        });
        D1(c, "initialize_copy", (s, from) =>
        {
            S(s).CopyFrom(S(from));
            return s;
        });

        void Attribute(string reader, string writer, Func<JsonState, Value> get, Action<JsonState, Value> set)
        {
            D0(c, reader, s => get(S(s)));
            D1(c, writer, (s, v) =>
            {
                Fz(s.O);
                set(S(s), v);
                return Nil;
            });
        }
        static Value Text(RString s) => s ?? new RString([]) { Frozen = true };
        Attribute("indent", "indent=", s => Text(s.Indent), (s, v) => s.Indent = JsonState.Text(v));
        Attribute("space", "space=", s => Text(s.Space), (s, v) => s.Space = JsonState.Text(v));
        Attribute("space_before", "space_before=", s => Text(s.SpaceBefore), (s, v) => s.SpaceBefore = JsonState.Text(v));
        Attribute("object_nl", "object_nl=", s => Text(s.ObjectNewline), (s, v) => s.ObjectNewline = JsonState.Text(v));
        Attribute("array_nl", "array_nl=", s => Text(s.ArrayNewline), (s, v) => s.ArrayNewline = JsonState.Text(v));
        Attribute("as_json", "as_json=", s => s.AsJson ?? (Value)false, (s, v) => s.AsJson = JsonState.ToProc(v));
        Attribute("max_nesting", "max_nesting=", s => s.MaxNesting, (s, v) => s.MaxNesting = JsonState.Number(v));
        Attribute("depth", "depth=", s => s.Depth, (s, v) => s.Depth = JsonState.Number(v));
        Attribute("buffer_initial_length", "buffer_initial_length=", s => s.BufferLength, (s, v) => s.SetBufferLength(v));
        Attribute("script_safe", "script_safe=", s => s.ScriptSafe, (s, v) => s.ScriptSafe = Truthy(v));
        Attribute("strict", "strict=", s => s.Strict, (s, v) => s.Strict = Truthy(v));
        Attribute("allow_nan?", "allow_nan=", s => s.AllowNan, (s, v) => s.AllowNan = Truthy(v));
        Attribute("ascii_only?", "ascii_only=", s => s.AsciiOnly, (s, v) => s.AsciiOnly = Truthy(v));
        Also(c, "script_safe", "script_safe?", "escape_slash", "escape_slash?");
        Also(c, "script_safe=", "escape_slash=");
        Also(c, "strict", "strict?");
        D0(c, "check_circular?", s => S(s).MaxNesting != 0);
        D0(c, "allow_duplicate_key?", s => S(s).AllowDuplicateKey is { } allowed ? allowed : Nil);
        c.M["_configure"].V = c.M["allow_duplicate_key?"].V = Vis.Private;
    }
}
