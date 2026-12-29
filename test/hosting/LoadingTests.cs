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

    /// <summary>`require` finds the gems that come with Boule, but none that is installed on the machine: neither here nor for what those need.</summary>
    [Fact]
    public void FindsOnlyGemsOfBoule()
    {
        var (home, before) = (Directory.CreateTempSubdirectory("boule").FullName, Environment.GetEnvironmentVariable("GEM_HOME"));
        try
        {
            foreach (var (name, file) in new[] { ("rexml", "rexml/document"), ("other", "other") })
            {
                Directory.CreateDirectory($"{home}/specifications");
                File.WriteAllText($"{home}/specifications/{name}-99.0.gemspec", $"# -*- encoding: utf-8 -*-\n# stub: {name} 99.0 ruby lib\n\nGem::Specification.new {{ |s| s.name = '{name}'; s.version = '99.0' }}\n");
                Directory.CreateDirectory(Path.GetDirectoryName($"{home}/gems/{name}-99.0/lib/{file}.rb"));
                File.WriteAllText($"{home}/gems/{name}-99.0/lib/{file}.rb", "raise 'not this one'");
            }
            Environment.SetEnvironmentVariable("GEM_HOME", home);
            Assert.Equal("[[\"1\", \"2\"]]", RubyEngine.Shared.Eval("require 'csv'; CSV.parse('1,2').inspect").ToString());
            Assert.Equal("3.4.4", RubyEngine.Shared.Eval("require 'rss'; REXML::VERSION").ToString());
            Assert.Equal("LoadError", Assert.Throws<RubyException>(() => RubyEngine.Shared.Eval("require 'other'")).ClassName);
            Assert.Equal("[]", RubyEngine.Shared.Eval("(%w[matrix prime drb observer] * 3).map { |l| Thread.new { require l; nil rescue $! } }.map(&:value).compact.inspect").ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("GEM_HOME", before);
            Directory.Delete(home, true);
        }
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
