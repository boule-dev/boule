using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>The system calls for lib/pty.rb.</summary>
static unsafe class Pty
{
    [DllImport("libc", SetLastError = true)]
    static extern int posix_openpt(int flags);

    [DllImport("libc", SetLastError = true)]
    static extern int grantpt(int master);

    [DllImport("libc", SetLastError = true)]
    static extern int unlockpt(int master);

    [DllImport("libc")]
    static extern int ptsname_r(int master, byte* name, nuint size);

    /// <summary>A new terminal: the end for the program that shows it, and the other end with its path. Null if there is none left.</summary>
    static (Descriptor Master, Descriptor Slave, string Path)? Open()
    {
        bool mac = OperatingSystem.IsMacOS();
        int readWrite = 2, // O_RDWR
            notControlling = mac ? 0x20000 : 0x100; // O_NOCTTY
        int file;
        using (SystemCalls.AloneOnMac())
        {
            file = posix_openpt(readWrite | notControlling | (mac ? 0 : 0x80000)); // O_CLOEXEC
            if (file < 0)
                return null;
            if (mac)
                SystemCalls.CloseOnExec(file);
        }
        var master = new Descriptor(file, true);
        const int room = 1024;
        var name = stackalloc byte[room];
        if (grantpt(file) == 0 && unlockpt(file) == 0 && ptsname_r(file, name, room) == 0)
        {
            var path = Marshal.PtrToStringUTF8((nint)name);
            int slave = SystemCalls.Open(path, readWrite | notControlling, 0);
            if (slave >= 0)
                return (master, new Descriptor(slave, true), path);
        }
        master.Dispose();
        return null;
    }

    static (Descriptor Master, Descriptor Slave, string Path) New()
    {
        if (Open() is { } terminal)
            return terminal;
        GC.Collect(); // the program may have lost some without closing them
        GC.WaitForPendingFinalizers();
        return Open() ?? throw Err(CRuntimeError, "can't get Master/Slave device");
    }

    /// <summary>The number of a descriptor, which belongs to the caller from now on.</summary>
    static Value Release(Descriptor file)
    {
        long number = file.Number;
        file.SetHandleAsInvalid();
        return number;
    }

    public static void Define()
    {
        var own = Sing((RClass)CObject.K["PTY"].O);
        // [the number of the master, that of the slave, its path]
        D0(own, "__open", s =>
        {
            var (master, slave, path) = New();
            return new RArray([Release(master), Release(slave), new RString(path)]);
        });
        // [the number of the master, that of a copy, the path of the slave, the process]
        DN(own, "__spawn", (s, b, a) =>
        {
            var (master, slave, path) = New();
            Descriptor copy = null;
            try
            {
                // before the program starts: nobody would know of it if this failed
                int number = SystemCalls.Control(master.Number, SystemCalls.DuplicateCloseOnExec, 0);
                if (number < 0)
                    throw SystemError(Marshal.GetLastPInvokeError(), "dup()");
                copy = new Descriptor(number, true);
                long process = SpawnInTerminal(a, path);
                return new RArray([Release(master), Release(copy), new RString(path), process]);
            }
            catch
            {
                master.Dispose();
                copy?.Dispose();
                throw;
            }
            finally
            {
                slave.Dispose();
            }
        });
    }
}
