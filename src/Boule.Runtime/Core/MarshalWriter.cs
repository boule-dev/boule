using System.Buffers.Binary;
using System.Globalization;

namespace Boule.Runtime;

/// <summary>Marshal.dump. The format, the order of the objects and the errors are those of marshal.c in CRuby 4.0.10.</summary>
public static partial class RT
{
    /// <summary>
    /// The variables of an exception that Ruby code cannot see. CRuby gives them names without @, which are in the data.
    /// Those that are missing here, such as the receiver of a NameError, are not dumped.
    /// </summary>
    static readonly (string Name, string InData)[] exceptionVariables =
    [
        ("@__msg", "mesg"),
        (TraceVar, "bt"),
        (CauseVar, "cause"),
        ("@__name", "name"),
        ("@__args", "args"),
        ("@__private", "private_call?"),
        ("@__key", "key"),
        ("@__matchee", "matchee"),
        ("@__result", "result"),
        ("@__tag", "tag"),
        ("@__value", "value"),
        ("@__errno", "errno"),
        (StatusVar, "status"),
        ("@__signo", "signo"),
        ("@__error_char", "error_char"),
        ("@__error_bytes", "error_bytes"),
        ("@__readagain_bytes", "readagain_bytes"),
        ("@__incomplete_input", "incomplete_input"),
        ("@__source_encoding_name", "source_encoding_name"),
        ("@__destination_encoding_name", "destination_encoding_name"),
        ("@__source_encoding", "source_encoding"),
        ("@__destination_encoding", "destination_encoding"),
    ];

    const string BacktraceLocations = "bt_locations";

    /// <summary>The slots of a Struct have names that begin with this.</summary>
    const string MemberPrefix = "@__ ";

    /// <summary>Like respond_to?(name, true), which the program may have replaced.</summary>
    static bool RespondsAtAll(Value v, string name)
    {
        var c = ClassOf(v);
        var ask = c.Find("respond_to?");
        if (ask != null && !IsFirst(ask, CKernel))
            return Truthy(ask.CallN(v, null, ask.Arity == 1 ? [RSymbol.Get(name)] : [RSymbol.Get(name), true]));
        return c.Find(name) != null
            || c.Find("respond_to_missing?") is { } missing
                && !IsFirst(missing, CKernel)
                && Truthy(missing.CallN(v, null, [RSymbol.Get(name), true]));
    }

    /// <summary>
    /// The class or module with this name, as rb_path_to_class finds it: every part has to be a constant of just that module, and
    /// const_missing is not called.
    /// </summary>
    static RClass PathToClass(string path)
    {
        if (path == "" || path[0] == '#')
            throw Err(CArgumentError, $"can't retrieve anonymous class {path}");
        var c = CObject;
        for (int at = 0; at < path.Length;)
        {
            int colon = path.IndexOf(':', at),
                end = colon < 0 ? path.Length : colon;
            var name = path[at..end];
            at = end;
            if (colon >= 0)
                at = colon + 1 < path.Length && path[colon + 1] == ':' ? colon + 2 : throw Undefined(colon);
            if (name == "" || !TryNetConst(c, name, out var v) && !TryOwnConst(c, name, out v))
                throw Undefined(at);
            c = v.O as RClass ?? throw Err(CTypeError, $"{path} does not refer to class/module");
        }
        return c;
        RubyError Undefined(int upTo) => Err(CArgumentError, $"undefined class/module {path[..upTo]}");
    }

    /// <summary>
    /// The classes whose objects CRuby keeps in C, so that they cannot be dumped, although here they are ordinary objects.
    /// </summary>
    static readonly HashSet<string> opaque =
    [
        "Enumerator", "Enumerator::Yielder", "Enumerator::Generator", "Enumerator::Producer", "Rational", "Complex", "Binding", "MatchData",
        "Module", "Encoding", "Thread::Backtrace::Location",
    ];

    static bool IsOpaque(RClass c)
    {
        for (; c != CObject && c != null; c = c.Super)
            if (!c.Late && c.Name != null && opaque.Contains(c.Name))
                return true;
        return false;
    }

