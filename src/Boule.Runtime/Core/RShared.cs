using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// An Array, Hash or String. In Ruby several threads may use one without a Mutex: each built-in method runs as a whole, unless it calls
/// Ruby code. Here threads really run at the same time, so once there can be a second one (RT.Threads):
/// - Who changes it first calls Hold, which lets one thread in at a time.
///   If a thread has to wait for too long, the others pause: see wanted.
/// - Who reads does not wait for other readers and changes nothing in memory. It notes the version, reads, and starts again if the
///   version is another one by then.
/// While holding, do nothing that can wait for another Array or Hash or run Ruby code: that could wait forever. Reading or changing a String is
/// allowed while holding an Array or Hash, because who holds a String never waits for anything.
/// </summary>
public abstract class RShared(RClass c) : RBasic(c)
{
    /// <summary>
    /// The version of an object whose contents have moved to another Ractor. It looks as if a thread would change it forever, so whoever wants to read or
    /// change it comes to Patience.Once, and only that has to know.
    /// </summary>
    const int Moved = -1;

    /// <summary>A new object with the contents of this one, which is useless from then on. Needs RT.Threads.</summary>
    internal RShared MoveOut()
    {
        using (Hold())
        {
            var now = (RShared)MemberwiseClone();
            now.ForgetId();
            now.version = 0;
            Class = RT.CMovedObject;
            Frozen = false; // else reading would not look at the version
            Forget();
            version = Moved;
            return now;
        }
    }

    protected abstract void Forget();

    int version; // odd while a thread is changing the contents. Stays 0 as long as there is one thread

