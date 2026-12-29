using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>The certificates that an OpenSSL::X509::Store trusts, and others that help to find a way to them.</summary>
sealed class TrustStore(RClass c) : RObject(c)
{
    readonly List<X509Certificate2> roots = [];
    readonly List<X509Certificate2> others = [];
    readonly List<Func<IEnumerable<X509Certificate2>>> files = [];
    readonly List<string> directories = [];
    bool asksWindows;

    public void Add(X509Certificate2 certificate)
    {
        lock (roots)
            (certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData) ? roots : others).Add(certificate);
    }

    /// <summary>For files that are only read when a certificate is checked.</summary>
    public void Later(string file)
    {
        lock (roots)
            files.Add(() => Read(file));
    }

    public void AddDirectory(string path)
    {
        lock (roots)
            directories.Add(path);
    }

    /// <summary>Trusts what Windows trusts as well, which has no files for it.</summary>
    public void TrustWindows() => asksWindows = true;

    /// <summary>
    /// The certificates from one to its root, if Windows trusts it for this purpose, or null. Windows gets many roots only when somebody asks for a
    /// chain that needs one, so reading them all would not be enough. The answer is only for this certificate: what a root may be used for,
    /// until when, and which certificates below it are not trusted is known to Windows and not written in the root.
    /// </summary>
    static List<X509Certificate2> AskWindows(X509Certificate2 certificate, IEnumerable<X509Certificate2> given, DateTime? time, Purpose purpose)
    {
        List<X509Certificate2> Ask(X509Certificate2 about, string use)
        {
            using var chain = new X509Chain();
            var policy = chain.ChainPolicy;
            policy.RevocationMode = X509RevocationMode.NoCheck;
            policy.DisableCertificateDownloads = true;
            policy.ExtraStore.AddRange(given.ToArray());
            if (time is { } at)
            {
                policy.VerificationTime = at;
                policy.VerificationTimeIgnored = false;
            }
            if (use != null)
                policy.ApplicationPolicy.Add(new Oid(use));
            chain.Build(about);
            // Verify itself looks at the dates. Whatever else there is, also what is not known here, means no trust
            const X509ChainStatusFlags harmless = X509ChainStatusFlags.NotTimeValid;
            if (chain.ChainElements.Count == 0 || chain.ChainStatus.Concat(chain.ChainElements.SelectMany(e => e.ChainElementStatus)).Any(s => (s.Status & ~harmless) != 0))
                return null;
            return [.. chain.ChainElements.Select(e => X509CertificateLoader.LoadCertificate(e.Certificate.RawData))];
        }
        var found = Ask(certificate, purpose?.Use);
        // without a purpose, at least the root has to be one for servers, like those in the files that OpenSSL reads elsewhere
        return found == null || purpose == null && Ask(found[^1], Purpose.Server.Use) == null ? null : found;
    }

    public static List<X509Certificate2> Parse(ReadOnlySpan<char> text)
    {
        var all = new List<X509Certificate2>();
        while (PemEncoding.TryFind(text, out var found))
        {
            if (text[found.Label] is "CERTIFICATE" or "X509 CERTIFICATE")
            {
                var bytes = new byte[found.DecodedDataLength];
                if (Convert.TryFromBase64Chars(text[found.Base64Data], bytes, out int size))
                    try
                    {
                        all.Add(X509CertificateLoader.LoadCertificate(bytes.AsSpan(0, size)));
                    }
                    catch (CryptographicException) { } // one that nobody can read helps nobody
            }
            text = text[found.Location.End..];
        }
        return all;
    }

    static List<X509Certificate2> Read(string file)
    {
        try
        {
            return Parse(File.ReadAllText(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return []; // OpenSSL does not say anything either
        }
    }

    /// <summary>Reads the directories: files that are named after the hash of a certificate's subject. False if nothing is new.</summary>
    bool ReadDirectories()
    {
        string[] paths;
        lock (roots)
        {
            paths = [.. directories];
            directories.Clear();
        }
        foreach (var file in paths.SelectMany(p => p.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)).Where(Directory.Exists).SelectMany(Directory.EnumerateFiles))
            if (Path.GetFileName(file) is { Length: > 9 } name && name[8] == '.' && name.AsSpan(0, 8).IndexOfAnyExcept(hex) < 0)
                Read(file).ForEach(Add);
        return paths.Length > 0;
    }

    static readonly System.Buffers.SearchValues<char> hex = System.Buffers.SearchValues.Create("0123456789abcdef");

    /// <summary>The chain of a certificate from it to the root, and what is wrong with it, as (depth, number of OpenSSL's error)</summary>
    /// <param name="connection">Whether to refuse weak keys and signatures as well, which OpenSSL does for TLS only</param>
    public (List<byte[]> Chain, List<(int Depth, int Error)> Problems) Verify(
        X509Certificate2 certificate, IEnumerable<X509Certificate2> given, DateTime? time, Purpose purpose, int depth, bool connection)
    {
        Func<IEnumerable<X509Certificate2>>[] unread;
        lock (roots)
        {
            unread = [.. files];
            files.Clear();
        }
        foreach (var file in unread)
            foreach (var found in file())
                Add(found);
        var result = Check();
        bool Fails() => result.Problems.Any(p => IsUntrusted(p.Error));
        if (Fails() && ReadDirectories())
            result = Check();
        return Fails() && asksWindows && AskWindows(certificate, given, time, purpose) is { } known ? Check(known) : result;

        // `known` are the certificates of a chain that Windows trusts, from the first one to the root
        (List<byte[]>, List<(int, int Error)> Problems) Check(List<X509Certificate2> known = null)
        {
            X509Certificate2[] anchors, trusted, helpers;
            lock (roots)
            {
                anchors = known == null ? [.. roots] : [.. roots, known[^1]];
                trusted = [.. others];
            }
            helpers = known == null ? [.. trusted, .. given] : [.. known];
            var way = Build(certificate);
            var problems = ProblemsOf(way);
            if (problems.Count > 0)
            {
                // another way to a root is better if nothing is wrong with it, or if this one does not get to a root
                bool lost = problems.Exists(p => IsUntrusted(p.Error));
                foreach (var other in OthersThan(way, [certificate.RawData]))
                {
                    var left = ProblemsOf(other);
                    if (left.Count == 0 || lost && !left.Exists(p => IsUntrusted(p.Error)))
                    {
                        (way, problems) = (other, left);
                        if (left.Count == 0)
                            break;
                        lost = false;
                    }
                }
            }
            return ([.. way.Links.Select(l => l.Certificate.RawData)], problems);

            Way Build(X509Certificate2 from)
            {
                using var chain = new X509Chain();
                var policy = chain.ChainPolicy;
                policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                policy.RevocationMode = X509RevocationMode.NoCheck;
                policy.DisableCertificateDownloads = true;
                if (time is { } at)
                {
                    policy.VerificationTime = at;
                    policy.VerificationTimeIgnored = false;
                }
                if (purpose != null)
                    policy.ApplicationPolicy.Add(new Oid(purpose.Use));
                policy.CustomTrustStore.AddRange(anchors);
                policy.ExtraStore.AddRange(helpers);
                chain.Build(from);
                return new([.. chain.ChainElements.Select(e => (e.Certificate, All(e.ChainElementStatus)))], All(chain.ChainStatus));
            }

            // An authority can have several certificates with the same key: one that it signed itself, and one from another authority. .NET takes one of
            // them, on macOS also one that only the system knows. These are the ways that go on with another one, which has to come from the program,
            // the server or the store, and to get to a root of the store.
            IEnumerable<Way> OthersThan(Way way, List<byte[]> tried)
            {
                const int most = 20; // a server can send as many as it likes
                bool IsNew(X509Certificate2 c) => !tried.Exists(t => t.AsSpan().SequenceEqual(c.RawData));
                for (int i = 1; i < way.Links.Count; i++)
                {
                    var taken = way.Links[i].Certificate;
                    foreach (var same in anchors.Concat(helpers).Where(c => IsSameAuthority(c, taken) && !c.RawData.AsSpan().SequenceEqual(taken.RawData)))
                    {
                        if (tried.Count >= most)
                            yield break;
                        if (!IsNew(same))
                            continue;
                        tried.Add(same.RawData);
                        if (!IsSignedBy(way.Links[i - 1].Certificate, same))
                            continue; // not left to .NET, which has only seen the one that this replaces
                        var rest = Build(same);
                        foreach (var end in new[] { rest }.Concat(OthersThan(rest, tried)))
                            // .NET does not see both parts at once, so names that an authority may not sign for would go unnoticed
                            if (IsTrusted(end) && !end.Links.Exists(l => l.Certificate.Extensions.Any(e => e.Oid.Value == "2.5.29.30")))
                                yield return way.With(i, end);
                    }
                }
            }

            bool IsTrusted(Way way) =>
                way.Links.Count > 0 && (way.Whole & Way.NoRoot) == 0 && anchors.Any(a => a.RawData.AsSpan().SequenceEqual(way.Links[^1].Certificate.RawData));

            List<(int, int Error)> ProblemsOf(Way way)
            {
                var problems = new List<(int, int Error)>();
                int last = way.Links.Count - 1;
                for (int i = 0; i <= last; i++)
                {
                    var (one, flags) = way.Links[i];
                    foreach (int error in ErrorsOf(flags, i, last, one, Array.Exists(trusted, one.Equals), IsTooLong(way, i), time ?? DateTime.Now))
                        problems.Add((i, error));
                    if (i > 0 && way.IsJoined && !flags.HasFlag(X509ChainStatusFlags.InvalidBasicConstraints) && (!IsAuthority(one) || IsTooLong(way, i)))
                        problems.Add((i, IsAuthority(one) ? 25 : 79)); // .NET takes the first one of the second part for one that signs nothing
                    if (purpose != null && !flags.HasFlag(X509ChainStatusFlags.NotValidForUsage) && !Suits(one, purpose, i == 0))
                        problems.Add((i, 26));
                    if (connection && !IsStrongKey(one))
                        problems.Add((i, i == 0 ? 66 : 67));
                    if (connection && i < last && one.SignatureAlgorithm.Value is "1.2.840.113549.1.1.4" or "1.2.840.113549.1.1.5" or "1.2.840.10045.4.1")
                        problems.Add((i, 68)); // MD5 and SHA-1
                }
                // Windows says nothing about each certificate if there is no root at all to trust
                if ((way.Whole & Way.NoRoot) != 0 && !problems.Exists(p => IsUntrusted(p.Error)))
                    problems.Add((Math.Max(last, 0), way.Whole.HasFlag(X509ChainStatusFlags.PartialChain) ? 20 : last > 0 ? 19 : 18));
                // whatever .NET finds wrong and this does not know by name must not count as good
                if (problems.Count == 0 && (last < 0 || way.Whole != X509ChainStatusFlags.NoError))
                    problems.Add((0, 1));
                if (depth >= 0 && last - 1 > depth)
                    problems.Insert(0, (depth + 1, 22));
                return problems;
            }
        }
    }

    static X509ChainStatusFlags All(IEnumerable<X509ChainStatus> found) => found.Aggregate(X509ChainStatusFlags.NoError, (all, s) => all | s.Status);

    /// <summary>The certificates from one to its root, what .NET says about each of them, and what it says about all together</summary>
    sealed record Way(List<(X509Certificate2 Certificate, X509ChainStatusFlags Flags)> Links, X509ChainStatusFlags Whole, bool IsJoined = false)
    {
        public const X509ChainStatusFlags NoRoot = X509ChainStatusFlags.PartialChain | X509ChainStatusFlags.UntrustedRoot;

        /// <summary>The first ones of this, and then another way instead of the rest</summary>
        public Way With(int count, Way rest)
        {
            var kept = Links.Take(count).Select(l => (l.Certificate, l.Flags & ~NoRoot)).ToList();
            // what is said about all of them and not about one of those that are left out
            var whole = Whole & ~NoRoot & ~Links.Skip(count).Aggregate(X509ChainStatusFlags.NoError, (all, l) => all | l.Flags);
            return new([.. kept, .. rest.Links], kept.Aggregate(whole | rest.Whole, (all, l) => all | l.Item2), true);
        }
    }

    /// <summary>Whether two certificates are for the same name and key</summary>
    static bool IsSameAuthority(X509Certificate2 one, X509Certificate2 other) =>
        one.SubjectName.RawData.AsSpan().SequenceEqual(other.SubjectName.RawData)
        && one.PublicKey.Oid.Value == other.PublicKey.Oid.Value
        && one.PublicKey.EncodedKeyValue.RawData.AsSpan().SequenceEqual(other.PublicKey.EncodedKeyValue.RawData)
        && (one.PublicKey.EncodedParameters?.RawData ?? []).AsSpan().SequenceEqual(other.PublicKey.EncodedParameters?.RawData ?? []);

    /// <summary>Whether the key of one certificate has signed another one. Not for RSA-PSS, whose parameters nobody reads here.</summary>
    static bool IsSignedBy(X509Certificate2 certificate, X509Certificate2 by)
    {
        try
        {
            var whole = new AsnReader(certificate.RawData, AsnEncodingRules.DER).ReadSequence();
            var body = whole.ReadEncodedValue();
            string algorithm = whole.ReadSequence().ReadObjectIdentifier();
            var signature = whole.ReadBitString(out int unused);
            (bool isRsa, HashAlgorithmName hash) = algorithm switch
            {
                "1.2.840.113549.1.1.5" => (true, HashAlgorithmName.SHA1),
                "1.2.840.113549.1.1.11" => (true, HashAlgorithmName.SHA256),
                "1.2.840.113549.1.1.12" => (true, HashAlgorithmName.SHA384),
                "1.2.840.113549.1.1.13" => (true, HashAlgorithmName.SHA512),
                "1.2.840.10045.4.1" => (false, HashAlgorithmName.SHA1),
                "1.2.840.10045.4.3.2" => (false, HashAlgorithmName.SHA256),
                "1.2.840.10045.4.3.3" => (false, HashAlgorithmName.SHA384),
                "1.2.840.10045.4.3.4" => (false, HashAlgorithmName.SHA512),
                _ => default((bool, HashAlgorithmName)),
            };
            if (hash.Name == null || unused != 0)
                return false;
            using var rsa = isRsa ? by.GetRSAPublicKey() : null;
            using var curve = isRsa ? null : by.GetECDsaPublicKey();
            return rsa?.VerifyData(body.Span, signature, hash, RSASignaturePadding.Pkcs1) ?? curve?.VerifyData(body.Span, signature, hash, DSASignatureFormat.Rfc3279DerSequence) ?? false;
        }
        catch (Exception e) when (e is AsnContentException or CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Whether a certificate may sign others</summary>
    static bool IsAuthority(X509Certificate2 certificate) =>
        certificate.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault() is { CertificateAuthority: true }
        && certificate.Extensions.OfType<X509KeyUsageExtension>().All(u => u.KeyUsages.HasFlag(X509KeyUsageFlags.KeyCertSign));

    /// <summary>Whether an error of OpenSSL says that there is no way to a root that is trusted</summary>
    static bool IsUntrusted(int error) => error is 2 or 18 or 19 or 20;

    /// <summary>What .NET does not look at: anyExtendedKeyUsage is not enough for OpenSSL, and the key itself must be for something that fits.</summary>
    static bool Suits(X509Certificate2 certificate, Purpose purpose, bool leaf)
    {
        foreach (var extension in certificate.Extensions)
            if (extension is X509EnhancedKeyUsageExtension uses && !uses.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == purpose.Use)
                || leaf && purpose.Key != 0 && extension is X509KeyUsageExtension key && (key.KeyUsages & purpose.Key) == 0)
                return false;
        return true;
    }

    /// <summary>Whether a key is as strong as OpenSSL's security level 2 asks: 112 bits</summary>
    static bool IsStrongKey(X509Certificate2 certificate)
    {
        using var rsa = certificate.GetRSAPublicKey();
        using var curve = rsa == null ? certificate.GetECDsaPublicKey() : null;
        return rsa != null ? rsa.KeySize >= 2048 : curve == null || curve.KeySize >= 224;
    }

    /// <summary>Whether there are more authorities below one than it allows</summary>
    static bool IsTooLong(Way way, int at) =>
        way.Links[at].Certificate.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault() is { HasPathLengthConstraint: true } limit
        && way.Links.Take(at).Skip(1).Count(l => !l.Certificate.SubjectName.RawData.AsSpan().SequenceEqual(l.Certificate.IssuerName.RawData)) > limit.PathLengthConstraint;

    static IEnumerable<int> ErrorsOf(X509ChainStatusFlags flags, int i, int last, X509Certificate2 certificate, bool trusted, bool tooLong, DateTime time)
    {
        if (flags.HasFlag(X509ChainStatusFlags.PartialChain))
            yield return i > 0 && trusted ? 2 : 20;
        if (flags.HasFlag(X509ChainStatusFlags.UntrustedRoot))
            yield return last == 0 ? 18 : 19;
        if ((flags & (X509ChainStatusFlags.InvalidBasicConstraints | X509ChainStatusFlags.CtlNotSignatureValid)) != 0)
            yield return tooLong ? 25 : 79;
        if (flags.HasFlag(X509ChainStatusFlags.HasNotSupportedCriticalExtension))
            yield return 34;
        if ((flags & (X509ChainStatusFlags.HasNotPermittedNameConstraint | X509ChainStatusFlags.HasNotDefinedNameConstraint)) != 0)
            yield return 47;
        if (flags.HasFlag(X509ChainStatusFlags.HasExcludedNameConstraint))
            yield return 48;
        if (flags.HasFlag(X509ChainStatusFlags.NotValidForUsage))
            yield return 26;
        if (flags.HasFlag(X509ChainStatusFlags.NotSignatureValid))
            yield return 7;
        if (flags.HasFlag(X509ChainStatusFlags.NotTimeValid))
            yield return certificate.NotBefore > time.ToLocalTime() ? 9 : 10;
        const X509ChainStatusFlags known = X509ChainStatusFlags.PartialChain | X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.InvalidBasicConstraints
            | X509ChainStatusFlags.CtlNotSignatureValid | X509ChainStatusFlags.NotValidForUsage | X509ChainStatusFlags.NotSignatureValid | X509ChainStatusFlags.NotTimeValid
            | X509ChainStatusFlags.HasNotSupportedCriticalExtension | X509ChainStatusFlags.HasNotPermittedNameConstraint
            | X509ChainStatusFlags.HasNotDefinedNameConstraint | X509ChainStatusFlags.HasExcludedNameConstraint;
        if ((flags & ~known) != 0)
            yield return 1;
    }
}

/// <summary>What a certificate is to be used for: an entry of its extended key usage, and what its key must be for, one of these (0: anything)</summary>
sealed record Purpose(string Use, X509KeyUsageFlags Key)
{
    public static readonly Purpose Client = new("1.3.6.1.5.5.7.3.2", X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyAgreement),
        Server = new("1.3.6.1.5.5.7.3.1", X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.KeyAgreement);

    /// <summary>For a number X509_PURPOSE_...</summary>
    public static Purpose Of(Value v) =>
        v.IsNil ? null
            : ToLong(v) switch
            {
                1 => Client,
                2 => Server,
                3 => new(Server.Use, X509KeyUsageFlags.KeyEncipherment),
                4 => new("1.3.6.1.5.5.7.3.4", X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation),
                5 => new("1.3.6.1.5.5.7.3.4", X509KeyUsageFlags.KeyEncipherment),
                7 => null,
                8 => new("1.3.6.1.5.5.7.3.9", 0),
                9 => new("1.3.6.1.5.5.7.3.8", X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation),
                10 => new("1.3.6.1.5.5.7.3.3", X509KeyUsageFlags.DigitalSignature),
                _ => throw NotHere("purpose="),
            };
}

/// <summary>What OpenSSL's library does, by .NET. The classes are in lib/boule/openssl. Certificates and keys come as DER.</summary>
static partial class OpenSsl
{
    internal static byte[] Bytes(Value v) => ((RString)v.O).Sp.ToArray();

    internal static RString Binary(byte[] bytes) => new(bytes) { Enc = REnc.Binary };

    internal static HashAlgorithmName Hash(Value name) => new(name.O.ToString());

    internal static X509Certificate2 Certificate(Value der) => Certificate(Bytes(der));

    internal static X509Certificate2 Certificate(byte[] der) => X509CertificateLoader.LoadCertificate(der);

    /// <summary>Those of the certificates that .NET can read. One that nobody can read helps nobody.</summary>
    internal static X509Certificate2[] Readable(IEnumerable<byte[]> ders)
    {
        var all = new List<X509Certificate2>();
        foreach (var der in ders)
            try
            {
                all.Add(Certificate(der));
            }
            catch (CryptographicException) { }
        return [.. all];
    }

    /// <summary>The module OpenSSL, also while an autoload of it is under way.</summary>
    static Value Library => Constant(CObject, "OpenSSL");

    static Value Constant(Value c, string name) => Send(c, "const_get", RSymbol.Get(name));

    internal static RClass ErrorClass(string module, string name) =>
        (RClass)Constant(module == null ? Library : Constant(Library, module), name).O;

    /// <summary>Runs something with .NET's cryptography, whose exceptions become those of a class of OpenSSL.</summary>
    internal static T Try<T>(string module, string name, Func<T> body, string operation = null)
    {
        try
        {
            return body();
        }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException or ArgumentException)
        {
            // What OpenSSL says is error:NUMBER:LIBRARY:FUNCTION:REASON
            string problem = e.Message.StartsWith("error:", StringComparison.Ordinal) ? e.Message[(e.Message.LastIndexOf(':') + 1)..] : e.Message;
            throw Err(ErrorClass(module, name), operation == null ? problem : $"{operation}: {problem}");
        }
    }

    internal static T With<T>(Value kind, Value der, bool secret, Func<RSA, T> rsa, Func<ECDsa, T> curve)
    {
        AsymmetricAlgorithm key = kind.O == RSymbol.Get("RSA") ? RSA.Create() : ECDsa.Create();
        using (key)
        {
            if (secret)
                key.ImportPkcs8PrivateKey(Bytes(der), out _);
            else
                key.ImportSubjectPublicKeyInfo(Bytes(der), out _);
            return key is RSA r ? rsa(r) : curve((ECDsa)key);
        }
    }

    internal static X509Certificate2 WithKey(X509Certificate2 certificate, Value kind, Value der) =>
        Try("SSL", "SSLError", () =>
        {
            X509Certificate2 Join() => With(kind, der, true, certificate.CopyWithPrivateKey, certificate.CopyWithPrivateKey);
            return OperatingSystem.IsWindows() ? KeptByWindows.Get([.. certificate.RawData, .. Bytes(der)], Join) : Join();
        });

    /// <summary>
    /// Certificates whose private keys Windows keeps in a file, encrypted for the user. Its TLS takes no key that is only in memory. .NET deletes the
    /// file when nobody uses the certificate any more, but not at the end of the program, so that is done here.
    /// </summary>
    static class KeptByWindows
    {
        const int Most = 64;
        static readonly Dictionary<string, X509Certificate2> all = [];
        static readonly List<WeakReference<X509Certificate2>> before = []; // were in there; connections may still use them

        static KeptByWindows() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            lock (all)
            {
                foreach (var certificate in all.Values)
                    certificate.Dispose();
                foreach (var one in before)
                    if (one.TryGetTarget(out var certificate))
                        certificate.Dispose();
                if (before.Count > 0) // the finalizers of the others may not be done
                    Task.Run(GC.WaitForPendingFinalizers).Wait(TimeSpan.FromSeconds(5));
            }
        };

        public static X509Certificate2 Get(byte[] content, Func<X509Certificate2> make)
        {
            string name = Convert.ToHexString(SHA256.HashData(content));
            lock (all)
            {
                if (all.TryGetValue(name, out var known))
                    return known;
                using var inMemory = make();
                var kept = X509CertificateLoader.LoadPkcs12(inMemory.Export(X509ContentType.Pkcs12), null);
                if (all.Count == Most)
                {
                    before.RemoveAll(one => !one.TryGetTarget(out _));
                    before.AddRange(all.Values.Select(one => new WeakReference<X509Certificate2>(one)));
                    all.Clear();
                }
                return all[name] = kept;
            }
        }
    }

    internal static Value Verified((List<byte[]> Chain, List<(int Depth, int Error)> Problems) result) =>
        new RArray([
            new RArray(result.Chain.Select(c => (Value)Binary(c)).ToArray()),
            new RArray(result.Problems.Select(p => (Value)new RArray([(long)p.Depth, (long)p.Error])).ToArray()),
        ]);

    internal static DateTime? TimeOf(Value v) => v.IsNil ? null : DateTimeOffset.FromUnixTimeSeconds(ToLong(v)).UtcDateTime;

    public static void Define()
    {
        var module = (RClass)Constant(Library, "Native").O;
        var c = Sing(module);
        void Does(string name, int count, Func<Value[], Value> body) => DA(c, name, count, count, (s, b, a) => body(a));

        Does("same?", 2, a => CryptographicOperations.FixedTimeEquals(((RString)a[0].O).Sp, ((RString)a[1].O).Sp));
        Does("pbkdf2", 5, a => Try("KDF", "KDFError", () =>
            Binary(Keys.Pbkdf2(Bytes(a[0]), Bytes(a[1]), checked((int)ToLong(a[2])), checked((int)ToLong(a[3])), a[4].O.ToString()))));
        Does("scrypt", 6, a => Try("KDF", "KDFError", () =>
            Binary(Scrypt.Derive(Bytes(a[0]), Bytes(a[1]), ToLong(a[2]), ToLong(a[3]), ToLong(a[4]), checked((int)ToLong(a[5]))))));
        Does("hkdf", 5, a => Try("KDF", "KDFError", () => 
            Binary(Keys.Hkdf(Bytes(a[0]), Bytes(a[1]), Bytes(a[2]), checked((int)ToLong(a[3])), a[4].O.ToString()))));

        Keys.Define(Does);
        DefineCiphers(Does);
        Does("public_half", 1, a => Try("PKey", "PKeyError", () =>
        {
            var kind = Send(module, "key_kind", a[0]);
            return kind.IsNil ? Nil : (Value)Binary(With(kind, a[0], true, rsa => rsa.ExportSubjectPublicKeyInfo(), curve => curve.ExportSubjectPublicKeyInfo()));
        }));
        // nil if the password is wrong
        Does("decrypt_key", 2, a =>
        {
            try
            {
                foreach (Func<AsymmetricAlgorithm> make in new Func<AsymmetricAlgorithm>[] { RSA.Create, ECDsa.Create })
                {
                    using var key = make();
                    try
                    {
                        key.ImportEncryptedPkcs8PrivateKey(Bytes(a[1]), Bytes(a[0]), out _);
                        return Binary(key.ExportPkcs8PrivateKey());
                    }
                    catch (CryptographicException) when (key is RSA) { } // of the other kind, or the password is wrong
                }
                return Nil;
            }
            catch (CryptographicException)
            {
                return Nil;
            }
        });
        Does("generate_key", 2, a => Try("PKey", "PKeyError", () =>
        {
            using AsymmetricAlgorithm key = a[0].O == RSymbol.Get("RSA")
                ? RSA.Create(int.Parse(a[1].O.ToString()))
                : ECDsa.Create(ECCurve.CreateFromValue(a[1].O.ToString()));
            return Binary(key.ExportPkcs8PrivateKey());
        }));

        Does("certificate?", 1, a =>
        {
            try
            {
                using var certificate = Certificate(a[0]);
                return true;
            }
            catch (CryptographicException)
            {
                return false;
            }
        });
        // where the system has the certificates it trusts
        Does("default_places", 0, a =>
        {
            if (OperatingSystem.IsWindows())
            {
                // next to the program, as in CRuby
                string own = Path.Combine(AppContext.BaseDirectory, "ssl").Replace('\\', '/');
                return new RArray([new RString(own), new RString($"{own}/certs"), new RString($"{own}/cert.pem")]);
            }
            string area = new[] { "/etc/ssl", "/etc/pki/tls", "/usr/lib/ssl", "/etc/openssl" }.FirstOrDefault(p => Directory.Exists($"{p}/certs")) ?? "/etc/ssl";
            string file = new[]
            {
                "/etc/ssl/certs/ca-certificates.crt", "/etc/pki/tls/certs/ca-bundle.crt", "/etc/ssl/ca-bundle.pem", "/etc/ssl/cert.pem", "/etc/pki/tls/cert.pem",
            }.FirstOrDefault(File.Exists) ?? $"{area}/cert.pem";
            return new RArray([new RString(area), new RString($"{area}/certs"), new RString(file)]);
        });
        Does("new_store", 0, a => new TrustStore(CObject));
        Does("store_add", 2, a =>
        {
            Store(a[0]).Add(Certificate(a[1]));
            return Nil;
        });
        // how many certificates there were
        Does("store_add_pem", 2, a =>
        {
            var found = TrustStore.Parse(((RString)a[1].O).ToString());
            found.ForEach(Store(a[0]).Add);
            return (long)found.Count;
        });
        Does("store_add_directory", 2, a =>
        {
            Store(a[0]).AddDirectory(a[1].O.ToString());
            return Nil;
        });
        // a file, a directory, and whether a program chose the file: then it wants no others
        Does("store_add_default", 4, a =>
        {
            Store(a[0]).Later(a[1].O.ToString());
            Store(a[0]).AddDirectory(a[2].O.ToString());
            if (OperatingSystem.IsWindows() && !Truthy(a[3]))
                Store(a[0]).TrustWindows();
            return Nil;
        });
        Does("verify_chain", 5, a =>
        {
            using var certificate = Certificate(a[1]);
            return Verified(Store(a[0]).Verify(certificate, ((RArray)a[2].O).ToArray().Select(Certificate), TimeOf(a[3]), Purpose.Of(a[4]), -1, false));
        });
        Tls.Define(Does);
    }

    internal static TrustStore Store(Value v) => (TrustStore)v.O;
}
