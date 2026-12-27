using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>
/// A cipher as OpenSSL's EVP_CIPHER_CTX has it: it gives out what it can after each piece of data. .NET only has CBC and ECB like that, so the
/// other modes are made here, of AES or triple DES for single blocks.
/// </summary>
abstract class CipherState
{
    protected bool Encrypts;

    /// <summary>What was wrong, for the messages of OpenSSL's errors</summary>
    public sealed class Failure(string problem, bool tag = false) : Exception(problem)
    {
        public bool Tag => tag;
    }

    protected static Failure Failed => new("cipher operation failed");

    public static CipherState Create(string family, string mode) =>
        (family, mode) switch
        {
            ("ChaCha20", "") => new ChaChaState(),
            ("ChaCha20", "Poly1305") => new ChaChaPolyState(),
            (_, "CBC" or "ECB") => new BlockState(family == "DES", mode == "CBC"),
            (_, "CCM") => new CcmState(),
            (_, "GCM") => new GcmState(),
            _ => new StreamState(family == "DES", mode),
        };

    /// <summary>As EVP_CipherInit_ex, whose arguments may be missing: then what was there before stays.</summary>
    public abstract void Init(byte[] key, byte[] iv, bool? encrypts);

    public abstract byte[] Update(ReadOnlySpan<byte> data);

    public virtual byte[] Final() => [];

    public abstract CipherState Copy();

    public virtual void SetPadding(bool on) { }

    // these are for ciphers with a tag only
    public virtual void Authenticate(ReadOnlySpan<byte> data) => throw Failed;

    public virtual byte[] Tag => throw Failed;

    public virtual void SetTag(int length, byte[] tag) => throw Failed;

    /// <summary>AES or triple DES for blocks that have nothing to do with each other</summary>
    protected static SymmetricAlgorithm Blocks(bool des, byte[] key)
    {
        SymmetricAlgorithm made = des ? TripleDES.Create() : Aes.Create();
        // with two keys, the first is the third, too
        made.Key = des && key.Length == 16 ? [.. key, .. key.AsSpan(0, 8)] : key;
        return made;
    }
}

/// <summary>CBC and ECB: whole blocks, with padding at the end.</summary>
sealed class BlockState(bool des, bool chained) : CipherState
{
    readonly int size = des ? 8 : 16;
    byte[] key, iv = new byte[des ? 8 : 16], last = new byte[des ? 8 : 16];
    byte[] rest = [];
    bool pads = true;

    public override void Init(byte[] key, byte[] iv, bool? encrypts)
    {
        this.key = key ?? this.key;
        this.iv = iv ?? this.iv;
        last = this.iv;
        rest = [];
        Encrypts = encrypts ?? Encrypts;
    }

    public override void SetPadding(bool on) => pads = on;

    public override byte[] Update(ReadOnlySpan<byte> data)
    {
        byte[] all = [.. rest, .. data];
        int whole = all.Length / size * size;
        if (pads && !Encrypts && whole == all.Length && whole > 0)
            whole -= size; // this may be the last one, with the padding
        rest = all[whole..];
        return whole == 0 ? [] : Run(all.AsSpan(0, whole));
    }

    byte[] Run(ReadOnlySpan<byte> blocks)
    {
        using var cipher = Blocks(des, key);
        if (!chained)
            return Encrypts ? cipher.EncryptEcb(blocks, PaddingMode.None) : cipher.DecryptEcb(blocks, PaddingMode.None);
        var done = Encrypts ? cipher.EncryptCbc(blocks, last, PaddingMode.None) : cipher.DecryptCbc(blocks, last, PaddingMode.None);
        last = (Encrypts ? done : blocks)[^size..].ToArray();
        return done;
    }

    public override byte[] Final()
    {
        if (!pads)
            return rest.Length == 0 ? [] : throw new Failure("wrong final block length");
        if (Encrypts)
        {
            var padded = new byte[size];
            padded.AsSpan().Fill((byte)(size - rest.Length));
            rest.CopyTo(padded, 0);
            rest = [];
            return Run(padded);
        }
        if (rest.Length != size)
            throw new Failure("wrong final block length");
        var block = Run(rest);
        rest = [];
        // looks at all bytes in any case, so that the time says less about them
        int count = block[^1], wrong = count == 0 || count > size ? 1 : 0;
        for (int i = 1; i <= size; i++)
            wrong |= i <= count ? block[size - i] ^ count : 0;
        return wrong != 0 ? throw new Failure("bad decrypt") : block[..(size - count)];
    }

