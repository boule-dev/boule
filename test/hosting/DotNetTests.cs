using Xunit;

namespace Boule.Tests;

/// <summary>Ruby calling .NET.</summary>
public class DotNetTests
{
    static readonly RubyEngine Ruby = RubyEngine.Shared;
    const string C = "DotNet::Boule::Tests::Counter";

    static void Check(string expected, string code) =>
        Assert.Equal(expected, Ruby.Eval(code).Inspect());

    static RubyException Fails(string code) =>
        Assert.Throws<RubyException>(() => Ruby.Eval(code));

    [Theory]
    [InlineData("3", $"{C}.new(3).Count")]
    [InlineData("3", $"{C}.new(3).count")]
    [InlineData("0", $"{C}.new.count")]
    [InlineData("8", $"c = {C}.new(3); c.count = 7; c.add.count")]
    [InlineData("5", $"{C}.new.add(2).Add(3).count")]
    [InlineData("\"x\"", $"c = {C}.new; c.label = 'x'; c.Label")]
    [InlineData("12", $"c = {C}.new(4); c[3]")]
    [InlineData("10", $"c = {C}.new; c[2] = 5; c.count")]
    [InlineData("9", $"{C}.created = 9; {C}.Created")]
    [InlineData("100", $"{C}::Limit")]
    [InlineData("\"nested\"", $"{C}::Part.new.kind")]
    [InlineData("\"Hash\"", $"{C}.new.name({{a: 1}})")]
    public void UsesMembers(string expected, string code) => Check(expected, code);

    [Theory]
    [InlineData("long", "1")]
    [InlineData("double", "1.5")]
    [InlineData("string", "'s'")]
    [InlineData("string", ":s")]
    [InlineData("object", "true")]
    [InlineData("object", "[1]")]
    public void ChoosesOverloads(string expected, string argument) =>
        Check($"\"{expected}\"", $"{C}.new.pick({argument})");

    [Fact]
    public void OverloadsIncludeInheritedOnes()
    {
        Check("\"bool\"", "DotNet::Boule::Tests::SpecialCounter.new.pick(true)");
        Check("\"long\"", "DotNet::Boule::Tests::SpecialCounter.new.pick(1)");
    }

    [Fact]
    public void ConvertsArguments()
    {
        Check("0", $"{C}.new.total");
        Check("6", $"{C}.new.total(1, 2, 3)");
        Check("6", $"{C}.new.total([1, 2, 3])");
        Check("6", $"{C}.new.sum([1, 2, 3])");
        Check("true", $"{C}.new.has({{a: 1}}, 'a')");
    }

