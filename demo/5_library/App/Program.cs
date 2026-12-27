// C# using the Ruby project next door, like any other project.
var stock = new Dictionary<string, long> { ["Star of India"] = 563, ["Hope"] = 45, ["Boule"] = 200 };
foreach (string line in Gems.Heaviest(stock))
    Console.WriteLine(line);

// Ruby works on this very List: what reject!, map! and << do, C# sees
var names = new List<string> { "ruby", "", "opal" };
Gems.Tidy(names);
Console.WriteLine(string.Join(", ", names));

Console.WriteLine(Gems.Precious("Ruby"));

// The compiler checks the types from the RBS comments. Try it:
// Gems.Precious(42);
