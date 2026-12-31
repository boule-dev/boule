using Boule.Runtime;
using Xunit;

namespace Boule.Tests;

/// <summary>Methods check their RBS types when they run.</summary>
[Collection("Ruby")]
public class RbsTests
{
    static readonly RubyEngine Ruby = RubyEngine.Shared;
    static int count;

    /// <summary>Runs code in a class of its own.</summary>
    static string Run(string methods, string call) =>
        Ruby.Eval<string>(
            $"class Rbs{Interlocked.Increment(ref count)}\n{methods}\nend\no = Rbs{count}.new\n"
                + $"begin; ({call}).inspect; rescue Exception => e; e.class == TypeError ? e.message : e.class.name + \": \" + e.message; end"
        );

    [Theory]
    [InlineData("/g/gems/rack-3.2.4/lib/rack.rb", "rack")]
    [InlineData("/g/gems/rack-3.2.4-x86_64-linux/lib/rack.rb", "rack")]
    [InlineData("/g/gems/rack-3.2.4.pre1-java/rack.rb", "rack")]
    [InlineData("/g/gems/rack-test-2.2.0/lib/rack.rb", "rack-test")]
    [InlineData("/g/gems/foo-2d-1.0/lib/foo.rb", "foo-2d")]
    [InlineData("/g/gems/foo-2-1.0/lib/foo.rb", "foo-2")]
    [InlineData("/g/bundler/gems/rack-test-0123456789ab/lib/rack.rb", "rack-test")]
    [InlineData("C:\\g\\gems\\rack-3.2.4\\lib\\rack.rb", "rack")]
    [InlineData("/app/lib/rack.rb", null)]
    [InlineData("/app/gems/rack/rack.rb", null)]
    public void KnowsTheGemOfAFile(string file, string gem) => Assert.Equal(gem, GemDirectories.NameOf(file));

