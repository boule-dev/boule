using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Boule.Runtime;
using static Boule.Runtime.RT;
using static Boule.StandardLibrary.OpenSsl;

namespace Boule.StandardLibrary;

/// <summary>What OpenSSL::PKey computes with keys. .NET does the usual things; the rest of RSA is made here of the bare operation.</summary>
static class Keys
{
    /// <summary>Names of hash functions that .NET knows for signatures</summary>
    static bool IsKnown(string hash) => hash is "MD5" or "SHA1" or "SHA256" or "SHA384" or "SHA512";

    static byte[] HashOf(string name, ReadOnlySpan<byte> data)
    {
        var hash = Hashing.Create(name);
        hash.Add(data);
        return hash.Finish();
    }

    static string Text(Value v) => v.O.ToString();

    /// <summary>Bytes of the modulus</summary>
    static int Size(RSA rsa) => (rsa.KeySize + 7) / 8;

    /// <summary>The longest salt of PSS</summary>
    static int LongestSalt(RSA rsa, int hash) => (rsa.KeySize - 1 + 7) / 8 - hash - 2;

    public static void Define(Action<string, int, Func<Value[], Value>> does)
    {
        // kind, key, hash or nil, data, whether that is hashed already, padding, length of the salt, hash of MGF1, DER of the hash's DigestInfo up to the hash
        does("sign", 9, a => Try("PKey", "PKeyError", () =>
        {
            string hash = a[2].IsNil ? null : Text(a[2]);
            byte[] data = Bytes(a[3]), digest = hash == null || Truthy(a[4]) ? data : HashOf(hash, data);
            return Binary(With(a[0], a[1], true,
                rsa => Text(a[5]) switch
                {
                    // the usual case, for which .NET is faster
                    "pss" when hash != null && IsKnown(hash) && Text(a[7]) == hash && Salt(a[6], digest.Length, rsa) == digest.Length && LongestSalt(rsa, digest.Length) >= digest.Length
                        => rsa.SignHash(digest, new HashAlgorithmName(hash), RSASignaturePadding.Pss),
                    "pss" => Raw(rsa, Pss(digest, hash, Text(a[7]), Salt(a[6], digest.Length, rsa), rsa.KeySize - 1)),
                    "pkcs1" when hash != null && IsKnown(hash) => rsa.SignHash(digest, new HashAlgorithmName(hash), RSASignaturePadding.Pkcs1),
                    "pkcs1" => Raw(rsa, Pad(hash == null ? digest : [.. Bytes(a[8]), .. digest], Size(rsa))),
                    "none" when digest.Length == Size(rsa) => Raw(rsa, digest),
                    "none" => throw new CryptographicException(digest.Length < Size(rsa) ? "data too small for key size" : "data too large for key size"),
                    _ => throw new CryptographicException("illegal or unsupported padding mode"),
                },
                curve => curve.SignHash(digest, DSASignatureFormat.Rfc3279DerSequence)));
        }));
        // the same with the signature at the end
        does("verify", 10, a => Try("PKey", "PKeyError", () =>
        {
            string hash = a[2].IsNil ? null : Text(a[2]);
            byte[] data = Bytes(a[3]), digest = hash == null || Truthy(a[4]) ? data : HashOf(hash, data), signature = Bytes(a[9]);
            return With(a[0], a[1], false,
                rsa =>
                {
                    if (signature.Length != Size(rsa) || Public(rsa, signature) is not { } found)
                        return false;
                    return Text(a[5]) switch
                    {
                        "pss" => IsPss(found, digest, hash, Text(a[7]), a[6].O is RString s && s.ToString() == "auto" ? null : Salt(a[6], digest.Length, rsa), rsa.KeySize - 1),
                        "pkcs1" => found.AsSpan().SequenceEqual(Pad(hash == null ? digest : [.. Bytes(a[8]), .. digest], Size(rsa))),
                        "none" => found.AsSpan().SequenceEqual(digest),
                        _ => throw new CryptographicException("illegal or unsupported padding mode"),
                    };
                },
                curve => IsSignature(signature) && curve.VerifyHash(digest, signature, DSASignatureFormat.Rfc3279DerSequence));
        }));
        // key, signature, padding: what was signed
        does("recover", 3, a => Try("PKey", "PKeyError", () => Binary(With(RSymbol.Get("RSA"), a[0], false,
            rsa =>
            {
                var found = Public(rsa, Bytes(a[1])) ?? throw new CryptographicException("data too large for modulus");
                if (Text(a[2]) == "none")
                    return found;
                int end = found.AsSpan(2).IndexOfAnyExcept((byte)0xff) + 2;
                return found[0] == 0 && found[1] == 1 && end >= 10 && found[end] == 0 ? found[(end + 1)..] : throw new CryptographicException("invalid padding");
            },
            curve => throw new CryptographicException()))));
        // key, data, padding, hash of OAEP
        does("rsa_encrypt", 4, a => Try("PKey", "PKeyError", () => Binary(With(RSymbol.Get("RSA"), a[0], false,
            rsa => Text(a[2]) == "none" ? Public(rsa, Whole(Bytes(a[1]), rsa)) ?? throw new CryptographicException("data too large for modulus")
                : rsa.Encrypt(Bytes(a[1]), Padding(a[2], a[3])),
            curve => throw new CryptographicException())), "EVP_PKEY_encrypt"));
        does("rsa_decrypt", 4, a => Try("PKey", "PKeyError", () => Binary(With(RSymbol.Get("RSA"), a[0], true,
            rsa => Text(a[2]) switch
            {
                "none" => Raw(rsa, Whole(Bytes(a[1]), rsa)),
                "pkcs1" => Decrypt(rsa, Bytes(a[1])),
                _ => rsa.Decrypt(Bytes(a[1]), Padding(a[2], a[3])),
            },
            curve => throw new CryptographicException())), "EVP_PKEY_decrypt"));
        // private and public key of the same curve
        does("derive", 2, a => Try("PKey", "PKeyError", () =>
        {
            using var mine = ECDiffieHellman.Create();
            using var theirs = ECDiffieHellman.Create();
            mine.ImportPkcs8PrivateKey(Bytes(a[0]), out _);
            theirs.ImportSubjectPublicKeyInfo(Bytes(a[1]), out _);
            using var other = theirs.PublicKey;
            return Binary(mine.DeriveRawSecretAgreement(other));
        }));
        // PKCS #8, password, algorithm, kind; nil if .NET has no such one
        does("encrypt_key", 4, a => Try("PKey", "PKeyError", () =>
        {
            var algorithm = Text(a[2]) switch
            {
                "AES-128-CBC" => PbeEncryptionAlgorithm.Aes128Cbc,
                "AES-192-CBC" => PbeEncryptionAlgorithm.Aes192Cbc,
                "AES-256-CBC" => PbeEncryptionAlgorithm.Aes256Cbc,
                _ => PbeEncryptionAlgorithm.Unknown,
            };
            if (algorithm == PbeEncryptionAlgorithm.Unknown)
                return Nil;
            var how = new PbeParameters(algorithm, HashAlgorithmName.SHA256, 2048); // as many rounds as OpenSSL
            return Binary(With(a[3], a[0], true,
                rsa => rsa.ExportEncryptedPkcs8PrivateKey(Bytes(a[1]), how), curve => curve.ExportEncryptedPkcs8PrivateKey(Bytes(a[1]), how)));
        }));
        // a point of a curve, given as bytes in any form, without compression; nil if it is not on the curve
        does("point", 2, a =>
        {
            try
            {
                using var key = ECDsa.Create(ECCurve.CreateFromValue(Text(a[0])));
                var given = Bytes(a[1]);
                var curve = Prime.Of(Text(a[0]));
                if (given.Length == 0)
                    return Nil;
                if (curve == null)
                    return given[0] == 4 ? a[1] : Nil;
                return curve.Decode(given) is { } point ? Binary(point) : Nil;
            }
            catch (CryptographicException)
            {
                return Nil;
            }
        });
    }