    [Theory]
    [InlineData("ArgumentError", "no overload of Boule.Tests.Counter.Add accepts (String)", $"{C}.new.add('x')")]
    [InlineData("ArgumentError", "no overload of Boule.Tests.Counter.Small accepts (Integer)", $"{C}.new.small(300)")]
    [InlineData("ArgumentError", "ambiguous call", $"{C}.new.either(nil)")]
    [InlineData("ArgumentError", "it is generic", $"{C}.new.same(1)")]
    [InlineData("ArgumentError", "blocks cannot", $"{C}.new.add {{ }}")]
    [InlineData("NoMethodError", "undefined method 'nope'", $"{C}.new.nope")]
    [InlineData("NoMethodError", "undefined method 'new'", "DotNet::Boule::Tests::Shape.new")]
    [InlineData("NameError", "uninitialized constant DotNet::System::Nope", "DotNet::System::Nope")]
    [InlineData("NotImplementedError", "generic", "DotNet::System::Collections::Generic::List")]
    [InlineData("TypeError", "cannot inherit", $"class Sub < {C}; end")]
    [InlineData("TypeError", "allocator undefined", $"{C}.new.dup")]
    [InlineData("TypeError", "allocator undefined", $"{C}.allocate")]
    public void ExplainsWhatIsWrong(string error, string message, string code)
    {
        var e = Fails(code);
        Assert.Equal(error, e.ClassName);
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void FindsFrameworkTypes()
    {
        Check("\"a-b\"", "DotNet::System::Text::StringBuilder.new('a').append('-').append(:b).to_s");
        // names that Ruby has too
        Check("\"\"", "DotNet::System::String.Empty");
        Check("DotNet::System::Random", "DotNet::System::Random");
        // from an assembly nothing has loaded yet
        Check("\"/x\"", "DotNet::System::Net::Http::HttpRequestMessage.new(DotNet::System::Net::Http::HttpMethod.Get, '/x').request_uri.to_s");
        Check("true", "DotNet::System::DayOfWeek::Friday == DotNet::System::DateTime.new(2026, 12, 25).day_of_week");
        Check("nil", "defined?(DotNet::System::Nope)");
        Check("\"expression\"", "defined?(DotNet::System::Uri) && 'expression'");
    }

    [Fact]
    public void BehavesLikeARubyObject()
    {
        Check("true", $"{C}.new.is_a?({C})");
        Check("[true, false]", $"[{C}.new.respond_to?(:add), {C}.new.respond_to?(:nope)]");
        Check("1", "v = DotNet::System::Version; {v.new('1.2') => 1}[v.new('1.2')]");
        Check("#<DotNet::System::Version: 1.2>", "DotNet::System::Version.new('1.2')");
        // send stays Ruby's own; the .NET name reaches the member
        Check("[3, \"sent\"]", $"c = {C}.new(3); [c.send(:count), c.Send]");
        Ruby.Eval($"class {C}; def twice = count * 2; def name_of_string = String.name; end");
        Check("[6, \"String\"]", $"c = {C}.new(3); [c.twice, c.name_of_string]");
    }

    [Fact]
    public void ObjectsKeepTheirIdentity()
    {
        var c = new Counter();
        Ruby.SetGlobal("$same", c);
        Ruby.Eval("$same.instance_variable_set(:@note, 'mine')");
        Check("[true, \"mine\"]", "[$same.add.equal?($same), $same.add.instance_variable_get(:@note)]");
    }

    [Fact]
    public void ObjectsOfInternalTypesWorkWhenPassed()
    {
        Ruby.SetGlobal("$hidden", new Hidden());
        Check("42", "$hidden.answer");
        Assert.Equal("NameError", Fails("DotNet::Boule::Tests::Hidden").ClassName);
    }

    [Fact]
    public void CollectionsAreEnumerable()
    {
        Ruby.SetGlobal("$list", new List<int> { 3, 1, 2 });
        Check("[1, 2, 3]", "$list.sort_by { |x| x }");
        Check("[6, 3, 1]", "[$list.sum, $list.max, $list[1]]");
        Check("[1, 2]", "a, *b = *$list; b");
        Ruby.SetGlobal("$list", new[] { "a", "b" });
        Check("[\"b\", 2]", "[$list[1], $list.length]");
        // compiled from prelude.rb, so a Fiber can yield from inside
        Check("[\"a\", \"b\"]", "f = Fiber.new { $list.each { |x| Fiber.yield x } }; [f.resume, f.resume]");
    }

    [Fact]
    public void RubyRescuesDotNetExceptions()
    {
        var x = "DotNet::System::InvalidOperationException";
        Check("[\"broken\", true]", $"begin; {C}.new.fail; rescue {x} => e; [e.message, e.is_a?(StandardError)]; end");
        Check(":base", $"begin; {C}.new.fail; rescue DotNet::System::SystemException; :base; end");
        Check("\"hi\"", $"begin; raise {x}.new('hi'); rescue => e; e.message; end");
        Check(":ran", $"r = nil; begin; begin; {C}.new.fail; ensure; r = :ran; end; rescue; r; end");
    }

    [Theory]
    [InlineData("def go(c) = c.fail", "1")]
    [InlineData("def go(c)\n c.fail\nensure\n $x = 1\nend", "2")]
    [InlineData("def go(c)\n c.fail\nrescue => e\n raise\nend", "2")]
    [InlineData("def go(c)\n c.fail\nrescue => e\n raise e\nend", "2")]
    [InlineData("def go(c)\n c.fail\nrescue IOError\n 1\nend", "2")]
    [InlineData("def go(c)\n [1].each { c.fail }\nend", "2")]
    [InlineData("def go(c)\n Fiber.new { c.fail }.resume\nend", "2")]
    public void DotNetExceptionsReachTheHostUnwrapped(string code, string line)
    {
        Ruby.Eval(code, "go.rb");
        var c = new Counter();
        var e = Assert.Throws<InvalidOperationException>(() => Ruby.Call("go", c));
        Assert.Same(c.Thrown, e);
        // C# to Ruby to C#, in the exception's own trace
        var trace = e.StackTrace;
        int cs = trace.IndexOf("Counter.Fail"),
            ruby = trace.IndexOf("#go("),
            host = trace.IndexOf("RubyEngine.Call");
        Assert.True(cs >= 0 && ruby > cs && host > ruby, trace);
        Assert.DoesNotContain("HostCall", trace);
        Assert.DoesNotContain("NetMethod", trace);
        var lines = RubyException.BacktraceOf(e);
        Assert.StartsWith($"go.rb:{line}:in ", lines[0]);
        if (!code.Contains("Fiber"))
            Assert.Equal($"go.rb:{line}:in 'Object#go'", lines[^1]);
    }

    [Fact]
    public void DotNetExceptionsRaisedInRubyReachTheHostToo()
    {
        var e = Assert.Throws<TimeoutException>(() =>
            Ruby.Eval("raise DotNet::System::TimeoutException.new('late')", "late.rb")
        );
        Assert.Equal("late", e.Message);
        Assert.StartsWith("late.rb:1:in", RubyException.BacktraceOf(e)[0]);
        Assert.Empty(RubyException.BacktraceOf(new Exception()));
        Assert.StartsWith("(eval):1", RubyException.BacktraceOf(Fails("raise 'x'"))[0]);
    }

    [Fact]
    public void RescuedDotNetExceptionsHaveARubyBacktrace() =>
        Check(
            "[\"(eval):2:in 'Object#inner'\", \"(eval):5:in 'Object#outer'\"]",
            $"""
            def inner
              {C}.new.fail
            end
            def outer
              inner
            rescue => e
              e.backtrace.first(2)
            end
            outer
            """
        );

    [Fact]
    public void RubyErrorsPassThroughDotNetFrames()
    {
        Ruby.SetGlobal("$c", new Counter());
        Check("\"inner\"", "begin; $c.back(%q(raise KeyError, 'inner')); rescue KeyError => e; e.message; end");
        Check("7", "catch(:done) { $c.back('throw :done, 7') }");
        Check("3", "$c.back('1 + 2')");
    }

    [Fact]
    public void LoadsAssemblies()
    {
        Check("true", "DotNet.load_assembly('System.Xml.Linq')");
        Check("\"<a />\"", "DotNet::System::Xml::Linq::XElement.parse('<a/>').to_s");
        Assert.Throws<FileNotFoundException>(() => Ruby.Eval("DotNet.load_assembly('No.Such')"));
    }

    class Outer<T>
    {
        public class Inner<U>;

        public class Plain;
    }

    [Fact]
    public void GenericClassesShowTheirArguments()
    {
        void Named(string name, object x)
        {
            Ruby.SetGlobal("$x", x);
            Assert.Equal(name, Ruby.Eval<string>("$x.class.name"));
        }
        const string generic = "DotNet::System::Collections::Generic::";
        Named(generic + "List[Int32]", new List<int>());
        Named(generic + "Dictionary[String, List[Int32[]]]", new Dictionary<string, List<int[]>>());
        Named(generic + "List[Nullable[Int32]]", new List<int?>());
        Named(generic + "List[Int32][]", new List<int>[1]);
        Named("DotNet::System::Int32[]", new int[1]);
        Named("DotNet::System::Int32[,]", new int[1, 1]);
        Named("DotNet::System::Int32[,][]", new int[1][,]);
        Named("DotNet::Boule::Tests::DotNetTests::Outer::Inner[Int32, String]", new Outer<int>.Inner<string>());
        Named("DotNet::Boule::Tests::DotNetTests::Outer::Plain[Int32]", new Outer<int>.Plain());
        Named("DotNet::Boule::Tests::DotNetTests::Outer::Plain[DotNetTests::Outer::Plain[Int32]]", new Outer<Outer<int>.Plain>.Plain());
    }

    [Fact]
    public void CollectionsShowWhereTheirMethodsComeFrom()
    {
        Ruby.SetGlobal("$l", new List<int>());
        Check(
            "[Boule::Interop::ArrayLike, Array, Boule::Interop::EnumerableLike, Enumerable, DotNet::System::Object]",
            "$l.class.ancestors.drop_while { |c| c != Boule::Interop::ArrayLike }.first(5)"
        );
        Ruby.SetGlobal("$d", new Dictionary<int, int>());
        Check("[Boule::Interop::HashLike, Hash]", "$d.class.ancestors & [Boule::Interop::HashLike, Hash]");
        Check("[]", "[DotNet, DotNet::Boule].flat_map { |m| m.constants.grep(/Like|Methods/) }");
    }

    public interface IBase
    {
        static int One => 1;
    }

    public interface IDerived : IBase;

    interface IHidden : IBase;

    public class Implements : IDerived, IHidden;

    public class AlsoComparable : Implements, IBase, IComparable
    {
        public int CompareTo(object o) => 0;
    }

    [Fact]
    public void InterfacesAreModules()
    {
        Ruby.SetGlobal("$x", new AlsoComparable());
        const string tests = "DotNet::Boule::Tests::DotNetTests::";
        Check(
            $"[{tests}AlsoComparable, DotNet::System::IComparable, {tests}Implements, {tests}IDerived, {tests}IBase, DotNet::System::Object]",
            "$x.class.ancestors.first(6)"
        );
        Check("[Module, Module, 1, []]", $"[{tests}IBase.class, {tests}IDerived.class, {tests}IBase.one, {tests}IDerived.instance_methods]");
        Check("[true, true, false]", $"[$x.is_a?({tests}IBase), {tests}IDerived === $x, $x.is_a?(DotNet::System::IDisposable)]");
        Check(":yes", "case DotNet::System::IO::MemoryStream.new when DotNet::System::IDisposable then :yes end");
        Assert.Equal("NoMethodError", Fails($"{tests}IBase.new").ClassName);
        // methods added to one reach all that implement it, the most derived first
        Ruby.Eval($"module {tests}IBase; def level; [:base]; end; end");
        Check("[:base]", "$x.level");
        Ruby.Eval($"module {tests}IDerived; def level; [:derived] + super; end; end");
        Check("[:derived, :base]", "$x.level");
    }

    [Fact]
    public void ListsAndNumbersHaveTheirInterfaces()
    {
        Ruby.SetGlobal("$l", new List<int> { 1 });
        const string c = "DotNet::System::Collections::";
        Check(
            $"[{c}Generic::List[Int32], {c}Generic::IList[Int32], {c}Generic::ICollection[Int32], {c}IList, {c}ICollection]",
            "$l.class.ancestors.first(5)"
        );
        Check("[true, true]", $"[$l.is_a?({c}IList), $l.is_a?({c}IEnumerable)]");
        // Ruby's method, not IList.Insert or ICollection.Clear
        Check("[[1, 2], 1, []]", "[$l.insert(1, 2).to_a, $l.index(2), $l.clear.to_a]");
        // not INumber and the like, which are about types
        foreach (var n in new object[] { 1m, (UInt128)1, (Half)1, default(System.Numerics.Complex), Guid.Empty })
        {
            Ruby.SetGlobal("$n", n);
            Check("[]", "$n.class.ancestors.map(&:name).grep(/Numerics::I|Parsable/)");
            Check("true", "$n.is_a?(DotNet::System::IFormattable)");
        }
    }

    public interface IEntity
    {
        int Id { get; }
        static abstract string Table { get; }
    }

    public interface IShape : IParsable<Entity>;

    public class Entity : IEntity, IShape
    {
        public int Id => 7;
        public static string Table => "entities";

        public static Entity Parse(string s, IFormatProvider p) => new();

        public static bool TryParse(string s, IFormatProvider p, out Entity e) => (e = new()) != null;
    }

    [Fact]
    public void OwnInterfacesWithStaticMembersAreAncestorsToo()
    {
        Ruby.SetGlobal("$x", new Entity());
        const string tests = "DotNet::Boule::Tests::DotNetTests::";
        Check("[true, true, 7]", $"[$x.is_a?({tests}IEntity), $x.is_a?({tests}IShape), $x.id]");
    }

    [Fact]
    public void ListsHaveArrayMethods()
    {
        var list = new List<int> { 3, 1, 2 };
        Ruby.SetGlobal("$l", list);
        Check("[2, 3, nil, nil]", "[$l[-1], $l[0], $l[3], $l[-4]]");
        Check("[[1, 2], [3, 1], 2, [1, 2]]", "[$l[1..], $l[0, 2], $l.last, $l.last(2)]");
        Check("[3, 3, 3, false]", "[$l.size, $l.length, $l.count, $l.empty?]");
        Check("[\"3-1-2\", [2, 1, 3], 1]", "[$l.join('-'), $l.reverse, $l.index(1)]");
        Check("[3, [1, 2]]", "a, *b = $l; [a, b]");
        Check("[0, 3, 1, 2]", "[0] + $l");
        Check("#<DotNet::System::Collections::Generic::List[Int32] [3, 1, 2]>", "$l");
        // Ruby's sort returns an Array, .NET's works in place
        Check("[1, 2, 3]", "$l.sort");
        Assert.Equal([3, 1, 2], list);
        Ruby.Eval("$l << 4 << 5; $l.push(6, 7); $l[0] = 9; $l[-1] = 8; $l[$l.size] = 0; $l.Sort");
        Assert.Equal([0, 1, 2, 4, 5, 6, 8, 9], list);
        Check("9", "$l.pop");
        Assert.Equal(7, list.Count);
        Assert.Contains("into System.Int32", Fails("$l << 'x'").Message);
        Assert.Equal("IndexError", Fails("$l[99] = 1").ClassName);
        Check("[0, 2]", "f = Fiber.new { $l.each { |x| Fiber.yield x if x.even? } }; [f.resume, f.resume]");
    }

    [Fact]
    public void OtherCollections()
    {
        Ruby.SetGlobal("$c", new int[] { 1, 2 });
        Check("[2, 2, 9]", "[$c[-1], $c.size, ($c[1] = 9; $c[1])]");
        Assert.Throws<NotSupportedException>(() => Ruby.Eval("$c << 1"));
        Ruby.SetGlobal("$c", new[,] { { 1, 2 }, { 3, 4 } });
        Check("[3, 4, [1, 2, 3, 4]]", "[$c[1, 0], $c.size, $c.map { |x| x }]");
        Ruby.SetGlobal("$c", new HashSet<string> { "a" });
        Check("[1, false, true]", "[$c.size, $c.empty?, $c.contains('a')]");
        Ruby.SetGlobal("$c", new Dictionary<string, int> { ["a"] = 1 });
        Check("[1, 2]", "[$c['a'], ($c['b'] = 2; $c['b'])]");
        Ruby.SetGlobal("$c", new Keyed { "one", "three" });
        Check("[\"one\", \"three\"]", "[$c[0], $c[:t]]");
    }

    class Keyed : System.Collections.ObjectModel.KeyedCollection<string, string>
    {
        protected override string GetKeyForItem(string item) => item[..1];
    }

    const string T = "DotNet::Boule::Tests";

    [Fact]
    public void PrefersCloserParameterTypes()
    {
        Check("[\"array\", \"list\"]", $"[{T}::Lists.kind(['a']), {T}::Lists.loose(['a'])]");
        Check("[\"a,b\", \"1,2\"]", "[DotNet::System::String.Join(',', ['a', 'b']), DotNet::System::String.Join(',', [1, 2])]");
        var path = Path.GetTempFileName();
        Ruby.SetGlobal("$path", path);
        Ruby.Eval("DotNet::System::IO::File.write_all_lines($path, ['a', 'b'])");
        Assert.Equal(["a", "b"], File.ReadAllLines(path));
        File.Delete(path);
        Assert.Contains("ambiguous", Fails($"{T}::Counter.new.either(nil)").Message);
    }

    [Fact]
    public void HiddenMembersDoNotCount()
    {
        Check(
            "[true, \"child\", \"parent 1\", \"parent\"]",
            $"c = {T}::Child.new; [c.Who.equal?(c), c.hidden, c.hidden(1), {T}::Parent.new.hidden]"
        );
    }

    [Fact]
    public void EndlessCollectionsCanBeLeft()
    {
        var e = new Endless();
        Ruby.SetGlobal("$e", e);
        Check("[[0, 1], 0, false, true]", "[$e.first(2), $e.first, $e.empty?, $e.include?(5)]");
        Assert.Equal(4, e.Disposed);
        Check("3", "$e.each { |x| break x if x == 3 }");
        Check("7", "def leave = $e.each { |x| return x if x == 7 }; leave");
        Check("\"x\"", "begin; $e.each { raise 'x' }; rescue => e; e.message; end");
        Assert.Equal(7, e.Disposed);
        Check("[0, 1, 2]", "f = Fiber.new { $e.each { |x| Fiber.yield x } }; [f.resume, f.resume, f.resume]");
        Check("[0, 1]", "n = $e.each; [n.next, n.next]");
        Check("[0, 2, 4]", "$e.lazy.select(&:even?).first(3)");
    }

    [Fact]
    public void DictionariesGivePairs()
    {
        Ruby.SetGlobal("$d", new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 });
        Check("[[\"a\", 1], [\"b\", 2]]", "r = []; $d.each { |k, v| r << [k, v] }; r");
        Check("[{\"a\" => 1, \"b\" => 2}, [[\"a\", 1], [\"b\", 2]]]", "[$d.to_h, $d.to_a]");
        Check("[\"a1\", \"b2\"]", "$d.map { |k, v| \"#{k}#{v}\" }");
        Ruby.SetGlobal("$d", new System.Collections.Hashtable { [1] = "x" });
        Check("{1 => \"x\"}", "$d.to_h");
    }

