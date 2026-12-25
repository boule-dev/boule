using System.Buffers;
using System.Text;

namespace Boule.Runtime;

/// <summary>
/// Unicode normalization of UTF-8 text. .NET's own needs ICU, which invariant globalization mode turns off.
/// </summary>
static class Normalizer
{
    /// <summary>The values are the bits in <see cref="NormalizationData.Props"/>.</summary>
    [Flags]
    public enum Form
    {
        D = 1,
        C = 2,
        KD = 4,
        KC = 8,
    }

    const uint SBase = 0xAC00,
        LBase = 0x1100,
        VBase = 0x1161,
        TBase = 0x11A7,
        LCount = 19,
        VCount = 21,
        TCount = 28,
        SCount = LCount * VCount * TCount;

    /// <summary>Returns the normalized text, or null when s is normalized already. s must be valid UTF-8.</summary>
    public static byte[] Normalize(ReadOnlySpan<byte> s, Form form)
    {
        ArrayBufferWriter<byte> o = null;
        int copied = 0,
            at = 0;
        var seg = new Segment(form);
        while (seg.NextChange(s, ref at, out int from))
        {
            o ??= new(s.Length + 16);
            o.Write(s[copied..from]);
            o.Write(seg.Result);
            copied = at;
        }
        if (o == null)
            return null;
        o.Write(s[copied..]);
        return o.WrittenSpan.ToArray();
    }

    public static bool IsNormalized(ReadOnlySpan<byte> s, Form form)
    {
        int at = 0;
        return !new Segment(form).NextChange(s, ref at, out _);
    }

    static int Props(uint c)
    {
        var blocks = NormalizationData.Block;
        return c >> 7 < (uint)blocks.Length
            ? NormalizationData.Props[
                NormalizationData.Kind[blocks[(int)(c >> 7)] << 7 | (int)(c & 127)]
            ]
            : 0;
    }

    /// <summary>
    /// Works on one stretch of text at a time: a character that nothing before it can affect, then all that can change or join
    /// it. Everything else is only looked at.
    /// </summary>
    struct Segment(Form form)
    {
        // combining class << 56 | position << 21 | code point, so that sorting is the canonical ordering
        ulong[] chars = [];
        int n;
        byte[] utf8 = [];
        int length;

        public readonly ReadOnlySpan<byte> Result => utf8.AsSpan(0, length);

        /// <summary>Finds the next stretch from position at that normalization changes, and moves at to its end.</summary>
        public bool NextChange(ReadOnlySpan<byte> s, ref int at, out int from)
        {
            from = at;
            while (at < s.Length)
            {
                if (IsSafe(s, at, out int size))
                {
                    from = at;
                    at += size;
                    continue;
                }
                if (StartsOver(s[at..]))
                    from = at;
                do at += size;
                while (at < s.Length && !IsSafe(s, at, out size) && !StartsOver(s[at..]));
                Run(s[from..at]);
                if (!Result.SequenceEqual(s[from..at]))
                    return true;
                from = at;
            }
            return false;
        }

        readonly bool IsSafe(ReadOnlySpan<byte> s, int at, out int size)
        {
            size = 1;
            if (s[at] < 0x80)
                return true;
            Rune.DecodeFromUtf8(s[at..], out var r, out size);
            return (Props((uint)r.Value) >> 8 & (int)form) == 0;
        }

        /// <summary>
        /// U+0F73, U+0F75 and U+0F81 have class 0 but decompose into combining characters. Unicode sorts those together with
        /// the marks before them. CRuby does not, because it cuts the text here, and so do we.
        /// </summary>
        static bool StartsOver(ReadOnlySpan<byte> s) =>
            s is [0xE0, 0xBD, 0xB3 or 0xB5, ..] or [0xE0, 0xBE, 0x81, ..];

        void Run(ReadOnlySpan<byte> s)
        {
            n = 0;
            while (!s.IsEmpty)
            {
                Rune.DecodeFromUtf8(s, out var r, out int size);
                s = s[size..];
                Decompose((uint)r.Value);
            }
            Order();
            if ((form & (Form.C | Form.KC)) != 0)
                Compose();
            if (utf8.Length < n * 4)
                utf8 = new byte[Math.Max(n * 4, 64)];
            length = 0;
            for (int i = 0; i < n; i++)
                length += new Rune(Code(chars[i])).EncodeToUtf8(utf8.AsSpan(length));
        }

        static uint Code(ulong c) => (uint)c & 0x1FFFFF;

        void Add(uint c)
        {
            if (n == chars.Length)
                Array.Resize(ref chars, Math.Max(n * 2, 16));
            chars[n] = (ulong)(byte)Props(c) << 56 | (ulong)n << 21 | c;
            n++;
        }

        void Decompose(uint c)
        {
            if (c - SBase < SCount)
            {
                uint i = c - SBase,
                    t = i % TCount;
                Add(LBase + i / (VCount * TCount));
                Add(VBase + i / TCount % VCount);
                if (t != 0)
                    Add(TBase + t);
                return;
            }
            ReadOnlySpan<ushort> text = default;
            if ((form & (Form.KD | Form.KC)) != 0)
                text = Find(
                    c,
                    NormalizationData.Compatibility,
                    NormalizationData.CompatibilityStart,
                    NormalizationData.CompatibilityText
                );
            if (text.IsEmpty)
                text = Find(
                    c,
                    NormalizationData.Canonical,
                    NormalizationData.CanonicalStart,
                    NormalizationData.CanonicalText
                );
            if (text.IsEmpty)
                Add(c);
            for (int i = 0; i < text.Length; i++)
                Add(
                    char.IsHighSurrogate((char)text[i])
                        ? (uint)char.ConvertToUtf32((char)text[i], (char)text[++i])
                        : text[i]
                );
        }

        static ReadOnlySpan<ushort> Find(
            uint c,
            ReadOnlySpan<uint> keys,
            ReadOnlySpan<ushort> starts,
            ReadOnlySpan<ushort> text
        )
        {
            int i = keys.BinarySearch(c);
            return i < 0 ? default : text[starts[i]..starts[i + 1]];
        }

        /// <summary>Sorts each run of combining characters by class. Not quadratic, whatever the input.</summary>
        readonly void Order()
        {
            for (int i = 0; i < n; i++)
            {
                int from = i;
                while (i < n && chars[i] >> 56 != 0)
                    i++;
                if (i - from > 1)
                    chars.AsSpan(from, i - from).Sort();
            }
        }

        void Compose()
        {
            int starter = -1,
                last = -1, // class of the character before, -1 right after the starter
                to = 0;
            for (int i = 0; i < n; i++)
            {
                int ccc = (int)(chars[i] >> 56);
                if (starter >= 0 && last < ccc)
                {
                    uint c = Compose(Code(chars[starter]), Code(chars[i]));
                    if (c != 0)
                    {
                        chars[starter] = c;
                        continue;
                    }
                }
                if (ccc == 0)
                    starter = to;
                last = ccc == 0 ? -1 : ccc;
                chars[to++] = chars[i];
            }
            n = to;
        }

        static uint Compose(uint a, uint b)
        {
            if (a - LBase < LCount && b - VBase < VCount)
                return SBase + ((a - LBase) * VCount + b - VBase) * TCount;
            if (a - SBase < SCount && (a - SBase) % TCount == 0 && b - TBase - 1 < TCount - 1)
                return a + b - TBase;
            int i = NormalizationData.Pair.BinarySearch((ulong)a << 32 | b);
            return i < 0 ? 0 : NormalizationData.Composed[i];
        }
    }
}
