using System.Diagnostics;
using Boule;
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
            default:
                return 100;
        }
    }

    [Theory]
    [InlineData("return", 5, "main 3 nil 1", "late (RuntimeError)")]
    [InlineData("exit", 6, "SystemExit 3 1", "")]
    [InlineData("Environment.Exit", 7, "2 1", "unexpected return (LocalJumpError)")]
    [InlineData("exit!", 8, "0", "")]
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