    public override CipherState Copy() => (BlockState)MemberwiseClone(); // no array is changed once it is there
}

/// <summary>CTR, OFB, CFB and CFB8: bytes that are combined with the data by xor.</summary>
sealed class StreamState(bool des, string mode) : CipherState
{
    readonly int size = des ? 8 : 16;
    byte[] key;
    byte[] iv = new byte[des ? 8 : 16];

    /// <summary>The counter, or the block that is encrypted next</summary>
    byte[] now = new byte[des ? 8 : 16];

    /// <summary>The block in use, and how much of it is used</summary>
    byte[] stream = [];
    int used;

    public override void Init(byte[] key, byte[] iv, bool? encrypts)
    {
        this.key = key ?? this.key;
        if (iv != null || mode != "CTR") // OpenSSL goes on counting
            now = [.. this.iv = iv ?? this.iv];
        stream = [];
        used = 0;
        Encrypts = encrypts ?? Encrypts;
    }

    public override byte[] Update(ReadOnlySpan<byte> data)
    {
        var done = new byte[data.Length];
        using var cipher = Blocks(des, key);
        if (mode == "CTR")
            Count(cipher, data, done);
        else
        {
            cipher.Mode = CipherMode.ECB;
            cipher.Padding = PaddingMode.None;
            using var one = cipher.CreateEncryptor();
            if (mode == "CFB8")
                for (int i = 0; i < data.Length; i++)
                {
                    stream = new byte[size];
                    one.TransformBlock(now, 0, size, stream, 0);
                    done[i] = (byte)(data[i] ^ stream[0]);
                    now = [.. now.AsSpan(1), Encrypts ? done[i] : data[i]];
                }
            else
                for (int i = 0; i < data.Length; i++)
                {
                    if (used == stream.Length)
                    {
                        stream = new byte[size];
                        one.TransformBlock(now, 0, size, stream, 0);
                        now = mode == "OFB" ? stream : new byte[size];
                        used = 0;
                    }
                    done[i] = (byte)(data[i] ^ stream[used]);
                    if (mode == "CFB")
                        now[used] = Encrypts ? done[i] : data[i];
                    used++;
                }
        }
        return done;
    }

    void Count(SymmetricAlgorithm cipher, ReadOnlySpan<byte> data, Span<byte> done)
    {
        for (int at = 0; at < data.Length; )
        {
            if (used == stream.Length)
            {
                stream = new byte[Math.Min((data.Length - at + size - 1) / size, 256) * size];
                for (int i = 0; i < stream.Length; i += size)
                {
                    now.CopyTo(stream, i);
                    for (int j = size; --j >= 0 && ++now[j] == 0; ) { }
                }
                stream = cipher.EncryptEcb(stream, PaddingMode.None);
                used = 0;
            }
            int count = Math.Min(stream.Length - used, data.Length - at);
            Xor(data.Slice(at, count), stream.AsSpan(used, count), done[at..]);
            at += count;
            used += count;
        }
    }

    internal static void Xor(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, Span<byte> to)
    {
        int i = 0;
        for (; i <= a.Length - Vector<byte>.Count; i += Vector<byte>.Count)
            (new Vector<byte>(a[i..]) ^ new Vector<byte>(b[i..])).CopyTo(to[i..]);
        for (; i < a.Length; i++)
            to[i] = (byte)(a[i] ^ b[i]);
    }

    public override CipherState Copy()
    {
        var copy = (StreamState)MemberwiseClone();
        (copy.now, copy.stream) = ([.. now], [.. stream]);
        return copy;
    }
}

/// <summary>What the ciphers with a tag have in common.</summary>
abstract class TaggedState : CipherState
{
    protected byte[] Key, Iv, Expected;
    protected bool HasData, Finished;
    protected List<byte> Others = [];
    protected byte[] Computed;

    public override void Init(byte[] key, byte[] iv, bool? encrypts)
    {
        Key = key ?? Key;
        Iv = iv ?? Iv;
        Encrypts = encrypts ?? Encrypts;
        if (key == null && iv == null)
            return; // a new IV is needed for new data
        (HasData, Finished, Others, Computed) = (false, false, [], null);
        if (Key != null && Iv != null)
            Begin();
    }

    /// <summary>Both key and IV are there.</summary>
    protected virtual void Begin() { }

    protected void Check()
    {
        if (Finished || Key == null || Iv == null)
            throw Failed;
    }

