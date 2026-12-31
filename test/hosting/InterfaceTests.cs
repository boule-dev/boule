using System.Formats.Tar;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Boule.Runtime;
using Boule.Verneuil;
using Xunit;

namespace Boule.Tests;

/// <summary>
/// What compiled Ruby code uses of the runtime must stay, or DLLs that exist already stop working. What it means is tested by
/// test/compat/run.py.
/// </summary>
public class InterfaceTests
{
    const BindingFlags All =
        BindingFlags.Public
        | BindingFlags.NonPublic
        | BindingFlags.Static
        | BindingFlags.Instance
        | BindingFlags.DeclaredOnly;

    static string Root([CallerFilePath] string here = null) => Path.GetFullPath(Path.Combine(here, "../../.."));

    static string Name(Type t) =>
        t.IsGenericParameter ? t.Name
        : t.IsGenericType
            ? $"{t.FullName[..t.FullName.IndexOf('`')]}<{string.Join(", ", t.GetGenericArguments().Select(Name))}>"
        : t.FullName;

    static string Signature(MethodBase m) =>
        $"{(m.IsStatic ? "static " : "")}{(m.IsVirtual ? "virtual " : "")}{m.DeclaringType.FullName}.{m.Name}"
        + $"({string.Join(", ", m.GetParameters().Select(p => Name(p.ParameterType)))})"
        + (m is MethodInfo f ? " : " + Name(f.ReturnType) : "");

    /// <summary>The lines of the files in test/compat/interface, which the build counts.</summary>
    static string[] ListedSince() =>
        [
            .. Directory
                .GetFiles(Path.Combine(Root(), "test/compat/interface"), "*.txt")
                .SelectMany(File.ReadAllLines)
                .Where(l => l.Trim() != ""),
        ];

