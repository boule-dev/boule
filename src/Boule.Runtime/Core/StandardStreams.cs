using System.Buffers;
using System.Text;

namespace Boule.Runtime;

/// <summary>Standard output or standard error. A write that fails is an Errno exception.</summary>
/// <param name="size">How many bytes wait in a buffer until there are more, or until somebody calls Flush.</param>
public sealed class StandardStream(Stream inner, string name, int size) : Stream
{
    readonly Lock gate = new();
    readonly byte[] buffer = new byte[size];
    volatile int count; // in the buffer

    public string Name => name;

    /// <summary>
    /// Standard output or standard error of the process. Not that of .NET, which writes to a descriptor of its own and hides errors.
    /// </summary>
    public static Stream Open(int number) =>
        new UnixStream(new(number, false), FileAccess.Write) { Steady = true };

    /// <summary>Whether this is a terminal, where everything appears at once.</summary>
    public bool Terminal { get; set; }

    /// <summary>Whether a program that does not rescue Errno::EPIPE ends as if by SIGPIPE, as CRuby's STDOUT does until it is reopened.</summary>
    public bool SignalsUnread { get; set; }

    /// <summary>Whether the program wants everything to appear at once.</summary>
    public volatile bool Sync;

    /// <summary>Whether this writes \n as \r\n.</summary>
    public volatile bool Returns = OperatingSystem.IsWindows();

    public override void Write(ReadOnlySpan<byte> text)
    {
        if (Returns && text.Contains((byte)'\n'))
            text = RT.WithReturns(text, REnc.Utf8);
        lock (gate)
            try
            {
                if (text.Length > buffer.Length - count)
                    Empty();
                if (text.Length > buffer.Length)
                {
                    inner.Write(text);
                    return;
                }
                text.CopyTo(buffer.AsSpan(count));
                count += text.Length;
                if (Sync || Terminal)
                    Empty();
            }
            catch (IOException e)
            {
                throw Failed(e);
            }
    }

