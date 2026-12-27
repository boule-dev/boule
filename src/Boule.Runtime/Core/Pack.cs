using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Boule.Runtime;

/// <summary>Array#pack and String#unpack.</summary>
public static partial class RT
{
    readonly record struct Directive(
        char C,
        int Count,
        bool Star,
        bool HasCount,
        bool Native,
        bool Big,
        bool Little
    )
    {
        /// <summary>Bytes of an integer directive, or 0.</summary>
        public int Size =>
            C switch
            {
                'c' or 'C' => 1,
                's' or 'S' or 'n' or 'v' => 2,
                'i' or 'I' or 'N' or 'V' => 4,
                'l' or 'L' => Native ? 8 : 4,
                'q' or 'Q' or 'j' or 'J' => 8,
                _ => 0,
            };
        public bool BigEndian => Big || C is 'n' or 'N';
        public bool Signed => C is 'c' or 's' or 'i' or 'l' or 'q' or 'j';
    }

    static IEnumerable<Directive> Directives(string f, bool pack)
    {
        for (int i = 0; i < f.Length; )
        {
            char c = f[i++];
            if (c is ' ' or '\t' or '\n' or '\v' or '\f' or '\r')
                continue;
            if (c == '#')
            {
                while (i < f.Length && f[i] != '\n')
                    i++;
                continue;
            }
            bool native = false,
                big = false,
                little = false;
            for (; i < f.Length && f[i] is '_' or '!' or '<' or '>' && i < f.Length; i++)
            {
                if (!(f[i] is '_' or '!' ? "sSiIlLqQjJ" : "sSiIlLqQjJ").Contains(c))
                    throw Err(CArgumentError, $"'{f[i]}' allowed only after types sSiIlLqQjJ");
                native |= f[i] is '_' or '!';
                big |= f[i] == '>';
                little |= f[i] == '<';
                if (big && little)
                    throw Err(CRangeError, "Can't use both '<' and '>'");
            }
            int count = 1;
            bool star = false,
                has = false;
            if (i < f.Length && f[i] == '*')
            {
                star = has = true;
                i++;
            }
            else if (i < f.Length && char.IsAsciiDigit(f[i]))
            {
                has = true;
                long n = 0;
                while (i < f.Length && char.IsAsciiDigit(f[i]))
                {
                    n = n * 10 + f[i++] - '0';
                    if (n > int.MaxValue)
                        throw Err(CRangeError, "pack length too big");
                }
                count = (int)n;
            }
            if (!"aAZbBhHcCsSiIlLqQjJnNvVUwmMuxX@eEfFdDgGpP".Contains(c) && !(c == '^' && !pack))
            {
                var shown = c is >= ' ' and < (char)127 ? c.ToString() : $"\\x{(int)c:x2}";
                throw Err(
                    CArgumentError,
                    c == '%'
                        ? "% is not supported"
                        : $"unknown {(pack ? "pack" : "unpack")} directive '{shown}' in '{f.Replace("\0", "\\x00")}'"
                );
            }
            yield return new(c, count, star, has, native, big, little);
        }
    }

