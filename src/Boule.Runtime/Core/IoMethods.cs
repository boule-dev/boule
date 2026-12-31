using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>IO and File objects, except for what takes a block, which is in prelude.rb.</summary>
public static partial class RT
{
    static bool IsTerminal(int number) => SystemCalls.IsTerminal(new(number, false));

    // the operations of File#flock
    internal const int LockShared = 1,
        LockExclusive = 2,
        LockNoWait = 4,
        Unlock = 8;

    internal static RClass CIO;

    static long lastLineNumber; // $.

    /// <summary>Set once C has an rb_io_t that it fills in itself: opens the IO if the number of its file is there by now.</summary>
    internal static Action<IoObj> OpenedByC;

    static IoObj IoOf(Value v)
    {
        var io = (IoObj)v.O;
        if (io.Stream == null)
            OpenedByC?.Invoke(io);
        return io.Stream != null ? io : throw IoError("uninitialized stream");
    }

    /// <summary>The file behind an IO. For standard output and error it is made on the spot, and has to be kept if it is changed.</summary>
    static IoFile FileOf(Value v)
    {
        if (v.O.Frozen)
            Fz(v.O); // as in CRuby, that prevents reading, too
        return AnyFileOf(v);
    }

    /// <summary>The same for the few methods that a frozen IO still has.</summary>
    static IoFile AnyFileOf(Value v)
    {
        var stream = IoOf(v).Stream;
        return stream as IoFile ?? new IoFile(stream, ((StandardStream)stream).Name) { Sync = true, Ends = OperatingSystem.IsWindows() ? LineEnds.Returns : LineEnds.Same };
    }

    /// <summary>For C: writes the bytes as they are, whatever encoding and line ends the IO has.</summary>
    internal static void WriteBytes(Value v, ReadOnlySpan<byte> bytes) => FileOf(v).Write(bytes);

    /// <summary>For C: raises an error if an IO is closed, or not open for what is about to be done.</summary>
    internal static void CheckFile(Value v, bool reads, bool writes)
    {
        var file = FileOf(v);
        file.CheckOpen();
        if (reads)
            file.CheckReadable();
        if (writes)
            file.CheckWritable();
    }

    /// <summary>For C: the number of the file (-1 if it is closed, -2 before initialize), the mode in CRuby's FMODE_x, the process of popen and the line.</summary>
    internal static (int Number, int Mode, int Process, int Line) StateOf(Value v)
    {
        const int binary = 4,
            sync = 8,
            terminal = 0x10,
            duplex = 0x20,
            append = 0x40,
            create = 0x80,
            truncate = 0x800;
        if (((IoObj)v.O).Stream == null)
            return (-2, 0, 0, 0);
        var file = FileOf(v);
        // A popen for both is two files for C: see WriterOf
        bool two = file.Duplex && file.Reads && file.Writes;
        int mode = (file.Reads ? 1 : 0) | (file.Writes && !two ? 2 : 0) | (file.Binary ? binary : 0) | (file.Sync ? sync : 0);
        if (file.Duplex || file.Child != 0 || file.IsWriter || CObject.K.TryGetValue("BasicSocket", out var socket) && v.O.Class.Is((RClass)socket.O))
            mode |= duplex;
        if ((file.Flags & Append) != 0)
            mode |= append;
        if ((file.Flags & Create) != 0)
            mode |= create;
        if ((file.Flags & Truncate) != 0)
            mode |= truncate;
        if (file.IsClosed)
            return (-1, mode, 0, file.Line);
        if (WithHandle(file, SystemCalls.IsTerminal))
            mode |= terminal | duplex;
        return (HandleOf(file).Number, mode, file.Child, file.Line);
    }

    /// <summary>For C: the file of an IO, if it has one of its own and not a standard stream.</summary>
    internal static IoFile OwnFileOf(Value v) => IoOf(v).Stream as IoFile;

    /// <summary>For C: the IO that writes, which is another one for a popen that also reads.</summary>
    internal static Value WriterOf(Value v)
    {
        var file = OpenFileOf((IoObj)v.O);
        if (!file.Duplex || !file.Reads || !file.Writes || file.Inner == file.Sink)
            return v;
        file.Flush(); // what Ruby has written comes first
        if (file.WriterOfC == null)
        {
            var number = new Descriptor(HandleOf(file.Sink).Number, false);
            file.WriterOfC = new(v.O.Class.Real(), new IoFile(new UnixStream(number, FileAccess.Write), file.Path) { AutoClose = false, Sync = true, Flags = WriteOnly, WritesFor = file, IsWriter = true });
        }
        return file.WriterOfC;
    }

    internal static Value PathOf(Value v) => ((IoObj)v.O).Stream is null || FileOf(v).Path is not { } path ? Nil : new RString(path) { Enc = FileOf(v).PathEncoding };

    static void Keep(Value v, IoFile file)
    {
        ((IoObj)v.O).Stream = file;
        if (file.Inner is StandardStream standard)
            standard.Returns = false; // the file knows better
        stdout = OutputOf(stdout.Object);
    }

    internal static IoFile OpenFileOf(Value v)
    {
        if (v.O.Frozen)
            Fz(v.O);
        return AnyOpenFileOf(v);
    }

    static IoFile AnyOpenFileOf(Value v)
    {
        var file = AnyFileOf(v);
        file.CheckOpen();
        return file;
    }

