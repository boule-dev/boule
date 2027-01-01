using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using Boule.Runtime;

namespace Boule.Verneuil;

/// <summary>
/// A Ruby file in the compile cache, or on its way there. Running it step by step is faster than loading its DLL if it does little, and a method that is called often
/// comes from there. So next to the DLL is the source with two things after it: whether the program was busy in this file, then it has to be compiled from the start,
/// or asked one of its blocks for the Binding, then never, and which class has which method.
/// </summary>
/// <param name="encoding">As for Loader.Parse, like wrap.</param>
sealed partial class CachedFile(string place, byte[] source, string file, byte wrap, string encoding)
{
    const byte Calm = 1,
        Busy = 2,
        Asked = 3;

    /// <summary>Parsing a longer file takes as long as its DLL.</summary>
    const int MostBytes = 1_000_000;

    public string Place => place;
    public int Length => source.Length;

    /// <summary>Another syntax tree, because the program changes the one that it has.</summary>
    public ProgramNode Parse() => Loader.Parse(source, file, encoding: encoding, types: Compiler.ChecksTypes(file), wrap: wrap, known: true);

    /// <returns>Empty if it cannot be saved.</returns>
    public byte[] Compile(ProgramNode root)
    {
        var output = new MemoryStream();
        try
        {
            Compiler.CompileTo(root, file, output, Path.GetFileNameWithoutExtension(place), places);
            return output.ToArray();
        }
        catch (Exception) // most often NotSupportedException. Whatever it is, a program can compile the file
        {
            return [];
        }
    }

    /// <summary>First Prism's number of the def, then the names of the class and of the one with its literals, and its Regexps.</summary>
    readonly List<(int Def, string Names)> places = [];

    /// <summary>
    /// Who has the literals in a DLL, by its place. A file can be loaded again, and then has new ones, but those of a DLL are there once. Lock it.
    /// </summary>
    static readonly Dictionary<string, object> owners = [];

    readonly object self = new(); // in owners, which live as long as the program
    readonly Lock changing = new();
    string methods; // as text
    Dictionary<int, string> found;
    Assembly dll;
    bool failed;
    volatile bool busy,
        asked;

    public bool IsThere { get; private set; }

    /// <summary>Null if the file there is from another source.</summary>
    public static CachedFile Read(string place, byte[] source, string file, byte wrap, string encoding)
    {
        var all = File.ReadAllBytes(place + ".src").AsSpan();
        if (all.Length <= source.Length || !all.StartsWith(source))
            return null;
        var found = new CachedFile(place, source, file, wrap, encoding) { IsThere = true, busy = all[source.Length] == Busy, asked = all[source.Length] == Asked };
        if (found.MayStep)
        {
            using (File.OpenRead(place)) { } // or the first method would find out that it cannot be read
            found.methods = Encoding.ASCII.GetString(all[(source.Length + 1)..]);
        }
        return found;
    }

    public void WriteTo(string file)
    {
        using var to = File.Create(file);
        to.Write(source);
        to.WriteByte(State);
        var list = string.Join('\n', places.Select(x => $"{x.Def} {x.Names}"));
        to.Write(Encoding.ASCII.GetBytes($"{Sum(list):x8}{list}"));
    }

    /// <summary>A wrong name could be that of another literal, which nobody would notice.</summary>
    static uint Sum(ReadOnlySpan<char> list)
    {
        uint sum = 2166136261; // FNV-1a
        foreach (char c in list)
            sum = (sum ^ c) * 16777619;
        return sum;
    }

    static Dictionary<int, string> ReadList(string all)
    {
        var list = all.AsSpan(8);
        if (uint.Parse(all.AsSpan(0, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture) != Sum(list))
            throw new InvalidDataException();
        return list.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(' ', 2)).GroupBy(x => x[0]).ToDictionary(x => int.Parse(x.Key, CultureInfo.InvariantCulture), x => x.Last()[1]);
    }

    /// <summary>Whether the program has the DLL from an earlier time that it loaded this file. Its machine code is there then.</summary>
    bool IsLoaded
    {
        get
        {
            lock (owners)
                return owners.ContainsKey(place);
        }
    }

    /// <summary>Whether there is a Regexp with the option o. The DLL then still has its value from an earlier time. By place.</summary>
    static readonly ConcurrentDictionary<string, bool> once = new();

    /// <summary>Takes the literals in the DLL for this time.</summary>
    /// <returns>Whether all of the file can come from there.</returns>
    bool Own()
    {
        lock (owners)
            if (owners.TryAdd(place, self))
                return true;
        if (once.GetOrAdd(place, _ => MayHaveOnce().IsMatch(Encoding.Latin1.GetString(source)) && HasOnce(Parse())))
            return false;
        lock (owners)
            owners[place] = self; // so methods that still run step by step since an earlier time are compiled
        return true;
    }

    [GeneratedRegex(@"[^\w\s][a-z]*o[a-z]*\b")]
    private static partial Regex MayHaveOnce();

    static bool HasOnce(Node n)
    {
        Compiler.NeedStack();
        bool has = n is InterpolatedRegularExpressionNode x && (x.Flags & RegularExpressionFlags.ONCE) != 0;
        n.Kids(k => has = has || HasOnce(k));
        return has;
    }

    /// <summary>It was written.</summary>
    public void Saved()
    {
        lock (changing)
        {
            IsThere = true;
            if (State != Calm)
                Mark();
        }
    }

    /// <summary>Whether the file may run step by step.</summary>
    public bool CanStep => MayStep && !IsLoaded;

