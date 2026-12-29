using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>
/// One end of a TLS connection, between memory and memory: Ruby moves the encrypted bytes, so waiting, timeouts and closing work as for every
/// other IO. An operation that needs more bytes from the other end stops until Feed brings them.
/// </summary>
sealed class Tls : RObject
{
    /// <summary>What is below SslStream: bytes from the other end wait here, and those for it are collected.</summary>
    sealed class Pipe : Stream
    {
        readonly Queue<byte[]> input = new();
        int used; // of the first in input
        bool ended;
        MemoryStream output = new();
        TaskCompletionSource<int> waiting;
        Memory<byte> wanted;

        /// <summary>Whether a read waits for bytes. Pulsed when that changes.</summary>
        public bool Waits { get; private set; }

        /// <summary>Whether a read was told that there is nothing more</summary>
        public bool ToldEnd { get; private set; }

        /// <summary>For macOS, where .NET does not say what the other end sent. Otherwise null</summary>
        public TlsCertificates Certificates { get; } = OperatingSystem.IsMacOS() ? new() : null;

        public void Feed(byte[] bytes)
        {
            if (bytes != null)
                Certificates?.Feed(bytes);
            TaskCompletionSource<int> reader;
            int n;
            lock (this)
            {
                if (bytes == null)
                    ended = true;
                else if (bytes.Length > 0)
                    input.Enqueue(bytes);
                if (waiting == null || input.Count == 0 && !ended)
                    return;
                reader = waiting;
                waiting = null;
                Waits = false;
                n = Take(wanted.Span);
                wanted = default;
            }
            reader.SetResult(n); // goes on with the operation, mostly in this thread
        }

        int Take(Span<byte> to)
        {
            if (input.Count == 0)
            {
                ToldEnd = true;
                return 0;
            }
            var first = input.Peek().AsSpan(used);
            int n = Math.Min(first.Length, to.Length);
            first[..n].CopyTo(to);
            used += n;
            if (n == first.Length)
            {
                input.Dequeue();
                used = 0;
            }
            return n;
        }

        public byte[] TakeOutput()
        {
            lock (this)
            {
                if (output.Length == 0)
                    return null;
                var bytes = output.ToArray();
                output = new();
                return bytes;
            }
        }

        public override ValueTask<int> ReadAsync(Memory<byte> to, CancellationToken cancel = default)
        {
            lock (this)
            {
                if (to.Length == 0 && input.Count > 0)
                    return new(0);
                if (input.Count > 0 || ended)
                    return new(Take(to.Span));
                waiting = new();
                wanted = to;
                Waits = true;
                System.Threading.Monitor.PulseAll(this);
                return new(waiting.Task);
            }
        }

        public override void Write(ReadOnlySpan<byte> bytes)
        {
            lock (this)
                output.Write(bytes);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancel = default)
        {
            Write(bytes.Span);
            return default;
        }

        public override Task<int> ReadAsync(byte[] to, int at, int count, CancellationToken cancel) => ReadAsync(to.AsMemory(at, count), cancel).AsTask();

        public override Task WriteAsync(byte[] bytes, int at, int count, CancellationToken cancel)
        {
            Write(bytes.AsSpan(at, count));
            return Task.CompletedTask;
        }

        public override int Read(byte[] to, int at, int count) => throw new NotSupportedException();

        public override void Write(byte[] bytes, int at, int count) => Write(bytes.AsSpan(at, count));

        public override void Flush() { }

        public override Task FlushAsync(CancellationToken cancel) => Task.CompletedTask;

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override long Seek(long at, SeekOrigin from) => throw new NotSupportedException();

        public override void SetLength(long size) => throw new NotSupportedException();
    }

