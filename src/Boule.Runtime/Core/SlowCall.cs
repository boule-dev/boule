using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// A call of the system that may wait for long and cannot be waited for with poll, such as flock. It runs in a thread of its own, so that
/// Thread#raise and kill reach the one that wants it. They end the call with a signal, as CRuby does.
/// </summary>
static class SlowCall
{
    [DllImport("libc", EntryPoint = "pthread_self")]
    static extern nint UnixSelf();

    [DllImport("libc", EntryPoint = "pthread_kill")]
    static extern int UnixSignal(nint thread, int signal);

    /// <summary>
    /// The struct sigaction of glibc and musl on 64-bit processors. On macOS only the handler is in the same place, and zeros are right for
    /// the rest.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 152)]
    internal struct Reaction
    {
        [FieldOffset(0)]
        public nint Handler;

        [FieldOffset(136)]
        public int Flags; // without SA_RESTART, so that the call ends
    }

    [DllImport("libc", EntryPoint = "sigaction")]
    static extern int UnixReact(int signal, in Reaction now, nint before);

    [DllImport("libc", EntryPoint = "sigaction")]
    static extern int UnixReact(int signal, nint now, out Reaction before);

    const int Interrupted = 4; // EINTR

    /// <summary>A signal that nobody else uses, and that does nothing but end calls.</summary>
    static readonly Lazy<int> signal = new(() =>
    {
        // a handler has to be a C function. abs has the right parameter, and does nothing
        var handler = NativeLibrary.GetExport(NativeLibrary.Load("libc", typeof(SlowCall).Assembly, null), "abs");
        // .NET and the C library use some of the first real-time signals. macOS has none, and there CRuby uses SIGVTALRM
        var (first, last) = OperatingSystem.IsMacOS() ? (26, 26) : (40, 64);
        for (int n = first; n <= last; n++)
            if (UnixReact(n, 0, out var before) == 0 && before.Handler == 0 && UnixReact(n, new Reaction { Handler = handler }, 0) == 0)
                return n;
        throw new InvalidOperationException("no free signal");
    });

    internal static int Signal => signal.Value;

    /// <summary>For Wake, the thread that calls this.</summary>
    internal static nint Self() => UnixSelf();

    /// <summary>Ends a call of the system that a thread waits in with EINTR. If the thread is just before the call, that does nothing.</summary>
    internal static void Wake(nint thread) => UnixSignal(thread, signal.Value);

    /// <summary>Whether there is a reason to use this: other threads or signals that could interrupt this one.</summary>
    public static bool Useful => !OperatingSystem.IsWindows() && (RT.Threads || !RT.Embedded) && ThreadObj.Known != null;

    /// <param name="call">Returns a negative number if it fails, and leaves the reason in Marshal.GetLastPInvokeError.</param>
    /// <param name="undo">Gets the result if the call succeeds although the thread was interrupted.</param>
    /// <returns>The result and the error number.</returns>
    public static (int Result, int Error) Run(Func<int> call, Action<int> undo)
    {
        (int Result, int Error) outcome = default;
        using var over = new ManualResetEventSlim();
        var alive = new object(); // held to send a signal, and by the thread before it ends
        bool ended = false,
            unwanted = false;
        nint id = 0;
        var caller = new Thread(
            () =>
            {
                Volatile.Write(ref id, UnixSelf());
                do
                    outcome = (call(), Marshal.GetLastPInvokeError());
                while (outcome is { Result: < 0, Error: Interrupted } && !Volatile.Read(ref unwanted));
                lock (alive)
                    ended = true;
                over.Set();
            },
            256 << 10
        ) { IsBackground = true };
        caller.Start();
        try
        {
            ThreadObj.Known.WaitUntil(over.Wait);
        }
        catch
        {
            Volatile.Write(ref unwanted, true);
            // again and again, because a signal just before the call does not end it
            do
                lock (alive)
                    if (!ended && Volatile.Read(ref id) is not 0 and var thread)
                        UnixSignal(thread, signal.Value);
            while (!over.Wait(1));
            if (outcome.Result >= 0)
                undo(outcome.Result);
            throw;
        }
        return outcome;
    }

    /// <summary>Ends as before once it is disposed.</summary>
    internal readonly struct Changed(int signal, Reaction before) : IDisposable
    {
        public void Dispose() => UnixReact(signal, before, 0);
    }

    /// <summary>Lets a signal do what it does when nobody asked for something else.</summary>
    internal static Changed WithDefault(int signal) => With(signal, 0);

    /// <summary>Lets the system ignore a signal.</summary>
    internal static Changed Ignoring(int signal) => With(signal, Ignored);

    static Changed With(int signal, nint handler)
    {
        UnixReact(signal, 0, out var before);
        UnixReact(signal, new Reaction { Handler = handler }, 0);
        return new(signal, before);
    }

    const nint Ignored = 1; // SIG_IGN

    /// <summary>Undoes that the parent process let this one ignore a signal.</summary>
    internal static void StopIgnoring(int signal)
    {
        if (UnixReact(signal, 0, out var before) == 0 && before.Handler == Ignored)
            UnixReact(signal, new Reaction(), 0);
    }
}
