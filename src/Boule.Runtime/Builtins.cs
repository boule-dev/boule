using System.Globalization;
using System.Numerics;
using System.Text;
using Boule.Loupe;

namespace Boule.Runtime;

public static partial class RT
{
    static void Mix(RClass into, List<RClass> list, RClass module)
    {
        lock (into.M)
            list.Add(module);
    }

    static Value SetClassVisibility(Value module, Value[] names, Vis visibility)
    {
        var c = Sing(module);
        try
        {
            foreach (var x in names is [{ O: RArray list }] ? list.Sp : names)
            {
                SetVisibility(c, Str(x), visibility);
            }
        }
        finally // those before a wrong name keep their new visibility
        {
            Invalidate(null);
        }
        return module;
    }

    // unbuffered under a debugger, so output appears as the user steps
    public static readonly StandardStream Out = new(
        System.Diagnostics.Debugger.IsAttached
            ? Console.OpenStandardOutput()
            : Stream.Synchronized(new BufferedStream(Console.OpenStandardOutput(), 65536)),
        "<STDOUT>"
    );

    /// <summary>Ruby runs inside somebody else's program, which exit must not end.</summary>
    public static bool Embedded;

    public static Value Big(BigInteger v) =>
        v >= long.MinValue && v <= long.MaxValue ? new Value((long)v) : new RBig(v);

    static bool IsI(Value v) => v.O == null || v.O is RBig;

    static BigInteger BI(Value v) => v.O == null ? v.N : ((RBig)v.O).V;

    static bool IsN(Value v) => IsI(v) || v.IsFlo;

    static double DD(Value v) =>
        v.O == null ? v.N
        : v.IsFlo ? v.D
        : v.O is RBig b ? (double)b.V
        : v.O is RObject && ClassOf(v).Is(CNumeric) ? KernelFloat(v)
        : throw Err(CTypeError, "can't convert " + Kind(v) + " into Float");

    static string Kind(Value v) =>
        v.IsNil ? "nil"
        : v.O == TrueO ? "true"
        : v.O == FalseO ? "false"
        : ClassOf(v).Real().Name;

    static Value Shift(Value a, long n) => n >= 0 ? Big(BI(a) << (int)n) : Big(BI(a) >> (int)-n);

    static BigInteger FDiv(BigInteger a, BigInteger b)
    {
        if (b.IsZero)
            throw Err(CZeroDiv, "divided by 0");
        var q = BigInteger.DivRem(a, b, out var r);
        return !r.IsZero && (r.Sign < 0) != (b.Sign < 0) ? q - 1 : q;
    }

    static (Value, Value) Coerced(Value a, Value b) =>
        Send(b, "coerce", a).O is RArray { L: 2 } pair
            ? (pair.A[0], pair.A[1])
            : throw Err(CTypeError, "coerce must return [x, y]");

    /// <summary>For Integer and Float with something else on the right.</summary>
    static Value CompareCoerced(Value a, Value b)
    {
        if (b.O is not RObject || ClassOf(b).Find("coerce") == null)
            return Nil;
        var (x, y) = Coerced(a, b);
        return Send(x, "<=>", y);
    }

    static Value IntPow(Value a, Value b)
    {
        BigInteger x = BI(a),
            y = BI(b);
        if (x.IsOne || x == -1)
            return x.IsOne || y.IsEven ? 1L : -1L;
        if (y.Sign < 0)
            return Send(Send(a, "to_r"), "**", b);
        if (x.IsZero)
            return y.IsZero ? 1L : 0L;
        // a BigInteger has at most 2**31 bits
        return y <= int.MaxValue && x.GetBitLength() * (long)y <= int.MaxValue
            ? Big(BigInteger.Pow(x, (int)y))
            : throw Err(CArgumentError, "exponent is too large");
    }

    static Value Num(string op, Value a, Value b)
    {
        if (!IsN(b))
        {
            if (b.O != null && ClassOf(b).Find("coerce") != null)
            {
                var (x, y) = Coerced(a, b);
                return Send(x, op, y);
            }
            if (op is "<" or ">" or "<=" or ">=")
                throw Err(
                    CArgumentError,
                    $"comparison of {Kind(a)} with {(b.O is RString ? Inspect(b) : b.IsNil || b.O is RObject ? (b.IsNil ? "nil" : Inspect(b)) : Inspect(b))} failed"
                );
            throw Err(CTypeError, $"{Kind(b)} can't be coerced into {Kind(a)}");
        }
        if (IsI(a) && IsI(b))
        {
            if (a.O == null && b.O == null)
                switch (op)
                {
                    case "+":
                        return AddFix(a, b);
                    case "-":
                        return SubFix(a, b);
                    case "*":
                        return MulFix(a, b);
                    case "/":
                        return DivFix(a, b);
                    case "%":
                        return ModFix(a, b);
                }
            BigInteger x = BI(a),
                y = BI(b);
            switch (op)
            {
                case "+":
                    return Big(x + y);
                case "-":
                    return Big(x - y);
                case "*":
                    return Big(x * y);
                case "/":
                    return Big(FDiv(x, y));
                case "%":
                    return Big(x - FDiv(x, y) * y);
                case "<":
                    return x < y;
                case ">":
                    return x > y;
                case "<=":
                    return x <= y;
                case ">=":
                    return x >= y;
                case "**":
                    return IntPow(a, b);
            }
        }
        double c = DD(a),
            d = DD(b);
        return op switch
        {
            "+" => c + d,
            "-" => c - d,
            "*" => c * d,
            "/" => c / d,
            "%" => FMod(c, d),
            "<" => c < d,
            ">" => c > d,
            "<=" => c <= d,
            ">=" => c >= d,
            "**" when c < 0 && double.IsFinite(d) && d != Math.Floor(d) => Send(Send(a, "to_c"), "**", b),
            "**" => Math.Pow(c, d),
            _ => throw new Exception(op),
        };
    }

    static double FMod(double a, double b)
    {
        var r = Math.IEEERemainder(a, b);
        r = a % b;
        return r != 0 && (r < 0) != (b < 0) ? r + b : r;
    }

    public static bool Eq(Value a, Value b)
    {
        if (a.O == b.O && (a.N == b.N) && !a.IsFlo)
            return true;
        if (IsN(a) && IsN(b))
        {
            if (IsI(a) && IsI(b))
                return BI(a) == BI(b);
            return DD(a) == DD(b);
        }
        if (IsN(a))
            return b.O is RObject and not RClass && Truthy(Send(b, "==", a));
        if (a.O is RString x)
            return b.O is RString y
                ? StrEq(x, y)
                : b.O is RObject && Responds(b, "to_str") && Truthy(Send(b, "==", a));
        if (a.O is RArray p)
        {
            if (b.O is not RArray q)
                return b.O is RObject && Responds(b, "to_ary") && Truthy(Send(b, "==", a));
            return p.L == q.L && Nested(p, q, 2, true, () =>
                {
                    for (int i = 0; i < p.L; i++)
                        if (i >= q.L || !Same(p.A[i], q.A[i]) && !Eq(p.A[i], q.A[i]))
                            return false;
                    return true;
                });
        }
        if (a.O is RHash h)
            return b.O is RHash k
                ? HashEq(h, k, false)
                : b.O is RObject && Responds(b, "to_hash") && Truthy(Send(b, "==", a));
        if (a.O is RRange r)
            return b.O is RRange s && Eq(r.A, s.A) && Eq(r.B, s.B) && r.Ex == s.Ex;
        if (a.O is RObject o && a.O is not RClass)
        {
            var m = ClassOf(a).Find("==");
            if (m.Owner != CBasic)
                return Truthy(m.Call1(a, null, b));
        }
        return false;
    }

    public static bool Eql(Value a, Value b)
    {
        if (a.O == null || b.O == null)
            return a.O == b.O && a.N == b.N;
        if (a.IsFlo || b.IsFlo)
            return a.O == b.O && a.D == b.D;
        if (a.O == b.O)
            return true;
        if (a.O is RObject && a.O is not RClass)
        {
            var m = ClassOf(a).Find("eql?");
            return m.Owner != CKernel && Truthy(m.Call1(a, null, b));
        }
        return Overridden(a.O, "eql?") is { } own
            ? Truthy(own.Call1(a, null, b))
            : BuiltinEql(a, b);
    }

    /// <summary>Method objects are equal if they are for the same method, perhaps by another name, and the same receiver.</summary>
    static bool SameMethod(Value a, Value b) =>
        Same(a, b)
        || a.O is CodeProc { C: { } m } x
            && b.O is CodeProc { C: { } n } y
            && m.Origin == n.Origin
            && m.Owner == n.Owner
            && x.Lambda == y.Lambda // Method or UnboundMethod
            && Same(x.Recv, y.Recv);

    /// <summary>The method with which a subclass or a single object replaces that of String, Array or Hash.</summary>
    static Code Overridden(RBasic o, string n)
    {
        var plain =
            o is RString ? CString
            : o is RArray ? CArray
            : o is RHash ? CHash
            : null;
        if (plain == null || o.Class == plain)
            return null;
        var m = o.Class.Find(n);
        return m.Owner == plain || m.Owner == CKernel ? null : m;
    }

    static bool BuiltinEql(Value a, Value b)
    {
        if (a.O == b.O)
            return true;
        if (a.O is RArray or RHash)
            b = Plain(b);
        if (a.O is RArray p && b.O is RArray q)
            return p.L == q.L && Nested(p, q, 3, true, () =>
                {
                    for (int i = 0; i < p.L; i++)
                        if (i >= q.L || !Eql(p.A[i], q.A[i]))
                            return false;
                    return true;
                });
        if (a.O is RString s1 && b.O is RString s2)
            return StrEq(s1, s2);
        if (a.O is RHash h1 && b.O is RHash h2)
            return HashEq(h1, h2, true);
        if (a.O is RRange r1 && b.O is RRange r2)
            return Eql(r1.A, r2.A) && Eql(r1.B, r2.B) && r1.Ex == r2.Ex;
        if (a.O is CodeProc)
            return SameMethod(a, b);
        return a.O.Class == b.O.Class && Eq(a, b);
    }

    [ThreadStatic]
    static HashSet<object> hashing;

    [ThreadStatic]
    static bool hashCycle;

    public static int HashOf(Value v)
    {
        if (v.O == null)
            return v.N.GetHashCode();
        if (v.IsFlo)
            return v.D == 0 ? 0 : v.D.GetHashCode(); // 0.0 and -0.0 are the same key
        if (v.O is RSymbol)
            return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(v.O);
        if (v.O is RString s)
            return BytesHash(s); // also for a subclass with its own hash method, as in CRuby
        return Overridden(v.O, "hash") is { } own
            ? IntHash(own.Call0(v, null))
            : BuiltinHash(v);
    }

    /// <summary>The result of a hash method written in Ruby.</summary>
    static int IntHash(Value h)
    {
        h = ToInteger(h);
        if (h.O is RBig b)
            return b.V.GetHashCode();
        // what the built-in methods return is an int already, and has to stay the same
        return h.N == (int)h.N ? (int)h.N : h.N.GetHashCode();
    }

    static int BytesHash(RString s)
    {
        var h = new HashCode();
        h.AddBytes(s.Sp);
        return h.ToHashCode();
    }

