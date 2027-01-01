using System.Buffers;

namespace Boule.Runtime;

/// <summary>What an IO in text mode does with line ends on Windows, as ECONV_*_NEWLINE_DECORATOR in CRuby. Elsewhere this is not used.</summary>
[Flags]
enum LineEnds
{
    /// <summary>Nothing.</summary>
    Same,

    /// <summary>Writes \n as \r\n. Reading makes \r\n into \n and ends at a Ctrl+Z, unless there is something else, too.</summary>
    Returns,

    /// <summary>Reading makes \r\n and \r into \n.</summary>
    Universal,

    /// <summary>What the options cr_newline and lf_newline do, which are in IoFile.Conversion.</summary>
    Other = 4,
}

/// <summary>
/// An open file as an IO sees it: with buffers, encodings and a line number. Each operation takes one or both locks, and no Ruby code runs
/// under them, except for the handler of a signal while the main thread waits for the system. That can use the same file.
/// It is a Stream so that puts and the like can write to it as they do to standard output.
/// </summary>
public sealed class IoFile : Stream, IWrites
{
    /// <summary>Bytes that were read ahead.</summary>
    sealed class Window
    {
        public byte[] B = [];
        public int Start,
            End;
        public int Count => End - Start;
        public Span<byte> Unread => B.AsSpan(Start, Count);

        /// <summary>Makes room after the end.</summary>
        public Span<byte> Room(int size)
        {
            if (Count == 0)
                Start = End = 0;
            if (B.Length - End < size)
            {
                var to = B.Length - Count >= size && Start >= B.Length / 2 ? B : new byte[Math.Max(Count + size, B.Length * 2)];
                Unread.CopyTo(to);
                (B, Start, End) = (to, 0, Count);
            }
            return B.AsSpan(End);
        }

        public void Add(ReadOnlySpan<byte> bytes)
        {
            bytes.CopyTo(Room(bytes.Length));
            End += bytes.Length;
        }

        public void PutBack(ReadOnlySpan<byte> bytes)
        {
            if (Start < bytes.Length)
            {
                var to = new byte[bytes.Length + Count];
                Unread.CopyTo(to.AsSpan(bytes.Length));
                (B, Start, End) = (to, bytes.Length, to.Length);
            }
            Start -= bytes.Length;
            bytes.CopyTo(B.AsSpan(Start));
        }

        public byte[] Take(int count)
        {
            var bytes = B[Start..(Start + count)];
            Start += count;
            return bytes;
        }

        public void Clear() => Start = End = 0;
    }

    const int BufferSize = 16384;

    // For what is read and what is written. If both are needed, reading comes first. A pipe or terminal needs only one, so that a thread
    // can write while another waits for input. In a file both share the position, but there nobody waits.
    readonly Lock reading = new(),
        writing = new();
    Stream inner, // where this reads
        sink; // where it writes: the same, except for the two pipes of popen
    readonly Window raw = new(); // as in the file
    readonly Window text = new(); // converted; only used while Converts
    readonly Window origin = new(); // what the bytes of text were made of, since text was last empty
    long made; // the number of bytes that origin became. If text has more, the first ones come from ungetc
    bool readsAll; // nothing will be left in text, so origin is not needed
    bool lastWasCr; // the last character of the text so far is a \r, which is held back
    byte[] output;
    int pending; // in output

    int closes; // 1 once Close was called
    volatile bool closed;
    bool readWaits, // while a thread is in a call of the system
        writeWaits;
    bool? seekable;
    bool autoClose = true;
    int child;

    public string Path { get; private set; } // null if it was opened by number
    public REnc PathEncoding { get; set; } = REnc.Utf8;
    public bool Reads { get; private set; }
    public bool Writes { get; private set; }

    /// <summary>Whether this has, or had, a pipe for each direction.</summary>
    public bool Duplex { get; private set; }

    /// <summary>How it was opened, for reopen: the flags of open(2).</summary>
    public int Flags;

    /// <summary>What IO#timeout returns.</summary>
    public Value Timeout = RT.Nil;

    public bool Binary,
        Sync,
        Universal, // \r\n and \r become \n
        AppendsLast; // whatever is written goes to the end of the file
    public int Line;

    /// <summary>
    /// The encoding of what a program reads, or null for the default one. If Outside is not null, that is the one in the file, and what is
    /// read and written is converted.
    /// </summary>
    public REnc Enc,
        Outside;
    public RHash Conversion // options such as invalid: :replace, or null
    {
        get => conversion;
        set => (conversion, readConversion, writeConversion) = (value, Without(value, "lf", "crlf", "cr"), Without(value, "universal"));
    }
    RHash conversion,
        readConversion,
        writeConversion;

    /// <summary>For text mode on Windows.</summary>
    internal LineEnds Ends;

    /// <summary>For Windows: the system knows this as a binary file, so what is read or written in bytes does not change, also in text mode.</summary>
    internal bool? BinaryDescriptor;

    const byte EndMark = 26; // Ctrl+Z

    readonly WeakReference<IoFile> self;

    /// <summary>
    /// Files with something to write when the program ends. The references also find files that nobody uses any more, but whose
    /// finalizer has not run yet.
    /// </summary>
    static readonly HashSet<WeakReference<IoFile>> unwritten = [];

    public IoFile(Stream inner, string path)
    {
        (this.inner, sink, Path) = (inner, inner, path);
        (Reads, Writes) = (inner.CanRead, inner.CanWrite);
        Flags = !Writes ? 0 : Reads ? RT.ReadWrite : RT.WriteOnly;
        self = new(this, trackResurrection: true);
        if (!Writes)
            GC.SuppressFinalize(this); // the handle has a finalizer of its own
    }

    /// <summary>For popen: reads from one pipe and writes to another one.</summary>
    public IoFile(Stream inner, Stream sink, string path)
        : this(inner, path)
    {
        if (inner == sink)
            return;
        (this.sink, Writes, Duplex, Flags) = (sink, true, true, RT.ReadWrite);
        GC.ReRegisterForFinalize(this);
    }

    /// <summary>What an IO has after it was closed, if it was one of the standard streams.</summary>
    public static IoFile Closed(string path) => new(Null, path) { closed = true };

    ~IoFile() => TryFlush();

    /// <summary>
    /// For what C has opened for the same file: runs when this is closed, or stands for another file after a reopen (true). Returns the number of the error, or 0.
    /// </summary>
    internal Func<bool, int> OfC;

    /// <summary>For popen: what C got as the IO that it writes to. It is closed together with that pipe.</summary>
    internal IoObj WriterOfC;

    /// <summary>In that IO: the popen, whose pipe stays open because of this. Closing the IO closes the pipe.</summary>
    internal IoFile WritesFor;
    internal bool IsWriter;

    void CloseWriterOfC()
    {
        if (Interlocked.Exchange(ref WriterOfC, null)?.Stream is not IoFile writer)
            return;
        writer.WritesFor = null; // this goes on with the pipe
        writer.Close();
    }

    /// <summary>The process that popen started, or 0. Closing this waits for it.</summary>
    internal int Child
    {
        get => child;
        init => child = value;
    }

    /// <summary>The same, but only for the first one that asks.</summary>
    internal int TakeChild() => Interlocked.Exchange(ref child, 0);

    public Stream Inner => inner;
    public Stream Sink => sink;
    bool Seekable => seekable ??= Try("rb_io_tell", () => inner.CanSeek);
    public bool HasUnwritten => pending > 0;