    static Value Pack(RArray src, Value[] a)
    {
        var opt = Options(ref a);
        if (a.Length != 1)
            throw ArgErr(a.Length, 1);
        var fs = ToStr(a[0]);
        var f = Encoding.Latin1.GetString(fs.Sp);
        var o = new MemoryStream();
        RString buffer = null;
        if (opt != null && opt.Try(RSymbol.Get("buffer"), out var bv) && !bv.IsNil)
        {
            buffer =
                bv.O as RString ?? throw Err(CTypeError, $"buffer must be String, not {Named(bv)}");
            Fz(buffer);
            o.Write(buffer.Sp);
        }
        int next = 0;
        var enc = REnc.Ascii;
        bool first = true,
            keep = true;
        Value Next() =>
            src.TryGet(next++, out var v) ? v : throw Err(CArgumentError, "too few arguments");
        foreach (var d in Directives(f, true))
        {
            // the result is UTF-8 when it starts with U, US-ASCII for the text formats, binary otherwise
            if (d.C == 'U')
            {
                if (first)
                    enc = REnc.Utf8;
                keep = keep && first;
            }
            else if (d.C is not ('m' or 'M' or 'u') && enc != REnc.Utf8)
                enc = REnc.Binary;
            first = false;
            switch (d.C)
            {
                case 'a' or 'A' or 'Z':
                {
                    var v = Next();
                    var s = v.IsNil ? new RString([]) : ToStr(v);
                    int n = d.Star ? s.L + (d.C == 'Z' ? 1 : 0) : d.Count;
                    o.Write(s.B, 0, Math.Min(n, s.L));
                    for (int k = s.L; k < n; k++)
                        o.WriteByte(d.C == 'A' ? (byte)' ' : (byte)0);
                    break;
                }
                case 'b' or 'B' or 'h' or 'H':
                {
                    var v = Next();
                    var s = v.IsNil ? new RString([]) : ToStr(v);
                    int per = d.C is 'b' or 'B' ? 8 : 2,
                        bits = 8 / per,
                        n = d.Star ? s.L : d.Count;
                    for (int k = 0; k < n; k += per)
                    {
                        int x = 0;
                        for (int j = 0; j < per; j++)
                        {
                            int digit = k + j < s.L && k + j < n ? s.B[k + j] : 0;
                            digit =
                                per == 8 ? digit & 1
                                : char.IsAsciiLetter((char)digit) ? (digit & 7) + 9 & 15
                                : digit & 15;
                            x |= digit << bits * (d.C is 'b' or 'h' ? j : per - 1 - j);
                        }
                        if (k < (s.L + per - 1) / per * per || k < n && (k + per <= n || k < s.L))
                            o.WriteByte((byte)x);
                        else if (k < n)
                            o.WriteByte(0);
                    }
                    break;
                }
                case 'U':
                    for (int k = d.Star ? src.Count - next : d.Count; k > 0; k--)
                    {
                        long u =
                            PackInt(Next()) is var b && b >= 0 && b <= 0x7FFFFFFF
                                ? (long)b
                                : throw Err(CRangeError, "pack(U): value out of range");
                        o.Write(LooseUtf8(u));
                    }
                    break;
                case 'w':
                    for (int k = d.Star ? src.Count - next : d.Count; k > 0; k--)
                    {
                        var b = BI(ToInteger(Next()));
                        if (b.Sign < 0)
                            throw Err(CArgumentError, "can't compress negative numbers");
                        var l = new List<byte> { (byte)(b & 127) };
                        for (b >>= 7; !b.IsZero; b >>= 7)
                            l.Insert(0, (byte)((b & 127) | 128));
                        o.Write(l.ToArray());
                    }
                    break;
                case 'm':
                {
                    var s = ToStr(Next());
                    int line = d.HasCount && !d.Star ? d.Count / 3 * 3 : 45;
                    if (d.HasCount && !d.Star && d.Count == 0)
                    {
                        o.Write(Encoding.ASCII.GetBytes(Convert.ToBase64String(s.Sp)));
                        break;
                    }
                    if (line == 0)
                        line = 45;
                    for (int k = 0; k < s.L; k += line)
                        o.Write(
                            Encoding.ASCII.GetBytes(
                                Convert.ToBase64String(s.B, k, Math.Min(line, s.L - k)) + "\n"
                            )
                        );
                    break;
                }
                case 'M':
                    QuotedPrintable(
                        o,
                        StrOf(Next()),
                        d.HasCount && !d.Star && d.Count > 1 ? d.Count : 72
                    );
                    break;
                case 'u':
                {
                    var s = ToStr(Next());
                    int line = d.HasCount && !d.Star && d.Count > 2 ? d.Count / 3 * 3 : 45;
                    for (int k = 0; k < s.L; k += line)
                    {
                        int n = Math.Min(line, s.L - k);
                        byte U(int x) => (byte)(x == 0 ? '`' : x + 32);
                        o.WriteByte(U(n));
                        for (int j = 0; j < n; j += 3)
                        {
                            int B(int q) => j + q < n ? s.B[k + j + q] : 0;
                            int x = B(0) << 16 | B(1) << 8 | B(2);
                            o.Write([U(x >> 18), U(x >> 12 & 63), U(x >> 6 & 63), U(x & 63)]);
                        }
                        o.WriteByte((byte)'\n');
                    }
                    break;
                }
                case 'x':
                    for (int k = d.Star ? 0 : d.Count; k > 0; k--)
                        o.WriteByte(0);
                    break;
                case 'X':
                {
                    int n = d.Star ? 0 : d.Count;
                    if (n > o.Length)
                        throw Err(CArgumentError, "X outside of string");
                    o.SetLength(o.Length - n);
                    break;
                }
                case '@':
                    o.SetLength(d.Star ? 0 : (buffer?.L ?? 0) * 0 + d.Count);
                    o.Position = o.Length;
                    break;
                case 'p' or 'P':
                    throw Err(CNotImpl, "pack('p') needs raw pointers, which Boule does not have");
                default:
                {
                    int n = d.Star ? src.Count - next : d.Count;
                    Span<byte> t = stackalloc byte[8];
                    for (; n > 0; n--)
                    {
                        if (d.Size > 0)
                        {
                            var v = PackInt(Next());
                            ulong x = (ulong)(v & ulong.MaxValue);
                            for (int k = 0; k < d.Size; k++)
                                t[d.BigEndian ? d.Size - 1 - k : k] = (byte)(x >> 8 * k);
                            o.Write(t[..d.Size]);
                            continue;
                        }
                        double fl = PackFloat(Next());
                        switch (d.C)
                        {
                            case 'e' or 'f' or 'F':
                                BinaryPrimitives.WriteSingleLittleEndian(t, (float)fl);
                                o.Write(t[..4]);
                                break;
                            case 'g':
                                BinaryPrimitives.WriteSingleBigEndian(t, (float)fl);
                                o.Write(t[..4]);
                                break;
                            case 'G':
                                BinaryPrimitives.WriteDoubleBigEndian(t, fl);
                                o.Write(t);
                                break;
                            default:
                                BinaryPrimitives.WriteDoubleLittleEndian(t, fl);
                                o.Write(t);
                                break;
                        }
                    }
                    break;
                }
            }
        }
        var r = o.ToArray();
        if (buffer != null)
        {
            buffer.Set(r);
            return buffer;
        }
        return new RString(r) { Enc = enc };
    }

