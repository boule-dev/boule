namespace Boule.Runtime;

/// <summary>A StringIO. Copies made by dup share the string and the position, but are closed one by one.</summary>
public sealed class StringIOObj(RClass c) : RObject(c)
{
    /// <summary>
    /// What reads or writes takes a lock on this, because it changes both the text and the position. No Ruby code runs
    /// under the lock, or two threads could wait for each other. CRuby's global lock has the same effect.
    /// </summary>
    public sealed class State
    {
        public RString Text; // null after StringIO.new(nil), or when StringIO.open is over
        public REnc Enc; // null for that of Text
        public int Position,
            Line;
        public bool Appends,
            Reads,
            Writes;
    }

    public State At; // null before initialize
    public bool ClosedRead,
        ClosedWrite;
    public bool Reads => At.Reads && !ClosedRead;
    public bool Writes => At.Writes && !ClosedWrite;
}

/// <summary>StringIO, except for what takes a block, which is in rubylib/stringio.rb. require "stringio" defines it.</summary>
public static partial class RT
{
    static StringIOObj Sio(Value v)
    {
        var io = (StringIOObj)v.O;
        Fz(io);
        return io.At != null ? io : throw IoError("uninitialized stream");
    }

    static RubyError AtEnd() => Err((RClass)CObject.K["EOFError"].O, "end of file reached");

    static StringIOObj.State Reading(Value v) => Sio(v).Reads ? Sio(v).At : throw IoError("not opened for reading");

    static StringIOObj.State Writing(Value v)
    {
        var io = Sio(v);
        if (!io.Writes)
            throw IoError("not opened for writing");
        CheckWrites(io.At);
        return io.At;
    }

    /// <summary>Under the lock too, because another thread may have given the StringIO another string.</summary>
    static void CheckWrites(StringIOObj.State io)
    {
        if (!io.Writes)
            throw IoError("not opened for writing");
        if (io.Text is { Frozen: true })
            throw IoError("not modifiable string");
    }

    static StringIOObj.State NotClosed(Value v) =>
        Sio(v).Reads || Sio(v).Writes ? Sio(v).At : throw IoError("closed stream");

    static REnc EncodingOf(StringIOObj.State io) => io.Enc ?? io.Text?.Enc ?? REnc.Utf8;

    /// <summary>Bytes of the string, as a String in the encoding of the StringIO.</summary>
    static RString Cut(StringIOObj.State io, int from, int to) => new(io.Text.B[from..to]) { Enc = EncodingOf(io) };

    /// <summary>The external one of "external:internal"; StringIO ignores the other.</summary>
    static REnc NamedEncoding(Value v) =>
        ToEnc(v.O is RString s ? new RString(s.ToString().Split(':')[0]) : v);

    static void OpenStringIO(StringIOObj io, Value[] a)
    {
        var options = Options(ref a);
        if (a.Length > 2)
            throw ArgErr(a.Length, "0..2");
        var mode = OpenMode.Of(options, a.Length > 1 ? a[1] : Nil);
        var enc = mode.Internal ?? mode.External; // as CRuby
        var text =
            a.Length == 0 ? new RString([]) { Enc = (REnc)Send(CEncoding, "default_external").O }
            : a[0].IsNil ? null
            : ToStr(a[0]);
        int flags = mode.Flags ?? (text is { Frozen: true } ? 0 : ReadWrite);
        bool writes = (flags & (WriteOnly | ReadWrite)) != 0;
        if (writes && text is { Frozen: true })
            throw SystemError(13, ""); // EACCES
        if ((flags & Truncate) != 0 && text != null)
        {
            Fz(text);
            text.Set([]);
        }
        // copies made by dup see all of this too
        var at = io.At ??= new();
        lock (at)
        {
            (at.Text, at.Enc, at.Position, at.Line) = (text, a.Length == 1 && text != null ? null : enc, 0, 0);
            (at.Reads, at.Writes, at.Appends) = ((flags & WriteOnly) == 0, writes, (flags & Append) != 0);
        }
        if (at.Reads)
            io.ClosedRead = false;
        if (at.Writes)
            io.ClosedWrite = false;
    }

