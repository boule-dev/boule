using System.Numerics;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Boule.Tests;

/// <summary>C# calling Ruby.</summary>
public class HostingTests
{
    static readonly RubyEngine Ruby = RubyEngine.Shared;

    [Fact]
    public void ReturnsValues()
    {
        Assert.Equal(3, Ruby.Eval<int>("1 + 2"));
        Assert.Equal(3L, Ruby.Eval<object>("1 + 2"));
        Assert.Equal(1.5, Ruby.Eval<double>("3 / 2.0"));
        Assert.Equal("héllo", Ruby.Eval<string>("'h' + 'éllo'"));
        Assert.Equal("sym", Ruby.Eval<string>(":sym"));
        Assert.True(Ruby.Eval<bool>("1 < 2"));
        Assert.Equal(BigInteger.Pow(2, 100), Ruby.Eval<BigInteger>("2 ** 100"));
        Assert.Equal([1, 2, 3], Ruby.Eval<int[]>("[1, 2, 3]"));
        Assert.Equal(["a", "b"], Ruby.Eval<List<string>>("%w[a b]"));
        Assert.Equal(2, Ruby.Eval<Dictionary<string, int>>("{a: 1, b: 2}")["b"]);
        Assert.Null(Ruby.Eval<string>("nil"));
        Assert.Null(Ruby.Eval<int?>("nil"));
        Assert.True(Ruby.Eval("nil").IsNil);
        Assert.True(Ruby.Eval("").IsNil);
    }

    [Theory]
    [InlineData("nil")]
    [InlineData("'1'")]
    [InlineData("1.5")]
    [InlineData("2 ** 40")]
    public void RefusesLossyConversions(string code) =>
        Assert.Throws<InvalidCastException>(() => Ruby.Eval<int>(code));

    [Fact]
    public void KeepsRubyObjects()
    {
        var a = Ruby.Eval("[3, 1, 2]");
        Assert.Equal("Array", a.ClassName);
        Assert.Equal("[1, 2, 3]", a.Call("sort").Inspect());
        Assert.Equal(3, a.Call<int>("size"));
        a.Call("push", 4);
        Assert.Equal("[3, 1, 2, 4]", a.ToString());
        Assert.Equal(Ruby.Eval("[3, 1, 2, 4]"), a);
        Assert.Equal(Ruby.Eval("[3, 1, 2, 4]").GetHashCode(), a.GetHashCode());
        Assert.Same(a, a.As<object>());
    }

    [Fact]
    public void PassesArguments()
    {
        Ruby.Eval("def describe(*a) = a.map { |x| x.class.name }.join(' ')");
        Assert.Equal(
            "Integer Integer Integer Float String TrueClass NilClass Array",
            Ruby.Call<string>("describe", 1, 2L, ulong.MaxValue, 1.5f, "s", true, null, Ruby.Eval("[]"))
        );
        Assert.Equal("NilClass", Ruby.Call<string>("describe", null));
        Assert.Equal("", Ruby.Call<string>("describe"));
    }

    [Fact]
    public void SharesGlobals()
    {
        var c = new Counter(5);
        Ruby.SetGlobal("$counter", c);
        Ruby.Eval("$counter.count += 1");
        Assert.Equal(6, c.Count);
        Assert.Same(c, Ruby.GetGlobal("$counter").As<Counter>());
        Assert.True(Ruby.GetGlobal("$never_set").IsNil);
        Assert.Throws<ArgumentException>(() => Ruby.SetGlobal("counter", 1));
    }

    [Fact]
    public void ReportsRubyErrors()
    {
        var e = Assert.Throws<RubyException>(() =>
            Ruby.Eval("def boom = raise(KeyError, 'gone')\nboom", "shop.rb", 10)
        );
        Assert.Equal("KeyError", e.ClassName);
        Assert.Equal("gone", e.Message);
        Assert.True(e.IsA("IndexError"));
        Assert.True(e.IsA("StandardError"));
        Assert.False(e.IsA("TypeError"));
        Assert.Null(e.InnerException);
        Assert.Equal("gone", e.Error.Call<string>("message"));
        Assert.StartsWith("shop.rb:10:in", e.RubyBacktrace[0]);
        Assert.StartsWith("shop.rb:11:in", e.RubyBacktrace[1]);
        Assert.Contains("shop.rb:10", e.ToString());
    }