    /// <summary>Whether closing this, or losing it, also closes the descriptor.</summary>
    public bool AutoClose
    {
        get => autoClose;
        set
        {
            if (value == autoClose)
                return;
            autoClose = value;
            foreach (var stream in Streams)
                (stream as UnixStream)?.CloseWhenLost(value);
        }
    }

    Stream[] Streams => inner == sink ? [inner] : [inner, sink];

    /// <summary>How many seconds one wait for input or for room to write may take.</summary>
    public double Patience
    {
        set
        {
            foreach (var stream in Streams)
                if (stream is UnixStream unix)
                    unix.Patience = value;
        }
    }

    /// <summary>For a socket that listens for connections: reading is an error at once, for which `poll` would wait forever.</summary>
    internal void Listens()
    {
        foreach (var stream in Streams)
            if (stream is UnixStream unix)
                unix.Listens = true;
    }

    public bool IsClosed => closed || Closing;
    bool Closing => Volatile.Read(ref closes) != 0;
    public REnc ReadEncoding => Enc ?? RT.DefaultExternal;

    /// <summary>Whether this reads as the text mode of the C library of Windows.</summary>
    bool ReadsReturns => Ends == LineEnds.Returns && Outside == null && Reads;
    bool Converts => Outside != null || Universal || ReadsReturns;
    Window Input => Converts ? text : raw;

    RubyError Failed(Exception e, string where) => RT.SystemError(e, Path == null ? "" : $"@ {where} - {Path}");

    T Try<T>(string where, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (ObjectDisposedException)
        {
            throw ClosedElsewhere();
        }
        catch (TimeoutException)
        {
            throw TimedOut();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw e is NotSupportedException ? RT.SystemError(29, Path == null ? "" : $"@ {where} - {Path}") : Failed(e, where); // ESPIPE
        }
    }

    // ---- line ends on Windows

    internal void EndLinesWith(LineEnds ends) => (Ends, Universal) = (ends, Reads && (ends & LineEnds.Universal) != 0);

    bool HasBinaryDescriptor => BinaryDescriptor ??= FindBinaryDescriptor();

    bool FindBinaryDescriptor()
    {
        if (sink is not UnixStream unix || Duplex)
            return sink is not StandardStream;
        if (unix is NetStream)
            return true;
        try
        {
            return unix.Handle.Number is not (1 or 2) && FileStatus.Of(unix.Handle).Kind == FileStatus.Pipe;
        }
        catch (ObjectDisposedException)
        {
            throw ClosedElsewhere();
        }
    }

    /// <summary>Whether text gets another encoding or other line ends before the C library sees it in CRuby.</summary>
    bool Encodes => Outside != null || Enc != null && Enc != REnc.Binary || Conversion != null || (Ends & ~LineEnds.Returns) != 0;

    /// <summary>Whether what goes to the system as it is still gets the line ends of Windows.</summary>
    bool WritesReturns =>
        OperatingSystem.IsWindows() && !Binary && !(Reads && Ends == LineEnds.Same) && sink is not StandardStream { Returns: true } && !HasBinaryDescriptor;

    /// <summary>For when CRuby calls binmode before the first conversion.</summary>
    internal void StopTranslating()
    {
        if (!Encodes && Ends != LineEnds.Same)
            (Ends, Binary) = (LineEnds.Same, true);
    }

    /// <summary>Whether bytes that are read also have other line ends.</summary>
    bool TranslatesBytes => Ends != LineEnds.Same && !HasBinaryDescriptor;

    /// <summary>Takes some of the bytes of the file, without the \r of line ends.</summary>
    byte[] TakeTranslated(int count)
    {
        var some = raw.Take(count);
        int end = Array.IndexOf(some, EndMark);
        if (end >= 0)
        {
            raw.PutBack(some.AsSpan(end));
            some = some[..end];
        }
        else if (some is [.., (byte)'\r'] && (raw.Count > 0 || MoreRaw()) && raw.B[raw.Start] == '\n')
        {
            if (some.Length > 1)
                return RT.WithoutReturns(some.AsSpan(..^1)); // the \n comes next time
            raw.Start++;
            return "\n"u8.ToArray();
        }
        return RT.WithoutReturns(some);
    }

    // ---- the locks

    /// <summary>Takes a lock. Whoever has it may wait for input, so Thread#raise and kill can end this.</summary>
    static void Take(Lock one)
    {
        if (one.TryEnter())
            return;
        if (ThreadObj.Known is { } me)
            me.WaitUntil(milliseconds => one.TryEnter(milliseconds));
        else
            one.Enter();
    }

    readonly ref struct Held(Lock one)
    {
        public void Dispose() => one.Exit();
    }

    static Held Hold(Lock one)
    {
        Take(one);
        return new(one);
    }

    // ---- open and closed

    public void CheckOpen()
    {
        if (IsClosed)
            throw RT.IoError("closed stream");
    }

    void CheckReads()
    {
        CheckOpen();
        if (!Reads)
            throw RT.IoError("not opened for reading");
        if (Volatile.Read(ref pending) > 0)
            using (Hold(writing))
            {
                AwaitTurn();
                WritePending();
            }
        searcher = null;
    }

    void CheckReadsBytes()
    {
        CheckReads();
        if ((text.Count > 0 || lastWasCr) && !Unconvert() && !ReadsReturns)
            throw RT.IoError("byte oriented read for character buffered IO");
    }

    /// <summary>For pread and pwrite: a pipe has no positions.</summary>
    public void CheckHasPositions(string detail)
    {
        if (!Seekable)
            throw RT.SystemError(29, detail); // ESPIPE
    }

    /// <summary>For methods that have more to check before they read.</summary>
    public void CheckReadable() => CheckReads();

    public void CheckWritable()
    {
        CheckOpen();
        if (!Writes)
            throw RT.IoError("not opened for writing");
    }

    /// <summary>Whether a Fiber is about to close this, and only lets those go first that wait for it.</summary>
    internal volatile bool Leaving;

    /// <summary>Threads that wait for input or to write get an error.</summary>
    public override void Close()
    {
        if (closed || Interlocked.Exchange(ref closes, 1) != 0)
            return;
        Wake(inner);
        Wake(sink);
        IoWait.Wake(this);
        if (!Leaving)
            RT.InterruptFibers(this);
        if (!TryEnter(reading, ref readWaits, inner))
        {
            CloseLater();
            return;
        }
        try
        {
            if (!TryEnter(writing, ref writeWaits, sink))
            {
                CloseLater();
                return;
            }
            try
            {
                CloseNow();
            }
            finally
            {
                writing.Exit();
            }
        }
        finally
        {
            reading.Exit();
        }
    }

