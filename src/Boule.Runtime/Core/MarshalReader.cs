using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// Marshal.load, after marshal.c in CRuby 4.0.10. The data may be damaged or made to do harm, so nothing in it is taken for granted:
/// it must not be able to make an object that the C# code of a class cannot deal with.
/// </summary>
public static partial class RT
{
    const byte MarshalMajor = 4,
        MarshalMinor = 8;

    /// <param name="call">What gets every object that is complete and can give another one for it; or nil.</param>
    sealed class MarshalReader(Value source, Value call, bool freeze)
    {
        const int BufferSize = 8192; // BUFSIZ

        // ---- bytes

        readonly RString text = (source.O as RString)?.Settled; // null if it is an IO
        int offset;

        // Of an IO, only as much is read at a time as the rest of the data must have. What follows it stays in the IO.
        byte[] buffer = [];
        int left; // bytes in the buffer, from offset
        long expected; // bytes that will follow at least

        static RubyError TooShort() => Err(CArgumentError, "marshal data too short");

        RString FromSource(long n)
        {
            var got = Send(source, "read", n);
            return got.IsNil ? throw TooShort() : ToStr(got);
        }

        byte Byte()
        {
            if (text != null)
            {
                var bytes = text.B; // the program can change it meanwhile
                return offset < Math.Min(text.L, bytes.Length) ? bytes[offset++] : throw TooShort();
            }
            if (left > 0 || expected > 0)
            {
                if (left == 0)
                {
                    long n = Math.Min(expected, BufferSize);
                    buffer = FromSource(n).Sp.ToArray();
                    if (buffer.Length < n)
                        throw TooShort();
                    (offset, left) = (0, buffer.Length);
                }
                left--;
                return buffer[offset++];
            }
            var one = Send(source, "getbyte");
            if (one.IsNil)
                throw Err((RClass)CObject.K["EOFError"].O, "end of file reached");
            return one.O is RString part && part.ByteAt(0) is var b and >= 0 ? (byte)b : (byte)ToLong(one);
        }

        byte[] Bytes(long n)
        {
            if (n == 0)
                return [];
            if (text != null)
            {
                if (text.L - offset < n)
                    throw TooShort();
                if (n < 0)
                    throw Negative();
                offset += (int)n;
                return text.Sp[(offset - (int)n)..offset].ToArray();
            }
            if (n < 0 && left + expected <= 0)
                throw Err(CArgumentError, $"negative length {n} given");
            if (n < 0)
                throw Negative();
            if (n <= left)
            {
                left -= (int)n;
                offset += (int)n;
                return buffer[(offset - (int)n)..offset];
            }
            bool exact = left == 0 && expected <= 0;
            long missing = n - left;
            var more = FromSource(exact ? n : Math.Max(missing, Math.Min(expected + 1, BufferSize)));
            if (more.L < missing || exact && more.L != n)
                throw TooShort();
            byte[] all = [.. buffer.AsSpan(offset, left), .. more.Sp[..(int)missing]];
            buffer = more.Sp[(int)missing..].ToArray();
            (offset, left) = (0, buffer.Length);
            return all;
            static RubyError Negative() => Err(CArgumentError, "negative string size (or size too big)");
        }

        RString Text() => new(Bytes(Long())) { Enc = REnc.Binary };

        long Long()
        {
            int c = (sbyte)Byte();
            if (c == 0)
                return 0;
            if (c is > 4 or < -4)
                return c > 0 ? c - 5 : c + 5;
            long x = c > 0 ? 0 : -1;
            for (int i = 0; i < Math.Abs(c); i++)
                x = x & ~(0xffL << 8 * i) | (long)Byte() << 8 * i;
            return x;
        }

        /// <summary>How many elements follow. Do not make room for them: they need not be there.</summary>
        long Length()
        {
            long n = Long();
            return n >= 0 ? n : throw Err(CArgumentError, "negative length");
        }

        // ---- symbols

        sealed class Symbol(RString text)
        {
            public readonly RString Text = text;
            RSymbol symbol;

            public string Name => Get().Name;