    /// <summary>What could not be written stays in the buffer for the next attempt, as in CRuby.</summary>
    void Empty()
    {
        if (count == 0)
            return;
        try
        {
            inner.Write(buffer, 0, count);
            count = 0;
        }
        catch (IOException)
        {
            int done = Math.Min(inner is UnixStream unix ? unix.Written : 0, count);
            buffer.AsSpan(done, count - done).CopyTo(buffer);
            count -= done;
            throw;
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void WriteByte(byte value) => Write([value]);

    public override void Flush()
    {
        try
        {
            lock (gate)
                Empty();
        }
        catch (IOException e)
        {
            throw Failed(e);
        }
    }

    /// <summary>For when the program did not ask for it: a failure shows at its next write, or never, as in CRuby.</summary>
    public void TryFlush()
    {
        if (count == 0)
            return; // calls between .NET and Ruby ask very often
        try
        {
            lock (gate)
                Empty();
        }
        catch (IOException) { }
    }

    /// <summary>For warnings and error reports, which have nowhere else to go.</summary>
    public void TryWrite(ReadOnlySpan<byte> text)
    {
        try
        {
            Write(text);
        }
        catch (RubyError) { }
    }

    Exception Failed(IOException e)
    {
        var error = RT.SystemError(e, $"@ rb_sys_fail_on_write - {name}");
        return SignalsUnread ? RT.EndsBySignal(error) : error;
    }

    // ---- for when this is a file. The caller handles an IOException, and nobody else reads meanwhile

    /// <summary>After reopen: what the program may do with the descriptor now.</summary>
    internal void Allow(FileAccess access)
    {
        if (inner is UnixStream unix)
            inner = new UnixStream(unix.Handle, access) { Steady = true };
    }

    /// <summary>The descriptor, after all that has been written before.</summary>
    Stream Settled
    {
        get
        {
            lock (gate)
                Empty();
            return inner;
        }
    }

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => true;
    public override long Length => Settled.Length;
    public override long Position
    {
        get => Settled.Position;
        set => Settled.Position = value;
    }

    public override int Read(Span<byte> to) => Settled.Read(to);

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override long Seek(long offset, SeekOrigin origin) => Settled.Seek(offset, origin);

    public override void SetLength(long value) => Settled.SetLength(value);
}

/// <summary>An IO or a File.</summary>
public sealed class IoObj(RClass c, Stream stream) : RObject(c)
{
    /// <summary>A StandardStream, an IoFile, or null before initialize.</summary>
    public Stream Stream = stream;
}

/// <summary>$stdout, $stderr and $stdin, and the methods that write to them.</summary>
public static partial class RT
{
    public static readonly StandardStream ErrorOut = new(StandardStream.Open(2), "<STDERR>", 0) { Sync = true };

    static Code ioWrite, ioPuts;

    /// <summary>Where puts and the like write: to a stream, or else by calling the write method of an object.</summary>
    /// <param name="OwnPuts">Whether the object has a puts method other than that of IO.</param>
    sealed record Output(Value Object, Stream Stream, bool OwnPuts, int Epoch);

    static IoObj firstStderr; // what $stderr is until the program assigns it

    static readonly SharedValue errorStream = new();

    /// <summary>$stderr</summary>
    static Value stderr
    {
        get => errorStream.Value;
        set => errorStream.Value = value;
    }

    static Output stdout; // for the value of $stdout

    static Output Stdout()
    {
        var known = stdout;
        if (known.Epoch == MethodEpoch)
            return known;
        var now = OutputOf(known.Object);
        Interlocked.CompareExchange(ref stdout, now, known); // unless another thread just assigned $stdout
        return now;
    }

    static Output OutputOf(Value io)
    {
        int epoch = MethodEpoch;
        var c = ClassOf(io);
        var stream = io.O is IoObj known && c.Find("write") == ioWrite ? known.Stream : null;
        return new(io, stream, c.Find("puts") != ioPuts, epoch);
    }

    static void CheckOutput(string name, Value io)
    {
        if (!Truthy(Send(io, "respond_to?", RSymbol.Get("write"))))
            throw Err(CTypeError, $"{name} must have write method, {ClassOf(io).Real().Label} given");
    }

    static void InitStandardStreams()
    {
        var io = (RClass)CObject.K["IO"].O;
        var firstStdout = new IoObj(io, Out);
        CObject.K["STDOUT"] = firstStdout;
        CObject.K["STDERR"] = stderr = firstStderr = new IoObj(io, ErrorOut);
        CObject.K["STDIN"] = new IoObj(io, OpenStandardInput());
        Define(["$stdout", "$>"], () => stdout.Object, (name, io) =>
        {
            CheckOutput(name, io);
            stdout = OutputOf(io);
        });
        Define(["$stderr"], () => stderr, (name, io) =>
        {
            CheckOutput(name, io);
            stderr = io;
        });
        Define(["$stdin"], CObject.K["STDIN"]);

        DN(io, "flush", (s, b, a) =>
        {
            IoOf(s).Stream.Flush();
            return s;
        });
        D1(io, "sync=", (s, a) =>
        {
            var file = OpenFileOf(s);
            if (Truthy(a))
                file.FlushOutput();
            if (file.Inner is StandardStream standard)
                standard.Sync = Truthy(a);
            else
                file.Sync = Truthy(a);
            return a;
        });
        D0(io, "sync", s => OpenFileOf(s) is var file && file.Inner is StandardStream standard ? standard.Sync : file.Sync);
        D1(io, "<<", (s, a) =>
        {
            Write(OutputOf(s), a, false);
            return s;
        });
        D1(io, "putc", (s, a) =>
        {
            Write(OutputOf(s), CharOf(a), false);
            return a;
        });
        DN(io, "write", (s, b, a) =>
        {
            var to = IoOf(s).Stream;
            if (to is IoFile file)
            {
                if (a.Length > 0)
                    return file.WriteText(Array.ConvertAll(a, StrOf));
                file.CheckWritable();
                return 0L;
            }
            if (a.Length > 1 && to is StandardStream { Sync: true }) // all are converted first, then written in one piece
                a = [new RString(a.SelectMany(x => Bytes(x).ToArray()).ToArray())];
            long n = 0;
            foreach (var x in a)
            {
                var text = Bytes(x);
                Write(to, text, false);
                n += text.Length;
            }
            return n;
        });
        DN(io, "print", (s, b, a) =>
        {
            Print(OutputOf(s), a);
            return Nil;
        });
        ReadMatchOfCaller(io, "print");
        DN(io, "puts", (s, b, a) =>
        {
            PutsAll(s.O == stdout.Object.O ? Stdout() : OutputOf(s), a);
            return Nil;
        });
        DN(io, "printf", (s, b, a) =>
        {
            if (a.Length == 0)
                throw Err(CArgumentError, "too few arguments");
            var text = Format.Run(ToStr(a[0]), a[1..]);
            Write(OutputOf(s), text, false);
            return Nil;
        });
        DefineIo();
        ioWrite = io.M["write"];
        ioPuts = io.M["puts"];
        stdout = OutputOf(firstStdout);

        DN(CKernel, "puts", (s, b, a) =>
        {
            var to = Stdout();
            if (to.OwnPuts && to.Object.O != s.O)
                Send(to.Object, "puts", a);
            else
                PutsAll(to, a);
            return Nil;
        });
        D1(CKernel, "putc", (s, a) => Send(stdout.Object, "putc", a));
        DN(CKernel, "print", (s, b, a) =>
        {
            Print(Stdout(), a);
            return Nil;
        });
        ReadMatchOfCaller(CKernel, "print");
        DN(CKernel, "p", (s, b, a) =>
        {
            var to = Stdout();
            foreach (var x in a)
                Write(to, Inspect(x), true);
            if (a.Length > 0)
                (to.Stream as IoFile)?.FlushOutput();
            return a.Length == 0 ? Nil
                : a.Length == 1 ? a[0]
                : new RArray(a);
        });
        DN(CKernel, "printf", (s, b, a) =>
        {
            if (a.Length == 0)
                return Nil;
            if (a[0].O is RString)
                Write(Stdout(), Format.Run(ToStr(a[0]), a[1..]), false);
            else
                Send(a[0], "write", Format.Run(ToStr(a[1]), a[2..]));
            return Nil;
        });
    }

    /// <summary>Gives a warning to Warning.warn, which a program can replace.</summary>
    static void SendWarning(string text) => Send(CObject.K["Warning"], "warn", text);

    /// <summary>What $-W returns.</summary>
    public static int WarningLevel => Verbose.IsNil ? 0 : Truthy(Verbose) ? 2 : 1;

    /// <summary>A warning about code that is being compiled.</summary>
    /// <param name="place">"file:line"</param>
    /// <param name="onlyVerbose">It is only for $VERBOSE = true.</param>
    /// <returns>Whether it was printed.</returns>
    public static bool WarnOfSource(string place, string text, bool onlyVerbose)
    {
        if (Verbose.IsNil || onlyVerbose && !Truthy(Verbose))
            return false;
        SendWarning($"{place}: warning: {text}\n");
        return true;
    }

    /// <summary>What Kernel#warn does in the end.</summary>
    /// <param name="self">The Warning module writes the text itself, so that a Warning.warn that calls super does not come back.</param>
    /// <param name="place">What goes in front, or nil</param>
    static void WarnWith(Value self, Value place, RArray messages, Value category)
    {
        var text = new MemoryStream();
        if (!place.IsNil)
            text.Write(Bytes(place));
        PutsAll(new(Nil, text, false, 0), messages.ToArray());
        var message = new RString(text.ToArray());
        var warning = CObject.K["Warning"];
        if (self.O == warning.O)
            WriteWarning(message);
        else if (ClassOf(warning).Find("warn") is { Arity: 1, MaxArgs: -1 })
            Send(warning, "warn", message);
        else
        {
            var keywords = new RHash { IsKw = true };
            keywords.Set(RSymbol.Get("category"), category);
            Send(warning, "warn", message, keywords);
        }
    }

    /// <summary>A failure to write a warning is ignored, unless $stderr was replaced.</summary>
    static void WriteWarning(Value text)
    {
        if (stderr.O != firstStderr)
            Send(stderr, "write", text);
        else
        {
            Out.TryFlush();
            ErrorOut.TryWrite(Bytes(text));
        }
    }

    /// <summary>What putc writes: the first character of a String, or a byte.</summary>
    internal static RString CharOf(Value v) =>
        v.O is RString ? ToStr(v) is { L: > 0 } s ? s.Sub(0, s.CharLen(0)) : new RString([]) : new RString([(byte)(ToLong(v) & 255)]);

    /// <summary>Reports the error that ends the program to $stderr. Nobody can handle an error of its write method.</summary>
    static void ReportError(string text)
    {
        // not there yet if starting up failed
        var to = stderr;
        if (to.O == null || to.O == firstStderr)
            Report(text);
        else
            try
            {
                Send(to, "write", text);
            }
            catch (Exception) { }
    }

    /// <summary>Reports an error on standard error, after everything that was printed before.</summary>
    public static void Report(string text)
    {
        Out.TryFlush();
        ErrorOut.TryWrite(Encoding.UTF8.GetBytes(text));
    }

    static ReadOnlySpan<byte> Bytes(Value v) => v.O is RString s ? s.Sp : ownToS ? StrOf(v).Sp : Encoding.UTF8.GetBytes(ToS(v));

    /// <summary>For print: $_ if there are no arguments, $, between them and $\ at the end.</summary>
    static void Print(Output to, Value[] values)
    {
        if (values.Length == 0)
            values = [LastLine];
        var between = GvGet("$,");
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0 && !between.IsNil)
                Write(to, between, false);
            Write(to, values[i], false);
        }
        if (GvGet("$\\") is { IsNil: false } end)
            Write(to, end, false);
    }

