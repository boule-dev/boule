using System.Runtime.InteropServices;
using System.Text;

namespace Boule.Verneuil;

/// <summary>
/// A node of RBS's syntax tree. A field holds another node, a list of nodes, a string (also for names of methods and
/// parameters), a bool, or key and value pairs.
/// </summary>
sealed class RbsNode(string kind)
{
    public readonly string Kind = kind;
    readonly Dictionary<string, object> fields = new();

    /// <summary>Where it is in the annotation, in characters. Not every node says.</summary>
    public int Start,
        End;

    /// <summary>On an annotation: what was parsed.</summary>
    public string Text;

    public object this[string field]
    {
        get => fields.GetValueOrDefault(field);
        set => fields[field] = value;
    }

    public RbsNode Node(string field) => (RbsNode)this[field];

    public RbsNode[] List(string field) => (RbsNode[])this[field] ?? [];
}

sealed class RbsSyntaxException(string message, int position) : Exception(message)
{
    /// <summary>In characters.</summary>
    public int Position => position;

    /// <summary>Of the file, if it was in one.</summary>
    public int Line;
}

/// <summary>Reads RBS annotations with librbs, the parser RBS itself uses.</summary>
sealed unsafe class RbsAnnotation
{
    [DllImport("rbs")]
    static extern int boule_rbs_annotation(
        byte* source,
        int length,
        int trailing,
        byte** output,
        int* outputLength,
        int* position
    );

    [DllImport("rbs")]
    static extern void boule_rbs_free(byte* output);

    readonly byte[] bytes;
    int at;

    RbsAnnotation(byte[] bytes)
    {
        this.bytes = bytes;
    }

    /// <summary>Null when the text is no annotation.</summary>
    /// <param name="text">The comment without its #.</param>
    /// <param name="trailing">Whether it stands behind code instead of above it.</param>
    public static RbsNode Parse(string text, bool trailing)
    {
        // the lexer recognises the end of its input by a NUL
        var source = Encoding.UTF8.GetBytes(text + "\0");
        byte* output;
        int length,
            position,
            status;
        fixed (byte* s = source)
            status = boule_rbs_annotation(s, source.Length - 1, trailing ? 1 : 0, &output, &length, &position);
        var result = new Span<byte>(output, length).ToArray();
        boule_rbs_free(output);
        return status switch
        {
            1 => (RbsNode)new RbsAnnotation(result).Read(),
            0 => null,
            _ => throw new RbsSyntaxException(Encoding.UTF8.GetString(result), position),
        };
    }

    object Read()
    {
        int tag = bytes[at++];
        if (tag == 0)
            return null;
        if (tag == RbsSchema.SymbolTag)
            return Text();
        var layout = RbsSchema.Nodes[tag].Split(' ');
        var node = new RbsNode(layout[0]);
        switch (layout[0])
        {
            case "bool":
                return Flag();
            case "integer" or "string_value":
                node["value"] = Text();
                return node;
            case "record_field":
                node["type"] = Read();
                node["required"] = Flag();
                return node;
            case "namespace":
                node["path"] = Many(Read);
                node["absolute"] = Flag();
                return node;
            case "type_name":
                node["namespace"] = Read();
                node["name"] = Read();
                return node;
            case "signature":
                node["directives"] = Nodes();
                node["declarations"] = Nodes();
                return node;
        }
        int locations = int.Parse(layout[1]);
        if (locations > 0)
            (node.Start, node.End) = Range();
        for (int i = 1; i < locations; i++)
            Range();
        foreach (var field in layout.Skip(2))
        {
            int colon = field.IndexOf(':');
            node[field[..colon]] = field[(colon + 1)..] switch
            {
                "node" => Read(),
                "node_list" => Nodes(),
                "hash" => Many(() => (Read(), Read())),
                "string" => Text(),
                "bool" => Flag(),
                "location_range" => Range(),
                "location_range_list" => Many(Range),
                "attr_ivar_name" => bytes[at++] == 2 ? Text() : null,
                var unknown => throw new InvalidOperationException("RBS field type " + unknown),
            };
        }
        return node;
    }

    RbsNode[] Nodes() => Many(() => (RbsNode)Read());

    T[] Many<T>(Func<T> read)
    {
        var all = new T[Int()];
        for (int i = 0; i < all.Length; i++)
            all[i] = read();
        return all;
    }

    (int, int) Range() => Flag() ? (Int(), Int()) : (0, 0);

    bool Flag() => bytes[at++] != 0;

    int Int()
    {
        at += 4;
        return BitConverter.ToInt32(bytes, at - 4);
    }

    string Text()
    {
        int length = Int();
        at += length;
        return Encoding.UTF8.GetString(bytes, at - length, length);
    }
}
