using System.Diagnostics;
using System.Runtime.InteropServices;
using static Boule.Runtime.RT;

namespace Boule.Runtime;

/// <summary>
/// Signal.trap. .NET tells about a signal in a thread of its own, and the main thread runs what the program wants as soon as it looks at
/// its interrupts, just as it raises the errors of Thread#raise. So a handler is ordinary Ruby code between two steps of the program.
/// </summary>
static class Signals
{
    enum Reaction
    {
        System, // what the system does by default
        Ignore,
        None, // CRuby has a handler that does nothing, so that system calls answer with an error
        Catch,
    }

    /// <summary>What Handlers has for trap("INT", "EXIT").</summary>
    static readonly object exit = new();

    const int Count = 65, // NSIG
        Interrupt = 2, // SIGINT
        Terminate = 15; // SIGTERM

    static readonly Reaction[] reactions = new Reaction[Count]; // lock it to change anything here

    /// <summary>null for the default, exit, or the Value that trap got.</summary>
    static readonly object[] handlers = new object[Count];
    static readonly PosixSignalRegistration[] registrations = new PosixSignalRegistration[Count];

    static readonly long[] waitingSince = new long[Count]; // when a signal came that the main thread has not looked at yet, or 0

    static readonly HashSet<string> caught = ["INT", "HUP", "TERM", "QUIT", "ALRM", "USR1", "USR2"];

    static Reaction Default(int signal) =>
        SignalName(signal) switch
        {
            "PIPE" or "SYS" => Reaction.None,
            "CHLD" => Reaction.Catch, // and nothing happens
            { } name when caught.Contains(name) => Reaction.Catch,
            _ => Reaction.System,
        };

    static Signals()
    {
        reactions[0] = Reaction.None; // EXIT
        for (int n = 1; n < Count; n++)
            reactions[n] = Default(n);
    }

    // ---- the system's side

    /// <summary>The struct sigaction. What is in it differs between systems, but all begin with the handler.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 152)]
    struct Action
    {
        [FieldOffset(0)]
        public nint Handler;
    }

    const nint ByDefault = 0, // SIG_DFL
        Ignored = 1; // SIG_IGN

    [DllImport("libc", EntryPoint = "sigaction", SetLastError = true)]
    static extern int UnixReact(int signal, in Action now, nint before);

    [DllImport("libc", EntryPoint = "sigaction", SetLastError = true)]
    static extern int UnixReact(int signal, nint now, out Action before);

    /// <summary>The handler of .NET in place of which there is another one now. .NET would not notice that.</summary>
    static readonly Action?[] replaced = new Action?[Count];

    static bool Unix => !OperatingSystem.IsWindows();

    static bool IsIgnored(int signal) => Unix && UnixReact(signal, 0, out var now) == 0 && now.Handler == Ignored;

    static void Replace(int signal, nint handler)
    {
        if (!Unix)
            return;
        if (UnixReact(signal, 0, out var before) != 0)
            throw Failed(signal);
        if (before.Handler is not (ByDefault or Ignored))
            replaced[signal] = before;
        if (UnixReact(signal, new Action { Handler = handler }, 0) != 0)
            throw Failed(signal);
    }

    /// <summary>
    /// .NET installs no handler for a signal that was ignored when the program started, as a shell script does for SIGINT of what it starts with an ampersand.
    /// It is the same function for all signals, so it is taken from another one.
    /// </summary>
    static void LetNetHandle(int signal)
    {
        if (!Unix || UnixReact(signal, 0, out var now) != 0 || now.Handler is not (ByDefault or Ignored))
            return;
        // It always has one for SIGCONT, once there is a registration
        int other = Array.FindIndex(registrations, r => r != null && r != registrations[signal]);
        if (UnixReact(other > 0 ? other : SignalNumber(new RString("CONT")), 0, out now) == 0 && now.Handler is not (ByDefault or Ignored))
            UnixReact(signal, now, 0);
    }

