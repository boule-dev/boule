using System.Numerics;
using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// Math. Special values and errors follow math.c. What .NET does not have comes from the C library, like most of what it has.
/// </summary>
public static partial class RT
{
    static class NativeMath
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate double Function(double x);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate double SignFunction(double x, out int sign);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        public delegate double Function2(double x, double y);

        static readonly nint library = Load();

        public static readonly Function Erf = Find<Function>("erf"),
            Erfc = Find<Function>("erfc"),
            Expm1 = Find<Function>("expm1"),
            Log1p = Find<Function>("log1p"),
            Gamma = Find<Function>("tgamma"),
            LogGamma = Find<Function>("lgamma");

        /// <summary>null on Windows</summary>
        public static readonly SignFunction LogGammaSign = OperatingSystem.IsWindows() ? null : Find<SignFunction>("lgamma_r");

        public static readonly Function2 Hypot = Find<Function2>("hypot");

        static nint Load()
        {
            // Windows; glibc, macOS, and a C library that has everything in one file
            foreach (var name in OperatingSystem.IsWindows() ? ["ucrtbase.dll"] : new[] { "libm.so.6", "libm.dylib", "libc" })
                if (NativeLibrary.TryLoad(name, typeof(RT).Assembly, null, out var found))
                    return found;
            throw new DllNotFoundException("the C library's functions for Math");
        }

        static T Find<T>(string name) => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
    }

    static RubyError OutOfDomain(string function) =>
        Err((RClass)CMath.K["DomainError"].O, $"Numerical argument is out of domain - {function}");

    static double InDomain(double x, double min, double max, string function) =>
        x < min || x > max ? throw OutOfDomain(function) : x;

    /// <summary>A number that may be too large for a double, as x * 2 ** bits.</summary>
    static (double X, long Bits) Scaled(Value v, double min, string function)
    {
        long bits = 0;
        double x;
        if (v.O is RBig { V: { Sign: > 0 } big } && big.GetBitLength() is >= 1024 and var length)
        {
            bits = length - 53;
            x = (double)(big >> (int)bits);
        }
        else
            x = DD(v);
        return (InDomain(x, min, double.PositiveInfinity, function), bits);
    }

    static double Log(Value v)
    {
        var (x, bits) = Scaled(v, 0, "log");
        return x == 0 ? double.NegativeInfinity : Math.Log(x) + bits * 0.693147180559945309417232121458176568;
    }

    static double Log(Value v, Value radix)
    {
        var (x, bits) = Scaled(v, 0, "log");
        var (b, radixBits) = Scaled(radix, 0, "log");
        if (x == 0)
            return b != 0 ? double.NegativeInfinity : double.NaN;
        if (b == 0)
            return -0.0;
        return Math.Log2(x) / Math.Log2(b) + (bits - radixBits) / Math.Log2(b);
    }

    static double Gamma(double x)
    {
        if (double.IsInfinity(x))
            return x < 0 ? throw OutOfDomain("gamma") : x;
        if (x == 0)
            return 1 / x;
        if (x != Math.Floor(x))
            return NativeMath.Gamma(x);
        InDomain(x, 0, double.PositiveInfinity, "gamma");
        if (x > 23)
            return NativeMath.Gamma(x);
        double factorial = 1; // exact up to 22!
        for (int i = 2; i < x; i++)
            factorial *= i;
        return factorial;
    }

    static Value LogGamma(double x)
    {
        if (double.IsNegativeInfinity(x))
            throw OutOfDomain("lgamma");
        if (x == 0 || double.IsInfinity(x))
            return new RArray([double.PositiveInfinity, double.IsNegative(x) ? -1L : 1L]);
        if (NativeMath.LogGammaSign is { } both)
            return new RArray([both(x, out int sign), (long)sign]);
        // the sign changes at every negative integer
        return new RArray([NativeMath.LogGamma(x), x < 0 && Math.Floor(x) % 2 != 0 ? -1L : 1L]);
    }

    static double CubeRoot(double x)
    {
        double r = Math.Cbrt(x);
        // glibc's is not exact enough
        return OperatingSystem.IsLinux() && double.IsFinite(r) && r != 0 ? (2 * r + x / r / r) / 3 : r;
    }

    static Value SquareRoot(Value v)
    {
        if (v.O is RObject && ClassOf(v).Is((RClass)CObject.K["Complex"].O))
            return Send(v, "__sqrt");
        double x = InDomain(DD(v), 0, double.PositiveInfinity, "sqrt");
        return x == 0 ? 0.0 : Math.Sqrt(x);
    }

    static void BootMath()
    {
        var m = Sing(CMath);
        void F(string name, Func<double, double> f)
        {
            D1(m, name, (s, a) => f(DD(a)));
        }
        F("sin", x => Math.Sin(x));
        F("cos", x => Math.Cos(x));
        F("tan", x => Math.Tan(x));
        F("asin", x => Math.Asin(InDomain(x, -1, 1, "asin")));
        F("acos", x => Math.Acos(InDomain(x, -1, 1, "acos")));
        F("atan", x => Math.Atan(x));
        F("sinh", x => Math.Sinh(x));
        F("cosh", x => Math.Cosh(x));
        F("tanh", x => Math.Tanh(x));
        F("asinh", x => Math.Asinh(x));
        F("acosh", x => Math.Acosh(InDomain(x, 1, double.PositiveInfinity, "acosh")));
        F("atanh", x => Math.Atanh(InDomain(x, -1, 1, "atanh")));
        F("exp", x => Math.Exp(x));
        F("expm1", x => NativeMath.Expm1(x));
        F("cbrt", CubeRoot);
        F("erf", x => NativeMath.Erf(x));
        F("erfc", x => NativeMath.Erfc(x));
        F("gamma", Gamma);
        D1(m, "lgamma", (s, a) => LogGamma(DD(a)));
        D1(m, "sqrt", (s, a) => SquareRoot(a));
        DA(m, "log", 1, 2, (s, b, a) => a.Length == 1 ? Log(a[0]) : Log(a[0], a[1]));
        D1(m, "log2", (s, a) =>
        {
            var (x, bits) = Scaled(a, 0, "log2");
            return Math.Log2(x) + bits;
        });
        D1(m, "log10", (s, a) =>
        {
            var (x, bits) = Scaled(a, 0, "log10");
            return Math.Log10(x) + bits * Math.Log10(2);
        });
        D1(m, "log1p", (s, a) =>
        {
            var (x, bits) = Scaled(a, -1, "log1p");
            return bits != 0 ? Log(a) : NativeMath.Log1p(x);
        });
        DA(m, "atan2", 2, 2, (s, b, a) => Math.Atan2(DD(a[0]), DD(a[1])));
        DA(m, "hypot", 2, 2, (s, b, a) => NativeMath.Hypot(DD(a[0]), DD(a[1])));
        DA(m, "ldexp", 2, 2, (s, b, a) => Math.ScaleB(DD(a[0]), (int)Math.Clamp(ToLong(a[1]), -5000, 5000)));
        D1(m, "frexp", (s, a) =>
        {
            double x = DD(a);
            if (x == 0 || !double.IsFinite(x))
                return new RArray([x, 0L]);
            int e = Math.ILogB(x) + 1;
            return new RArray([Math.ScaleB(x, -e), (long)e]);
        });
        // include Math makes them private methods
        foreach (var (name, f) in m.M.ToArray())
        {
            var own = f.Clone();
            Def(CMath, name, own);
            own.V = Vis.Private;
        }
    }
}