    [Theory]
    [InlineData("def (", "SyntaxError")]
    [InlineData("no_such_thing", "NameError")]
    [InlineData("1 / 0", "ZeroDivisionError")]
    [InlineData("throw :nobody", "UncaughtThrowError")]
    [InlineData("exit", "SystemExit")]
    [InlineData("def deep = deep\ndeep", "SystemStackError")]
    [InlineData("Proc.new { break }.call", "LocalJumpError")]
    [InlineData("Class.new(StandardError) { def message = raise('no') }.then { raise _1 }", null)]
    public void OnlyThrowsRubyException(string code, string name) =>
        Assert.Equal(name, Assert.Throws<RubyException>(() => Ruby.Eval(code)).ClassName);

    [Fact]
    public void PublicMethodsOnly()
    {
        var o = Ruby.Eval("Class.new { private def secret = 1 }.new");
        Assert.Equal("NoMethodError", Assert.Throws<RubyException>(() => o.Call("secret")).ClassName);
    }

    [Fact]
    public void StackOverflowIsCaughtOnAnyThread()
    {
        Ruby.Eval("def depth(n) = n == 0 ? 0 : 1 + depth(n - 1)\ndef forever(n) = forever(n + 1)");
        foreach (var size in new[] { 256 << 10, 1 << 20, 16 << 20 })
        {
            Exception error = null;
            var t = new Thread(
                () =>
                {
                    for (int i = 0; i < 3; i++)
                        error = Record.Exception(() => Ruby.Call("forever", 0));
                    Ruby.Call("depth", 100);
                },
                size
            );
            t.Start();
            t.Join();
            Assert.Equal("SystemStackError", Assert.IsType<RubyException>(error).ClassName);
        }
    }

    [Fact]
    public void RunsOnSeveralThreads()
    {
        Ruby.Eval("def work(n) = (1..n).map { |i| i.to_s }.join.size");
        var expected = Ruby.Call<int>("work", 2000);
        Parallel.For(0, 200, _ => Assert.Equal(expected, Ruby.Call<int>("work", 2000)));
    }

    [Fact]
    public void LoadsFiles()
    {
        var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rb");
        File.WriteAllText(file, "$loads = ($loads || 0) + 1");
        try
        {
            Ruby.Load(file);
            Ruby.Load(file);
            Assert.Equal(2, Ruby.Eval<int>("$loads"));
        }
        finally
        {
            File.Delete(file);
        }
        Assert.Equal("LoadError", Assert.Throws<RubyException>(() => Ruby.Load(file)).ClassName);
    }

    [Fact]
    public void ThreadsHaveTheirOwnError()
    {
        Ruby.Eval("def own_error(n)\n raise n.to_s\nrescue\n raise\nend");
        Parallel.For(
            0,
            8,
            t =>
            {
                for (int i = t; i < 20000; i += 8)
                    Assert.Equal(
                        i.ToString(),
                        Assert.Throws<RubyException>(() => Ruby.Call("own_error", i)).Message
                    );
            }
        );
        // a rescued error does not outlive the call from C#
        Ruby.Eval("begin; raise 'old'; rescue; end");
        Assert.True(Ruby.Eval("$!").IsNil);
        Assert.Equal("unhandled exception", Assert.Throws<RubyException>(() => Ruby.Eval("raise")).Message);
        Assert.Equal("a", Ruby.Eval<string>("begin; raise 'a'; rescue; $!.message; end"));
        Assert.Equal(
            "[\"a\", \"b\"]",
            Ruby.Eval(
                """
                begin
                  raise 'a'
                rescue
                  t = Thread.new { begin; raise 'b'; rescue; $!.message; end }.value
                  [$!.message, t]
                end
                """
            ).ToString()
        );
    }

    /// <summary>With two calls into Ruby on the stack, a break that has lost its target still comes out as a Ruby error.</summary>
    [Fact]
    public void LostBreaksAreRubyErrors()
    {
        Ruby.SetGlobal("$back", new Counter());
        Assert.Equal(
            "LocalJumpError",
            Assert
                .Throws<RubyException>(() =>
                    Ruby.Eval("$lost = proc { break 1 }; $back.back('$lost.call')")
                )
                .ClassName
        );
    }
}
