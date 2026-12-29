using Boule.Runtime;
using static Boule.Runtime.RT;

namespace Boule.StandardLibrary;

/// <summary>io/console on Windows, where the console has functions for what terminals elsewhere do with control sequences.</summary>
static partial class Console
{
    /// <summary>Calls the system with the console that an IO writes to. An error number becomes an exception.</summary>
    static void OnScreen(Value io, Func<nint, int> use, string failed = "")
    {
        if (Call(io, true, file => use(WindowsCalls.HandleOf(file))) is not 0 and var error)
            throw SystemError(error, failed);
    }

    /// <summary>The same with the state of its screen.</summary>
    static void OnScreen(Value io, Func<nint, WindowsConsole.Screen, int> use) =>
        OnScreen(io, console => WindowsConsole.GetScreen(console, out var screen) is not 0 and var error ? error : use(console, screen));

    static void Move(Value io, int lines, int columns) =>
        OnScreen(
            io,
            (console, screen) =>
                WindowsConsole.MoveTo(console, new() { X = (short)(screen.Cursor.X + columns), Y = (short)(screen.Cursor.Y + lines) })
        );

    /// <summary>What the methods for erasing take. nil is 0.</summary>
    static int EraseMode(Value v, int most, string name) =>
        v.IsNil ? 0
        : IsI(v) && ToInt(v) is var mode && mode >= 0 && mode <= most ? mode
        : throw Err(CArgumentError, $"wrong {name} erase mode: {ToS(v)}");

    static void DefineForWindows()
    {
        var io = CIO;
        D0(io, "winsize", s =>
        {
            WindowsConsole.Screen screen = default;
            Check(s, true, file => WindowsConsole.GetScreen(WindowsCalls.HandleOf(file), out screen));
            return new RArray([(long)screen.Rows, (long)screen.Columns]);
        });
        DA(io, "__set_winsize", 4, 4, (s, b, a) =>
        {
            int Part(int i) => a[i].IsNil ? 0 : (ushort)ToUInt(a[i]);
            var (rows, columns, _, _) = (Part(0), Part(1), Part(2), Part(3));
            string failed = null;
            int error = Call(s, true, file => WindowsConsole.Resize(WindowsCalls.HandleOf(file), rows, columns, out failed));
            return error == 0 ? s
                : failed == null ? throw Err(CArgumentError, $"out of range winsize: [{rows}, {columns}]")
                : throw SystemError(error, "- " + failed);
        });
        // there is nothing to flush
        foreach (var name in (string[])["iflush", "oflush", "ioflush"])
            D0(io, name, s =>
            {
                OpenFileOf(s);
                return s;
            });
        D0(io, "beep", s =>
        {
            WindowsConsole.Beep();
            return s;
        });
        D0(io, "ttyname", s => Truthy(Send(s, "tty?")) ? new RString("con") { Enc = REnc.Ascii } : Nil);

        D0(io, "cursor", s =>
        {
            RArray place = null;
            OnScreen(s, (console, screen) =>
            {
                place = new RArray([(long)(uint)(screen.Cursor.Y - screen.Window.Top), (long)screen.Cursor.X]);
                return 0;
            });
            return place;
        });
        DA(io, "goto", 2, 2, (s, b, a) =>
        {
            var (line, column) = (a[0], a[1]);
            OnScreen(s, (console, screen) =>
                WindowsConsole.MoveTo(console, new() { X = (short)ToUInt(column), Y = (short)(screen.Window.Top + ToUInt(line)) })
            );
            return s;
        });
        D1(io, "goto_column", (s, column) =>
        {
            OnScreen(s, (console, screen) => WindowsConsole.MoveTo(console, new() { X = (short)ToInt(column), Y = screen.Cursor.Y }));
            return s;
        });
        void DefineMove(string name, int down, int right) =>
            D1(io, name, (s, a) =>
            {
                int distance = ToInt(a);
                Move(s, down * distance, right * distance);
                return s;
            });
        DefineMove("cursor_up", -1, 0);
        DefineMove("cursor_down", 1, 0);
        DefineMove("cursor_left", 0, -1);
        DefineMove("cursor_right", 0, 1);
        void DefineScroll(string name, int direction) =>
            D1(io, name, (s, a) =>
            {
                int lines = direction * ToInt(a);
                OnScreen(s, console => WindowsConsole.Scroll(console, lines));
                return s;
            });
        DefineScroll("scroll_forward", 1);
        DefineScroll("scroll_backward", -1);
        D1(io, "erase_line", (s, a) =>
        {
            int mode = EraseMode(a, 2, "line");
            OnScreen(s, (console, screen) =>
            {
                var from = screen.Cursor;
                int count = mode switch
                {
                    0 => screen.Columns - from.X,
                    1 => from.X + 1,
                    _ => screen.Columns,
                };
                if (mode > 0)
                    from.X = 0;
                WindowsConsole.Clear(console, screen, from, count);
                return 0;
            });
            return s;
        });
        D1(io, "erase_screen", (s, a) =>
        {
            int mode = EraseMode(a, 3, "screen");
            OnScreen(s, (console, screen) =>
            {
                var cursor = screen.Cursor;
                var (from, count) = mode switch
                {
                    0 => (cursor, screen.Columns * (screen.Window.Bottom - cursor.Y + 1) - cursor.X),
                    1 => (new() { Y = screen.Window.Top }, screen.Columns * (cursor.Y - screen.Window.Top) + cursor.X + 1),
                    2 => (new() { Y = screen.Window.Top }, screen.Columns * screen.Rows),
                    _ => (default(WindowsConsole.Place), screen.Columns * screen.Size.Y), // also what one can scroll back to
                };
                WindowsConsole.Clear(console, screen, from, count);
                return 0;
            });
            return s;
        });

        D0(io, "__getwch", s =>
        {
            OpenFileOf(s);
            var (count, first, second) = WindowsConsole.ReadKey();
            return new RArray(count switch
            {
                0 => [],
                1 => [(long)first],
                _ => [(long)first, (long)second],
            });
        });
        D1(io, "__pressed?", (s, a) => WindowsConsole.IsPressed((int)ToUInt(a)));
        // forgets the next event. Whether it was a change of the size, or nil if there is none
        D0(io, "__pass_event", s =>
        {
            var next = new WindowsConsole.Event[1];
            bool some = false;
            Call(s, false, file =>
            {
                nint console = WindowsCalls.HandleOf(file);
                some = WindowsConsole.CountEvents(console) > 0 && WindowsConsole.ReadEvents(console, next, out int read) == 0 && read > 0;
                return 0;
            });
            return some ? next[0].Kind == WindowsConsole.SizeEvent : Nil;
        });

        var own = Sing((RClass)((RClass)CObject.K["Boule"].O).K["OwnConsole"].O);
        // an IO that reads what is typed and writes to the screen, or nil without a console
        D1(own, "open", (s, c) => OpenConsole((RClass)c.O) is { } console ? console : Nil);

        // for lib/boule/newer_console.rb
        D0(own, "define_newer", s =>
        {
            DefineNewer();
            return Nil;
        });
    }