    static BigInteger PackInt(Value v) => BI(ToInteger(v));

    static double PackFloat(Value v)
    {
        if (v.O == null || v.IsFlo || v.O is RBig)
            return DD(v);
        if (v.IsNil || v.O is RString || !ClassOf(v).Is(CNumeric))
            throw Err(CTypeError, $"can't convert {Named(v)} into Float");
        return KernelFloat(v);
    }

    // UTF-8 without its limits: surrogates and values up to 31 bits
    static byte[] LooseUtf8(long u)
    {
        if (u < 0x80)
            return [(byte)u];
        int n =
            u < 0x800 ? 2
            : u < 0x10000 ? 3
            : u < 0x200000 ? 4
            : u < 0x4000000 ? 5
            : 6;
        var b = new byte[n];
        for (int i = n - 1; i > 0; i--, u >>= 6)
            b[i] = (byte)(0x80 | u & 63);
        b[0] = (byte)(0xFF << (8 - n) | (int)u);
        return b;
    }

    static void QuotedPrintable(MemoryStream o, RString s, int max)
    {
        int col = 0,
            prev = -1;
        for (int i = 0; i < s.L; i++)
        {
            byte c = s.B[i];
            if (c > 126 || c < 32 && c != '\n' && c != '\t' || c == '=')
            {
                o.Write(Encoding.ASCII.GetBytes($"={c:X2}"));
                col += 3;
                prev = -1;
            }
            else if (c == '\n')
            {
                if (prev is ' ' or '\t')
                    o.Write("=\n"u8);
                o.WriteByte(c);
                col = 0;
                prev = c;
            }
            else
            {
                o.WriteByte(c);
                col++;
                prev = c;
            }
            if (col > max)
            {
                o.Write("=\n"u8);
                col = 0;
                prev = '\n';
            }
        }
        if (col > 0)
            o.Write("=\n"u8);
    }

