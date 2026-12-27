using Boule.Runtime;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Boule.StandardLibrary;

using static Ffi;
using static Boule.Runtime.RT;

/// <summary>What the C extension of the ffi gem defines. The rest of the gem is its Ruby code, unchanged.</summary>
static unsafe partial class Ffi
{
    internal static RClass CFfiNull;
    static RClass CFfi,
        CFfiType,
        CFfiMemory,
        CFfiPointer,
        CFfiMemoryPointer,
        CFfiBuffer,
        CFfiFunction,
        CFfiFunctionType,
        CFfiStruct,
        CFfiByValue,
        CFfiLayout,
        CFfiField,
        CFfiInlineArray,
        CFfiCharArray,
        CFfiSymbol;
    static FfiMemory ffiNull;
    static RHash ffiTypeDefs,
        ffiCustomTypes;
    static bool ffiDefined;

    internal static string Hex(nint address) => address == 0 ? "(nil)" : "0x" + address.ToString("x");

    // ---- numbers

    [MethodImpl(256)]
    internal static int ToI32(Value v)
    {
        long n = v.O == null ? v.N : ToLong(v);
        return (int)n == n ? (int)n : throw TooBig(n, "int");
    }

    static RubyError TooBig(long n, string type) =>
        Err(CRangeError, $"integer {n} too {(n < 0 ? "small" : "big")} to convert to '{type}'");

    [MethodImpl(256)]
    internal static uint ToU32(Value v)
    {
        long n = v.O == null ? v.N : ToLong(v);
        return n is >= int.MinValue and <= uint.MaxValue ? (uint)n : throw TooBig(n, "unsigned int");
    }

    internal static ulong ToU64(Value v)
    {
        if (v.O == null)
            return (ulong)v.N;
        var i = ToInteger(v);
        if (i.O == null)
            return (ulong)i.N;
        var big = ((RBig)i.O).V;
        return big <= ulong.MaxValue && big >= long.MinValue
            ? (ulong)(big & ulong.MaxValue)
            : throw Err(CRangeError, "bignum too big to convert into 'unsigned long'");
    }

    [MethodImpl(256)]
    internal static double ToF64(Value v) => v.IsFlo ? v.D : OtherToF64(v);

    static double OtherToF64(Value v)
    {
        if (v.O == null)
            return v.N;
        if (v.O is RBig b)
            return (double)b.V;
        if (v.O is RString || v.IsNil || v.O == TrueO || v.O == FalseO)
            throw Err(CTypeError, $"no implicit conversion to float from {(v.O is RString ? "string" : Inspect(v))}");
        if (!Responds(v, "to_f"))
            throw Err(CTypeError, $"can't convert {Named(v)} into Float");
        var f = Send(v, "to_f");
        return f.IsFlo ? f.D : throw Err(CTypeError, $"can't convert {Named(v)} into Float");
    }

    [MethodImpl(256)]
    internal static Value OfU64(ulong n) => n <= long.MaxValue ? (long)n : Big(n);

    // ---- memory

    static Value ReadNative(Native k, nint at, bool swap)
    {
        switch (k)
        {
            case Native.Int8:
                return (long)*(sbyte*)at;
            case Native.UInt8:
                return (long)*(byte*)at;
            case Native.Int16:
                var s = Unsafe.ReadUnaligned<short>((void*)at);
                return (long)(swap ? BinaryPrimitives.ReverseEndianness(s) : s);
            case Native.UInt16:
                var us = Unsafe.ReadUnaligned<ushort>((void*)at);
                return (long)(swap ? BinaryPrimitives.ReverseEndianness(us) : us);
            case Native.Int32:
            case Native.Long when FfiPlatform.LongSize == 4:
                var i = Unsafe.ReadUnaligned<int>((void*)at);
                return (long)(swap ? BinaryPrimitives.ReverseEndianness(i) : i);
            case Native.UInt32:
            case Native.ULong when FfiPlatform.LongSize == 4:
                var ui = Unsafe.ReadUnaligned<uint>((void*)at);
                return (long)(swap ? BinaryPrimitives.ReverseEndianness(ui) : ui);
            case Native.Int64:
            case Native.Long:
                var l = Unsafe.ReadUnaligned<long>((void*)at);
                return swap ? BinaryPrimitives.ReverseEndianness(l) : l;
            case Native.UInt64:
            case Native.ULong:
                var ul = Unsafe.ReadUnaligned<ulong>((void*)at);
                return OfU64(swap ? BinaryPrimitives.ReverseEndianness(ul) : ul);
            case Native.Float32:
                return (double)Unsafe.ReadUnaligned<float>((void*)at);
            case Native.Float64:
                return Unsafe.ReadUnaligned<double>((void*)at);
            case Native.Pointer:
                return NewPointer(Unsafe.ReadUnaligned<nint>((void*)at));
            case Native.String:
                return CString0(Unsafe.ReadUnaligned<nint>((void*)at));
            case Native.Bool:
                return (*(byte*)at & 1) != 0;
            default:
                throw Err(CNotImpl, $"reading {k}");
        }
    }

