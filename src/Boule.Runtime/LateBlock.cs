using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Boule.Runtime;

/// <summary>
/// The block of a call that the compiler has turned into a loop. As a class it is only needed if the loop cannot do the same as the call, so
/// it is compiled or loaded then.
/// </summary>
public abstract class LateBlock
{
    /// <summary>In a DLL, the compressed assembly with the classes of these blocks.</summary>
    public const string ResourceName = "boule/blocks";

    Proc first; // never runs

    public Proc In(Env around) => (first ??= Load()).AnotherIn(around);

    protected abstract Proc Load();
}

/// <param name="name">The name of the class.</param>
/// <param name="anchor">Any type of the DLL, or of the assembly in it.</param>
[method: CompiledCode(11)]
public sealed class SavedBlock(string name, RuntimeTypeHandle anchor) : LateBlock
{
    static readonly ConditionalWeakTable<Assembly, Assembly> loaded = new();

    public string Name => name;

    protected override Proc Load()
    {
        var assembly = Type.GetTypeFromHandle(anchor).Assembly;
        if (assembly.GetManifestResourceInfo(ResourceName) != null)
            lock (loaded)
                if (!loaded.TryGetValue(assembly, out var blocks))
                    loaded.Add(assembly, assembly = Unpack(assembly));
                else
                    assembly = blocks;
        return (Proc)Activator.CreateInstance(assembly.GetType(name));
    }

    static Assembly Unpack(Assembly dll)
    {
        var bytes = new MemoryStream();
        using (var packed = OperatingSystem.IsBrowser() ? dll.GetManifestResourceStream(ResourceName) : new BrotliStream(dll.GetManifestResourceStream(ResourceName), CompressionMode.Decompress))
            packed.CopyTo(bytes);
        bytes.Position = 0;
        // there it finds the DLL, whose classes it uses
        return (AssemblyLoadContext.GetLoadContext(dll) ?? AssemblyLoadContext.Default).LoadFromStream(bytes);
    }
}

public static partial class RT
{
    [CompiledCode(11)]
    public static Proc NewLateBlock(LateBlock block, Env around) => block.In(around);
}
