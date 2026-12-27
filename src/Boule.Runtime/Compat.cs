using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>What the compiler no longer uses, for DLLs that exist already: see <see cref="CompiledCodeAttribute"/>.</summary>
public static partial class RT
{
    // Until interface 6, the state of a flip-flop belonged to its place in the source, not to a call of the method.
    [CompiledCode(1), MethodImpl(256)]
    public static bool FlipIsOn(FlipSite site) => site.On;

    [CompiledCode(1), MethodImpl(256)]
    public static void FlipSet(FlipSite site, bool on) => site.On = on;

    /// <summary>Until interface 18, an ensure used this. A throw that had left a rescue did not end it.</summary>
    [CompiledCode(3)]
    public static void SetError(Exception e)
    {
        if (e is not Unwind)
            CurError = ErrorFrom(e);
    }
}