            public RSymbol Get() => symbol ??= ToSymbol(Text);
        }

        readonly List<Symbol> symbols = [];

        Symbol KnownSymbol()
        {
            long n = Long();
            return n >= 0 && n < symbols.Count ? symbols[(int)n] : throw Err(CArgumentError, "bad symbol");
        }

        /// <param name="hasEncoding">Its variables follow. They can only give it an encoding.</param>
        Symbol NewSymbol(bool hasEncoding)
        {
            var s = Text();
            // without an encoding, it can be from a very old Ruby or be binary
            if (s.Ascii)
                s.Enc = REnc.Ascii;
            var symbol = new Symbol(s);
            symbols.Add(symbol);
            if (!hasEncoding)
                return symbol;
            REnc enc = null;
            for (long n = Long(); n > 0; n--)
            {
                var name = ReadSymbol();
                enc = EncodingIn(name, Read());
            }
            if (enc != null && enc != REnc.Binary)
            {
                s.Enc = enc;
                if (!s.Valid)
                    throw Err(CArgumentError, $"invalid byte sequence in {enc.Name}: {InspectStr(s)}");
            }
            return symbol;
        }

        Symbol ReadSymbol()
        {
            for (bool hasEncoding = false; ; hasEncoding = true)
                switch (Byte())
                {
                    case (byte)'I':
                        break;
                    case (byte)':':
                        return NewSymbol(hasEncoding);
                    case (byte)';':
                        return !hasEncoding ? KnownSymbol()
                            : throw Err(CArgumentError, "dump format error (symlink with encoding)");
                    case var type:
                        throw Err(CArgumentError, $"dump format error for symbol(0x{type:x})");
                }
        }

        /// <summary>The encoding that a variable stands for; null if it is another variable.</summary>
        static REnc EncodingIn(Symbol name, Value v)
        {
            if (name.Text.Ascii && name.Text.L == 1 && name.Text.B[0] == 'E')
                return v.O == TrueO ? REnc.Utf8
                    : v.O == FalseO ? REnc.Ascii
                    : null;
            if (!name.Text.Sp.SequenceEqual("encoding"u8))
                return null;
            var enc = ToStr(v);
            return !enc.Sp.Contains((byte)0) ? REnc.Find(enc.ToString())
                : throw Err(CArgumentError, "string contains null byte");
        }

        // ---- objects

        // In the order of their numbers. Absent until an object is made whose number is already taken.
        readonly List<Value> objects = [];

        /// <summary>
        /// Those that are not complete. A link to one of them gives it as it is: it is neither given to `call` nor frozen yet.
        /// </summary>
        readonly HashSet<RBasic> incomplete = new(ReferenceEqualityComparer.Instance);

        /// <summary>For freeze: one String for all with the same text, as with literals. By encoding and text.</summary>
        Dictionary<(REnc, ByteText), RString> literals;

        readonly struct ByteText(RString s) : IEquatable<ByteText>
        {
            readonly RString s = s;

            public bool Equals(ByteText other) => s.Sp.SequenceEqual(other.s.Sp);

            public override bool Equals(object other) => other is ByteText t && Equals(t);

            public override int GetHashCode()
            {
                var hash = new HashCode();
                hash.AddBytes(s.Sp);
                return hash.ToHashCode();
            }
        }

        bool Watches => freeze || !call.IsNil;

        int TakeNumber()
        {
            objects.Add(RArray.Absent);
            return objects.Count - 1;
        }

        Value Enter(Value v) => Enter(v, TakeNumber());

        Value Enter(Value v, int number)
        {
            objects[number] = v;
            if (Watches && v.O != null)
                incomplete.Add(v.O);
            return v;
        }

        /// <summary>The object is complete, unless something around it says otherwise.</summary>
        Value Leave(Value v, bool partial)
        {
            if (partial || !Watches)
                return v;
            if (v.O != null)
                incomplete.Remove(v.O);
            if (freeze)
                v = Frozen(v);
            return Called(v);
        }

        Value Called(Value v) => call.IsNil ? v : Send(call, "call", v);

