using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Boule.Runtime;
using Xunit;

namespace Boule.Tests;

public class LayoutTests
{
    /// <summary>
    /// RT.WordOf reads and writes these as one word of 8 bytes. A new small field in RBasic or RObject can move them: the number for object_id would be
    /// written over that field, or a processor would refuse to change the word at once.
    /// </summary>
    [Fact]
    public void The_number_for_object_id_shares_a_word_with_Frozen()
    {
        var frozen = OffsetOf(typeof(RBasic), "Frozen");
        Assert.Equal(0, frozen % 8);
        Assert.Equal([1, 2, 4], new[] { "Inside", "id", "idToo" }.Select(name => OffsetOf(typeof(RObject), name) - frozen));
    }

    /// <summary>From where the reference to the object points, which is a multiple of 8. Subclasses have the fields at the same places.</summary>
    static long OffsetOf(Type type, string name)
    {
        var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var method = new DynamicMethod("", typeof(long), [typeof(object)], typeof(RObject), true);
        var il = method.GetILGenerator();
        // the difference of two references into the object, which the garbage collector moves together
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldflda, field);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Ret);
        return method.CreateDelegate<Func<object, long>>()(RuntimeHelpers.GetUninitializedObject(typeof(RObject)));
    }
}
