using Xunit;

namespace Boule.Tests;

/// <summary>A string is a frozen String in Ruby, a RubyString one that both sides change.</summary>
public class StringTests
{
    static readonly RubyEngine Ruby = RubyEngine.Shared;

    public static class Net
    {
        public static string Which(string s) => "string";

        public static string Which(RubyString s) => "RubyString";

        public static RubyString Extend(RubyString s) => s.Append("!");
    }

    public interface IText
    {
        void Upcase(RubyString s);
        RubyString Itself(RubyString s);
    }

    public class Cut
    {
        public override string ToString() => "🐁🐁"[1..3];
    }

    /// <summary>The middle of two emoji looks like a name in another encoding (NameText), but must not become one.</summary>
    [Theory]
    [InlineData("😀😀")]
    [InlineData("🐁🐁")]
    public void ACutNetStringLosesOnlyTheCutCharacters(string emoji)
    {
        Assert.Equal("[#<Encoding:UTF-8>, [65533, 65533, 233]]", Ruby.Eval("->(s) { [s.encoding, s.codepoints].inspect }").Call<string>("call", emoji[1..3] + "é"));
        Assert.Equal("[65533, 65533]", Ruby.Eval("->(s) { s.to_s.codepoints.inspect }").Call<string>("call", new Cut()));
        Assert.Equal("[65533, 65533]", Ruby.Eval("->(s) { s.inspect[/: (.*)>/, 1].codepoints.inspect }").Call<string>("call", new Cut()));
        Assert.Equal("[65533, 65533]", Ruby.Eval("->(s) { s.message.codepoints.inspect }").Call<string>("call", new Exception(emoji[1..3])));
    }

