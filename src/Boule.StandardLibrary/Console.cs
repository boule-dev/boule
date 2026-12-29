using System.Runtime.InteropServices;
using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>An IO::ConsoleMode: the modes of a terminal at some time.</summary>
sealed class ConsoleModeObj(RClass c) : RObject(c)
{
    public Terminal.Mode Mode;
}

/// <summary>What io/console needs from the system. The rest is in lib/io/console.so.rb.</summary>
static partial class Console
{
    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    static extern nint UnixWrite(int file, ref byte from, nint count);

    /// <summary>Calls the system with the descriptor of an IO.</summary>
    /// <param name="writes">Whether to take the one for writing, if the IO has two.</param>
    static int Call(Value io, bool writes, Func<int, int> use)
    {
        var file = OpenFileOf(io);
        try
        {
            return Held(HandleOf(writes ? file.Sink : file.Inner), use);
        }
        finally
        {
            GC.KeepAlive(file);
        }
    }

    /// <summary>The same. An error number becomes an exception with the name of the file.</summary>
    static void Check(Value io, bool writes, Func<int, int> use)
    {
        if (Call(io, writes, use) is not 0 and var error)
            throw SystemError(error, OpenFileOf(io).Path is { } path ? "- " + path : "");
    }

    static readonly ulong allEcho = Terminal.Echo | Terminal.EchoErase | Terminal.EchoKill | Terminal.EchoNewline;

    static void SetEcho(ref Terminal.Mode mode, bool on)
    {
        if (OperatingSystem.IsWindows())
            mode.Console = on ? mode.Console | WindowsConsole.Echo : mode.Console & ~WindowsConsole.Echo;
        else
            mode.Local = on ? mode.Local | allEcho : mode.Local & ~allEcho;
    }

    static bool Echoes(Terminal.Mode mode) =>
        OperatingSystem.IsWindows() ? (mode.Console & WindowsConsole.Echo) != 0 : (mode.Local & (Terminal.Echo | Terminal.EchoNewline)) != 0;

    static void SetCooked(ref Terminal.Mode mode)
    {
        if (OperatingSystem.IsWindows())
        {
            mode.Console |= WindowsConsole.Echo | WindowsConsole.Lines | WindowsConsole.Signals;
            return;
        }
        mode.Input |= Terminal.BreakInterrupts | Terminal.Strip | Terminal.ReturnIsNewline | Terminal.StartStop;
        mode.Output |= Terminal.Process;
        mode.Local |= allEcho | Terminal.Lines | Terminal.Signals | Terminal.Extended;
    }

    static void SetRaw(ref Terminal.Mode mode, Value least, Value time, Value signals)
    {
        int? min = least.IsNil ? null : ToInt(least),
            tenths = time.IsNil ? null : ToInt(Send(time, "*", 10));
        if (!signals.IsNil && signals.O != TrueO && Truthy(signals))
            throw Err(CArgumentError, "true or false expected as intr: " + ToS(signals));
        if (OperatingSystem.IsWindows())
        {
            mode.Console = 0; // there is nothing for the rest
            return;
        }
        Terminal.MakeRaw(ref mode);
        mode.Local &= ~(Terminal.EchoErase | Terminal.EchoKill);
        if (min >= 0)
            mode.Least = (byte)min;
        if (tenths >= 0)
            mode.Time = (byte)tenths;
        if (!Truthy(signals))
            return;
        mode.Input |= Terminal.BreakInterrupts;
        mode.Local |= Terminal.Signals;
        mode.Output |= Terminal.Process;
    }

    static RString CheckPrompt(Value v)
    {
        var text = ToStr(v);
        return !text.Sp.Contains((byte)0) ? text : throw Err(CArgumentError, "string contains null byte");
    }