    static RSAEncryptionPadding Padding(Value name, Value hash) =>
        Text(name) switch
        {
            "pkcs1" => RSAEncryptionPadding.Pkcs1,
            "oaep" => RSAEncryptionPadding.CreateOaep(Hash(hash)),
            _ => throw new CryptographicException("illegal or unsupported padding mode"),
        };

    static byte[] Whole(byte[] data, RSA rsa) =>
        data.Length == Size(rsa) ? data
            : throw new CryptographicException(data.Length < Size(rsa) ? "data too small for key size" : "data too large for key size");

    /// <summary>PKCS #1 1.5 for signatures</summary>
    static byte[] Pad(byte[] data, int size)
    {
        if (data.Length > size - 11)
            throw new CryptographicException("data too large for key size");
        var all = new byte[size];
        all.AsSpan(1, size - data.Length - 2).Fill(0xff);
        all[1] = 1;
        data.CopyTo(all, size - data.Length);
        return all;
    }

    static BigInteger Number(ReadOnlySpan<byte> bytes) => new(bytes, true, true);

    static byte[] Fixed(BigInteger number, int size)
    {
        var bytes = new byte[size];
        number.TryWriteBytes(bytes, out _, true);
        Array.Reverse(bytes); // done with all of them, so that the time does not depend on zeros at the front
        return bytes;
    }

