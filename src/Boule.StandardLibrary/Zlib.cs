using System.Numerics;
using Boule.Runtime;
using Boule.StandardLibrary.Compression;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

public sealed class ZStreamObj(RClass c, bool inflates) : RObject(c)
{
    internal readonly ZlibStream Stream = new();
    internal readonly bool Inflates = inflates;

    /// <summary>From the Adler-32 of a dictionary to the dictionary. Null if it does not inflate.</summary>
    internal readonly RHash Dictionaries = inflates ? new RHash() : null;

    /// <summary>The Mutex that deflate and inflate hold.</summary>
    internal RBasic Lock;
}

/// <summary>
/// Zlib, except for what takes a block, which is in lib/zlib.so.rb. It follows Ruby's zlib.c. The format itself is in Compression, and
/// GzipFile is in GzipFile.cs.
/// </summary>
static class Zlib
{
    const string LibraryVersion = "1.4";

    /// <summary>A newer gem than the one in CRuby 4.0.10 is in use. This is 3.3, which corrects some mistakes.</summary>
    internal static bool Newer;

    public static int Or(Value v, int usual) => v.IsNil ? usual : ToInt(v);

    public static Value At(Value[] a, int i) => i < a.Length ? a[i] : Nil;

    static ZlibStream Any(Value v) => ((ZStreamObj)v.O).Stream;

    static ZlibStream Ready(Value v) => Any(v) is { Codec: not null } s ? s : throw ZlibStream.NotReady();

    static ZlibStream Idle(Value v)
    {
        var s = Ready(v);
        s.CheckIdle();
        return s;
    }

    static RHash Dictionaries(Value v) => ((ZStreamObj)v.O).Dictionaries;

    public static ZlibStream Deflating(int level, int windowBits = 15, int memoryLevel = 8, int strategy = 0) =>
        new() { Codec = NewDeflater(level, windowBits, memoryLevel, strategy) };

    static Deflater NewDeflater(int level, int windowBits, int memoryLevel, int strategy) =>
        Deflater.Create(level, windowBits, memoryLevel, strategy) ?? throw ZlibStream.Error(ZResult.StreamError);

    static uint Sum(Value[] a, uint start, Func<uint, byte[], int, uint> add)
    {
        var data = At(a, 0);
        uint sum = start;
        if (At(a, 1) is { IsNil: false } given)
            sum = ToUInt(given);
        if (data.IsNil)
            return start;
        if (ClassOf(data).Is((RClass)CObject.K["IO"].O))
        {
            while (Send(data, "read", 8192L) is { IsNil: false } part)
            {
                var bytes = ToStr(part);
                sum = add(sum, bytes.B, bytes.L);
            }
            return sum;
        }
        var text = ToStr(data);
        return add(sum, text.B, text.L);
    }

    static uint ToUInt(Value v)
    {
        var n = BI(ToInteger(v));
        return n < BigInteger.One << 64 && n >= -(BigInteger.One << 63)
            ? (uint)(n & uint.MaxValue)
            : throw Err(CRangeError, "bignum too big to convert into 'unsigned long'");
    }

    static uint Adler(Value[] a) => Sum(a, 1, (sum, bytes, n) => Checksum.Adler32(sum, bytes.AsSpan(0, n)));

    /// <summary>Compresses this, or ends the stream if it is nil.</summary>
    static void Run(Value self, Value source, ZFlush flush)
    {
        var s = Ready(self);
        if (source.IsNil)
            s.Run([], ZFlush.Finish, Dictionaries(self));
        else if (ToStr(source) is var text && (flush != ZFlush.None || text.L > 0))
            s.Run(text.Sp, flush, Dictionaries(self));
    }

    /// <summary>Takes the output buffer that inflate(buffer:) was given, or forgets the last one.</summary>
    static void UseBuffer(ZlibStream s, RHash options, ref Value source)
    {
        var buffer = Nil;
        if (options != null)
            foreach (var (key, value) in options.Items())
                buffer = key.O == RSymbol.Get("buffer") ? value : throw Err(CArgumentError, $"unknown keyword: {Inspect(key)}");
        var given = buffer.IsNil ? null : ToStrItself(buffer);
        if (Newer)
        {
            if (!source.IsNil)
                source = ToStrItself(source);
            if (given != null)
            {
                if (given == source.O)
                    throw Err(CArgumentError, "cannot inflate into the input string");
                Fz(given);
            }
            if (given != s.Given)
                s.MoveTo(given);
            return;
        }
        bool same = given == s.Given && (given != null || !s.WasGiven);
        s.WasGiven = given != null;
        if (same)
            return;
        if (given != null)
        {
            Fz(given);
            given.Set([]);
        }
        s.DropOutput();
        s.Given = given;
    }

    /// <summary>Whether there is input left, which an empty String is enough to go on with.</summary>
    static bool Waits(ZlibStream s) => (Newer ? s.Pending : s.Codec.AvailIn) > 0;