    public static void Define()
    {
        var c = new RClass("IO::ConsoleMode", CObject);
        CIO.K["ConsoleMode"] = c;
        c.Allocator = k => new ConsoleModeObj(k);
        static ConsoleModeObj M(Value v) => v.O as ConsoleModeObj ?? throw Err(CTypeError, $"wrong argument type {Named(v)} (expected console-mode)");
        D1(c, "initialize_copy", (s, a) =>
        {
            M(s).Mode = M(a).Mode;
            return s;
        });
        D1(c, "echo=", (s, a) =>
        {
            SetEcho(ref M(s).Mode, Truthy(a));
            return s;
        });
        DA(c, "__raw!", 3, 3, (s, b, a) =>
        {
            SetRaw(ref M(s).Mode, a[0], a[1], a[2]);
            return s;
        });
        D0(c, "__cook", s =>
        {
            SetCooked(ref M(s).Mode);
            return s;
        });
        D0(c, "__limits", s => new RArray([(long)M(s).Mode.Least, (long)M(s).Mode.Time]));
        DA(c, "__set_limits", 2, 2, (s, b, a) =>
        {
            (M(s).Mode.Least, M(s).Mode.Time) = ((byte)ToInt(a[0]), (byte)ToInt(a[1]));
            return s;
        });
        D1(c, "__byte", (s, a) => ToInt(a) is >= 0 and < 255 and var n ? (long)n : 255L);
        D0(c, "__echo?", s => Echoes(M(s).Mode));

        var io = CIO;
        D0(io, "console_mode", s =>
        {
            var found = new ConsoleModeObj(c);
            Check(s, false, file => Terminal.Get(file, out found.Mode));
            return found;
        });
        D1(io, "console_mode=", (s, a) =>
        {
            var mode = M(a).Mode;
            Check(s, false, file => Terminal.Set(file, mode));
            return a;
        });
        // for methods with a block: an error number instead of an exception. The argument says which descriptor
        D1(io, "__console_mode", (s, a) =>
        {
            var found = new ConsoleModeObj(c);
            int error = Call(s, Truthy(a), file => Terminal.Get(file, out found.Mode));
            return error == 0 ? found : (long)error;
        });
        DA(io, "__set_console_mode", 2, 2, (s, b, a) =>
        {
            var mode = M(a[1]).Mode;
            return (long)Call(s, Truthy(a[0]), file => Terminal.Set(file, mode));
        });
        D0(io, "__two_descriptors?", s => OpenFileOf(s) is var file && file.Inner != file.Sink);

        if (OperatingSystem.IsWindows())
            DefineForWindows();
        else
            DefineForUnix();
        // numbers as they are written into the control sequences: 32 bits, the first ones without a sign
        D1(io, "__position", (s, a) => (long)(int)(ToUInt(a) + 1));
        D1(io, "__distance", (s, a) => (long)ToInt(a));

        // what is not an IO, but like one: a StringIO
        var readable = StringIO.Generic("generic_readable");
        DN(readable, "getch", (s, b, a) => Send(s, "getc", a));
        DA(readable, "getpass", 0, 1, (s, b, a) =>
        {
            if (a.Length > 0 && !a[0].IsNil)
                Send(s, "write", CheckPrompt(a[0]));
            if (Responds(s, "flush"))
                Send(s, "flush");
            Value line;
            try
            {
                line = Send(s, "gets");
            }
            finally
            {
                Send(s, "write", V("\n"));
            }
            if (!line.IsNil)
                Send(line, "chomp!", V("\n"));
            return line;
        });

        var own = Sing((RClass)((RClass)CObject.K["Boule"].O).K["OwnConsole"].O);
        D1(own, "check_prompt", (s, a) => CheckPrompt(a));
        // for lib/boule/newer_console.rb: what Ruby code cannot do
        D0(own, "become_newer", s =>
        {
            c.Name = "IO::Console::Mode";
            if (!OperatingSystem.IsWindows())
                OnlyOnWindows("console_input_events");
            return Nil;
        });
    }

    static void OnlyOnWindows(string name)
    {
        DN(CIO, name, (s, b, a) => throw NotHere(name));
        CIO.M[name].Unimplemented = true;
    }

    static void DefineForUnix()
    {
        var io = CIO;
        D0(io, "winsize", s =>
        {
            Terminal.Size size = default;
            Check(s, true, file => Terminal.GetSize(file, out size));
            return new RArray([(long)size.Rows, (long)size.Columns]);
        });
        DA(io, "__set_winsize", 4, 4, (s, b, a) =>
        {
            ushort Part(int i) => a[i].IsNil ? (ushort)0 : (ushort)ToUInt(a[i]);
            var size = new Terminal.Size { Rows = Part(0), Columns = Part(1), Width = Part(2), Height = Part(3) };
            Check(s, true, file => Terminal.SetSize(file, size));
            return s;
        });
        D0(io, "iflush", s =>
        {
            Check(s, false, file => Terminal.Flush(file, true, false));
            return s;
        });
        D0(io, "oflush", s =>
        {
            Check(s, true, file => Terminal.Flush(file, false, true));
            return s;
        });
        D0(io, "ioflush", s =>
        {
            bool two = OpenFileOf(s) is var file && file.Inner != file.Sink;
            Check(s, false, number => Terminal.Flush(number, true, !two));
            if (two)
                Check(s, true, number => Terminal.Flush(number, false, true));
            return s;
        });
        D0(io, "beep", s =>
        {
            byte bell = 7;
            Check(s, true, file => UnixWrite(file, ref bell, 1) < 0 ? Marshal.GetLastPInvokeError() : 0);
            return s;
        });
        D0(io, "ttyname", s =>
        {
            if (!Truthy(Send(s, "tty?")))
                return Nil;
            byte[] name = null;
            Check(s, false, file => Terminal.NameOf(file, out name));
            return Frozen(new RString(name) { Enc = REnc.Ascii });
        });
        OnlyOnWindows("pressed?");
        OnlyOnWindows("check_winsize_changed");
    }
}