    /// <summary>
    /// The signals that this process ignores although the program did not ask for that, like SIGPIPE, which .NET ignores. Where CRuby has a
    /// handler that does nothing, a new program gets the default.
    /// </summary>
    internal static int[] IgnoredUnasked()
    {
        lock (reactions)
            return [.. Enumerable.Range(1, Count - 1).Where(n => reactions[n] == Reaction.None)];
    }

    /// <summary>The signals that this process has a handler of .NET for because Ruby reacts to them. The end of a child process is none of them.</summary>
    internal static int[] Caught()
    {
        lock (reactions)
            return [.. Enumerable.Range(1, Count - 1).Where(n => reactions[n] == Reaction.Catch && registrations[n] != null && !IsLeft(n))];
    }

    // ---- SIGUSR1 on macOS, which .NET itself needs: see eng/macos-signals.c

    /// <summary>The number of that signal, or 0 on other systems.</summary>
    static readonly int shared = OperatingSystem.IsMacOS() ? 30 : 0;
    static bool sharedInUse;

    static int sharedQueue;

    [DllImport("rbs", SetLastError = true)]
    static extern int boule_watch_usr1();

    [DllImport("rbs")]
    static extern int boule_wait_for_usr1(int queue);

    [DllImport("rbs")]
    static extern int boule_new_usr1(int queue);

    /// <summary>The signal if the program ignores it, which child processes cannot see: for the system there is still a handler. Otherwise 0.</summary>
    internal static int IgnoredHere
    {
        get
        {
            lock (reactions)
                return shared != 0 && sharedInUse && reactions[shared] == Reaction.Ignore ? shared : 0;
        }
    }

