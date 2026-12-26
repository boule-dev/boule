// LINQ and blocks as delegates in Ruby: dotnet run --project examples/linq -c Release
using Boule;

var ruby = RubyEngine.Shared;
ruby.SetGlobal(
    "$orders",
    new List<Shop.Order>
    {
        new("Ann", 120, new(2026, 3, 1)),
        new("Bob", 40, new(2026, 1, 15)),
        new("Ann", 300, new(2026, 2, 10)),
    }
);

ruby.Eval(
    """
    using DotNet::System::Linq::Enumerable      # `using System.Linq;` in C#

    large = $orders.where { |o| o.total > 100 }.order_by { |o| o.date }
    puts large.map { |o| "#{o.customer}: #{o.total}" }

    # Ruby's own methods go first: select is Ruby's and filters, Select is the one of LINQ
    puts $orders.select { |o| o.total < 100 }.size
    puts $orders.Select { |o| o.total * 2 }.to_a.inspect

    $orders.GroupBy { |o| o.customer }.each do |group|
      puts "#{group.key} #{group.sum { |o| o.total }}"
    end

    puts [5, 3, 8].where { |x, i| i > 0 }.to_a.inspect       # Arrays too, here with the position
    puts({ "pen" => 2, "ink" => 0 }.where { |name, n| n > 0 }.to_h)
    """
);

// what Ruby returns is typed, and runs when C# asks for the elements
IEnumerable<Shop.Order> anns = ruby.Eval<IEnumerable<Shop.Order>>(
    """
    using DotNet::System::Linq::Enumerable
    $orders.where { |o| o.customer == "Ann" }
    """
);
Console.WriteLine(anns.Sum(o => o.Total));

// a lambda is a delegate
var discount = ruby.Eval<Func<int, int>>("->(total) { total * 9 / 10 }");
Console.WriteLine(discount(120));

namespace Shop
{
    public record Order(string Customer, int Total, DateTime Date);
}
