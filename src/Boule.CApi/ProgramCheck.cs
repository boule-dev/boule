using System.Runtime.InteropServices;
using System.Text;

namespace Boule.CApi;

/// <summary>
/// Whether a C program would have all functions and variables that it uses, for lib/boule/link_extension.rb. mkmf and the `configure` of C libraries ask
/// that about a hundred times when a gem is installed. Only reading the names takes a fraction of the time of making an assembly.
/// </summary>
public static unsafe class ProgramCheck
{
    const string LLVM = "boule-libLLVM";

    [DllImport(LLVM)]
    static extern nint LLVMContextCreate();

    [DllImport(LLVM)]
    static extern nint LLVMCreateMemoryBufferWithMemoryRange(byte* data, nint size, byte* name, int terminated);

    /// <summary>The bodies of functions are not read. The module takes the buffer.</summary>
    [DllImport(LLVM)]
    static extern int LLVMGetBitcodeModuleInContext2(nint context, nint buffer, out nint module);

    [DllImport(LLVM)]
    static extern nint LLVMGetFirstFunction(nint module);

    [DllImport(LLVM)]
    static extern nint LLVMGetNextFunction(nint function);

    [DllImport(LLVM)]
    static extern nint LLVMGetFirstGlobal(nint module);

    [DllImport(LLVM)]
    static extern nint LLVMGetNextGlobal(nint global);

    [DllImport(LLVM)]
    static extern nint LLVMGetFirstGlobalAlias(nint module);

    [DllImport(LLVM)]
    static extern nint LLVMGetNextGlobalAlias(nint alias);

    [DllImport(LLVM)]
    static extern int LLVMIsDeclaration(nint global);

    [DllImport(LLVM)]
    static extern int LLVMGetLinkage(nint global);

    [DllImport(LLVM)]
    static extern byte* LLVMGetValueName2(nint value, out nint length);

    const int AvailableElsewhere = 1,
        Internal = 8,
        Private = 9,
        ExternalWeak = 12;

    static nint context;

    static ProgramCheck() =>
        NativeLibrary.SetDllImportResolver(typeof(ProgramCheck).Assembly, (name, _, _) => name == LLVM ? NativeLibrary.Load(library) : 0);

    static string library;

    /// <summary>What a module defines and what it needs.</summary>
    sealed class Names
    {
        internal readonly List<string> Defined = [],
            Needed = [];
    }

    /// <summary>The names that are missing. Of an archive, a program gets only the members that define what it needs, as with every linker.</summary>
    /// <param name="rilica">The directory with libLLVM</param>
    /// <param name="files">Object files, which are LLVM bitcode, and archives of them</param>
    /// <param name="libraries">Archives that lack nothing, such as the C library</param>
    public static string[] Missing(string rilica, string[] files, string[] libraries)
    {
        library = Path.Combine(rilica, OperatingSystem.IsWindows() ? "libLLVM.dll" : OperatingSystem.IsMacOS() ? "libLLVM.dylib" : "libLLVM.so");
        context = LLVMContextCreate();
        HashSet<string> defined = [],
            needed = ["main"];
        var archives = new Dictionary<string, Names>();
        void Add(Names names)
        {
            defined.UnionWith(names.Defined);
            needed.UnionWith(names.Needed);
        }
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            if (!IsArchive(bytes))
                Add(Read(bytes, 0, bytes.Length, file));
            else
                foreach (var member in Members(bytes, file))
                foreach (var name in member.Defined)
                    archives.TryAdd(name, member);
        }
        for (var next = needed.Except(defined).Where(archives.ContainsKey).ToArray(); next.Length > 0; next = [.. needed.Except(defined).Where(archives.ContainsKey)])
            foreach (var name in next)
                Add(archives[name]);
        needed.ExceptWith(defined);
        needed.ExceptWith(typeof(Api).GetMethods().Select(m => m.Name));
        foreach (var file in libraries)
            if (needed.Count > 0)
                needed.ExceptWith(Members(File.ReadAllBytes(file), file).SelectMany(m => m.Defined));
        return [.. needed.Order(StringComparer.Ordinal)];
    }

    static bool IsArchive(byte[] bytes) => bytes.AsSpan().StartsWith("!<arch>\n"u8);

    /// <summary>The members of an archive of `ar`. Each has a header of 60 characters, which ends with its size and two more.</summary>
    static IEnumerable<Names> Members(byte[] bytes, string file)
    {
        for (int at = 8; at + 60 <= bytes.Length; )
        {
            var header = Encoding.ASCII.GetString(bytes, at, 60);
            if (!int.TryParse(header[48..58], out int size) || size < 0 || size > bytes.Length - at - 60)
                throw new InvalidDataException($"{file} is damaged");
            at += 60;
            if (!(header.StartsWith("/ ") || header.StartsWith("// ") || header.StartsWith("/SYM64/"))) // the index and the table of long names
                yield return Read(bytes, at, size, file);
            at += size + size % 2;
        }
    }

    static Names Read(byte[] bytes, int at, int size, string file)
    {
        var names = new Names();
        fixed (byte* data = bytes)
        {
            byte none = 0;
            if (LLVMGetBitcodeModuleInContext2(context, LLVMCreateMemoryBufferWithMemoryRange(data + at, size, &none, 0), out nint module) != 0)
                throw new InvalidDataException($"{file} is not compiled to LLVM bitcode");
            for (nint f = LLVMGetFirstFunction(module); f != 0; f = LLVMGetNextFunction(f))
                Add(names, f);
            for (nint g = LLVMGetFirstGlobal(module); g != 0; g = LLVMGetNextGlobal(g))
                Add(names, g);
            for (nint a = LLVMGetFirstGlobalAlias(module); a != 0; a = LLVMGetNextGlobalAlias(a))
                Add(names, a);
        }
        return names;
    }

    static void Add(Names names, nint value)
    {
        int linkage = LLVMGetLinkage(value);
        if (linkage is Internal or Private or ExternalWeak)
            return;
        byte* text = LLVMGetValueName2(value, out nint length);
        var name = Encoding.UTF8.GetString(text, (int)length);
        if (!name.StartsWith("llvm."))
            (LLVMIsDeclaration(value) != 0 || linkage == AvailableElsewhere ? names.Needed : names.Defined).Add(name);
    }
}
