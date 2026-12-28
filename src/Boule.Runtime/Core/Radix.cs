using System.Numerics;
using System.Text;

namespace Boule.Runtime;

/// <summary>Large integers from and to digits in a base from 2 to 36, in time that does not grow with the square of their number.</summary>
static class Radix
{
    /// <summary>As many digits as fit into 64 bits, and the base to that power.</summary>
    static (int Digits, ulong Scale) Block(int radix)
    {
        int digits = 1;
        ulong scale = (ulong)radix;
        for (; scale <= ulong.MaxValue / (ulong)radix; digits++)
            scale *= (ulong)radix;
        return (digits, scale);
    }

    /// <summary>The number that has these digits, given as values and highest first.</summary>
    public static BigInteger Read(ReadOnlySpan<byte> digits, int radix)
    {
        digits = digits.TrimStart((byte)0); // there can be millions, and the powers below grow with the number of digits
        if (digits.IsEmpty)
            return BigInteger.Zero;
        if (BitOperations.IsPow2(radix))
            return ReadBits(digits, BitOperations.Log2((uint)radix));
        var (size, scale) = Block(radix);
        var parts = new BigInteger[(digits.Length + size - 1) / size]; // lowest first
        for (int i = 0; i < parts.Length; i++)
        {
            int end = digits.Length - i * size;
            ulong part = 0;
            foreach (byte digit in digits[Math.Max(end - size, 0)..end])
                part = part * (ulong)radix + digit;
            parts[i] = part;
        }
        // joins neighbours until one is left
        BigInteger by = scale;
        for (int count = parts.Length; count > 1; )
        {
            for (int i = 0; i < count / 2; i++)
                parts[i] = parts[2 * i] + parts[2 * i + 1] * by;
            if (count % 2 != 0)
                parts[count / 2] = parts[count - 1];
            count = (count + 1) / 2;
            if (count > 1)
                by *= by;
        }
        return parts[0];
    }

    /// <summary>The same for a base of 2 ** width.</summary>
    static BigInteger ReadBits(ReadOnlySpan<byte> digits, int width)
    {
        var bytes = new byte[((long)digits.Length * width + 7) / 8]; // lowest first
        int at = 0,
            have = 0,
            bits = 0;
        for (int i = digits.Length; i-- > 0; )
        {
            bits |= digits[i] << have;
            have += width;
            if (have < 8)
                continue;
            bytes[at++] = (byte)bits;
            bits >>= 8;
            have -= 8;
        }
        if (have > 0)
            bytes[at] = (byte)bits;
        return new BigInteger(bytes, isUnsigned: true);
    }

    /// <summary>The digits of a number, with a minus sign if it is negative.</summary>
    public static string Write(BigInteger x, int radix)
    {
        const string digits = "0123456789abcdefghijklmnopqrstuvwxyz";
        var text = new StringBuilder();
        if (x.Sign < 0)
            text.Append('-');
        int start = text.Length;
        x = BigInteger.Abs(x);
        if (x.IsZero)
            return "0";
        if (BitOperations.IsPow2(radix))
        {
            int width = BitOperations.Log2((uint)radix);
            var bytes = x.ToByteArray(isUnsigned: true);
            for (long i = (x.GetBitLength() + width - 1) / width; i-- > 0; )
            {
                long at = i * width;
                int two = bytes[at / 8] | (at / 8 + 1 < bytes.Length ? bytes[at / 8 + 1] << 8 : 0);
                text.Append(digits[two >> (int)(at % 8) & radix - 1]);
            }
            return text.ToString();
        }
        var (size, scale) = Block(radix);
        var powers = new List<BigInteger> { scale }; // scale ** (2 ** i)
        while (powers[^1].GetBitLength() * 2 - 1 <= x.GetBitLength())
            powers.Add(powers[^1] * powers[^1]);
        Span<char> block = stackalloc char[size];
        Split(x, powers.Count - 1, block);
        return text.ToString();

        // writes size * 2 ** (level + 1) digits, without the zeros that a number does not start with
        void Split(BigInteger part, int level, Span<char> block)
        {
            if (level >= 0)
            {
                var high = BigInteger.DivRem(part, powers[level], out var low);
                if (!high.IsZero || text.Length > start)
                    Split(high, level - 1, block);
                Split(low, level - 1, block);
                return;
            }
            ulong rest = (ulong)part;
            int at = size;
            for (; rest != 0 || text.Length > start && at > 0; rest /= (ulong)radix)
                block[--at] = digits[(int)(rest % (ulong)radix)];
            text.Append(block[at..]);
        }
    }
}
