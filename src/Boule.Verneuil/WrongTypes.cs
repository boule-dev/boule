using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// Gems whose methods do not check their RBS types, whatever the options say. All other gems are checked, so this is only for one that does not do its work with the
/// checks because its types are wrong. Take it out once a version corrects them.
/// </summary>
static class WrongTypes
{
    static readonly string[] gems =
    [
        // Seen in 2.3.0: for a program with a syntax error, any node can have an ErrorRecoveryNode below it, which the types of the nodes leave out, so rubocop
        // does not get the errors. And irb gives a visitor's method a node of another class, which works, but does not fit its type.
        "prism",
    ];

    public static bool AreIn(string gem) => gems.Contains(gem);

    public static bool AreInGemOf(string file)
    {
        foreach (var gem in gems)
            if (file.Contains(gem, StringComparison.Ordinal) && GemDirectories.NameOf(file) == gem)
                return true;
        return false;
    }
}
