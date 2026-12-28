using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text;
using Boule.Build;
using Boule.Runtime;
using Xunit;

namespace Boule.Tests;

/// <summary>What the build accepts, and what happens when its DLLs load.</summary>
public sealed class BuilderTests : IDisposable
{
    static int count;
    readonly string directory = Directory.CreateTempSubdirectory("boule-test-").FullName;
    readonly string name = "Lib" + Interlocked.Increment(ref count);

    public BuilderTests() => _ = RubyEngine.Shared;

    public void Dispose() => Directory.Delete(directory, true);

    string Build(string source, Action<LibraryBuilder> configure = null, params (string Path, string Source)[] others)
    {
        var builder = new LibraryBuilder { Root = directory, Output = Path.Combine(directory, name + ".dll") };
        foreach (var (path, text) in others.Prepend((name.ToLowerInvariant() + ".rb", source)))
        {
            var file = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, text);
            builder.Files.Add(file);
        }
        configure?.Invoke(builder);
        var log = new StringWriter();
        bool built = builder.Build(log);
        Assert.Equal(!log.ToString().Contains("error"), built);
        return log.ToString().Replace(directory + "/", "").Trim();
    }

    Assembly Load(Func<byte[], byte[]> change = null)
    {
        var bytes = File.ReadAllBytes(Path.Combine(directory, name + ".dll"));
        return new AssemblyLoadContext(name).LoadFromStream(new MemoryStream(change?.Invoke(bytes) ?? bytes));
    }

    static object Call(Assembly assembly, string type, string method, params object[] args)
    {
        var target = assembly.GetType(type, true);
        return target.InvokeMember(
            method,
            BindingFlags.InvokeMethod | BindingFlags.Static | BindingFlags.Public | BindingFlags.DoNotWrapExceptions,
            null,
            null,
            args
        );
    }

    /// <summary>As if a version of Boule with another interface had compiled it.</summary>
    static Func<byte[], byte[]> ForInterface(int version) =>
        dll =>
        {
            using var library = new PEReader(new MemoryStream(dll));
            var metadata = library.GetMetadataReader();
            var resources = library.PEHeaders.CorHeader.ResourcesDirectory;
            Assert.True(library.PEHeaders.TryGetDirectoryOffset(resources, out int start));
            int changed = 0;
            foreach (var handle in metadata.ManifestResources)
            {
                var resource = metadata.GetManifestResource(handle);
                if (!metadata.GetString(resource.Name).StartsWith("boule/il/"))
                    continue;
                int at = start + (int)resource.Offset + 4;
                using var code = new PEReader(new MemoryStream(dll, at, BitConverter.ToInt32(dll, at - 4)));
                var inner = code.GetMetadataReader();
                foreach (var attribute in inner.GetAssemblyDefinition().GetCustomAttributes())
                {
                    var blob = inner.GetCustomAttribute(attribute).Value;
                    int offset =
                        at
                        + code.PEHeaders.MetadataStartOffset
                        + inner.GetHeapMetadataOffset(HeapIndex.Blob)
                        + inner.GetHeapOffset(blob);
                    // the length, the prolog 01 00, and the only argument
                    Assert.Equal(CompiledCodeAttribute.Current, BitConverter.ToInt32(dll, offset + 3));
                    BitConverter.TryWriteBytes(dll.AsSpan(offset + 3), version);
                    changed++;
                }
            }
            Assert.NotEqual(0, changed);
            return dll;
        };

    [Fact]
    public void OnlyProgramsHaveAnEntryPoint()
    {
        Assert.Empty(Build("X = 1"));
        Assert.Null(Load().EntryPoint);
        Assert.Empty(Build("X = 1", b => b.Entries.Add(new(b.Files[0]))));
        Assert.Equal(typeof(int), Load().EntryPoint.ReturnType);
    }

    // libraries have a directory that does not exist at all
    [Theory]
    [InlineData(true, true, "[[\"kinds\", \"m.rb\"], [\"a.rb\", \"b.rb\"], [\"kinds/a.rb\", \"kinds/b.rb\", \"m.rb\"], true, true, \"A = 1\", :kinds, Errno::EACCES, Errno::EACCES, Errno::EACCES, Errno::EEXIST, Errno::EACCES, Errno::ENOTDIR, true, false, true]")]
    [InlineData(true, false, "[[\"kinds\", \"m.rb\"], [\"a.rb\", \"b.rb\"], [\"kinds/a.rb\", \"kinds/b.rb\", \"m.rb\"], true, false, Errno::EACCES, :kinds, Errno::EACCES, Errno::EACCES, Errno::EACCES, Errno::EEXIST, Errno::EACCES, Errno::ENOTDIR, true, false, true]")]
    [InlineData(false, true, "[Errno::ENOENT, Errno::ENOENT, [], false, false, Errno::ENOENT, Errno::ENOENT]")]
    public void ProgramsSeeTheFilesInTheDll(bool list, bool embed, string expected)
    {
        var source = """
            module M
              def self.try
                yield
              rescue SystemCallError => e
                e.class
              end
              #: () -> String
              def self.look
                a = File.join(__dir__, "kinds/a.rb")
                [
                  try { Dir.children(__dir__).map { it.sub(/^lib\d+\.rb$/, "m.rb") }.sort },
                  try { Dir.new(File.join(__dir__, "kinds")).children.sort },
                  Dir.glob("**/*.rb", base: __dir__).map { it.sub(/^lib\d+\.rb$/, "m.rb") }.sort,
                  File.file?(a) && File.directory?(File.dirname(a)) && !File.exist?(a + "/") && !File.writable?(a) && File.stat(a).mtime <= Time.now,
                  File.readable?(a),
                  try { File.read(a) },
                  try { File.basename(File.dirname(File.realpath(a))).to_sym },
                  *(["w", "a", "r+", "wx"].map { |mode| try { File.write(a, "x", mode: mode) } } if File.exist?(a)),
                  *([try { File.delete(a) }, try { File.truncate(a, 0) }, try { File.chmod(0600, a) }, try { File.rename(a, a + "2") }].uniq if File.exist?(a)),
                  *([try { Dir.new(a) }, try { Dir.children(a) }].uniq if File.exist?(a)),
                  *([Dir.children("/_").include?(File.basename(__dir__)), Dir.empty?("/_"), Dir["/_/*"].include?(__dir__)] if File.exist?(a)),
                ].inspect
              end
            end
            """;
        Assert.Empty(Build(source, b => (b.ListFiles, b.EmbedSource) = (list, embed), ("kinds/a.rb", "A = 1"), ("kinds/b.rb", "B = 1")));
        Assert.Equal(expected, Call(Load(), "M", "Look"));
    }

    [Fact]
    public void AProgramStartsWithAnyOfItsFiles()
    {
        Assert.Empty(Build("X = 1", b => b.Entries.Add(new("bin/tool")), ("bin/tool", "Y = 1")));
        Assert.Contains("the main file bin/other is not part of the project", Build("X = 1", b => b.Entries.Add(new("bin/other"))));
    }

    [Theory]
    [InlineData("bin/tool", null, "bin/tool.rb", null, "the launcher bin/tool of bin/tool.rb is already that of bin/tool. Give it another name")]
    [InlineData("bin/tool", "tool", "bin/tool.rb", "Tool", "the launcher Tool of bin/tool.rb is already that of bin/tool")]
    [InlineData("bin/tool", "a", "bin/tool.rb", "a/b", "the launcher a/b of bin/tool.rb would be where the program has a directory")]
    [InlineData("bin/tool", "a/b/c", "bin/tool.rb", "a/b", "the launcher a/b of bin/tool.rb would be where the program has a directory")]
    [InlineData("bin/tool", "bin", "bin/tool.rb", null, "the launcher bin of bin/tool would be where the program has a directory")]
    [InlineData("bin/tool", "../tool", "bin/tool.rb", null, "the launcher ../tool of bin/tool has to be a path inside the program's directory")]
    [InlineData("bin/tool", "/tool", "bin/tool.rb", null, "the launcher /tool of bin/tool has to be a path inside the program's directory")]
    [InlineData("bin/tool", " ", "bin/tool.rb", null, "of bin/tool has to be a path inside the program's directory")]
    [InlineData("bin/tool", "a", "bin/tool.rb", "b/a", null)]
    [InlineData("bin/tool", "a", "bin/tool", "b", null)]
    public void LaunchersNeedDifferentPlaces(string file1, string launcher1, string file2, string launcher2, string problem)
    {
        var errors = Build("X = 1", b => b.Entries.AddRange([new(file1, launcher1), new(file2, launcher2)]), ("bin/tool", "Y = 1"), ("bin/tool.rb", "Z = 1"));
        if (problem == null)
            Assert.Empty(errors);
        else
            Assert.Contains(problem, errors);
    }

    [Fact]
    public void AnEntryIsARubyProgram()
    {
        string Try(string source) => Build("X = 1", b => b.Entries.Add(new("bin/tool")), ("bin/tool", source));
        Assert.Contains("bin/tool(1,1): error BOULE0001: this is not a Ruby program. Leave it out", Try("#!/bin/sh\necho ruby"));
        Assert.Contains("this is not a Ruby program", Try("#!/bin/sh"));
        Assert.Empty(Try("#!/usr/bin/env -S ruby -w\nX = 1"));
        Assert.Empty(Try("#!/usr/bin/env boule\nX = 1"));
    }

    [Theory]
    [InlineData(".dll")]
    [InlineData(".runtimeconfig.json")]
    public void ALauncherDoesNotReplaceAFileOfTheProgram(string end)
    {
        Assert.Contains("is the name of another file of the program", Build("X = 1", b => b.Entries.Add(new(b.Files[0], name + end))));
    }

    [Theory]
    [InlineData("#: (Strin) -> String\n  def self.a(x) = x", "(2,3): error BOULE0001: this type cannot be exported yet: Strin.")]
    [InlineData("#: (Set[String]) -> String\n  def self.a(x) = x", "(2,3): error BOULE0001: this type cannot be exported yet: Set[...]")]
    [InlineData("#: (Array) -> String\n  def self.a(x) = x", "(2,3): error BOULE0001: say what the Array holds, for example Array[String]")]
    [InlineData("#: (Array[Symbol]) -> String\n  def self.a(x) = x", "(2,3): error BOULE0001: this type cannot be exported yet: Symbol")]
    [InlineData("#: (Hash[String?, Integer]) -> String\n  def self.a(x) = x", "(2,3): error BOULE0001: nil cannot be a key")]
    [InlineData("#: (Array[String]) -> void\n  #: (Array[String?]) -> void\n  def self.a(x) = x", "two types that look the same to .NET: A(List<String>)")]
    [InlineData("#: (String -> String\n  def self.a(x) = x", "(2,3): error BOULE0001: RBS syntax error")]
    [InlineData("#: () -> String\n  def self.a(x) = x", "(2,3): error BOULE0001: the type does not fit the parameters of a")]
    [InlineData("# @rbs y: String\n  def self.a(x) = x", "(2,3): error BOULE0001: a has no parameter y")]
    [InlineData("# @rbs return: String\n  def self.a(x:) = x", "(3,1): error BOULE0001: a requires keyword arguments")]
    [InlineData("#: (String) { () -> void } -> String\n  def self.a(x) = x", "(2,3): error BOULE0001:")]
    [InlineData("#: () -> void\n  def self.a = nil\n  #: () -> void\n  def self.a! = nil", "error BOULE0001:")]
    [InlineData("def self.a(", "error BOULE0001:")]
    public void ReportsMistakesWithTheirPosition(string method, string expected)
    {
        var errors = Build($"module M{name}\n  {method}\nend\n");
        Assert.StartsWith(name.ToLowerInvariant() + ".rb(", errors);
        Assert.Contains(expected, errors);
    }

    [Theory]
    [InlineData("DateTim", "no referenced assembly has a public type System.DateTim")]
    [InlineData("Collections::Generic::List", "System.Collections.Generic.List needs 1 type argument in [ ]")]
    [InlineData("Uri[String]", "System.Uri has no type arguments")]
    [InlineData("Console", "System.Console has no instances")]
    [InlineData("Collections::Generic::List[DotNet::System::Console]", "System.Console has no instances")]
    [InlineData("Void", "System.Void has no instances")]
    [InlineData("Span[Integer]", "System.Span only lives on the stack")]
    [InlineData("Nullable[String]", "System.String cannot be the type argument T of System.Nullable")]
    [InlineData("WeakReference[Integer]", "System.Int64 cannot be the type argument T of System.WeakReference")]
    [InlineData("Lazy[Symbol]", "this type cannot be exported yet: Symbol")]
    public void ReportsNetTypesThatCannotBeUsed(string type, string error) =>
        Assert.StartsWith(
            $"{name.ToLowerInvariant()}.rb(2,3): error BOULE0001: {error}",
            Build($"module M\n  #: (DotNet::System::{type}) -> void\n  def self.a(x) = x\nend")
        );

    [Theory]
    [InlineData("Int64", "Integer")]
    [InlineData("Boolean", "bool")]
    [InlineData("String", "Symbol")]
    [InlineData("Object", "untyped")]
    [InlineData("Nullable[Integer]", "Integer?")]
    [InlineData("Collections::Generic::IList[DotNet::System::Uri]", "Array[DotNet::System::Uri]")]
    [InlineData("Uri", "DotNet::System::Uri?")]
    public void NoticesTheSameNetTypeUnderTwoNames(string one, string other) =>
        Assert.Contains(
            "two types that look the same to .NET",
            Build($"module M\n  #: (DotNet::System::{one}) -> void\n  #: ({other}) -> void\n  def self.a(x) = x\nend")
        );

    /// <summary>The block of an each that is a loop has a class only in an assembly inside the DLL.</summary>
    [Fact]
    public void ABlockCanRunAsACallAlthoughItIsALoop()
    {
        Assert.Equal(
            "",
            Build(
                """
                module Sums
                  #: (Integer, bool) -> String
                  def self.sum(n, set)
                    s = 0
                    all = (1..n).to_a
                    (set ? Set.new(all) : all).each { |x| (set ? Set[x] : [x]).each { |y| s += y } }
                    s.to_s
                  end
                end
                """
            )
        );
        var library = Load();
        Assert.Equal("6", Call(library, "Sums", "Sum", 3L, false));
        Assert.Equal("6", Call(library, "Sums", "Sum", 3L, true));
    }

    [Fact]
    public void DifferentNetTypesAreOverloads()
    {
        string[] types = ["Integer", "Int32", "Uri", "Collections::Generic::List[Integer]", "Array[Integer]", "Environment::SpecialFolder"];
        var comments = types.Select(t => $"  #: ({(t == "Integer" ? t : "DotNet::System::" + t)}) -> String\n").Append("  #: (Array[Integer]) -> String\n");
        Assert.Equal("", Build($"module M{name}\n{string.Concat(comments)}  def self.a(x) = x.class.name\nend"));
        var library = Load();
        Assert.Equal("Integer", Call(library, "M" + name, "A", 1));
        Assert.Equal("DotNet::System::Uri", Call(library, "M" + name, "A", new Uri("http://a")));
        Assert.Equal("DotNet::System::Environment::SpecialFolder", Call(library, "M" + name, "A", Environment.SpecialFolder.Desktop));
    }

    public enum Size
    {
        Small,
        Large,
    }

    [Fact]
    public void FindsTypesOfReferencedAssembliesAndConstantsForThem()
    {
        void Reference(LibraryBuilder b) => b.References.Add(typeof(BuilderTests).Assembly.Location);
        var source = $"""
            Tests = DotNet::Boule::Tests
            module M{name}
              Uri = String
              module Inner
                #: (Size, Tests::BuilderTests::Size) -> Size
                def self.pick(a, b) = [a, b].max_by(&:to_s)
                #: (Uri) -> ::Uri
                def self.uri(x) = DotNet::System::Uri.new(x)
              end
            end
            """;
        // constants of another file are known too
        Assert.Equal("", Build(source, Reference, ("a.rb", "Size = Tests::BuilderTests::Size\nUri = DotNet::System::Uri\nmodule Loop\n  A = B\n  B = A\nend")));
        var library = Load();
        var inner = library.GetType("M" + name + "+Inner", true);
        Assert.Equal(typeof(Size), inner.GetMethod("Pick").ReturnType);
        Assert.Equal(Size.Small, Call(library, "M" + name + "+Inner", "Pick", Size.Small, Size.Large));
        Assert.Equal(new Uri("http://a"), Call(library, "M" + name + "+Inner", "Uri", "http://a"));
    }

    [Theory]
    [InlineData("class Day; end")]
    [InlineData("Day = Struct.new(:a)")]
    [InlineData("Day, Other = 1, 2")]
    [InlineData("module Day; Sub = 1; end")]
    [InlineData("Day = DotNet::System::Uri\n  Day = DotNet::System::DateTime")]
    public void AConstantOfTheProjectHidesOneAroundIt(string definition) =>
        Assert.Contains(
            "this type cannot be exported yet: Day.",
            Build($"Day = DotNet::System::DateTime\nmodule M\n  {definition}\n  #: (Day) -> void\n  def self.a(x) = x\nend")
        );

    [Fact]
    public void AModuleWrittenAsAPathDoesNotSeeTheConstantsOfTheOuterOne() =>
        Assert.Contains(
            "this type cannot be exported yet: Day.",
            Build("module A\n  Day = DotNet::System::DateTime\nend\nmodule A::B\n  #: (Day) -> void\n  def self.a(x) = x\nend")
        );

    [Theory]
    [InlineData("Day = Day")]
    [InlineData("Day = ::Day")]
    [InlineData("M::Day = DotNet::System::DateTime")]
    [InlineData("Day ||= DotNet::System::DateTime")]
    [InlineData("Day = (DotNet::System::DateTime)")]
    [InlineData("Other = Day = DotNet::System::DateTime")]
    [InlineData("class Day; def shout = 1; end")] // reopens it at the top level below
    public void FollowsConstantsHoweverTheyAreWritten(string definition)
    {
        var inside = definition.StartsWith("class") ? "" : definition;
        var top = definition.StartsWith("class") ? definition : "";
        Assert.Equal("", Build($"Day = DotNet::System::DateTime\n{top}\nmodule M\n  {inside}\n  #: (Day) -> void\n  def self.a(x) = x\nend"));
        Assert.Equal(typeof(DateTime), Load().GetType("M").GetMethod("A").GetParameters()[0].ParameterType);
    }

    [Fact]
    public void AssignsToAModuleThatComesLater()
    {
        Assert.Equal(
            "",
            Build(
                "Day = DotNet::System::DateTime\nmodule M\n  class << self\n    Uri = 1\n  end\n  Uri = DotNet::System::Uri\n  #: (Day, Uri) -> void\n  def self.a(x, y) = x\nend",
                null,
                ("a.rb", "M::Day = DotNet::System::Uri")
            )
        );
        Assert.Equal([typeof(Uri), typeof(Uri)], Load().GetType("M").GetMethod("A").GetParameters().Select(p => p.ParameterType));
    }

    [Fact]
    public void ReopeningAClassOfRubyInsideAModuleChangesNoType() =>
        Assert.Equal("", Build("module M\n  class ::String; def shout = upcase; end\n  #: (String) -> String\n  def self.a(x) = x\nend"));

    [Fact]
    public void RubyStringStaysATypeWhenRubyCodeDefinesIt()
    {
        Assert.Equal("", Build("RubyString = String\nclass String; def shout = upcase; end\nmodule M\n  #: (RubyString) -> String\n  def self.a(x) = x\nend"));
        var method = Assert.Single(Load().GetType("M").GetMethods(), m => m.Name == "A");
        Assert.Equal((typeof(RubyString), typeof(string)), (method.GetParameters()[0].ParameterType, method.ReturnType));
    }

    [Fact]
    public void ReportsOnlyTheSyntaxErrorOfAFileThatOthersNeed()
    {
        var log = Build("module M\n  #: (Day) -> void\n  def self.a(x) = x\nend", null, ("a.rb", "Day = DotNet::System::DateTime\ndef ("));
        Assert.StartsWith("a.rb(2,5): error BOULE0001: ", log);
        Assert.DoesNotContain("Day", log);
    }

    public class NeedsXunit : FactAttribute;

    [Theory]
    [InlineData("Tests::NeedsXunit")]
    [InlineData("DotNet::System::Lazy[Tests::NeedsXunit]")]
    public void ReportsAMissingAssembly(string type) =>
        Assert.Contains(
            "rb(3,3): error BOULE0001: Boule.Tests.BuilderTests.NeedsXunit needs the assembly xunit.core, which the project does not reference",
            Build(
                $"module M\n  Tests = DotNet::Boule::Tests::BuilderTests\n  #: ({type}) -> void\n  def self.a(x) = x\nend",
                b => b.References.Add(typeof(BuilderTests).Assembly.Location)
            )
        );

    [Fact]
    public void ANetTypeWithoutNamespaceIsNotMistakenForARubyType() =>
        Assert.Equal(
            "",
            Build(
                "module M\n  #: (DotNet::Long) -> void\n  #: (Integer) -> void\n  def self.a(x) = x\nend",
                b => b.References.Add(typeof(Long).Assembly.Location)
            )
        );

    string Declarations(string source, Action<LibraryBuilder> configure = null)
    {
        var file = Path.Combine(directory, "sig", "net.rbs");
        Assert.Equal("", Build(source, b => { b.NetRbs = file; configure?.Invoke(b); }));
        return File.ReadAllText(file);
    }

    /// <summary>The lines of one declaration, without the indentation.</summary>
    static string[] Declaration(string rbs, string start)
    {
        var lines = rbs.Split('\n');
        int at = Array.FindIndex(lines, l => l.StartsWith(start));
        Assert.True(at >= 0, start + " is not declared");
        return [.. lines.Skip(at).TakeWhile(l => l != "end").Select(l => l.Trim())];
    }

    [Fact]
    public void DeclaresNetTypesTheWayRubySeesThem()
    {
        var rbs = Declarations(
            """
            module M
              Generic = DotNet::System::Collections::Generic
              #: (DotNet::System::DateTime, Generic::List[Integer], Generic::Dictionary[String, Integer]) -> void
              def self.a(x, y, z) = DotNet::System::FormatException.new("x")
            end
            """
        );
        var date = Declaration(rbs, "class DotNet::System::DateTime < DotNet::System::ValueType");
        Assert.Contains("MaxValue: DotNet::System::DateTime", date);
        Assert.Contains("def AddDays: ((::Float | ::Integer) value) -> DotNet::System::DateTime", date);
        Assert.Contains("alias add_days AddDays", date);
        Assert.Contains("def self.IsLeapYear: (::Integer year) -> bool", date);
        Assert.Contains("def Year: () -> ::Integer", date);
        Assert.DoesNotContain(date, l => l.Contains("TryParse") || l.Contains("Year="));
        var list = Declaration(rbs, "class DotNet::System::Collections::Generic::List[unchecked out Item] < ::Array[Item]");
        Assert.Contains(list, l => l.StartsWith("def Sort: "));
        Assert.DoesNotContain("alias sort Sort", list); // Array's own
        Assert.DoesNotContain(list, l => l.StartsWith("def initialize") || l.StartsWith("def ConvertAll"));
        Declaration(rbs, "class DotNet::System::Collections::Generic::Dictionary[unchecked out TKey, unchecked out TValue] < ::Hash[TKey, TValue]");
        Declaration(rbs, "class DotNet::System::Exception < ::StandardError");
        Declaration(rbs, "class DotNet::System::TimeSpan"); // DateTime mentions it
        Assert.DoesNotContain("System::Reflection::Assembly ", rbs);
    }

    [Theory]
    [InlineData("def self.a = DotNet::System::Text::Rune", "class DotNet::System::Text::Rune")]
    [InlineData("include DotNet::System::Text\n  def self.a = Rune", "class DotNet::System::Text::Rune")]
    [InlineData("T = DotNet::System::Text\n  module In; X = T::Rune; end", "class DotNet::System::Text::Rune")]
    [InlineData("T = DotNet::System::Text\n  #: (Array[T::Rune?]) -> void\n  def a(x) = 1", "class DotNet::System::Text::Rune")]
    [InlineData("#: () -> DotNet::System::Int32\n  def self.a = 1", "class DotNet::System::Int32 = ::Integer")]
    [InlineData("def self.a = DotNet::System::Environment::SpecialFolder::Desktop", "class DotNet::System::Environment::SpecialFolder")]
    [InlineData("#: (DotNet::System::Threading::Tasks::Task[Integer]) -> void\n  def self.a(x) = 1", "class DotNet::System::Threading::Tasks::Task[unchecked out TResult = untyped]")]
    public void FindsTheNetTypesOfAProject(string code, string declared) => Declaration(Declarations($"module M\n  {code}\nend"), declared);

    public class SameAlias
    {
        public string URL => "";
        public int Url => 1;
        public static NeedsXunit Missing(NeedsXunit x) => x;
    }

    [Fact]
    public void DeclaresOneAliasForTwoMembersAndNothingWithoutItsAssembly()
    {
        var rbs = Declarations(
            "# DotNet::Boule::Tests::BuilderTests::NeedsXunit\nmodule M\n  # DotNet::Boule::Tests::BuilderTests::SameAlias, DotNet::System::DayOfWeek\nend",
            b => b.References.Add(typeof(BuilderTests).Assembly.Location)
        );
        var type = Declaration(rbs, "class DotNet::Boule::Tests::BuilderTests::SameAlias");
        Assert.Single(type, l => l.StartsWith("alias url"));
        Assert.Contains("alias url URL", type);
        Assert.Contains("def self.Missing: (untyped x) -> untyped", type);
        Assert.DoesNotContain("::NeedsXunit", rbs);
        Assert.Contains("alias self.friday self.Friday", Declaration(rbs, "class DotNet::System::DayOfWeek"));
    }

    public class Tracks : IReadOnlyList<int>
    {
        public int Count => 0;
        public int this[int i] => i;

        public void Clear() { }

        public void Sort() { }

        public IEnumerator<int> GetEnumerator() => throw new NotSupportedException();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public class EditableTracks : Tracks, IList<int>
    {
        public new int this[int i] { get => i; set { } }
        public bool IsReadOnly => false;

        public void Add(int x) { }

        public bool Contains(int x) => false;

        public void CopyTo(int[] to, int at) { }

        public int IndexOf(int x) => -1;

        public void Insert(int i, int x) { }

        public bool Remove(int x) => false;

        public void RemoveAt(int i) { }
    }

    public abstract class Settings : IReadOnlyDictionary<string, int>
    {
        public abstract int Count { get; }
        public abstract int this[string key] { get; }
        public abstract IEnumerable<string> Keys { get; }
        public abstract IEnumerable<int> Values { get; }

        public abstract bool ContainsKey(string key);

        public abstract bool TryGetValue(string key, out int value);

        public abstract IEnumerator<KeyValuePair<string, int>> GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public void Update() { }
    }

    public abstract class ListedSettings : Settings, IReadOnlyList<int>
    {
        public int this[int i] => i;

        IEnumerator<int> IEnumerable<int>.GetEnumerator() => throw new NotSupportedException();
    }

    public abstract class Both : Tracks, IReadOnlyDictionary<string, int>
    {
        public abstract int this[string key] { get; }
        public abstract IEnumerable<string> Keys { get; }
        public abstract IEnumerable<int> Values { get; }

        public abstract bool ContainsKey(string key);

        public abstract bool TryGetValue(string key, out int value);

        IEnumerator<KeyValuePair<string, int>> IEnumerable<KeyValuePair<string, int>>.GetEnumerator() =>
            throw new NotSupportedException();
    }

    [Fact]
    public void DeclaresReadOnlyCollectionsAsArrayAndHash()
    {
        const string tests = "DotNet::Boule::Tests::BuilderTests::";
        string[] names = ["Tracks", "EditableTracks", "Settings", "ListedSettings", "Both"];
        var rbs = Declarations(
            "module M\n" + string.Concat(names.Select(n => $"  # {tests}{n}\n")) + "end",
            b => b.References.Add(typeof(BuilderTests).Assembly.Location)
        );
        var tracks = Declaration(rbs, $"class {tests}Tracks < ::Array[::Integer]");
        Assert.Contains("alias clear Clear", tracks); // Array's could only raise
        Assert.Contains("def Sort: () -> void", tracks);
        Assert.DoesNotContain("alias sort Sort", tracks);
        Declaration(rbs, $"class {tests}EditableTracks < {tests}Tracks");
        Assert.Contains("alias update Update", Declaration(rbs, $"class {tests}Settings < ::Hash[::String, ::Integer]"));
        Declaration(rbs, $"class {tests}ListedSettings < {tests}Settings"); // stays what its base class is
        Declaration(rbs, $"class {tests}Both < {tests}Tracks");
    }

    [Fact]
    public void DeclaresNothingElse() => Assert.DoesNotContain("module DotNet::", Declarations("module M\n  # A String.\n  def self.a = String\nend"));

    [Fact]
    public void WarnsAboutChangingANetString() =>
        Assert.Contains("BOULE0003", Build("module M\n  #: (DotNet::System::String) -> void\n  def self.a(x) = x << 'a'\nend"));

    [Theory]
    [InlineData("class << self\n    #: () -> void\n    def a = nil\n  end", 4)]
    [InlineData("#: () -> void\n  def M.a = nil", 3)]
    [InlineData("module_function\n  #: () -> void\n  def a = nil", 4)]
    [InlineData("extend self\n  #: () -> void\n  def a = nil", 4)]
    [InlineData("#: () -> void\n  module_function def a = nil", 3)]
    [InlineData("if true\n    #: () -> void\n    def self.a = nil\n  end", 4)]
    [InlineData("#: () -> void\n\n  def self.a = nil", 2)]
    public void WarnsAboutTypesThatExportNothing(string method, int line) =>
        Assert.Matches($"^{name.ToLowerInvariant()}\\.rb\\({line},1\\): warning BOULE0002: [^\n]*$", Build($"module M\n  {method}\nend"));

    [Theory]
    [InlineData("x << 'a'", "<<")]
    [InlineData("puts(x)\n    [1].each { |i| x.concat(i.to_s) }", "concat", 5)]
    [InlineData("(x[0] = 'a') if x.size > 1", "[]=")]
    [InlineData("x[0] ||= 'a'", "[]=")]
    [InlineData("x&.upcase!", "upcase!")]
    [InlineData("[1].each { |x| x << 1 }; x.clear", "clear")]
    [InlineData("(x) << 'a'", "<<")]
    [InlineData("x << 'a'; x = x + 'b'", "<<")]
    [InlineData("x = x << 'a'", "<<")]
    public void WarnsAboutChangingAParameter(string body, string method, int line = 4)
    {
        var log = Build($"module M\n  #: (String?) -> void\n  def self.a(x)\n    {body}\n  end\nend");
        Assert.StartsWith($"{name.ToLowerInvariant()}.rb({line},1): warning BOULE0003: {method} changes x, ", log);
        Assert.DoesNotContain('\n', log);
        log = Build($"module M\n  # @rbs x: String\n  def self.a(x)\n    {body}\n  end\nend");
        Assert.Contains($"({line},1): warning BOULE0003: {method} changes x, ", log);
    }

    [Fact]
    public void WarnsAboutADefaultButNotWhenThereAreOtherTypes()
    {
        Assert.Contains("rb(3,1): warning BOULE0003", Build("module M\n  #: (String, ?String) -> void\n  def self.a(x, y = x << 'a') = nil\nend"));
        Assert.Equal("", Build("module M\n  #: (String) -> void\n  #: (Array[Integer]) -> void\n  def self.a(x) = x.is_a?(Array) && x << 1\nend"));
    }

    [Theory]
    [InlineData("(+x) << 'a'")]
    [InlineData("x + 'a'")]
    [InlineData("x = x.dup; x << 'a'")]
    [InlineData("x << 'a' unless x.frozen?")]
    [InlineData("[+''].each { |x| x << 'a' }")]
    [InlineData("y << 1")]
    [InlineData("def self.b(x) = x << 1")]
    [InlineData("x != 'a' && !x")]
    public void DoesNotWarnAboutChangingSomethingElse(string body) =>
        Assert.Equal("", Build($"module M\n  #: (String, Array[Integer]) -> void\n  def self.a(x, y)\n    {body}\n  end\nend"));

    [Theory]
    [InlineData("(RubyString) -> String", "")]
    [InlineData("%a{pure} (RubyString?) -> RubyString?", "")]
    [InlineData("(String) -> String\n  #: (RubyString) -> String", "two types that look the same to .NET: A(RubyString)")]
    [InlineData("(String) -> String\n  #: (Symbol) -> String", "two types that look the same to .NET: A(String)")]
    public void AcceptsRubyStringAsAType(string type, string error)
    {
        var log = Build($"module M\n  #: {type}\n  def self.a(x) = x.clear\nend");
        if (error == "")
            Assert.Equal("", log);
        else
            Assert.Contains(error, log);
    }

    [Theory]
    [InlineData("#: () -> void\n  def a = nil")]
    [InlineData("class << self\n    private\n    #: () -> void\n    def a = nil\n  end")]
    [InlineData("#: () -> void\n  private_class_method def self.a = nil")]
    [InlineData("class << self\n    # @rbs skip\n    def a = nil\n  end")]
    [InlineData("# A comment.\n\n  def self.a = nil")]
    public void DoesNotWarnWhenNothingWasMeantToBeExported(string method) =>
        Assert.Equal("", Build($"module M\n  {method}\nend"));

    [Theory]
    [InlineData("'a'")]
    [InlineData(":a, 'b'")]
    [InlineData("%i[a b]")]
    public void PrivateMethodsAreNotExported(string names)
    {
        Assert.Equal("", Build($"module M{name}\n  #: () -> Integer\n  def self.a = 1\n  def self.b = 1\n  private_class_method {names}\n  #: () -> Integer\n  def self.c = 3\nend"));
        var library = Load();
        Assert.Equal(3L, Call(library, "M" + name, "C"));
        Assert.Null(library.GetType("M" + name).GetMethod("A"));
    }

    const string Typed = "\n  #: (Integer) -> String\n  def self.a(x) = x == 1 ? 'a' : nil\n  #: () -> Integer\n  def self.b = a('b').size\n";

    [Fact]
    public void MethodsCheckTheirTypes()
    {
        Assert.Equal("", Build($"module M{name}{Typed}end"));
        var library = Load();
        Assert.Equal("a", Call(library, "M" + name, "A", 1L));
        Assert.Equal("a has to return String, not nil", Assert.Throws<RubyException>(() => Call(library, "M" + name, "A", 2L)).Message);
        Assert.Equal("a: x has to be Integer, not String", Assert.Throws<RubyException>(() => Call(library, "M" + name, "B")).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the DLL only has the source of a file with eval
    public void AProjectCanTurnTheChecksOff(bool usesEval)
    {
        Assert.Equal("", Build($"module M{name}{Typed}  def self.c = {(usesEval ? "eval('1')" : "1")}\nend", b => b.RbsChecks = false));
        var library = Load();
        Assert.Contains("NoMethodError", Assert.Throws<RubyException>(() => Call(library, "M" + name, "B")).ToString());
    }

    [Fact]
    public void WarnsAboutTypesItCannotCheck()
    {
        Assert.Equal(
            $"{name.ToLowerInvariant()}.rb(3,1): warning BOULE0006: RBS: the type does not fit the parameters; the types of a are not checked",
            Build($"class C{name}\n  # with a comment\n  #: (Integer, Integer) -> void\n  def a(x) = 1\n\n  #:nodoc:\n  def b = 1\nend")
        );
    }

    [Theory]
    [InlineData("String")]
    [InlineData("Integer")]
    [InlineData("bool")]
    public void NilNeedsANullableType(string type)
    {
        Assert.Equal("", Build($"module M{name}\n  #: () -> {type}\n  def self.a = nil\n  #: () -> {type}?\n  def self.b = nil\n  #: () -> untyped\n  def self.c = nil\nend", b => b.RbsChecks = false));
        var library = Load();
        Assert.Contains("but returned nil", Assert.Throws<InvalidCastException>(() => Call(library, "M" + name, "A")).Message);
        Assert.Null(Call(library, "M" + name, "B"));
        Assert.True(((RubyValue)Call(library, "M" + name, "C")).IsNil);
    }

    [Fact]
    public void NeedsToKnowWhichFileRunsFirst()
    {
        void Rename(LibraryBuilder b) => b.Output = Path.Combine(directory, "Other.dll");
        Assert.Contains("which file is to run first?", Build("", Rename, ("b.rb", "")));
        Assert.Equal("", Build("", b => { Rename(b); b.Main = "b.rb"; }, ("b.rb", "")));
    }

    [Fact]
    public void AMethodCannotShareTheNameOfAModule() =>
        Assert.Contains(
            "M.tax and M::Tax would have the same name",
            Build("module M\n  #: () -> void\n  def self.tax = nil\n  module Tax\n    #: () -> void\n    def self.on = nil\n  end\nend")
        );

    [Theory]
    [InlineData(CompiledCodeAttribute.Current + 1)]
    [InlineData(CompiledCodeAttribute.Oldest - 1)]
    public void SourceTakesOverWhenTheInterfaceDoesNotFit(int version)
    {
        Assert.Equal("", Build($"module M{name}\n  #: () -> Integer\n  def self.one = 1\nend"));
        Assert.Equal(1L, Call(Load(ForInterface(version)), "M" + name, "One"));
    }

    [Theory]
    [InlineData(CompiledCodeAttribute.Current + 1, "needs a newer version of Boule, and does not contain its source")]
    [InlineData(CompiledCodeAttribute.Oldest - 1, "too old for this one, and does not contain its source")]
    public void WithoutSourceTheInterfaceHasToFit(int version, string problem)
    {
        Assert.Equal("", Build($"module M{name}\n  #: () -> Integer\n  def self.one = 1\nend # secret", b => b.EmbedSource = false));
        Assert.False(File.ReadAllBytes(Path.Combine(directory, name + ".dll")).AsSpan().IndexOf("# secret"u8) >= 0);
        var e = Assert.Throws<RubyException>(() => Call(Load(ForInterface(version)), "M" + name, "One"));
        Assert.Contains(problem, e.Message);
    }

    [Fact]
    public void RunsWithoutItsSource()
    {
        Assert.Equal("", Build($"module M{name}\n  #: () -> Integer\n  def self.one = 1\nend", b => b.EmbedSource = false));
        Assert.Equal(1L, Call(Load(), "M" + name, "One"));
    }

    [Fact]
    public void IsNoProgram()
    {
        Assert.Equal("", Build($"module M{name}\n  #: () -> Integer\n  def self.one = 1\nend"));
        using var dll = File.OpenRead(Path.Combine(directory, name + ".dll"));
        Assert.Null(Boule.Verneuil.Bootstrap.TryLoad(new AssemblyLoadContext(name), dll, out var problem));
        Assert.Equal("is a library for .NET programs, not a program", problem);
    }

    [Fact]
    public void EvalNeedsTheSource() =>
        Assert.Contains("needs its source", Build("eval('1')", b => b.EmbedSource = false));

    public static TheoryData<string, string> Strings =>
        new()
        {
            { "'x'.instance_eval('n')", "instance_eval" },
            { "String.class_eval('n')", "class_eval" },
            { "'x'&.instance_eval('n')", "instance_eval" },
            { "'x'.send(:instance_eval, 'n')", "instance_eval" },
            { "('x'.instance_eval('return 5'); 6)", "instance_eval" },
            { "method(:eval).call('n')", "eval" },
            { "eval(*['n'])", "eval" },
        };

    string UsingString(string code) => $"module M{name}\n  #: (Integer) -> Integer\n  def self.one(n) =\n    {code}\nend";

    [Theory]
    [MemberData(nameof(Strings))]
    public void StringsSeeVariables(string code, string method)
    {
        Assert.Contains(method, code);
        Assert.Equal("", Build(UsingString(code)));
        Assert.Equal(5L, Call(Load(), "M" + name, "One", 5L));
    }

    [Theory]
    [MemberData(nameof(Strings))]
    public void WithoutTheSourceStringsSeeNoVariables(string code, string method)
    {
        Assert.Equal(
            $"{name.ToLowerInvariant()}.rb(4,1): warning BOULE0004: a string given to {method} sees no local variables in a DLL without its source",
            Build(UsingString(code), b => b.EmbedSource = false)
        );
        var library = Load();
        if (code.Contains("return"))
            Assert.Contains("unexpected return", Assert.Throws<RubyException>(() => Call(library, "M" + name, "One", 5L)).Message);
        else
            Assert.Contains("'n'", Assert.Throws<RubyException>(() => Call(library, "M" + name, "One", 5L)).Message);
    }

    [Fact]
    public void BlocksNeedNoSource() =>
        Assert.Equal("", Build("'x'.instance_eval { size }\n'x'.instance_eval(&:size)", b => b.EmbedSource = false));

    [Fact]
    public void TriesAgainAfterAFailedLoad()
    {
        Assert.Equal("", Build($"raise 'not yet' unless $ready\nmodule M{name}\n  #: () -> Integer\n  def self.one = 1\nend"));
        var library = Load();
        Assert.Equal("not yet", Assert.Throws<RubyException>(() => Call(library, "M" + name, "One")).Message);
        RubyEngine.Shared.Eval("$ready = true");
        Assert.Equal(1L, Call(library, "M" + name, "One"));
    }

    public static Action CallBack;

    [Fact]
    public void TriesAgainWhenItWasCalledWhileLoading()
    {
        Assert.Equal("", Build($"module M{name}\n  #: () -> Integer\n  def self.one = 1\nend\nDotNet::Boule::Tests::BuilderTests.CallBack.Invoke\nraise 'not yet' unless $ready_now\nmodule M{name}\n  #: () -> Integer\n  def self.two = 2\nend"));
        var library = Load();
        CallBack = () => Assert.Equal(1L, Call(library, "M" + name, "One"));
        for (int i = 0; i < 2; i++)
            Assert.Equal("not yet", Assert.Throws<RubyException>(() => Call(library, "M" + name, "One")).Message);
        RubyEngine.Shared.Eval("$ready_now = true");
        Assert.Equal(1L, Call(library, "M" + name, "One"));
        Assert.Equal(2L, Call(library, "M" + name, "Two"));
    }

    /// <summary>Fails instead of hanging the test run.</summary>
    static T Soon<T>(Func<T> f)
    {
        var task = Task.Factory.StartNew(f, TaskCreationOptions.LongRunning);
        Assert.True(task.Wait(TimeSpan.FromSeconds(20)), "deadlock");
        return task.Result;
    }

    Func<string, long> Other(string source)
    {
        using var other = new BuilderTests();
        Assert.Equal("", other.Build(source.Replace("NAME", "M" + other.name)));
        var library = other.Load();
        return method => (long)Call(library, "M" + other.name, method);
    }

    public static Func<string, long> First,
        Second;
    public static Barrier Meet;
    const string Tests = "DotNet::Boule::Tests::BuilderTests";

    [Fact]
    public void AThreadStartedWhileLoadingCanLoadAnotherLibrary()
    {
        Second = Other("module NAME\n  #: () -> Integer\n  def self.two = 2\nend");
        First = Other($"X = Thread.new {{ {Tests}.Second.Invoke('Two') }}.value\nmodule NAME\n  #: () -> Integer\n  def self.one = X\nend");
        Assert.Equal(2, Soon(() => First("One")));
    }

    [Fact]
    public void LibrariesThatUseEachOtherLoadFromTwoThreads()
    {
        // each defines its method, waits until the other has too, and then calls it
        string Source(string other) =>
            "module NAME\n  #: () -> Integer\n  def self.one = 1\nend\n"
            + $"{Tests}.Meet.SignalAndWait\n{Tests}.{other}.Invoke('One')";
        for (int i = 0; i < 10; i++)
        {
            Meet = new Barrier(2);
            First = Other(Source("Second"));
            Second = Other(Source("First"));
            var first = Task.Factory.StartNew(() => First("One"), TaskCreationOptions.LongRunning);
            Assert.Equal(1, Soon(() => Second("One")));
            Assert.Equal(1, Soon(() => first.Result));
        }
    }

    [Fact]
    public void AWaitingThreadLoadsTheLibraryItselfWhenTheOtherFailed()
    {
        Meet = new Barrier(2);
        First = Other($"$tries = ($tries || 0) + 1\nif $tries == 1\n  {Tests}.Meet.SignalAndWait\n  sleep 0.1\n  raise 'first'\nend\nmodule NAME\n  #: () -> Integer\n  def self.tries = $tries\nend");
        var failing = Task.Factory.StartNew(() => First("Tries"), TaskCreationOptions.LongRunning);
        Meet.SignalAndWait();
        Assert.Equal(2, Soon(() => First("Tries")));
        Assert.Equal("first", Assert.IsType<RubyException>(Assert.Throws<AggregateException>(() => failing.Result).InnerException).Message);
    }

    [Fact]
    public void RefusesASecondDllOfTheSameName()
    {
        Assert.Equal("", Build($"module M{name}\n  #: () -> Integer\n  def self.one = 1\nend"));
        Call(Load(), "M" + name, "One");
        var e = Assert.Throws<InvalidOperationException>(() => Call(Load(), "M" + name, "One"));
        Assert.Contains("is already loaded", e.Message);
    }

    [Fact]
    public void NoticesMethodsThatAreGoneAtRunTime()
    {
        Assert.Equal("", Build($"module M{name}\n  #: () -> Integer\n  def self.one = 1\n  singleton_class.undef_method(:one)\nend"));
        var e = Assert.Throws<MissingMethodException>(() => Call(Load(), "M" + name, "One"));
        Assert.Contains($"M{name}.one is not a public method", e.Message);
    }

    [Fact]
    public void LoadsOnceFromManyThreads()
    {
        Assert.Equal("", Build($"$loads = ($loads || 0) + 1\nsleep 0.05\nmodule M{name}\n  #: () -> Integer\n  def self.loads = $loads\nend"));
        var library = Load();
        Parallel.For(0, 8, _ => Assert.Equal(1L, Call(library, "M" + name, "Loads")));
    }

    void Write(string path, string text)
    {
        path = Path.Combine(directory, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
    }

    /// <summary>A gem in the project's directory, for `path:`. The names of gems and modules are different in each test, because all share one process.</summary>
    void WriteGem(string gem, string version, string code)
    {
        Write(
            $"{gem}/{gem}.gemspec",
            $"Gem::Specification.new {{ |s| s.name = '{gem}'; s.version = '{version}'; s.summary = 'x'; s.authors = ['a']; s.files = Dir['{{lib,data,spec}}/**/*'] }}"
        );
        Write($"{gem}/lib/{gem}.rb", code);
        Write("Gemfile", $"source 'https://rubygems.org'\ngem '{gem}', path: '{gem}'\ngroup(:test) {{ gem 'missing' }}\n");
        Write(
            "Gemfile.lock",
            $"PATH\n  remote: {gem}\n  specs:\n    {gem} ({version})\n\nGEM\n  remote: https://rubygems.org/\n  specs:\n    missing (1.0)\n\n"
                + $"PLATFORMS\n  ruby\n\nDEPENDENCIES\n  {gem}!\n  missing\n\nBUNDLED WITH\n  4.0.20\n"
        );
    }

    void InGemDirectory(Action test)
    {
        const string variable = "BOULE_GEM_DIRECTORY";
        Environment.SetEnvironmentVariable(variable, Path.Combine(directory, "unpacked"));
        try
        {
            test();
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }

    [Fact]
    public void PacksGemsWithTheirData() =>
        InGemDirectory(() =>
        {
            string gem = "gem_" + name.ToLowerInvariant(),
                module = "G" + name;
            WriteGem(
                gem,
                "1.5",
                $$"""
                module {{module}}
                  autoload :Late, "{{gem}}/late"
                  Dir[File.join(__dir__, "{{gem}}/parts/*.rb")].sort.each { |f| require f }
                  def self.all
                    x = 5
                    [__FILE__, __dir__, File.read(File.expand_path("../data/a.txt", __dir__)), Late::X, $part, eval("x + 1"), method(:all).source_location,
                     caller_locations(0, 1).first.path == __FILE__, Gem.loaded_specs["{{gem}}"].version.to_s, Gem.loaded_specs["{{gem}}"].full_gem_path]
                  end
                end
                """
            );
            Write($"{gem}/lib/{gem}/late.rb", $"module {module}::Late; X = File.basename(__FILE__); end");
            Write($"{gem}/lib/{gem}/parts/one.rb", "$part = __method__.inspect + File.basename(__dir__)");
            Write($"{gem}/lib/{gem}/template.rb", "class <%= name %>");
            Write($"{gem}/data/a.txt", "data");
            Write($"{gem}/spec/a_spec.rb", "raise");
            Write($"{gem}/config/secret.txt", "not in the .gemspec");
            foreach (var license in new[] { "LICENSE.txt", "LICENSE-APACHE-2.0", "COPYING.LESSER", "license.key", "licenses_private.yml", "LICENSE-key.txt" })
                Write($"{gem}/{license}", "");
            var log = Build(
                $"require 'bundler/setup'\nrequire '{gem}'\nmodule M{name}\n  #: () -> String\n  def self.all = {module}.all.inspect\nend",
                b =>
                {
                    b.Gemfile = Path.Combine(directory, "Gemfile");
                    b.Files.Add(Path.Combine(directory, $"{gem}/lib/{gem}/template.rb")); // the project's files, which the gem's are not
                }
            );
            Assert.Equal("", log);
            Directory.Move(Path.Combine(directory, gem), Path.Combine(directory, "gone"));

            var all = (string)Call(Load(), "M" + name, "All");
            var place = Path.Combine(Assert.Single(Directory.GetDirectories(Path.Combine(directory, "unpacked"))), "gems", gem + "-1.5");
            var file = $"{place}/lib/{gem}.rb";
            Assert.Equal($"[\"{file}\", \"{place}/lib\", \"data\", \"late.rb\", \"nilparts\", 6, [\"{file}\", 4], true, \"1.5\", \"{place}\"]", all);
            Assert.Equal(["COPYING.LESSER", "LICENSE-APACHE-2.0", "LICENSE.txt", "data", "lib"], Directory.GetFileSystemEntries(place).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GemsCheckTheirTypesLikeTheProject(bool checks) =>
        InGemDirectory(() =>
        {
            string gem = "gem_" + name.ToLowerInvariant(),
                module = "G" + name;
            WriteGem(gem, "1.0", $"require '{gem}/late'\nmodule {module}\n  #: (Integer) -> void\n  def self.a(x) = 1\n  #: () -> misfit(\n  def self.c = 1\nend");
            // binding needs the source when it runs
            Write($"{gem}/lib/{gem}/late.rb", $"module {module}\n  #: (Integer) -> void\n  def self.b(x) = binding.local_variables.size\n  eval(\"#: (Integer) -> void\\ndef self.e(x) = 1\")\nend");
            var log = Build(
                $"require '{gem}'\nmodule M{name}\n  #: () -> String\n  def self.all = [:a, :b, :e].map {{ |m| {module}.send(m, '') rescue $!.message.lines(chomp: true)[0] }}.inspect\nend",
                b =>
                {
                    b.Gemfile = Path.Combine(directory, "Gemfile");
                    b.RbsChecks = checks;
                }
            );
            Assert.Equal("", log);
            Assert.Equal(
                checks ? "[\"a: x has to be Integer, not String\", \"b: x has to be Integer, not String\", \"e: x has to be Integer, not String\"]" : "[1, 1, 1]",
                Call(Load(), "M" + name, "All")
            );
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SomeGemsNeedNotCheckTheirTypes(bool thisOne) =>
        InGemDirectory(() =>
        {
            string gem = "gem_" + name.ToLowerInvariant(),
                module = "G" + name;
            WriteGem(gem, "1.0", $"require '{gem}/late'\nmodule {module}\n  #: (Integer) -> void\n  def self.a(x) = 1\nend");
            // binding needs the source when it runs
            Write($"{gem}/lib/{gem}/late.rb", $"module {module}\n  #: (Integer) -> void\n  def self.b(x) = binding.local_variables.size\n  eval(\"#: (Integer) -> void\\ndef self.e(x) = 1\")\nend");
            var log = Build(
                $"require '{gem}'\nmodule M{name}\n  #: (Integer) -> void\n  def self.c(x) = 1\n  #: () -> String\n"
                    + $"  def self.all = [[{module}, :a], [{module}, :b], [{module}, :e], [self, :c]].map {{ |m, n| m.send(n, '') rescue 0 }}.inspect\nend",
                b =>
                {
                    b.Gemfile = Path.Combine(directory, "Gemfile");
                    b.UncheckedGems = [thisOne ? gem : gem[..^1], "unused"];
                }
            );
            Assert.Equal("", log);
            Assert.Equal(thisOne ? "[1, 1, 1, 0]" : "[0, 0, 0, 0]", Call(Load(), "M" + name, "All"));
        });

    [Fact]
    public void PackedGemsMayNameTypesThatDoNotExist() =>
        InGemDirectory(() =>
        {
            string gem = "gem_" + name.ToLowerInvariant(),
                module = "G" + name;
            WriteGem(gem, "1.0", $"require '{gem}/late'\nmodule {module}\n  #: (Unlikely, Integer) -> void\n  def self.a(x, y) = 1\nend");
            // binding needs the source when it runs
            Write($"{gem}/lib/{gem}/late.rb", $"module {module}\n  #: (Unlikely, Integer) -> void\n  def self.b(x, y) = binding.local_variables.size\n  eval(\"#: (Integer) -> void\\ndef self.e(y) = 1\")\nend");
            var log = Build(
                $"require '{gem}'\nmodule M{name}\n  #: () -> String\n"
                    + $"  def self.all = [[{module}, :a], [{module}, :b]].map {{ |m, n| [1, ''].map {{ |y| m.send(n, 1, y) rescue 0 }} }}.inspect\n  #: () -> String\n"
                    + "  def self.warned\n    require 'stringio'\n    old = $stderr, $VERBOSE\n    $stderr, $VERBOSE = StringIO.new, true\n    all\n    $stderr.string\n"
                    + $"  ensure\n    $stderr, $VERBOSE = old\n  end\n  #: () -> String\n  def self.message = ({module}.a(1, '') rescue $!.message)\n  #: () -> String\n  def self.message_of_eval = ({module}.e('') rescue $!.message)\nend",
                b => b.Gemfile = Path.Combine(directory, "Gemfile")
            );
            Assert.Equal("", log);
            var library = Load();
            Assert.Equal("[[1, 0], [2, 0]]", Call(library, "M" + name, "All"));
            foreach (var (method, checkedMethod) in new[] { ("Message", "a"), ("MessageOfEval", "e") })
                Assert.Equal(
                    $"{checkedMethod}: y has to be Integer, not String\nThis type is in the gem {gem}. If it is wrong, turn off the checks of that gem in the .rbproj:\n"
                        + $"<ItemGroup><RbsUncheckedGem Include=\"{gem}\" /></ItemGroup>\nor on the command line of boule:\n--no-rbs-checks={gem}",
                    Call(library, "M" + name, method)
                );
            var warnings = ((string)Call(library, "M" + name, "Warned")).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, warnings.Length);
            Assert.EndsWith($"/gems/{gem}-1.0/lib/{gem}.rb:4: warning: RBS: there is no Unlikely; x of a is not checked until it exists", warnings[0]);
            Assert.EndsWith($"/gems/{gem}-1.0/lib/{gem}/late.rb:3: warning: RBS: there is no Unlikely; x of b is not checked until it exists", warnings[1]);
        });

    [Fact]
    public void PacksTheGemAroundTheProject() =>
        InGemDirectory(() =>
        {
            var gem = "gem_" + name.ToLowerInvariant();
            WriteGem(gem, "1.0", "$around = 1");
            Write($"{gem}/{gem}.gemspec", $"Gem::Specification.new {{ |s| s.name = '{gem}'; s.version = '1.0'; s.require_paths = ['lib', 'ext/more'] }}");
            Write($"{gem}/ext/more/{gem}_more.rb", "$around += 1");
            Write($"{gem}/secret.txt", "");
            Write($"{gem}/app/a.rb", $"require '{gem}_more' if require '{gem}'\nmodule M{name}\n  #: () -> Integer\n  def self.around = $around\nend");
            var log = Build(
                "",
                b =>
                {
                    b.Gemfile = Path.Combine(directory, "Gemfile");
                    b.Root = Path.Combine(directory, gem, "app");
                    b.Files.Clear();
                    b.Files.Add(Path.Combine(directory, gem, "app/a.rb"));
                }
            );
            Assert.Equal("", log);
            Assert.Equal(2L, Call(Load(), "M" + name, "Around"));
            var place = Path.Combine(Assert.Single(Directory.GetDirectories(Path.Combine(directory, "unpacked"))), "gems", gem + "-1.0");
            Assert.Equal(["ext", "lib"], Directory.GetFileSystemEntries(place).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        });

    [Fact]
    public void RefusesTwoVersionsOfAGem() =>
        InGemDirectory(() =>
        {
            var gem = "gem_" + name.ToLowerInvariant();
            string code = $"require '{gem}'\nmodule M{name}\n  #: () -> Integer\n  def self.one = $one\nend";
            void Configure(LibraryBuilder b) => b.Gemfile = Path.Combine(directory, "Gemfile");
            WriteGem(gem, "1.0", "$one = 1");
            Assert.Equal("", Build(code, Configure));
            Assert.Equal(1L, Call(Load(), "M" + name, "One"));

            using var other = new BuilderTests();
            other.WriteGem(gem, "2.0", "$one = 2");
            Assert.Equal("", other.Build(code.Replace(name, other.name), b => b.Gemfile = Path.Combine(other.directory, "Gemfile")));
            var e = Assert.Throws<InvalidOperationException>(() => Call(other.Load(), "M" + other.name, "One"));
            Assert.Contains($"{gem}-1.0 of {name}.dll is already in use", e.Message);
        });

    [Fact]
    public void ReportsMissingGems()
    {
        WriteGem("gem_" + name.ToLowerInvariant(), "1.0", "");
        var log = Build(
            "module M; end",
            b =>
            {
                b.Gemfile = Path.Combine(directory, "Gemfile");
                b.WithoutGroups = [];
            }
        );
        Assert.StartsWith("Gemfile : error BOULE0001: Could not find missing-1.0 in locally installed gems.", log);
    }

    [Fact]
    public void WritesTheGemsOfAProgramIntoADirectory()
    {
        var gem = "gem_" + name.ToLowerInvariant();
        WriteGem(gem, "1.0", "$x = 1");
        Write(
            $"{gem}/{gem}.gemspec",
            $"Gem::Specification.new {{ |s| s.name = '{gem}'; s.version = '1.0'; s.files = ['lib/{gem}.rb']; s.extensions = ['ext/extconf.rb'] }}"
        );
        Write("gems/old/file", "");
        Directory.CreateDirectory(Path.Combine(directory, "elsewhere"));
        Write("elsewhere/mine", "");
        Directory.CreateSymbolicLink(Path.Combine(directory, "gems/link"), Path.Combine(directory, "elsewhere"));
        string BuildFor(string runtime) =>
            Build(
                $"require '{gem}'",
                b =>
                {
                    b.Gemfile = Path.Combine(directory, "Gemfile");
                    b.GemDirectory = Path.Combine(directory, "gems");
                    b.RuntimeIdentifier = runtime;
                }
            );
        Assert.Contains("the gems of the program go here, but there are other files", BuildFor(null));
        Assert.True(File.Exists(Path.Combine(directory, "gems/old/file")));
        Write("gems/bundle", "# The gems of the Gemfile, made by the build of the program\n");
        Assert.Equal(
            $"boule : warning BOULE0005: the C extension of the gem {gem}-1.0 is not compiled for Boule: run `boule gem pristine {gem}`. The gem only works if it can do without",
            BuildFor(null).Trim()
        );
        string[] expected = ["bundle", $"gems/{gem}-1.0/lib/{gem}.rb", $"specifications/{gem}-1.0.gemspec"];
        Assert.Equal(expected, Files());
        Assert.False(Directory.Exists(Path.Combine(directory, "gems/link")));
        Assert.True(File.Exists(Path.Combine(directory, "elsewhere/mine")));

        Write($"{gem}/lib/more/ext.so.dll", "MZ");
        Assert.Equal("", BuildFor("nowhere-x64"));
        Assert.Equal(["bundle", $"gems/{gem}-1.0/lib/{gem}.rb", $"gems/{gem}-1.0/lib/more/ext.so.dll", $"specifications/{gem}-1.0.gemspec"], Files());

        Write($"{gem}/lib/more/ext.so.dll", "ELF");
        Assert.Matches($@"^boule : machine code for \S+ is in the C extensions of {gem}-1.0, so the program only runs there\s*$", BuildFor(null));
        Assert.Matches(
            $@"^boule : warning BOULE0008: machine code for \S+ is in the C extensions of {gem}-1.0, so the program only runs there, and not on nowhere-x64. Build it on such a machine\s*$",
            BuildFor("nowhere-x64")
        );

        IEnumerable<string> Files()
        {
            var root = Path.Combine(directory, "gems");
            return Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f).Replace('\\', '/')).Order(StringComparer.Ordinal);
        }
    }

    [Fact]
    public void WarnsAboutLockedVersionsThatAreNotUsed()
    {
        Write("Gemfile", "gem 'date'\ngem 'fcntl'\n");
        Write("Gemfile.lock", "GEM\n  remote: https://rubygems.org/\n  specs:\n    date (99.0)\n    fcntl (99.0)\n\nPLATFORMS\n  ruby\n\nDEPENDENCIES\n  date\n  fcntl\n");
        var log = Build("module M; end", b => b.Gemfile = Path.Combine(directory, "Gemfile"));
        Assert.Matches("(?m)^Gemfile : warning BOULE0007: Gemfile.lock has versions that Boule cannot use: fcntl 99.0 \\(Boule uses its own [0-9.]+\\).\r?$", log);
        Assert.Matches(
            "(?m)^Gemfile : warning BOULE0007: Gemfile.lock has versions that are not installed: date 99.0 \\(Boule uses its own [0-9.]+\\). Run `boule bundle install`.\r?$",
            log
        );
    }
}