    /// <summary>An object with nothing but instance variables.</summary>
    static bool IsOrdinary(Value v) => v.O is RObject { IsPlain: true } && !IsOpaque(v.O.Class);

    sealed class MarshalWriter(Value to, bool hasTarget)
    {
        byte[] buffer = new byte[128];
        int size;

        readonly Dictionary<RSymbol, int> symbols = [];

        // the numbers of the objects so far, and how many there are. Not all are in one of the tables
        readonly Dictionary<RBasic, int> objects = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<long, int> floats = [];
        int count;

        readonly Dictionary<RClass, RSymbol> paths = [];
        Dictionary<REnc, RString> encodingNames;
        HashSet<RBasic> userDefined; // whose _dump gave a String with variables that are being written

        /// <summary>Goes up when Ruby code may have run, which can have changed what is being written.</summary>
        int calls;

        // the last class whose objects have none of the methods that replace dumping
        RClass plain;
        int plainSince;

        public RString Text => new(buffer, size) { Enc = REnc.Binary };

        // ---- bytes

        void Raw(ReadOnlySpan<byte> bytes)
        {
            if (size + bytes.Length > buffer.Length)
                Array.Resize(ref buffer, Math.Max(size + bytes.Length, buffer.Length * 2));
            bytes.CopyTo(buffer.AsSpan(size));
            size += bytes.Length;
            if (hasTarget && size >= ThisSystem.BufferSize)
                Flush();
        }

        void Byte(byte b)
        {
            if (size == buffer.Length)
                Array.Resize(ref buffer, size * 2);
            buffer[size++] = b;
            if (hasTarget && size >= ThisSystem.BufferSize)
                Flush();
        }

        void Byte(char c) => Byte((byte)c);

        public void Flush()
        {
            var text = new RString(buffer.AsSpan(0, size).ToArray()) { Enc = REnc.Binary };
            size = 0;
            calls++;
            Send(to, "write", text);
        }

        public void Start()
        {
            Byte(MarshalMajor);
            Byte(MarshalMinor);
        }

        void Long(long x)
        {
            if (x != (int)x)
                throw Err(CTypeError, "long too big to dump");
            if (x == 0)
                Byte(0);
            else if (x is > 0 and < 123)
                Byte((byte)(x + 5));
            else if (x is < 0 and > -124)
                Byte((byte)(x - 5));
            else
            {
                Span<byte> all = stackalloc byte[5];
                int n = 0;
                long rest = x;
                do
                {
                    all[++n] = (byte)rest;
                    rest >>= 8;
                } while (rest != 0 && rest != -1);
                all[0] = (byte)(x < 0 ? -n : n);
                Raw(all[..(n + 1)]);
            }
        }

        void Bytes(ReadOnlySpan<byte> bytes)
        {
            Long(bytes.Length);
            Raw(bytes);
        }

        /// <summary>Bytes for a String, which `write` of the target could change after the length was written.</summary>
        /// <param name="now">The settled string</param>
        void Bytes(RString s, RString now)
        {
            var (bytes, length, seen) = (now.B, now.L, calls);
            Long(length);
            if (calls != seen && !s.Sp.SequenceEqual(bytes.AsSpan(0, length)))
                throw Err(CRuntimeError, "string modified during dump");
            Raw(bytes.AsSpan(0, length));
        }

        // ---- names

        void Symbol(RSymbol y)
        {
            if (symbols.TryGetValue(y, out int known))
            {
                Byte(';');
                Long(known);
                return;
            }
            var text = SymStr(y);
            var enc = text.Ascii || text.Enc == REnc.Binary ? null : text.Enc;
            if (enc != null)
                Byte('I');
            Byte(':');
            Bytes(text.Sp);
            symbols[y] = symbols.Count;
            EncodingAlone(enc);
        }

        void Symbol(string name) => Symbol(RSymbol.Get(name));

