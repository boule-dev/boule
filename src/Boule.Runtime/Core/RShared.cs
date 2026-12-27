using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>
/// An Array, Hash or String. In Ruby several threads may use one without a Mutex: each built-in method runs as a whole, unless it calls
/// Ruby code. Here threads really run at the same time, so once there can be a second one (RT.Threads):
/// - Who changes it first calls Hold, which lets one thread in at a time.
/// - Who reads does not wait for other readers and changes nothing in memory. It notes the version, reads, and starts again if the
///   version is another one by then.
/// While holding, do nothing that can wait for another Array or Hash or run Ruby code: that could wait forever. Reading or changing a String is
/// allowed while holding an Array or Hash, because who holds a String never waits for anything.
/// </summary>
public abstract class RShared(RClass c) : RBasic(c)
{
    // Only RString uses these three. They are here because they fit between Frozen and the version; in RString itself they would make
    // every string 8 bytes larger.
    private protected byte encoding,
        flags;
    private protected bool shared;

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
            if (held != null)
                Volatile.Write(ref held.version, next);
        }
    }

    /// <summary>Almost all changes take some nanoseconds, so yielding at once, as SpinWait does, would let others go first forever.</summary>
    protected struct Patience
    {
        int times;

        public void Once()
        {
            times++;
            if (times <= 64)
                Thread.SpinWait(8);
            else if (times <= 1000)
                Thread.Yield();
            else
                Thread.Sleep(1); // sorting, perhaps
        }
    }

    /// <summary>To change the contents, until it is disposed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected Holder Hold()
    {
        if (!RT.Threads)
            return default;
        int v = version;
        return new(this, (v & 1) == 0 && Interlocked.CompareExchange(ref version, v + 1, v) == v ? v + 2 : Wait());
    }

    /// <summary>Hold without waiting, when there can be other threads. Call Release afterwards, and do nothing before that can fail.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool TryHold(out int next)
    {
        int v = version;
        next = v + 2;
        return (v & 1) == 0 && Interlocked.CompareExchange(ref version, v + 1, v) == v;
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
        var wait = new Patience();
        while (true)
        {
            int v = Stable(ref wait);
            if (Interlocked.CompareExchange(ref version, v + 1, v) == v)
                return v + 2;
            wait.Once();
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
            wait.Once();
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

    /// <summary>For work that takes too long, or runs Ruby code, to hold the contents meanwhile: see RArray.TryReplace.</summary>
    internal int Version
    {
        get
        {
            var wait = new Patience();
            return Stable(ref wait);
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