        Value Frozen(Value v)
        {
            if (v.O == null || v.O is RClass)
                return v;
            if (v.O is RString s && s.Class == CString && OtherIv(v, all => all.Count) == 0)
                return Literal(s);
            v.O.Frozen = true;
            return v;
        }

        RString Literal(RString s)
        {
            literals ??= [];
            if (literals.TryGetValue((s.Enc, new(s)), out var known))
                return known;
            s.Frozen = true;
            return literals[(s.Enc, new(s))] = s;
        }

        public Value Load()
        {
            int major = Byte(),
                minor = Byte();
            string Problem(string what) =>
                $"incompatible marshal file format ({what})\n\tformat version {MarshalMajor}.{MarshalMinor} required; {major}.{minor} given";
            if (major != MarshalMajor || minor > MarshalMinor)
                throw Err(CTypeError, Problem("can't be read"));
            if (minor != MarshalMinor && Truthy(Verbose))
                Warn(Problem("can be read"));
            return Read();
        }

        Value Read()
        {
            bool none = false;
            return Read(Byte(), false, ref none, null);
        }

        /// <param name="partial">What is around it still adds something to the object, such as its variables.</param>
        /// <param name="variables">Its variables follow. Set to false when they have been read.</param>
        /// <param name="modules">Those to extend it with. Emptied if that has been done.</param>
        Value Read(byte type, bool partial, ref bool variables, List<RClass> modules)
        {
            Chk();
            Value v;
            switch ((char)type)
            {
                case '0':
                    return Leave(Nil, partial: false);
                case 'T':
                    return Leave(true, partial: false);
                case 'F':
                    return Leave(false, partial: false);
                case 'i':
                    return Leave(Long(), partial: false);
                case ':':
                    v = NewSymbol(variables).Get();
                    variables = false;
                    return Leave(v, partial);
                case ';':
                    return KnownSymbol().Get();
                case '@':
                    return Link();
                case 'I':
                    return WithVariables(partial, modules);
                case 'e':
                    return Extended(partial, ref variables, modules);
                case 'C':
                    return OfClass(partial, ref variables, modules);
                case 'f':
                    return Leave(Enter(Float()), partial: false);
                case 'l':
                    return Leave(Enter(Bignum()), partial: false);
                case '"':
                    return Leave(Enter(Text()), partial);
                case '/':
                    return Leave(Regexp(ref variables), partial);
                case '[':
                    return Leave(Array(), partial);
                case '{':
                case '}':
                    return Leave(Hash(new RHash(), type == '}'), partial);
                case 'S':
                    return Leave(Struct(), partial);
                case 'o':
                    return Leave(Object(), partial);
                case 'u':
                    return UserDefined(partial, ref variables);
                case 'U':
                    return UserMarshal(modules);
                case 'd':
                    return Leave(Data(partial, modules), partial);
                case 'c':
                case 'm':
                case 'M':
                    return Leave(Enter(Module((char)type, ref variables)), partial);
                default:
                    throw Err(CArgumentError, $"dump format error(0x{type:x})");
            }
        }

        Value Link()
        {
            long n = Long();
            if (n < 0 || n >= objects.Count)
                throw Err(CArgumentError, "dump format error (unlinked)");
            var v = objects[(int)n];
            if (v.O == RArray.Absent.O)
                throw Err(CArgumentError, "dump format error (bad link)");
            if (!Watches || v.O != null && incomplete.Contains(v.O))
                return v;
            return Called(freeze && v.O is RString ? Frozen(v) : v);
        }

        // ---- instance variables

        Value WithVariables(bool partial, List<RClass> modules)
        {
            bool follow = true;
            var v = Read(Byte(), true, ref follow, modules);
            if (follow)
                Variables(v);
            return Leave(v, partial);
        }

