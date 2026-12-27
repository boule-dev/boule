// Menu.dll contains the Ruby gem that it uses. Ruby or gems need not be installed where this runs.
foreach (var line in Menu.Lines())
    Console.WriteLine(line);
Console.WriteLine($"dishes {Menu.Version()}");