    /// <summary>The bare operation with the public key, or null if the number is too large</summary>
    static byte[] Public(RSA rsa, byte[] data)
    {
        var key = rsa.ExportParameters(false);
        var n = Number(key.Modulus);
        var x = Number(data);
        return x >= n ? null : Fixed(BigInteger.ModPow(x, Number(key.Exponent), n), key.Modulus.Length);
    }

    /// <summary>
    /// The bare operation with the private key, which .NET does not offer. BigInteger takes a different time for different numbers. So the number is
    /// multiplied by a random one, and a random multiple of the group's order is added to the exponent: the time says nothing about the key.
    /// </summary>
    static byte[] Raw(RSA rsa, byte[] data)
    {
        var key = rsa.ExportParameters(true);
        var (n, e, d) = (Number(key.Modulus), Number(key.Exponent), Number(key.D));
        var x = Number(data);
        if (x >= n)
            throw new CryptographicException("data too large for modulus");
        var order = (Number(key.P) - 1) * (Number(key.Q) - 1);
        var blind = Number(RandomNumberGenerator.GetBytes(key.Modulus.Length)) % (n - 2) + 2;
        var hidden = BigInteger.ModPow(blind, e, n) * x % n;
        var power = d + order * Number(RandomNumberGenerator.GetBytes(16));
        var result = BigInteger.ModPow(hidden, power, n);
        // the inverse of the random number, by the group's order rather than Euclid's algorithm, needs no other code
        result = result * BigInteger.ModPow(blind, order * (1 + Number(RandomNumberGenerator.GetBytes(16))) - 1, n) % n;
        CryptographicOperations.ZeroMemory(key.D);
        CryptographicOperations.ZeroMemory(key.P);
        CryptographicOperations.ZeroMemory(key.Q);
        if (BigInteger.ModPow(result, e, n) != x) // a mistake in the computation could give the key away
            throw new CryptographicException("internal error");
        return Fixed(result, key.Modulus.Length);
    }