    /// <summary>
    /// For reopen: goes on with another open file, under the same descriptor. Threads that use this meanwhile wait, and then use the new
    /// one. Only those that wait for input or for room to write get an error, as in CRuby.
    /// </summary>
    /// <param name="like">What this is like afterwards.</param>
    /// <param name="access">What the descriptor is good for afterwards.</param>
    /// <param name="replace">Makes the descriptor stand for the other file.</param>
    public void Become(IoFile like, FileAccess access, Action replace)
    {
        EnterToReplace(reading, ref readWaits, inner);
        try
        {
            EnterToReplace(writing, ref writeWaits, sink);
            try
            {
                CheckOpen();
                var old = Streams;
                try
                {
                    CloseWriterOfC();
                    (sink as UnixStream)?.Resume();
                    WritePending();
                    OfC?.Invoke(true);
                    replace();
                }
                finally
                {
                    foreach (var stream in old)
                        (stream as UnixStream)?.Resume();
                }
                searcher = null;
                raw.Clear();
                text.Clear();
                origin.Clear();
                (made, readsAll, lastWasCr, seekable, screen) = (0, false, false, null, null);
                bool wrote = Writes;
                (Reads, Writes) = (access != FileAccess.Write, access != FileAccess.Read);
                (Path, PathEncoding, Flags, Line, Sync, AppendsLast) = (like.Path, like.PathEncoding, like.Flags, like.Line, like.Sync, like.AppendsLast);
                (Enc, Outside, Conversion, Universal, Binary) = (like.Enc, like.Outside, like.Conversion, like.Universal, like.Binary);
                (Ends, BinaryDescriptor) = (like.Ends, null);
                var mine = ((UnixStream)inner).HandOver();
                inner = sink = (like.inner as UnixStream)?.Like(mine, access) ?? new UnixStream(mine, access);
                if (!autoClose)
                    ((UnixStream)inner).CloseWhenLost(false);
                foreach (var stream in old[1..]) // the other pipe of a popen
                    stream.Dispose();
                Duplex = false;
                Patience = RT.Truthy(Timeout) ? RT.Interval(Timeout) : double.PositiveInfinity;
                if (Writes && !wrote)
                    GC.ReRegisterForFinalize(this);
            }
            finally
            {
                writing.Exit();
            }
        }
        finally
        {
            reading.Exit();
        }
    }

    void EnterToReplace(Lock one, ref bool waits, Stream stream)
    {
        while (!one.TryEnter(TimeSpan.FromMilliseconds(10)))
            if (Volatile.Read(ref waits) && !Seekable)
                Wake(stream);
    }

    static void Wake(Stream stream) => (stream as UnixStream)?.Wake();

    /// <summary>False if the one who has the lock waits for something that may never come, and nothing wakes it.</summary>
    bool TryEnter(Lock one, ref bool waits, Stream stream)
    {
        for (int tries = 0; !one.TryEnter(TimeSpan.FromMilliseconds(10)); tries++)
            if (Volatile.Read(ref waits) && !Seekable && (stream is not UnixStream || tries > 100))
                return false;
        return true;
    }

    void CloseLater() =>
        new Thread(() =>
        {
            lock (reading)
                lock (writing)
                    try
                    {
                        CloseNow();
                    }
                    catch (RubyError) { } // Close has returned
        }) { IsBackground = true }.Start();

    void CloseNow()
    {
        if (closed)
            return;
        int error = 0;
        try
        {
            CloseWriterOfC();
            (sink as UnixStream)?.Resume(); // for the last write
            WritePending("fptr_finalize_flush");
        }
        finally
        {
            closed = true;
            pending = 0;
            Forget();
            GC.SuppressFinalize(this);
            error = OfC?.Invoke(false) ?? 0;
            foreach (var stream in Streams)
                if (autoClose && stream is not StandardStream)
                    stream.Dispose();
        }
        Interlocked.Exchange(ref WritesFor, null)?.CloseWriting();
        if (error != 0)
            throw RT.SystemError(error, Path == null ? "" : $"@ fptr_finalize_flush - {Path}");
    }

    /// <summary>For an IO with two pipes: closes the one that it reads from.</summary>
    public void CloseReading()
    {
        if (!Reads)
            return;
        Wake(inner);
        using (Hold(reading))
        {
            if (!Reads || IsClosed)
                return;
            Reads = false;
            raw.Clear();
            text.Clear();
            lastWasCr = false;
            var old = inner;
            inner = sink;
            old.Dispose();
        }
    }

    /// <summary>For an IO with two pipes: closes the one that it writes to.</summary>
    public void CloseWriting()
    {
        if (!Writes)
            return;
        Wake(sink);
        using (Hold(writing))
        {
            if (!Writes || IsClosed)
                return;
            var old = sink;
            try
            {
                CloseWriterOfC();
                (old as UnixStream)?.Resume();
                WritePending("fptr_finalize_flush");
            }
            finally
            {
                (Writes, sink, pending) = (false, inner, 0);
                Forget();
                old.Dispose();
            }
        }
    }

    /// <summary>For a socket, where one descriptor is for both directions: what is left of it can only be written to.</summary>
    /// <param name="shut">Tells the system. A thread that waits for input then gets the end of it.</param>
    internal void EndReading(Action shut)
    {
        shut();
        using (Hold(reading))
        {
            Reads = false;
            raw.Clear();
            text.Clear();
            lastWasCr = false;
        }
    }

    /// <summary>The same for the other direction, after writing what is still here.</summary>
    internal void EndWriting(Action shut)
    {
        using (Hold(writing))
            try
            {
                WritePending("fptr_finalize_flush");
            }
            finally
            {
                shut();
                (Writes, pending) = (false, 0);
                Forget();
            }
    }

    // ---- reading

    internal static RubyError ClosedElsewhere() => RT.IoError("stream closed in another thread");

    internal static RubyError TimedOut() => RT.Err((RClass)RT.CIO.K["TimeoutError"].O, "Blocking operation timed out!");

    /// <summary>How many handlers of signals this thread has run. After another one, the buffers can have changed.</summary>
    static int Trapped => ThreadObj.Known?.Trapped ?? 0;

    /// <summary>Reads once, which may wait. 0 at the end.</summary>
    int ReadInner(Span<byte> to, string where)
    {
        int n;
        while ((n = ReadOnce(to, where)) < 0)
        {
            CheckReadsBytes();
            if (raw.Count > 0) // a handler has read ahead
            {
                n = Math.Min(to.Length, raw.Count);
                raw.Take(n).CopyTo(to);
                return n;
            }
        }
        return n;
    }

    /// <summary>As ReadInner, but -1 if the handler of a signal ran meanwhile. Then nothing was read, and the buffers can have changed.</summary>
    int ReadOnce(Span<byte> to, string where)
    {
        int n;
        Volatile.Write(ref readWaits, true);
        try
        {
            if (!Seekable)
                RT.Out.TryFlush(); // the question that this waits for an answer to
            n = WouldWait.Current is { Reads: true } attempt && attempt.File == this ? attempt.Read(to) : inner.Read(to);
        }
        catch (TimeoutException)
        {
            throw TimedOut();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (where == "io_fillbuf" && inner is UnixStream unix)
                throw RT.SystemError(e, $"@ io_fillbuf - fd:{unix.Handle.Number} {Path}");
            throw Failed(e, where);
        }
        finally
        {
            Volatile.Write(ref readWaits, false);
        }
        if (n == 0 && inner is UnixStream { Overtaken: true })
            return -1;
        return Closing || inner is UnixStream { Woken: true } ? throw ClosedElsewhere() : n;
    }

    /// <summary>
    /// For IO::Buffer: reads past the buffers of this file. Gives the number of bytes, or the number of an error as a negative number.
    /// </summary>
    /// <param name="least">Reads on until there are that many.</param>
    public unsafe long ReadRaw(byte* to, nuint room, nuint least)
    {
        CheckOpen();
        using (Hold(reading))
            return TransferRaw(inner, ref readWaits, to, room, least, false);
    }

