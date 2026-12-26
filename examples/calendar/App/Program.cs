// Ruby methods that take and return .NET types. Run with: dotnet run --project examples/calendar/App
using Model;

DateTime saturday = new(2026, 12, 26, 9, 0, 0);
DateTime monday = Calendar.NextDay(saturday, DayOfWeek.Monday);
Console.WriteLine($"{monday:yyyy-MM-dd HH:mm}, a week later {Calendar.NextDay(saturday):yyyy-MM-dd}");

Event talk = new("Talk", monday, TimeSpan.FromMinutes(45));
Event later = Calendar.Postpone(talk, TimeSpan.FromHours(2));
Console.WriteLine($"{later.Title} at {later.Start:HH:mm}");

List<Event> events = [talk, new("Break", monday, TimeSpan.FromMinutes(10)), new("Workshop", monday, TimeSpan.FromHours(3))];
Calendar.DropShort(events);
Console.WriteLine(string.Join(", ", events.Select(e => e.Title)));
Console.WriteLine($"Longest: {Calendar.Longest(events)?.Title}, of none: {Calendar.Longest([])?.Title ?? "null"}");
