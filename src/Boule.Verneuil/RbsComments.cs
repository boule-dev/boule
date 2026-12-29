using System.Text;
using System.Text.RegularExpressions;

namespace Boule.Verneuil;

/// <summary>
/// The comments of a file that hold RBS types: <c>#: (String) -> Integer</c> and <c># @rbs</c>. The rules for which comment belongs to
/// which method are those of RBS::InlineParser. All lines are counted from 1 at the start of the source.
/// </summary>
sealed partial class RbsComments
{
    readonly byte[] source;
    readonly int[] lineStarts;
    readonly Dictionary<int, Comment> comments = new(); // by line
    readonly Func<string, string, string> correct;

    /// <param name="Offset">Of the #.</param>
    /// <param name="Text">Without the #.</param>
    /// <param name="Trailing">Whether code stands before it on its line.</param>
    readonly record struct Comment(int Offset, int Column, string Text, bool Trailing);

    /// <param name="found">Where the comments are, from the Loader.</param>
    /// <param name="correct">Gets the name of a method and an annotation above it, and returns what counts in its place. See WrongTypes.</param>
    public RbsComments(byte[] source, List<(int Start, int Length)> found, Func<string, string, string> correct = null)
    {
        this.correct = correct;
        this.source = source;
        var starts = new List<int> { 0 };
        for (int i = 0; i < source.Length; i++)
            if (source[i] == '\n')
                starts.Add(i + 1);
        lineStarts = starts.ToArray();
        foreach (var (start, length) in found)
        {
            if (source[start] != '#') // =begin
                continue;
            int line = LineAt(start),
                first = lineStarts[line - 1];
            comments[line] = new(
                start,
                start - first,
                Encoding.UTF8.GetString(source, start + 1, length - 1),
                source.AsSpan(first, start - first).ContainsAnyExcept(" \t"u8)
            );
        }
    }

    /// <summary>Whether a source can have any. Looking for the comments takes much longer.</summary>
    public static bool MayBeIn(ReadOnlySpan<byte> source) => Compiler.Mentions(source, "#:"u8) || Compiler.Mentions(source, "@rbs"u8);

    int LineAt(int offset)
    {
        int i = Array.BinarySearch(lineStarts, offset);
        return i < 0 ? ~i : i + 1;
    }

    /// <summary>Where the comment of a line starts, from 1. 1 if there is none.</summary>
    public int ColumnAt(int line) => comments.TryGetValue(line, out var c) ? c.Column + 1 : 1;

    /// <summary>The annotations above a definition, with their lines.</summary>
    /// <exception cref="RbsSyntaxException"></exception>
    public List<(RbsNode Node, int Line)> Above(Node definition)
    {
        var all = new List<(RbsNode, int)>();
        int last = LineAt(definition.Start) - 1,
            first = last;
        if (!comments.TryGetValue(last, out var bottom) || bottom.Trailing)
            return all;
        while (comments.TryGetValue(first - 1, out var c) && !c.Trailing && c.Column == bottom.Column)
            first--;
        for (int line = first; line <= last; )
        {
            var text = comments[line].Text;
            int start = line++;
            if (!StartsAnnotation(text))
                continue;
            // an annotation goes on in the lines indented further, and as Sorbet has it, in those with #|
            var whole = new StringBuilder(Strip(text));
            for (; line <= last; line++)
            {
                var more = Strip(comments[line].Text);
                if (text.StartsWith(':') && comments[line].Text.StartsWith('|'))
                    more = " " + more[1..]; // everything stays where it was
                else if (!more.StartsWith(' '))
                    break;
                whole.Append('\n').Append(more);
            }
            var annotation = correct != null && definition is DefNode def ? correct(def.name, whole.ToString()) : whole.ToString();
            if (Parse(annotation, start, false) is { } node)
                all.Add((node, start));
        }
        return all;
    }

    /// <summary>The return type in <c>def self.pi #: Float</c>.</summary>
    /// <exception cref="RbsSyntaxException"></exception>
    public (RbsNode Type, int Line)? Behind(DefNode def)
    {
        foreach (int line in new[] { LineAt(HeaderEnd(def)), LineAt(def.Start + def.Len) })
            if (
                comments.TryGetValue(line, out var c)
                && c.Trailing
                && c.Text.StartsWith(':')
                && !IsDirective(c.Text)
                && Parse(c.Text, line, true) is { Kind: "AST::Ruby::Annotations::NodeTypeAssertion" } a
            )
                return (a.Node("type"), line);
        return null;
    }

