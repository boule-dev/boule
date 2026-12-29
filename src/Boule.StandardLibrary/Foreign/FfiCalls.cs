using Boule.Runtime;
using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace Boule.StandardLibrary;

using static Ffi;
using static Boule.Runtime.RT;

/// <summary>What a thread remembers between calls to C.</summary>
public sealed class FfiThread
{
    [ThreadStatic]
    static FfiThread current;
    public static FfiThread Current => current ??= new();

    /// <summary>FFI.errno. .NET itself calls C between two calls, so the real one would not survive.</summary>
    public int Errno;

    /// <summary>What a callback raised. It cannot pass the C code, so the call that led to the callback raises it when C returns.</summary>
    public Exception Raised;

    /// <summary>How many calls to C are running.</summary>
    public int Depth;
}

public delegate Value FfiCall0(FfiFunctionType t, nint f);
public delegate Value FfiCall1(FfiFunctionType t, nint f, Value a);
public delegate Value FfiCall2(FfiFunctionType t, nint f, Value a, Value b);
public delegate Value FfiCall3(FfiFunctionType t, nint f, Value a, Value b, Value c);
public delegate Value FfiCallN(FfiFunctionType t, nint f, Value[] a);

/// <summary>An FFI::FunctionType: the signature of a function or callback, and the code that calls one.</summary>
public sealed class FfiFunctionType(RClass c) : FfiType(c)
{
    internal override IEnumerable<Value> Refers => [Returns, .. Params, Enums];

    public FfiType Returns;
    public FfiType[] Params;
    public Value Enums = Nil;

    /// <summary>A block may stand for the last argument.</summary>
    public bool TakesBlock;
    volatile Delegate call;
    volatile FfiCallbackKind callback;

    public Delegate Call => call ??= FfiCompiler.Caller(this);
    public FfiCallbackKind Callback => callback ??= FfiCompiler.CallbackKind(this);

    internal Value Invoke(nint f, Proc b, ReadOnlySpan<Value> a)
    {
        if (a.Length != Params.Length)
        {
            if (!(a.Length == Params.Length - 1 && TakesBlock && b != null))
                throw Err(CArgumentError, $"wrong number of arguments ({a.Length} for {Params.Length})");
            int at = Array.FindIndex(Params, p => p.Kind == Native.Function);
            a = (Value[])[.. a[..at], b, .. a[at..]];
        }
        return Call switch
        {
            FfiCall0 c => c(this, f),
            FfiCall1 c => c(this, f, a[0]),
            FfiCall2 c => c(this, f, a[0], a[1]),
            FfiCall3 c => c(this, f, a[0], a[1], a[2]),
            var c => ((FfiCallN)c)(this, f, a.ToArray()),
        };
    }
}

/// <summary>An FFI::Function: one in C, or a Ruby block that C can call.</summary>
public sealed class FfiFunction(RClass c) : FfiMemory(c)
{
    internal override IEnumerable<Value> Refers => [Type, Proc, .. base.Refers];

    public FfiFunctionType Type;
    public Value Proc = Nil;

    /// <summary>The way in for C. It works as long as this delegate lives.</summary>
    public Delegate Entry;
    static readonly ConcurrentBag<Delegate> forever = [];

    public void Open(FfiFunctionType type, Value proc)
    {
        Type = type;
        Proc = proc;
        Threads = ThreadObj.Foreign = true; // C may call it on any thread
        Entry = type.Callback.Bind(new FfiCallback(type, proc));
        Address = Marshal.GetFunctionPointerForDelegate(Entry);
        (Size, Reads, AutoRelease) = (64, true, true);
    }

    public void NeverFree()
    {
        if (Entry != null)
            forever.Add(Entry);
    }
}

public sealed record FfiCallbackKind(Type Delegate, DynamicMethod Method)
{
    public Delegate Bind(FfiCallback target) => Method.CreateDelegate(Delegate, target);
}

/// <summary>Runs a Ruby block for C.</summary>
public sealed unsafe class FfiCallback(FfiFunctionType type, Value proc)
{
    /// <summary>The value to return, or nil, for which C gets zero. Never throws.</summary>
    public static Value Run(FfiCallback c, Value[] a)
    {
        EnterFromHost(); // C may have made this thread
        var thread = FfiThread.Current;
        if (thread.Raised != null)
            return Nil; // C has not noticed that it is over
        int depth = thread.Depth;
        try
        {
            thread.Depth = 0;
            return c.Run(a);
        }
        catch (Exception e)
        {
            c.Fail(thread, e, depth);
            return Nil;
        }
        finally
        {
            thread.Depth = depth;
        }
    }

    void Fail(FfiThread thread, Exception e, int depth)
    {
        if (depth > 0)
            thread.Raised = e;
        else
            ReportUncaught(e);
    }

    Value Run(Value[] a)
    {
        for (int i = 0; i < a.Length; i++)
        {
            var t = type.Params[i];
            if (t.Real.Kind == Native.Struct)
                a[i] = FfiConvert.OfStruct(a[i], t);
            if (t is FfiMapped m)
                a[i] = Send(m.Converter, "from_native", a[i], Nil);
        }
        var r = Un(proc.O is Proc p ? p.CallN(p.Self, null, a) : Send(proc, "call", a));
        return type.Returns is FfiMapped to ? Send(to.Converter, "to_native", r, Nil) : r;
    }

    // The conversions of what the block returned. They may raise as well. For an integer, true and false are 1 and 0: the ffi gem of CRuby raises a
    // TypeError, but forgets it when C calls another block, which hides the mistake in prism.
    T Convert<T>(Value v, Func<Value, T> how)
    {
        if (v.IsNil)
            return default;
        if (typeof(T) != typeof(double) && v.O is var o && (o == TrueO || o == FalseO))
            v = o == TrueO ? 1 : 0;
        try
        {
            return how(v);
        }
        catch (Exception e)
        {
            var thread = FfiThread.Current;
            Fail(thread, e, thread.Depth);
            return default;
        }
    }