    public override void Authenticate(ReadOnlySpan<byte> data)
    {
        Check();
        if (HasData)
            throw Failed;
        Others.AddRange(data);
    }

    public override byte[] Tag => Encrypts && Computed != null ? Computed : throw new Failure("invalid tag");

    public override void SetTag(int length, byte[] tag)
    {
        if (length is < 1 or > 16 || Encrypts && tag != null)
            throw new Failure("invalid tag");
        Expected = tag ?? Expected;
    }

    public override byte[] Final()
    {
        Check();
        Finished = true;
        Computed = ComputeTag();
        if (!Encrypts && (Expected == null || !CryptographicOperations.FixedTimeEquals(Computed.AsSpan(0, Expected.Length), Expected)))
            throw new Failure(null, true);
        return [];
    }

    protected virtual byte[] ComputeTag() => null;

    public override CipherState Copy()
    {
        var copy = (TaggedState)MemberwiseClone();
        copy.Others = [.. Others];
        return copy;
    }
}

sealed class GcmState : TaggedState
{
    byte[] mask;
    GHash hash;

    /// <summary>The next block to encrypt, of which only the last four bytes count, unlike in the mode CTR; and what the data is combined with</summary>
    byte[] next, stream;
    int used;
    long length;

    protected override void Begin()
    {
        using var aes = Blocks(false, Key);
        hash = new GHash(aes.EncryptEcb(new byte[16], PaddingMode.None));
        var start = new byte[16];
        if (Iv.Length == 12)
        {
            Iv.CopyTo(start, 0);
            start[15] = 1;
        }
        else
        {
            var all = hash;
            all.Add(Iv);
            start = all.Finish(0, Iv.Length);
        }
        mask = aes.EncryptEcb(start, PaddingMode.None);
        BinaryPrimitives.WriteUInt32BigEndian(start.AsSpan(12), BinaryPrimitives.ReadUInt32BigEndian(start.AsSpan(12)) + 1);
        length = 0;
        next = start;
        stream = [];
        used = 0;
    }

    public override byte[] Update(ReadOnlySpan<byte> data)
    {
        Check();
        if (!HasData)
        {
            hash.Add([.. Others]);
            hash.FillUp();
            HasData = true;
        }
        if (!Encrypts)
            hash.Add(data);
        var done = new byte[data.Length];
        using var aes = Blocks(false, Key);
        for (int at = 0; at < data.Length; )
        {
            if (used == stream.Length)
            {
                var blocks = new byte[Math.Min((data.Length - at + 15) / 16, 256) * 16];
                uint number = BinaryPrimitives.ReadUInt32BigEndian(next.AsSpan(12));
                for (int i = 0; i < blocks.Length; i += 16)
                {
                    next.CopyTo(blocks, i);
                    BinaryPrimitives.WriteUInt32BigEndian(blocks.AsSpan(i + 12), number++);
                }
                next = [.. next.AsSpan(0, 12), 0, 0, 0, 0];
                BinaryPrimitives.WriteUInt32BigEndian(next.AsSpan(12), number);
                stream = aes.EncryptEcb(blocks, PaddingMode.None);
                used = 0;
            }
            int count = Math.Min(stream.Length - used, data.Length - at);
            StreamState.Xor(data.Slice(at, count), stream.AsSpan(used, count), done.AsSpan(at));
            at += count;
            used += count;
        }
        if (Encrypts)
            hash.Add(done);
        length += data.Length;
        return done;
    }

    protected override byte[] ComputeTag()
    {
        if (!HasData)
        {
            hash.Add([.. Others]);
            hash.FillUp();
        }
        var tag = hash.Finish(Others.Count, length);
        StreamState.Xor(tag, mask, tag);
        return tag;
    }
}

/// <summary>
/// GHASH of GCM. The multiplication follows ghash_ctmul64.c of BearSSL by Thomas Pornin (see THIRD-PARTY-NOTICES.md): it takes the same time for all
/// keys and data, because it has no tables.
/// </summary>
struct GHash
{
    readonly ulong h0, h1, h2, h0r, h1r, h2r;
    ulong y0, y1;
    System.Runtime.CompilerServices.InlineArray16<byte> part;
    int filled;

    public GHash(ReadOnlySpan<byte> key)
    {
        h1 = BinaryPrimitives.ReadUInt64BigEndian(key);
        h0 = BinaryPrimitives.ReadUInt64BigEndian(key[8..]);
        (h0r, h1r) = (Reverse(h0), Reverse(h1));
        (h2, h2r) = (h0 ^ h1, h0r ^ h1r);
    }