    static void WriteNative(Native k, FfiMemory m, long offset, Value v)
    {
        bool swap = m.Swaps;
        switch (k)
        {
            case Native.Int8:
            case Native.UInt8:
                byte b = k == Native.Int8 ? (byte)ToI32(v) : (byte)ToU32(v);
                *(byte*)m.Check(offset, 1, true) = b;
                break;
            case Native.Int16:
            case Native.UInt16:
                ushort s = k == Native.Int16 ? (ushort)ToI32(v) : (ushort)ToU32(v);
                Unsafe.WriteUnaligned((void*)m.Check(offset, 2, true), swap ? BinaryPrimitives.ReverseEndianness(s) : s);
                break;
            case Native.Int32:
            case Native.UInt32:
            case Native.Long or Native.ULong when FfiPlatform.LongSize == 4:
                uint i = k is Native.Int32 or Native.Long ? (uint)ToI32(v) : ToU32(v);
                Unsafe.WriteUnaligned((void*)m.Check(offset, 4, true), swap ? BinaryPrimitives.ReverseEndianness(i) : i);
                break;
            case Native.Int64:
            case Native.UInt64:
            case Native.Long:
            case Native.ULong:
                ulong l = k is Native.Int64 or Native.Long ? (ulong)ToLong(v) : ToU64(v);
                Unsafe.WriteUnaligned((void*)m.Check(offset, 8, true), swap ? BinaryPrimitives.ReverseEndianness(l) : l);
                break;
            case Native.Float32:
                float f = (float)ToF64(v);
                Unsafe.WriteUnaligned((void*)m.Check(offset, 4, true), f);
                break;
            case Native.Float64:
                double d = ToF64(v);
                Unsafe.WriteUnaligned((void*)m.Check(offset, 8, true), d);
                break;
            case Native.Pointer:
                nint p = AddressIn(v);
                Unsafe.WriteUnaligned((void*)m.Check(offset, nint.Size, true), p);
                break;
            case Native.Bool:
                bool t = Truthy(v);
                *(byte*)m.Check(offset, 1, true) = t ? (byte)1 : (byte)0;
                break;
            case Native.String:
                throw Err(CArgumentError, "Cannot set :string fields");
            default:
                throw Err(CNotImpl, $"writing {k}");
        }
        GC.KeepAlive(m);
    }

    static Value ReadNative(Native k, FfiMemory m, long offset)
    {
        if (k == Native.String && m.Address == 0)
            return Nil;
        var v = ReadNative(k, m.Check(offset, SizeOf(k), false), m.Swaps);
        GC.KeepAlive(m);
        return v;
    }

    static int SizeOf(Native k) =>
        k switch
        {
            Native.Int8 or Native.UInt8 or Native.Bool => 1,
            Native.Int16 or Native.UInt16 => 2,
            Native.Int32 or Native.UInt32 or Native.Float32 => 4,
            Native.Long or Native.ULong => FfiPlatform.LongSize,
            Native.Int64 or Native.UInt64 or Native.Float64 => 8,
            Native.LongDouble => 16,
            Native.Void or Native.VarArgs => 1,
            _ => nint.Size,
        };

    static bool IsSimple(Native k) =>
        k is >= Native.Int8 and <= Native.Float64 or Native.Pointer or Native.String or Native.Bool;