    public static long I32(FfiCallback c, Value v) => v.O == null && (int)v.N == v.N ? v.N : c.Convert(v, x => ToI32(x));

    public static long U32(FfiCallback c, Value v) => c.Convert(v, x => ToU32(x));

    public static long I64(FfiCallback c, Value v) => v.O == null ? v.N : c.Convert(v, ToLong);

    public static long U64(FfiCallback c, Value v) => c.Convert(v, x => (long)ToU64(x));

    public static double F64(FfiCallback c, Value v) => v.IsFlo ? v.D : c.Convert(v, ToF64);

    public static long Bool(FfiCallback c, Value v) => v.O == TrueO ? 1 : 0;

    public static long Pointer(FfiCallback c, Value v) =>
        c.Convert(v, x =>
            x.O is FfiMemory m ? m.Address
            : c.ReturnsFunction && (x.O is Proc || Responds(x, "call")) ? CallbackFor((FfiFunctionType)c.ReturnType, x).Address
            : 0
        );

    FfiType ReturnType => type.Returns.Real;
    bool ReturnsFunction => ReturnType.Kind == Native.Function;

    public static void Struct(FfiCallback c, Value v, void* to, int size)
    {
        if (v.O is FfiStruct s && s.Pointer.O is FfiMemory { Address: not 0 } m)
        {
            Buffer.MemoryCopy((void*)m.Address, to, size, size);
            GC.KeepAlive(m);
        }
        else
            NativeMemory.Clear(to, (nuint)size);
    }
}

/// <summary>What the emitted code calls to convert arguments and results.</summary>
public static unsafe class FfiConvert
{
    [MethodImpl(256)]
    public static int I32(Value v, FfiFunctionType t) => v.O == null && (int)v.N == v.N ? (int)v.N : ToI32(Number(v, t));

    [MethodImpl(256)]
    public static uint U32(Value v, FfiFunctionType t) => v.O == null && (uint)v.N == v.N ? (uint)v.N : ToU32(Number(v, t));

    [MethodImpl(256)]
    public static long I64(Value v, FfiFunctionType t) => v.O == null ? v.N : ToLong(Number(v, t));

    [MethodImpl(256)]
    public static ulong U64(Value v, FfiFunctionType t) => v.O == null ? (ulong)v.N : ToU64(Number(v, t));

    [MethodImpl(256)]
    public static double F64(Value v, FfiFunctionType t) => v.IsFlo ? v.D : ToF64(Number(v, t));

    static Value Number(Value v, FfiFunctionType t) =>
        v.O is RSymbol && !t.Enums.IsNil ? Send(t.Enums, "__map_symbol", v) : v;

    public static byte Bool(Value v) =>
        v.O == TrueO ? (byte)1
        : v.O == FalseO ? (byte)0
        : throw Err(CTypeError, "wrong argument type  (expected a boolean parameter)");

    public static Value ToNative(Value v, FfiFunctionType t, int i) => Send(((FfiMapped)t.Params[i]).Converter, "to_native", v, Nil);

    /// <summary>For :string, which C may only read. The reference gets pinned, so nothing is copied.</summary>
    public static ref byte Text(Value v, out object keep)
    {
        keep = null;
        if (v.IsNil)
            return ref Unsafe.NullRef<byte>();
        var s = ToStr(v);
        if (s.Sp.Contains((byte)0))
            throw Err(CArgumentError, "string contains null byte");
        return ref MemoryMarshal.GetArrayDataReference(s.Terminated(false));
    }

    /// <summary>For :pointer and :buffer. C may also write to a String.</summary>
    public static ref byte Pointer(Value v, out object keep)
    {
        while (true)
        {
            keep = v.O;
            switch (v.O)
            {
                case FfiMemory m:
                    return ref Unsafe.AsRef<byte>((void*)m.Address);
                case FfiStruct { Pointer.O: FfiMemory m }:
                    keep = m; // the struct may get another pointer during the call
                    return ref Unsafe.AsRef<byte>((void*)m.Address);
                case FfiStruct:
                    return ref Unsafe.NullRef<byte>();
                case RString s:
                    return ref MemoryMarshal.GetArrayDataReference(s.Terminated(true));
            }
            if (v.IsNil)
                return ref Unsafe.NullRef<byte>();
            if (!Responds(v, "to_ptr"))
                throw Err(CArgumentError, ":pointer argument is not a valid pointer");
            v = Send(v, "to_ptr");
            if (v.O is not FfiMemory)
                throw Err(CArgumentError, "to_ptr returned an invalid pointer");
        }
    }

    /// <summary>For a struct by value: its bytes, which are certainly enough.</summary>
    public static ref byte Struct(Value v, out object keep, int size)
    {
        ref byte at = ref Pointer(v, out keep);
        if (Unsafe.IsNullRef(ref at) || ((keep as FfiMemory)?.Size ?? ((RString)keep).L) < size)
            throw Err(CArgumentError, "invalid struct argument");
        return ref at;
    }

    public static nint Function(Value v, FfiFunctionType t, int i, out object keep)
    {
        keep = null;
        if (v.IsNil)
            return 0;
        var f = v.O as FfiFunction ?? CallbackFor((FfiFunctionType)t.Params[i].Real, v);
        keep = f;
        return f.Address;
    }

    public static FfiThread Enter()
    {
        var t = FfiThread.Current;
        t.Depth++;
        Marshal.SetLastSystemError(t.Errno);
        return t;
    }

    [MethodImpl(256)]
    public static void Leave(FfiThread t)
    {
        t.Errno = Marshal.GetLastSystemError();
        t.Depth--;
        if (t.Raised != null)
            Rethrow(t);
    }

    static void Rethrow(FfiThread t)
    {
        var e = t.Raised;
        t.Raised = null;
        ExceptionDispatchInfo.Throw(e);
    }

