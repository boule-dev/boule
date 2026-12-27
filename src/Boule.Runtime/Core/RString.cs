using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>A Ruby string: a mutable byte buffer with an encoding. Only B[0..L] is meaningful.</summary>
public sealed class RString : RBasic
{
    /// <summary>What literals and new strings get. Null until the encodings have been created.</summary>
    public static REnc DefaultEnc;

    public byte[] B
    {
        [MethodImpl(256)]
        get => Unsafe.As<byte[]>(Content);
        set => Content = value;
    }

    public int L;

    /// <summary>
    /// A match still refers to this buffer. Appending is fine, because a match knows its own length, and so is taking a new
    /// buffer. Changing bytes in place is not.
    /// </summary>
    public bool Shared;

    /// <summary>Made from a .NET string, which is why it is frozen. Only for the error message.</summary>
    internal bool FromNet;

    /// <summary>.NET has passed it as a RubyString, and gets that object back.</summary>
    internal bool Held;

    /// <summary>
    /// An IO::Buffer changes this string, so nobody else may. Frozen is set as well, because every method that changes a string looks at that.
    /// </summary>
    internal bool Locked;

    /// <summary>What frozen? says.</summary>
    internal bool IsFrozen => Frozen && !Locked;

    byte encoding; // its number, which takes less space than a reference. 0 means DefaultEnc
    REnc enc
    {
        get => REnc.ByNumber[encoding];
        set => encoding = value == null ? (byte)0 : value.Number;
    }

    byte range; // 0 unknown, 1 ASCII only, 2 valid, 3 broken
    int chars = -1;

    void Grow(int capacity)
    {
        var all = B;
        Array.Resize(ref all, capacity);
        B = all;
    }

    public RString(byte[] b, int l = -1)
        : base(RT.CString)
    {
        B = b;
        L = l < 0 ? b.Length : l;
    }

    public RString(string s)
        : this(System.Text.Encoding.UTF8.GetBytes(s)) { }

    public REnc Enc
    {
        get => enc ?? DefaultEnc;
        set
        {
            enc = value;
            range = 0;
            chars = -1;
        }
    }

    public Span<byte> Sp => B.AsSpan(0, L);

    /// <summary>The text for .NET code. Bytes that are not valid characters are lost, so do not build results from it.</summary>
    public override string ToString()
    {
        if (Ascii || Enc == null || Enc.Kind == REnc.Shape8.Utf8 || Enc == REnc.Binary)
            return System.Text.Encoding.UTF8.GetString(B, 0, L);
        try
        {
            return Enc.Net?.GetString(B, 0, L) ?? System.Text.Encoding.Latin1.GetString(B, 0, L);
        }
        catch (System.Text.DecoderFallbackException)
        {
            return System.Text.Encoding.Latin1.GetString(B, 0, L);
        }
    }

    int Range
    {
        get
        {
            if (range != 0)
                return range;
            var e = Enc;
            if ((e == null || e.AsciiCompatible) && System.Text.Ascii.IsValid(Sp))
                return range = 1;
            if (e == null || e.Kind == REnc.Shape8.Utf8)
                return range = (byte)(System.Text.Unicode.Utf8.IsValid(Sp) ? 2 : 3);
            for (int i = 0; i < L; )
            {
                i += e.Len(B, i, L, out bool ok);
                if (!ok)
                    return range = 3;
            }
            return range = 2;
        }
    }

    public bool Ascii => Range == 1;
    public bool Valid => Range != 3;

    /// <summary>One byte per character, so character and byte positions agree.</summary>
    public bool OneByte => enc != null && enc.Kind == REnc.Shape8.Single || Range == 1;

    public void Touch()
    {
        range = 0;
        chars = -1;
    }

    public void Append(ReadOnlySpan<byte> s)
    {
        if (L + s.Length > B.Length)
            Grow(Math.Max(L + s.Length, B.Length * 2));
        s.CopyTo(B.AsSpan(L));
        L += s.Length;
        Touch();
    }

    public void Set(byte[] b)
    {
        Shared = false;
        B = b;
        L = b.Length;
        Touch();
    }

    /// <summary>Takes over another string's contents and encoding.</summary>
    public void Set(RString o)
    {
        enc = o.enc;
        Set(o.Sp.ToArray());
    }

    /// <summary>Length in bytes of the character at byte position i.</summary>
    public int CharLen(int i) =>
        B[i] < 0x80 && (enc == null || enc.AsciiCompatible)
            ? 1
            : (Enc ?? REnc.Utf8).Len(B, i, L, out _);

    public int Chars()
    {
        if (OneByte)
            return L;
        if (chars >= 0)
            return chars;
        int n = 0;
        if (Range == 2 && Enc.Kind == REnc.Shape8.Utf8)
        {
            foreach (var b in Sp)
                if ((b & 0xC0) != 0x80)
                    n++;
        }
        else
            for (int i = 0; i < L; i += CharLen(i))
                n++;
        return chars = n;
    }

    /// <summary>Byte position of the ch-th character, L when there are fewer.</summary>
    public int ByteOff(int ch)
    {
        if (OneByte)
            return Math.Min(ch, L);
        int i = 0;
        while (ch-- > 0 && i < L)
            i += CharLen(i);
        return i;
    }

    /// <summary>Number of characters before a byte position.</summary>
    public int CharIndex(int off)
    {
        if (OneByte)
            return off;
        int n = 0;
        for (int i = 0; i < off; i += CharLen(i))
            n++;
        return n;
    }

    /// <summary>Whether a byte position is the start of a character (or the end).</summary>
    public bool OnBoundary(int off)
    {
        if (OneByte || off == 0 || off == L)
            return off <= L;
        if (Enc.Kind == REnc.Shape8.Utf8 && Valid)
            return (B[off] & 0xC0) != 0x80;
        int i = 0;
        while (i < off)
            i += CharLen(i);
        return i == off;
    }

    /// <summary>Start of the character that ends at byte position end.</summary>
    public int PrevChar(int end)
    {
        if (OneByte)
            return end - 1;
        if (Enc.Kind == REnc.Shape8.Utf8)
        {
            int i = end - 1;
            while (i > 0 && end - i < 4 && (B[i] & 0xC0) == 0x80)
                i--;
            return i + CharLen(i) == end ? i : end - 1;
        }
        int p = 0;
        for (int i = 0; i < end; i += CharLen(i))
            p = i;
        return p;
    }

    public RString Sub(int from, int to) => new(B[from..to]) { enc = enc };

    public RString New(byte[] b) => new(b) { enc = enc };

    /// <summary>First position at or after from where t occurs on a character boundary, or -1.</summary>
    public int Find(RString t, int from)
    {
        while (from <= L)
        {
            int i = B.AsSpan(from, L - from).IndexOf(t.Sp);
            if (i < 0)
                return -1;
            i += from;
            if (OnBoundary(i))
                return i;
            from = i + 1;
        }
        return -1;
    }

    /// <summary>Last position at or before from where t occurs on a character boundary, or -1.</summary>
    public int FindLast(RString t, int from)
    {
        for (int i = Math.Min(from, L - t.L); i >= 0; i--)
        {
            i = B.AsSpan(0, i + t.L).LastIndexOf(t.Sp);
            if (t.L == 0)
                i = Math.Min(from, L);
            if (i < 0)
                return -1;
            if (OnBoundary(i))
                return i;
        }
        return -1;
    }
}
