using System.Globalization;
using System.Numerics;
using System.Text;
using Boule.Loupe;

namespace Boule.Runtime;

public static partial class RT
{
    // unbuffered under a debugger, so output appears as the user steps
    public static readonly Stream Out = System.Diagnostics.Debugger.IsAttached
        ? Console.OpenStandardOutput()
        : new BufferedStream(Console.OpenStandardOutput(), 65536);

    public static Value Big(BigInteger v) =>
        v >= long.MinValue && v <= long.MaxValue ? new Value((long)v) : new RBig(v);

    static bool IsI(Value v) => v.O == null || v.O is RBig;

    static BigInteger BI(Value v) => v.O == null ? v.N : ((RBig)v.O).V;

    static bool IsN(Value v) => IsI(v) || v.IsFlo;

    static double DD(Value v) =>
        v.O == null ? v.N
        : v.IsFlo ? v.D
        : v.O is RBig b ? (double)b.V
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

    static Value Num(string op, Value a, Value b)
    {
        if (!IsN(b))
        {
            if (b.O != null && ClassOf(b).Find("coerce") != null)
            {
                var p = (RArray)Send(b, "coerce", a).O;
                return Send(p.A[0], op, p.A[1]);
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
                    return y.Sign < 0
                        ? Math.Pow((double)x, (double)y)
                        : Big(BigInteger.Pow(x, (int)y));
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
        if (a.O is RString x)
            return b.O is RString y && x.Sp.SequenceEqual(y.Sp);
        if (a.O is RArray p)
        {
            if (b.O is not RArray q || p.L != q.L)
                return false;
            for (int i = 0; i < p.L; i++)
                if (!Eq(p.A[i], q.A[i]))
                    return false;
            return true;
        }
        if (a.O is RHash h)
        {
            if (b.O is not RHash k || h.Count != k.Count)
                return false;
            foreach (var (kk, v) in h.Items())
                if (!k.Try(kk, out var w) || !Eq(v, w))
                    return false;
            return true;
        }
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
        if (a.O is RArray p && b.O is RArray q)
        {
            if (p.L != q.L)
                return false;
            for (int i = 0; i < p.L; i++)
                if (!Eql(p.A[i], q.A[i]))
                    return false;
            return true;
        }
        return a.O.Class == b.O.Class && Eq(a, b);
    }

    public static int HashOf(Value v)
    {
        if (v.O == null)
            return v.N.GetHashCode();
        if (v.IsFlo)
            return v.D.GetHashCode();
        if (v.O is RString s)
        {
            var h = new HashCode();
            h.AddBytes(s.Sp);
            return h.ToHashCode();
        }
        if (v.O is RArray a)
        {
            var h = new HashCode();
            foreach (var x in a.Sp)
                h.Add(HashOf(x));
            return h.ToHashCode();
        }
        if (v.O is RHash hh)
            return hh.Count;
        if (v.O is RBig b)
            return b.V.GetHashCode();
        if (v.O is RObject && v.O is not RClass)
        {
            var m = ClassOf(v).Find("hash");
            if (m.Owner != CKernel)
                return m.Call0(v, null).N.GetHashCode();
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

    public static string Str(Value v) =>
        v.O is RString or RSymbol
            ? ToS(v)
            : throw Err(CTypeError, $"no implicit conversion of {Kind(v)} into String");

    static RString RS(Value v) =>
        v.O as RString ?? throw Err(CTypeError, $"no implicit conversion of {Kind(v)} into String");

    static long Int(Value v) =>
        v.O == null ? v.N
        : v.IsFlo ? (long)v.D
        : throw Err(
            CTypeError,
            v.IsNil
                ? "no implicit conversion from nil to integer"
                : $"no implicit conversion of {Kind(v)} into Integer"
        );

    static string InsS(string s)
    {
        var b = new StringBuilder("\"");
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            b.Append(
                c switch
                {
                    '"' => "\\\"",
                    '\\' => "\\\\",
                    '\n' => "\\n",
                    '\t' => "\\t",
                    '\r' => "\\r",
                    '\x1b' => "\\e",
                    '\0' => "\\0",
                    '#' when i + 1 < s.Length && s[i + 1] is '{' or '$' or '@' => "\\#",
                    _ => c < 32 ? $"\\x{(int)c:X2}" : c.ToString(),
                }
            );
        }
        return b.Append('"').ToString();
    }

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
            : ":" + InsS(s);

    public static Value SrcEnc() => ((RClass)CObject.K["Encoding"].O).K["UTF_8"];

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
                return InsS(s.ToString());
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
                                                    : InsS(y.Name)
                                            ) + ": "
                                            : Inspect(e.K) + " => "
                                    ) + Inspect(e.V)
                                )
                        )
                        + "}";
            case RRange r:
                return (r.A.IsNil ? "" : Inspect(r.A))
                    + (r.Ex ? "..." : "..")
                    + (r.B.IsNil ? "" : Inspect(r.B));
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
        if (a.O is RString s && b.O is RString t)
            return (long)Math.Sign(s.Sp.SequenceCompareTo(t.Sp));
        if (a.O is RSymbol p && b.O is RSymbol q)
            return (long)Math.Sign(string.CompareOrdinal(p.Name, q.Name));
        if (a.O is RArray c && b.O is RArray d)
        {
            for (int i = 0; i < c.L && i < d.L; i++)
            {
                var r = Cmp(c.A[i], d.A[i]);
                if (r.O != null || r.N != 0)
                    return r;
            }
            return (long)c.L.CompareTo(d.L);
        }
        if (a.O is RObject && ClassOf(a).Find("<=>") is { } m && m.Owner != CKernel)
            return m.Call1(a, null, b);
        return Eq(a, b) ? 0L : Nil;
    }

    static int CmpI(Value a, Value b)
    {
        var r = Cmp(a, b);
        return r.O == null
            ? Math.Sign(r.N)
            : throw Err(
                CArgumentError,
                $"comparison of {Kind(a)} with {(b.O == null || b.IsNil || b.IsFlo ? Inspect(b) : Kind(b))} failed"
            );
    }

    public static bool IvDef(Value s, string n) => s.O is RObject o && o.Shape.Idx.ContainsKey(n);

    public static bool GvDef(string n) => G.ContainsKey(n);

    public static Value MethName(Code h) => h.Name == null ? Nil : RSymbol.Get(h.Name);

    public static bool IsNil(Value v) => v.IsNil;

    static void WriteS(Value v)
    {
        if (v.O is RString s)
            Out.Write(s.Sp);
        else
            Out.Write(Encoding.UTF8.GetBytes(ToS(v)));
    }

    static void Puts(Value v)
    {
        if (v.O is RArray a)
        {
            foreach (var x in a.Sp)
                Puts(x);
            return;
        }
        var s = v.O as RString ?? new RString(ToS(v));
        Out.Write(s.Sp);
        if (s.L == 0 || s.B[s.L - 1] != '\n')
            Out.WriteByte(10);
    }

    static string Fmt(string f, Span<Value> a)
    {
        var o = new StringBuilder();
        int ai = 0;
        for (int i = 0; i < f.Length; i++)
        {
            if (f[i] != '%')
            {
                o.Append(f[i]);
                continue;
            }
            i++;
            if (f[i] == '%')
            {
                o.Append('%');
                continue;
            }
            string fl = "";
            while ("-+ 0#".Contains(f[i]))
                fl += f[i++];
            int w = 0,
                pr = -1;
            while (char.IsDigit(f[i]))
                w = w * 10 + f[i++] - '0';
            if (f[i] == '.')
            {
                i++;
                pr = 0;
                while (char.IsDigit(f[i]))
                    pr = pr * 10 + f[i++] - '0';
            }
            var v = a[ai++];
            string s;
            switch (f[i])
            {
                case 'd':
                case 'i':
                case 'u':
                    s = (v.IsFlo ? new BigInteger(Math.Floor(v.D)) : BI(v)).ToString();
                    break;
                case 'f':
                    s = DD(v).ToString("F" + (pr < 0 ? 6 : pr), CultureInfo.InvariantCulture);
                    break;
                case 'e':
                {
                    s = DD(v).ToString("e" + (pr < 0 ? 6 : pr), CultureInfo.InvariantCulture);
                    int k = s.LastIndexOfAny(['+', '-']);
                    s = s[..(k + 1)] + int.Parse(s[(k + 1)..]).ToString("00");
                    break;
                }
                case 'x':
                    s = ((long)BI(v)).ToString("x");
                    break;
                case 'b':
                    s = Convert.ToString((long)BI(v), 2);
                    break;
                case 'o':
                    s = Convert.ToString((long)BI(v), 8);
                    break;
                case 'p':
                    s = Inspect(v);
                    break;
                default:
                    s = ToS(v);
                    if (pr >= 0 && s.Length > pr)
                        s = s[..pr];
                    break;
            }
            if (fl.Contains('+') && s[0] != '-' && f[i] != 's')
                s = "+" + s;
            if (s.Length < w)
                s =
                    fl.Contains('-') ? s.PadRight(w)
                    : fl.Contains('0')
                        ? (
                            s[0] is '-' or '+'
                                ? s[0] + s[1..].PadLeft(w - 1, '0')
                                : s.PadLeft(w, '0')
                        )
                    : s.PadLeft(w);
            o.Append(s);
        }
        return o.ToString();
    }

    static (int, int)? Rng(RRange r, int len)
    {
        long s = r.A.IsNil ? 0 : Int(r.A),
            e = r.B.IsNil ? len - 1 : Int(r.B);
        if (s < 0)
            s += len;
        if (e < 0)
            e += len;
        if (r.Ex && !r.B.IsNil)
            e--;
        if (s < 0 || s > len)
            return null;
        if (e >= len)
            e = len - 1;
        return ((int)s, (int)Math.Max(0, e - s + 1));
    }

    static Value StrSub(RString s, long i, long n)
    {
        int l = s.Chars();
        if (i < 0)
            i += l;
        if (i < 0 || i > l || n < 0)
            return Nil;
        n = Math.Min(n, l - i);
        int a = s.ByteOff((int)i),
            b = s.ByteOff((int)(i + n));
        return new RString(s.B[a..b]);
    }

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

    static Value MapS(Value s, Func<string, string> f) => V(f(s.O.ToString()));

    static Value ParseI(string s, int bas, bool strict)
    {
        var t = s.Trim().Replace("_", "");
        int i = 0;
        if (i < t.Length && t[i] is '-' or '+')
            i++;
        int st = i;
        BigInteger r = 0;
        while (i < t.Length)
        {
            int d =
                char.IsDigit(t[i]) ? t[i] - '0'
                : char.IsLetter(t[i]) ? char.ToLower(t[i]) - 'a' + 10
                : 99;
            if (d >= bas)
                break;
            r = r * bas + d;
            i++;
        }
        if (strict && (i == st || i < t.Length))
            throw Err(CArgumentError, $"invalid value for Integer(): {InsS(s)}");
        return Big(t.StartsWith('-') ? -r : r);
    }

    static double ParseF(string s, bool strict)
    {
        var m = System.Text.RegularExpressions.Regex.Match(
            s,
            @"^\s*[-+]?\d[\d_]*(\.\d+)?([eE][-+]?\d+)?"
        );
        if (strict && m.Length != s.TrimEnd().Length || strict && !m.Success)
            throw Err(CArgumentError, $"invalid value for Float(): {InsS(s)}");
        return m.Success ? double.Parse(m.Value.Replace("_", ""), CultureInfo.InvariantCulture) : 0;
    }

    static Value DupV(Value v)
    {
        switch (v.O)
        {
            case RString s:
                return new RString(s.Sp.ToArray());
            case RArray a:
                return new RArray(a.Sp.ToArray());
            case RHash h:
            {
                var n = new RHash { Def = h.Def, DefP = h.DefP };
                foreach (var (k, x) in h.Items())
                    n.Set(k, x);
                return n;
            }
            case RClass:
                return v;
            case RObject o:
            {
                var n = new RObject(o.Class.Real()) { Shape = o.Shape };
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
        Cl("SystemExit", CException);
        Cl("SecurityError", CException);
        CNoMem = Cl("NoMemoryError", CException);
        Cl("Interrupt", Cl("SignalException", CException));
        Cl("ThreadError", CStandardError);
        Cl("ClosedQueueError", CStopIteration);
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
        CObject.K["RUBY_ENGINE"] = V("boule");
        CObject.K["RUBY_VERSION"] = V("4.0.10");
        CObject.K["ARGV"] = new RArray();
        var K = CKernel;
        var B = CBasic; // Kernel
        DN(B, "initialize", (s, b, a) => Nil);
        DN(B, "method_missing", (s, b, a) =>
            throw Err(CNoMethodError, $"undefined method '{ToS(a[0])}' for {Desc(s)}")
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
        DN(K, "puts", (s, b, a) =>
        {
            if (a.Length == 0)
                Out.WriteByte(10);
            foreach (var x in a)
                if (x.O is RArray { L: 0 })
                    Out.WriteByte(10);
                else
                    Puts(x);
            return Nil;
        });
        DN(K, "print", (s, b, a) =>
        {
            foreach (var x in a)
                WriteS(x);
            return Nil;
        });
        DN(K, "p", (s, b, a) =>
        {
            foreach (var x in a)
            {
                Out.Write(Encoding.UTF8.GetBytes(Inspect(x)));
                Out.WriteByte(10);
            }
            return a.Length == 0 ? Nil
                : a.Length == 1 ? a[0]
                : new RArray(a);
        });
        DN(K, "raise", (s, b, a) =>
        {
            if (a.Length == 0)
                throw (
                    G.TryGetValue("$!", out var cur) && cur.O is RObject co
                        ? new RubyError(co)
                        : Err(CRuntimeError, "unhandled exception")
                );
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
            throw new RubyError(e);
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
        D0(K, "hash", s => (long)HashOf(s));
        D0(K, "object_id", s =>
            s.O == null
                ? s.N * 2 + 1
                : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.O) * 8L
        );
        D0(K, "to_s", s => s.O == Main ? V("main") : V(AnyS(s)));
        D0(K, "itself", s => s);
        DN(K, "dup", (s, b, a) => DupV(s));
        DN(K, "clone", (s, b, a) =>
        {
            var d = DupV(s);
            if (d.O != null && d.O != s.O && !(a.Length > 0))
                d.O.Frozen = s.O.Frozen;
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
        D1(K, "eql?", (s, a) => Eql(s, a));
        D1(K, "<=>", (s, a) => Eq(s, a) ? 0L : Nil);
        F1 isa = (s, a) => ClassOf(s).Is((RClass)a.O);
        D1(K, "is_a?", isa);
        D1(K, "kind_of?", isa);
        D1(K, "instance_of?", (s, a) => ClassOf(s).Real() == a.O);
        DN(K, "respond_to?", (s, b, a) =>
            MethDef(s, Str(a[0]), a.Length > 1 && Truthy(a[1]))
            || ClassOf(s).Find("respond_to_missing?") is { } m
                && Truthy(m.CallN(s, null, [a[0], false]))
        );
        DN(K, "method", (s, b, a) =>
            new CodeProc
            {
                C = Resolve(s, Str(a[0]), true, false),
                Recv = s,
                Lambda = true,
            }
        );
        D1(K, "instance_variable_get", (s, a) => IvAt(s, Str(a)));
        DN(K, "instance_variable_set", (s, b, a) =>
        {
            IvSetSlow(new IvSite { Name = Str(a[0]) }, s, a[1]);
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
            foreach (var m in a)
            {
                Sing(s).Inc.Add((RClass)m.O);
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
        DN(K, "format", (s, b, a) => V(Fmt(ToS(a[0]), a.AsSpan(1))));
        DN(K, "sprintf", (s, b, a) => V(Fmt(ToS(a[0]), a.AsSpan(1))));
        DN(K, "printf", (s, b, a) =>
        {
            Out.Write(Encoding.UTF8.GetBytes(Fmt(ToS(a[0]), a.AsSpan(1))));
            return Nil;
        });
        DN(K, "Integer", (s, b, a) =>
            a[0].O is RString
                ? ParseI(ToS(a[0]), a.Length > 1 && a[1].O == null ? (int)a[1].N : 10, true)
            : a[0].IsFlo ? Big(new BigInteger(a[0].D))
            : IsI(a[0]) ? a[0]
            : throw Err(CTypeError, $"can't convert {Kind(a[0])} into Integer")
        );
        DN(K, "Float", (s, b, a) => a[0].O is RString ? ParseF(ToS(a[0]), true) : DD(a[0]));
        D1(K, "String", (s, a) => V(ToS(a)));
        D1(K, "Array", (s, a) => ToA(a));
        var rng = new Random(42);
        DN(K, "rand", (s, b, a) =>
            a.Length > 0 && a[0].O == null ? (Value)rng.NextInt64(a[0].N) : rng.NextDouble()
        );
        D0(K, "gc", s => Nil);
        DN(K, "exit", (s, b, a) =>
        {
            Out.Flush();
            Environment.Exit(0);
            return Nil;
        });
        D1(K, "__throw_tag", (s, a) => throw new Unwind(a.O, Nil));
        DN(K, "__throw", (s, b, a) => throw new Unwind(a[0].O, a[1]));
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
            foreach (var m in a)
            {
                var c = (RClass)s.O;
                if (!c.Is((RClass)m.O))
                {
                    c.Inc.Add((RClass)m.O);
                    Invalidate(null);
                    ConstEpoch++;
                }
                if (ClassOf(m).Find("included") is { } h)
                    h.Call1(m, null, s);
            }
            return s;
        });
        DN(M, "prepend", (s, b, a) =>
        {
            foreach (var m in a)
            {
                ((RClass)s.O).Pre.Add((RClass)m.O);
                if (s.O == CInteger || s.O == CFloat || s.O == CArray)
                    BopRedef = true;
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
                    var m = (
                        c.Find(Str(y))
                        ?? (c.IsMod ? CObject.Find(Str(y)) : null)
                        ?? throw Err(
                            CNameError,
                            $"undefined method '{Str(y)}' for class '{Inspect(s)}'"
                        )
                    ).Clone();
                    var o = m.Owner;
                    m.V = v;
                    c.M[Str(y)] = m;
                    m.Owner = c;
                    Invalidate(Str(y));
                }
                return a.Length == 1 ? a[0] : new RArray(a);
            });
        DN(Sing(CModule), "nesting", (s, b, a) => new RArray());
        DN(M, "module_exec", (s, b, a) => Un(b.CallN(s, null, a)));
        DN(M, "public_constant", (s, b, a) => Nil);
        DN(M, "deprecate_constant", (s, b, a) => s);
        DN(M, "ruby2_keywords", (s, b, a) => Nil);
        DN(M, "refine", (s, b, a) => Nil);
        DN(CKernel, "using", (s, b, a) => s);
        DN(CObject, "private", (s, b, a) => Nil);
        CObject.M["private"].Owner = CObject;
        CObject.M.Remove("private");
        DN(M, "private_class_method", (s, b, a) =>
        {
            foreach (var x in a)
            {
                var c = Sing(s);
                var m = c.Find(Str(x)).Clone();
                m.V = Vis.Private;
                m.Owner = c;
                c.M[Str(x)] = m;
            }
            Invalidate(null);
            return Nil;
        });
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
        DN(M, "alias_method", (s, b, a) =>
        {
            var c = (RClass)s.O;
            var m = c.Find(Str(a[1])).Clone();
            var o = m.Owner;
            var nm = m.Name;
            Def(c, Str(a[0]), m);
            m.Owner = o;
            m.Name = nm;
            return a[0];
        });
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
        D1(M, "instance_method", (s, a) => new CodeProc { C = ((RClass)s.O).Find(Str(a)) });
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
            DN(M, n, (s, b, a) => b == null ? EvalIn(s, (RClass)s.O, a) : ClsEval((RClass)s.O, b));
        DN(M, "class_exec", (s, b, a) => b.CallN(s, null, a));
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
            D1(c, "<=>", (s, a) => IsN(a) ? Cmp(s, a) : Nil);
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
            D0(c, "inspect", s => V(ToS(s)));
        }
        var N = CInteger;
        DN(N, "to_s", (s, b, a) =>
        {
            if (a.Length == 0 || a[0].N == 10)
                return V(BI(s).ToString());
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
        D0(N, "chr", s =>
            s.N < 128 ? new RString(new[] { (byte)s.N }) : V(char.ConvertFromUtf32((int)s.N))
        );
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
        D0(F, "to_s", s => V(FloS(s.D)));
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
        D0(CNil, "to_s", s => V(""));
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
            D0(c, "to_s", s => V(t ? "true" : "false"));
            D0(c, "inspect", s => V(t ? "true" : "false"));
            D1(c, "&", (s, a) => t && Truthy(a));
            D1(c, "|", (s, a) => t || Truthy(a));
            D1(c, "^", (s, a) => t ^ Truthy(a));
        }
        DN(CKernel, "respond_to_missing?", (s, b, a) => false);
        foreach (var n in new[] { "included", "extended", "prepended", "method_added" })
            DN(M, n, (s, b, a) => Nil);
        DN(CClass, "inherited", (s, b, a) => Nil);
        if (!CObject.K.ContainsKey("IO"))
            Cl("IO", CObject);
        G["$stdout"] = G["$stderr"] = new RObject((RClass)CObject.K["IO"].O);
        CObject.K["STDOUT"] = G["$stdout"];
        CObject.K["STDERR"] =
            CObject.K["STDIN"] =
            G["$stdin"] =
                new RObject((RClass)CObject.K["IO"].O);
        DN(CObject.K["IO"].O as RClass, "flush", (s, b, a) => s);
        DN(CObject.K["IO"].O as RClass, "sync=", (s, b, a) => a[0]);
        DN(CObject.K["IO"].O as RClass, "write", (s, b, a) =>
        {
            foreach (var x in a)
                WriteS(x);
            return Nil;
        });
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
                        t.V = Un(b.CallN(b.Self, null, a));
                    }
                    catch (Exception e)
                    {
                        t.E = e;
                    }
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
            DN(M, "public_class_method", (s, b, a) =>
            {
                foreach (var x in a)
                foreach (var y in ToA(x).Sp)
                {
                    var c = Sing(s);
                    var m = (
                        c.Find(Str(y))
                        ?? throw Err(
                            CNameError,
                            $"undefined method '{Str(y)}' for class '{Inspect(s)}'"
                        )
                    ).Clone();
                    m.V = Vis.Public;
                    m.Owner = c;
                    c.M[Str(y)] = m;
                }
                Invalidate(null);
                return Nil;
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
                ConstEpoch++;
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
                        Send(G["$stderr"], "write", V(ToS(x) + "\n"));
                return Nil;
            });
            DN(CKernel, "abort", (s, b, a) => throw Err((RClass)CObject.K["SystemExit"].O, "exit"));
            DN(CKernel, "instance_variable_names", (s, b, a) => new RArray());
            DN(CKernel, "at_exit", (s, b, a) => b);
            DN(CKernel, "srand", (s, b, a) => 0L);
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
            var enc = Cl("Encoding", CObject);
            foreach (
                var n in new[]
                {
                    "UTF_8",
                    "US_ASCII",
                    "ASCII_8BIT",
                    "BINARY",
                    "UTF_16LE",
                    "UTF_16BE",
                    "UTF_32LE",
                    "UTF_32BE",
                    "EUC_JP",
                    "Shift_JIS",
                    "SHIFT_JIS",
                    "ISO_8859_1",
                    "Windows_1252",
                    "EUC_KR",
                    "UTF_16",
                    "UTF_32",
                    "UTF_7",
                    "ISO_8859_9",
                    "IBM437",
                    "Windows_31J",
                    "ISO_2022_JP",
                    "EMACS_MULE",
                    "Big5",
                }
            )
            {
                var o = new RObject(enc);
                IvPut(o, "@name", V(n.Replace('_', '-')));
                enc.K[n] = o;
            }
            enc.K["BINARY"] = enc.K["ASCII_8BIT"];
            D0(enc, "name", s => IvAt(s, "@name"));
            D0(enc, "to_s", s => IvAt(s, "@name"));
            DN(Sing(enc), "default_external", (s, b, a) => enc.K["UTF_8"]);
            DN(Sing(enc), "default_internal", (s, b, a) => Nil);
            DN(Sing(enc), "default_external=", (s, b, a) => a[0]);
            DN(Sing(enc), "default_internal=", (s, b, a) => a[0]);
            foreach (
                var n in new[]
                {
                    "CompatibilityError",
                    "UndefinedConversionError",
                    "InvalidByteSequenceError",
                    "ConverterNotFoundError",
                }
            )
                enc.K[n] = new RClass("Encoding::" + n, CObject.K["EncodingError"].O as RClass);
        }
        RxB();
        BootBacktrace();
        Sym();
        StrB();
        RxS();
        ArrB();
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
        DN(P, "unbind", (s, b, a) => s);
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
        return Un(b.Call1(c, null, c));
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

    public static Value RxDyn(Value[] parts, int f)
    {
        var b = new StringBuilder();
        foreach (var p in parts)
            b.Append(ToS(p));
        return MkRx(b.ToString(), f);
    }

    public static RMatch RxMatch(RRegexp r, RString s, int from, bool set = true)
    {
        var g = from < 0 || from > s.L ? null : r.X.Match(s.B, s.L, from, s.Ascii);
        var m = g == null ? null : new RMatch(r, s, g);
        if (set)
            lastM = m;
        return m;
    }

    public static Value NthRef(int n) => lastM is RMatch m ? m.Grp(n) : Nil;

    public static Value BackRef(string n) =>
        lastM is RMatch m
            ? n switch
            {
                "$&" => m.Grp(0),
                "$`" => new RString(m.B[..m.G[0]]),
                "$'" => new RString(m.B[m.G[1]..m.L]),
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

    public static string SubTpl(RMatch m, RString t)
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
        return Encoding.UTF8.GetString(o.ToArray());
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
            if (a.Length == 1 && a[0].O is RArray z)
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
        DN(X, "__match", (s, b, a) =>
        {
            if (a[0].IsNil)
            {
                lastM = null;
                return Nil;
            }
            var q = Subj(a[0]);
            long p = a.Length > 1 ? a[1].N : 0;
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
        D0(M, "pre_match", s => new RString(T(s).B[..T(s).G[0]]));
        D0(M, "post_match", s => new RString(T(s).B[T(s).G[1]..T(s).L]));
        D0(M, "string", s => new RString(T(s).B[..T(s).L]) { Frozen = true });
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
        D1(M, "__tpl", (s, a) => V(SubTpl(T(s), RS(a))));
    }

    static void RxS()
    {
        var T = CString;
        RString S(Value v) => (RString)v.O;
        D1(T, "__rx", (s, a) => ToRx(a));
        DN(T, "__at", (s, b, a) => RxMatch((RRegexp)a[0].O, S(s), (int)a[1].N) is { } m ? m : Nil);
        DN(T, "__bs", (s, b, a) => new RString(S(s).B[(int)a[0].N..(int)a[1].N]));
        D1(T, "__clen", (s, a) => a.N >= S(s).L ? 1L : (long)RxH.Len(S(s).B, (int)a.N, S(s).L));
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
            var o = new RString(new byte[str.L + 16], 0);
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
                    o.Append(Encoding.UTF8.GetBytes(SubTpl(lm, tp)));
                last = g[1];
                if (g[1] > g[0])
                    p = g[1];
                else
                {
                    int l = g[1] < str.L ? RxH.Len(str.B, g[1], str.L) : 1;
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
                    r.Push(new RString(str.B[g[0]..g[1]]));
                else
                {
                    var c = new Value[x.X.NG];
                    for (int i = 0; i < c.Length; i++)
                        c[i] =
                            g[2 * i + 2] < 0 || g[2 * i + 3] < 0
                                ? Nil
                                : new RString(str.B[g[2 * i + 2]..g[2 * i + 3]]);
                    r.Push(new RArray(c));
                }
                p = g[1] > g[0] ? g[1] : g[1] + (g[1] < str.L ? RxH.Len(str.B, g[1], str.L) : 1);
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
        D0(Y, "to_s", s => V(ToS(s)));
        D0(Y, "name", s => V(ToS(s)));
        D0(Y, "to_sym", s => s);
        D0(Y, "to_proc", s => CodeProc.FromSym(ToS(s)));
        D0(Y, "inspect", s => V(Inspect(s)));
        D0(Y, "length", s => (long)ToS(s).Length);
        D0(Y, "size", s => (long)ToS(s).Length);
        D1(Y, "<=>", (s, a) => Cmp(s, a));
        D0(Y, "upcase", s => RSymbol.Get(ToS(s).ToUpperInvariant()));
        D1(Y, "[]", (s, a) => Send(V(ToS(s)), "[]", a));
        D1(Y, "==", (s, a) => s.O == a.O);
    }

    static void StrB()
    {
        var T = CString;
        RString S(Value v) => (RString)v.O;
        DN(Sing(T), "new", (s, b, a) =>
            a.Length > 0 && a[0].O is RString q ? new RString(q.Sp.ToArray()) : V("")
        );
        D1(T, "+", (s, a) =>
        {
            var x = S(s);
            var y = RS(a);
            var r = new byte[x.L + y.L];
            x.Sp.CopyTo(r);
            y.Sp.CopyTo(r.AsSpan(x.L));
            return new RString(r);
        });
        D1(T, "<<", (s, a) =>
        {
            Fz(s.O);
            if (a.O == null)
                S(s).Append(Encoding.UTF8.GetBytes(char.ConvertFromUtf32((int)a.N)));
            else
                S(s).Append(RS(a).Sp);
            return s;
        });
        DN(T, "concat", (s, b, a) =>
        {
            Fz(s.O);
            foreach (var x in a)
                S(s).Append(RS(x).Sp.ToArray());
            return s;
        });
        D1(T, "*", (s, a) =>
        {
            if (Int(a) < 0)
                throw Err(CArgumentError, "argument must be non-negative");
            var x = S(s);
            var r = new byte[x.L * a.N];
            for (int i = 0; i < a.N; i++)
                x.Sp.CopyTo(r.AsSpan(i * x.L));
            return new RString(r);
        });
        D1(T, "%", (s, a) => V(Fmt(ToS(s), a.O is RArray q ? q.Sp : new[] { a })));
        foreach (var n in new[] { "==", "===" })
            D1(T, n, (s, a) => Eq(s, a));
        D1(T, "<=>", (s, a) => a.O is RString ? Cmp(s, a) : Nil);
        F0 len = s => (long)S(s).Chars();
        D0(T, "length", len);
        D0(T, "size", len);
        D0(T, "bytesize", s => (long)S(s).L);
        D0(T, "to_s", s => s);
        D0(T, "to_str", s => s);
        D0(T, "inspect", s => V(Inspect(s)));
        foreach (var n in new[] { "to_sym", "intern" })
            D0(T, n, s => RSymbol.Get(ToS(s)));
        DN(T, "to_i", (s, b, a) => ParseI(ToS(s), a.Length > 0 ? (int)a[0].N : 10, false));
        D0(T, "to_f", s => ParseF(ToS(s), false));
        D0(T, "empty?", s => S(s).L == 0);
        D0(T, "hash", s => (long)HashOf(s));
        D0(T, "bytes", s => new RArray(S(s).Sp.ToArray().Select(b => (Value)(long)b).ToArray()));
        D1(T, "getbyte", (s, a) => a.N < S(s).L ? (long)S(s).B[a.N] : Nil);
        D0(T, "ord", s => (long)char.ConvertToUtf32(ToS(s), 0));
        D0(T, "b", s => DupV(s));
        D0(T, "+@", s => s.O.Frozen ? DupV(s) : s);
        D0(T, "-@", s => s.O.Frozen ? s : new RString(S(s).Sp.ToArray()) { Frozen = true });
        D0(T, "valid_encoding?", s => System.Text.Unicode.Utf8.IsValid(S(s).Sp));
        D0(T, "ascii_only?", s => S(s).Ascii);
        foreach (
            var (n, f) in new (string, Func<string, string>)[]
            {
                ("upcase", x => x.ToUpperInvariant()),
                ("downcase", x => x.ToLowerInvariant()),
                ("strip", x => x.Trim(' ', '\n', '\t', '\r', '\0')),
                ("lstrip", x => x.TrimStart(' ', '\n', '\t', '\r')),
                ("rstrip", x => x.TrimEnd(' ', '\n', '\t', '\r')),
                ("chomp", x =>
                    x.EndsWith("\r\n") ? x[..^2]
                    : x.EndsWith('\n') ? x[..^1]
                    : x
                ),
                ("chop", x => x.Length > 0 ? x[..^1] : x),
                ("capitalize", x =>
                    x.Length > 0 ? char.ToUpperInvariant(x[0]) + x[1..].ToLowerInvariant() : x
                ),
                ("swapcase", x => new string(
                    x.Select(c => char.IsUpper(c) ? char.ToLower(c) : char.ToUpper(c)).ToArray()
                )),
                ("reverse", x =>
                {
                    var e = x.EnumerateRunes().Reverse();
                    return string.Concat(e.Select(r => r.ToString()));
                }),
            }
        )
        {
            D0(T, n, s => MapS(s, f));
            D0(T, n + "!", s =>
            {
                Fz(s.O);
                var o = ToS(s);
                var q = f(o);
                S(s).Set(Encoding.UTF8.GetBytes(q));
                return q == o ? Nil : s;
            });
        }
        D0(T, "succ", s => V(Succ(ToS(s))));
        D0(T, "next", s => V(Succ(ToS(s))));
        foreach (var n in new[] { "[]", "slice" })
            DN(T, n, (s, b, a) =>
            {
                var x = S(s);
                if (a.Length == 2)
                    return StrSub(x, Int(a[0]), Int(a[1]));
                if (a[0].O == null)
                {
                    long i = a[0].N;
                    int l = x.Chars();
                    if (i < 0)
                        i += l;
                    return i < 0 || i >= l ? Nil : StrSub(x, i, 1);
                }
                if (a[0].O is RRange r)
                    return Rng(r, x.Chars()) is { } q ? StrSub(x, q.Item1, q.Item2) : Nil;
                return x.Sp.IndexOf(RS(a[0]).Sp) >= 0 ? DupV(a[0]) : Nil;
            });
        DN(T, "[]=", (s, b, a) =>
        {
            Fz(s.O);
            var x = S(s);
            long i,
                n = 1;
            if (a[0].O is RString f)
            {
                i = ToS(s).IndexOf(f.ToString(), StringComparison.Ordinal);
                n = f.Chars();
            }
            else if (a[0].O is RRange r)
            {
                var q = Rng(r, x.Chars()).Value;
                i = q.Item1;
                n = q.Item2;
            }
            else
            {
                i = Int(a[0]);
                if (i < 0)
                    i += x.Chars();
                if (a.Length == 3)
                    n = Int(a[1]);
            }
            int p = x.ByteOff((int)i),
                e = x.ByteOff((int)Math.Min(i + n, x.Chars()));
            x.Set([.. x.B[..p], .. RS(a[^1]).Sp, .. x.B[e..x.L]]);
            return a[^1];
        });
        D1(T, "include?", (s, a) => S(s).Sp.IndexOf(RS(a).Sp) >= 0);
        DN(T, "start_with?", (s, b, a) => a.Any(x => S(s).Sp.StartsWith(RS(x).Sp)));
        DN(T, "end_with?", (s, b, a) => a.Any(x => S(s).Sp.EndsWith(RS(x).Sp)));
        DN(T, "index", (s, b, a) =>
        {
            var x = S(s);
            int st = a.Length > 1 ? x.ByteOff((int)a[1].N) : 0;
            if (st > x.L)
                return Nil;
            int i = x.B.AsSpan(st, x.L - st).IndexOf(RS(a[0]).Sp);
            return i < 0 ? Nil : (long)new RString(x.B[..(st + i)]).Chars();
        });
        DN(T, "rindex", (s, b, a) =>
        {
            int i = S(s).Sp.LastIndexOf(RS(a[0]).Sp);
            return i < 0 ? Nil : (long)new RString(S(s).B[..i]).Chars();
        });
        DN(T, "split", (s, b, a) =>
        {
            var x = ToS(s);
            var sep = a.Length > 0 && !a[0].IsNil ? ToS(a[0]) : " ";
            long lim = a.Length > 1 ? a[1].N : 0;
            IEnumerable<string> r =
                sep == " " ? x.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
                : sep == "" ? x.EnumerateRunes().Select(q => q.ToString())
                : lim > 0 ? x.Split(sep, (int)lim)
                : x.Split(sep);
            var l = r.ToList();
            if (lim == 0)
                while (l.Count > 0 && l[^1] == "")
                    l.RemoveAt(l.Count - 1);
            return new RArray(l.Select(V).ToArray());
        });
        D0(T, "chars", s => new RArray(
            ToS(s).EnumerateRunes().Select(q => V(q.ToString())).ToArray()
        ));
        D0(T, "lines", s =>
        {
            var x = ToS(s);
            var l = new List<Value>();
            int p = 0;
            while (p < x.Length)
            {
                int e = x.IndexOf('\n', p);
                if (e < 0)
                    e = x.Length - 1;
                l.Add(V(x[p..(e + 1)]));
                p = e + 1;
            }
            return new RArray(l.ToArray());
        });
        DN(T, "__gsub", (s, b, a) => V(ToS(s).Replace(ToS(a[0]), ToS(a[1]))));
        DN(T, "gsub", (s, b, a) => V(ToS(s).Replace(ToS(a[0]), ToS(a[1]))));
        DN(T, "sub", (s, b, a) =>
        {
            var x = ToS(s);
            var f = ToS(a[0]);
            int i = x.IndexOf(f, StringComparison.Ordinal);
            return V(i < 0 ? x : x[..i] + ToS(a[1]) + x[(i + f.Length)..]);
        });
        D1(T, "replace", (s, a) =>
        {
            Fz(s.O);
            S(s).Set(RS(a).Sp.ToArray());
            return s;
        });
        D0(T, "clear", s =>
        {
            Fz(s.O);
            S(s).Set([]);
            return s;
        });
        FN pad(int m) =>
            (s, b, a) =>
            {
                var x = ToS(s);
                int w = (int)a[0].N;
                var pd = a.Length > 1 ? ToS(a[1]) : " ";
                int n = w - x.EnumerateRunes().Count();
                if (n <= 0)
                    return DupV(s);
                string rp(int k) => string.Concat(Enumerable.Repeat(pd, k / pd.Length + 1))[..k];
                return V(
                    m == 0 ? x + rp(n)
                    : m == 1 ? rp(n) + x
                    : rp(n / 2) + x + rp(n - n / 2)
                );
            };
        DN(T, "ljust", pad(0));
        DN(T, "rjust", pad(1));
        DN(T, "center", pad(2));
        HashSet<Rune> set(string p)
        {
            bool neg = p.Length > 1 && p[0] == '^';
            var h = new HashSet<Rune>();
            for (int i = neg ? 1 : 0; i < p.Length; i++)
                if (i + 2 < p.Length && p[i + 1] == '-')
                {
                    for (char c = p[i]; c <= p[i + 2]; c++)
                        h.Add(new Rune(c));
                    i += 2;
                }
                else
                    h.Add(new Rune(p[i]));
            return h;
        }
        bool inS(string p, HashSet<Rune> h, Rune r) =>
            h.Contains(r) != (p.Length > 1 && p[0] == '^');
        D1(T, "count", (s, a) =>
        {
            var p = ToS(a);
            var h = set(p);
            return (long)ToS(s).EnumerateRunes().Count(r => inS(p, h, r));
        });
        D1(T, "delete", (s, a) =>
        {
            var p = ToS(a);
            var h = set(p);
            return V(string.Concat(ToS(s).EnumerateRunes().Where(r => !inS(p, h, r))));
        });
        DN(T, "squeeze", (s, b, a) =>
        {
            var o = new StringBuilder();
            foreach (var c in ToS(s))
                if (o.Length == 0 || o[^1] != c)
                    o.Append(c);
            return V(o.ToString());
        });
        DN(T, "tr", (s, b, a) =>
        {
            string ex(string p)
            {
                var o = "";
                for (int i = 0; i < p.Length; i++)
                    if (i + 2 < p.Length && p[i + 1] == '-')
                    {
                        for (char c = p[i]; c <= p[i + 2]; c++)
                            o += c;
                        i += 2;
                    }
                    else
                        o += p[i];
                return o;
            }
            var f = ex(ToS(a[0]));
            var t = ex(ToS(a[1]));
            return V(
                new string(
                    ToS(s)
                        .Select(c =>
                        {
                            int i = f.IndexOf(c);
                            return i < 0 ? c : t[Math.Min(i, t.Length - 1)];
                        })
                        .ToArray()
                )
            );
        });
        D0(T, "hex", s =>
        {
            var x = ToS(s);
            return ParseI(x.StartsWith("0x") ? x[2..] : x, 16, false);
        });
        D1(T, "delete_prefix", (s, a) =>
            MapS(s, x => x.StartsWith(ToS(a)) ? x[ToS(a).Length..] : x)
        );
        D1(T, "delete_suffix", (s, a) =>
            MapS(s, x => x.EndsWith(ToS(a)) ? x[..^ToS(a).Length] : x)
        );
        DN(T, "encoding", (s, b, a) => ((RClass)CObject.K["Encoding"].O).K["UTF_8"]);
        DN(T, "encode", (s, b, a) => DupV(s));
        DN(T, "unicode_normalize", (s, b, a) => V(ToS(s).Normalize()));
        DN(T, "scrub", (s, b, a) => V(ToS(s)));
        DN(T, "force_encoding", (s, b, a) => s);
        D0(T, "upto_", s => s);
        D0(T, "sum", s =>
        {
            long t = 0;
            foreach (var b in S(s).Sp)
                t += b;
            return t & 0xffff;
        });
    }

    static string Succ(string s)
    {
        if (s == "")
            return "";
        var c = s.ToCharArray();
        int i = c.Length - 1;
        for (; ; )
        {
            if (c[i] == 'z')
            {
                c[i] = 'a';
            }
            else if (c[i] == 'Z')
            {
                c[i] = 'A';
            }
            else if (c[i] == '9')
            {
                c[i] = '0';
            }
            else
            {
                c[i]++;
                return new string(c);
            }
            if (i == 0 || !char.IsLetterOrDigit(c[i - 1]))
            {
                var f = c[i] == '0' ? '1' : c[i];
                return new string(c)[..i] + f + new string(c)[i..];
            }
            i--;
        }
    }

    static void ArrB()
    {
        var A = CArray;
        RArray R(Value v) => (RArray)v.O;
        RArray W(Value v)
        {
            Fz(v.O);
            return R(v);
        }
        Value NA(IEnumerable<Value> e) => new RArray(e.ToArray());
        FN aref = (s, b, a) =>
        {
            var x = R(s);
            if (a.Length == 2)
            {
                long i = Int(a[0]),
                    n = Int(a[1]);
                if (i < 0)
                    i += x.L;
                if (i < 0 || i > x.L || n < 0)
                    return Nil;
                return new RArray(x.A[(int)i..(int)Math.Min(x.L, i + n)]);
            }
            if (a[0].O is RRange r)
                return Rng(r, x.L) is { } q ? new RArray(x.A[q.Item1..(q.Item1 + q.Item2)]) : Nil;
            return x.Get(Int(a[0]));
        };
        DN(A, "[]", aref);
        DN(A, "slice", aref);
        D1(A, "at", (s, a) => R(s).Get(Int(a)));
        DN(A, "[]=", (s, b, a) =>
        {
            var x = W(s);
            if (a.Length == 2 && a[0].O is not RRange)
            {
                x.Set(Int(a[0]), a[1]);
                return a[1];
            }
            long i,
                n;
            if (a.Length == 3)
            {
                i = Int(a[0]);
                n = Int(a[1]);
                if (i < 0)
                    i += x.L;
            }
            else
            {
                var q = Rng((RRange)a[0].O, x.L).Value;
                i = q.Item1;
                n = q.Item2;
            }
            while (x.L < i)
                x.Push(Nil);
            var l = x.Sp.ToArray().ToList();
            l.RemoveRange((int)i, (int)Math.Min(n, l.Count - i));
            l.InsertRange((int)i, a[^1].O is RArray y ? y.Sp.ToArray() : [a[^1]]);
            x.A = l.ToArray();
            x.L = l.Count;
            return a[^1];
        });
        DN(Sing(A), "new", (s, b, a) =>
        {
            if (a.Length > 0 && a[0].O is RArray q)
                return DupV(a[0]);
            var n = a.Length > 0 ? Int(a[0]) : 0;
            if (n < 0)
                throw Err(CArgumentError, "negative array size");
            var v = new Value[n];
            if (b != null)
                for (int i = 0; i < n; i++)
                    v[i] = Un(b.Call1(b.Self, null, (long)i));
            else
                Array.Fill(v, a.Length > 1 ? a[1] : Nil);
            return new RArray(v);
        });
        D1(A, "<<", (s, a) =>
        {
            W(s).Push(a);
            return s;
        });
        foreach (var n in new[] { "push", "append" })
            DN(A, n, (s, b, a) =>
            {
                var x = W(s);
                foreach (var v in a)
                    x.Push(v);
                return s;
            });
        DN(A, "pop", (s, b, a) =>
        {
            var x = W(s);
            if (a.Length > 0)
            {
                int n = (int)Math.Min(a[0].N, x.L);
                var r = new RArray(x.A[(x.L - n)..x.L]);
                x.L -= n;
                return r;
            }
            if (x.L == 0)
                return Nil;
            var v = x.A[--x.L];
            x.A[x.L] = default;
            return v;
        });
        DN(A, "shift", (s, b, a) =>
        {
            var x = W(s);
            if (a.Length > 0)
            {
                int n = (int)Math.Min(a[0].N, x.L);
                var r = new RArray(x.A[..n]);
                x.A = x.A[n..x.L];
                x.L -= n;
                return r;
            }
            if (x.L == 0)
                return Nil;
            var v = x.A[0];
            Array.Copy(x.A, 1, x.A, 0, --x.L);
            x.A[x.L] = default;
            return v;
        });
        foreach (var n in new[] { "unshift", "prepend" })
            DN(A, n, (s, b, a) =>
            {
                var x = W(s);
                x.A = [.. a, .. x.Sp];
                x.L = x.A.Length;
                return s;
            });
        DN(A, "insert", (s, b, a) =>
        {
            var x = W(s);
            var l = x.Sp.ToArray().ToList();
            int i = (int)a[0].N;
            if (i < 0)
                i += x.L + 1;
            l.InsertRange(i, a[1..]);
            x.A = l.ToArray();
            x.L = l.Count;
            return s;
        });
        foreach (var n in new[] { "length", "size" })
            D0(A, n, s => (long)R(s).L);
        D0(A, "empty?", s => R(s).L == 0);
        DN(A, "concat", (s, b, a) =>
        {
            var x = W(s);
            foreach (var y in a)
            foreach (var v in R(y).Sp.ToArray())
                x.Push(v);
            return s;
        });
        D1(A, "+", (s, a) =>
            a.O is RArray y
                ? new RArray([.. R(s).Sp, .. y.Sp])
                : throw Err(CTypeError, $"no implicit conversion of {Kind(a)} into Array")
        );
        D1(A, "-", (s, a) =>
        {
            var h = new HashSet<Value>(R(a).Sp.ToArray(), VCmp.I);
            return NA(R(s).Sp.ToArray().Where(v => !h.Contains(v)));
        });
        D1(A, "*", (s, a) =>
            a.O is RString
                ? Send(s, "join", a)
                : NA(Enumerable.Repeat(R(s).Sp.ToArray(), (int)a.N).SelectMany(x => x))
        );
        D1(A, "&", (s, a) => NA(R(s).Sp.ToArray().Intersect(R(a).Sp.ToArray(), VCmp.I)));
        D1(A, "|", (s, a) => NA(R(s).Sp.ToArray().Union(R(a).Sp.ToArray(), VCmp.I)));
        D1(A, "==", (s, a) => Eq(s, a));
        D1(A, "<=>", (s, a) => Cmp(s, a));
        D0(A, "to_a", s => s);
        D0(A, "to_ary", s => s);
        D0(A, "hash", s => (long)HashOf(s));
        foreach (var n in new[] { "inspect", "to_s" })
            D0(A, n, s => V(Inspect(s)));
        DN(A, "join", (s, b, a) =>
        {
            var o = new RString(new byte[32], 0);
            var sep = a.Length > 0 && !a[0].IsNil ? RS(a[0]).Sp.ToArray() : [];
            bool f = true;
            void go(RArray x)
            {
                foreach (var v in x.Sp)
                {
                    if (v.O is RArray y)
                    {
                        go(y);
                        continue;
                    }
                    if (!f)
                        o.Append(sep);
                    f = false;
                    if (v.O is RString q)
                        o.Append(q.Sp);
                    else
                        o.Append(Encoding.UTF8.GetBytes(ToS(v)));
                }
            }
            go(R(s));
            return o;
        });
        DN(A, "first", (s, b, a) =>
            a.Length == 0 ? R(s).Get(0) : new RArray(R(s).A[..(int)Math.Min(a[0].N, R(s).L)])
        );
        DN(A, "last", (s, b, a) =>
            a.Length == 0
                ? R(s).Get(-1)
                : new RArray(R(s).A[(int)Math.Max(0, R(s).L - a[0].N)..R(s).L])
        );
        D0(A, "reverse", s => NA(R(s).Sp.ToArray().Reverse()));
        D0(A, "reverse!", s =>
        {
            R(s).Sp.Reverse();
            return s;
        });
        foreach (var n in new[] { "include?", "member?" })
            D1(A, n, (s, a) =>
            {
                foreach (var v in R(s).Sp)
                    if (Eq(v, a))
                        return true;
                return false;
            });
        D0(A, "compact", s => NA(R(s).Sp.ToArray().Where(v => !v.IsNil)));
        DN(A, "flatten", (s, b, a) =>
        {
            var o = new RArray();
            void go(RArray x, long d)
            {
                foreach (var v in x.Sp)
                    if (v.O is RArray y && d != 0)
                        go(y, d - 1);
                    else
                        o.Push(v);
            }
            go(R(s), a.Length > 0 ? a[0].N : -1);
            return o;
        });
        D0(A, "__uniq", s => NA(R(s).Sp.ToArray().Distinct(VCmp.I)));
        D0(A, "__sort", s =>
        {
            var x = R(s).Sp.ToArray();
            if (x.All(v => v.O == null))
                Array.Sort(x, (p, q) => p.N.CompareTo(q.N));
            else
                x = Srt(x, CmpI);
            return new RArray(x);
        });
        DN(A, "__sortb", (s, b, a) =>
            new RArray(Srt(R(s).Sp.ToArray(), (p, q) =>
                {
                    var r = Un(b.Call2(b.Self, null, p, q));
                    return r.O == null
                        ? Math.Sign(r.N)
                        : throw Err(
                            CArgumentError,
                            $"comparison of {Kind(p)} with {Kind(q)} failed"
                        );
                }))
        );
        D1(A, "replace", (s, a) =>
        {
            var x = W(s);
            x.A = R(a).Sp.ToArray();
            x.L = x.A.Length;
            return s;
        });
        D0(A, "clear", s =>
        {
            W(s);
            R(s).A = [];
            R(s).L = 0;
            return s;
        });
        D1(A, "__trunc", (s, a) =>
        {
            R(s).L = (int)a.N;
            return s;
        });
        D1(A, "delete_at", (s, a) =>
        {
            var x = W(s);
            long i = a.N < 0 ? a.N + x.L : a.N;
            if (i < 0 || i >= x.L)
                return Nil;
            var v = x.A[i];
            Array.Copy(x.A, i + 1, x.A, i, x.L - i - 1);
            x.L--;
            return v;
        });
        D0(A, "transpose", s =>
        {
            var x = R(s);
            if (x.L == 0)
                return new RArray();
            return NA(
                Enumerable
                    .Range(0, R(x.A[0]).L)
                    .Select(i =>
                        (Value)new RArray(x.Sp.ToArray().Select(r => R(r).Get(i)).ToArray())
                    )
            );
        });
        DN(A, "product", (s, b, a) =>
        {
            IEnumerable<Value[]> r = R(s).Sp.ToArray().Select(v => new[] { v });
            foreach (var y in a)
                r = r.SelectMany(p => R(y).Sp.ToArray().Select(v => (Value[])[.. p, v])).ToList();
            return NA(r.Select(p => (Value)new RArray(p)));
        });
        DN(A, "rotate", (s, b, a) =>
        {
            var x = R(s);
            if (x.L == 0)
                return new RArray();
            int n = (int)(((a.Length > 0 ? a[0].N : 1) % x.L + x.L) % x.L);
            return new RArray([.. x.A[n..x.L], .. x.A[..n]]);
        });
        DN(A, "dig", (s, b, a) =>
        {
            var v = R(s).Get(a[0].N);
            return a.Length == 1 || v.IsNil ? v : Send(v, "dig", a[1..]);
        });
        D1(A, "take", (s, a) => new RArray(R(s).A[..(int)Math.Min(a.N, R(s).L)]));
        D1(A, "drop", (s, a) => new RArray(R(s).A[(int)Math.Min(a.N, R(s).L)..R(s).L]));
        D1(A, "__comb", (s, a) =>
        {
            var x = R(s).Sp.ToArray();
            var o = new List<Value>();
            void go(int i, Value[] c)
            {
                if (c.Length == a.N)
                {
                    o.Add(new RArray(c));
                    return;
                }
                for (int j = i; j < x.Length; j++)
                    go(j + 1, [.. c, x[j]]);
            }
            go(0, []);
            return NA(o);
        });
        D1(A, "__perm", (s, a) =>
        {
            var x = R(s).Sp.ToArray();
            var o = new List<Value>();
            void go(int[] c)
            {
                if (c.Length == a.N)
                {
                    o.Add(new RArray(c.Select(i => x[i]).ToArray()));
                    return;
                }
                for (int j = 0; j < x.Length; j++)
                    if (!c.Contains(j))
                        go([.. c, j]);
            }
            go([]);
            return NA(o);
        });
    }

    static Value[] Srt(Value[] x, Comparison<Value> c)
    {
        try
        {
            return x.Order(Comparer<Value>.Create(c)).ToArray();
        }
        catch (InvalidOperationException e) when (e.InnerException != null)
        {
            Rethrow(e.InnerException);
            return null;
        }
    }

    static void HashB()
    {
        var H = CHash;
        RHash R(Value v) => (RHash)v.O;
        RHash W(Value v)
        {
            Fz(v.O);
            return R(v);
        }
        DN(Sing(H), "new", (s, b, a) =>
            new RHash
            {
                Def = a.Length > 0 && a[0].O is not RHash { Count: 1 } ? a[0] : Nil,
                DefP = b,
            }
        );
        D1(H, "[]", (s, k) =>
        {
            var h = R(s);
            if (h.M.TryGetValue(k, out int i))
                return h.E[i].V;
            return h.DefP != null ? Un(h.DefP.Call2(h.DefP.Self, null, s, k)) : h.Def;
        });
        foreach (var n in new[] { "[]=", "store" })
            DN(H, n, (s, b, a) =>
            {
                W(s).Set(a[0], a[1]);
                return a[1];
            });
        foreach (var n in new[] { "key?", "has_key?", "include?", "member?" })
            D1(H, n, (s, a) => R(s).M.ContainsKey(a));
        foreach (var n in new[] { "size", "length", "count_" })
            D0(H, n, s => (long)R(s).Count);
        D0(H, "empty?", s => R(s).Count == 0);
        D0(H, "keys", s => new RArray(R(s).Items().Select(e => e.K).ToArray()));
        D0(H, "values", s => new RArray(R(s).Items().Select(e => e.V).ToArray()));
        D0(H, "to_a", s => new RArray(
            R(s).Items().Select(e => (Value)new RArray([e.K, e.V])).ToArray()
        ));
        D1(H, "__del", (s, a) => W(s).Del(a));
        foreach (var n in new[] { "inspect", "to_s" })
            D0(H, n, s => V(Inspect(s)));
        D1(H, "==", (s, a) => Eq(s, a));
        D0(H, "clear", s =>
        {
            var h = W(s);
            h.M.Clear();
            h.E.Clear();
            return s;
        });
        D1(H, "default=", (s, a) =>
        {
            R(s).Def = a;
            return a;
        });
        D0(H, "default", s => R(s).Def);
        D0(H, "__n", s => (long)R(s).E.Count);
        D1(H, "__k", (s, a) => R(s).E[(int)a.N].K);
        D1(H, "__v", (s, a) => R(s).E[(int)a.N].V);
        D1(H, "__live", (s, a) => R(s).E[(int)a.N].Live);
        D0(H, "compare_by_identity", s => s);
        DN(H, "dig", (s, b, a) =>
        {
            var v = Send(s, "[]", a[0]);
            return a.Length == 1 || v.IsNil ? v : Send(v, "dig", a[1..]);
        });
        D0(H, "shift", s =>
        {
            foreach (var (k, v) in R(s).Items())
            {
                R(s).Del(k);
                return new RArray([k, v]);
            }
            return Nil;
        });
        D0(H, "hash", s => (long)R(s).Count);
    }
}
