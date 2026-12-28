using System.Buffers.Binary;
using Boule.Runtime;
using Boule.StandardLibrary.Compression;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>A GzipWriter or a GzipReader.</summary>
public sealed class GzipObj(RClass c, bool reads) : RObject(c)
{
    internal ZlibStream Stream = new();
    internal readonly bool Reads = reads;
    public Value Io = Nil,
        Path = Nil;
    public int Level,
        Line;
    public byte System = GzipFile.Unix;
    public long Time;
    public bool TimeSet,
        HeaderDone,
        FooterDone,
        Sync,
        Closing;
    public RString Name, // null if there is none
        Comment;
    public uint Crc; // of the uncompressed data

    /// <summary>How many bytes at the start of the output came from ungetc. They do not count for the checksum.</summary>
    public int Unread;

    public REnc Enc = DefaultExternal, // that the program sees
        Inside; // that the data has, or null if it is the same
    public RHash Conversion;

    /// <summary>The IO object has no readpartial, only read.</summary>
    public bool OnlyRead;
}

/// <summary>Zlib::GzipFile, GzipWriter and GzipReader, except for what takes a block, which is in lib/zlib.so.rb.</summary>
static class GzipFile
{
    public const byte Unix = 3;
    const int ReadSize = 2048;

    const byte HasHeaderSum = 2, // flags in the header. The older zlib takes this one for a file of several parts
        Extra = 4,
        HasName = 8,
        HasComment = 16,
        Encrypted = 32,
        UnknownFlags = 0xC0,
        Fastest = 4, // in the byte about the effort
        Slowest = 2;

    static RClass file; // Zlib::GzipFile

    static RubyError Error(string message, string kind = "Error") => Err((RClass)file.K[kind].O, message);

    /// <summary>An error that has what was read as its input.</summary>
    static RubyError ErrorWithInput(GzipObj gz, string message, string kind = "Error")
    {
        var error = Error(message, kind);
        if (gz.Stream.Pending > 0)
            IvPut(error.Exc, "@input", Binary(gz.Stream.Input.ToArray()));
        return error;
    }

    static RString Binary(byte[] bytes) => new(bytes) { Enc = REnc.Binary };

    static RubyError Closed() => Error("closed gzip stream");

    static GzipObj Open(Value v)
    {
        var gz = v.O is GzipObj { Stream.Codec: not null } open ? open : throw Closed();
        gz.Stream.CheckIdle();
        return gz;
    }

    /// <summary>The encoding of the data. The older zlib looks for characters in the encoding that the program sees instead.</summary>
    static REnc DataEncoding(GzipObj gz) => Zlib.Newer ? gz.Inside ?? gz.Enc : gz.Enc;

    // ---- writing

