using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// A .NET method that NetMethod has chosen for arguments of certain kinds, compiled to a direct call. Choosing it anew and calling it by
/// reflection takes about a microsecond.
/// </summary>
sealed class NetCall
{
    /// <summary>How many calls a method has before its next one is compiled, which takes as long as some hundred of them.</summary>
    internal static int After = 200;

    /// <summary>How many of these a method can have.</summary>
    internal static int Most = 8;

    public const int MaxArgs = 3;

    delegate Value Compiled(Value self, object target, Value a, Value b, Value c);

    readonly uint kinds,
        mask; // what counts of the kinds
    readonly Type a,
        b,
        c; // of arguments that are .NET objects, else null
    readonly Compiled run; // null if this call cannot be compiled

    NetCall(uint kinds, uint mask, Value[] args, Compiled run)
    {
        (this.kinds, this.mask, this.run) = (kinds & mask, mask, run);
        (a, b, c) = (At(0), At(1), At(2));
        Count = args.Length;

        Type At(int i) => i < args.Length && args[i].O is NetObject o ? o.Target.GetType() : null;
    }

    public bool CanRun => run != null;

    public readonly int Count;

    public Value Run(Value self, object target, Value x, Value y, Value z) => run(self, target, x, y, z);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Takes(uint k, Value x, Value y, Value z) =>
        (k & mask) == kinds && (a == null || Is(x, a)) && (b == null || Is(y, b)) && (c == null || Is(z, c));

    static bool Is(Value v, Type t) => ((NetObject)v.O).Target.GetType() == t;

    // ---- kinds of arguments

    const int Bits = 6; // for each argument
    const uint Integers = 32, // and which types can hold it, in the lower bits
        NoInt = 8, // of these: more than an int can hold
        One = 63;
    const uint Float = 1,
        HugeFloat = 2, // more than a decimal can hold, or no number
        Null = 3,
        Bool = 4,
        Text = 5,
        Letter = 6, // which can be a char, too
        Symbol = 7,
        Object = 8;

    /// <summary>All that the choice of an overload can depend on, except for the type of a .NET object. 0 if there is more, as for an Array.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Kind(Value v) => v.O == null && (ulong)v.N < 128 ? Integers : OtherKind(v);

    static uint OtherKind(Value v)
    {
        long n = v.N;
        if (v.O == null)
            return Integers
                + (
                    n >= 0
                        ? n <= sbyte.MaxValue ? 0u : n <= byte.MaxValue ? 1u : n <= short.MaxValue ? 2u : n <= ushort.MaxValue ? 3u : n <= int.MaxValue ? 4u
                            : n <= uint.MaxValue ? NoInt : NoInt + 1
                        : n >= sbyte.MinValue ? 5u : n >= short.MinValue ? 6u : n >= int.MinValue ? 7u : NoInt + 2
                );
        if (v.IsFlo)
            return Math.Abs(v.D) < 7.9e28 ? Float : HugeFloat; // as in RT.NumberToNet
        return v.O switch
        {
            NetObject => Object,
            RString s => KindOf(s),
            RSymbol => Symbol,
            _ => v.IsNil ? Null : v.O == RT.TrueO || v.O == RT.FalseO ? Bool : 0,
        };
    }

    static uint KindOf(RString s)
    {
        // in ISO-2022-JP and the like, a single char can have many bytes
        if (s.Held || s.Enc is { AsciiCompatible: false })
            return 0;
        var bytes = s.Sp;
        if (bytes.Length > 4)
            return Text;
        // whether such a short one is a single char is easy to see only in ASCII
        if (!System.Text.Ascii.IsValid(bytes))
            return 0;
        return bytes.Length == 1 ? Letter : Text;
    }

