using System.Text;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// What the parser has to say about a file, in the words of CRuby: the source around each mistake, with a mark under it.
/// Follows pm_parse_process_error and pm_parse_errors_format in CRuby's prism_compile.c.
/// </summary>
public sealed class SyntaxErrors(byte[] source, int[] lines, int firstLine, string file, REnc encoding)
{
    /// <summary>How much of a long line is shown after a mistake, and where it has to begin to cut off what is before.</summary>
    const int Context = 30;

    const int ArgumentLevel = 1,
        LoadLevel = 2;

    /// <summary>Lines count from 0, columns are in bytes.</summary>
    readonly record struct Mistake(string Text, int Level, int Line, int Column, int EndColumn, int LastLine);

    readonly List<Mistake> mistakes = [];

    // For the terminal, the colors are in the message itself, as in CRuby. A C# program may put it somewhere else
    readonly bool colored = RT.ErrorsOnTerminal && !RT.Embedded;

    /// <summary>What marks a mistake: red, or only bold.</summary>
    string Marked(string text) => !colored ? text : (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")) ? "\e[1;31m" : "\e[1m") + text + "\e[m";

    string Faint(string text) => colored ? "\e[2m" + text + "\e[m" : text;

    public void Add(string text, int start, int length, int level)
    {
        int line = LineAt(start),
            last = LineAt(start + length),
            column = start - lines[line],
            end = last == line ? column + length : lines[line + 1] - lines[line] - 1;
        mistakes.Add(new(text, level, line, column, end == column ? end + 1 : end, last));
    }

    int LineAt(int offset)
    {
        int i = Array.BinarySearch(lines, offset);
        return i < 0 ? ~i - 1 : i;
    }

    /// <summary>The error to raise, or null.</summary>
    public RubyError Error()
    {
        if (mistakes.Count == 0)
            return null;
        // one of these goes before all others
        foreach (var m in mistakes)
        {
            if (m.Level == LoadLevel)
                return Note(RT.Err(RT.CLoadError, m.Text), m);
            if (m.Level == ArgumentLevel)
                return Note(new(RT.MkExc(RT.CArgumentError, OnlyThis(m))), m);
        }
        var first = mistakes[0];
        var text = new Writer();
        text.Add($"{Place(first)}: syntax error{(mistakes.Count > 1 ? "s" : "")} found\n");
        if (mistakes.TrueForAll(IsUtf8))
            Show(text, [.. mistakes.AsEnumerable().Reverse().OrderBy(m => m.Line).ThenBy(m => m.Column)], true);
        else
            text.Add(string.Join("\n", mistakes.Select(m => $"{Place(m)}: {m.Text}")));
        return Note(new(RT.SyntaxError(new RString(text.ToArray()) { Enc = encoding }, file)), first);
    }

    RString OnlyThis(Mistake m)
    {
        var text = new Writer();
        text.Add($"{Place(m)}: {m.Text}");
        if (IsUtf8(m))
        {
            text.Add("\n");
            Show(text, [m], false);
        }
        return new(text.ToArray());
    }

    string Place(Mistake m) => $"{file}:{m.Line + firstLine}";

    static readonly object firstMistake = new();

    static RubyError Note(RubyError e, Mistake m)
    {
        e.Data[firstMistake] = m;
        return e;
    }

    /// <summary>Where the first mistake is, from a line and column of 1, and what is wrong. Null if the parser did not find it.</summary>
    public static (int Line, int Column, string Text)? First(RubyError e) =>
        e.Data[firstMistake] is Mistake m ? (m.Line + 1, m.Column + 1, m.Text) : null;

    int EndOf(int line) => line + 1 < lines.Length ? lines[line + 1] : source.Length;

    bool IsUtf8(Mistake m) => System.Text.Unicode.Utf8.IsValid(source.AsSpan(lines[m.Line]..EndOf(m.LastLine)));

    void Show(Writer to, List<Mistake> sorted, bool withText)
    {
        int digits = Math.Clamp(Math.Max(Width(sorted[0]), Width(sorted[^1])), 1, 5);
        string blank = Faint(new string(' ', digits) + " | "),
            divider = Faint("  " + new string('~', Math.Min(digits + 4, 8))) + "\n";

        int lastLine = -1,
            shownFrom = 0;
        for (int i = 0; i < sorted.Count; i++)
        {
            var m = sorted[i];
            // up to two lines before it
            if (i > 0 && m.Line - lastLine > 3)
                to.Add(divider);
            for (int line = Math.Max(lastLine + 1, m.Line - 2); line < m.Line; line++)
                ShowLine(to, "  ", digits, line, 0, 0);
            if (m.Line != lastLine)
            {
                shownFrom = m.Column;
                int end = sorted.Skip(i).TakeWhile(o => o.Line == m.Line).Max(o => o.EndColumn);
                ShowLine(to, Marked("> "), digits, m.Line, m.Column, end);
            }
            int start = lines[m.Line];
            if (start == source.Length)
                to.Add("\n");

            to.Add("  " + blank);
            int column = 0;
            if (shownFrom >= Context)
            {
                to.Add("    ");
                column = shownFrom;
            }
            for (; column < m.Column; column += CharAt(start + column))
                to.Add(" ");
            var under = new StringBuilder("^");
            for (column += CharAt(start + column); column < m.EndColumn; column += CharAt(start + column))
                under.Append('~');
            to.Add(Marked(under.ToString()));
            to.Add(withText ? $" {m.Text}\n" : "\n");

            // and up to two lines after it
            lastLine = m.Line;
            int next = i + 1 < sorted.Count ? sorted[i + 1].Line
                : lines[^1] == source.Length ? lines.Length - 1
                : lines.Length;
            for (int n = 0; n < 2 && next - lastLine > 1; n++)
                ShowLine(to, "  ", digits, ++lastLine, 0, 0);
        }
    }

    int Width(Mistake m)
    {
        int line = m.Line + firstLine;
        return (line < 0 ? -10L * line : line).ToString().Length;
    }

    int CharAt(int at) => at < source.Length ? encoding.Len(source, at, source.Length, out _) : 1;

    /// <param name="from">Where the first mistake on the line begins.</param>
    /// <param name="to">Where the last one ends, or 0 to show all of the line.</param>
    void ShowLine(Writer text, string mark, int digits, int line, int from, int to)
    {
        text.Add(mark + Faint((line + firstLine).ToString().PadLeft(digits) + " | "));
        int start = lines[line],
            end = EndOf(line);
        bool cut = to != 0 && end - (start + to) >= Context;
        if (cut)
        {
            int limit = start + to + Context;
            for (end = start; end < limit; end += CharAt(end))
                if (end + CharAt(end) > limit)
                    break;
        }
        if (from >= Context)
        {
            text.Add("... ");
            start += from;
        }
        text.Write(source.AsSpan(start..end));
        if (cut)
            text.Add(" ...\n");
        else if (end == source.Length && source is not [.., (byte)'\n'])
            text.Add("\n");
    }

    sealed class Writer : MemoryStream
    {
        public void Add(string text) => Write(Encoding.UTF8.GetBytes(text));
    }
}
