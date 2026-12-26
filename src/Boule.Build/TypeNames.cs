using Boule.Verneuil;

namespace Boule.Build;

/// <summary>What class names in the types of a Ruby project stand for.</summary>
/// <param name="clr">Gives the .NET type for a converted one.</param>
sealed class TypeNames(NetTypes types, Func<NetType, Type> clr)
{
    readonly Dictionary<string, string> aliases = new(); // DateTime = DotNet::System::DateTime

    /// <summary>Notes the constants of a file that are another name for a constant.</summary>
    public void AddAliases(Node program) => AddAliases(((ProgramNode)program).statements, "");

    void AddAliases(Node body, string scope)
    {
        if (body is BeginNode begin) // a body with a rescue
            body = begin.statements;
        if (body is not StatementsNode statements)
            return;
        foreach (var node in statements.body)
            switch (node)
            {
                case ModuleNode m:
                    AddAliases(m.body, Inside(scope, m.constant_path));
                    break;
                case ClassNode c:
                    AddAliases(c.body, Inside(scope, c.constant_path));
                    break;
                case ConstantWriteNode w when ExportReader.NameOf(w.value) is { } name:
                    aliases.TryAdd(scope + w.name, name);
                    break;
            }
    }

    static string Inside(string scope, Node module) =>
        ExportReader.NameOf(module) is not { } name ? "?::" // of an object only known when the program runs
        : name.StartsWith("::") ? name[2..] + "::"
        : scope + name + "::";

    /// <summary>
    /// Follows aliases, looked up in the module and those around it as Ruby does, until it finds none. A namespace can have one
    /// too: Net = DotNet::System::Net.
    /// </summary>
    /// <param name="scope">Such as <c>Shop::Tax</c>.</param>
    public string Resolve(string name, string scope)
    {
        for (int steps = 0; steps < 100; steps++) // A = B; B = A
        {
            bool absolute = name.StartsWith("::");
            if (absolute)
                name = name[2..];
            var parts = name.Split("::");
            string alias = null;
            int used = 0;
            for (var around = absolute ? "" : scope; alias == null; around = Outer(around))
            {
                for (used = parts.Length; used > 0; used--)
                {
                    var full = (around == "" ? "" : around + "::") + string.Join("::", parts.Take(used));
                    if (aliases.TryGetValue(full, out alias))
                    {
                        scope = Outer(full);
                        break;
                    }
                }
                if (around == "")
                    break;
            }
            if (alias == null)
                return name;
            name = string.Join("::", parts.Skip(used).Prepend(alias));
        }
        return name;
    }

    static string Outer(string scope) => scope[..Math.Max(0, scope.LastIndexOf("::"))];

    /// <param name="name">Starts with <c>DotNet::</c>.</param>
    /// <exception cref="ArgumentException">There is no such type, or it cannot be exported.</exception>
    public NetType Find(string name, NetType[] of)
    {
        var type = types.Find(name.Split("::")[1..], [.. of.Select(clr)]);
        // those that also have a Ruby name are the same type, so that overloads that clash are noticed
        return (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName switch
        {
            "System.Int64" => new(NetKind.Long),
            "System.Double" => new(NetKind.Double),
            "System.Boolean" => new(NetKind.Bool),
            "System.Object" => new(NetKind.Object),
            "Boule.RubyString" => new(NetKind.RubyString),
            "Boule.RubyValue" => new(NetKind.RubyValue),
            "System.Collections.Generic.IList`1" => new(NetKind.List, false, of),
            "System.Collections.Generic.IDictionary`2" => new(NetKind.Dictionary, false, of),
            "System.Nullable`1" => of[0] with { Nullable = true },
            _ => new(NetKind.Net, false, of) { Type = type },
        };
    }
}