    static long WriteText(Value to, Value v)
    {
        var io = Writing(to);
        if (io.Text == null)
            return 0;
        var text = StrOf(v);
        lock (io)
            return WriteText(io, text);
    }

    static long WriteText(StringIOObj.State io, RString text)
    {
        CheckWrites(io);
        if (io.Text == null)
            return 0;
        var enc = EncodingOf(io);
        if (text.Enc != enc && enc != REnc.Binary && text.Enc != REnc.Binary && !(text.Ascii && enc.AsciiCompatible))
            text = Transcode(text, text.Enc, enc, null);
        if (text.L == 0)
            return 0;
        var target = io.Text;
        if (io.Appends)
            io.Position = target.L;
        if (io.Position == target.L)
            target.Append(ReferenceEquals(text, target) ? text.Sp.ToArray() : text.Sp);
        else
        {
            var bytes = ReferenceEquals(text, target) ? text.Sp.ToArray() : text.Sp;
            if (io.Position > Array.MaxLength - bytes.Length)
                throw SystemError(27, ""); // EFBIG
            Resize(target, Math.Max(target.L, io.Position + bytes.Length));
            bytes.CopyTo(target.B.AsSpan(io.Position));
        }
        io.Position += text.L;
        return text.L;
    }

    /// <summary>Makes a string longer, with zeros, or shorter, and lets its bytes be changed in place.</summary>
    static void Resize(RString s, int length)
    {
        if (s.Shared || length > s.B.Length)
        {
            var bytes = new byte[length > s.B.Length ? Math.Max(length, s.B.Length * 2) : s.B.Length];
            s.Sp.CopyTo(bytes);
            s.B = bytes;
            s.Shared = false;
        }
        if (length > s.L)
            s.B.AsSpan(s.L, length - s.L).Clear();
        s.L = length;
        s.Touch();
    }

    /// <summary>Puts bytes in front of the position: over those read before, or if there are too few, by moving the rest.</summary>
    static void Unread(StringIOObj.State io, ReadOnlySpan<byte> bytes)
    {
        lock (io)
        {
            if (io.Text == null || bytes.Length == 0)
                return;
            if (io.Text.Frozen)
                throw IoError("not modifiable string");
            var s = io.Text;
            if (bytes.Length > io.Position)
            {
                byte[] rest = s.B[Math.Min(io.Position, s.L)..s.L];
                s.Set([.. bytes, .. rest]);
                io.Position = 0;
                return;
            }
            Resize(s, Math.Max(s.L, io.Position));
            io.Position -= bytes.Length;
            bytes.CopyTo(s.B.AsSpan(io.Position));
        }
    }

    /// <summary>read, and with a length also sysread and the like, which give null at the end.</summary>
    static Value ReadText(StringIOObj.State io, Value length, Value buffer)
    {
        if (io.Text == null)
            return Nil;
        var into = buffer.IsNil ? null : ToStr(buffer);
        if (into != null)
            Fz(into);
        long wanted = length.IsNil ? -1 : ToLong(length);
        if (wanted < 0 && !length.IsNil)
            throw Err(CArgumentError, $"negative length {wanted} given");
        byte[] bytes;
        lock (io)
        {
            int left = Math.Max(0, (io.Text?.L ?? 0) - io.Position);
            if (wanted > 0 && left == 0)
            {
                into?.Set([]);
                return Nil;
            }
            int n = wanted < 0 ? left : (int)Math.Min(wanted, left);
            bytes = n == 0 ? [] : io.Text.B[io.Position..(io.Position + n)];
            io.Position += n;
        }
        if (into != null)
        {
            into.Set(bytes);
            return into;
        }
        return new RString(bytes) { Enc = length.IsNil ? EncodingOf(io) : REnc.Binary };
    }

    /// <summary>How to cut lines: the arguments of gets, each_line and readlines.</summary>
    readonly record struct LineRule(RString Separator, long Limit, bool Chomp, bool Default);