    static void WatchShared()
    {
        if (sharedInUse)
            return;
        int queue = -1;
        try
        {
            queue = boule_watch_usr1();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        if (queue < 0)
            throw Failed(shared);
        (sharedQueue, sharedInUse) = (queue, true);
        new Thread(() =>
        {
            while (boule_wait_for_usr1(sharedQueue) != 0)
                TakeShared();
        }) { IsBackground = true, Name = "SIGUSR1" }.Start();
    }

    static readonly Lock taking = new();

    /// <summary>Does what the program wants for those that have come. If another thread is at it, this waits.</summary>
    static void TakeShared()
    {
        lock (taking)
            for (int count = boule_new_usr1(sharedQueue); count > 0; count--)
            {
                Reaction reaction;
                lock (reactions)
                    reaction = reactions[shared];
                if (reaction == Reaction.Catch)
                    Arrived(shared);
                else if (reaction == Reaction.System)
                    DieOf(shared);
            }
    }

    static RubyError Failed(int signal) => SystemError(22, "- SIG" + (SignalName(signal) ?? signal.ToString())); // EINVAL

    /// <summary>
    /// .NET waits for the processes that it started with this one, and they are not to become zombies either, so it stays as it is, and only
    /// the handler goes.
    /// </summary>
    static bool IsLeft(int signal) => SignalName(signal) is "CHLD";

    static void Install(int signal, Reaction reaction)
    {
        if (SignalName(signal) is "KILL" or "STOP")
            throw Failed(signal);
        if (signal == shared)
        {
            WatchShared();
            reactions[signal] = reaction;
            return;
        }
        if (reaction is Reaction.System or Reaction.Catch && replaced[signal] is { } original)
        {
            UnixReact(signal, original, 0);
            replaced[signal] = null;
        }
        // Without a registration the signal would end the program, and one may come at any moment. So .NET keeps it while Ruby reacts in another
        // way, and an ignored signal has SIG_IGN in place of .NET's handler
        if (reaction == Reaction.System || IsLeft(signal) && reaction != Reaction.Catch)
        {
            registrations[signal]?.Dispose();
            registrations[signal] = null;
        }
        switch (IsLeft(signal) && reaction != Reaction.Catch ? null : (Reaction?)reaction)
        {
            case Reaction.Ignore:
                Replace(signal, Ignored); // unlike a handler, this holds for the programs that this one starts, too
                break;
            case Reaction.None:
                if (!IsIgnored(signal))
                    Replace(signal, Ignored);
                break;
            case Reaction.System:
                if (IsIgnored(signal)) // otherwise .NET has restored it, or passes it on to other handlers of the program
                    Replace(signal, ByDefault);
                break;
            case Reaction.Catch when registrations[signal] == null:
                if (IsLeft(signal) && IsIgnored(signal)) // else .NET takes the ended processes from Process.wait, as the system does if this is ignored
                    Replace(signal, ByDefault);
                if (!Unix && signal is not (Interrupt or Terminate)) // only the program itself can send it
                    break;
                try
                {
                    registrations[signal] = PosixSignalRegistration.Create(
                        Unix ? (PosixSignal)signal : signal == Interrupt ? PosixSignal.SIGINT : PosixSignal.SIGTERM,
                        c => Arrived(signal, c)
                    );
                }
                catch (Exception e) when (e is IOException or ArgumentException or PlatformNotSupportedException)
                {
                    throw Failed(signal);
                }
                LetNetHandle(signal);
                break;
        }
        reactions[signal] = reaction;
    }

    /// <summary>
    /// Lets signals like SIGINT and SIGTERM raise an error in the main thread, so that ensure and at_exit still run. Not for a .NET program
    /// that embeds Ruby, which decides itself.
    /// </summary>
    internal static void CatchDefaults()
    {
        _ = ThreadObj.Current; // the main thread, before a signal can look for it
        lock (reactions)
        {
            // .NET's handler lets the program go on, though a watchdog sends this to end it
            if (SignalNumber("ABRT") is var abort && Unix && !IsIgnored(abort))
                Replace(abort, ByDefault);
            for (int n = 1; n < Count; n++)
                // a program that nohup starts goes on to ignore SIGHUP
                if (SignalName(n) is { } name && caught.Contains(name) && registrations[n] == null && (n != shared || !sharedInUse))
                    if (IsIgnored(n))
                        reactions[n] = Reaction.Ignore;
                    else
                        try
                        {
                            Install(n, Reaction.Catch);
                        }
                        catch (RubyError) // not on this system
                        {
                            reactions[n] = Reaction.System;
                        }
        }
    }

    /// <summary>From here on Ctrl-C ends the process at once, whatever the program wanted, as CRuby has it while the last finalizers run. Not if it is ignored.</summary>
    internal static void EndByInterrupt()
    {
        if (!Unix || Embedded)
            return;
        Out.TryFlush();
        IoFile.FlushAll();
        lock (reactions)
            if (!IsIgnored(Interrupt))
                Replace(Interrupt, ByDefault);
    }

    /// <summary>Ends the process as the signal does by default, so that whoever started it can see that. Returns if that is not possible.</summary>
    internal static void DieOf(int signal)
    {
        if (OperatingSystem.IsWindows())
            return;
        if (SignalName(signal) is not ("KILL" or "STOP"))
            lock (reactions)
                Replace(signal, ByDefault);
        Kill(signal, Environment.ProcessId);
    }

    /// <summary>
    /// Waits until the main thread has the signals in its interrupts that the system has already given to .NET. It takes .NET a moment to report one,
    /// and exec would replace the program in between, so that nobody would ever learn of the signal. .NET reads all signals from one pipe,
    /// so a signal that nobody uses goes the same way here, behind the others.
    /// </summary>
    internal static void Settle()
    {
        if (!Unix || Embedded)
            return;
        if (sharedInUse)
            TakeShared();
        using var passed = new ManualResetEventSlim();
        PosixSignalRegistration last;
        int marker;
        lock (reactions)
        {
            // By default nothing happens when one of these comes, also after this
            marker = Array.Find(markers, n => reactions[n] == Reaction.System && registrations[n] == null && !IsIgnored(n) && !IsBlocked(n));
            if (marker == 0)
                return;
            last = PosixSignalRegistration.Create((PosixSignal)marker, _ => passed.Set());
        }
        using (last)
        {
            Kill(marker, Environment.ProcessId);
            passed.Wait(1000);
        }
        // .NET starts a thread for each SIGINT, SIGTERM and SIGQUIT, which the one above can overtake. One that starts now is nearly always behind it
        var behind = new Thread(static () => { });
        behind.Start();
        behind.Join();
    }

    [DllImport("libc", EntryPoint = "pthread_sigmask")]
    static extern unsafe int UnixMask(int how, void* change, byte* now);

    /// <summary>Whether this thread does not get the signal. Whoever started the program can have blocked it, for all of its threads.</summary>
    static unsafe bool IsBlocked(int signal)
    {
        byte* mask = stackalloc byte[128]; // a sigset_t, one bit for each signal
        return UnixMask(1, null, mask) == 0 && (mask[(signal - 1) / 8] >> (signal - 1) % 8 & 1) != 0;
    }

    static readonly int[] markers = Unix ? [.. new[] { "URG", "WINCH", "CONT" }.Select(n => SignalNumber(new RString(n)))] : []; // Windows has none of them

    // ---- signals that came

    static void Arrived(int signal, PosixSignalContext context)
    {
        context.Cancel = Arrived(signal);
    }

    /// <summary>False if the system is to do what it does by default.</summary>
    static bool Arrived(int signal)
    {
        if (OuterProcess.CameTwice(signal))
            return true;
        long since = Interlocked.CompareExchange(ref waitingSince[signal], Stopwatch.GetTimestamp(), 0);
        // somebody presses Ctrl-C again, because the main thread is in a long call of .NET code and does not react. If it runs another
        // handler, it only has not got to this one yet
        if (since != 0 && ThreadObj.Main is not { Traps: true } && handlers[signal] == null && SignalName(signal) == "INT" && Stopwatch.GetElapsedTime(since).TotalSeconds > 1)
            return false;
        if (Embedded)
            RunHere(signal);
        else
            ThreadObj.Main?.Interrupt(signal);
        return true;
    }

    /// <summary>In a .NET program the main thread may never run Ruby code again, so the handler runs here.</summary>
    static void RunHere(int signal)
    {
        EnterFromHost();
        try
        {
            ThreadObj.Current.RunTrap(signal);
        }
        catch (Exception e)
        {
            EndWith(e);
        }
    }

    /// <summary>What the main thread does because of a signal.</summary>
    internal static void Run(int signal)
    {
        waitingSince[signal] = 0;
        object handler;
        Reaction reaction;
        lock (reactions)
            (handler, reaction) = (handlers[signal], reactions[signal]);
        if (reaction != Reaction.Catch) // it changed meanwhile
            return;
        if (handler == exit)
            throw Exit(0, "exit");
        if (handler is Value v)
            Call(v, signal);
        else if (SignalName(signal) is { } name && caught.Contains(name))
        {
            // it has to respect Thread.handle_interrupt, unlike a handler
            ThreadObj.Current.Interrupt(SignalError(signal));
            ThreadObj.Current.HoldSignals();
        }
    }

    /// <summary>Whether Run raises an error for it, instead of running a handler.</summary>
    internal static bool Raises(int signal) => Volatile.Read(ref handlers[signal]) == null && SignalName(signal) is { } name && caught.Contains(name);

    static void Call(Value handler, int signal)
    {
        if (handler.O is null or RSymbol || handler.O == TrueO || handler.O == FalseO || handler.IsNil || handler.IsFlo)
            return;
        if (handler.O is RString code)
            Send(CObject.K["TOPLEVEL_BINDING"], "eval", code);
        else
            Send(handler, "call", (long)signal);
    }

    /// <summary>Runs the handler of trap("EXIT"), once. Returns the error it ends with, or null.</summary>
    internal static Exception RunExit()
    {
        object handler;
        lock (reactions)
            (handler, handlers[0]) = (handlers[0], null);
        if (handler is Value v)
            try
            {
                ThreadObj.Current.InTrap(() => Call(v, 0));
            }
            catch (Exception e)
            {
                return e;
            }
        return null;
    }

    // ---- the program's side

    /// <summary>For Process.kill with the own process: true if there is nothing left to do, because the program itself reacts, or ignores it.</summary>
    internal static bool SendToSelf(int signal)
    {
        if (signal is <= 0 or >= Count || Unix && ThreadObj.Current != ThreadObj.Main)
            return false;
        if (SignalName(signal) is "SEGV" or "BUS" or "KILL" or "ILL" or "FPE" or "STOP")
            return false;
        Reaction reaction;
        lock (reactions)
        {
            bool registered = signal == shared ? sharedInUse : registrations[signal] != null;
            reaction = Embedded && !registered && reactions[signal] == Reaction.Catch ? Reaction.System : reactions[signal];
        }
        if (reaction == Reaction.Catch)
        {
            ThreadObj.Main.LetSignalsGo(); // the program expects it before the next line
            ThreadObj.Main.Interrupt(signal);
        }
        if (reaction == Reaction.System && signal == shared) // at once, not when the other thread notices it
            DieOf(signal);
        return reaction != Reaction.System;
    }

    static readonly string[] reserved = ["SEGV", "BUS", "ILL", "FPE", "VTALRM"];

    internal static Value Trap(Value[] a, Proc block)
    {
        int signal = NumberOf(a[0]);
        if (reserved.Contains(SignalName(signal)))
            throw Err(CArgumentError, "can't trap reserved signal: SIG" + SignalName(signal));
        object handler;
        var reaction = Reaction.Catch;
        if (a.Length < 2)
            handler = (Value)(block ?? throw Err(CArgumentError, "tried to create Proc object without a block"));
        else if (a[1].IsNil)
            (handler, reaction) = (Nil, Reaction.Ignore);
        else
        {
            var word = a[1].O is RSymbol y ? new RString(y.Name) : TryStr(a[1]);
            (handler, reaction) = word?.ToString() switch
            {
                "" or "IGNORE" or "SIG_IGN" => (null, Reaction.Ignore),
                "DEFAULT" or "SIG_DFL" => (null, Default(signal)),
                "SYSTEM_DEFAULT" => (null, Reaction.System),
                "EXIT" => (exit, Reaction.Catch),
                null => (a[1], Reaction.Catch),
                _ => ((Value)word, Reaction.Catch),
            };
        }
        ThreadObj.Current.CheckSignals(); // those that came before are not for the new handler
        lock (reactions)
        {
            var (before, how) = (handlers[signal], reactions[signal]);
            if (how == Reaction.System && IsIgnored(signal)) // since before the program started
                how = Reaction.Ignore;
            if (signal != 0)
                // an embedding program has not asked for the errors that these signals raise
                Install(signal, Embedded && handler == null && reaction == Reaction.Catch ? Reaction.System : reaction);
            reactions[signal] = signal == 0 ? Reaction.None : reaction;
            handlers[signal] = handler;
            return before == exit ? new RString("EXIT")
                : before is Value v ? v
                : how switch
                {
                    Reaction.Ignore => new RString("IGNORE"),
                    Reaction.System => new RString("SYSTEM_DEFAULT"),
                    Reaction.Catch => new RString("DEFAULT"),
                    _ => Nil,
                };
        }
    }

    static int NumberOf(Value v)
    {
        if (v.O == null && !v.IsFlo)
            return v.N is >= 0 and < Count ? (int)v.N : throw Err(CArgumentError, $"invalid signal number ({v.N})");
        var name =
            v.O is RSymbol y ? y.Name
            : !v.IsFlo && v.O is not RBig && TryStr(v) is { } s ? s.ToString()
            : throw Err(CArgumentError, "bad signal type " + ClassOf(v).Real().Label);
        if (name.StartsWith('-'))
            throw Err(CArgumentError, "negative signal name: " + name);
        return name is "EXIT" or "SIGEXIT" ? 0 : SignalNumber(new RString(name));
    }
}
