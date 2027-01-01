using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Boule.Loupe;

namespace Boule.Runtime;

public static partial class RT
{
    static void Mix(RClass into, Mixins list, RClass module)
    {
        lock (into.M)
            list.Add(module);
    }

    static void Include(RClass into, RClass module)
    {
        var (all, before) = (module.Ancestors(), into.Ancestors());
        var added = all.Any(before.Contains) ? [.. all.Except(before)] : all;
        lock (into.M)
        {
            into.Included = new(into.Included ?? []) { [module] = added };
            into.Inc.Add(module);
        }
    }

    static void Prepend(RClass into, RClass module)
    {
        var all = into.Ancestors();
        var above = into.Super?.Ancestors() ?? [];
        var own = all.AsSpan(Array.IndexOf(all, into))[..^above.Length].ToArray();
        lock (into.M)
        {
            if (into.Inc.Count > 0) // what is there already stays there
                into.Included = into.Inc.All.Distinct().ToDictionary(m => m, m => (into.Included?.GetValueOrDefault(m) ?? []).Union(m.Ancestors().Intersect(own)).ToArray());
            into.Pre.Add(module);
        }
    }

    static Value SetClassVisibility(Value module, Value[] names, Vis visibility)
    {
        var c = Sing(module);
        try
        {
            foreach (var x in names is [{ O: RArray list }] ? list.ToArray() : names)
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
    public static readonly StandardStream Out = new(StandardStream.Open(1), "<STDOUT>", System.Diagnostics.Debugger.IsAttached ? 0 : 65536)
    {
        Terminal = OperatingSystem.IsWindows() ? !Console.IsOutputRedirected : IsTerminal(1),
        SignalsUnread = true,
    };

    /// <summary>Ruby runs inside somebody else's program, which exit must not end.</summary>
    public static bool Embedded;

    public static Value Big(BigInteger v) =>
        v >= long.MinValue && v <= long.MaxValue ? new Value((long)v) : new RBig(v);

    internal static bool IsI(Value v) => v.O == null || v.O is RBig;

    internal static BigInteger BI(Value v) => v.O == null ? v.N : ((RBig)v.O).V;

    /// <summary>The digits of a number in any base, lowest first. A large number is split in half again and again.</summary>
    static RArray Digits(BigInteger x, BigInteger radix)
    {
        if (x < radix)
            return new RArray([Big(x)]);
        var digits = new RArray();
        if (x <= ulong.MaxValue)
        {
            ulong by = (ulong)radix;
            for (ulong rest = (ulong)x; rest != 0; rest /= by)
                digits.Push(Big(rest % by));
            return digits;
        }
        var powers = new List<BigInteger>(); // radix ** (2 ** i)
        for (var p = radix; p <= x; p *= p)
            powers.Add(p);
        Split(x, powers.Count - 1);
        while (digits.Count > 1 && digits.Get(-1) is { O: null, N: 0 })
            digits.TryPop(out _);
        return digits;

        // adds 2 ** (level + 1) digits
        void Split(BigInteger part, int level)
        {
            if (level < 0)
            {
                digits.Push(Big(part));
                return;
            }
            var high = BigInteger.DivRem(part, powers[level], out var low);
            Split(low, level - 1);
            Split(high, level - 1);
        }
    }

    internal static bool IsN(Value v) => IsI(v) || v.IsFlo;

    internal static double DD(Value v) =>
        v.O == null ? v.N
        : v.IsFlo ? v.D
        : v.O is RBig b ? (double)b.V
        : v.O is RObject && ClassOf(v).Is(CNumeric) ? KernelFloat(v)
        : throw Err(CTypeError, "can't convert " + Kind(v) + " into Float");

    internal static string Kind(Value v) =>
        v.IsNil ? "nil"
        : v.O == TrueO ? "true"
        : v.O == FalseO ? "false"
        : ClassOf(v).Real().Label;

    static Value Shift(Value a, long n) =>
        a.O == null && n <= 0 ? a.N >> (int)Math.Min(-n, 63)
        : n < -int.MaxValue ? BI(a) < 0 ? -1 : 0
        : n > int.MaxValue ? BI(a).IsZero ? 0 : throw Err(CRangeError, "shift width too big")
        : n >= 0 ? Big(BI(a) << (int)n)
        : Big(BI(a) >> (int)-n);

    static Value Shift(Value a, Value by, bool right)
    {
        if (by.O == null && by.N is > -int.MaxValue and < int.MaxValue)
            return Shift(a, right ? -by.N : by.N);
        if (by.IsNil)
            throw Err(CTypeError, "no implicit conversion of nil into Integer");
        var n = BI(ToInteger(by));
        return Shift(a, (long)BigInteger.Clamp(right ? -n : n, long.MinValue / 2, long.MaxValue / 2));
    }

    static BigInteger FDiv(BigInteger a, BigInteger b)
    {
        if (b.IsZero)
            throw Err(CZeroDiv, "divided by 0");
        var q = BigInteger.DivRem(a, b, out var r);
        return !r.IsZero && (r.Sign < 0) != (b.Sign < 0) ? q - 1 : q;
    }

    internal static (Value, Value) Coerced(Value a, Value b) => PairOf(Send(b, "coerce", a));

    static (Value, Value) PairOf(Value coerced) =>
        coerced.O is RArray { Count: 2 } pair
            ? (pair.Get(0), pair.Get(1))
            : throw Err(CTypeError, "coerce must return [x, y]");

    /// <summary>What coerce of the right operand makes of both, or null if it has no such method.</summary>
    static (Value, Value)? TryCoerced(Value a, Value b) =>
        !IsN(b) && CallIfAnswers(b, "coerce", a) is { } pair ? PairOf(pair) : null;

    /// <summary>For Integer and Float with something else on the right.</summary>
    static Value CompareCoerced(Value a, Value b)
    {
        if (IsN(b) || a.IsFlo && double.IsNaN(a.D) || CallIfAnswers(b, "coerce", a) is not { IsNil: false } pair)
            return Nil;
        var (x, y) = PairOf(pair);
        return Send(x, "<=>", y);
    }

    /// <summary>An operator of a number with an operand that has its own idea of numbers.</summary>
    internal static Value WithOther(string op, Value a, Value b)
    {
        var (x, y) = TryCoerced(a, b) ?? throw NotCoerced(a, b);
        return Send(x, op, y);
    }

    static RubyError NotCoerced(Value a, Value b) => Err(CTypeError, $"{Shown(b)} can't be coerced into {Kind(a)}");

    /// <summary>&, | and ^</summary>
    static Value BitOperator(string op, Value a, Value b)
    {
        if (IsI(b))
        {
            BigInteger x = BI(a),
                y = BI(b);
            return Big(op == "&" ? x & y : op == "|" ? x | y : x ^ y);
        }
        // Float has coerce, but not these operators
        var (left, right) = b.IsFlo ? throw NotCoerced(a, b) : TryCoerced(a, b) ?? throw NotCoerced(a, b);
        return CallIfAnswers(left, op, right) ?? throw NotCoerced(a, b);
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
        if (y > int.MaxValue || x.GetBitLength() * (long)y > int.MaxValue)
            throw Err(CArgumentError, "exponent is too large");
        // powers of two only need a shift
        int zeros = (int)BigInteger.TrailingZeroCount(x),
            power = (int)y;
        var odd = x >> zeros;
        return Big(odd.IsOne ? BigInteger.One << zeros * power : BigInteger.Pow(x, power));
    }

    /// <summary>pow with a modulus</summary>
    static Value IntPow(Value a, Value b, Value modulus)
    {
        if (!IsI(b))
            throw Err(CTypeError, "Integer#pow() 2nd argument not allowed unless a 1st argument is integer");
        BigInteger x = BI(a),
            y = BI(b);
        if (y.Sign < 0)
            throw Err(CRangeError, "Integer#pow() 1st argument cannot be negative when 2nd argument specified");
        if (!IsI(modulus))
            throw Err(CTypeError, "Integer#pow() 2nd argument not allowed unless all arguments are integers");
        if (x.IsZero && !y.IsZero)
            return 0L;
        var m = BI(modulus);
        if (m.IsZero)
            throw Err(CZeroDiv, "divided by 0");
        var rest = BigInteger.ModPow(x, y, m);
        // it has the sign of the modulus, as %
        return Big(!rest.IsZero && rest.Sign != m.Sign ? rest + m : rest);
    }

    /// <summary>The square root, rounded down.</summary>
    static BigInteger SquareRoot(BigInteger x)
    {
        if (x <= ulong.MaxValue)
        {
            ulong n = (ulong)x,
                root = (ulong)Math.Sqrt(n);
            while ((UInt128)root * root > n)
                root--;
            while ((UInt128)(root + 1) * (root + 1) <= n)
                root++;
            return root;
        }
        // starts with the root of the upper half, which is a little too large, and halves the error each time
        int half = (int)(x.GetBitLength() / 4);
        for (var r = SquareRoot(x >> 2 * half) + 1 << half; ; )
        {
            var next = r + x / r >> 1;
            if (next >= r)
                return r;
            r = next;
        }
    }

    /// <summary>An Integer in a base from 2 to 36.</summary>
    static RString IntegerText(Value v, int radix)
    {
        if (radix is < 2 or > 36)
            throw Err(CArgumentError, $"invalid radix {radix}");
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (radix == 10)
            return v.O == null ? RString.Digits(v.N) : AsciiStr(BI(v).ToString());
        if (v.O == null)
        {
            Span<char> text = stackalloc char[65];
            int at = text.Length;
            ulong rest = v.N < 0 ? 0 - (ulong)v.N : (ulong)v.N;
            do
                text[--at] = digits[(int)(rest % (uint)radix)];
            while ((rest /= (uint)radix) != 0);
            if (v.N < 0)
                text[--at] = '-';
            return AsciiStr(text[at..].ToString());
        }
        return AsciiStr(Radix.Write(BI(v), radix));
    }

    /// <summary>A Complex from its absolute value and its angle divided by pi, which is exact for quarters of a turn.</summary>
    static Value PolarPi(double size, double angle)
    {
        double whole = Math.Truncate(angle),
            part = angle - whole;
        Value real,
            imaginary;
        if (Math.Abs(part) == 0.5)
        {
            bool turned = whole / 2 != Math.Truncate(whole / 2);
            (real, imaginary) = (0.0, part < 0 != turned ? -size : size);
        }
        else
            (real, imaginary) = (size * Math.Cos(angle * Math.PI), size * Math.Sin(angle * Math.PI));
        return Send(CObject.K["Complex"], "__make", real, imaginary);
    }

    static Value Num(string op, Value a, Value b)
    {
        if (!IsN(b))
        {
            if (op == "*" && a.O == null && a.N is >= -(1L << 62) and < 1L << 62 && b.O is RObject && ClassOf(b).Real() == CObject.K["Complex"].O)
                return Send(b, op, a); // not with a Complex for a, whose 0i would count
            if (op is not ("<" or ">" or "<=" or ">="))
                return WithOther(op, a, b);
            return CallIfAnswers(b, "coerce", a) is { IsNil: false } pair
                && PairOf(pair) is var (x, y)
                && Send(x, op, y) is { IsNil: false } result
                ? result
                : throw Err(CArgumentError, $"comparison of {ClassOf(a).Real().Label} with {Shown(b)} failed");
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
        if (op is "<" or ">" or "<=" or ">=")
            return CompareMixed(a, b) is { } order
                && op switch
                {
                    "<" => order < 0,
                    ">" => order > 0,
                    "<=" => order <= 0,
                    _ => order >= 0,
                };
        double c = DD(a),
            d = DD(b);
        return op switch
        {
            "+" => c + d,
            "-" => c - d,
            "*" => c * d,
            "/" => c / d,
            "%" => FMod(c, d),
            "**" when c < 0 && d != Math.Floor(d) => PolarPi(Math.Pow(-c, d), d),
            "**" when a is { O: null, N: 0 } && double.IsNaN(d) => 0.0,
            "**" => Math.Pow(c, d),
            _ => throw new Exception(op),
        };
    }

    static RArray FloatDivMod(double x, double y)
    {
        if (y == 0)
            throw Err(CZeroDiv, "divided by 0");
        double rest = double.IsInfinity(y) && !double.IsInfinity(x) ? x : x % y,
            quotient = double.IsInfinity(x) && double.IsFinite(y) ? x : Math.Round((x - rest) / y, MidpointRounding.AwayFromZero);
        if (y * rest < 0)
            (rest, quotient) = (rest + y, quotient - 1);
        return new RArray([FloorOf(quotient), rest]);
    }

    static Value FloorOf(double x) => double.IsFinite(x) ? Big(new BigInteger(Math.Floor(x))) : throw Err(CFloatDomain, FloS(x));

    static double FMod(double a, double b)
    {
        if (b == 0)
            throw Err(CZeroDiv, "divided by 0");
        var r = a % b; // .NET gives a for an infinite b, as Ruby does
        return b * r < 0 ? r + b : r;
    }

    public static bool Eq(Value a, Value b)
    {
        if (a.O == b.O && (a.N == b.N) && !a.IsFlo)
            return true;
        if (HoldsNumber(a) && HoldsNumber(b))
            return a.O != b.O || a.IsFlo ? EqFlo(a, b) : a.N == b.N;
        if (IsN(a) && IsN(b))
        {
            if (IsI(a) && IsI(b))
                return BI(a) == BI(b);
            return CompareMixed(a, b) == 0;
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
            return p.Count == q.Count && Nested(p, q, 2, true, () => Whole(p, q, static (p, q) =>
                {
                    for (int i = 0; p.TryGet(i, out var x); i++)
                        if (!q.TryGet(i, out var y) || !Same(x, y) && !IsElement(x, y))
                            return false;
                    return p.Count == q.Count;
                }));
        }
        if (a.O is RHash h)
            return b.O is RHash k
                ? HashEq(h, k, false)
                : b.O is RObject && Responds(b, "to_hash") && Truthy(Send(b, "==", a));
        if (a.O is RRange r)
            return b.O is RRange s && IsElement(r.A, s.A) && IsElement(r.B, s.B) && r.Ex == s.Ex;
        if (a.O is RObject o && a.O is not RClass)
        {
            var m = ClassOf(a).Find("==");
            if (!IsFirst(m, CBasic))
                return Truthy(m.Traced().Call1(a, null, b));
        }
        return false;
    }

    /// <summary>Whether a class or module may have a method `hash` or `eql?` of its own. Seldom, and they are often keys.</summary>
    static bool classesCompare;

    public static bool Eql(Value a, Value b)
    {
        if (a.O == null || b.O == null)
            return a.O == b.O && a.N == b.N;
        if (a.IsFlo || b.IsFlo)
            return a.O == b.O && (a.D == b.D || a.N == b.N); // an identical NaN, too
        if (a.O == b.O)
            return true;
        if (a.O is RObject && (a.O is not RClass || classesCompare))
        {
            var m = ClassOf(a).Find("eql?");
            if (m == null) // undefined, or a BasicObject: method_missing may answer
                return Truthy(Send(a, "eql?", b));
            return !IsFirst(m, CKernel) && Truthy(m.Traced().Call1(a, null, b));
        }
        return Overridden(a.O, "eql?") is { } own
            ? Truthy(own.Call1(a, null, b))
            : BuiltinEql(a, b);
    }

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
        var m = o.Class.Find(n) ?? throw NoMethodErr($"undefined method '{n}' for {Desc(o)}", o, RSymbol.Get(n), []);
        return m.Owner == plain || IsFirst(m, CKernel) ? null : m.Traced();
    }

    static bool BuiltinEql(Value a, Value b)
    {
        if (a.O == b.O)
            return true;
        if (a.O is RArray or RHash)
            b = Plain(b);
        if (a.O is RArray p && b.O is RArray q)
            return p.Count == q.Count && Nested(p, q, 3, true, () => Whole(p, q, static (p, q) =>
                {
                    for (int i = 0; p.TryGet(i, out var x); i++)
                        if (!q.TryGet(i, out var y) || !Eql(x, y))
                            return false;
                    return p.Count == q.Count;
                }));
        if (a.O is RString s1 && b.O is RString s2)
            return StrEq(s1, s2);
        if (a.O is RHash h1 && b.O is RHash h2)
            return HashEq(h1, h2, true);
        if (a.O is RRange r1 && b.O is RRange r2)
            return Eql(r1.A, r2.A) && Eql(r1.B, r2.B) && r1.Ex == r2.Ex;
        if (a.O is Proc p1)
            return SameProc(p1, b);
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
            ? IntHash(AskNow(v, "hash", own))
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

    static int BytesHash(RString s) => s.HashOfBytes();

    static int ContainerHash(Value v)
    {
        Chk();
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
                h.Add(Whole(a, 0, static (a, _) => // HashOfElements has to give the same
                {
                    var h = new HashCode();
                    for (int i = 0; !hashCycle && a.TryGet(i, out var x); i++)
                        h.Add(HashOf(x));
                    return h.ToHashCode();
                }));
            else if (v.O is RStruct o)
            {
                h.Add(o.Class.Real());
                for (int i = 0; i < o.Count && !hashCycle; i++)
                    h.Add(HashOf(o.Slot(i).Get()));
            }
            else if (v.O is SetObj set)
            {
                int sum = 0; // the order of the elements does not matter
                foreach (var x in Elements(set.Items))
                    if (!hashCycle)
                        sum += HashCode.Combine(HashOf(x));
                h.Add(CSet);
                h.Add(sum);
            }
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

    static int BuiltinHash(Value v)
    {
        if (v.O is RString s)
            return BytesHash(s);
        if (v.O is RArray or RHash)
            return ContainerHash(v);
        if (v.O is RBig b)
            return b.V.GetHashCode();
        if (v.O is RRange r)
            return HashCode.Combine(HashOf(r.A), HashOf(r.B), r.Ex);
        if (v.O is Proc p)
            return HashOf(p);
        if (v.O is RObject && (v.O is not RClass || classesCompare))
        {
            var m = ClassOf(v).Find("hash");
            if (m == null) // a BasicObject
                return IntHash(Send(v, "hash"));
            if (!IsFirst(m, CKernel))
                return IntHash(AskNow(v, "hash", m));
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
        if (a >= 1e15 && a == Math.Floor(a) || a < 1e-4) // with a fraction, all digits are there anyway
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
        var r = AskNow(v, "to_s", Resolve(v, "to_s", true, false));
        return r.O is RString q ? q.ToString() : AnyS(v);
    }

    internal static string AnyS(Value v) =>
        v.O == null || v.IsFlo ? $"#<{ClassOf(v).Real().Label}>" : $"#<{ClassOf(v).Real().Label}:{AddressOf(v.O)}>";

    /// <summary>A name given as a String or Symbol.</summary>
    [CompiledCode(1)]
    public static string Str(Value v) =>
        v.O is RSymbol y ? y.Name
        : TryStr(v) is { } s ? NameText.Name(s)
        : throw Err(CTypeError, $"{Inspect(v)} is not a symbol nor a string");

    static RString RS(Value v) => ToStr(v);

    static long Int(Value v) => ToLong(v);

    static bool Ident(string s) =>
        s.Length > 0
        && !char.IsAsciiDigit(s[0])
        && s[..^1].All(IsNameChar)
        && (IsNameChar(s[^1]) || s[^1] is '?' or '!' or '=');

    static readonly HashSet<string> ops =
    [
        "`",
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
        "!~",
        "&",
        "|",
        "^",
        "~",
        "+@",
        "-@",
    ];

    /// <summary>As rb_sym_inspect: :name, or :"name" for what a program cannot write otherwise.</summary>
    static string InspectSymbol(RSymbol y) => IsWritable(y) ? ":" + y.Name : ":" + NameText.Name(InspectStr(SymStr(y)));

    /// <summary>A key of a Hash, as in {name: 1}.</summary>
    static string InspectKey(RSymbol y) =>
        (IsWritable(y) && y.Name[^1] != '=' && y.Name[0] is not ('@' or '$') && !ops.Contains(y.Name) ? y.Name : NameText.Name(InspectStr(SymStr(y)))) + ": ";

    static bool IsWritable(RSymbol y)
    {
        var s = y.Name;
        if (s == "" || y.Text != null && y.Text.Enc != (DefaultInternal ?? DefaultExternal))
            return false;
        bool ascii = System.Text.Ascii.IsValid(s);
        if (!ascii && (y.Text == null && (DefaultInternal ?? DefaultExternal) != REnc.Utf8 || !NameText.Shown(s).EnumerateRunes().All(c => Printable(c.Value))))
            return false;
        return s[0] switch
        {
            '$' => IsGlobalName(s.AsSpan(1)),
            '@' => IsName(s.AsSpan(s.StartsWith("@@") ? 2 : 1)),
            _ => ops.Contains(s) || IsName(s) || s[^1] is '?' or '!' or '=' && IsName(s.AsSpan(..^1)),
        };
    }

    static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or >= '\x80';

    static bool IsName(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty || char.IsAsciiDigit(s[0]))
            return false;
        foreach (char c in s)
            if (!IsNameChar(c))
                return false;
        return true;
    }

    /// <param name="s">Without the $.</param>
    static bool IsGlobalName(ReadOnlySpan<char> s) =>
        s switch
        {
            [] => false,
            [var c] when "~*$?!@/\\;,.=:<>\"&`'+0".Contains(c) => true,
            ['-', var c] => IsNameChar(c),
            [>= '1' and <= '9', ..] => !s.ContainsAnyExceptInRange('0', '9'),
            _ => IsName(s),
        };

    [CompiledCode(1)]
    public static Value SrcEnc(string name) => REnc.Find(name) ?? REnc.Utf8;

    static RClass[] hidesVariables = [];

    /// <summary>
    /// The instance variables beginning with @__ in the Ruby and C# files of Boule, for what CRuby keeps in C. Methods do not show them. Others that begin so are a
    /// program's own. HiddenVariablesTests looks for missing ones.
    /// </summary>
    static readonly HashSet<string> ownVariables =
    [
        .. (
            "address algorithm args asked at attributes b base begin block bt buf buffer bundle bytes calls cause certificate cipher ciphers code col critical d "
            + "default der destination_encoding destination_encoding_name end entries enums errno error_bytes error_char events extensions f facts family fed first "
            + "from given has_key hash i incomplete_input inner issuer iv_len key key_len kw lexer line m matchee max method min more msg n name now numeric o oid "
            + "options others out outer owed path private protocol public purpose r readagain_bytes reads receiver result revoked said serial server signature signo "
            + "size source source_encoding source_encoding_name started state status step steps stop stopped store subject suites tag tag_len tagged time tls to "
            + "trusted type unnamed unused value version without_end writes"
        ).Split(' '),
    ];

    static bool IsOwnVariable(string name) => name.StartsWith("@__") && ownVariables.Contains(name[3..]);

    /// <summary>Whether an object may have such variables: it is of a class of Boule or one derived from that, or has a module of Boule.</summary>
    static bool IsOfOwnClass(Value v) =>
        v.O is not (RString or RArray or RHash)
        && ClassOf(v)
            .Ancestors()
            .TakeWhile(c => c != CObject && c != CModule && c != CClass)
            .Any(c => c != CEnumerable && c != CComparable && IsOwnClass(c.IsSing ? c.Attached as RClass : c));

    static bool IsOwnClass(RClass c)
    {
        if (c?.Name == null || c.HasTemporaryName)
            return false;
        try
        {
            return ConstSourceLocation(CObject, V(c.Name), false).O is RArray place && (!place.TryGet(0, out var file) || IsInLibrary(Str(file)));
        }
        catch (RubyError)
        {
            return false; // the name is of a class that was there before
        }
    }

    /// <summary>Those that inspect shows, unless the object has a method for that.</summary>
    /// <param name="chosen">What instance_variables_to_inspect returned, or null for all.</param>
    static IEnumerable<(string Name, Value Value)> ShownVariables(Value s, RArray chosen)
    {
        bool hides = hidesVariables.Any(ClassOf(s).Is);
        return ((RObject)s.O).Variables().Where(x => x.Name.StartsWith('@') && !(hides && x.Name.StartsWith("@__"))
            && (chosen == null || chosen.ToArray().Any(y => y.O == RSymbol.Get(x.Name))));
    }

    /// <summary>What inspect returns, as rb_inspect. The result can have parts that are not UTF-8, see NameText.</summary>
    public static string Inspect(Value v) => Inspect(v, out _);

    /// <param name="enc">The encoding that a String with just this text has if it is all ASCII.</param>
    static string Inspect(Value v, out REnc enc)
    {
        if (ownInspect && ClassOf(v).Find("inspect") is var m && (m == null || !IsBuiltIn("inspect", m)))
        {
            Chk();
            return Inspected(v, m == null ? Send(v, "inspect") : AskNow(v, "inspect", m), out enc);
        }
        return BuiltinInspect(v, out enc);
    }

    /// <summary>What an inspect method has returned, with escapes for what the default encoding cannot show.</summary>
    static string Inspected(Value v, Value text, out REnc enc)
    {
        var s = StrOf(text);
        enc = s.Enc;
        var to = InspectEncoding;
        if (s.Ascii && enc.AsciiCompatible)
            return s.ToString();
        if (enc == to)
            return NameText.Name(s);
        enc = REnc.Ascii;
        return Escaped(s, to, false).ToString();
    }

    /// <summary>For the inspect methods of Array, Hash and Range.</summary>
    static RString InspectContainer(Value v)
    {
        var text = NameText.Text(BuiltinInspect(v, out var enc));
        if (text.Ascii)
            text.Enc = enc;
        return text;
    }

    /// <summary>The program defines inspect for a type whose text is otherwise made here without a call.</summary>
    static bool ownInspect;

    static bool HasBuiltinInspect(RClass c) =>
        c.IsMod || new[] { CArray, CHash, CString, CSymbol, CRange, CInteger, CFloat, CNil, CTrue, CFalse }.Any(c.Is);

    static string BuiltinInspect(Value v) => BuiltinInspect(v, out _);

    static string BuiltinInspect(Value v, out REnc enc)
    {
        Chk();
        // Structs, Sets and what Kernel#inspect shows notice by themselves that they are being inspected. An inspect that a program
        // defines has to do so on its own, as in CRuby.
        string whenRecursive = v.O switch
        {
            RArray { Count: > 0 } => "[...]",
            RHash { Count: > 0 } => "{...}",
            NetObject => $"#<{ClassOf(v).Real().Label} ...>",
            _ => null,
        };
        if (whenRecursive == null)
            return InspectParts(v, out enc);
        using var inspecting = new Inspecting(v.O);
        enc = REnc.Ascii;
        return inspecting.Already ? whenRecursive : InspectParts(v, out enc);
    }

    /// <summary>
    /// Marks an object as being inspected until it is disposed. The marks are where CRuby has them if the program made that Hash, because
    /// pp puts its own marks there: Thread.current[:__recursive_key__][:inspect].
    /// </summary>
    readonly struct Inspecting : IDisposable
    {
        /// <summary>Each Fiber has its own, as one can wait in an inspect, perhaps for ever.</summary>
        static HashSet<object> Own => (Containers ??= new()).Inspected ??= new(ReferenceEqualityComparer.Instance);

        readonly RBasic marked;
        readonly RHash shared;

        /// <summary>It was marked before, so it contains itself.</summary>
        public readonly bool Already;

        public Inspecting(RBasic o)
        {
            if (Shared() is { } hash)
            {
                shared = hash;
                Already = !hash.TryAdd(o, true);
            }
            else
                Already = !Own.Add(o);
            marked = Already ? null : o;
        }

        static RHash Shared() =>
            ThreadObj.Known?.FiberOrRoot.Local("__recursive_key__").O is RHash operations
            && operations.Try(RSymbol.Get("inspect"), out var marks)
            && marks.O is RHash { ById: true, Frozen: false } hash
                ? hash
                : null;

        /// <summary>For prelude.rb, which cannot dispose the struct.</summary>
        internal static void Leave(RBasic o)
        {
            Shared()?.TryDel(o, out _);
            Own.Remove(o);
        }

        public void Dispose()
        {
            if (marked == null)
                return;
            if (shared != null)
                shared.TryDel(marked, out _);
            else
                Own.Remove(marked);
        }
    }

    static string InspectParts(Value v, out REnc enc)
    {
        enc = REnc.Ascii;
        switch (v.O)
        {
            case RString s:
                var shown = InspectStr(s);
                enc = shown.Enc;
                return NameText.Name(shown);
            case RSymbol y:
                enc = IsWritable(y) ? y.Text?.Enc ?? (System.Text.Ascii.IsValid(y.Name) ? REnc.Ascii : REnc.Utf8) : InspectEncoding;
                return InspectSymbol(y);
            case RArray a:
            {
                // the first element decides about the encoding
                var parts = a.ToArray();
                var text = new StringBuilder("[");
                for (int i = 0; i < parts.Length; i++)
                    if (i == 0)
                        text.Append(Inspect(parts[0], out enc));
                    else
                        text.Append(", ").Append(Inspect(parts[i]));
                return text.Append(']').ToString();
            }
            case RHash h:
            {
                var text = new StringBuilder("{");
                foreach (var (k, x) in h.Items())
                {
                    bool first = text.Length == 1;
                    if (!first)
                        text.Append(", ");
                    REnc own;
                    if (k.O is RSymbol y)
                    {
                        own = SymStr(y).Enc;
                        text.Append(InspectKey(y));
                    }
                    else
                        text.Append(Inspect(k, out own)).Append(" => ");
                    if (first)
                        enc = own;
                    text.Append(Inspect(x));
                }
                return text.Append('}').ToString();
            }
            case RRange r:
                return (r.A.IsNil ? r.B.IsNil ? "nil" : "" : Inspect(r.A, out enc))
                    + (r.Ex ? "..." : "..")
                    + (r.B.IsNil ? r.A.IsNil ? "nil" : "" : Inspect(r.B));
        }
        if (v.IsNil)
            return "nil";
        if (v.O == null || v.IsFlo || v.O is RBig || v.O == TrueO || v.O == FalseO)
            return ToS(v);
        return Inspected(v, AskNow(v, "inspect", Resolve(v, "inspect", true, false)), out enc);
    }

    // Cmp consists of several methods because .NET optimises each for what a program does first. In one that begins with numbers, all
    // the rest of a single one would stay slow.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int CmpStrings(RString s, RString t)
    {
        (s, t) = RString.Together(s, t);
        int r = Math.Sign(s.Sp.SequenceCompareTo(t.Sp));
        // same bytes in incomparable encodings are ordered by encoding
        if (r == 0 && !StrEq(s, t))
            r = REnc.All.IndexOf(s.Enc) > REnc.All.IndexOf(t.Enc) ? 1 : -1;
        return r;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int CmpSymbols(RSymbol p, RSymbol q) =>
        p.Text == null && q.Text == null
            ? Math.Sign(string.CompareOrdinal(p.Name, q.Name))
            : CmpStrings(SymStr(p), SymStr(q));

    /// <summary>Boule's own &lt;=&gt; of numbers, Strings, Symbols and Arrays. Order is the one that also obeys those of the program.</summary>
    static Value Cmp(Value a, Value b)
    {
        if (HoldsNumber(a) && HoldsNumber(b))
        {
            if (a.O == b.O && a.O == null)
                return (long)a.N.CompareTo(b.N);
            double x = Dn(a),
                y = Dn(b);
            return x < y ? -1L
                : x > y ? 1L
                : x != y ? Nil
                : Math.Abs(x) < Precise ? 0L
                : (long)CompareEqual(a, b);
        }
        if (IsN(a) && IsN(b))
        {
            if (IsI(a) && IsI(b))
                return (long)Math.Sign(BI(a).CompareTo(BI(b)));
            return CompareMixed(a, b) is { } order ? (long)Math.Sign(order) : Nil;
        }
        if (IsN(a))
        {
            if (a.IsFlo && double.IsInfinity(a.D) && Responds(b, "infinite?"))
            {
                // another kind of infinity, such as Date::Infinity
                var infinite = Send(b, "infinite?");
                return Truthy(infinite) && BI(infinite).Sign == Math.Sign(a.D) ? 0L : (long)Math.Sign(a.D);
            }
            return CompareCoerced(a, b);
        }
        return CmpOthers(a, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Value CmpOthers(Value a, Value b)
    {
        if (a.O is RString s && b.O is RString t)
            return (long)CmpStrings(s, t);
        if (a.O is RSymbol p && b.O is RSymbol q)
            return (long)CmpSymbols(p, q);
        if (a.O is RArray c && Plain(b).O is RArray d)
            return c == d ? 0L : Nested(c, d, 1, (Value)(long)c.Count.CompareTo(d.Count), () => Whole(c, d, static (c, d) =>
            {
                for (int i = 0; c.TryGet(i, out var x) && d.TryGet(i, out var y); i++)
                {
                    var r = HoldsNumber(x) && !ownOrder ? Cmp(x, y) : Order(x, y);
                    if (r.O != null || r.N != 0)
                        return r;
                }
                return (Value)(long)c.Count.CompareTo(d.Count);
            }));
        return Eq(a, b) ? 0L : Nil;
    }

    /// <summary>
    /// What the method &lt;=&gt; of a says about b. Only a String or an Array can have a class of its own, and with another kind of value, their methods do more
    /// than compare.
    /// </summary>
    static Value Order(Value a, Value b)
    {
        if (!ownOrder)
        {
            if (HoldsNumber(a))
                return Cmp(a, b);
            if (a.O is RString s && b.O is RString t && s.Class == CString)
                return (long)CmpStrings(s, t);
            if (a.O is RSymbol || a.O is RArray c && c.Class == CArray && b.O is RArray)
                return CmpOthers(a, b);
            if (IsN(a))
                return Cmp(a, b);
        }
        return OrderByMethod(a, b);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Value OrderByMethod(Value a, Value b) =>
        ClassOf(a).Find("<=>") is not { } m ? Send(a, "<=>", b)
        : IsFirst(m, CKernel) ? Eq(a, b) ? 0L : Nil
        : m.Traced().Call1(a, null, b);

    /// <summary>The operations on two containers that are running, one in the other. More has those from the fifth on.</summary>
    internal sealed class RunningPairs
    {
        public const int Few = 4;
        public HashSet<object> Inspected;
        public int Depth;
        public readonly (object A, object B, int Op)[] First = new (object, object, int)[Few];
        public HashSet<(object, object, int)> More => field ??= new(PairCmp.I);
    }

    /// <summary>Each Fiber has its own.</summary>
    [ThreadStatic]
    internal static RunningPairs Containers;

    /// <summary>Runs an operation on two containers, unless it is running on them already. Few are nested deeply, so only those need a set for that.</summary>
    static T Nested<T>(object a, object b, int op, T whenRecursive, Func<T> body)
    {
        Chk();
        var running = Containers ??= new();
        int depth = running.Depth;
        var first = running.First;
        for (int i = 0; i < depth && i < first.Length; i++)
            if (first[i].A == a && first[i].B == b && first[i].Op == op)
                return whenRecursive;
        if (depth < first.Length)
            first[depth] = (a, b, op);
        running.Depth = depth + 1;
        try
        {
            return depth < first.Length ? body() : Guarded(a, b, op, whenRecursive, body);
        }
        finally
        {
            running.Depth = depth;
            if (depth < first.Length)
                first[depth] = default;
        }
    }

    /// <summary>Nested for an async operation.</summary>
    readonly struct Running : IDisposable
    {
        readonly RunningPairs pairs;
        readonly int depth;
        readonly (object A, object B, int Op) own;

        /// <summary>It is running on them already.</summary>
        public readonly bool Already;

        public Running(object a, object b, int op)
        {
            var now = Containers ??= new();
            var first = now.First;
            depth = now.Depth;
            for (int i = 0; i < depth && i < first.Length; i++)
                if (first[i].A == a && first[i].B == b && first[i].Op == op)
                    Already = true;
            own = (a, b, op);
            if (Already || depth >= first.Length && !now.More.Add(own))
            {
                Already = true;
                return;
            }
            if (depth < first.Length)
                first[depth] = own;
            now.Depth = depth + 1;
            pairs = now;
        }

        public void Dispose()
        {
            if (pairs == null)
                return;
            pairs.Depth = depth;
            if (depth < pairs.First.Length)
                pairs.First[depth] = default;
            else
                pairs.More.Remove(own);
        }
    }

    internal static int CmpI(Value a, Value b)
    {
        if (!ownOrder && !HoldsNumber(a))
        {
            // here and not only in Cmp, which is several calls away from comparing them
            if (a.O is RString s && b.O is RString t && s.Class == CString && s.Enc == t.Enc && !Threads)
                return Math.Sign(s.Sp.SequenceCompareTo(t.Sp));
            if (a.O is RSymbol p && b.O is RSymbol q)
                return CmpSymbols(p, q);
        }
        var r = Order(a, b);
        return r.O == null ? Math.Sign(r.N) : SortResult(r, a, b);
    }

    static string IvName(Value s, Value v) =>
        Str(v) is ['@', .. var name] n && PlainName(name)
            ? n
            : throw NameErr($"'{Str(v)}' is not allowed as an instance variable name", s, v);

    static bool Has(RObject o, string name)
    {
        int i = o.Shape.Find(name);
        return i >= 0 && (!o.Slot(i).IsNew || o.Settled.Find(name) >= 0);
    }

    [CompiledCode(1)]
    public static bool IvDef(Value s, string n) => s.O is RObject o ? Has(o, n) : OtherIv(s, all => all.ContainsKey(n));

    /// <summary>Asks for the instance variables of what is not an RObject, such as a String.</summary>
    static T OtherIv<T>(Value s, Func<Dictionary<string, Value>, T> ask)
    {
        if (s.O == null || !side.TryGetValue(s.O, out var all))
            return default;
        lock (all)
            return ask(all);
    }

    [CompiledCode(1)]
    public static bool GvDef(string n) => G.TryGetValue(n, out var variable) && variable.Defined;

    [CompiledCode(1)]
    public static Value MethName(Code h) => h.Name == null ? Nil : RSymbol.Get(h.Name);

    [CompiledCode(1)]
    public static bool IsNil(Value v) => v.IsNil;

    /// <summary>Conversions and checks for prelude.rb and the library. Only they can mention it, and a program can have a Primitive of its own.</summary>
    internal static RClass CPrimitive;

    /// <summary>Not for programs, so it is no part of the interface for compiled code.</summary>
    public static Value PrimitiveModule() => CPrimitive;

    internal static RClass Cl(string n, RClass s, bool m = false)
    {
        var c = new RClass(n, s, m);
        CObject.K[n] = c;
        return c;
    }

    /// <summary>A class of the standard library. If the program has already begun one of that name, that is the class, like in CRuby.</summary>
    internal static RClass LibraryClass(string n, RClass s) => OpenClassAt(new(CObject), true, null, n, new(s), true, false, null);

    internal static void D0(RClass c, string n, F0 f, [CallerMemberName] string by = null) => DefOwn(c, n, new Bi0(f), by);

    internal static void D1(RClass c, string n, F1 f, [CallerMemberName] string by = null) => DefOwn(c, n, new Bi1(f), by);

    internal static void DN(RClass c, string n, FN f, [CallerMemberName] string by = null) => DefOwn(c, n, new BiN(f), by);

    /// <summary>The operators of Integer and Float. Each has a function of its own, so that a backtrace can tell them apart: BuiltinFrames.</summary>
    static void DefineOperators()
    {
        D1(CInteger, "+", (s, a) => Num("+", s, a));
        D1(CInteger, "-", (s, a) => Num("-", s, a));
        D1(CInteger, "*", (s, a) => Num("*", s, a));
        D1(CInteger, "/", (s, a) => Num("/", s, a));
        D1(CInteger, "%", (s, a) => Num("%", s, a));
        D1(CInteger, "**", (s, a) => Num("**", s, a));
        D1(CInteger, "<", (s, a) => Num("<", s, a));
        D1(CInteger, ">", (s, a) => Num(">", s, a));
        D1(CInteger, "<=", (s, a) => Num("<=", s, a));
        D1(CInteger, ">=", (s, a) => Num(">=", s, a));
        D1(CInteger, "modulo", (s, a) => Num("%", s, a));
        D1(CInteger, "fdiv", (s, a) => FloatDiv(s, a));
        D1(CInteger, "divmod", (s, a) => DivMod(s, a));
        D1(CInteger, "div", (s, a) => Div(s, a));
        D1(CFloat, "+", (s, a) => Num("+", s, a));
        D1(CFloat, "-", (s, a) => Num("-", s, a));
        D1(CFloat, "*", (s, a) => Num("*", s, a));
        D1(CFloat, "/", (s, a) => Num("/", s, a));
        D1(CFloat, "%", (s, a) => Num("%", s, a));
        D1(CFloat, "**", (s, a) => Num("**", s, a));
        D1(CFloat, "<", (s, a) => Num("<", s, a));
        D1(CFloat, ">", (s, a) => Num(">", s, a));
        D1(CFloat, "<=", (s, a) => Num("<=", s, a));
        D1(CFloat, ">=", (s, a) => Num(">=", s, a));
        D1(CFloat, "modulo", (s, a) => Num("%", s, a));
        D1(CFloat, "fdiv", (s, a) => FloatDiv(s, a));
        D1(CFloat, "divmod", (s, a) => DivMod(s, a));
        D1(CFloat, "div", (s, a) => Div(s, a));
    }

    static Value FloatDiv(Value s, Value a) =>
            IsN(a) ? DD(s) / DD(a)
            : IsI(s) ? Send(WithOther("fdiv", s, a), "to_f")
            : WithOther("/", s, a);

    static Value DivMod(Value s, Value a) =>
            !IsN(a) ? WithOther("divmod", s, a)
            : IsI(s) && IsI(a) ? new RArray([Num("/", s, a), Num("%", s, a)])
            : FloatDivMod(DD(s), DD(a));

    static Value Div(Value s, Value a) =>
            !IsN(a) ? IsI(s) ? WithOther("div", s, a)
                : Truthy(Send(a, "==", 0L)) ? throw Err(CZeroDiv, "divided by 0")
                : Send(WithOther("/", s, a), "floor")
            : IsI(s) && IsI(a) ? Num("/", s, a)
            : DD(a) == 0 ? throw Err(CZeroDiv, "divided by 0")
            : FloorOf(DD(s) / DD(a));

    /// <summary>For the methods that are written in C#, also those of the standard library, which is loaded later.</summary>
    static void DefOwn(RClass c, string n, Code m, [CallerMemberName] string by = null)
    {
        Def(c, n, m);
        m.Internal = IsInternalName(n);
        BuiltinFrames.Add(m, by);
    }

    /// <summary>Names of methods that only Boule's own code calls start with __ and do not end so.</summary>
    static bool IsInternalName(string n) => n[0] == '_' && n.StartsWith("__", StringComparison.Ordinal) && !n.EndsWith("__", StringComparison.Ordinal);

    internal static Value V(string s) => NameText.Text(s);

    internal static RString Frozen(RString s)
    {
        s.Frozen = true;
        return s;
    }

    /// <summary>The method that alias, private and the like act on. Modules also see Object's methods.</summary>
    static Code FindForChange(RClass c, string n, bool undefining = false) =>
        c.Find(n) ?? (c.IsMod ? CObject.Find(n) : null) ?? throw NoMethodToChange(c, n, undefining);

    static RubyError NoMethodToChange(RClass c, string n, bool undefining = false) =>
        NameErr(
            $"undefined method '{n}' for {(c.IsMod ? "module" : "class")} '{Inspect(undefining && c is { IsSing: true, Attached: RClass own } ? own : c)}'",
            c,
            undefining ? V(n) : RSymbol.Get(n)
        );

    /// <summary>The name in a Symbol, a String or what has to_str, for something new. Other than Str it raises an error if the bytes are no text.</summary>
    static string AsName(Value name)
    {
        if (name.O is not RSymbol)
            name = ToSymbol(ToStr(name));
        return Str(name);
    }

    static void SetVisibility(RClass c, string n, Vis v)
    {
        // methods of prepended modules do not count; one that is undefined here hides those of the superclass
        bool own = c.Has(n, out var old);
        if (!own)
            old = c.FindAfter(c, n) ?? (c.IsMod ? CObject.Find(n) : null);
        if (old is null or Undef)
            throw NoMethodToChange(c, n);
        if (Booted)
            Changing(c);
        if (old.V == v)
            return;
        var m = old.Clone();
        m.V = v;
        m.Follows = preludeDone && (!own || old.Follows);
        if (old.Owner != c)
            m.CopiedFrom ??= old.Owner;
        m.Owner = c;
        if (c is Refinement r)
        {
            Refinements.NoteName(n);
            NoteRefinedOnLiterals(r, n);
        }
        if (n == "freeze")
            freezeDefined = true;
        c.M[n] = m;
        if (MayBeOnLiterals(c, n))
        {
            Invalidate(n); // or it finds the one from before
            LookForOwnOnLiterals(); // [1, 2].max is an error if max is private
        }
        if (hooked && old.Owner != c)
        {
            Invalidate(null);
            Tell(c, n, "added");
        }
    }

    static Value FreezeSelf(Value s)
    {
        if (s.O is RString { Locked: true })
            Fz(s.O);
        if (s.O is RString text)
            text.Freeze();
        else if (s.O != null)
            s.O.Frozen = true;
        if (s.O?.Class is { IsSing: true } own && own.Attached == s.O)
            own.Frozen = true;
        return s;
    }

    static Value Copied(Value from, RBasic to, bool clone, Value freeze)
    {
        CopySide(from.O, to);
        Finalizers.Copy(from.O, to);
        if (to is RString text)
            PackedPointers.Copy((RString)from.O, text);
        Initialize(to, from, clone, freeze);
        return to;
    }

    internal static Value DupV(Value v) => DupV(v, false, Nil);

    /// <summary>The names, as Symbols.</summary>
    internal static RArray InstanceVariables(Value v)
    {
        var names = v.O is RObject o ? o.Settled.Names : OtherIv(v, all => all.Keys.ToArray()) ?? [];
        bool? own = null;
        return new RArray([.. names.Where(n => n.StartsWith('@') && !n.StartsWith(MemberPrefix) && !(IsOwnVariable(n) && (own ??= IsOfOwnClass(v)))).Select(n => (Value)RSymbol.Get(n))]);
    }

    /// <param name="freeze">true, false or nil</param>
    internal static Value Clone(Value s, Value freeze)
    {
        var d = DupV(s, true, freeze);
        if (d.O == null || d.O == s.O)
            return freeze.O == FalseO && s.O is not (null or RClass)
                ? throw Err(CArgumentError, $"can't unfreeze {Named(s)}")
                : d;
        d.O.Frozen = freeze.IsNil ? s.O.Frozen && s.O is not RString { Locked: true } : Truthy(freeze);
        if (d.O.Class is { IsSing: true } single && single.Attached == d.O)
            single.Frozen = d.O.Frozen;
        return d;
    }

    /// <summary>For Rational and Complex, subclasses of Numeric, which are values like Integers: there are no copies of them.</summary>
    static bool IsPlainNumber(RClass c) => c.Name is "Rational" or "Complex";

    internal static Value DupV(Value v, bool clone, Value freeze)
    {
        switch (v.O)
        {
            case RString s:
                return Copied(v, new RString([]) { Class = s.Class.Real() }, clone, freeze);
            case RArray a:
                return Copied(v, new RArray { Class = a.Class.Real() }, clone, freeze);
            case RHash h:
                return Copied(v, new RHash { Class = h.Class.Real() }, clone, freeze);
            case RClass c:
                return CopyClass(c, clone, freeze);
            case RRange r:
                return Copied(v, new RRange(r.Class.Real()), clone, freeze);
            case Proc p:
                return Copied(v, CopyProc(p, p.Class.Real()), clone, freeze);
            case NetObject:
                throw Err(CTypeError, $"allocator undefined for {ClassOf(v).Real().Label}");
            case RObject o:
            {
                var c = o.Class.Real();
                if (c.Super == CNumeric && IsPlainNumber(c))
                    return v;
                var n = o switch
                {
                    IoObj => new IoObj(c, null),
                    TimeObj => new TimeObj(c),
                    RStruct => RStruct.New(c),
                    RandomObj r => r.Copy(c),
                    StatusObj r => new StatusObj(c) { Pid = r.Pid, Raw = r.Raw },
                    RRegexp r => new RRegexp(r.X)
                    {
                        Class = c, Source = r.Source, Enc = r.Enc, Options = r.Options, IsFixed = r.IsFixed, Frozen = false,
                    },
                    RMatch m => new RMatch(m, c),
                    BindObj b => MkBind(b.Variables.Env, b.Variables.Scope, b.Self, b.Home, b.Blk, b.File, b.Line),
                    MethodObj m => m.Copy(c),
                    _ => (RObject)AllocatorOf(c)?.Invoke(c) ?? RObject.New(c),
                };
                CopyVariables(o, n);
                Finalizers.Copy(o, n);
                Initialize(n, v, clone, freeze);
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
        CBasic.K["BasicObject"] = CBasic;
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
        CMethod = Cl("Method", CObject);
        CUnboundMethod = Cl("UnboundMethod", CObject);
        CFiber = Cl("Fiber", CObject);
        CException = Cl("Exception", CObject);
        Sing(CException); // now, so that the classes below inherit from it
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
        CMath.K["DomainError"] = new RClass("Math::DomainError", CStandardError);
        CRuntimeError = Cl("RuntimeError", CStandardError);
        CFrozenError = Cl("FrozenError", CRuntimeError);
        CLocalJump = Cl("LocalJumpError", CStandardError);
        D0(CLocalJump, "reason", s => IvAt(s, "@reason"));
        D0(CLocalJump, "exit_value", s => IvAt(s, "@exit_value"));
        CFiberError = Cl("FiberError", CStandardError);
        Cl("EOFError", Cl("IOError", CStandardError));
        CSyntaxError = Cl("SyntaxError", CScriptError);
        CLoadError = Cl("LoadError", CScriptError);
        CNoPat = Cl("NoMatchingPatternError", CStandardError);
        CNoPatKey = Cl("NoMatchingPatternKeyError", CNoPat);
        CBinding = Cl("Binding", CObject);
        Cl("EncodingError", CStandardError);
        Cl("SecurityError", CException);
        CNoMem = Cl("NoMemoryError", CException);
        Cl("Interrupt", Cl("SignalException", CException));
        BootEncoding();
        CPrimitive = new("Primitive", null, true);
        var prim = Sing(CPrimitive);
        D1(prim, "int", (s, a) => ToInteger(a));
        D1(prim, "long", (s, a) => ToLong(a));
        D1(prim, "str", (s, a) => ToStrItself(a));
        D1(prim, "try_str", (s, a) => TryStrItself(a) is { } x ? x : Nil);
        // for methods of several steps: the String with its contents of now, which the program must not get; to be told whether another
        // thread can change it meanwhile; and to replace its contents if nobody has
        D1(prim, "settled", (s, a) => a.O is RString text ? text.Settled : a);
        D1(prim, "shared?", (s, a) => ((RString)a.O).Settled != a.O);
        DA(prim, "replace_settled", 3, 3, (s, b, a) => ((RString)a[0].O).TryReplace((RString)a[1].O, (RString)a[2].O));
        DA(prim, "keep", 2, 2, (s, b, a) =>
        {
            if (a[1].IsNil)
                ((RString)a[0].O).KeepNoLonger();
            else
                ((RString)a[0].O).KeepFor((int)a[1].N);
            return Nil;
        });
        D1(prim, "pattern", (s, a) => PatternOf(a));
        D1(prim, "class_of", (s, a) => ClassOf(a).Real());
        DA(prim, "with_other", 3, 3, (s, b, a) => WithOther(Str(a[0]), a[1], a[2]));
        DA(prim, "coerced", 2, 2, (s, _, a) => TryCoerced(a[0], a[1]) is var (x, y) ? new RArray([x, y]) : throw NotCoerced(a[0], a[1]));
        DA(prim, "compare_coerced", 2, 2, (s, b, a) => CompareCoerced(a[0], a[1]));
        D1(prim, "half_mode", (s, a) => RSymbol.Get(HalfMode(a).ToString().ToLowerInvariant()));
        D1(prim, "text_or_regexp", (s, a) => a.O is RRegexp ? a : TryStrItself(a) ?? throw NoPattern(a));
        D1(prim, "ary", (s, a) => ToAry(a));
        D1(prim, "hash", (s, a) => ToHash(a));
        D1(prim, "try_ary", (s, a) => TryAry(a) is { } x ? x : Nil);
        D1(prim, "name", (s, a) => RSymbol.Get(Str(a)));
        DN(prim, "packed", (s, b, a) => new PackedBlock((Proc)a[0].O, Truthy(a[1])));
        DA(prim, "gathering", 2, 2, (s, b, a) => new GatheringBlock((Proc)a[0].O, (RArray)a[1].O));
        DA(prim, "summing", 2, 2, (s, b, a) => new Summing(a[0], Truthy(a[1])));
        D1(prim, "check_frozen", (s, a) =>
        {
            Fz(a.O);
            CheckWritable(a.O);
            return Nil;
        });
        D1(prim, "warn_of_unused_blocks", (s, a) =>
        {
            strictBlocks = Truthy(a);
            WatchBlocks();
            return Nil;
        });
        D1(prim, "write_warning", (s, a) =>
        {
            WriteWarning(a);
            return Nil;
        });
        D1(prim, "warn_with", (s, a) =>
        {
            var given = ((RArray)a.O).ToArray();
            WarnWith(given[0], given[1], (RArray)given[2].O, given[3]);
            return Nil;
        });
        D1(prim, "absent?", (s, a) => a.O == RArray.Absent.O);
        DA(prim, "match_for", 2, 2, (s, b, a) =>
        {
            if (CellHere(((Proc)a[0].O).Cell()).O is MatchCell cell)
                cell.Match = a[1].IsNil ? null : a[1].O;
            return Nil;
        });
        // Primitive.for_caller self, def x ...: a method that sets $~ or $_ of its caller. The compiler knows this call, too.
        DA(prim, "for_caller", 2, 2, (s, b, a) =>
        {
            var m = ((RClass)a[0].O).M[Str(a[1])];
            m.UsesMatch = m.TakesCell = true;
            return a[1];
        });
        DA(prim, "need_boundary", 2, 2, (s, b, a) =>
        {
            NeedBoundary(S(a[0]), a[1].N);
            return Nil;
        });
        D1(prim, "allocate", (s, a) => RObject.New((RClass)a.O));
        D1(prim, "need_ascii", (s, a) => NeedAscii(ToStr(a)));
        D1(prim, "check_exception_option", (s, a) => IsException(a));
        DN(prim, "convert", (s, b, a) => Converted(a[0], Str(a[1]), (RClass)a[2].O, a.Length < 4 || Truthy(a[3])));
        DN(prim, "integer_unless", (s, b, a) => IntegerUnless(a[0], Str(a[1])));
        D1(prim, "warn", (s, a) =>
        {
            Warn(ToS(a));
            return Nil;
        });
        D0(prim, "packed_gems", s => PackedGems.Added());
        D0(prim, "bundled_gems", s => new RString(BundledGems));
        D0(prim, "ignores_installed_gems", s => IgnoresInstalledGems);
        D0(prim, "program_directory", s => PackedGems.ProgramDirectory is { } d ? new RString(d) : Nil);
        DN(prim, "gem_in_use", (s, b, a) =>
        {
            GemDirectories.Add(Str(a[0]), Str(a[1]));
            return Nil;
        });
        D1(prim, "compile_ahead", (s, a) => (long)Host.CompileAhead([.. ((RArray)a.O).ToArray().Select(Str)]));
        DA(prim, "hide_libraries", 3, 3, (s, b, a) =>
        {
            HideLibraries([.. ((RArray)a[0].O).ToArray().Select(Str)], [.. ((RArray)a[1].O).ToArray().Select(Str)], a[2]);
            return Nil;
        });
        // for what several threads use without a lock: the order in which others see what this thread writes and reads
        D0(prim, "full_barrier", s =>
        {
            Interlocked.MemoryBarrier();
            return Nil;
        });
        D0(prim, "read_barrier", s =>
        {
            Volatile.ReadBarrier();
            return Nil;
        });
        D0(prim, "loads_extensions", s => LoadsExtensions);
        D1(prim, "load_library", (s, a) =>
        {
            LoadLibrary(Str(a));
            return Nil;
        });
        // for Etc on macOS
        DA(prim, "find_user", 2, 2, (s, b, a) => Users.Find(a[0], Truthy(a[1])));
        D1(prim, "all_users", (s, a) => Users.All(Truthy(a)));
        D0(prim, "temporary_directory", s => Users.TemporaryDirectory() is { } path ? new RString(path) : Nil);
        D1(prim, "value_of_file", (s, a) => ValueOf(Str(a)));
        // methods that CRuby implements once compare equal, although their enumerators know the name they were called by
        DA(prim, "same_methods", 2, -1, (s, b, a) =>
        {
            var c = (RClass)a[0].O;
            for (int i = 2; i < a.Length; i++)
                c.M[Str(a[i])].SameAs(c.M[Str(a[1])]);
            return Nil;
        });
        // Kernel#throw: does not return if there is a catch for the tag
        Def(prim, "throw_to", new ThrowToCatch());
        // classes of prelude.rb whose objects do not show their @__ variables in Kernel#inspect
        DN(prim, "hide_variables", (s, b, a) =>
        {
            hidesVariables = [.. a.Select(c => (RClass)c.O)];
            return Nil;
        });
        // enter_inspect says no if the object is being inspected already, otherwise leave_inspect has to follow
        D1(prim, "enter_inspect", (s, a) => !new Inspecting(a.O).Already);
        D1(prim, "leave_inspect", (s, a) =>
        {
            Inspecting.Leave(a.O);
            return Nil;
        });
        DA(prim, "answers?", 2, 2, (s, b, a) => Answers(a[0], ((RSymbol)a[1].O).Name));
        DA(prim, "same", 2, 2, (s, b, a) => Same(a[0], a[1])); // equal?, which an object can have of its own
        // whether == can say that it isn't equal to itself
        D1(prim, "own_equal?", (s, a) => a.O is RObject || a.IsFlo && double.IsNaN(a.D));
        DA(prim, "cmp", 3, 3, (s, b, a) => (long)SortResult(a[0], a[1], a[2]));
        DA(prim, "random", 2, 2, (s, b, a) => DrawBelow(a[1].N, a[0]));
        NilO.Class = CNil;
        TrueO.Class = CTrue;
        FalseO.Class = CFalse;
        FloatTag.Class = CFloat;
        Main = RObject.New(CObject, RObject.MostInside);
        CObject.K["TOPLEVEL_BINDING"] = MkBind(null, new Scope(), Main, new BodyCode(), null, "<main>", 1); // without the variables of the program, until the compiler adds them
        CFloat.K["INFINITY"] = double.PositiveInfinity;
        CFloat.K["NAN"] = BitConverter.UInt64BitsToDouble(0x7FF8000000000000); // .NET has one with a sign
        CFloat.K["EPSILON"] = Math.BitIncrement(1.0) - 1;
        CFloat.K["MAX"] = double.MaxValue;
        CFloat.K["MIN"] = 2.2250738585072014e-308;
        foreach (
            var (name, value) in new[]
            {
                ("RADIX", 2),
                ("MANT_DIG", 53),
                ("DIG", 15),
                ("MIN_EXP", -1021),
                ("MAX_EXP", 1024),
                ("MIN_10_EXP", -307),
                ("MAX_10_EXP", 308),
            }
        )
            CFloat.K[name] = (long)value;
        BootGlobals();
        DefineRubyConstants();
        CObject.K["ARGV"] = new RArray();
        var K = CKernel;
        var B = CBasic; // Kernel
        D0(B, "initialize", s => Nil);
        DN(B, "method_missing", (s, b, a) => throw Missing.Error(s, a[0], a[1..]));
        foreach (var n in new[] { "singleton_method_added", "singleton_method_removed", "singleton_method_undefined" })
            D1(B, n, (s, a) => Nil);
        foreach (var n in new[] { "method_missing", "singleton_method_added", "singleton_method_removed", "singleton_method_undefined" })
            B.M[n].V = Vis.Private;
        D1(B, "==", (s, a) => s.O == a.O && s.N == a.N);
        D1(B, "equal?", (s, a) => s.O == a.O && s.N == a.N);
        D1(B, "!=", (s, a) => !(s.O == null || !OwnEq && (s.O.Class == CString || s.O.Class == CSymbol || s.O.Class == CArray || s.O.Class == CHash || s.IsNil) ? Eq(s, a) : Truthy(Send(s, "==", a))));
        D0(B, "!", s => !Truthy(s));
        Def(B, "__send__", new Send());
        Def(B, "__send_public", new SendOfInject());
        TakeCellOfCaller(B, "__send_public");
        TakeCellOfCaller(B, "__send__");
        Def(B, "instance_exec", new InstanceExec());
        Def(B, "instance_eval", new InstanceEval());
        Def(K, "send", new Send());
        Def(K, "public_send", new PublicSend());
        TakeCellOfCaller(K, "send", "public_send");
        Def(K, "catch", new Catch());
        Def(K, "raise", new RaiseMethod());
        Also(K, "raise", "fail");
        D0(K, "class", s => ClassOf(s).Real());
        D0(K, "singleton_class", s => Sing(s));
        D0(K, "frozen?", s => s.O == null || IsFrozen(s.O));
        D0(K, "freeze", s => FreezeSelf(s));
        D0(CString, "freeze", s => FreezeSelf(s)); // of its own, as in CRuby: "a".freeze ignores a freeze that Object gets later
        D0(K, "nil?", s => s.IsNil);
        // objects that call this through super must not be asked for their own hash again
        D0(K, "hash", s => (long)(
            s.O is RObject
                ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.O)
                : HashOf(s)
        ));
        F0 id = s =>
            s.O == null ? Big((BigInteger)s.N * 2 + 1)
            : s.IsNil ? 4
            : s.O == TrueO ? 20
            : s.O == FalseO ? 0
            : s.IsFlo ? IdOf(s.D)
            : IdOf(s.O);
        D0(K, "object_id", id);
        D0(B, "__id__", id);
        D0(K, "to_s", s => V(AnyS(s)));
        D0(K, "itself", s => s);
        DN(K, "dup", (s, b, a) => DupV(s));
        DA(K, "clone", 0, 1, (s, b, a) =>
        {
            var opt = Options(ref a);
            var freeze = opt != null && opt.Try(RSymbol.Get("freeze"), out var f) ? f : Nil;
            if (!freeze.IsNil && freeze.O != TrueO && freeze.O != FalseO)
                throw Err(CArgumentError, $"unexpected value for freeze: {Named(freeze)}");
            return Clone(s, freeze);
        });
        D0(K, "inspect", s =>
        {
            if (s.O is not RObject o || o.Shape.Names.Length == 0)
                return V(AnyS(s));
            RArray list = null;
            if (ClassOf(s).Find("instance_variables_to_inspect") is { } choice && !IsFirst(choice, CKernel))
            {
                var chosen = AskNow(s, "instance_variables_to_inspect", choice);
                list = chosen.O as RArray;
                if (list == null && !chosen.IsNil)
                    throw Err(
                        CTypeError,
                        "Expected #instance_variables_to_inspect to return an Array or nil, but it returned " + ClassOf(chosen).Real().Label
                    );
            }
            using var inspecting = new Inspecting(o);
            if (inspecting.Already)
                return V(AnyS(s)[..^1] + " ...>");
            var shown = string.Join(", ", ShownVariables(s, list).Select(x => x.Name + "=" + Inspect(x.Value)));
            return V(AnyS(s)[..^1] + (shown == "" ? "" : " ") + shown + ">");
        });
        D0(K, "instance_variables_to_inspect", s => Nil);
        K.M["instance_variables_to_inspect"].V = Vis.Private;
        D1(K, "===", (s, a) => s.O is RObject ? Eq(s, a) : Same(s, a) || Truthy(Send(s, "==", a)));
        foreach (var c in new[] { CNil, CTrue, CFalse })
            Def(c, "===", K.M["==="].Clone());
        D1(CNil, "=~", (s, a) => Nil);
        D1(K, "eql?", (s, a) =>
            s.O is RObject ? Same(s, a)
            : s.IsFlo ? a.IsFlo && s.D == a.D // NaN isn't eql? to itself, but an element that is NaN is found
            : s.O == null || a.O == null || a.IsFlo ? Eql(s, a)
            : BuiltinEql(s, a)
        );
        D1(K, "<=>", (s, a) => Eq(s, a) ? 0L : Nil);
        static RClass Module(Value v) => v.O as RClass ?? throw Err(CTypeError, "class or module required");
        F1 isa = (s, a) => ClassOf(s).Is(Module(a));
        D1(K, "is_a?", isa);
        D1(K, "kind_of?", isa);
        D1(K, "instance_of?", (s, a) => ClassOf(s).Real() == Module(a));
        DefOwn(K, "respond_to?", new RespondTo((active, s, b, a) =>
        {
            var name = Str(a[0]);
            bool all = a.Length > 1 && Truthy(a[1]);
            return MethDefIn(s, name, all, active)
                || ClassOf(s).Find("respond_to_missing?") is { } m && Truthy(m.Traced().CallN(s, null, [RSymbol.Get(name), all]));
        }));
        D1(K, "instance_variable_get", (s, a) => IvAt(s, IvName(s, a)));
        DN(K, "instance_variable_set", (s, b, a) =>
        {
            IvSetSlow(new IvSite(IvName(s, a[0])), s, a[1]);
            return a[1];
        });
        D1(K, "instance_variable_defined?", (s, a) => IvDef(s, IvName(s, a)));
        D0(K, "instance_variables", s => InstanceVariables(s));
        DN(K, "define_singleton_method", (s, b, a) => DefineMethod(Sing(s), b, a));
        DN(K, "extend", (s, b, a) =>
            Mix(s, a, "extend_object", "extended", "Cannot extend object with refinement")
        );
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
        DA(K, "lambda", 0, 0, (s, b, a) =>
        {
            if (b == null)
                throw Err(CArgumentError, "tried to create Proc object without a block");
            if (b is { Lambda: false, Known: true })
                throw Err(CArgumentError, "the lambda method requires a literal block");
            b.Lambda = true;
            return b;
        });
        DA(K, "proc", 0, 0, (s, b, a) => b ?? throw Err(CArgumentError, "tried to create Proc object without a block"));
        InitFeatures();
        F1 lvg = (s, a) =>
        {
            var (e, f) = BLocal((BindObj)s.O, VariableOf(s, a));
            return f == null
                ? throw Err(CNameError, $"local variable '{Str(a)}' is not defined for {AnyS(s)}")
                : CapturedLocal.Slot(e, f).Get();
        };
        D1(CBinding, "local_variable_get", lvg);
        DN(CBinding, "local_variable_set", (s, b, a) =>
        {
            var name = VariableOf(s, a[0]);
            if (!CanBeVariable(name))
                throw Err(CNameError, $"wrong local variable name '{name}' for {AnyS(s)}");
            var binding = (BindObj)s.O;
            var (e, f) = BLocal(binding, name);
            if (f == null)
            {
                EvalB(NameText.Text(name + " = nil"), binding, "(eval)", 1, null, true);
                (e, f) = BLocal(binding, name);
            }
            CapturedLocal.Slot(e, f).Set(a[1]);
            return a[1];
        });
        D1(CBinding, "local_variable_defined?", (s, a) =>
            BLocal((BindObj)s.O, VariableOf(s, a)).Item2 != null
        );
        D0(CBinding, "receiver", s => ((BindObj)s.O).Self);
        D0(CBinding, "local_variables", s => Evaluate([], (BindObj)s.O, "local_variables"));
        DA(CBinding, "eval", 1, 3, (s, b, a) => Un(Evaluate([a[0], s, .. a[1..]], MkBind(s), "eval", "Binding#eval")));
        InFiber(CBinding, "eval", async (s, b, a) => Un(await EvaluateAsync([a[0], s, .. a[1..]], MkBind(s), "Binding#eval")));
        // it and _1, which are not variables. Only those of the block itself
        static string ParameterOf(Value v) =>
            Str(v) is ("it" or ['_', >= '1' and <= '9']) and var name ? name : throw Err(CNameError, $"'{Str(v)}' is not an implicit parameter");
        static bool HasParameter(Value s, string name) => ((BindObj)s.O).S is var scope && scope.IsImplicit(name) && scope.Names.Contains(name);
        D0(CBinding, "implicit_parameters", s =>
            new RArray(((BindObj)s.O).S.Names.Where(((BindObj)s.O).S.IsImplicit).Select(n => (Value)RSymbol.Get(n)).ToArray()));
        D1(CBinding, "implicit_parameter_defined?", (s, a) => HasParameter(s, ParameterOf(a)));
        D1(CBinding, "implicit_parameter_get", (s, a) =>
        {
            var name = ParameterOf(a);
            var (e, f) = HasParameter(s, name) ? BLocal((BindObj)s.O, name, true) : default;
            return f == null
                ? throw Err(CNameError, $"implicit parameter '{name}' is not defined for {AnyS(s)}")
                : CapturedLocal.Slot(e, f).Get();
        });
        D0(CBinding, "source_location", s =>
            new RArray([new RString(((BindObj)s.O).File), (long)((BindObj)s.O).Line]));
        DefineEval();
        BootErrno();
        BootFile();
        BootDir();
        BootTime();
        FN format = (s, b, a) => Format.Run(ToStr(a[0]), a[1..]);
        DA(K, "format", 1, -1, format);
        DA(K, "sprintf", 1, -1, format);
        // Integer(x, base = 0, exception: true), Float(x, exception: true)
        static bool RaisesErrors(RHash opt)
        {
            if (opt == null)
                return true;
            if (opt.Count == 1 && opt.Try(RSymbol.Get("exception"), out var only))
                return IsException(only);
            var unknown = opt.Keys().Where(k => k.O != RSymbol.Get("exception")).Select(Inspect).ToArray();
            if (unknown.Length > 0)
                throw Err(CArgumentError, $"unknown keyword{(unknown.Length > 1 ? "s" : "")}: {string.Join(", ", unknown)}");
            return !opt.Try(RSymbol.Get("exception"), out var x) || IsException(x);
        }
        static Value Quietly(RHash opt, Value from, Func<Value> f, params string[] conversions)
        {
            if (RaisesErrors(opt))
                return f();
            // CRuby has no `raise` event for these errors. One from a conversion method of the program has one
            bool before = hidesRaises;
            hidesRaises |= from.O is not RObject || conversions.Length > 0 && !conversions.Any(name => Responds(from, name));
            try
            {
                return f();
            }
            catch (RubyError e) when (e.Exc.Class.Is(CStandardError))
            {
                return Nil;
            }
            finally
            {
                hidesRaises = before;
            }
        }
        FrameInfo kernelInteger = new(FrameInfo.Prelude, "Kernel#Integer", null);
        DA(K, "Integer", 1, 3, (s, b, a) =>
        {
            if (a is [{ O: RString }]) // the common case, also in `Integer(x) rescue nil`
            {
                var text = ToStr(a[0]);
                return ParseInteger(text, 0, true) ?? Fail(Err(CArgumentError, $"invalid value for Integer(): {InspectStr(text)}"), kernelInteger);
            }
            var opt = a.Length > 1 ? Options(ref a) : null;
            // errors of the radix come even with exception: false
            long radix = a.Length < 2 ? 0 : ToLong(a[1]);
            if (a[0].O is RString || a.Length > 1 && Responds(a[0], "to_str"))
                CheckRadix();
            else if (radix == 0 && a.Length == 2)
                a = [a[0]]; // as without one
            return Quietly(opt, a[0], () =>
            {
                if (a.Length < 2)
                    return KernelInteger(a[0]);
                var t = TryStr(a[0])
                    ?? throw Err(CArgumentError, "base specified for non string value");
                CheckRadix();
                return ParseInteger(t, (int)radix, true)
                    ?? throw Err(CArgumentError, $"invalid value for Integer(): {InspectStr(t)}");
            }, "to_int", "to_i");

            void CheckRadix()
            {
                if (radix == 1 || radix is > 36 or < -36)
                    throw Err(CArgumentError, $"invalid radix {(radix < 0 ? -radix : radix)}");
            }
        });
        DA(K, "Float", 1, 2, (s, b, a) =>
        {
            var opt = a.Length > 1 ? Options(ref a) : null;
            return Quietly(opt, a[0], () => KernelFloat(a[0]));
        });
        D1(K, "String", (s, a) =>
            TryStrItself(a) ?? (a.O is not RObject ? StrOf(a) : TryConvert<RString>(a, "to_s", "String", nilFits: false) ?? throw Err(CTypeError, $"can't convert {ClassOf(a).Real().Label} into String")));
        D1(K, "Array", (s, a) => TryAry(a) ?? ToA(a));
        D1(K, "Hash", (s, a) =>
            a.IsNil || a.O is RArray { Count: 0 }
                ? new RHash()
            : ClassOf(a).Is(CHash)
                ? a // also a .NET dictionary, which to_hash copies
                : TryConvert<RHash>(a, "to_hash", "Hash") ?? throw Err(CTypeError, $"can't convert {ClassOf(a).Real().Label} into Hash"));
        DN(K, "test", (s, b, a) => TestFile(a));
        Cl("Process", null, true);
        BootClocks();
        BootProcess();
        BootSignals();
        BootObjectSpace();
        // Module/Class
        var M = CModule;
        Def(CClass, "new", new New());
        D0(CClass, "allocate", s => Alloc((RClass)s.O));
        Def(Sing(CModule), "allocate", new Undef());
        D0(Sing(CClass), "allocate", s => Alloc((RClass)s.O));
        D0(CClass, "subclasses", s => new RArray(((RClass)s.O).Subclasses().Select(c => (Value)c).ToArray()));
        D0(CClass, "attached_object", s =>
            ((RClass)s.O) is { IsSing: true } c ? new Value(c.Attached) : throw Err(CTypeError, $"'{Inspect(s)}' is not a singleton class")
        );
        D0(CClass, "superclass", s =>
        {
            var c = ((RClass)s.O).Super;
            return c != null ? c
                : s.O == CBasic ? Nil
                : throw Err(CTypeError, "uninitialized class");
        });
        DN(Sing(CClass), "new", (s, b, a) =>
        {
            if (a.Length > 0 && a[0].O is not RClass { IsMod: false })
                throw Err(CTypeError, $"superclass must be an instance of Class (given {Desc(a[0], true)})");
            if (((RClass)s.O).IsSing)
                throw Err(CTypeError, "can't create instance of singleton class");
            var c = NewClass(null, a.Length > 0 ? (RClass)a[0].O : CObject, false);
            Inherited(c);
            if (b != null)
                ClsEval(c, b);
            return c;
        });
        DefOwn(Sing(CModule), "new", new PassesOn((s, b, a) =>
        {
            var c = new RClass(null, null, true);
            if (s.O != CModule)
                c.Class = (RClass)s.O;
            if (ClassOf(c).Find("initialize") is { } own && own.Owner != CModule)
                own.CallN(c, b, a);
            else
                Prepare(c, b, a);
            return c;
        }));
        static Value Prepare(Value s, Proc b, Value[] a)
        {
            if (a.Length > 0)
                throw ArgErr(a.Length, 0);
            if (b != null)
                ClsEval((RClass)s.O, b);
            return Nil;
        }
        DN(M, "initialize", Prepare);
        D0(M, "name", s => ((RClass)s.O).NameValue);
        F0 cs = s => V(((RClass)s.O).Label);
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
        DefineMixing();
        D1(M, "<=>", (s, a) =>
            s.O == a.O ? 0
            : a.O is not RClass other ? Nil
            : ((RClass)s.O).Is(other) ? -1
            : other.Is((RClass)s.O) ? 1
            : Nil
        );
        D1(M, "include?", (s, a) =>
        {
            OnlyModule(a);
            return s.O != a.O && ((RClass)s.O).Is((RClass)a.O);
        });
        DefineAttributes();
        DA(M, "define_method", 1, 2, (s, b, a) => DefineMethod((RClass)s.O, b, a));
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
                if (a.Length == 0)
                    c.VisibilityCalled = n;
                foreach (var x in a)
                foreach (var y in ToA(x).ToArray())
                {
                    SetVisibility(c, Str(y), v);
                    Invalidate(Str(y));
                }
                return a.Length == 0 ? Nil : a.Length == 1 ? a[0] : new RArray(a);
            });
        foreach (var n in new[] { "private", "public", "protected" })
            M.M[n].V = Vis.Private;
        DN(Sing(CModule), "nesting", (s, b, a) => new RArray());
        DefOwn(M, "module_exec", new PassesOn((s, b, a) => InClass((RClass)s.O, b ?? throw Err(CLocalJump, "no block given"), a)));
        DefineRefinements();
        DN(CObject, "private", (s, b, a) => Nil);
        CObject.M["private"].Owner = CObject;
        CObject.M.Remove("private");
        DN(M, "private_class_method", (s, b, a) => SetClassVisibility(s, a, Vis.Private));
        DN(M, "public_class_method", (s, b, a) => SetClassVisibility(s, a, Vis.Public));
        DN(M, "module_function", (s, b, a) =>
        {
            if (s.O is not RClass { IsMod: true })
                throw Err(CTypeError, "module_function must be called for modules");
            if (a.Length == 0)
                ((RClass)s.O).VisibilityCalled = "module_function";
            foreach (var x in a is [{ O: RArray list }] ? list.ToArray() : a)
            {
                ModuleFunction((RClass)s.O, Str(x));
                if (((RClass)s.O).Find(Str(x))?.Origin is { } made)
                    aliased.TryAdd(made, made); // no warning if one of the two is defined again
            }
            Invalidate(null);
            return a.Length == 0 ? Nil : a.Length == 1 ? a[0] : new RArray(a);
        });
        M.M["module_function"].V = Vis.Private;
        Def(CClass, "module_function", new Undef());
        // its own methods, so that `pp` and others that ask who defines `inspect` see them
        D0(Sing(Main), "to_s", s => V("main"));
        Alias(Sing(Main), "inspect", "to_s");
        DN(Sing(Main), "include", (s, b, a) => Send(CObject, "include", a));
        DN(Sing(Main), "public", (s, b, a) => Send(CObject, "public", a));
        DN(Sing(Main), "private", (s, b, a) => Send(CObject, "private", a));
        DN(Sing(Main), "define_method", (s, b, a) => DefineMethod(CObject, b, a));
        DA(M, "alias_method", 2, 2, (s, b, a) =>
        {
            var name = AsName(a[0]);
            Alias((RClass)s.O, name, Str(a[1]));
            return RSymbol.Get(name);
        });
        DN(M, "remove_method", (s, b, a) =>
        {
            foreach (var x in a)
            {
                RemoveMethod((RClass)s.O, Str(x));
            }
            return s;
        });
        DN(M, "undef_method", (s, b, a) =>
        {
            foreach (var x in a)
                Undefine((RClass)s.O, Str(x));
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
        DA(M, "const_defined?", 1, 2, (s, b, a) => ConstDefined((RClass)s.O, a[0], a.Length < 2 || Truthy(a[1])));
        D0(M, "hash", s => (long)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s.O));
        foreach (var n in new[] { "class_eval", "module_eval" })
            DefOwn(M, n, new Scoped(0, 3, (active, s, b, a) =>
                b == null ? EvalIn(s, (RClass)s.O, a, active)
                : a.Length > 0 ? throw ArgErr(a.Length, 0)
                : ClsEval((RClass)s.O, b)
            ) { RunsCode = true });
        DefOwn(M, "class_exec", new PassesOn((s, b, a) => InClass((RClass)s.O, b ?? throw Err(CLocalJump, "no block given"), a)));
        // Exception
        var X = CException;
        DA(X, "initialize", 0, 1, (s, b, a) =>
        {
            IvPut((RObject)s.O, "@__msg", a.Length > 0 ? a[0] : Nil);
            return s;
        });
        D0(X, "message", s => Send(s, "to_s"));
        D0(X, "to_s", s => IvAt((RObject)s.O, "@__msg") is { O: RString } text ? text : V(ExcMsg((RObject)s.O)));
        DN(Sing(X), "exception", (s, b, a) => Send(s, "new", a));
        D0(X, "inspect", s =>
        {
            var text = StrOf(Send(s, "to_s"));
            var name = ClassOf(s).Real().Label;
            if (text.L == 0)
                return V(name);
            return text.Sp.Contains((byte)'\n') ? Concat(new($"#<{name}:"), InspectStr(text), new(">")) : Concat(new($"#<{name}: "), text, new(">"));
        });
        D0(X, "cause", s => CauseOf((RObject)s.O) ?? Nil);
        D1(X, "==", (s, a) =>
        {
            if (s.O == a.O)
                return true;
            if (ClassOf(a).Real() != ClassOf(s).Real())
            {
                // such as a delegator of an exception
                try
                {
                    if (!Responds(a, "exception"))
                        return false;
                    a = Send(a, "exception");
                }
                catch (RubyError)
                {
                    return false;
                }
                if (s.O == a.O)
                    return true;
                if (ClassOf(a).Real() != ClassOf(s).Real())
                    return false;
            }
            return Eq(Send(s, "message"), Send(a, "message")) && Eq(Send(s, "backtrace"), Send(a, "backtrace"));
        });
        DA(X, "exception", 0, 1, (s, b, a) =>
        {
            if (a.Length == 0 || a[0].O == s.O)
                return s;
            var copy = s.O is NetObject ? (RObject)s.O : (RObject)Send(s, "clone").O;
            IvPut(copy, "@__msg", a[0]);
            return copy;
        });
        // Numeric
        DefineOperators();
        foreach (var c in new[] { CInteger, CFloat })
        {
            D1(c, "==", (s, a) => IsN(a) ? Eq(s, a) : a.O is RObject && Truthy(Send(a, "==", s)));
            D1(c, "===", (s, a) => Eq(s, a));
            D1(c, "<=>", (s, a) => Cmp(s, a));
            D0(c, "-@", s => s.IsFlo ? -s.D : Num("-", 0L, s));
            D0(c, "+@", s => s);
            D0(c, "to_f", s => DD(s));
            D0(c, "abs", s => s.IsFlo ? Math.Abs(s.D) : Big(BigInteger.Abs(BI(s))));
            Also(c, "abs", "magnitude");
            D0(c, "zero?", s => DD(s) == 0);
            D0(c, "positive?", s => DD(s) > 0);
            D0(c, "negative?", s => DD(s) < 0);
            D1(c, "coerce", (s, a) =>
                IsI(s) && IsI(a) ? new RArray([a, s]) : new RArray([Send(s, "Float", a), DD(s)])
            );
            D0(c, "integer?", s => IsI(s));
            D0(c, "finite?", s => IsI(s) || double.IsFinite(s.D));
        }
        var N = CInteger;
        DA(N, "to_s", 0, 1, (s, b, a) => IntegerText(s, a.Length == 0 ? 10 : ToInt(a[0])));
        Also(N, "to_s", "inspect");
        foreach (var n in new[] { "to_i", "to_int", "ord" })
            Def(N, n, new Bi0(s => s).Apart());
        DA(N, "chr", 0, 1, (s, b, a) =>
        {
            var v = BI(s);
            if (v.Sign < 0 || v > uint.MaxValue)
                throw Err(
                    CRangeError,
                    BigInteger.Abs(v) < 1L << 62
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
        D1(N, "&", (s, a) => BitOperator("&", s, a));
        D1(N, "|", (s, a) => BitOperator("|", s, a));
        D1(N, "^", (s, a) => BitOperator("^", s, a));
        D1(N, "<<", (s, a) => Shift(s, a, false));
        D1(N, ">>", (s, a) => Shift(s, a, true));
        Def(N, "[]", new Bits());
        static BigInteger Whole(Value v) => IsI(v) ? BI(v) : throw Err(CTypeError, "not an integer");
        D1(N, "gcd", (s, a) => Big(BigInteger.GreatestCommonDivisor(BI(s), Whole(a))));
        D1(N, "lcm", (s, a) =>
            Whole(a).IsZero || BI(s).IsZero ? 0L : Big(BigInteger.Abs(BI(s) * BI(a)) / BigInteger.GreatestCommonDivisor(BI(s), BI(a)))
        );
        D0(N, "bit_length", s => (long)BI(s).GetBitLength());
        DA(N, "digits", 0, 1, (s, b, a) =>
        {
            var x = BI(s);
            var radix = a.Length == 0 ? 10 : BI(ToInteger(a[0]));
            if (radix.Sign < 0)
                throw Err(CArgumentError, "negative radix");
            if (radix < 2)
                throw Err(CArgumentError, $"invalid radix {radix}");
            if (x.Sign < 0)
                throw Err((RClass)CMath.K["DomainError"].O, "out of domain");
            return Digits(x, radix);
        });
        // of a C long, which is small on Windows
        long small = OperatingSystem.IsWindows() ? 4 : 8;
        D0(N, "size", s =>
            s.O is RBig ? Math.Max(8, BigInteger.Abs(BI(s)).GetBitLength() + 7 >> 3)
            : s.N is >= -(1 << 30) and < 1 << 30 ? small
            : 8
        );
        DA(N, "pow", 1, 2, (s, b, a) => a.Length == 1 ? Num("**", s, a[0]) : IntPow(s, a[0], a[1]));
        D1(Sing(N), "sqrt", (s, a) =>
        {
            var x = a.IsNil ? throw NoConversion(a, "Integer") : BI(ToInteger(a));
            return x.Sign < 0
                ? throw Err((RClass)CMath.K["DomainError"].O, "Numerical argument is out of domain - \"isqrt\"")
                : Big(SquareRoot(x));
        });
        var F = CFloat;
        D0(F, "to_s", s => AsciiStr(FloS(s.D)));
        Also(F, "to_s", "inspect");
        Also(F, "fdiv", "quo");
        // Rational and Complex have their own; objects of a program's classes are equal if == says so and both are such objects
        D1(CNumeric, "eql?", (s, a) =>
            s.O is RObject && !IsN(s) ? a.O is RObject and not RClass && !IsN(a) && Eq(s, a)
                : s.IsFlo ? a.IsFlo && s.D == a.D
                : Eql(s, a));
        F0 toi = s =>
            double.IsFinite(s.D) ? Big(new BigInteger(s.D)) : throw Err(CFloatDomain, FloS(s.D));
        D0(F, "to_i", toi);
        D0(F, "to_int", toi);
        D0(F, "nan?", s => double.IsNaN(s.D));
        D0(F, "infinite?", s => double.IsInfinity(s.D) ? (s.D > 0 ? 1L : -1L) : Nil);
        BootRounding();
        BootMath();
        D0(CFloat, "next_float", s => Math.BitIncrement(s.D));
        D0(CFloat, "prev_float", s => Math.BitDecrement(s.D));
        // where a Float is among all Floats in their order, with 0.0 at 0. That is what its bits say, apart from the sign
        D0(CFloat, "__place", s => s.D == 0 ? 0 : s.D > 0 ? BitConverter.DoubleToInt64Bits(s.D) : -BitConverter.DoubleToInt64Bits(-s.D));
        D1(Sing(CFloat), "__at", (s, a) => a.N < 0 ? -BitConverter.Int64BitsToDouble(-a.N) : BitConverter.Int64BitsToDouble(a.N));
        var nilStr = Intern(Frozen(AsciiStr("")));
        D0(CNil, "to_s", s => nilStr);
        D0(CNil, "to_a", s => new RArray());
        D0(CNil, "to_i", s => 0L);
        D0(CNil, "to_f", s => 0.0);
        D0(CNil, "to_h", s => new RHash());
        D0(CNil, "inspect", s => AsciiStr("nil"));
        D1(CNil, "&", (s, a) => false);
        D1(CNil, "|", (s, a) => Truthy(a));
        Also(CNil, "|", "^");
        foreach (var c in new[] { CTrue, CFalse })
        {
            bool t = c == CTrue;
            var name = Intern(Frozen(AsciiStr(t ? "true" : "false")));
            D0(c, "to_s", s => name);
            D0(c, "inspect", s => AsciiStr(t ? "true" : "false"));
            D1(c, "&", (s, a) => t && Truthy(a));
            D1(c, "|", (s, a) => t || Truthy(a));
            D1(c, "^", (s, a) => t ^ Truthy(a));
        }
        DefineCopying();
        Def(CComparable, "==", new ComparableEqual());
        Def(CComparable, "between?", new Between());
        DN(CKernel, "respond_to_missing?", (s, b, a) => false);
        D1(CKernel, "initialize_copy", (s, a) =>
        {
            if (Same(s, a))
                return s;
            if (s.O == null || IsFrozen(s.O))
                throw FrozenErr(s);
            return ClassOf(s).Real() == ClassOf(a).Real() ? s : throw Err(CTypeError, "initialize_copy should take same class object");
        });
        foreach (var n in new[] { "included", "extended", "prepended", "method_added", "method_removed", "method_undefined" })
        {
            DN(M, n, (s, b, a) => Nil);
            M.M[n].V = Vis.Private;
        }
        DN(CClass, "inherited", (s, b, a) => Nil);
        // `new` does not call this
        DN(CClass, "initialize", (s, b, a) => throw Err(CTypeError, "already initialized class"));
        CClass.M["inherited"].V = CClass.M["initialize"].V = Vis.Private;
        InitStandardStreams();
        BootFibers();
        BootThreads();
        BootThreadSync();
        CObject.K["Ractor"] = new Autoload(null) { Define = () => _ = CRactor };
        {
            RArray names(RClass c, bool inh, Func<Vis, bool> f) => namesIn(c, inh ? c.Ancestors() : [c], f);
            RArray namesIn(RClass c, IEnumerable<RClass> places, Func<Vis, bool> f)
            {
                var o = new RArray();
                var seen = new HashSet<string>();
                foreach (var k in places)
                foreach (var (n, _) in k.M)
                    if (seen.Add(n) && k.Has(n, out var m) && m is not Undef && f(m.V) && !m.Internal)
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
                }
            )
                DN(CKernel, n, (s, b, a) =>
                {
                    var c = ClassOf(s);
                    if (a.Length == 0 || Truthy(a[0]))
                        return names(c, true, f);
                    // of the object itself and the modules that extend it, and of its class
                    var end = c.Real().Ancestors().First(); // the class, or a module prepended to it
                    return namesIn(c, c.Ancestors().TakeWhile(k => k != end).Append(c.Real()), f);
                });
            DA(CKernel, "singleton_methods", 0, 1, (s, b, a) =>
            {
                var own = ClassOf(s);
                if (!own.IsSing)
                    return new RArray();
                if (a.Length > 0 && !Truthy(a[0]))
                    return names(own, false, v => v != Vis.Private);
                // with the modules that extend it and, for a class, the singleton methods of its superclasses
                var all = new RArray();
                var end = own.Real().Ancestors().First(); // the class, or a module prepended to it
                foreach (var k in own.Ancestors().TakeWhile(k => k != end))
                foreach (var n in names(k, false, v => v != Vis.Private).ToArray())
                    if (!all.ToArray().Any(x => x.O == n.O) && own.Find(((RSymbol)n.O).Name) is not (null or Undef or { V: Vis.Private }))
                        all.Push(n);
                return all;
            });
            DA(CKernel, "methods", 0, 1, (s, b, a) =>
                a.Length == 0 || Truthy(a[0]) ? names(ClassOf(s), true, v => v != Vis.Private)
                : ClassOf(s).IsSing ? names(ClassOf(s), false, v => v != Vis.Private)
                : new RArray()
            );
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
            BootAutoload();
            DefineConstantMethods();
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
                var name = IvName(s, a);
                if (s.O == null || IsFrozen(s.O))
                    throw FrozenErr(s);
                if (s.O is not RObject o)
                    return OtherIv(s, all => all.Remove(name, out var old) ? old : (Value?)null) ?? throw Missing();
                Value v = Nil;
                bool taken = false;
                var wait = new SpinWait();
                while (true)
                {
                    var from = o.Shape;
                    if (from.Find(name) is not (>= 0 and var i))
                        throw Missing();
                    // first, because the variable can be back at once. Only the thread that gets the value changes the shape
                    if (!taken && !o.Slot(i).Take(out v) && wait.Count < RObject.MostWaits)
                    {
                        wait.SpinOnce(); // another one is removing it, or has added it and not assigned yet
                        continue;
                    }
                    taken = true;
                    if (o.Reshape(from, from.Without(name)))
                        return v;
                }
                RubyError Missing() => NameErr($"instance variable {name} not defined", s, RSymbol.Get(name));
            });
            D1(CKernel, "!~", (s, a) => !Truthy(MatchForCaller(s, a)));
            TakeCellOfCaller(CKernel, "!~");
        }
        RxB();
        BootBacktrace();
        BootMessageHelpers();
        BootPowerAssert();
        BootDebugger();
        DefineSystemCall();
        BootCommands();
        BootBuffer();
        BootAtExit();
        BootInterop();
        BootRandom();
        Sym();
        StrB();
        RxS();
        ArrB();
        arrayBuiltins = CArray.M.ToArray();
        HashB();
        StructB();
        DataB();
        SetB();
        BootMarshal();
        BootMarshalMethods();
        var P = CProc;
        Def(P, "call", new ProcCall());
        Also(P, "call", "()", "yield", "===", "[]");
        D0(P, "to_proc", s => s);
        D0(P, "lambda?", s => ((Proc)s.O).Lambda);
        DefineMethodObjects();
        RangeB();
    }

    /// <summary>The name of a local variable, given to a method of Binding.</summary>
    static string VariableOf(Value binding, Value name) =>
        Str(name) is var n && n is ['_', >= '1' and <= '9']
            ? throw NameErr($"numbered parameter '{n}' is not a local variable", binding, RSymbol.Get(n))
            : n;

    static readonly string[] keywords =
        ("__ENCODING__ __FILE__ __LINE__ BEGIN END alias and begin break case class def defined? do else elsif end ensure false for if in "
            + "module next nil not or redo rescue retry return self super then true undef unless until when while yield").Split(' ');

    /// <summary>Integer#[]</summary>
    sealed class Bits : Code
    {
        public Bits() => Arity = -1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Raw1(Value s, Proc b, Value x) =>
            s.O == null && x.O == null && x.N is >= 0 and < 64 ? (s.N >> (int)x.N) & 1 : BitsOf(s, [x]);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value RawN(Value s, Proc b, Value[] a) =>
            a.Length is 1 or 2 ? BitsOf(s, a) : throw ArgErr(a.Length, "1..2");
    }

    static Value BitsOf(Value n, Value[] a)
    {
        BigInteger Right(Value by) => BI(Shift(n, by, true));
        static BigInteger Mask(BigInteger length) => BI(Shift(1, Big(length), false)) - 1;
        if (a.Length == 2)
            return Big(Right(ToInteger(a[0])) & Mask(ToLong(a[1])));
        if (a[0].O is not RRange r)
        {
            var at = BI(ToInteger(a[0]));
            return at < 0 ? 0
                : at > int.MaxValue ? BI(n) < 0 ? 1 : 0
                : Big((BI(n) >> (int)at) & 1);
        }
        if (r.A.IsNil)
        {
            var end = BI(ToInteger(r.B)) + (r.Ex ? 0 : 1);
            if (end > 0 && (BI(n) & Mask(end)) != 0)
                throw Err(CArgumentError, "The beginless range for Integer#[] results in infinity");
            return 0;
        }
        var from = ToInteger(r.A);
        if (r.B.IsNil || BI(ToInteger(r.B)) is var to && to < BI(from))
            return Big(Right(from));
        return Big(Right(from) & Mask(to - BI(from) + (r.Ex ? 0 : 1)));
    }

    static bool CanBeVariable(string name) =>
        name.Length > 0
        && (char.IsAsciiLetterLower(name[0]) || name[0] is '_' or >= '\x80')
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or >= '\x80')
        && !keywords.Contains(name);

    static Value ClsEval(RClass c, Proc b) => InClass(c, b, [c]);

    internal static Value InClass(RClass c, Proc b, Value[] a)
    {
        return Un(AsBody(b, c).CallN(c, null, a));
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
        if (!m.R.X.Names.TryGetValue(NameText.Shown(n), out var l))
            throw Err(CIndexError, "undefined group name reference: " + n);
        for (int i = l.Count - 1; i >= 0; i--)
            if (m.G[2 * l[i] + 1] >= 0)
                return m.Grp(l[i]);
        return Nil;
    }

    /// <summary>The group for MatchData#[], which counts from the end, too.</summary>
    static int GIdx(RMatch m, Value v)
    {
        long i = Group(m, v);
        return i > m.R.X.NG ? -1
            : i >= 0 ? (int)i
            : i + m.R.X.NG >= 0 ? (int)(i + m.R.X.NG + 1)
            : -1; // counting from the end does not reach the whole match
    }

    /// <summary>The group for MatchData#begin and the like.</summary>
    static int ExistingGroup(RMatch m, Value v) =>
        Group(m, v) is var i && i >= 0 && i <= m.R.X.NG ? (int)i : throw Err(CIndexError, $"index {i} out of matches");

    static long Group(RMatch m, Value v)
    {
        if (v.O is not (RString or RSymbol))
            return ToLong(v);
        var n = Str(v);
        if (!m.R.X.Names.TryGetValue(NameText.Shown(n), out var l))
            throw Err(CIndexError, "undefined group name reference: " + n);
        // of several groups with the name the last that matched
        for (int i = l.Count - 1; i > 0; i--)
            if (m.G[2 * l[i] + 1] >= 0)
                return l[i];
        return l[0];
    }

    static RString Subj(Value v) => v.O is RSymbol y ? SymStr(y) : RS(v);

    static int HighBytes(ReadOnlySpan<byte> s)
    {
        int n = 0;
        foreach (byte b in s)
            n += b >> 7;
        return n;
    }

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
                put(c > '0' && m.R.X.Names.Count > 0 ? Nil : m.Grp(c - '0')); // groups with names have no numbers here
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
                if (e < 0)
                    throw Err(CRuntimeError, "invalid group name reference format");
                var name = s[(i + 2)..(i + e)];
                var n = m.R.Enc.Decode(name) ?? Encoding.UTF8.GetString(name);
                put(MName(m, n));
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
        DefineRegexp();
        var M = CMatch;
        RMatch T(Value v) => (RMatch)v.O;
        RArray all(RMatch m) => new(Enumerable.Range(0, m.R.X.NG + 1).Select(m.Grp).ToArray());
        DN(M, "[]", (s, b, a) =>
            a.Length == 1 && a[0].O is not RRange
                ? T(s).Grp(GIdx(T(s), a[0]))
                : Send(all(T(s)), "[]", a)
        );
        D0(M, "to_a", s => all(T(s)));
        D0(M, "captures", s => new RArray(all(T(s)).Part(1, int.MaxValue)));
        D0(M, "to_s", s => T(s).Grp(0));
        D0(M, "pre_match", s => T(s).Part(0, T(s).G[0]));
        D0(M, "post_match", s => T(s).Part(T(s).G[1], T(s).L));
        D0(M, "string", s => T(s).Text);
        D0(M, "regexp", s => T(s).R);
        foreach (var n in new[] { "size", "length" })
            D0(M, n, s => (long)T(s).R.X.NG + 1);
        D0(M, "names", s => new RArray(T(s).R.X.Names.Keys.Select(n => GroupName(T(s).R, n)).ToArray()));
        DA(M, "__named_captures", 1, 1, (s, b, a) =>
        {
            var h = new RHash();
            bool sy = a.Length > 0 && Truthy(a[0]);
            foreach (var k in T(s).R.X.Names.Keys)
                h.Set(GroupName(T(s).R, k) is var name && sy ? RSymbol.Of((RString)name.O) : name, MName(T(s), k));
            return h;
        });
        F1 bg(int o, bool by) =>
            (s, a) =>
            {
                int i = ExistingGroup(T(s), a);
                int g = T(s).G[2 * i + o];
                return g < 0 || T(s).G[2 * i + 1] < 0 ? Nil : (long)(by ? g : T(s).CO(g));
            };
        D1(M, "begin", bg(0, false));
        D1(M, "end", bg(1, false));
        D1(M, "offset", (s, a) => new RArray([bg(0, false)(s, a), bg(1, false)(s, a)]));
        D1(M, "bytebegin", (s, a) => bg(0, true)(s, a));
        D1(M, "byteend", (s, a) => bg(1, true)(s, a));
        D1(M, "match", (s, a) => T(s).Grp(ExistingGroup(T(s), a)));
        D1(M, "byteoffset", (s, a) => new RArray([bg(0, true)(s, a), bg(1, true)(s, a)]));
        DN(M, "values_at", (s, b, a) =>
        {
            var values = new RArray();
            foreach (var i in a)
                if (i.O is RRange)
                    foreach (var v in ((RArray)Send(all(T(s)), "values_at", i).O).ToArray())
                        values.Push(v);
                else
                    values.Push(T(s).Grp(GIdx(T(s), i)));
            return values;
        });
        static Span<int> groups(RMatch m) => m.G.AsSpan(0, 2 * (m.R.X.NG + 1)); // the engine keeps more behind them
        D1(M, "==", (s, a) =>
            s.O == a.O
            || a.O is RMatch q
                && T(s) is var m
                && q.Enc == m.Enc
                && q.B.AsSpan(0, q.L).SequenceEqual(m.B.AsSpan(0, m.L))
                && SameRegexp(q.R, m.R)
                && groups(q).SequenceEqual(groups(m))
        );
        Also(M, "==", "eql?");
        D0(M, "hash", s =>
        {
            var h = new HashCode();
            h.AddBytes(T(s).B.AsSpan(0, T(s).L));
            foreach (int place in groups(T(s)))
                h.Add(place);
            h.Add(T(s).R.X.Src);
            return (long)h.ToHashCode();
        });
        D1(M, "initialize_copy", (s, a) =>
        {
            if (s.O == a.O)
                return s;
            Fz(T(s));
            if (a.O is not RMatch from || from.Class.Real() != T(s).Class.Real())
                throw Err(CTypeError, "initialize_copy should take same class object");
            T(s).Copy(from);
            return s;
        });
        M.M["initialize_copy"].V = Vis.Private;
        Def(Sing(M), "allocate", new Undef());
        Def(Sing(M), "new", new Undef());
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
        D1(T, "__rx", (s, a) => ToRx(a));
        D0(T, "__need_valid", s =>
        {
            NeedValid(S(s));
            return Nil;
        });
        DN(T, "__at", (s, b, a) => RxMatch((RRegexp)a[0].O, S(s), (int)a[1].N) is { } m ? m : Nil);
        D1(T, "__prev", (s, a) => (long)S(s).PrevChar((int)a.N));
        D1(T, "__boff", (s, a) => (long)S(s).ByteOff((int)a.N));
        DN(T, "__bs", (s, b, a) => S(s).Sub((int)a[0].N, (int)a[1].N));
        D1(T, "__clen", (s, a) => a.N >= S(s).L ? 1L : (long)S(s).CharLen((int)a.N));
        UseMatchOfCaller(T, "__at");
        D1(T, "=~", (s, a) => a.O is RString ? throw Err(CTypeError, "type mismatch: String given") : MatchForCaller(a, s));
        TakeCellOfCaller(T, "=~");
        DA(T, "match?", 1, 2, (s, b, a) =>
            Send(PatternOf(a[0]), "match?", [s, .. a[1..]])
        );
        DN(T, "__gs", (s, b, a) =>
        {
            var x = (RRegexp)a[0].O;
            var str = S(s);
            var tp = RS(a[1]);
            bool all = Truthy(a[2]);
            bool lit = tp.Sp.IndexOf((byte)'\\') < 0;
            var text = TextFor(x, str);
            // almost always the text and the replacement go together, whatever is found
            var together = tp.Enc == str.Enc || str.Enc.AsciiCompatible && tp.Enc.AsciiCompatible && tp.Ascii ? str.Enc : null;
            var o = new RString(new byte[str.L + 16], 0) { Enc = str.Enc };
            bool plain = true; // o has only ASCII so far
            void Add(ReadOnlySpan<byte> part, REnc enc)
            {
                if (together == null && !part.IsEmpty)
                {
                    bool ascii = o.Enc.AsciiCompatible && enc.AsciiCompatible && System.Text.Ascii.IsValid(part);
                    if (o.Enc != enc && !ascii)
                    {
                        if (o.L > 0 && !plain || !o.Enc.AsciiCompatible || !enc.AsciiCompatible)
                            throw Err(EncErr("CompatibilityError"), $"incompatible character encodings: {o.Enc.Label} and {enc.Label}");
                        o.Enc = enc;
                    }
                    plain &= ascii;
                }
                o.Append(part);
            }
            int p = 0,
                last = 0;
            RMatch lm = null;
            while (p <= str.L)
            {
                var g = text.Match(x.X, p);
                if (g == null)
                    break;
                Add(str.B.AsSpan(last, g[0] - last), str.Enc);
                lm = new RMatch(x, str, g);
                if (lit)
                    Add(tp.Sp, tp.Enc);
                else
                {
                    var filled = SubTpl(lm, tp);
                    if (together == null && !str.Ascii && HighBytes(filled) > HighBytes(tp.Sp))
                        REnc.Need(str, tp); // characters of both are in it
                    Add(filled, tp.Ascii ? str.Enc : tp.Enc);
                }
                last = g[1];
                if (g[1] > g[0])
                    p = g[1];
                else
                {
                    int l = g[1] < str.L ? str.CharLen(g[1]) : 1;
                    if (g[1] < str.L)
                        Add(str.B.AsSpan(g[1], l), str.Enc);
                    p = g[1] + l;
                    last = Math.Min(p, str.L);
                }
                if (!all)
                    break;
            }
            lastM = lm;
            if (lm == null)
                return str.Copy();
            if (last < str.L)
                Add(str.B.AsSpan(last, str.L - last), str.Enc);
            return o;
        });
        DN(T, "__scan", (s, b, a) =>
        {
            var x = (RRegexp)a[0].O;
            var str = S(s);
            var text = TextFor(x, str);
            var r = new RArray();
            int p = 0;
            RMatch lm = null;
            int[] lg = null;
            while (p <= str.L)
            {
                var g = text.Match(x.X, p);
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
        UseMatchOfCaller(T, "__gs", "__scan", "__split_rx");
    }

    static void Sym()
    {
        var Y = CSymbol;
        D0(Sing(Y), "all_symbols", s => new RArray([.. RSymbol.All.Select(x => (Value)x)]));
        D0(Y, "to_s", s => SymStr((RSymbol)s.O).AsLiteral());
        D0(Y, "name", s => ((RSymbol)s.O).Shown);
        D0(Y, "to_sym", s => s);
        Also(Y, "to_sym", "intern");
        DefOwn(Y, "to_proc", new Scoped(0, 0, (active, s, b, a) => CodeProc.FromSym(ToS(s), active)));
        D0(Y, "inspect", s => InspectContainer(s));
        D0(Y, "length", s => (long)SymStr((RSymbol)s.O).Chars());
        D0(Y, "size", s => (long)SymStr((RSymbol)s.O).Chars());
        D0(Y, "hash", s => (long)HashOf(s));
        D1(Y, "<=>", (s, a) => a.O is RSymbol ? Cmp(s, a) : Nil);
        D1(Y, "==", (s, a) => s.O == a.O);
    }
}