    /// <summary>The descriptor of an IO that is a file or a pipe.</summary>
    static Descriptor HandleOf(IoFile file) => HandleOf(file.Inner);

    internal static Descriptor HandleOf(Stream stream) =>
        stream switch
        {
            UnixStream unix => unix.Handle,
            StandardStream to => new Descriptor(to == Out ? 1 : 2, false),
            _ => throw NotHere("this operation on a standard stream"),
        };

    /// <summary>Uses the descriptor of an IO without its locks. If another thread closes the IO, the descriptor stays until this is done.</summary>
    internal static T WithHandle<T>(IoFile file, Func<Descriptor, T> use)
    {
        try
        {
            var handle = HandleOf(file);
            return Held(handle, _ => use(handle));
        }
        finally
        {
            GC.KeepAlive(file); // its finalizer closes a socket
        }
    }

    /// <summary>Uses the number of a descriptor, which no other file gets until this is done.</summary>
    internal static T Held<T>(Descriptor handle, Func<int, T> use)
    {
        bool held = false;
        try
        {
            handle.DangerousAddRef(ref held);
            return use(handle.Number);
        }
        catch (ObjectDisposedException)
        {
            throw IoFile.ClosedElsewhere();
        }
        finally
        {
            if (held)
                handle.DangerousRelease();
        }
    }

    internal static RubyError NotHere(string name) => Err(CNotImpl, $"{name}() function is unimplemented on this machine");

    /// <summary>The start of rb_io_ext_int_to_encs in CRuby: the values for IoFile.Enc and Outside.</summary>
    static (REnc Enc, REnc Outside) EncodingsFor(REnc external, REnc wanted, bool marked = false)
    {
        var known = external ?? DefaultExternal;
        wanted = known == REnc.Binary ? null : wanted ?? DefaultInternal;
        return wanted == null || !marked && wanted == known
            ? (external == null && wanted != known ? null : known, null)
            : (wanted, known);
    }

    /// <summary>What IO.copy_stream reads from or writes to: an IO, or the file with that name; null for other objects.</summary>
    /// <returns>Also whether it was opened here.</returns>
    static (IoObj Io, bool Opened) CopyEnd(Value v, int flags)
    {
        if (v.O is IoObj given)
            return (given, false);
        if (v.O is not RString && !Responds(v, "to_path"))
            return (null, false);
        if (v.O is not RString && TryConvert<IoObj>(v, "to_io", "IO")?.O is IoObj io)
            return (io, false);
        var path = ToPath(v, out var encoding, shown: true);
        var file = new IoFile(OpenFile(path, flags | NoControllingTerminal, DefaultPermissions), path) { PathEncoding = encoding };
        return (new IoObj((RClass)CObject.K["File"].O, file), true);
    }

    static void CheckNewlines(bool reads, bool binary, REnc enc, REnc outside)
    {
        if (reads && !binary && outside == null && !(enc ?? DefaultExternal).AsciiCompatible)
            throw Err(CArgumentError, "ASCII incompatible encoding needs binmode");
    }

    static void MakeBinary(Value io)
    {
        var file = OpenFileOf(io);
        file.Reencode(REnc.Binary, null, null, false, LineEnds.Same);
        file.Binary = true;
        Keep(io, file);
    }

    static IoFile OpenIo(string path, OpenMode mode, int flags, int permissions)
    {
        bool reads = (flags & WriteOnly) == 0;
        var (enc, outside) = EncodingsFor(mode.External, mode.Internal, mode.Marked);
        CheckNewlines(reads, mode.Binary, enc, outside);
        const int temporary = 0x400000; // the bit of TMPFILE that DIRECTORY does not have: a file without a name
        var name = OperatingSystem.IsLinux() && (flags & temporary) != 0 ? null : path;
        return Prepare(new IoFile(OpenFile(path, flags, permissions), name) { AppendsLast = (flags & Append) != 0, Flags = flags }, mode, enc, outside);
    }

    static IoFile Prepare(IoFile file, OpenMode mode, REnc enc, REnc outside)
    {
        (file.Enc, file.Outside, file.Binary, file.Universal, file.Conversion) = (enc, outside, mode.Binary, mode.Universal && file.Reads, mode.Conversion);
        if (OperatingSystem.IsWindows())
            file.EndLinesWith(mode.Ends(file.Reads, file.Writes, outside != null));
        if (mode.Marked && file.Reads)
            EncodeByMark(file);
        return file;
    }

    /// <summary>Skips a byte order mark and uses the encoding that it stands for.</summary>
    static REnc EncodeByMark(IoFile file)
    {
        var found = file.SkipMark();
        if (found == null)
            file.Outside = null;
        else
        {
            SetEncodings(file, found, file.Outside == null ? null : file.Enc);
            CheckNewlines(true, file.Binary, file.Enc, file.Outside);
        }
        return found;
    }

    /// <param name="wanted">What the program wants to read, or null for the same.</param>
    static void SetEncodings(IoFile file, REnc external, REnc wanted)
    {
        if (wanted == null)
            (file.Enc, file.Outside) = EncodingsFor(external, null);
        else
            (file.Enc, file.Outside) =
                external == REnc.Binary ? (external, null)
                : wanted == external ? (wanted, null)
                : (wanted, external);
    }

