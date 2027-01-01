using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// A Ruby string: a mutable byte buffer with an encoding. Only B[0..L] is meaningful.
///
/// Another thread can change a String at any time (see <see cref="RShared"/>), unless it is frozen. Whoever needs more than one of these
/// members therefore reads them from <see cref="Settled"/>, which is what RT.S, ToStr and StrOf return, too. A String that others may know is
/// changed with the methods under "changing". Setting Enc is only for new strings.
/// </summary>
public sealed class RString : RShared
{
    /// <summary>What literals and new strings get. Null until the encodings have been created.</summary>
    public static REnc DefaultEnc;

    public byte[] B
    {
        [MethodImpl(256)]
        get => Unsafe.As<byte[]>(Content);
        private set => Content = value;
    }

    public int L { get; private set; }

    /// <summary>Its contents belong to another one now.</summary>
    protected override void Forget() => (B, L) = ([], 0);

    /// <summary>
    /// A match or a settled string still refers to this buffer. Appending is fine, because they know their own length, and so is taking
    /// a new buffer. Changing bytes in place is not.
    /// </summary>
    internal bool Shared
    {
        get => shared;
        set => shared = value;
    }

    /// <summary>For those who keep the buffer. Even a C extension that has had it before gets another one then to write into.</summary>
    internal void Share()
    {
        Shared = true;
        if (!RT.Threads) // otherwise the string is settled, so no C extension has the buffer, or frozen
            flags &= unchecked((byte)~IsInC);
    }

    /// <summary>Share, or false if the bytes may still change where they are.</summary>
    internal bool TryShare()
    {
        if ((flags & IsLoose) != 0 || Locked)
            return false;
        Shared = true;
        return true;
    }

    byte encoding,
        flags;
    bool shared;

    const byte IsFromNet = 1,
        IsHeld = 2,
        IsLocked = 4,
        IsInC = 8,
        IsEnded = 16,
        IsLoose = 32;

    /// <summary>
    /// The bytes can change without this object noticing: native code has had the address of this buffer at some time, and may have kept it, or this only
    /// shows for a moment what another String has.
    /// </summary>
    RString Loosely()
    {
        flags |= IsLoose;
        return this;
    }

    /// <summary>Made from a .NET string, which is why it is frozen. Only for the error message.</summary>
    internal bool FromNet
    {
        get => (flags & IsFromNet) != 0;
        init => flags = value ? IsFromNet : (byte)0;
    }

    /// <summary>.NET has passed it as a RubyString, and gets that object back.</summary>
    internal bool Held => (flags & IsHeld) != 0;

    internal void SetHeld()
    {
        using (Hold())
            flags |= IsHeld;
    }

    /// <summary>
    /// An IO::Buffer changes this string, so nobody else may. Frozen is set as well, because every method that changes a string looks at that.
    /// </summary>
    internal bool Locked => (flags & IsLocked) != 0;

    /// <summary>
    /// A C extension may have the address of the bytes, so they must stay where they are until the string gets others, and can change at any time.
    /// </summary>
    bool InC => (flags & IsInC) != 0;

    /// <summary>
    /// The buffer that C has got a zero after the bytes, and only C can have written there since. If it is gone, C has written more bytes and is about to say
    /// so with rb_str_set_len.
    /// </summary>
    bool Ended => (flags & (IsInC | IsEnded)) == (IsInC | IsEnded);

    /// <summary>The bytes end somewhere else, or others than C have written after them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void ForgetEnd() => flags &= unchecked((byte)~IsEnded);

    /// <summary>
    /// The number of the thread where C has the address of some string and has not called anything since, or 0. In CRuby no other thread runs then.
    /// </summary>
    internal static volatile int Looker;

    /// <summary>
    /// C in another thread may be reading or writing these bytes, and relies on the zero after them. A string that it had long ago counts as well.
    /// Only the holder asks this.
    /// </summary>
    bool IsBusyInC => InC && Looker is not 0 and var looker && looker != Environment.CurrentManagedThreadId;

    /// <summary>What frozen? says.</summary>
    internal bool IsFrozen => Frozen && !Locked;

    /// <summary>
    /// What is known about the contents, in one number so that no thread sees half of it. The lowest two bits are the range: 0 unknown,
    /// 1 ASCII only, 2 valid, 3 broken. Above is the number of characters plus 1, or 0 if it is unknown.
    /// </summary>
    int facts;

    /// <summary>Among the facts: a thread has already read the contents without finding out more.</summary>
    const int ReadOnce = 4;

    /// <summary>Among the facts: it comes from a literal or Symbol#to_s, and nobody has changed it, so that +@ copies it. Every change sets the facts to 0.</summary>
    const int Untouched = 1 << 30;

    internal bool IsUntouchedLiteral => (facts & Untouched) != 0;

    internal RString AsLiteral()
    {
        facts |= Untouched;
        return this;
    }

    public RString(byte[] b, int l = -1)
        : base(RT.CString)
    {
        B = b;
        L = l < 0 ? b.Length : l;
    }

    /// <summary>In UTF-8. For a name, or a message with names in it, use NameText.Text.</summary>
    public RString(string s)
        : this(RawText.Bytes(s)) { }

    /// <summary>For Settled.</summary>
    RString(RClass c, byte[] b, int l, byte encoding, int facts, int version)
        : base(c)
    {
        B = b;
        L = l;
        this.encoding = encoding;
        this.facts = facts;
        VersionOfOrigin = version;
        Frozen = Shared = true;
    }

    public REnc Enc
    {
        get => REnc.ByNumber[encoding] ?? DefaultEnc;
        set
        {
            if (Ended && Enc.MinLength < value.MinLength)
                ForgetEnd(); // the zero has to be longer
            encoding = NumberOf(value);
            facts = 0;
        }
    }

