using System.Runtime.InteropServices;

namespace Boule.Runtime;

// The end of a program: exit, abort, and the blocks of at_exit and END.
public static partial class RT
{
    const string StatusVar = "@__status";
    static RClass CSystemExit;
    static readonly Stack<Proc> atExit = new();
    static int ending;
    static volatile bool processExiting; // .NET is running its ProcessExit handlers

    static void BootAtExit()
    {
        CSystemExit = Cl("SystemExit", CException);
        DA(CKernel, "at_exit", 0, 0, (s, b, a) =>
        {
            AtExit(b ?? throw Err(CArgumentError, "called without a block"));
            return b;
        });
        DA(CKernel, "exit", 0, 1, (s, b, a) => throw Exit(ExitStatus(a), "exit"));
        DA(CKernel, "exit!", 0, 1, (s, b, a) =>
        {
            int status = a.Length == 0 ? 1 : ExitStatus(a);
            ThreadObj.Current.CheckSignals();
            // in an embedding program, Environment.Exit would come back for the blocks
            Interlocked.Exchange(ref ending, 1);
            Out.TryFlush();
            if (processExiting)
                ExitNow(status);
            Environment.Exit(status);
            return Nil;
        });
        DA(CKernel, "abort", 0, 1, (s, b, a) =>
        {
            if (a.Length == 0)
            {
                if (CurError is { } error)
                    WriteError(new RubyError(error));
                throw Exit(1, "exit");
            }
            var message = ToStr(a[0]);
            Send(stderr, "write", V(message + "\n"));
            throw Exit(1, message);
        });
    }

    /// <summary>Ends the process at once. Environment.Exit would wait forever for the ProcessExit handler that calls it.</summary>
    static void ExitNow(int status)
    {
        if (OperatingSystem.IsWindows())
            TerminateProcess(-1, status); // -1 is the current process
        else
            UnixExit(status);
    }

    [DllImport("libc", EntryPoint = "_exit")]
    static extern void UnixExit(int status);

    [DllImport("kernel32")]
    static extern bool TerminateProcess(nint process, int status);

    static int ExitStatus(Value[] a)
    {
        if (a.Length == 0 || a[0].O == TrueO)
            return 0;
        if (a[0].O == FalseO)
            return 1;
        long status = ToLong(a[0]);
        return (int)status == status
            ? (int)status
            : throw Err(
                CRangeError,
                $"integer {status} too {(status < 0 ? "small" : "big")} to convert to 'int'"
            );
    }

    internal static RubyError Exit(int status, Value message)
    {
        var e = MkExc(CSystemExit, ToS(message));
        IvPut(e, StatusVar, (long)status);
        return new RubyError(e);
    }

    /// <summary>Whether an exception is a SystemExit, which ends the program without an error report.</summary>
    public static bool IsExit(Exception e) => e is RubyError r && r.Exc.Class.Is(CSystemExit);

    static void AtExit(Proc block)
    {
        lock (atExit)
            atExit.Push(block);
    }

    static readonly Stack<Action> atVeryEnd = new();

    /// <summary>After the blocks of at_exit, when no other thread runs any more.</summary>
    public static void AtVeryEnd(Action action)
    {
        lock (atVeryEnd)
            atVeryEnd.Push(action);
    }

    /// <summary>END { }, which registers its block only the first time.</summary>
    [CompiledCode(1)]
    public static Value AtExitOnce(Proc block, FlipSite site)
    {
        if (!Interlocked.Exchange(ref site.On, true))
        {
            block.Dead = true; // a break has no call that it could end
            AtExit(block);
        }
        return Nil;
    }

    /// <summary>The size of the main thread's stack. With it Ruby code gets 3 to 30 times as deep as in CRuby. A larger one makes a recursion without end slow,
    /// because the garbage collector looks at the whole stack each time it runs.</summary>
    public const int StackSize = 64 << 20;

    /// <summary>Runs a whole program on a thread with a large stack, because Ruby code recurses much deeper than the default one allows.</summary>
    /// <returns>The exit status.</returns>
    public static int RunProgram(Func<int> program)
    {
        LaunchSettings.Remove();
        int exit = 0;
        var thread = new Thread(() => exit = Guarded(program), StackSize);
        thread.Start();
        thread.Join();
        return exit;
    }

    static int Guarded(Func<int> program)
    {
        Exception error = null;
        int status = 0;
        try
        {
            SetMainStack(StackSize);
            status = program();
            ThreadObj.Current.CheckSignals();
        }
        // under a debugger, let it see the error as unhandled, at the place it happened
        catch (Exception e) when (!System.Diagnostics.Debugger.IsAttached || IsExit(e))
        {
            error = e;
        }
        // Not inside the catch: its stack is only free again after it, and the blocks of at_exit may need it.
        return End(error) is var ended && ended != 0 ? ended : status;
    }

    /// <summary>
    /// Ends a program that the boule command runs: at_exit blocks, then the error report. Returns the exit status.
    /// </summary>
    /// <param name="error">What the program ended with, or null.</param>
    public static int End(Exception error)
    {
        // another thread called exit and will end the process
        if (Interlocked.Exchange(ref ending, 1) != 0)
            Thread.Sleep(Timeout.Infinite);
        return Finish(error);
    }

    /// <summary>
    /// Ends the program because of an exit in a Thread: the main thread raises it, too. If that does not react, because it is in a long
    /// call of .NET code, the program ends without its ensure blocks.
    /// </summary>
    internal static void EndFromThread(Exception error)
    {
        if (Embedded || ending != 0 || ThreadObj.RaisedInMain(((RubyError)error).Exc))
            return;
        if (Interlocked.Exchange(ref ending, 1) == 0)
            Environment.Exit(Finish(error));
    }

