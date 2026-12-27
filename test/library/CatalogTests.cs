using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace Boule.Tests;

/// <summary>C# using the Ruby project next door.</summary>
public class CatalogTests
{
    [Fact]
    public void CallsTypedMethods()
    {
        Assert.Equal("<pen>", Catalog.Describe(name: "pen"));
        Assert.Equal(20L, Catalog.Total(4));
        Assert.Equal(8L, Catalog.Total(price: 4, count: 2));
        Assert.Equal(4L, Catalog.Twice(2));
        Assert.Equal(3.0, Catalog.Twice(1.5));
        Assert.Null(Catalog.Same(null));
        Assert.True(Catalog.Same(true));
        Assert.True(Catalog.IsEmpty());
        Assert.Equal(1.5, Catalog.Half(3));
        Assert.Equal(5.0, Catalog.Tax.On(100));
        Assert.Equal(7L, Catalog.Catalog(@event: 7));
        RubyValue three = Catalog.Calculate("1 + 2");
        Assert.Equal(3, three.As<int>());
    }

    [Fact]
    public void PassesObjectsByReference()
    {
        var list = new List<int>();
        Assert.Same(list, Catalog.Keep(list).As<object>());
    }

    [Fact]
    public void PassesCollectionsByReference()
    {
        var words = new List<string> { "a" };
        Assert.Same(words, Catalog.AddWord(words));
        Assert.Equal(["a", "added"], words);
        var counts = new Dictionary<string, long> { ["x"] = 1 };
        Assert.Same(counts, Catalog.CountUp(counts));
        Assert.Equal(2, counts["x"]);
        // a Ruby Array, changed from here
        IList<IDictionary<string, IList<long?>>> nested = Catalog.Nested();
        Assert.Equal([1, null], nested[0]["a"]);
        nested[0]["a"].Add(3);
        nested[0]["b"] = [4];
        Assert.Equal([1, null, 3], Catalog.Nested()[0]["a"]);
        Assert.Equal([4], Catalog.Nested()[0]["b"]);
        Assert.Null(Catalog.Loose());
        Assert.Equal([1L, "k", null], Catalog.Loose(new Dictionary<object, object> { [1L] = 0, ["k"] = 0 }, [null]));
        Assert.Throws<InvalidCastException>(() => Catalog.WrongItems());
    }

    [Fact]
    public void SharesARubyStringButNotAString()
    {
        RubyString buffer = "start\n";
        Catalog.Log(buffer, "one");
        Catalog.Log(buffer, (RubyString)"two");
        Assert.Equal("start\none\ntwo\n", buffer.ToString());
        var e = Assert.Throws<RubyException>(() => Catalog.Log("start", "one"));
        Assert.True(e.IsA("FrozenError"));
        Assert.Contains("RubyString", e.Message);
        Assert.True(Catalog.FrozenText("a"));
        Assert.True(Catalog.FrozenText("a", 2));
        Assert.False(Catalog.FrozenText(buffer, 2));
        Assert.Null(Catalog.Same(null as string));
        Assert.Equal("Integer", Catalog.Number(1, "a"));
        Assert.True(Catalog.FrozenAny("a"));
        Assert.False(Catalog.FrozenAny(buffer));
        Assert.Equal(["a"], new[] { "a" }.Select(Catalog.Describe).Select(s => s.Trim('<', '>')));
    }

