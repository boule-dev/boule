using System.Reflection;
using Boule.Runtime;
using Xunit;

namespace Boule.Tests;

public class ObjectIdTests
{
    /// <summary>An object has room for 47 bits. The numbers after those are in a table, and no two may be the same on either side.</summary>
    [Fact]
    public void Object_ids_stay_unique_after_47_bits()
    {
        var last = typeof(RT).GetField("lastId", BindingFlags.NonPublic | BindingFlags.Static)!;
        var before = last.GetValue(null);
        try
        {
            last.SetValue(null, (1L << 47) - 1500);
            Assert.Equal(
                "[7000, true, true, true, true, 1, true]",
                RubyEngine
                    .Shared.Eval(
                        """
                        objects = 4.times.map {
                          Thread.new {
                            Array.new(1750) { |i| [Object.new, +"s", [i], { i => 1 }, proc { i }, (i..), Class.new][i % 7].tap(&:object_id) }
                          }
                        }.flat_map(&:value)
                        ids = objects.map(&:object_id)
                        copies = objects.last(7).flat_map { [it.dup, it.clone] }
                        late = +"asked by several threads at once"
                        [ids.uniq.size, ids == objects.map(&:object_id), ids.min / 8 < 2**47, ids.max / 8 > 2**47,
                         (copies.map(&:object_id) & ids).empty?, 4.times.map { Thread.new { late.object_id } }.map(&:value).uniq.size,
                         objects.last(7).each(&:freeze).all?(&:frozen?)].inspect
                        """
                    )
                    .ToString()
            );
        }
        finally
        {
            last.SetValue(null, before);
        }
    }
}
