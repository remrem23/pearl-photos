using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;

namespace PearlPhotos.Desktop;

/// <summary>
/// T114: the photo backups for the screen Interface makes (Settings → Backups) and for the tray. The engine is
/// <see cref="PhotoBackupService"/> and <see cref="PhotoBackupPass"/>; <see cref="PhotoBackupRunner"/> keeps the copies up
/// to date while Pearl runs. Here: the places and their states, adding one (with the same-drive warning), turning one
/// off, forgetting one, and the copies of deleted originals with their removal (asked first).
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private PhotoBackupRunner? photoBackups;
    private IReadOnlyList<PhotoBackupStatus> photoBackupStatuses = [];

    /// <summary>Each place's last known state (empty when there are none). Raised as states change.</summary>
    public IReadOnlyList<PhotoBackupStatus> PhotoBackupStatuses
    {
        get => photoBackupStatuses;
        private set
        {
            photoBackupStatuses = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasPhotoBackupPlaces));
            OnPropertyChanged(nameof(PhotoBackupTrayText));
        }
    }

    public bool HasPhotoBackupPlaces => PhotoBackupStatuses.Count > 0;

    /// <summary>The tray menu's line about the copies ("Seagate: 320 files wait · The copy on E: is in order"); empty with no place.</summary>
    public string PhotoBackupTrayText => BackupTrayText.Line(PhotoBackupStatuses, IsBackgroundWorkPaused);

    /// <summary>The runner of the open library (tests wait on <see cref="PhotoBackupRunner.Idle"/>).</summary>
    internal PhotoBackupRunner? PhotoBackups => photoBackups;

    /// <summary>What a chosen folder is for copies (for the screen's hint before Add).</summary>
    public Task<PhotoBackupPlaceCheck> CheckPhotoBackupPlaceAsync(string path)
        => BackupService().CheckPlaceAsync(path);

    /// <summary>
    /// Adds a place and starts copying there. On the photos' own drive Pearl says first that it would not protect from
    /// that drive failing (Copy here anyway / Choose another folder): null when the person chose another. Throws with the
    /// reason when the folder is refused.
    /// </summary>
    public async Task<PhotoBackupDestination?> AddPhotoBackupPlaceAsync(string path)
    {
        var service = BackupService();
        var check = await service.CheckPlaceAsync(path).ConfigureAwait(true);
        if (check is { IsRefused: false, SharesDriveWithPhotos: true }
            && !confirmationService.Confirm(Strings.Backup_SameDriveTitle, Strings.Backup_SameDriveWarning, Strings.Backup_SameDriveKeep, Strings.Backup_SameDriveChooseAnother, ConfirmationKind.Normal))
        {
            return null;
        }

        var destination = await service.AddDestinationAsync(path).ConfigureAwait(true);
        await RefreshPhotoBackupStatusesAsync().ConfigureAwait(true);
        photoBackups?.RequestPass();
        return destination;
    }

    /// <summary>Turns copying to a place on or off; its copies stay.</summary>
    public async Task SetPhotoBackupPlaceEnabledAsync(string destinationId, bool enabled)
    {
        await BackupService().SetEnabledAsync(destinationId, enabled).ConfigureAwait(true);
        photoBackups?.RequestPass();
        await RefreshPhotoBackupStatusesAsync().ConfigureAwait(true);
    }

    /// <summary>Forgets a place: copying there stops; the folder and every copy in it stay.</summary>
    public async Task ForgetPhotoBackupPlaceAsync(string destinationId)
    {
        await BackupService().RemoveDestinationAsync(destinationId).ConfigureAwait(true);
        photoBackups?.Forget(destinationId);
        await RefreshPhotoBackupStatusesAsync().ConfigureAwait(true);
    }

    /// <summary>D37: the copies in a place whose original was deleted.</summary>
    public Task<IReadOnlyList<PhotoBackupDeletedItem>> ListPhotoBackupDeletedAsync(string destinationId)
        => BackupService().ListDeletedInOriginalAsync(destinationId);

    /// <summary>
    /// D37: removes the chosen copies of deleted originals, after asking (they are the last copies). Returns how many were
    /// removed (0 when the person said no).
    /// </summary>
    public async Task<int> RemovePhotoBackupDeletedAsync(string destinationId, IReadOnlyCollection<PhotoBackupDeletedItem> items)
    {
        if (items.Count == 0
            || !confirmationService.Confirm(
                PearlText.Plural(Strings.Backup_RemoveDeletedTitle, items.Count),
                Strings.Backup_RemoveDeletedMessage,
                Strings.Backup_RemoveDeletedButton,
                ConfirmationKind.Destructive))
        {
            return 0;
        }

        var removed = await BackupService().RemoveDeletedCopiesAsync(destinationId, items.Select(item => item.SourceKey).ToList()).ConfigureAwait(true);
        await RefreshPhotoBackupStatusesAsync().ConfigureAwait(true);
        return removed;
    }

    /// <summary>Each place's state now (a look, without copying, for places no pass has reported yet).</summary>
    public async Task RefreshPhotoBackupStatusesAsync()
    {
        if (currentPaths is null)
        {
            PhotoBackupStatuses = [];
            return;
        }

        var service = BackupService();
        var known = photoBackups?.Statuses.ToDictionary(status => status.Destination.Id) ?? [];
        var list = new List<PhotoBackupStatus>();
        foreach (var destination in await service.ListDestinationsAsync().ConfigureAwait(true))
        {
            list.Add(known.TryGetValue(destination.Id, out var status) && status.Destination.IsEnabled == destination.IsEnabled
                ? status with { Destination = destination }
                : await new PhotoBackupPass(service).LookAsync(destination).ConfigureAwait(true));
        }

        PhotoBackupStatuses = list;
    }

    private PhotoBackupService BackupService()
        => photoBackups?.Service ?? coordinator.CreatePhotoBackupService(RequirePaths());

    private void StartPhotoBackups(LibraryPaths paths)
    {
        var runner = new PhotoBackupRunner(coordinator.CreatePhotoBackupService(paths), () => IsBackgroundHeld);
        runner.StatusChanged += (_, _) =>
        {
            ReportBackupActivity(runner.Statuses);
            PostToUi(() => PhotoBackupStatuses = runner.Statuses);
        };
        photoBackups = runner;
        runner.Start();
    }

    private async Task StopPhotoBackupsAsync()
    {
        if (photoBackups is { } runner)
        {
            photoBackups = null;
            await runner.DisposeAsync().ConfigureAwait(true);
        }
    }
}
