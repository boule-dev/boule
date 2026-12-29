using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// Makes Process.daemon possible for programs that ask for it: they have a second process around them from the start, which can end while they go on.
/// See eng/outer-process.c, and "Process.daemon" in docs/architecture.md.
/// </summary>
public static class OuterProcess
{
    /// <summary>Whether this process may become a daemon.</summary>
    internal static bool Exists { get; private set; }

    /// <summary>How to ask for it, for the error of a program that has not.</summary>
    public static string HowToAsk { get; set; }

    const string Variable = "BOULE_OUTER_PROCESS"; // as in outer-process.c

    static int parent; // of the outer process, or 0

    [DllImport("rbs")]
    static extern int boule_become_outer();

    [DllImport("rbs")]
    static extern int boule_become_inner();

    [DllImport("rbs")]
    static extern int boule_become_daemon(int keepDirectory, int keepStreams);

    /// <summary>
    /// Call it before anything else that costs time or changes something, since the program starts once more here. Returns in the inner process.
    /// </summary>
    public static void Start()
    {
        if (Exists || OperatingSystem.IsWindows()) // CRuby has no daemon there, either
            return;
        ProgramFiles.Open(); // the C library can be in there
        parent = boule_become_inner();
        if (parent == 0 && boule_become_outer() is var error)
            throw new InvalidOperationException($"cannot start the program a second time, which Process.daemon needs: {Marshal.GetPInvokeErrorMessage(error)}");
        Environment.SetEnvironmentVariable(Variable, null); // .NET has its own copy of them
        Exists = true;
    }

    /// <summary>What Process.ppid is. The outer process only stands for this one.</summary>
    internal static int Parent(int real) => HasOuter ? parent : real;

    static volatile bool left;

    /// <summary>Whether there is one now, in the same process group.</summary>
    internal static bool HasOuter => parent != 0 && !left;

    [DllImport("rbs")]
    static extern int boule_signal_came_twice(int signal);

    [DllImport("rbs")]
    static extern void boule_signal_to_self(int signal);

    /// <summary>For each signal that comes: true if it is the same as one before, which the outer process also got and passed on.</summary>
    internal static bool CameTwice(int signal) => HasOuter && boule_signal_came_twice(signal) != 0;

    /// <summary>Before this process sends itself a signal, which is never the same as another.</summary>
    internal static void SendsToSelf(int signal)
    {
        if (HasOuter)
            boule_signal_to_self(signal);
    }

    /// <returns>0, or an errno.</returns>
    internal static int Leave(bool keepDirectory, bool keepStreams)
    {
        var error = boule_become_daemon(keepDirectory ? 1 : 0, keepStreams ? 1 : 0);
        left = error == 0;
        return error;
    }
}