    /// <summary>Like ReadRaw, but writes.</summary>
    public unsafe long WriteRaw(byte* from, nuint count, nuint least)
    {
        CheckOpen();
        using (Hold(writing))
            return TransferRaw(sink, ref writeWaits, from, count, least, true);
    }

    unsafe long TransferRaw(Stream stream, ref bool waits, byte* at, nuint size, nuint least, bool write)
    {
        CheckOpen();
        Volatile.Write(ref waits, true);
        long n;
        try
        {
            var unix = stream as UnixStream ?? new UnixStream(RT.HandleOf(stream), FileAccess.ReadWrite) { Steady = true };
            n = unix.Transfer(at, size, least, write);
        }
        catch (TimeoutException)
        {
            throw TimedOut();
        }
        catch (ObjectDisposedException)
        {
            throw ClosedElsewhere();
        }
        finally
        {
            Volatile.Write(ref waits, false);
        }
        return Closing || stream is UnixStream { Woken: true } ? throw ClosedElsewhere() : n;
    }

    /// <summary>Gets more. False at the end. If the handler of a signal has used this file meanwhile, there can be less than before.</summary>
    bool MoreRaw()
    {
        int n;
        while ((n = ReadOnce(raw.Room(Math.Max(BufferSize, raw.Count)), "io_fillbuf")) < 0)
        {
            CheckReads();
            if (raw.Count > 0 || text.Count > 0 || lastWasCr)
                return true;
        }
        raw.End += n;
        return n > 0;
    }

    /// <summary>Gets more of what Input has, as MoreRaw does.</summary>
    bool More() => Converts ? MoreText() : MoreRaw();

    bool MoreText()
    {
        int before = text.Count,
            trapped = Trapped;
        while (text.Count == before && trapped == Trapped)
        {
            bool end = false;
            if (raw.Count == 0 || Outside is { Dummy: true })
                do
                    end = !MoreRaw();
                while (!end && Outside is { Dummy: true }); // it has a state, so it can only be converted as a whole
            Convert(end);
            if (text.Count == before && AtEndMark)
                return trapped != Trapped;
            if (text.Count == before && !end)
                end = !MoreRaw(); // there is only a part of a character
            if (end)
            {
                Convert(true);
                return text.Count > before || trapped != Trapped;
            }
        }
        return true;
    }

    bool AtEndMark => raw.Count > 0 && raw.B[raw.Start] == EndMark && ReadsReturns;

    /// <param name="end">Whether nothing follows.</param>
    void Convert(bool end)
    {
        int before = text.Count;
        if (before == 0)
        {
            made = 0;
            origin.Clear();
            if (lastWasCr)
                origin.Add("\r"u8);
        }
        int n = raw.Count - (end || Outside == null ? 0 : Outside.CutTail(raw.B, raw.Start, raw.End));
        if (ReadsReturns && raw.Unread.IndexOf(EndMark) is >= 0 and var mark)
            (n, end) = (mark, true);
        if (n > 0)
        {
            var some = new RString(raw.Take(n)) { Enc = Outside ?? ReadEncoding };
            var given = some.Sp;
            if (Outside != null)
            {
                var bad = new RT.BadCharacter();
                some = RT.Transcode(some, Outside, ReadEncoding, readConversion, bad);
                if (bad.Error != null)
                {
                    // the error is raised when the program gets there
                    raw.PutBack(given[bad.At..]);
                    given = given[..bad.At];
                    if (bad.At == 0 && !lastWasCr)
                    {
                        raw.Start += bad.Length;
                        text.Clear();
                        origin.Clear();
                        made = 0;
                        throw bad.Error;
                    }
                    end = true; // for a \r before it
                }
            }
            if (!readsAll)
                origin.Add(given);
            if (!Universal && !ReadsReturns || !some.Enc.AsciiCompatible)
                text.Add(some.Sp);
            else
            {
                byte[] bytes = lastWasCr ? [(byte)'\r', .. some.Sp] : some.Sp.ToArray();
                lastWasCr = bytes is [.., (byte)'\r'];
                var known = lastWasCr ? bytes.AsSpan(..^1) : bytes;
                text.Add(Universal ? RT.UniversalNewlines(known) : RT.WithoutReturns(known));
            }
        }
        if (end && lastWasCr)
        {
            text.Add(Universal ? "\n"u8 : "\r"u8);
            lastWasCr = false;
        }
        made += text.Count - before;
    }

    /// <summary>Forgets the part of origin that the program has read as text.</summary>
    /// <returns>Where the rest starts, which is a little later if the program has read only a part of a character.</returns>
    int DropOrigin()
    {
        long used = made - text.Count;
        var from = new RString(origin.B, origin.End) { Enc = Outside ?? ReadEncoding };
        bool Is(char c, int at) =>
            at < from.L && (from.Enc.AsciiCompatible ? from.B[at] == c : from.Sp[at..].StartsWith(from.Enc.Encode(c)));
        bool simple = ReadEncoding.AsciiCompatible && (Outside == null || readConversion == null && Outside.AsciiCompatible);
        while (used > 0 && origin.Count > 0)
        {
            int i = origin.Start,
                next = i + 1,
                length = 1;
            if (!simple || from.B[i] >= 0x80)
            {
                next = i + from.Enc.UnitLength(from.B, i, from.L);
                length = Outside == null ? next - i : RT.Transcode(from.Sub(i, next), Outside, ReadEncoding, readConversion).L;
            }
            // both characters of \r\n became one
            if ((Universal || ReadsReturns) && Is('\r', i) && Is('\n', next))
                next += next - i;
            if (length > used)
                return next;
            used -= length;
            made -= length;
            origin.Start = next;
        }
        return origin.Start;
    }

    /// <summary>
    /// Turns the text that was not read yet into the bytes of the file again, for operations on bytes. CRuby converts one character after
    /// the other, so there is nothing to undo there. False if that is impossible, because of ungetc.
    /// </summary>
    bool Unconvert()
    {
        if (text.Count > made)
            return false;
        raw.PutBack(origin.B.AsSpan(DropOrigin()..origin.End));
        text.Clear();
        origin.Clear();
        made = 0;
        lastWasCr = false;
        return true;
    }

    RString Text(byte[] bytes, int length = -1) => new(bytes, length) { Enc = ReadEncoding };

    /// <summary>Everything up to the end.</summary>
    public RString ReadAll()
    {
        using (Hold(reading))
        {
            CheckReads();
            return ReadRest();
        }
    }

    RString ReadRest()
    {
        if (Converts)
        {
            readsAll = true;
            try
            {
                while (MoreText()) { }
            }
            finally
            {
                readsAll = false;
                made = 0; // origin is not complete, which matters if there was an error
            }
            return Text(text.Take(text.Count));
        }
        var (bytes, length) = TakeKept() is { } kept ? (kept.Bytes, kept.Length) : (null, 0);
        if (bytes == null)
        {
            long left = 0;
            if (Seekable)
                left = Math.Max(0, inner.Length - inner.Position);
            // one more than there is, so that the last read finds the end
            bytes = new byte[left < 1024 ? raw.Count + 1024 : Math.Min(Array.MaxLength, raw.Count + left + 1)];
        }
        ReadOn(ref bytes, ref length, Array.MaxLength);
        return Text(bytes.Length > length * 2L ? bytes[..length] : bytes, length);
    }