    public void Add(ReadOnlySpan<byte> data)
    {
        Span<byte> block = part;
        if (filled > 0)
        {
            int count = Math.Min(16 - filled, data.Length);
            data[..count].CopyTo(block[filled..]);
            data = data[count..];
            if ((filled += count) < 16)
                return;
            Block(block);
            filled = 0;
        }
        for (; data.Length >= 16; data = data[16..])
            Block(data);
        data.CopyTo(block);
        filled = data.Length;
    }

    public void FillUp()
    {
        if (filled == 0)
            return;
        Span<byte> block = part;
        block[filled..].Clear();
        Block(block);
        filled = 0;
    }

    public byte[] Finish(long others, long data)
    {
        FillUp();
        var last = new byte[16];
        BinaryPrimitives.WriteInt64BigEndian(last, others * 8);
        BinaryPrimitives.WriteInt64BigEndian(last.AsSpan(8), data * 8);
        Block(last);
        BinaryPrimitives.WriteUInt64BigEndian(last, y1);
        BinaryPrimitives.WriteUInt64BigEndian(last.AsSpan(8), y0);
        return last;
    }

    void Block(ReadOnlySpan<byte> block)
    {
        y1 ^= BinaryPrimitives.ReadUInt64BigEndian(block);
        y0 ^= BinaryPrimitives.ReadUInt64BigEndian(block[8..]);
        ulong y0r = Reverse(y0), y1r = Reverse(y1);
        ulong z0 = Multiply(y0, h0), z1 = Multiply(y1, h1), z2 = Multiply(y0 ^ y1, h2) ^ z0 ^ z1;
        ulong z0h = Multiply(y0r, h0r), z1h = Multiply(y1r, h1r), z2h = Multiply(y0r ^ y1r, h2r) ^ z0h ^ z1h;
        (z0h, z1h, z2h) = (Reverse(z0h) >> 1, Reverse(z1h) >> 1, Reverse(z2h) >> 1);
        ulong v0 = z0, v1 = z0h ^ z2, v2 = z1 ^ z2h, v3 = z1h;
        v3 = v3 << 1 | v2 >> 63;
        v2 = v2 << 1 | v1 >> 63;
        v1 = v1 << 1 | v0 >> 63;
        v0 <<= 1;
        v2 ^= v0 ^ v0 >> 1 ^ v0 >> 2 ^ v0 >> 7;
        v1 ^= v0 << 63 ^ v0 << 62 ^ v0 << 57;
        v3 ^= v1 ^ v1 >> 1 ^ v1 >> 2 ^ v1 >> 7;
        v2 ^= v1 << 63 ^ v1 << 62 ^ v1 << 57;
        (y0, y1) = (v2, v3);
    }

    /// <summary>The lower half of the product of two polynomials. The bits in between take the carries.</summary>
    static ulong Multiply(ulong x, ulong y)
    {
        const ulong m0 = 0x1111111111111111, m1 = 0x2222222222222222, m2 = 0x4444444444444444, m3 = 0x8888888888888888;
        ulong x0 = x & m0, x1 = x & m1, x2 = x & m2, x3 = x & m3, y0 = y & m0, y1 = y & m1, y2 = y & m2, y3 = y & m3;
        return (x0 * y0 ^ x1 * y3 ^ x2 * y2 ^ x3 * y1) & m0 | (x0 * y1 ^ x1 * y0 ^ x2 * y3 ^ x3 * y2) & m1
            | (x0 * y2 ^ x1 * y1 ^ x2 * y0 ^ x3 * y3) & m2 | (x0 * y3 ^ x1 * y2 ^ x2 * y1 ^ x3 * y0) & m3;
    }

    static ulong Reverse(ulong x)
    {
        x = (x & 0x5555555555555555) << 1 | x >> 1 & 0x5555555555555555;
        x = (x & 0x3333333333333333) << 2 | x >> 2 & 0x3333333333333333;
        x = (x & 0x0F0F0F0F0F0F0F0F) << 4 | x >> 4 & 0x0F0F0F0F0F0F0F0F;
        return BinaryPrimitives.ReverseEndianness(x);
    }
}

/// <summary>CCM takes all data at once, and needs the length of the tag before.</summary>
sealed class CcmState : TaggedState
{
    int size = 12;

    /// <summary>Whether the tag was right. Final must not pass data for authentication only, which no Update has checked.</summary>
    bool verified;

