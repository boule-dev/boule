// C# using the Ruby project next door, like any other project.

// Ruby works on this very List: what reject!, map! and << do, C# sees
var names = new List<string> { "ruby", "", "opal" };
Jewels.Tidy(names);
Console.WriteLine(string.Join(", ", names));

Console.WriteLine(Jewels.Precious("Ruby"));

// The Ruby gem kramdown makes this HTML. It is in Jewels.dll: no Ruby and no gems needed where this runs
var stock = new Dictionary<string, long> { ["Hope"] = 45, ["Star of India"] = 563, ["Boule"] = 200 };
Console.WriteLine(Jewels.Catalogue(stock));

// The compiler checks the types from the RBS comments. Try it:
// Jewels.Precious(42);
