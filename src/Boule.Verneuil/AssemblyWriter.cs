using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Boule.Verneuil;

static class AssemblyWriter
{
    /// <summary>Writes the assembly, with an embedded portable PDB when asked, so stack traces and debuggers find the Ruby source.</summary>
    public static void Write(
        PersistedAssemblyBuilder assembly,
        Stream output,
        string name,
        bool pdb
    )
    {
        if (!pdb)
        {
            assembly.Save(output);
            return;
        }
        var metadata = assembly.GenerateMetadata(out var il, out var fieldData, out var symbols);
        var pdbBlob = new BlobBuilder();
        var pdbId = new PortablePdbBuilder(symbols, metadata.GetRowCounts(), default).Serialize(
            pdbBlob
        );
        var debug = new DebugDirectoryBuilder();
        debug.AddCodeViewEntry(name + ".pdb", pdbId, 0x0100);
        debug.AddEmbeddedPortablePdbEntry(pdbBlob, 0x0100);
        var pe = new BlobBuilder();
        new ManagedPEBuilder(
            new PEHeaderBuilder(
                imageCharacteristics: Characteristics.Dll | Characteristics.ExecutableImage
            ),
            new MetadataRootBuilder(metadata),
            il,
            mappedFieldData: fieldData,
            debugDirectoryBuilder: debug
        ).Serialize(pe);
        pe.WriteContentTo(output);
    }
}