    /// <summary>The kinds of up to three arguments in one number, 0 if one of them has none.</summary>
    public static uint Kinds(ReadOnlySpan<Value> args)
    {
        uint all = 0;
        for (int i = 0; i < args.Length; i++)
        {
            if (Kind(args[i]) is not (> 0 and var k))
                return 0;
            all |= With(k, i);
        }
        return all;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint With(uint kind, int argument) => kind << Bits * argument;

    // ---- compiling

    /// <param name="choose">Which overload other arguments would get, or null if none.</param>
    public static NetCall Make(uint kinds, Value[] args, MethodBase m, Func<Value[], MethodBase> choose)
    {
        Compiled run = null;
        if (RuntimeFeature.IsDynamicCodeCompiled)
            try
            {
                run = Compile(kinds, args, m);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException or TypeLoadException) { }
        return new(kinds, run == null ? uint.MaxValue : Mask(kinds, args, m, choose), args, run);
    }

    /// <summary>
    /// Which Integers get the same overload as these. 1 fits every type that another Integer fits. So if the overload is the best for 1, and also applies to the
    /// largest and the smallest one, it is the best for all between them, for which there are fewer to choose from.
    /// </summary>
    static uint Mask(uint kinds, Value[] args, MethodBase m, Func<Value[], MethodBase> choose)
    {
        uint all = uint.MaxValue;
        bool some = false,
            large = false;
        for (int i = 0; i < args.Length; i++)
            if (args[i].O == null)
            {
                some = true;
                large |= (kinds & With(NoInt, i)) != 0;
            }
        if (!some || !Fits(1))
            return all;
        uint ignored =
            Fits(long.MaxValue) && Fits(long.MinValue) ? Integers - 1
            : !large && Fits(int.MaxValue) && Fits(int.MinValue) ? NoInt - 1
            : 0;
        for (int i = 0; i < args.Length; i++)
            if (args[i].O == null)
                all &= ~With(ignored, i);
        return all;

        bool Fits(long n) => choose(Array.ConvertAll(args, x => x.O == null ? n : x)) == m;
    }

    static Compiled Compile(uint kinds, Value[] args, MethodBase m)
    {
        var ps = m.GetParameters();
        var gives = m is MethodInfo { ReturnType: var type } ? type : m.DeclaringType;
        if (ps.Length < args.Length || gives.IsByRef || (m.CallingConvention & CallingConventions.VarArgs) != 0)
            return null;
        // the name is what a backtrace of .NET would show
        var d = new DynamicMethod(m.Name, typeof(Value), [typeof(Value), typeof(object), typeof(Value), typeof(Value), typeof(Value)], typeof(NetCall).Module, true);
        var g = d.GetILGenerator();
        if (!m.IsStatic && m is MethodInfo)
        {
            g.Emit(OpCodes.Ldarg_1);
            g.Emit(m.DeclaringType.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, m.DeclaringType);
        }
        for (int i = 0; i < args.Length; i++)
            if (!Argument(g, i, kinds >> Bits * i & One, args[i], ps[i].ParameterType))
                return null;
        foreach (var p in ps[args.Length..])
            if (!LeftOut(g, p))
                return null;
        if (m is ConstructorInfo made)
            g.Emit(OpCodes.Newobj, made);
        else
            g.Emit(m.IsStatic || m.DeclaringType.IsValueType ? OpCodes.Call : OpCodes.Callvirt, (MethodInfo)m);
        Result(g, gives);
        g.Emit(OpCodes.Ret);
        return d.CreateDelegate<Compiled>();
    }

    /// <summary>Converts an argument as RT.TryToNet does. False if that is not known here.</summary>
    static bool Argument(ILGenerator g, int i, uint kind, Value given, Type t)
    {
        g.Emit(OpCodes.Ldarg, i + 2);
        if (t == typeof(object))
        {
            Use(g, RT.ToNet);
            return true;
        }
        if (t == typeof(RubyValue) || t == typeof(RubyString))
            return false;
        var plain = Nullable.GetUnderlyingType(t) ?? t;
        if (kind == Null)
        {
            g.Emit(OpCodes.Pop);
            Nothing(g, t);
            return true;
        }
        if (kind >= Integers)
        {
            if (plain.IsEnum || IntegerTo(Type.GetTypeCode(plain)) is not { } to)
                return false;
            Use(g, Integer);
            if (to == OpCodes.Conv_R4)
                g.Emit(OpCodes.Conv_R8); // RT.NumberToNet rounds twice
            g.Emit(to);
        }
        else if (kind is Float or HugeFloat && (plain == typeof(double) || plain == typeof(float)))
        {
            Use(g, Double);
            g.Emit(plain == typeof(float) ? OpCodes.Conv_R4 : OpCodes.Nop);
        }
        else if (kind == Bool && plain == typeof(bool))
            Use(g, IsTrue);
        else if (kind == Letter && plain == typeof(char))
            Use(g, Char);
        else if (kind is Text or Letter && plain.IsAssignableFrom(typeof(string)))
            Use(g, String);
        else if (kind == Symbol && plain.IsAssignableFrom(typeof(string)))
            Use(g, Name);
        else if (kind == Object && plain.IsInstanceOfType(((NetObject)given.O).Target))
        {
            Use(g, Target);
            g.Emit(OpCodes.Unbox_Any, plain); // for a class it is a cast
        }
        else
            return false;
        if (plain != t)
            g.Emit(OpCodes.Newobj, t.GetConstructor([plain]));
        return true;
    }

    static void Nothing(ILGenerator g, Type t)
    {
        if (t.IsValueType)
            g.Emit(OpCodes.Ldloc, g.DeclareLocal(t)); // which nothing has set
        else
            g.Emit(OpCodes.Ldnull);
    }

    /// <summary>An optional argument that is not given. False if it cannot be a constant in the code.</summary>
    static bool LeftOut(ILGenerator g, ParameterInfo p)
    {
        if (!p.IsOptional || !p.HasDefaultValue)
            return false;
        var t = p.ParameterType;
        switch (p.DefaultValue)
        {
            case null:
                Nothing(g, t);
                return true;
            case string s when t == typeof(string):
                g.Emit(OpCodes.Ldstr, s);
                return true;
            case int n when t == typeof(int):
                g.Emit(OpCodes.Ldc_I4, n);
                return true;
            case bool b when t == typeof(bool):
                g.Emit(b ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                return true;
            default:
                return false;
        }
    }

    static OpCode? IntegerTo(TypeCode t) =>
        t switch
        {
            TypeCode.Int64 or TypeCode.UInt64 => OpCodes.Nop,
            TypeCode.Int32 => OpCodes.Conv_I4,
            TypeCode.UInt32 => OpCodes.Conv_U4,
            TypeCode.Int16 => OpCodes.Conv_I2,
            TypeCode.UInt16 => OpCodes.Conv_U2,
            TypeCode.SByte => OpCodes.Conv_I1,
            TypeCode.Byte => OpCodes.Conv_U1,
            TypeCode.Double => OpCodes.Conv_R8,
            TypeCode.Single => OpCodes.Conv_R4,
            _ => null,
        };

    /// <summary>Makes a Value of what the method gives, as RT.ToRuby does.</summary>
    static void Result(ILGenerator g, Type t)
    {
        switch (t.IsEnum ? TypeCode.Object : Type.GetTypeCode(t))
        {
            case TypeCode.Boolean:
                Use(g, FromBool);
                return;
            case TypeCode.Int64 or TypeCode.Int32 or TypeCode.Int16 or TypeCode.SByte:
                g.Emit(OpCodes.Conv_I8);
                Use(g, FromInteger);
                return;
            case TypeCode.UInt32 or TypeCode.UInt16 or TypeCode.Byte:
                g.Emit(OpCodes.Conv_U8);
                Use(g, FromInteger);
                return;
            case TypeCode.Double or TypeCode.Single:
                g.Emit(OpCodes.Conv_R8);
                Use(g, FromDouble);
                return;
        }
        if (t == typeof(void))
            g.Emit(OpCodes.Ldnull);
        else if (t.IsValueType)
            g.Emit(OpCodes.Box, t);
        g.Emit(OpCodes.Ldarg_0);
        g.Emit(OpCodes.Ldarg_1);
        Use(g, Back);
    }

    /// <summary>What a method gives back. If that is the object itself, as from StringBuilder.Append, there is nothing to look up.</summary>
    internal static Value Back(object result, Value self, object target) => result != null && result == target ? self : RT.ToRuby(result);

    static void Use(ILGenerator g, Delegate method) => g.Emit(OpCodes.Call, method.Method);

    static long Integer(Value v) => v.N;

    static double Double(Value v) => v.D;

    static bool IsTrue(Value v) => v.O == RT.TrueO;

    static string String(Value v) => ((RString)v.O).ToString();

    static string Name(Value v) => ((RSymbol)v.O).Name;

    static char Char(Value v) => String(v) is [var c] ? c : throw new Changed();

    /// <summary>Another thread has changed a String after its kind was looked at. The method has not been called yet.</summary>
    public sealed class Changed : Exception;

    static object Target(Value v) => ((NetObject)v.O).Target;

    static Value FromInteger(long n) => n;

    static Value FromDouble(double d) => d;

    static Value FromBool(bool b) => b;
}
