using PearlPhotos.Core;

namespace PearlPhotos.Tests;

public sealed class AssetIdentityTests
{
    [Fact]
    public void New_creates_non_empty_filesystem_safe_id()
    {
        var id = AssetId.New();

        Assert.False(string.IsNullOrWhiteSpace(id.Value));
        Assert.DoesNotContain(Path.DirectorySeparatorChar, id.Value);
        Assert.DoesNotContain(Path.AltDirectorySeparatorChar, id.Value);
        Assert.All(id.Value, character => Assert.DoesNotContain(character, Path.GetInvalidFileNameChars()));
    }

    [Fact]
    public void New_creates_unique_ids()
    {
        var ids = Enumerable.Range(0, 500)
            .Select(_ => AssetId.New().Value)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(500, ids.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("id/with/slash")]
    [InlineData("id\\with\\slash")]
    [InlineData("id:with:colon")]
    public void Parse_rejects_invalid_ids(string value)
    {
        Assert.Throws<ArgumentException>(() => AssetId.Parse(value));
    }
}
