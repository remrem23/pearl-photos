using System.Text.Json;
using System.Text.Json.Serialization;
using PearlPhotos.Core;

namespace PearlPhotos.Storage;

public sealed class AppSettingsService : IAppSettingsService
{
    public const string SettingsPathEnvironmentVariable = "PEARL_PHOTOS_SETTINGS_PATH";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string settingsFilePath;

    public AppSettingsService(string? settingsFilePath = null)
    {
        this.settingsFilePath = Path.GetFullPath(
            string.IsNullOrWhiteSpace(settingsFilePath)
                ? ResolveDefaultSettingsPath()
                : settingsFilePath);
    }

    public string SettingsFilePath => settingsFilePath;

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(settingsFilePath))
        {
            return AppSettings.CreateDefault();
        }

        // T90: the settings are written whole (temporary file, then rename), so a read sees the old or the new file. If it
        // cannot be read anyway (a damaged file), the copy of the last good settings is used, not the defaults.
        return await TryReadAsync(settingsFilePath, cancellationToken).ConfigureAwait(false)
            ?? await TryReadAsync(BackupPath, cancellationToken).ConfigureAwait(false)
            ?? AppSettings.CreateDefault();
    }

    /// <summary>The last settings that were read back whole before being replaced.</summary>
    private string BackupPath => settingsFilePath + ".bak";

    private static async Task<AppSettings?> TryReadAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                await using var stream = AtomicFile.OpenRead(path);
                var settings = await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
                return settings is null ? null : Normalize(settings, updateTimestamp: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 3)
            {
                // Held for a moment by the other Pearl process: try again shortly.
                await Task.Delay(50 * attempt, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    /// Saves the settings. The quick viewer's window place is the quick viewer's own (T63): the main window saving its
    /// copy keeps the place as stored, so a quick viewer that closed meanwhile does not lose it.
    /// </summary>
    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (File.Exists(settingsFilePath))
        {
            var stored = await LoadAsync(cancellationToken).ConfigureAwait(false);
            settings = settings with
            {
                QuickViewerWindow = stored.QuickViewerWindow ?? settings.QuickViewerWindow,
                // T142/T143: an older copy of the settings never brings back the card for an iPhone answered meanwhile.
                IPhoneFirstTipsDismissed = Union(stored.IPhoneFirstTipsDismissed, settings.IPhoneFirstTipsDismissed)
            };
        }

        await WriteAsync(settings, cancellationToken).ConfigureAwait(false);
    }

    private static IReadOnlyList<string> Union(IReadOnlyList<string>? first, IReadOnlyList<string>? second)
        => (first ?? []).Concat(second ?? []).Where(key => !string.IsNullOrWhiteSpace(key)).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The quick viewer's window as it closed, into the newest settings (everything else as stored).</summary>
    public async Task SaveQuickViewerWindowAsync(WindowPlacement placement, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(placement);
        var latest = await LoadAsync(cancellationToken).ConfigureAwait(false);
        await WriteAsync(latest with { QuickViewerWindow = placement }, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        var normalized = Normalize(settings, updateTimestamp: true);
        // The current file becomes the backup only when it reads back whole: a damaged file never replaces a good backup.
        if (await TryReadAsync(settingsFilePath, cancellationToken).ConfigureAwait(false) is not null)
        {
            try
            {
                File.Copy(settingsFilePath, BackupPath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The backup is a convenience; the settings are still written whole.
            }
        }

        await AtomicFile.WriteAllTextAsync(settingsFilePath, JsonSerializer.Serialize(normalized, JsonOptions), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task ResetOnboardingAsync(CancellationToken cancellationToken = default)
    {
        var settings = await LoadAsync(cancellationToken).ConfigureAwait(false);
        await SaveAsync(settings with { OnboardingCompleted = false }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetLastLibraryPathAsync(string libraryPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(libraryPath))
        {
            throw new ArgumentException("Library path cannot be empty.", nameof(libraryPath));
        }

        var settings = await LoadAsync(cancellationToken).ConfigureAwait(false);
        await SaveAsync(settings with { LastLibraryPath = Path.GetFullPath(libraryPath) }, cancellationToken)
            .ConfigureAwait(false);
    }

    private static AppSettings Normalize(AppSettings settings, bool updateTimestamp)
    {
        var now = DateTimeOffset.UtcNow;
        var createdAt = settings.CreatedAtUtc == default ? now : settings.CreatedAtUtc;
        return settings with
        {
            LastLibraryPath = string.IsNullOrWhiteSpace(settings.LastLibraryPath)
                ? null
                : Path.GetFullPath(settings.LastLibraryPath),
            Theme = Enum.IsDefined(typeof(AppTheme), settings.Theme) ? settings.Theme : AppTheme.Light,
            ThumbnailCornerStyle = Enum.IsDefined(typeof(ThumbnailCornerStyle), settings.ThumbnailCornerStyle)
                ? settings.ThumbnailCornerStyle
                : ThumbnailCornerStyle.Rounded,
            LocalFirstMode = true,
            AllowCloudFeatures = false,
            AllowTelemetryUpload = false,
            FaceRecognitionEnabled = false,
            OcrEnabled = false,
            SemanticSearchEnabled = false,
            // T143: one store of the iPhones whose first card was answered; Beta 5's second one is carried over and dropped.
            IPhoneFirstTipsDismissed = Union(settings.IPhoneFirstTipsDismissed, settings.IPhoneFirstImportAnswers?.Keys.ToList()),
            IPhoneFirstImportAnswers = null,
            CreatedAtUtc = createdAt,
            UpdatedAtUtc = updateTimestamp ? now : (settings.UpdatedAtUtc == default ? createdAt : settings.UpdatedAtUtc)
        };
    }

    private static string ResolveDefaultSettingsPath()
    {
        var overridePath = Environment.GetEnvironmentVariable(SettingsPathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return overridePath;
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            localAppData = Path.GetTempPath();
        }

        return Path.Combine(localAppData, "Pearl Photos", "settings.json");
    }
}