    static void InflateMore(Value self, Value source)
    {
        var s = Ready(self);
        if (s.Finished)
        {
            if (!source.IsNil)
                s.Write(ToStr(source).Sp);
            return;
        }
        if (source.IsNil)
            s.Run([], ZFlush.Finish, Dictionaries(self));
        else if (ToStr(source) is var text && (text.L > 0 || Waits(s)))
            s.Run(text.Sp, ZFlush.Sync, Dictionaries(self));
    }

    /// <summary>What comes after the end belongs to the output too, but only for the next call.</summary>
    static void PassInput(ZlibStream s)
    {
        if (!s.Finished || s.Pending == 0)
            return;
        s.Write(s.Input);
        s.ForgetInput();
    }

    static Value InflateSome(Value self, Value[] a)
    {
        var options = Options(ref a);
        if (a.Length != 1)
            throw ArgErr(a.Length, 1);
        var s = Ready(self);
        UseBuffer(s, options, ref a[0]);
        bool wasFinished = s.Finished;
        InflateMore(self, a[0]);
        if (wasFinished && !a[0].IsNil && !(Newer && s.Given != null))
        {
            if (s.Given == null)
                return new RString([]) { Enc = REnc.Binary };
            s.Given.Set([]);
            return s.Given;
        }
        var text = s.Take();
        PassInput(s);
        return text;
    }

    public static void Define()
    {
        var zlib = (RClass)CObject.K["Zlib"].O;
        Newer = zlib.K["VERSION"].O.ToString() != "3.2.3";
        zlib.K["ZLIB_VERSION"] = new RString(LibraryVersion);
        foreach (var on in new[] { zlib, Sing(zlib) })
        {
            D0(on, "zlib_version", s => LibraryVersion);
            DA(on, "adler32", 0, 2, (s, b, a) => (long)Adler(a));
            DA(on, "crc32", 0, 2, (s, b, a) => (long)Sum(a, 0, (sum, bytes, n) => Checksum.Crc32(sum, bytes.AsSpan(0, n))));
            DA(on, "adler32_combine", 3, 3, (s, b, a) => (long)Checksum.CombineAdler32(ToUInt(a[0]), ToUInt(a[1]), ToLong(a[2])));
            DA(on, "crc32_combine", 3, 3, (s, b, a) =>
            {
                long length = ToLong(a[2]);
                if (Newer && length < 0)
                    throw Err(CArgumentError, "negative length");
                return (long)Checksum.CombineCrc32(ToUInt(a[0]), ToUInt(a[1]), length);
            });
            D0(on, "crc_table", s =>
            {
                var table = new RArray();
                foreach (uint n in Checksum.CrcTable)
                    table.Push(n);
                return table;
            });
        }
        foreach (var name in new[] { "zlib_version", "adler32", "crc32", "adler32_combine", "crc32_combine", "crc_table" })
            Send(zlib, "private", RSymbol.Get(name));
        foreach (var name in new[] { "ZStream", "GzipFile" })
            ((RClass)zlib.K[name].O).Allocator = c => throw Err(CTypeError, $"allocator undefined for {c.Label}");
        DefineStream((RClass)zlib.K["ZStream"].O);
        DefineDeflate((RClass)zlib.K["Deflate"].O);
        DefineInflate((RClass)zlib.K["Inflate"].O);
        GzipFile.Define(zlib);
    }

    static void DefineStream(RClass c)
    {
        D0(c, "avail_out", s => (long)Any(s).Room);
        D1(c, "avail_out=", (s, a) =>
        {
            int size = ToInt(a);
            if (size < 0)
                throw Err(CArgumentError, Newer ? "negative size" : "negative string size (or size too big)");
            Idle(s).GiveRoom(size);
            return a;
        });
        D0(c, "avail_in", s => (long)Any(s).Pending);
        D0(c, "total_in", s => Ready(s).Codec.TotalIn);
        D0(c, "total_out", s => Ready(s).Codec.TotalOut);
        D0(c, "data_type", s => (long)Ready(s).Codec.DataType);
        D0(c, "adler", s => (long)Ready(s).Codec.Adler);
        D0(c, "finished?", s => Ready(s).Finished);
        D0(c, "stream_end?", s => Ready(s).Finished);
        D0(c, "closed?", s => Any(s).Codec == null);
        D0(c, "ended?", s => Any(s).Codec == null);
        foreach (var name in new[] { "close", "end" })
            D0(c, name, s =>
            {
                Idle(s).Close();
                return Nil;
            });
        D0(c, "reset", s =>
        {
            Ready(s).Reset();
            return Nil;
        });
        D0(c, "flush_next_in", s =>
        {
            Any(s).CheckIdle();
            return Any(s).TakeInput();
        });

        // for the methods in lib/zlib.so.rb
        D0(c, "__take", s =>
        {
            Any(s).CheckIdle();
            return Any(s).Take();
        });
        DA(c, "__run", 2, 2, (s, b, a) =>
        {
            Run(s, a[0], (ZFlush)Or(a[1], 0));
            return Ready(s).Take();
        });
        // with a block: start, then next until it is nil, and stop in any case
        DA(c, "__start", 2, 2, (s, b, a) =>
        {
            var flush = a[0].IsNil ? ZFlush.Finish : (ZFlush)Or(a[1], 0);
            Ready(s).Start(a[0].IsNil ? [] : ToStr(a[0]).Sp, flush, true);
            return Nil;
        });
        D0(c, "__next", s => Ready(s).Next(Dictionaries(s)) is { } part ? part : Nil);
        D0(c, "__stop", s =>
        {
            Any(s).Stop();
            return Nil;
        });
        D0(c, "__lock", s =>
        {
            var o = (ZStreamObj)s.O;
            if (o.Lock == null)
                Interlocked.CompareExchange(ref o.Lock, (RBasic)Send(CObject.K["Mutex"], "new").O, null);
            return o.Lock;
        });
    }