    /// <summary>What a new version of the gem has more.</summary>
    static void DefineNewer()
    {
        var (io, modes) = (CIO, (RClass)CIO.K["ConsoleMode"].O);
        void DefineFlag(string name, uint flag)
        {
            D0(modes, name + "?", s => (((ConsoleModeObj)s.O).Mode.Console & flag) != 0);
            D1(modes, name + "=", (s, a) =>
            {
                ref var mode = ref ((ConsoleModeObj)s.O).Mode;
                mode.Console = Truthy(a) ? mode.Console | flag : mode.Console & ~flag;
                return s;
            });
        }
        DefineFlag("virtual_terminal_processing", WindowsConsole.Sequences);
        DefineFlag("wrap_at_eol_output", WindowsConsole.Wraps);
        D0(io, "hide_cursor", s =>
        {
            OnScreen(s, console => WindowsConsole.ShowCursor(console, false));
            return s;
        });
        D0(io, "show_cursor", s =>
        {
            OnScreen(s, console => WindowsConsole.ShowCursor(console, true));
            return s;
        });
        D0(io, "__key_pending?", s => WindowsConsole.HasKey());
        D0(io, "__pipe_name", s =>
        {
            string name = null;
            Call(s, false, file =>
            {
                name = WindowsConsole.PipeName(WindowsCalls.HandleOf(file));
                return 0;
            });
            return name == null ? Nil : V(name);
        });
        // the events that are there now. Integers for each, which the Ruby code gives names to
        D1(io, "__console_events", (s, most) =>
        {
            var all = new RArray();
            uint limit = ToUInt(most);
            int error = Call(s, false, file =>
            {
                nint console = WindowsCalls.HandleOf(file);
                int failed = WindowsConsole.GetMode(console, out _);
                uint there = Math.Min(WindowsConsole.CountEvents(console), limit);
                if (failed != 0 || there == 0)
                    return failed;
                var events = new WindowsConsole.Event[there];
                failed = WindowsConsole.ReadEvents(console, events, out int count);
                foreach (ref var x in events.AsSpan(0, count))
                    all.Push(new RArray(x.Kind switch
                    {
                        WindowsConsole.KeyEvent => [x.Kind, x.First, x.Repeats, x.Key, x.Scan, x.Character, x.Controls],
                        WindowsConsole.MouseEvent => [x.Kind, x.At.Y, x.At.X, x.Buttons, x.MouseControls, x.MouseFlags],
                        WindowsConsole.SizeEvent => [x.Kind, x.At.Y, x.At.X],
                        _ => new Value[] { x.Kind, x.First },
                    }));
                return failed;
            });
            return error == 0 ? all : throw SystemError(error, "");
        });
    }
}
