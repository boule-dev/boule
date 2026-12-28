using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using Boule.Runtime;

namespace Boule.Build;

/// <summary>Makes the assembly that ProgramFiles reads: the files of a program that is published as a single one.</summary>
public static class FilePacker
{
    /// <param name="files">By their paths in the program, with forward slashes, those on the disk.</param>
    /// <returns>False if that is not possible, which is then in the log.</returns>
    public static bool Write(string output, IReadOnlyDictionary<string, string> files, TextWriter log)
    {
        // small files do not gain much, but there are thousands of them
        var packed = files.AsParallel().AsOrdered().Select(f => (Path: f.Key, Bytes: Pack(File.ReadAllBytes(f.Value), out int length), Length: length)).ToList();
        var list = new MemoryStream();
        var data = new BlobBuilder();
        using (var w = new BinaryWriter(list, Encoding.UTF8, true))
        {
            long start = 0;
            w.Write(packed.Count);
            foreach (var (path, bytes, length) in packed)
            {
                w.Write(path);
                w.Write(start);
                w.Write(length);
                w.Write(bytes.Length);
                start += bytes.Length;
            }
            if (start > int.MaxValue - 100_000_000) // a resource cannot be larger, and the DLL has a little more
            {
                log.WriteLine(new BuildError(null, 0, 0, $"the files of the program have {start >> 20} MB, which is too much for a single file. Keep large ones outside with ExcludeFromSingleFile=\"true\" at the Content"));
                return false;
            }
            data.WriteInt32((int)list.Length);
            data.WriteBytes(list.ToArray());
            data.Align(8);
            var second = data.Count;
            data.WriteInt32((int)start);
            foreach (var (_, bytes, _) in packed)
                data.WriteBytes(bytes);

            var metadata = new MetadataBuilder();
            var name = metadata.GetOrAddString(ProgramFiles.AssemblyName);
            metadata.AddModule(0, metadata.GetOrAddString(ProgramFiles.AssemblyName + ".dll"), metadata.GetOrAddGuid(new("6d0ef0a4-4f3c-4a57-9d6a-0c6a52f0b1c3")), default, default);
            metadata.AddAssembly(name, new(1, 0, 0, 0), default, default, default, AssemblyHashAlgorithm.None);
            metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
            metadata.AddManifestResource(ManifestResourceAttributes.Public, metadata.GetOrAddString(ProgramFiles.List), default, 0);
            metadata.AddManifestResource(ManifestResourceAttributes.Public, metadata.GetOrAddString(ProgramFiles.Content), default, (uint)second);
            var pe = new BlobBuilder();
            new ManagedPEBuilder(
                new PEHeaderBuilder(imageCharacteristics: Characteristics.Dll | Characteristics.ExecutableImage),
                new MetadataRootBuilder(metadata),
                new BlobBuilder(),
                managedResources: data
            ).Serialize(pe);
            using var to = File.Create(output);
            pe.WriteContentTo(to);
        }
        return true;
    }

    /// <summary>Compressed, or as it is if that is not smaller, as for images.</summary>
    static byte[] Pack(byte[] bytes, out int length)
    {
        length = bytes.Length;
        var output = new byte[bytes.Length];
        // the usual quality: the best one takes 20 times as long for a tenth less
        return BrotliEncoder.TryCompress(bytes, output, out int n, 6, 22) && n < bytes.Length ? output[..n] : bytes;
    }
}