    static int BuiltinHash(Value v)
    {
        if (v.O is RString s)
            return BytesHash(s);
        if (v.O is RArray or RHash)
        {
            // a structure that contains itself hashes to a constant as a whole, so equal ones hash alike
            hashing ??= new(ReferenceEqualityComparer.Instance);
            bool outer = hashing.Count == 0;
            if (outer)
                hashCycle = false;
            if (!hashing.Add(v.O))
            {
                hashCycle = true;
                return 0;
            }
            try
            {
                var h = new HashCode();
                if (v.O is RArray a)
                    for (int i = 0; i < a.L && !hashCycle; i++)
                        h.Add(HashOf(a.A[i]));
                else
                {
                    int sum = 0; // the order of the entries does not matter
                    foreach (var (k, x) in ((RHash)v.O).Items())
                        if (!hashCycle)
                            sum += HashCode.Combine(HashOf(k), HashOf(x));
                    h.Add(sum);
                }
                return outer && hashCycle ? 0x5EED : h.ToHashCode();
            }
            finally
            {
                hashing.Remove(v.O);
            }
        }
        if (v.O is RBig b)
            return b.V.GetHashCode();
        if (v.O is RRange r)
            return HashCode.Combine(HashOf(r.A), HashOf(r.B), r.Ex);
        if (v.O is CodeProc { C: { } method })
            return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(method.Origin);
        if (v.O is RObject && v.O is not RClass)
        {
            var m = ClassOf(v).Find("hash");
            if (m.Owner != CKernel)
                return IntHash(m.Call0(v, null));
        }
        return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(v.O);
    }

    public static string FloS(double d)
    {
        if (double.IsNaN(d))
            return "NaN";
        if (double.IsInfinity(d))
            return d > 0 ? "Infinity" : "-Infinity";
        if (d == 0)
            return double.IsNegative(d) ? "-0.0" : "0.0";
        var e = d.ToString("E16", CultureInfo.InvariantCulture);
        var r = d.ToString("R", CultureInfo.InvariantCulture);
        double a = Math.Abs(d);
        if (a >= 1e16 || a < 1e-4)
        {
            string dig = new string(r.Where(c => true).ToArray());
            int ex;
            string m;
            int ei = r.IndexOf('E');
            if (ei >= 0)
            {
                m = r[..ei];
                ex = int.Parse(r[(ei + 1)..], CultureInfo.InvariantCulture);
            }
            else
            {
                var neg = r[0] == '-';
                var t = r.TrimStart('-');
                int dot = t.IndexOf('.');
                if (dot < 0)
                {
                    ex = t.Length - 1;
                    t = t.TrimEnd('0');
                    m = t[0] + (t.Length > 1 ? "." + t[1..] : "");
                }
                else
                {
                    var ds = t.Replace(".", "");
                    int k = 0;
                    while (ds[k] == '0')
                        k++;
                    ex = dot - 1 - k;
                    ds = ds[k..];
                    m = ds[0] + (ds.Length > 1 ? "." + ds[1..] : "");
                }
                if (neg)
                    m = "-" + m;
            }
            if (!m.Contains('.'))
                m += ".0";
            return m + "e" + (ex < 0 ? "-" : "+") + Math.Abs(ex).ToString("00");
        }
        if (r.Contains('E'))
            r = d.ToString("F0", CultureInfo.InvariantCulture);
        return r.Contains('.') ? r : r + ".0";
    }

    public static string ToS(Value v)
    {
        if (v.O == null)
            return v.N.ToString(CultureInfo.InvariantCulture);
        switch (v.O)
        {
            case RString s:
                return s.ToString();
            case RSymbol y:
                return y.Name;
            case RBig b:
                return b.V.ToString();
        }
        if (v.IsFlo)
            return FloS(v.D);
        if (v.IsNil)
            return "";
        if (v.O == TrueO)
            return "true";
        if (v.O == FalseO)
            return "false";
        var r = Send(v, "to_s");
        return r.O is RString q ? q.ToString() : AnyS(v);
    }

    static string AnyS(Value v) => $"#<{ClassOf(v).Real().Name}>";

    /// <summary>A name given as a String or Symbol.</summary>
    [CompiledCode(1)]
    public static string Str(Value v) =>
        v.O is RSymbol y ? y.Name
        : TryStr(v) is { } s ? s.ToString()
        : throw Err(CTypeError, $"{Inspect(v)} is not a symbol nor a string");

    static RString RS(Value v) => ToStr(v);

    static long Int(Value v) => ToLong(v);

    static bool Ident(string s) =>
        s.Length > 0
        && (char.IsLetter(s[0]) || s[0] == '_')
        && s[..^1].All(c => char.IsLetterOrDigit(c) || c == '_')
        && (char.IsLetterOrDigit(s[^1]) || s[^1] is '_' or '?' or '!' or '=');

    static readonly HashSet<string> ops =
    [
        "+",
        "-",
        "*",
        "/",
        "%",
        "**",
        "==",
        "!=",
        "<",
        ">",
        "<=",
        ">=",
        "<=>",
        "===",
        "[]",
        "[]=",
        "<<",
        ">>",
        "!",
        "=~",
        "&",
        "|",
        "^",
        "~",
        "+@",
        "-@",
    ];

    static string InsSym(string s) =>
        Ident(s)
        || ops.Contains(s)
        || s.StartsWith('@') && Ident(s.TrimStart('@'))
        || s.StartsWith('$')
            ? ":" + s
            : ":" + InspectStr(new RString(s));

    [CompiledCode(1)]
    public static Value SrcEnc(string name) => REnc.Find(name) ?? REnc.Utf8;

    [ThreadStatic]
    static HashSet<object> insp;

    public static string Inspect(Value v)
    {
        if (v.O is RArray or RHash || v.O is RObject and not RClass)
        {
            insp ??= new(ReferenceEqualityComparer.Instance);
            if (!insp.Add(v.O))
                return v.O is RArray ? "[...]"
                    : v.O is RHash ? "{...}"
                    : $"#<{ClassOf(v).Real().Name} ...>";
            try
            {
                return Insp0(v);
            }
            finally
            {
                insp.Remove(v.O);
            }
        }
        return Insp0(v);
    }

    static string Insp0(Value v)
    {
        switch (v.O)
        {
            case RString s:
                return InspectStr(s).ToString();
            case RSymbol y:
                return InsSym(y.Name);
            case RArray a:
                return "[" + string.Join(", ", a.Sp.ToArray().Select(Inspect)) + "]";
            case RHash h:
                return h.Count == 0
                    ? "{}"
                    : "{"
                        + string.Join(
                            ", ",
                            h.Items()
                                .Select(e =>
                                    (
                                        e.K.O is RSymbol y
                                            ? (
                                                Ident(y.Name) && y.Name[^1] != '='
                                                    ? y.Name
                                                    : InspectStr(new RString(y.Name)).ToString()
                                            ) + ": "
                                            : Inspect(e.K) + " => "
                                    ) + Inspect(e.V)
                                )
                        )
                        + "}";
            case RRange r:
                return (r.A.IsNil ? r.B.IsNil ? "nil" : "" : Inspect(r.A))
                    + (r.Ex ? "..." : "..")
                    + (r.B.IsNil ? r.A.IsNil ? "nil" : "" : Inspect(r.B));
        }
        if (v.IsNil)
            return "nil";
        if (v.O == null || v.IsFlo || v.O is RBig || v.O == TrueO || v.O == FalseO)
            return ToS(v);
        return ToS(Send(v, "inspect"));
    }

    static Value Cmp(Value a, Value b)
    {
        if (IsN(a) && IsN(b))
        {
            if (IsI(a) && IsI(b))
                return (long)Math.Sign(BI(a).CompareTo(BI(b)));
            double x = DD(a),
                y = DD(b);
            return double.IsNaN(x) || double.IsNaN(y) ? Nil : (long)x.CompareTo(y);
        }
        if (IsN(a))
            return CompareCoerced(a, b);
        if (a.O is RString s && b.O is RString t)
        {
            int r = Math.Sign(s.Sp.SequenceCompareTo(t.Sp));
            // same bytes in incomparable encodings are ordered by encoding
            if (r == 0 && !StrEq(s, t))
                r = REnc.All.IndexOf(s.Enc) > REnc.All.IndexOf(t.Enc) ? 1 : -1;
            return (long)r;
        }
        if (a.O is RSymbol p && b.O is RSymbol q)
            return (long)Math.Sign(string.CompareOrdinal(p.Name, q.Name));
        if (a.O is RArray c && Plain(b).O is RArray d)
            return Nested(c, d, 1, Nil, () =>
            {
                for (int i = 0; i < c.L && i < d.L; i++)
                {
                    var r = Send2(c.A[i], "<=>", d.A[i]);
                    if (r.O != null || r.N != 0)
                        return r;
                }
                return (long)c.L.CompareTo(d.L);
            });
        if (a.O is RObject && ClassOf(a).Find("<=>") is { } m && m.Owner != CKernel)
            return m.Call1(a, null, b);
        return Eq(a, b) ? 0L : Nil;
    }

    /// <summary>a.op(b) with a shortcut for the built-in types.</summary>
    static Value Send2(Value a, string op, Value b) => a.O is RObject ? Send(a, op, b) : Cmp(a, b);

    [ThreadStatic]
    static int depth;

    /// <summary>Runs an operation on two containers. Only once it is nested deeply does it start looking for cycles.</summary>
    static T Nested<T>(object a, object b, int op, T whenRecursive, Func<T> body)
    {
        depth++;
        try
        {
            return depth > 4 ? Guarded(a, b, op, whenRecursive, body) : body();
        }
        finally
        {
            depth--;
        }
    }

    internal static int CmpI(Value a, Value b)
    {
        var r = Cmp(a, b);
        return r.O == null
            ? Math.Sign(r.N)
            : throw Err(
                CArgumentError,
                $"comparison of {Kind(a)} with {(b.O == null || b.IsNil || b.IsFlo ? Inspect(b) : Kind(b))} failed"
            );
    }

    [CompiledCode(1)]
    public static bool IvDef(Value s, string n) => s.O is RObject o && o.Shape.Idx.ContainsKey(n);

    [CompiledCode(1)]
    public static bool GvDef(string n) => n == "$!" || G.ContainsKey(n);

    [CompiledCode(1)]
    public static Value MethName(Code h) => h.Name == null ? Nil : RSymbol.Get(h.Name);

    [CompiledCode(1)]
    public static bool IsNil(Value v) => v.IsNil;

    static RClass Cl(string n, RClass s, bool m = false)
    {
        var c = new RClass(n, s, m);
        CObject.K[n] = c;
        return c;
    }

    static void D0(RClass c, string n, F0 f) => Def(c, n, new Bi0(f));

    static void D1(RClass c, string n, F1 f) => Def(c, n, new Bi1(f));

    static void DN(RClass c, string n, FN f) => Def(c, n, new BiN(f));

    static Value V(string s) => new RString(s);

    static RString Frozen(RString s)
    {
        s.Frozen = true;
        return s;
    }

    /// <summary>The method that alias, private and the like act on. Modules also see Object's methods.</summary>
    static Code FindForChange(RClass c, string n) =>
        c.Find(n) ?? (c.IsMod ? CObject.Find(n) : null) ?? throw NoMethodToChange(c, n);

    static RubyError NoMethodToChange(RClass c, string n) =>
        Err(CNameError, $"undefined method '{n}' for {(c.IsMod ? "module" : "class")} '{Inspect(c)}'");

    static void SetVisibility(RClass c, string n, Vis v)
    {
        // methods of prepended modules do not count; one that is undefined here hides those of the superclass
        if (!c.M.TryGetValue(n, out var old))
            old = c.FindAfter(c, n) ?? (c.IsMod ? CObject.Find(n) : null);
        if (old is null or Undef)
            throw NoMethodToChange(c, n);
        var m = old.Clone();
        m.V = v;
        if (old.Owner != c)
            m.CopiedFrom ??= old.Owner;
        m.Owner = c;
        if (c is Refinement)
            Refinements.NoteName(n);
        c.M[n] = m;
    }