    [Theory]
    // positional
    [InlineData("(Integer) -> void", "(x) = 1", "'a'", "a: x has to be Integer, not String")]
    [InlineData("(Integer) -> void", "(x) = 1", "nil", "a: x has to be Integer, not nil")]
    [InlineData("(Integer) -> void", "(x) = 1", "2**70", "1")]
    [InlineData("(Float) -> void", "(x) = 1", "1", "a: x has to be Float, not Integer")]
    [InlineData("(Numeric) -> void", "(x) = 1", "1", "1")]
    [InlineData("(Integer?) -> void", "(x) = 1", "nil", "1")]
    [InlineData("(bool) -> void", "(x) = 1", "nil", "a: x has to be bool, not nil")]
    [InlineData("(Integer | String) -> void", "(x) = 1", ":a", "a: x has to be Integer | String, not Symbol")]
    [InlineData("(Integer, ?String) -> void", "(x, y = nil) = 1", "1", "1")] // the default value is not checked
    [InlineData("(Integer, ?String) -> void", "(x, y = nil) = 1", "1, nil", "a: y has to be String, not nil")]
    [InlineData("(Integer, *String) -> void", "(x, *y) = 1", "1, 'a', 2", "a: *y has to be String, not Integer")]
    [InlineData("(Integer, *String, Symbol) -> void", "(x, *y, z) = 1", "1, 'a', 2", "a: z has to be Symbol, not Integer")]
    [InlineData("(Integer, *String, Symbol) -> void", "(x, *y, z) = 1", "1, 'a', :b", "1")]
    [InlineData("(Integer, String) -> void", "(*x) = 1", "1, :a", "a: *x has to be Integer | String, not Symbol")]
    // keywords and blocks
    [InlineData("(k: Integer) -> void", "(k:) = 1", "k: 'a'", "a: k: has to be Integer, not String")]
    [InlineData("(?k: Integer) -> void", "(k: nil) = 1", "", "1")]
    [InlineData("(k: Integer, **String) -> void", "(k:, **m) = 1", "k: 1, z: 2", "a: **m has to be String, not Integer")]
    [InlineData("() { () -> void } -> void", "(&b) = 1", "", "a: &b has to be a block, not nil")]
    [InlineData("() ?{ () -> void } -> void", "(&b) = 1", "", "1")]
    // results
    [InlineData("() -> Integer", " = 'a'", "", "a has to return Integer, not String")]
    [InlineData("() -> nil", " = 1", "", "a has to return nil, not Integer")]
    [InlineData("() -> void", " = 1", "", "1")]
    [InlineData("(Integer) -> Integer", "(x)\n[1].each { return 'a' }\nend", "1", "a has to return Integer, not String")]
    // other types
    [InlineData("(:a | 1 | \"b\") -> void", "(x) = 1", ":b", "a: x has to be :a | 1 | \"b\", not :b")]
    [InlineData("(:a | 1 | \"b\") -> void", "(x) = 1", "'b'", "1")]
    [InlineData("(singleton(Numeric)) -> void", "(x) = 1", "Integer", "1")]
    [InlineData("(singleton(Numeric)) -> void", "(x) = 1", "String", "a: x has to be singleton(Numeric), not class String")]
    [InlineData("(Array[Integer]) -> void", "(x) = 1", "['a']", "1")] // only the class counts
    [InlineData("(Array[Integer]) -> void", "(x) = 1", "{}", "a: x has to be Array[Integer], not Hash")]
    [InlineData("([Integer, String]) -> void", "(x) = 1", "1", "a: x has to be [Integer, String], not Integer")]
    [InlineData("({ a: Integer }) -> void", "(x) = 1", "{}", "1")]
    [InlineData("(^(Integer) -> void) -> void", "(x) = 1", "1", "a: x has to be Proc, not Integer")]
    [InlineData("(Comparable & Numeric) -> void", "(x) = 1", "'a'", "a: x has to be Comparable & Numeric, not String")]
    [InlineData("() -> self", " = 1", "", "a has to return self, not Integer")]
    [InlineData("() -> self", " = dup", "", "")]
    [InlineData("[T] (T) -> T", "(x) = x", "1", "1")]
    [InlineData("(_Each[Integer]) -> void", "(x) = 1", "1", "1")] // interfaces only exist in RBS
    [InlineData("(Rather::Unlikely) -> void", "(x) = 1", "1", "a: x has to be Rather::Unlikely, not Integer (there is no Rather::Unlikely)")]
    [InlineData("(DotNet::System::DateTime) -> void", "(x) = 1", "DotNet::System::DateTime.Now", "1")]
    [InlineData("(DotNet::System::DateTime) -> void", "(x) = 1", "'a'", "a: x has to be DotNet::System::DateTime, not \"a\"")]
    [InlineData("(DotNet::System::Collections::Generic::List[Integer]) -> void", "(x) = 1", "'a'", "a: x has to be DotNet::System::Collections::Generic::List[Integer], not String")]
    [InlineData("(RubyString) -> void", "(x) = 1", "'a'", "1")]
    // the names of parameters
    [InlineData("(Integer n, ?String s) -> void", "(x, y = nil) = 1", "'a'", "a: x has to be Integer, not String")]
    [InlineData("(Integer x, String z) -> void", "(x, y, z = nil) = 1", "'a', 1, 1", "1")] // one is missing in the type
    // several signatures
    [InlineData("(Integer) -> String\n#: (String) -> Integer", "(x) = x", "1", "1")]
    [InlineData("(Integer) -> String\n#: (String) -> Integer", "(x) = x", ":a", "a: x has to be Integer | String, not Symbol")]
    public void ChecksEachValue(string type, string method, string arguments, string expected)
    {
        var result = Run($"#: {type}\ndef a{method}", $"o.a({arguments})");
        Assert.Contains(expected, result);
        if (!expected.StartsWith("a"))
            Assert.DoesNotContain("has to", result);
    }