    static void WriteHeader(GzipObj gz)
    {
        if (!gz.TimeSet)
            gz.Time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Span<byte> header =
        [
            0x1F,
            0x8B,
            8, // deflate
            (byte)((gz.Name != null ? HasName : 0) | (gz.Comment != null ? HasComment : 0)),
            0,
            0,
            0,
            0,
            gz.Level == 1 ? Fastest : gz.Level == 9 ? Slowest : (byte)0,
            gz.System,
        ];
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)gz.Time);
        gz.Stream.Write(header);
        foreach (var text in new[] { gz.Name, gz.Comment })
            if (text != null)
            {
                gz.Stream.Write(text.Sp);
                gz.Stream.Write([0]);
            }
        gz.HeaderDone = true;
    }

    static void WriteFooter(GzipObj gz)
    {
        Span<byte> footer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(footer, gz.Crc);
        BinaryPrimitives.WriteUInt32LittleEndian(footer[4..], (uint)gz.Stream.Codec.TotalIn);
        gz.Stream.Write(footer);
        gz.FooterDone = true;
    }

    /// <summary>Gives the IO what has been compressed.</summary>
    static void PassOn(GzipObj gz)
    {
        if (gz.Stream.Filled == 0)
            return;
        var io = gz.Io;
        if (gz.Stream.Codec == null)
            throw Closed(); // another thread did it
        Send(io, "write", gz.Stream.Take());
        if (gz.Sync && Responds(io, "flush"))
            Send(io, "flush");
    }

    static void Write(GzipObj gz, ReadOnlySpan<byte> data)
    {
        if (!gz.HeaderDone)
            WriteHeader(gz);
        if (data.Length > 0 || gz.Sync)
        {
            gz.Crc = Checksum.Crc32(gz.Crc, data);
            try
            {
                gz.Stream.Run(data, gz.Sync ? ZFlush.Sync : ZFlush.None);
            }
            catch (RubyError) when (gz.Closing) // in another thread
            {
                throw Closed();
            }
        }
        PassOn(gz);
    }

    // ---- reading

    /// <summary>Some bytes from the IO, or null at its end.</summary>
    static RString ReadRaw(GzipObj gz, Value buffer)
    {
        var text = Nil;
        Value[] a = buffer.IsNil ? [(long)ReadSize] : [(long)ReadSize, buffer];
        if (!gz.OnlyRead)
            try
            {
                text = Send(gz.Io, "readpartial", a);
                return (text.O as RString ?? throw WrongType(text)).Settled;
            }
            catch (RubyError e) when (e.Exc.Class.Is((RClass)CObject.K["EOFError"].O))
            {
                return null;
            }
            catch (RubyError e) when (e.Exc.Class.Is(CNoMethodError))
            {
                gz.OnlyRead = !Responds(gz.Io, "readpartial");
            }
        text = Send(gz.Io, "read", a);
        return text.IsNil ? null : (text.O as RString ?? throw WrongType(text)).Settled;
    }

    static RubyError WrongType(Value v) => Err(CTypeError, $"wrong argument type {Named(v)} (expected String)");

    /// <summary>Reads until there are so many bytes of input. False if the IO ends before.</summary>
    static bool Need(GzipObj gz, int size, Value buffer)
    {
        while (gz.Stream.Pending < size)
        {
            if (gz.Io.O == NoIo)
                throw Error("unexpected end of string");
            if (ReadRaw(gz, buffer) is not { } text)
                return false;
            gz.Stream.Append(text.Sp);
        }
        return true;
    }

    /// <summary>In place of the IO for gunzip, which has read everything already.</summary>
    static readonly RString NoIo = new([]);

    static void ReadHeader(GzipObj gz)
    {
        var s = gz.Stream;
        if (!Need(gz, 10, Nil) || s.Input[0] != 0x1F || s.Input[1] != 0x8B)
            throw ErrorWithInput(gz, "not in gzip format");
        if (s.Input[2] != 8)
            throw Error($"unsupported compression method {s.Input[2]}");
        byte flags = s.Input[3];
        if ((flags & HasHeaderSum) != 0 && !Zlib.Newer)
            throw Error("multi-part gzip file is not supported");
        if ((flags & Encrypted) != 0)
            throw Error("encrypted gzip file is not supported");
        if ((flags & UnknownFlags) != 0)
            throw Error($"unknown flags 0x{(Zlib.Newer ? flags : (int)(sbyte)flags):x2}");
        gz.Level =
            (s.Input[8] & Fastest) != 0 ? 1
            : (s.Input[8] & Slowest) != 0 ? 9
            : -1;
        gz.Time = BinaryPrimitives.ReadUInt32LittleEndian(s.Input[4..]);
        gz.System = s.Input[9];
        uint sum = 0;
        void Skip(int length)
        {
            sum = Checksum.Crc32(sum, s.Input[..length]);
            s.Discard(length);
        }
        Skip(10);
        if ((flags & Extra) != 0)
        {
            NeedMore(gz, 2);
            int length = 2 + BinaryPrimitives.ReadUInt16LittleEndian(s.Input);
            NeedMore(gz, length);
            Skip(length);
        }
        if ((flags & HasName) != 0)
        {
            gz.Name = ReadText(gz);
            Skip(gz.Name.L + 1);
        }
        if ((flags & HasComment) != 0)
        {
            gz.Comment = ReadText(gz);
            Skip(gz.Comment.L + 1);
        }
        if ((flags & HasHeaderSum) != 0)
        {
            NeedMore(gz, 2);
            if (BinaryPrimitives.ReadUInt16LittleEndian(s.Input) != (ushort)sum)
                throw Error("header crc mismatch");
            s.Discard(2);
        }
        if (s.Pending > 0)
            s.Run([], ZFlush.Sync);
    }

    static void NeedMore(GzipObj gz, int size)
    {
        if (!Need(gz, size, Nil))
            throw Error("unexpected end of file");
    }

    /// <summary>A text in the header, which ends with a zero. It stays in the input.</summary>
    static RString ReadText(GzipObj gz)
    {
        int from = 0;
        while (true)
        {
            NeedMore(gz, from + 1);
            int end = gz.Stream.Input[from..].IndexOf((byte)0);
            if (end >= 0)
                return Binary(gz.Stream.Input[..(from + end)].ToArray());
            from = gz.Stream.Pending;
        }
    }

    static void CheckFooter(GzipObj gz, Value buffer)
    {
        if (gz.FooterDone)
            return;
        gz.FooterDone = true;
        if (!Need(gz, 8, buffer))
            throw ErrorWithInput(gz, "footer is not found", "NoFooter");
        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(gz.Stream.Input),
            length = BinaryPrimitives.ReadUInt32LittleEndian(gz.Stream.Input[4..]);
        gz.Stream.Codec.TotalIn += 8;
        gz.Stream.Discard(8);
        if (gz.Crc != crc)
            throw Error("invalid compressed data -- crc error", "CRCError");
        if ((uint)gz.Stream.Codec.TotalOut != length)
            throw Error("invalid compressed data -- length error", "LengthError");
    }

    static bool AtEnd(GzipObj gz) => gz.Stream.Finished && gz.Stream.Filled == 0;

    /// <summary>Reads until there is some output, unless the data ends.</summary>
    static void ReadMore(GzipObj gz, Value buffer)
    {
        while (!gz.Stream.Finished)
        {
            var text = ReadRaw(gz, buffer) ?? throw Error("unexpected end of file");
            if (text.L > 0)
                gz.Stream.Run(text.Sp, ZFlush.Sync);
            if (gz.Stream.Filled > 0)
                return;
        }
    }

    /// <summary>Reads until there are so many bytes, or until the data ends. Returns how many of them there are, or -1 at the end.</summary>
    static int Fill(GzipObj gz, int size, Value buffer)
    {
        if (size == 0)
            return 0;
        while (!gz.Stream.Finished && gz.Stream.Filled < size)
            ReadMore(gz, buffer);
        if (!AtEnd(gz))
            return Math.Min(size, gz.Stream.Filled);
        CheckFooter(gz, buffer);
        return -1;
    }

    /// <summary>Takes output and counts it for the checksum.</summary>
    static RString Take(GzipObj gz, int size, RString into)
    {
        var text = gz.Stream.Take(size, into);
        Count(gz, text.Sp);
        return text;
    }

    static void Count(GzipObj gz, ReadOnlySpan<byte> read)
    {
        int known = Math.Min(gz.Unread, read.Length);
        gz.Unread -= known;
        gz.Crc = Checksum.Crc32(gz.Crc, read[known..]);
    }

    static Value Read(GzipObj gz, int size, Value buffer)
    {
        var into = buffer.O as RString;
        size = Fill(gz, size, buffer);
        if (size > 0)
            return Take(gz, size, into);
        into?.Set([]);
        return size < 0 ? Nil : into ?? Binary([]);
    }

    static RString ReadAll(GzipObj gz, Value buffer)
    {
        while (!gz.Stream.Finished)
            ReadMore(gz, buffer);
        if (AtEnd(gz))
        {
            CheckFooter(gz, buffer);
            var into = buffer.O as RString ?? Binary([]);
            into.Set([]);
            if (Zlib.Newer)
                into.Relabel(gz.Enc);
            return into;
        }
        var text = Converted(gz, Take(gz, gz.Stream.Filled, null));
        if (!Zlib.Newer || buffer.O is not RString given) // the older zlib does not use the buffer then
            return text;
        given.Set(text);
        return given;
    }

    /// <summary>A text that was read, in the encoding that the program wants.</summary>
    static RString Converted(GzipObj gz, RString text)
    {
        if (gz.Inside == null)
            text.Relabel(gz.Enc);
        else
            text = Convert(text, gz.Inside, gz.Enc, gz.Conversion);
        return text;
    }

    /// <summary>The text itself if it cannot be converted.</summary>
    static RString Convert(RString text, REnc from, REnc to, RHash options)
    {
        if (from == to)
            return text;
        try
        {
            return Transcode(text, from, to, options);
        }
        catch (RubyError e) when (e.Exc.Class.Is(CEncodingError))
        {
            return text;
        }
    }

    static RClass CEncodingError => (RClass)CObject.K["EncodingError"].O;

    static Value ReadChar(GzipObj gz)
    {
        var encoding = DataEncoding(gz);
        while (!gz.Stream.Finished && gz.Stream.Filled < encoding.MaxLength)
            ReadMore(gz, Nil);
        if (AtEnd(gz))
        {
            CheckFooter(gz, Nil);
            return Nil;
        }
        var next = gz.Stream.Output[..Math.Min(gz.Stream.Filled, encoding.MaxLength)].ToArray();
        return Converted(gz, Take(gz, encoding.Len(next, 0, next.Length, out _), null));
    }

    /// <summary>Where the character starts that has the byte at this place.</summary>
    /// <param name="known">Where a character before it starts.</param>
    static int CharStart(GzipObj gz, int place, int known = 0)
    {
        var text = gz.Stream.Output;
        var encoding = DataEncoding(gz);
        if (encoding.Kind == REnc.Shape8.Utf8)
        {
            while (place > 0 && (text[place] & 0xC0) == 0x80)
                place--;
            return place;
        }
        var all = text[known..Math.Min(place + encoding.MaxLength, text.Length)].ToArray();
        int start = 0;
        for (int next = 0; next <= place - known; )
            next += encoding.Len(all, start = next, all.Length, out _);
        return known + start;
    }

    /// <summary>Where the character ends that has the last one of n bytes.</summary>
    static int CharEnd(GzipObj gz, int n)
    {
        var encoding = DataEncoding(gz);
        int start = CharStart(gz, n - 1);
        while (true)
        {
            var text = gz.Stream.Output;
            var rest = text[start..Math.Min(start + Math.Max(encoding.MaxLength, 4), text.Length)].ToArray();
            int length = encoding.Len(rest, 0, rest.Length, out bool ok);
            if (ok)
                return start + length;
            if (!encoding.IsCut(rest, 0, rest.Length))
                return n;
            if (encoding.Kind == REnc.Shape8.Utf8)
            {
                int missing = (rest[0] < 0xE0 ? 2 : rest[0] < 0xF0 ? 3 : 4) - rest.Length;
                // the older zlib does not see that some of the character may be here already
                return Fill(gz, (Zlib.Newer ? text.Length : n) + missing, Nil) is > 0 and var end ? end : n;
            }
            if (!Zlib.Newer)
                return n;
            if (Fill(gz, text.Length + 1, Nil) == text.Length)
                return text.Length; // the data ends here
        }
    }

    static void SkipLineBreaks(GzipObj gz)
    {
        while (true)
        {
            while (gz.Stream.Filled == 0)
            {
                if (gz.Stream.Finished)
                    return;
                ReadMore(gz, Nil);
            }
            int n = gz.Stream.Output.IndexOfAnyExcept((byte)'\n');
            if (n != 0)
                Take(gz, n < 0 ? gz.Stream.Filled : n, null);
            if (n >= 0)
                return;
        }
    }

    /// <summary>A limit of 0 would give empty lines without end, which the older zlib does.</summary>
    static void CheckLimit(Value[] a, string method)
    {
        if (!Zlib.Newer || a.Length is 0 or > 2)
            return;
        var limit = Zlib.At(a, 1);
        if (limit.IsNil && !a[0].IsNil && TryStr(a[0]) == null)
            limit = a[0];
        if (!limit.IsNil && ToLong(limit) == 0)
            throw Err(CArgumentError, $"invalid limit: 0 for {method}");
    }

    static Value ReadLine(GzipObj gz, Value[] a)
    {
        var separator = GvGet("$/");
        int limit = -1;
        if (a.Length > 2)
            throw ArgErr(a.Length, "1..2");
        if (a.Length > 0)
        {
            var (first, second) = (a[0], Zlib.At(a, 1));
            if (!second.IsNil)
                separator = first.IsNil ? first : ToStr(first);
            else if (first.IsNil)
                separator = first;
            else if (TryStr(first) is { } text)
                separator = text;
            else
                second = first;
            if (!second.IsNil)
            {
                limit = (int)Math.Clamp(ToLong(second), -1, int.MaxValue);
                if (limit == 0)
                    return Binary([]);
            }
        }
        if (separator.IsNil)
            return ReadLimited(gz, limit);

        var given = (RString)separator.O;
        ReadOnlySpan<byte> end = given.Settled.Sp;
        bool paragraph = end.Length == 0;
        if (paragraph)
        {
            end = "\n\n"u8;
            SkipLineBreaks(gz);
        }
        else
            end = end.ToArray(); // reading may run Ruby code
        bool shortLimit = Zlib.Newer && limit > 0 && limit < end.Length; // the older zlib gives more than the limit then
        int least = shortLimit ? limit : end.Length;
        while (gz.Stream.Filled < least)
        {
            if (gz.Stream.Finished)
            {
                if (gz.Stream.Filled > 0)
                    gz.Line++;
                return Read(gz, least, Nil);
            }
            ReadMore(gz, Nil);
        }
        var encoding = DataEncoding(gz);
        int searched = 0,
            known = 0, // where a character starts
            size = limit;
        while (!shortLimit)
        {
            if (Zlib.Newer && !paragraph && !given.Settled.Sp.SequenceEqual(end))
                throw Err(CRuntimeError, "rs modified");
            int most = limit > 0 ? Math.Min(gz.Stream.Filled, limit) : gz.Stream.Filled,
                at = gz.Stream.Output[searched..most].IndexOf(end);
            if (at >= 0)
            {
                at += searched;
                if (Zlib.Newer && encoding.MaxLength > 1 && (known = CharStart(gz, at, known)) != at)
                {
                    searched = at + 1; // it is inside a character
                    continue;
                }
                size = at + end.Length;
                break;
            }
            if (most == limit || gz.Stream.Finished)
            {
                size = most;
                break;
            }
            searched = Math.Max(most - end.Length + 1, searched);
            ReadMore(gz, Nil);
        }
        if (size == limit && encoding.MaxLength > 1 && (gz.Stream.Filled > size || !gz.Stream.Finished))
            size = CharEnd(gz, size);
        gz.Line++;
        var line = Read(gz, size, Nil);
        if (line.IsNil)
            return line;
        if (paragraph)
            SkipLineBreaks(gz);
        return Converted(gz, (RString)line.O);
    }

    static Value ReadLimited(GzipObj gz, int limit)
    {
        RString text;
        if (limit < 0)
        {
            text = ReadAll(gz, Nil);
            if (text.L == 0)
                return Nil;
        }
        else
        {
            int n = Fill(gz, limit, Nil);
            if (n <= 0)
                return Nil;
            n = DataEncoding(gz).MaxLength > 1 && n >= limit && !AtEnd(gz) ? CharEnd(gz, n) : limit;
            text = Converted(gz, Take(gz, n, null));
        }
        gz.Line++;
        return text;
    }

    // ---- opening and closing

    static void Prepare(Value self, GzipObj gz, RHash options)
    {
        if (options != null)
        {
            var encodings = new RHash();
            foreach (var name in new[] { "external_encoding", "internal_encoding", "encoding" })
                if (options.Try(RSymbol.Get(name), out var v))
                    encodings.Set(RSymbol.Get(name), v);
            var mode = OpenMode.Of(encodings, Nil);
            if (mode.External != null || mode.Internal != null)
            {
                var outside = mode.External ?? DefaultExternal;
                var wanted = mode.Internal ?? DefaultInternal;
                (gz.Enc, gz.Inside) = wanted == null || wanted == outside ? (outside, null) : (wanted, outside);
            }
            if (gz.Inside != null)
                gz.Conversion = OpenMode.Of(options, Nil).Conversion;
        }
        if (Responds(gz.Io, "path"))
            try
            {
                gz.Path = Send(gz.Io, "path");
                D0(Sing(gz), "path", s => ((GzipObj)s.O).Path);
            }
            catch (RubyError e) when (e.Exc.Class.Is((RClass)CObject.K["IOError"].O)) { }
    }

    static Value Close(GzipObj gz, bool closeIo)
    {
        var io = gz.Io;
        if (!gz.Closing)
        {
            gz.Closing = true;
            bool later = false;
            try
            {
                if (gz.Reads)
                {
                    if (AtEnd(gz))
                        CheckFooter(gz, Nil);
                }
                else
                {
                    Finish(gz);
                    PassOn(gz);
                }
            }
            catch (RubyError e) when (Zlib.Newer && e.Exc.Class == ZlibStream.Named("InProgressError"))
            {
                // another thread began to write meanwhile. The program can close it again
                (gz.Closing, later) = (false, true);
                throw;
            }
            finally
            {
                if (!later)
                    gz.Stream.Close();
            }
        }
        (gz.Io, gz.Name, gz.Comment) = (Nil, null, null);
        if (closeIo && Responds(io, "close"))
            Send(io, "close");
        return io;
    }

    /// <summary>Writes what is still missing to the output of the stream.</summary>
    static void Finish(GzipObj gz)
    {
        if (!gz.HeaderDone)
            WriteHeader(gz);
        gz.Stream.Run([], ZFlush.Finish);
        WriteFooter(gz);
    }

    static Value Compress(Value[] a)
    {
        var (level, strategy) = (Nil, Nil);
        if (Options(ref a) is { } options)
            foreach (var (key, value) in options.Items())
                if (key.O == RSymbol.Get("level"))
                    level = value;
                else if (key.O == RSymbol.Get("strategy"))
                    strategy = value;
                else
                    throw Err(CArgumentError, $"unknown keyword: {Inspect(key)}");
        if (a.Length != 1)
            throw ArgErr(a.Length, 1);
        var text = ToStr(a[0]);
        var gz = new GzipObj((RClass)((RClass)CObject.K["Zlib"].O).K["GzipWriter"].O, false) { Level = Zlib.Or(level, -1) };
        gz.Stream = Zlib.Deflating(gz.Level, -15, 8, Zlib.Or(strategy, 0));
        WriteHeader(gz);
        if (text.L > 0)
        {
            gz.Crc = Checksum.Crc32(0, text.Sp);
            gz.Stream.Run(text.Sp, ZFlush.None);
        }
        Finish(gz);
        gz.Stream.Close();
        return gz.Stream.Take();
    }

    static Value Uncompress(Value source)
    {
        var text = ToStr(source);
        var gz = new GzipObj((RClass)((RClass)CObject.K["Zlib"].O).K["GzipReader"].O, true) { Io = NoIo };
        gz.Stream.Codec = Inflater.Create(-15);
        gz.Stream.Append(text.Sp);
        ReadHeader(gz);
        var result = gz.Stream.Take();
        Count(gz, result.Sp);
        if (!gz.Stream.Finished)
            throw Error("unexpected end of file");
        if (gz.Stream.Pending == 0)
            throw Error("footer is not found", "NoFooter");
        CheckFooter(gz, Nil);
        return result;
    }

    // ---- methods

    public static void Define(RClass zlib)
    {
        file = (RClass)zlib.K["GzipFile"].O;
        DN(Sing(zlib), "gzip", (s, b, a) => Compress(a));
        D1(Sing(zlib), "gunzip", (s, a) => Uncompress(a));

        var c = file;
        D0(c, "to_io", s => Open(s).Io);
        D0(c, "crc", s => (long)Open(s).Crc);
        D0(c, "mtime", s => Send(CObject.K["Time"], "at", Open(s).Time));
        D0(c, "level", s => (long)Open(s).Level);
        D0(c, "os_code", s => (long)Open(s).System);
        D0(c, "orig_name", s => Open(s).Name is { } name ? Send(name, "dup") : Nil);
        D0(c, "comment", s => Open(s).Comment is { } comment ? Send(comment, "dup") : Nil);
        foreach (var name in new[] { "close", "__close" }) // a subclass may have its own close
            D0(c, name, s => ((GzipObj)s.O).Stream.Codec == null ? Nil : Close(Open(s), true));
        D0(c, "finish", s => Close(Open(s), false));
        D0(c, "closed?", s => ((GzipObj)s.O).Io.IsNil);
        D0(c, "sync", s => Open(s).Sync);
        D1(c, "sync=", (s, a) =>
        {
            Open(s).Sync = Truthy(a);
            return a;
        });
        DefineWriter((RClass)zlib.K["GzipWriter"].O);
        DefineReader((RClass)zlib.K["GzipReader"].O);
    }

    static void DefineWriter(RClass c)
    {
        c.Allocator = c => new GzipObj(c, false);
        DN(c, "initialize", (s, b, a) =>
        {
            RHash options = null;
            if (a.Length > 1 && !a[^1].IsNil && TryConvert<RHash>(a[^1], "to_hash", "Hash") is { } last)
                (options, a) = ((RHash)last.O, a[..^1]);
            if (a.Length is 0 or > 3)
                throw ArgErr(a.Length, "1..3");
            var gz = (GzipObj)s.O;
            gz.Level = Zlib.Or(Zlib.At(a, 1), -1);
            gz.Stream = Zlib.Deflating(gz.Level, -15, 8, Zlib.Or(Zlib.At(a, 2), 0));
            gz.Stream.Closed = Closed; // by another thread
            gz.Io = a[0];
            Prepare(s, gz, options);
            return Nil;
        });
        static GzipObj Unwritten(Value s) => Open(s) is { HeaderDone: false } gz ? gz : throw Error("header is already written");
        static RString UpToZero(Value v)
        {
            var text = ToStr(v);
            int end = text.Sp.IndexOf((byte)0);
            return new(text.Sp[..(end < 0 ? text.L : end)].ToArray()) { Enc = text.Enc };
        }
        D1(c, "mtime=", (s, a) =>
        {
            var gz = Unwritten(s);
            long time = ToLong(Send(CObject, "Integer", a));
            if (time is < int.MinValue or > uint.MaxValue)
                throw Err(CRangeError, $"integer {time} too {(time < 0 ? "small" : "big")} to convert to 'unsigned int'");
            gz.Time = (uint)time;
            gz.TimeSet = true;
            return a;
        });
        D1(c, "orig_name=", (s, a) =>
        {
            Unwritten(s).Name = UpToZero(a);
            return a;
        });
        D1(c, "comment=", (s, a) =>
        {
            Unwritten(s).Comment = UpToZero(a);
            return a;
        });
        foreach (var name in new[] { "pos", "tell" })
            D0(c, name, s => Open(s).Stream.Codec.TotalIn);
        DA(c, "flush", 0, 1, (s, b, a) =>
        {
            var gz = Open(s);
            var flush = (ZFlush)Zlib.Or(Zlib.At(a, 0), (int)ZFlush.Sync);
            if (flush != ZFlush.None)
                gz.Stream.Run([], flush);
            PassOn(gz);
            if (Responds(gz.Io, "flush"))
                Send(gz.Io, "flush");
            return s;
        });
        DN(c, "write", (s, b, a) =>
        {
            var gz = Open(s);
            long total = 0;
            foreach (var v in a)
            {
                var text = StrOf(v);
                if (gz.Inside != null && gz.Inside != REnc.Binary)
                    text = Convert(text, text.Enc, gz.Inside, null);
                Write(gz, text.Sp);
                total += text.L;
            }
            return total;
        });
        D1(c, "putc", (s, a) =>
        {
            Write(Open(s), [ByteOf(a)]);
            return a;
        });
        foreach (var name in new[] { "<<", "print", "puts", "printf" })
            Def(c, name, ((RClass)CObject.K["IO"].O).M[name].Clone());
    }

    /// <summary>The first byte of a String, or that of a number.</summary>
    static byte ByteOf(Value v) => v.O is RString s && s.ByteAt(0) is var b and >= 0 ? (byte)b : (byte)ToInt(v);

    static void DefineReader(RClass c)
    {
        c.Allocator = c => new GzipObj(c, true);
        DN(c, "initialize", (s, b, a) =>
        {
            var options = Options(ref a);
            if (a.Length != 1)
                throw ArgErr(a.Length, 1);
            var gz = (GzipObj)s.O;
            gz.Stream.Codec = Inflater.Create(-15);
            gz.Stream.Closed = Closed;
            gz.Io = a[0];
            ReadHeader(gz);
            Prepare(s, gz, options);
            return Nil;
        });
        D0(c, "rewind", s =>
        {
            var gz = Open(s);
            Send(gz.Io, "seek", -(gz.Stream.Codec.TotalIn + gz.Stream.Pending), 1L);
            gz.Stream.Reset();
            (gz.Crc, gz.Line, gz.Unread, gz.FooterDone, gz.Sync) = (0, 0, 0, false, false);
            return 0L;
        });
        D0(c, "unused", s =>
        {
            var gz = (GzipObj)s.O;
            gz.Stream.CheckIdle();
            if (gz.Stream.Codec == null || !AtEnd(gz))
                return Nil;
            CheckFooter(gz, Nil);
            return gz.Stream.Pending == 0 ? Nil : Binary(gz.Stream.Input.ToArray());
        });
        D0(c, "lineno", s => (long)Open(s).Line);
        D1(c, "lineno=", (s, a) =>
        {
            Open(s).Line = ToInt(a);
            return a;
        });
        foreach (var name in new[] { "eof", "eof?" })
            D0(c, name, s =>
            {
                var gz = Open(s);
                while (!gz.Stream.Finished && gz.Stream.Filled == 0)
                    ReadMore(gz, Nil);
                return AtEnd(gz);
            });
        foreach (var name in new[] { "pos", "tell" })
            D0(c, name, s => Open(s).Stream.Codec.TotalOut - Open(s).Stream.Filled);

        static int Size(Value v) => ToInt(v) is >= 0 and var n ? n : throw Err(CArgumentError, $"negative length {ToInt(v)} given");
        static Value Buffer(Value v)
        {
            if (!v.IsNil)
                Fz(v.O as RString ?? throw WrongType(v));
            return v;
        }
        DA(c, "read", 0, 2, (s, b, a) =>
        {
            var gz = Open(s);
            var buffer = Buffer(Zlib.At(a, 1));
            return Zlib.At(a, 0).IsNil ? ReadAll(gz, buffer) : Read(gz, Size(a[0]), buffer);
        });
        DA(c, "readpartial", 1, 2, (s, b, a) =>
        {
            var gz = Open(s);
            int size = Size(a[0]);
            var buffer = Buffer(Zlib.At(a, 1));
            var into = buffer.O as RString;
            if (size == 0)
            {
                into?.Set([]);
                return into ?? Binary([]);
            }
            while (!gz.Stream.Finished && gz.Stream.Filled == 0)
                ReadMore(gz, buffer);
            if (!AtEnd(gz))
                return Take(gz, size, into);
            CheckFooter(gz, buffer);
            into?.Set([]);
            throw RT.AtEnd();
        });
        D0(c, "getc", s => ReadChar(Open(s)));
        D0(c, "readchar", s => ReadChar(Open(s)) is { IsNil: false } text ? text : throw RT.AtEnd());
        static Value NextByte(Value s) => Read(Open(s), 1, Nil).O is RString text ? (long)text.B[0] : Nil;
        D0(c, "getbyte", NextByte);
        D0(c, "readbyte", s => NextByte(s) is { IsNil: false } n ? n : throw RT.AtEnd());
        static Value PutBack(Value s, ReadOnlySpan<byte> bytes)
        {
            var gz = Open(s);
            gz.Stream.Unread(bytes);
            gz.Unread += bytes.Length;
            return Nil;
        }
        D1(c, "ungetbyte", (s, a) => PutBack(s, [ByteOf(a)]));
        D1(c, "ungetc", (s, a) =>
        {
            if (a.O == null)
                return PutBack(s, [ByteOf(a)]);
            var gz = Open(s);
            var text = ToStr(a);
            if (gz.Inside != null && gz.Inside != REnc.Binary)
                text = Convert(text, text.Enc, gz.Inside, null);
            return PutBack(s, text.Sp);
        });
        DN(c, "__gets", (s, b, a) => ReadLine(Open(s), a));
        DN(c, "__check_limit", (s, b, a) =>
        {
            CheckLimit(a, "each_line");
            return Nil;
        });
        DN(c, "gets", (s, b, a) =>
        {
            var line = ReadLine(Open(s), a);
            if (!line.IsNil)
                LastLine = line;
            return line;
        });
        DN(c, "readline", (s, b, a) =>
        {
            var line = ReadLine(Open(s), a);
            LastLine = line.IsNil ? throw RT.AtEnd() : line;
            return line;
        });
        UseMatchOfCaller(c, "gets", "readline");
        DN(c, "readlines", (s, b, a) =>
        {
            CheckLimit(a, "readlines");
            var lines = new RArray();
            while (ReadLine(Open(s), a) is { IsNil: false } line)
                lines.Push(line);
            return lines;
        });
        D0(c, "external_encoding", s => DataEncoding(Open(s)));
        D0(c, "__read_all", s => ReadAll(Open(s), Nil));
    }
}
