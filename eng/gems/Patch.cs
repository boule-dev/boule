using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// Applies what `diff -u` writes. The lines have to be exactly where the patch says: after an update somebody should look at the change again.
/// </summary>
static class Patch
{
    public static void Apply(string patch, IDictionary<string, byte[]> files, string directory, string gem)
    {
        string file = null;
        List<string> lines = null; // of the file, changed up to here
        int shift = 0; // how many lines longer it is by now
        var input = patch.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        for (int i = 0; i < input.Length;)
        {
            if (input[i].StartsWith("--- a/"))
            {
                Save();
                file = directory + input[i][6..];
                if (!files.TryGetValue(file, out var bytes))
                    throw new BadGemException($"{gem} has no {file}, which its patch changes");
                lines = [.. Encoding.UTF8.GetString(bytes).Split('\n')];
                shift = 0;
                i += 2; // the name comes twice
                continue;
            }
            var numbers = Regex.Match(input[i], @"^@@ -(\d+)(?:,(\d+))? \+\d+(?:,(\d+))? @@").Groups;
            if (lines == null || !numbers[0].Success)
                throw new BadGemException($"line {i + 1} of the patch for {gem} is not understood: {input[i]}");
            int length = Number(numbers[2]), newLength = Number(numbers[3]);
            // with no old lines, the number is that of the line before
            int at = int.Parse(numbers[1].Value) - (length == 0 ? 0 : 1) + shift;
            var (old, changed) = (new List<string>(), new List<string>());
            for (i++; old.Count < length || changed.Count < newLength; i++)
            {
                string line = i < input.Length ? input[i] : throw new BadGemException($"the patch for {gem} ends too early");
                char kind = line.Length == 0 ? ' ' : line[0]; // editors remove the space of an empty line
                if (kind != '+')
                    old.Add(line.Length == 0 ? "" : line[1..]);
                if (kind != '-')
                    changed.Add(line.Length == 0 ? "" : line[1..]);
            }
            if (at + length > lines.Count || !lines.Slice(at, length).SequenceEqual(old))
                throw new BadGemException($"the patch for {gem} does not fit {file} at line {at - shift + 1}. Make it again for this version");
            lines.RemoveRange(at, length);
            lines.InsertRange(at, changed);
            shift += newLength - length;
        }
        Save();

        void Save()
        {
            if (file != null)
                files[file] = Encoding.UTF8.GetBytes(string.Join('\n', lines));
        }
    }

    static int Number(Group group) => group.Success ? int.Parse(group.Value) : 1;
}
