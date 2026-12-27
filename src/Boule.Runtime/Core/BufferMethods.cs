using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Boule.Runtime;

/// <summary>IO::Buffer. The methods that call a block are in prelude.rb.</summary>
public static partial class RT
{
    static RClass CBuffer,
        CLockedError,
        CMaskError;
    internal static RClass CAccessError,
        CAllocationError,
        CInvalidatedError;

    static int warnedOfBuffers;

    internal static int FlagsForSize(nuint size) => size >= (nuint)Environment.SystemPageSize ? BufferObj.Mapped : BufferObj.Internal;

    static BufferObj NewBuffer(RClass c)
    {
        if (Interlocked.Exchange(ref warnedOfBuffers, 1) == 0 && Truthy(Send(CObject.K["Warning"], "[]", RSymbol.Get("experimental"))))
            Warn("IO::Buffer is experimental and both the Ruby and C interface may change in the future!");
        return new(c);
    }

    static BufferObj BufferFrom(Value v) => v.O as BufferObj ?? throw Err(CTypeError, $"wrong argument type {Named(v)} (expected IO::Buffer)");

    // ---- arguments

    /// <summary>The 64 bits of a number that C code takes as a long long.</summary>
    static ulong Bits64(Value v, bool signed)
    {
        var type = signed ? "long long" : "unsigned long long";
        double most = signed ? 9.2233720368547758e18 : 1.8446744073709552e19;
        if (v.IsFlo && !(v.D < most && v.D >= -9.2233720368547758e18))
            throw OutOfRange(v.D, type);
        if (v.IsNil || signed && v.O is RString)
            throw Err(CTypeError, signed ? $"no implicit conversion from {(v.IsNil ? "nil" : "string")}" : "no implicit conversion of nil into Integer");
        var n = ToInteger(v);
        return n.O == null ? (ulong)n.N
            : !signed && BI(n) is var big && big <= ulong.MaxValue && big >= long.MinValue ? (ulong)big
            : throw Err(CRangeError, $"bignum too big to convert into '{type}'");
    }

    /// <summary>A size, offset or the like, which must be an Integer already.</summary>
    static nuint Natural(Value v, string name)
    {
        if (!IsI(v))
            throw Err(CTypeError, "not an Integer");
        return v.O == null && v.N < 0 || v.O is RBig { V.Sign: < 0 } ? throw Err(CArgumentError, name + " can't be negative!") : (nuint)Bits64(v, false);
    }

    static nuint RestFrom(BufferObj b, nuint offset) =>
        offset <= b.Part.Size ? b.Part.Size - offset : throw Err(CArgumentError, "The given offset is bigger than the buffer size!");

    /// <summary>Two arguments that may be left out or nil: where a part of the buffer starts, and how long it is.</summary>
    static (nuint Offset, nuint Length) PartFrom(BufferObj b, Value offset, Value length)
    {
        var start = offset.IsNil ? 0 : Natural(offset, "Offset");
        return (start, length.IsNil ? RestFrom(b, start) : Natural(length, "Length"));
    }

    static Value At(Value[] a, int i) => i < a.Length ? a[i] : Nil;

    static bool Fits(nuint offset, nuint length, nuint size) => offset <= size && length <= size - offset;

    // ---- access

    static BufferPart ForReading(BufferObj b) => ForReading(b.Part);

    static BufferPart ForReading(BufferPart part) =>
        part.IsValid ? part : throw Err(CInvalidatedError, "Buffer has been invalidated!");

    static BufferPart ForWriting(BufferObj b) => ForWriting(b.Part);

    static BufferPart ForWriting(BufferPart part)
    {
        if (part.ReadOnly || part.Memory is RString { IsFrozen: true } or BufferObj { Frozen: true })
            throw Err(CAccessError, "Buffer is not writable!");
        return part.IsValid ? part : throw Err(CInvalidatedError, "Buffer is invalid!");
    }

    static void CheckRange(BufferPart part, nuint offset, nuint length)
    {
        if (!Fits(offset, length, part.Size))
            throw Err(CArgumentError, "Specified offset+length is bigger than the buffer size!");
    }

    /// <summary>For slices: the buffer whose memory they show, or the String.</summary>
    static BufferPart PartOf(BufferObj b, nuint offset, nuint length)
    {
        var part = ForReading(b);
        CheckRange(part, offset, length);
        return part.IsSlice ? part with { Offset = part.Offset + offset, Size = length } : new(b, offset, length, part.ReadOnly, part.IsNull);
    }

