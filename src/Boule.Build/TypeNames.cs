using Boule.Verneuil;

namespace Boule.Build;

/// <summary>A module and those written around it: <c>module A::B</c> does not see the constants of A.</summary>
sealed record Scope(string Path, Scope Outer)
{
    public static readonly Scope Top = new("", null);

    public string Of(string name) => Path == "" ? name : Path + "::" + name;

    /// <summary>The scope in a module written here; null for one of an object only known when the program runs.</summary>
    public Scope Inside(Node module) =>
        ExportReader.NameOf(module) is not { } name ? null : new(name.StartsWith("::") ? name[2..] : Of(name), this);
}

/// <summary>What class names in the types of a Ruby project stand for.</summary>
/// <param name="clr">Gives the .NET type for a converted one.</param>
sealed class TypeNames(NetTypes types, Func<NetType, Type> clr)
{
    /// <param name="Alias">The constant it is another name for; null if it is something of its own.</param>
    /// <param name="IsModule">Whether only a module or class statement was seen, which may also reopen it.</param>
    sealed record Definition(string Alias, Scope Scope, bool IsModule);

    static readonly HashSet<string> rubys = ["Integer", "Float", "String", "Symbol", "Array", "Hash", "DotNet"];

    readonly Dictionary<string, Definition> constants = new();
    readonly List<Action> pathWrites = []; // M::A = ..., which need to know all modules

    /// <summary>Notes the constants that a file defines.</summary>
    public void AddConstants(Node program) => Visit(program, Scope.Top);

    void Visit(Node node, Scope scope)
    {
        switch (node)
        {
            case ModuleNode m:
                Module(m.constant_path, m.body);
                return;
            case ClassNode c:
                Module(c.constant_path, c.body);
                return;
            case SingletonClassNode: // methods of the module do not see its constants
                return;
            case ConstantWriteNode w:
                Define(scope.Of(w.name), w.value);
                break;
            case ConstantOrWriteNode w:
                Define(scope.Of(w.name), w.value);
                break;
            case ConstantPathWriteNode w:
                pathWrites.Add(() => DefinePath(w.target, w.value));
                break;
            case ConstantPathOrWriteNode w:
                pathWrites.Add(() => DefinePath(w.target, w.value));
                break;
            case ConstantTargetNode t: // A, B = ...
                Define(scope.Of(t.name), null);
                break;
        }
        node.Kids(k => Visit(k, scope));

        void Module(Node path, Node body)
        {
            if (scope.Inside(path) is not { } inner)
                return;
            if (!rubys.Contains(inner.Path)) // reopens Ruby's
                constants.TryAdd(inner.Path, new(null, scope, true));
            if (body != null)
                Visit(body, inner);
        }

        void DefinePath(Node target, Node value)
        {
            if (target is not ConstantPathNode path)
                return;
            if (path.parent == null)
                Define(path.name, value);
            else if (ExportReader.NameOf(path.parent) is { } outer && Resolve(outer, scope, null, 0) is [':', ':', .. var full])
                Define(full + "::" + path.name, value);
        }

        void Define(string full, Node value)
        {
            while (true)
                if (value is ParenthesesNode { body: StatementsNode { body: [var inner] } })
                    value = inner;
                else if (value is ConstantWriteNode same) // A = B = ...
                    value = same.value;
                else
                    break;
            var alias = value == null ? null : ExportReader.NameOf(value);
            // the line that tools like Steep need for this type, but as Ruby
            if (full.Split("::")[^1] == "RubyString" && alias is "String" or "::String")
                return;
            if (constants.TryGetValue(full, out var known) && !known.IsModule && known.Alias != alias)
                alias = null; // one or the other
            constants[full] = new(alias, scope, false);
        }
    }

    /// <summary>
    /// Follows constants that are another name, looked up in the module and those around it as Ruby does. A namespace can have one
    /// too: Net = DotNet::System::Net.
    /// </summary>
    /// <returns>The name, starting with :: if it is a constant of the project itself.</returns>
    public string Resolve(string name, Scope scope)
    {
        foreach (var write in pathWrites)
            write();
        pathWrites.Clear();
        return Resolve(name, scope, null, 0);
    }

    /// <param name="except">Not defined yet: in A = A, the second is an outer one.</param>
    string Resolve(string name, Scope scope, string except, int depth)
    {
        if (depth > 100) // A = B; B = A
            return "::" + name;
        if (name.StartsWith("::"))
            (name, scope) = (name[2..], Scope.Top);
        var parts = name.Split("::");
        string full = null;
        for (var s = scope; s != null && full == null; s = s.Outer)
            if (s.Of(parts[0]) is var here && here != except && constants.ContainsKey(here))
                full = here;
        if (full == null)
            return name;
        for (int i = 1; ; i++)
        {
            if (!constants.TryGetValue(full, out var found))
                return "::" + full;
            if (found.Alias != null)
            {
                full = Resolve(found.Alias, found.Scope, full, depth + 1);
                if (!full.StartsWith("::"))
                    return string.Join("::", parts.Skip(i).Prepend(full));
                full = full[2..];
            }
            if (i == parts.Length)
                return "::" + full;
            full += "::" + parts[i];
        }
    }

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