    [Fact]
    public void ThrownObjectsMayBeUsedAgain()
    {
        const string code = "def reuse_a(r)\n r.fail\nend\ndef reuse_b(r)\n r.fail\nend";
        Ruby.Eval(code, "reuse.rb");
        var r = new Reuser();
        string First(string method) =>
            RubyException.BacktraceOf(Assert.Throws<InvalidOperationException>(() => Ruby.Call(method, r)))[0];
        Assert.Equal("reuse.rb:2:in 'Object#reuse_a'", First("reuse_a"));
        Assert.Equal("reuse.rb:5:in 'Object#reuse_b'", First("reuse_b"));
        Ruby.SetGlobal("$r", r);
        Check(
            "[\"reuse.rb:2:in 'Object#reuse_a'\", \"reuse.rb:5:in 'Object#reuse_b'\"]",
            "%i[reuse_a reuse_b].map { |m| begin; send(m, $r); rescue => e; e.backtrace[0]; end }"
        );
        // passing an unmatched rescue and an ensure is still the same throw
        Ruby.Eval("def reuse_c(r)\n reuse_a(r)\nrescue IOError\nensure\n 1\nend", "reuse2.rb");
        Assert.Equal("reuse.rb:2:in 'Object#reuse_a'", First("reuse_c"));
    }

