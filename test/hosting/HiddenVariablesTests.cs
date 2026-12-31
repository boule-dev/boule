using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Boule.Runtime;
using Xunit;

namespace Boule.Tests;

/// <summary>RT.ownVariables has to have every instance variable beginning with @__ that Boule itself uses, or programs would see it.</summary>
public class HiddenVariablesTests
{
    static string Root([CallerFilePath] string here = null) => Path.GetFullPath(Path.Combine(here, "../../.."));

    [Fact]
    public void AllAreListed()
    {
        var files = Directory
            .EnumerateFiles(Path.Combine(Root(), "src"), "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".rb" or ".cs" && !Regex.IsMatch(f, @"[\\/](bin|obj|bundled)[\\/]"));
        var used = files.SelectMany(f => Regex.Matches(File.ReadAllText(f), "(?<!@)@__[A-Za-z0-9_]+").Select(m => m.Value)).ToHashSet();
        Assert.NotEmpty(used);
        var listed = typeof(RT).GetMethod("IsOwnVariable", BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<Func<string, bool>>();
        Assert.Empty(used.Where(n => !listed(n)));
    }
}
