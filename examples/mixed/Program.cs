// Ruby and C# in one project. Run with: dotnet run --project examples/mixed

Console.WriteLine(Discount.For(12_000));

public static class Money
{
    public static string Format(long cents) => $"{cents / 100m:0.00} EUR";
}