    [Theory]
    [InlineData("# @rbs x: Integer\ndef a(x) = 1", "o.a('')", "a: x has to be Integer, not String")]
    [InlineData("# @rbs return: Integer\ndef a = ''", "o.a", "a has to return Integer, not String")]
    [InlineData("# @rbs *x: Integer\ndef a(*x) = 1", "o.a('')", "a: *x has to be Integer, not String")]
    [InlineData("# @rbs skip\n#: () -> Integer\ndef a = ''", "o.a", "\"\"")]
    [InlineData("def a #: Integer\n''\nend", "o.a", "a has to return Integer, not String")]
    [InlineData("def a(x,\n y #: String\n) #: Integer\n''\nend", "o.a(1, 2)", "a has to return Integer, not String")]
    [InlineData("#: () -> Integer\n\ndef a = ''", "o.a", "\"\"")] // there is a line between them
    [InlineData("def a #:nodoc:\n''\nend", "o.a", "\"\"")]
    [InlineData("#: () -> Integer\nprivate def a = ''\ndef b = a", "o.b", "a has to return Integer, not String")]
    [InlineData("#: () -> Integer\ndef a = ''", "Fiber.new { o.a }.resume", "a has to return Integer, not String")]
    [InlineData("# @rbs generic T\n#: (T) -> T\ndef a(x) = x", "o.a(1)", "1")]
    [InlineData("# @rbs override\ndef a(x) = x", "o.a(1)", "1")]
    [InlineData("#: call-seq:\ndef a(x) = x", "o.a(1)", "1")]
    [InlineData("#: (\n#|   Integer,\n#|   ?String? name\n#| ) -> Integer\ndef a(x, name = nil) = x", "o.a(1, 2)", "a: name has to be String?, not Integer")]
    [InlineData("#: (Integer,\n#| ?k: Integer) ->\n#| String\ndef a(x, k: 1) = x", "o.a(1)", "a has to return String, not Integer")]
    [InlineData("#: (Integer) -> void\n#: (String) ->\n#|  void\n# text\ndef a(x) = x", "o.a(:a)", "a: x has to be Integer | String, not Symbol")]
    [InlineData("# @rbs %a{pure}\ndef a #: String\n1\nend", "o.a", "a has to return String, not Integer")]
    [InlineData("# @rbs %a{pure} %a(b)\n#: () -> String\ndef a = 1", "o.a", "a has to return String, not Integer")]
    public void FindsTheComments(string methods, string call, string expected) => Assert.Equal(expected, Run(methods, call));

    /// <summary>Such methods become part of their callers, together with the checks.</summary>
    [Theory]
    [InlineData("(Integer) { (Integer) -> untyped } -> Integer", "(x) = yield(x)", "o.a('') { 1 }", "a: x has to be Integer, not String")]
    [InlineData("(Integer) { (Integer) -> untyped } -> Integer", "(x) = yield(x)", "o.a(1) { 'a' }", "a has to return Integer, not String")]
    [InlineData("(Integer) { (Integer) -> untyped } -> Integer", "(x) = yield(x)", "o.a(1) { break 'a' }", "\"a\"")]
    [InlineData("(Integer) { (Integer) -> untyped } -> Integer", "(x) = yield(x)", "o.a(1) { |x| x + 1 }", "2")]
    [InlineData("(?Integer) { () -> untyped } -> void", "(x = nil) = yield", "o.a(nil) { 1 }", "a: x has to be Integer, not nil")]
    [InlineData("(?Integer) { () -> untyped } -> void", "(x = nil) = yield", "o.a { 1 }", "1")]
    [InlineData("() { () -> untyped } -> Integer", "\nyield\n[1].each { return 'a' }\nend", "o.a { 1 }", "a has to return Integer, not String")]
    [InlineData("() { () -> untyped } -> self", " = yield", "o.a { o }.equal?(o)", "true")]
    [InlineData("() { () -> untyped } -> self", " = yield", "o.a { 1 }", "a has to return self, not Integer")]
    [InlineData("() { (Integer) -> void } -> Integer", "(&b) = [1, 2].each(&b)", "o.a { 1 }", "a has to return Integer, not Array")]
    [InlineData("() { (Integer) -> void } -> Integer", "(&b) = [1, 2].each(&b)", "o.a { |x| break x.to_s }", "\"1\"")]
    [InlineData("(In) { () -> void } -> void", "(x) = yield\nclass In; end", "o.a(o.class::In.new) { 1 }", "1")]
    public void ChecksMethodsWithABlock(string type, string method, string call, string expected) =>
        Assert.Equal(expected, Run($"#: {type}\ndef a{method}", call));

    [Fact]
    public void ErrorsInAMethodWithABlockNameItsLine()
    {
        var e = Assert.Throws<RubyException>(() => Ruby.Eval("#: () { () -> void } -> Integer\ndef rbs_block\n  yield\nend\nrbs_block { '' }", "rbs.rb", 10));
        Assert.StartsWith("rbs.rb:11:in 'Object#rbs_block'", e.RubyBacktrace[0]);
        Assert.StartsWith("rbs.rb:14:", e.RubyBacktrace[1]);
    }

    [Fact]
    public void AClassThatReplacesAnotherCounts() =>
        Assert.Equal(
            "[1, 1]",
            Run("class In; end\n#: (In) -> void\ndef a(x) = 1", "[o.a(o.class::In.new), (o.class.send(:remove_const, :In); o.class.const_set(:In, Class.new)).new.then { o.a(_1) }]")
        );

