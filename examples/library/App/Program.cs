// Calls a Ruby project like any other referenced project. Run with: dotnet run --project examples/library/App

string s = Greeter.Greet("Bob");
Console.WriteLine(s);
Console.WriteLine($"Open now: {Greeter.Open(DateTime.Now.Hour)}, at noon: {Greeter.Open()}");
