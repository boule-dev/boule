// Ruby inside a C# program: dotnet run --project examples/embedding -c Release
using Boule;

var ruby = RubyEngine.Shared;

// run code, take a value back
Console.WriteLine(ruby.Eval<long>("(1..10).sum"));

// define a method once, call it with C# values
ruby.Eval(
    """
    def discount(order, percent)
      raise ArgumentError, "percent must be positive" unless percent.positive?
      order.total -= order.total * percent / 100
      "#{order.customer} pays #{order.total}"
    end
    """
);
var order = new Order { Customer = "Ada", Total = 200 };
Console.WriteLine(ruby.Call<string>("discount", order, 10));
Console.WriteLine(order.Total);

// the same method through a C# interface
var shop = ruby.Bind<IShop>();
Console.WriteLine(shop.Discount(order, 50));

// a Ruby exception
try
{
    ruby.Call("discount", order, -1);
}
catch (RubyException e) when (e.IsA("ArgumentError"))
{
    Console.WriteLine($"{e.ClassName}: {e.Message} at {e.RubyBacktrace[0]}");
}

public interface IShop
{
    string Discount(Order order, int percent);
}

public class Order
{
    public string Customer { get; set; }
    public double Total { get; set; }
}
