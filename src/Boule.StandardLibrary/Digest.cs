using System.Security.Cryptography;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>A hash function and what it has seen so far. .NET has all but RIPEMD-160.</summary>
abstract class Hashing
{
    public abstract int Length { get; }

    /// <summary>In bytes, as HMAC needs it.</summary>
    public abstract int BlockLength { get; }

    public abstract void Add(ReadOnlySpan<byte> bytes);

    /// <summary>Gives the result and starts again.</summary>
    public abstract byte[] Finish();

    public abstract Hashing Copy();

    public static Hashing Create(string name) =>
        name switch
        {
            "MD5" => new NetHashing(HashAlgorithmName.MD5, 64),
            "SHA1" => new NetHashing(HashAlgorithmName.SHA1, 64),
            "SHA256" => new NetHashing(HashAlgorithmName.SHA256, 64),
            "SHA384" => new NetHashing(HashAlgorithmName.SHA384, 128),
            "SHA512" => new NetHashing(HashAlgorithmName.SHA512, 128),
            "RMD160" or "RIPEMD160" => new RipeMD160(),
            "SHA224" => new Sha224(),
            "SHA512-224" => new Sha512Part(224),
            "SHA512-256" => new Sha512Part(256),
            "SHA3-224" => new Sha3(224),
            "SHA3-256" => new Sha3(256),
            "SHA3-384" => new Sha3(384),
            "SHA3-512" => new Sha3(512),
            _ => null,
        };
}

sealed class NetHashing(IncrementalHash hash, int blockLength) : Hashing
{
    public NetHashing(HashAlgorithmName name, int blockLength)
        : this(IncrementalHash.CreateHash(name), blockLength) { }

    public override int Length => hash.HashLengthInBytes;

    public override int BlockLength => blockLength;

    public override void Add(ReadOnlySpan<byte> bytes) => hash.AppendData(bytes);

    public override byte[] Finish() => hash.GetHashAndReset();

    public override Hashing Copy() => new NetHashing(hash.Clone(), blockLength);
}

public sealed class DigestObj(RClass c) : RObject(c)
{
    internal Hashing Hashing = Digest.HashingOf(c) ?? throw Err(CRuntimeError, "Digest::Base cannot be directly inherited in Ruby");
}

/// <summary>Digest::Base, the parent of the classes for each hash function. The rest is in lib/digest.so.rb.</summary>
static class Digest
{
    static RClass baseClass;

    /// <summary>That of the ancestor directly below Digest::Base, by its name. Null if there is none.</summary>
    internal static Hashing HashingOf(RClass c)
    {
        while (c.Super != baseClass)
            c = c.Super;
        const string prefix = "Digest::";
        return c.Name?.StartsWith(prefix) == true ? Create(c.Name[prefix.Length..]) : null;

        static Hashing Create(string name) =>
            name switch
            {
                // of digest 3.3, and not for OpenSSL::Digest
                "BLAKE3" => new Blake3(),
                "CRC32" => new Crc32Hashing(),
                _ => Hashing.Create(name),
            };
    }

    public static void Define()
    {
        var module = (RClass)CObject.K["Digest"].O;
        D1(Sing(module), "hexencode", (s, a) => AsciiStr(Convert.ToHexStringLower(ToStr(a).Sp)));

        var c = baseClass = (RClass)module.K["Base"].O;
        c.Allocator = c => c == baseClass ? throw Err(CNotImpl, "Digest::Base is an abstract class") : new DigestObj(c);
        // the locks are for threads that share one object: .NET's hash functions must not be used by two at a time
        D1(c, "initialize_copy", (s, a) =>
        {
            if (a.O == s.O)
                return s;
            Fz((RBasic)s.O);
            if (a.O is not DigestObj other)
                throw Err(CRuntimeError, "Digest::Base cannot be directly inherited in Ruby"); // as misleading as in CRuby
            if (other.Hashing.GetType() != Of(s).Hashing.GetType() || other.Hashing.Length != Of(s).Hashing.Length)
                throw Err(CTypeError, "different algorithms");
            lock (other)
                Of(s).Hashing = other.Hashing.Copy();
            return s;
        });
        D0(c, "reset", s =>
        {
            lock (Of(s))
                Of(s).Hashing.Finish();
            return s;
        });
        D1(c, "update", (s, a) =>
        {
            var text = ToStr(a);
            lock (Of(s))
                Of(s).Hashing.Add(text.Sp);
            return s;
        });
        Also(c, "update", "<<");
        D0(c, "finish", s =>
        {
            lock (Of(s))
                return new RString(Of(s).Hashing.Finish()) { Enc = REnc.Binary };
        });
        c.M["finish"].V = Vis.Private;
        D0(c, "digest_length", s => (long)Of(s).Hashing.Length);
        D0(c, "block_length", s => (long)Of(s).Hashing.BlockLength);
    }

    static DigestObj Of(Value v) => (DigestObj)v.O;
}