    /// <summary>unpack1, or unpack without a block.</summary>
    static Value Unpack1(RString s, Value[] a, bool one = true) =>
        Threads && a.Length == 2 && a[0].O is RString && a[1].O is RHash h && h.Try(RSymbol.Get("offset"), out var at) && IsI(at) || a is [{ O: RString }]
            ? s.Glance((a, one), static (s, x) => Unpack(s, x.a, null, x.one))
            : Unpack(s.Settled, a, null, one);

    static Value Unpack(RString s, Value[] a, Proc block, bool one)
    {
        var opt = Options(ref a);
        if (a.Length != 1)
            throw ArgErr(a.Length, 1);
        var f = Encoding.Latin1.GetString(ToStr(a[0]).Sp);
        int p = 0;
        if (opt != null && opt.Try(RSymbol.Get("offset"), out var ov))
        {
            long off = ToLong(ov);
            if (off < 0)
                throw Err(CArgumentError, "offset can't be negative");
            if (off > s.L)
                throw Err(CArgumentError, "offset outside of string");
            p = (int)off;
        }
        int start = p;
        var r = new RArray();
        foreach (var d in Directives(f, false))
        {
            foreach (var v in UnpackOne(s, d, start, x => p = x, p))
            {
                if (one)
                    return v;
                if (block != null)
                    Un(block.Call1(block.Self, null, v));
                else
                    r.Push(v);
            }
        }
        return one || block != null ? Nil : r;
    }