    /// <summary>What this run of a method goes on with, if a scheduler has waited since the last one.</summary>
    WouldWait.Read TakeKept()
    {
        if (WouldWait.Current is not { Partial: { } kept } attempt || attempt.File != this)
            return null;
        attempt.Partial = null;
        return kept;
    }

    /// <summary>Reads until there are as many bytes as wanted, or to the end.</summary>
    void ReadOn(ref byte[] bytes, ref int length, long wanted)
    {
        try
        {
            while (length < wanted)
            {
                if (length == bytes.Length)
                    Array.Resize(ref bytes, (int)Math.Min(Math.Min(wanted, Array.MaxLength), Math.Max(1024, bytes.Length * 2L)));
                var room = bytes.AsSpan(length, (int)Math.Min(bytes.Length, wanted) - length);
                int n = raw.Count > 0 ? Math.Min(room.Length, raw.Count) : 0;
                if (n > 0) // from somebody who has read since, or put it back
                    raw.Take(n).CopyTo(room);
                else if ((n = ReadInner(room, "io_fread")) == 0)
                    return;
                if ((length += n) == Array.MaxLength)
                    throw RT.Err(RT.CNoMem, "failed to allocate memory");
            }
        }
        catch (WouldWait)
        {
            // copying it back into the buffer for each wait would take quadratic time
            WouldWait.Current.Partial = new() { Bytes = bytes, Length = length };
            throw;
        }
    }

    /// <summary>Keeps bytes that a scheduler has read and the method did not need: it can want fewer when it runs again.</summary>
    internal void Keep(byte[] read)
    {
        using (Hold(reading))
            if (!IsClosed)
                raw.Add(read);
    }

    /// <summary>Gives back what a method has read that does not end.</summary>
    internal void PutBack(WouldWait.Read read)
    {
        using (Hold(reading))
            if (!IsClosed)
                raw.PutBack(read.Bytes.AsSpan(0, read.Length));
    }

    /// <summary>That many bytes, or fewer at the end.</summary>
    public byte[] ReadBytes(long count)
    {
        using (Hold(reading))
        {
            CheckReadsBytes();
            if (text.Count > 0) // from ungetc
            {
                var all = new MemoryStream();
                all.Write(text.Take((int)Math.Min(count, text.Count - made)));
                if (all.Length == count)
                    return all.ToArray();
                Unconvert();
                count -= all.Length;
                try
                {
                    all.Write(ReadBytes(count));
                }
                catch (WouldWait)
                {
                    text.PutBack(all.ToArray());
                    throw;
                }
                return all.ToArray();
            }
            var kept = TakeKept();
            if (kept == null && count <= raw.Count)
                return raw.Take((int)count);
            kept ??= new() { Bytes = new byte[Math.Min(count, Math.Max(raw.Count, 1 << 20))] };
            ReadOn(ref kept.Bytes, ref kept.Length, count);
            return kept.Bytes.Length == kept.Length ? kept.Bytes : kept.Bytes[..kept.Length];
        }
    }

    /// <summary>What is there, at least one byte unless it is the end.</summary>
    /// <param name="unbuffered">Fail if something was read ahead, as sysread does.</param>
    /// <param name="exact">As they are in the file, also in text mode.</param>
    public byte[] ReadSome(long count, bool unbuffered, bool exact = false)
    {
        using (Hold(reading))
        {
            if (!exact && TranslatesBytes)
                return ReadTranslated(count, unbuffered);
            CheckReadsBytes();
            if (raw.Count > 0 && unbuffered)
                throw RT.IoError("sysread for buffered IO");
            if (raw.Count > 0 || count == 0)
                return raw.Take((int)Math.Min(count, raw.Count));
            var bytes = new byte[Math.Min(count, 1 << 20)];
            int n = ReadInner(bytes, unbuffered ? "rb_io_sysread" : "io_getpartial");
            return n == bytes.Length ? bytes : bytes[..n];
        }
    }

    byte[] ReadTranslated(long count, bool unbuffered)
    {
        if (ReadsReturns)
        {
            CheckReads();
            if (text.Count > 0 && !unbuffered)
                return text.Take((int)Math.Min(count, text.Count));
        }
        CheckReadsBytes();
        if (unbuffered && (raw.Count > 0 || text.Count > 0))
            throw RT.IoError("sysread for buffered IO");
        if (count == 0)
            return [];
        int most = (int)Math.Min(count, 1 << 20);
        if (raw.Count == 0)
        {
            int n = ReadInner(raw.Room(most)[..most], unbuffered ? "rb_io_sysread" : "io_getpartial");
            raw.End += n;
            if (n == 0)
                return [];
        }
        var bytes = TakeTranslated(Math.Min(most, raw.Count));
        if (unbuffered)
            Rewind();
        return bytes;
    }

    /// <summary>
    /// What is there without waiting for more, which is nothing at the end. Null if there is nothing yet. Bytes that were read ahead come first.
    /// </summary>
    public byte[] ReadNow(long count)
    {
        using (Hold(reading))
        {
            if (TranslatesBytes)
                return ReadTranslated(count, false);
            CheckReadsBytes();
            if (raw.Count > 0 || count == 0)
                return raw.Take((int)Math.Min(count, raw.Count));
            if (inner is not UnixStream unix)
                throw RT.NotHere("read_nonblock");
            // programs ask for far more than there is, such as 256 KB for each request that io-stream reads
            int most = (int)Math.Min(count, 1 << 20);
            var room = System.Buffers.ArrayPool<byte>.Shared.Rent(most);
            try
            {
                int n = unix.ReadNow(room.AsSpan(0, most));
                return n < 0 ? null : room.AsSpan(0, n).ToArray();
            }
            catch (IOException e)
            {
                throw Failed(e, "io_read_nonblock");
            }
            finally
            {
                System.Buffers.ArrayPool<byte>.Shared.Return(room);
            }
        }
    }

    /// <summary>Whether there is something to read that the system does not know of any more.</summary>
    public bool HasUnread => raw.Count > 0 || text.Count > 0 || lastWasCr;

    /// <summary>The next byte, or -1.</summary>
    public int NextByte()
    {
        using (Hold(reading))
        {
            if (ReadsReturns)
            {
                CheckReads();
                return text.Count > 0 || MoreText() ? text.B[text.Start++] : -1;
            }
            CheckReadsBytes();
            while (raw.Count == 0)
            {
                if (!MoreRaw())
                    return -1;
                CheckReadsBytes();
            }
            if (Ends != LineEnds.Same && raw.B[raw.Start] is (byte)'\r' or EndMark && TranslatesBytes)
                return TakeTranslated(1) is [var one] ? one : -1;
            return raw.B[raw.Start++];
        }
    }

    /// <summary>The next character, or null.</summary>
    public RString NextChar()
    {
        using (Hold(reading))
        {
            CheckReads();
            var input = Input;
            var enc = ReadEncoding;
            bool cut = false;
            while (input.Count == 0 || (cut = enc.IsCut(input.B, input.Start, input.End)))
                if (!More())
                    break;
            if (input.Count == 0)
                return null;
            return Text(input.Take(cut && !Converts ? input.Count : enc.Len(input.B, input.Start, input.End, out _)));
        }
    }

    public bool AtEnd()
    {
        using (Hold(reading))
        {
            CheckReads();
            return text.Count == 0 && !lastWasCr && (raw.Count == 0 && !MoreRaw() || AtEndMark);
        }
    }

