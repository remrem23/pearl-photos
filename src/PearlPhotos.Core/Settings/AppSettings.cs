using System.Text.Json;
using System.Text.Json.Serialization;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Core;

/// <summary>
/// The app's theme (D14, D15): Pearl Light, its dark version, or whichever Windows uses for apps. Settings files written
/// before T14 hold "PearlLight", "GraphiteGlass" or "MidnightPearl"; only Pearl Light was ever drawn, so all three read
/// as <see cref="Light"/>.
/// </summary>
public enum AppTheme
{
    Light,
    Dark,
    MatchWindows
}

/// <summary>Reads the theme's names, old ones too; writes the new ones.</summary>
public sealed class AppThemeJsonConverter : JsonConverter<AppTheme>
{
    public override AppTheme Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
        {
            return AppTheme.Light;
        }

        return reader.GetString() switch
        {
            "Dark" => AppTheme.Dark,
            "MatchWindows" => AppTheme.MatchWindows,
            // "Light", and before T14 "PearlLight" (the only one drawn), "GraphiteGlass" and "MidnightPearl" (saved only).
            _ => AppTheme.Light
        };
    }

    public override void Write(Utf8JsonWriter writer, AppTheme value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}

public enum ThumbnailCornerStyle
{
    Rounded,
    Square
}

/// <summary>
/// Local application settings stored outside the selected photo library.
/// </summary>
public sealed record AppSettings
{
    [JsonPropertyName("onboarding_completed")]
    public bool OnboardingCompleted { get; init; }

    [JsonPropertyName("last_library_path")]
    public string? LastLibraryPath { get; init; }

    // On the property: it wins over the serializer's general enum converter, so old names read (see AppThemeJsonConverter).
    [JsonPropertyName("theme")]
    [JsonConverter(typeof(AppThemeJsonConverter))]
    public AppTheme Theme { get; init; } = AppTheme.Light;

    /// <summary>Settings → General → Language (T86): Auto follows Windows' language; it applies when Pearl next starts.</summary>
    [JsonPropertyName("ui_language")]
    public UiLanguage UiLanguage { get; init; } = UiLanguage.Auto;

    [JsonPropertyName("diagnostics_enabled")]
    public bool DiagnosticsEnabled { get; init; }

    [JsonPropertyName("local_first_mode")]
    public bool LocalFirstMode { get; init; } = true;

    [JsonPropertyName("allow_cloud_features")]
    public bool AllowCloudFeatures { get; init; }

    [JsonPropertyName("allow_telemetry_upload")]
    public bool AllowTelemetryUpload { get; init; }

    [JsonPropertyName("face_recognition_enabled")]
    public bool FaceRecognitionEnabled { get; init; }

    [JsonPropertyName("ocr_enabled")]
    public bool OcrEnabled { get; init; }

    [JsonPropertyName("semantic_search_enabled")]
    public bool SemanticSearchEnabled { get; init; }

    [JsonPropertyName("default_skip_exact_duplicates")]
    public bool DefaultSkipExactDuplicates { get; init; } = true;

    [JsonPropertyName("thumbnail_corner_style")]
    public ThumbnailCornerStyle ThumbnailCornerStyle { get; init; } = ThumbnailCornerStyle.Rounded;

    /// <summary>Settings → Backups: a catalog backup once a week, when Pearl closes (on unless turned off).</summary>
    [JsonPropertyName("automatic_catalog_backup")]
    public bool AutomaticCatalogBackup { get; init; } = true;

    /// <summary>The viewer's details panel shows (the last choice with its info button, T44).</summary>
    [JsonPropertyName("viewer_info_panel_visible")]
    public bool ViewerInfoPanelVisible { get; init; } = true;

    /// <summary>
    /// Settings → General: the user registered Pearl in Windows' "Open with" (T57a). A portable Pearl that moved
    /// follows with its registration only when this is on.
    /// </summary>
    [JsonPropertyName("open_with_registered")]
    public bool OpenWithRegistered { get; init; }

    /// <summary>
    /// T110 (D32): "Open photos with Pearl Photos?" was asked once (after the first library, or by the installer's last
    /// page), whatever the answer. It is never asked again; Settings → General keeps the button.
    /// </summary>
    [JsonPropertyName("open_with_asked")]
    public bool OpenWithAsked { get; init; }

    /// <summary>
    /// The quick viewer's window as it was last closed (T57b): where it was, its size, and whether it was maximized or
    /// full screen. Kept with the app's settings, never in a library; null until the quick viewer first closes.
    /// </summary>
    [JsonPropertyName("quick_viewer_window")]
    public WindowPlacement? QuickViewerWindow { get; init; }

    /// <summary>
    /// Settings → General (T123): closing the window hides Pearl in the tray, where background work goes on (the
    /// default); off, closing the window closes Pearl.
    /// </summary>
    [JsonPropertyName("close_window_to_tray")]
    public bool CloseWindowToTray { get; init; } = true;

    /// <summary>The one notification "Pearl keeps working in the background" was shown (the first close to the tray).</summary>
    [JsonPropertyName("tray_notice_shown")]
    public bool TrayNoticeShown { get; init; }

    /// <summary>T160: Similar photos was opened once; the left menu no longer tags it "new".</summary>
    [JsonPropertyName("similar_photos_opened")]
    public bool SimilarPhotosOpened { get; init; }

    /// <summary>
    /// T142: the iPhones (their device keys) for which "Before your first import" is not shown again: skipped, or "Don't
    /// show again for this iPhone".
    /// </summary>
    [JsonPropertyName("iphone_first_tips_dismissed")]
    public IReadOnlyList<string> IPhoneFirstTipsDismissed { get; init; } = [];

