using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

/// <summary>A file for crossgen2 --mibc, see Program.cs</summary>
class Profile
{
    const MethodAttributes Global = MethodAttributes.Public | MethodAttributes.Static;
    readonly PersistedAssemblyBuilder assembly = new(new AssemblyName("start"), typeof(object).Assembly);
    readonly ModuleBuilder module;
    readonly ILGenerator index;

    public Profile()
    {
        module = assembly.DefineDynamicModule("start");
        index = module.DefineGlobalMethod("AssemblyDictionary", Global, typeof(void), []).GetILGenerator();
    }

    /// <summary>What the methods of a DLL are written to. The caller ends it with ret.</summary>
    public ILGenerator Group(string dll)
    {
        var group = module.DefineGlobalMethod(dll, Global, typeof(void), []);
        index.Emit(OpCodes.Ldstr, dll + ";");
        index.Emit(OpCodes.Ldtoken, group);
        index.Emit(OpCodes.Pop);
        return group.GetILGenerator();
    }

    public void Token(ILGenerator il, MethodBase method) =>
        il.Emit(OpCodes.Ldtoken, method is ConstructorInfo c ? module.GetMethodMetadataToken(c) : module.GetMethodMetadataToken((MethodInfo)method));

    public void Save(string file)
    {
        index.Emit(OpCodes.Ret);
        module.CreateGlobalFunctions();
        var output = new MemoryStream();
        assembly.Save(output);
        var bytes = output.ToArray();
        CorrectStaticConstructors(bytes);
        File.WriteAllBytes(file, bytes);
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
}
