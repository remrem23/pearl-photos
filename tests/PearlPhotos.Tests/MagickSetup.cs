using System.Runtime.CompilerServices;

namespace PearlPhotos.Tests;

internal static class MagickSetup
{
    /// <summary>The test process sets ImageMagick's security policy before anything else uses it, as Pearl does (T88).</summary>
    [ModuleInitializer]
    internal static void Initialize() => PearlPhotos.Media.MagickGuard.EnsureInitialized();
}