    static Value Copied(Value from, RBasic to)
    {
        if (side.TryGetValue(from.O, out var vars))
            foreach (var (n, x) in vars)
                side.GetOrCreateValue(to)[n] = x;
        Send(to, "initialize_copy", from);
        return to;
    }

    static Value DupV(Value v)
    {
        switch (v.O)
        {
            case RString s:
                return Copied(v, new RString([]) { Class = s.Class.Real() });
            case RArray a:
                return Copied(v, new RArray { Class = a.Class.Real() });
            case RHash h:
                return Copied(v, new RHash { Class = h.Class.Real() });
            case RClass:
                return v;
            case NetObject:
                throw Err(CTypeError, $"allocator undefined for {ClassOf(v).Real().Name}");
            case RObject o:
            {
                var c = o.Class.Real();
                var n = o is IoObj io ? new IoObj(c, io.Stream) : new RObject(c);
                n.Shape = o.Shape;
                for (int i = 0; i < o.Shape.Names.Length; i++)
                    n.Slot(i) = o.Slot(i);
                if (ClassOf(v).Find("initialize_copy") is { } m)
                    m.Call1(n, null, v);
                return n;
            }
            default:
                return v;
        }
    }

    public static void Boot()
    {
        CClass = null;
        CBasic = new("BasicObject", null);
        CObject = new("Object", CBasic);
        CModule = new("Module", CObject);
        CClass = new("Class", CModule);
        foreach (var c in new[] { CBasic, CObject, CModule, CClass })
        {
            c.Class = CClass;
            CObject.K[c.Name] = c;
        }
        CKernel = Cl("Kernel", null, true);
        CObject.Inc.Add(CKernel);
        CComparable = Cl("Comparable", null, true);
        CEnumerable = Cl("Enumerable", null, true);
        CMath = Cl("Math", null, true);
        CMath.K["PI"] = Math.PI;
        CMath.K["E"] = Math.E;
        CNumeric = Cl("Numeric", CObject);
        CNumeric.Inc.Add(CComparable);
        CInteger = Cl("Integer", CNumeric);
        CFloat = Cl("Float", CNumeric);
        CString = Cl("String", CObject);
        CString.Inc.Add(CComparable);
        CSymbol = Cl("Symbol", CObject);
        CArray = Cl("Array", CObject);
        CHash = Cl("Hash", CObject);
        CRange = Cl("Range", CObject);
        foreach (var c in new[] { CArray, CHash, CRange })
            c.Inc.Add(CEnumerable);
        CNil = Cl("NilClass", CObject);
        CTrue = Cl("TrueClass", CObject);
        CFalse = Cl("FalseClass", CObject);
        CProc = Cl("Proc", CObject);
        CFiber = Cl("Fiber", CObject);
        CException = Cl("Exception", CObject);
        CScriptError = Cl("ScriptError", CException);
        CNotImpl = Cl("NotImplementedError", CScriptError);
        CSystemStackError = Cl("SystemStackError", CException);
        CStandardError = Cl("StandardError", CException);
        CArgumentError = Cl("ArgumentError", CStandardError);
        CUncaught = Cl("UncaughtThrowError", CArgumentError);
        CTypeError = Cl("TypeError", CStandardError);
        CNameError = Cl("NameError", CStandardError);
        CNoMethodError = Cl("NoMethodError", CNameError);
        CZeroDiv = Cl("ZeroDivisionError", CStandardError);
        CIndexError = Cl("IndexError", CStandardError);
        CKeyError = Cl("KeyError", CIndexError);
        CStopIteration = Cl("StopIteration", CIndexError);
        CRangeError = Cl("RangeError", CStandardError);
        CFloatDomain = Cl("FloatDomainError", CRangeError);
        CRuntimeError = Cl("RuntimeError", CStandardError);
        CFrozenError = Cl("FrozenError", CRuntimeError);
        CLocalJump = Cl("LocalJumpError", CStandardError);
        CFiberError = Cl("FiberError", CStandardError);
        Cl("IOError", CStandardError);
        CSyntaxError = Cl("SyntaxError", CScriptError);
        CLoadError = Cl("LoadError", CScriptError);
        CNoPat = Cl("NoMatchingPatternError", CStandardError);
        CNoPatKey = Cl("NoMatchingPatternKeyError", CNoPat);
        CBinding = Cl("Binding", CObject);
        Cl("EncodingError", CStandardError);
        Cl("SecurityError", CException);
        CNoMem = Cl("NoMemoryError", CException);
        Cl("Interrupt", Cl("SignalException", CException));
        Cl("ThreadError", CStandardError);
        Cl("ClosedQueueError", CStopIteration);
        BootEncoding();
        var P0 = Cl("Primitive", null, true); // conversions and checks for prelude.rb
        var prim = Sing(P0);
        D1(prim, "int", (s, a) => ToInteger(a));
        D1(prim, "str", (s, a) => ToStr(a));
        D1(prim, "ary", (s, a) => ToAry(a));
        D1(prim, "hash", (s, a) => ToHash(a));
        D1(prim, "try_ary", (s, a) => TryAry(a) is { } x ? x : Nil);
        D1(prim, "name", (s, a) => RSymbol.Get(Str(a)));
        D1(prim, "check_frozen", (s, a) =>
        {
            Fz(a.O);
            CheckWritable(a.O);
            return Nil;
        });
        D1(prim, "write_warning", (s, a) =>
        {
            WriteWarning(a);
            return Nil;
        });
        D1(prim, "set_last_match", (s, a) => LastMatch = a);
        DA(prim, "need_boundary", 2, 2, (s, b, a) =>
        {
            NeedBoundary(S(a[0]), a[1].N);
            return Nil;
        });
        D1(prim, "allocate", (s, a) => new RObject((RClass)a.O));
        D1(prim, "warn", (s, a) =>
        {
            Warn(ToS(a));
            return Nil;
        });
        // methods that CRuby implements once compare equal, although their enumerators know the name they were called by
        DA(prim, "same_methods", 2, -1, (s, b, a) =>
        {
            var c = (RClass)a[0].O;
            for (int i = 2; i < a.Length; i++)
                c.M[Str(a[i])].SameAs(c.M[Str(a[1])]);
            return Nil;
        });
        // Kernel#catch calls enter_catch and, whatever happens, leave_catch; find_catch gives the block that leaves it
        DA(prim, "enter_catch", 1, 1, (s, b, a) =>
        {
            Catches = new CatchFrame(a[0], b, Catches);
            return Nil;
        });
        DA(prim, "leave_catch", 0, 0, (s, b, a) =>
        {
            Catches = Catches.Outer;
            return Nil;
        });
        D1(prim, "find_catch", (s, a) => FindCatch(a));
        DA(prim, "cmp", 3, 3, (s, b, a) => (long)SortResult(a[0], a[1], a[2]));
        DA(prim, "random", 2, 2, (s, b, a) =>
        {
            long n = a[1].N;
            if (a[0].IsNil)
                return Random.Shared.NextInt64(n);
            if (!Responds(a[0], "rand"))
                throw NoConversion(a[0], "Random");
            long r = ToLong(Send(a[0], "rand", n));
            return r >= 0 && r < n
                ? r
                : throw Err(CRangeError, $"random number too {(r < 0 ? "small" : "big")} {r}");
        });
        NilO.Class = CNil;
        TrueO.Class = CTrue;
        FalseO.Class = CFalse;
        FloatTag.Class = CFloat;
        Main = new RObject(CObject);
        CFloat.K["INFINITY"] = double.PositiveInfinity;
        CFloat.K["NAN"] = double.NaN;
        CFloat.K["EPSILON"] = Math.BitIncrement(1.0) - 1;
        CFloat.K["MAX"] = double.MaxValue;
        G["$/"] = G["$-0"] = new RString("\n") { Frozen = true };
        G["$,"] = G["$;"] = Nil;
        G["$:"] = G["$LOAD_PATH"] = G["$-I"] = new RArray();
        G["$\""] = G["$LOADED_FEATURES"] = new RArray();
        G["$DEBUG"] = G["$-d"] = false;
        G["$VERBOSE"] = G["$-v"] = G["$-w"] = false;
        G["$0"] = G["$PROGRAM_NAME"] = V("main");
        G["$$"] = (long)Environment.ProcessId;
        DefineRubyConstants();
        CObject.K["ARGV"] = new RArray();
        var K = CKernel;
        var B = CBasic; // Kernel
        DN(B, "initialize", (s, b, a) => Nil);
        DN(B, "method_missing", (s, b, a) =>
            throw Err(
                CNoMethodError,
                $"{(Missing.TakeBySuper() ? "super: no superclass" : "undefined")} method '{ToS(a[0])}' for {Desc(s)}"
            )
        );
        D1(B, "==", (s, a) => s.O == a.O && s.N == a.N);
        D1(B, "equal?", (s, a) => s.O == a.O && s.N == a.N);
        D1(B, "!=", (s, a) => !(s.O is RObject ? Truthy(Send(s, "==", a)) : Eq(s, a)));
        D0(B, "!", s => !Truthy(s));
        Def(B, "__send__", new Send());
        Def(B, "instance_exec", new InstExec());
        Def(B, "instance_eval", new InstExec { Eval = true });
        Def(K, "send", new Send());
        Def(K, "public_send", new Send());
        DN(K, "raise", (s, b, a) =>
        {
            if (a.Length == 0)
                throw CurError is { } co
                    ? Raise(co)
                    : Err(CRuntimeError, "unhandled exception");
            var x = a[0];
            RObject e;
            if (x.O is RString)
                e = MkExc(CRuntimeError, ToS(x));
            else if (x.O is RClass c)
                e = Send(x, "new", a.Length > 1 ? [a[1]] : []).O as RObject;
            else
            {
                e = x.O as RObject;
                if (a.Length > 1)
                    IvPut(e, "@__msg", a[1]);
            }
            if (e == null || !e.Class.Is(CException))
                throw Err(CTypeError, "exception class/object expected");
            if (a.Length > 2 && a[2].O is not RHash)
                Send(e, "set_backtrace", a[2]);
            throw Raise(e);
        });
        D0(K, "class", s => ClassOf(s).Real());
        D0(K, "singleton_class", s => Sing(s));
        D0(K, "frozen?", s => s.O == null || s.O.Frozen);
        D0(K, "freeze", s =>
        {
            if (s.O != null)
                s.O.Frozen = true;
            return s;
        });
        D0(K, "nil?", s => s.IsNil);
        // objects that call this through super must not be asked for their own hash again
        D0(K, "hash", s => (long)(
            s.O is RObject
                ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.O)
                : HashOf(s)
        ));
        D0(K, "object_id", s =>
            s.O == null
                ? s.N * 2 + 1
                : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.O) * 8L
        );
        D0(K, "to_s", s => s.O == Main ? V("main") : V(AnyS(s)));
        D0(K, "itself", s => s);
        DN(K, "dup", (s, b, a) => DupV(s));
        DA(K, "clone", 0, 1, (s, b, a) =>
        {
            var opt = Options(ref a);
            var freeze = opt != null && opt.Try(RSymbol.Get("freeze"), out var f) ? f : Nil;
            if (!freeze.IsNil && freeze.O != TrueO && freeze.O != FalseO)
                throw Err(CArgumentError, $"unexpected value for freeze: {Named(freeze)}");
            var d = DupV(s);
            if (d.O == null || d.O == s.O)
                return freeze.O == FalseO && s.O is not (null or RClass)
                    ? throw Err(CArgumentError, $"can't unfreeze {Named(s)}")
                    : d;
            // singleton methods and extended modules come along
            if (s.O.Class.IsSing && s.O is not RClass)
            {
                var from = s.O.Class;
                var to = Sing(d);
                foreach (var (n, m) in from.M)
                {
                    var copy = m.Clone();
                    Def(to, n, copy);
                    // super goes on from the same place
                    copy.Name = m.Name;
                    if (m.Owner != from)
                        copy.Owner = m.Owner;
                    copy.CopiedFrom = m.CopiedFrom == from ? to : m.CopiedFrom;
                }
                RClass[] included;
                lock (from.M)
                    included = [.. from.Inc];
                foreach (var m in included)
                    Mix(to, to.Inc, m);
                foreach (var (n, v) in from.K)
                    to.K[n] = v;
                Invalidate(null);
            }
            d.O.Frozen = freeze.IsNil ? s.O.Frozen : Truthy(freeze);
            return d;
        });
        D0(K, "inspect", s =>
        {
            if (s.O == Main)
                return V("main");
            if (s.O is not RObject o || o.Shape.Names.Length == 0)
                return V(AnyS(s));
            return V(
                "#<"
                    + ClassOf(s).Real().Name
                    + " "
                    + string.Join(
                        ", ",
                        o.Shape.Names.Select((n, i) => n + "=" + Inspect(o.Slot(i)))
                    )
                    + ">"
            );
        });
        D1(K, "===", (s, a) => Eq(s, a));
        D1(K, "=~", (s, a) => Nil);
        D1(K, "eql?", (s, a) =>
            s.O is RObject ? Same(s, a)
            : s.O == null || s.IsFlo || a.O == null || a.IsFlo ? Eql(s, a)
            : BuiltinEql(s, a)
        );
        D1(K, "<=>", (s, a) => Eq(s, a) ? 0L : Nil);
        F1 isa = (s, a) => ClassOf(s).Is((RClass)a.O);
        D1(K, "is_a?", isa);
        D1(K, "kind_of?", isa);
        D1(K, "instance_of?", (s, a) => ClassOf(s).Real() == a.O);
        Def(K, "respond_to?", new Scoped(1, 2, (active, s, b, a) =>
            MethDefIn(s, Str(a[0]), a.Length > 1 && Truthy(a[1]), active)
            || ClassOf(s).Find("respond_to_missing?") is { } m
                && Truthy(m.CallN(s, null, [a[0], false]))
        ));
        Def(K, "method", new Scoped(1, 1, (active, s, b, a) =>
            new CodeProc
            {
                C = Resolve(s, Str(a[0]), true, false, active),
                Recv = s,
                Lambda = true,
            }
        ));
        D1(K, "instance_variable_get", (s, a) => IvAt(s, Str(a)));
        DN(K, "instance_variable_set", (s, b, a) =>
        {
            IvSetSlow(new IvSite(Str(a[0])), s, a[1]);
            return a[1];
        });
        D1(K, "instance_variable_defined?", (s, a) => IvDef(s, Str(a)));
        D0(K, "instance_variables", s => new RArray(
            s.O is RObject o
                ? o
                    .Shape.Names.Where(n => !n.StartsWith("@__"))
                    .Select(n => (Value)RSymbol.Get(n))
                    .ToArray()
                : []
        ));
        DN(K, "define_singleton_method", (s, b, a) =>
        {
            Def(Sing(s), Str(a[0]), new ProcMethod(b ?? ToProc(a[1])));
            return a[0];
        });
        DN(K, "extend", (s, b, a) =>
        {
            if (a.Any(m => m.O is Refinement))
                throw Err(CTypeError, "Cannot extend object with refinement");
            foreach (var m in Enumerable.Reverse(a)) // the first goes in front
            {
                Mix(Sing(s), Sing(s).Inc, (RClass)m.O);
                Invalidate(null);
                if (ClassOf(m).Find("extended") is { } h)
                    h.Call1(m, null, s);
            }
            return s;
        });
        DN(K, "methods", (s, b, a) =>
            new RArray(
                ClassOf(s)
                    .Ancestors()
                    .Where(c => c != CKernel && c != CBasic && c != CObject)
                    .SelectMany(c => c.M.Keys)
                    .Distinct()
                    .Select(n => (Value)RSymbol.Get(n))
                    .ToArray()
            )
        );
        DN(K, "singleton_methods", (s, b, a) =>
            new RArray(
                ClassOf(s).IsSing
                    ? ClassOf(s).M.Keys.Select(n => (Value)RSymbol.Get(n)).ToArray()
                    : []
            )
        );
        DN(K, "lambda", (s, b, a) =>
        {
            b.Lambda = true;
            return b;
        });
        DN(K, "proc", (s, b, a) => b);
        DN(K, "require", Require);
        DN(K, "load", Load);
        F1 lvg = (s, a) =>
        {
            var (e, f) = BLocal((BindObj)s.O, Str(a));
            return f == null
                ? throw Err(CNameError, $"local variable '{Str(a)}' is not defined for {AnyS(s)}")
                : (Value)f.GetValue(e);
        };
        D1(CBinding, "local_variable_get", lvg);
        DN(CBinding, "local_variable_set", (s, b, a) =>
        {
            var (e, f) = BLocal((BindObj)s.O, Str(a[0]));
            f?.SetValue(e, a[1]);
            return a[1];
        });
        D1(CBinding, "local_variable_defined?", (s, a) =>
            BLocal((BindObj)s.O, Str(a)).Item2 != null
        );
        D0(CBinding, "receiver", s => ((BindObj)s.O).Self);
        D0(CBinding, "local_variables", s => EvalCall([], (BindObj)s.O, "local_variables", "", 0));
        DN(CBinding, "eval", (s, b, a) =>
            EvalCall([a[0], s, .. a[1..]], (BindObj)s.O, "eval", "", 1)
        );
        D0(CBinding, "irb", s => Nil);
        {
            var fl = Cl("File", Cl("IO", CObject));
            var fs = Sing(fl);
            DN(fs, "join", (s, b, a) => V(string.Join("/", a.Select(ToS))));
            DN(fs, "dirname", (s, b, a) => V(Path.GetDirectoryName(Str(a[0])) ?? "/"));
            DN(fs, "basename", (s, b, a) =>
                V(
                    a.Length > 1
                        ? Path.GetFileNameWithoutExtension(Str(a[0]))
                        : Path.GetFileName(Str(a[0]))
                )
            );
            DN(fs, "expand_path", (s, b, a) =>
                V(Path.GetFullPath(Path.Combine(a.Length > 1 ? Str(a[1]) : ".", Str(a[0]))))
            );
            D1(fs, "exist?", (s, a) => File.Exists(Str(a)));
            D1(fs, "file?", (s, a) => File.Exists(Str(a)));
            DN(fs, "write", (s, b, a) =>
            {
                var data = RS(a[1]).Sp.ToArray();
                File.WriteAllBytes(Str(a[0]), data);
                return (long)data.Length;
            });
            DN(fs, "read", (s, b, a) => new RString(File.ReadAllBytes(Str(a[0]))));
        }
        FN format = (s, b, a) => Format.Run(ToStr(a[0]), a[1..]);
        DA(K, "format", 1, -1, format);
        DA(K, "sprintf", 1, -1, format);
        // Integer(x, base = 0, exception: true), Float(x, exception: true)
        static Value Quietly(RHash opt, Func<Value> f)
        {
            if (opt == null || !opt.Try(RSymbol.Get("exception"), out var x) || Truthy(x))
                return f();
            try
            {
                return f();
            }
            catch (RubyError e) when (e.Exc.Class.Is(CStandardError))
            {
                return Nil;
            }
        }
        DA(K, "Integer", 1, 3, (s, b, a) =>
        {
            var opt = Options(ref a);
            return Quietly(opt, () =>
            {
                if (a.Length < 2 || a[1].IsNil)
                    return KernelInteger(a[0]);
                var t = TryStr(a[0])
                    ?? throw Err(CArgumentError, "base specified for non string value");
                long radix = ToLong(a[1]);
                if (radix == 1 || Math.Abs(radix) > 36)
                    throw Err(CArgumentError, $"invalid radix {radix}");
                return ParseInteger(t, (int)radix, true)
                    ?? throw Err(CArgumentError, $"invalid value for Integer(): {InspectStr(t)}");
            });
        });
        DA(K, "Float", 1, 2, (s, b, a) =>
        {
            var opt = Options(ref a);
            return Quietly(opt, () => KernelFloat(a[0]));
        });
        D1(K, "String", (s, a) => V(ToS(a)));
        D1(K, "Array", (s, a) => ToA(a));
        D0(K, "gc", s => Nil);
        DN(K, "sleep", (s, b, a) =>
        {
            Thread.Sleep((int)(DD(a[0]) * 1000));
            return 0L;
        });
        var pr = Cl("Process", null, true);
        pr.K["CLOCK_MONOTONIC"] = 1L;
        DN(Sing(pr), "clock_gettime", (s, b, a) =>
            System.Diagnostics.Stopwatch.GetTimestamp()
            / (double)System.Diagnostics.Stopwatch.Frequency
        );
        var gc = Cl("GC", null, true);
        D0(Sing(gc), "start", s =>
        {
            GC.Collect();
            return Nil;
        });
        DN(Sing(gc), "count", (s, b, a) => (long)GC.CollectionCount(0));
        // Module/Class
        var M = CModule;
        Def(CClass, "new", new New());
        D0(CClass, "allocate", s => Alloc((RClass)s.O));
        D0(CClass, "superclass", s =>
        {
            var c = ((RClass)s.O).Super;
            return c == null ? Nil : c.Real();
        });
        DN(Sing(CClass), "new", (s, b, a) =>
        {
            var c = NewClass(null, a.Length > 0 ? (RClass)a[0].O : CObject, false);
            Inherited(c);
            if (b != null)
                ClsEval(c, b);
            return c;
        });
        DN(Sing(CModule), "new", (s, b, a) =>
        {
            var c = new RClass(null, null, true);
            if (b != null)
                ClsEval(c, b);
            return c;
        });
        D0(M, "name", s => ((RClass)s.O).Name is { } n ? V(n) : Nil);
        F0 cs = s => V(((RClass)s.O).Name ?? "#<Class:0x0001>");
        D0(M, "to_s", cs);
        D0(M, "inspect", cs);
        D1(M, "===", (s, a) => ClassOf(a).Is((RClass)s.O));
        D1(M, "==", (s, a) => s.O == a.O);
        D1(M, "<", (s, a) =>
            s.O != a.O && ((RClass)s.O).Is((RClass)a.O) ? true
            : s.O != a.O && ((RClass)a.O).Is((RClass)s.O) || s.O == a.O ? false
            : Nil
        );
        D1(M, "<=", (s, a) =>
            ((RClass)s.O).Is((RClass)a.O) ? true
            : ((RClass)a.O).Is((RClass)s.O) ? false
            : Nil
        );
        D0(M, "ancestors", s => new RArray(
            ((RClass)s.O).Ancestors().Select(c => (Value)c).ToArray()
        ));
        DN(M, "include", (s, b, a) =>
        {
            if (a.Any(m => m.O is Refinement))
                throw Err(CTypeError, "Cannot include refinement");
            foreach (var m in Enumerable.Reverse(a)) // the first goes in front
            {
                var c = (RClass)s.O;
                if (!c.Is((RClass)m.O))
                {
                    Mix(c, c.Inc, (RClass)m.O);
                    Invalidate(null);
                    Interlocked.Increment(ref ConstEpoch);
                }
                if (ClassOf(m).Find("included") is { } h)
                    h.Call1(m, null, s);
            }
            return s;
        });
        DN(M, "prepend", (s, b, a) =>
        {
            if (a.Any(m => m.O is Refinement))
                throw Err(CTypeError, "Cannot prepend refinement");
            foreach (var m in Enumerable.Reverse(a)) // the first goes in front
            {
                Mix((RClass)s.O, ((RClass)s.O).Pre, (RClass)m.O);
                if (s.O == CInteger || s.O == CFloat || s.O == CArray)
                    RedefineOperators();
                Invalidate(null);
                if (ClassOf(m).Find("prepended") is { } h)
                    h.Call1(m, null, s);
            }
            return s;
        });
        D1(M, "include?", (s, a) => s.O != a.O && ((RClass)s.O).Is((RClass)a.O));
        FN ar = (s, b, a) =>
        {
            foreach (var n in a)
                Def((RClass)s.O, Str(n), new AttrR(Str(n)));
            return new RArray(a);
        };
        FN aw = (s, b, a) =>
        {
            foreach (var n in a)
                Def((RClass)s.O, Str(n) + "=", new AttrW(Str(n)));
            return new RArray(a);
        };
        DN(M, "attr_reader", ar);
        DN(M, "attr_writer", aw);
        DN(M, "attr_accessor", (s, b, a) =>
        {
            ar(s, b, a);
            return aw(s, b, a);
        });
        DN(M, "define_method", (s, b, a) =>
        {
            Def((RClass)s.O, Str(a[0]), new ProcMethod(b ?? ToProc(a[1])));
            return a[0];
        });
        foreach (
            var (n, v) in new[]
            {
                ("private", Vis.Private),
                ("public", Vis.Public),
                ("protected", Vis.Protected),
            }
        )
            DN(M, n, (s, b, a) =>
            {
                var c = (RClass)s.O;
                foreach (var x in a)
                foreach (var y in ToA(x).Sp)
                {
                    SetVisibility(c, Str(y), v);
                    Invalidate(Str(y));
                }
                return a.Length == 1 ? a[0] : new RArray(a);
            });
        DN(Sing(CModule), "nesting", (s, b, a) => new RArray());
        DN(M, "module_exec", (s, b, a) => InClass((RClass)s.O, b, a));
        DN(M, "public_constant", (s, b, a) => Nil);
        DN(M, "deprecate_constant", (s, b, a) => s);
        DN(M, "ruby2_keywords", (s, b, a) =>
        {
            var c = (RClass)s.O;
            foreach (var x in a)
            {
                var m = FindForChange(c, Str(x));
                if (m is KeepKw || m.Owner != c)
                    continue;
                var k = new KeepKw(m);
                k.SameAs(m);
                var v = m.V;
                Def(c, Str(x), k);
                k.V = v;
            }
            return Nil;
        });
        DefineRefinements();
        DN(CObject, "private", (s, b, a) => Nil);
        CObject.M["private"].Owner = CObject;
        CObject.M.Remove("private");
        DN(M, "private_class_method", (s, b, a) => SetClassVisibility(s, a, Vis.Private));
        DN(M, "public_class_method", (s, b, a) => SetClassVisibility(s, a, Vis.Public));
        DN(M, "private_constant", (s, b, a) => Nil);
        DN(M, "module_function", (s, b, a) =>
        {
            foreach (var x in a)
                Def(Sing(s), Str(x), ((RClass)s.O).Find(Str(x)).Clone());
            return Nil;
        });
        DN(Sing(Main), "include", (s, b, a) => Send(CObject, "include", a));
        DN(Sing(Main), "public", (s, b, a) => Send(CObject, "public", a));
        DN(Sing(Main), "private", (s, b, a) => Send(CObject, "private", a));
        DN(Sing(Main), "define_method", (s, b, a) =>
        {
            Def(CObject, Str(a[0]), new ProcMethod(b ?? ToProc(a[1])));
            return a[0];
        });
        DA(M, "alias_method", 2, 2, (s, b, a) =>
        {
            var c = (RClass)s.O;
            string to = Str(a[0]),
                from = Str(a[1]);
            var m = FindForChange(c, from).Clone();
            var (owner, copied, name) = (m.Owner, m.CopiedFrom, m.Name);
            Def(c, to, m);
            m.Owner = owner;
            m.CopiedFrom = copied;
            m.Name = name;
            return RSymbol.Get(to);
        });
        foreach (var n in new[] { "fork", "system", "spawn", "exec" })
            DN(K, n, (s, b, a) =>
                throw Err(CNotImpl, $"{n}() function is unimplemented on this machine")
            );
        DN(M, "remove_method", (s, b, a) =>
        {
            foreach (var x in a)
            {
                ((RClass)s.O).M.Remove(Str(x));
                Invalidate(Str(x));
            }
            return s;
        });
        DN(M, "undef_method", (s, b, a) =>
        {
            foreach (var x in a)
                Def((RClass)s.O, Str(x), new Undef());
            return s;
        });
        DN(M, "instance_methods", (s, b, a) =>
            new RArray(
                ((RClass)s.O)
                    .M.Where(k => k.Value.V != Vis.Private)
                    .Select(k => (Value)RSymbol.Get(k.Key))
                    .ToArray()
            )
        );
        F1 md = (s, a) => ((RClass)s.O).Find(Str(a)) is { } m && m.V != Vis.Private;
        D1(M, "method_defined?", md);
        Def(M, "instance_method", new Scoped(1, 1, (active, s, b, a) =>
        {
            var c = (RClass)s.O;
            return new CodeProc { C = active != null ? active.Find(c, Str(a[0])) : c.Find(Str(a[0])) };
        }));
        DN(M, "const_get", (s, b, a) => ConstIn(s, Str(a[0])));
        DN(M, "const_set", (s, b, a) =>
        {
            ConstSetIn(s, Str(a[0]), a[1]);
            return a[1];
        });
        DN(M, "const_defined?", (s, b, a) => TryConst((RClass)s.O, Str(a[0]), out _));
        D0(M, "constants", s => new RArray(
            ((RClass)s.O)
                .K.Keys.Where(k => k[0] != '@')
                .Select(k => (Value)RSymbol.Get(k))
                .ToArray()
        ));
        D0(M, "hash", s => (long)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.O));
        foreach (var n in new[] { "class_eval", "module_eval" })
            Def(M, n, new Scoped(0, 3, (active, s, b, a) =>
                b == null ? EvalIn(s, (RClass)s.O, a, active) : ClsEval((RClass)s.O, b)
            ));
        DN(M, "class_exec", (s, b, a) => b.Scoped ? InClass((RClass)s.O, b, a) : b.CallN(s, null, a));
        // Exception
        var X = CException;
        DN(X, "initialize", (s, b, a) =>
        {
            IvPut((RObject)s.O, "@__msg", a.Length > 0 ? a[0] : Nil);
            return Nil;
        });
        D0(X, "message", s => V(ToS(Send(s, "to_s"))));
        D0(X, "to_s", s => V(ExcMsg((RObject)s.O)));
        DN(Sing(X), "exception", (s, b, a) => Send(s, "new", a));
        D0(X, "inspect", s =>
        {
            var m = ToS(Send(s, "to_s"));
            var n = ClassOf(s).Real().Name;
            return V(m == "" ? n : $"#<{n}: {m}>");
        });
        D0(X, "cause", s => Nil);
        // Numeric
        foreach (var o in new[] { "+", "-", "*", "/", "%", "**", "<", ">", "<=", ">=" })
        {
            var op = o;
            foreach (var c in new[] { CInteger, CFloat })
                D1(c, op, (s, a) => Num(op, s, a));
        }
        foreach (var c in new[] { CInteger, CFloat })
        {
            D1(c, "==", (s, a) => IsN(a) ? Eq(s, a) : a.O is RObject && Truthy(Send(a, "==", s)));
            D1(c, "===", (s, a) => Eq(s, a));
            D1(c, "<=>", (s, a) => Cmp(s, a));
            D1(c, "modulo", (s, a) => Num("%", s, a));
            D0(c, "-@", s => s.IsFlo ? -s.D : Num("-", 0L, s));
            D0(c, "+@", s => s);
            D0(c, "to_f", s => DD(s));
            D0(c, "abs", s => s.IsFlo ? Math.Abs(s.D) : Big(BigInteger.Abs(BI(s))));
            D0(c, "zero?", s => DD(s) == 0);
            D0(c, "positive?", s => DD(s) > 0);
            D0(c, "negative?", s => DD(s) < 0);
            D1(c, "fdiv", (s, a) => DD(s) / DD(a));
            D1(c, "divmod", (s, a) =>
                IsI(s) && IsI(a)
                    ? new RArray([Num("/", s, a), Num("%", s, a)])
                    : new RArray([Big(new BigInteger(Math.Floor(DD(s) / DD(a)))), Num("%", s, a)])
            );
            D1(c, "div", (s, a) =>
                IsI(s) && IsI(a) ? Num("/", s, a) : Big(new BigInteger(Math.Floor(DD(s) / DD(a))))
            );
            D1(c, "coerce", (s, a) =>
                IsI(s) && IsI(a) ? new RArray([a, s]) : new RArray([DD(a), DD(s)])
            );
            D0(c, "integer?", s => IsI(s));
            D0(c, "finite?", s => double.IsFinite(DD(s)));
            D0(c, "inspect", s => AsciiStr(ToS(s)));
        }
        var N = CInteger;
        DN(N, "to_s", (s, b, a) =>
        {
            if (a.Length == 0 || a[0].N == 10)
                return AsciiStr(BI(s).ToString());
            var x = BigInteger.Abs(BI(s));
            if (x.IsZero)
                return V("0");
            var sb = "";
            while (x > 0)
            {
                sb = "0123456789abcdefghijklmnopqrstuvwxyz"[(int)(x % a[0].N)] + sb;
                x /= a[0].N;
            }
            return V((BI(s).Sign < 0 ? "-" : "") + sb);
        });
        foreach (var n in new[] { "to_i", "to_int", "floor", "ceil", "ord" })
            D0(N, n, s => s);
        DN(N, "round", (s, b, a) =>
        {
            if (a.Length == 0 || a[0].N >= 0)
                return s;
            var m = BigInteger.Pow(10, (int)-a[0].N);
            var x = BI(s);
            return Big(FDiv(x + m / 2, m) * m);
        });
        DA(N, "chr", 0, 1, (s, b, a) =>
        {
            var v = BI(s);
            if (v.Sign < 0 || v > uint.MaxValue)
                throw Err(
                    CRangeError,
                    v.Sign < 0 || s.O == null
                        ? $"{v} out of char range"
                        : "bignum out of char range"
                );
            var e =
                a.Length > 0 ? ToEnc(a[0])
                : v < 128 ? REnc.Ascii
                : v < 256 ? REnc.Binary
                : Send(CEncoding, "default_internal").O as REnc;
            return e == null
                ? throw Err(CRangeError, $"{v} out of char range")
                : CharFor((long)v, e);
        });
        D0(N, "even?", s => BI(s).IsEven);
        D0(N, "odd?", s => !BI(s).IsEven);
        D0(N, "succ", s => Num("+", s, 1L));
        D0(N, "next", s => Num("+", s, 1L));
        D0(N, "pred", s => Num("-", s, 1L));
        D0(N, "~", s => Big(-BI(s) - 1));
        D1(N, "&", (s, a) => Big(BI(s) & BI(a)));
        D1(N, "|", (s, a) => Big(BI(s) | BI(a)));
        D1(N, "^", (s, a) => Big(BI(s) ^ BI(a)));
        D1(N, "<<", (s, a) => Shift(s, Int(a)));
        D1(N, ">>", (s, a) => Shift(s, -Int(a)));
        D1(N, "[]", (s, a) => Big((BI(s) >> (int)a.N) & 1));
        D1(N, "gcd", (s, a) => Big(BigInteger.GreatestCommonDivisor(BI(s), BI(a))));
        D1(N, "lcm", (s, a) =>
            Big(BigInteger.Abs(BI(s) * BI(a)) / BigInteger.GreatestCommonDivisor(BI(s), BI(a)))
        );
        D0(N, "bit_length", s => (long)BI(s).GetBitLength());
        D0(N, "digits", s => new RArray(
            BI(s).ToString().Reverse().Select(c => (Value)(long)(c - '0')).ToArray()
        ));
        D0(N, "size", s => 8L);
        DN(N, "pow", (s, b, a) =>
            a.Length == 1 ? Num("**", s, a[0]) : Big(BigInteger.ModPow(BI(s), BI(a[0]), BI(a[1])))
        );
        DN(Sing(N), "sqrt", (s, b, a) =>
        {
            var x = BI(a[0]);
            var r = (BigInteger)Math.Sqrt((double)x);
            while (r * r > x)
                r--;
            while ((r + 1) * (r + 1) <= x)
                r++;
            return Big(r);
        });
        var F = CFloat;
        D0(F, "to_s", s => AsciiStr(FloS(s.D)));
        F0 toi = s =>
            double.IsFinite(s.D) ? Big(new BigInteger(s.D)) : throw Err(CFloatDomain, FloS(s.D));
        D0(F, "to_i", toi);
        D0(F, "to_int", toi);
        D0(F, "truncate", toi);
        D0(F, "nan?", s => double.IsNaN(s.D));
        D0(F, "infinite?", s => double.IsInfinity(s.D) ? (s.D > 0 ? 1L : -1L) : Nil);
        FN rnd(Func<double, double> f) =>
            (s, b, a) =>
            {
                if (a.Length == 0 || a[0].O != null || a[0].N == 0)
                    return toi(f(s.D));
                double m = Math.Pow(10, a[0].N);
                return a[0].N > 0 ? f(s.D * m) / m : Big(new BigInteger(f(s.D * m) / m));
            };
        DN(F, "floor", rnd(Math.Floor));
        DN(F, "ceil", rnd(Math.Ceiling));
        DN(F, "round", (s, b, a) =>
        {
            if (a.Length > 0 && a[0].O == null && a[0].N > 0)
            {
                if (a[0].N > 14 || !double.IsFinite(s.D))
                    return s;
                double m = Math.Pow(10, a[0].N),
                    x = Math.Round(s.D * m, MidpointRounding.AwayFromZero);
                if (Math.Abs((x - 0.5 * Math.Sign(s.D)) / m) > Math.Abs(s.D) && false)
                    x -= 1;
                return x / m;
            }
            if (a.Length > 0 && a[0].O == null && a[0].N < 0)
                return Send(toi(Math.Round(s.D, MidpointRounding.AwayFromZero)), "round", a[0]);
            return toi(Math.Round(s.D, MidpointRounding.AwayFromZero));
        });
        foreach (
            var (n, f) in new (string, Func<double, double>)[]
            {
                ("sin", Math.Sin),
                ("cos", Math.Cos),
                ("tan", Math.Tan),
                ("exp", Math.Exp),
                ("log2", Math.Log2),
                ("log10", Math.Log10),
                ("atan", Math.Atan),
                ("cbrt", Math.Cbrt),
            }
        )
            D1(Sing(CMath), n, (s, a) => f(DD(a)));
        D1(Sing(CMath), "sqrt", (s, a) =>
            DD(a) < 0
                ? throw Err(CArgumentError, "Numerical argument is out of domain - \"sqrt\"")
                : Math.Sqrt(DD(a))
        );
        DN(Sing(CMath), "log", (s, b, a) =>
            a.Length > 1 ? Math.Log(DD(a[0])) / Math.Log(DD(a[1])) : Math.Log(DD(a[0]))
        );
        DN(Sing(CMath), "pow", (s, b, a) => Math.Pow(DD(a[0]), DD(a[1])));
        DN(Sing(CMath), "atan2", (s, b, a) => Math.Atan2(DD(a[0]), DD(a[1])));
        DN(Sing(CMath), "hypot", (s, b, a) => Math.Sqrt(DD(a[0]) * DD(a[0]) + DD(a[1]) * DD(a[1])));
        DA(Sing(CMath), "ldexp", 2, 2, (s, b, a) => Math.ScaleB(DD(a[0]), (int)Math.Clamp(ToLong(a[1]), -5000, 5000)));
        D1(Sing(CMath), "frexp", (s, a) =>
        {
            double x = DD(a);
            if (x == 0 || !double.IsFinite(x))
                return new RArray([x, 0L]);
            int e = Math.ILogB(x) + 1;
            return new RArray([Math.ScaleB(x, -e), (long)e]);
        });
        var nilStr = AsciiStr("");
        nilStr.Frozen = true;
        D0(CNil, "to_s", s => nilStr);
        D0(CNil, "to_a", s => new RArray());
        D0(CNil, "to_i", s => 0L);
        D0(CNil, "to_f", s => 0.0);
        D0(CNil, "to_h", s => new RHash());
        D0(CNil, "inspect", s => V("nil"));
        D1(CNil, "&", (s, a) => false);
        D1(CNil, "|", (s, a) => Truthy(a));
        foreach (var c in new[] { CTrue, CFalse })
        {
            bool t = c == CTrue;
            D0(c, "to_s", s => new RString(t ? "true" : "false")
            {
                Enc = REnc.Ascii,
                Frozen = true,
            });
            D0(c, "inspect", s => V(t ? "true" : "false"));
            D1(c, "&", (s, a) => t && Truthy(a));
            D1(c, "|", (s, a) => t || Truthy(a));
            D1(c, "^", (s, a) => t ^ Truthy(a));
        }
        DN(CKernel, "respond_to_missing?", (s, b, a) => false);
        D1(CKernel, "initialize_copy", (s, a) =>
            ClassOf(s).Real() == ClassOf(a).Real()
                ? s
                : throw Err(CTypeError, "initialize_copy should take same class object")
        );
        D1(M, "const_missing", (s, a) => throw NoConst((RClass)s.O, Str(a)));
        foreach (var n in new[] { "included", "extended", "prepended", "method_added" })
            DN(M, n, (s, b, a) => Nil);
        DN(CClass, "inherited", (s, b, a) => Nil);
        if (!CObject.K.ContainsKey("IO"))
            Cl("IO", CObject);
        InitStandardStreams();
        var Th = Cl("Thread", CObject);
        DN(Sing(Th), "new", (s, b, a) =>
        {
            var t = new ThreadObj(Th);
            t.T = new Thread(
                () =>
                {
                    SetStack(16 << 20);
                    try
                    {
                        t.V = b.CallN(b.Self, null, a);
                    }
                    catch (Exception e)
                    {
                        t.E = e;
                    }
                    if (t.E is { } error)
                        EndFromThread(error);
                },
                16 << 20
            )
            {
                IsBackground = true,
            };
            t.T.Start();
            return t;
        });
        F0 join = s =>
        {
            var t = (ThreadObj)s.O;
            t.T.Join();
            if (t.E is { } e)
            {
                t.E = null;
                Rethrow(e);
            }
            return s;
        };
        D0(Th, "join", join);
        D0(Th, "value", s =>
        {
            join(s);
            return ((ThreadObj)s.O).V;
        });
        D0(Th, "alive?", s => ((ThreadObj)s.O).T.IsAlive);
        var Mx = Cl("Mutex", CObject);
        DN(Mx, "lock", (s, b, a) =>
        {
            Monitor.Enter(s.O);
            return s;
        });
        DN(Mx, "unlock", (s, b, a) =>
        {
            Monitor.Exit(s.O);
            return s;
        });
        DN(Mx, "synchronize", (s, b, a) =>
        {
            lock (s.O)
                return Un(b.Call0(b.Self, null));
        });
        {
            RArray names(RClass c, bool inh, Func<Vis, bool> f)
            {
                var o = new RArray();
                var seen = new HashSet<string>();
                foreach (var k in inh ? c.Ancestors() : [c])
                foreach (var (n, m) in k.M)
                    if (seen.Add(n) && m is not Undef && f(m.V))
                        o.Push(RSymbol.Get(n));
                return o;
            }
            foreach (
                var (n, f) in new (string, Func<Vis, bool>)[]
                {
                    ("instance_methods", v => v != Vis.Private),
                    ("public_instance_methods", v => v == Vis.Public),
                    ("private_instance_methods", v => v == Vis.Private),
                    ("protected_instance_methods", v => v == Vis.Protected),
                }
            )
                DN(M, n, (s, b, a) => names((RClass)s.O, a.Length == 0 || Truthy(a[0]), f));
            foreach (
                var (n, f) in new (string, Func<Vis, bool>)[]
                {
                    ("private_methods", v => v == Vis.Private),
                    ("public_methods", v => v == Vis.Public),
                    ("protected_methods", v => v == Vis.Protected),
                    ("methods", v => v != Vis.Private),
                }
            )
                DN(CKernel, n, (s, b, a) => names(ClassOf(s), true, f));
            foreach (
                var (n, f) in new (string, Func<Vis, bool>)[]
                {
                    ("method_defined?", v => v != Vis.Private),
                    ("public_method_defined?", v => v == Vis.Public),
                    ("private_method_defined?", v => v == Vis.Private),
                    ("protected_method_defined?", v => v == Vis.Protected),
                }
            )
                DN(M, n, (s, b, a) =>
                {
                    var c = (RClass)s.O;
                    var m =
                        a.Length > 1 && !Truthy(a[1])
                            ? c.M.GetValueOrDefault(Str(a[0]))
                            : c.Find(Str(a[0]));
                    return m != null && m is not Undef && f(m.V);
                });
            DN(M, "autoload", (s, b, a) => Nil);
            DN(M, "autoload?", (s, b, a) => Nil);
            DN(CKernel, "autoload", (s, b, a) => Nil);
            DN(M, "class_variables", (s, b, a) =>
                new RArray(
                    ((RClass)s.O)
                        .Ancestors()
                        .SelectMany(c => c.K.Keys)
                        .Where(k => k.StartsWith("@@"))
                        .Distinct()
                        .Select(k => (Value)RSymbol.Get(k))
                        .ToArray()
                )
            );
            D1(M, "class_variable_get", (s, a) =>
            {
                foreach (var c in ((RClass)s.O).Ancestors())
                    if (c.K.TryGetValue(Str(a), out var v))
                        return v;
                throw Err(CNameError, $"uninitialized class variable {Str(a)} in {Inspect(s)}");
            });
            DN(M, "class_variable_set", (s, b, a) => ((RClass)s.O).K[Str(a[0])] = a[1]);
            D1(M, "class_variable_defined?", (s, a) =>
                ((RClass)s.O).Ancestors().Any(c => c.K.ContainsKey(Str(a)))
            );
            D1(M, "remove_class_variable", (s, a) =>
            {
                ((RClass)s.O).K.Remove(Str(a), out var v);
                return v;
            });
            D1(M, "remove_const", (s, a) =>
            {
                if (!((RClass)s.O).K.Remove(Str(a), out var v))
                    throw Err(CNameError, $"constant {Inspect(s)}::{Str(a)} not defined");
                Interlocked.Increment(ref ConstEpoch);
                return v;
            });
            D1(M, ">", (s, a) =>
                s.O == a.O ? false
                : ((RClass)a.O).Is((RClass)s.O) ? true
                : ((RClass)s.O).Is((RClass)a.O) ? false
                : Nil
            );
            D1(M, ">=", (s, a) =>
                ((RClass)a.O).Is((RClass)s.O) ? true
                : ((RClass)s.O).Is((RClass)a.O) ? false
                : Nil
            );
            DN(M, "included_modules", (s, b, a) =>
                new RArray(
                    ((RClass)s.O)
                        .Ancestors()
                        .Where(c => c.IsMod && c != s.O)
                        .Select(c => (Value)c)
                        .ToArray()
                )
            );
            D0(M, "singleton_class?", s => ((RClass)s.O).IsSing);
            D1(CKernel, "remove_instance_variable", (s, a) =>
            {
                var v = IvAt(s, Str(a));
                if (!IvDef(s, Str(a)))
                    throw Err(CNameError, $"instance variable {Str(a)} not defined for {AnyS(s)}");
                var o = (RObject)s.O;
                var keep = o
                    .Shape.Names.Where(n => n != Str(a))
                    .Select(n => (n, IvAt(s, n)))
                    .ToList();
                o.Shape = Shape.Root;
                foreach (var (n, x) in keep)
                    IvPut(o, n, x);
                return v;
            });
            DN(CKernel, "warn", (s, b, a) =>
            {
                foreach (var x in a)
                    if (x.O is not RHash)
                        WriteWarning(ToS(x) + "\n");
                return Nil;
            });
            DN(CKernel, "instance_variable_names", (s, b, a) => new RArray());
            D1(CKernel, "!~", (s, a) => !Truthy(Send(s, "=~", a)));
            DN(CKernel, "singleton_method", (s, b, a) =>
                ClassOf(s).IsSing && ClassOf(s).M.TryGetValue(Str(a[0]), out var m)
                    ? new CodeProc
                    {
                        C = m,
                        Recv = s,
                        Lambda = true,
                    }
                    : throw Err(
                        CNameError,
                        $"undefined singleton method '{Str(a[0])}' for {Inspect(s)}"
                    )
            );
            D0(CBasic, "__id__", s => Send(s, "object_id"));
        }
        RxB();
        BootBacktrace();
        BootCommands();
        BootAtExit();
        BootInterop();
        BootRandom();
        Sym();
        StrB();
        RxS();
        ArrB();
        arrayBuiltins = CArray.M.ToArray();
        HashB();
        var P = CProc;
        foreach (var n in new[] { "call", "()", "yield", "===", "[]" })
            Def(P, n, new ProcCall());
        D0(P, "to_proc", s => s);
        D0(P, "lambda?", s => ((Proc)s.O).Lambda);
        D0(P, "arity", s =>
        {
            var q = (Proc)s.O;
            if (q is CodeProc { C: { } cc })
                return (long)cc.Arity;
            return !q.Lambda && q.Arity < 0 && q is not CodeProc ? (long)q.Arity : q.Arity;
        });
        DN(Sing(P), "new", (s, b, a) =>
            b ?? throw Err(CArgumentError, "tried to create Proc object without a block")
        );
        D1(P, "==", (s, a) => SameMethod(s, a));
        D1(P, "eql?", (s, a) => SameMethod(s, a));
        D0(P, "hash", s => (long)BuiltinHash(s));
        D0(P, "unbind", s => new CodeProc { C = ((CodeProc)s.O).C });
        D1(P, "bind", (s, a) =>
            new CodeProc
            {
                C = ((CodeProc)s.O).C,
                Recv = a,
                Lambda = true,
            }
        );
        D0(P, "owner", s => ((CodeProc)s.O).C.Owner);
        D0(P, "name", s => RSymbol.Get(((CodeProc)s.O).C.Name));
        D0(P, "receiver", s => ((CodeProc)s.O).Recv);
        DN(Sing(CFiber), "new", (s, b, a) =>
            new FiberObj
            {
                Body = b
                    ?? throw Err(CArgumentError, "tried to create Proc object without a block"),
            }
        );
        Def(Sing(CFiber), "yield", new FiberYield());
        DN(CFiber, "resume", (s, b, a) => ((FiberObj)s.O).Resume(a));
        D0(CFiber, "alive?", s => !((FiberObj)s.O).Done);
        D0(CRange, "first_", s => ((RRange)s.O).A);
        D0(CRange, "begin", s => ((RRange)s.O).A);
        D0(CRange, "end", s => ((RRange)s.O).B);
        D0(CRange, "exclude_end?", s => ((RRange)s.O).Ex);
        D1(CRange, "==", (s, a) => Eq(s, a));
        F0 rs = s =>
            V(ToS(((RRange)s.O).A) + (((RRange)s.O).Ex ? "..." : "..") + ToS(((RRange)s.O).B));
        D0(CRange, "to_s", rs);
        D0(CRange, "inspect", s => V(Inspect(s)));
        F1 cov = (s, a) =>
        {
            var r = (RRange)s.O;
            if (!r.A.IsNil)
            {
                var c = Cmp(r.A, a);
                if (c.O != null || c.N > 0)
                    return false;
            }
            if (r.B.IsNil)
                return true;
            var d = Cmp(a, r.B);
            return d.O == null && (r.Ex ? d.N < 0 : d.N <= 0);
        };
        foreach (var n in new[] { "===", "include?", "cover?", "member?" })
            D1(CRange, n, cov);
        DN(Sing(CRange), "new", (s, b, a) => new RRange(a[0], a[1], a.Length > 2 && Truthy(a[2])));
    }

    static Value ClsEval(RClass c, Proc b)
    {
        return b.Scoped ? InClass(c, b, [c]) : Un(b.Call1(c, null, c));
    }

    internal static Value InClass(RClass c, Proc b, Value[] a)
    {
        return Un(AsBody(b, c).CallN(c, null, a));
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, int), Rx> rxc =
        new();

    public static RRegexp MkRx(string s, int f)
    {
        try
        {
            return new RRegexp(rxc.GetOrAdd((s, f & 7), k => new Rx(k.Item1, k.Item2)));
        }
        catch (RxError e)
        {
            throw Err(CRegexpError, $"{e.Message}: /{s}/");
        }
        catch (Exception e)
            when (e is IndexOutOfRangeException or ArgumentException or FormatException)
        {
            throw Err(CRegexpError, "invalid regexp: /" + s + "/");
        }
    }

    public static Value RxLit(string s, int f) => MkRx(s, f);

    [CompiledCode(1)]
    public static Value RxDyn(Value[] parts, int f)
    {
        var b = new StringBuilder();
        foreach (var p in parts)
            b.Append(ToS(p));
        return MkRx(b.ToString(), f);
    }

    static void NeedValid(RString s)
    {
        if (!s.Valid && s.Enc != REnc.Binary)
            throw Err(CArgumentError, $"invalid byte sequence in {s.Enc.Name}");
    }

    public static RMatch RxMatch(RRegexp r, RString s, int from, bool set = true)
    {
        NeedValid(s);
        var g = from < 0 || from > s.L ? null : r.X.Match(s.B, s.L, from, s.Ascii);
        var m = g == null ? null : new RMatch(r, s, g);
        if (set)
            lastM = m;
        return m;
    }

    [CompiledCode(1)]
    public static Value NthRef(int n) => lastM is RMatch m ? m.Grp(n) : Nil;

    [CompiledCode(1)]
    public static Value BackRef(string n) =>
        lastM is RMatch m
            ? n switch
            {
                "$&" => m.Grp(0),
                "$`" => m.Part(0, m.G[0]),
                "$'" => m.Part(m.G[1], m.L),
                _ => LastG(m),
            }
            : Nil;

    static Value LastG(RMatch m)
    {
        for (int i = m.R.X.NG; i > 0; i--)
            if (m.G[2 * i + 1] >= 0)
                return m.Grp(i);
        return Nil;
    }

    [CompiledCode(1)]
    public static Value NamedRef(string n) => lastM is RMatch m ? MName(m, n) : Nil;

    static Value MName(RMatch m, string n)
    {
        if (!m.R.X.Names.TryGetValue(n, out var l))
            throw Err(CIndexError, "undefined group name reference: " + n);
        for (int i = l.Count - 1; i >= 0; i--)
            if (m.G[2 * l[i] + 1] >= 0)
                return m.Grp(l[i]);
        return Nil;
    }

    static RRegexp ToRx(Value v) =>
        v.O as RRegexp
        ?? (
            v.O is RString s
                ? MkRx(EscRx(s.ToString()), 0)
                : throw Err(CTypeError, $"wrong argument type {Kind(v)} (expected Regexp)")
        );

    static string EscRx(string s)
    {
        var b = new StringBuilder();
        foreach (char c in s)
            b.Append(
                c switch
                {
                    '\n' => "\\n",
                    '\t' => "\\t",
                    '\r' => "\\r",
                    '\f' => "\\f",
                    '\v' => "\\v",
                    ' ' => "\\ ",
                    _ => ".*?+^$|\\()[]{}-#".Contains(c) ? "\\" + c : c.ToString(),
                }
            );
        return b.ToString();
    }

    static string RxOpt(int f) =>
        ((f & 4) != 0 ? "m" : "") + ((f & 1) != 0 ? "i" : "") + ((f & 2) != 0 ? "x" : "");

    static string RxToS(Rx x)
    {
        var on = RxOpt(x.Fl);
        var off = string.Concat("mix".Where(c => !on.Contains(c)));
        return $"(?{on}{(off == "" ? "" : "-" + off)}:{x.Src})";
    }

    static int GIdx(RMatch m, Value v)
    {
        if (v.O == null)
        {
            int i = (int)v.N;
            return i < 0 ? i + m.R.X.NG + 1 : i;
        }
        var n = Str(v);
        if (!m.R.X.Names.TryGetValue(n, out var l))
            throw Err(CIndexError, "undefined group name reference: " + n);
        return l[^1];
    }

    static RString Subj(Value v) => v.O is RSymbol y ? new RString(y.Name) : RS(v);

    public static byte[] SubTpl(RMatch m, RString t)
    {
        var o = new MemoryStream();
        var s = t.Sp;
        void put(Value v)
        {
            if (v.O is RString q)
                o.Write(q.Sp);
        }
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length)
            {
                o.WriteByte(s[i]);
                continue;
            }
            byte c = s[++i];
            if (c is >= (byte)'0' and <= (byte)'9')
                put(m.Grp(c - '0'));
            else if (c == '&')
                put(m.Grp(0));
            else if (c == '`')
                o.Write(m.B, 0, m.G[0]);
            else if (c == '\'')
                o.Write(m.B, m.G[1], m.L - m.G[1]);
            else if (c == '+')
                put(LastG(m));
            else if (c == '\\')
                o.WriteByte(c);
            else if (c == 'k' && i + 1 < s.Length && s[i + 1] == '<')
            {
                int e = s[i..].IndexOf((byte)'>');
                var n = Encoding.UTF8.GetString(s[(i + 2)..(i + e)]);
                put(int.TryParse(n, out int k) ? m.Grp(k) : MName(m, n));
                i += e;
            }
            else
            {
                o.WriteByte((byte)'\\');
                o.WriteByte(c);
            }
        }
        return o.ToArray();
    }

    static void RxB()
    {
        CRegexp = Cl("Regexp", CObject);
        CMatch = Cl("MatchData", CObject);
        CRegexpError = Cl("RegexpError", CStandardError);
        CRegexp.K["IGNORECASE"] = 1L;
        CRegexp.K["EXTENDED"] = 2L;
        CRegexp.K["MULTILINE"] = 4L;
        var X = CRegexp;
        Rx R(Value v) => ((RRegexp)v.O).X;
        FN nw = (s, b, a) =>
        {
            if (a[0].O is RRegexp q)
                return q;
            int f = 0;
            if (a.Length > 1)
                f =
                    a[1].O == null ? (int)a[1].N
                    : a[1].O is RString o
                        ? (ToS(o).Contains('i') ? 1 : 0)
                            | (ToS(o).Contains('x') ? 2 : 0)
                            | (ToS(o).Contains('m') ? 4 : 0)
                    : Truthy(a[1]) ? 1
                    : 0;
            return MkRx(Str(a[0]), f);
        };
        DN(Sing(X), "new", nw);
        DN(Sing(X), "compile", nw);
        FN esc = (s, b, a) => V(EscRx(Str(a[0])));
        DN(Sing(X), "escape", esc);
        DN(Sing(X), "quote", esc);
        DN(Sing(X), "union", (s, b, a) =>
        {
            if (a.Length == 1 && TryAry(a[0]) is { } z)
                a = z.Sp.ToArray();
            return a.Length == 0 ? MkRx("(?!)", 0)
                : a.Length == 1 && a[0].O is RRegexp ? a[0]
                : MkRx(
                    string.Join("|", a.Select(v => v.O is RRegexp q ? RxToS(q.X) : EscRx(Str(v)))),
                    0
                );
        });
        DN(Sing(X), "last_match", (s, b, a) =>
            a.Length == 0 ? LastMatch
            : LastMatch.IsNil ? Nil
            : ((RMatch)lastM).Grp(GIdx((RMatch)lastM, a[0]))
        );
        D1(X, "=~", (s, a) =>
        {
            if (a.IsNil)
            {
                lastM = null;
                return Nil;
            }
            var m = RxMatch((RRegexp)s.O, Subj(a), 0);
            return m == null ? Nil : (long)m.CO(m.G[0]);
        });
        DA(X, "__match_at", 2, 2, (s, b, a) =>
        {
            var q = Subj(a[0]);
            NeedValid(q);
            var x = ((RRegexp)s.O).X;
            var g = new int[x.NR];
            return x.MatchAt(q.B, q.L, (int)a[1].N, g) ? new RMatch((RRegexp)s.O, q, g) : Nil;
        });
        DN(X, "__match", (s, b, a) =>
        {
            if (a[0].IsNil)
            {
                lastM = null;
                return Nil;
            }
            var q = Subj(a[0]);
            long p = a.Length > 1 ? ToLong(a[1]) : 0;
            int n = q.Chars();
            if (p < 0)
                p += n;
            var m = p < 0 || p > n ? null : RxMatch((RRegexp)s.O, q, q.ByteOff((int)p));
            if (m == null)
            {
                lastM = null;
                return Nil;
            }
            return m;
        });
        DN(X, "match?", (s, b, a) =>
        {
            if (a[0].IsNil)
                return false;
            var q = Subj(a[0]);
            return RxMatch((RRegexp)s.O, q, a.Length > 1 ? q.ByteOff((int)a[1].N) : 0, false)
                != null;
        });
        D1(X, "===", (s, a) => CaseEq(s, a));
        D0(X, "source", s => V(R(s).Src));
        D0(X, "options", s => (long)R(s).Fl);
        D0(X, "casefold?", s => (R(s).Fl & 1) != 0);
        D0(X, "to_s", s => V(RxToS(R(s))));
        D0(X, "inspect", s =>
            V(
                "/"
                    + System.Text.RegularExpressions.Regex.Replace(R(s).Src, @"\\.|/", m =>
                        m.Value == "/" ? "\\/" : m.Value
                    )
                    + "/"
                    + RxOpt(R(s).Fl)
            )
        );
        F1 eq = (s, a) => a.O is RRegexp q && q.X.Src == R(s).Src && q.X.Fl == R(s).Fl;
        D1(X, "==", eq);
        D1(X, "eql?", eq);
        D0(X, "hash", s => (long)R(s).Src.GetHashCode());
        D0(X, "names", s => new RArray(R(s).Names.Keys.Select(V).ToArray()));
        D0(X, "named_captures", s =>
        {
            var h = new RHash();
            foreach (var (k, l) in R(s).Names)
                h.Set(V(k), new RArray(l.Select(i => (Value)(long)i).ToArray()));
            return h;
        });
        D0(X, "__net?", s => R(s).NetOK);
        var M = CMatch;
        RMatch T(Value v) => (RMatch)v.O;
        RArray all(RMatch m) => new(Enumerable.Range(0, m.R.X.NG + 1).Select(m.Grp).ToArray());
        DN(M, "[]", (s, b, a) =>
            a.Length == 1 && a[0].O is not RRange
                ? T(s).Grp(GIdx(T(s), a[0]))
                : Send(all(T(s)), "[]", a)
        );
        D0(M, "to_a", s => all(T(s)));
        D0(M, "captures", s => new RArray(all(T(s)).A[1..]));
        D0(M, "to_s", s => T(s).Grp(0));
        D0(M, "pre_match", s => T(s).Part(0, T(s).G[0]));
        D0(M, "post_match", s => T(s).Part(T(s).G[1], T(s).L));
        D0(M, "string", s => Frozen(T(s).Part(0, T(s).L)));
        D0(M, "regexp", s => T(s).R);
        foreach (var n in new[] { "size", "length" })
            D0(M, n, s => (long)T(s).R.X.NG + 1);
        D0(M, "names", s => new RArray(T(s).R.X.Names.Keys.Select(V).ToArray()));
        DN(M, "named_captures", (s, b, a) =>
        {
            var h = new RHash();
            bool sy = a.Length > 0 && a[0].O is RHash;
            foreach (var k in T(s).R.X.Names.Keys)
                h.Set(sy ? RSymbol.Get(k) : V(k), MName(T(s), k));
            return h;
        });
        F1 bg(int o, bool by) =>
            (s, a) =>
            {
                int i = GIdx(T(s), a);
                if (i < 0 || i > T(s).R.X.NG)
                    throw Err(CIndexError, $"index {i} out of matches");
                int g = T(s).G[2 * i + o];
                return g < 0 || T(s).G[2 * i + 1] < 0 ? Nil : (long)(by ? g : T(s).CO(g));
            };
        D1(M, "begin", bg(0, false));
        D1(M, "end", bg(1, false));
        D1(M, "offset", (s, a) => new RArray([bg(0, false)(s, a), bg(1, false)(s, a)]));
        D1(M, "byteoffset", (s, a) => new RArray([bg(0, true)(s, a), bg(1, true)(s, a)]));
        DN(M, "values_at", (s, b, a) =>
            new RArray(a.Select(i => T(s).Grp(GIdx(T(s), i))).ToArray())
        );
        D1(M, "==", (s, a) =>
            a.O is RMatch q
            && q.R.X == T(s).R.X
            && q.G.AsSpan().SequenceEqual(T(s).G)
            && q.B.AsSpan().SequenceEqual(T(s).B)
        );
        D0(M, "inspect", s =>
        {
            var m = T(s);
            var b = new StringBuilder("#<MatchData " + Inspect(m.Grp(0)));
            for (int i = 1; i <= m.R.X.NG; i++)
            {
                var nm = m.R.X.Names.FirstOrDefault(k => k.Value.Contains(i)).Key ?? i.ToString();
                b.Append($" {nm}:{Inspect(m.Grp(i))}");
            }
            return V(b.Append('>').ToString());
        });
        D0(M, "__e", s => (long)T(s).G[1]);
        D0(M, "__b", s => (long)T(s).G[0]);
        D1(M, "__tpl", (s, a) => new RString(SubTpl(T(s), RS(a))));
    }

    static void RxS()
    {
        var T = CString;
        RString S(Value v) => (RString)v.O;
        D1(T, "__rx", (s, a) => ToRx(a));
        DN(T, "__at", (s, b, a) => RxMatch((RRegexp)a[0].O, S(s), (int)a[1].N) is { } m ? m : Nil);
        D1(T, "__prev", (s, a) => (long)S(s).PrevChar((int)a.N));
        D1(T, "__boff", (s, a) => (long)S(s).ByteOff((int)a.N));
        DN(T, "__bs", (s, b, a) => S(s).Sub((int)a[0].N, (int)a[1].N));
        D1(T, "__clen", (s, a) => a.N >= S(s).L ? 1L : (long)S(s).CharLen((int)a.N));
        D1(T, "__setlast", (s, a) =>
        {
            LastMatch = a;
            return a;
        });
        D1(T, "=~", (s, a) =>
            a.O is RRegexp ? Send(a, "=~", s)
            : a.O is RString ? throw Err(CTypeError, "type mismatch: String given")
            : Nil
        );
        DN(T, "match?", (s, b, a) =>
            Send(a[0].O is RString q ? MkRx(q.ToString(), 0) : a[0], "match?", [s, .. a[1..]])
        );
        DN(T, "__gs", (s, b, a) =>
        {
            var x = (RRegexp)a[0].O;
            var str = S(s);
            var tp = RS(a[1]);
            bool all = Truthy(a[2]);
            bool lit = tp.Sp.IndexOf((byte)'\\') < 0;
            NeedValid(str);
            var o = new RString(new byte[str.L + 16], 0)
            {
                Enc = REnc.Compatible(str, tp) ?? str.Enc,
            };
            int p = 0,
                last = 0;
            RMatch lm = null;
            while (p <= str.L)
            {
                var g = x.X.Match(str.B, str.L, p, str.Ascii);
                if (g == null)
                    break;
                o.Append(str.B.AsSpan(last, g[0] - last));
                lm = new RMatch(x, str, g);
                if (lit)
                    o.Append(tp.Sp);
                else
                    o.Append(SubTpl(lm, tp));
                last = g[1];
                if (g[1] > g[0])
                    p = g[1];
                else
                {
                    int l = g[1] < str.L ? str.CharLen(g[1]) : 1;
                    if (g[1] < str.L)
                        o.Append(str.B.AsSpan(g[1], l));
                    p = g[1] + l;
                    last = Math.Min(p, str.L);
                }
                if (!all)
                    break;
            }
            lastM = lm;
            if (lm == null)
                return Nil;
            if (last < str.L)
                o.Append(str.B.AsSpan(last, str.L - last));
            return o;
        });
        DN(T, "__scan", (s, b, a) =>
        {
            var x = (RRegexp)a[0].O;
            var str = S(s);
            NeedValid(str);
            var r = new RArray();
            int p = 0;
            RMatch lm = null;
            int[] lg = null;
            while (p <= str.L)
            {
                var g = x.X.Match(str.B, str.L, p, str.Ascii);
                if (g == null)
                    break;
                lg = g;
                if (x.X.NG == 0)
                    r.Push(str.Sub(g[0], g[1]));
                else
                {
                    var c = new Value[x.X.NG];
                    for (int i = 0; i < c.Length; i++)
                        c[i] =
                            g[2 * i + 2] < 0 || g[2 * i + 3] < 0
                                ? Nil
                                : str.Sub(g[2 * i + 2], g[2 * i + 3]);
                    r.Push(new RArray(c));
                }
                p = g[1] > g[0] ? g[1] : g[1] + (g[1] < str.L ? str.CharLen(g[1]) : 1);
            }
            if (lg != null)
                lm = new RMatch(x, str, lg);
            lastM = lm;
            return r;
        });
    }

    static void Sym()
    {
        var Y = CSymbol;
        D0(Y, "to_s", s => SymStr((RSymbol)s.O));
        D0(Y, "name", s =>
        {
            var n = SymStr((RSymbol)s.O);
            n.Frozen = true;
            return n;
        });
        D0(Y, "to_sym", s => s);
        Def(Y, "to_proc", new Scoped(0, 0, (active, s, b, a) => CodeProc.FromSym(ToS(s), active)));
        D0(Y, "inspect", s => V(Inspect(s)));
        D0(Y, "length", s => (long)SymStr((RSymbol)s.O).Chars());
        D0(Y, "size", s => (long)SymStr((RSymbol)s.O).Chars());
        D0(Y, "hash", s => (long)HashOf(s));
        D1(Y, "<=>", (s, a) => a.O is RSymbol ? Cmp(s, a) : Nil);
        D1(Y, "==", (s, a) => s.O == a.O);
    }
}