    /// <summary>The number of an encoding takes less space than a reference. 0 means DefaultEnc.</summary>
    static byte NumberOf(REnc e) => e == null || e == DefaultEnc ? (byte)0 : e.Number;

    // ---- reading what other threads change

    /// <summary>Whether another thread could change it.</summary>
    bool CanChange
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        // Unlock changes Frozen before Locked, so looking again tells whether it ran in between
        get => RT.Threads && (!Volatile.Read(ref Frozen) || Locked || !Volatile.Read(ref Frozen));
    }

    /// <summary>
    /// This string, or if another thread could change it, one with the present contents that stays as it is. It is only for reading: it is
    /// frozen, and the program must never get it. A long one shares the bytes, because who changes a string leaves those alone that a reader
    /// may have.
    /// </summary>
    public RString Settled
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => CanChange ? Settle(false) : this;
    }

    /// <summary>Whether it has other contents than when this was settled.</summary>
    internal bool HasChangedSince(RString settled) => settled != this && !IsStill(settled.VersionOfOrigin);

    /// <summary>Settled, or what it returned the last time if that is still right.</summary>
    internal RString SettledAfter(RString last) =>
        !CanChange ? this
        : last != null && last != this && last.B == B && !Locked && !InC && IsStill(last.VersionOfOrigin) ? last
        : Settle(false);

    /// <summary>Settled, for those who need the number of characters: this string remembers it.</summary>
    internal RString Counted
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => CanChange ? Settle(true) : this;
    }

    /// <summary>Up to this length, copying costs less than telling the writers to leave the bytes alone, or to remember what was found out.</summary>
    const int Short = 64;

    [MethodImpl(MethodImplOptions.NoInlining)]
    RString Settle(bool count)
    {
        if (IsStable(out int version) && L <= Short)
        {
            var (all, length, number, facts) = (B, L, encoding, this.facts);
            var copy = new byte[Math.Min((uint)length, Short)];
            if (copy.Length <= all.Length)
            {
                all.AsSpan(0, copy.Length).CopyTo(copy);
                if (Unchanged(version))
                    return new(Class, copy, copy.Length, number, Locked || InC ? 0 : facts, version);
            }
        }
        return SettleAndLearn(count);
    }

    /// <summary>Settle, where this string remembers what was found out.</summary>
    RString SettleAndLearn(bool count)
    {
        int seen = Look(out var b, out int l, out byte e, out int known);
        if (known < 0)
            return new(Class, b, l, e, 0, seen);
        var now = new RString(Class, b, l, e, known, seen);
        now.flags |= (byte)(flags & IsLoose);
        if (count)
            now.Chars();
        else if ((known & 3) == 0)
        {
            // what is found out about a settled string would be lost, but for a long one that changes before it is read again it takes too long
            if ((known & ~Untouched) == 0 && l > Short)
                now.facts = known | ReadOnce;
            else
                _ = now.Range;
        }
        if (now.facts != known && TryHoldAt(seen))
        {
            facts = now.facts;
            Release(seen); // the contents are still the same
        }
        return now;
    }

    /// <summary>
    /// Reads everything as it is at one moment, and returns the version. Nobody will change these bytes in the buffer afterwards. If an IO::Buffer or
    /// a C extension could, they are a copy, and known is -1.
    /// </summary>
    int Look(out byte[] b, out int l, out byte e, out int known)
    {
        var wait = new Patience();
        while (true)
        {
            int now = Stable(ref wait);
            (b, l, e, known) = (B, L, encoding, facts);
            if (Locked || InC)
            {
                b = Raw.ToArray();
                l = b.Length;
                known = -1;
            }
            else if (!Shared)
            {
                // Who changes bytes in place takes hold first and then looks at Shared, so either that thread sees this or the
                // version is another one below.
                Shared = true;
                Interlocked.MemoryBarrier();
            }
            if (Unchanged(now, ref wait))
                return now;
        }
    }

    /// <summary>The bytes at this moment.</summary>
    public Span<byte> Sp
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => CanChange ? SettledBytes() : B.AsSpan(0, L);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    Span<byte> SettledBytes()
    {
        Look(out var b, out int l, out _, out _);
        return b.AsSpan(0, l);
    }

    /// <summary>
    /// What a function reads from this string at one moment. Unlike with Settled, who changes bytes in place does not have to copy a long string
    /// afterwards, so this is for those who need little of it. The function can run more than once, so it must not run Ruby code, and what it returns must not
    /// refer to the string that it gets.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T Glance<A, T>(A arg, Func<RString, A, T> read) => CanChange ? GlanceAtShared(arg, read) : read(this, arg);

    [MethodImpl(MethodImplOptions.NoInlining)]
    T GlanceAtShared<A, T>(A arg, Func<RString, A, T> read)
    {
        for (int tries = 0; tries < 5 && L > Short && !Locked; tries++)
        {
            if (!IsStable(out int seen))
                continue;
            var (b, l, e, known) = (B, L, encoding, facts);
            if (!Unchanged(seen))
                continue;
            var now = new RString(Class, b, l, e, known, seen).Loosely();
            T found;
            try
            {
                found = read(now, arg);
            }
            catch when (!Unchanged(seen))
            {
                continue;
            }
            if (!Unchanged(seen))
                continue;
            if (now.facts != known && TryHoldAt(seen))
            {
                facts = now.facts;
                Release(seen); // the contents are still the same
            }
            return found;
        }
        return read(Settled, arg);
    }

    /// <summary>Both strings as they are at one moment.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static (RString, RString) Together(RString a, RString b) => RT.Threads ? SettleBoth(a, b) : (a, b);

    static (RString, RString) SettleBoth(RString a, RString b)
    {
        var wait = new Patience();
        while (true)
        {
            var (x, y) = (a.Settled, b.Settled);
            if (x == a || y == b || a.IsStill(x.VersionOfOrigin))
            {
                wait.Done(a);
                return (x, y);
            }
            wait.Again(a);
        }
    }

    /// <summary>Whether both have the same text.</summary>
    internal static bool Same(RString a, RString b)
    {
        if (!RT.Threads)
            return a.B.AsSpan(0, a.L).SequenceEqual(b.B.AsSpan(0, b.L)) && (a.encoding == b.encoding || SameKind(a, b));
        // mostly this is enough, without new objects
        if (a.IsStable(out int seenA) && b.IsStable(out int seenB))
        {
            bool same = a.Raw.SequenceEqual(b.Raw);
            if (a.Unchanged(seenA) && b.Unchanged(seenB) && (!same || a.encoding == b.encoding))
                return same;
        }
        (a, b) = Together(a, b);
        return a.Sp.SequenceEqual(b.Sp) && SameKind(a, b);
    }

    /// <summary>The bytes, for those who look afterwards whether they were right: another thread may be changing them.</summary>
    Span<byte> Raw
    {
        get
        {
            var all = B;
            return all.AsSpan(0, Math.Min(L, all.Length));
        }
    }

    internal int HashOfBytes()
    {
        if (CanChange && IsStable(out int seen))
        {
            int found = Hash(Raw);
            if (Unchanged(seen))
                return found;
        }
        return Hash(Sp);

        static int Hash(ReadOnlySpan<byte> bytes)
        {
            var h = new HashCode();
            h.AddBytes(bytes);
            return h.ToHashCode();
        }
    }

    static bool SameKind(RString a, RString b) => ReferenceEquals(a.Enc, b.Enc) || a.L == 0 || a.Ascii && b.Ascii;

    // For "#{}", if its parts are Strings and Integers that fit together: PartLength of each, then PutPart of each, then OfParts.

    /// <summary>How many bytes a part takes, about: another thread may be changing it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static long PartLength(Value v) => v.O == null ? LengthOf(v.N) : Unsafe.As<RString>(v.O).L;

    /// <summary>
    /// Writes a part and returns where the next one goes, or a negative number if it is not so simple: an encoding does not contain ASCII, there
    /// are other characters in two encodings, or another thread changes the part.
    /// </summary>
    /// <param name="number">The encoding so far: US-ASCII at first, then that of the first String in another one, or of the first with other characters.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int PutPart(byte[] all, int at, Value v, ref byte number)
    {
        if (at < 0)
            return at;
        if (v.O == null)
            return PutDigits(all, at, v.N);
        var t = Unsafe.As<RString>(v.O);
        if (!t.IsStable(out int seen))
            return -1;
        var from = t.B;
        int length = t.L;
        if (t.encoding != number && !t.Joins(all.AsSpan(0, at), ref number) || (uint)length > (uint)from.Length || length > all.Length - at)
            return -1;
        if (length <= 8)
            for (int i = 0; i < length; i++)
                all[at + i] = from[i];
        else
            Buffer.BlockCopy(from, 0, all, at, length);
        return t.Unchanged(seen) ? at + length : -1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int PutDigits(byte[] all, int at, long n) =>
        System.Buffers.Text.Utf8Formatter.TryFormat(n, all.AsSpan(at), out int length) ? at + length : -1;

    bool Joins(ReadOnlySpan<byte> before, ref byte number)
    {
        if (encoding != 0 && !Enc.AsciiCompatible)
            return false;
        if (number != REnc.Ascii.Number)
        {
            if (System.Text.Ascii.IsValid(Raw))
                return true;
            // only ASCII before, as in "x#{binary}": this part decides, unless it is US-ASCII with wrong bytes
            if (before.IsEmpty || encoding == REnc.Ascii.Number || !System.Text.Ascii.IsValid(before))
                return false;
        }
        number = encoding;
        return true;
    }

    /// <returns>Null if a part did not fit.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static RString OfParts(byte[] all, int end, byte number) => end == all.Length ? new(all) { encoding = number } : null;

    static int LengthOf(long n)
    {
        int length = n < 0 ? 2 : 1;
        for (ulong rest = n < 0 ? 0 - (ulong)n : (ulong)n; rest >= 10; rest /= 10)
            length++;
        return length;
    }

    /// <summary>The digits of an Integer, in US-ASCII.</summary>
    internal static RString Digits(long n)
    {
        Span<byte> text = stackalloc byte[20];
        n.TryFormat(text, out int length, default, System.Globalization.CultureInfo.InvariantCulture);
        return new(text[..length].ToArray()) { encoding = NumberOf(REnc.Ascii), facts = 1 };
    }

    /// <summary>What + does.</summary>
    internal static RString Sum(RString a, RString b)
    {
        while (true)
        {
            bool shared = RT.Threads;
            int seenA = 0,
                seenB = 0;
            if ((!shared || a.IsStable(out seenA) && b.IsStable(out seenB)) && a.encoding == b.encoding)
            {
                ReadOnlySpan<byte> x = a.Raw,
                    y = b.Raw;
                var all = new byte[x.Length + y.Length];
                x.CopyTo(all);
                y.CopyTo(all.AsSpan(x.Length));
                byte number = a.encoding;
                if (!shared || a.Unchanged(seenA) && b.Unchanged(seenB))
                    return new(all) { encoding = number };
            }
            (a, b) = Together(a, b);
            if (a.encoding != b.encoding)
                return a.Copy().With(b);
        }
    }

    /// <summary>A byte, or -1 if there is none. A negative index counts from the end.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int ByteAt(long i)
    {
        if (RT.Threads)
            return ByteOfShared(i);
        long at = i < 0 ? i + L : i;
        return (ulong)at < (ulong)L ? B[at] : -1;
    }

    int ByteOfShared(long i)
    {
        var wait = new Patience();
        while (true)
        {
            int now = Stable(ref wait);
            var bytes = Raw;
            long at = i < 0 ? i + bytes.Length : i;
            int found = (ulong)at < (ulong)bytes.Length ? bytes[(int)at] : -1;
            if (Unchanged(now, ref wait))
                return found;
        }
    }

    // ---- changing: each of these is one step for other threads

    /// <summary>
    /// To change the fields until it is disposed. Another thread may have frozen the string since the caller looked. Waits while C in another thread works
    /// with the bytes, as every thread does in CRuby, but not for long: C could be waiting for an Array that this thread holds.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Holder HoldToChange()
    {
        var hold = Hold();
        return RT.Threads && (flags & IsInC | (Frozen ? 1 : 0)) != 0 ? HoldCarefully(hold) : hold;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    Holder HoldCarefully(Holder hold)
    {
        var wait = new Patience();
        for (int tries = 0; ; tries++)
        {
            if (IsFrozen)
                Refuse(hold);
            if (tries == 1100) // about 0.1 s
                LeaveToC();
            if (!IsBusyInC)
                return hold;
            hold.Dispose();
            wait.Quietly();
            hold = Hold();
        }
    }

    /// <summary>If C in another thread works with the bytes, it keeps them, and the string goes on with a copy. Only the holder calls this.</summary>
    void LeaveToC()
    {
        if (IsBusyInC)
            TakeBuffer(B.AsSpan().ToArray());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void Refuse(Holder hold)
    {
        hold.Dispose();
        RT.Fz(this);
    }

    /// <summary>TryHoldAt for the version that a settled string shows.</summary>
    bool TryHoldSince(RString settled)
    {
        if (wanted == this)
            Pause();
        if (!TryHoldAt(settled.VersionOfOrigin))
            return false;
        if (!IsFrozen)
            return true;
        Release(settled.VersionOfOrigin);
        RT.Fz(this);
        return false;
    }

    /// <summary>Makes room for more bytes at the end. Only the holder calls this.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    void GrowBy(int more)
    {
        long needed = (long)L + more;
        if (needed > Array.MaxLength)
            throw RT.Err((RClass)RT.CObject.K["NoMemoryError"].O, "failed to allocate memory");
        var all = B;
        Array.Resize(ref all, (int)Math.Min(Math.Max(needed, B.Length * 2L), Array.MaxLength));
        TakeBuffer(all);
    }

    /// <summary>Puts the bytes at the end. Only the holder calls this.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Put(ReadOnlySpan<byte> s)
    {
        if (s.IsEmpty)
        {
            facts &= ~Untouched; // for CRuby this is a change
            return;
        }
        if (s.Length > B.Length - L)
            GrowBy(s.Length);
        s.CopyTo(B.AsSpan(L));
        L += s.Length;
        facts = 0;
        ForgetEnd();
    }

    /// <summary>Takes over an array that nobody else has. Only the holder calls this.</summary>
    void Take(byte[] b, int l)
    {
        TakeBuffer(b);
        L = l;
        facts = 0;
    }

    /// <summary>A buffer that nobody else has. Only the holder calls this.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void TakeBuffer(byte[] b)
    {
        B = b;
        Shared = false;
        flags &= unchecked((byte)~(IsInC | IsEnded | IsLoose));
    }

    /// <summary>Forgets what is known about the contents, because the bytes have changed.</summary>
    public void Touch()
    {
        using (Hold())
            facts = 0;
    }

    /// <summary>
    /// Among the facts, for the ranges 1 to 3: this was the range when C got the address. CRuby still believes that until C says that it has changed the
    /// bytes, and so do matches that C asks for. Otherwise each of them would have to read all of a long string again.
    /// </summary>
    static int Before(int range) => range + 1 << 2;

    /// <summary>Touch, when C gets the address and could write there.</summary>
    internal void TouchForC()
    {
        using (Hold())
        {
            int known = facts & ~Untouched;
            if (known != Before(1) && known != Before(2) && known != Before(3))
                facts = (known & 3) is var range and not 0 ? Before(range) : 0;
            else
                facts = known;
        }
    }

    /// <summary>For a match that C asks for: 1 ASCII only, 2 valid, 3 broken.</summary>
    internal int RangeForC
    {
        get
        {
            int known = facts & ~Untouched;
            if ((known & 3) != 0)
                return known & 3;
            if (known == Before(1) || known == Before(2) || known == Before(3))
                return (known >> 2) - 1;
            if (!CanChange)
                return Range;
            var now = Settled;
            int range = now.Range;
            if (TryHoldAt(now.VersionOfOrigin))
            {
                facts = Before(range);
                Release(now.VersionOfOrigin); // the contents are still the same
            }
            return range;
        }
    }

    /// <summary>Appends bytes, and returns how long it is then.</summary>
    public int Append(ReadOnlySpan<byte> s)
    {
        if (!RT.Threads)
        {
            Put(s);
            return L;
        }
        using (HoldToChange())
        {
            Put(s);
            return L;
        }
    }

    /// <summary>Whether another string certainly goes together with this one, in the encoding of this one. If not, REnc.Need tells.</summary>
    internal bool Fits(RString t) => encoding == t.encoding || t.Ascii && (encoding == 0 || Enc.AsciiCompatible);

    /// <summary>Appends a string, and settles on a common encoding.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Append(RString t)
    {
        if (!RT.Threads && Fits(t) && t != this)
            Put(t.B.AsSpan(0, t.L));
        else
            AppendHeld(t);
    }

    /// <summary>Append for threads, if nobody else has one of the two at this moment. A method of its own because AppendCarefully needs much more.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    void AppendHeld(RString t)
    {
        if (RT.Threads)
            using (HoldToChange())
                if (PutAtOnce(t))
                    return;
        AppendCarefully(t);
    }

    /// <summary>Appends the character with this number if it is one byte that is the same number, without making a String of it. If not, returns false and changes nothing.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal bool TryAppendByte(long number)
    {
        if ((ulong)number > 255)
            return false;
        if (!RT.Threads)
            return PutByte((byte)number);
        using (HoldToChange())
            return PutByte((byte)number);
    }

    /// <summary>Only the holder calls this.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    bool PutByte(byte b)
    {
        if (b < 128 ? !Enc.AsciiCompatible : Enc != REnc.Binary)
            return false;
        if (L == B.Length)
            GrowBy(1);
        ForgetEnd();
        B[L++] = b;
        facts = 0;
        return true;
    }

    /// <summary>Append where the encodings differ, or other threads can do something meanwhile.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    void AppendCarefully(RString t)
    {
        if (!RT.Threads)
        {
            encoding = NumberOf(REnc.Need(this, t));
            Put(t == this ? t.Sp.ToArray() : t.Sp);
            return;
        }
        t = t.Settled;
        var wait = new Patience();
        while (true)
        {
            using (HoldToChange())
                if (encoding == t.encoding || t.Ascii && Enc.AsciiCompatible)
                {
                    Put(t.Sp);
                    wait.Done(this);
                    return;
                }
            var now = Settled;
            var e = REnc.Need(now, t);
            if (TryHoldSince(now))
            {
                try
                {
                    LeaveToC();
                    encoding = NumberOf(e);
                    Put(t.Sp);
                }
                finally
                {
                    Release(now.VersionOfOrigin + 2);
                    wait.Done(this);
                }
                return;
            }
            wait.Once(this);
        }
    }

    /// <summary>
    /// Puts a string at the end that has the same encoding, or only ASCII in it, or returns false if that is not so simple. Does not wait for the
    /// other one, which may be this one, or have a holder who waits for this one. Only the holder calls this.
    /// </summary>
    bool PutAtOnce(RString t)
    {
        if (!t.IsStable(out int seen))
            return false;
        var bytes = t.Raw;
        if (t.encoding != encoding && !(t.Enc.AsciiCompatible && Enc.AsciiCompatible && System.Text.Ascii.IsValid(bytes)))
            return false;
        if (bytes.Length > B.Length - L)
            GrowBy(bytes.Length);
        bytes.CopyTo(B.AsSpan(L));
        if (!t.Unchanged(seen))
            return false;
        if (bytes.Length > 0)
            ForgetEnd();
        L += bytes.Length;
        facts = 0;
        return true;
    }

    /// <summary>Append for a string that no other thread can know yet.</summary>
    internal RString With(RString t)
    {
        if (!RT.Threads || !PutAtOnce(t))
            Append(t);
        return this;
    }

    /// <summary>New contents, in an array that nobody else has, in the same encoding.</summary>
    public void Set(byte[] b)
    {
        using (HoldToChange())
            Take(b, b.Length);
    }

    /// <summary>Takes over another string's contents and encoding.</summary>
    public void Set(RString o)
    {
        o = o.Settled;
        var bytes = o.Sp.ToArray();
        using (HoldToChange())
        {
            Take(bytes, bytes.Length);
            encoding = o.encoding;
        }
    }

    /// <summary>What force_encoding does.</summary>
    /// <param name="onlyLabel">For C, which has perhaps written bytes after the end: they stay there, also if a zero would now be longer</param>
    internal void Relabel(REnc e, bool onlyLabel = false)
    {
        using (HoldToChange())
        {
            bool ended = onlyLabel && Ended;
            Enc = e;
            if (ended)
                flags |= IsEnded;
        }
    }

    /// <summary>
    /// Replaces the contents and encoding by what a function makes of them, a new string, or does nothing if it returns null. If another
    /// thread was faster, the function runs again.
    /// </summary>
    /// <param name="plain">
    /// The function never runs Ruby code, nor looks at an Array, Hash or unsettled String. Then this is certain to succeed at some time, however busy
    /// others are.
    /// </param>
    internal bool Update(Func<RString, RString> change, bool plain = true)
    {
        var wait = new Patience();
        for (int tries = 0; RT.Threads; tries++)
        {
            if (tries == 10 && plain)
                using (HoldToChange())
                {
                    Shared = true;
                    return TakeFrom(change(new(Class, B, L, encoding, facts, 0)));
                }
            var now = Settled;
            if (change(now) is not { } made)
            {
                wait.Done(this);
                return false;
            }
            if (TryReplace(now, made))
            {
                wait.Done(this);
                return true;
            }
            wait.Once(this);
        }
        return TakeFrom(change(this));
    }

    /// <summary>
    /// Replaces a part, whose place a function looks up, or does nothing if it returns null. Like Update, but the rest of the bytes stays where it is
    /// if nobody else refers to them, so that small changes of a long string are fast.
    /// </summary>
    /// <param name="find">Returns where the part begins, its length, and what comes there, or null for nothing. The part consists of whole characters</param>
    /// <param name="plain">As for Update</param>
    internal bool UpdatePart(Func<RString, (int At, int Length, RString By)?> find, bool plain = true)
    {
        if (!RT.Threads)
        {
            if (find(this) is not var (at, length, by))
                return false;
            var e = by == null ? Enc : REnc.Need(this, by);
            Splice(at, length, by, e, facts);
            return true;
        }
        var wait = new Patience();
        for (int tries = 0; ; tries++)
        {
            if (tries == 10 && plain)
                using (HoldToChange())
                {
                    var held = new RString(Class, B, L, encoding, facts, 0).Loosely();
                    if (find(held) is not var (at, length, by))
                        return false;
                    Splice(at, length, by, by == null ? Enc : REnc.Need(held, by), held.facts);
                    return true;
                }
            // Unlike with Settled, nobody has to leave the bytes alone, this method neither, if what is read here is thrown away after a change
            RString now;
            if (!plain || InC || Locked || !IsStable(out int seen))
                now = Settled;
            else
            {
                now = new RString(Class, B, L, encoding, facts, seen).Loosely();
                if (!Unchanged(seen))
                {
                    wait.Once(this);
                    continue;
                }
            }
            (int At, int Length, RString By)? found;
            REnc need = null;
            try
            {
                found = find(now);
                if (found?.By is { } by)
                    need = REnc.Need(now, by);
            }
            catch when (plain && HasChangedSince(now))
            {
                wait.Once(this);
                continue;
            }
            if (found == null ? !HasChangedSince(now) : TryHoldSince(now))
            {
                if (found is var (at, length, by))
                    try
                    {
                        LeaveToC();
                        Splice(at, length, by, need ?? now.Enc, now.facts);
                    }
                    finally
                    {
                        Release(now.VersionOfOrigin + 2);
                    }
                wait.Done(this);
                return found != null;
            }
            wait.Once(this);
        }
    }

    /// <summary>Puts a string, or nothing for null, in the place of a part that consists of whole characters. Only the holder calls this.</summary>
    /// <param name="known">The facts about the present contents</param>
    void Splice(int at, int length, RString by, REnc e, int known)
    {
        // to_int of an index could have made it shorter
        at = Math.Min(at, L);
        length = Math.Min(length, L - at);
        var bytes = by == null ? default : by.Sp;
        var all = B;
        int then = checked(L - length + bytes.Length);
        int facts = FactsAfter(all.AsSpan(at, length), by, e, known);
        if (Shared || then > all.Length)
        {
            // the first change after others got the bytes needs no room for more, which would be wasted if they always do
            var made = new byte[Shared || then <= 2 * Short ? then : (int)Math.Min(Math.Max(then, all.Length * 2L), Array.MaxLength)];
            all.AsSpan(0, at).CopyTo(made);
            bytes.CopyTo(made.AsSpan(at));
            all.AsSpan(at + length, L - at - length).CopyTo(made.AsSpan(at + bytes.Length));
            TakeBuffer(made);
        }
        else
        {
            if (by?.B == all)
                bytes = bytes.ToArray();
            if (length != bytes.Length)
            {
                all.AsSpan(at + length, L - at - length).CopyTo(all.AsSpan(at + bytes.Length));
                ForgetEnd();
            }
            bytes.CopyTo(all.AsSpan(at));
        }
        L = then;
        Enc = e; // forgets the facts
        this.facts = facts;
    }

    /// <summary>What is certain about the contents after Splice, without reading all of them.</summary>
    int FactsAfter(ReadOnlySpan<byte> old, RString by, REnc e, int known)
    {
        if (L <= Short)
            return 0; // reading them again is as fast
        if (by is { L: 0 })
            by = null; // its encoding does not matter
        int range = known & 3;
        if (range is not (1 or 2) || by != null && !by.Valid || NumberOf(e) != encoding)
            return 0;
        bool ascii = by == null || by.Ascii;
        if (range == 1)
            return ascii ? 1 : 0;
        // it could have lost its last character that is not ASCII
        if (!e.AsciiCompatible || !System.Text.Ascii.IsValid(old))
            return ascii ? 0 : 2;
        int chars = (known & ~Untouched) >>> 2; // plus 1
        if (chars <= 1)
            return 2;
        chars += (by == null ? 0 : by.Chars()) - old.Length;
        return chars < Untouched >> 2 ? chars << 2 | 2 : 2;
    }

    /// <summary>Takes over the contents of a new string, or returns false for null. Only the holder calls this, or a program with one thread.</summary>
    internal bool TakeFrom(RString made)
    {
        if (made == null)
            return false;
        if (made.Shared || made.Frozen || made == this)
            Take(made.Sp.ToArray(), made.L);
        else
            Take(made.B, made.L);
        encoding = made.encoding;
        return true;
    }

    /// <summary>Takes over the contents of a new string, unless they have changed since this was settled.</summary>
    internal bool TryReplace(RString settled, RString made)
    {
        if (!RT.Threads)
            return TakeFrom(made);
        if (!TryHoldSince(settled))
            return false;
        try
        {
            return TakeFrom(made);
        }
        finally
        {
            Release(settled.VersionOfOrigin + 2);
        }
    }

    /// <summary>Makes bytes that a match or reader has into others' own, before some are changed in place.</summary>
    void Unshare(int capacity)
    {
        if (!Shared && capacity <= B.Length)
            return;
        var bytes = new byte[capacity <= B.Length ? B.Length : (int)Math.Min(Math.Max(capacity, B.Length * 2L), Array.MaxLength)];
        B.AsSpan(0, L).CopyTo(bytes);
        TakeBuffer(bytes);
    }

    /// <summary>Changes one byte, or returns false if there is none. A negative index counts from the end.</summary>
    internal bool SetByte(long i, byte value)
    {
        using (HoldToChange())
        {
            if (i < -L || i >= L)
                return false;
            Unshare(L);
            B[i < 0 ? i + L : i] = value;
            facts = 0;
            return true;
        }
    }

    /// <summary>Makes it longer, with zeros, or shorter. Only the holder calls this.</summary>
    void Extend(int length)
    {
        Unshare(length);
        if (length > L)
            B.AsSpan(L, length - L).Clear();
        L = length;
        facts = 0;
        ForgetEnd();
    }

    /// <summary>Makes it longer, with zeros, or shorter.</summary>
    public void Resize(int length)
    {
        using (HoldToChange())
            Extend(length);
    }

    /// <summary>Makes it so long, with zeros or by removing bytes, and appends some.</summary>
    internal void Resume(int length, ReadOnlySpan<byte> bytes)
    {
        using (HoldToChange())
        {
            if (length != L)
                Extend(length);
            Put(bytes);
        }
    }

    /// <summary>Puts bytes at a position, over others or behind them, with zeros in between if it is beyond the end.</summary>
    public void Overwrite(int at, ReadOnlySpan<byte> bytes)
    {
        using (HoldToChange())
        {
            if (at == L)
            {
                Put(bytes);
                return;
            }
            Extend(Math.Max(L, at + bytes.Length));
            bytes.CopyTo(B.AsSpan(at));
        }
    }

    /// <summary>
    /// The buffer, with a zero after the bytes, for C extensions. They may write there unless the string is frozen, which must not show in others that
    /// have the same buffer. As long as the string keeps the buffer, this returns the same one.
    /// </summary>
    internal byte[] BytesInPlace()
    {
        using (Hold())
            return ForC(-1, 0);
    }

    /// <summary>Whether this is still its buffer.</summary>
    internal bool Has(byte[] buffer) => B == buffer;

    /// <summary>
    /// The buffer for C: with a zero after n bytes, room for more, and not shared with others, who do not get a buffer that C has. Only the holder calls this.
    /// </summary>
    /// <param name="n">The new length, or -1. Then what C has written after the bytes stays there, too.</param>
    byte[] ForC(int n, int room)
    {
        bool ended = n < 0 && Ended;
        if (n < 0)
            n = L;
        int zeros = encoding == 0 ? 1 : Enc.MinLength; // the character zero
        bool zero = ended || zeros <= B.Length - n && B.AsSpan(n, zeros).IndexOfAnyExcept((byte)0) < 0;
        // Looked at only once: whoever is about to look at the string can still set it at any time, and will then see that somebody has held the string.
        // For the same reason it means nothing if C has the buffer already
        bool shared = Shared && !(zero && Frozen) && !(InC && RT.Threads);
        if (shared || (long)n + room + zeros > B.Length)
        {
            // C often adds a little many times, and looks at the string or asks for room each time
            long size = InC ? Math.Min(Math.Max((long)n + room + zeros, B.Length * 2L), Array.MaxLength) : (long)n + room + zeros;
            var bytes = new byte[checked((int)size)];
            B.AsSpan(0, Math.Min(B.Length, bytes.Length)).CopyTo(bytes);
            TakeBuffer(bytes);
            zero = ended;
        }
        if (!zero)
            B.AsSpan(n, zeros).Clear();
        L = n;
        flags |= Frozen ? IsLoose : (byte)(IsInC | IsEnded | IsLoose);
        return B;
    }

    /// <summary>
    /// For a C extension that has just seen this buffer and length, or null: it expects them to stay as they are until it calls something, so if the string
    /// has become shorter meanwhile, it gets them back. What others have added stays. Then this changes the string, and says what C sees now.
    /// </summary>
    /// <param name="length">The new length, or -1</param>
    /// <param name="room">The least number of bytes that C can write after the end, besides the zero. -1 if nothing changes</param>
    /// <param name="written">C has written the bytes up to the new length into its buffer</param>
    internal void GoOnInC(ref byte[] seen, ref int seenLength, int length = -1, int room = -1, ReadOnlySpan<byte> added = default, bool written = false)
    {
        using (room < 0 ? Hold() : HoldToChange())
        {
            if (seen != null && (written ? seen != B : seenLength > L))
            {
                TakeBuffer(seen);
                L = seenLength;
                facts = 0;
            }
            if (!added.IsEmpty)
                Put(added);
            if (room >= 0)
                facts = 0;
            seen = ForC(length, Math.Max(room, 0));
            seenLength = L;
        }
    }

    /// <summary>
    /// The bytes with a zero after them, for C. If C may write, others get the changes, and Touch has to be called afterwards.
    /// </summary>
    internal byte[] Terminated(bool written)
    {
        // another thread could append something, and then the zero would be gone
        if (!written && CanChange)
            return WithZero(Sp);
        var all = B;
        if (!written && !Shared && L < all.Length && all[L] == 0)
            return all;
        using (Hold())
        {
            // as a settled string, it shares the buffer with one that still grows
            bool shared = Shared && (written || RT.Threads);
            if (shared || L == B.Length || Shared && B[L] != 0)
                TakeBuffer(WithZero(B.AsSpan(0, L)));
            else if (B[L] != 0)
                B[L] = 0;
            return B;
        }

        static byte[] WithZero(ReadOnlySpan<byte> bytes)
        {
            var all = new byte[bytes.Length + 1];
            bytes.CopyTo(all);
            return all;
        }
    }

    /// <summary>What freeze does. Changes that other threads have begun are over then.</summary>
    internal void Freeze()
    {
        using (Hold())
            Frozen = true;
    }

    /// <summary>A frozen String with the present contents, which shares the bytes.</summary>
    internal RString ReadOnly()
    {
        var now = Settled;
        if (now == this)
            Share();
        return new(RT.CString, now.B, now.L, now.encoding, now.facts, 0) { flags = (byte)(now.flags & IsLoose) };
    }

    /// <summary>Lets only an IO::Buffer change it.</summary>
    internal void Lock()
    {
        using (HoldToChange())
        {
            if (Locked)
                RT.Fz(this);
            flags |= IsLocked;
            Frozen = true;
        }
    }

    internal void Unlock()
    {
        using (Hold())
        {
            Frozen = false;
            flags &= unchecked((byte)~IsLocked);
        }
    }

    /// <summary>The bytes for an IO::Buffer that changes them. A match or a reader keeps the old ones.</summary>
    internal byte[] BytesToChange()
    {
        using (Hold())
        {
            Unshare(L);
            return B;
        }
    }

    // ---- the text

    /// <summary>The text for .NET code. Bytes that are not valid characters are lost, so do not build results from it.</summary>
    public override string ToString()
    {
        if (CanChange)
            return Settle(false).ToString();
        if (Ascii || Enc == null || Enc.Kind == REnc.Shape8.Utf8 || Enc == REnc.Binary)
            return System.Text.Encoding.UTF8.GetString(B, 0, L);
        return Enc.Decode(Sp) ?? System.Text.Encoding.Latin1.GetString(B, 0, L);
    }

    int Range
    {
        get
        {
            if ((facts & 3) is var known and not 0)
                return known;
            if (CanChange)
                return SettleAndLearn(false).Range;
            // several threads can find out about a frozen string, and all come to the same result
            int range = FindRange();
            facts = facts & Untouched | range;
            return range;
        }
    }

    int FindRange()
    {
        var all = B.AsSpan(0, L);
        var e = encoding == 0 ? null : Enc; // null is UTF-8
        if ((e == null || e.AsciiCompatible) && System.Text.Ascii.IsValid(all))
            return 1;
        if (e == REnc.Binary)
            return 2;
        if (e == null || e.Kind == REnc.Shape8.Utf8)
            return System.Text.Unicode.Utf8.IsValid(all) ? 2 : 3;
        for (int i = 0; i < L; )
        {
            i += e.Len(B, i, L, out bool ok);
            if (!ok)
                return 3;
        }
        return 2;
    }

    public bool Ascii => Range == 1;
    public bool Valid => Range != 3;

    /// <summary>One byte per character, so character and byte positions agree.</summary>
    public bool OneByte => REnc.ByNumber[encoding] is { Kind: REnc.Shape8.Single } || Range == 1;

    /// <summary>Length in bytes of the character at byte position i.</summary>
    public int CharLen(int i) =>
        B[i] < 0x80 && (REnc.ByNumber[encoding] is not { } e || e.AsciiCompatible)
            ? 1
            : (Enc ?? REnc.Utf8).Len(B, i, L, out _);

    public int Chars()
    {
        if (CanChange)
            return CharsNow();
        if (OneByte)
            return L;
        int known = (facts & ~Untouched) >>> 2; // OneByte has found out the range, so this is not ReadOnce
        if (known != 0)
            return known - 1;
        int n = 0;
        if (Range == 2 && Enc.Kind == REnc.Shape8.Utf8)
        {
            foreach (var b in B.AsSpan(0, L))
                if ((b & 0xC0) != 0x80)
                    n++;
        }
        else
            for (int i = 0; i < L; i += CharLen(i))
                n++;
        if (n < (Untouched >> 2) - 1)
            facts = facts & Untouched | (n + 1) << 2 | Range;
        return n;
    }

    int CharsNow()
    {
        if (IsStable(out int now))
        {
            var (e, l, known) = (REnc.ByNumber[encoding], L, facts);
            if (Unchanged(now))
            {
                if (e is { Kind: REnc.Shape8.Single } || (known & 3) == 1)
                    return l;
                if ((known & 3) != 0 && (known & ~Untouched) >>> 2 is not 0 and var number)
                    return number - 1;
            }
        }
        return SettleAndLearn(true).Chars();
    }

    /// <summary>Byte position of the ch-th character, L when there are fewer.</summary>
    public int ByteOff(int ch)
    {
        if (OneByte)
            return Math.Min(ch, L);
        int i = 0;
        while (ch-- > 0 && i < L)
            i += CharLen(i);
        return i;
    }

    /// <summary>Number of characters before a byte position.</summary>
    public int CharIndex(int off)
    {
        if (OneByte)
            return off;
        int n = 0;
        for (int i = 0; i < off; i += CharLen(i))
            n++;
        return n;
    }

    /// <summary>Whether a byte position is the start of a character (or the end).</summary>
    public bool OnBoundary(int off)
    {
        if (OneByte || off == 0 || off == L)
            return off <= L;
        if (Enc.Kind == REnc.Shape8.Utf8 && Valid)
            return (B[off] & 0xC0) != 0x80;
        int i = 0;
        while (i < off)
            i += CharLen(i);
        return i == off;
    }

    /// <summary>Start of the character that ends at byte position end.</summary>
    public int PrevChar(int end)
    {
        if (OneByte)
            return end - 1;
        if (Enc.Kind == REnc.Shape8.Utf8)
        {
            int i = end - 1;
            while (i > 0 && end - i < 4 && (B[i] & 0xC0) == 0x80)
                i--;
            return i + CharLen(i) == end ? i : end - 1;
        }
        int p = 0;
        for (int i = 0; i < end; i += CharLen(i))
            p = i;
        return p;
    }

    public RString Sub(int from, int to) => new(B[from..to]) { encoding = encoding };

    /// <summary>A new string with the same contents and encoding, of class String.</summary>
    public RString Copy()
    {
        var now = Settled;
        return now.Sub(0, now.L);
    }

    public RString New(byte[] b) => new(b) { encoding = encoding };

    /// <summary>First position at or after from where t occurs on a character boundary, or -1. As in CRuby, a broken string is found nowhere.</summary>
    public int Find(RString t, int from) => FindBytes(t, from) is >= 0 and var i && CanBeFound(t) ? i : -1;

    /// <summary>
    /// Whether a string whose bytes are in this one is not broken. It is asked last, and not if this one is known to be ASCII, because a literal is a new
    /// string each time, of which nothing is known.
    /// </summary>
    bool CanBeFound(RString t) => (facts & 3) == 1 || t.Valid;

    /// <summary>Find, also for a broken string.</summary>
    internal int FindBytes(RString t, int from)
    {
        while (from <= L)
        {
            int i = B.AsSpan(from, L - from).IndexOf(t.Sp);
            if (i < 0)
                return -1;
            i += from;
            if (OnBoundary(i))
                return i;
            from = i + 1;
        }
        return -1;
    }

    /// <summary>Last position at or before from where t occurs on a character boundary, or -1.</summary>
    public int FindLast(RString t, int from)
    {
        for (int i = Math.Min(from, L - t.L); i >= 0; i--)
        {
            i = B.AsSpan(0, i + t.L).LastIndexOf(t.Sp);
            if (t.L == 0)
                i = Math.Min(from, L);
            if (i < 0)
                return -1;
            if (OnBoundary(i))
                return CanBeFound(t) ? i : -1;
        }
        return -1;
    }
}