        /// <returns>Whether they said what its encoding is.</returns>
        bool Variables(Value v)
        {
            long n = Long();
            if (n > 0 && v.O is RClass c)
                throw NoVariables(c.IsMod ? "module" : "class", c.Label);
            bool hasEncoding = false;
            for (; n > 0; n--)
            {
                var name = ReadSymbol();
                var x = Read();
                if (EncodingIn(name, x) is { } enc)
                {
                    hasEncoding = true;
                    if (v.O is RString s)
                    {
                        Fz(s);
                        s.Enc = enc;
                    }
                    else if (v.O is not (RRegexp or RSymbol or REnc or IoObj))
                        throw Err(CArgumentError, $"{ToS(v)} is not enc_capable");
                }
                else if (name.Name == "K")
                {
                    if (v.O is not RHash h)
                        throw Err(CArgumentError, $"ruby2_keywords flag is given but {ToS(v)} is not a Hash");
                    Fz(h);
                    h.WasKw = true;
                }
                else
                    Set(v, name.Name, x);
            }
            return hasEncoding;
        }

        static RubyError NoVariables(string kind, string name) =>
            Err(CTypeError, $"can't override instance variable of {kind} '{name}'");

        /// <summary>Sets an instance variable of an object. The data can have any name.</summary>
        static void Set(Value v, string name, Value x)
        {
            if (v.O is RStruct)
            {
                // ready, so frozen if it is a Data
                if (name.StartsWith(MemberPrefix, StringComparison.Ordinal))
                    return;
                bool frozen = v.O.Frozen;
                v.O.Frozen = false;
                IvSetSlow(new IvSite(name), v, x);
                v.O.Frozen = frozen;
            }
            else if (v.O is RObject e && e.Class.Is(CException))
                SetOfException(e, name, x);
            else
                IvSetSlow(new IvSite(name), v, x);
        }

        static void SetOfException(RObject e, string name, Value x)
        {
            if (name == BacktraceLocations || name == "@__receiver" || exceptionVariables.Any(own => own.Name == name))
                return;
            if (name == "receiver")
                name = "@__receiver";
            else if (System.Array.Find(exceptionVariables, own => own.InData == name).Name is { } own)
            {
                bool sensible = own switch
                {
                    TraceVar => x.O is RArray lines && System.Array.TrueForAll(lines.ToArray(), line => line.O is RString),
                    CauseVar => x.IsNil || x.O is RObject cause && cause.Class.Is(CException),
                    StatusVar or "@__signo" or "@__errno" => x.O == null,
                    _ => true,
                };
                if (!sensible)
                    return;
                if (own == CauseVar && !x.IsNil && (x.O == e || IsCauseOf(e, (RObject)x.O)))
                    throw Err(CArgumentError, "circular causes");
                name = own;
            }
            IvPut(e, name, x);
        }

        // ---- classes

        static RClass ClassAt(string path) =>
            PathToClass(path) is { IsMod: false } c ? c : throw Err(CArgumentError, $"{path} does not refer to class");

        static RClass ModuleAt(string path) =>
            PathToClass(path) is { IsMod: true } c ? c : throw Err(CArgumentError, $"{path} does not refer to module");

        Value Module(char type, ref bool variables)
        {
            var name = Text();
            if (variables && type != 'M')
            {
                long n = Long();
                if (n > 0)
                {
                    var key = ReadSymbol();
                    if (EncodingIn(key, Read()) is { } enc)
                    {
                        name.Enc = enc;
                        n--;
                    }
                }
                variables = n > 0;
            }
            var path = name.ToString();
            var c = type switch
            {
                'c' => ClassAt(path),
                'm' => ModuleAt(path),
                _ => PathToClass(path),
            };
            if (variables)
                throw NoVariables(type switch { 'c' => "class", 'm' => "module", _ => "class/module" }, path);
            return c;
        }

        /// <summary>The variables that follow are only for a Regexp, which needs its encoding from the start.</summary>
        Value ReadInner(byte type, bool partial, ref bool variables, List<RClass> modules)
        {
            bool none = false;
            return Read(type, partial, ref type is (byte)'/' or (byte)'C' or (byte)'e' ? ref variables : ref none, modules);
        }