    static List<string> Lines()
    {
        var lines = new List<string>();
        foreach (var type in typeof(RT).Assembly.GetTypes().Concat(typeof(RubyEngine).Assembly.GetTypes()))
        {
            var marked = type.GetMembers(All)
                .OfType<MethodBase>()
                .Where(m => !m.IsStatic || !m.IsConstructor)
                .Select(m => (Member: m, Mark: CompiledCodeAttribute.Of(m)))
                .Where(m => m.Mark != null)
                .ToList();
            // a DLL can only use what is public, or protected in a base class
            Assert.All(
                marked,
                m => Assert.True(
                    type.IsVisible && (m.Member.IsPublic || m.Member.IsFamily && !type.IsSealed),
                    $"{Signature(m.Member)} has to be public"
                )
            );
            if (marked.Count == 0)
                continue;
            lines.AddRange(marked.Select(m => (m.Mark.Since > 0 ? $"{m.Mark.Since} " : "") + Signature(m.Member)));
            if (type.IsValueType)
                lines.Add($"struct {type.FullName}");
            // the classes in a DLL cannot implement what is added later
            foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (m.IsAbstract)
                    lines.Add($"abstract in {type.FullName}: {m.Name}");
        }
        return [.. lines.Distinct().Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The lists only grow, because their length gives the number of the interface. A member that goes, before version 1.0, gets
    /// another line, with "gone " before it.
    /// </summary>
    [Fact]
    public void ListIsUpToDate()
    {
        const string Gone = "gone ";
        const int LastByHand = CompiledCodeAttribute.LastByHand;
        var byHand = File.ReadAllLines(Path.Combine(Root(), "test/compat/interface.txt"));
        Assert.Equal($"interface {LastByHand}, oldest 1", byHand[0]); // this file does not change any more
        var since = ListedSince();
        int number = LastByHand + since.Length;
        var count = byHand.Skip(1).Concat(since).CountBy(l => l).ToDictionary();
        var before = count.Keys.Where(l => !l.StartsWith(Gone) && count[l] > count.GetValueOrDefault(Gone + l)).ToList();
        var now = Lines();
        Assert.All(
            now.Where(l => char.IsDigit(l[0])),
            l => Assert.True(int.Parse(l.Split(' ')[0]) <= LastByHand, $"new members have [CompiledCode] without a number: {l}")
        );
        var gone = before.Except(now).ToList();
        var added = now.Except(before).ToList();
        // two branches may have added the same member, each in a file of its own
        var lines = gone.SelectMany(l => Enumerable.Repeat(Gone + l, count[l] - count.GetValueOrDefault(Gone + l))).Concat(added).ToList();
        int after = number + lines.Count;
        Assert.True(
            gone.Count == 0 && !added.Exists(l => l.StartsWith("abstract")) || CompiledCodeAttribute.Oldest > number,
            "DLLs that exist already need these members as they were. Keep them, in a file Compat.cs if they are no longer used. "
                + "If only your branch has them, delete its file in test/compat/interface and make it again. "
                + $"Before version 1.0, CompiledCodeAttribute.Oldest can become {after} instead:\n"
                + string.Join("\n", gone.Concat(added.Where(l => l.StartsWith("abstract"))))
        );
        Assert.True(
            CompiledCodeAttribute.Oldest >= 1 && CompiledCodeAttribute.Oldest <= after,
            $"CompiledCodeAttribute.Oldest cannot be higher than the number of the interface, {after}. If a member only got another meaning, "
                + "raise that number with a line of your own; see test/compat/interface/README.md"
        );
        if (after == number)
        {
            Assert.True(number == CompiledCodeAttribute.Current, "test/compat/interface has changed since the last build; build again");
            return;
        }
        var name = Environment.GetEnvironmentVariable("UPDATE_INTERFACE") ?? "";
        Assert.True(
            name.Length > 1 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'),
            "test/compat/interface is not up to date. Run this test with UPDATE_INTERFACE=<subject of the change>, which writes a file "
                + "of that name there, then build again and commit it:\n"
                + string.Join("\n", lines)
        );
        File.AppendAllLines(Path.Combine(Root(), $"test/compat/interface/{name}.txt"), lines);
    }

    /// <summary>
    /// C extensions that are installed call these by name, and nobody compiles them again for a new Boule. Rilica only looks at names, so an old extension gets a
    /// MissingMethodException for other types as well.
    /// </summary>
    [Fact]
    public void ExtensionsKeepTheirFunctions()
    {
        var file = Path.Combine(Root(), "test/compat/extensions.txt");
        var listed = File.Exists(file) ? File.ReadAllLines(file) : [];
        var now = typeof(Boule.CApi.Api).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(Signature).Distinct().Order(StringComparer.Ordinal).ToList();
        var gone = listed.Except(now).ToList();
        Assert.True(
            gone.Count == 0,
            "extensions that are installed already need these functions as they were. If only your branch has them, take their lines out of test/compat/extensions.txt:\n" + string.Join("\n", gone)
        );
        if (now.Except(listed).ToList() is not { Count: > 0 } added)
            return;
        Assert.True(
            Environment.GetEnvironmentVariable("UPDATE_INTERFACE") is { Length: > 1 },
            "test/compat/extensions.txt is not up to date. Run this test with UPDATE_INTERFACE=<subject of the change>, which adds these functions, and commit it:\n" + string.Join("\n", added)
        );
        File.WriteAllLines(file, now);
    }

    static MemoryStream Compile(string source, string name)
    {
        var saved = new MemoryStream();
        lock (typeof(Compiler))
            Compiler.CompileTo(Loader.Parse(System.Text.Encoding.UTF8.GetBytes(source), "case.rb", types: true), "case.rb", saved, name);
        saved.Position = 0;
        return saved;
    }

    static IEnumerable<MemoryStream> CompiledCases()
    {
        _ = RubyEngine.Shared;
        // cases.txt and cases/*.txt
        var sources = Directory
            .GetFiles(Path.Combine(Root(), "test/differential"), "*.txt", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .SelectMany(f => File.ReadAllText(f).Split("### ", StringSplitOptions.RemoveEmptyEntries))
            .Select(c => c[(c.IndexOf('\n') + 1)..])
            .Append(File.ReadAllText(Bootstrap.PreludeSource));
        int files = 0;
        foreach (var source in sources)
        {
            MemoryStream dll;
            try
            {
                dll = Compile(source, "interface" + files);
            }
            catch (Exception e) when (e is NotSupportedException or RubyError)
            {
                continue; // uses eval, or is a syntax error
            }
            files++;
            yield return dll;
        }
        Assert.InRange(files, 90, int.MaxValue);
    }

    [Theory]
    [InlineData("System.Runtime", "needs .NET 99.0")]
    [InlineData("Boule.Runtime", "needs a newer version of Boule")]
    public void SaysWhichNewerAssemblyIsNeeded(string name, string expected)
    {
        _ = RubyEngine.Shared;
        var dll = Compile("p 1", "newer").ToArray();
        using (var file = new PEReader(new MemoryStream(dll)))
        {
            var reader = file.GetMetadataReader();
            int table = file.PEHeaders.MetadataStartOffset + reader.GetTableMetadataOffset(TableIndex.AssemblyRef);
            foreach (var handle in reader.AssemblyReferences)
                if (reader.GetString(reader.GetAssemblyReference(handle).Name) == name) // a row begins with the major version
                    dll[table + (MetadataTokens.GetRowNumber(handle) - 1) * reader.GetTableRowSize(TableIndex.AssemblyRef)] = 99;
        }
        var context = new AssemblyLoadContext(null, isCollectible: true);
        Assert.Null(Bootstrap.TryLoad(context, new MemoryStream(dll), out var problem));
        Assert.Equal(expected, problem);
        // it stays loaded, and names are looked up in everything that is
        Assert.Equal("NameError", Assert.Throws<RubyException>(() => RubyEngine.Shared.Eval("DotNet::System::Nope")).ClassName);
        GC.KeepAlive(context);
    }

    [Theory]
    [InlineData("11.0.0.0", "11.0.0", false)]
    [InlineData("11.0.0.0", "11.0.1", false)]
    [InlineData("11.0.0.0", "12.0.0", false)]
    [InlineData("12.0.0.0", "11.0.0", true)]
    [InlineData("12.0.0.0", "11.0.1", true)]
    [InlineData("11.1.0.0", "11.0.1", true)]
    public void ComparesDotNetVersions(string reference, string running, bool newer) =>
        Assert.Equal(newer, Bootstrap.NeedsNewer(Version.Parse(reference), Version.Parse(running)));

    [Fact]
    public void KnowsWhatItDidNotMake()
    {
        Assert.Null(Bootstrap.TryLoad(typeof(InterfaceTests).Assembly.Location, out var problem));
        Assert.Equal("was not made by 'boule build'", problem);
    }

    /// <summary>What a DLL uses of Boule.</summary>
    static List<MemberInfo> Used(Stream dll)
    {
        var context = new AssemblyLoadContext(null, isCollectible: true);
        var used = Used(dll, context);
        context.Unload();
        return used;
    }

    static unsafe List<MemberInfo> Used(Stream dll, AssemblyLoadContext context)
    {
        var assembly = context.LoadFromStream(dll);
        Assert.True(assembly.TryGetRawMetadata(out var blob, out int length));
        var reader = new MetadataReader(blob, length);
        foreach (var reference in reader.AssemblyReferences)
            Assert.NotEqual("System.Private.CoreLib", reader.GetString(reader.GetAssemblyReference(reference).Name));
        var used = reader
            .MemberReferences.Where(h => reader.GetMemberReference(h).Parent.Kind == HandleKind.TypeReference)
            .Select(h => assembly.ManifestModule.ResolveMember(MetadataTokens.GetToken(h)))
            .Where(m => m.Module.Assembly == typeof(RT).Assembly || m.Module.Assembly == typeof(RubyEngine).Assembly)
            .Where(m => m is not FieldInfo { Name: nameof(Value.O) } || m.DeclaringType != typeof(Value)) // the only field, see Lifetimes.cs
            .ToList();
        // a library has one more DLL inside for each of its files
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("boule/il/")))
            using (var inner = assembly.GetManifestResourceStream(name))
                used.AddRange(Used(inner));
        // and code that a DLL seldom needs is in another one
        if (assembly.GetManifestResourceStream(LateBlock.ResourceName) is { } packed)
            using (packed)
            {
                var blocks = new MemoryStream();
                using (var unpacked = new BrotliStream(packed, CompressionMode.Decompress))
                    unpacked.CopyTo(blocks);
                blocks.Position = 0;
                used.AddRange(Used(blocks, context));
            }
        return used;
    }

    /// <summary>The compiler checks most members itself. This also sees base classes and overrides.</summary>
    [Fact]
    public void CompiledCodeUsesNothingElse() =>
        Assert.Empty(
            CompiledCases()
                .SelectMany(Used)
                .Where(m => m is not MethodBase method || CompiledCodeAttribute.Of(method) == null)
                .Select(m => $"{m.DeclaringType}.{m.Name}")
                .Distinct()
        );

    /// <summary>Raises an error that says which syntax Boule does not know. Any syntax used for this would be supported one day.</summary>
    static readonly string[] NotTried =
    [
        "static Boule.Runtime.RT.NotSupported(System.String) : System.Void",
        "static Boule.CompilerServices.RubyProgram.Run(System.Type, System.String[]) : System.Int32", // runs a whole process; test/library/packages.py does that
    ];

    /// <summary>
    /// Otherwise nobody notices when a member gets another meaning. New members, which no saved DLL can have, need a snippet in
    /// test/differential, so that the next DLLs have it. save.py puts the list of the members there were next to the DLLs.
    /// </summary>
    [Fact]
    public void SavedDllsUseEveryMember()
    {
        var saved = new HashSet<string>();
        int newest = 0;
        foreach (var archive in Directory.GetFiles(Path.Combine(Root(), "test/compat"), "dlls.tar.gz", SearchOption.AllDirectories))
        {
            using var tar = new TarReader(new GZipStream(File.OpenRead(archive), CompressionMode.Decompress));
            while (tar.GetNextEntry(copyData: true) is { } entry)
            {
                saved.UnionWith(Used(entry.DataStream).Cast<MethodBase>().Select(Signature));
                entry.DataStream.Position = 0;
                var assembly = new AssemblyLoadContext(null, isCollectible: true).LoadFromStream(entry.DataStream);
                newest = Math.Max(newest, assembly.GetCustomAttribute<CompiledForAttribute>()?.Version ?? 0);
            }
        }
        Assert.InRange(newest, CompiledCodeAttribute.Oldest, CompiledCodeAttribute.Current);
        var current = CompiledCases().SelectMany(Used).Cast<MethodBase>().Select(Signature).ToHashSet();
        var listedThen = Directory
            .GetFiles(Path.Combine(Root(), "test/compat"), "members.txt", SearchOption.AllDirectories)
            .SelectMany(File.ReadAllLines)
            .ToHashSet();
        var missing = Lines()
            .Where(l => !l.StartsWith("struct ") && !l.StartsWith("abstract in "))
            .Select(l =>
            {
                var number = char.IsDigit(l[0]) ? l.Split(' ')[0] : "";
                return (Name: l[number.Length..].TrimStart(), Old: number != "" ? int.Parse(number) <= newest : listedThen.Contains(l));
            })
            .Where(m => !saved.Contains(m.Name) && (m.Old || !current.Contains(m.Name)))
            .Select(m => m.Name)
            .Except(NotTried);
        Assert.Empty(missing);
    }
}
