using Boule.Runtime;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace Boule.StandardLibrary;

/// <summary>What the C part of the ffi gem calls NativeType.</summary>
public enum Native
{
    None,
    Void,
    Int8,
    UInt8,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Int64,
    UInt64,
    Long,
    ULong,
    Float32,
    Float64,
    LongDouble,
    Pointer,
    String,
    BufferIn,
    BufferOut,
    BufferInOut,
    Bool,
    VarArgs,
    Function,
    Struct,
    Array,
    Mapped,
}

/// <summary>An FFI::Type.</summary>
public class FfiType(RClass c) : RObject(c)
{
    internal override bool SharesWhenFrozen => true;

    public Native Kind;
    public int Size,
        Align = 1;
    public string Name;

    /// <summary>The type behind a mapped one, otherwise itself.</summary>
    public virtual FfiType Real => this;

    /// <summary>What stands for it in the signature of a call: always a type without references, so .NET converts nothing.</summary>
    public virtual Type Net =>
        Kind switch
        {
            Native.Void => typeof(void),
            Native.Int8 => typeof(sbyte),
            Native.UInt8 or Native.Bool => typeof(byte),
            Native.Int16 => typeof(short),
            Native.UInt16 => typeof(ushort),
            Native.Int32 => typeof(int),
            Native.UInt32 => typeof(uint),
            Native.Int64 => typeof(long),
            Native.UInt64 => typeof(ulong),
            Native.Long => FfiPlatform.LongSize == 8 ? typeof(long) : typeof(int),
            Native.ULong => FfiPlatform.LongSize == 8 ? typeof(ulong) : typeof(uint),
            Native.Float32 => typeof(float),
            Native.Float64 => typeof(double),
            Native.Pointer or Native.String or Native.BufferIn or Native.BufferOut or Native.BufferInOut or Native.Function =>
                typeof(nint),
            Native.LongDouble => throw RT.Err(RT.CNotImpl, "long double is not supported: .NET has no such type"),
            _ => throw RT.Err(RT.CArgumentError, $"Invalid parameter type: {Kind}"),
        };

    /// <summary>Its fields as numbers, for the layout of a struct around it.</summary>
    public virtual void Flatten(int at, List<(int, Type)> into)
    {
        if (Kind == Native.LongDouble)
            throw RT.Err(RT.CNotImpl, "a struct with a long double cannot be passed by value: .NET has no such type");
        into.Add((at, Net));
    }
}

public static class FfiPlatform
{
    public static readonly int LongSize = OperatingSystem.IsWindows() ? 4 : nint.Size;
}

public sealed class FfiMapped(RClass c) : FfiType(c)
{
    internal override IEnumerable<Value> Refers => [Converter, To];

    public Value Converter = RT.Nil;
    public FfiType To;
    public override FfiType Real => To;
    public override Type Net => To.Net;

    public override void Flatten(int at, List<(int, Type)> into) => To.Flatten(at, into);
}

public sealed class FfiArray(RClass c) : FfiType(c)
{
    internal override IEnumerable<Value> Refers => [Element];

    public FfiType Element;
    public int Length;

    public override void Flatten(int at, List<(int, Type)> into)
    {
        for (int i = 0; i < Length; i++)
            Element.Flatten(at + i * Element.Size, into);
    }
}

public sealed class FfiField(RClass c) : RObject(c)
{
    internal override bool SharesWhenFrozen => true;
    internal override IEnumerable<Value> Refers => [Type];

    public RSymbol Name;
    public int Offset;
    public FfiType Type;
    public bool NeedsReference;

    /// <summary>Whether C# can read and write it. Otherwise the get and put methods of the field do.</summary>
    public bool Simple;
}

public sealed class FfiLayout(RClass c) : FfiType(c)
{
    internal override IEnumerable<Value> Refers => [Fields, Names];

    public readonly Dictionary<RBasic, FfiField> Map = new(ReferenceEqualityComparer.Instance);
    public RArray Fields,
        Names;
    Type net;

    static readonly ModuleBuilder types = AssemblyBuilder
        .DefineDynamicAssembly(new AssemblyName("Boule.Ffi.Structs"), AssemblyBuilderAccess.Run)
        .DefineDynamicModule("Structs");
    static int count;

    /// <summary>
    /// A .NET struct with the same numbers at the same places. The JIT works out from it which registers the C calling convention uses.
    /// </summary>
    public override Type Net
    {
        get
        {
            lock (types)
                return net ??= Make();
        }
    }

