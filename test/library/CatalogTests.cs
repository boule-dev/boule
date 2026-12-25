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
        Assert.StartsWith("/_/Catalog/catalog.rb:29:", e.RubyBacktrace[0]);
        Assert.Contains("Catalog.wrong should return", Assert.Throws<InvalidCastException>(() => Catalog.Wrong()).Message);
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