    /// <summary>
    /// PKCS #1 1.5 for encryption. Whoever learns that the padding is wrong can decrypt any text with enough tries (Bleichenbacher's attack). So, as in OpenSSL
    /// from version 3.2 on, such a text gives other bytes, which depend on it and on the private key only, and nothing in here branches on what was found.
    /// </summary>
    static byte[] Decrypt(RSA rsa, byte[] given)
    {
        int size = Size(rsa);
        if (given.Length == 0 || size < 11)
            throw new CryptographicException("data too small");
        if (given.Length > size)
            throw new CryptographicException("data greater than mod len");
        byte[] data = [.. new byte[size - given.Length], .. given], text = Raw(rsa, data);
        var secret = rsa.ExportParameters(true);
        byte[] d = [.. new byte[size - secret.D.Length], .. secret.D], key = HMACSHA256.HashData(SHA256.HashData(d), data);
        foreach (var part in new[] { d, secret.D, secret.P, secret.Q, secret.DP, secret.DQ, secret.InverseQ })
            CryptographicOperations.ZeroMemory(part);

        byte[] lengths = Derived(key, "length"u8, 256), other = Derived(key, "message"u8, size);
        int longest = size - 10, bits = (int)BitOperations.RoundUpToPowerOf2((uint)longest + 1) - 1, length = 0;
        for (int i = 0; i < lengths.Length; i += 2)
        {
            int one = (lengths[i] << 8 | lengths[i + 1]) & bits;
            length = Choose(Less(one, longest), one, length);
        }

        int zero = 0, found = 0;
        for (int i = 2; i < size; i++)
        {
            int here = Same(text[i], 0);
            zero = Choose(~found & here, i, zero);
            found |= here;
        }
        int good = Same(text[0], 0) & Same(text[1], 2) & found & ~Less(zero, 10);
        for (int i = 0; i < size; i++)
            text[i] = (byte)Choose(good, text[i], other[i]);
        return text[Choose(good, zero + 1, size - length)..];
    }

    // All bits set for yes, none for no; for numbers that are not negative
    static int Same(int a, int b) => (a ^ b) - 1 >> 31;

    static int Less(int a, int b) => a - b >> 31;

    static int Choose(int mask, int yes, int no) => yes & mask | no & ~mask;

    /// <summary>Bytes made of a key, as OpenSSL does it for texts with wrong padding</summary>
    static byte[] Derived(byte[] key, ReadOnlySpan<byte> label, int size)
    {
        var all = new byte[size];
        for (int i = 0; i * 32 < size; i++)
        {
            byte[] part = [(byte)(i >> 8), (byte)i, .. label, (byte)(size * 8 >> 8), (byte)(size * 8)];
            HMACSHA256.HashData(key, part).AsSpan(0, Math.Min(32, size - i * 32)).CopyTo(all.AsSpan(i * 32));
        }
        return all;
    }

    /// <summary>Whether this can be a signature of an elliptic curve at all: two numbers in DER. What cannot be one is an error, as in OpenSSL.</summary>
    static bool IsSignature(byte[] der)
    {
        if (der.Length == 0)
            return false;
        try
        {
            var all = new AsnReader(der, AsnEncodingRules.DER);
            var pair = all.ReadSequence();
            if (pair.ReadInteger().Sign >= 0 && pair.ReadInteger().Sign >= 0)
            {
                pair.ThrowIfNotEmpty();
                all.ThrowIfNotEmpty();
                return true;
            }
        }
        catch (AsnContentException) { }
        throw new CryptographicException("EVP_DigestVerify: invalid signature");
    }

    /// <summary>HMAC with any of the hash functions here, to use many times</summary>
    static Func<byte[], byte[]> Hmac(string name, byte[] key)
    {
        Hashing inner = Hashing.Create(name) ?? throw new CryptographicException("unsupported hash function"), outer = Hashing.Create(name);
        var block = new byte[inner.BlockLength];
        (key.Length > block.Length ? HashOf(name, key) : key).CopyTo(block, 0);
        inner.Add(Array.ConvertAll(block, b => (byte)(b ^ 0x36)));
        outer.Add(Array.ConvertAll(block, b => (byte)(b ^ 0x5c)));
        return data =>
        {
            Hashing first = inner.Copy(), second = outer.Copy();
            first.Add(data);
            second.Add(first.Finish());
            return second.Finish();
        };
    }