    [Fact]
    public void DoesNotLoadClasses()
    {
        const string Methods = "autoload :Later, '/no/such/file'\n#: (Later | Integer) -> void\ndef a(x) = 1";
        Assert.Equal("1", Run(Methods, "o.a(1)"));
        Assert.Equal("a: x has to be Later | Integer, not nil (Later is not loaded yet)", Run(Methods, "o.a(nil)"));
    }

    [Fact]
    public void TellsClassesOfTheSameNameApart() =>
        Assert.Matches(
            @"^a: x has to be String, not ::String \(String is Rbs\d+::String here\)$",
            Run("class String; end\n#: (String) -> void\ndef a(x) = 1", "o.a('')")
        );

    [Theory]
    [InlineData("(Integer) -> void", "(x) = 1", "1", "1")]
    [InlineData("(Integer) -> void", "(x) = 1", "2**70", "1")]
    [InlineData("(*Integer) -> void", "(*x) = 1", "1, 2**70", "1")]
    [InlineData("(**Float) -> void", "(**x) = 1", "k: 1.5", "1")]
    [InlineData("(Integer | nil) -> void", "(x) = 1", "o.class::Integer.new", "1")]
    [InlineData("(Integer) -> void", "(x) = 1", "1.5", "a: x has to be Integer, not Float")]
    public void NumbersFitEvenIfAClassHasTheirName(string type, string method, string arguments, string expected) =>
        Assert.Equal(expected, Run($"class Integer; end\nclass Float; end\n#: {type}\ndef a{method}", $"o.a({arguments})"));

    [Fact]
    public void ErrorsDoNotCallInspect() =>
        Assert.Matches(
            @"^a: x has to be singleton\(Integer\), not class Rbs\d+::In$",
            Run("class In; def self.inspect = raise('no'); end\n#: (singleton(Integer)) -> void\ndef a(x) = 1", "o.a(o.class::In)")
        );

    [Fact]
    public void RemembersManyClasses() =>
        Assert.Equal(
            "[40, \"a: x has to be Base, not String\", 1]",
            Run(
                "class Base; end\nmodule Mark; end\n#: (Base) -> void\ndef a(x) = 1\n#: (Mark) -> void\ndef b(x) = 1\ndef no(m) = (b(m); 0) rescue 1",
                "all = Array.new(40) { Class.new(o.class::Base) }; [2.times.map { all.sum { |c| o.a(c.new) } }.last, "
                    + "(o.a('') rescue $!.message), (o.b(''.dup.extend(o.class::Mark)); o.no(''))]"
            )
        );

    [Fact]
    public void ErrorsNameTheMethodAndItsLine()
    {
        var e = Assert.Throws<RubyException>(() => Ruby.Eval("#: (Integer) -> void\ndef rbs_line(x)\n  1\nend\nrbs_line('')", "rbs.rb", 10));
        Assert.StartsWith("rbs.rb:11:in 'Object#rbs_line'", e.RubyBacktrace[0]);
        Assert.StartsWith("rbs.rb:14:", e.RubyBacktrace[1]);
    }