    bool MayStep => !busy && wrap == 0 && source.Length <= MostBytes && RT.MayStep && !Compiler.NoLazy && StartCode.IsSmall;

    /// <summary>It does.</summary>
    public void Steps() => StartCode.Loaded(place);

    /// <summary>It cannot, so the next run need not try that.</summary>
    public void CannotStep()
    {
        lock (changing)
        {
            if (!busy && IsThere)
                Mark();
            busy = true;
        }
    }

    /// <summary>The program runs a part of this file so often that it was worth compiling. The next run can have all of it from the DLL.</summary>
    public void IsBusy()
    {
        if (busy || asked)
            return;
        lock (changing)
        {
            if (asked)
                return;
            busy = true;
            if (IsThere)
                Mark();
        }
        if (!IsThere)
            CompileCache.Hurry(this);
    }

    /// <summary>See StepPlan.Ask. The code in the DLL does not keep all variables, so all runs have to go step by step, or only the first would get them.</summary>
    public void IsAsked()
    {
        if (asked)
            return;
        lock (changing)
        {
            asked = true;
            busy = false;
            if (IsThere)
                Mark();
        }
    }

    byte State =>
        asked ? Asked
        : busy ? Busy
        : Calm;

    void Mark()
    {
        try
        {
            using var to = new FileStream(place + ".src", FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            if (to.Length <= source.Length)
                return;
            to.Position = source.Length;
            to.WriteByte(State);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // then the next run finds out, too
    }

    Type TypeOf(string name)
    {
        if (dll == null)
        {
            var loaded = AssemblyLoadContext.Default.LoadFromAssemblyPath(place);
            SavedUnit.HasSource(loaded, () => (source, 1));
            dll = loaded;
        }
        return dll.GetType(name, true);
    }

    /// <summary>The code of the whole file, or null if that is not there.</summary>
    /// <param name="save">Where to save it. Becomes null if nothing is to be saved.</param>
    public Code Load(ref string save)
    {
        try
        {
            if (!Own())
            {
                save = null; // it is there
                return null;
            }
            var top = TypeOf("top");
            UsedCode.Note(top);
            StartCode.Loaded(null);
            return (Code)Activator.CreateInstance(top);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException and not FileLoadException)
        {
            save = null; // it may belong to another user
        }
        catch (Exception) { } // it was damaged, and is written again
        IsThere = false;
        return null;
    }

    /// <summary>A method that has run step by step. Null if it has to be compiled.</summary>
    /// <param name="known">See MethodPlaces.</param>
    public Code Find(DefNode def, string known, Compiler compiler)
    {
        if (!IsThere || methods == null || failed || def.IsAsked) // the one in the DLL does not keep all variables
            return null;
        try
        {
            lock (changing)
                found ??= ReadList(methods);
            if (!found.TryGetValue(def.Id, out var names))
                return null;
            var literals = new List<Node>();
            LiteralsIn(def.parameters, literals);
            LiteralsIn(def.body, literals);
            if (literals.Exists(x => x is not (RangeNode or RegularExpressionNode or InterpolatedRegularExpressionNode)))
                return null; // a large number has to stay the same object, and what a def in it has
            var parts = names.Split(' ');
            Type type;
            lock (changing)
                type = TypeOf(parts[0]);
            lock (owners)
            {
                owners.TryAdd(place, self);
                if (literals.Count > 0)
                {
                    if (owners[place] != self)
                        return null;
                    Share(type.Assembly.GetType(parts[1], true), parts.AsSpan(2), literals, compiler);
                }
            }
            UsedCode.Note(type);
            MethodPlaces.GoesOnAs(type, known);
            var code = (Code)RuntimeHelpers.GetUninitializedObject(type);
            code.Def = def;
            return code;
        }
        catch (Exception) // whatever is wrong with the DLL, the method can be compiled
        {
            lock (changing)
                if (!failed)
                    CompileCache.Save(new(place, source, file, wrap, encoding));
            failed = true;
            return null;
        }
    }

    /// <summary>A literal that is one object has to stay the same one.</summary>
    static void Share(Type holder, ReadOnlySpan<string> regexps, List<Node> literals, Compiler compiler)
    {
        RT.MakeLiterals(holder, [.. literals.OfType<RangeNode>().Select(x => compiler.Literal(x, () => Fn.RangeOf(x)))]);
        foreach (var x in regexps)
        {
            int colon = x.IndexOf(':');
            int id = int.Parse(x.AsSpan(0, colon), CultureInfo.InvariantCulture);
            if (literals.Find(n => n.Id == id) is { } literal)
                ((RxLitSite)holder.GetField(x[(colon + 1)..]).GetValue(null)).Same = compiler.Literal(literal, () => new RxLitSite());
        }
    }

    static void LiteralsIn(Node n, List<Node> all)
    {
        Compiler.NeedStack();
        switch (n)
        {
            case null:
                return;
            case DefNode d: // its literals are elsewhere in the DLL
                var inside = new List<Node>();
                LiteralsIn(d.parameters, inside);
                LiteralsIn(d.body, inside);
                if (inside.Count > 0)
                    all.Add(d);
                return;
            case RegularExpressionNode:
            case InterpolatedRegularExpressionNode x when (x.Flags & RegularExpressionFlags.ONCE) != 0:
            case RangeNode r when Fn.Fixnum(r.left) != null && Fn.Fixnum(r.right) != null:
            case RationalNode or ImaginaryNode:
            case IntegerNode when Fn.Fixnum(n) == null:
                all.Add(n);
                break;
        }
        n.Kids(k => LiteralsIn(k, all));
    }
}