    public override void Init(byte[] key, byte[] iv, bool? encrypts)
    {
        base.Init(key, iv, encrypts);
        verified = false;
    }

    public override void SetTag(int length, byte[] tag)
    {
        if (length is < 4 or > 16 || length % 2 != 0 || Encrypts && tag != null)
            throw new Failure("invalid tag length");
        size = length;
        Expected = tag ?? Expected;
    }

    public override byte[] Update(ReadOnlySpan<byte> data)
    {
        Check();
        if (HasData)
            throw Failed;
        var done = new byte[data.Length];
        using var ccm = new AesCcm(Key);
        if (Encrypts)
        {
            ccm.Encrypt(Iv, data, done, Computed = new byte[size], [.. Others]);
        }
        else
        {
            if (Expected == null)
                throw Failed;
            try
            {
                ccm.Decrypt(Iv, data, Expected, done, [.. Others]);
                verified = true;
            }
            catch (AuthenticationTagMismatchException)
            {
                throw Failed;
            }
        }
        HasData = true;
        return done;
    }

    public override byte[] Final() => Encrypts || verified ? [] : throw new Failure(null, true);
}

/// <summary>ChaCha20 (RFC 8439). The IV of OpenSSL begins with the first counter.</summary>
class ChaChaState : CipherState
{
    protected uint[] State = new uint[16];
    byte[] stream = new byte[64];
    int used = 64;

    public override void Init(byte[] key, byte[] iv, bool? encrypts)
    {
        Encrypts = encrypts ?? Encrypts;
        if (key != null)
        {
            Read("expand 32-byte k"u8, 0);
            Read(key, 4);
        }
        if (iv != null)
            Read(iv, 12);
        used = 64;
    }

    void Read(ReadOnlySpan<byte> bytes, int at)
    {
        for (int i = 0; i < bytes.Length; i += 4)
            State[at + i / 4] = BinaryPrimitives.ReadUInt32LittleEndian(bytes[i..]);
    }

    public override byte[] Update(ReadOnlySpan<byte> data)
    {
        var done = new byte[data.Length];
        for (int at = 0; at < data.Length; )
        {
            if (used == 64)
            {
                NextBlock();
                used = 0;
            }
            int count = Math.Min(64 - used, data.Length - at);
            StreamState.Xor(data.Slice(at, count), stream.AsSpan(used, count), done.AsSpan(at));
            at += count;
            used += count;
        }
        return done;
    }

    void NextBlock()
    {
        Span<uint> x = stackalloc uint[16];
        State.CopyTo(x);
        for (int i = 0; i < 10; i++)
        {
            Quarter(x, 0, 4, 8, 12);
            Quarter(x, 1, 5, 9, 13);
            Quarter(x, 2, 6, 10, 14);
            Quarter(x, 3, 7, 11, 15);
            Quarter(x, 0, 5, 10, 15);
            Quarter(x, 1, 6, 11, 12);
            Quarter(x, 2, 7, 8, 13);
            Quarter(x, 3, 4, 9, 14);
        }
        for (int i = 0; i < 16; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(stream.AsSpan(i * 4), x[i] + State[i]);
        if (++State[12] == 0)
            State[13]++; // OpenSSL has a counter of 64 bits here, unlike the RFC
    }

    static void Quarter(Span<uint> x, int a, int b, int c, int d)
    {
        x[a] += x[b];
        x[d] = BitOperations.RotateLeft(x[d] ^ x[a], 16);
        x[c] += x[d];
        x[b] = BitOperations.RotateLeft(x[b] ^ x[c], 12);
        x[a] += x[b];
        x[d] = BitOperations.RotateLeft(x[d] ^ x[a], 8);
        x[c] += x[d];
        x[b] = BitOperations.RotateLeft(x[b] ^ x[c], 7);
    }

    public override CipherState Copy()
    {
        var copy = (ChaChaState)MemberwiseClone();
        (copy.State, copy.stream) = ([.. State], [.. stream]);
        return copy;
    }
}

/// <summary>ChaCha20-Poly1305. .NET computes the tag, at the end and from all of the data, so that is kept until then.</summary>
sealed class ChaChaPolyState : TaggedState
{
    ChaChaState stream;
    MemoryStream plain;

    byte[] Nonce => [.. new byte[12 - Iv.Length], .. Iv];

    protected override void Begin()
    {
        stream = new ChaChaState();
        stream.Init(Key, [1, 0, 0, 0, .. Nonce], true); // the block before is for the tag
        plain = new MemoryStream();
    }

