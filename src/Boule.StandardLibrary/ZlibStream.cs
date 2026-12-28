using Boule.Runtime;
using Boule.StandardLibrary.Compression;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>
/// A codec with its input and output, like struct zstream in Ruby's zlib.c. How much room the output gets each time follows zlib.c too,
/// because data that is only stored is cut into blocks of that size.
/// </summary>
sealed class ZlibStream
{
    const int FirstRoom = 1024,
        MostRoom = 16384,
        LeastRoom = 2048;

    public const int PartSize = MostRoom; // of what a block gets

    /// <summary>Null before initialize and after close.</summary>
    public ZCodec Codec;

    public bool Finished;
    int busy; // 1 while a thread uses the codec
    ZCodec used; // that it uses. Another thread may close the stream meanwhile

    /// <summary>What to raise if the stream has been closed.</summary>
    public Func<RubyError> Closed = NotReady;

    // what the codec has not read yet
    byte[] input = [];
    int inputStart,
        inputEnd;

    // what it has written. Null if there is no buffer
    byte[] output;
    int outputStart,
        outputEnd,
        capacity; // of Ruby's String, which decides about the room

    /// <summary>The String that the caller gave for the output. Until all of the output is taken, it shows what there is.</summary>
    public RString Given;

    /// <summary>
    /// The last inflate was given a String. The older zlib forgets the output at the next one without, even what came after that String was taken.
    /// </summary>
    public bool WasGiven;

    /// <summary>How much the codec may write.</summary>
    public int Room;

    public int Pending => inputEnd - inputStart;
    public ReadOnlySpan<byte> Input => input.AsSpan(inputStart, Pending);
    public int Filled => outputEnd - outputStart;
    public ReadOnlySpan<byte> Output => output.AsSpan(outputStart, Filled);

    ZFlush flush;
    bool parts, // what is written goes to a block, part by part
        given; // a part went to it, and the buffer is to be emptied
    bool over;

    public static RClass Named(string name) => (RClass)((RClass)CObject.K["Zlib"].O).K[name].O;

    public static RubyError Error(ZResult result, string message = null) =>
        result switch
        {
            ZResult.StreamEnd => Err(Named("StreamEnd"), message ?? "stream end"),
            ZResult.NeedDict => Err(Named("NeedDict"), message ?? "need dictionary"),
            ZResult.StreamError => Err(Named("StreamError"), message ?? "stream error"),
            ZResult.DataError => Err(Named("DataError"), message ?? "data error"),
            _ => Err(Named("BufError"), message ?? "buffer error"),
        };

    static ZResult Check(ZResult result, ZCodec codec) => result == ZResult.Ok ? result : throw Error(result, codec.Message);

    // ---- input

    public void Append(ReadOnlySpan<byte> data)
    {
        if (inputEnd + data.Length > input.Length)
        {
            int size = Pending + data.Length;
            var to = size > input.Length ? new byte[Math.Max(size, Math.Min(2L * input.Length, Array.MaxLength))] : input;
            Input.CopyTo(to);
            (input, inputStart, inputEnd) = (to, 0, Pending);
        }
        data.CopyTo(input.AsSpan(inputEnd));
        inputEnd += data.Length;
    }

    public void Discard(int length) => inputStart = Math.Min(inputStart + length, inputEnd);

    public void ForgetInput() => inputStart = inputEnd = 0;

    public RString TakeInput()
    {
        var s = Binary(Input.ToArray());
        ForgetInput();
        return s;
    }

    // ---- output

    static RString Binary(byte[] bytes, int length = -1) => new(bytes, length) { Enc = REnc.Binary };

    /// <summary>Makes sure that so many bytes fit behind the output.</summary>
    void Reserve(int more)
    {
        int size = checked(Filled + more);
        if (output != null && outputEnd + more <= output.Length)
            return;
        var to = output;
        if (output == null || size > output.Length)
            // more than was asked for, so that a long output is not copied each time
            to = GC.AllocateUninitializedArray<byte>((int)Math.Clamp(output == null ? 0 : output.Length * 3L / 2, size, Math.Max(size, Array.MaxLength)));
        output.AsSpan(outputStart, Filled).CopyTo(to);
        (output, outputStart, outputEnd) = (to, 0, Filled);
    }

    /// <summary>Sets how much the codec may write next.</summary>
    public void GiveRoom(int size)
    {
        if (output != null && Room == size)
            return;
        capacity = checked(Filled + size);
        Reserve(size);
        Room = size;
    }

    void GiveMoreRoom()
    {
        if (output == null)
        {
            GiveRoom(FirstRoom);
            return;
        }
        if (capacity - Filled < MostRoom)
        {
            int more = Math.Max(Filled / 2, LeastRoom);
            capacity = checked(Filled + more);
            Room = Math.Min(more, MostRoom);
        }
        else
            Room = MostRoom;
        Reserve(Room);
    }