    internal static void PutsTo(Value io, Value[] values) => PutsAll(OutputOf(io), values);

    internal static void PrintTo(Value io, Value[] values) => Print(OutputOf(io), values);

    static void PutsAll(Output to, Value[] values)
    {
        if (values.Length == 0)
            Write(to, "\n", false);
        foreach (var x in values)
            Puts(to, x);
    }

    static void Puts(Output to, Value v)
    {
        var plain = Plain(v);
        if (plain.O is RObject and not RClass and not NetObject)
            plain = TryConvert<RArray>(plain, "to_ary", "Array") ?? plain;
        if (plain.O is RArray a)
        {
            bool done = Guarded(a, a, 101, false, () =>
            {
                for (int i = 0; a.TryGet(i, out var x); i++)
                    Puts(to, x);
                return true;
            });
            if (!done)
                Write(to, "[...]", true);
            return;
        }
        var s = v.O is RString || ownToS ? StrOf(v) : NameText.Text(ToS(v));
        if (s.L == 0)
            Write(to, "\n", false);
        else
            Write(to, s, s.B[s.L - 1] != '\n');
    }

    static void Write(Output to, Value text, bool newline)
    {
        if (to.Stream is IoFile file)
            file.WriteText([StrOf(text)], newline);
        else if (to.Stream != null)
            Write(to.Stream, Bytes(text), newline);
        else if (newline && to.Object.O is NetObject) // several arguments mean a format to a TextWriter
            Send(to.Object, "write", ToS(text) + "\n");
        else if (newline && ClassOf(to.Object) is var c && c.Find("write") is { Arity: 1 })
        {
            // CRuby also wants Warning[:deprecated]
            if (Truthy(Verbose) && Truthy(Send(CObject.K["Warning"], "[]", RSymbol.Get("deprecated"))))
                Warn(
                    $"{(c.IsSing ? Inspect(to.Object) + "." : Inspect(c) + "#")}write is outdated interface which accepts just one argument"
                );
            Send(to.Object, "write", text);
            Send(to.Object, "write", "\n");
        }
        else if (newline)
            Send(to.Object, "write", text, "\n");
        else
            Send(to.Object, "write", text);
    }

    static void Write(Stream to, ReadOnlySpan<byte> text, bool newline)
    {
        if (to == ErrorOut)
            Out.TryFlush(); // what was printed before an error message appears before it
        if (!newline)
        {
            to.Write(text);
            return;
        }
        // the line in one piece, so that threads and processes do not mix theirs
        int length = text.Length + 1;
        byte[] rented = length <= 512 ? null : ArrayPool<byte>.Shared.Rent(length);
        Span<byte> line = rented ?? stackalloc byte[512];
        text.CopyTo(line);
        line[text.Length] = (byte)'\n';
        try
        {
            to.Write(line[..length]);
        }
        finally
        {
            if (rented != null)
                ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
