using System.Numerics;
using System.Reflection;
using Xunit;

namespace Boule.Tests;

/// <summary>Calls of .NET methods that were compiled because there were many of them.</summary>
public class NetCallTests
{
    static readonly RubyEngine Ruby = RubyEngine.Shared;
    const string K = "DotNet::Boule::Tests::Kinds";

    static readonly Type Calls = Assembly.Load("Boule.Runtime").GetType("Boule.Runtime.NetCall", true);

    /// <summary>Runs code while methods are compiled after so many calls.</summary>
    static T Compiling<T>(int after, int most, Func<T> body)
    {
        var fields = new[] { "After", "Most" }.Select(n => Calls.GetField(n, BindingFlags.Static | BindingFlags.NonPublic)).ToArray();
        var before = Array.ConvertAll(fields, f => f.GetValue(null));
        fields[0].SetValue(null, after);
        fields[1].SetValue(null, most);
        try
        {
            return body();
        }
        finally
        {
            for (int i = 0; i < fields.Length; i++)
                fields[i].SetValue(null, before[i]);
        }
    }

    [Fact]
    public void ChoosesTheSameAsReflection()
    {
        Ruby.Eval(
            $$"""
            def net_calls_compared
              ints = [7, 8, 15, 16, 31, 32, 53, 62, 63, 64].flat_map { |n| [2**n - 1, 2**n, 2**n + 1] }
              ints = [0, 1, 5] + ints + ints.map(&:-@)
              others = [1.5, -0.0, 0.1, 16777217.0, 1e29, -1e29, Float::NAN, Float::INFINITY, nil, true, false, "", "a", "ab", "\u00e9", "\u{1f600}", "a".encode("utf-16le"), "\xff", "\xe9".b, "abcde",
                "ab".encode("utf-32le"), "\u3042".encode("iso-2022-jp"), "\u3042\u3044".encode("iso-2022-jp"), :a, :ab, :"\u00e9", [1], [], ["a"], { a: 1 }, 1r, Object, DotNet::System::Version.new("1.2"), DotNet::System::DayOfWeek::Friday,
                DotNet::System::DateTime.new(2026, 1, 2), DotNet::System::Collections::ArrayList.new, DotNet::System::Text::StringBuilder.new("a")]
              one, two = {{K}}.new, [0, 200, -5, 40_000, 2**31, 2**40, -2**40, 2**63, 1.5, 1e29, nil, true, "a", "ab", :a, [1], DotNet::System::DayOfWeek::Friday, DotNet::System::Version.new("1.2")]
              # not with *a, as that goes another way
              calls = [*"a".."u"].to_h { |m| [m.to_sym, eval("[->(x) { one.#{m}(x) }, ->(x, y) { one.#{m}(x, y) }, ->(x, y, z) { one.#{m}(x, y, z) }]")] }
              call = ->(m, *a) { calls[m][a.size - 1].call(*a).then { |r| [r, r.class] }.inspect rescue "#{$!.class} #{$!.message}" }
              %i[a b c d e f g h i j k l m n o t u].flat_map { |m| (ints + others).map { |x| "#{m} #{x.inspect}: #{call.(m, x)}" } } +
                %i[p q r n].flat_map { |m| two.product(two).map { |x, y| "#{m} #{x.inspect}, #{y.inspect}: #{call.(m, x, y)}" } } +
                two.product(two, [1, nil, "a"]).map { |x| "s #{x.inspect}: #{call.(:s, *x)}" }
            end
            """
        );
        string[] Results() => Ruby.Eval("net_calls_compared.map(&:b).map { |x| x.unpack1('H*') }").As<string[]>();
        var reflected = Compiling(int.MaxValue, 0, Results);
        Assert.Equal(reflected, Compiling(1, 10_000, Results)); // some of them are compiled now
        Assert.Equal(reflected, Compiling(1, 10_000, Results)); // and all that can be
    }

    [Fact]
    public void KeepsWhatTheMethodsDo()
    {
        const string code = $$"""
            out = []
            c = DotNet::Boule::Tests::Counter.new
            12.times { |i| out << [c.add(i).equal?(c), c.add.count, c.count = i, c[i]] }
            d = DotNet::System::DateTime.new(2026, 1, 1)
            12.times { |i| out << [d.add_days(i).day, d.day, d.add_days(i / 2.0).hour] }
            12.times { |i| out << begin; c.fail; rescue => e; [e.class, e.message, e.backtrace.size]; end }
            12.times { |i| out << begin; c.back("raise IOError, 'x#{i}'"); rescue => e; [e.class, e.message]; end }
            12.times { |i| out << catch(:done) { $jump = proc { throw :done, i }; c.back("$jump.call"); :not_here } }
            12.times { out << begin; c.small(300); rescue => e; e.message; end }
            12.times { |i| out << begin; c.either(i.odd? ? nil : "s"); rescue => e; e.message; end }
            s = {{K}}::Point.new(1, 2)
            12.times { |i| s.move(i, 1); out << [s.x, s.y] }
            12.times { |i| out << {{K}}::Point.new(i, 2).sum }
            12.times { |i| out << c.pick(i.even? ? 1 : "a") << c.pick(i.even? ? 1.5 : nil) }
            12.times { |i| out << c.total(*Array.new(i % 4, 2)) << c.same(i) << c.same("x#{i}") << c.name(nil) }
            begin; raise DotNet::System::InvalidOperationException.new("b"); rescue => e; 12.times { out << e.get_base_exception.equal?(e) }; end
            out.inspect
            """;
        var reflected = Compiling(int.MaxValue, 0, () => Ruby.Eval(code).ToString());
        Assert.Contains("InvalidOperationException, \"broken\"", reflected);
        Assert.Equal(reflected, Compiling(2, 8, () => Ruby.Eval(code).ToString()));
        Assert.Equal(reflected, Compiling(2, 8, () => Ruby.Eval(code).ToString()));
    }