    public override byte[] Update(ReadOnlySpan<byte> data)
    {
        Check();
        HasData = true;
        var done = stream.Update(data);
        plain.Write(Encrypts ? data : done);
        return done;
    }

    protected override byte[] ComputeTag()
    {
        using var whole = new ChaCha20Poly1305(Key);
        var tag = new byte[16];
        whole.Encrypt(Nonce, plain.ToArray(), new byte[plain.Length], tag, Others.ToArray());
        return tag;
    }

    public override CipherState Copy()
    {
        var copy = (ChaChaPolyState)base.Copy();
        copy.stream = (ChaChaState)stream?.Copy();
        copy.plain = new MemoryStream();
        plain?.WriteTo(copy.plain);
        return copy;
    }
}

sealed class CipherObj(RClass c, CipherState state) : RObject(c)
{
    public CipherState State = state;
}

static partial class OpenSsl
{
    sealed class HashObj(RClass c, Hashing hash) : RObject(c)
    {
        public readonly Hashing Hash = hash;
    }

    /// <summary>For OpenSSL::Digest and OpenSSL::Cipher. The locks are for threads that share one object.</summary>
    static void DefineCiphers(Action<string, int, Func<Value[], Value>> does)
    {
        does("hash_new", 1, a => new HashObj(CObject, Hashing.Create(a[0].O.ToString())));
        does("hash_lengths", 1, a => new RArray([(long)((HashObj)a[0].O).Hash.Length, (long)((HashObj)a[0].O).Hash.BlockLength]));
        does("hash_add", 2, a =>
        {
            lock (a[0].O)
                ((HashObj)a[0].O).Hash.Add(((RString)a[1].O).Sp);
            return Nil;
        });
        // this also starts again
        does("hash_finish", 1, a =>
        {
            lock (a[0].O)
                return Binary(((HashObj)a[0].O).Hash.Finish());
        });
        does("hash_copy", 1, a =>
        {
            lock (a[0].O)
                return new HashObj(CObject, ((HashObj)a[0].O).Hash.Copy());
        });

        does("cipher_new", 2, a => new CipherObj(CObject, CipherState.Create(a[0].O.ToString(), a[1].O.ToString())));
        does("cipher_copy", 1, a =>
        {
            lock (a[0].O)
                return new CipherObj(CObject, State(a[0]).Copy());
        });
        // object, key, IV, and whether it encrypts; nil stands for what was there
        does("cipher_init", 4, a => Cipher(a[0], "", c =>
        {
            c.Init(a[1].IsNil ? null : Bytes(a[1]), a[2].IsNil ? null : Bytes(a[2]), a[3].IsNil ? null : Truthy(a[3]));
            return Nil;
        }));
        does("cipher_update", 2, a => Cipher(a[0], "EVP_CipherUpdate", c => Binary(c.Update(((RString)a[1].O).Sp))));
        does("cipher_final", 1, a => Cipher(a[0], "cipher final failed", c => Binary(c.Final())));
        does("cipher_padding", 2, a => Cipher(a[0], "", c =>
        {
            c.SetPadding(Truthy(a[1]));
            return Nil;
        }));
        does("cipher_authenticate", 2, a => Cipher(a[0], "couldn't set additional authenticated data", c =>
        {
            c.Authenticate(((RString)a[1].O).Sp);
            return Nil;
        }));
        does("cipher_tag", 1, a => Cipher(a[0], "retrieving the authentication tag failed", c => Binary(c.Tag)));
        does("cipher_set_tag", 3, a => Cipher(a[0], a[2].IsNil ? "unable to set authentication tag length" : "unable to set AEAD tag", c =>
        {
            c.SetTag(checked((int)ToLong(a[1])), a[2].IsNil ? null : Bytes(a[2]));
            return Nil;
        }));
    }

    static CipherState State(Value v) => ((CipherObj)v.O).State;

    static Value Cipher(Value cipher, string message, Func<CipherState, Value> body)
    {
        try
        {
            lock (cipher.O)
                return body(State(cipher));
        }
        catch (CipherState.Failure e) when (e.Tag)
        {
            throw Err(ErrorClass("Cipher", "AuthTagError"), "AEAD authentication tag verification failed");
        }
        catch (Exception e) when (e is CipherState.Failure or CryptographicException or PlatformNotSupportedException)
        {
            throw Err(ErrorClass("Cipher", "CipherError"), message == "" ? e.Message : $"{message}: {e.Message}");
        }
    }
}