    /// <summary>Where the ) after the parameters is, which can be some lines below the last of them, or the end of the last one.</summary>
    int HeaderEnd(DefNode def)
    {
        if (def.parameters is not { } p)
            return def.Start;
        int end = p.Start + p.Len;
        for (int i = end; i < source.Length; i++)
            if (source[i] == ')')
                return i;
            else if (source[i] == '#' && comments.TryGetValue(LineAt(i), out var c) && c.Offset == i)
                i += Encoding.UTF8.GetByteCount(c.Text);
            else if (source[i] is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)','))
                break; // there are no parentheses
        return end;
    }

    /// <summary>The line of an annotation that a method does not get because empty lines are between them. Null if there is none.</summary>
    public int? BeforeGap(DefNode def)
    {
        int above = LineAt(def.Start) - 1,
            line = above;
        while (line > 0 && source.AsSpan(lineStarts[line - 1]..lineStarts[line]).Trim(" \t\r\n"u8).IsEmpty)
            line--;
        if (line == above)
            return null;
        for (; comments.TryGetValue(line, out var c) && !c.Trailing; line--)
            if (StartsAnnotation(c.Text))
                return line;
        return null;
    }

    /// <summary>
    /// The type parameters that classes in this file declare with <c># @rbs generic T</c>, or as Sorbet has it with <c>#: [T]</c> above them.
    /// </summary>
    public HashSet<string> TypeParameters()
    {
        var names = new HashSet<string>();
        foreach (var c in comments.Values)
            if (Strip(c.Text) is var text && text.StartsWith("@rbs generic "))
                names.Add(
                    text.Split((char[])[' ', '\t', '<', '=', '>'], StringSplitOptions.RemoveEmptyEntries)
                        .Skip(2)
                        .SkipWhile(w => w is "unchecked" or "in" or "out")
                        .FirstOrDefault() ?? ""
                );
        foreach (var (line, c) in comments)
            if (!c.Trailing && SorbetParameters().Match(c.Text + Continued(line)) is { Success: true } m && IsAboveModule(line))
                foreach (var one in SplitList(m.Groups[1].Value))
                    names.Add(ParameterName().Match(one).Groups[1].Value);
        return names;
    }

    /// <summary>What the lines with #| below add to an annotation.</summary>
    string Continued(int line)
    {
        var more = new StringBuilder();
        while (comments.TryGetValue(++line, out var c) && !c.Trailing && c.Text.StartsWith('|'))
            more.Append(' ').Append(c.Text.AsSpan(1));
        return more.ToString();
    }

    [GeneratedRegex(@"^:\s*\[(.*)\]\s*$", RegexOptions.Singleline)]
    private static partial Regex SorbetParameters();

    // `unchecked out Elem < Object = String`
    [GeneratedRegex(@"^\s*(?:unchecked\s+)?(?:(?:in|out)\s+)?(\w*)")]
    private static partial Regex ParameterName();

    /// <summary>Above anything else, <c>#: [Integer, String]</c> is a type.</summary>
    bool IsAboveModule(int line)
    {
        while (comments.TryGetValue(line, out var c) && !c.Trailing)
            line++;
        if (line > lineStarts.Length)
            return false;
        var code = source.AsSpan(lineStarts[line - 1]..).TrimStart(" \t\r\n"u8);
        return code.StartsWith("class "u8) || code.StartsWith("module "u8);
    }

    /// <summary>The parts between the commas that are not in brackets.</summary>
    static IEnumerable<string> SplitList(string list)
    {
        int depth = 0,
            start = 0;
        for (int i = 0; i < list.Length; i++)
            if (list[i] is '[' or '(' or '{')
                depth++;
            else if (list[i] is ']' or ')' or '}')
                depth--;
            else if (list[i] == ',' && depth == 0)
            {
                yield return list[start..i];
                start = i + 1;
            }
        yield return list[start..];
    }

    static string Strip(string comment) => comment.StartsWith(' ') ? comment[1..] : comment;

    static bool StartsAnnotation(string comment) =>
        comment.StartsWith(':') && !IsDirective(comment)
        || Strip(comment) is var s
            && s.StartsWith("@rbs")
            && (s.Length == 4 || !(char.IsLetterOrDigit(s[4]) || s[4] == '_'))
            && s.AsSpan(4).Trim() is not "override" // from rbs-inline: the type is that of the method in the superclass
            && !OnlyNotes().IsMatch(s);

    /// <summary>Such as <c>@rbs %a{pure}</c>, which says something else about the method than its type.</summary>
    [GeneratedRegex(@"^@rbs(\s+%a(\{[^}]*\}|\([^)]*\)|\[[^\]]*\]|<[^>]*>|\|[^|]*\|))+\s*$")]
    private static partial Regex OnlyNotes();

    /// <summary>Whether it is one for RDoc, such as <c>#:nodoc:</c> or <c>#: call-seq:</c>.</summary>
    static bool IsDirective(string comment)
    {
        comment = ":" + comment[1..].TrimStart();
        int end = comment.IndexOf(':', 1);
        return end > 1
            && !(end + 1 < comment.Length && comment[end + 1] == ':') // Foo::Bar
            && comment.AsSpan(1, end - 1).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz-_") < 0;
    }

    static RbsNode Parse(string text, int line, bool trailing)
    {
        try
        {
            var node = RbsAnnotation.Parse(text, trailing);
            if (node != null)
                node.Text = text;
            return node;
        }
        catch (RbsSyntaxException e)
        {
            var before = text[..Math.Min(e.Position, text.Length)];
            e.Line = line + before.Count(c => c == '\n');
            throw;
        }
    }

    /// <summary>The name of a class as written, such as <c>DotNet::System::DateTime</c>.</summary>
    public static string NameOf(RbsNode type)
    {
        var space = type.Node("name").Node("namespace");
        return ((bool)space["absolute"] ? "::" : "")
            + string.Concat(((object[])space["path"]).Select(s => s + "::"))
            + type.Node("name")["name"];
    }
}
