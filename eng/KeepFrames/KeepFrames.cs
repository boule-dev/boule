using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

/// <summary>Changes a flag of methods in a compiled assembly. A second run changes nothing. See KeepFrames.targets.</summary>
static class KeepFrames
{
    static void Main(string[] args)
    {
        var file = File.ReadAllBytes(args[0]);
        int changed = 0;
        using (var pe = new PEReader(new MemoryStream(file)))
        {
            var reader = pe.GetMetadataReader();
            int table = pe.PEHeaders.MetadataStartOffset + reader.GetTableMetadataOffset(TableIndex.MethodDef),
                row = reader.GetTableRowSize(TableIndex.MethodDef);
            foreach (var handle in reader.MethodDefinitions)
            {
                var method = reader.GetMethodDefinition(handle);
                string name = reader.GetString(method.Name);
                bool inMethod = name.Contains(">b__") || name.Contains(">g__"); // a lambda or a local function
                if (!inMethod || !IsRubyMethod(reader, method))
                    continue;
                // a row begins with the address, 4 bytes, and then has the flags, 2 bytes
                int at = table + (MetadataTokens.GetRowNumber(handle) - 1) * row + 4;
                if (BitConverter.ToUInt16(file, at) != (ushort)method.ImplAttributes)
                    throw new InvalidDataException("The table of methods is not where it should be");
                if ((method.ImplAttributes & MethodImplAttributes.NoInlining) != 0)
                    continue;
                file[at] |= (byte)MethodImplAttributes.NoInlining;
                changed++;
            }
        }
        if (changed > 0)
            File.WriteAllBytes(args[0], file);
    }

    /// <summary>Whether it takes and returns a Value: (Value), (Value, Value), (Value, Proc, Value[]) or the last with Refinements in front.</summary>
    static bool IsRubyMethod(MetadataReader reader, MethodDefinition method)
    {
        var signature = reader.GetBlobReader(method.Signature);
        signature.ReadSignatureHeader();
        int count = signature.ReadCompressedInteger();
        if (count < 1 || count > 4 || !IsValue())
            return false;
        if (count == 4 && signature.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle)
            signature.ReadTypeHandle();
        return IsValue();

        bool IsValue()
        {
            if (signature.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle)
                return false;
            var type = signature.ReadTypeHandle();
            return type.Kind switch
            {
                HandleKind.TypeDefinition => reader.StringComparer.Equals(reader.GetTypeDefinition((TypeDefinitionHandle)type).Name, "Value"),
                HandleKind.TypeReference => reader.StringComparer.Equals(reader.GetTypeReference((TypeReferenceHandle)type).Name, "Value"),
                _ => false,
            };
        }
    }
}