    // How far a method that a scheduler lets wait has looked for the end of the line. Null after anybody else has read
    WouldWait.Attempt searcher;
    int searchedBefore;

    /// <summary>The next line, or null. As CRuby's rb_io_getline_0.</summary>
    internal RString NextLine(RT.LineRule rule)
    {
        using (Hold(reading))
        {
            var attempt = WouldWait.Current;
            int searched = attempt != null && searcher == attempt ? searchedBefore : 0;
            CheckReads();
            var enc = ReadEncoding;
            if (rule.Limit == 0)
                return Text([]);
            if (rule.Separator == null && rule.Limit < 0)
            {
                var rest = ReadRest();
                if (rest.L == 0)
                    return null;
                Line++;
                return rest;
            }
            bool paragraphs = rule.Separator is { L: 0 };
            byte[] newline = enc.AsciiCompatible ? [(byte)'\n'] : enc.Encode('\n');
            var separator =
                rule.Separator == null ? []
                : paragraphs ? [.. newline, .. newline]
                : enc.AsciiCompatible ? rule.Separator.Sp
                : RT.Transcode(rule.Separator, rule.Separator.Enc, enc, null).Sp;
            if (paragraphs)
                Skip(newline);

            var input = Input;
            int trapped = Trapped;
            while (true)
            {
                if (trapped != Trapped)
                    (searched, trapped) = (0, Trapped);
                var unread = input.Unread;
                int at = separator.IsEmpty ? -1 : FindSeparator(input, separator, searched, enc),
                    end = at < 0 ? int.MaxValue : at + separator.Length;
                if (rule.Limit > 0 && unread.Length >= rule.Limit && end > rule.Limit)
                {
                    // not in the middle of a character
                    int cut = (int)rule.Limit;
                    while (cut < unread.Length && cut < rule.Limit + 16 && enc.CutTail(input.B, input.Start, input.Start + cut) > 0)
                        cut++;
                    if (cut == unread.Length && enc.CutTail(input.B, input.Start, input.End) > 0 && More())
                        continue;
                    var part = Text(input.Take(cut)); // does not count as a line
                    if (paragraphs)
                        SkipAfter(part.Sp, newline);
                    return part;
                }
                if (at >= 0)
                {
                    int length = end;
                    if (rule.Chomp)
                    {
                        length = at;
                        if (!paragraphs && separator.SequenceEqual("\n"u8) && at > 0 && unread[at - 1] == '\r')
                            length--;
                    }
                    var line = Text(input.B.AsSpan(input.Start, length).ToArray());
                    if (paragraphs)
                        SkipAfter(input.Take(end), newline);
                    else
                        input.Start += end;
                    Line++;
                    return line;
                }
                searched = Math.Max(0, unread.Length - separator.Length + 1);
                (searcher, searchedBefore) = (attempt, searched); // for the next run, if this has to wait
                bool more = More();
                searcher = null;
                if (more)
                    continue;
                if (input.Count == 0)
                    return null;
                Line++;
                return Text(input.Take(input.Count));
            }
        }
    }

    /// <summary>Where the separator is, counted from the first unread byte, or -1.</summary>
    static int FindSeparator(Window input, ReadOnlySpan<byte> separator, int from, REnc enc)
    {
        var unread = input.Unread;
        while (unread[from..].IndexOf(separator) is >= 0 and var at)
        {
            at += from;
            if (enc.Kind is REnc.Shape8.Utf8 or REnc.Shape8.Single)
                return at;
            int p = 0;
            while (p < at)
                p += enc.Len(input.B, input.Start + p, input.End, out _);
            if (p == at)
                return at;
            from = at + 1;
        }
        return -1;
    }

    /// <summary>Skips the empty lines after a paragraph, which goes back if a scheduler has to wait for the rest.</summary>
    void SkipAfter(ReadOnlySpan<byte> paragraph, ReadOnlySpan<byte> newline)
    {
        try
        {
            Skip(newline);
        }
        catch (WouldWait)
        {
            Input.PutBack(paragraph);
            throw;
        }
    }

    void Skip(ReadOnlySpan<byte> newline)
    {
        var input = Input;
        while (input.Count >= newline.Length || More())
            if (input.Unread.StartsWith(newline))
                input.Start += newline.Length;
            else if (input.Count >= newline.Length)
                return;
    }

    /// <summary>Makes bytes the next ones to be read.</summary>
    /// <param name="character">Whether they are text, not bytes of the file.</param>
    public void Unread(ReadOnlySpan<byte> bytes, bool character)
    {
        using (Hold(reading))
        {
            character |= ReadsReturns; // all of it is in the same buffer in CRuby
            if (character)
                CheckReads();
            else
                CheckReadsBytes();
            if (character && Converts)
                Unconvert();
            (character ? Input : raw).PutBack(bytes);
        }
    }

    // ---- writing