    static List<Value> UnpackOne(RString s, Directive d, int start, Action<int> move, int p)
    {
        var o = new List<Value>();
        int left = s.L - p;
        RString Bin(byte[] b) => new(b) { Enc = REnc.Binary };
        switch (d.C)
        {
            case 'a' or 'A' or 'Z':
            {
                int n = d.Star ? left : Math.Min(d.Count, left),
                    end = p + n,
                    stop = end;
                if (d.C == 'A')
                    while (stop > p && s.B[stop - 1] is 0 or (byte)' ' && stop > p)
                        stop--;
                if (d.C == 'Z' && Array.IndexOf(s.B, (byte)0, p, n) is >= 0 and var z)
                {
                    stop = z;
                    if (d.Star)
                        end = z + 1;
                }
                o.Add(Bin(s.B[p..stop]));
                move(end);
                break;
            }
            case 'b' or 'B' or 'h' or 'H':
            {
                int per = d.C is 'b' or 'B' ? 8 : 2,
                    bits = 8 / per,
                    n = d.Star || d.Count > left * per ? left * per : d.Count;
                var t = new byte[n];
                for (int k = 0; k < n; k++)
                {
                    int j = k % per,
                        x =
                            s.B[p + k / per] >> bits * (d.C is 'b' or 'h' ? j : per - 1 - j)
                            & ((1 << bits) - 1);
                    t[k] = (byte)"0123456789abcdef"[x];
                }
                o.Add(new RString(t) { Enc = REnc.Ascii });
                move(p + (n + per - 1) / per);
                break;
            }
            case 'U':
                for (int n = d.Star ? int.MaxValue : d.Count; n > 0 && p < s.L; n--)
                {
                    byte c = s.B[p];
                    int len =
                        c < 0x80 ? 1
                        : c < 0xC0 ? 0
                        : c < 0xE0 ? 2
                        : c < 0xF0 ? 3
                        : c < 0xF8 ? 4
                        : c < 0xFC ? 5
                        : c < 0xFE ? 6
                        : 0;
                    if (len == 0)
                        throw Err(CArgumentError, "malformed UTF-8 character");
                    if (len > s.L - p)
                        throw Err(
                            CArgumentError,
                            $"malformed UTF-8 character (expected {len} bytes, given {s.L - p} bytes)"
                        );
                    long u = len == 1 ? c : c & (0x7F >> len);
                    for (int k = 1; k < len; k++)
                        u =
                            (s.B[p + k] & 0xC0) == 0x80
                                ? u << 6 | (uint)(s.B[p + k] & 63)
                                : throw Err(CArgumentError, "malformed UTF-8 character");
                    if (
                        len > 1
                        && u
                            < (
                                len == 2 ? 0x80
                                : len == 3 ? 0x800
                                : len == 4 ? 0x10000
                                : len == 5 ? 0x200000
                                : 0x4000000
                            )
                    )
                        throw Err(CArgumentError, "redundant UTF-8 sequence");
                    o.Add(u);
                    p += len;
                }
                move(p);
                break;
            case 'w':
                for (int n = d.Star ? int.MaxValue : d.Count; n > 0 && p < s.L; n--)
                {
                    BigInteger v = 0;
                    bool end = false;
                    while (p < s.L && !end)
                    {
                        v = v << 7 | s.B[p] & 127;
                        end = s.B[p++] < 128;
                    }
                    if (end)
                        o.Add(Big(v));
                }
                move(p);
                break;
            case 'm':
                o.Add(Bin(Base64(s.B.AsSpan(p, left), d.HasCount && !d.Star && d.Count == 0)));
                move(s.L);
                break;
            case 'M':
            {
                var t = new List<byte>();
                for (int i = p; i < s.L; i++)
                {
                    if (s.B[i] != '=')
                    {
                        t.Add(s.B[i]);
                        continue;
                    }
                    if (i + 1 < s.L && s.B[i + 1] == '\n')
                        i++;
                    else if (i + 2 < s.L && s.B[i + 1] == '\r' && s.B[i + 2] == '\n')
                        i += 2;
                    else if (
                        i + 2 < s.L
                        && Uri.IsHexDigit((char)s.B[i + 1])
                        && Uri.IsHexDigit((char)s.B[i + 2])
                    )
                    {
                        t.Add(Convert.ToByte($"{(char)s.B[i + 1]}{(char)s.B[i + 2]}", 16));
                        i += 2;
                    }
                    else
                    {
                        t.AddRange(s.B.AsSpan(i, s.L - i));
                        break;
                    }
                }
                o.Add(Bin(t.ToArray()));
                move(s.L);
                break;
            }
            case 'u':
            {
                var t = new List<byte>();
                int i = p;
                while (i < s.L && s.B[i] is > (byte)' ' and < (byte)'a')
                {
                    int len = s.B[i++] - 32 & 63,
                        got = 0;
                    while (got < len && i < s.L && s.B[i] != '\n')
                    {
                        int G(int q) =>
                            i + q < s.L && s.B[i + q] != '\n' ? s.B[i + q] - 32 & 63 : 0;
                        int x = G(0) << 18 | G(1) << 12 | G(2) << 6 | G(3);
                        for (int q = 0; q < 3 && got < len; q++, got++)
                            t.Add((byte)(x >> 16 - 8 * q));
                        i = Math.Min(s.L, i + 4);
                    }
                    while (i < s.L && s.B[i] != '\n')
                        i++;
                    i++;
                }
                o.Add(Bin(t.ToArray()));
                move(Math.Min(i, s.L));
                break;
            }
            case 'x':
            {
                int n = d.Star ? left : d.Count;
                if (n > left)
                    throw Err(CArgumentError, "x outside of string");
                move(p + n);
                break;
            }
            case 'X':
            {
                int n = d.Star ? 0 : d.Count;
                if (n > p)
                    throw Err(CArgumentError, "X outside of string");
                move(p - n);
                break;
            }
            case '@':
            {
                long to = start + (long)(d.Star ? left : d.Count);
                if (to > s.L)
                    throw Err(CArgumentError, "@ outside of string");
                move((int)to);
                break;
            }
            case '^':
                o.Add((long)p);
                break;
            case 'p' or 'P':
                throw Err(CNotImpl, "unpack('p') needs raw pointers, which Boule does not have");
            default:
            {
                int size =
                    d.Size > 0 ? d.Size
                    : d.C is 'e' or 'f' or 'F' or 'g' ? 4
                    : 8;
                int n = d.Star ? left / size : d.Count;
                for (; n > 0; n--)
                {
                    if (s.L - p < size)
                    {
                        if (!d.Star)
                            for (; n > 0; n--)
                                o.Add(Nil);
                        break;
                    }
                    var b = s.B.AsSpan(p, size);
                    p += size;
                    if (d.Size > 0)
                    {
                        ulong x = 0;
                        for (int k = 0; k < size; k++)
                            x |= (ulong)b[d.BigEndian ? size - 1 - k : k] << 8 * k;
                        int sh = 64 - size * 8;
                        o.Add(d.Signed ? (long)(x << sh) >> sh : Big(x));
                        continue;
                    }
                    o.Add(
                        d.C switch
                        {
                            'e' or 'f' or 'F' => (double)BinaryPrimitives.ReadSingleLittleEndian(b),
                            'g' => (double)BinaryPrimitives.ReadSingleBigEndian(b),
                            'G' => BinaryPrimitives.ReadDoubleBigEndian(b),
                            _ => BinaryPrimitives.ReadDoubleLittleEndian(b),
                        }
                    );
                }
                move(p);
                break;
            }
        }
        return o;
    }