    /// <summary>For what a handler of a signal throws in a program that embeds Ruby, where no Ruby code could rescue it.</summary>
    internal static void EndWith(Exception error)
    {
        if (!IsExit(error))
            WriteError(error);
        else
            Environment.Exit(IvAt(((RubyError)error).Exc, StatusVar) is { O: null } status ? (int)status.N : 1);
    }

    /// <summary>Runs the at_exit blocks when a program that embeds Ruby ends. Its exit code stays its own.</summary>
    internal static void EndEmbedded()
    {
        if (Interlocked.Exchange(ref ending, 1) != 0)
            return;
        processExiting = true;
        EnterFromHost();
        if (Signals.RunExit() is { } trapped && !IsExit(trapped))
            WriteError(trapped);
        RunAtExit(null);
        Out.TryFlush();
        IoFile.FlushAll();
    }

    /// <summary>
    /// If nobody reads standard output any more, as in `boule run x.rb | head -1`, the error can be rescued. If it is not, the program ends as
    /// if by SIGPIPE, without a word.
    /// </summary>
    internal static RubyError EndsBySignal(RubyError error)
    {
        const long brokenPipe = 13; // SIGPIPE
        if (error.Exc.Class == (RClass)((RClass)CObject.K["Errno"].O).K["EPIPE"].O)
            IvPut(error.Exc, SignalVar, brokenPipe);
        return error;
    }

    const string SignalVar = "@__signo"; // of a SignalException, too

    static bool IsSignal(RObject error) => error.Class.Is((RClass)CObject.K["SignalException"].O);

    /// <summary>The number of the signal that would have ended the program instead of an exception, or null.</summary>
    static int? SignalOf(Exception e)
    {
        if (e == null || ErrorOf(e) is not { } error)
            return null;
        if (IvAt(error, SignalVar) is not { O: null, N: > 0 and < 128 } number)
            return null;
        // the system ignores these
        return SignalName((int)number.N) is "CHLD" or "CONT" or "URG" or "WINCH" ? null : (int)number.N;
    }

    static int Finish(Exception error)
    {
        ThreadObj.Current.DropInterrupts();
        try
        {
            CloseScheduler();
        }
        catch (Exception e)
        {
            if (error == null)
                error = e;
            else if (!IsExit(e))
                WriteError(e);
        }
        CurError = endedWith = error == null ? null : ErrorOf(error);
        var trapped = Signals.RunExit();
        var last = RunAtExit(error);
        ThreadObj.KillOthers();
        if (error != null && !IsExit(error) && !ThreadObj.IsKill(error))
            WriteError(error);
        if (trapped != null)
        {
            if (!IsExit(trapped))
                WriteError(trapped);
            last = trapped;
        }
        if (atVeryEnd.Count > 0)
            Out.TryFlush(); // C has a buffer of its own
        while (atVeryEnd.TryPop(out var action))
            try
            {
                action();
            }
            catch (Exception e)
            {
                WriteError(e); // the others run nevertheless
            }
        Out.TryFlush();
        IoFile.FlushAll();
        // as if the signal had ended the program
        if ((SignalOf(error) ?? SignalOf(last)) is { } signal)
        {
            Signals.DieOf(signal);
            return OperatingSystem.IsWindows() ? 3 : 128 + signal; // the C library of Windows ends a program with 3
        }
        return last == null ? 0
            : ThreadObj.IsKill(last) ? 1
            : !IsExit(last) ? ErrorOf(last) != null ? 1 : 2
            : IvAt(((RubyError)last).Exc, StatusVar) is { O: null } status ? (int)status.N
            : 1; // a subclass whose initialize did not call super
    }

    /// <summary>
    /// Runs the blocks, the newest first, including those that they register themselves. Each error is reported at once and
    /// becomes the $! of the next block. Returns the last one, which decides the exit status.
    /// </summary>
    static Exception RunAtExit(Exception last)
    {
        while (true)
        {
            Proc block;
            lock (atExit)
                if (!atExit.TryPop(out block))
                    return last;
            CurError = endedWith = last == null ? null : ErrorOf(last);
            if (SignalOf(last) != null)
                ThreadObj.Current.HoldSignals();
            try
            {
                Un(block.CallN(block.Self, null, []));
            }
            catch (Exception e)
            {
                last = e switch
                {
                    // the method is still running if .NET code further in ends the program
                    Unwind => Err(CLocalJump, "unexpected return"),
                    _ when ErrorOf(e) != null => e,
                    _ => new RubyError((RObject)ExcVal(e).O),
                };
                if (!IsExit(last))
                    WriteError(last);
            }
        }
    }

    static void WriteError(Exception e)
    {
        if (ErrorOf(e)?.Class.Real().Name == "SignalException" || ErrorOf(e) is { } broken && !IsSignal(broken) && SignalOf(e) != null)
            return; // unlike an Interrupt they say nothing
        string report;
        try
        {
            report = ErrorOf(e) is { } o ? Backtrace.Report(o) : e + "\n";
        }
        catch (Exception) // the error's own message method raised
        {
            report = $"{Backtrace.MainFile ?? "boule"}: unhandled exception ({ErrorOf(e).Class.Real().Label})\n";
        }
        if (ErrorOf(e) != null && Environment.GetEnvironmentVariable("BOULE_TRACE") != null)
            report += e.StackTrace + "\n";
        ReportError(report);
    }
}
