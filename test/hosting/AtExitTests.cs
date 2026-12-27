using System.Diagnostics;
using Boule;
using Boule.Runtime;
using Xunit;

/// <summary>What happens when the program ends can only be seen from outside, so these tests start this assembly as a program.</summary>
public class AtExitTests
{
    static int Main(string[] args)
    {
        var ruby = RubyEngine.Shared;
        switch (args[0])
        {
            case "return":
                ruby.Eval("at_exit { puts 1 }; at_exit { p $!; raise 'late' }; END { puts 3 }");
                Console.WriteLine("main");
                return 5;
            case "exit":
                ruby.Eval("at_exit { puts 1 }; at_exit { exit 9 }");
                try
                {
                    ruby.Eval("exit 3");
                }
                catch (RubyException e)
                {
                    Console.WriteLine($"{e.ClassName} {e.Error.Call<long>("status")}");
                }
                return 6;
            case "Environment.Exit":
                ruby.Eval(
                    """
                    at_exit { puts 1 }
                    def leave
                      at_exit { puts 2; return }
                      DotNet::System::Environment.exit(7)
                    end
                    leave
                    """
                );
                return 0;
            case "exit!":
                ruby.Eval("at_exit { puts 1 }; puts 0; exit! 8");
                return 0;
            case "exec":
                ruby.Eval("begin; exec 'true'; rescue NotImplementedError => e; puts e.message[0, 6]; end; puts `echo on`");
                return 4;
            case "exit! in a block":
                ruby.Eval("at_exit { puts 'no' }; at_exit { puts 1; exit! 9; puts 2 }");
                return 5;
            case "output":
                ruby.Eval("at_exit { warn 'last' }; at_exit { raise 'late' }; at_exit { print 'block' }");
                ruby.Eval("at_exit { DotNet::System::Console.error.write_line('first') }");
                return 5;
            case "directory":
                ruby.Eval("puts $LOAD_PATH.class, require('set')");
                return 0;
            case "task":
            case "timer":
            case "array":
                RT.Embedded = false; // as in a program of the boule command, which looks for deadlocks
                ruby.SetGlobal("$net", new Later());
                ruby.Eval(
                    args[0] switch
                    {
                        "task" => """
                        q = Queue.new
                        DotNet::System::Threading::Tasks::Task.delay(300).continue_with { |t| q << 5 }
                        p q.pop
                        """,
                        "timer" => """
                        m, c, done = Mutex.new, ConditionVariable.new, false
                        timer = DotNet::System::Threading::Timer.new(->(x) { m.synchronize { done = true; c.signal } }, nil, 300, -1)
                        m.synchronize { c.wait(m) until done }
                        p 5
                        """,
                        _ => """
                        q = Queue.new
                        $net.call([-> { q << 5 }])
                        p q.pop
                        """,
                    }
                );
                return 0;
            case "deadlock in handle_interrupt":
            case "deadlock in wait":
                RT.Embedded = false;
                new Thread(() =>
                {
                    Thread.Sleep(1000);
                    var start = Process.GetCurrentProcess().TotalProcessorTime; // after the start of the program
                    Thread.Sleep(1000);
                    Console.Write((Process.GetCurrentProcess().TotalProcessorTime - start).TotalMilliseconds < 300 ? "idle" : "busy");
                    Environment.Exit(0);
                }).Start();
                ruby.Eval(
                    args[0].EndsWith("wait")
                        ? "m, c = Mutex.new, ConditionVariable.new; Thread.new { sleep 0.1; m.lock; c.signal; Queue.new.pop }; m.synchronize { c.wait(m) }"
                        : "Thread.handle_interrupt(Exception => :never) { Queue.new.pop }"
                );
                return 1;
            case "signals":
                ruby.Eval(
                    """
                    at_exit { puts "bye" }
                    trap(:USR1) { puts "handler" }
                    trap(:USR2) { raise "late" }
                    Process.kill(:USR1, $$)
                    puts "and"
                    trap(:TERM) { puts "exit"; exit 4 }
                    """
                );
                foreach (var signal in new[] { "USR1", "USR2", "TERM" })
                {
                    ruby.Eval($"Thread.new {{ Process.kill(:{signal}, $$) }}.join");
                    Thread.Sleep(signal == "TERM" ? 10_000 : 500); // no Ruby code
                }
                return 1;
            case "signal by default":
                ruby.Eval("p trap(:TERM) { }, trap(:TERM, 'DEFAULT').class, trap(:TERM, 'DEFAULT')");
                ruby.Eval("Process.kill(:TERM, $$)");
                Thread.Sleep(10_000);
                return 1;
            default:
                return 100;
        }
    }