        /// <summary>After text that has no variables beside its encoding.</summary>
        void EncodingAlone(REnc enc)
        {
            if (enc == null)
                return;
            Long(1);
            Encoding(enc, 1);
        }

        void Encoding(REnc enc, int limit)
        {
            if (enc == REnc.Utf8 || enc == REnc.Ascii)
            {
                Symbol("E");
                Byte(enc == REnc.Utf8 ? 'T' : 'F');
                return;
            }
            Symbol("encoding");
            encodingNames ??= [];
            if (!encodingNames.TryGetValue(enc, out var name))
                name = encodingNames[enc] = new RString(enc.Name) { Enc = REnc.Binary };
            Write(name, limit >= 0 ? limit + 1 : limit);
        }

        /// <summary>The name of a class or module, through which Marshal.load will find it again.</summary>
        static string PathOf(RClass c)
        {
            var path = c.Label;
            if (path[0] == '#')
                throw Err(CTypeError, $"can't dump anonymous {(c.IsMod ? "module" : "class")} {path}");
            return PathToClass(path) == c ? path : throw Err(CTypeError, $"{path} can't be referred to");
        }

        void Path(RClass c)
        {
            if (!paths.TryGetValue(c, out var path))
                path = paths[c] = RSymbol.Get(PathOf(c));
            Symbol(path);
        }

        /// <summary>The modules that extend just this object.</summary>
        void Extended(RBasic o)
        {
            var own = o.Class;
            if (!own.IsSing)
                return;
            if (own.M.Any(m => !m.Value.Internal) || own.Shape.Names.Length > 0)
                throw Err(CTypeError, "singleton can't be dumped");
            var others = own.Super.Ancestors();
            var all = own.Ancestors();
            // the class itself stands between those that go before it and the others
            bool prepended = all[0] != own;
            foreach (var m in all)
            {
                if (m == own ? !prepended : Array.IndexOf(others, m) >= 0)
                    continue;
                Byte('e');
                var module = m == own ? own.Real() : m;
                var path = module.Label;
                if (path[0] == '#')
                    throw Err(CTypeError, $"can't dump anonymous class {path}");
                Symbol(path);
            }
        }

        void Class(char type, RBasic o, bool extended = true)
        {
            if (extended)
                Extended(o);
            Byte(type);
            Path(o.Class.Real());
        }

        /// <summary>For the types that have a letter of their own.</summary>
        void SubclassOf(RClass known, RBasic o)
        {
            Extended(o);
            var c = o.Class.Real();
            if (c == known)
                return;
            Byte('C');
            Path(c);
        }

        // ---- instance variables

        static readonly List<(string Name, Value Value)> none = [];

        static bool IsSkipped(string name) => name is "E" or "K" or "encoding";

        static List<(string Name, Value Value)> VariablesOf(Value v)
        {
            var all = none;
            void Add(string name, Value x)
            {
                if (name.StartsWith(MemberPrefix, StringComparison.Ordinal))
                    return;
                if (IsSkipped(name))
                    Warn($"instance variable '{name}' on class {ClassOf(v).Label} is not dumped");
                else
                    (all = all == none ? [] : all).Add((name, x));
            }
            if (v.O is RObject o)
            {
                if (o.Class.Is(CException))
                    return OfException(o);
                foreach (var (name, x) in o.Variables())
                    Add(name, x);
            }
            else
                foreach (var (name, x) in OtherIv(v, all => all.ToArray()) ?? [])
                    Add(name, x);
            return all;
        }

        static List<(string Name, Value Value)> OfException(RObject o)
        {
            var all = new List<(string, Value)>();
            var variables = o.Variables();
            Value backtrace = BacktraceOf(o) is { } lines ? lines : Nil;
            foreach (var (_, message) in variables.Where(x => x.Name == "@__msg"))
            {
                all.Add(("mesg", message));
                all.Add(("bt", backtrace));
            }
            foreach (var (name, value) in variables)
            {
                if (name is "@__msg" or TraceVar)
                    continue;
                // KeyError dumps its receiver, but NameError and FrozenError do not
                var inData = name == "@__receiver" ? (o.Class.Is(CKeyError) ? "receiver" : null)
                    : Array.Find(exceptionVariables, x => x.Name == name) is { InData: { } known } ? known
                    : name;
                if (inData != null && !IsSkipped(inData))
                    all.Add((inData, value));
                if (name == "@__args" && variables.All(x => x.Name != "@__private"))
                    all.Add(("private_call?", false));
            }
            if (variables.Any(x => x.Name == TraceVar && x.Value.O is Trace))
                all.Add((BacktraceLocations, backtrace));
            return all;
        }

