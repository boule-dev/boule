// string and RubyString: dotnet run --project examples/strings/App
using Boule;

// a string goes in, a string comes back
string title = Journal.Title("a day in december");
Console.WriteLine(title);

// a RubyString is one text for both languages
RubyString page = Journal.Open("monday notes");
Journal.Write(page, "from Ruby");
page.Append("- from C#\n");
Journal.Write(page, "from Ruby again");
Console.Write(page);

// the same method, called with a string and with a RubyString
string calm = "hello";
Console.WriteLine($"{Journal.Shout(calm)} {calm}");
RubyString shared = "hello";
Console.WriteLine($"{Journal.Shout(shared)} {shared}");