    /// <summary>After the call: keeps the memory alive until here, and forgets what was known about a string that C may have changed.</summary>
    [MethodImpl(256)]
    public static void Release(object keep)
    {
        if (keep is RString s)
            s.Touch();
        GC.KeepAlive(keep);
    }

    public static Value OfI64(long n) => n;

    public static Value OfF64(double n) => n;

    public static Value OfBool(byte n) => n != 0;

    public static Value OfVoid() => Nil;

    public static Value OfPointer(nint p) => NewPointer(p);

    public static Value OfFunction(nint p, FfiType t) => p == 0 ? Nil : NewFunction((FfiFunctionType)t.Real, NewPointer(p));

    /// <summary>Memory for a struct that C returns or gives to a callback.</summary>
    public static Value StructMemory(int size) => NewStructMemory(size);

    public static nint AddressOf(Value memory) => ((FfiMemory)memory.O).Address;

    public static Value OfStruct(Value memory, FfiType t) => Send(((FfiByValue)t.Real).Of, "new", memory);

    public static Value FromNative(Value v, FfiFunctionType t) => Send(((FfiMapped)t.Returns).Converter, "from_native", v, Nil);
}

/// <summary>Emits the code that calls a C function with a certain signature, or that C calls.</summary>
static class FfiCompiler
{
    static readonly ConcurrentDictionary<string, Delegate> callers = new();
    static readonly ConcurrentDictionary<string, FfiCallbackKind> callbacks = new();
    static readonly ModuleBuilder types = AssemblyBuilder
        .DefineDynamicAssembly(new AssemblyName("Boule.Ffi.Callbacks"), AssemblyBuilderAccess.Run)
        .DefineDynamicModule("Callbacks");

    static MethodInfo Get(Type t, string name) => t.GetMethod(name, BindingFlags.Static | BindingFlags.Public);

    static MethodInfo C(string name) => Get(typeof(FfiConvert), name);

    static readonly FieldInfo returns = typeof(FfiFunctionType).GetField("Returns"),
        parameters = typeof(FfiFunctionType).GetField("Params");

    /// <summary>Signatures with the same key share their code, so it must find everything else through the FfiFunctionType.</summary>
    static string Key(FfiFunctionType t) => string.Join(' ', t.Params.Append(t.Returns).Select(Key));

    static string Key(FfiType t) =>
        (t is FfiMapped ? "m" : "") + (t.Real.Kind == Native.Struct ? t.Net.Name : (int)t.Real.Kind);

    /// <param name="before">For a function with "...": how many parameters come before that. Otherwise null.</param>
    public static Delegate Caller(FfiFunctionType t, int? before = null) =>
        callers.GetOrAdd((before is { } known ? $"v{known} " : "") + Key(t), static (_, x) => Compile(x.t, x.before), (t, before));

    static bool IsFloating(FfiType t) => t.Real.Kind is Native.Float32 or Native.Float64;

    /// <summary>Whether arm64 passes a struct in the registers for floating-point numbers: up to four of the same kind.</summary>
    static bool OnlyFloating(FfiType t)
    {
        var fields = new List<(int At, Type Type)>();
        t.Real.Flatten(0, fields);
        return fields.Count is > 0 and <= 4 && fields[0].Type is var first && (first == typeof(float) || first == typeof(double)) && fields.All(f => f.Type == first);
    }

    /// <summary>How many registers for integers a parameter takes on arm64.</summary>
    static int IntegerRegisters(FfiType t) =>
        IsFloating(t) ? 0
        : t.Real.Kind != Native.Struct ? 1
        : OnlyFloating(t) ? 0
        : t.Real.Size > 16 ? 1 // its address
        : (t.Real.Size + 7) / 8;