        Value Extended(bool partial, ref bool variables, List<RClass> modules)
        {
            var path = ReadSymbol().Name;
            var m = PathToClass(path);
            modules ??= [];
            Value v;
            if (m.IsMod)
            {
                modules.Add(m);
                v = ReadInner(Byte(), true, ref variables, modules);
                Extend(v, modules);
            }
            else // the modules before the class itself are those that were prepended
            {
                v = ReadInner(Byte(), true, ref variables, null);
                if (ClassOf(v) != m)
                    throw Err(CArgumentError, $"prepended class {path} differs from class {ClassOf(v).Label}");
                var own = Sing(v);
                foreach (var module in Enumerable.Reverse(modules))
                    Mix(own, own.Pre, module);
                Invalidate(null);
            }
            modules.Clear();
            return Leave(v, partial);
        }

        static void Extend(Value v, List<RClass> modules)
        {
            if (modules.Count == 0)
                return;
            var own = Sing(v);
            foreach (var module in Enumerable.Reverse(modules))
                Mix(own, own.Inc, module);
            Invalidate(null);
        }

        Value OfClass(bool partial, ref bool variables, List<RClass> modules)
        {
            var c = ClassAt(ReadSymbol().Name);
            byte type = Byte();
            if (c == CHash && type is (byte)'{' or (byte)'}')
            {
                var h = new RHash();
                h.Rehash(true);
                return Leave(Hash(h, type == '}'), partial);
            }
            var v = ReadInner(type, partial, ref variables, modules);
            bool fits = v.O switch
            {
                RString => c.Is(CString),
                RArray => c.Is(CArray),
                RHash => c.Is(CHash),
                RRegexp => c.Is(CRegexp),
                RStruct s => c.Fields == s.Fields,
                _ => false,
            };
            if (!fits)
                throw Err(CArgumentError, "dump format error (user class)");
            if (v.O.Class == c)
                return v;
            if (literals != null && v.O is RString shared && literals.GetValueOrDefault((shared.Enc, new(shared))) == shared)
                v = new RString(shared.Sp.ToArray()) { Enc = shared.Enc, Frozen = true };
            v.O.Class = c;
            return v;
        }

        // ---- the types

        Value Float()
        {
            var s = Bytes(Long());
            int end = System.Array.IndexOf(s, (byte)0);
            var number = System.Text.Encoding.Latin1.GetString(s, 0, end < 0 ? s.Length : end);
            switch (number)
            {
                case "nan":
                    return double.NaN;
                case "inf":
                    return double.PositiveInfinity;
                case "-inf":
                    return double.NegativeInfinity;
            }
            // as strtod: as much as looks like a number
            int at = 0;
            while (at < number.Length && number[at] is ' ' or (>= '\t' and <= '\r'))
                at++;
            int start = at;
            void Sign()
            {
                if (at < number.Length && number[at] is '+' or '-')
                    at++;
            }
            int Digits()
            {
                int from = at;
                while (at < number.Length && char.IsAsciiDigit(number[at]))
                    at++;
                return at - from;
            }
            Sign();
            int digits = Digits();
            if (digits > 0 && at + 1 < number.Length && number[at] == '.' && char.IsAsciiDigit(number[at + 1]))
            {
                at++;
                Digits();
            }
            if (digits == 0)
                at = start = 0;
            else if (at < number.Length && number[at] is 'e' or 'E')
            {
                int before = at++;
                Sign();
                if (Digits() == 0)
                    at = before;
            }
            double d = digits == 0 ? 0
                : double.Parse(number.AsSpan(start, at - start), NumberStyles.Float, CultureInfo.InvariantCulture);
            return WithMantissa(d, s.AsSpan(at));
        }