    public static byte[] Pbkdf2(byte[] password, byte[] salt, int count, int length, string hash)
    {
        if (hash != "MD5" && IsKnown(hash))
            return Rfc2898DeriveBytes.Pbkdf2(password, salt, count, new HashAlgorithmName(hash), length);
        if (count < 1 || length < 0)
            throw new CryptographicException("invalid iteration count or length");
        var hmac = Hmac(hash, password);
        return Blocks(length, i =>
        {
            byte[] now = hmac([.. salt, .. Big(i)]), all = [.. now];
            for (int j = 1; j < count; j++)
                StreamState.Xor(all, now = hmac(now), all);
            return all;
        });
    }

    public static byte[] Hkdf(byte[] secret, byte[] salt, byte[] info, int length, string hash)
    {
        if (IsKnown(hash))
            return HKDF.DeriveKey(new HashAlgorithmName(hash), secret, length, salt, info);
        var hmac = Hmac(hash, Hmac(hash, salt)(secret));
        if (length < 0 || length > 255 * hmac([]).Length)
            throw new CryptographicException("invalid length");
        byte[] last = [];
        return Blocks(length, i => last = hmac([.. last, .. info, (byte)i]));
    }

    /// <summary>As many blocks as are needed, which are counted from 1</summary>
    static byte[] Blocks(int length, Func<int, byte[]> block)
    {
        var all = new List<byte>();
        for (int i = 1; all.Count < length; i++)
            all.AddRange(block(i));
        return [.. CollectionsMarshal.AsSpan(all)[..length]];
    }

    static byte[] Big(int number)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, number);
        return bytes;
    }

    static byte[] Mask(byte[] seed, int length, string hash)
    {
        return Blocks(length, i => HashOf(hash, [.. seed, .. Big(i - 1)]));
    }

    static int Salt(Value given, int hash, RSA rsa) =>
        given.O is RString name
            ? name.ToString() == "digest" ? hash : LongestSalt(rsa, hash) // "max" and "auto"
            : checked((int)ToLong(given));

    /// <summary>EMSA-PSS of RFC 8017</summary>
    static byte[] Pss(byte[] digest, string hash, string mask, int saltLength, int bits)
    {
        int size = (bits + 7) / 8;
        if (hash == null)
            throw new CryptographicException("no digest set");
        if (saltLength < 0 || size < digest.Length + saltLength + 2)
            throw new CryptographicException("data too large for key size");
        var salt = RandomNumberGenerator.GetBytes(saltLength);
        var h = HashOf(hash, [.. new byte[8], .. digest, .. salt]);
        byte[] data = [.. new byte[size - saltLength - h.Length - 2], 1, .. salt];
        StreamState.Xor(data, Mask(h, data.Length, mask), data);
        data[0] &= (byte)(0xff >> 8 * size - bits);
        return [.. data, .. h, 0xbc];
    }

    static bool IsPss(byte[] found, byte[] digest, string hash, string mask, int? saltLength, int bits)
    {
        int size = (bits + 7) / 8, length = digest.Length;
        if (hash == null)
            throw new CryptographicException("no digest set");
        var all = found.AsSpan(found.Length - size);
        if (found.Length > size && found[0] != 0 || size < length + 2 || all[^1] != 0xbc || (all[0] & ~(0xff >> 8 * size - bits)) != 0)
            return false;
        var h = all.Slice(size - length - 1, length).ToArray();
        var data = all[..(size - length - 1)].ToArray();
        StreamState.Xor(data, Mask(h, data.Length, mask), data);
        data[0] &= (byte)(0xff >> 8 * size - bits);
        int one = data.AsSpan().IndexOfAnyExcept((byte)0);
        if (one < 0 || data[one] != 1)
            return false;
        var salt = data[(one + 1)..];
        return (saltLength is not { } wanted || wanted == salt.Length) && HashOf(hash, [.. new byte[8], .. digest, .. salt]).AsSpan().SequenceEqual(h);
    }
}

