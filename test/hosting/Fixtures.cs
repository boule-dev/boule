namespace Boule.Tests;

/// <summary>What the tests hand to Ruby, or let Ruby find by name.</summary>
public class Counter(int start)
{
    public Counter()
        : this(0) { }

    public const int Limit = 100;
    public static int Created { get; set; }
    public int Count { get; set; } = start;
    public string Label = "none";

    public Counter Add(int n = 1)
    {
        Count += n;
        return this;
    }

    public string Pick(long n) => "long";

    public string Pick(double n) => "double";

    public string Pick(string s) => "string";

    public string Pick(object o) => "object";

    public string Either(string s) => "string";

    public string Either(Version v) => "version";

    public int Total(params int[] all) => all.Sum();

    public int Sum(List<int> all) => all.Sum();

    public bool Has(Dictionary<string, int> d, string key) => d.ContainsKey(key);

    public int this[int i]
    {
        get => Count * i;
        set => Count = value * i;
    }

    public string Name(RubyValue v) => v.ClassName;

    public string Send() => "sent";

    public T Same<T>(T x) => x;

    public byte Small(byte b) => b;

    public Task<int> Later() => new TaskCompletionSource<int>().Task;

    public Exception Thrown;

    public void Fail() => throw (Thrown = new InvalidOperationException("broken"));

    /// <summary>Calls back into Ruby.</summary>
    public RubyValue Back(string code) => RubyEngine.Shared.Eval(code);

    public class Part
    {
        public string Kind => "nested";
    }
}

public class SpecialCounter : Counter
{
    public string Pick(bool b) => "bool";
}

public class Lists
{
    public static string Kind(IEnumerable<string> x) => "enumerable";

    public static string Kind(string[] x) => "array";

    public static string Kind(List<string> x) => "list";

    public static string Loose(IEnumerable<string> x) => "enumerable";

    public static string Loose(List<string> x) => "list";
}

public class Parent
{
    public virtual Parent Who() => this;

    public string Hidden() => "parent";

    public string Hidden(int n) => "parent " + n;
}

public class Child : Parent
{
    public override Child Who() => this;

    public new string Hidden() => "child";
}

public struct Picky
{
    public Picky() => throw new InvalidOperationException("picky");
}

/// <summary>Never ends, and tells when it was disposed.</summary>
public class Endless : IEnumerable<int>
{
    public int Disposed;

    public IEnumerator<int> GetEnumerator()
    {
        try
        {
            for (int i = 0; ; i++)
                yield return i;
        }
        finally
        {
            Disposed++;
        }
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

public class Reuser
{
    static readonly InvalidOperationException shared = new("shared");

    public void Fail() => throw shared;
}

public class Renamed
{
    public string SayHello() => "hello";

    public string SayBye() => "bye";

    public static string MakeOne() => "one";
}

public abstract class Shape;

class Hidden
{
    public int Answer => 42;
}
