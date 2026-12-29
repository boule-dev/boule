using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Boule.Verneuil;

static class AssemblyWriter
{
    /// <summary>Writes the assembly, with an embedded portable PDB when asked, so stack traces and debuggers find the Ruby source.</summary>
    /// <param name="publicReferences">
    /// Refer to System.Runtime, like the C# compiler, instead of to where the running .NET happens to have its types.
    /// </param>
    public static void Write(
        PersistedAssemblyBuilder assembly,
        Stream output,
        string name,
        bool pdb,
        bool publicReferences,
        params ReadOnlySpan<(string Name, byte[] Data)> resources
    )
    {
        var metadata = assembly.GenerateMetadata(out var il, out var fieldData, out var symbols);
        if (publicReferences)
        {
            // the builder cannot change the reference it already has, so ReferToPublicCore copies this one over it
            var facade = Bootstrap.PublicCore;
            metadata.AddAssemblyReference(
                metadata.GetOrAddString(facade.Name),
                facade.Version,
                default,
                metadata.GetOrAddBlob(facade.GetPublicKeyToken()),
                default,
                default
            );
        }
        BlobBuilder contents = null;
        foreach (var (resource, data) in resources)
            if (data != null)
            {
                contents ??= new BlobBuilder();
                contents.Align(8);
                metadata.AddManifestResource(
                    System.Reflection.ManifestResourceAttributes.Public,
                    metadata.GetOrAddString(resource),
                    default,
                    (uint)contents.Count
                );
                contents.WriteInt32(data.Length);
                contents.WriteBytes(data);
            }
        DebugDirectoryBuilder debug = null;
        if (pdb)
        {
            var pdbBlob = new BlobBuilder();
            var pdbId = new PortablePdbBuilder(symbols, metadata.GetRowCounts(), default).Serialize(
                pdbBlob
            );
            debug = new DebugDirectoryBuilder();
            debug.AddCodeViewEntry(name + ".pdb", pdbId, 0x0100);
            debug.AddEmbeddedPortablePdbEntry(pdbBlob, 0x0100);
        }
        var pe = new BlobBuilder();
        new ManagedPEBuilder(
            new PEHeaderBuilder(
                imageCharacteristics: Characteristics.Dll | Characteristics.ExecutableImage
            ),
            new MetadataRootBuilder(metadata),
            il,
            mappedFieldData: fieldData,
            managedResources: contents,
            debugDirectoryBuilder: debug
        ).Serialize(pe);
        var bytes = pe.ToArray();
        if (publicReferences)
            ReferToPublicCore(bytes);
        output.Write(bytes);
    }

    static void ReferToPublicCore(byte[] bytes)
    {
        var core = typeof(object).Assembly.GetName().Name;
        using var file = new PEReader(new MemoryStream(bytes));
        var reader = file.GetMetadataReader();
        var table =
            file.PEHeaders.MetadataStartOffset + reader.GetTableMetadataOffset(TableIndex.AssemblyRef);
        int size = reader.GetTableRowSize(TableIndex.AssemblyRef),
            last = reader.GetTableRowCount(TableIndex.AssemblyRef);
        foreach (var handle in reader.AssemblyReferences)
            if (reader.StringComparer.Equals(reader.GetAssemblyReference(handle).Name, core))
                bytes
                    .AsSpan(table + (last - 1) * size, size)
                    .CopyTo(bytes.AsSpan(table + (MetadataTokens.GetRowNumber(handle) - 1) * size));
    }
}
