using PearlPhotos.Core;
using PearlPhotos.Import;

namespace PearlPhotos.Tests;

/// <summary>T74 (x-speed, 3): the count comparison counts the Shell's photos and videos by the WPD count's rule.</summary>
public sealed class IPhoneCountCompareTests
{
    [Theory]
    [InlineData("IMG_0001.HEIC", "Internal Storage/202410__/IMG_0001.HEIC", true)]
    [InlineData("IMG_0002.MOV", "Internal Storage/202410__/IMG_0002.MOV", true)]
    [InlineData("IMG_0001.AAE", "Internal Storage/202410__/IMG_0001.AAE", false)]
    // In DCIM any file counts, as in the WPD count.
    [InlineData("IMG_0001.AAE", "Internal Storage/DCIM/100APPLE/IMG_0001.AAE", true)]
    [InlineData("README", "Internal Storage/DCIM/README", false)]
    public void A_Shell_file_counts_as_media_by_the_WPD_rule(string name, string path, bool counted)
    {
        var item = new WindowsIPhoneMediaObject(path, name, SourcePath: path);

        Assert.Equal(counted, WindowsIPhoneMediaEnumerator.IsMediaCandidate(item, new SupportedMediaTypePolicy()));
    }
}
