using System.Globalization;
using System.Text;

namespace Boule.Runtime;

/// <summary>
/// How CRuby changes the case of a Unicode character: .NET only knows the changes from one character to one other. What the rules here leave
/// out is in a table.
/// </summary>
static class CaseMapping
{
    // from Unicode's SpecialCasing.txt: characters that become several when they are changed to upper case
    const string Several = """
        df:53+53 149:2bc+4e 1f0:4a+30c 390:399+308+301 3b0:3a5+308+301 587:535+552 1e96:48+331 1e97:54+308 1e98:57+30a
        1e99:59+30a 1e9a:41+2be 1f50:3a5+313 1f52:3a5+313+300 1f54:3a5+313+301 1f56:3a5+313+342 1fb2:1fba+399 1fb3:391+399
        1fb4:386+399 1fb6:391+342 1fb7:391+342+399 1fbc:391+399 1fc2:1fca+399 1fc3:397+399 1fc4:389+399 1fc6:397+342
        1fc7:397+342+399 1fcc:397+399 1fd2:399+308+300 1fd3:399+308+301 1fd6:399+342 1fd7:399+308+342 1fe2:3a5+308+300
        1fe3:3a5+308+301 1fe4:3a1+313 1fe6:3a5+342 1fe7:3a5+308+342 1ff2:1ffa+399 1ff3:3a9+399 1ff4:38f+399 1ff6:3a9+342
        1ff7:3a9+342+399 1ffc:3a9+399 fb00:46+46 fb01:46+49 fb02:46+4c fb03:46+46+49 fb04:46+46+4c fb05:53+54 fb06:53+54
        fb13:544+546 fb14:544+535 fb15:544+53b fb16:54e+546 fb17:544+53d
        """;

    static readonly Dictionary<int, int[]> several = Several
        .Split((char[])null, StringSplitOptions.RemoveEmptyEntries)
        .Select(x => x.Split(':'))
        .ToDictionary(x => Convert.ToInt32(x[0], 16), x => Array.ConvertAll(x[1].Split('+'), y => Convert.ToInt32(y, 16)));

    /// <summary>The upper case of c if it is more than one character, or null.</summary>
    static int[] SeveralUpper(int c) =>
        c is < 0xDF or > 0xFB17 ? null
        // Greek letters with an iota below, which goes behind them
        : c is >= 0x1F80 and <= 0x1FAF ? [(c >= 0x1FA0 ? 0x1F68 : c >= 0x1F90 ? 0x1F28 : 0x1F08) + (c & 7), 0x399]
        : several.GetValueOrDefault(c);

    // letters of Unicode 17 that .NET does not know yet
    static bool IsNewLower(int c) => c is 0xA7CF or 0xA7D3 or 0xA7D5 or >= 0x16EBB and <= 0x16ED3;

    static bool IsNewUpper(int c) => c is 0xA7CE or 0xA7D2 or 0xA7D4 or >= 0x16EA0 and <= 0x16EB8;

    static int SimpleUpper(int c) =>
        c == 0x131 ? 'I'
        : c == 0x17F ? 'S'
        : IsNewLower(c) ? c - (c > 0xFFFF ? 0x1B : 1)
        : Rune.IsValid(c) ? Rune.ToUpperInvariant(new Rune(c)).Value
        : c;

    static int SimpleLower(int c) =>
        IsNewUpper(c) ? c + (c > 0xFFFF ? 0x1B : 1)
        : Rune.IsValid(c) ? Rune.ToLowerInvariant(new Rune(c)).Value
        : c;

    static bool IsTitle(int c) => c > 0x7F && Rune.IsValid(c) && Rune.GetUnicodeCategory(new Rune(c)) == UnicodeCategory.TitlecaseLetter;

    public static int[] Upper(int c) => SeveralUpper(c) ?? [SimpleUpper(c)];

    public static int[] Lower(int c) => c == 0x130 ? ['i', 0x307] : [SimpleLower(c)];

    /// <summary>As the first letter of a word</summary>
    public static int[] Title(int c)
    {
        switch (c)
        {
            case >= 0x1C4 and <= 0x1CC: // dž, lj, nj
                return [c - (c - 0x1C4) % 3 + 1];
            case >= 0x1F1 and <= 0x1F3: // dz
                return [0x1F2];
            case >= 0x10D0 and <= 0x10FF: // Georgian has capitals only for whole words
                return [c];
            case >= 0x1C90 and <= 0x1CBF:
                return [SimpleLower(c)];
            case 0x149:
                return Upper(c);
        }
        if (IsTitle(c))
            return [c];
        if (SeveralUpper(c) is not { } all)
            return [SimpleUpper(c)];
        if (SimpleUpper(c) is var one && one != c)
            return [one];
        // only the first is a capital; an iota becomes the mark below again
        return [all[0], .. all[1..].Select(x => x == 0x399 ? 0x345 : SimpleLower(x))];
    }

    /// <summary>For String#downcase(:fold), to compare without case</summary>
    public static int[] Fold(int c) =>
        c is 0xDF or 0x1E9E ? ['s', 's']
        : c == 0x131 ? [c]
        : c is >= 0x13A0 and <= 0x13FD or >= 0xAB70 and <= 0xABBF ? [SimpleUpper(c)] // the capitals of Cherokee are older
        : c == 0x130 ? Lower(c)
        : Array.ConvertAll(Upper(c), SimpleLower);

    public static int[] Swap(int c)
    {
        switch (c)
        {
            case 0x1C5:
                return ['d', 0x17D];
            case 0x1C8:
                return ['l', 'J'];
            case 0x1CB:
                return ['n', 'J'];
            case 0x1F2:
                return ['d', 'Z'];
        }
        if (IsTitle(c))
            return SeveralUpper(c) is { } all ? [SimpleLower(all[0]), .. all[1..]] : [c];
        var lower = Lower(c);
        return lower is [var one] && one == c ? Upper(c) : lower;
    }

    /// <summary>For the Turkic languages, with a dotted and a dotless i</summary>
    public static int[] Turkic(int c, bool up) =>
        c switch
        {
            'i' when up => [0x130],
            'I' when !up => [0x131],
            0x130 when !up => ['i'],
            _ => null,
        };
}