    /// <summary>DLLs have the numbers in them, so this test must not be changed for another encoding.</summary>
    [Fact]
    public void TheNumbersOfEncodingsInNamesStay()
    {
        Ruby.Eval("nil");
        var numbered = Boule.Runtime.NameText.Encodings;
        Assert.Equal(["ASCII-8BIT", "UTF-8", "US-ASCII"], numbered[..3]);
        Assert.Equal(("ISO-8859-1", "Shift_JIS", "SJIS-SoftBank"), (numbered[22], numbered[39], numbered[102]));
        Assert.Equal("963B0519C4BA2DB3", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(string.Join(' ', numbered[..103]))))[..16]);
        // a new encoding goes at the end of the list
        Assert.Equal(Boule.Runtime.REnc.All.Select(e => e.Name).Order(), numbered.Order());
    }

    [Fact]
    public void ANetStringIsFrozen()
    {
        Ruby.Eval("def string_info(s) = [s.class, s.frozen?, (+s).frozen?, s.dup << 'x', s == 'a', { s => 1 }['a']].inspect");
        Assert.Equal("[String, true, false, \"ax\", true, 1]", Ruby.Call<string>("string_info", "a"));
        Assert.Equal("[String, true, false, \"ax\", true, 1]", Ruby.Call<string>("string_info", 'a'));
        Ruby.Eval("def string_change(s) = s << 'x'");
        var e = Assert.Throws<RubyException>(() => Ruby.Call("string_change", "a"));
        Assert.True(e.IsA("FrozenError"));
        Assert.StartsWith("can't modify frozen String: \"a\" (a .NET string", e.Message);
        // other frozen Strings have Ruby's message
        e = Assert.Throws<RubyException>(() => Ruby.Eval("string_change('a'.freeze)"));
        Assert.Equal("can't modify frozen String: \"a\"", e.Message);
    }

    [Fact]
    public void ARubyStringIsTheSameObjectOnBothSides()
    {
        RubyString s = "é";
        Ruby.SetGlobal("$shared", s);
        Ruby.Eval("$shared << 'b'");
        Assert.Equal("éb", s.ToString());
        s.Append("ü").Append(s).Append((string)null);
        Assert.Equal("ébüébü", Ruby.Eval<string>("$shared"));
        Assert.Equal(6, Ruby.Eval<int>("$shared.size"));
        s.AsValue().Call("replace", "c");
        Assert.Equal("c", $"{s}");
        Ruby.GetGlobal("$shared").As<RubyString>().Append("d");
        Assert.Equal("cd", s.ToString());
        Assert.True(Ruby.Eval<bool>("$shared.equal?($shared.itself)"));
        Ruby.SetGlobal("$again", Ruby.GetGlobal("$shared").As<RubyString>());
        Assert.True(Ruby.Eval<bool>("$shared.equal?($again)"));
    }

    [Fact]
    public void AnObjectIsTheRubyStringThatNetPassed()
    {
        RubyString s = "a";
        Ruby.SetGlobal("$held", s);
        Assert.Same(s, Ruby.Eval<object>("$held"));
        Assert.Same(s, Ruby.Eval<RubyString>("$held"));
        Assert.Equal("a", Ruby.Eval<string>("$held"));
        Assert.Equal("a", Ruby.Eval<IEnumerable<char>>("$held"));
        Assert.Equal("a", Assert.IsType<string>(Ruby.Eval<object>("$held.dup")));
    }

    [Fact]
    public void AFrozenRubyStringStaysAsItIs()
    {
        var s = Ruby.Eval<RubyString>("'a'.freeze");
        Assert.True(s.IsFrozen);
        Assert.True(Assert.Throws<RubyException>(() => s.Append("b")).IsA("FrozenError"));
        Assert.Equal("a", s.ToString());
        Assert.Null(Ruby.Eval<RubyString>("nil"));
        Assert.Throws<InvalidCastException>(() => Ruby.Eval<RubyString>(":a"));
    }

    [Fact]
    public void ComparesTheText()
    {
        RubyString a = "a", none = null;
        string text = null;
        Assert.True(a == "a" && a != "b" && a != none && none == null && null != a);
        Assert.Null((RubyString)text);
        Assert.Equal(a, Ruby.Eval<RubyString>("+'a'"));
        Assert.Equal(a.GetHashCode(), Ruby.Eval<RubyString>("'a'.encode('US-ASCII')").GetHashCode());
        Assert.False(a.Equals("a" as object));
        Assert.Throws<ArgumentNullException>(() => new RubyString((string)null));
        Assert.Equal("", new RubyString().ToString());
    }

    [Fact]
    public void RubyPassesItsStringsByReference()
    {
        Ruby.Eval("NetStrings = DotNet::Boule::Tests::StringTests::Net");
        Assert.Equal("RubyString", Ruby.Eval<string>("NetStrings.Which('a')"));
        Assert.Equal("string", Ruby.Eval<string>("NetStrings.Which(:a)"));
        Assert.Equal("a!", Ruby.Eval<string>("s = +'a'; raise unless NetStrings.Extend(s).equal?(s); s"));
        Assert.True(Assert.Throws<RubyException>(() => Ruby.Eval("NetStrings.Extend('a'.freeze)")).IsA("FrozenError"));
    }

    [Fact]
    public void BoundInterfacesShareIt()
    {
        var text = Ruby.Eval("o = Object.new; def o.upcase(s) = s.upcase!; def o.itself(s) = s; o").Bind<IText>();
        RubyString s = "a";
        text.Upcase(s);
        text.Itself(s).Append("b");
        Assert.Equal("Ab", s.ToString());
    }

    [Fact]
    public void ThreadsShareIt()
    {
        Ruby.Eval("def add_text(s) = s << 'ab'; def text_twice(s) = \"#{s}#{s}\"");
        var s = new RubyString();
        Parallel.For(0, 20_000, i =>
        {
            if (i % 2 == 0)
                s.Append("ab");
            else
                Ruby.Call("add_text", s);
            if (i % 100 == 0)
                Assert.DoesNotContain("aa", s.ToString());
        });
        Assert.Equal(string.Concat(Enumerable.Repeat("ab", 20_000)), s.ToString());
        Assert.Equal(80_000, Ruby.Call<string>("text_twice", s).Length);
    }
}
