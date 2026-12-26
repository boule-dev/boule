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
            int status = ExitStatus(a);
            // in an embedding program, Environment.Exit would come back for the blocks
            Interlocked.Exchange(ref ending, 1);
            TryFlush();
            if (processExiting)
                ExitNow(status);
            Environment.Exit(status);
            return Nil;
        });
        DA(CKernel, "abort", 0, 1, (s, b, a) =>
        {
            if (a.Length == 0)
                throw Exit(1, "exit");
            var message = ToStr(a[0]);
            if (G["$stderr"].O == G["$stdout"].O) // both are the standard output so far
            {
                Out.Flush();
                Console.Error.WriteLine(message);
            }
            else
                Send(G["$stderr"], "write", V(message + "\n"));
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

    /// <summary>Like CRuby, ends quietly when nobody can take the last output any more, such as on a full disk.</summary>
    static void TryFlush()
    {
        try
        {
            Out.Flush();
        }
        catch (IOException) { }
    }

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

    static RubyError Exit(int status, Value message)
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

    /// <summary>END { }, which registers its block only the first time.</summary>
    public static Value AtExitOnce(Proc block, FlipSite site)
    {
        if (!Interlocked.Exchange(ref site.On, true))
        {
            block.Dead = true; // a break has no call that it could end
            AtExit(block);
        }
        return Nil;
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
    /// Ends the program because of an exit in a Thread. False if this exception does not end it, or it is ending already.
    /// </summary>
    static bool EndFromThread(Exception error)
    {
        if (Embedded || !IsExit(error) || Interlocked.Exchange(ref ending, 1) != 0)
            return false;
        Environment.Exit(Finish(error));
        return true;
    }

    /// <summary>Runs the at_exit blocks when a program that embeds Ruby ends. Its exit code stays its own.</summary>
    internal static void EndEmbedded()
    {
        if (Interlocked.Exchange(ref ending, 1) != 0)
            return;
        processExiting = true;
        EnterFromHost();
        RunAtExit(null);
        TryFlush();
    }

    static int Finish(Exception error)
    {
        var last = RunAtExit(error);
        if (error != null && !IsExit(error))
            WriteError(error);
        TryFlush();
        return last == null ? 0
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
            CurError = last == null ? null : ErrorOf(last);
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
        TryFlush();
        string report;
        try
        {
            report = ErrorOf(e) is { } o ? Backtrace.Report(o) : e + "\n";
        }
        catch (Exception) // the error's own message method raised
        {
            report = $"{Backtrace.MainFile ?? "boule"}: unhandled exception ({ErrorOf(e).Class.Real().Name})\n";
        }
        if (ErrorOf(e) != null && Environment.GetEnvironmentVariable("BOULE_TRACE") != null)
            report += e.StackTrace + "\n";
        try
        {
            Console.Error.Write(report);
        }
        catch (IOException) { }
    }
}