    /// <summary>Holds the locks for an operation that writes.</summary>
    readonly ref struct Writer
    {
        readonly IoFile file;
        readonly bool both;

        /// <param name="inTurn">Whether this waits for a Fiber that is in the middle of a write.</param>
        public Writer(IoFile file, bool inTurn = true)
        {
            file.CheckWritable();
            this.file = file;
            both = file.Reads && file.Seekable;
            if (both)
                Take(file.reading);
            try
            {
                Take(file.writing);
            }
            catch
            {
                if (both)
                    file.reading.Exit();
                throw;
            }
            try
            {
                if (inTurn)
                    file.AwaitTurn();
                file.CheckWritable();
                if (both)
                    file.Rewind();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            file.writing.Exit();
            if (both)
                file.reading.Exit();
        }
    }

    /// <param name="once">Not more than the system takes at once.</param>
    /// <param name="buffered">Whether the bytes come from the buffer, and go back there if they cannot be written.</param>
    /// <returns>How much was written.</returns>
    int WriteInner(ReadOnlySpan<byte> bytes, string where = "rb_sys_fail_on_write", bool once = false, bool buffered = false)
    {
        int n = bytes.Length;
        var attempt = WouldWait.Current;
        if (attempt != null && sink is not StandardStream && (attempt.Writes || attempt.GoesLast(this, turns))) // a StandardStream looks itself
        {
            attempt.Leave(this, bytes, buffered);
            return n;
        }
        var to = sink; // the handler of a signal may call close_write meanwhile
        Volatile.Write(ref writeWaits, true);
        try
        {
            if (once && to is UnixStream unix)
                n = unix.WriteOnce(bytes);
            // except on Windows the system finds the end itself, also if others write there
            else if (!AppendsLast || !OperatingSystem.IsWindows())
                to.Write(bytes);
            else
                lock (unwritten)
                {
                    to.Seek(0, SeekOrigin.End);
                    to.Write(bytes);
                }
        }
        catch (WouldWait) when (to is UnixStream { Written: var written } && !(once && written == 0))
        {
            attempt.Leave(this, bytes[written..], buffered);
        }
        catch (TimeoutException)
        {
            throw TimedOut();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw Failed(e, where);
        }
        finally
        {
            Volatile.Write(ref writeWaits, false);
        }
        if (closed || sink != to || to is UnixStream { Woken: true })
        {
            pending = 0; // or Close would wait for the same
            throw ClosedElsewhere();
        }
        return n;
    }

    MutexObj IWrites.Turns => MutexObj.OfTurns(ref turns);

    MutexObj turns;

    /// <summary>See MutexObj.AwaitTurn. The caller has the lock on writing.</summary>
    void AwaitTurn()
    {
        if (turns != null)
            MutexObj.AwaitTurn(turns, writing.Exit, () => Take(writing));
    }

    int IWrites.WriteSome(ReadOnlySpan<byte> bytes)
    {
        CheckOpen();
        using (Hold(writing))
        {
            CheckOpen();
            var to = sink;
            int n = bytes.Length;
            Volatile.Write(ref writeWaits, true);
            try
            {
                to.Write(bytes);
            }
            catch (WouldWait) when (to is UnixStream { Written: var written })
            {
                n = written;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw Failed(e, "rb_sys_fail_on_write");
            }
            finally
            {
                Volatile.Write(ref writeWaits, false);
            }
            return closed || sink != to || to is UnixStream { Woken: true } ? throw ClosedElsewhere() : n;
        }
    }

    Exception IWrites.Failed(IOException e) => Failed(e, "rb_sys_fail_on_write");

    void IWrites.Finish(WouldWait.Rest rest)
    {
        var unwritten = rest.TakeBuffered();
        if (unwritten.Length == 0)
            return;
        using (Hold(writing))
        {
            if (IsClosed)
                return;
            if (output == null)
                Remember();
            byte[] all = [.. unwritten, .. output.AsSpan(0, pending)];
            pending = all.Length;
            Array.Resize(ref all, Math.Max(BufferSize, pending));
            output = all;
        }
    }

    void WritePending(string where = "rb_sys_fail_on_write")
    {
        if (pending == 0)
            return;
        // the handler of a signal may write here, too, meanwhile: that needs a buffer of its own
        var (bytes, count) = (output, pending);
        (output, pending) = (null, 0);
        var to = sink;
        try
        {
            WriteInner(bytes.AsSpan(0, count), where, buffered: true);
        }
        catch when (!closed && sink == to && to is not UnixStream { Woken: true })
        {
            // the rest stays for the next attempt
            int done = to is UnixStream unix ? Math.Min(unix.Written, count) : 0;
            bytes = [.. bytes.AsSpan(done, count - done), .. output.AsSpan(0, pending)];
            pending = bytes.Length;
            Array.Resize(ref bytes, Math.Max(BufferSize, pending));
            output = bytes;
            throw;
        }
        output ??= bytes;
    }

    void Remember()
    {
        lock (unwritten)
            unwritten.Add(self);
    }

    void Forget()
    {
        lock (unwritten)
            unwritten.Remove(self);
    }

    /// <summary>Makes the position of the system that of the program, for others who use the same open file.</summary>
    public void Settle()
    {
        FlushOutput();
        if (Reads && Seekable)
            using (Hold(reading))
            {
                CheckOpen();
                Rewind();
            }
    }

    /// <summary>Fails if this cannot be written. What was read ahead may change, so it is forgotten.</summary>
    public void StartWriting()
    {
        using var writer = new Writer(this);
    }

    internal void Reencode(REnc enc, REnc outside, RHash conversion, bool universal, LineEnds ends)
    {
        using (Hold(reading))
            using (Hold(writing))
            {
                if (Ends != LineEnds.Same && (text.Count > 0 || lastWasCr))
                    Unconvert();
                (Enc, Outside, Conversion) = (enc, outside, conversion);
                marksOrder = false;
                if (OperatingSystem.IsWindows())
                    EndLinesWith(ends);
                else
                    Universal = universal;
            }
    }

    /// <summary>Skips a byte order mark, and returns the encoding that it stands for, or null.</summary>
    public REnc SkipMark()
    {
        using (Hold(reading))
        {
            CheckReadsBytes();
            while (raw.Count < 4 && (raw.Count == 0 || raw.B[raw.Start] is 0xEF or 0xFE or 0xFF or 0) && MoreRaw()) { }
            var (enc, length) = RT.ByteOrderMark(raw.Unread);
            raw.Start += length;
            return enc;
        }
    }

    /// <summary>Forgets what was read ahead and goes back to where the program is.</summary>
    void Rewind()
    {
        if (text.Count > 0 || lastWasCr)
            Unconvert();
        if (raw.Count > 0 && Seekable)
        {
            // ungetc and ungetbyte can put more in front than there is before this place. It is gone then, as in CRuby
            long at = Try("io_unread", () => inner.Position);
            if (at >= raw.Count)
                Try("io_unread", () => inner.Seek(-raw.Count, SeekOrigin.Current));
            raw.Clear();
        }
    }

    bool? screen;

    /// <summary>Whether this is a terminal. What is written to one appears at once, as in CRuby.</summary>
    bool IsScreen => screen ??= !Seekable && sink is UnixStream unix && SystemCalls.IsTerminal(unix.Handle);

    /// <summary>Writes in one piece, so that threads and processes do not mix theirs.</summary>
    void WriteLocked(ReadOnlySpan<RString> parts)
    {
        long total = 0;
        foreach (var part in parts)
            total += part.L;
        if (!Sync && total <= BufferSize && !IsScreen)
        {
            if (output == null)
            {
                output = new byte[BufferSize];
                Remember();
            }
            if (pending + total > BufferSize)
                WritePending();
            foreach (var part in parts)
            {
                part.Sp.CopyTo(output.AsSpan(pending));
                pending += part.L;
            }
            return;
        }
        WritePending();
        if (parts.Length == 1 || total > Array.MaxLength)
        {
            foreach (var part in parts)
                WriteInner(part.Sp);
            return;
        }
        var all = ArrayPool<byte>.Shared.Rent((int)total);
        try
        {
            int n = 0;
            foreach (var part in parts)
            {
                part.Sp.CopyTo(all.AsSpan(n));
                n += part.L;
            }
            WriteInner(all.AsSpan(0, n));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(all);
        }
    }

    public override void Write(ReadOnlySpan<byte> bytes)
    {
        using var writer = new Writer(this);
        WriteLocked([new RString(bytes.ToArray())]);
    }

    /// <summary>Something was written in UTF-16 or UTF-32 since the encoding was set, so the byte order mark is there.</summary>
    bool marksOrder;

    /// <summary>The bytes that stand for a string in this file.</summary>
    RString Encoded(RString s)
    {
        var enc = Duplex ? null : Outside ?? Enc; // the encodings of a popen are for reading, as in CRuby
        bool other = enc != null && enc != REnc.Binary && s.Enc != enc && !(s.Ascii && enc.AsciiCompatible);
        if (enc != null && !enc.AsciiCompatible && enc.Name is "UTF-16" or "UTF-32" && s.L > 0)
        { // the byte order mark comes only once
            var to = marksOrder ? REnc.Named(enc.Name + "BE") : enc;
            var text = to == s.Enc ? s : RT.Transcode(s, s.Enc, to, writeConversion);
            marksOrder |= text.L > 0;
            return text;
        }
        // the options may also change newlines
        return other || Conversion != null ? RT.Transcode(s, s.Enc, other ? enc : s.Enc, writeConversion) : s;
    }

    /// <summary>The options without some line ends: universal ones are only for reading, and the others only for writing.</summary>
    static RHash Without(RHash options, params string[] kinds)
    {
        bool Is(string name) =>
            options.Try(RSymbol.Get(name), out var v)
            && (name == "newline" ? v.O is RSymbol ends && kinds.Contains(ends.Name) : kinds.Contains(name.Replace("_newline", "")));
        if (options == null || !RT.OpenMode.Conversions.Any(Is))
            return options;
        RHash others = null;
        foreach (var name in RT.OpenMode.Conversions)
            if (!Is(name) && options.Try(RSymbol.Get(name), out var v))
                (others ??= new()).Set(RSymbol.Get(name), v);
        return others;
    }

    /// <summary>Text as the file gets it on Windows.</summary>
    /// <param name="n">What the program is told is written.</param>
    RString WithLineEnds(RString s, ref long n)
    {
        bool encodes = !Duplex && Encodes;
        if (encodes && sink is UnixStream)
            BinaryDescriptor = true; // CRuby has converted it itself, and that goes on for what is written as it is
        if (encodes ? Binary || (Ends & LineEnds.Returns) == 0 || sink is StandardStream { Returns: true } : !WritesReturns)
        {
            n += s.L;
            return s;
        }
        if (!encodes && !s.Enc.AsciiCompatible)
            throw RT.Err(RT.CArgumentError, "ASCII incompatible string written for text mode IO without encoding conversion: " + s.Enc.Name);
        int before = s.L;
        if (s.Sp.Contains((byte)'\n'))
            s = new RString(RT.WithReturns(s.Sp, s.Enc)) { Enc = s.Enc };
        n += encodes ? s.L : before;
        return s;
    }

    /// <summary>Writes strings in one piece, so that threads do not mix theirs. Returns the number of bytes.</summary>
    public long WriteText(ReadOnlySpan<RString> parts, bool newline = false)
    {
        bool some = newline;
        foreach (var part in parts)
            some |= part.L > 0;
        if (!some)
            return 0; // also if this is closed, as in CRuby
        using var writer = new Writer(this);
        var all = new RString[parts.Length + (newline ? 1 : 0)];
        long n = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            try
            {
                all[i] = Encoded(parts[i]);
                if (OperatingSystem.IsWindows())
                    all[i] = WithLineEnds(all[i], ref n);
                else
                    n += all[i].L;
            }
            catch (RubyError)
            {
                WriteLocked(all.AsSpan(0, i)); // as CRuby
                throw;
            }
        }
        if (newline)
        {
            all[^1] = Encoded(lineEnd);
            long ignored = 0;
            if (OperatingSystem.IsWindows())
                all[^1] = WithLineEnds(all[^1], ref ignored);
        }
        WriteLocked(all);
        return n;
    }