    [Theory]
    [InlineData("lib", false, true)]
    [InlineData("gems/cart", false, true)] // a directory of the project
    [InlineData("gems/cart-1.0/lib", false, false)]
    [InlineData("gems/cart-1.0/lib", true, true)]
    [InlineData("bundler/gems/cart-0123456789ab/lib", false, false)]
    public void WarnsOfWrongTypesUnlessTheyAreInAGem(string directory, bool verbose, bool warns)
    {
        var root = Directory.CreateTempSubdirectory("boule").FullName;
        try
        {
            var file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, directory)).FullName, "cart.rb");
            File.WriteAllText(file, "#: (Integer) ->\ndef rbs_wrong(x) = 1\n");
            var printed = Ruby.Eval<string>(
                $"require 'stringio'; old = $stderr, $VERBOSE; $stderr = StringIO.new; $VERBOSE = {(verbose ? "true" : "false")}\n"
                    + $"begin; load '{file}'; $stderr.string; ensure; $stderr, $VERBOSE = old; end"
            );
            Assert.Equal(warns, printed.Contains("the types of rbs_wrong are not checked"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    // Some types in zeitwerk are known to be wrong, see WrongTypes.cs
    [Theory]
    [InlineData("gems/zeitwerk-2.8.4/lib", "() -> Array[String]", "{ 'app' => Object }", "{\"app\" => Object}")]
    [InlineData("gems/zeitwerk-2.8.4/lib", "() -> Array[String]", "['app']", "actual_roots has to return Hash[String, Module], not Array")]
    [InlineData("gems/zeitwerk-9.0.0/lib", "() -> Array[Symbol]", "{}", "actual_roots has to return Array[Symbol], not Hash")] // a version that has another one
    [InlineData("gems/cart-1.0/lib", "() -> Array[String]", "{}", "actual_roots has to return Array[String], not Hash")]
    [InlineData("zeitwerk/lib", "() -> Array[String]", "{}", "actual_roots has to return Array[String], not Hash")]
    public void CorrectsTypesThatAreKnownToBeWrong(string directory, string type, string returned, string result) =>
        Assert.StartsWith(result, RunFrom(directory, $"#: {type}\ndef actual_roots = {returned}", "o.actual_roots"));

    [Theory]
    [InlineData("gems/zeitwerk-2.8.4/lib", "() -> Integer ! TypeError | NameError", "a(*x) = 1", "o.a", "1")] // an exception that it raises
    [InlineData("gems/zeitwerk-2.8.4/lib", "(String) -> void ! NameError", "a(x) = 1", "o.a(1)", "a: x has to be String, not Integer")]
    [InlineData("gems/cart-1.0/lib", "(String) -> void ! NameError", "a(x) = 1", "o.a(1)", "1")]
    [InlineData("gems/pdf-reader-2.16.0/lib", "() -> (\n#|   PDF::Reader::Reference |\n#|   PDF::Reader::Token |\n#|   Numeric |\n#|   String |\n#|   Symbol |\n#|   Array[untyped] |\n#|   Hash[untyped, untyped] |\n#|   nil\n#| )", "parse_token = true", "o.parse_token", "true")] // of several lines
    [InlineData("gems/faraday-2.17.0/lib", "((String | URI::Generic) url, Integer x) -> URI::Generic", "a(url, x) = url", "o.a(:a, 1)", ":a")] // URIs of another class
    [InlineData("gems/faraday-2.17.0/lib", "((String | URI::Generic) url, Integer x) -> URI::Generic", "a(url, x) = url", "o.a(:a, :b)", "a: x has to be Integer, not Symbol")]
    [InlineData("gems/activemodel-8.2.0/lib", "(Hash[String, Type::Value], ?ActiveModel::Type::Value) -> Type::Value", "a(x, y = 2) = 1", "o.a({'a' => 1}, 2)", "1")]
    [InlineData("gems/activemodel-8.2.0/lib", "(Hash[String, Type::Value]) -> void", "a(x) = 1", "o.a(1)", "a: x has to be Hash[String, untyped], not Integer")]
    public void CorrectsTypesOfWholeGems(string directory, string type, string method, string call, string result) =>
        Assert.StartsWith(result, RunFrom(directory, $"#: {type}\ndef {method}", call));

    [Fact]
    public void ChecksTheOtherMethodsOfSuchAGem() =>
        Assert.StartsWith("a has to return Array[String], not Hash", RunFrom("gems/zeitwerk-2.8.4/lib", "#: () -> Array[String]\ndef a = {}", "o.a"));

    /// <summary>Runs code of a file in a directory, where it is the body of a class.</summary>
    static string RunFrom(string directory, string methods, string call)
    {
        var root = Directory.CreateTempSubdirectory("boule").FullName;
        try
        {
            var file = Path.Combine(Directory.CreateDirectory(Path.Combine(root, directory)).FullName, "cart.rb");
            var name = $"Rbs{Interlocked.Increment(ref count)}";
            File.WriteAllText(file, $"class {name}\n{methods}\nend\n");
            return Ruby.Eval<string>($"load '{file}'; o = {name}.new; begin; ({call}).inspect; rescue TypeError => e; e.message; end");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    const string OfTheGem = """

        This type is in the gem cart. If it is wrong, turn off all checks before any Ruby code is loaded:
        RubyEngine.Shared.RbsChecks = false;
        """;

    [Theory]
    // a type that does not exist: only this place is not checked
    [InlineData("(Unlikely) -> void", "1", "1")]
    [InlineData("(Unlikely?) -> void", "1", "1")]
    [InlineData("(Integer | Unlikely) -> void", "''", "1")]
    [InlineData("(Array[Integer] | Rather::Unlikely) -> void", "''", "1")]
    [InlineData("(Unlikely[Integer]) -> void", "1", "1")]
    [InlineData("(singleton(Unlikely)) -> void", "Integer", "1")]
    [InlineData("(DotNet::System::Unlikely) -> void", "1", "1")]
    [InlineData("(untyped) -> Unlikely", "1", "1")]
    [InlineData("(Unlikely) -> String", "1", "a has to return String, not Integer")]
    [InlineData("(String) -> Unlikely", "1", "a: x has to be String, not Integer")]
    // others
    [InlineData("(String) -> void", "1", "a: x has to be String, not Integer")]
    [InlineData("(Wait) -> void", "1", "a: x has to be Wait, not Integer (Wait is not loaded yet)")]
    [InlineData("(Wait::Unlikely) -> void", "1", "1")] // which cannot be known
    [InlineData("(DotNet::System::Collections::Generic::List[Integer]) -> void", "1", "*")]
    public void LeavesOutTypesThatDoNotExistInGems(string type, string argument, string result)
    {
        var methods = $"autoload :Wait, '/no/such/file'\n#: {type}\ndef a(x) = 1";
        var got = RunFrom("gems/cart-1.0/lib", methods, $"o.a({argument})");
        if (result == "*")
            Assert.StartsWith("a: x has to be", got);
        else
            Assert.Equal(result.Contains(" has to ") ? result + OfTheGem : result, got);
        if (type.Contains("Unlikely")) // of the project
        {
            var message = RunFrom("gems/cart/lib", methods, $"o.a({argument})");
            Assert.Contains(" has to ", message);
            Assert.DoesNotContain("gem", message);
        }
    }

    [Theory]
    [InlineData("nil", false)]
    [InlineData("false", false)]
    [InlineData("true", true)]
    public void WarnsOnceOfEachTypeThatDoesNotExistInAGem(string verbose, bool warns)
    {
        // small and called in several places, so its code is in all of these, too
        var methods = "#: (Unlikely, Integer | Rather::Unlikely | No) -> Unlikely\ndef a(x, y)\n  1\nend\n"
            + "def b = a(1, 2)\ndef c = [1, 2].each { a(1, '') }\ndef d = 20.times.map { Thread.new { 3.times { a(1, '') } } }.each(&:join)";
        var printed = RunFrom(
            "gems/cart-1.0/lib",
            methods,
            $"(require 'stringio'; old = $stderr, $VERBOSE; $stderr = StringIO.new; $VERBOSE = {verbose}\n"
                + "begin; o.b; o.c; o.d; Fiber.new { o.b; o.c }.resume; o.a(1, 2); $stderr.string.gsub(/^.*\\//, ''); ensure; $stderr, $VERBOSE = old; end)"
        );
        string[] expected =
        [
            "cart.rb:3: warning: RBS: there is no Rather::Unlikely and no No; y of a is not checked until it exists",
            "cart.rb:3: warning: RBS: there is no Unlikely; what a returns is not checked until it exists",
            "cart.rb:3: warning: RBS: there is no Unlikely; x of a is not checked until it exists",
        ];
        Assert.Equal(warns ? expected : [], printed.Trim('"').Split("\\n", StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ChecksTypesInGemsOnceTheyExist() =>
        Assert.Equal(
            "[1, 1, \"a: x has to be Later, not Integer\", 1]",
            RunFrom(
                "gems/cart-1.0/lib",
                "#: (Later) -> void\ndef a(x) = 1",
                "r = [o.a(1), o.a(1)]; c = o.class.const_set(:Later, Class.new); [*r, (o.a(1) rescue $!.message.lines(chomp: true)[0]), o.a(c.new)]"
            )
        );

    [Theory]
    [InlineData("#: [Value]\nclass In", "Value", true)]
    [InlineData("#: [K = Hash[String, Integer], out V < Object]\n# text\nmodule In", "V", true)]
    [InlineData("#: [A,\n#|  Value]\n\nclass In", "A", true)]
    [InlineData("#: [A,\n#|  Value]\n\nclass In", "Value", true)]
    [InlineData("#: [K = Hash[String, Integer], out V < Object]\nclass In", "Integer", false)]
    [InlineData("#: [Value, String]\nattr_reader :a\nclass In", "Value", false)] // the type of an attribute
    public void KnowsTheTypeParametersOfClasses(string declaration, string type, bool fits) =>
        Assert.Equal(fits ? "1" : "TypeError", Run($"{declaration}\n#: ({type}) -> void\ndef self.b(x) = 1\nend", "o.class::In.b('') rescue $!.class"));

    [Fact]
    public void CanBeTurnedOff()
    {
        Ruby.RbsChecks = false;
        try
        {
            Assert.Equal("\"\"", Run("#: () -> Integer\ndef a = ''", "o.a"));
        }
        finally
        {
            Ruby.RbsChecks = true;
        }
    }
}