    static void InitializeIo(IoObj io, Value[] a, bool file)
    {
        if (file && io.Stream != null)
            throw Err(CRuntimeError, "reinitializing File");
        var options = Keywords(ref a);
        CheckCount(a, 1, file ? 3 : 2);
        var givenMode = a.Length > 1 ? a[1] : Nil;
        var permissions = a.Length > 2 ? a[2] : Nil;
        if (!file || a.Length < 3 && (IsI(a[0]) || a[0].O is RObject and not RClass && Responds(a[0], "to_int")))
        {
            io.Stream = OpenDescriptor(ToLong(a[0]), OpenMode.Of(options, givenMode), options);
            return;
        }
        var path = ToPath(a[0], out var encoding, shown: true);
        var mode = OpenMode.Of(options, givenMode);
        if (options != null && options.Try(RSymbol.Get("perm"), out var given) && !given.IsNil)
            permissions = permissions.IsNil ? given : throw Err(CArgumentError, "perm specified twice");
        var opened = OpenIo(path, mode, mode.FlagsOr(0), permissions.IsNil ? DefaultPermissions : (int)ToLong(permissions));
        opened.PathEncoding = encoding;
        io.Stream = opened;
    }

    /// <summary>IO.new, which is for file descriptors that exist.</summary>
    static IoFile OpenDescriptor(long number, OpenMode mode, RHash options)
    {
        const int getFlags = 3;
        int open = number is < 0 or > int.MaxValue ? -1 : SystemCalls.Control((int)number, getFlags, 0);
        if (open < 0)
            throw SystemError(9, ""); // EBADF
        (bool Reads, bool Writes) Access(int flags) => ((flags & WriteOnly) == 0, (flags & (WriteOnly | ReadWrite)) != 0);
        var has = Access(open);
        var wants = mode.Flags is { } flags ? Access(flags) : has;
        if (wants.Reads && !has.Reads || wants.Writes && !has.Writes)
            throw SystemError(22, ""); // EINVAL
        var (enc, outside) = EncodingsFor(mode.External, mode.Internal, mode.Marked);
        CheckNewlines(wants.Reads, mode.Binary, enc, outside);
        var path = options != null && options.Try(RSymbol.Get("path"), out var given) && !given.IsNil ? ToStr(given).ToString() : null;
        var access = !wants.Writes ? FileAccess.Read : wants.Reads ? FileAccess.ReadWrite : FileAccess.Write;
        bool closes = options == null || !options.Try(RSymbol.Get("autoclose"), out var auto) || Truthy(auto);
        var handle = new Descriptor((int)number, true);
        var file = new IoFile(OperatingSystem.IsWindows() && NetStream.On(handle) is { } net ? net : new UnixStream(handle, access), path)
        {
            AutoClose = closes && number > 2,
            Flags = mode.Flags ?? open & (WriteOnly | ReadWrite | Append),
        };
        return Prepare(file, mode, enc, outside);
    }

    static IoFile OpenStandardInput()
    {
        var file = new IoFile(new UnixStream(new(0, false), FileAccess.Read), "<STDIN>") { AutoClose = false, BinaryDescriptor = true };
        if (OperatingSystem.IsWindows())
            file.EndLinesWith(LineEnds.Returns | LineEnds.Universal);
        return file;
    }

    /// <summary>On Windows, an IO that reads what is typed and writes to the screen. nil if the program has no console.</summary>
    internal static Value OpenConsole(RClass c)
    {
        int input = WindowsCalls.Open("CONIN$", ReadWrite),
            screen = input < 0 ? -1 : WindowsCalls.Open("CONOUT$", ReadWrite);
        if (screen < 0)
        {
            if (input >= 0)
                WindowsCalls.Close(input);
            return Nil;
        }
        var file = new IoFile(new UnixStream(new(input, true), FileAccess.Read), new UnixStream(new(screen, true), FileAccess.Write), "con$") { Sync = true };
        file.EndLinesWith(LineEnds.Returns);
        return new IoObj(c, file);
    }

    static void CopyIo(IoObj copy, IoObj from)
    {
        var file = OpenFileOf(from);
        if (file.Inner is StandardStream standard)
        {
            standard.Flush();
            copy.Stream = LikeThe(file, CopyHandle(HandleOf(standard)));
            if (copy.Stream is IoFile { } copied)
                copied.Sync = standard.Sync;
            return;
        }
        file.Settle();
        copy.Stream = LikeThe(file, WithHandle(file, handle => CopyHandle(handle)), file.Sink == file.Inner ? null : CopyHandle(HandleOf(file.Sink)));
    }

    static Descriptor CopyHandle(Descriptor handle)
    {
        bool collected = false;
        while (true)
        {
            int number = UnixControl(handle, SystemCalls.DuplicateCloseOnExec, 0);
            if (number >= 0)
                return new(number, true);
            int error = Marshal.GetLastPInvokeError();
            if (!FreeDescriptors(error, ref collected))
                throw SystemError(error, "");
        }
    }

