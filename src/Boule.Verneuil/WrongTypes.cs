using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// Types in gems that are known to be wrong. A gem that does not do its work because of them either gets the right ones for these methods, while everything else in it is
/// checked, or if they are too many, its methods do not check any, whatever the options say. All other gems are checked.
/// </summary>
static class WrongTypes
{
    static readonly string[] gems =
    [
        // Seen in 2.3.0: for a program with a syntax error, any node can have an ErrorRecoveryNode below it, which the types of the nodes leave out, so rubocop
        // does not get the errors. And irb gives a visitor's method a node of another class, which works, but does not fit its type.
        "prism",
    ];

    /// <param name="Wrong">The whole line behind the #. If a version of the gem has another one, that counts.</param>
    readonly record struct Correction(string Gem, string Method, string Wrong, string Right);

    static readonly Correction[] corrections =
    [
        // All versions from 2.7.3, the first with types that Boule reads, to 2.8.4. The right ones are those of https://github.com/fxn/zeitwerk/pull/347, which comes after 2.8.4. Rails needs `actual_roots` to start.
        new("zeitwerk", "actual_roots", ": () -> Array[String]", ": () -> Hash[String, Module]"),
        new("zeitwerk", "require", ": (String) -> bool", ": (String | Pathname) -> bool"),
        new("zeitwerk", "registered?", ": (String) -> Zeitwerk::Loader?", ": (String | Pathname) -> Zeitwerk::Loader?"),
        new("zeitwerk", "run_on_unload_callbacks", ": (String, top, String) -> void", ": (Zeitwerk::Cref, top, String) -> void"),
        new("zeitwerk", "expand_paths", ": (String | Pathname | Array[String | Pathname]) -> Array[String]", ": (Array[String | Pathname | Array[String | Pathname]]) -> Array[String]"),
        new("zeitwerk", "expand_glob_patterns", ": (Array[String]) -> Array[String]", ": (Array[String] | Set[String]) -> Array[String]"),
        new("zeitwerk", "relevant_dir_entries", ": (String) -> [[String, String, Symbol]]", ": (String) -> Array[[String, String, Symbol]]"),
    ];

    /// <summary>What replaces an annotation of a method in this gem, null if nothing in the gem has to be replaced.</summary>
    public static Func<string, string, string> CorrectionsFor(string gem) =>
        !corrections.Any(c => c.Gem == gem) ? null
        : (method, text) => corrections.FirstOrDefault(c => c.Gem == gem && c.Method == method && c.Wrong == text.TrimEnd()).Right ?? text;

    /// <summary>The same for the gem that a file is in.</summary>
    public static Func<string, string, string> CorrectionsIn(string file) =>
        corrections.Any(c => file.Contains(c.Gem, StringComparison.Ordinal)) && GemDirectories.NameOf(file) is { } gem ? CorrectionsFor(gem) : null;

    public static bool AreIn(string gem) => gems.Contains(gem);

    public static bool AreInGemOf(string file)
    {
        foreach (var gem in gems)
            if (file.Contains(gem, StringComparison.Ordinal) && GemDirectories.NameOf(file) == gem)
                return true;
        return false;
    }
}
