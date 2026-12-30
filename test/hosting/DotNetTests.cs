using System.Collections;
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

    [Fact]
    public void RecursionWithoutEndThroughNet() => // it used to end the process
        Check(
            "[SystemStackError, true, 5]",
            """
            regex = DotNet::System::Text::RegularExpressions::Regex
            deepest = ensured = 0
            again = ->(n) { deepest = n; begin; regex.replace("a", "a") { again.(n + 1) }; ensure; ensured += 1; end }
            error = Thread.new { begin; again.(0); rescue SystemStackError => e; e.class; end }.value
            [error, deepest > 500 && ensured >= deepest, regex.replace("a", "a") { "5" }.to_i]
            """
        );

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
    [InlineData("ArgumentError", "cannot be inferred", "DotNet::System::Array.empty")]
    [InlineData("ArgumentError", "does not take a block", $"{C}.new.add {{ }}")]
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
    public void ExtensionMethodsAreMethodsOfTheObjects()
    {
        const string tests = "DotNet::Boule::Tests::",
            used = $"using {tests}Extensions; ";
        Ruby.SetGlobal("$l", new List<int> { 1, 2 });
        Ruby.SetGlobal("$a", new[] { 3, 4 });
        Ruby.SetGlobal("$c", new Counter(3));
        Check("[2, 2, 4]", used + "[$l.second, $l.Second, $a.second]");
        // Ruby's insert and first, but the .NET name is free
        Check("[1, \"first\", [9, 1, 2]]", used + "[$l.first, $l.First, $l.dup.insert(0, 9)]");
        // overloads, optional and params arguments
        Check("[\"1,2\", \"1-2\", \"3-4!\"]", used + "[$l.joined, $l.joined('-'), $a.joined('-', '!')]");
        Check("[\"Counter 3\", 3]", used + "[$c.describe, $c.count]");
        // the more specific one goes first
        Check("[\"Counter\", \"object\"]", used + "[$c.kind, DotNet::System::Version.new(1, 2).kind]");
        Assert.Equal("ArgumentError", Fails(used + "$l.second(1)").ClassName);
        Assert.Throws<InvalidOperationException>(() => Ruby.Eval(used + "$l.fail_here"));
        // methods of several classes are overloads
        Check("[2, 30]", used + $"using {tests}MoreExtensions; [$l.second, $l.second(15)]");
        Check("[2, 30]", $"using {tests}MoreExtensions; {used} [$l.second, $l.second(15)]");
        Check("[[2], 2, 2, true]", used + "[[$l].map(&:second), $l.send(:second), $l.then { |x| x.second }, using(DotNet::Boule::Tests::Extensions) == self]");
        // only in this code, and only after the using
        Assert.Equal("NoMethodError", Fails("$l.second").ClassName);
        Assert.Equal("NoMethodError", Fails($"def ext_early = $l.second; {used} ext_early").ClassName);
        Check("[:none, 2]", $"$l2 = -> {{ $l.second rescue :none }}; r = $l2.call; module ExtScope; {used} X = $l.second; end; [r, ExtScope::X]");
        foreach (var none in new[] { $"{tests}Counter", $"{tests}UselessExtensions", "String", "1" })
            Assert.Equal("TypeError", Fails($"using {none}").ClassName);
        // C# would name the namespace
        foreach (var none in new[] { "DotNet", "DotNet::Boule::Tests", $"{tests}DotNetTests::IPet" })
            Assert.Contains("name the static class", Fails($"using {none}").Message);
        // unless Ruby code has put a refinement there
        Check("1", $"module {tests}DotNetTests::IUsed; refine(String) {{ def used = 1 }}; end; using {tests}DotNetTests::IUsed; ''.used");
        // the last using wins between equal signatures, as with refinements
        Check("[\"b\", \"a\"]", $"module ExtAB; using {tests}SameA; using {tests}SameB; X = 'x'.same; end; module ExtBA; using {tests}SameB; using {tests}SameA; X = 'x'.same; end; [ExtAB::X, ExtBA::X]");
    }

    [Fact]
    public void ExtensionMethodsWorkOnRubysOwnObjects()
    {
        const string used = "using DotNet::Boule::Tests::Extensions; ";
        Check("[\"x!\", \"x!\", 6, 1.5]", used + "['x'.shout, 'x'.Shout, 3.doubled, 0.75.doubled]");
        Check("[2, \"1,2\", \"first\", 1]", used + "[[1, 2].second, [1, 2].joined, [1].First, [1].first]");
        Check("[3, 1]", used + "[{ 'a' => 3 }.value_of('a'), { 'a' => 3 }.size]");
        // a Ruby method of the same name, also one that was added
        Check("[\"X\", 1]", used + "['x'.upcase, [1, 2].count(1)]");
        Check(":mine", used + "class Integer; def doubled = :mine; end; r = 3.doubled; class Integer; remove_method :doubled; end; r");
        Assert.Equal("ArgumentError", Fails(used + "['a'].total").ClassName);
        Check("3", used + "[1, 2].total");
        Check("\"ab?\"", used + "s = +'ab'; s.ask; s");
        Assert.Equal("NoMethodError", Fails("'x'.shout").ClassName);
    }

    const string Linq = "using DotNet::System::Linq::Enumerable; ";

    [Fact]
    public void LinqWorksOnListsAndArrays()
    {
        Ruby.SetGlobal("$l", new List<int> { 3, 1, 2 });
        foreach (var l in new[] { "$l", "[3, 1, 2]" })
        {
            Check("[3, 2]", Linq + $"{l}.where {{ |x| x > 1 }}.to_a");
            Check("[1, 2]", Linq + $"{l}.where {{ |x, i| i > 0 }}.to_a"); // the overload with the index
            Check("[1, 2, 3]", Linq + $"{l}.order_by {{ |x| x }}.to_a");
            Check("[[3, :odd], [1, :odd], [2, :even]]", Linq + $"{l}.Select {{ |x| [x, x.odd? ? :odd : :even] }}.to_a");
            Check("[[:odd, [3, 1]], [:even, [2]]]", Linq + $"{l}.GroupBy {{ |x| x.odd? ? :odd : :even }}.map {{ |g| [g.key, g.to_a] }}");
            Check("[3, 3, 3, 1, 2, 2]", Linq + $"{l}.select_many {{ |x| [x] * x }}.to_a");
            Check("{\"3\" => 6, \"1\" => 2, \"2\" => 4}", Linq + $"{l}.to_dictionary(->(x) {{ x.to_s }}) {{ |x| x * 2 }}.to_h");
            Check("[6, 106, -1, 2.0]", Linq + $"[{l}.aggregate {{ |a, x| a + x }}, {l}.aggregate(100) {{ |a, x| a + x }}, {l}.Max {{ |x| -x }}, {l}.average]");
            Check("[3, 1, 2, 9]", Linq + $"{l}.Append(9).to_a");
            // without a block, and with a proc in its place
            Check("[1, 2]", Linq + $"{l}.skip(1).to_a");
            Check("[3, 2]", Linq + $"{l}.where(->(x) {{ x > 1 }}).to_a");
            Check("[3, 1]", Linq + $"{l}.where(&:odd?).to_a");
        }
        Check("[[3, \"c\"], [1, \"a\"]]", Linq + "$l.Join(%w[a c], ->(x) { x }, ->(s) { s.ord - 96 }) { |x, s| [x, s] }.to_a");
        Check("[\"3a\", \"1b\"]", Linq + "$l.Zip(%w[a b]).map { |x, s| \"#{x}#{s}\" }"); // tuples come apart
        // Ruby's own methods stay
        Check("[[3, 2], [6, 2, 4]]", Linq + "[$l.select { |x| x > 1 }, $l.map { |x| x * 2 }]");
        Assert.Equal("NoMethodError", Fails("$l.where { true }").ClassName);
        // as static methods of the class, without a using
        Check("[2, 4]", "e = DotNet::System::Linq::Enumerable; e.where(e.range(1, 5)) { |x| x.even? }.to_a");
    }

    [Fact]
    public void LinqResultsHaveTheTypesOfTheList()
    {
        Ruby.SetGlobal("$l", new List<int> { 3, 1, 2 });
        Assert.Equal([3, 2], Ruby.Eval<IEnumerable<int>>(Linq + "$l.where { |x| x > 1 }"));
        Assert.Equal([1, 2, 3], Ruby.Eval<IOrderedEnumerable<int>>(Linq + "$l.order_by { |x| x }"));
        Assert.Equal([3, 1, 2, 5], Ruby.Eval<IEnumerable<int>>(Linq + "$l.Append(5)"));
        Assert.Equal([3L, 1L], Ruby.Eval<IEnumerable<long>>(Linq + "[3, 1].where { true }"));
        Assert.Equal(["a"], Ruby.Eval<IEnumerable<string>>(Linq + "['a'].where { true }"));
        Assert.Equal(["a", 1L, null], Ruby.Eval<IEnumerable<object>>(Linq + "['a', 1, nil].where { true }"));
        Assert.Equal([], Ruby.Eval<IEnumerable<object>>(Linq + "[].where { true }"));
        Assert.Equal([4L], Ruby.Eval<IEnumerable<object>>(Linq + "[3].Select { |x| x + 1 }"));
        Check("[:a, \"b\"]", Linq + "[:a, 'b'].where { |x| x == :a || x == 'b' }.to_a");
        Assert.Equal("ArgumentError", Fails(Linq + "$l.Append('x')").ClassName);
        Assert.Contains("cannot be inferred", Fails(Linq + "$l.of_type").Message);
        // Sum has one overload for each type that the block could return
        Assert.Contains("ambiguous", Fails(Linq + "$l.Sum { |x| x }").Message);
    }

    [Fact]
    public void LinqWorksOnDictionaries()
    {
        Ruby.SetGlobal("$d", new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 });
        foreach (var d in new[] { "$d", "{ 'a' => 1, 'b' => 2 }" })
        {
            Check("[[\"b\", 2]]", Linq + $"{d}.where {{ |k, v| v > 1 }}.map {{ |k, v| [k, v] }}");
            Check("{\"b\" => 2}", Linq + $"{d}.where {{ |pair| pair.value > 1 }}.to_h");
            // a lambda does not take pairs apart
            Check("{\"a\" => 1}", Linq + $"{d}.where(->(pair, i) {{ i == 0 }}).to_h");
        }
        Check("[:b]", Linq + "{ a: 1, b: 2 }.where { |k, v| k == :b }.map { |k, v| k }");
    }

    [Theory]
    [InlineData("DateTime", "new(2026, 1, 1)", "new(2026, 1, 9)", "new(2026, 1, 5)", "new(2026, 2, 1)")]
    [InlineData("Decimal", "new(1)", "new(5)", "new(3)", "new(6)")]
    [InlineData("TimeSpan", "from_hours(1)", "from_hours(3)", "from_hours(2)", "from_hours(4)")]
    [InlineData("Version", "new(1, 0)", "new(2, 0)", "new(1, 5)", "new(2, 1)")]
    public void RangesOfNetObjects(string type, string from, string to, string inside, string outside) =>
        Check(
            "[true, false, true, false, true, false, true, false, false, true]",
            $"c = DotNet::System::{type}; a, b, x, y = c.{from}, c.{to}, c.{inside}, c.{outside}; r = a..b; "
                + "%i[include? member? cover? ===].flat_map { |m| [r.__send__(m, x), r.__send__(m, y)] } + [(a...b).include?(b), (a..).include?(y)]"
        );

    [Fact]
    public void LinqComparesKeysLikeRuby()
    {
        Check("[2, 3, 1]", Linq + "[3, 1, 2].order_by { |x| x == 1 ? 2**80 : x }.to_a");
        Check("[\"B\", \"a\"]", Linq + "%w[a B].order_by { |x| x }.to_a");
        Check("[\"a\", \"B\"]", Linq + "%w[B a].order_by(DotNet::System::StringComparer.OrdinalIgnoreCase) { |x| x }.to_a");
        Check("[[1, 9], [2, 0]]", Linq + "[[2, 0], [1, 9]].order_by { |x| x }.to_a");
        Check("[1, 2]", Linq + "[1, 2, 3].distinct_by { |x| [x.odd?] }.to_a");
        // .NET objects compare as .NET does, also in Ruby's own methods
        const string versions = "V = DotNet::System::Version unless defined?(V); v = [V.new(2, 1), V.new(1, 9)]; ";
        Check("[\"1.9\", \"2.1\"]", Linq + versions + "v.order_by { |x| x }.map(&:to_s)");
        Check("[\"1.9\", \"2.1\"]", versions + "v.sort.map(&:to_s)");
        Check("[1, 0, nil, nil]", versions + "[v[0] <=> v[1], v[0] <=> V.new(2, 1), v[0] <=> 1, v[0] <=> DotNet::System::DateTime.UnixEpoch]");
        Assert.Equal("ArgumentError", Fails(versions + "[v[0], nil].sort").ClassName);
        Check("nil", versions + "v[0] <=> nil");
    }

    [Fact]
    public void ErrorsAndJumpsLeaveBlocksGivenToDotNet()
    {
        Ruby.SetGlobal("$l", new List<int> { 3, 1, 2 });
        Assert.Equal("boom", Fails("$l.FindAll { raise 'boom' }").Message);
        Check("\"boom\"", "begin; $l.FindAll { raise 'boom' }; rescue => e; e.message; end");
        Check("7", "$l.FindAll { break 7 }");
        Check("8", "def leave_find = $l.FindAll { return 8 }; leave_find");
        Check("9", "catch(:done) { $l.FindAll { throw :done, 9 } }");
        Check("[3, 2]", "$l.FindAll { |x| next false if x == 1; true }.to_a");
        // it runs later, when the call that it was given to is over
        Assert.Equal("LocalJumpError", Fails(Linq + "$l.where { break 7 }.to_a").ClassName);
        Assert.Equal("boom", Fails(Linq + "$l.where { raise 'boom' }.to_a").Message);
        Assert.Contains("the block returned String", Fails(Linq + "$l.aggregate { 'x' }").Message);
        // .NET wraps what a comparison throws
        Assert.IsType<InvalidOperationException>(Record.Exception(() => Ruby.Eval("$l.Sort { raise 'boom' }")));
        Assert.Equal("FiberError", Fails("Fiber.new { $l.FindAll { Fiber.yield } }.resume").ClassName);
        Ruby.Eval("eval \"def very_large\\ncase 1\\nwhen #{(0...500).map { |i| \"[self, #{i}].size\" }.join(\", \")} then 1\\nend\\nFiber.yield\\nend\"");
        Assert.Contains("can't yield in 'very_large', which is too large", Fails("Fiber.new { very_large }.resume").Message);
        Assert.Equal("ArgumentError", Fails("$l.FindAll(->(a, b) { true })").ClassName);
    }

    [Fact]
    public void LinqWorksOnMixedAndNestedArrays()
    {
        Ruby.SetGlobal("$date", new DateTime(2026, 1, 2));
        Check("[true, nil]", Linq + "[$date, nil].where { true }.map { |x| x && x.day == 2 }");
        Check("[\"2\", \"1\"]", Linq + "[$date, 1].Select { |x| (x == 1 ? x : x.day).to_s }.to_a");
        // the second parameter is the position; an Array has to be taken apart
        Check("[[3, 4]]", Linq + "[[1, 2], [3, 4]].where { |(a, b)| b == 4 }.to_a");
        Check("[[3, 4]]", Linq + "[[1, 2], [3, 4]].where { |a, i| i == 1 }.to_a");
        Check("[[1], [2]]", Linq + "[[1], [2], [1]].distinct.to_a");
        Check("[{a: 1}]", Linq + "[{ a: 1 }, { a: 1 }].distinct.to_a");
        Check("[true, true]", Linq + "a = []; [a].where { true }.map { |x| x.equal?(a) } + [[[1]].Contains([1])]");
        Check("[[:a, 1], [:b, 2]]", Linq + "[1, 2].select_many { |x| x == 1 ? { a: 1 } : { b: 2 } }.map { |k, v| [k, v] }");
        Check("[\"[1,2]\", \"{\\\"a\\\":1}\"]", "j = DotNet::System::Text::Json::JsonSerializer; [j.serialize([1, 2]), j.serialize({ a: 1 })]");
    }

    [Fact]
    public void JumpsLeaveMethodsThatWrapErrors()
    {
        Ruby.SetGlobal("$l", new List<int> { 3, 1, 2 });
        Check("7", "$l.Sort { break 7 }");
        Check("8", "catch(:done) { $l.Sort { throw :done, 8 } }");
        Check("9", "def leave_sort = $l.Sort { return 9 }; leave_sort");
        // also among the errors of several threads, as from Parallel.For
        Check("6", "DotNet::Boule::Tests::Ties.fail_many { break 6 }");
    }

    [Fact]
    public void ThreadsOfDotNetHaveTheirOwnLastMatch()
    {
        Check(
            "0",
            """
            def wrong_matches
              "x" =~ /x/
              wrong = Array.new(100_000, 0)
              DotNet::System::Threading::Tasks::Parallel.for(0, 100_000) { |i| "t#{i}" =~ /(\d+)/; wrong[i] = 1 if $1 != i.to_s }
              wrong.sum
            end
            wrong_matches
            """
        );
    }

    [Fact]
    public void BlocksAreDelegates()
    {
        Ruby.SetGlobal("$l", new List<int> { 3, 1, 2 });
        Check("[1, 2, 3]", "l = $l.GetRange(0, 3); l.Sort { |a, b| a <=> b }; l.to_a");
        Check("[4, 2, 3]", "r = []; $l.ForEach { |x| r << x + 1 }; r");
        Check("2", "DotNet::System::Threading::Tasks::Task.run { 1 + 1 }.result");
        // so are methods
        Check("[1, 3]", "def small?(x) = x == 2; l = $l.GetRange(0, 3); l.RemoveAll(method(:small?)); l.Sort(&:<=>); l.to_a");
        Assert.Equal(7, Ruby.Eval<Func<int, int>>("3.method(:+)")(4));
        // C# can keep them
        Assert.Equal(5, Ruby.Eval<Func<int, int>>("->(x) { x + 1 }")(4));
        Assert.True(Ruby.Eval<Predicate<string>>("proc { |x| x }")("x"));
        var log = new List<string>();
        Ruby.SetGlobal("$log", log);
        Ruby.Eval<Action<string, int>>("->(s, n) { $log << s * n }")("ab", 2);
        Assert.Equal(["abab"], log);
        var failing = Ruby.Eval<Action>("-> { raise 'late' }");
        Assert.Equal("late", Assert.Throws<RubyException>(failing).Message);
        Assert.Throws<InvalidCastException>(() => Ruby.Eval<Func<int, int>>("->(x, y) { }"));
    }

    [Fact]
    public void GenericMethods()
    {
        const string g = "DotNet::Boule::Tests::GenericMethods.";
        Ruby.SetGlobal("$l", new List<int> { 1 });
        Check("[\"Int64\", \"String\", \"List`1\"]", $"[{g}name_of(1), {g}name_of('x'), {g}name_of($l)]");
        // the one that is not generic, if they fit equally well
        Check("[\"string\", \"generic Int64\"]", $"[{g}pick('x'), {g}pick(1)]");
        // the literal 1 is an int in C#
        Check("[\"int\", \"Int64\", \"ints\"]", $"[{g}whole(1, 2), {g}whole(1, 2**40), {g}wholes([1, 2])]");
        Check("[\"object\", \"3\", \"12\"]", $"[{g}anything($l), {g}optional {{ |x| x + 2 }}, {g}optional(10) {{ |x| x + 2 }}]");
        Check("[\"Int32\", \"Object\"]", $"[{g}common($l, 5), {g}common($l, DotNet::System::Version.new(1, 2))]");
        Assert.Equal("ArgumentError", Fails($"{g}only_structs('x')").ClassName);
        Check("\"Int64\"", $"{g}only_structs(1)");
        Check("[\"Object 2\", \"Int64 2\"]", $"[{g}many(1, 'x'), {g}many(1, 2)]");
        Assert.Contains("cannot be inferred", Fails($"{g}create").Message);
        // where neither type fits the other, still the one that is not generic
        Check("[\"IList\", \"IEnumerable\", \"array\", \"nullable\"]", "t = DotNet::Boule::Tests::Ties; [t.a([1]), t.b([1]), t.c([1]), t.d(1)]");
        // extensions of any type, and of those with a constraint
        const string used = "using DotNet::Boule::Tests::GenericMethods; ";
        Ruby.SetGlobal("$dog", new Dog());
        Check("[\"Dog\", \"Dog\"]", used + "[$dog.itself_name, $dog.pet_name]");
        Assert.Equal("NoMethodError", Fails(used + "$l.pet_name").ClassName);
        Check("[1, 1]", used + "[$l.own_first, [1].own_first]");
    }

    [Fact]
    public void HashesArePassedAsTheirPairs()
    {
        const string used = "using DotNet::Boule::Tests::PairExtensions; ";
        Check("[1, 1, 3, 1]", used + "h = { 'a' => 3 }; [h.pairs, h.size_of, h.sum_of, h.how_many]");
        // a dictionary is closer
        Check("[\"dictionary\", \"enumerable\"]", used + "[{ 'a' => 3 }.which, [1].which]");
        Assert.Equal("ArgumentError", Fails(used + "{ 'a' => 'b' }.sum_of").ClassName);
        // not elements of another kind
        Assert.Equal("NoMethodError", Fails(used + "{ 'a' => 3 }.ints").ClassName);
        Check("1", used + "[1].ints");
        Check("[1, 3]", "e = DotNet::Boule::Tests::PairExtensions; [e.pairs({ a: 1 }), e.sum_of({ 'a' => 3 })]");
    }

    public interface IUsed;

    public interface IPet;

    public class Animal
    {
        public string Name() => "animal";
    }

    public class Dog : Animal, IPet;

    public class PetList : List<int>, IPet;

    [Fact]
    public void ExtensionsOfInterfacesLeaveInheritedMembersAlone()
    {
        Ruby.SetGlobal("$dog", new Dog());
        Ruby.SetGlobal("$pets", new PetList { 1, 2 });
        Ruby.SetGlobal("$l", new List<int> { 1 });
        Ruby.SetGlobal("$a", new[] { 3, 4 });
        const string used = "using DotNet::Boule::Tests::PetExtensions; ";
        Check("[\"animal\", \"animal\", \"pet\", \"pet\"]", used + "[$dog.Name, $dog.name, $dog.Tame, $dog.tame]");
        Check("[1, 2, 2, \"pet\"]", used + "[$pets.first, $pets.count, $pets.Count, $pets.tame]");
        Check("[true, 2]", used + "[$l.ToString.include?('List'), $a.GetLength(0)]");
        // an object of System.Type, not the class DotNet::System::String
        Ruby.SetGlobal("$type", typeof(string));
        Check("\"String?\"", used + "$type.asked");
        // super finds the member too, and an extension if there is nothing else
        Check(
            "[[\"animal\"], [\"pet\"]]",
            used + "class DotNet::Boule::Tests::DotNetTests::Dog; def name = [super]; def tame = [super]; end; [$dog.name, $dog.tame]"
        );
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
        Check("[[0, 0], [1, 10]]", "$e.lazy.flat_map { |x| [x, x] }.uniq.map { |x| [x, x * 10] }.first(2)");
    }

    [Fact]
    public void LazyReadsTheListAsItIsThen()
    {
        var list = new List<int> { 1 };
        Ruby.SetGlobal("$l", list);
        Ruby.Eval("$lazy = $l.lazy; $doubled = $lazy.map { |x| x * 2 }");
        list.Add(2);
        Check("[[1, 2], [2, 4], 2]", "[$lazy.to_a, $doubled.to_a, $lazy.size]");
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

public static class Extensions
{
    public static object Second(this IList list) => list[1];

    public static string First(this IList list) => "first";

    public static void Insert(this IList list, int a, int b) => throw new InvalidOperationException();

    public static string Joined(this IEnumerable list, string by = ",", params string[] end) =>
        string.Join(by, list.Cast<object>()) + string.Concat(end);

    public static string Describe(this Counter c) => "Counter " + c.Count;

    public static int Count(this Counter c) => -1;

    public static string Kind(this object o) => "object";

    public static string Kind(this Counter c) => "Counter";

    public static string Shout(this string s) => s + "!";

    public static void Ask(this RubyString s) => s.Append("?");

    public static int Doubled(this int i) => i * 2;

    public static double Doubled(this double d) => d * 2;

    public static object ValueOf(this IDictionary d, string key) => d[key];

    public static int Total(this IEnumerable<int> all) => all.Sum();

    public static T Third<T>(this IList<T> list) => list[2];

    public static void FailHere(this IList list) => throw new InvalidOperationException();
}

public static class MoreExtensions
{
    public static int Second(this IList list, int times) => (int)list[1] * times;
}

public static class PetExtensions
{
    public static string Name(this DotNetTests.IPet p) => "extension";

    public static string Tame(this DotNetTests.IPet p) => "pet";

    public static string First(this DotNetTests.IPet p) => "extension";

    public static int Count(this DotNetTests.IPet p) => -1;

    public static string ToString(this IList list, string format) => format;

    public static int GetLength(this IList<int> list, string x) => -1;

    public static string Asked(this Type t) => t.Name + "?";
}

public static class Ties
{
    public static string A(IList<int> x) => "IList";

    public static string A<T>(List<T> x) => "generic";

    public static string B(IEnumerable<int> x) => "IEnumerable";

    public static string B<T>(T[] x) => "generic";

    public static string C(int[] x) => "array";

    public static string C<T>(IEnumerable<T> x) => "generic";

    public static void FailMany(Action run)
    {
        var all = new List<Exception> { new InvalidOperationException() };
        try
        {
            run();
        }
        catch (Exception e)
        {
            all.Add(e);
        }
        throw new AggregateException(all);
    }

    public static string D(int? x) => "nullable";

    public static string D<T>(T x) => "generic";
}

public static class GenericMethods
{
    public static string NameOf<T>(T x) => typeof(T).Name;

    public static string Pick<T>(T x) => "generic " + typeof(T).Name;

    public static string Pick(string x) => "string";

    public static string Whole<T>(T a, T b) => typeof(T).Name;

    public static string Whole(int a, int b) => "int";

    public static string Wholes<T>(IEnumerable<T> all) => typeof(T).Name;

    public static string Wholes(IEnumerable<int> all) => "ints";

    public static string Anything(object x) => "object";

    public static string Anything(IEnumerable<object> x) => "objects";

    public static string Optional(int a = 1, Func<int, int> f = null) => f(a).ToString();

    public static string Common<T>(IEnumerable<T> all, T x) => typeof(T).Name;

    public static string OnlyStructs<T>(T x)
        where T : struct => typeof(T).Name;

    public static string Many<T>(params T[] all) => $"{typeof(T).Name} {all.Length}";

    public static T Create<T>()
        where T : new() => new();

    public static string ItselfName<T>(this T x) => typeof(T).Name;

    public static string PetName<T>(this T x)
        where T : DotNetTests.IPet => typeof(T).Name;

    public static T OwnFirst<T>(this IList<T> all) => all[0];
}

public static class PairExtensions
{
    public static int Pairs(this IEnumerable all) => all.Cast<KeyValuePair<object, object>>().Count();

    public static int SizeOf(this ICollection all) => all.Count;

    public static int SumOf(this IEnumerable<KeyValuePair<string, int>> all) => all.Sum(x => x.Value);

    public static int HowMany(this IReadOnlyCollection<KeyValuePair<string, int>> all) => all.Count;

    public static string Which(this IEnumerable all) => "enumerable";

    public static string Which(this IDictionary all) => "dictionary";

    public static int Ints(this IEnumerable<int> all) => all.Count();
}

public static class SameA
{
    public static string Same(this string s) => "a";
}

public static class SameB
{
    public static string Same(this string s) => "b";
}

public static class UselessExtensions
{
    public static string A(this DateTime? d) => "";

    public static string A(this System.Numerics.INumber<Int128> n) => "";
}