    static LineRule LineRuleOf(Value[] a)
    {
        bool chomp = false;
        if (Options(ref a) is { } options)
            chomp = options.Try(RSymbol.Get("chomp"), out var c) && Truthy(c);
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

    /// <summary>How long a character is that starts with this byte, or 1.</summary>
    static int Utf8Length(byte first) => first < 0xC2 ? 1 : first < 0xE0 ? 2 : first < 0xF0 ? 3 : first < 0xF5 ? 4 : 1;

    static Value NextLine(StringIOObj.State io, LineRule rule)
    {
        lock (io)
            return LockedNextLine(io, rule);
    }

    static Value LockedNextLine(StringIOObj.State io, LineRule rule)
    {
        if (rule.Limit == 0)
            return io.Text == null ? Nil : new RString([]) { Enc = EncodingOf(io) };
        if (io.Text is not { } text || io.Position >= text.L)
            return Nil;
        int from = io.Position,
            end = text.L;
        if (rule.Limit > 0 && rule.Limit < end - from)
        {
            // not in the middle of a character
            int limit = from + (int)rule.Limit;
            end = from;
            int last = from;
            while (end < limit)
                end += text.CharLen(last = end);
            // nor in one whose end is missing
            while (last > from && end - last < 4 && (text.B[last] & 0xC0) == 0x80)
                last--;
            if (EncodingOf(io) == REnc.Utf8 && Utf8Length(text.B[last]) >= text.L - last
                && !text.Sp[(last + 1)..].ContainsAnyExceptInRange((byte)0x80, (byte)0xBF))
                end = text.L;
        }
        int drop = 0; // at the end, by chomp
        var bytes = text.B.AsSpan(0, end);
        if (rule.Separator == null)
        {
            if (rule.Chomp)
                drop = NewlineLength(bytes[from..]);
        }
        else if (rule.Separator.L == 0) // paragraphs
        {
            while (bytes[from] == '\n')
                if (++from == end)
                    return Nil;
            int p = from;
            while (bytes[p..].IndexOf((byte)'\n') is >= 0 and var at)
            {
                p += at + 1;
                if (LineBreak(bytes, p) == 0)
                    continue;
                int text1 = p - (p > from + 1 && bytes[p - 2] == '\r' ? 2 : 1);
                while (LineBreak(bytes, p) is > 0 and var n)
                    p += n;
                end = p;
                if (rule.Chomp)
                    drop = end - text1;
                break;
            }
        }
        else
        {
            int at = bytes[from..].IndexOf(rule.Separator.Sp);
            if (at >= 0)
            {
                end = from + at + rule.Separator.L;
                if (rule.Chomp)
                    drop = rule.Default ? NewlineLength(bytes[from..end]) : rule.Separator.L;
            }
            else if (rule.Chomp && rule.Default)
                drop = NewlineLength(bytes[from..]);
        }
        var line = Cut(io, from, end - drop);
        io.Position = end;
        io.Line++;
        return line;

        static int LineBreak(ReadOnlySpan<byte> b, int p) =>
            p < b.Length && b[p] == '\n' ? 1
            : p + 1 < b.Length && b[p] == '\r' && b[p + 1] == '\n' ? 2
            : 0;
        static int NewlineLength(ReadOnlySpan<byte> b) =>
            b is [.., (byte)'\r', (byte)'\n'] ? 2
            : b is [.., (byte)'\n'] ? 1
            : 0;
    }

    static Value NextChar(StringIOObj.State io)
    {
        lock (io)
        {
            if (io.Text == null || io.Position >= io.Text.L)
                return Nil;
            int n = EncodingOf(io).Len(io.Text.B, io.Position, io.Text.L, out _);
            io.Position += n;
            return Cut(io, io.Position - n, io.Position);
        }
    }

    static Value NextByte(StringIOObj.State io)
    {
        lock (io)
            return io.Text == null || io.Position >= io.Text.L ? Nil : (long)io.Text.B[io.Position++];
    }

    /// <summary>Sets DATA for a main program with __END__. In CRuby this is a File.</summary>
    /// <param name="end">Where __END__ is.</param>
    public static void DefineData(byte[] source, int end)
    {
        Require(Nil, null, [new RString("stringio")]);
        int line = source.AsSpan(end).IndexOf((byte)'\n');
        CObject.K["DATA"] = new StringIOObj((RClass)CObject.K["StringIO"].O)
        {
            At = new()
            {
                Text = Frozen(new RString(source)),
                Enc = (REnc)Send(CEncoding, "default_external").O,
                Position = line < 0 ? source.Length : end + line + 1,
                Reads = true,
            },
        };
    }

    static void DefineStringIO()
    {
        var c = Cl("StringIO", CObject);
        c.Inc.Add(CEnumerable);
        c.K["VERSION"] = Frozen(new RString("3.2.0"));
        c.K["MAX_LENGTH"] = (long)int.MaxValue;

        DN(c, "initialize", (s, b, a) =>
        {
            OpenStringIO((StringIOObj)s.O, a);
            return Nil;
        });
        static Value ShareWith(Value s, Value other)
        {
            var (io, from) = ((StringIOObj)s.O, Sio(other));
            (io.At, io.ClosedRead, io.ClosedWrite) = (from.At, from.ClosedRead, from.ClosedWrite);
            return s;
        }
        D1(c, "initialize_copy", ShareWith);
        DN(c, "reopen", (s, b, a) =>
        {
            if (a.Length == 1 && a[0].O is not (RString or RHash))
                return ShareWith(s, TryConvert<StringIOObj>(a[0], "to_strio", "StringIO") ?? throw NoConversion(a[0], "StringIO"));
            OpenStringIO(Sio(s), a);
            return s;
        });
        D0(c, "string", s => Sio(s).At.Text is { } text ? text : Nil);
        D1(c, "string=", (s, a) =>
        {
            var text = ToStr(a);
            var io = Sio(s).At;
            lock (io)
            {
                (io.Text, io.Position, io.Line) = (text, 0, 0);
                (io.Reads, io.Writes, io.Appends) = (true, !text.Frozen, false);
            }
            return text;
        });
        D0(c, "size", s => Sio(s).At.Text is { } text ? (long)text.L : 0L);
        Also(c, "size", "length");

        // reading
        DA(c, "read", 0, 2, (s, b, a) => ReadText(Reading(s), a.Length > 0 ? a[0] : Nil, a.Length > 1 ? a[1] : Nil));
        FN some = (s, b, a) =>
        {
            var options = Options(ref a);
            if (a.Length > 2)
                throw ArgErr(a.Length, "0..2");
            var text = ReadText(Reading(s), a.Length > 0 ? a[0] : Nil, a.Length > 1 ? a[1] : Nil);
            if (!text.IsNil)
                return text;
            return options != null && options.Try(RSymbol.Get("exception"), out var x) && x.O == FalseO ? Nil : throw AtEnd();
        };
        foreach (var n in new[] { "sysread", "readpartial", "read_nonblock" })
            DN(c, n, some);
        DA(c, "pread", 2, 3, (s, b, a) =>
        {
            long length = ToLong(a[0]),
                offset = ToLong(a[1]);
            if (length < 0)
                throw Err(CArgumentError, $"negative string size (or size too big): {length}");
            if (offset < 0)
                throw SystemError(22, $"- pread: Invalid offset argument: {offset}"); // EINVAL
            var io = Reading(s);
            if (length > 0 && offset >= (io.Text?.L ?? 0))
                throw AtEnd();
            var into = a.Length > 2 ? a[2] : Nil;
            if (!into.IsNil)
                into = ToStr(into); // before the lock, because it may call to_str
            lock (io)
                return ReadText(new() { Text = io.Text, Position = (int)Math.Min(offset, int.MaxValue) }, length, into);
        });
        DN(c, "gets", (s, b, a) =>
        {
            var rule = LineRuleOf(a);
            var line = NextLine(Reading(s), rule);
            GvSet("$_", line);
            return line;
        });
        DN(c, "__gets", (s, b, a) => NextLine(Reading(s), LineRuleOf(a)));
        DN(c, "readline", (s, b, a) =>
        {
            var line = Send(s, "gets", a);
            return line.IsNil ? throw AtEnd() : line;
        });
        DN(c, "readlines", (s, b, a) =>
        {
            var rule = LineRuleOf(a);
            var io = Reading(s);
            if (rule.Limit == 0)
                throw Err(CArgumentError, "invalid limit: 0 for readlines");
            var lines = new RArray();
            lock (io)
                while (NextLine(io, rule) is { IsNil: false } line)
                    lines.Push(line);
            return lines;
        });
        // each_line calls this first with the arguments, so that it fails before it has read anything
        DN(c, "__line_rule", (s, b, a) =>
        {
            Reading(s);
            var rule = LineRuleOf(a);
            if (rule.Limit == 0)
                throw Err(CArgumentError, "invalid limit: 0 for each_line");
            return new RArray([rule.Separator ?? Nil, rule.Limit < 0 ? Nil : rule.Limit]);
        });
        D0(c, "getc", s => NextChar(Reading(s)));
        D0(c, "getbyte", s => NextByte(Reading(s)));
        D0(c, "readchar", s => Send(s, "getc") is { IsNil: false } x ? x : throw AtEnd());
        D0(c, "readbyte", s => Send(s, "getbyte") is { IsNil: false } x ? x : throw AtEnd());
        D1(c, "ungetc", (s, a) =>
        {
            var io = Reading(s);
            if (a.IsNil)
                return Nil;
            var enc = EncodingOf(io);
            if (TryStr(a) is not { } text)
            {
                long code = ToLong(a);
                Unread(io, enc.Encode(code) ?? throw Err(CRangeError, $"{code} out of char range"));
                return Nil;
            }
            if (text.Enc != enc && enc != REnc.Binary && !text.Ascii)
                text = Transcode(text, text.Enc, enc, null);
            Unread(io, text.Sp.ToArray());
            return Nil;
        });
        D1(c, "ungetbyte", (s, a) =>
        {
            var io = Reading(s);
            if (IsI(a))
                Unread(io, [(byte)(long)(BI(a) & 255)]);
            else if (!a.IsNil)
                Unread(io, ToStr(a).Sp.ToArray());
            return Nil;
        });
        D0(c, "eof?", s => Reading(s) is var io && io.Position >= (io.Text?.L ?? 0));
        Also(c, "eof?", "eof");

        // writing
        DN(c, "write", (s, b, a) =>
        {
            var io = Writing(s);
            long n = 0;
            if (Array.TrueForAll(a, x => x.O is RString))
                lock (io) // nothing comes between the parts, such as a line and its end from puts
                    foreach (var x in a)
                        n += WriteText(io, (RString)x.O);
            else
                foreach (var x in a)
                    n += WriteText(s, x);
            return n;
        });
        D1(c, "<<", (s, a) =>
        {
            Send(s, "write", a);
            return s;
        });
        D1(c, "syswrite", (s, a) => Send(s, "write", a));
        DN(c, "write_nonblock", (s, b, a) =>
        {
            if (a.Length > 1)
                Options(ref a);
            return a.Length == 1 ? Send(s, "write", a[0]) : throw ArgErr(a.Length, 1);
        });
        foreach (var n in new[] { "print", "puts", "printf" })
            Def(c, n, ((RClass)CObject.K["IO"].O).M[n].Clone());
        D1(c, "putc", (s, a) =>
        {
            Writing(s);
            Send(s, "write", CharOf(a));
            return a;
        });

        // the position
        D0(c, "pos", s => (long)Sio(s).At.Position);
        Also(c, "pos", "tell");
        D1(c, "pos=", (s, a) =>
        {
            int position = Seek(ToLong(a));
            var io = Sio(s).At;
            lock (io)
                return (long)(io.Position = position);
        });
        DA(c, "seek", 1, 2, (s, b, a) =>
        {
            var io = NotClosed(s);
            long offset = ToLong(a[0]),
                whence = a.Length < 2 || a[1].IsNil ? 0
                    : a[1].O is RSymbol y ? y.Name switch
                    {
                        "SET" => 0,
                        "CUR" => 1,
                        "END" => 2,
                        _ => 9,
                    }
                    : ToLong(a[1]);
            lock (io)
                io.Position = Seek(
                    whence switch
                    {
                        0 => offset,
                        1 => offset + io.Position,
                        2 => offset + (io.Text?.L ?? 0),
                        _ => throw SystemError(22, "- invalid whence"), // EINVAL
                    }
                );
            return 0L;
        });
        D0(c, "rewind", s =>
        {
            var io = Sio(s).At;
            lock (io)
                io.Position = io.Line = 0;
            return 0L;
        });
        D0(c, "lineno", s => (long)Sio(s).At.Line);
        D1(c, "lineno=", (s, a) =>
        {
            int line = (int)ToLong(a);
            var io = Sio(s).At;
            lock (io)
                io.Line = line;
            return a;
        });
        D1(c, "truncate", (s, a) =>
        {
            long length = ToLong(a);
            var io = Writing(s);
            if (length < 0)
                throw SystemError(22, "- negative length"); // EINVAL
            lock (io)
            {
                CheckWrites(io);
                if (io.Text != null)
                    Resize(io.Text, Seek(length));
            }
            return 0L;
        });

        // open and closed
        D0(c, "close", s =>
        {
            Sio(s).ClosedRead = Sio(s).ClosedWrite = true;
            return Nil;
        });
        D0(c, "close_read", s =>
        {
            Sio(s).ClosedRead = Sio(s).At.Reads ? true : throw IoError("closing non-duplex IO for reading");
            return Nil;
        });
        D0(c, "close_write", s =>
        {
            Sio(s).ClosedWrite = Sio(s).At.Writes ? true : throw IoError("closing non-duplex IO for writing");
            return Nil;
        });
        D0(c, "closed?", s => !Sio(s).Reads && !Sio(s).Writes);
        D0(c, "closed_read?", s => !Sio(s).Reads);
        D0(c, "closed_write?", s => !Sio(s).Writes);
        D0(c, "__forget", s =>
        {
            var io = Sio(s).At;
            lock (io)
                io.Text = null;
            return Send(s, "close");
        });

        // what only makes sense for files
        D0(c, "sync", s => true);
        D1(c, "sync=", (s, a) => a);
        D0(c, "flush", s => s);
        D0(c, "fsync", s => 0L);
        D0(c, "fileno", s => Nil);
        D0(c, "pid", s => Nil);
        D0(c, "tty?", s => false);
        Also(c, "tty?", "isatty");
        DN(c, "fcntl", (s, b, a) => throw Err(CNotImpl, "fcntl() function is unimplemented on this machine"));

        // encodings
        static void Encode(Value s, REnc enc)
        {
            var io = Sio(s);
            lock (io.At)
            {
                io.At.Enc = enc;
                if (io.Writes && io.At.Text is { Frozen: false } text)
                    text.Enc = enc;
            }
        }
        D0(c, "binmode", s =>
        {
            Encode(s, REnc.Binary);
            return s;
        });
        D0(c, "external_encoding", s => EncodingOf(Sio(s).At));
        D0(c, "internal_encoding", s => Nil);
        DN(c, "set_encoding", (s, b, a) =>
        {
            Options(ref a);
            if (a.Length is 0 or > 2)
                throw ArgErr(a.Length, "1..2");
            Encode(s, a[0].IsNil ? (REnc)Send(CEncoding, "default_external").O : NamedEncoding(a[0]));
            return s;
        });
        D0(c, "set_encoding_by_bom", s =>
        {
            var io = Sio(s).At;
            lock (io)
                return EncodeByMark(s, io);
        });
        static Value EncodeByMark(Value s, StringIOObj.State io)
        {
            var (enc, n) = io.Text == null ? (null, 0) : (ReadOnlySpan<byte>)io.Text.Sp switch
            {
                [0xEF, 0xBB, 0xBF, ..] => ("UTF-8", 3),
                [0xFF, 0xFE, 0, 0, ..] => ("UTF-32LE", 4),
                [0xFF, 0xFE, ..] => ("UTF-16LE", 2),
                [0xFE, 0xFF, ..] => ("UTF-16BE", 2),
                [0, 0, 0xFE, 0xFF, ..] => ("UTF-32BE", 4),
                _ => (null, 0),
            };
            if (enc == null)
            {
                io.Enc = null;
                return Nil;
            }
            io.Position = n;
            Encode(s, REnc.Find(enc));
            return REnc.Find(enc);
        }
    }
}
