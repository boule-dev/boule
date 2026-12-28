using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;

namespace Boule.Runtime;

/// <summary>
/// File names and environment variables of Unix as C# strings. There they are bytes that need not be UTF-8. A byte that is not part of a UTF-8
/// character becomes a character from U+DC80 to U+DCFF, which no other text has alone, so that the way back gives the same bytes. .NET's own
/// methods would replace it, and use another file.
/// </summary>
[CustomMarshaller(typeof(string), MarshalMode.ManagedToUnmanagedIn, typeof(Argument))]
static unsafe class RawText
{
    const int Base = 0xDC00;
    const char First = '\uDC80',
        Last = '\uDCFF';

    public static string Of(ReadOnlySpan<byte> bytes)
    {
        if (System.Text.Unicode.Utf8.IsValid(bytes))
            return Encoding.UTF8.GetString(bytes);
        var text = new StringBuilder(bytes.Length);
        Span<char> units = stackalloc char[2];
        while (!bytes.IsEmpty)
            if (Rune.DecodeFromUtf8(bytes, out var rune, out int length) == OperationStatus.Done)
            {
                text.Append(units[..rune.EncodeToUtf16(units)]);
                bytes = bytes[length..];
            }
            else
            {
                text.Append((char)(Base + bytes[0]));
                bytes = bytes[1..];
            }
        return text.ToString();
    }

    /// <summary>The same for a String that may know already what its bytes are.</summary>
    public static string Of(RString s) => s.Ascii || s.Enc == REnc.Utf8 && s.Valid ? Encoding.UTF8.GetString(s.Sp) : Of(s.Sp);

    /// <summary>A C string, which can be null.</summary>
    public static string Of(byte* text) => text == null ? null : Of(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(text));

    public static byte[] Bytes(string text)
    {
        if (IsPlain(text))
            return Encoding.UTF8.GetBytes(text);
        var bytes = new byte[Encoding.UTF8.GetMaxByteCount(text.Length)];
        return bytes[..Write(text, bytes)];
    }

    /// <summary>The same with \0 at the end, as C wants it.</summary>
    public static byte[] ForC(string text) => [.. Bytes(text), 0];

    /// <summary>A Ruby String with the bytes that the text stands for.</summary>
    public static RString ToRuby(string text, REnc encoding) => new(text) { Enc = encoding };

    /// <summary>The order of the bytes.</summary>
    public static int Compare(string a, string b)
    {
        int same = a.AsSpan().CommonPrefixLength(b);
        if (same == a.Length || same == b.Length)
            return a.Length - b.Length;
        return a[same] < Base && b[same] < Base ? a[same] - b[same] : Bytes(a).AsSpan().SequenceCompareTo(Bytes(b));
    }

    /// <summary>Whether it is ordinary text.</summary>
    public static bool IsPlain(string text) => !text.AsSpan().ContainsAnyInRange(First, Last);

    static int Write(ReadOnlySpan<char> text, Span<byte> bytes)
    {
        int written = 0;
        while (!text.IsEmpty)
        {
            Rune.DecodeFromUtf16(text, out var rune, out int length); // U+FFFD for half a character
            if (length == 1 && text[0] is >= First and <= Last)
                bytes[written++] = (byte)(text[0] - Base);
            else
                written += rune.EncodeToUtf8(bytes[written..]);
            text = text[length..];
        }
        return written;
    }

    /// <summary>Gives such a text to a C function.</summary>
    public ref struct Argument
    {
        byte* text;
        bool allocated;

        public static int BufferSize => 256;

        /// <param name="buffer">On the stack.</param>
        public void FromManaged(string managed, Span<byte> buffer)
        {
            if (managed == null)
                return;
            int most = Encoding.UTF8.GetMaxByteCount(managed.Length) + 1;
            allocated = most > buffer.Length;
            text = allocated ? (byte*)NativeMemory.Alloc((nuint)most) : (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference(buffer));
            var bytes = new Span<byte>(text, allocated ? most : buffer.Length);
            text[IsPlain(managed) ? Encoding.UTF8.GetBytes(managed, bytes) : Write(managed, bytes)] = 0;
        }

        public readonly byte* ToUnmanaged() => text;

        public readonly void Free()
        {
            if (allocated)
                NativeMemory.Free(text);
        }
    }
}