    [Fact]
    public void StructConstructorsThrowTheirOwnException() =>
        Assert.Equal("picky", Assert.Throws<InvalidOperationException>(() => Ruby.Eval($"{T}::Picky.new")).Message);

    [Fact]
    public void NamespacesCanBeIncluded()
    {
        Check(
            "[\"a\", String, DotNet::System::Uri]",
            """
            module IncludesInside
              include DotNet::System::Text
              A = StringBuilder.new("a").to_s
              S = String
            end
            module IncludesSystem
              include DotNet::System
              U = Uri
            end
            [IncludesInside::A, IncludesInside::S, IncludesSystem::U]
            """
        );
        Check("DotNet::System::String", "class IncludesSystemToo; include DotNet::System; S = String; end; IncludesSystemToo::S");
        Check("[String, DotNet::System::Text::Rune]", "include DotNet::System::Text; [String, Rune]");
        Check("[\"expression\", nil]", "[defined?(Rune) && 'expression', defined?(NoSuchRune)]");
        Assert.Contains("uninitialized constant NoSuchRune", Fails("NoSuchRune").Message);
    }

    [Fact]
    public void RedefiningOneNameChangesBoth()
    {
        const string T = "DotNet::Boule::Tests::Renamed";
        Check(
            "[\"ruby\", \"ruby\"]",
            $"class {T}; def say_hello = 'ruby'; end; o = {T}.new; [o.say_hello, o.SayHello]"
        );
        Check("[\"two\", \"two\"]", $"class {T}; def say_hello = 'two'; end; o = {T}.new; [o.say_hello, o.SayHello]");
        Check("[\"two\", \"net\"]", $"class {T}; def SayHello = 'net'; end; o = {T}.new; [o.say_hello, o.SayHello]");
        Check("[\"s\", \"s\"]", $"def ({T}).make_one = 's'; [{T}.make_one, {T}.MakeOne]");
        // the usual way to wrap a method
        Check(
            "\"<bye>\"",
            $"class {T}; alias old_bye say_bye; def say_bye = \"<#{{old_bye}}>\"; end; {T}.new.SayBye"
        );
    }

    /// <summary>Waiting for a Task from a Fiber comes later. It needs calls to return the Task without blocking.</summary>
    [Fact]
    public void TasksAreReturnedNotAwaited()
    {
        Check("false", $"{C}.new.later.is_completed");
        Check("false", $"Fiber.new {{ {C}.new.later.is_completed }}.resume");
    }
}