    /// <summary>Writes something that does not come from the codec.</summary>
    public void Write(ReadOnlySpan<byte> data)
    {
        Adopt();
        if (output == null)
            (capacity, Room) = (data.Length, 0);
        else if (capacity < Filled + data.Length)
            (capacity, Room) = (Filled + data.Length, 0);
        else
            Room = Math.Max(Room - data.Length, 0);
        Reserve(data.Length);
        data.CopyTo(output.AsSpan(outputEnd));
        outputEnd += data.Length;
        Show();
    }

    /// <summary>The program may have changed the String that it gave, and this is the output then.</summary>
    void Adopt()
    {
        if (Given == null)
            return;
        var now = Given.Settled.Sp;
        if (now.SequenceEqual(Output))
            return;
        output = now.ToArray();
        (outputStart, outputEnd, capacity, Room) = (0, output.Length, output.Length, 0);
    }

    void Show() => Given?.Set(Output.ToArray());

    /// <summary>Gives the output another String, or none. What the program has not got yet stays.</summary>
    public void MoveTo(RString given)
    {
        Adopt();
        Given = given;
        Room = 0;
        Show();
    }

    /// <summary>Puts something in front of the output.</summary>
    public void Unread(ReadOnlySpan<byte> data)
    {
        GiveRoom(data.Length);
        Room = 0;
        if (outputStart < data.Length)
        {
            var to = new byte[Filled + data.Length + LeastRoom];
            Output.CopyTo(to.AsSpan(data.Length + LeastRoom));
            (output, outputStart, outputEnd) = (to, data.Length + LeastRoom, to.Length);
        }
        outputStart -= data.Length;
        data.CopyTo(output.AsSpan(outputStart));
    }

    public RString Take()
    {
        Adopt();
        var s = Given;
        if (s == null)
            s = outputStart == 0 && output != null ? Binary(output, outputEnd) : Binary(Output.ToArray());
        DropOutput();
        return s;
    }

    public void DropOutput()
    {
        (output, Given) = (null, null);
        outputStart = outputEnd = Room = 0;
    }

    /// <param name="into">Null for a new String.</param>
    public RString Take(int length, RString into)
    {
        if (length >= Filled && into == null)
            return Take();
        length = Math.Min(length, Filled);
        var bytes = Output[..length].ToArray();
        outputStart += length;
        Room = Math.Clamp(capacity - Filled, 0, MostRoom);
        if (into == null)
            return Binary(bytes);
        into.Set(bytes);
        return into;
    }

    // ---- the codec

    /// <summary>Lets the codec read all of this and what was left before.</summary>
    /// <param name="dictionaries">From the Adler-32 of a dictionary to the dictionary, or null.</param>
    public void Run(ReadOnlySpan<byte> data, ZFlush flush, RHash dictionaries = null)
    {
        Start(data, flush, false);
        try
        {
            Next(dictionaries);
        }
        finally
        {
            Stop();
        }
    }

    public void Start(ReadOnlySpan<byte> data, ZFlush flush, bool parts)
    {
        Occupy();
        (this.flush, this.parts, over, given) = (flush, parts, false, false);
        Adopt();
        Append(data);
    }

    /// <summary>Raises if the codec is in use already.</summary>
    void Occupy()
    {
        if (Interlocked.Exchange(ref busy, 1) != 0)
            throw InProgress();
        used = Codec;
        if (used != null)
            return;
        Volatile.Write(ref busy, 0);
        throw Closed();
    }

    /// <summary>For what the older zlib allowed while the codec is in use.</summary>
    public void CheckIdle()
    {
        if (Zlib.Newer && Volatile.Read(ref busy) != 0)
            throw InProgress();
    }

    static RubyError InProgress() => Err(Named("InProgressError"), "zlib stream is in progress");

    /// <summary>For what changes the codec in one step.</summary>
    public T With<T>(Func<ZCodec, T> change)
    {
        Occupy();
        try
        {
            return change(used);
        }
        finally
        {
            Volatile.Write(ref busy, 0);
        }
    }

    public static RubyError NotReady() => Err(Named("Error"), "stream is not ready");

    /// <summary>After Next has returned null, or if the block is left before that.</summary>
    public void Stop()
    {
        EndPart();
        Show();
        Volatile.Write(ref busy, 0);
    }

    /// <summary>After a part has been used, or if the block is left before that.</summary>
    public void EndPart()
    {
        if (given)
            NextPart();
    }

    void NextPart()
    {
        given = false;
        outputStart = outputEnd = 0;
        if (Given == null)
            output = null;
        Room = 0;
        GiveRoom(MostRoom);
    }

