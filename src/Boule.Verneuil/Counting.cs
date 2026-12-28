using System.Reflection.Emit;
using Boule.Runtime;
using static System.Reflection.Emit.OpCodes;

namespace Boule.Verneuil;

/// <summary>What code counts for the library `coverage`. Which places these are is in CoveragePlan.</summary>
sealed partial class Fn
{
    Node announced; // a statement that has just been counted and that Value gets next

    void Announce(Node n)
    {
        Count(n);
        announced = n;
    }

    void Count(Node n)
    {
        if (n == null)
            return;
        Probe(n);
        if (C.Counts is not { } counts || !counts.Lines.TryGetValue(n, out int line) || (CoveredFile.Mode & CoveredFile.Modes.Lines) == 0)
            return;
        K(counts.File);
        I(line);
        bool once = (CoveredFile.Mode & CoveredFile.Modes.Once) != 0;
        if (once)
        {
            K(counts.Seen);
            I(counts.PlaceForOnce(n));
        }
        CallCounter(once ? nameof(CoveredFile.CountLineOnce) : nameof(CoveredFile.CountLine));
    }

    /// <param name="branch">Its number in the statement, as in the result.</param>
    void CountBranch(Node of, int branch)
    {
        if ((CoveredFile.Mode & CoveredFile.Modes.Branches) == 0 || C.Counts?.CounterOf(of, branch) is not { } counter)
            return;
        K(C.Counts.Counters);
        I(counter);
        CallCounter(nameof(CoveredFile.CountBranch));
    }

    void CountCall()
    {
        if (C.Counts == null || (CoveredFile.Mode & CoveredFile.Modes.Methods) == 0 || s.N is not DefNode method)
            return;
        K(C.Counts.MethodOf(method));
        Home();
        CallCounter(nameof(CoveredFile.CountCall));
    }

    // these are not for DLLs, so they are not part of the interface
    void CallCounter(string name) => g.Emit(Call, typeof(CoveredFile).GetMethod(name));
}