    static void DefineDeflate(RClass c)
    {
        c.Allocator = c => new ZStreamObj(c, false);
        DA(c, "initialize", 0, 4, (s, b, a) =>
        {
            Any(s).Codec = NewDeflater(Or(At(a, 0), -1), Or(At(a, 1), 15), Or(At(a, 2), 8), Or(At(a, 3), 0));
            return Nil;
        });
        D1(c, "initialize_copy", (s, a) =>
        {
            if (a.O is not ZStreamObj { Inflates: false })
                throw Err(CTypeError, $"wrong argument type {Named(a)} (expected zstream)");
            if (a.O != s.O)
                Any(s).CopyFrom(Ready(a));
            return s;
        });
        DA(Sing(c), "__deflate", 1, 2, (s, b, a) =>
        {
            var text = ToStr(a[0]);
            var stream = Deflating(Or(At(a, 1), -1));
            stream.Run(text.Sp, ZFlush.Finish);
            stream.Close();
            return stream.Take();
        });
        D1(c, "<<", (s, a) =>
        {
            Run(s, a, ZFlush.None);
            return s;
        });
        // level, strategy, whether it is the first call, whether there is a block
        DA(c, "__params", 4, 4, (s, b, a) => Ready(s).SetParameters(Or(a[0], -1), Or(a[1], 0), Truthy(a[2]), Truthy(a[3])) is { } part ? part : Nil);
        D0(c, "__end_part", s =>
        {
            Any(s).EndPart();
            return Nil;
        });
        D1(c, "set_dictionary", SetDictionary);
    }

    static Value SetDictionary(Value self, Value dictionary)
    {
        Ready(self).SetDictionary(ToStr(dictionary));
        return dictionary;
    }

    static void DefineInflate(RClass c)
    {
        c.Allocator = c =>
        {
            var o = new ZStreamObj(c, true);
            if (!Newer)
                IvPut(o, "@dictionaries", o.Dictionaries);
            return o;
        };
        DA(c, "initialize", 0, 1, (s, b, a) =>
        {
            Any(s).Codec = Inflater.Create(Or(At(a, 0), 15)) ?? throw ZlibStream.Error(ZResult.StreamError);
            return Nil;
        });
        D1(Sing(c), "__inflate", (s, a) =>
        {
            var text = ToStr(a);
            var stream = new ZlibStream { Codec = Inflater.Create(15) };
            stream.Run(text.Sp, ZFlush.Sync);
            stream.Run([], ZFlush.Finish);
            return stream.Take();
        });
        D1(c, "add_dictionary", (s, a) =>
        {
            Send(Dictionaries(s), "[]=", (long)Adler([a]), a);
            return s;
        });
        DN(c, "__inflate", (s, b, a) => InflateSome(s, a));
        // with a block: takes the options and returns the text
        DN(c, "__inflate_parts", (s, b, a) =>
        {
            var options = Options(ref a);
            if (a.Length != 1)
                throw ArgErr(a.Length, 1);
            UseBuffer(Ready(s), options, ref a[0]);
            return a[0].IsNil ? Nil : ToStrItself(a[0]);
        });
        D0(c, "__waits?", s => Waits(Ready(s)));
        D0(c, "__gives_rest?", s => Newer && Any(s).Given != null);
        D0(c, "__pass_input", s =>
        {
            PassInput(Ready(s));
            return Nil;
        });
        D1(c, "<<", (s, a) =>
        {
            InflateMore(s, a);
            PassInput(Ready(s));
            return s;
        });
        D1(c, "sync", (s, a) => Ready(s).Synchronize(ToStr(a)));
        D0(c, "sync_point?", s => ((Inflater)Idle(s).Codec).AtSyncPoint);
        D1(c, "set_dictionary", SetDictionary);
    }
}