        void Variables(List<(string Name, Value Value)> all, int limit)
        {
            foreach (var (name, v) in all)
            {
                Symbol(name);
                Write(v, limit);
            }
        }

        // ---- objects

        /// <summary>The encoding to write. Text without one, or something else, has null.</summary>
        static REnc EncodingOf(Value v)
        {
            var enc = v.O switch
            {
                RString s => s.Enc,
                RRegexp r => r.Enc,
                _ => null,
            };
            return enc == REnc.Binary ? null : enc;
        }

        /// <summary>Calls marshal_dump or the like.</summary>
        Value Ask(Value v, string method, params Value[] a)
        {
            calls++;
            var r = Send(v, method, a);
            if (ClassOf(r) == ClassOf(v))
                throw Err(CRuntimeError, $"{ClassOf(v).Label}#{method} returned same class instance");
            return r;
        }

        /// <param name="limit">How deep it may still go; negative for any depth.</param>
        public void Write(Value v, int limit)
        {
            Chk();
            if (limit == 0)
                throw Err(CArgumentError, "exceed depth limit");
            if (v.O == null)
            {
                Integer(v.N);
                return;
            }
            if (v.O is RSymbol y)
            {
                Symbol(y);
                return;
            }
            if (v.IsFlo)
            {
                if (floats.TryGetValue(v.N, out int same))
                    Link(same);
                else
                {
                    floats[v.N] = count++;
                    Byte('f');
                    Bytes(System.Text.Encoding.ASCII.GetBytes(FloatText(v.D)));
                }
                return;
            }
            if (v.IsNil || v.O == TrueO || v.O == FalseO)
            {
                Byte(v.IsNil ? '0' : v.O == TrueO ? 'T' : 'F');
                return;
            }
            if (objects.TryGetValue(v.O, out int known))
            {
                Link(known);
                return;
            }
            if (limit > 0)
                limit--;
            if ((v.O.Class != plain || plainSince != MethodEpoch) && Replaced(v, limit))
                return;
            objects[v.O] = count++;
            Contents(v, limit);
        }

        void Link(int number)
        {
            Byte('@');
            Long(number);
        }

        /// <summary>Writes what marshal_dump or _dump returns, if the object has one of them.</summary>
        bool Replaced(Value v, int limit)
        {
            int since = MethodEpoch;
            calls++;
            if (RespondsAtAll(v, "marshal_dump"))
            {
                objects[v.O] = count++;
                var data = Ask(v, "marshal_dump");
                Class('U', v.O, false);
                Write(data, limit);
                return true;
            }
            if (RespondsAtAll(v, "_dump"))
            {
                UserDefined(v, limit);
                return true;
            }
            // methods called respond_to? and respond_to_missing? can give another answer next time
            if (v.O.Class.Find("respond_to?") is { } ask && IsFirst(ask, CKernel) && v.O.Class.Find("respond_to_missing?") is { } missing && IsFirst(missing, CKernel))
                (plain, plainSince) = (v.O.Class, since);
            return false;
        }

