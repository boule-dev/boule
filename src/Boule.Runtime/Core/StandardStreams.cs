using System.Buffers;
using System.Text;

namespace Boule.Runtime;

/// <summary>Standard output or standard error. A write that fails is an Errno exception.</summary>
/// <param name="size">How many bytes wait in a buffer until there are more, or until somebody calls Flush.</param>
public sealed class StandardStream(Stream inner, string name, int size) : Stream, IWrites
{
    readonly Lock gate = new();
    byte[] buffer = new byte[size]; // longer if something has to stay there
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
                if (text.Length > size - count)
                    Empty();
                if (text.Length > size && AwaitTurn())
                {
                    Give(text, false);
                    return;
                }
                if (text.Length > buffer.Length - count)
                    Array.Resize(ref buffer, count + text.Length);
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
    /// <param name="all">Otherwise only what there is room for, if a scheduler would have to wait.</param>
    void Empty(bool all = true)
    {
        if (!AwaitTurn() || count == 0 || !all && WouldWait.Current != null && unfinished.Count > 0)
            return;
        try
        {
            Give(buffer.AsSpan(0, count), true, all);
            count = 0;
        }
        catch (Exception e) when (e is IOException or WouldWait)
        {
            int done = Math.Min(written, count);
            buffer.AsSpan(done, count - done).CopyTo(buffer);
            count -= done;
            if (e is IOException)
                throw;
        }
    }

    int written; // by the last Give

    /// <summary>Writes. In a Fiber with a scheduler what there is no room for is left to that.</summary>
    /// <param name="buffered">Whether the bytes come from the buffer.</param>
    /// <param name="all">Otherwise this throws if there is no room.</param>
    void Give(ReadOnlySpan<byte> bytes, bool buffered, bool all = true)
    {
        written = 0;
        var attempt = WouldWait.Current;
        var to = inner as UnixStream;
        if (attempt != null && to != null)
        {
            if (all && (attempt.Writes || attempt.GoesLast(this, turns)))
            {
                attempt.Leave(this, bytes, buffered);
                return;
            }
            to = Patient(to);
        }
        try
        {
            (to ?? inner).Write(bytes);
        }
        catch (WouldWait) when (all)
        {
            attempt.Leave(this, bytes[to.Written..], buffered);
        }
        finally
        {
            written = to?.Written ?? 0;
        }
    }

    /// <summary>The same descriptor for writes that notice when there is no room.</summary>
    static UnixStream Patient(UnixStream to) => new(to.Handle, FileAccess.Write);

    MutexObj turns;

    MutexObj IWrites.Turns => MutexObj.OfTurns(ref turns);

    readonly List<WouldWait.Rest> unfinished = []; // what Fibers have left to write, in the order of their turns
    bool kept; // whether something is in the buffer that should be written already

    /// <summary>Remembers what a Fiber has left to write. The caller has the lock.</summary>
    internal void Await(WouldWait.Rest rest) => unfinished.Add(rest);

    void IWrites.Finish(WouldWait.Rest rest)
    {
        lock (gate)
        {
            unfinished.Remove(rest);
            if (rest.TakeBuffered() is { Length: > 0 } buffered)
            {
                byte[] all = [.. buffered, .. buffer.AsSpan(0, count)];
                count = all.Length;
                Array.Resize(ref all, Math.Max(size, count));
                buffer = all;
            }
            if (!kept || unfinished.Count > 0)
                return;
            kept = false;
        }
        TryFlush();
    }

    /// <summary>
    /// Waits, in a thread that has no scheduler, until Fibers of others have written what they have left. Those of the same thread cannot go on
    /// meanwhile, so this does it for them: otherwise the caller would write into the middle of a line. The caller has the lock.
    /// </summary>
    /// <returns>False if it has to stay in the buffer, as only the scheduler knows how much is left.</returns>
    bool AwaitTurn()
    {
        if (unfinished.Count == 0 || WouldWait.Current != null)
            return true;
        MutexObj.AwaitTurn(turns, gate.Exit, gate.Enter);
        while (unfinished is [var rest, ..])
        {
            if (rest.Fiber.Thread is { Ended: false } other && other != ThreadObj.Current)
                return true;
            if (rest.GivenAway)
                return !(kept = true);
            while (rest.Bytes is { } bytes)
                try
                {
                    inner.Write(bytes.AsSpan(rest.Start));
                    rest.Skip(bytes.Length - rest.Start);
                }
                catch (IOException)
                {
                    rest.Skip((inner as UnixStream)?.Written ?? 0);
                    throw;
                }
            unfinished.RemoveAt(0);
        }
        return true;
    }

    int IWrites.WriteSome(ReadOnlySpan<byte> bytes)
    {
        lock (gate)
        {
            var to = Patient((UnixStream)inner);
            try
            {
                to.Write(bytes);
            }
            catch (WouldWait) { }
            catch (IOException e)
            {
                throw Failed(e);
            }
            return to.Written;
        }
    }

    Exception IWrites.Failed(IOException e) => Failed(e);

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
                Empty(false);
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