    readonly Pipe pipe = new();
    readonly SslStream stream;
    readonly Func<Task> start;
    Task handshake;
    Task<int> reading;
    readonly byte[] plain = new byte[16384];
    int from,
        to; // what of plain nobody has read yet
    byte[] returned; // comes before that
    (List<byte[]> Chain, List<(int, int)> Problems)? verified;
    List<byte[]> peer = [];
    bool nobody; // the other end had to show a certificate and has none

    Tls(Func<Tls, SslStream, Func<Task>> options)
        : base(CObject)
    {
        stream = new(pipe, true);
        start = options(this, stream);
    }

    /// <summary>Waits until a task is over or needs bytes from the other end. True if it is over.</summary>
    bool Settle(Task task)
    {
        if (task.IsCompleted)
            return true;
        task.ContinueWith(_ =>
        {
            lock (pipe)
                System.Threading.Monitor.PulseAll(pipe);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        lock (pipe)
            while (!task.IsCompleted && !pipe.Waits)
                System.Threading.Monitor.Wait(pipe);
        return task.IsCompleted;
    }

    static readonly Value needsInput = RSymbol.Get("input"),
        atEnd = RSymbol.Get("end"),
        cutOff = RSymbol.Get("cut");

    /// <summary>An error, as an Array with OpenSSL's words for it as far as .NET passes them on.</summary>
    static Value Problem(Exception e)
    {
        while (e.InnerException is { } inner)
            e = inner;
        string text = e.Message;
        int at = text.LastIndexOf("::", StringComparison.Ordinal); // error:0A000410:SSL routines::ssl/tls alert handshake failure
        return new RArray([new RString(at >= 0 ? text[(at + 2)..] : text.Contains("frame size") ? "wrong version number" : text)]);
    }

    Value Handshake()
    {
        try
        {
            handshake ??= start();
            if (!Settle(handshake))
                return needsInput;
            handshake.GetAwaiter().GetResult();
            return true;
        }
        catch (Exception e) when (e is not RubyError)
        {
            return nobody ? new RArray([new RString("peer did not return a certificate")]) : Problem(e);
        }
    }

    /// <summary>Takes back what Read gave, because the thread that asked for it was interrupted.</summary>
    void Unread(byte[] bytes)
    {
        lock (plain)
            returned = returned == null ? bytes : [.. bytes, .. returned];
    }

    int Pending => (returned?.Length ?? 0) + to - from;

    Value Read(int most)
    {
        lock (plain)
            return ReadAlone(most);
    }

    Value ReadAlone(int most)
    {
        if (returned is { } before)
        {
            returned = before.Length > most ? before[most..] : null;
            return OpenSsl.Binary(before.Length > most ? before[..most] : before);
        }
        if (from == to)
        {
            try
            {
                reading ??= stream.ReadAsync(plain, 0, plain.Length);
                if (!Settle(reading))
                    return needsInput;
                var done = reading;
                reading = null;
                from = 0;
                to = done.GetAwaiter().GetResult();
            }
            catch (Exception e) when (e is not RubyError)
            {
                to = 0;
                return pipe.ToldEnd ? cutOff : Problem(e);
            }
            if (to == 0)
                return pipe.ToldEnd ? cutOff : atEnd;
        }
        int n = Math.Min(most, to - from);
        var part = plain.AsSpan(from, n).ToArray();
        from += n;
        return OpenSsl.Binary(part);
    }

    Value Write(byte[] bytes)
    {
        try
        {
            stream.WriteAsync(bytes).AsTask().GetAwaiter().GetResult(); // Pipe takes everything at once
            return true;
        }
        catch (Exception e) when (e is not RubyError)
        {
            return Problem(e);
        }
    }

    /// <summary>[version, cipher, bits, ALPN protocol, the other end's certificates, the chain and problems found]</summary>
    Value Describe() =>
        new RArray([
            new RString(VersionOf(stream.SslProtocol)),
            new RString(NameOf(stream.NegotiatedCipherSuite.ToString())),
            stream.NegotiatedCipherSuite.ToString() is var suite && suite.Contains("256_GCM") || suite.Contains("256_CBC") || suite.Contains("CHACHA20") ? 256L : 128L,
            stream.NegotiatedApplicationProtocol.Protocol is { Length: > 0 } protocol ? new RString(protocol.ToArray()) : Nil,
            new RArray(peer.Select(c => (Value)OpenSsl.Binary(c)).ToArray()),
            verified is { } result ? OpenSsl.Verified(result) : Nil,
        ]);

#pragma warning disable SYSLIB0039, CS0618 // old versions, for programs that ask for them
    static string VersionOf(SslProtocols protocol) =>
        protocol switch
        {
            SslProtocols.Tls => "TLSv1",
            SslProtocols.Tls11 => "TLSv1.1",
            SslProtocols.Tls12 => "TLSv1.2",
            _ => "TLSv1.3",
        };

    static readonly SslProtocols[] versions = [SslProtocols.Tls, SslProtocols.Tls11, SslProtocols.Tls12, SslProtocols.Tls13];
#pragma warning restore

    /// <summary>OpenSSL's name of a cipher suite: ECDHE-RSA-AES128-GCM-SHA256 for TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256</summary>
    static string NameOf(string suite)
    {
        int with = suite.IndexOf("_WITH_", StringComparison.Ordinal);
        if (with < 0)
            return suite;
        string exchange = suite[4..with].Replace('_', '-'),
            cipher = suite[(with + 6)..].Replace("AES_128", "AES128").Replace("AES_256", "AES256").Replace("CHACHA20_POLY1305_SHA256", "CHACHA20-POLY1305").Replace("_CBC", "").Replace('_', '-');
        return exchange == "RSA" ? cipher : $"{exchange}-{cipher}";
    }

    static readonly Lazy<Dictionary<string, TlsCipherSuite>> suites = new(() =>
        Enum.GetValues<TlsCipherSuite>().DistinctBy(s => NameOf(s.ToString())).ToDictionary(s => NameOf(s.ToString())));

    static Func<Task> Options(Tls tls, SslStream stream, Value[] a)
    {
        bool server = Truthy(a[0]);
        string host = a[1].IsNil ? "" : a[1].O.ToString();
        var protocols = SslProtocols.None;
        for (int i = 0; i < versions.Length; i++)
            if ((ToLong(a[2]) >> i & 1) != 0)
                protocols |= versions[i];
        var alpn = a[3].IsNil ? null : ((RArray)a[3].O).ToArray().Select(p => new SslApplicationProtocol(OpenSsl.Bytes(p))).ToList();
        var store = OpenSsl.Store(a[4]);
        long mode = ToLong(a[5]);
        var time = OpenSsl.TimeOf(a[6]);
        var purpose = a[7].IsNil ? server ? Purpose.Client : Purpose.Server : Purpose.Of(a[7]);
        int depth = a[8].IsNil ? -1 : (int)ToLong(a[8]);
        SslStreamCertificateContext own = null;
        if (!a[9].IsNil)
        {
            var parts = ((RArray)a[9].O).ToArray(); // certificate, kind of key, key, others to send
            own = SslStreamCertificateContext.Create(
                OpenSsl.WithKey(OpenSsl.Certificate(parts[0]), parts[1], parts[2]),
                [.. ((RArray)parts[3].O).ToArray().Select(OpenSsl.Certificate)],
                offline: true
            );
        }
#pragma warning disable CA1416 // an exception where the system does not let programs choose
        var ciphers = a[10].IsNil ? null : new CipherSuitesPolicy(((RArray)a[10].O).ToArray().Select(n => suites.Value[n.O.ToString()]));
#pragma warning restore
        bool later = Truthy(a[11]); // the program decides, when the handshake is over

        // .NET builds a chain as well, before it asks. It must not go looking for certificates on the net.
        var policy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            RevocationMode = X509RevocationMode.NoCheck,
            DisableCertificateDownloads = true,
        };
        bool Check(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors errors)
        {
            if (certificate == null)
            {
                tls.nobody = !server || (mode & 3) == 3; // VERIFY_PEER | VERIFY_FAIL_IF_NO_PEER_CERT
                return !tls.nobody;
            }
            var leaf = certificate as X509Certificate2 ?? OpenSsl.Certificate(certificate.GetRawCertData());
            var sent = tls.pipe.Certificates?.Found is { Count: > 0 } found && found[0].AsSpan().SequenceEqual(leaf.RawData)
                ? OpenSsl.Readable(found.Skip(1))
                : chain?.ChainPolicy.ExtraStore.ToArray() ?? [];
            tls.peer = [leaf.RawData, .. sent.Select(c => c.RawData).Where(c => !c.AsSpan().SequenceEqual(leaf.RawData))];
            tls.verified = store.Verify(leaf, sent, time, purpose, depth, true);
            return (mode & 1) == 0 || later || tls.verified.Value.Problems.Count == 0;
        }

        if (server)
        {
            var options = new SslServerAuthenticationOptions
            {
                ServerCertificateContext = own,
                AllowTlsResume = false, // a resumed session lacks the client's intermediate certificates
                ClientCertificateRequired = (mode & 1) != 0,
                EnabledSslProtocols = protocols,
                ApplicationProtocols = alpn,
                CipherSuitesPolicy = ciphers,
                AllowRenegotiation = false,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                CertificateChainPolicy = policy,
                RemoteCertificateValidationCallback = Check,
            };
            return () => stream.AuthenticateAsServerAsync(options);
        }
        else
        {
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = host,
                AllowTlsResume = false, // no program asked for it, and servers can refuse it
                ClientCertificateContext = own,
                EnabledSslProtocols = protocols,
                ApplicationProtocols = alpn,
                CipherSuitesPolicy = ciphers,
                AllowRenegotiation = false,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                CertificateChainPolicy = policy,
                RemoteCertificateValidationCallback = Check,
            };
            return () => stream.AuthenticateAsClientAsync(options);
        }
    }