/// <summary>A curve y² = x³ + ax + b over a prime field. Only for public points, since the time depends on the numbers.</summary>
sealed record Prime(BigInteger P, BigInteger A, BigInteger B, int Size)
{
    public static Prime Of(string oid)
    {
        ECParameters all;
        using (var key = ECDsa.Create(ECCurve.CreateFromValue(oid)))
            try
            {
                all = key.ExportExplicitParameters(false);
            }
            catch (CryptographicException)
            {
                return null;
            }
            catch (PlatformNotSupportedException) // macOS, which has only these
            {
                return oid switch
                {
                    "1.2.840.10045.3.1.7" => Known(
                        BigInteger.Pow(2, 256) - BigInteger.Pow(2, 224) + BigInteger.Pow(2, 192) + BigInteger.Pow(2, 96) - 1,
                        "5ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b"
                    ),
                    "1.3.132.0.34" => Known(
                        BigInteger.Pow(2, 384) - BigInteger.Pow(2, 128) - BigInteger.Pow(2, 96) + BigInteger.Pow(2, 32) - 1,
                        "b3312fa7e23ee7e4988e056be3f82d19181d9c6efe8141120314088f5013875ac656398d8a2ed19d2a85c8edd3ec2aef"
                    ),
                    "1.3.132.0.35" => Known(
                        BigInteger.Pow(2, 521) - 1,
                        "0051953eb9618e1c9a1f929a21a0b68540eea2da725b99b315f3b8b489918ef109e156193951ec7e937b1652c0bd3bb1bf073573df883d2c34f1ef451fd46b503f00"
                    ),
                    _ => null,
                };
            }
        var curve = all.Curve;
        return curve.Prime == null ? null : new(Number(curve.Prime), Number(curve.A), Number(curve.B), curve.Prime.Length);
    }

    /// <summary>One of NIST's curves, P-256, P-384 or P-521. All have a = -3.</summary>
    static Prime Known(BigInteger p, string b) => new(p, p - 3, Number(Convert.FromHexString(b)), b.Length / 2);

    static BigInteger Number(byte[] bytes) => new(bytes, true, true);

    /// <summary>The point in the form 04 x y, or null</summary>
    public byte[] Decode(byte[] given)
    {
        bool compressed = given[0] is 2 or 3;
        if (given.Length != (compressed ? Size + 1 : 2 * Size + 1) || !compressed && given[0] is not (4 or 6 or 7))
            return null;
        var x = Number(given[1..(Size + 1)]);
        if (x >= P)
            return null;
        var square = (BigInteger.ModPow(x, 3, P) + A * x + B) % P;
        BigInteger y;
        if (compressed)
        {
            if (!TryRoot(square, out y))
                return null;
            if (y.IsEven != (given[0] == 2))
                y = P - y;
        }
        else if ((y = Number(given[(Size + 1)..])) >= P || y * y % P != square || given[0] != 4 && y.IsEven != (given[0] == 6))
            return null;
        var all = new byte[2 * Size + 1];
        all[0] = 4;
        var (xs, ys) = (x.ToByteArray(true, true), y.ToByteArray(true, true));
        xs.CopyTo(all, 1 + Size - xs.Length);
        ys.CopyTo(all, all.Length - ys.Length);
        return all;
    }

