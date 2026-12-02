using PearlPhotos.Core;
using PearlPhotos.Import;

namespace PearlPhotos.Tests;

public sealed class SupportedMediaTypePolicyTests
{
    [Theory]
    [InlineData("photo.jpg")]
    [InlineData("photo.JPEG")]
    [InlineData("photo.PNG")]
    [InlineData("photo.HEIC")]
    [InlineData("photo.heif")]
    [InlineData("scan.TIF")]
    [InlineData("scan.tiff")]
    [InlineData("clip.MOV")]
    [InlineData("clip.mp4")]
    [InlineData("raw.DNG")]
    [InlineData("sony.ARW")]
    [InlineData("hello.gif")]
    [InlineData("dvd.VOB")]
    [InlineData("old.mpg")]
    [InlineData("old.mpeg")]
    [InlineData("camcorder.AVI")]
    [InlineData("old.wmv")]
    [InlineData("phone.3gp")]
    [InlineData("clip.mkv")]
    [InlineData("clip.webm")]
    public void IsSupported_accepts_supported_extensions_case_insensitively(string filename)
    {
        var policy = new SupportedMediaTypePolicy();

        Assert.True(policy.IsSupported(filename));
    }

    [Theory]
    [InlineData("notes.txt")]
    [InlineData("archive.zip")]
    [InlineData("movie.flv")]
    [InlineData("")]
    public void IsSupported_rejects_unsupported_extensions(string filename)
    {
        var policy = new SupportedMediaTypePolicy();

        Assert.False(policy.IsSupported(filename));
    }

    [Theory]
    [InlineData("jpg", MediaType.Photo)]
    [InlineData(".jpeg", MediaType.Photo)]
    [InlineData("HEIC", MediaType.Photo)]
    [InlineData("tiff", MediaType.Photo)]
    [InlineData("MOV", MediaType.Video)]
    [InlineData("mp4", MediaType.Video)]
    [InlineData("dng", MediaType.Raw)]
    [InlineData("ARW", MediaType.Raw)]
    [InlineData("gif", MediaType.Photo)]
    [InlineData("vob", MediaType.Video)]
    [InlineData("avi", MediaType.Video)]
    [InlineData("webm", MediaType.Video)]
    [InlineData("txt", MediaType.Unknown)]
    public void GetMediaTypeGuess_maps_extensions(string extension, MediaType expected)
    {
        var policy = new SupportedMediaTypePolicy();

        Assert.Equal(expected, policy.GetMediaTypeGuess(extension));
    }

    [Fact]
    public void NormalizeExtension_returns_lowercase_without_leading_dot()
    {
        var policy = new SupportedMediaTypePolicy();

        Assert.Equal("heic", policy.NormalizeExtension("IMG_0001.HEIC"));
        Assert.Equal("jpg", policy.NormalizeExtension(".JPG"));
    }
}