    public static void Define(Action<string, int, Func<Value[], Value>> does)
    {
        does("tls_new", 12, a =>
        {
            try
            {
                return new Tls((tls, stream) => Options(tls, stream, a));
            }
            catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException or ArgumentException)
            {
                throw Err(OpenSsl.ErrorClass("SSL", "SSLError"), e.Message);
            }
        });
        does("tls_handshake", 1, a => Of(a[0]).Handshake());
        does("tls_feed", 2, a =>
        {
            Of(a[0]).pipe.Feed(a[1].IsNil ? null : OpenSsl.Bytes(a[1]));
            return Nil;
        });
        does("tls_output", 1, a => Of(a[0]).pipe.TakeOutput() is { } bytes ? OpenSsl.Binary(bytes) : Nil);
        does("tls_read", 2, a => Of(a[0]).Read((int)Math.Min(ToLong(a[1]), int.MaxValue)));
        does("tls_unread", 2, a =>
        {
            Of(a[0]).Unread(OpenSsl.Bytes(a[1]));
            return Nil;
        });
        does("tls_write", 2, a => Of(a[0]).Write(OpenSsl.Bytes(a[1])));
        does("tls_pending", 1, a => (long)Of(a[0]).Pending);
        does("tls_shutdown", 1, a =>
        {
            try
            {
                Of(a[0]).stream.ShutdownAsync().GetAwaiter().GetResult();
                return true;
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or AuthenticationException)
            {
                return false;
            }
        });
        does("tls_describe", 1, a => Of(a[0]).Describe());
        does("tls_result", 1, a => Of(a[0]).verified is { } result ? OpenSsl.Verified(result) : Nil);
        does("cipher?", 1, a => suites.Value.ContainsKey(a[0].O.ToString()));
    }

    static Tls Of(Value v) => (Tls)v.O;
}
