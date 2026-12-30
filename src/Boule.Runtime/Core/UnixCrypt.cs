using System.Runtime.InteropServices;
using System.Text;

namespace Boule.Runtime;

/// <summary>
/// The crypt function of Unix, for String#crypt. Boule has the one based on DES itself, because not every system has a crypt library. As in CRuby
/// without that library, characters that do not belong in a salt count as 0. Salts that begin with $ name newer algorithms, such as $6$ for SHA-512:
/// for them it calls the library of the system if there is one.
/// </summary>
static unsafe class UnixCrypt
{
    const string Digits = "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    static readonly Lock one = new();
    static readonly delegate* unmanaged<byte*, byte*, byte*> library = FindLibrary();

    static delegate* unmanaged<byte*, byte*, byte*> FindLibrary()
    {
        if (OperatingSystem.IsWindows())
            return null;
        foreach (var name in ThisSystem.Musl ? ["libc"] : new[] { "libcrypt.so.1", "libcrypt.so.2" })
            if (NativeLibrary.TryLoad(name, typeof(RT).Assembly, null, out nint found) && NativeLibrary.TryGetExport(found, "crypt", out nint crypt))
                return (delegate* unmanaged<byte*, byte*, byte*>)crypt;
        return null;
    }

    /// <summary>Neither has a zero in it, and the salt has two characters or more.</summary>
    public static byte[] Hash(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt) =>
        salt[0] == '$' && library != null ? ByLibrary(password, salt) : ByDes(password, salt);

    static byte[] ByLibrary(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt)
    {
        lock (one) // the function returns a buffer that belongs to it
            fixed (byte* p = (byte[])[.. password, 0], s = (byte[])[.. salt, 0])
            {
                var result = library(p, s);
                return result == null
                    ? throw RT.Err(RT.CArgumentError, "invalid salt for crypt")
                    : MemoryMarshal.CreateReadOnlySpanFromNullTerminated(result).ToArray();
            }
    }

    static byte[] ByDes(ReadOnlySpan<byte> password, ReadOnlySpan<byte> setting)
    {
        // a character is 7 bits of the key
        static ulong Next(ref ReadOnlySpan<byte> rest)
        {
            ulong all = 0;
            for (int i = 0; i < 8; i++)
                all = all << 8 | (i < rest.Length ? (byte)(rest[i] << 1) : 0ul);
            rest = rest[Math.Min(8, rest.Length)..];
            return all;
        }

        // little-endian, 6 bits for each character
        static uint Number(ReadOnlySpan<byte> s, int from, int length)
        {
            uint n = 0;
            for (int i = length - 1; i >= 0; i--)
                n = n << 6 | (uint)Math.Max(0, from + i < s.Length ? Digits.IndexOf((char)s[from + i]) : 0);
            return n;
        }

        ulong key = Next(ref password);
        int times = 25,
            begin = 0,
            size = 2;
        if (setting[0] == '_')
        {
            // the number of rounds and a longer salt, and all of the password counts
            while (password.Length > 0)
                key = Des.Encrypt(key, Des.Schedule(key), 0, 1) ^ Next(ref password);
            times = (int)Number(setting, 1, 4);
            (begin, size) = (5, 4);
        }
        ulong block = Des.Encrypt(0, Des.Schedule(key), Number(setting, begin, size), times);
        var o = new StringBuilder();
        for (int i = 0; i < 11; i++)
            o.Append(Digits[(int)((i < 10 ? block >> 58 - 6 * i : block << 2) & 63)]);
        var head = new byte[begin + size];
        Array.Fill(head, (byte)'.');
        setting[..Math.Min(head.Length, setting.Length)].CopyTo(head);
        return [.. head, .. Encoding.ASCII.GetBytes(o.ToString())];
    }

    /// <summary>
    /// DES as FIPS 46-3 describes it, except that a salt exchanges bits of what is expanded in each round. The class in .NET cannot do that. Bit 1 of the
    /// tables is the highest one.
    /// </summary>
    static class Des
    {
        static ReadOnlySpan<byte> KeyBits =>
        [
            57, 49, 41, 33, 25, 17, 9, 1, 58, 50, 42, 34, 26, 18, 10, 2, 59, 51, 43, 35, 27, 19, 11, 3, 60, 52, 44, 36,
            63, 55, 47, 39, 31, 23, 15, 7, 62, 54, 46, 38, 30, 22, 14, 6, 61, 53, 45, 37, 29, 21, 13, 5, 28, 20, 12, 4,
        ];

        static ReadOnlySpan<byte> RoundKeyBits =>
        [
            14, 17, 11, 24, 1, 5, 3, 28, 15, 6, 21, 10, 23, 19, 12, 4, 26, 8, 16, 7, 27, 20, 13, 2,
            41, 52, 31, 37, 47, 55, 30, 40, 51, 45, 33, 48, 44, 49, 39, 56, 34, 53, 46, 42, 50, 36, 29, 32,
        ];