    static Delegate Compile(FfiFunctionType t, int? before)
    {
        int n = t.Params.Length;
        bool inArray = n > 3 || before != null;
        // what "..." stands for goes on the stack on macOS and arm64, 8 bytes each, and on Windows into the registers for integers
        int asIntegers = before is { } fixedOnes && FfiVariadic.AsIntegers ? fixedOnes : n;
        if (t.Params.Skip(asIntegers).Any(p => p.Real.Kind == Native.Struct))
            throw Err(CNotImpl, "a struct as an argument of a variadic function");
        // Windows on arm64 does not use the other registers at all for such a function
        bool onlyIntegers = before != null && FfiVariadic.OnlyIntegers;
        if (onlyIntegers && t.Params.Any(p => p.Real.Kind == Native.Struct && OnlyFloating(p)))
            throw Err(CNotImpl, "a struct of floats as an argument of a variadic function");
        Type[] takes = [typeof(FfiFunctionType), typeof(nint), .. inArray ? [typeof(Value[])] : Enumerable.Repeat(typeof(Value), n)];
        var method = new DynamicMethod("ffi call", typeof(Value), takes, typeof(FfiCompiler).Module, true);
        var il = method.GetILGenerator();
        var converted = new LocalBuilder[n];
        var keeps = new LocalBuilder[n];
        var originals = new LocalBuilder[n];
        for (int i = 0; i < n; i++)
        {
            var type = t.Params[i];
            var real = type.Real;
            if (inArray)
            {
                il.Emit(OpCodes.Ldarg_2);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Ldelem, typeof(Value));
            }
            else
                il.Emit(OpCodes.Ldarg, i + 2);
            if (type is FfiMapped || real.Kind is Native.Struct or Native.Pointer or Native.BufferIn or Native.BufferOut or Native.BufferInOut)
            {
                // what C gets may be only a part of it, such as the memory of a struct whose fields point to other memory
                il.Emit(OpCodes.Dup);
                il.Emit(OpCodes.Ldfld, typeof(Value).GetField("O"));
                il.Emit(OpCodes.Stloc, originals[i] = il.DeclareLocal(typeof(object)));
            }
            if (type is FfiMapped)
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldc_I4, i);
                il.Emit(OpCodes.Call, C("ToNative"));
            }
            void Keep()
            {
                keeps[i] = il.DeclareLocal(typeof(object));
                il.Emit(OpCodes.Ldloca, keeps[i]);
            }
            void Call(string name, OpCode? then = null)
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, C(name));
                if (then is { } op)
                    il.Emit(op);
            }
            switch (real.Kind)
            {
                case Native.Int8:
                    Call("I32", OpCodes.Conv_I1);
                    break;
                case Native.Int16:
                    Call("I32", OpCodes.Conv_I2);
                    break;
                case Native.Int32:
                case Native.Long when FfiPlatform.LongSize == 4:
                    Call("I32");
                    break;
                case Native.UInt8:
                    Call("U32", OpCodes.Conv_U1);
                    break;
                case Native.UInt16:
                    Call("U32", OpCodes.Conv_U2);
                    break;
                case Native.UInt32:
                case Native.ULong when FfiPlatform.LongSize == 4:
                    Call("U32");
                    break;
                case Native.Int64 or Native.Long:
                    Call("I64");
                    break;
                case Native.UInt64 or Native.ULong:
                    Call("U64");
                    break;
                case Native.Float32:
                    Call("F64", OpCodes.Conv_R4);
                    break;
                case Native.Float64:
                    Call("F64");
                    break;
                case Native.Bool:
                    il.Emit(OpCodes.Call, C("Bool"));
                    break;
                case Native.String:
                case Native.Pointer or Native.BufferIn or Native.BufferOut or Native.BufferInOut:
                    Keep();
                    il.Emit(OpCodes.Call, C(real.Kind == Native.String ? "Text" : "Pointer"));
                    converted[i] = il.DeclareLocal(typeof(byte).MakeByRefType(), pinned: true);
                    break;
                case Native.Struct:
                    Keep();
                    il.Emit(OpCodes.Ldc_I4, real.Size);
                    il.Emit(OpCodes.Call, C("Struct"));
                    il.Emit(OpCodes.Ldobj, real.Net);
                    break;
                case Native.Function:
                    il.Emit(OpCodes.Ldarg_0);
                    il.Emit(OpCodes.Ldc_I4, i);
                    Keep();
                    il.Emit(OpCodes.Call, C("Function"));
                    break;
                default:
                    _ = real.Net; // knows a better message for long double
                    throw Err(CArgumentError, $"Invalid parameter type: {real.Kind}");
            }
            converted[i] ??= il.DeclareLocal(type.Net);
            il.Emit(OpCodes.Stloc, converted[i]);
        }
        var thread = il.DeclareLocal(typeof(FfiThread));
        il.Emit(OpCodes.Call, C("Enter"));
        il.Emit(OpCodes.Stloc, thread);
        var passed = new List<Type>();
        for (int i = 0; i < n; i++)
        {
            if (i == asIntegers && FfiVariadic.OnStack)
            {
                // fills the registers for integers, so that the rest cannot go there
                const int registers = 8;
                for (int k = t.Params.Take(i).Sum(IntegerRegisters); k < registers; k++)
                {
                    il.Emit(OpCodes.Ldc_I4_0);
                    il.Emit(OpCodes.Conv_I8);
                    passed.Add(typeof(long));
                }
            }
            il.Emit(OpCodes.Ldloc, converted[i]);
            if (converted[i].LocalType.IsByRef)
                il.Emit(OpCodes.Conv_U);
            if (i < asIntegers)
            {
                var net = t.Params[i].Net;
                if (onlyIntegers && IsFloating(t.Params[i]))
                {
                    il.Emit(OpCodes.Call, typeof(BitConverter).GetMethod(nameof(BitConverter.DoubleToInt64Bits))); // a float has become a double, as in the gem
                    net = typeof(long);
                }
                passed.Add(net);
                continue;
            }
            if (IsFloating(t.Params[i]))
                il.Emit(OpCodes.Call, typeof(BitConverter).GetMethod(nameof(BitConverter.DoubleToInt64Bits)));
            else
                il.Emit(t.Params[i].Real.Kind is Native.UInt32 or Native.Bool ? OpCodes.Conv_U8 : OpCodes.Conv_I8);
            passed.Add(typeof(long));
        }
        il.Emit(OpCodes.Ldarg_1);
        var result = t.Returns.Net;
        il.EmitCalli(OpCodes.Calli, CallingConvention.Cdecl, result, [.. passed]);
        LocalBuilder returned = null;
        if (result != typeof(void))
            il.Emit(OpCodes.Stloc, returned = il.DeclareLocal(result));
        il.Emit(OpCodes.Ldloc, thread);
        il.Emit(OpCodes.Call, C("Leave"));
        foreach (var keep in keeps)
            if (keep != null)
            {
                il.Emit(OpCodes.Ldloc, keep);
                il.Emit(OpCodes.Call, C("Release"));
            }
        foreach (var original in originals)
            if (original != null)
            {
                il.Emit(OpCodes.Ldloc, original);
                il.Emit(OpCodes.Call, Get(typeof(GC), "KeepAlive"));
            }
        ToRuby(il, t.Returns, () => il.Emit(OpCodes.Ldloc, returned), () =>
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, returns);
        });
        if (t.Returns is FfiMapped)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Call, C("FromNative"));
        }
        il.Emit(OpCodes.Ret);
        return method.CreateDelegate(
            inArray ? typeof(FfiCallN)
            : n == 0 ? typeof(FfiCall0)
            : n == 1 ? typeof(FfiCall1)
            : n == 2 ? typeof(FfiCall2)
            : typeof(FfiCall3)
        );
    }

    /// <summary>
    /// Leaves the Value for a native one, without the conversion of a mapped type. Without loadType, a struct stays the memory it is in,
    /// because its class is Ruby code, which may raise.
    /// </summary>
    static void ToRuby(ILGenerator il, FfiType type, Action native, Action loadType)
    {
        var real = type.Real;
        switch (real.Kind)
        {
            case Native.Void:
                il.Emit(OpCodes.Call, C("OfVoid"));
                return;
            case Native.Struct:
                var memory = il.DeclareLocal(typeof(Value));
                il.Emit(OpCodes.Ldc_I4, real.Size);
                il.Emit(OpCodes.Call, C("StructMemory"));
                il.Emit(OpCodes.Stloc, memory);
                il.Emit(OpCodes.Ldloc, memory);
                il.Emit(OpCodes.Call, C("AddressOf"));
                native();
                il.Emit(OpCodes.Stobj, real.Net);
                il.Emit(OpCodes.Ldloc, memory);
                if (loadType != null)
                {
                    loadType();
                    il.Emit(OpCodes.Call, C("OfStruct"));
                }
                return;
        }
        native();
        switch (real.Kind)
        {
            case Native.UInt8 or Native.UInt16 or Native.UInt32:
            case Native.ULong when FfiPlatform.LongSize == 4:
                il.Emit(OpCodes.Conv_U8);
                il.Emit(OpCodes.Call, C("OfI64"));
                break;
            case Native.UInt64 or Native.ULong:
                il.Emit(OpCodes.Call, typeof(Ffi).GetMethod("OfU64", BindingFlags.Static | BindingFlags.NonPublic));
                break;
            case Native.Float32 or Native.Float64:
                il.Emit(OpCodes.Conv_R8);
                il.Emit(OpCodes.Call, C("OfF64"));
                break;
            case Native.Bool:
                il.Emit(OpCodes.Call, C("OfBool"));
                break;
            case Native.Pointer or Native.BufferIn or Native.BufferOut or Native.BufferInOut:
                il.Emit(OpCodes.Call, C("OfPointer"));
                break;
            case Native.String:
                il.Emit(OpCodes.Call, typeof(Ffi).GetMethod("CString0", BindingFlags.Static | BindingFlags.NonPublic));
                break;
            case Native.Function:
                loadType();
                il.Emit(OpCodes.Call, C("OfFunction"));
                break;
            default:
                il.Emit(OpCodes.Conv_I8);
                il.Emit(OpCodes.Call, C("OfI64"));
                break;
        }
    }

    public static FfiCallbackKind CallbackKind(FfiFunctionType t) =>
        callbacks.GetOrAdd(Key(t), static (_, t) => CompileCallback(t), t);

    static FfiCallbackKind CompileCallback(FfiFunctionType t)
    {
        Type[] takes = [.. t.Params.Select(p => p.Net)];
        var result = t.Returns.Net;
        Type shape;
        lock (types)
        {
            var b = types.DefineType("Callback" + callbacks.Count + "_" + Guid.NewGuid().ToString("N"), TypeAttributes.Sealed | TypeAttributes.Public, typeof(MulticastDelegate));
            b.SetCustomAttribute(
                new CustomAttributeBuilder(typeof(UnmanagedFunctionPointerAttribute).GetConstructor([typeof(CallingConvention)]), [CallingConvention.Cdecl])
            );
            b.DefineConstructor(MethodAttributes.RTSpecialName | MethodAttributes.HideBySig | MethodAttributes.Public, CallingConventions.Standard, [typeof(object), typeof(nint)])
                .SetImplementationFlags(MethodImplAttributes.Runtime | MethodImplAttributes.Managed);
            b.DefineMethod("Invoke", MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Virtual, result, takes)
                .SetImplementationFlags(MethodImplAttributes.Runtime | MethodImplAttributes.Managed);
            shape = b.CreateType();
        }
        var method = new DynamicMethod("ffi callback", result, [typeof(FfiCallback), .. takes], typeof(FfiCompiler).Module, true);
        var il = method.GetILGenerator();
        var signature = typeof(FfiCallback).GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Single(f => f.FieldType == typeof(FfiFunctionType));
        il.Emit(OpCodes.Ldarg_0); // for the conversion of the result
        if (result != typeof(void) && t.Returns.Real.Kind == Native.Struct)
            il.Emit(OpCodes.Pop);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4, takes.Length);
        il.Emit(OpCodes.Newarr, typeof(Value));
        for (int i = 0; i < takes.Length; i++)
        {
            int at = i;
            il.Emit(OpCodes.Dup);
            il.Emit(OpCodes.Ldc_I4, i);
            ToRuby(il, t.Params[i], () => il.Emit(OpCodes.Ldarg, at + 1), t.Params[i].Real.Kind == Native.Struct ? null : () =>
            {
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, signature);
                il.Emit(OpCodes.Ldfld, parameters);
                il.Emit(OpCodes.Ldc_I4, at);
                il.Emit(OpCodes.Ldelem_Ref);
            });
            il.Emit(OpCodes.Stelem, typeof(Value));
        }
        il.Emit(OpCodes.Call, Get(typeof(FfiCallback), "Run"));
        var real = t.Returns.Real;
        void Back(string name, OpCode? then = null)
        {
            il.Emit(OpCodes.Call, Get(typeof(FfiCallback), name));
            if (then is { } op)
                il.Emit(op);
        }
        switch (real.Kind)
        {
            case Native.Void:
                il.Emit(OpCodes.Pop);
                il.Emit(OpCodes.Pop);
                break;
            case Native.Struct:
                var value = il.DeclareLocal(typeof(Value));
                var into = il.DeclareLocal(real.Net);
                il.Emit(OpCodes.Stloc, value);
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldloc, value);
                il.Emit(OpCodes.Ldloca, into);
                il.Emit(OpCodes.Conv_U);
                il.Emit(OpCodes.Ldc_I4, real.Size);
                il.Emit(OpCodes.Call, Get(typeof(FfiCallback), "Struct"));
                il.Emit(OpCodes.Ldloc, into);
                break;
            case Native.Float32:
                Back("F64", OpCodes.Conv_R4);
                break;
            case Native.Float64:
                Back("F64");
                break;
            case Native.Int8:
                Back("I32", OpCodes.Conv_I1);
                break;
            case Native.Int16:
                Back("I32", OpCodes.Conv_I2);
                break;
            case Native.Int32:
            case Native.Long when FfiPlatform.LongSize == 4:
                Back("I32", OpCodes.Conv_I4);
                break;
            case Native.UInt8:
                Back("U32", OpCodes.Conv_U1);
                break;
            case Native.UInt16:
                Back("U32", OpCodes.Conv_U2);
                break;
            case Native.UInt32:
            case Native.ULong when FfiPlatform.LongSize == 4:
                Back("U32", OpCodes.Conv_U4);
                break;
            case Native.Int64 or Native.Long:
                Back("I64");
                break;
            case Native.UInt64 or Native.ULong:
                Back("U64");
                break;
            case Native.Bool:
                Back("Bool", OpCodes.Conv_U1);
                break;
            default:
                Back("Pointer", OpCodes.Conv_I);
                break;
        }
        il.Emit(OpCodes.Ret);
        return new(shape, method);
    }
}

