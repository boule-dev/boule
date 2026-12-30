using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

// Makes a profile for crossgen2 --partial --mibc from the methods that programs have used, so that it compiles these and no others.
// .NET has a tool for that, dotnet-pgo, but it is in no public package. The format is a DLL whose code is never run: for each DLL it has a global method with
//   ldtoken <method>; pop
// for each method, and AssemblyDictionary, which has ldstr "<name of the DLL>;"; ldtoken <that global method>; pop.

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: StartProfile <list made with StartupHook> <file.mibc> <dll>...");
    return 2;
}
var used = File.ReadLines(args[0]).Distinct().Select(line => line.Split('\t', 3)).Select(p => (Token: Convert.ToInt32(p[0], 16), Type: p[1], Name: p[2])).ToArray();
var directory = Path.GetDirectoryName(Path.GetFullPath(args[2]));
AssemblyLoadContext.Default.Resolving += (context, name) => Path.Combine(directory, name.Name + ".dll") is var file && File.Exists(file) ? context.LoadFromAssemblyPath(file) : null;

const MethodAttributes Global = MethodAttributes.Public | MethodAttributes.Static;
var assembly = new PersistedAssemblyBuilder(new AssemblyName("start"), typeof(object).Assembly);
var module = assembly.DefineDynamicModule("start");
var index = module.DefineGlobalMethod("AssemblyDictionary", Global, typeof(void), []).GetILGenerator();
foreach (var dll in args.AsSpan(2))
{
    var from = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(dll));
    var name = from.GetName().Name;
    var group = module.DefineGlobalMethod(name, Global, typeof(void), []);
    var il = group.GetILGenerator();
    int count = 0;
    foreach (var (token, type, method) in used)
        if (Find(from.ManifestModule, token) is { } found && found.Name == method && found.DeclaringType?.FullName.Replace("\\", "") == type)
        {
            il.Emit(OpCodes.Ldtoken, found is ConstructorInfo c ? module.GetMethodMetadataToken(c) : module.GetMethodMetadataToken((MethodInfo)found));
            il.Emit(OpCodes.Pop);
            count++;
        }
    il.Emit(OpCodes.Ret);
    index.Emit(OpCodes.Ldstr, name + ";");
    index.Emit(OpCodes.Ldtoken, group);
    index.Emit(OpCodes.Pop);
    Console.WriteLine($"{Path.GetFileName(dll)}: {count} methods for native code");
    if (count == 0)
        return 1;
}
index.Emit(OpCodes.Ret);
module.CreateGlobalFunctions();
var output = new MemoryStream();
assembly.Save(output);
var bytes = output.ToArray();
CorrectStaticConstructors(bytes);
File.WriteAllBytes(args[1], bytes);
return 0;

// the list has methods of all DLLs, so the token of one may not even exist in another
static MethodBase Find(Module module, int token)
{
    try
    {
        return module.ResolveMethod(token);
    }
    catch (ArgumentException)
    {
        return null;
    }
}

// Reflection.Emit refers to a static constructor as if it was an instance method. Crossgen2 does not find it then, and ignores the method after it, too
static void CorrectStaticConstructors(byte[] dll)
{
    using var file = new PEReader(new MemoryStream(dll));
    var metadata = file.GetMetadataReader();
    var right = metadata.GetMethodDefinition(metadata.MethodDefinitions.First()).Signature; // those of the global methods: static, no arguments, void
    int start = file.PEHeaders.MetadataStartOffset + metadata.GetTableMetadataOffset(TableIndex.MemberRef),
        size = metadata.GetTableRowSize(TableIndex.MemberRef);
    bool large = metadata.GetHeapSize(HeapIndex.Blob) > ushort.MaxValue;
    foreach (var handle in metadata.MemberReferences)
        if (metadata.StringComparer.Equals(metadata.GetMemberReference(handle).Name, ".cctor"))
        {
            var end = dll.AsSpan(start + MetadataTokens.GetRowNumber(handle) * size - (large ? 4 : 2)); // the signature is the last column
            if (large)
                BinaryPrimitives.WriteInt32LittleEndian(end, MetadataTokens.GetHeapOffset(right));
            else
                BinaryPrimitives.WriteUInt16LittleEndian(end, (ushort)MetadataTokens.GetHeapOffset(right));
        }
}