    /// <summary>An IoFile with other descriptors, which is otherwise like the given one.</summary>
    /// <param name="sink">Null, or the second descriptor if the file has two pipes.</param>
    static IoFile LikeThe(IoFile file, Descriptor handle, Descriptor sink = null)
    {
        var access = !file.Writes || sink != null ? FileAccess.Read : file.Reads ? FileAccess.ReadWrite : FileAccess.Write;
        var stream = (file.Inner as UnixStream)?.Like(handle, access) ?? new UnixStream(handle, access);
        return new IoFile(stream, sink == null ? stream : new UnixStream(sink, FileAccess.Write), file.Path)
        {
            PathEncoding = file.PathEncoding,
            Flags = file.Flags,
            Timeout = file.Timeout,
            Patience = Truthy(file.Timeout) ? Interval(file.Timeout) : double.PositiveInfinity,
            Enc = file.Enc,
            Outside = file.Outside,
            Conversion = file.Conversion,
            Universal = file.Universal,
            Binary = file.Binary,
            Ends = file.Ends,
            Sync = file.Sync,
            Line = file.Line,
            AppendsLast = file.AppendsLast,
        };
    }

    // ---- reading

    internal static RubyError AtEnd() => Err((RClass)CObject.K["EOFError"].O, "end of file reached");

    /// <summary>How to cut lines: the arguments of gets, each_line and readlines.</summary>
    internal readonly record struct LineRule(RString Separator, long Limit, bool Chomp, bool Default);

    internal static LineRule LineRuleOf(Value[] a)
    {
        var options = Options(ref a);
        return LineRuleOf(a, options);
    }

    internal static LineRule LineRuleOf(Value[] a, RHash options)
    {
        bool chomp = options != null && options.Try(RSymbol.Get("chomp"), out var c) && Truthy(c);
        if (a.Length > 2)
            throw ArgErr(a.Length, "0..2");
        var separator = GvGet("$/");
        var limit = a.Length > 1 ? a[1] : Nil;
        if (a.Length > 1 || a.Length == 1 && a[0].IsNil)
            separator = a[0];
        else if (a.Length == 1)
            (separator, limit) = TryStr(a[0]) is { } given ? (given, Nil) : (separator, a[0]);
        var s = separator.IsNil ? null : ToStr(separator);
        return new(s, limit.IsNil ? -1 : ToLong(limit), chomp, s is { L: 1 } && s.B[0] == '\n');
    }

    /// <summary>The next line, which also sets $., or nil.</summary>
    static Value LineOf(IoFile file, LineRule rule)
    {
        var line = file.NextLine(rule);
        if (line == null)
            return Nil;
        lastLineNumber = file.Line;
        return line;
    }

    static RArray LinesOf(IoFile file, LineRule rule)
    {
        var attempt = WouldWait.Current;
        var lines = attempt?.Kept as RArray ?? new RArray();
        if (attempt != null)
            attempt.Kept = lines;
        while (LineOf(file, rule) is { IsNil: false } line)
        {
            lines.Push(line);
            attempt?.TookStep();
        }
        return lines;
    }

    /// <param name="a">With keywords, if there are any.</param>
    static LineRule LineRuleFor(string method, Value[] a)
    {
        var options = Keywords(ref a);
        var rule = LineRuleOf(a, options);
        return rule.Limit == 0 ? throw Err(CArgumentError, $"invalid limit: 0 for {method}") : rule;
    }

    static LineRule GetsRule(Value[] a)
    {
        var options = Keywords(ref a);
        return LineRuleOf(a, options);
    }

    /// <summary>What each_line and foreach hold while they yield lines.</summary>
    sealed class LineRuleObj(LineRule rule) : RObject(CObject)
    {
        public readonly LineRule Rule = rule;
    }

    static long CountOf(Value v, string message = null)
    {
        long n = ToLong(v);
        return n >= 0 ? n : throw Err(CArgumentError, message ?? $"negative length {n} given");
    }

    /// <summary>The string that a read method was given for its result, or null.</summary>
    static RString BufferOf(Value[] a, int at)
    {
        if (a.Length <= at || a[at].IsNil)
            return null;
        var buffer = ToStrItself(a[at]);
        Fz(buffer);
        return buffer;
    }

    static RString Into(RString buffer, byte[] bytes)
    {
        if (buffer == null)
            return new RString(bytes) { Enc = REnc.Binary };
        buffer.Set(bytes);
        return buffer;
    }

    /// <param name="length">nil for everything, or an Integer that is not negative.</param>
    static Value ReadIo(IoFile file, Value length, RString buffer)
    {
        if (length.IsNil)
        {
            var all = file.ReadAll();
            if (buffer == null)
                return all;
            buffer.Set(all);
            return buffer;
        }
        long count = length.N;
        var bytes = file.ReadBytes(count);
        var text = Into(buffer, bytes);
        return bytes.Length == 0 && count > 0 ? Nil : text;
    }

    static Value AtEndIfEmpty(RString buffer, byte[] bytes, long count)
    {
        var text = Into(buffer, bytes);
        return bytes.Length == 0 && count > 0 ? throw AtEnd() : text;
    }

    static SeekOrigin Whence(Value[] a, int at)
    {
        if (a.Length <= at)
            return SeekOrigin.Begin;
        return a[at].O is not RSymbol name ? (SeekOrigin)ToLong(a[at]) // the system refuses other numbers
            : name.Name switch
            {
                "SET" => SeekOrigin.Begin,
                "CUR" => SeekOrigin.Current,
                "END" => SeekOrigin.End,
                _ => throw NoConversion(name, "Integer"),
            };
    }

    // ---- methods that open a file by name, use it and close it

