using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// A class of the program, for <see cref="Temporaries"/>: which methods its objects probably have. It is a guess, the running code compares.
/// </summary>
sealed class KnownClass(string label)
{
    // Looking further would take long, and a class with that many superclasses of the program is rare.
    const int Superclasses = 4,
        Most = 5_000;

    /// <summary>Those that are in memory. A DLL knows only its own.</summary>
    public sealed class All
    {
        internal readonly Dictionary<string, KnownClass> Classes = [];

        /// <summary>The classes that have a method with that name, the latest one last.</summary>
        internal readonly Dictionary<string, List<KnownClass>> WithMethod = [];
    }

    public static readonly All OfProgram = new();

    /// <summary>The name with those of the modules around it.</summary>
    public string Label => label;

    string super; // as it is written there, null if there is none
    bool differs; // its superclass is no constant

    readonly Dictionary<string, KnownMethod> methods = []; // null for one that cannot become part of others
    readonly Dictionary<string, string> readers = [];

    /// <summary>Remembers the classes of a file.</summary>
    /// <param name="saved">For a DLL.</param>
    public static void Note(ProgramNode program, string file, All all, bool saved)
    {
        if (!Temporaries.On)
            return;
        if (all.Classes.Count > Most)
        {
            all.Classes.Clear();
            all.WithMethod.Clear();
        }
        void Search(Node n, Scope s, KnownClass own)
        {
            switch (n)
            {
                case ClassNode or ModuleNode:
                    s = new Scope { N = n, P = s };
                    var c = n as ClassNode;
                    own = c != null && LabelOf(s) is { } label ? all.Classes.TryGetValue(label, out var old) ? old : all.Classes[label] = new(label) : null;
                    if (own != null && c.superclass != null)
                        (own.super, own.differs) = (PathOf(c.superclass), PathOf(c.superclass) == null);
                    foreach (var x in Parts(c != null ? c.body : ((ModuleNode)n).body))
                        Search(x, s, own);
                    return;
                case DefNode d when own != null && d.receiver == null:
                    own.methods[d.name] = Temporaries.Suits(d)
                        ? new(d, Compiler.DefLabel(d, s), Compiler.IsCertain(d, s) ? null : Compiler.PlaceOf(d, file, saved), file, program.Encoding, true)
                        : null;
                    own.readers.Remove(d.name);
                    if (!all.WithMethod.TryGetValue(d.name, out var same))
                        all.WithMethod[d.name] = same = [];
                    same.Remove(own);
                    same.Add(own);
                    return;
                case CallNode { receiver: null, block: null, arguments: ArgumentsNode { arguments: var given } } x when own != null:
                    if (x.name is "attr_reader" or "attr_accessor" or "attr")
                        foreach (var symbol in given.OfType<SymbolNode>())
                            if (Loader.NameIn(symbol) is { } name)
                            {
                                own.readers[name] = "@" + name;
                                own.methods.Remove(name);
                            }
                    foreach (var def in given.OfType<DefNode>()) // private def
                        Search(def, s, own);
                    return;
                case StatementsNode or BeginNode or IfNode or UnlessNode:
                    n.Kids(k => Search(k, s, own));
                    return;
            }
        }
        foreach (var x in Parts(program.statements))
            Search(x, new Scope { N = program }, null);
    }

    static IEnumerable<Node> Parts(Node n) => n is StatementsNode s ? s.body : n == null ? [] : [n];

    static string LabelOf(Scope s)
    {
        string label = null;
        for (; s != null; s = s.P)
            if (s.N is ClassNode or ModuleNode)
            {
                var path = s.N is ClassNode c ? c.constant_path : ((ModuleNode)s.N).constant_path;
                if (PathOf(path) is not { } name)
                    return null;
                label = label == null ? name : name + "::" + label;
                if (name.StartsWith("::"))
                    break;
            }
        return label?.TrimStart(':');
    }

    /// <summary>A constant as it is written, or null if it is something else.</summary>
    public static string PathOf(Node n) =>
        n switch
        {
            ConstantReadNode c => c.name,
            ConstantPathNode { parent: null } p => "::" + p.name,
            ConstantPathNode p when PathOf(p.parent) is { } outer => outer + "::" + p.name,
            _ => null,
        };

    /// <summary>The class that a constant probably is.</summary>
    /// <param name="around">The class or module with the code, "" if there is none.</param>
    public static KnownClass Named(string path, string around, All all)
    {
        if (path.StartsWith("::"))
            return all.Classes.GetValueOrDefault(path[2..]);
        while (around != "")
        {
            if (all.Classes.TryGetValue(around + "::" + path, out var found))
                return found;
            around = around.LastIndexOf("::") is > 0 and var at ? around[..at] : "";
        }
        return all.Classes.GetValueOrDefault(path);
    }

    /// <summary>What a call on an object of the class probably finds.</summary>
    /// <param name="method">Null also if it cannot become part of others.</param>
    /// <param name="variable">What it returns if it is one of attr_reader.</param>
    public bool Finds(string name, All all, out KnownMethod method, out string variable)
    {
        (method, variable) = (null, null);
        var c = this;
        for (int i = 0; c != null && i < Superclasses; i++)
        {
            if (c.methods.TryGetValue(name, out method))
                return method != null;
            if (c.readers.TryGetValue(name, out variable))
                return true;
            if (c.differs)
                return false;
            if (c.super == null)
                return name == "initialize"; // BasicObject's
            c = Named(c.super, c.Label, all);
        }
        return false;
    }

    /// <summary>A method that a call on some object may find, if a class of the program has one with that name.</summary>
    public static (KnownClass, KnownMethod)? WithMethod(string name, All all)
    {
        if (all.WithMethod.TryGetValue(name, out var same))
            for (int i = same.Count - 1; i >= 0; i--)
                if (same[i].methods.TryGetValue(name, out var m) && m != null)
                    return (same[i], m);
        return null;
    }
}
