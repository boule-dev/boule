using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>
/// A file descriptor of the C library. On Unix SafeFileHandle would be the same, but on Windows it stands for what the system itself uses, and
/// not for the numbers that Ruby programs see, and that dup2 and child processes are about.
/// </summary>
public sealed class Descriptor : SafeHandle
{
    /// <param name="owned">Whether it is closed when nobody uses this any more.</param>
    public Descriptor(int number, bool owned)
        : base(-1, owned) => SetHandle(number);

    public int Number => (int)handle;

    public override bool IsInvalid => handle < 0;

    protected override bool ReleaseHandle() => SystemCalls.Close((int)handle) == 0;
}
