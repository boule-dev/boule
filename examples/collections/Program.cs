// Ruby and C# working on the same lists and dictionaries: dotnet run --project examples/collections -c Release
using Boule;

var ruby = RubyEngine.Shared;
ruby.Eval(
    """
    def restock(stock, orders)
      orders.reject! { |name| !stock.key?(name) }   # nobody sells these
      orders.each { |name| stock[name] += 10 }
      stock.delete_if { |_, count| count.zero? }
      stock.sum { |_, count| count }
    end

    def kind(x)
      case x
      when Array then "an Array of #{x.size}"
      when Hash then "a Hash with #{x.keys.join(", ")}"
      end
    end

    def queue = @queue ||= ["wash", "dry"]
    """
);

// a List is an Array in Ruby, a Dictionary a Hash; what Ruby changes, C# sees
var stock = new Dictionary<string, int> { ["pen"] = 3, ["ink"] = 0, ["cap"] = 0 };
var orders = new List<string> { "pen", "hat", "ink" };
Console.WriteLine(ruby.Call<int>("restock", stock, orders));
Console.WriteLine(string.Join(", ", stock));
Console.WriteLine(string.Join(", ", orders));
Console.WriteLine($"{ruby.Call<string>("kind", orders)}, {ruby.Call<string>("kind", stock)}");

// the other way round: as an IList, a Ruby Array is not copied
var queue = ruby.Call<IList<string>>("queue");
queue.Add("fold");
Console.WriteLine(ruby.Eval<string>("queue.inspect"));
ruby.Eval("queue.shift");
Console.WriteLine(queue[0]);

// a List is a copy
var copy = ruby.Call<List<string>>("queue");
copy.Clear();
Console.WriteLine(queue.Count);

// Ruby can only store what fits the type
try
{
    ruby.Call("restock", new Dictionary<string, int> { ["pen"] = int.MaxValue }, new List<string> { "pen" });
}
catch (RubyException e)
{
    Console.WriteLine($"{e.ClassName}: {e.Message}");
}
