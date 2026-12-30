using Xunit;

namespace Boule.CApi.Tests;

/// <summary>Extensions that have the assemblies of Rilica at their end, for a Boule without them, as the one of these tests is.</summary>
public class ExtensionFileTests
{
    [Theory]
    [InlineData(-5, 1)]
    [InlineData(1L << 40, 1)]
    [InlineData(1, 1L << 40)]
    public void Damaged_lengths_are_noticed(long length, long number)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, [.. new byte[1000], .. BitConverter.GetBytes(length), .. BitConverter.GetBytes(number), .. "BOULE.SO"u8]);
            Assert.Equal("its end is damaged", Assert.Throws<BadImageFormatException>(() => Extension.LoadNeeded(file)).Message);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
