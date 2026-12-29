using Boule;
using Xunit;

public class LoadingTests
{
    [Fact]
    public async Task StartsInADeletedDirectory()
    {
        if (OperatingSystem.IsWindows())
            return;
        var (code, output, errors) = await AtExitTests.Run(
            "/bin/sh",
            "-c",
            "d=$(mktemp -d) && cd $d && rmdir $d && exec \"$0\" exec \"$1\" directory",
            Environment.ProcessPath,
            typeof(AtExitTests).Assembly.Location
        );
        Assert.Equal("", errors);
        Assert.Equal("Array\nfalse\n", output);
        Assert.Equal(0, code);
    }

    /// <summary>CRuby makes a string of 2 GB here, which .NET cannot. The error is the one that CRuby raises at its own StringIO::MAX_LENGTH.</summary>
    [Fact]
    public void StringIOHasALimit()
    {
        var e = Assert.Throws<RubyException>(() =>
            RubyEngine.Shared.Eval("require 'stringio'; s = StringIO.new('abc'); s.pos = 2**31 - 2; s.write('abcdef')")
        );
        Assert.Equal("ArgumentError", e.ClassName);
    }

    /// <summary>A thread that comes just when another one has finished the file finds the constant too.</summary>
    [Fact]
    public void ThreadsShareAutoload()
    {
        var directory = Directory.CreateTempSubdirectory("boule").FullName;
        try
        {
            for (int i = 0; i < 300; i++)
                File.WriteAllText($"{directory}/k{i}.rb", $"class Shared{i}; X = 1; end");
            var errors = RubyEngine.Shared.Eval(
                $$"""
                300.times.flat_map do |i|
                  Object.autoload(:"Shared#{i}", "{{directory}}/k#{i}")
                  go = false
                  threads = 4.times.map do |j|
                    Thread.new do
                      Thread.pass until go
                      (j * 37 % 50).times { }
                      Object.const_defined?(:"Shared#{i}") ? Object.const_get(:"Shared#{i}")::X && nil : "undefined"
                    rescue NameError => e
                      e.message
                    end
                  end
                  go = true
                  threads.map(&:value).compact
                end.join("\n")
                """
            );
            Assert.Equal("", errors.ToString());
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