        static ReadOnlySpan<byte> Mix =>
        [
            16, 7, 20, 21, 29, 12, 28, 17, 1, 15, 23, 26, 5, 18, 31, 10, 2, 8, 24, 14, 32, 27, 3, 9, 19, 13, 30, 6, 22, 11, 4, 25,
        ];

        // four rows of 16 hexadecimal digits each
        static readonly string[] boxes =
        [
            "E4D12FB83A6C59070F74E2D1A6CB953841E8D62BFC973A50FC8249175B3EA06D",
            "F18E6B34972DC05A3D47F28EC01A69B50E7BA4D158C6932FD8A13F42B67C05E9",
            "A09E63F51DC7B428D709346A285ECBF1D6498F30B12C5AE71AD069874FE3B52C",
            "7DE3069A1285BC4FD8B56F03472C1AE9A690CB7DF13E52843F06A1D8945BC72E",
            "2C417AB6853FD0E9EB2C47D150FA3986421BAD78F9C5630EB8C71E2D6F09A453",
            "C1AF92680D34E75BAF427C9561DE0B389EF528C3704A1DB6432C95FABE17608D",
            "4B2EF08D3C975A61D0B7491AE35C2F8614BDC37EAF6805926BD814A7950FE23C",
            "D2846FB1A93E50C71FD8A374C56B0E927B419CE206ADF35821E74A8DFC90356B",
        ];

        static readonly uint[][] mixed = MakeBoxes();

        static ulong Pick(ulong bits, int size, ReadOnlySpan<byte> from)
        {
            ulong o = 0;
            foreach (byte b in from)
                o = o << 1 | bits >> size - b & 1;
            return o;
        }

        /// <summary>What a box makes of six bits, already mixed.</summary>
        static uint[][] MakeBoxes()
        {
            var all = new uint[8][];
            for (int box = 0; box < 8; box++)
            {
                all[box] = new uint[64];
                for (int i = 0; i < 64; i++)
                {
                    int row = i >> 4 & 2 | i & 1,
                        value = Convert.ToInt32(boxes[box][row * 16 + (i >> 1 & 15)].ToString(), 16);
                    all[box][i] = (uint)Pick((ulong)value << 28 - 4 * box, 32, Mix);
                }
            }
            return all;
        }

        public static ulong[] Schedule(ulong key)
        {
            var keys = new ulong[16];
            ulong both = Pick(key, 64, KeyBits);
            uint c = (uint)(both >> 28),
                d = (uint)both & 0xFFFFFFF;
            for (int i = 0; i < 16; i++)
            {
                int n = i is 0 or 1 or 8 or 15 ? 1 : 2;
                c = (c << n | c >> 28 - n) & 0xFFFFFFF;
                d = (d << n | d >> 28 - n) & 0xFFFFFFF;
                keys[i] = Pick((ulong)c << 28 | d, 56, RoundKeyBits);
            }
            return keys;
        }

        /// <summary>Swaps bits so that column and row change places, as the first and the last step of DES do.</summary>
        static ulong Turn(ulong block, bool back)
        {
            ulong o = 0;
            for (int i = 0; i < 64; i++)
            {
                // the bit at i (from the highest) comes from: rows of the even columns 57, 49... first, then those of the odd ones
                int row = i >> 3,
                    from = 64 - 8 * (i & 7) - (row < 4 ? 6 - 2 * row : 7 - 2 * (row - 4)) - 1;
                ulong bit = back ? block >> 63 - i & 1 : block >> 63 - from & 1;
                o |= bit << 63 - (back ? from : i);
            }
            return o;
        }

        public static ulong Encrypt(ulong block, ulong[] keys, uint salt, int times)
        {
            // bit 0 of the salt belongs to the first bit of each half
            uint swap = 0;
            for (int i = 0; i < 24; i++)
                swap |= (salt >> i & 1) << 23 - i;
            block = Turn(block, false);
            uint l = (uint)(block >> 32),
                r = (uint)block;
            for (; times > 0; times--)
            {
                foreach (ulong key in keys)
                {
                    // each group of four bits with its neighbours
                    ulong around = (ulong)(r & 1) << 33 | (ulong)r << 1 | r >> 31;
                    ulong wide = 0;
                    for (int i = 0; i < 8; i++)
                        wide = wide << 6 | around >> 28 - 4 * i & 63;
                    uint high = (uint)(wide >> 24),
                        low = (uint)wide & 0xFFFFFF,
                        differs = (high ^ low) & swap;
                    wide = ((ulong)(high ^ differs) << 24 | low ^ differs) ^ key;
                    uint f = 0;
                    for (int i = 0; i < 8; i++)
                        f |= mixed[i][wide >> 42 - 6 * i & 63];
                    (l, r) = (r, l ^ f);
                }
                (l, r) = (r, l);
            }
            return Turn((ulong)l << 32 | r, true);
        }
    }
}