        /// <summary>Ruby before 1.9.3 wrote few digits, a zero byte and the last bits of the number.</summary>
        static double WithMantissa(double d, ReadOnlySpan<byte> rest)
        {
            if (rest.Length < 2 || rest[0] != 0 || d == 0 || !double.IsFinite(d))
                return d;
            rest = rest[1..];
            const int inDigits = 53 - 16;
            double size = Math.Abs(d);
            int exponent = Math.ILogB(size) + 1;
            double sum = Math.Truncate(Math.ScaleB(size, inDigits - exponent));
            for (int place = 0; !rest.IsEmpty && place > -2000;)
            {
                var part = rest[..Math.Min(4, rest.Length)];
                rest = rest[part.Length..];
                uint bits = 0;
                foreach (byte b in part)
                    bits = bits << 8 | b;
                place -= 8 * part.Length;
                sum += Math.ScaleB(bits, place);
            }
            return Math.CopySign(Math.ScaleB(sum, exponent - inDigits), d);
        }

        Value Bignum()
        {
            byte sign = Byte();
            if (sign is not ((byte)'+' or (byte)'-'))
                throw Err(CArgumentError, "invalid Bignum sign");
            long n = Length();
            var size = new BigInteger(Bytes(n <= long.MaxValue / 2 ? n * 2 : throw TooBig()), isUnsigned: true);
            return Big(sign == '-' ? -size : size);
        }

        static RubyError TooBig() => Err(CArgumentError, "marshaled data too big");

        Value Regexp(ref bool variables)
        {
            var pattern = Text();
            int options = Byte(),
                number = TakeNumber();
            bool hasEncoding = false;
            if (variables)
            {
                hasEncoding = Variables(pattern);
                variables = false;
            }
            var r = NewRegexp(hasEncoding ? pattern : WithoutOldEscapes(pattern), options);
            r.Frozen = false;
            CopyVariables(r, pattern);
            return Enter(r, number);
        }

        /// <summary>For Ruby 1.8, where these letters meant nothing special after a backslash.</summary>
        static RString WithoutOldEscapes(RString pattern)
        {
            var o = new List<byte>(pattern.L);
            bool escaped = false;
            foreach (byte b in pattern.Sp)
            {
                if (escaped && "ghijklmopquyEFHIJKLNOPQRSTUVXY"u8.Contains(b))
                    o.RemoveAt(o.Count - 1);
                o.Add(b);
                escaped = b == '\\' && !escaped;
            }
            return pattern.New([.. o]);
        }

        Value Array()
        {
            long n = Length();
            var a = new RArray();
            var v = Enter(a);
            expected += n - 1;
            for (; n > 0; n--)
            {
                a.Push(Read());
                expected--;
            }
            expected++;
            return v;
        }

        Value Hash(RHash h, bool hasDefault)
        {
            long n = Length();
            if (n > long.MaxValue / 4)
                throw TooBig();
            var v = Enter(h);
            expected += (n - 1) * 2;
            for (; n > 0; n--)
            {
                var key = Read();
                h.Set(key, Read());
                expected -= 2;
            }
            expected += 2;
            if (hasDefault)
                h.Def = Read();
            return v;
        }

        Value Struct()
        {
            int number = TakeNumber();
            var c = ClassAt(ReadSymbol().Name);
            long n = Length();
            if (c.Fields == null)
                throw Err(CTypeError, $"class {c.Label} not a struct");
            var s = RStruct.New(c);
            if (n != s.Count)
                throw Err(CTypeError, $"struct {c.Label} not compatible (struct size differs)");
            expected += (n - 1) * 2;
            var v = Enter(s, number);
            var values = new Value[n];
            for (int i = 0; i < n; i++)
            {
                var name = ReadSymbol().Name;
                if (name != s.Fields.Members[i].Name)
                    throw Err(
                        CTypeError,
                        $"struct {c.Label} not compatible (:{name} for :{s.Fields.Members[i].Name})"
                    );
                values[i] = Read();
                expected -= 2;
            }
            expected += 2;
            for (int i = 0; i < n; i++)
                s.Slot(i).Set(values[i]);
            if (c.Is(CData))
                s.Frozen = true;
            return v;
        }