    [Fact]
    public void AParameterOfTypeRubyStringHasNoOverloadForString()
    {
        RubyString buffer = "a";
        RubyString same = Catalog.AddLine(buffer, " b");
        same.Append("!");
        Assert.Equal("afrozen  b!", buffer.ToString());
        Assert.Equal("afrozen  b!c", Catalog.AddLine(buffer, new RubyString("c")).ToString());
        Assert.Equal(
            ["RubyString,RubyString", "RubyString,String", "RubyString"],
            typeof(Catalog).GetMethods().Where(m => m.Name == "AddLine")
                .Select(m => string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)))
                .OrderByDescending(s => s.Contains(','))
                .ThenBy(s => s, StringComparer.Ordinal)
        );
    }

    [Fact]
    public void SharesTheStringsInAnArray()
    {
        IList<RubyString> lines = Catalog.Lines();
        lines[0].Append("!");
        lines.Add("c");
        Assert.Equal(["a!", "b", "c"], Catalog.Lines().Select(l => l.ToString()));
    }

    [Fact]
    public void PassesStringsAsSymbols()
    {
        Assert.Equal("none", Catalog.Color("red"));
        Assert.Equal("nil", Catalog.Color("red", null));
        Assert.Equal("x", Catalog.Color("red", "x"));
        Assert.Throws<RubyException>(() => Catalog.Color("blue"));
    }

    [Fact]
    public void RubySharesItsStringsThroughDotNet() =>
        Assert.Equal(
            "ab\n",
            RubyEngine.Shared.Eval<string>("s = +'a'; DotNet::Catalog.Log(s, 'b'); s")
        );

    [Fact]
    public void PassesNetTypes()
    {
        var saturday = new DateTime(2026, 12, 26, 14, 0, 0, DateTimeKind.Utc);
        DateTime next = Catalog.NextDay(saturday, DayOfWeek.Monday);
        Assert.Equal((new DateTime(2026, 12, 28, 14, 0, 0), DateTimeKind.Utc), (next, next.Kind));
        Assert.Equal(saturday.AddDays(7), Catalog.NextDay(saturday));
        DateTime? later = Catalog.YearLater(saturday);
        Assert.Equal(2027, later?.Year);
        Assert.Null(Catalog.YearLater(null));
        var builder = new System.Text.StringBuilder("a");
        Assert.Same(builder, Catalog.Append(builder, "b"));
        Assert.Equal("ab", builder.ToString());
        Assert.Single(typeof(Catalog).GetMethods(), m => m.Name == "Append"); // no RubyString for System.String
        Assert.Equal("wrong_date has to return DateTime, not \"2026-12-26\"", Assert.Throws<RubyException>(() => Catalog.WrongDate()).Message);
    }

    [Fact]
    public void NumbersKeepTheirNetType()
    {
        int nine = Catalog.Square(3);
        Assert.Equal(9, nine);
        Assert.Equal("square has to return Int32, not 4611686014132420609", Assert.Throws<RubyException>(() => Catalog.Square(int.MaxValue)).Message);
    }

    [Fact]
    public void PassesNetCollections()
    {
        var list = new List<int> { 1 };
        List<int> same = Catalog.AddCount(list, new Dictionary<string, DateTime?> { ["a"] = null, ["b"] = DateTime.Now });
        Assert.Same(list, same);
        Assert.Equal([1, 2], list);
        DateTime first = new(2026, 1, 1),
            second = new(2026, 1, 2);
        IList<DateTime> sorted = Catalog.Sorted([second, first]);
        Assert.Equal([first, second], sorted);
        byte[] reversed = Catalog.Reversed([1, 2]);
        Assert.Equal([2, 1], reversed);
        Assert.Equal(["k", null], Catalog.Pair(new KeyValuePair<string, string>("k", null)).Cast<object>());
        Assert.Equal([null, null], Catalog.Pair().Cast<object>());
    }

    [Fact]
    public void ReturnsLambdasAsDelegates()
    {
        Func<int, int> add = Catalog.Adder(3);
        Assert.Equal(7, add(4));
    }

    [Fact]
    public void SaysWhatMayBeNull()
    {
        var context = new NullabilityInfoContext();
        NullabilityInfo Returned(string name) => context.Create(typeof(Catalog).GetMethods().First(m => m.Name == name).ReturnParameter);
        Assert.Equal(NullabilityState.NotNull, Returned("AddWord").ReadState);
        Assert.Equal(NullabilityState.NotNull, Returned("AddWord").GenericTypeArguments[0].ReadState);
        Assert.Equal(NullabilityState.Nullable, Returned("Loose").ReadState);
        Assert.Equal(NullabilityState.Nullable, Returned("Loose").GenericTypeArguments[0].ReadState);
        var p = context.Create(typeof(Catalog).GetMethods().First(m => m.Name == "Loose" && m.GetParameters().Length == 2).GetParameters()[1]);
        Assert.Equal((NullabilityState.NotNull, NullabilityState.Nullable), (p.ReadState, p.GenericTypeArguments[0].ReadState));
    }

    [Fact]
    public void SaysWhatMayBeNullInNetTypes()
    {
        var context = new NullabilityInfoContext();
        var methods = typeof(Catalog).GetMethods();
        var pair = context.Create(methods.First(m => m.Name == "Pair" && m.GetParameters().Length == 1).GetParameters()[0]);
        Assert.Equal(
            (NullabilityState.Nullable, NullabilityState.NotNull, NullabilityState.Nullable),
            (pair.ReadState, pair.GenericTypeArguments[0].ReadState, pair.GenericTypeArguments[1].ReadState)
        );
        // what the C# compiler writes: 0 for a generic struct, then its arguments
        var marked = methods.First(m => m.Name == "Pair" && m.GetParameters().Length == 1)
            .GetParameters()[0].GetCustomAttributesData().Single(a => a.AttributeType.Name == "NullableAttribute");
        var bytes = (IEnumerable<CustomAttributeTypedArgument>)marked.ConstructorArguments[0].Value;
        Assert.Equal([(byte)0, (byte)1, (byte)2], bytes.Select(b => (byte)b.Value));
        Assert.Equal(NullabilityState.NotNull, context.Create(methods.First(m => m.Name == "Append").ReturnParameter).ReadState);
    }

    [Fact]
    public void LoadsEachFileOnceUnderItsOwnPath()
    {
        Assert.Equal(1, Catalog.TaxLoads());
        Assert.Equal("/_/Catalog/catalog.rb", Catalog.File());
    }

    [Fact]
    public void ReportsRubyErrors()
    {
        var e = Assert.Throws<RubyException>(Catalog.Fail);
        Assert.True(e.IsA("ArgumentError"));
        Assert.StartsWith("/_/Catalog/catalog.rb:31:", e.RubyBacktrace[0]);
        Assert.True(Assert.Throws<RubyException>(() => Catalog.Wrong()).IsA("TypeError"));
    }

    [Fact]
    public void PicksUpRedefinedMethods()
    {
        Catalog.IsEmpty();
        RubyEngine.Shared.Eval("module Catalog; def self.half(x) = x * 0.5 + 0; end");
        Assert.Equal(1.5, Catalog.Half(3));
    }

    [Fact]
    public void ExportsOnlyPublicMethodsWithTypes()
    {
        var names = typeof(Catalog).GetMethods(BindingFlags.Static | BindingFlags.Public).Select(m => m.Name).ToList();
        Assert.DoesNotContain("UntypedMethod", names);
        Assert.DoesNotContain("Skipped", names);
        Assert.DoesNotContain("Hidden", names);
    }

    [Fact]
    public void HasTheVersionOfItsProject()
    {
        var assembly = typeof(Catalog).Assembly;
        Assert.Equal(new Version(1, 2, 3, 0), assembly.GetName().Version);
        Assert.Equal("1.2.3", assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion.Split('+')[0]);
        Assert.Equal("1.2.3.0", FileVersionInfo.GetVersionInfo(assembly.Location).FileVersion);
    }
}