    /// <summary>Opens a file for IO.read and the like, whose options are also those of File.open.</summary>
    /// <param name="usual">The flags if the options have none.</param>
    static IoFile OpenFor(Value name, RHash options, int usual, bool binary = false)
    {
        var path = ToPath(name, out _, shown: true);
        Value givenMode = Nil,
            permissions = Nil;
        if (options != null && options.Try(RSymbol.Get("open_args"), out var list))
        {
            var given = ToAry(list).ToArray();
            options = given is [.., { O: RHash }] ? Options(ref given) : null;
            if (given.Length > 2)
                throw ArgErr(given.Length, "0..2");
            givenMode = given.Length > 0 ? given[0] : Nil;
            permissions = given.Length > 1 ? given[1] : Nil;
        }
        var mode = OpenMode.Of(options, givenMode);
        if (permissions.IsNil && options != null && options.Try(RSymbol.Get("perm"), out var perm))
            permissions = perm;
        var file = OpenIo(path, mode, mode.FlagsOr(usual), permissions.IsNil ? DefaultPermissions : (int)ToLong(permissions));
        if (binary)
        {
            (file.Enc, file.Outside, file.Binary) = (REnc.Binary, null, true);
            file.EndLinesWith(LineEnds.Same);
        }
        return file;
    }

    /// <summary>A file, and what a method of IO that opens it does with it.</summary>
    readonly record struct FileJob(IoFile File, Func<Value> Run);