    /// <summary>
    /// T114, D44 3A: the one reminder that the photos have no copy on another drive was shown (after the first large
    /// folder); it is never shown again.
    /// </summary>
    [JsonPropertyName("backup_reminder_shown")]
    public bool BackupReminderShown { get; init; }

    /// <summary>iPhone Import: the size of the picker's tiles, as the slider was last left (T68).</summary>
    public const double DefaultIPhoneTileSize = 132;

    [JsonPropertyName("iphone_tile_size")]
    public double IPhoneTileSize { get; init; } = DefaultIPhoneTileSize;

    /// <summary>T201 (D56): Places opens as the person left it: the flat map the first time, the globe once chosen.</summary>
    [JsonPropertyName("places_globe")]
    public bool PlacesGlobe { get; init; }

    /// <summary>T201: Places was opened once: the "new" tag beside it in the menu goes.</summary>
    [JsonPropertyName("places_opened")]
    public bool PlacesOpened { get; init; }

    /// <summary>
    /// T205 (D60): People's first look through the library pauses while a laptop runs on its battery and goes on by
    /// itself on mains power (on by default; a computer without a battery is never held). The person's own pause stays
    /// until the person lifts it.
    /// </summary>
    /// <summary>T206: People was opened once: the "new" tag beside it in the menu goes.</summary>
    [JsonPropertyName("people_opened")]
    public bool PeopleOpened { get; init; }

    [JsonPropertyName("people_pause_on_battery")]
    public bool PeoplePauseOnBattery { get; init; } = true;

    /// <summary>T205 (D60): how the People "Review" tab shows its questions, as last chosen: one face at a time the first time.</summary>
    [JsonPropertyName("people_review_view")]
    [JsonConverter(typeof(JsonStringEnumConverter<PeopleReviewView>))]
    public PeopleReviewView PeopleReviewView { get; init; } = PeopleReviewView.OneByOne;

    /// <summary>
    /// Beta 5 only (T143): the second store of the card's answers ("iphone-366a0767915b" → "done", "skipped", "never").
    /// Read to carry them over into <see cref="IPhoneFirstTipsDismissed"/>, never written again.
    /// </summary>
    [JsonPropertyName("iphone_first_import_answers")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? IPhoneFirstImportAnswers { get; init; }

    /// <summary>
    /// T119 (D42): the person's answer to "Check once a day for a new version of Pearl?": null until asked (then Pearl
    /// never checks), true or false after. Settings → Privacy changes it.
    /// </summary>
    [JsonPropertyName("update_check_consent")]
    public bool? UpdateCheckConsent { get; init; }

    /// <summary>T119: when Pearl last asked GitHub for the latest version (successfully or not); null before the first time.</summary>
    [JsonPropertyName("update_last_checked_utc")]
    public DateTimeOffset? UpdateLastCheckedUtc { get; init; }

    /// <summary>T119: the newer version found by the last check, kept until it is installed or a newer one comes.</summary>
    [JsonPropertyName("update_available")]
    public UpdateOffer? UpdateAvailable { get; init; }

    /// <summary>T119: "Skip this version": its notice is not shown again (a newer one is).</summary>
    [JsonPropertyName("update_skipped_version")]
    public string? UpdateSkippedVersion { get; init; }

    [JsonPropertyName("created_at_utc")]
    public DateTimeOffset CreatedAtUtc { get; init; }

    [JsonPropertyName("updated_at_utc")]
    public DateTimeOffset UpdatedAtUtc { get; init; }

    public static AppSettings CreateDefault(DateTimeOffset? now = null)
    {
        var timestamp = now ?? DateTimeOffset.UtcNow;
        return new AppSettings
        {
            OnboardingCompleted = false,
            LastLibraryPath = null,
            Theme = AppTheme.Light,
            DiagnosticsEnabled = false,
            LocalFirstMode = true,
            AllowCloudFeatures = false,
            AllowTelemetryUpload = false,
            FaceRecognitionEnabled = false,
            OcrEnabled = false,
            SemanticSearchEnabled = false,
            DefaultSkipExactDuplicates = true,
            ThumbnailCornerStyle = ThumbnailCornerStyle.Rounded,
            ViewerInfoPanelVisible = true,
            CreatedAtUtc = timestamp,
            UpdatedAtUtc = timestamp
        };
    }
}

/// <summary>A window's place on screen in device-independent units, and how it was shown (T57b).</summary>
public sealed record WindowPlacement
{
    [JsonPropertyName("left")]
    public double Left { get; init; }

    [JsonPropertyName("top")]
    public double Top { get; init; }

    [JsonPropertyName("width")]
    public double Width { get; init; }

    [JsonPropertyName("height")]
    public double Height { get; init; }

    [JsonPropertyName("maximized")]
    public bool IsMaximized { get; init; }

    [JsonPropertyName("full_screen")]
    public bool IsFullScreen { get; init; }
}

/// <summary>
/// T119: a newer Pearl on GitHub Releases: its version (from the tag), its release page, and its installer with the
/// installer's SHA-256 file (null when the release has none).
/// </summary>
public sealed record UpdateOffer
{
    [JsonPropertyName("version")]
    public string Version { get; init; } = "";

    [JsonPropertyName("page_url")]
    public string PageUrl { get; init; } = "";

    [JsonPropertyName("setup_url")]
    public string? SetupUrl { get; init; }

    [JsonPropertyName("setup_name")]
    public string? SetupName { get; init; }

    [JsonPropertyName("setup_sha256_url")]
    public string? SetupSha256Url { get; init; }
}