    static Output WritableOutputOf(Value io)
    {
        if (io.O is IoObj { Frozen: true })
            Fz(io.O);
        return OutputOf(io);
    }

    static void CheckOutput(string name, Value io)
    {
        if (!Truthy(Send(io, "respond_to?", RSymbol.Get("write"))))
            throw Err(CTypeError, $"{name} must have write method, {ClassOf(io).Real().Label} given");
    }

    /// <summary>For C, which has $stdin, $stdout and $stderr in variables.</summary>
    internal static Action<string, Value> StreamChanged;

    static void InitStandardStreams()
    {
        if (OperatingSystem.IsWindows() && !Embedded)
            WindowsConsole.UnderstandSequences();
        var io = (RClass)CObject.K["IO"].O;
        var firstStdout = new IoObj(io, Out);
        CObject.K["STDOUT"] = firstStdout;
        CObject.K["STDERR"] = stderr = firstStderr = new IoObj(io, ErrorOut);
        CObject.K["STDIN"] = new IoObj(io, OpenStandardInput());
        Define(["$stdout", "$>"], () => stdout.Object, (name, io) =>
        {
            CheckOutput(name, io);
            stdout = OutputOf(io);
            StreamChanged?.Invoke("$stdout", io);
        });
        Define(["$stderr"], () => stderr, (name, io) =>
        {
            CheckOutput(name, io);
            stderr = io;
            StreamChanged?.Invoke("$stderr", io);
        });
        var stdin = new SharedValue(CObject.K["STDIN"]);
        Define(["$stdin"], () => stdin.Value, (_, io) =>
        {
            stdin.Value = io;
            StreamChanged?.Invoke("$stdin", io);
        });

        DN(io, "flush", (s, b, a) =>
        {
            Fz(s.O);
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
            Write(WritableOutputOf(s), a, false);
            return s;
        });
        D1(io, "putc", (s, a) =>
        {
            Write(WritableOutputOf(s), CharOf(a), false);
            return a;
        });
        DN(io, "write", (s, b, a) =>
        {
            var to = IoOf(s).Stream;
            Fz(s.O);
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
                var text = Bytes(ForConsole(to, x));
                Write(to, text, false);
                n += text.Length;
            }
            return n;
        });
        DN(io, "print", (s, b, a) =>
        {
            Print(WritableOutputOf(s), a);
            return Nil;
        });
        ReadMatchOfCaller(io, "print");
        DN(io, "puts", (s, b, a) =>
        {
            PutsAll(s.O == stdout.Object.O ? Stdout() : WritableOutputOf(s), a);
            return Nil;
        });
        DN(io, "printf", (s, b, a) =>
        {
            if (a.Length == 0)
                throw Err(CArgumentError, "too few arguments");
            var text = Format.Run(ToStr(a[0]), a[1..]);
            Write(WritableOutputOf(s), text, false);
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

    /// <summary>The code that this thread compiles does not run now, so nobody is told about it.</summary>
    [ThreadStatic]
    public static bool KeepsWarnings;

    /// <summary>A warning about code that is being compiled.</summary>
    /// <param name="place">"file:line"</param>
    /// <param name="onlyVerbose">It is only for $VERBOSE = true.</param>
    /// <returns>Whether it was printed, or would be when the code runs.</returns>
    public static bool WarnOfSource(string place, string text, bool onlyVerbose)
    {
        if (Verbose.IsNil || onlyVerbose && !Truthy(Verbose))
            return false;
        if (!KeepsWarnings)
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

    /// <summary>Whether errors go to a terminal, which shows them in bold: not if the program has put something else in $stderr.</summary>
    public static bool ErrorsOnTerminal => (stderr.O == null || stderr.O == firstStderr) && IsTerminal(2);

    /// <summary>Reports an error on standard error, after everything that was printed before.</summary>
    public static void Report(string text)
    {
        Out.TryFlush();
        ErrorOut.TryWrite(RawText.Bytes(text));
    }

    static ReadOnlySpan<byte> Bytes(Value v) => v.O is RString s ? s.Sp : ownToS ? StrOf(v).Sp : Encoding.UTF8.GetBytes(ToS(v));

    /// <summary>The console of Windows shows characters, not bytes, so a string in another encoding is converted, as in CRuby.</summary>
    static Value ForConsole(Stream to, Value text)
    {
        if (!OperatingSystem.IsWindows() || to is not StandardStream { Terminal: true } || text.O is not RString s || s.Enc == REnc.Utf8 || s.Enc == REnc.Ascii || s.Enc == REnc.Binary)
            return text;
        if (Converter.Open(s.Enc.Name, REnc.Utf8.Name, 0) == null)
            return text; // nobody knows how, such as for Emacs-Mule: the bytes as they are
        var options = new RHash();
        foreach (var name in new[] { "invalid", "undef" })
            options.Set(RSymbol.Get(name), RSymbol.Get("replace"));
        return Transcode(s, s.Enc, REnc.Utf8, options);
    }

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
            Write(to.Stream, Bytes(ForConsole(to.Stream, text)), newline);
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