        Value Object()
        {
            int number = TakeNumber();
            var c = ClassAt(ReadSymbol().Name);
            if (c.Is(CRange))
            {
                var r = new RRange(Nil, Nil, false) { Class = c, Frozen = false };
                Enter(r, number);
                var its = VariablesOfOther(r);
                if (its.TryGetValue("excl", out var without) && !without.IsNil)
                {
                    // checks that the ends can be compared
                    var (from, to) = (its.GetValueOrDefault("begin", Nil), its.GetValueOrDefault("end", Nil));
                    if (!from.IsNil && !to.IsNil && !(IsI(from) && IsI(to)) && Send(from, "<=>", to).IsNil)
                        throw Err(CArgumentError, "bad value for range");
                    (r.A, r.B, r.Ex) = (from, to, Truthy(without));
                }
                r.Frozen = c == CRange;
                return r;
            }
            if (c.Is(CStatus))
            {
                var status = new StatusObj(c);
                Enter(status, number);
                var its = VariablesOfOther(status);
                int Number(string name) =>
                    its.TryGetValue(name, out var x) && !x.IsNil ? ToInt(x) : 0;
                status.Raw = Number("status");
                status.Pid = Number("pid");
                return status;
            }
            var v = Alloc(c);
            if (v.O is SetObj set)
            {
                Enter(v, number);
                var items = VariablesOfOther(set).GetValueOrDefault("@hash", Nil);
                if (items.O is not RHash h)
                    throw Err(CTypeError, $"wrong argument type {Named(items)} (expected Hash)");
                foreach (var (_, x) in h.Items())
                    if (x.O != TrueO)
                        throw Err(CRuntimeError, $"expect true as Set value: {ClassOf(x).Real().Label}");
                if (h.ById)
                    set.Items.Rehash(true);
                foreach (var (k, _) in h.Items())
                    set.Items.Set(k, true);
                set.Initialized = true;
                return v;
            }
            if (!IsOrdinary(v))
                throw Err(CArgumentError, "dump format error");
            Enter(v, number);
            Variables(v);
            return v;
        }

        /// <summary>The variables that stand for the state of an object which has none here.</summary>
        Dictionary<string, Value> VariablesOfOther(Value v)
        {
            var all = new Dictionary<string, Value>();
            for (long n = Long(); n > 0; n--)
            {
                var name = ReadSymbol().Name;
                all[name] = Read();
            }
            return all;
        }

        // ---- objects that load themselves

        Value UserDefined(bool partial, ref bool variables)
        {
            var name = ReadSymbol().Name;
            // the message of a NameError. Here it is just a String.
            bool isMessage = name == "NameError::message";
            var c = isMessage ? CString : ClassAt(name);
            if (!isMessage && !RespondsAtAll(c, "_load"))
                throw Err(CTypeError, $"class {name} needs to have method '_load'");
            var data = Text();
            if (variables)
            {
                Variables(data);
                variables = false;
            }
            var v = isMessage ? data : Send(c, "_load", data);
            if (c == CEncoding && v.O is not REnc)
            {
                var wanted = StrOf(v).ToString();
                v = REnc.Find(wanted) ?? throw Err(CArgumentError, $"unknown encoding name - {wanted}");
            }
            Enter(v); // links to it do not call `call` again
            if (partial)
                return v;
            if (freeze && v.O != null)
                v.O.Frozen = true;
            return Called(v);
        }

        Value UserMarshal(List<RClass> modules)
        {
            var name = ReadSymbol().Name;
            var c = ClassAt(name);
            bool isRational = c == CObject.K["Rational"].O;
            if (isRational || c == CObject.K["Complex"].O)
            {
                var number = RObject.New(c);
                Enter(number);
                SetNumber(number, isRational, Read());
                return Leave(number, partial: false);
            }
            var v = Alloc(c);
            if (modules != null)
            {
                Extend(v, modules);
                modules.Clear();
            }
            if (!RespondsAtAll(v, "marshal_load"))
                throw Err(CTypeError, $"instance of {name} needs to have method 'marshal_load'");
            Enter(v);
            var data = Read();
            Send(v, "marshal_load", data);
            CopyVariables(v, data);
            if (freeze)
                v.O.Frozen = true;
            return Called(v); // but links to it do not
        }

