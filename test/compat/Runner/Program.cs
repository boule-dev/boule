// Runs an old DLL in ways that "boule run" does not: Runner fiber <case.dll>, Runner library <Members.dll>, Runner gems <Shelf.dll>
// For save.py: Runner members <dll>... tells what each uses of the runtime, and Runner reference where .NET's reference assemblies are
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Boule;
using Boule.Runtime;
using Boule.Verneuil;

if (args[0] == "library")
{
    var members = Assembly.LoadFrom(Path.GetFullPath(args[1])).GetType("Members", true);
    object Call(string method, params object[] with) =>
        members.GetMethod(method, [.. with.Select(a => a.GetType())]).Invoke(null, with);
    Console.WriteLine($"{Call("Greet", "Bob")}; {Call("Nick", "Barbara")}, {Call("Nick", "Bob") ?? "null"}");
    Call("Add", 2L);
    Call("Add", 3L);
    Console.WriteLine($"{Call("Sum")} {Call("Flip", "left")} {Call("Open", 8L)} {Call("Open")}");
    return;
}

if (args[0] == "gems")
{
    var shelf = Assembly.LoadFrom(Path.GetFullPath(args[1])).GetType("Shelf", true);
    object Call(string method, params (Type Type, object Value)[] with) =>
        shelf.GetMethod(method, [.. with.Select(a => a.Type)]).Invoke(null, [.. with.Select(a => a.Value)]);
    // the types that C# sees in such a DLL are Boule's own as well
    var text = new RubyString("a");
    var same = (RubyString)Call("Extend", (typeof(RubyString), text));
    Console.WriteLine($"{same} {text} {Call("Anything", (typeof(object), 1.5))} {((RubyValue)Call("Anything", (typeof(object), null))).IsNil}");
    IList<long> numbers = [3, 1];
    Console.WriteLine($"{Call("Total", (typeof(IList<long>), numbers))} {string.Join(",", (IList<string>)Call("Labels"))}");
    Console.WriteLine($"{((IDictionary<string, long>)Call("Counts"))["b"]} {Call("Load")} {Call("Data")}");
    var inner = shelf.GetNestedType("Inner");
    Console.WriteLine(inner.GetMethod("Where").Invoke(null, null));
    try
    {
        Call("Fail");
    }
    catch (TargetInvocationException e) when (e.InnerException is RubyException error)
    {
        Console.WriteLine($"{error.ClassName}: {error.Message}");
    }
    return;
}

if (args[0] == "members")
{
    foreach (var path in args[1..])
    {
        var members = new SortedSet<string>(StringComparer.Ordinal);
        Collect(File.ReadAllBytes(path), members);
        Console.WriteLine(string.Join('\t', [Path.GetFileNameWithoutExtension(path), .. members]));
    }
    return;
}

if (args[0] == "reference")
{
    // beside the shared framework that runs this: dotnet/shared/Microsoft.NETCore.App/<version>/
    var dotnet = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location), "../../.."));
    var pack = Directory.GetDirectories(Path.Combine(dotnet, "packs/Microsoft.NETCore.App.Ref"), $"{Environment.Version.Major}.*").Max(StringComparer.Ordinal);
    Console.WriteLine(Path.Combine(pack, $"ref/net{Environment.Version.ToString(2)}"));
    return;
}

// all of the program runs inside a Fiber, so its asynchronous half is used
_ = RubyEngine.Shared;
var program = Bootstrap.TryLoad(args[1], out var problem) ?? throw new Exception(problem);
RT.Def(RT.Sing(RT.Main), "__program", program);
(program.Owner, program.Name) = (null, null); // it is no method: a def in it belongs to Object, and it may call using
RubyEngine.Shared.Eval("Fiber.new { __program }.resume");

static unsafe void Collect(byte[] dll, SortedSet<string> members)
{
    using var file = new PEReader(new MemoryStream(dll));
    var reader = file.GetMetadataReader();
    foreach (var handle in reader.MemberReferences)
    {
        var member = reader.GetMemberReference(handle);
        if (member.Parent.Kind != HandleKind.TypeReference)
            continue;
        var type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
        if (reader.GetString(type.Namespace).StartsWith("Boule"))
            // overloads differ in their number of parameters, which follows the first byte
            members.Add($"{reader.GetString(type.Name)}.{reader.GetString(member.Name)}/{reader.GetBlobBytes(member.Signature)[1]}");
    }
    // code that a DLL seldom needs is in another one
    foreach (var handle in reader.ManifestResources)
        if (reader.GetString(reader.GetManifestResource(handle).Name) == LateBlock.ResourceName)
        {
            var all = file.GetSectionData(file.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress);
            var resource = all.GetReader((int)reader.GetManifestResource(handle).Offset, all.Length - (int)reader.GetManifestResource(handle).Offset);
            using var packed = new BrotliStream(new MemoryStream(resource.ReadBytes(resource.ReadInt32())), CompressionMode.Decompress);
            var blocks = new MemoryStream();
            packed.CopyTo(blocks);
            Collect(blocks.ToArray(), members);
        }
}
