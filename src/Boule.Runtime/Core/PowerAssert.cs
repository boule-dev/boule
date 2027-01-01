using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>What the gem power_assert needs, see "power_assert" in docs/architecture.md and boule/power_assert.rb.</summary>
public static partial class RT
{
    /// <summary>The gem has been loaded.</summary>
    public static bool HasPowerAssert { get; private set; }

    /// <summary>Whether a file of the gem has to see a RubyVM. Older versions ask for it in the second one, too.</summary>
    static bool IsPowerAssert(string file) =>
        file.EndsWith("/power_assert.rb", StringComparison.Ordinal) && !file.StartsWith(Library + "/", StringComparison.Ordinal) && IsFile(file[..^3] + "/context.rb")
        || HasPowerAssert && file.EndsWith("/power_assert/enable_tracepoint_events.rb", StringComparison.Ordinal);

    static void LoadPowerAssert(string file)
    {
        RequireFile(InLibrary("boule/power_assert.rb"));
        Send(ConstAt(new Value(CObject), "Boule"), "__load_power_assert", V(file));
    }

    /// <summary>How many blocks of assertions run, in all threads.</summary>
    static int recorders;

    /// <summary>At the start of the block of an assertion, whether to call Record. Assertions without the gem can run while one with it does.</summary>
    /// <param name="line">Where it calls a method first, or 0</param>
    [CompiledCode, MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsRecorded(Proc block, int line) => recorders != 0 && StartsRecord(block, line);

    static bool StartsRecord(Proc block, int line)
    {
        var fiber = FiberObj.Now;
        if (fiber.Recorder == null || fiber.Recorded?.Kind != (block.CopyOf ?? block).Kind) // it can have run step by step before
            return false;
        fiber.Recorded = null; // the block can come to itself again
        fiber.Recorder.CallN(fiber.Recorder.Self, null, [Nil, Nil, (long)line]);
        return true;
    }

    /// <summary>What a call in the block of an assertion gave.</summary>
    [CompiledCode, MethodImpl(MethodImplOptions.NoInlining)]
    public static void Record(Value result, string name, int line)
    {
        var fiber = FiberObj.Now;
        if (fiber.Recorder is not { } recorder)
            return;
        fiber.Recorder = null; // it calls `inspect`, which can have assertions of its own
        try
        {
            recorder.CallN(recorder.Self, null, [RSymbol.Get(name), result, (long)line]);
        }
        finally
        {
            fiber.Recorder = recorder;
        }
    }

    static void BootPowerAssert()
    {
        D0(Sing(CPrimitive), "has_power_assert", s =>
        {
            HasPowerAssert = true;
            return Nil;
        });
        // The first one gets the calls in the second one, a block. Gives the one before, which has to be put back
        DA(Sing(CPrimitive), "record_calls", 2, 2, (s, _, a) =>
        {
            var fiber = FiberObj.Now;
            var before = fiber.Recorder;
            fiber.Recorder = a[0].O as Proc;
            fiber.Recorded = a[1].O as Proc;
            Interlocked.Add(ref recorders, (a[0].IsNil ? 0 : 1) - (before == null ? 0 : 1));
            return before == null ? Nil : new Value(before);
        });
    }
}