    [Theory]
    [InlineData("return", 5, "main 3 nil 1", "late (RuntimeError)")]
    [InlineData("exit", 6, "SystemExit 3 1", "")]
    [InlineData("Environment.Exit", 7, "2 1", "unexpected return (LocalJumpError)")]
    [InlineData("exit!", 8, "0", "")]
    [InlineData("exec", 4, "exec() on", "")]
    [InlineData("exit! in a block", 9, "1", "")]
    public async Task BlocksRunWhenTheProgramEnds(string how, int status, string output, string error)
    {
        var (code, printed, errors) = await Run(Environment.ProcessPath, "exec", typeof(AtExitTests).Assembly.Location, how);
        Assert.Equal(output, string.Join(" ", printed.Split((char[])null, StringSplitOptions.RemoveEmptyEntries)));
        if (error == "")
            Assert.Equal("", errors);
        else
            Assert.Contains(error, errors);
        Assert.Equal(status, code);
    }

    [Theory]
    [InlineData("signals", 4, "handler and handler exit bye", "late (RuntimeError)")]
    [InlineData("signal by default", 143, "\"DEFAULT\" Proc \"DEFAULT\"", "")]
    public async Task SignalsReachRubyAndDotNet(string how, int status, string output, string error)
    {
        if (!OperatingSystem.IsWindows())
            await BlocksRunWhenTheProgramEnds(how, status, output, error);
    }

    /// <summary>Calls a lambda from an Array on another thread, later.</summary>
    public class Later
    {
        public void Call(IList<object> blocks) =>
            Task.Delay(300).ContinueWith(_ => ((RubyValue)blocks[0]).Call<object>("call"));
    }

    [Theory]
    [InlineData("task", "5")]
    [InlineData("timer", "5")]
    [InlineData("array", "5")]
    [InlineData("deadlock in handle_interrupt", "idle")]
    [InlineData("deadlock in wait", "idle")]
    public async Task WaitingIsOnlyADeadlockIfNothingCanEndIt(string how, string output)
    {
        var (code, printed, errors) = await Run(Environment.ProcessPath, "exec", typeof(AtExitTests).Assembly.Location, how);
        Assert.Equal((0, output, ""), (code, printed.Trim(), errors));
    }

    [Fact]
    public async Task ExitCodeStaysWhenOutputFails()
    {
        if (!File.Exists("/dev/full"))
            return;
        var (code, _, errors) = await Run(
            "/bin/sh",
            "-c",
            "exec \"$0\" exec \"$1\" output >/dev/full",
            Environment.ProcessPath,
            typeof(AtExitTests).Assembly.Location
        );
        Assert.Contains("first", errors);
        Assert.Contains("late (RuntimeError)", errors);
        Assert.Equal(5, code);
    }

    internal static async Task<(int Code, string Output, string Errors)> Run(string file, params string[] arguments)
    {
        var start = new ProcessStartInfo(file, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var program = Process.Start(start);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var output = program.StandardOutput.ReadToEndAsync(limit.Token);
            var errors = program.StandardError.ReadToEndAsync(limit.Token);
            await program.WaitForExitAsync(limit.Token);
            return (program.ExitCode, await output, await errors);
        }
        catch (OperationCanceledException)
        {
            program.Kill();
            throw new TimeoutException("the program did not end");
        }
    }
}