    static nint AddressIn(Value v)
    {
        if (v.O is FfiMemory m && ClassOf(v).Is(CFfiPointer))
            return m.Address;
        if (v.IsNil)
            return 0;
        if (IsI(v))
            return (nint)ToU64(v);
        if (Responds(v, "to_ptr"))
            return Mem(Send(v, "to_ptr")).Address;
        throw Err(CArgumentError, "value is not a pointer");
    }

    static FfiMemory Mem(Value v) =>
        v.O as FfiMemory ?? throw Err(CTypeError, $"wrong argument type {Named(v)} (expected FFI::AbstractMemory)");

    internal static Value NewPointer(nint address)
    {
        if (address == 0)
            return ffiNull;
        return new FfiMemory(CFfiPointer) { Address = address, Size = FfiMemory.Unbounded, Reads = true, Writes = true };
    }

    internal static Value CString0(nint at) =>
        at == 0 ? Nil : new RString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)at).ToArray()) { Enc = REnc.Binary };

    static FfiMemory Slice(FfiMemory m, RClass c, long offset, long size)
    {
        m.CheckBounds(offset, size == FfiMemory.Unbounded ? 1 : size);
        return new FfiMemory(c)
        {
            Address = m.Address + (nint)offset,
            Size = size,
            Reads = m.Reads,
            Writes = m.Writes,
            Swaps = m.Swaps,
            TypeSize = m.TypeSize,
            Keeps = m,
        };
    }

    static int FfiSizeOf(Value type)
    {
        if (IsI(type))
            return ToI32(type);
        if (type.O is RSymbol && ffiTypeDefs.Try(type, out var known) && known.O is FfiType t)
            return t.Size;
        return ToI32(type.O is RSymbol ? Send(CFfi, "type_size", type) : Send(type, "size"));
    }

    static FfiType FfiLookup(Value name)
    {
        if (name.O is FfiType t)
            return t;
        if (name.O is RSymbol or RString)
            if (ffiCustomTypes.Try(name, out var v) && v.O is FfiType || ffiTypeDefs.Try(name, out v) && v.O is FfiType)
                return (FfiType)v.O;
        return null;
    }

    public static void Define()
    {
        if (ffiDefined)
            return;
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64))
            throw Err(CLoadError, "ffi: only Linux on x64 and arm64 is supported so far");
        ffiDefined = true;
        (ffiTypeDefs, ffiCustomTypes) = (new(), new());
        CFfi = Cl("FFI", null, true);
        RClass In(RClass outer, string name, RClass super, Func<RClass, RObject> alloc = null)
        {
            var c = new RClass(outer.Name + "::" + name, super) { Allocator = alloc };
            outer.K[name] = c;
            return c;
        }
        RClass Module(string name)
        {
            var c = new RClass("FFI::" + name, null, true);
            CFfi.K[name] = c;
            return c;
        }
        CFfi.K["TypeDefs"] = ffiTypeDefs;
        void ModuleFunction(RClass m, string name, int min, int max, FN f)
        {
            DA(m, name, min, max, f);
            DA(Sing(m), name, min, max, f);
        }
        ModuleFunction(CFfi, "custom_typedefs", 0, 0, (s, b, a) => ffiCustomTypes);
        DA(Sing(CFfi), "_async_cb_dispatcher_atfork_child", 0, 0, (s, b, a) => Nil);
        CFfiNull = In(CFfi, "NullPointerError", CRuntimeError);

        var platform = Module("Platform");
        platform.K["LITTLE_ENDIAN"] = 1234L;
        platform.K["BIG_ENDIAN"] = 4321L;
        platform.K["BYTE_ORDER"] = BitConverter.IsLittleEndian ? 1234L : 4321L;
        if (OperatingSystem.IsLinux() && !RuntimeInformation.RuntimeIdentifier.Contains("musl"))
            platform.K["GNU_LIBC"] = Frozen(new RString("libc.so.6"));
        foreach (
            var (name, kind) in new[]
            {
                ("INT8", Native.Int8), ("INT16", Native.Int16), ("INT32", Native.Int32), ("INT64", Native.Int64),
                ("LONG", Native.Long), ("FLOAT", Native.Float32), ("DOUBLE", Native.Float64), ("ADDRESS", Native.Pointer),
            }
        )
            platform.K[name + "_SIZE"] = platform.K[name + "_ALIGN"] = SizeOf(kind) * 8L;

        DefineFfiTypes(In, Module("NativeType"));
        DefineFfiMemory(In);
        DefineFfiStructs(In);
        DefineFfiCalls(In, Module);
    }

    delegate RClass FfiClassMaker(RClass outer, string name, RClass super, Func<RClass, RObject> alloc = null);

    static void DefineFfiTypes(FfiClassMaker In, RClass nativeType)
    {
        CFfiType = In(CFfi, "Type", CObject, c => new FfiType(c));
        var builtin = In(CFfiType, "Builtin", CFfiType, c => throw Err(CNoMethodError, "undefined method 'new' for class FFI::Type::Builtin"));
        static FfiType T(Value v) => (FfiType)v.O;
        DA(CFfiType, "initialize", 1, 1, (s, b, a) =>
        {
            if (a[0].O is FfiType from)
                (T(s).Kind, T(s).Size, T(s).Align) = (from.Kind, from.Size, from.Align);
            else if (a[0].O == null)
                T(s).Kind = (Native)a[0].N;
            else
                throw Err(CArgumentError, "wrong type");
            s.O.Frozen = true;
            return s;
        });
        D0(CFfiType, "size", s => (long)T(s).Size);
        D0(CFfiType, "alignment", s => (long)T(s).Align);
        D0(CFfiType, "inspect", s =>
            V($"#<{ClassOf(s).Real().Label}::{T(s).Name ?? AddressOf(s.O)} size={T(s).Size} alignment={T(s).Align}>")
        );
        void Builtin(Native kind, string name, params string[] aliases)
        {
            int size = SizeOf(kind);
            var t = new FfiType(builtin) { Kind = kind, Size = size, Align = size, Name = name, Frozen = true };
            CFfiType.K[name] = nativeType.K[name] = CFfi.K["TYPE_" + name] = t;
            foreach (var alias in aliases)
                CFfiType.K[alias] = t;
        }
        Builtin(Native.Void, "VOID");
        Builtin(Native.Int8, "INT8", "SCHAR", "CHAR");
        Builtin(Native.UInt8, "UINT8", "UCHAR");
        Builtin(Native.Int16, "INT16", "SHORT", "SSHORT");
        Builtin(Native.UInt16, "UINT16", "USHORT");
        Builtin(Native.Int32, "INT32", "INT", "SINT");
        Builtin(Native.UInt32, "UINT32", "UINT");
        Builtin(Native.Int64, "INT64", "LONG_LONG", "SLONG_LONG");
        Builtin(Native.UInt64, "UINT64", "ULONG_LONG");
        Builtin(Native.Long, "LONG", "SLONG");
        Builtin(Native.ULong, "ULONG");
        Builtin(Native.Float32, "FLOAT32", "FLOAT");
        Builtin(Native.Float64, "FLOAT64", "DOUBLE");
        Builtin(Native.LongDouble, "LONGDOUBLE");
        Builtin(Native.Pointer, "POINTER");
        Builtin(Native.String, "STRING");
        Builtin(Native.BufferIn, "BUFFER_IN");
        Builtin(Native.BufferOut, "BUFFER_OUT");
        Builtin(Native.BufferInOut, "BUFFER_INOUT");
        Builtin(Native.Bool, "BOOL");
        Builtin(Native.VarArgs, "VARARGS");

        var mapped = In(CFfiType, "Mapped", CFfiType, c => new FfiMapped(c) { Kind = Native.Mapped });
        static FfiMapped M(Value v) => (FfiMapped)v.O;
        DA(mapped, "initialize", 1, 1, (s, b, a) =>
        {
            foreach (var needed in new[] { "native_type", "to_native", "from_native" })
                if (!Responds(a[0], needed))
                    throw Err(CNoMethodError, needed + " method not implemented");
            var m = M(s);
            m.To = Send(a[0], "native_type").O as FfiType ?? throw Err(CTypeError, "native_type did not return instance of FFI::Type");
            (m.Converter, m.Size, m.Align, m.Frozen) = (a[0], m.To.Size, m.To.Align, true);
            return s;
        });
        D0(mapped, "type", s => M(s).To);
        D0(mapped, "native_type", s => M(s).To);
        D0(mapped, "converter", s => M(s).Converter);
        DA(mapped, "to_native", 0, -1, (s, b, a) => Send(M(s).Converter, "to_native", a));
        DA(mapped, "from_native", 0, -1, (s, b, a) => Send(M(s).Converter, "from_native", a));

        var array = In(CFfi, "ArrayType", CFfiType, c => new FfiArray(c) { Kind = Native.Array });
        CFfiType.K["Array"] = array;
        DA(array, "initialize", 2, 2, (s, b, a) =>
        {
            var t = (FfiArray)s.O;
            t.Element = a[0].O as FfiType ?? throw Err(CTypeError, $"wrong argument type {Named(a[0])} (expected FFI::Type)");
            t.Length = (int)ToU32(a[1]);
            (t.Size, t.Align) = (t.Element.Size * t.Length, t.Element.Align);
            return s;
        });
        D0(array, "length", s => (long)((FfiArray)s.O).Length);
        D0(array, "elem_type", s => ((FfiArray)s.O).Element);
    }

    static void DefineFfiMemory(FfiClassMaker In)
    {
        var M = CFfiMemory = In(CFfi, "AbstractMemory", CObject, c => throw Err(CNoMethodError, $"undefined method 'new' for class {c.Label}"));
        void Number(Native k, params string[] names)
        {
            int size = SizeOf(k);
            Value Get(Value s, long at) => ReadNative(k, Mem(s), at);
            Value Put(Value s, long at, Value v)
            {
                WriteNative(k, Mem(s), at, v);
                return s;
            }
            Value GetAll(Value s, long at, long count)
            {
                var m = Mem(s);
                nint from = count > 0 ? m.Check(at, count * size, false) : 0;
                if (count <= 0)
                    m.CheckBounds(at, count * size);
                var r = new Value[Math.Max(0, count)];
                for (int i = 0; i < r.Length; i++)
                    r[i] = ReadNative(k, from + i * size, m.Swaps);
                GC.KeepAlive(m);
                return new RArray(r);
            }
            Value PutAll(Value s, long at, Value v)
            {
                var m = Mem(s);
                var all = (v.O as RArray ?? throw Err(CTypeError, $"wrong argument type {Named(v)} (expected Array)")).ToArray();
                if (all.Length > 0)
                    m.Check(at, (long)all.Length * size, true);
                else
                    m.CheckBounds(at, 0);
                for (int i = 0; i < all.Length; i++)
                    WriteNative(k, m, at + (long)i * size, all[i]);
                return s;
            }
            foreach (var n in names)
            {
                D1(M, "get_" + n, (s, o) => Get(s, ToLong(o)));
                D0(M, "read_" + n, s => Get(s, 0));
                Def(M, "put_" + n, new Bi2((s, o, v) => Put(s, ToLong(o), v)));
                D1(M, "write_" + n, (s, v) => Put(s, 0, v));
                Def(M, "get_array_of_" + n, new Bi2((s, o, c) => GetAll(s, ToLong(o), ToLong(c))));
                D1(M, "read_array_of_" + n, (s, c) => GetAll(s, 0, ToLong(c)));
                Def(M, "put_array_of_" + n, new Bi2((s, o, v) => PutAll(s, ToLong(o), v)));
                D1(M, "write_array_of_" + n, (s, v) => PutAll(s, 0, v));
            }
        }
        Number(Native.Int8, "int8", "char");
        Number(Native.UInt8, "uint8", "uchar");
        Number(Native.Int16, "int16", "short");
        Number(Native.UInt16, "uint16", "ushort");
        Number(Native.Int32, "int32", "int");
        Number(Native.UInt32, "uint32", "uint");
        Number(Native.Int64, "int64", "long_long");
        Number(Native.UInt64, "uint64", "ulong_long");
        Number(Native.Long, "long");
        Number(Native.ULong, "ulong");
        Number(Native.Float32, "float32", "float");
        Number(Native.Float64, "float64", "double");
        Number(Native.Pointer, "pointer");

        D0(M, "clear", s =>
        {
            NativeMemory.Clear((void*)Mem(s).Check(0, 0, true), (nuint)Mem(s).Size);
            GC.KeepAlive(s.O);
            return s;
        });
        foreach (var n in new[] { "total", "size", "length" })
            D0(M, n, s => Mem(s).Size);
        D0(M, "type_size", s => (long)Mem(s).TypeSize);
        FfiType Simple(Value name, string problem) =>
            FfiLookup(name) is { } t && IsSimple(t.Kind) ? t : throw Err(CArgumentError, $"{problem} type '{ToS(name)}'");
        Def(M, "get", new Bi2((s, t, o) => ReadNative(Simple(t, "undefined").Kind, Mem(s), ToLong(o))));
        DA(M, "put", 3, 3, (s, b, a) =>
        {
            WriteNative(Simple(a[0], "unsupported").Kind, Mem(s), ToLong(a[1]), a[2]);
            return Nil;
        });
        RString Bytes(nint at, long length) => new(new ReadOnlySpan<byte>((void*)at, checked((int)length)).ToArray()) { Enc = REnc.Binary };
        DA(M, "get_string", 1, 2, (s, b, a) =>
        {
            var m = Mem(s);
            long at = ToLong(a[0]),
                length = a.Length > 1 && !a[1].IsNil ? ToLong(a[1]) : m.Size - at;
            nint from = m.Check(at, length, false);
            int end = length > int.MaxValue
                ? MemoryMarshal.CreateReadOnlySpanFromNullTerminated((byte*)from).Length
                : new ReadOnlySpan<byte>((void*)from, (int)length).IndexOf((byte)0);
            Value r = Bytes(from, end < 0 ? length : end);
            GC.KeepAlive(m);
            return r;
        });
        DA(M, "put_string", 2, 2, (s, b, a) =>
        {
            var text = (a[1].O as RString ?? throw Err(CTypeError, $"wrong argument type {Named(a[1])} (expected String)")).Settled;
            nint to = Mem(s).Check(ToLong(a[0]), text.L + 1L, true);
            text.Sp.CopyTo(new((void*)to, text.L));
            *(byte*)(to + text.L) = 0;
            GC.KeepAlive(s.O);
            return s;
        });
        Value GetBytes(Value s, long at, long length)
        {
            Value r = Bytes(Mem(s).Check(at, length, false), length);
            GC.KeepAlive(s.O);
            return r;
        }
        Value PutBytes(Value s, Value[] a)
        {
            var text = (a[1].O as RString ?? throw Err(CTypeError, $"wrong argument type {Named(a[1])} (expected String)")).Settled;
            long from = a.Length > 2 ? ToLong(a[2]) : 0;
            if (from < 0)
                throw Err(CRangeError, "index cannot be less than zero");
            long length = a.Length > 3 ? ToLong(a[3]) : text.L - from;
            if (from + length > text.L)
                throw Err(CRangeError, "index+length is greater than size of string");
            nint to = Mem(s).Check(ToLong(a[0]), length, true);
            text.Sp.Slice((int)from, (int)length).CopyTo(new((void*)to, (int)length));
            GC.KeepAlive(s.O);
            return s;
        }
        DA(M, "get_bytes", 2, 2, (s, b, a) => GetBytes(s, ToLong(a[0]), ToLong(a[1])));
        DA(M, "read_bytes", 1, 1, (s, b, a) => GetBytes(s, 0, ToLong(a[0])));
        DA(M, "put_bytes", 2, 4, (s, b, a) => PutBytes(s, a));
        DA(M, "write_bytes", 1, 3, (s, b, a) => PutBytes(s, [0L, .. a]));
        Value Strings(Value s, long at, Value count)
        {
            var m = Mem(s);
            var r = new RArray();
            if (!count.IsNil)
            {
                int n = ToI32(count);
                nint from = m.Check(at, (long)n * nint.Size, false);
                for (int i = 0; i < n; i++)
                    r.Push(CString0(((nint*)from)[i]));
            }
            else
                for (m.Check(at, nint.Size, false); at < m.Size - nint.Size; at += nint.Size)
                {
                    nint p = *(nint*)(m.Address + at);
                    if (p == 0)
                        break;
                    r.Push(CString0(p));
                }
            GC.KeepAlive(m);
            return r;
        }
        DA(M, "get_array_of_string", 1, 2, (s, b, a) => Strings(s, ToLong(a[0]), a.Length > 1 ? a[1] : Nil));
        DA(M, "read_array_of_string", 0, 1, (s, b, a) => Strings(s, 0, a.Length > 0 ? a[0] : Nil));
        D1(M, "[]", (s, i) => Send(s, "+", (long)ToU64(i) * Mem(s).TypeSize));
        Def(M, "__copy_from__", new Bi2((s, from, length) =>
        {
            Buffer.MemoryCopy((void*)Mem(from).Address, (void*)Mem(s).Address, long.MaxValue, ToI32(length));
            GC.KeepAlive(s.O);
            GC.KeepAlive(from.O);
            return s;
        }));
        D0(M, "freeze", s =>
        {
            Mem(s).Writes = false;
            s.O.Frozen = true;
            return s;
        });

        var P = CFfiPointer = In(CFfi, "Pointer", M, c => new FfiMemory(c) { Reads = true, Writes = true });
        DA(P, "initialize", 1, 2, (s, b, a) =>
        {
            var m = Mem(s);
            int size = a.Length > 1 ? FfiSizeOf(a[0]) : 1;
            if (IsI(a[^1]))
            {
                (m.Address, m.Size) = ((nint)ToU64(a[^1]), FfiMemory.Unbounded);
                m.Reads = m.Writes = m.Address != 0;
            }
            else if (a[^1].O is FfiMemory from && ClassOf(a[^1]).Is(CFfiPointer))
                (m.Address, m.Size, m.Reads, m.Writes, m.Swaps, m.Keeps) = (from.Address, from.Size, from.Reads, from.Writes, from.Swaps, from);
            else
                throw Err(CTypeError, "wrong argument type, expected Integer or FFI::Pointer");
            m.TypeSize = size;
            return s;
        });
        DA(P, "initialize_copy", 1, 1, (s, b, a) =>
        {
            FfiMemory to = Mem(s),
                from = Mem(a[0]);
            if (from.Size == FfiMemory.Unbounded)
                throw Err(CRuntimeError, "cannot duplicate unbounded memory area");
            if (!from.Reads || !from.Writes)
                throw Err(CRuntimeError, "cannot duplicate unreadable/unwritable memory area");
            to.Allocate(from.Size, 1, false);
            to.TypeSize = from.TypeSize;
            Buffer.MemoryCopy((void*)from.Address, (void*)to.Address, from.Size, from.Size);
            GC.KeepAlive(from);
            return s;
        });
        foreach (var n in new[] { "inspect", "to_s" })
            D0(P, n, s =>
                V($"#<{ClassOf(s).Real().Label} address={Hex(Mem(s).Address)}{(Mem(s).Size == FfiMemory.Unbounded ? "" : $" size={Mem(s).Size}")}>")
            );
        long Rest(FfiMemory m, long offset) => m.Size == FfiMemory.Unbounded ? m.Size : m.Size - offset;
        D1(P, "+", (s, o) => Slice(Mem(s), CFfiPointer, ToLong(o), Rest(Mem(s), ToLong(o))));
        Def(P, "slice", new Bi2((s, o, l) => Slice(Mem(s), CFfiPointer, ToLong(o), ToLong(l))));
        D0(P, "null?", s => Mem(s).Address == 0);
        foreach (var n in new[] { "address", "to_i" })
            D0(P, n, s => OfU64((ulong)Mem(s).Address));
        D1(P, "==", (s, o) => o.IsNil ? Mem(s).Address == 0 : o.O is FfiMemory m && ClassOf(o).Is(CFfiPointer) && m.Address == Mem(s).Address);
        Value Order(Value s, Value[] a, RClass c)
        {
            var m = Mem(s);
            if (a.Length == 0)
                return RSymbol.Get(m.Swaps == BitConverter.IsLittleEndian ? "big" : "little");
            bool? little = (a[0].O as RSymbol)?.Name switch
            {
                "little" => true,
                "big" or "network" => false,
                null => BitConverter.IsLittleEndian,
                _ => c == CFfiPointer ? throw Err(CArgumentError, "unknown byte order") : BitConverter.IsLittleEndian,
            };
            if (little == BitConverter.IsLittleEndian)
                return s;
            var r = Slice(m, c, 0, m.Size);
            r.Swaps = true;
            return r;
        }
        DA(P, "order", 0, 1, (s, b, a) => Order(s, a, CFfiPointer));
        D0(P, "free", s =>
        {
            Fz(s.O);
            var m = Mem(s);
            if (m.Owned == null)
                Warn($"calling free on non allocated pointer {Inspect(s)}");
            m.Owned?.Free();
            m.Owned = null;
            return s;
        });
        D1(P, "autorelease=", (s, on) =>
        {
            Fz(s.O);
            if (Mem(s).Owned is { } owned)
                if (Truthy(on))
                    GC.ReRegisterForFinalize(owned);
                else
                    GC.SuppressFinalize(owned);
            Mem(s).AutoRelease = Truthy(on);
            return on;
        });
        D0(P, "autorelease?", s => Mem(s).AutoRelease);
        ffiNull = new FfiMemory(CFfiPointer) { Size = FfiMemory.Unbounded };
        P.K["NULL"] = ffiNull;

        var MP = CFfiMemoryPointer = In(CFfi, "MemoryPointer", P, c => new FfiMemory(c) { Reads = true, Writes = true });
        void Allocate(FfiMemory m, Value[] a) =>
            m.Allocate(FfiSizeOf(a[0]), a.Length > 1 ? ToLong(a[1]) : 1, a.Length < 3 || a[2].IsNil || Truthy(a[2]));
        DA(MP, "__initialize", 1, 3, (s, b, a) =>
        {
            Allocate(Mem(s), a);
            Mem(s).AutoRelease = true;
            return s;
        });
        D0(MP, "__free", s =>
        {
            Mem(s).Owned?.Free();
            Mem(s).Owned = null;
            return s;
        });
        DA(Sing(MP), "from_string", 1, 1, (s, b, a) =>
        {
            var text = ToStr(a[0]);
            var r = Send(s, "new", 1L, text.L + 1L, false);
            Send(r, "put_string", 0L, text);
            return r;
        });

        var B = CFfiBuffer = In(CFfi, "Buffer", M, c => new FfiMemory(c) { Reads = true, Writes = true });
        DA(B, "__initialize", 1, 3, (s, b, a) =>
        {
            var m = Mem(s);
            long size = FfiSizeOf(a[0]),
                count = a.Length > 1 ? ToLong(a[1]) : 1;
            // no finalizer, unlike a MemoryPointer: .NET frees the array
            var bytes = GC.AllocateArray<byte>(checked((int)(size * count)) + 8, pinned: true);
            nint at = (nint)Unsafe.AsPointer(ref bytes[0]);
            (m.Keeps, m.Address, m.Size, m.TypeSize) = (bytes, (at + 7) & ~7, size * count, (int)size);
            return s;
        });
        DA(B, "initialize_copy", 1, 1, (s, b, a) =>
        {
            FfiMemory to = Mem(s),
                from = Mem(a[0]);
            to.Allocate(from.Size, 1, false);
            to.TypeSize = from.TypeSize;
            Buffer.MemoryCopy((void*)from.Address, (void*)to.Address, from.Size, from.Size);
            GC.KeepAlive(from);
            return s;
        });
        D1(B, "+", (s, o) => Slice(Mem(s), CFfiBuffer, ToLong(o), Mem(s).Size - ToLong(o)));
        Def(B, "slice", new Bi2((s, o, l) => Slice(Mem(s), CFfiBuffer, ToLong(o), ToLong(l))));
        D0(B, "inspect", s => V($"#<FFI:Buffer:{AddressOf(s.O)} address={Hex(Mem(s).Address)} size={Mem(s).Size}>"));
        DA(B, "order", 0, 1, (s, b, a) => Order(s, a, CFfiBuffer));
    }

    sealed class Bi2(Func<Value, Value, Value, Value> f) : M2
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public override Value Call2(Value s, Proc b, Value x, Value y) => f(s, x, y);
    }
}