    static readonly RString lineEnd = new("\n");

    /// <summary>Writes without the buffer. Returns how much was written.</summary>
    public int WriteNow(ReadOnlySpan<byte> bytes)
    {
        using var writer = new Writer(this);
        if (WritesReturns)
        {
            WriteInner(RT.WithReturns(bytes, REnc.Utf8), "rb_io_syswrite");
            return bytes.Length;
        }
        return WriteInner(bytes, "rb_io_syswrite", true);
    }

    /// <summary>Writes as much as there is room for, without waiting. -1 if there is none.</summary>
    public int WriteAtOnce(ReadOnlySpan<byte> bytes)
    {
        using var writer = new Writer(this, false);
        WritePending();
        if (WritesReturns)
        {
            WriteInner(RT.WithReturns(bytes, REnc.Utf8));
            return bytes.Length;
        }
        if (sink is not UnixStream unix)
        {
            WriteInner(bytes);
            return bytes.Length;
        }
        try
        {
            return unix.WriteNow(bytes);
        }
        catch (IOException e)
        {
            throw Failed(e, "io_write_nonblock");
        }
    }

    /// <summary>Like CRuby's, this also gives back what was read ahead.</summary>
    public override void Flush() => Settle();

    public void FlushOutput()
    {
        CheckOpen();
        if (Volatile.Read(ref pending) > 0)
            using (Hold(writing))
            {
                AwaitTurn();
                WritePending();
            }
        if (sink is StandardStream standard)
            standard.Flush(); // which has a buffer of its own
    }

    /// <summary>For when nobody can handle a failure.</summary>
    void TryFlush()
    {
        if (!writing.TryEnter(TimeSpan.FromSeconds(1)))
            return;
        try
        {
            if (!closed && pending > 0)
                sink.Write(output.AsSpan(0, pending));
        }
        catch (Exception) { }
        finally
        {
            pending = 0;
            Forget();
            writing.Exit();
        }
    }

    /// <summary>Writes what is left in the files that the program did not close, before it ends.</summary>
    public static void FlushAll()
    {
        WeakReference<IoFile>[] files;
        lock (unwritten)
            files = [.. unwritten];
        foreach (var file in files)
            if (file.TryGetTarget(out var open))
                open.TryFlush();
    }

    // ---- the position

    /// <summary>The position of the next byte that the program reads or writes.</summary>
    public override long Position
    {
        get
        {
            FlushOutput();
            if (!Seekable)
                return Try("rb_io_tell", () => inner.Seek(0, SeekOrigin.Current)); // fails, without waiting for one who reads
            using (Hold(reading))
            {
                CheckOpen();
                int rest = 0;
                if ((text.Count > 0 || lastWasCr) && text.Count <= made)
                {
                    int at = DropOrigin();
                    rest = origin.End - at;
                    if (at > origin.Start && Unconvert()) // continue with a whole character
                        rest = 0;
                }
                else if (text.Count > 0 && ReadsReturns) // from ungetc
                    rest = origin.End - DropOrigin() + (int)(text.Count - made);
                return Try("rb_io_tell", () => inner.Seek(0, SeekOrigin.Current)) - raw.Count - rest;
            }
        }
        set => Seek(value, SeekOrigin.Begin);
    }

    public override long Seek(long offset, SeekOrigin from) => Seek(offset, from, "rb_io_seek");

    /// <param name="where">The function of CRuby for the error message.</param>
    public long Seek(long offset, SeekOrigin from, string where)
    {
        FlushOutput();
        if (!Seekable)
            return Try(where, () => inner.Seek(offset, from));
        using (Hold(reading))
        {
            CheckOpen();
            if (text.Count > 0 || lastWasCr)
                Unconvert();
            if (from == SeekOrigin.Current)
                offset -= raw.Count;
            long position = Try(where, () => inner.Seek(offset, from));
            searcher = null;
            raw.Clear();
            text.Clear();
            lastWasCr = false;
            return position;
        }
    }

    /// <summary>Moves the position of the system, without regard to the buffers.</summary>
    public long SeekNow(long offset, SeekOrigin from)
    {
        using (Hold(reading))
        {
            CheckOpen();
            if (raw.Count > 0 || text.Count > 0)
                throw RT.IoError("sysseek for buffered IO");
            return Try("rb_io_sysseek", () => inner.Seek(offset, from));
        }
    }

    public override long Length
    {
        get
        {
            FlushOutput();
            return Seekable ? Try("rb_file_size", () => inner.Length) : 0;
        }
    }

    public override void SetLength(long value)
    {
        using var writer = new Writer(this);
        WritePending();
        Try("rb_file_truncate", () =>
        {
            inner.SetLength(value);
            return 0;
        });
    }

    // ---- the rest of Stream

    public override bool CanRead => Reads && !IsClosed;
    public override bool CanWrite => Writes && !IsClosed;
    public override bool CanSeek => !IsClosed && Seekable;

    public override int Read(byte[] buffer, int offset, int count)
    {
        var bytes = ReadSome(count, false);
        bytes.CopyTo(buffer, offset);
        return bytes.Length;
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void WriteByte(byte value) => Write([value]);
}
