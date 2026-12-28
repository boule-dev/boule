using System.IO.Compression;
using System.Text;

namespace Boule.Loupe;

/// <summary>The character sets behind \p{...}, [[:...:]], \w and so on. tools/generate-unicode-properties.rb describes the file.</summary>
static class UnicodeProperties
{
    // the numbers that Onigmo gives the POSIX brackets, whose [[:punct:]] is not \p{Punct}
    const int Punct = 8,
        WordSet = 12;

    static readonly Dictionary<string, int> numbers = [];
    static readonly byte[] data;
    static readonly int[] starts;
    static readonly CSet[] sets;

    static UnicodeProperties()
    {
        using var file = typeof(UnicodeProperties).Assembly.GetManifestResourceStream("UnicodeProperties.bin");
        using var text = new DeflateStream(file, CompressionMode.Decompress);
        var all = new MemoryStream();
        text.CopyTo(all);
        data = all.ToArray();
        int p = 0,
            count = 0;
        for (int end; (end = Array.IndexOf(data, (byte)'\n', p)) > p; p = end + 1)
        {
            var line = Encoding.ASCII.GetString(data, p, end - p);
            int space = line.LastIndexOf(' ');
            int number = int.Parse(line.AsSpan(space + 1));
            numbers[line[..space]] = number;
            count = Math.Max(count, number + 1);
        }
        p++;
        starts = new int[count];
        sets = new CSet[count];
        for (int i = 0; i < count; i++)
        {
            starts[i] = p;
            for (int n = 2 * Integer(ref p); n > 0; n--)
                Integer(ref p);
        }
    }

    static int Integer(ref int p)
    {
        int n = 0;
        for (int shift = 0; ; shift += 7)
        {
            byte b = data[p++];
            n |= (b & 127) << shift;
            if (b < 128)
                return n;
        }
    }

    static CSet At(int number)
    {
        if (sets[number] is { } known)
            return known;
        int p = starts[number];
        var ranges = new (int, int)[Integer(ref p)];
        int end = 0;
        for (int i = 0; i < ranges.Length; i++)
        {
            int from = end + Integer(ref p);
            end = from + Integer(ref p);
            ranges[i] = (from, end);
        }
        return sets[number] = CSet.Of(ranges);
    }

    public static CSet Word => At(WordSet);

    public static CSet Ascii => field ??= Find("ascii");

    /// <summary>Case, spaces, hyphens and underscores do not matter. Null for a name that does not exist.</summary>
    public static CSet Find(string name)
    {
        var plain = string.Concat(name.Where(c => c is not (' ' or '-' or '_'))).ToLowerInvariant();
        return numbers.TryGetValue(plain, out int number) ? At(number) : null;
    }

    /// <summary>What [[:name:]] stands for; here the name has to be exact.</summary>
    public static CSet Bracket(string name) =>
        name switch
        {
            "punct" => At(Punct),
            "alpha" or "digit" or "alnum" or "upper" or "lower" or "space" or "blank" or "cntrl" or "xdigit" or "graph" or "print" or "word"
                or "ascii" => Find(name),
            _ => null,
        };
}
