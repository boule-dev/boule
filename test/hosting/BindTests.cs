using Xunit;

namespace Boule.Tests;

public interface INamed
{
    string FullName { get; set; }
}

public interface ICart : INamed
{
    int AddItem(string name, int count = 1);
    int Total(params int[] prices);
    bool IsEmpty { get; }
    bool Includes(string name);
    string this[int index] { get; set; }

    [RubyName("clear!")]
    void Clear();
    RubyValue Items { get; }
    int? Nothing();
}

public interface IGreeter
{
    string Greet(string name);
}

public class BindTests
{
    static readonly RubyEngine Ruby = RubyEngine.Shared;

    static ICart Cart()
    {
        Ruby.Eval(
            """
            class BoundCart
              attr_accessor :full_name
              attr_reader :items
              def initialize = @items = []
              def add_item(name, count) = (@items.concat([name] * count)).size
              def total(*prices) = prices.sum
              def empty? = @items.empty?
              def includes?(name) = @items.include?(name)
              def [](i) = @items[i]
              def []=(i, x)
                @items[i] = x
              end
              def clear! = @items.clear
              def nothing = nil
              def to_s = "cart"
              def same?(o) = equal?(o)
            end
            """
        );
        return Ruby.Eval("BoundCart.new").Bind<ICart>();
    }

    [Fact]
    public void MapsMembers()
    {
        var c = Cart();
        Assert.True(c.IsEmpty);
        Assert.Equal(1, c.AddItem("a"));
        Assert.Equal(3, c.AddItem("b", 2));
        Assert.False(c.IsEmpty);
        Assert.True(c.Includes("b"));
        c[0] = "z";
        Assert.Equal("z", c[0]);
        c.FullName = "Ada";
        Assert.Equal("Ada", c.FullName);
        Assert.Equal(6, c.Total(1, 2, 3));
        Assert.Equal(0, c.Total());
        Assert.Null(c.Nothing());
        Assert.Equal(3, c.Items.Call<int>("size"));
        c.Clear();
        Assert.True(c.IsEmpty);
        Assert.Equal("cart", c.ToString());
    }

    [Fact]
    public void PassesBackAsTheRubyObject()
    {
        var o = Ruby.Eval("$bound = 'x'.dup; def $bound.greet(o) = equal?(o).to_s; $bound");
        var g = o.Bind<IGreeter>();
        Assert.Equal("true", o.Call<string>("greet", g));
    }

    public interface ITwo
    {
        int Two(int a, int b, int c);
    }

    [Fact]
    public void ReportsTooManyArguments() =>
        Assert.Contains(
            "different number",
            Assert
                .Throws<MissingMethodException>(() =>
                    Ruby.Eval("Class.new { def two(a, b = 1) = a + b }.new").Bind<ITwo>()
                )
                .Message
        );

    [Fact]
    public void BindsTopLevelMethodsAndFollowsRedefinition()
    {
        Ruby.Eval("def greet(name) = \"Hello, #{name}\"");
        var g = Ruby.Bind<IGreeter>();
        Assert.Equal("Hello, bob", g.Greet("bob"));
        Ruby.Eval("def greet(name) = \"Bye, #{name}\"");
        Assert.Equal("Bye, bob", g.Greet("bob"));
        Ruby.Eval("def greet(name) = raise(ArgumentError, 'no')");
        Assert.Equal("ArgumentError", Assert.Throws<RubyException>(() => g.Greet("bob")).ClassName);
        Ruby.Eval("def greet(name) = 42");
        Assert.Contains("Ruby returned Integer", Assert.Throws<InvalidCastException>(() => g.Greet("bob")).Message);
    }

    [Theory]
    [InlineData("Object.new", "no Ruby method greet or Greet")]
    [InlineData("Class.new { def greet = 1 }.new", "different number of arguments")]
    [InlineData("Class.new { def greet(a, b, c = 1) = 1 }.new", "different number of arguments")]
    [InlineData("Class.new { def greet(a:) = 1 }.new", "requires keyword arguments")]
    [InlineData("Class.new { def greet(a, b:) = 1 }.new", "requires keyword arguments")]
    [InlineData("Class.new { define_method(:greet) { |a, b, c = 1| 1 } }.new", "different number of arguments")]
    [InlineData("Class.new { private def greet(a) = 1 }.new", "no Ruby method")]
    public void ReportsMisfitsAtOnce(string code, string message) =>
        Assert.Contains(
            message,
            Assert.Throws<MissingMethodException>(() => Ruby.Eval(code).Bind<IGreeter>()).Message
        );

    [Theory]
    [InlineData("Class.new { def greet(a, b = 1) = 'ok' }.new")]
    [InlineData("Class.new { def greet(*) = 'ok' }.new")]
    [InlineData("Class.new { def greet(a, b: 1) = 'ok' }.new")]
    [InlineData("Class.new { def greet(a = 1, **k) = 'ok' }.new")]
    [InlineData("Class.new { def greet(...) = 'ok' }.new")]
    [InlineData("Class.new { attr_accessor :x; def method_missing(n, *a) = 'ok'; def respond_to_missing?(*) = true }.new")]
    public void AcceptsWhatFits(string code) =>
        Assert.Equal("ok", Ruby.Eval(code).Bind<IGreeter>().Greet("x"));

    public interface IAsync
    {
        Task<int> Later();
    }

    public interface IGeneric
    {
        T Same<T>(T x);
    }

    public interface IEvents
    {
        event Action Changed;
    }

    interface IHidden
    {
        int Size { get; }
    }

    [Fact]
    public void RefusesWhatItCannotDo()
    {
        var o = Ruby.Eval("[1, 2]");
        Assert.Throws<NotSupportedException>(() => o.Bind<IAsync>());
        Assert.Throws<NotSupportedException>(() => o.Bind<IGeneric>());
        Assert.Throws<NotSupportedException>(() => o.Bind<IEvents>());
        Assert.Throws<ArgumentException>(() => o.Bind<Counter>());
        Assert.Equal(2, o.Bind<IHidden>().Size);
    }
}
