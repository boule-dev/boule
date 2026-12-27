using System.Text;

namespace Boule.Runtime;

/// <summary>Standard output or standard error. A write that fails is an Errno exception.</summary>
public sealed class StandardStream(Stream inner, string name) : Stream
{
    volatile bool pending; // since the last flush

    public override void Write(ReadOnlySpan<byte> text)
    {
        try
        {
            inner.Write(text);
        }
        catch (IOException e)
        {
            throw Failed(e);
        }
        finally
        {
            pending = true;
        }
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void WriteByte(byte value) => Write([value]);

    /// <summary>What could not be written stays in the buffer for the next attempt, as in CRuby.</summary>
    public override void Flush()
    {
        try
        {
            inner.Flush();
        }
        catch (IOException e)
        {
            throw Failed(e);
        }
    }

    /// <summary>For when the program did not ask for it: a failure shows at its next write, or never, as in CRuby.</summary>
    public void TryFlush()
    {
        if (!pending)
            return; // calls between .NET and Ruby ask very often
        pending = false; // first, since another thread may write now
        try
        {
            inner.Flush();
        }
        catch (IOException)
        {
            pending = true;
        }
    }

    /// <summary>For warnings and error reports, which have nowhere else to go.</summary>
    public void TryWrite(ReadOnlySpan<byte> text)
    {
        try
        {
            inner.Write(text);
        }
        catch (IOException) { }
        finally
        {
            pending = true;
        }
    }

    Exception Failed(IOException e) => RT.SystemError(e, $"@ rb_sys_fail_on_write - {name}");

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}

/// <summary>An IO that is one of the process's standard streams. Stream is null when it cannot be written to.</summary>
public sealed class IoObj(RClass c, Stream stream) : RObject(c)
{
    public readonly Stream Stream = stream;
}

/// <summary>$stdout, $stderr and $stdin, and the methods that write to them.</summary>
public static partial class RT
{
    public static readonly StandardStream ErrorOut = new(Console.OpenStandardError(), "<STDERR>"); // unbuffered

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
        CObject.K["STDIN"] = new IoObj(io, null);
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
            (s.O as IoObj)?.Stream?.Flush();
            return s;
        });
        DN(io, "sync=", (s, b, a) => a[0]);
        D0(io, "sync", s => s.O is IoObj { Stream: var to } && to == ErrorOut);
        D0(io, "fileno", s => s.O is not IoObj x ? Nil : x.Stream == null ? 0L : x.Stream == Out ? 1L : 2L);
        Also(io, "fileno", "to_i");
        D0(io, "tty?", s => s.O is IoObj x
            && !(x.Stream == null ? Console.IsInputRedirected
                : x.Stream == Out ? Console.IsOutputRedirected
                : Console.IsErrorRedirected));
        Also(io, "tty?", "isatty");
        // what is written goes out as it is
        D0(io, "external_encoding", s =>
            s.O is IoObj { Stream: null } ? Send(CEncoding, "default_external") : Nil);
        D0(io, "internal_encoding", s => Nil);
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
            var to = Writable(s);
            if (to == ErrorOut && a.Length > 1) // unbuffered: all are converted first, then written in one piece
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
        DN(CKernel, "p", (s, b, a) =>
        {
            var to = Stdout();
            foreach (var x in a)
                Write(to, Inspect(x), true);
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
        PutsAll(new(Nil, text, false, 0), messages.Sp.ToArray());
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
        v.O is RString s ? s.Sub(0, s.L == 0 ? 0 : s.CharLen(0)) : new RString([(byte)(ToLong(v) & 255)]);

    static Stream Writable(Value io) =>
        (io.O as IoObj)?.Stream ?? throw Err((RClass)CObject.K["IOError"].O, "not opened for writing");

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

    static ReadOnlySpan<byte> Bytes(Value v) => v.O is RString s ? s.Sp : Encoding.UTF8.GetBytes(ToS(v));

    /// <summary>For print: $_ if there are no arguments, $, between them and $\ at the end.</summary>
    static void Print(Output to, Value[] values)
    {
        if (values.Length == 0)
            values = [GvGet("$_")];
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
                for (int i = 0; i < a.L; i++)
                    Puts(to, a.A[i]);
                return true;
            });
            if (!done)
                Write(to, "[...]", true);
            return;
        }
        var s = v.O as RString ?? new RString(ToS(v));
        if (s.L == 0)
            Write(to, "\n", false);
        else
            Write(to, s, s.B[s.L - 1] != '\n');
    }

    static void Write(Output to, Value text, bool newline)
    {
        if (to.Stream != null)
            Write(to.Stream, Bytes(text), newline);
        else if (newline && to.Object.O is NetObject) // several arguments mean a format to a TextWriter
            Send(to.Object, "write", ToS(text) + "\n");
        else if (newline)
            Send(to.Object, "write", text, "\n");
        else
            Send(to.Object, "write", text);
    }

    static void Write(Stream to, ReadOnlySpan<byte> text, bool newline)
    {
        if (to == ErrorOut)
        {
            // what was printed before an error message appears before it
            Out.TryFlush();
            // the line in one piece, so that threads and processes do not mix theirs
            if (newline)
            {
                to.Write([.. text, (byte)'\n']);
                return;
            }
        }
        to.Write(text);
        if (newline)
            to.WriteByte(10);
    }
}