    static byte[] Base64(ReadOnlySpan<byte> s, bool strict)
    {
        static int V(byte c) =>
            c switch
            {
                >= (byte)'A' and <= (byte)'Z' => c - 'A',
                >= (byte)'a' and <= (byte)'z' => c - 'a' + 26,
                >= (byte)'0' and <= (byte)'9' => c - '0' + 52,
                (byte)'+' => 62,
                (byte)'/' => 63,
                _ => -1,
            };
        if (strict)
        {
            int pad =
                s.Length > 1 && s[^2] == '=' ? 2
                : s.Length > 0 && s[^1] == '=' ? 1
                : 0;
            bool ok = s.Length % 4 == 0;
            for (int i = 0; ok && i < s.Length - pad; i++)
                ok = V(s[i]) >= 0;
            if (ok && pad > 0)
                ok = (V(s[s.Length - pad - 1]) & (pad == 2 ? 15 : 3)) == 0;
            if (!ok)
                throw Err(CArgumentError, "invalid base64");
        }
        var o = new List<byte>();
        int acc = 0,
            n = 0;
        foreach (var c in s)
        {
            if (c == '=')
                break;
            int v = V(c);
            if (v < 0)
                continue;
            acc = acc << 6 | v;
            if (++n % 4 == 0)
            {
                o.AddRange([(byte)(acc >> 16), (byte)(acc >> 8), (byte)acc]);
                acc = 0;
            }
        }
        if (n % 4 == 2)
            o.Add((byte)(acc >> 4));
        else if (n % 4 == 3)
            o.AddRange([(byte)(acc >> 10), (byte)(acc >> 2)]);
        return o.ToArray();
    }
}
