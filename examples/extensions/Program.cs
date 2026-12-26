// C# extension methods in Ruby: dotnet run --project examples/extensions -c Release
using System.Collections;
using Boule;

var ruby = RubyEngine.Shared;
var prices = new List<int> { 30, 10, 20 };
ruby.SetGlobal("$prices", prices);

ruby.Eval(
    """
    puts $prices.respond_to?(:second)       # not before the using

    using DotNet::Shop::ListExtensions      # C# names the namespace, Ruby the class

    puts $prices.second                     # a List<int>
    puts [1, 2, 3].second                   # a Ruby Array
    puts "ruby".shout, "ruby".shout(3)

    $prices.raise_all(5)                    # changes the C# list
    puts $prices.first, $prices.First       # Ruby's own method wins, the extension has the .NET name
    """
);
Console.WriteLine(string.Join(", ", prices));

namespace Shop
{
    public static class ListExtensions
    {
        public static object Second(this IList list) => list[1];

        public static string First(this IList list) => $"the first of {list.Count}";

        public static void RaiseAll(this IList<int> prices, int by)
        {
            for (int i = 0; i < prices.Count; i++)
                prices[i] += by;
        }

        public static string Shout(this string text, int times = 1) =>
            text.ToUpper() + new string('!', times);
    }
}
