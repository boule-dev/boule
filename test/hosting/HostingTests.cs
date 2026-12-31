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

    const string Failing = """
        def lines_inner(x, z = 1) # so that it stays a method of its own
          y = x + z
          DotNet::System::Int32.parse("no") if y > 0
        end

        def lines_outer
          [1].each do |x|
            lines_inner(x)
          end
        end
        """;

    static string TraceOf(Action body)
    {
        Ruby.LineNumbersInStackTraces = true;
        try
        {
            return Assert.Throws<FormatException>(body).StackTrace;
        }
        finally
        {
            Ruby.LineNumbersInStackTraces = false;
        }
    }

    static void HasLines(string trace, params string[] expected)
    {
        int at = 0;
        foreach (var e in expected)
        {
            int next = trace.IndexOf(e + Environment.NewLine, at);
            Assert.True(next >= 0, $"{e} is missing in\n{trace}");
            at = next;
        }
    }

    [Fact]
    public void StackTracesCanHaveRubyLines()
    {
        var trace = TraceOf(() =>
        {
            Ruby.Eval(Failing, "rules.rb", 10);
            Ruby.Call("lines_outer");
        });
        HasLines(trace, "in rules.rb:line 12", "in rules.rb:line 17"); // the block is part of lines_outer
        HasLines(
            TraceOf(() =>
            {
                Ruby.Eval(Failing, "rules.rb", 10);
                Ruby.Eval("Fiber.new {\n lines_outer }.resume", "fiber.rb");
            }),
            "in rules.rb:line 12",
            "in rules.rb:line 17",
            "in fiber.rb:line 2",
            "in fiber.rb:line 2"
        );
        var plain = Assert.Throws<FormatException>(() =>
        {
            Ruby.Eval(Failing, "rules.rb", 10);
            Ruby.Call("lines_outer");
        });
        Assert.DoesNotContain("rules.rb", plain.StackTrace);
        Assert.Equal("rules.rb:12:in 'Object#lines_inner'", RubyException.BacktraceOf(plain)[0]);
    }

    [Fact]
    public void ASmallMethodIsInTheTraceOfItsCaller()
    {
        FormatException thrown = null;
        var trace = TraceOf(() =>
        {
            Ruby.Eval("def lines_small = DotNet::System::Int32.parse('no')\ndef lines_large\n  lines_small\nend", "small.rb");
            try
            {
                Ruby.Call("lines_large");
            }
            catch (FormatException e)
            {
                thrown = e;
                throw;
            }
        });
        HasLines(trace, "in small.rb:line 1");
        Assert.DoesNotContain("in small.rb:line 3", trace);
        Assert.Equal(["small.rb:1:in 'Object#lines_small'", "small.rb:3:in 'Object#lines_large'"], RubyException.BacktraceOf(thrown).Take(2));
    }

    [Fact]
    public void AMethodWithAYieldStillChecksItsTypes()
    {
        Ruby.Eval("#: (Integer) { (untyped) -> untyped } -> String\ndef typed_yield(x) = yield(x)", "typed_yield.rb");
        Ruby.Eval("def typed_caller(x) = typed_yield(x) { |y| y == 1 ? 'one' : y }", "typed_caller.rb");
        Assert.Equal("one", Ruby.Call("typed_caller", 1).ToString());
        Assert.Contains("String, not Integer", Assert.Throws<RubyException>(() => Ruby.Call("typed_caller", 2)).Message);
        Assert.Contains("Integer, not Float", Assert.Throws<RubyException>(() => Ruby.Call("typed_caller", 1.5)).Message);
    }

    [Fact]
    public void AMethodOfAnotherFileKeepsItsFileInTracesWhenItBecomesPartOfItsCaller()
    {
        FormatException Error(int argument, params string[] lines)
        {
            FormatException thrown = null;
            var trace = TraceOf(() =>
            {
                Ruby.Eval("def lines_yielding(x)\n DotNet::System::Int32.parse('no') if x == 1\n yield x\nend", "yielding.rb");
                Ruby.Eval("def lines_calling(x)\n lines_yielding(x) do |y|\n  DotNet::System::Int32.parse('no')\n end\nend", "calling.rb");
                try
                {
                    Ruby.Call("lines_calling", argument);
                }
                catch (FormatException e)
                {
                    thrown = e;
                    throw;
                }
            });
            HasLines(trace, lines);
            return thrown;
        }
        Assert.Equal(
            ["yielding.rb:2:in 'Object#lines_yielding'", "calling.rb:2:in 'Object#lines_calling'"],
            RubyException.BacktraceOf(Error(1, "in yielding.rb:line 2")).Take(2)
        );
        Assert.Equal(
            [
                "calling.rb:3:in 'block in Object#lines_calling'",
                "yielding.rb:3:in 'Object#lines_yielding'",
                "calling.rb:2:in 'Object#lines_calling'",
            ],
            RubyException.BacktraceOf(Error(2, "in calling.rb:line 3")).Take(3)
        );
    }

    [Theory]
    [InlineData("def self.ml_two(a, b, *) = DotNet::System::Int32.parse('no')\nml_two(\n 1,\n 2\n)", 2)]
    [InlineData("def self.ml_boom(*) = DotNet::System::Int32.parse('no')\nself\n .itself\n .ml_boom\n .itself", 4)]
    [InlineData("def self.ml_kw(a:, b:) = DotNet::System::Int32.parse('no')\n1\nml_kw(\n a: 1,\n b: 2)", 3)]
    [InlineData("def self.ml_blk(&b) = b.call\nx = 1\nml_blk do\n x\n DotNet::System::Int32.parse(\n 'no')\nend", 3)]
    [InlineData("class Plus\n def +(*) = DotNet::System::Int32.parse('no')\nend\nx = Plus.new +\n 1 +\n 2", 4)]
    public void CallsOverSeveralLinesHaveTheLineRubyGives(string code, int line)
    {
        FormatException thrown = null;
        var trace = TraceOf(() =>
        {
            try
            {
                Ruby.Eval(code, "multi.rb");
            }
            catch (FormatException e)
            {
                thrown = e;
                throw;
            }
        });
        var last = trace.Split(Environment.NewLine).Last(l => l.Contains("multi.rb"));
        Assert.EndsWith($"in multi.rb:line {line}", last);
        Assert.StartsWith($"multi.rb:{line}:", RubyException.BacktraceOf(thrown)[^1]);
    }

    [Fact]
    public void CodeWithTooManyStringsRunsWithoutLines()
    {
        var code = string.Concat(
            Enumerable.Range(0, 1200).Select(i => $"def big{i} = '{i}{new string('x', 8000)}'\n")
        );
        Ruby.LineNumbersInStackTraces = true;
        try
        {
            Assert.Equal(8002, Ruby.Eval<int>(code + "big42.size"));
        }
        finally
        {
            Ruby.LineNumbersInStackTraces = false;
        }
    }

    [Fact]
    public void StackTracesOfFilesHaveRubyLines()
    {
        var path = Path.Combine(Path.GetTempPath(), $"boule-{Guid.NewGuid():N}.rb");
        File.WriteAllText(path, Failing + "\nlines_outer\n");
        try
        {
            HasLines(
                TraceOf(() => Ruby.Load(path)),
                $"in {path}:line 3",
                $"in {path}:line 8",
                $"in {path}:line 11"
            );
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LineNumbersDoNotChangeWhatRuns()
    {
        Ruby.LineNumbersInStackTraces = true;
        try
        {
            Assert.Equal(3, Ruby.Eval<int>("eval('1 + 2')"));
            Assert.Equal(3, Ruby.Eval<int>("x = 1; binding.local_variable_get(:x) + 2"));
            Assert.Equal("SyntaxError", Assert.Throws<RubyException>(() => Ruby.Eval("def")).ClassName);
            foreach (int line in new[] { -5, 0, 1, 0xfeefee, int.MaxValue - 5 })
                Assert.Equal(3, Ruby.Eval<int>("1 +\n2", "", line));
            Assert.Equal(3, Ruby.Eval<int>(new string(' ', 70000) + "1 + 2"));
            Assert.Equal(
                "[1, 2, 5]",
                Ruby.Eval(
                    """
                    class LinesEval; X = 5; def initialize = @a = 1; end
                    LinesEval.class_eval("def b = X")
                    o = LinesEval.new
                    [o.instance_eval("@a"), o.instance_eval("def z = 2; z"), o.b]
                    """
                ).ToString()
            );
            Assert.Equal(6, Ruby.Eval<int>("def lines_sum(all, s = 0) = (all.each { |x| s += x }; s)\nlines_sum(Set[1, 2, 3])"));
            var e = Assert.Throws<RubyException>(() => Ruby.Eval("\nraise 'x'", "own.rb", 3));
            Assert.Equal("own.rb:4:in '<top (required)>'", e.RubyBacktrace[0]);
        }
        finally
        {
            Ruby.LineNumbersInStackTraces = false;
        }
    }

    [Fact]
    public void DefinitionsFromSeveralThreadsAreNotLost() =>
        Assert.Equal(
            "[]",
            RubyEngine
                .Shared.Eval(
                    """
                    class Shared; end
                    lost = []
                    10.times do |r|
                      go = false
                      threads = 4.times.map do |t|
                        Thread.new do
                          sleep 0 until go
                          100.times do |i|
                            Object.const_set("Def#{r}_#{t}_#{i}", m = Module.new)
                            Shared.define_method("m#{r}_#{t}_#{i}") { i }
                            m.define_singleton_method(:v) { i }
                            Shared.include(m) if i == 0
                          end
                        end
                      end
                      go = true
                      threads.each(&:join)
                      4.times do |t|
                        lost << [r, t] unless Shared.include?(Object.const_get("Def#{r}_#{t}_0"))
                        100.times do |i|
                          id = "#{r}_#{t}_#{i}"
                          lost << id unless Object.const_get("Def#{id}").v == i && Shared.new.send("m#{id}") == i
                        end
                      end
                    end
                    lost
                    """
                )
                .Inspect()
        );

    /// <summary>Not a differential test, because CRuby itself crashes at unlock and close, and calls no more than the first unblock.</summary>
    [Fact]
    public void FibersOfAThreadThatHasEndedAreInNobodysWay() =>
        Assert.Equal(
            "[1, 2, true, nil, [\"no\", 2]]",
            Ruby.Eval(
                    """
                    scheduler = Class.new do
                      attr_reader :told
                      def initialize = @told = Queue.new
                      def block(*) = Fiber.yield
                      def unblock(_, fiber) = (@told << fiber; raise "no")
                      def kernel_sleep(*) = Fiber.yield
                      def io_wait(*) = Fiber.yield
                      def fiber_interrupt(*) = raise("late")
                      def fiber(&) = Fiber.new(blocking: false, &).tap(&:resume)
                    end
                    ended = lambda do |&body|
                      Thread.new do
                        Fiber.set_scheduler(scheduler.new)
                        3.times { Fiber.schedule(&body) }
                      end.join
                    end
                    mutex = Mutex.new
                    ended.() { mutex.synchronize { sleep } }
                    queue = Queue.new
                    ended.() { queue.pop }
                    queue << 2
                    r, w = IO.pipe
                    ended.() { w.write("a" * 300_000) }
                    reader = Thread.new { r.read }
                    w.write "b"
                    closes = w.close

                    # all are told, though the first one fails
                    waits = Queue.new
                    ready = Queue.new
                    other = Thread.new do
                      Fiber.set_scheduler(own = scheduler.new)
                      2.times { Fiber.schedule { waits.pop } }
                      ready << own
                      sleep
                    end
                    own = ready.pop
                    error = begin
                      waits.close
                    rescue RuntimeError => e
                      e.message
                    end
                    other.kill
                    [mutex.synchronize { 1 }, queue.pop, reader.value.end_with?("b"), closes, [error, own.told.size]]
                    """
                )
                .Inspect()
        );

    /// <summary>Not a differential test, because CRuby wakes nobody else then.</summary>
    [Fact]
    public void AnErrorInAThreadThatAQueueWakesLetsTheNextOneGoOn() =>
        Assert.Equal(
            "[0, 0]",
            Ruby.Eval(
                    """
                    often = lambda do |queue, wait, wake, ready|
                      random = Random.new(5)
                      5000.times.count do
                        q = queue.call
                        got = Queue.new
                        threads = 3.times.map do
                          Thread.new do
                            wait.call(q)
                            got << 1
                          rescue RuntimeError
                          end
                        end
                        Thread.pass until q.num_waiting == 3
                        rounds = random.rand(400)
                        other = Thread.new { i = 0; i += 1 while i < rounds; threads[0].raise "x" }
                        wake.call(q)
                        other.join
                        threads[0].join
                        lost = !got.pop(timeout: 0.2) && ready.call(q)
                        threads.each(&:kill)
                        lost
                      end
                    end
                    [
                      often.call(-> { Queue.new }, -> q { q.pop }, -> q { q << 1 }, -> q { !q.empty? }),
                      often.call(-> { SizedQueue.new(1) << 0 }, -> q { q << 1 }, -> q { q.pop }, -> q { q.empty? }),
                    ]
                    """
                )
                .Inspect()
        );

    [Fact]
    public void VisibilityChangesBeforeAWrongNameStay() =>
        Assert.Equal(
            "[NameError, NoMethodError]",
            Ruby.Eval(
                    """
                    class HalfPrivate; def self.a = 1; end
                    HalfPrivate.a
                    [-> { HalfPrivate.private_class_method(:a, :missing) }, -> { HalfPrivate.a }].map do |f|
                      f.call
                    rescue NameError => e
                      e.class
                    end
                    """
                )
                .Inspect()
        );

    [Fact]
    public void PrintsToATextWriter()
    {
        var before = Ruby.Eval("$stdout");
        var writer = new StringWriter();
        Ruby.SetGlobal("$stdout", writer);
        try
        {
            Ruby.Eval("puts 'a {0}', [1, nil]; print 'b', 2; p :c; printf(\"%03d\\n\", 7); puts");
        }
        finally
        {
            Ruby.SetGlobal("$stdout", before);
        }
        Assert.Equal("a {0}\n1\n\nb2:c\n007\n\n", writer.ToString());
    }
}