        void UserDefined(Value v, int limit)
        {
            if (userDefined != null && userDefined.Contains(v.O))
                throw Err(CRuntimeError, "can't dump recursive object using _dump()");
            var text = Ask(v, "_dump", limit).O as RString ?? throw Err(CTypeError, "_dump() must return string");
            var now = text.Settled;
            var enc = EncodingOf(now);
            var variables = VariablesOf(text);
            if (enc == null && variables.Count == 0)
                (enc, variables) = (EncodingOf(v), IsOrdinary(v) || v.O is RClass ? none : VariablesOf(v));
            int n = variables.Count + (enc != null ? 1 : 0);
            if (n > 0)
                Byte('I');
            Class('u', v.O, false);
            Bytes(text, now);
            if (n > 0)
            {
                (userDefined ??= new(ReferenceEqualityComparer.Instance)).Add(v.O);
                Long(n);
                if (enc != null)
                    Encoding(enc, limit);
                Variables(variables, limit);
                userDefined.Remove(v.O);
            }
            objects[v.O] = count++;
        }

        void Contents(Value v, int limit)
        {
            if (v.O is RClass c)
            {
                if (c.IsSing)
                    throw Err(CTypeError, "singleton class can't be dumped");
                var path = SymStr(RSymbol.Get(PathOf(c)));
                var nameEnc = path.Ascii ? null : path.Enc;
                if (nameEnc != null)
                    Byte('I');
                Byte(c.IsMod ? 'm' : 'c');
                Bytes(path.Sp);
                EncodingAlone(nameEnc);
                return;
            }
            if (DisguiseOf(v.O.Class) is { } disguise)
            {
                var other = disguise.Dump(v);
                if (!IsOrdinary(other))
                    throw Err(CNotImpl, $"Marshal cannot write {v.O.Class.Real().Label} as {ClassOf(other).Label}");
                Class('o', v.O);
                var its = VariablesOf(other);
                Long(its.Count);
                Variables(its, limit);
                return;
            }
            if (IsOrdinary(v))
            {
                Class('o', v.O);
                var its = VariablesOf(v);
                Long(its.Count);
                Variables(its, limit);
                return;
            }
            var text = (v.O as RString)?.Settled;
            var enc = EncodingOf(text ?? v);
            var variables = VariablesOf(v);
            bool keywords = v.O is RHash { WasKw: true };
            int n = variables.Count + (enc != null ? 1 : 0) + (keywords ? 1 : 0);
            if (n > 0)
                Byte('I');
            switch (v.O)
            {
                case RBig big:
                    Big(big.V.Sign, big.V.IsZero ? [] : System.Numerics.BigInteger.Abs(big.V).ToByteArray(isUnsigned: true));
                    break;
                case RString s:
                    SubclassOf(CString, s);
                    Byte('"');
                    Bytes(s, text);
                    break;
                case RRegexp r:
                    if (r.X == null)
                        throw Err(CTypeError, "uninitialized Regexp");
                    SubclassOf(CRegexp, r);
                    Byte('/');
                    Bytes(r.Source.Sp);
                    Byte((byte)r.Options);
                    break;
                case RArray a:
                    SubclassOf(CArray, a);
                    Elements(a, limit);
                    break;
                case RHash h:
                    SubclassOf(CHash, h);
                    if (h.DefP != null)
                        throw Err(CTypeError, "can't dump hash with default proc");
                    Entries(h, h.Def, false, limit);
                    break;
                case RStruct s:
                    Class('S', s);
                    Long(s.Count);
                    for (int i = 0; i < s.Count; i++)
                    {
                        Symbol(s.Fields.Members[i]);
                        Write(s.Slot(i).Get(), limit);
                    }
                    break;
                case RRange r:
                    Class('o', r);
                    Variables(3, [("excl", r.Ex), ("begin", r.A), ("end", r.B)], limit);
                    break;
                case SetObj s: // as when Set was written in Ruby and had a Hash
                    Class('o', s);
                    Long(1);
                    Symbol("@hash");
                    if (limit == 0)
                        throw Err(CArgumentError, "exceed depth limit");
                    count++;
                    Entries(s.Items, false, true, limit > 0 ? limit - 1 : limit);
                    break;
                case StatusObj s:
                    Class('o', s);
                    Variables(2, [("status", (long)s.Raw), ("pid", (long)s.Pid)], limit);
                    break;
                case IoObj or RMatch or QueueObj or ConditionVariableObj:
                    throw Err(CTypeError, $"can't dump {v.O.Class.Real().Label}");
                default:
                    if (!RespondsAtAll(v, "_dump_data"))
                        throw Err(CTypeError, $"no _dump_data is defined for class {v.O.Class.Real().Label}");
                    var data = Ask(v, "_dump_data");
                    Class('d', v.O);
                    Write(data, limit);
                    break;
            }
            if (n == 0)
                return;
            Long(n);
            if (enc != null)
                Encoding(enc, limit);
            if (keywords)
            {
                Symbol("K");
                Byte('T');
            }
            Variables(variables, limit);
        }