/// <summary>
/// A C function with "..." on x64 Unix wants to know in AL how many vector registers have arguments. The JIT does not set it, so the
/// call goes through a few bytes of machine code that do. Elsewhere FfiCompiler puts the arguments where C looks for them.
/// </summary>
static unsafe class FfiVariadic
{
    static readonly Dictionary<nint, nint> thunks = [];
    const int Page = 4096;

    /// <summary>Whether the arguments for "..." are always on the stack.</summary>
    public static readonly bool OnStack = OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    /// <summary>Whether a number with a point goes for "..." where an integer would go.</summary>
    public static readonly bool AsIntegers = OnStack || OperatingSystem.IsWindows();

    /// <summary>Whether that is so for every argument of a function with "...".</summary>
    public static readonly bool OnlyIntegers = OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    [DllImport("libc", SetLastError = true)]
    static extern nint mmap(nint at, nint length, int protection, int flags, int file, nint offset);

    [DllImport("libc", SetLastError = true)]
    static extern int mprotect(nint at, nint length, int protection);

    public static nint For(nint function)
    {
        if (OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return function;
        lock (thunks)
        {
            if (thunks.TryGetValue(function, out nint known))
                return known;
            // a page of its own for each: other threads may be running the code of the others, and no page is writable and executable at once
            nint page = mmap(0, Page, 3, OperatingSystem.IsMacOS() ? 0x1002 : 0x22, -1, 0);
            if (page == -1)
                throw Err(CRuntimeError, "no memory for a variadic call");
            byte* c = (byte*)page;
            c[0] = 0x49; // mov r11, function
            c[1] = 0xBB;
            *(nint*)(c + 2) = function;
            c[10] = 0xB0; // mov al, 8
            c[11] = 8;
            c[12] = 0x41; // jmp r11
            c[13] = 0xFF;
            c[14] = 0xE3;
            if (mprotect(page, Page, 5) != 0)
                throw Err(CRuntimeError, "the system forbids the code for a variadic call");
            return thunks[function] = page;
        }
    }
}

/// <summary>An attached function, or Function#call.</summary>
sealed class FfiMethod(FfiFunction of) : Code
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw0(Value s, Proc b)
    {
        var f = At(s);
        return f.Type.Call is FfiCall0 c ? After(c(f.Type, f.Address), f) : CallN(s, b, []);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw1(Value s, Proc b, Value x)
    {
        var f = At(s);
        return f.Type.Call is FfiCall1 c ? After(c(f.Type, f.Address, x), f) : CallN(s, b, [x]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw2(Value s, Proc b, Value x, Value y)
    {
        var f = At(s);
        return f.Type.Call is FfiCall2 c ? After(c(f.Type, f.Address, x, y), f) : CallN(s, b, [x, y]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value Raw3(Value s, Proc b, Value x, Value y, Value z)
    {
        var f = At(s);
        return f.Type.Call is FfiCall3 c ? After(c(f.Type, f.Address, x, y, z), f) : CallN(s, b, [x, y, z]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public override Value RawN(Value s, Proc b, Value[] a)
    {
        var f = At(s);
        return After(f.Type.Invoke(f.Address, b, a), f);
    }

    FfiFunction At(Value s) => of ?? (FfiFunction)s.O;

    /// <summary>A function made of a block has to live until its call is over.</summary>
    [MethodImpl(256)]
    static Value After(Value result, FfiFunction f)
    {
        GC.KeepAlive(f);
        return result;
    }
}

sealed class FfiVariadicInvoker(RClass c) : RObject(c)
{
    internal override bool SharesWhenFrozen => true;
    internal override IEnumerable<Value> Refers => Keeps is RBasic kept ? [Returns, Enums, kept] : [Returns, Enums];

    public nint Function;
    public FfiType Returns;
    public Value Enums;
    public object Keeps;
}

static unsafe partial class Ffi
{
    static readonly ConditionalWeakTable<RBasic, ConcurrentDictionary<FfiFunctionType, FfiFunction>> ffiCallbacks = new();

    /// <summary>The Function for a block. It lives as long as the block, so C may keep it as long as the program keeps the block.</summary>
    internal static FfiFunction CallbackFor(FfiFunctionType t, Value proc)
    {
        if (proc.O == null || proc.O is not Proc && !Responds(proc, "call"))
            throw Err(CTypeError, $"wrong argument type {Named(proc)}, expected pointer or proc");
        return ffiCallbacks.GetValue(proc.O, static _ => new()).GetOrAdd(t, static (t, proc) => NewFunction(t, proc), proc);
    }

    internal static FfiFunction NewFunction(FfiFunctionType t, Value proc) => Open(new FfiFunction(CFfiFunction), t, proc);

    static FfiFunction Open(FfiFunction f, FfiFunctionType t, Value proc)
    {
        if (proc.O is FfiMemory m && ClassOf(proc).Is(CFfiPointer))
            (f.Type, f.Address, f.Size, f.Reads, f.Writes, f.Keeps, f.Proc) = (t, m.Address, m.Size, m.Reads, m.Writes, m, proc);
        else if (proc.O is Proc || Responds(proc, "call"))
            f.Open(t, proc);
        else
            throw Err(CTypeError, $"wrong argument type {Named(proc)}, expected pointer or proc");
        return f;
    }

    internal static Value NewStructMemory(int size) => NewMemory(1, size, false);

    [DllImport("libc")]
    static extern nint dlopen(byte* name, int flags);

    [DllImport("libc")]
    static extern nint dlsym(nint library, byte* name);

    [DllImport("libc")]
    static extern nint dlerror();

    [DllImport("kernel32", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern nint LoadLibraryExW(string name, nint file, uint flags);

    static nint OpenLibrary(Value name, int flags)
    {
        string text = name.IsNil ? null : NoNull(ToStr(name)).ToString();
        if (text != null && Path.IsPathRooted(text))
            text = ProgramFiles.Loadable(text);
        string problem;
        nint handle;
        if (OperatingSystem.IsWindows())
        {
            if (text == null)
                return NativeLibrary.GetMainProgramHandle();
            const uint alteredSearchPath = 8; // LOAD_WITH_ALTERED_SEARCH_PATH: what the library needs may be next to it
            handle = LoadLibraryExW(text, 0, Path.IsPathRooted(text) ? alteredSearchPath : 0);
            if (handle != 0)
                return handle;
            problem = $"Failed with error {Marshal.GetLastPInvokeError()}: {Marshal.GetLastPInvokeErrorMessage()}";
        }
        else
        {
            dlerror(); // now, because .NET looks it up at the first call, which would clear the error
            fixed (byte* p = text == null ? null : System.Text.Encoding.UTF8.GetBytes(text + "\0"))
                handle = dlopen(p, flags == 0 ? 1 : flags);
            if (handle != 0)
                return handle;
            problem = Marshal.PtrToStringUTF8(dlerror());
        }
        throw Err(CLoadError, $"Could not open library '{text ?? "[current process]"}': {problem}");
    }

    static nint FindSymbol(nint library, string name)
    {
        if (OperatingSystem.IsWindows())
            return NativeLibrary.TryGetExport(library, name, out nint found) ? found : 0;
        fixed (byte* p = System.Text.Encoding.UTF8.GetBytes(name + "\0"))
            return dlsym(library, p);
    }

    static void DefineFfiCalls(FfiClassMaker In, Func<string, RClass> module)
    {
        var FT = CFfiFunctionType = In(CFfi, "FunctionType", CFfiType, c =>
            new FfiFunctionType(c) { Kind = Native.Function, Size = nint.Size, Align = nint.Size }
        );
        CFfi.K["CallbackInfo"] = CFfi.K["FunctionInfo"] = CFfiType.K["Function"] = FT;
        FfiType TypeOf(Value v, string what) =>
            FfiLookup(v) ?? throw Err(CTypeError, $"Invalid {what} type ({Inspect(v)})");
        DA(FT, "initialize", 2, 3, (s, b, a) =>
        {
            var t = (FfiFunctionType)s.O;
            if (a.Length > 2 && a[2].O is RHash options && options.Try(RSymbol.Get("enums"), out var enums))
                t.Enums = enums;
            var types = a[1].O as RArray ?? throw Err(CTypeError, $"wrong argument type {Named(a[1])} (expected Array)");
            t.Params = [.. types.ToArray().Select(v => TypeOf(v, "parameter"))];
            t.Returns = TypeOf(a[0], "return");
            t.TakesBlock = t.Params.Count(p => p.Kind == Native.Function) == 1;
            if (t.Params.Any(p => p.Kind == Native.Void))
                throw Err(CArgumentError, "Invalid argument type specified");
            t.Frozen = true;
            return s;
        });
        D0(FT, "return_type", s => ((FfiFunctionType)s.O).Returns);
        D0(FT, "param_types", s => new RArray([.. ((FfiFunctionType)s.O).Params.Select(p => (Value)p)]));

        var F = CFfiFunction = In(CFfi, "Function", CFfiPointer, c => new FfiFunction(c));
        static FfiFunction Fn(Value v) => (FfiFunction)v.O;
        DA(F, "initialize", 2, 4, (s, b, a) =>
        {
            Value target = a.Length > 2 ? a[2] : Nil,
                options = a.Length > 3 ? a[3] : Nil;
            if (b != null)
            {
                if (a.Length > 3)
                    throw Err(CArgumentError, "cannot create function with both proc/address and block");
                (target, options) = (b, target);
            }
            var t = Send(CFfiFunctionType, "new", options.IsNil ? [a[0], a[1]] : [a[0], a[1], options]);
            return Open(Fn(s), (FfiFunctionType)t.O, target);
        });
        DA(F, "initialize_copy", 1, 1, (s, b, a) => throw Err(CRuntimeError, "cannot duplicate function instances"));
        Def(F, "call", new FfiMethod(null));
        DA(F, "attach", 2, 2, (s, b, a) =>
        {
            var name = ToStr(a[1]).ToString();
            var to = a[0].O as RClass ?? throw Err(CRuntimeError, "trying to attach function to non-module");
            Def(Sing(to), name, new FfiMethod(Fn(s)));
            Def(to, name, new FfiMethod(Fn(s)));
            return s;
        });
        D0(F, "free", s =>
        {
            if (Fn(s).Entry == null)
                throw Err(CRuntimeError, "cannot free function which was not allocated");
            Fn(s).Entry = null;
            return s;
        });
        foreach (var n in new[] { "autorelease", "autorelease?" })
            D0(F, n, s => Fn(s).Entry == null || Fn(s).AutoRelease);
        D1(F, "autorelease=", (s, on) =>
        {
            Fz(s.O);
            Fn(s).AutoRelease = Truthy(on);
            if (!Truthy(on))
                Fn(s).NeverFree();
            return on;
        });
        D0(F, "type", s => Fn(s).Type);
        F.M["type"].V = Vis.Private;

        var VI = In(CFfi, "VariadicInvoker", CObject, c => new FfiVariadicInvoker(c));
        DA(VI, "initialize", 4, 4, (s, b, a) =>
        {
            var v = (FfiVariadicInvoker)s.O;
            var options = ToHash(a[3]);
            v.Enums = options.Try(RSymbol.Get("enums"), out var enums) ? enums : Nil;
            v.Keeps = Mem(a[0]);
            v.Returns = TypeOf(a[2], "return");
            v.Function = FfiVariadic.For(Mem(a[0]).Address);
            var types = ToAry(a[1]);
            var known = new RArray([.. types.ToArray().Where(t => TypeOf(t, "parameter").Kind != Native.VarArgs)]) { Frozen = true };
            IvPut(v, "@fixed", known);
            IvPut(v, "@type_map", options.Try(RSymbol.Get("type_map"), out var map) ? map : Nil);
            return Nil;
        });
        DA(VI, "invoke", 2, 2, (s, b, a) =>
        {
            var v = (FfiVariadicInvoker)s.O;
            var types = ToAry(a[0]).ToArray();
            var all = new FfiType[types.Length];
            for (int i = 0; i < all.Length; i++)
            {
                var t = types[i].O as FfiType ?? throw Err(CTypeError, "wrong type.  Expected (FFI::Type)");
                // C promotes these when it passes them to "..."
                all[i] = t.Kind switch
                {
                    Native.Int8 or Native.Int16 => (FfiType)CFfiType.K["INT32"].O,
                    Native.UInt8 or Native.UInt16 => (FfiType)CFfiType.K["UINT32"].O,
                    Native.Float32 => (FfiType)CFfiType.K["FLOAT64"].O,
                    _ => t,
                };
            }
            var signature = new FfiFunctionType(CFfiFunctionType) { Params = all, Returns = v.Returns, Enums = v.Enums };
            var values = ToAry(a[1]).ToArray();
            if (values.Length < all.Length && b != null)
                values = [.. values, b];
            Array.Resize(ref values, all.Length);
            return ((FfiCallN)FfiCompiler.Caller(signature, ((RArray)IvAt(v, "@fixed").O).Count))(signature, v.Function, values);
        });
        D0(VI, "return_type", s => ((FfiVariadicInvoker)s.O).Returns);

        var D = In(CFfi, "DynamicLibrary", CObject, c => new FfiLibrary(c));
        CFfi.K["NativeLibrary"] = D;
        CFfiSymbol = In(D, "Symbol", CFfiPointer, c => new FfiMemory(c));
        bool mac = OperatingSystem.IsMacOS();
        foreach (
            var (name, value) in new[]
            {
                ("LAZY", 1L), ("NOW", 2L), ("GLOBAL", mac ? 8L : 0x100L), ("LOCAL", mac ? 4L : 0L), ("NOLOAD", mac ? 16L : 4L),
                ("NODELETE", mac ? 0x80L : 0x1000L), ("FIRST", mac ? 0x100L : 0L), ("DEEPBIND", mac ? 0L : 8L), ("MEMBER", 0L),
                ("BINDING_MASK", mac ? 0L : 3L), ("NOAUTODEFER", 0L), ("MASK", 0L), ("ALL_MASK", 0L),
            }
        )
            D.K["RTLD_" + name] = value;
        Value Library(Value s, Value[] a)
        {
            var l = (FfiLibrary)s.O;
            if (a[1].O != null)
                throw Err(CTypeError, $"wrong argument type {Named(a[1])} (expected Integer)");
            l.Handle = OpenLibrary(a[0], (int)ToU32(a[1]));
            IvPut(l, "@name", a[0].IsNil ? V("[current process]") : Frozen(new RString(ToStr(a[0]).Sp.ToArray())));
            l.Frozen = true;
            return s;
        }
        DA(D, "initialize", 2, 2, (s, b, a) => Library(s, a));
        DA(Sing(D), "open", 2, 2, (s, b, a) => Library(new FfiLibrary((RClass)s.O), a));
        foreach (var n in new[] { "find_function", "find_symbol", "find_variable" })
            D1(D, n, (s, name) =>
            {
                var text = name.O as RString ?? throw Err(CTypeError, $"wrong argument type {Named(name)} (expected String)");
                nint at = FindSymbol(((FfiLibrary)s.O).Handle, NoNull(text).ToString());
                if (at == 0)
                    return Nil;
                var found = new FfiMemory(CFfiSymbol) { Address = at, Size = FfiMemory.Unbounded, Reads = true, Writes = true, Keeps = s.O };
                IvPut(found, "@__name", text);
                found.Frozen = true;
                return found;
            });
        D0(D, "name", s => IvAt(s, "@name"));
        foreach (var c in new[] { D, Sing(D) })
            D0(c, "last_error", s => V(Marshal.PtrToStringUTF8(dlerror()) ?? ""));
        DA(CFfiSymbol, "initialize_copy", 1, 1, (s, b, a) => throw Err(CRuntimeError, "cannot duplicate symbol"));
        D0(CFfiSymbol, "inspect", s => V($"#<FFI::DynamicLibrary::Symbol name={ToS(IvAt(s, "@__name"))} address={Hex(Mem(s).Address)}>"));

        var error = module("LastError");
        // on Windows both are what GetLastError says, as in the gem
        foreach (var c in new[] { error, Sing(error) })
        foreach (var name in OperatingSystem.IsWindows() ? new[] { "error", "winapi_error" } : ["error"])
        {
            D0(c, name, s => (long)FfiThread.Current.Errno);
            D1(c, name + "=", (s, n) =>
            {
                FfiThread.Current.Errno = ToI32(n);
                return Nil;
            });
        }
    }
}