    [Fact]
    public void NeverPassesACharThatNobodyWrote() =>
        Compiling(3, 8, () =>
        {
            Ruby.Eval(
                $$"""
                k, s, stop = {{K}}.new, +"x", false
                other = Thread.new { until stop; s.replace("abcde"); s.replace("x"); s.replace(""); end }
                got = Array.new(100_000) { k.t(s) rescue $!.class }.uniq
                stop = true; other.join
                raise got.inspect unless (got - ["System.Char:x", ArgumentError]).empty?
                """
            );
            return 0;
        });

    [Fact]
    public void WorksInManyThreads() =>
        Compiling(3, 8, () =>
        {
            Ruby.Eval(
                $$"""
                values = [1, 300, 2**40, -3, 1.5, "a", "abc", nil, true, :sym]
                wanted = values.map { |v| {{K}}.new.b(v) }
                wrong = Array.new(4) { Thread.new { 3000.times.reject { |i| k = i % values.size; {{K}}.new.b(values[k]) == wanted[k] } } }.flat_map(&:value)
                raise wrong.first(5).inspect unless wrong.empty?
                """
            );
            return 0;
        });
}

/// <summary>Methods with many overloads, which say what they got.</summary>
public class Kinds
{
    static string Say<T>(T x, params object[] more) =>
        typeof(T) + ":" + string.Join(",", new object[] { x }.Concat(more).Select(v => v is IFormattable f and not Version ? f.ToString(v is double or float ? "R" : null, null) : v ?? "null"));

    public string A(int x) => Say(x);
    public string A(double x) => Say(x);
    public string A(string x) => Say(x);
    public string B(long x) => Say(x);
    public string B(double x) => Say(x);
    public string B(object x) => Say(x);
    public string C(byte x) => Say(x);
    public string C(int x) => Say(x);
    public string C(uint x) => Say(x);
    public string C(ulong x) => Say(x);
    public string D(float x) => Say(x);
    public string D(decimal x) => Say(x);
    public string E(double? x) => Say(x);
    public string E(int? x) => Say(x);
    public string E(bool? x) => Say(x);
    public string F(char x) => Say(x);
    public string F(string x) => Say(x);
    public string G(IEnumerable<char> x) => Say(x);
    public string G(IComparable x) => Say(x);
    public string H<T>(T x) => Say(x);
    public object I(object x) => x;
    public string J(RubyValue x) => Say(x.ClassName);
    public string J(short? x) => Say(x);
    public string K(DayOfWeek x) => Say(x);
    public string K(DayOfWeek? x) => Say(x);
    public string L(short x) => Say(x);
    public string L(ushort x) => Say(x);
    public string L(sbyte x) => Say(x);
    public string M(BigInteger x) => Say(x);
    public string M(int x) => Say(x);
    public string M(RubyString x) => Say(x.ToString());
    public string N(int x, int y = 3, string z = "z", bool on = true) => Say(x, y, z, on);
    public string N(string x, double y = 1.5) => Say(x, y);
    public long O(long x) => x;
    public ulong O(ulong x) => x;
    public float O(float x) => x;
    public char O(char x) => x;
    public string P(int x, long y) => Say(x, y);
    public string P(long x, int y) => Say(x, y);
    public string P(double x, double y) => Say(x, y);
    public string P(object x, object y) => Say(x, y);
    public string Q(string x, params object[] more) => Say(x, more);
    public string Q(string x, string y) => Say(x, y);
    public string Q(long x, params string[] more) => Say(x, more);
    public string R(IFormattable x, object y) => Say(x, y);
    public string R(byte x, short y) => Say(x, y);
    public string R(DayOfWeek x, float? y) => Say(x, y);
    public string S(int x, object y, string z) => Say(x, y, z);
    public string S(long x, string y, int? z) => Say(x, y, z);

    public string T(char x) => Say(x);
    public string U(char x) => Say(x);
    public string U(IComparable x) => Say(x);

    public struct Point(int x, int y)
    {
        public int X = x;
        public int Y { get; private set; } = y;

        public void Move(int x, int y) => (X, Y) = (X + x, Y + y);

        public readonly int Sum() => X + Y;
    }
}