    /// <summary>Runs the codec until there is a part for the block, or until it is done and the result is null.</summary>
    public RString Next(RHash dictionaries)
    {
        if (given)
            NextPart();
        else if (Room == 0 && MoreRoom() is { } first)
            return first;
        while (!over)
        {
            var result = RunCodec();
            if (result == ZResult.StreamEnd)
                Finished = over = true;
            else if (result == ZResult.NeedDict && dictionaries != null && dictionaries.Try(used.Adler, out var known) && !known.IsNil)
            {
                Check(used.SetDictionary(ToStr(known).Sp), used);
                over = Zlib.Newer && used.AvailIn == 0; // the older zlib raises a BufError then
            }
            else if (result is not (ZResult.Ok or ZResult.BufError))
                throw Error(result, used.Message);
            else if (Room > 0 || used is Inflater && used.AvailIn == 0)
            {
                over = true;
                // a second flush has nothing to do, which is an error only in the older zlib
                if (result == ZResult.BufError && !(Zlib.Newer && used is Deflater && used.AvailIn == 0))
                    throw Error(result, used.Message);
            }
            else if (MoreRoom() is { } part)
                return part;
        }
        return null;
    }

    /// <summary>Returns a part for the block if there is enough for one, and then makes room when it has been used.</summary>
    RString MoreRoom()
    {
        if (!parts || output == null)
            GiveMoreRoom();
        else if (Filled < MostRoom)
            GiveRoom(MostRoom - Filled);
        else
        {
            given = true;
            var part = Given ?? Binary(null, 0);
            part.Set(Output.ToArray());
            return part;
        }
        return null;
    }

    ZResult RunCodec()
    {
        Reserve(Room);
        (used.Input, used.NextIn, used.AvailIn) = (input, inputStart, Pending);
        (used.Output, used.NextOut, used.AvailOut) = (output, outputEnd, Room);
        try
        {
            return used.Run(flush);
        }
        finally
        {
            (inputStart, outputEnd, Room) = (used.NextIn, used.NextOut, used.AvailOut);
        }
    }

    /// <summary>
    /// Changes the parameters, for which the codec first writes what it has. Returns a part for the block, or null when it is done.
    /// </summary>
    /// <param name="first">Whether this is the first call. The next ones go on after a part.</param>
    public RString SetParameters(int level, int strategy, bool first, bool parts) =>
        With(codec =>
        {
            this.parts = parts;
            if (given)
                NextPart();
            else if (first && Room == 0 && MoreRoom() is { } pending)
                return pending;
            while (true)
            {
                Reserve(Room);
                // what is left of the input is not for the codec yet
                (codec.Input, codec.NextIn, codec.AvailIn) = ([], 0, 0);
                (codec.Output, codec.NextOut, codec.AvailOut) = (output, outputEnd, Room);
                var result = ((Deflater)codec).SetParameters(level, strategy);
                (outputEnd, Room) = (codec.NextOut, codec.AvailOut);
                if (result != ZResult.BufError)
                {
                    Check(result, codec);
                    return null;
                }
                if (WarningLevel == 2)
                    Warn("deflateParams() returned Z_BUF_ERROR");
                if (MoreRoom() is { } part)
                    return part;
            }
        });

    public void SetDictionary(RString dictionary) => With(codec => Check(codec.SetDictionary(dictionary.Sp), codec));

    /// <summary>Looks for a place where inflating can start again, in what was left and in this.</summary>
    public bool Synchronize(RString data) =>
        With(codec =>
        {
            if (Pending > 0)
            {
                if (Find(codec))
                {
                    Append(data.Sp);
                    return true;
                }
                ForgetInput();
            }
            if (data.L == 0)
                return false;
            Append(data.Sp);
            if (Find(codec))
                return true;
            ForgetInput();
            return false;
        });

    bool Find(ZCodec codec)
    {
        (codec.Input, codec.NextIn, codec.AvailIn) = (input, inputStart, Pending);
        var result = ((Inflater)codec).Synchronize();
        inputStart = codec.NextIn;
        return result is ZResult.Ok or ZResult.DataError ? result == ZResult.Ok : throw Error(result, codec.Message);
    }

    public void Reset()
    {
        With(codec => Check(codec.Reset(), codec));
        (Finished, Given, WasGiven) = (false, null, false);
        DropOutput();
        ForgetInput();
    }

    public void Close()
    {
        bool idle = Interlocked.Exchange(ref busy, 1) == 0; // otherwise another thread still uses the codec, and only it
        var codec = Codec;
        (Codec, Finished) = (null, false);
        if (!idle)
            return;
        ForgetInput();
        (codec as Deflater)?.Release();
        Volatile.Write(ref busy, 0);
    }

    /// <summary>Takes over the state of another stream.</summary>
    public void CopyFrom(ZlibStream other)
    {
        Codec = other.With(codec => codec.Copy());
        Finished = other.Finished;
        (input, inputStart, inputEnd) = (other.Input.ToArray(), 0, other.Pending);
        (outputStart, outputEnd, capacity) = (0, other.Filled, other.capacity);
        output = other.output == null ? null : other.Output.ToArray();
        Room = other.Room;
    }
}
