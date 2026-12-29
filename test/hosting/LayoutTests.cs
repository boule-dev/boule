using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Boule.Runtime;
using Xunit;

namespace Boule.Tests;

public class LayoutTests
{
    /// <summary>
    /// RBasic.Word reads and writes these as one word of 8 bytes. .NET chooses their places: a new field in RBasic could get into the word, and the number for
    /// object_id would be written over it.
    /// </summary>
    [Fact]
    public void The_number_for_object_id_shares_a_word_with_Frozen()
    {
        var word = OffsetOf("id");
        Assert.Equal(0, word % 8);
        Assert.Equal([4, 6, 7], new[] { "idToo", "Frozen", "Small" }.Select(name => OffsetOf(name) - word));
    }

    /// <summary>
    /// With the header of .NET. A small field more can cost 8 bytes in each object of the program, so change these numbers only on purpose.
    /// </summary>
    [Theory]
    [InlineData(typeof(RObject), 48)]
    [InlineData(typeof(RString), 56)]
    [InlineData(typeof(RArray), 48)]
    [InlineData(typeof(RHash), 104)]
    [InlineData(typeof(RRange), 72)]
    [InlineData(typeof(RSymbol), 64)]
    public void Objects_stay_small(Type type, int size)
    {
        RuntimeHelpers.GetUninitializedObject(type); // what .NET allocates for the type itself
        long before = GC.GetAllocatedBytesForCurrentThread();
        RuntimeHelpers.GetUninitializedObject(type);
        Assert.Equal(size, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    /// <summary>From where the reference to the object points, which is a multiple of 8. All types have the fields of RBasic at the same places.</summary>
    static long OffsetOf(string name)
    {
        var field = typeof(RBasic).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var method = new DynamicMethod("", typeof(long), [typeof(object)], typeof(RBasic), true);
        var il = method.GetILGenerator();
        // the difference of two references into the object, which the garbage collector moves together
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldflda, field);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Conv_I8);
        il.Emit(OpCodes.Ret);
        return method.CreateDelegate<Func<object, long>>()(new RBasic());
    }
}