        /// <summary>Gives an object the variables of another one that it has not.</summary>
        static void CopyVariables(Value to, Value from)
        {
            (string, Value)[] all = [];
            if (from.O is RObject o)
            {
                if (IsOrdinary(from) && !o.Class.Is(CException))
                    all = [.. o.Shape.Names.Select(name => (name, IvAt(from, name)))];
            }
            else
                all = OtherIv(from, its => its.Select(x => (x.Key, x.Value)).ToArray()) ?? [];
            foreach (var (name, x) in all)
                if (!IvDef(to, name))
                    Set(to, name, x);
        }

        static void SetNumber(RObject v, bool isRational, Value data)
        {
            if (data.O is not RArray parts)
                throw Err(CTypeError, $"wrong argument type {Named(data)} (expected Array)");
            if (parts.Count != 2)
                throw Err(
                    CArgumentError,
                    $"marshaled {(isRational ? "rational" : "complex")} must have an array whose length is 2 but {parts.Count}"
                );
            var (a, b) = (parts.Get(0), parts.Get(1));
            if (isRational)
            {
                if (!IsI(a) || !IsI(b))
                    throw Err(CTypeError, "not an integer");
                if (BI(b).IsZero)
                    throw Err(CZeroDiv, "divided by 0");
                if (BI(b).Sign < 0)
                    (a, b) = (Big(-BI(a)), Big(-BI(b)));
            }
            else if (!ClassOf(a).Is(CNumeric) || !ClassOf(b).Is(CNumeric))
                throw Err(CTypeError, "not a real"); // CRuby takes anything
            Send(v, "__set", a, b);
        }

        Value Data(bool partial, List<RClass> modules)
        {
            var name = ReadSymbol().Name;
            var v = Alloc(ClassAt(name));
            if (v.O is not RObject || v.O is RStruct || IsOrdinary(v))
                throw Err(CArgumentError, "dump format error");
            Enter(v);
            if (!RespondsAtAll(v, "_load_data"))
                throw Err(CTypeError, $"class {name} needs to have instance method '_load_data'");
            bool none = false;
            Send(v, "_load_data", Read(Byte(), partial, ref none, modules));
            return v;
        }
    }

    static void BootMarshal()
    {
        var c = Cl("Marshal", null, true);
        c.K["MAJOR_VERSION"] = (long)MarshalMajor;
        c.K["MINOR_VERSION"] = (long)MarshalMinor;
        var own = Sing(c);

        static RubyError NoIo() => Err(CTypeError, "instance of IO needed");
        DA(own, "dump", 1, 3, (s, b, a) =>
        {
            Value to = Nil;
            int limit = -1;
            if (a.Length == 3)
            {
                to = a[1];
                if (!a[2].IsNil)
                    limit = ToInt(a[2]);
                if (to.IsNil)
                    throw NoIo();
            }
            else if (a.Length == 2)
            {
                if (IsI(a[1]))
                    limit = ToInt(a[1]);
                else if (a[1].IsNil)
                    throw NoIo();
                else
                    to = a[1];
            }
            if (!to.IsNil)
            {
                if (!Responds(to, "write"))
                    throw NoIo();
                if (Responds(to, "binmode"))
                    Send(to, "binmode");
            }
            var writer = new MarshalWriter(to, !to.IsNil);
            writer.Start();
            writer.Write(a[0], limit);
            if (to.IsNil)
                return writer.Text;
            writer.Flush();
            return to;
        });

        Def(own, "load", new WithKeywords(["freeze"], (s, a, option) =>
        {
            if (a.Length is not (1 or 2))
                throw ArgErr(a.Length, "1..2");
            var from = a[0];
            if (TryStr(from) is { } text)
                from = text;
            else if (!Responds(from, "getbyte") || !Responds(from, "read"))
                throw NoIo();
            else if (Responds(from, "binmode"))
                Send(from, "binmode");
            var call = a.Length > 1 && Truthy(a[1]) ? a[1] : Nil;
            return new MarshalReader(from, call, Truthy(option("freeze") ?? Nil)).Load();
        }));
        Also(own, "load", "restore");
    }
}
