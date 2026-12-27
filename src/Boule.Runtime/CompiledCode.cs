using System.Reflection;

namespace Boule.Runtime;

/// <summary>
/// Marks what compiled Ruby code uses of the runtime. DLLs that exist already keep using it, so from version 1.0 on such a member
/// must neither change its signature nor its meaning, and can only go with a new major version. To replace one, add another
/// member and move the old one to a file Compat.cs. On a class the mark stands for its constructor without parameters.
/// test/compat/interface.txt lists them all.
/// </summary>
/// <param name="since">The number of the interface that was the first to have it.</param>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Constructor)]
public sealed class CompiledCodeAttribute(int since) : Attribute
{
    /// <summary>Goes up by one when members are added.</summary>
    public const int Current = 18;

    /// <summary>The oldest interface whose DLLs still run. Becomes Current when a member is changed or removed.</summary>
    public const int Oldest = 1;

    public int Since => since;

    /// <summary>The mark of a member, or null.</summary>
    public static CompiledCodeAttribute Of(MethodBase member) =>
        member.GetCustomAttribute<CompiledCodeAttribute>(false)
        ?? (
            member.IsConstructor && member.GetParameters().Length == 0
                ? member.DeclaringType.GetCustomAttribute<CompiledCodeAttribute>(false)
                : null
        );
}

/// <summary>On a saved assembly: the interface it was compiled for.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
[method: CompiledCode(1)]
public sealed class CompiledForAttribute(int version) : Attribute
{
    public int Version => version;
}
