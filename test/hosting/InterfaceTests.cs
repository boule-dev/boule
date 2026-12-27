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
            lines.AddRange(marked.Select(m => $"{m.Mark.Since} {Signature(m.Member)}"));
            if (type.IsValueType)
                lines.Add($"struct {type.FullName}");
            // the classes in a DLL cannot implement what is added later
            foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                if (m.IsAbstract)
                    lines.Add($"abstract in {type.FullName}: {m.Name}");
        }
        return [.. lines.Distinct().Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void ListIsUpToDate()
    {
        var path = Path.Combine(Root(), "test/compat/interface.txt");
        var header = $"interface {CompiledCodeAttribute.Current}, oldest {CompiledCodeAttribute.Oldest}";
        var now = Lines().Prepend(header).ToArray();
        bool update = Environment.GetEnvironmentVariable("UPDATE_INTERFACE") != null;
        if (File.Exists(path))
        {
            var before = File.ReadAllLines(path);
            int last = int.Parse(before[0].Split(' ', ',')[1]);
            var gone = before.Skip(1).Except(now).ToList();
            var added = now.Skip(1).Except(before).ToList();
            Assert.True(
                gone.Count == 0 && !added.Exists(l => l.StartsWith("abstract")) || CompiledCodeAttribute.Oldest > last,
                "DLLs that exist already need these members as they were. Keep them, in a file Compat.cs if they are no longer used. "
                    + $"Before version 1.0, CompiledCodeAttribute.Oldest can become {last + 1} instead:\n"
                    + string.Join("\n", gone.Concat(added.Where(l => l.StartsWith("abstract"))))
            );
            Assert.True(
                added.TrueForAll(l => !char.IsDigit(l[0]) || int.Parse(l.Split(' ')[0]) > last),
                $"these members are new, so they need [CompiledCode({last + 1})], and CompiledCodeAttribute.Current as well:\n"
                    + string.Join("\n", added)
            );
            Assert.True(
                update || now.SequenceEqual(before),
                "test/compat/interface.txt is not up to date; run this test with UPDATE_INTERFACE=1 and commit it"
            );
        }
        else
            Assert.True(update, "test/compat/interface.txt is missing");
        if (update)
            File.WriteAllLines(path, now);
        foreach (var line in now.Skip(1).Where(l => char.IsDigit(l[0])))
            Assert.InRange(int.Parse(line.Split(' ')[0]), 1, CompiledCodeAttribute.Current);
        Assert.InRange(CompiledCodeAttribute.Oldest, 1, CompiledCodeAttribute.Current);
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
        "static Boule.Runtime.RT.SetError(System.Exception) : System.Void", // came and went between two sets of saved DLLs
    ];

    /// <summary>
    /// Otherwise nobody notices when a member gets another meaning. New members, which no saved DLL can have, need a snippet in
    /// test/differential, so that the next DLLs have it.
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
        var missing = Lines()
            .Where(l => char.IsDigit(l[0]))
            .Select(l => l.Split(' ', 2))
            .Where(l => !saved.Contains(l[1]) && !(int.Parse(l[0]) > newest && current.Contains(l[1])))
            .Select(l => l[1])
            .Except(NotTried);
        Assert.Empty(missing);
    }
}
