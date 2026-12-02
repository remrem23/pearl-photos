using PearlPhotos.Core;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class AppSettingsServiceTests
{
    [Fact]
    public async Task Load_returns_safe_defaults_when_settings_file_is_missing()
    {
        var settingsPath = CreateSettingsPath();
        var settings = await new AppSettingsService(settingsPath).LoadAsync();

        Assert.False(settings.OnboardingCompleted);
        Assert.Null(settings.LastLibraryPath);
        Assert.Equal(AppTheme.Light, settings.Theme);
        Assert.False(settings.DiagnosticsEnabled);
        Assert.True(settings.LocalFirstMode);
        Assert.False(settings.AllowCloudFeatures);
        Assert.False(settings.AllowTelemetryUpload);
        Assert.False(settings.FaceRecognitionEnabled);
        Assert.False(settings.OcrEnabled);
        Assert.False(settings.SemanticSearchEnabled);
        Assert.True(settings.DefaultSkipExactDuplicates);
        Assert.Equal(ThumbnailCornerStyle.Rounded, settings.ThumbnailCornerStyle);
    }

    [Fact]
    public async Task Save_and_load_roundtrips_local_settings_without_enabling_forbidden_flags()
    {
        var settingsPath = CreateSettingsPath();
        var service = new AppSettingsService(settingsPath);
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var settings = AppSettings.CreateDefault() with
            {
                OnboardingCompleted = true,
                LastLibraryPath = root,
                Theme = AppTheme.Dark,
                DiagnosticsEnabled = true,
                AllowCloudFeatures = true,
                AllowTelemetryUpload = true,
                FaceRecognitionEnabled = true,
                OcrEnabled = true,
                SemanticSearchEnabled = true,
                DefaultSkipExactDuplicates = false,
                ThumbnailCornerStyle = ThumbnailCornerStyle.Square
            };

            await service.SaveAsync(settings);
            var loaded = await service.LoadAsync();

            Assert.True(loaded.OnboardingCompleted);
            Assert.Equal(Path.GetFullPath(root), loaded.LastLibraryPath);
            Assert.Equal(AppTheme.Dark, loaded.Theme);
            Assert.True(loaded.DiagnosticsEnabled);
            Assert.True(loaded.LocalFirstMode);
            Assert.False(loaded.AllowCloudFeatures);
            Assert.False(loaded.AllowTelemetryUpload);
            Assert.False(loaded.FaceRecognitionEnabled);
            Assert.False(loaded.OcrEnabled);
            Assert.False(loaded.SemanticSearchEnabled);
            Assert.False(loaded.DefaultSkipExactDuplicates);
            Assert.Equal(ThumbnailCornerStyle.Square, loaded.ThumbnailCornerStyle);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settingsPath)!);
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Reset_onboarding_preserves_other_local_preferences()
    {
        var settingsPath = CreateSettingsPath();
        var service = new AppSettingsService(settingsPath);
        await service.SaveAsync(AppSettings.CreateDefault() with
        {
            OnboardingCompleted = true,
            Theme = AppTheme.Light,
            DiagnosticsEnabled = true,
            DefaultSkipExactDuplicates = false,
            ThumbnailCornerStyle = ThumbnailCornerStyle.Square
        });

        await service.ResetOnboardingAsync();
        var settings = await service.LoadAsync();

        Assert.False(settings.OnboardingCompleted);
        Assert.Equal(AppTheme.Light, settings.Theme);
        Assert.True(settings.DiagnosticsEnabled);
        Assert.False(settings.DefaultSkipExactDuplicates);
        Assert.Equal(ThumbnailCornerStyle.Square, settings.ThumbnailCornerStyle);
    }

    [Fact]
    public async Task Set_last_library_path_persists_full_path()
    {
        var settingsPath = CreateSettingsPath();
        var root = TestLibraryFactory.CreateTempLibraryPath();
        var service = new AppSettingsService(settingsPath);
        try
        {
            await service.SetLastLibraryPathAsync(root);
            var settings = await service.LoadAsync();

            Assert.Equal(Path.GetFullPath(root), settings.LastLibraryPath);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(Path.GetDirectoryName(settingsPath)!);
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    [Fact]
    public async Task Corrupted_settings_file_falls_back_safely()
    {
        var settingsPath = CreateSettingsPath();
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        await File.WriteAllTextAsync(settingsPath, "{ definitely not json");

        var settings = await new AppSettingsService(settingsPath).LoadAsync();

        Assert.False(settings.OnboardingCompleted);
        Assert.True(settings.LocalFirstMode);
        Assert.False(settings.AllowCloudFeatures);
        Assert.False(settings.AllowTelemetryUpload);
        Assert.False(settings.FaceRecognitionEnabled);
        Assert.False(settings.OcrEnabled);
        Assert.False(settings.SemanticSearchEnabled);
        Assert.True(settings.DefaultSkipExactDuplicates);
        Assert.Equal(ThumbnailCornerStyle.Rounded, settings.ThumbnailCornerStyle);
    }

    private static string CreateSettingsPath()
        => Path.Combine(TestLibraryFactory.CreateTempLibraryPath(), "settings.json");
}
