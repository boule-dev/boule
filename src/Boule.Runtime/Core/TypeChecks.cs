using System.Numerics;
using System.Runtime.CompilerServices;

namespace Boule.Runtime;

/// <summary>A place where a method checks a value against its RBS type.</summary>
/// <param name="what">The parameter, or "" for what the method returns.</param>
/// <param name="type">See <see cref="Encode"/>.</param>
[method: CompiledCode(17)]
public sealed class TypeSite(string what, string type)
{
    // Classes whose instances fit, the first two apart so that most checks are done without a call. A class never stops being of a type;
    // at worst a constant now names another one, and instances of the class that it named before pass as well.
    internal RClass Known,
        Known2;

    /// <summary>The same for small Integers, whose class takes longer to find.</summary>
    internal bool KnowsIntegers;

    /// <summary>Whether self itself fits.</summary>
    internal bool KnowsSelf;

    /// <summary>Whether the method is from an installed gem: 1 or 2 for yes or no, and 0 until a value does not fit. One byte, as threads share it.</summary>
    byte inGem;
    bool warned;

    RClass[] others = [],
        modules = []; // which are themselves of a type such as singleton(Foo)

    /// <summary>So that a site which sees ever new classes does not keep them all.</summary>
    const int Most = 32;

    public string What => what;
    public string Type => type;
    string Shown => type[..(type.IndexOf('\n') is >= 0 and var end ? end : type.Length)];

    /// <summary>Read when a value first needs them, as many methods are never called.</summary>
    Test[][] alternatives;
    Test[][] Alternatives =>
        alternatives ??= [.. type.Split('\n').Skip(1).Select(a => a.Split('\t').Select(t => new Test(t)).ToArray())];