    /// <summary>Copies into a buffer, as copy and set_string do.</summary>
    /// <param name="a">The offset in the buffer, the length and the offset in the source.</param>
    static Value CopyInto(BufferObj b, BufferPart from, ReadOnlySpan<Value> a)
    {
        var offset = a.Length > 0 ? Natural(a[0], "Offset") : 0;
        var start = a.Length > 2 ? Natural(a[2], "Offset") : 0;
        if (start > from.Size)
            throw Err(CArgumentError, "The given source offset is bigger than the source itself!");
        var length = a.Length > 1 && !a[1].IsNil ? Natural(a[1], "Length") : from.Size - start;
        var part = ForWriting(b);
        CheckRange(part, offset, length);
        if (!Fits(start, length, from.Size))
            throw Err(CArgumentError, "The computed source range exceeds the size of the source buffer!");
        using var to = new BufferBytes(part, true); // first, because this may give a String new memory
        using var source = new BufferBytes(from);
        if (length > 0)
            BufferBytes.Copy(ref source.At(start), ref to.At(offset), length);
        return Big(length);
    }

    /// <summary>How two buffers compare: the smaller one is less, and then the bytes count.</summary>
    static unsafe long Compare(BufferObj x, BufferObj y)
    {
        BufferPart first = ForReading(x),
            second = ForReading(y);
        if (first.Size != second.Size)
            return first.Size < second.Size ? -1 : 1;
        using var one = new BufferBytes(first);
        using var other = new BufferBytes(second);
        fixed (byte* p = &one.At(0), q = &other.At(0))
            for (nuint at = 0, part; at < one.Size; at += part)
            {
                part = Math.Min(one.Size - at, 1 << 30);
                Span<byte> left = new(p + at, (int)part),
                    right = new(q + at, (int)part);
                int same = left.CommonPrefixLength(right);
                if (same < left.Length)
                    return left[same] - right[same];
            }
        return 0;
    }

    // ---- values

    static RSymbol CheckSymbol(Value v) => v.O as RSymbol ?? throw Err(CTypeError, $"wrong argument type {Named(v)} (expected Symbol)");

    /// <summary>What a type like :U16 stands for. A capital letter means big endian.</summary>
    /// <param name="Kind">u, s or f: unsigned, signed or a floating point number.</param>
    readonly record struct ItemType(char Kind, bool BigEndian, int Size)
    {
        public static ItemType Of(Value v)
        {
            var name = CheckSymbol(v).Name;
            int size = name.Length is < 2 or > 4
                ? 0
                : name.AsSpan(1) switch
                {
                    "8" => 1,
                    "16" => 2,
                    "32" => 4,
                    "64" => 8,
                    "128" => 16,
                    _ => 0,
                };
            bool known = name.Length > 0 && name[0] switch
            {
                'U' or 'S' => size > 0,
                'u' or 's' => size > 1,
                'F' or 'f' => size is 4 or 8,
                _ => false,
            };
            return known ? new((char)(name[0] | 0x20), name[0] < 'a', size) : throw Err(CArgumentError, "Invalid type name!");
        }

        public Value Read(ReadOnlySpan<byte> from)
        {
            UInt128 bits = (Size, BigEndian) switch
            {
                (1, _) => from[0],
                (2, true) => BinaryPrimitives.ReadUInt16BigEndian(from),
                (2, false) => BinaryPrimitives.ReadUInt16LittleEndian(from),
                (4, true) => BinaryPrimitives.ReadUInt32BigEndian(from),
                (4, false) => BinaryPrimitives.ReadUInt32LittleEndian(from),
                (8, true) => BinaryPrimitives.ReadUInt64BigEndian(from),
                (8, false) => BinaryPrimitives.ReadUInt64LittleEndian(from),
                (_, true) => BinaryPrimitives.ReadUInt128BigEndian(from),
                _ => BinaryPrimitives.ReadUInt128LittleEndian(from),
            };
            return (Kind, Size) switch
            {
                ('f', 4) => new Value((double)BitConverter.UInt32BitsToSingle((uint)bits)),
                ('f', _) => new Value(BitConverter.UInt64BitsToDouble((ulong)bits)),
                ('s', 1) => (long)(sbyte)bits,
                ('s', 2) => (long)(short)bits,
                ('s', 4) => (long)(int)bits,
                ('s', 8) => (long)bits,
                ('s', _) => Big((Int128)bits),
                (_, < 8) => (long)bits,
                _ => Big(bits),
            };
        }

        /// <summary>The bits of a value. This may call methods of the program.</summary>
        public UInt128 BitsOf(Value v)
        {
            if (Kind == 'f')
            {
                if (v.O is RString || v.IsNil)
                    throw Err(CTypeError, "no implicit conversion to float from " + (v.IsNil ? "nil" : "string"));
                double number = PackFloat(v);
                return Size == 4 ? BitConverter.SingleToUInt32Bits((float)number) : BitConverter.DoubleToUInt64Bits(number);
            }
            if (Size == 16)
            {
                if (!IsI(v))
                    throw Err(CTypeError, "not an integer");
                var n = BI(v);
                if (Kind == 'u')
                    return n.Sign < 0 ? throw Err(CRangeError, "negative integer cannot be converted to unsigned 128-bit integer")
                        : n > UInt128.MaxValue ? throw Err(CRangeError, "bignum too big to convert into 'unsigned 128-bit integer'")
                        : (UInt128)n;
                return n < Int128.MinValue || n > Int128.MaxValue
                    ? throw Err(CRangeError, "bignum too big to convert into 'signed 128-bit integer'")
                    : (UInt128)(Int128)n;
            }
            if (Size == 8)
                return Bits64(v, Kind == 's');
            return Kind == 'u' ? ToUInt(v) : (uint)ToInt(v);
        }

        public void Write(Span<byte> to, UInt128 bits)
        {
            switch (Size, BigEndian)
            {
                case (1, _):
                    to[0] = (byte)bits;
                    break;
                case (2, true):
                    BinaryPrimitives.WriteUInt16BigEndian(to, (ushort)bits);
                    break;
                case (2, false):
                    BinaryPrimitives.WriteUInt16LittleEndian(to, (ushort)bits);
                    break;
                case (4, true):
                    BinaryPrimitives.WriteUInt32BigEndian(to, (uint)bits);
                    break;
                case (4, false):
                    BinaryPrimitives.WriteUInt32LittleEndian(to, (uint)bits);
                    break;
                case (8, true):
                    BinaryPrimitives.WriteUInt64BigEndian(to, (ulong)bits);
                    break;
                case (8, false):
                    BinaryPrimitives.WriteUInt64LittleEndian(to, (ulong)bits);
                    break;
                case (_, true):
                    BinaryPrimitives.WriteUInt128BigEndian(to, bits);
                    break;
                default:
                    BinaryPrimitives.WriteUInt128LittleEndian(to, bits);
                    break;
            }
        }

        public void CheckFits(nuint offset, nuint size)
        {
            if (!Fits(offset, (nuint)Size, size))
                throw Err(CArgumentError, $"Type extends beyond end of buffer! (offset={offset} > size={size})");
        }
    }