    static FileJob At(IoFile file, long? offset, Func<Value> run)
    {
        if (offset is not { } at)
            return new(file, run);
        try
        {
            file.StopTranslating();
            file.Seek(at, SeekOrigin.Begin);
            return new(file, run);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    static FileJob ReadByName(Value[] a, bool binary)
    {
        var options = Keywords(ref a);
        CheckCount(a, 1, binary ? 3 : 4);
        if (a.Length == 4)
            throw ArgErr(3, "0..2"); // what CRuby says
        long offset = a.Length > 2 && !a[2].IsNil ? ToLong(a[2]) : 0;
        if (offset < 0 && !binary)
            throw Err(CArgumentError, $"negative offset {offset} given");
        var length = a.Length > 1 && !a[1].IsNil ? CountOf(a[1]) : Nil;
        var file = OpenFor(a[0], options, 0, binary);
        return At(file, offset != 0 ? offset : null, () => ReadIo(file, length, null));
    }

    static FileJob WriteByName(Value[] a, bool binary)
    {
        var options = Keywords(ref a);
        CheckCount(a, 2, 3);
        var offset = a.Length > 2 ? a[2] : Nil;
        var file = OpenFor(a[0], options, WriteOnly | Create | (offset.IsNil ? Truncate : 0), binary);
        return At(file, offset.IsNil ? null : ToOffset(offset), () => file.WriteText([StrOf(a[1])]));
    }

    static FileJob LinesByName(Value[] a)
    {
        var options = Keywords(ref a);
        CheckCount(a, 1, 3);
        var rule = LineRuleFor("readlines", options == null ? a[1..] : [.. a[1..], options]);
        var file = OpenFor(a[0], options, 0);
        return new(file, () => LinesOf(file, rule));
    }

    static Value Do(FileJob job)
    {
        using var file = job.File;
        var result = job.Run();
        if (file.Writes)
            file.Close(); // using would do the same, but not report a failure as clearly
        return result;
    }

    /// <summary>After close_read and close_write, for when another thread closed the other direction at the same time.</summary>
    static Value CloseIfDone(Value io, IoFile file)
    {
        Interlocked.MemoryBarrier(); // at least one of the two threads sees what both did
        return file.Reads || file.Writes ? Nil : Send(io, "close");
    }

    static void DefineIo()
    {
        var io = CIO;
        var file = (RClass)CObject.K["File"].O;
        var s1 = Sing(io);
        DK(io, "initialize", (s, b, a) =>
        {
            InitializeIo((IoObj)s.O, a, false);
            return s;
        });
        DK(file, "initialize", (s, b, a) =>
        {
            InitializeIo((IoObj)s.O, a, true);
            return s;
        });
        D1(io, "initialize_copy", (s, a) =>
        {
            CopyIo((IoObj)s.O, a.O as IoObj ?? throw Err(CTypeError, "initialize_copy should take same class object"));
            return s;
        });

        DA(s1, "sysopen", 1, 3, (s, b, a) =>
        {
            var path = ToPath(a[0]);
            var mode = OpenMode.Of(null, a.Length > 1 ? a[1] : Nil);
            var stream = OpenFile(path, mode.FlagsOr(0), a.Length > 2 && !a[2].IsNil ? (int)ToLong(a[2]) : DefaultPermissions);
            if (stream is not UnixStream unix)
            {
                stream.Dispose();
                throw NotHere("sysopen");
            }
            long number = unix.Handle.Number;
            unix.Handle.SetHandleAsInvalid(); // it belongs to the program now
            return number;
        });
        D1(s1, "try_convert", (s, a) => TryConvert<IoObj>(a, "to_io", "IO") ?? Nil);
        DK(s1, "read", (s, b, a) => Do(ReadByName(a, false)));
        DA(s1, "binread", 1, 3, (s, b, a) => Do(ReadByName(a, true)));
        DK(s1, "write", (s, b, a) => Do(WriteByName(a, false)));
        DK(s1, "binwrite", (s, b, a) => Do(WriteByName(a, true)));
        DK(s1, "readlines", (s, b, a) => Do(LinesByName(a)));
        // for foreach: the IO and the rule
        DA(s1, "__copy_ends", 4, 4, (s, b, a) =>
        {
            // a negative number means the same as nil
            static Value Number(Value v) => !v.IsNil && ToOffset(v) is >= 0 and var n ? n : Nil;
            var (length, offset) = (Number(a[2]), Number(a[3]));
            var (from, opened) = CopyEnd(a[0], 0);
            try
            {
                if (from != null)
                    FileOf(from).CheckReadable();
                var (to, openedToo) = CopyEnd(a[1], WriteOnly | Create | Truncate);
                if (to != null)
                {
                    FileOf(to).CheckWritable();
                    if (OperatingSystem.IsWindows())
                        MakeBinary(to); // as in CRuby
                }
                return new RArray([from ?? Nil, to ?? Nil, length, offset, opened, openedToo]);
            }
            catch (RubyError) when (opened)
            {
                FileOf(from).Close();
                throw;
            }
        });
        D1(io, "__read_bytes", (s, a) => FileOf(s).ReadSome(ToLong(a), false, true) is { Length: > 0 } bytes ? Into(null, bytes) : throw AtEnd());
        D1(io, "__write_bytes", (s, a) =>
        {
            var f = FileOf(s);
            var bytes = ((RString)a.O).Sp;
            f.Write(bytes);
            f.FlushOutput();
            return (long)bytes.Length;
        });
        DA(s1, "__open_lines", 2, 2, (s, b, a) =>
        {
            var given = ((RArray)a[0].O).ToArray();
            var options = (RHash)a[1].O;
            CheckCount(given, 1, 3);
            options.IsKw = true;
            var rule = LineRuleFor("foreach", [.. given[1..], options]);
            return new RArray([new IoObj((RClass)CObject.K["File"].O, OpenFor(given[0], options.Count > 0 ? options : null, 0)), new LineRuleObj(rule)]);
        });

        // open and closed
        D0(io, "close", s =>
        {
            var self = IoOf(s);
            if (self.Stream is IoFile open)
                CloseIo(open);
            else
            {
                self.Stream.Flush();
                Keep(s, IoFile.Closed(((StandardStream)self.Stream).Name));
            }
            return Nil;
        });
        D0(io, "closed?", s => IoOf(s).Stream is IoFile { IsClosed: true });
        D0(io, "close_read", s =>
        {
            var f = FileOf(s);
            if (f.IsClosed)
                return Nil;
            if (f.Writes && !f.Duplex)
                throw IoError("closing non-duplex IO for reading");
            if (f.Inner == f.Sink)
                return Send(s, "close");
            f.CloseReading();
            return CloseIfDone(s, f);
        });
        D0(io, "close_write", s =>
        {
            var f = FileOf(s);
            if (f.IsClosed)
                return Nil;
            if (f.Reads && !f.Duplex)
                throw IoError("closing non-duplex IO for writing");
            if (f.Inner == f.Sink)
                return Send(s, "close");
            f.CloseWriting();
            return CloseIfDone(s, f);
        });
        D0(io, "autoclose?", s => AnyOpenFileOf(s).AutoClose);
        D1(io, "autoclose=", (s, a) =>
        {
            OpenFileOf(s).AutoClose = Truthy(a);
            return a;
        });
        D0(io, "to_io", s => s);
        D0(io, "pid", s =>
        {
            int process = OpenFileOf(s).Child;
            if (process == 0)
                return Nil;
            LeaveToProgram(process);
            GC.KeepAlive(s.O); // until here it could be taken for lost
            return (long)process;
        });
        D0(io, "fileno", s =>
        {
            var f = AnyOpenFileOf(s);
            return (long)HandleOf(f).Number;
        });
        Also(io, "fileno", "to_i");
        D0(io, "tty?", s =>
        {
            var f = OpenFileOf(s);
            return WithHandle(f, SystemCalls.IsTerminal);
        });
        Also(io, "tty?", "isatty");
        D0(io, "path", s => AnyFileOf(s) is { Path: { } path } file ? AsGiven(path, file.PathEncoding) : Nil);
        Also(io, "path", "to_path");
        D0(io, "inspect", s =>
        {
            if (((IoObj)s.O).Stream == null)
                return V(AnyS(s));
            var f = AnyFileOf(s);
            var what = f.Path ?? (f.IsClosed ? "(closed)" : $"fd {HandleOf(f).Number}");
            var text = new RString($"#<{ClassOf(s).Real().Label}:{what}{(f.IsClosed && f.Path != null ? " (closed)" : "")}>");
            if (text.Ascii)
                text.Enc = REnc.Binary; // as in CRuby
            return text;
        });

        // reading
        DA(io, "read", 0, 2, (s, b, a) =>
        {
            var length = a.Length > 0 && !a[0].IsNil ? CountOf(a[0]) : Nil;
            return ReadIo(FileOf(s), length, BufferOf(a, 1));
        });
        DA(io, "readpartial", 1, 2, (s, b, a) =>
        {
            long count = CountOf(a[0]);
            var buffer = BufferOf(a, 1);
            return AtEndIfEmpty(buffer, FileOf(s).ReadSome(count, false), count);
        });
        DA(io, "sysread", 1, 2, (s, b, a) =>
        {
            long count = CountOf(a[0], "negative string size (or size too big)");
            var buffer = BufferOf(a, 1);
            return count == 0 ? buffer ?? Into(null, []) : AtEndIfEmpty(buffer, FileOf(s).ReadSome(count, true), count);
        });
        DA(io, "pread", 2, 3, (s, b, a) =>
        {
            long count = CountOf(a[0], "negative string size (or size too big)"),
                offset = ToOffset(a[1]);
            var buffer = BufferOf(a, 2);
            if (count == 0)
                return buffer ?? Into(null, []);
            var f = FileOf(s);
            f.CheckReadable();
            var detail = f.Path == null ? "" : "@ rb_io_pread - " + f.Path;
            if (offset < 0)
                throw SystemError(22, detail); // EINVAL
            f.CheckHasPositions(detail);
            f.Inner.Flush(); // the buffer of a standard stream
            var bytes = Files(detail, () => WithHandle(f, handle =>
            {
                // devices and what is in /proc have no size
                long size = FileStatus.Of(handle).Size;
                var part = new byte[size > 0 ? Math.Min(count, Math.Max(0, size - offset)) : Math.Min(count, 1 << 20)];
                int n = (f.Inner as UnixStream ?? new UnixStream(handle, FileAccess.Read)).ReadAt(part, offset);
                return n == part.Length ? part : part[..n];
            }));
            return AtEndIfEmpty(buffer, bytes, count);
        });
        DK(io, "gets", (s, b, a) =>
        {
            var line = LineOf(FileOf(s), GetsRule(a));
            LastLine = line;
            return line;
        });
        DK(io, "readline", (s, b, a) =>
        {
            var line = LineOf(FileOf(s), GetsRule(a));
            LastLine = line;
            return line.IsNil ? throw AtEnd() : line;
        });
        UseMatchOfCaller(io, "gets", "readline");
        DK(io, "readlines", (s, b, a) =>
        {
            var rule = LineRuleFor("readlines", a);
            return LinesOf(FileOf(s), rule);
        });
        // each_line calls this first, so that it fails before it has read anything
        DK(io, "__line_rule", (s, b, a) =>
        {
            FileOf(s).CheckReadable();
            return new LineRuleObj(LineRuleFor("each_line", a));
        });
        D1(io, "__next_line", (s, a) => LineOf(FileOf(s), ((LineRuleObj)a.O).Rule));
        D0(io, "getc", s => FileOf(s).NextChar() is { } x ? x : Nil);
        D0(io, "readchar", s => FileOf(s).NextChar() is { } x ? x : throw AtEnd());
        D0(io, "getbyte", s => FileOf(s).NextByte() is >= 0 and var x ? (long)x : Nil);
        D0(io, "readbyte", s => FileOf(s).NextByte() is >= 0 and var x ? (long)x : throw AtEnd());
        D1(io, "ungetc", (s, a) =>
        {
            var f = FileOf(s);
            f.CheckReadable();
            var bytes = IsI(a)
                ? f.ReadEncoding.Encode((long)BI(a)) ?? throw Err(CRangeError, $"invalid codepoint 0x{(uint)(BI(a) & uint.MaxValue):X} in {f.ReadEncoding.Name}")
                : ToStr(a).Sp.ToArray();
            f.Unread(bytes, true);
            return Nil;
        });
        D1(io, "ungetbyte", (s, a) =>
        {
            var f = FileOf(s);
            f.CheckReadable();
            if (IsI(a))
                f.Unread([(byte)(long)(BI(a) & 255)], false);
            else if (!a.IsNil)
                f.Unread(ToStr(a).Sp.ToArray(), false);
            return Nil;
        });
        D0(io, "eof?", s => FileOf(s).AtEnd());
        Also(io, "eof?", "eof");
        D0(io, "lineno", s =>
        {
            var f = FileOf(s);
            f.CheckReadable();
            return (long)f.Line;
        });
        D1(io, "lineno=", (s, a) =>
        {
            var f = FileOf(s);
            f.CheckReadable();
            long line = ToLong(a);
            f.Line = (int)line == line ? (int)line
                : throw Err(CRangeError, $"integer {line} too {(line < 0 ? "small" : "big")} to convert to 'int'");
            return a;
        });

        // writing; the rest is in StandardStreams.cs
        D1(io, "syswrite", (s, a) =>
        {
            var text = StrOf(a);
            var f = FileOf(s);
            f.CheckWritable();
            if (f.HasUnwritten)
                Warn("syswrite for buffered IO");
            return (long)f.WriteNow(text.Sp);
        });
        DA(io, "pwrite", 2, 2, (s, b, a) =>
        {
            var text = StrOf(a[0]);
            long offset = ToOffset(a[1]);
            var f = FileOf(s);
            f.StartWriting();
            var detail = f.Path == null ? "" : "@ rb_io_pwrite - " + f.Path;
            if (offset < 0)
                throw SystemError(22, detail); // EINVAL
            f.CheckHasPositions(detail);
            Files(detail, () => WithHandle(f, handle =>
            {
                unsafe
                {
                    fixed (byte* at = text.Sp)
                        if (UnixStream.TransferAt(handle, at, (nuint)text.L, (nuint)text.L, offset, true) is < 0 and var error)
                            throw new IOException(null, (int)-error);
                }
                return 0;
            }));
            return (long)text.L;
        });
        foreach (var n in new[] { "fsync", "fdatasync" })
            D0(io, n, s =>
            {
                var f = FileOf(s);
                f.FlushOutput();
                Files(f.Path == null ? "" : $"@ rb_io_{n} - {f.Path}", () => WithHandle(f, handle =>
                {
                    int error = SystemCalls.Sync(handle) == 0 ? 0 : Marshal.GetLastPInvokeError();
                    return error == 0 ? 0 : throw new IOException(null, error);
                }));
                return 0L;
            });

        // the position
        D0(io, "pos", s => FileOf(s).Position);
        Also(io, "pos", "tell");
        D1(io, "pos=", (s, a) => FileOf(s).Seek(ToOffset(a), SeekOrigin.Begin, "rb_io_set_pos"));
        DA(io, "seek", 1, 2, (s, b, a) =>
        {
            var from = Whence(a, 1);
            FileOf(s).Seek(ToOffset(a[0]), from);
            return 0L;
        });
        D0(io, "rewind", s =>
        {
            var f = FileOf(s);
            f.Seek(0, SeekOrigin.Begin, "rb_io_rewind");
            f.Line = 0;
            return 0L;
        });
        DA(io, "sysseek", 1, 2, (s, b, a) =>
        {
            var from = Whence(a, 1);
            long offset = ToOffset(a[0]);
            var f = FileOf(s);
            f.CheckOpen();
            if (f.HasUnwritten)
                Warn("sysseek for buffered IO");
            return f.SeekNow(offset, from);
        });

        // encodings
        D0(io, "binmode", s =>
        {
            MakeBinary(s);
            return s;
        });
        D0(io, "binmode?", s => OpenFileOf(s).Binary);
        D0(io, "external_encoding", s =>
        {
            var f = FileOf(s);
            return (f.Outside ?? (f.Writes && !f.Duplex ? f.Enc : f.ReadEncoding)) is { } enc ? enc : Nil;
        });
        D0(io, "internal_encoding", s => FileOf(s) is { Outside: not null } f ? f.ReadEncoding : Nil);
        DK(io, "set_encoding", (s, b, a) =>
        {
            var options = Keywords(ref a);
            CheckCount(a, 1, 2);
            var f = OpenFileOf(s);
            var mode = OpenMode.Of(options, Nil);
            REnc external = null,
                wanted = null;
            if (a.Length > 1 && !a[1].IsNil)
            {
                external = Named(a[0]);
                wanted = TryStr(a[1])?.ToString() == "-" ? external : Named(a[1]);
                if (external == null)
                    (external, wanted) = (wanted, null); // as in CRuby

                static REnc Named(Value v) => v.O is REnc known ? known : OpenMode.KnownEncoding(EncodingName(v));
            }
            else if (TryStr(a[0]) is { } names)
                (external, wanted, _) = OpenMode.EncodingNames(names.Sp.IndexOf((byte)0) is >= 0 and var end ? names.Sub(0, end) : names);
            else if (!a[0].IsNil)
                external = ToEnc(a[0]);
            var next = new IoFile(Stream.Null, null);
            SetEncodings(next, external, wanted);
            CheckNewlines(f.Reads, f.Binary, next.Enc, next.Outside);
            OpenMode.CheckNewlineOptions(options, f.Binary);
            f.Reencode(next.Enc, next.Outside, mode.Conversion, f.Universal || mode.Universal, mode.EndsAfter(f.Ends, next.Outside != null));
            Keep(s, f);
            return s;
        });
        D0(io, "set_encoding_by_bom", s =>
        {
            var f = OpenFileOf(s);
            if (!f.Binary)
                throw Err(CArgumentError, "ASCII incompatible encoding needs binmode");
            if (f.Outside != null)
                throw Err(CArgumentError, "encoding conversion is set");
            if (f.Enc != null && f.Enc != REnc.Binary)
                throw Err(CArgumentError, $"encoding is set to {f.Enc.Name} already");
            return f.Reads && EncodeByMark(f) is { } found ? found : Nil;
        });

        // File only
        D0(file, "size", s =>
        {
            var f = OpenFileOf(s);
            return f.Length;
        });
        D1(file, "truncate", (s, a) =>
        {
            long length = ToOffset(a);
            FileOf(s).SetLength(length);
            return 0L;
        });
        D1(file, "flock", (s, a) =>
        {
            int operation = (int)ToLong(a);
            var f = OpenFileOf(s);
            f.FlushOutput();
            bool waits = (operation & LockNoWait) == 0;
            int error = WithHandle(f, handle =>
            {
                int Try(int how) => SystemCalls.Lock(handle, how) == 0 ? 0 : Marshal.GetLastPInvokeError();
                int error;
                if (waits && SlowCall.Useful)
                {
                    error = Try(operation | LockNoWait);
                    // whoever is interrupted has no lock, not even the one that this should have replaced: the system takes that first
                    return error == SystemCalls.Again ? SlowCall.Run(() => SystemCalls.Lock(handle, operation), _ => SystemCalls.Lock(handle, Unlock)) is (< 0, var n) ? n : 0 : error;
                }
                while ((error = Try(operation)) == 4) { } // EINTR
                return error;
            });
            if (!waits && error == SystemCalls.Again)
                return false;
            if (error != 0)
                throw SystemError(error, "@ rb_file_flock - " + f.Path);
            return 0L;
        });

        DefineArgumentFiles();
        DefineIoWaiting();
        DefineDescriptors();
    }
}