    /// <param name="shown">The type as in RBS, for messages.</param>
    /// <param name="alternatives">
    /// One of them has to fit; each is a list of tests that all have to. A test is a letter and what it is about:
    /// C and the path of a class for its instances, G the same after a number of type arguments and a space, M a class that has to be the
    /// value itself or its superclass, I an instance of the same class as self, K that class itself, and : # " a Symbol, Integer or String.
    /// </param>
    public static string Encode(string shown, IEnumerable<string[]> alternatives) =>
        string.Join("\n", [shown, .. alternatives.Select(a => string.Join("\t", a)).Distinct()]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void Check(Value v, Code home, Value self)
    {
        if (RT.IsUnw(v)) // on its way to somewhere else
            return;
        var c = RT.ClassOf(v);
        if (others.Length > 0 && Array.IndexOf(others, c.Real()) >= 0 || v.O is RClass m && Array.IndexOf(modules, m) >= 0)
            return;
        foreach (var alternative in Alternatives)
        {
            bool fits = true,
                byClass = true;
            foreach (var test in alternative)
                fits = fits && test.Fits(v, home, self, ref byClass);
            if (!fits)
                continue;
            if (byClass)
                Remember(v, c);
            else if (alternative is [{ Kind: 'I' }])
                KnowsSelf = true;
            else if (alternative is [{ Kind: 'M' }] && modules.Length < Most)
                modules = [.. modules, (RClass)v.O];
            return;
        }
        // Who runs the program cannot correct the types of a gem. The class may still come, so the next value is looked at again.
        if (inGem == 0)
            inGem = (byte)(GemDirectories.IsInstalled(Backtrace.FileOf(home)) ? 1 : 2);
        if (inGem == 1 && Alternatives.Any(a => a.Any(t => t.IsUnknown(home))))
        {
            if (!warned && RT.WarningLevel == 2)
                Warn(home);
            return;
        }
        Fail(v, home);
    }

    /// <summary>What was printed, as the code of a method can exist several times, each with sites of its own.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> warnings = new();

    void Warn(Code home)
    {
        warned = true;
        var unknown = Alternatives.SelectMany(a => a).Where(t => t.IsUnknown(home)).Select(t => t.Path).Distinct().ToArray();
        if (unknown.Length == 0) // another thread has just defined it
            return;
        var at = Backtrace.SignatureOf(home.GetType());
        var place = $"{at?.File}:{at?.Line}";
        var text = $"RBS: there is no {string.Join(" and no ", unknown)}; {(what == "" ? $"what {home.Name} returns" : $"{what} of {home.Name}")} is not checked until it exists";
        if (warnings.TryAdd(place + text, true))
            RT.WarnOfSource(place, text, onlyVerbose: true);
    }

    void Remember(Value v, RClass c)
    {
        if (v.O == null)
            KnowsIntegers = true;
        else if (c.IsSing) // of just this object, and its class may not fit
            return;
        else if (Known == null)
            Known = c;
        else if (Known2 == null)
            Known2 = c;
        else if (others.Length < Most)
            others = [.. others, c];
    }

    /// <summary>For the types of a gem, which who runs the program cannot correct: whose they are, and lines to paste.</summary>
    static string HowToTurnOff(string file)
    {
        if (file == null || GemDirectories.NameOf(file) is not { } gem)
            return "";
        var whose = $"\nThis type is in the gem {gem}. If it is wrong, turn off ";
        // a .NET program that loads the gem's source has no setting for a single gem
        return RT.Embedded && !PackedGems.Contain(file)
            ? $"{whose}all checks before any Ruby code is loaded:\nRubyEngine.Shared.RbsChecks = false;"
            : $"{whose}the checks of that gem in the .rbproj:\n<ItemGroup><RbsUncheckedGem Include=\"{gem}\" /></ItemGroup>\n"
                + $"or on the command line of boule:\n--no-rbs-checks={gem}";
    }

    void Fail(Value v, Code home)
    {
        var tests = Alternatives.SelectMany(a => a).ToArray();
        var notes = new List<string>();
        string got;
        if (v.IsNil)
            got = "nil";
        else if (v.O is RClass c) // not by its inspect, which may be a method of the program
            got = $"{(c.IsMod ? "module" : "class")} {c.Label}";
        else if (
            // the class would not say what is wrong
            (v.O is null or RBig or RSymbol || v.O is RString && RT.ClassOf(v) == RT.CString)
            && tests.Any(t => t.Kind is ':' or '#' or '"' || t.Kind == 'C' && t.Find(home).Class is NetClass)
        )
            got = RT.Inspect(v);
        else
        {
            var real = RT.ClassOf(v).Real();
            got = real.Label;
            if (tests.FirstOrDefault(t => t.Path == got)?.Find(home).Class is { } other && other != real)
            {
                notes.Add($"{got} is {other.Label} here");
                got = "::" + got;
            }
        }
        foreach (var t in tests.Where(t => t.Kind is 'C' or 'M').DistinctBy(t => t.Path))
            if (t.Find(home) is { Class: null } none)
                notes.Add(none.Waits ? $"{t.Path} is not loaded yet" : $"there is no {t.Path}");
        var place = what == "" ? $"{home.Name} has to return" : $"{home.Name}: {what} has to be";
        var problem = $"{place} {Shown}, not {got}{(notes.Count > 0 ? $" ({string.Join(", ", notes)})" : "")}";
        throw RT.Err(RT.CTypeError, problem + HowToTurnOff(Backtrace.FileOf(home)));
    }

    /// <param name="Class">Null if there is no such class.</param>
    /// <param name="Space">Where the last name was looked for, null if not even that exists.</param>
    /// <param name="Waits">Whether an autoload would define it, or what it is in.</param>
    /// <param name="Exists">Whether there is a class although it cannot be had: it is not loaded yet, or has type arguments.</param>
    readonly record struct Found(RClass Class, RClass Space = null, bool Waits = false, bool Exists = false);

    /// <summary>One of the tests that <see cref="Encode"/> describes.</summary>
    sealed class Test
    {
        public readonly char Kind;

        /// <summary>Of the class it is about, or null.</summary>
        public readonly string Path;
        readonly string[] names;
        readonly int arguments;
        readonly string text;
        readonly BigInteger number;

        /// <summary>What Path meant, and when.</summary>
        sealed record Lookup(int Epoch, Cref From, Found Found);

        Lookup last;

        public Test(string test)
        {
            Kind = test[0];
            text = test[1..];
            if (Kind == 'G')
            {
                int space = text.IndexOf(' ');
                arguments = int.Parse(text[..space]);
                Path = text[(space + 1)..];
            }
            else if (Kind is 'C' or 'M')
                Path = text;
            else if (Kind == '#')
                number = BigInteger.Parse(text.Replace("_", ""));
            names = Path?.Split("::");
        }

        /// <param name="byClass">Set to false if another instance of the class may not fit.</param>
        public bool Fits(Value v, Code home, Value self, ref bool byClass)
        {
            switch (Kind)
            {
                case 'C':
                    // the code of a method looks at small Integers and Floats itself, whatever the name means there
                    if (Path is "Integer" or "::Integer" && v.O is null or RBig || Path is "Float" or "::Float" && v.IsFlo)
                        return true;
                    var c = Find(home).Class;
                    if (c != null && RT.ClassOf(v).Is(c))
                        return true;
                    byClass = false;
                    // what a method for .NET may return in place of the type, such as 1 for a Decimal
                    return c is NetClass net && RT.TryToNet(v, net.Type, out _) >= 0;
                case 'G':
                    return Generic(v, home);
                case 'M':
                    byClass = false;
                    return v.O is RClass given && Find(home).Class is { } wanted && given.Is(wanted);
                case 'I':
                    byClass = false;
                    return v.O == self.O && v.N == self.N || RT.ClassOf(v).Is(self.O as RClass ?? RT.ClassOf(self).Real());
                case 'K':
                    byClass = false;
                    return v.O is RClass k && k.Is(self.O as RClass ?? RT.ClassOf(self).Real());
                case ':':
                    byClass = false;
                    return v.O is RSymbol s && s.Name == text;
                case '#':
                    byClass = false;
                    return (v.O == null || v.O is RBig) && RT.BI(v) == number;
                case '"':
                    byClass = false;
                    return v.O is RString str && str.ToString() == text;
                default:
                    throw new InvalidOperationException("unknown type test " + Kind);
            }
        }

        /// <summary>Only the class counts: elements may change later, and looking at them all takes long.</summary>
        bool Generic(Value v, Code home)
        {
            var (c, space, _, _) = Find(home);
            if (c is not (null or NetClass))
                return RT.ClassOf(v).Is(c);
            if (c == null && space is not NetNamespace)
                return false;
            // Ruby collections and blocks are converted
            if (v.O is RArray or RHash or Proc or MethodObj)
                return true;
            if (v.O is not NetObject { Target: var target })
                return false;
            // KeyValuePair is a class as well
            if ((space as NetNamespace)?.FindGeneric(names[^1], arguments) is not { } definition)
                return c is NetClass known && known.Type.IsInstanceOfType(target); // System.Array stands for T[]
            bool Is(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == definition;
            for (var t = target.GetType(); t != null; t = t.BaseType)
                if (Is(t))
                    return true;
            return target.GetType().GetInterfaces().Any(Is);
        }

        /// <summary>Whether it is about a class that does not exist, as far as can be known without loading anything.</summary>
        public bool IsUnknown(Code home) => Path != null && Find(home) is { Class: null, Exists: false };

        /// <summary>Looks Path up from the code of the method.</summary>
        public Found Find(Code home)
        {
            int epoch = Volatile.Read(ref RT.ConstEpoch);
            if (last is { } l && l.Epoch == epoch && l.From == home.Cref)
                return l.Found;
            var found = Search(home);
            if (found.Class != null)
                last = new(epoch, home.Cref, found);
            return found;
        }

        /// <summary>
        /// It is no error if there is no such class: one that is not loaded, or only exists in RBS, has no instances. So nothing is
        /// loaded here either, as checking a value must not run other code.
        /// </summary>
        Found Search(Code home)
        {
            RClass at = null,
                space = null;
            for (int i = 0; i < names.Length; i++)
            {
                if (i == 0 && names[0] == "")
                {
                    at = RT.CObject;
                    continue;
                }
                if (i == names.Length - 1)
                    space = at;
                Value v = default;
                bool found;
                try
                {
                    found = at == null ? RT.PeekConstFrom(home, names[i], out v) : RT.PeekConst(at, names[i], out v);
                }
                catch (RubyError e) when (e.Exc.Class == RT.CNotImpl) // the name of a generic .NET type without its arguments
                {
                    return new(null, space, Exists: i == names.Length - 1);
                }
                if (!found)
                    return new(Path == "RubyString" ? RT.CString : null, space); // see "Strings" in interop.md
                at = v.O as RClass;
                if (at == null)
                    return new(null, space, v.O is Autoload, v.O is Autoload && i == names.Length - 1);
            }
            return new(at, space);
        }
    }
}

public static partial class RT
{
    /// <summary>Raises a TypeError if a value is not of its RBS type.</summary>
    /// <param name="home">The method.</param>
    [MethodImpl(256)]
    [CompiledCode(17)]
    public static void CheckType(Value v, TypeSite s, Code home, Value self)
    {
        if (v.O == null ? !s.KnowsIntegers : v.O.Class != s.Known && v.O.Class != s.Known2)
            if (!(s.KnowsSelf && v.O == self.O && v.N == self.N))
                s.Check(v, home, self);
    }

    /// <summary>The same for each of the values that * or ** has collected.</summary>
    [CompiledCode(17)]
    public static void CheckTypes(Value all, TypeSite s, Code home, Value self)
    {
        if (all.O is RArray a)
            foreach (var v in a.ToArray())
                CheckType(v, s, home, self);
        else if (all.O is RHash h)
            foreach (var (_, v) in h.Items())
                CheckType(v, s, home, self);
    }

    /// <summary>What code at a place means by a constant, without loading anything. See PeekOwnConst.</summary>
    internal static bool PeekConstFrom(Code home, string n, out Value v)
    {
        for (var c = home.Cref; c != null; c = c.P)
            if (PeekOwnConst(c.C, n, out v))
                return true;
        var k = home.Cref?.C is { } inner and not NetNamespace ? inner : CObject;
        return PeekConst(k, n, out v) || PeekConst(CObject, n, out v);
    }

    internal static bool PeekConst(RClass c, string n, out Value v)
    {
        if (TryNetConst(c, n, out v))
            return true;
        foreach (var a in c.Ancestors())
            if (PeekOwnConst(a, n, out v) || a is NetNamespace && TryNetConst(a, n, out v))
                return true;
        return false;
    }
}