    static Value GetElement(in BufferBytes bytes, ItemType type, ref nuint offset)
    {
        type.CheckFits(offset, bytes.Size);
        var value = type.Read(System.Runtime.InteropServices.MemoryMarshal.CreateReadOnlySpan(ref bytes.At(offset), type.Size));
        offset += (nuint)type.Size;
        return value;
    }

    static void SetElement(BufferObj b, Value typeName, ref nuint offset, Value value)
    {
        var type = ItemType.Of(typeName);
        type.CheckFits(offset, ForWriting(b).Size);
        var bits = type.BitsOf(value);
        using var bytes = new BufferBytes(ForWriting(b), true);
        type.CheckFits(offset, bytes.Size);
        type.Write(System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref bytes.At(offset), type.Size), bits);
        offset += (nuint)type.Size;
    }

    /// <summary>Calls something while the buffer is locked, so that Ruby code called meanwhile cannot take the memory away.</summary>
    static T WithLock<T>(BufferObj b, Func<T> use)
    {
        bool mine = b.TryLock();
        try
        {
            return use();
        }
        finally
        {
            if (mine)
                b.Unlock();
        }
    }

    /// <summary>The arguments of each and values: a type, where to start and how many. All can be left out.</summary>
    static (Value Type, nuint Offset, nuint Count) ElementsFrom(BufferObj b, Value[] a)
    {
        var part = ForReading(b);
        var type = a.Length > 0 ? a[0] : RSymbol.Get("U8");
        CheckSymbol(type);
        var offset = a.Length > 1 ? Natural(a[1], "Offset") : 0;
        return (type, offset, a.Length > 2 ? Natural(a[2], "Count") : Rest());

        nuint Rest() =>
            offset <= part.Size ? (part.Size - offset) / (nuint)ItemType.Of(type).Size : throw Err(CArgumentError, "The given offset is bigger than the buffer size!");
    }

    // ---- masks

    /// <summary>
    /// Combines each byte with one of the mask, which starts again when it ends. Without a mask, inverts the bytes.
    /// </summary>
    /// <param name="to">May be the same as from.</param>
    static unsafe void Combine(byte* to, byte* from, nuint count, byte* mask, nuint maskSize, char operation)
    {
        // short masks, such as the four bytes of a WebSocket, are repeated, so that the loop below can take many bytes at once
        const int longEnough = 256;
        byte* repeated = stackalloc byte[2 * longEnough];
        if (maskSize < longEnough)
        {
            var whole = longEnough / maskSize * maskSize;
            for (nuint i = 0; i < whole; i++)
                repeated[i] = mask[i % maskSize];
            mask = repeated;
            maskSize = whole;
        }
        for (nuint start = 0; start < count; start += maskSize)
        {
            nuint n = Math.Min(maskSize, count - start),
                i = 0;
            byte* target = to + start,
                source = from + start;
            for (; i + (nuint)Vector<byte>.Count <= n; i += (nuint)Vector<byte>.Count)
            {
                Vector<byte> x = Vector.Load(source + i),
                    y = Vector.Load(mask + i);
                Vector.Store(operation == '&' ? x & y : operation == '|' ? x | y : x ^ y, target + i);
            }
            for (; i < n; i++)
                target[i] = (byte)(operation == '&' ? source[i] & mask[i] : operation == '|' ? source[i] | mask[i] : source[i] ^ mask[i]);
        }
    }

    /// <summary>One of the operators, with a new buffer for the result.</summary>
    /// <param name="mask">Null for ~.</param>
    static unsafe Value Combined(BufferObj b, BufferObj mask, char operation)
    {
        BufferPart part = ForReading(b),
            with = mask == null ? null : ForReading(mask);
        if (with?.Size == 0)
            throw Err(CMaskError, "Zero-length mask given!");
        var result = NewBuffer(CBuffer);
        result.Allocate(part.Size, FlagsForSize(part.Size));
        byte ones = 0xff;
        using var from = new BufferBytes(part);
        using var other = with == null ? default : new BufferBytes(with);
        using var to = new BufferBytes(result.Part);
        fixed (byte* source = &from.At(0), given = &other.At(0), target = &to.At(0))
            Combine(target, source, part.Size, mask == null ? &ones : given, mask == null ? 1 : with.Size, operation);
        return result;
    }

    static (object Memory, nuint Start, nuint End) PlaceOf(BufferPart part) =>
        part.Memory is BufferObj { Part: var whole }
            ? (whole.Memory, whole.Offset + part.Offset, whole.Offset + part.Offset + part.Size)
            : (part.Memory, part.Offset, part.Offset + part.Size);

    static unsafe Value CombineInPlace(BufferObj b, BufferObj mask, char operation)
    {
        BufferPart part = b.Part, // once, because another thread can change them meanwhile
            with = mask?.Part;
        if (mask != null)
        {
            if (with.Size == 0)
                throw Err(CMaskError, "Zero-length mask given!");
            var (memory, start, end) = PlaceOf(part);
            var (its, itsStart, itsEnd) = PlaceOf(with);
            if (memory != null && memory == its && start < itsEnd && itsStart < end)
                throw Err(CMaskError, "Mask overlaps source buffer!");
        }
        byte ones = 0xff;
        using var to = new BufferBytes(ForWriting(part), true);
        using var other = mask == null ? default : new BufferBytes(ForReading(with));
        fixed (byte* target = &to.At(0), given = &other.At(0))
            Combine(target, target, to.Size, mask == null ? &ones : given, mask == null ? 1 : other.Size, operation);
        return b;
    }

    // ---- text

    static unsafe string Describe(BufferObj b)
    {
        var part = b.Part;
        nint address = 0;
        if (!part.IsNull && part.IsValid)
        {
            using var bytes = new BufferBytes(part);
            fixed (byte* p = &bytes.At(0))
                address = (nint)p;
        }
        var text = new StringBuilder($"#<{b.Class.Real().Label} 0x{address:x16}+{part.Size}");
        void Add(bool yes, string word)
        {
            if (yes)
                text.Append(' ').Append(word);
        }
        Add(part.IsNull, "NULL");
        Add(b.Has(BufferObj.External), "EXTERNAL");
        Add(b.Has(BufferObj.Internal), "INTERNAL");
        Add(b.Has(BufferObj.Mapped), "MAPPED");
        Add(b.Has(BufferObj.File), "FILE");
        Add(b.Has(BufferObj.Shared), "SHARED");
        Add(b.Has(BufferObj.Locked), "LOCKED");
        Add(b.Has(BufferObj.Private), "PRIVATE");
        Add(b.Has(BufferObj.ReadOnly), "READONLY");
        Add(part.IsSlice, "SLICE");
        Add(!part.IsValid, "INVALID");
        return text.Append('>').ToString();
    }

    static void HexDump(StringBuilder to, BufferPart part, nuint offset, nuint end, int width, bool first)
    {
        using var bytes = new BufferBytes(part);
        var text = new char[width];
        for (; offset < end; offset += (nuint)width)
        {
            to.Append(first ? "0x" : "\n0x").Append(((ulong)offset).ToString("x8")).Append(' ');
            first = false;
            int n = (int)Math.Min((nuint)width, end - offset);
            for (int i = 0; i < n; i++)
            {
                byte value = bytes.At(offset + (nuint)i);
                text[i] = value is >= 32 and < 127 ? (char)value : '.';
                to.Append(' ').Append(value.ToString("x2"));
            }
            to.Append(' ', 3 * (width - n)).Append(' ').Append(text, 0, n);
        }
    }

    // ---- files

    static BufferObj MapFile(RClass c, Value[] a)
    {
        var io = a[0].O as IoObj;
        long fileSize = io != null ? StatusOf(OpenFileOf(io)).Size : ToLong(Send(a[0], "size"));
        if (fileSize <= 0)
            throw Err(CArgumentError, "Invalid negative or zero file size!");
        long offset = 0;
        var size = (nuint)fileSize;
        if (a.Length > 1 && !a[1].IsNil)
        {
            size = Natural(a[1], "Size");
            if (size == 0)
                throw Err(CArgumentError, "Size can't be zero!");
            if (size > (nuint)fileSize)
                throw Err(CArgumentError, "Size can't be larger than file size!");
        }
        if (a.Length > 2)
        {
            offset = ToLong(a[2]);
            if (offset < 0)
                throw Err(CArgumentError, "Offset can't be negative!");
            var rest = (nuint)Math.Max(0, fileSize - offset);
            if (rest == 0 || !a[1].IsNil && rest < size)
                throw Err(CArgumentError, "Offset too large!");
            size = Math.Min(size, rest);
        }
        int wanted = a.Length > 3 ? FlagsFrom(a[3]) : 0;
        if (OperatingSystem.IsWindows())
            throw NotHere("map");
        bool alone = (wanted & BufferObj.Private) != 0;
        NativeMemoryBlock Map(Microsoft.Win32.SafeHandles.SafeFileHandle handle) =>
            NativeMemoryBlock.Map(handle, offset, size, (wanted & BufferObj.ReadOnly) == 0, !alone)
            ?? throw SystemError(System.Runtime.InteropServices.Marshal.GetLastPInvokeError(), "- io_buffer_map_file:mmap");
        NativeMemoryBlock memory;
        if (io != null)
            memory = WithHandle(OpenFileOf(io), Map);
        else if (Responds(a[0], "fileno"))
        {
            using var handle = new Microsoft.Win32.SafeHandles.SafeFileHandle(ToInt(Send(a[0], "fileno")), false);
            memory = Map(handle);
        }
        else
            throw Err(CTypeError, $"expected IO or #fileno, {Named(a[0])} given");
        var b = NewBuffer(c);
        b.Part = new(memory, 0, size, (wanted & BufferObj.ReadOnly) != 0);
        b.Flags = wanted & BufferObj.ReadOnly | (alone ? BufferObj.Private : BufferObj.External | BufferObj.Shared) | BufferObj.Mapped | BufferObj.File;
        return b;
    }

    static int FlagsFrom(Value v)
    {
        Natural(v, "Flags");
        const int known =
            BufferObj.External | BufferObj.Internal | BufferObj.Mapped | BufferObj.Shared | BufferObj.Locked | BufferObj.Private | BufferObj.ReadOnly;
        return (int)ToUInt(v) & known;
    }

    /// <summary>
    /// read, write, pread and pwrite. They use neither the buffers nor the encodings of the IO, and give errors as negative numbers.
    /// </summary>
    /// <param name="a">The IO, for pread and pwrite the position in the file, and then the length and the offset in the buffer.</param>
    static unsafe Value Transfer(BufferObj b, Value[] a, bool write, bool positioned)
    {
        long from = positioned ? ToLong(a[1]) : 0;
        int next = positioned ? 2 : 1;
        var (offset, length) = PartFrom(b, At(a, next + 1), At(a, next));
        var file = IoFrom(a[0]);
        CheckRange(ForReading(b), offset, length);
        var io = OpenFileOf(file);
        return WithLock(b, () =>
        {
            var part = write ? ForReading(b) : ForWriting(b);
            CheckRange(part, offset, length); // again, because another thread may have made it smaller
            using var bytes = new BufferBytes(part, !write);
            fixed (byte* start = &bytes.At(0))
            {
                byte* at = start + offset;
                var size = bytes.Size - offset;
                if (!positioned)
                    return write ? io.WriteRaw(at, size, length) : io.ReadRaw(at, size, length);
                var handle = HandleOf(write ? io.Sink : io.Inner);
                try
                {
                    return UnixStream.TransferAt(handle, at, size, length, from, write);
                }
                catch (ObjectDisposedException)
                {
                    throw IoFile.ClosedElsewhere();
                }
            }
        });
    }

    static void BootBuffer()
    {
        var c = CBuffer = new RClass("IO::Buffer", CObject) { Allocator = NewBuffer };
        CIO.K["Buffer"] = c;
        c.Inc.Add(CComparable);
        RClass Error(string name, RClass parent)
        {
            var error = new RClass("IO::Buffer::" + name, parent);
            c.K[name] = error;
            return error;
        }
        CLockedError = Error("LockedError", CRuntimeError);
        CAllocationError = Error("AllocationError", CRuntimeError);
        CAccessError = Error("AccessError", CRuntimeError);
        CInvalidatedError = Error("InvalidatedError", CRuntimeError);
        CMaskError = Error("MaskError", CArgumentError);

        long page = Environment.SystemPageSize;
        const int littleEndian = 4,
            bigEndian = 8;
        c.K["PAGE_SIZE"] = page;
        nuint defaultSize =
            int.TryParse(Environment.GetEnvironmentVariable("RUBY_IO_BUFFER_DEFAULT_SIZE"), out int chosen) && chosen > 0 ? (nuint)chosen : (nuint)Math.Max(page, 1 << 16);
        c.K["DEFAULT_SIZE"] = (long)defaultSize;
        c.K["EXTERNAL"] = (long)BufferObj.External;
        c.K["INTERNAL"] = (long)BufferObj.Internal;
        c.K["MAPPED"] = (long)BufferObj.Mapped;
        c.K["SHARED"] = (long)BufferObj.Shared;
        c.K["LOCKED"] = (long)BufferObj.Locked;
        c.K["PRIVATE"] = (long)BufferObj.Private;
        c.K["READONLY"] = (long)BufferObj.ReadOnly;
        c.K["LITTLE_ENDIAN"] = (long)littleEndian;
        c.K["BIG_ENDIAN"] = (long)bigEndian;
        c.K["HOST_ENDIAN"] = (long)(BitConverter.IsLittleEndian ? littleEndian : bigEndian);
        c.K["NETWORK_ENDIAN"] = (long)bigEndian;

        static BufferObj B(Value v) => (BufferObj)v.O;
        var own = Sing(c);
        // the buffer and the String that it changes, or nil if it does not
        DA(own, "__for", 2, 2, (s, b, a) =>
        {
            var text = ToStr(a[0]);
            bool changes = Truthy(a[1]) && !text.IsFrozen;
            if (changes)
            {
                Fz(text); // it can be locked already
                (text.Locked, text.Frozen) = (true, true);
            }
            else if (!text.IsFrozen)
            {
                text.Shared = true;
                text = new RString(text.B, text.L) { Enc = text.Enc, Frozen = true };
            }
            var buffer = NewBuffer((RClass)s.O);
            buffer.Part = new(text, 0, (nuint)text.L, !changes);
            buffer.Flags = BufferObj.External | (changes ? 0 : BufferObj.ReadOnly);
            return new RArray([buffer, changes ? text : Nil]);
        });
        D1(own, "__unlock", (s, a) =>
        {
            if (a.O is RString { Locked: true } text)
                (text.Locked, text.Frozen) = (false, false);
            return Nil;
        });
        D1(own, "__string", (s, a) =>
        {
            long length = ToLong(a);
            return length < 0 ? throw Err(CArgumentError, "negative string size (or size too big)") : new RString(new byte[length]) { Enc = REnc.Binary };
        });
        DA(own, "map", 1, 4, (s, b, a) => MapFile((RClass)s.O, a));
        D1(own, "size_of", (s, a) => a.O is RArray types ? types.ToArray().Sum(t => (long)ItemType.Of(t).Size) : (long)ItemType.Of(a).Size);

        DA(c, "initialize", 0, 2, (s, b, a) =>
        {
            var size = a.Length > 0 ? Natural(a[0], "Size") : defaultSize;
            B(s).Allocate(size, a.Length > 1 ? FlagsFrom(a[1]) : FlagsForSize(size));
            return Nil;
        });
        c.M["initialize"].V = Vis.Private;
        D1(c, "initialize_copy", (s, a) =>
        {
            var from = ForReading(BufferFrom(a));
            B(s).Allocate(from.Size, FlagsForSize(from.Size));
            CopyInto(B(s), from, []);
            return s;
        });
        c.M["initialize_copy"].V = Vis.Private;

        D0(c, "to_s", s => new RString(Describe(B(s))) { Enc = REnc.Binary });
        D0(c, "inspect", s =>
        {
            const int most = 256,
                width = 16;
            var part = B(s).Part;
            var text = new StringBuilder(Describe(B(s)));
            if (part.IsValid)
            {
                HexDump(text, part, 0, Math.Min(part.Size, most), width, false);
                if (part.Size > most)
                    text.Append($"\n(and {part.Size - most} more bytes not printed)");
            }
            return new RString(text.ToString()) { Enc = REnc.Binary };
        });
        DA(c, "hexdump", 0, 3, (s, b, a) =>
        {
            const int widest = 1024;
            var (offset, length) = PartFrom(B(s), At(a, 0), At(a, 1));
            nuint width = a.Length > 2 ? Natural(a[2], "Width") : 16;
            if (width < 1)
                throw Err(CArgumentError, "Width must be at least 1!");
            if (width > widest)
                throw Err(CArgumentError, $"Width must be at most {widest}!");
            var part = ForReading(B(s));
            CheckRange(part, offset, length);
            if (part.IsNull)
                return Nil;
            var text = new StringBuilder();
            HexDump(text, part, offset, offset + length, (int)width, true);
            return new RString(text.ToString()) { Enc = REnc.Binary };
        });

        D0(c, "size", s => Big(B(s).Part.Size));
        D0(c, "valid?", s => B(s).Part.IsValid);
        D0(c, "null?", s => B(s).Part.IsNull);
        D0(c, "empty?", s => B(s).Part.Size == 0);
        void Asks(string name, int flag) => D0(c, name, s => B(s).Has(flag));
        Asks("external?", BufferObj.External);
        Asks("internal?", BufferObj.Internal);
        Asks("mapped?", BufferObj.Mapped);
        Asks("shared?", BufferObj.Shared);
        Asks("locked?", BufferObj.Locked);
        Asks("private?", BufferObj.Private);
        Asks("readonly?", BufferObj.ReadOnly);

        D0(c, "__lock", s => B(s).TryLock() ? Nil : throw Err(CLockedError, "Buffer already locked!"));
        D0(c, "__unlock", s =>
        {
            B(s).Unlock();
            return Nil;
        });
        D0(c, "free", s =>
        {
            if (B(s).Has(BufferObj.Locked))
                throw Err(CLockedError, "Buffer is locked!");
            B(s).Free();
            return s;
        });
        D0(c, "transfer", s =>
        {
            var from = B(s);
            if (from.Has(BufferObj.Locked))
                throw Err(CLockedError, "Cannot transfer ownership of locked buffer!");
            var to = NewBuffer(s.O.Class.Real());
            (to.Flags, to.Part) = (from.Flags, from.Part);
            from.Part = BufferPart.None;
            return to;
        });
        D1(c, "resize", (s, a) =>
        {
            var size = Natural(a, "Size");
            var it = B(s);
            var part = ForReading(it);
            if (it.Has(BufferObj.Locked))
                throw Err(CLockedError, "Cannot resize locked buffer!");
            if (part.IsNull)
                it.Allocate(size, FlagsForSize(size));
            else if (it.Has(BufferObj.External))
                throw Err(CAccessError, "Cannot resize external buffer!");
            else if (size > 0)
                it.Resize(size);
            else if (it.Has(BufferObj.Mapped))
                throw SystemError(22, "- rb_io_buffer_resize:mremap"); // EINVAL
            else
                it.Free();
            return s;
        });
        DA(c, "slice", 0, 2, (s, b, a) =>
        {
            var (offset, length) = PartFrom(B(s), At(a, 0), At(a, 1));
            var part = PartOf(B(s), offset, length);
            var slice = NewBuffer(s.O.Class.Real());
            (slice.Part, slice.Flags) = (part, part.ReadOnly ? BufferObj.ReadOnly : 0);
            return slice;
        });
        D1(c, "<=>", (s, a) => Compare(B(s), BufferFrom(a)));

        DA(c, "clear", 0, 3, (s, b, a) =>
        {
            byte value = a.Length > 0 ? (byte)ToUInt(a[0]) : (byte)0;
            var (offset, length) = PartFrom(B(s), At(a, 1), At(a, 2));
            var part = ForWriting(B(s));
            CheckRange(part, offset, length);
            using var bytes = new BufferBytes(part, true);
            unsafe
            {
                fixed (byte* start = &bytes.At(0))
                    System.Runtime.InteropServices.NativeMemory.Fill(start + offset, length, value);
            }
            return s;
        });
        DA(c, "copy", 1, 4, (s, b, a) => CopyInto(B(s), ForReading(BufferFrom(a[0])), a.AsSpan(1)));
        DA(c, "set_string", 1, 4, (s, b, a) =>
        {
            var text = ToStr(a[0]);
            return CopyInto(B(s), new(text, 0, (nuint)text.L, true), a.AsSpan(1));
        });
        DA(c, "get_string", 0, 3, (s, b, a) =>
        {
            var (offset, length) = PartFrom(B(s), At(a, 0), At(a, 1));
            var encoding = a.Length > 2 ? ToEnc(a[2]) : REnc.Binary;
            var part = ForReading(B(s));
            CheckRange(part, offset, length);
            if (length > (nuint)Array.MaxLength)
                throw Err((RClass)CObject.K["NoMemoryError"].O, "failed to allocate memory");
            var copy = new byte[length];
            using var bytes = new BufferBytes(part);
            if (length > 0)
                BufferBytes.Copy(ref bytes.At(offset), ref copy[0], length);
            return new RString(copy) { Enc = encoding };
        });

        foreach (var name in new[] { "get_value", "__get_value" }) // each needs one that no subclass changes
            DA(c, name, 2, 2, (s, b, a) =>
            {
                var offset = Natural(a[1], "Offset");
                using var bytes = new BufferBytes(ForReading(B(s)));
                return GetElement(bytes, ItemType.Of(a[0]), ref offset);
            });
        DA(c, "get_values", 2, 2, (s, b, a) =>
        {
            var offset = Natural(a[1], "Offset");
            using var bytes = new BufferBytes(ForReading(B(s)));
            var types = a[0].O as RArray ?? throw Err(CArgumentError, "Argument buffer_types should be an array!");
            var values = new RArray();
            foreach (var type in types.ToArray())
                values.Add(GetElement(bytes, ItemType.Of(type), ref offset));
            return values;
        });
        DA(c, "values", 0, 3, (s, b, a) =>
        {
            var (name, offset, count) = ElementsFrom(B(s), a);
            var values = new RArray();
            if (count == 0)
                return values;
            var type = ItemType.Of(name);
            using var bytes = new BufferBytes(ForReading(B(s)));
            for (nuint i = 0; i < count; i++)
                values.Add(GetElement(bytes, type, ref offset));
            return values;
        });
        DA(c, "__elements", 0, 3, (s, b, a) =>
        {
            var (type, offset, count) = ElementsFrom(B(s), a);
            return new RArray([type, Big(offset), Big(count), count == 0 ? 0 : ItemType.Of(type).Size]);
        });
        DA(c, "__bytes", 0, 2, (s, b, a) =>
        {
            var (_, offset, count) = ElementsFrom(B(s), [RSymbol.Get("U8"), .. a]);
            return Fits(offset, count, B(s).Part.Size)
                ? new RArray([Big(offset), Big(count)])
                : throw Err(CArgumentError, "Specified offset+count is bigger than the buffer size!");
        });
        DA(c, "set_value", 3, 3, (s, b, a) =>
        {
            ForWriting(B(s));
            var offset = Natural(a[1], "Offset");
            if (IsN(a[2])) // no Ruby code to call
                SetElement(B(s), a[0], ref offset, a[2]);
            else
                WithLock(B(s), () =>
                {
                    SetElement(B(s), a[0], ref offset, a[2]);
                    return 0;
                });
            return Big(offset);
        });
        DA(c, "set_values", 3, 3, (s, b, a) =>
        {
            ForWriting(B(s));
            var types = a[0].O as RArray ?? throw Err(CArgumentError, "Argument buffer_types should be an array!");
            var offset = Natural(a[1], "Offset");
            var values = a[2].O as RArray ?? throw Err(CArgumentError, "Argument values should be an array!");
            var (names, given) = (types.ToArray(), values.ToArray());
            if (names.Length != given.Length)
                throw Err(CArgumentError, "Argument buffer_types and values should have the same length!");
            WithLock(B(s), () =>
            {
                for (int i = 0; i < names.Length; i++)
                    SetElement(B(s), names[i], ref offset, given[i]);
                return 0;
            });
            return Big(offset);
        });

        foreach (char operation in "&|^")
            D1(c, operation.ToString(), (s, a) => Combined(B(s), BufferFrom(a), operation));
        D0(c, "~", s => Combined(B(s), null, '^'));
        D1(c, "and!", (s, a) => CombineInPlace(B(s), BufferFrom(a), '&'));
        D1(c, "or!", (s, a) => CombineInPlace(B(s), BufferFrom(a), '|'));
        D1(c, "xor!", (s, a) => CombineInPlace(B(s), BufferFrom(a), '^'));
        D0(c, "not!", s => CombineInPlace(B(s), null, '^'));

        DA(c, "read", 1, 3, (s, b, a) => Transfer(B(s), a, false, false));
        DA(c, "write", 1, 3, (s, b, a) => Transfer(B(s), a, true, false));
        DA(c, "pread", 2, 4, (s, b, a) => Transfer(B(s), a, false, true));
        DA(c, "pwrite", 2, 4, (s, b, a) => Transfer(B(s), a, true, true));
    }
}