    /// <summary>By the algorithm of Tonelli and Shanks</summary>
    bool TryRoot(BigInteger n, out BigInteger root)
    {
        root = 0;
        if (n.IsZero)
            return true;
        if (!BigInteger.ModPow(n, (P - 1) / 2, P).IsOne)
            return false;
        var q = P - 1;
        int s = 0;
        for (; q.IsEven; q >>= 1)
            s++;
        BigInteger z = 2;
        while (BigInteger.ModPow(z, (P - 1) / 2, P) != P - 1)
            z++;
        var (c, t) = (BigInteger.ModPow(z, q, P), BigInteger.ModPow(n, q, P));
        root = BigInteger.ModPow(n, (q + 1) / 2, P);
        for (int m = s; !t.IsOne; )
        {
            int i = 0;
            for (var u = t; !u.IsOne; i++)
                u = u * u % P;
            var b = BigInteger.ModPow(c, BigInteger.One << m - i - 1, P);
            (m, c) = (i, b * b % P);
            (t, root) = (t * c % P, root * b % P);
        }
        return true;
    }
}

/// <summary>scrypt (RFC 7914)</summary>
static class Scrypt
{
    public static byte[] Derive(byte[] password, byte[] salt, long n, long r, long p, int length)
    {
        if (n < 2 || n > 1 << 30 || !BitOperations.IsPow2(n) || r < 1 || p < 1 || r * p >= 1 << 30 || r * p < 0)
            throw new CryptographicException("EVP_PBE_scrypt: invalid parameters");
        int words = checked((int)(32 * r));
        var start = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1, HashAlgorithmName.SHA256, checked((int)(128 * r * p)));
        var x = new uint[words];
        for (int i = 0; i < p; i++)
        {
            var part = MemoryMarshal.Cast<byte, uint>(start.AsSpan(i * words * 4, words * 4)); // all machines of .NET that this supports are little-endian
            part.CopyTo(x);
            Mix(x, (int)n);
            x.CopyTo(part);
        }
        return Rfc2898DeriveBytes.Pbkdf2(password, start, 1, HashAlgorithmName.SHA256, length);
    }

    static void Mix(uint[] x, int n)
    {
        var all = new uint[n][];
        var y = new uint[x.Length];
        for (int i = 0; i < n; i++)
        {
            all[i] = [.. x];
            Blocks(x, y);
        }
        for (int i = 0; i < n; i++)
        {
            var other = all[x[^16] & n - 1];
            for (int j = 0; j < x.Length; j++)
                x[j] ^= other[j];
            Blocks(x, y);
        }
    }

    static void Blocks(uint[] b, uint[] y)
    {
        Span<uint> x = stackalloc uint[16];
        b.AsSpan(b.Length - 16).CopyTo(x);
        int half = b.Length / 32 * 16;
        for (int i = 0; i < b.Length; i += 16)
        {
            for (int j = 0; j < 16; j++)
                x[j] ^= b[i + j];
            Salsa(x);
            x.CopyTo(y.AsSpan(i / 32 * 16 + (i % 32 == 0 ? 0 : half)));
        }
        y.CopyTo(b, 0);
    }

    static void Salsa(Span<uint> b)
    {
        Span<uint> x = stackalloc uint[16];
        b.CopyTo(x);
        for (int i = 0; i < 4; i++)
        {
            for (int j = 0; j < 4; j++)
                Quarter(x, j * 5, (j * 5 + 4) % 16, (j * 5 + 8) % 16, (j * 5 + 12) % 16);
            for (int j = 0; j < 4; j++)
                Quarter(x, j * 5, j * 4 + (j + 1) % 4, j * 4 + (j + 2) % 4, j * 4 + (j + 3) % 4);
        }
        for (int i = 0; i < 16; i++)
            b[i] += x[i];
    }

    static void Quarter(Span<uint> x, int a, int b, int c, int d)
    {
        x[b] ^= BitOperations.RotateLeft(x[a] + x[d], 7);
        x[c] ^= BitOperations.RotateLeft(x[b] + x[a], 9);
        x[d] ^= BitOperations.RotateLeft(x[c] + x[b], 13);
        x[a] ^= BitOperations.RotateLeft(x[d] + x[c], 18);
    }
}