    public readonly ref struct Holder
    {
        readonly RShared held;
        readonly int next;

        internal Holder(RShared held, int next)
        {
            this.held = held;
            this.next = next;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose()
        {
            if (held != null && held.version != Moved)
                Volatile.Write(ref held.version, next);
        }
    }

    /// <summary>
    /// The object that a thread could not read or hold for long, because others change it again and again. Who wants to change it lets that thread go
    /// first. One slot is enough: it is empty again after some microseconds, and those who find it taken try again.
    /// </summary>
    protected static RShared wanted;
    static int wantedBy; // the number of the thread
    static long wantedSince;

    /// <summary>
    /// 0 while the thread waits. After that, the time (of Stopwatch) until which the object is still kept for it: a loop that reads one element after
    /// the other would have to wait anew for each otherwise.
    /// </summary>
    static long wantedUntil;

    // How often this thread has had to ask for the same object lately. The more, the longer it is kept.
    [ThreadStatic]
    static int askedFor; // RuntimeHelpers.GetHashCode, so that the object is not kept alive

    [ThreadStatic]
    static int askedAgain;

    [ThreadStatic]
    static long askedAt;

    static readonly long Microsecond = Math.Max(1, Stopwatch.Frequency / 1_000_000);
    const int MostKept = 2000; // microseconds

    /// <summary>
    /// For a loop that waits or starts again. Call Done at the end, so that the others can go on at once; if an error prevents that, they do so after a
    /// while.
    /// </summary>
    protected struct Patience
    {
        const int Fair = 100; // after so many times, it is time to ask
        int times;
        bool asked;

        /// <summary>Another thread is changing it. Almost all changes take some nanoseconds, so yielding at once, as SpinWait does, would let others go first forever.</summary>
        public void Once(RShared what)
        {
            if (what.version == Moved)
                throw RT.NoConversionOfMoved(what);
            Again(what);
            Rest();
        }

        readonly void Rest()
        {
            if (times <= 64)
                Thread.SpinWait(8);
            else if (times <= 1000)
                Thread.Yield();
            else
                Thread.Sleep(1); // sorting, perhaps
        }

        /// <summary>Once without asking anybody to go first.</summary>
        public void Quietly()
        {
            times++;
            Rest();
        }

        /// <summary>It has changed meanwhile, so what was read is useless.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Again(RShared what)
        {
            if (++times >= Fair)
                Ask(what);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void Ask(RShared what)
        {
            var now = Volatile.Read(ref wanted);
            bool mine = now == what && Volatile.Read(ref wantedBy) == Environment.CurrentManagedThreadId;
            if (now != null && !mine && !IsOver())
                return;
            // wantedBy is that of another thread for a moment, perhaps, but then this one only waits a little
            if (Interlocked.CompareExchange(ref wanted, what, now) != now)
                return;
            Volatile.Write(ref wantedBy, Environment.CurrentManagedThreadId);
            Volatile.Write(ref wantedSince, Environment.TickCount64);
            Volatile.Write(ref wantedUntil, 0);
            if (asked)
                return;
            asked = true;
            int id = RuntimeHelpers.GetHashCode(what);
            askedAgain = id == askedFor && Stopwatch.GetTimestamp() - askedAt < 5 * MostKept * Microsecond ? Math.Min(askedAgain + 1, 10) : 0;
            askedFor = id;
        }

        static bool IsOver() =>
            Volatile.Read(ref wantedUntil) is var until && until == 0
                ? Environment.TickCount64 - Volatile.Read(ref wantedSince) >= 2 * MostPause
                : Stopwatch.GetTimestamp() >= until;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly void Done(RShared what)
        {
            if (asked)
                Finish(what);
        }

        /// <summary>Done for those who change it: they do not need it for the next element, too.</summary>
        public readonly void DoneAtOnce(RShared what)
        {
            if (asked)
                Interlocked.CompareExchange(ref wanted, null, what);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void Finish(RShared what)
        {
            askedAt = Stopwatch.GetTimestamp();
            if (askedAgain == 0)
                Interlocked.CompareExchange(ref wanted, null, what);
            else if (Volatile.Read(ref wanted) == what)
            {
                long end = askedAt + Math.Min(10 << askedAgain, MostKept) * Microsecond;
                askedAt = end;
                Volatile.Write(ref wantedUntil, end);
            }
        }
    }

    const int MostPause = 20; // ms

    /// <summary>Lets the thread that has asked for this go first. Returns true: now it is the turn of this one.</summary>
    protected bool Pause()
    {
        if (Volatile.Read(ref wantedBy) == Environment.CurrentManagedThreadId)
            return true;
        long end = Environment.TickCount64 + MostPause;
        for (int times = 0; Volatile.Read(ref wanted) == this; times++)
            if (Volatile.Read(ref wantedUntil) is var until && until != 0 && Stopwatch.GetTimestamp() >= until)
                Interlocked.CompareExchange(ref wanted, null, this);
            else if (times <= 64)
                Thread.SpinWait(8);
            else if (Environment.TickCount64 < end)
                Thread.Yield();
            else
                Interlocked.CompareExchange(ref wanted, null, this); // an error has ended it, or it takes too long
        return true;
    }

    /// <summary>
    /// For a change that Ruby code computes and that has failed because others were faster: they pause until it is done, but at most this long.
    /// </summary>
    internal void KeepFor(int milliseconds)
    {
        var now = Volatile.Read(ref wanted);
        if (now != null && now != this || Interlocked.CompareExchange(ref wanted, this, now) != now)
            return;
        Volatile.Write(ref wantedBy, Environment.CurrentManagedThreadId);
        Volatile.Write(ref wantedSince, Environment.TickCount64);
        Volatile.Write(ref wantedUntil, Stopwatch.GetTimestamp() + Math.Min(milliseconds, MostPause) * 1000 * Microsecond);
    }

    /// <summary>After KeepFor.</summary>
    internal void KeepNoLonger()
    {
        if (Volatile.Read(ref wanted) == this && Volatile.Read(ref wantedBy) == Environment.CurrentManagedThreadId)
            Interlocked.CompareExchange(ref wanted, null, this);
    }

    /// <summary>To change the contents, until it is disposed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected Holder Hold()
    {
        if (!RT.Threads)
            return default;
        int v = version;
        return new(this, (v & 1) == 0 && wanted != this && Interlocked.CompareExchange(ref version, v + 1, v) == v ? v + 2 : Wait());
    }

    /// <summary>Hold without waiting, when there can be other threads. Call Release afterwards, and do nothing before that can fail.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool TryHold(out int next)
    {
        int v = version;
        next = v + 2;
        return (v & 1) == 0 && (wanted != this || Pause()) && Interlocked.CompareExchange(ref version, v + 1, v) == v;
    }

    /// <summary>TryHold, unless the contents have changed since this version.</summary>
    protected bool TryHoldAt(int seen) => Interlocked.CompareExchange(ref version, seen + 1, seen) == seen;

    /// <summary>For an object that keeps the contents of another one: the version that this had.</summary>
    protected int VersionOfOrigin
    {
        get => version;
        init => version = value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void Release(int next) => Volatile.Write(ref version, next);

    [MethodImpl(MethodImplOptions.NoInlining)]
    int Wait()
    {
        if (Volatile.Read(ref wanted) == this)
            Pause();
        var wait = new Patience();
        while (true)
        {
            int v = Stable(ref wait);
            if (Interlocked.CompareExchange(ref version, v + 1, v) == v)
            {
                wait.DoneAtOnce(this);
                return v + 2;
            }
            wait.Once(this);
        }
    }

    /// <summary>The version to compare with after reading. Waits while a thread is changing the contents.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected int Stable(ref Patience wait)
    {
        while (true)
        {
            int v = Volatile.Read(ref version);
            if ((v & 1) == 0)
                return v;
            wait.Once(this);
        }
    }

    /// <summary>Stable without waiting.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool IsStable(out int version)
    {
        version = Volatile.Read(ref this.version);
        return (version & 1) == 0;
    }

    /// <summary>What has been read since Stable returned this version belongs together.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool Unchanged(int since)
    {
        Volatile.ReadBarrier();
        return version == since;
    }

    /// <summary>Unchanged for a loop that starts again otherwise.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool Unchanged(int since, ref Patience wait)
    {
        if (!Unchanged(since))
        {
            wait.Again(this);
            return false;
        }
        wait.Done(this);
        return true;
    }

    /// <summary>For work that takes too long, or runs Ruby code, to hold the contents meanwhile: see RArray.TryReplace.</summary>
    internal int Version
    {
        get
        {
            var wait = new Patience();
            int now = Stable(ref wait);
            wait.Done(this);
            return now;
        }
    }

    /// <summary>Whether nothing has changed since it had this Version.</summary>
    internal bool IsStill(int seen) => Unchanged(seen);

    /// <summary>For those who hold it.</summary>
    protected bool IsAt(int seen) => (version & ~1) == seen;

    /// <summary>
    /// Whether comparing and hashing this never runs a method written in Ruby and never reads another Array or Hash, so that it can be
    /// done while holding one.
    /// </summary>
    internal static bool IsPlain(in Value v) =>
        v.O is null or RSymbol || v.IsFlo || v.IsNil || v.O == RT.TrueO || v.O == RT.FalseO || v.O is RString && v.O.Class == RT.CString;
}
