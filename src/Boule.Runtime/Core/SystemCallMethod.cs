using System.Runtime.InteropServices;

namespace Boule.Runtime;

/// <summary>Kernel#syscall. Elsewhere than on Linux the numbers are not a stable interface, so it is not implemented there.</summary>
public static partial class RT
{
    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    static extern nint SystemCall(nint number, nint a, nint b, nint c, nint d, nint e, nint f);

    static void DefineSystemCall()
    {
        const int most = 6; // what Linux takes
        if (!OperatingSystem.IsLinux())
        {
            DN(CKernel, "syscall", (s, b, a) => throw Err(CNotImpl, "syscall() function is unimplemented on this machine"));
            CKernel.M["syscall"].Unimplemented = true;
            return;
        }
        DN(CKernel, "syscall", (s, b, a) =>
        {
            if (a.Length == 0)
                throw Err(CArgumentError, "too few arguments for syscall");
            if (a.Length > 8)
                throw Err(CArgumentError, "too many arguments for syscall");
            if (Truthy(Verbose))
                WarnAs("deprecated", "We plan to remove a syscall function at future release. DL(Fiddle) provides safer alternative.");
            long number = ToLong(a[0]);
            var given = new nint[Math.Max(most, a.Length - 1)];
            var buffers = new List<(RString Text, nint At, int Length)>();
            try
            {
                for (int i = 1; i < a.Length; i++)
                {
                    if (TryStrItself(a[i]) is not { } text)
                    {
                        given[i - 1] = (nint)ToLong(a[i]);
                        continue;
                    }
                    if (text.IsFrozen)
                        throw FrozenErr(text);
                    var bytes = NoNull(text.Settled).Sp;
                    var at = Marshal.AllocHGlobal(bytes.Length + 1);
                    buffers.Add((text, at, bytes.Length));
                    unsafe
                    {
                        var to = new Span<byte>((void*)at, bytes.Length + 1);
                        bytes.CopyTo(to);
                        to[^1] = 0;
                    }
                    given[i - 1] = at;
                }
                var result = SystemCall((nint)number, given[0], given[1], given[2], given[3], given[4], given[5]);
                int error = Marshal.GetLastPInvokeError();
                // the system may have written there
                foreach (var (text, at, length) in buffers)
                    unsafe
                    {
                        var now = new ReadOnlySpan<byte>((void*)at, length);
                        if (!now.SequenceEqual(text.Settled.Sp))
                            text.Overwrite(0, now);
                    }
                return result != -1 ? (long)result : throw SystemError(error, "");
            }
            finally
            {
                foreach (var (_, at, _) in buffers)
                    Marshal.FreeHGlobal(at);
            }
        });
    }
}