        void Variables(int n, List<(string, Value)> all, int limit)
        {
            Long(n);
            Variables(all, limit);
        }

        void Elements(RArray a, int limit)
        {
            Byte('[');
            // If there are other threads, a copy, so that all elements are from one moment
            var all = Threads ? a.Settled : a;
            int n = all.Count,
                before = calls;
            Long(n);
            for (int i = 0; i < n; i++)
            {
                all.TryGet(i, out var x);
                Write(x, limit);
                if (a.Count != n && calls != before)
                    throw Err(CRuntimeError, "array modified during dump");
            }
        }

        /// <param name="ofSet">Write true for every key.</param>
        void Entries(RHash h, Value otherwise, bool ofSet, int limit)
        {
            if (h.ById)
            {
                Byte('C');
                Symbol("Hash");
            }
            Byte(otherwise.IsNil ? '{' : '}');
            var all = h.Items().ToArray();
            Long(all.Length);
            // Ruby code in this thread cannot add keys now. Other threads can: that would be possible in CRuby as well.
            bool alone = !Threads;
            if (alone)
                h.BeginIteration();
            try
            {
                foreach (var (k, x) in all)
                {
                    Write(k, limit);
                    Write(ofSet ? true : x, limit);
                }
            }
            finally
            {
                if (alone)
                    h.EndIteration();
            }
            if (!otherwise.IsNil)
                Write(otherwise, limit);
        }

        // ---- numbers

        void Integer(long n)
        {
            if (n is >= -(1L << 30) and < 1L << 30)
            {
                Byte('i');
                Long(n);
                return;
            }
            count++; // It has a number, although nothing refers to it
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, n < 0 ? (ulong)-n : (ulong)n);
            Big(Math.Sign(n), bytes.TrimEnd((byte)0));
        }

        void Big(int sign, ReadOnlySpan<byte> bytes)
        {
            Byte('l');
            Byte(sign < 0 ? '-' : '+');
            Long((bytes.Length + 1) / 2);
            Raw(bytes);
            if (bytes.Length % 2 != 0)
                Byte(0);
        }

        /// <summary>The shortest digits that give the same number, in the notation that CRuby uses here.</summary>
        static string FloatText(double d)
        {
            if (!double.IsFinite(d))
                return double.IsNaN(d) ? "nan" : d > 0 ? "inf" : "-inf";
            var sign = double.IsNegative(d) ? "-" : "";
            if (d == 0)
                return sign + "0";
            // "R" has the form 123.45 or 1.2345E+20
            var text = Math.Abs(d).ToString("R", CultureInfo.InvariantCulture);
            int e = text.IndexOf('E');
            int exponent = e < 0 ? 0 : int.Parse(text.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            if (e >= 0)
                text = text[..e];
            int point = text.IndexOf('.');
            if (point < 0)
                point = text.Length;
            else
                text = text.Remove(point, 1);
            int zeros = text.Length - text.TrimStart('0').Length;
            var digits = text.Trim('0');
            point += exponent - zeros; // the number is 0.digits times ten to the power of this
            if (point < -3 || point > digits.Length)
                return $"{sign}{digits[0]}{(digits.Length > 1 ? "." : "")}{digits[1..]}e{point - 1}";
            if (point <= 0)
                return $"{sign}0.{new string('0', -point)}{digits}";
            return point == digits.Length ? sign + digits : $"{sign}{digits[..point]}.{digits[point..]}";
        }
    }
}