    Type Make()
    {
        var fields = new List<(int At, Type Type)>();
        Flatten(0, fields);
        var b = types.DefineType(
            "S" + ++count,
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.ExplicitLayout,
            typeof(ValueType),
            (PackingSize)Align,
            Size
        );
        int i = 0;
        foreach (var (at, type) in fields.Distinct())
            b.DefineField("f" + i++, type, FieldAttributes.Public).SetOffset(at);
        return b.CreateType();
    }

    public override void Flatten(int at, List<(int, Type)> into)
    {
        foreach (var f in Fields.ToArray())
            ((FfiField)f.O).Type.Flatten(at + ((FfiField)f.O).Offset, into);
    }
}

public sealed class FfiByValue(RClass c) : FfiType(c)
{
    internal override IEnumerable<Value> Refers => [Of, Layout];

    public RClass Of;
    public FfiLayout Layout;
    public override Type Net => Layout.Net;

    public override void Flatten(int at, List<(int, Type)> into) => Layout.Flatten(at, into);
}

/// <summary>An FFI::AbstractMemory. An address with a size, and with what must live as long as it.</summary>
public class FfiMemory(RClass c) : RObject(c)
{
    internal override bool SharesWhenFrozen => true;
    internal override IEnumerable<Value> Refers => Keeps is RBasic kept ? [kept] : [];

    public nint Address;
    public long Size;
    public int TypeSize = 1;
    public bool Reads,
        Writes,
        Swaps;
    public object Keeps;
    public bool AutoRelease;

    public const long Unbounded = long.MaxValue;

    // apart from this object's own finalizer, because most pointers own nothing
    public sealed unsafe class Block
    {
        public nint At;
        readonly long pressure;

        public Block(long size, bool clear)
        {
            try
            {
                At = (nint)(clear ? NativeMemory.AllocZeroed((nuint)size) : NativeMemory.Alloc((nuint)size));
            }
            catch (OutOfMemoryException)
            {
                GC.SuppressFinalize(this);
                throw RT.Err(RT.CNoMem, $"Failed to allocate memory size={size} bytes");
            }
            if (size > 0) // the garbage collector sees only this small object
                GC.AddMemoryPressure(pressure = size);
        }

        public void Free()
        {
            var at = Interlocked.Exchange(ref At, 0);
            if (at == 0)
                return;
            NativeMemory.Free((void*)at);
            if (pressure != 0)
                GC.RemoveMemoryPressure(pressure);
            GC.SuppressFinalize(this);
        }

        ~Block() => Free();
    }

    public Block Owned;

    public void Allocate(long size, long count, bool clear)
    {
        long bytes = size * count;
        if (bytes < 0)
            throw RT.Err(RT.CNoMem, $"Failed to allocate memory size={bytes} bytes");
        Owned = new(bytes, clear);
        (Address, Size, TypeSize, Reads, Writes) = (Owned.At, bytes, (int)size, true, true);
    }

    public nint Check(long offset, long length, bool write)
    {
        if (!(write ? Writes : Reads))
            throw RT.Err(
                Address == 0 ? Ffi.CFfiNull : RT.CRuntimeError,
                $"invalid memory {(write ? "write" : "read")} at address={Ffi.Hex(Address)}"
            );
        CheckBounds(offset, length);
        return Address + (nint)offset;
    }

    public void CheckBounds(long offset, long length)
    {
        if ((offset | length | (offset + length) | (Size - (offset + length))) < 0)
            throw RT.Err(RT.CIndexError, $"Memory access offset={offset} size={length} is out of bounds");
    }
}

public sealed class FfiStruct(RClass c) : RObject(c)
{
    internal override bool SharesWhenFrozen => true;
    internal override IEnumerable<Value> Refers => References == null ? [Layout, Pointer] : [Layout, Pointer, .. References.Values];

    public FfiLayout Layout;
    public Value Pointer = RT.Nil;
    public Dictionary<FfiField, Value> References;
}

public sealed class FfiInlineArray(RClass c) : RObject(c)
{
    internal override bool SharesWhenFrozen => true;
    internal override IEnumerable<Value> Refers => [Memory, Field, Type];

    public FfiMemory Memory;
    public FfiField Field;
    public FfiArray Type;
}

public sealed class FfiLibrary(RClass c) : RObject(c)
{
    internal override bool SharesWhenFrozen => true;

    public nint Handle;
}
