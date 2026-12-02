using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Desktop;

/// <summary>
/// T114, the screen: Settings → Backups as the owner approved it (the mock; D36, D37, D44). The hero says in how many
/// copies the photos are and what is wrong, with four numbers once; the places with their states; Add a place… (three
/// steps); the copies whose original was deleted and the previous versions, each removed only after asking; the catalog
/// copies; how it works. The engine (<see cref="PhotoBackupService"/>, <see cref="PhotoBackupPass"/>,
/// <see cref="PhotoBackupRunner"/>) copies; this only reads and asks.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>D45: Backups is a page of its own in the menu (Manage), not a section of Settings.</summary>
    public const string BackupsPage = "Backups";

    private ObservableCollection<BackupPlaceViewModel>? backupPlaces;
    private PhotoBackupAmount backupLibraryAmount = PhotoBackupAmount.None;
    private PhotoBackupAmount backupDeletedAmount = PhotoBackupAmount.None;
    private PhotoBackupAmount backupPreviousAmount = PhotoBackupAmount.None;
    private bool backupPreviousOnNetwork;
    private bool backupStatusesRead;
    private int backupReadingsQueued;
    private string? backupNotice;
    private IBackupsDialogService? backupsDialogs;
    private IRecycleBin? backupsRecycleBin;
    private ICommand? addBackupPlaceCommand;
    private ICommand? showBackupDeletedCommand;
    private ICommand? removeBackupDeletedCommand;
    private ICommand? showPreviousVersionsCommand;
    private ICommand? clearPreviousVersionsCommand;
    private ICommand? openBackupsSettingsCommand;
    private ICommand? dismissBackupNoticeCommand;

    /// <summary>The add window and the list of deleted originals (tests answer them).</summary>
    internal IBackupsDialogService BackupsDialogs
    {
        get => backupsDialogs ??= new BackupsDialogService();
        set => backupsDialogs = value;
    }

    /// <summary>Clearing previous versions on a drive sends them to the Windows Recycle Bin (tests pretend).</summary>
    internal IRecycleBin BackupsRecycleBin
    {
        get => backupsRecycleBin ??= new WindowsRecycleBin();
        set => backupsRecycleBin = value;
    }

    /// <summary>The places, each with its state (follows <see cref="PhotoBackupStatuses"/>).</summary>
    public ObservableCollection<BackupPlaceViewModel> BackupPlaces => backupPlaces ??= [];

    /// <summary>The screen follows the engine's states, the pause and the library from the start.</summary>
    private void InitializeBackupsScreen()
    {
        PropertyChanged += OnBackupStatusesChanged;
        InitializeBackupsCatalog();
    }

    public bool IsBackupsPage => CurrentPage == BackupsPage;

    // The menu item's short state (D45): nothing or a check, a small turning circle while it copies, a dot to look at.

    /// <summary>Every place on is in order and nothing is copying: a check.</summary>
    public bool IsBackupNavOk => HasLibrary && BackupPlaces.Any(place => place.IsEnabled) && !IsBackupNavCopying && !IsBackupNavAttention
                                 && BackupPlaces.Where(place => place.IsEnabled).All(place => place.Status.State == PhotoBackupState.AllCopied || place.Status is { State: PhotoBackupState.Waiting, FilesWaiting: 0 });

    /// <summary>A place is copying: the small turning circle.</summary>
    public bool IsBackupNavCopying => HasLibrary && !IsBackupNavAttention && BackupPlaces.Any(place => place.IsCopying);

    /// <summary>Files wait for a place, a drive has been away a week, low space or copying stopped: a dot.</summary>
    public bool IsBackupNavAttention => HasLibrary && (HasBackupPlaceLongAway || BackupPlaces.Any(place => place.IsEnabled
        && (place.Status.State is PhotoBackupState.LowSpace or PhotoBackupState.Error || place.Status is { State: PhotoBackupState.Waiting, FilesWaiting: > 0 })));

    /// <summary>The dot is red when copying stopped on an error.</summary>
    public bool IsBackupNavProblem => IsBackupNavAttention && BackupPlaces.Any(place => place.IsEnabled && place.Status.State == PhotoBackupState.Error);

    /// <summary>The menu item's tooltip: the hero's line.</summary>
    public string BackupNavTip => BackupPlaces.Count == 0 ? Strings.BackupsScreen_HealthNoCopies : BackupsHeroLine;

    public bool HasBackupPlacesShown => HasLibrary && BackupPlaces.Count > 0;

    /// <summary>No place yet: the empty state with Add a place… and one sentence why.</summary>
    public bool IsBackupsEmpty => HasLibrary && backupStatusesRead && BackupPlaces.Count == 0;

    // The hero ---------------------------------------------------------------------------------------------------------

    /// <summary>Places that hold (or held) a whole copy: "Your photos are in 2 copies".</summary>
    public int BackupCopiesCount => BackupPlaces.Count(place => place.HoldsFullCopy);

    public string BackupsHeroTitle => BackupCopiesCount > 0
        ? PearlText.Plural(Strings.BackupsScreen_HeroCopies, BackupCopiesCount)
        : Strings.BackupsScreen_HeroFirstCopyComing;

    /// <summary>One line: all in order, or what is wrong first.</summary>
    public string BackupsHeroLine
    {
        get
        {
            var places = BackupPlaces.Where(place => place.IsEnabled).ToList();
            if (places.Count == 0)
            {
                return Strings.BackupsScreen_HeroAllOff;
            }

            var problem = places.FirstOrDefault(place => place.Tone == BackupPlaceTone.Problem)
                          ?? places.FirstOrDefault(place => place.Status.State == PhotoBackupState.LowSpace)
                          ?? places.FirstOrDefault(place => place.Status.State == PhotoBackupState.Waiting)
                          ?? places.FirstOrDefault(place => place.IsHeld);
            var full = places.FirstOrDefault(place => place.Status.State == PhotoBackupState.AllCopied);
            var fullPart = full is null ? "" : PearlText.Format(Strings.BackupsScreen_HeroFullAt, full.OnName) + " ";
            if (problem is null)
            {
                var copying = places.FirstOrDefault(place => place.IsCopying);
                return copying is null
                    ? Strings.BackupsScreen_HeroAllInOrder
                    : fullPart + PearlText.Format(Strings.BackupsScreen_HeroCopyingTo, copying.OnName);
            }

            var what = problem.IsHeld ? Strings.BackupsScreen_HeroPaused
                : problem.Status.State switch
                {
                    PhotoBackupState.Waiting => PearlText.Plural(problem.IsNetwork ? Strings.BackupsScreen_HeroFolderAway : Strings.BackupsScreen_HeroDriveAway,
                        problem.Status.FilesWaiting, problem.Name),
                    PhotoBackupState.LowSpace => PearlText.Format(Strings.BackupsScreen_HeroLowSpace, problem.OnName),
                    _ => PearlText.Format(Strings.BackupsScreen_HeroStopped, problem.OnName)
                };
            return fullPart + what;
        }
    }

    public bool IsBackupsHeroOk => BackupCopiesCount > 0 && !BackupPlaces.Any(place => place.NeedsLook || place.IsHeld);

    /// <summary>"443 GB": the photos and videos of the library (what is copied).</summary>
    public string BackupsLibrarySizeText => DesktopMetadataFormatter.FormatFileSize(backupLibraryAmount.Bytes);

    /// <summary>"2 of 3": places in order (all copied or copying) of all.</summary>
    public string BackupsPlacesInOrderText => PearlText.Format(Strings.Library_CountOfTotal, BackupPlaces.Count(place => place.IsInOrder), BackupPlaces.Count);

    /// <summary>When everything last matched in a place ("today · 14:20"), or "not yet".</summary>
    public string BackupsLastMatchText => BackupPlaces.Select(place => place.Destination.LastFullMatchAtUtc).Max() is { } at
        ? DesktopMetadataFormatter.FormatDateInSentence(at, DateTimeOffset.Now)
        : Strings.BackupsScreen_NotYet;

    /// <summary>Files waiting for a place that is not there, short of space or stopped.</summary>
    public int BackupsWaitingCount => BackupPlaces.Where(place => place.IsEnabled).Sum(place => place.Status.FilesWaiting);

    public string BackupsWaitingText => PearlFormat.Number(BackupsWaitingCount);

    // Deleted in the original (D37) ------------------------------------------------------------------------------------

    public int BackupDeletedCount => backupDeletedAmount.Files;

    public bool HasBackupDeleted => backupDeletedAmount.Files > 0;

    public string BackupDeletedText => HasBackupDeleted
        ? PearlText.Format(Strings.BackupsScreen_AmountLine, PearlText.Plural(Strings.BackupsScreen_FilesCount, backupDeletedAmount.Files), DesktopMetadataFormatter.FormatFileSize(backupDeletedAmount.Bytes))
        : Strings.BackupsScreen_NothingDeleted;

    public ICommand ShowBackupDeletedCommand => showBackupDeletedCommand ??= new AsyncRelayCommand(ShowBackupDeletedAsync, () => HasBackupDeleted);

    public ICommand RemoveBackupDeletedCommand => removeBackupDeletedCommand ??= new AsyncRelayCommand(RemoveBackupDeletedAsync, () => HasBackupDeleted);

    // Previous versions (D37, D44 1A: kept always) ---------------------------------------------------------------------

    public int BackupPreviousCount => backupPreviousAmount.Files;

    public bool HasBackupPrevious => backupPreviousAmount.Files > 0;

    public string BackupPreviousText => HasBackupPrevious
        ? PearlText.Format(Strings.BackupsScreen_AmountLine, PearlText.Plural(Strings.BackupsScreen_FilesCount, backupPreviousAmount.Files), DesktopMetadataFormatter.FormatFileSize(backupPreviousAmount.Bytes))
        : Strings.BackupsScreen_NoPreviousVersions;

    public ICommand ShowPreviousVersionsCommand => showPreviousVersionsCommand ??= new RelayCommand(_ => ShowPreviousVersions(), () => HasBackupPrevious);

    public ICommand ClearPreviousVersionsCommand => clearPreviousVersionsCommand ??= new AsyncRelayCommand(ClearPreviousVersionsAsync, () => HasBackupPrevious);

    // Add, open, the notice ----------------------------------------------------------------------------------------------

    public ICommand AddBackupPlaceCommand => addBackupPlaceCommand ??= new AsyncRelayCommand(AddBackupPlaceAsync, () => HasLibrary);

    /// <summary>Settings → Backups, from Library health and the reminder.</summary>
    public ICommand OpenBackupsSettingsCommand => openBackupsSettingsCommand ??= new RelayCommand(_ => OpenBackupsSettings());

    /// <summary>What the last action on the screen did, or why it could not (in words).</summary>
    public string? BackupNotice
    {
        get => backupNotice;
        private set
        {
            backupNotice = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasBackupNotice));
        }
    }

    public bool HasBackupNotice => !string.IsNullOrEmpty(backupNotice);

    public ICommand DismissBackupNoticeCommand => dismissBackupNoticeCommand ??= new RelayCommand(_ => BackupNotice = null);

    /// <summary>Reads the screen again (the places' states, the amounts): when the section opens, and after changes.</summary>
    /// <summary>T186: Settings → Backups read the copies' state as it opened (tests wait for it).</summary>
    internal Task SettingsBackupsLoad { get; private set; } = Task.CompletedTask;

    public async Task RefreshBackupsScreenAsync()
    {
        await RefreshPhotoBackupStatusesAsync().ConfigureAwait(true);
        backupStatusesRead = HasLibrary;
        await ReadBackupAmountsAsync().ConfigureAwait(true);
    }

    /// <summary>The Backups page (from the menu, Settings' link, Library health and the reminder); it reads itself as it opens.</summary>
    internal void OpenBackupsSettings() => NavigateToPage(BackupsPage);

    internal void ShowBackupPlaceInExplorer(BackupPlaceViewModel place)
    {
        try
        {
            folderActionService.OpenFolder(place.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            BackupNotice = PearlText.Format(Strings.BackupsScreen_CannotOpenFolder, place.Path);
        }
    }

    internal async Task TurnBackupPlaceAsync(BackupPlaceViewModel place, bool on)
    {
        place.IsMenuOpen = false;
        await SetPhotoBackupPlaceEnabledAsync(place.Id, on).ConfigureAwait(true);
        await ReadBackupAmountsAsync().ConfigureAwait(true);
    }

    /// <summary>Forget a place: asked first, with the words that the folder and every copy in it stay.</summary>
    internal async Task<bool> ForgetBackupPlaceAsync(BackupPlaceViewModel place)
    {
        place.IsMenuOpen = false;
        if (!confirmationService.Confirm(
                PearlText.Format(Strings.BackupsScreen_ForgetTitle, place.Name),
                PearlText.Format(Strings.BackupsScreen_ForgetMessage, place.Path),
                Strings.BackupsScreen_ForgetButton,
                ConfirmationKind.Normal))
        {
            return false;
        }

        await ForgetPhotoBackupPlaceAsync(place.Id).ConfigureAwait(true);
        await ReadBackupAmountsAsync().ConfigureAwait(true);
        BackupNotice = PearlText.Format(Strings.BackupsScreen_Forgotten, place.Path);
        return true;
    }

    /// <summary>Add a place…: the window checks the folder and starts copying there.</summary>
    internal async Task AddBackupPlaceAsync()
    {
        var service = BackupService();
        var library = await PhotoBackupReadings.LibraryAsync(service).ConfigureAwait(true);
        var dialog = new AddBackupPlaceViewModel(
            path => BackupService().CheckPlaceAsync(path),
            PhotoBackupDisk.Space,
            StartBackupPlaceAsync,
            () => folderPickerService.PickFolder(null, Strings.BackupsScreen_AddPickTitle),
            library);
        BackupsDialogs.ShowAddPlace(dialog);
    }

    /// <summary>
    /// Adds the checked place (the window has said what the same drive means, so it is not asked again) and starts
    /// copying. The reason in words when the folder can't take copies after all.
    /// </summary>
    internal async Task<string?> StartBackupPlaceAsync(string path)
    {
        try
        {
            var destination = await BackupService().AddDestinationAsync(path).ConfigureAwait(true);
            await RefreshPhotoBackupStatusesAsync().ConfigureAwait(true);
            photoBackups?.RequestPass();
            await ReadBackupAmountsAsync().ConfigureAwait(true);
            BackupNotice = PearlText.Format(Strings.BackupsScreen_Added, BackupPlaceViewModel.OnNameOf(destination));
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PearlLog.Warning("backup", $"A backup place could not be added: {path}.", ex);
            return PearlText.Format(Strings.BackupsScreen_AddCannotWrite, BackupPlaceViewModel.ReasonInWords(ex.Message));
        }
    }

    private async Task ShowBackupDeletedAsync()
    {
        var rows = new List<BackupDeletedRow>();
        var service = BackupService();
        foreach (var place in BackupPlaces)
        {
            foreach (var item in await service.ListDeletedInOriginalAsync(place.Id).ConfigureAwait(true))
            {
                rows.Add(new BackupDeletedRow(place.Name, item.CopyPath, DesktopMetadataFormatter.FormatFileSize(item.Size),
                    DesktopMetadataFormatter.FormatDayWords(item.GoneSinceUtc, DateTimeOffset.Now),
                    PhotoBackupReadings.CopyFullPath(place.Destination, item.CopyPath)));
            }
        }

        BackupsDialogs.ShowDeletedList(new BackupDeletedListViewModel(rows, backupDeletedAmount));
    }

    /// <summary>D37: removes every copy whose original was deleted, after asking (they are the last copies).</summary>
    private async Task RemoveBackupDeletedAsync()
    {
        var amount = backupDeletedAmount;
        if (amount.Files == 0
            || !confirmationService.Confirm(
                PearlText.Plural(Strings.Backup_RemoveDeletedTitle, amount.Files),
                PearlText.Format(Strings.BackupsScreen_RemoveDeletedMessage, DesktopMetadataFormatter.FormatFileSize(amount.Bytes)),
                Strings.Backup_RemoveDeletedButton,
                ConfirmationKind.Destructive))
        {
            return;
        }

        var service = BackupService();
        var removed = 0;
        foreach (var place in BackupPlaces.ToList())
        {
            var items = await service.ListDeletedInOriginalAsync(place.Id).ConfigureAwait(true);
            if (items.Count > 0)
            {
                removed += await service.RemoveDeletedCopiesAsync(place.Id, items.Select(item => item.SourceKey).ToList()).ConfigureAwait(true);
            }
        }

        await RefreshBackupsScreenAsync().ConfigureAwait(true);
        BackupNotice = removed == amount.Files
            ? PearlText.Plural(Strings.BackupsScreen_RemovedDeleted, removed)
            : PearlText.Format(Strings.BackupsScreen_RemovedDeletedPartly, removed, amount.Files);
    }

    private void ShowPreviousVersions()
    {
        var folder = BackupPlaces.Select(place => PhotoBackupReadings.PreviousVersionsFolder(place.Destination)).FirstOrDefault(Directory.Exists);
        if (folder is not null)
        {
            try
            {
                folderActionService.OpenFolder(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                BackupNotice = PearlText.Format(Strings.BackupsScreen_CannotOpenFolder, folder);
            }
        }
    }

    /// <summary>
    /// D44 1A: previous versions stay until the person clears them. Asked first with how many and how much, and honestly
    /// whether they can come back: on a drive they go to the Recycle Bin; a network folder has none.
    /// </summary>
    private async Task ClearPreviousVersionsAsync()
    {
        var amount = backupPreviousAmount;
        if (amount.Files == 0)
        {
            return;
        }

        var message = backupPreviousOnNetwork ? Strings.BackupsScreen_ClearPreviousNetwork : Strings.BackupsScreen_ClearPreviousRecycle;
        if (!confirmationService.Confirm(
                PearlText.Plural(Strings.BackupsScreen_ClearPreviousTitle, amount.Files, DesktopMetadataFormatter.FormatFileSize(amount.Bytes)),
                message,
                Strings.BackupsScreen_ClearPreviousButton,
                ConfirmationKind.Destructive))
        {
            return;
        }

        var cleared = 0;
        var kept = 0;
        foreach (var place in BackupPlaces.ToList())
        {
            var (done, left) = await Task.Run(() => ClearPreviousVersions(place.Destination)).ConfigureAwait(true);
            cleared += done;
            kept += left;
        }

        await ReadBackupAmountsAsync().ConfigureAwait(true);
        PearlLog.Info("backup", $"The person cleared {cleared} previous version(s); {kept} could not be removed.");
        BackupNotice = kept == 0
            ? PearlText.Plural(Strings.BackupsScreen_ClearedPrevious, cleared)
            : PearlText.Format(Strings.BackupsScreen_ClearedPreviousPartly, cleared, cleared + kept);
    }

    /// <summary>Only the files inside the place's previous-versions folder; to the Recycle Bin on a drive.</summary>
    private (int Done, int Left) ClearPreviousVersions(PhotoBackupDestination destination)
    {
        var files = PhotoBackupReadings.PreviousVersionFiles(destination);
        if (files.Count == 0)
        {
            return (0, 0);
        }

        var root = PhotoBackupReadings.PreviousVersionsFolder(destination);
        int done = 0, left = 0;
        if (BackupPlaceViewModel.IsNetworkPath(destination.RootPath))
        {
            foreach (var file in files)
            {
                try
                {
                    File.Delete(file);
                    done++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    left++;
                }
            }
        }
        else
        {
            foreach (var chunk in files.Chunk(200))
            {
                foreach (var outcome in BackupsRecycleBin.MoveToRecycleBin(chunk))
                {
                    if (outcome.Recycled)
                    {
                        done++;
                    }
                    else
                    {
                        left++;
                    }
                }
            }
        }

        RemoveEmptyFolders(root);
        return (done, left);
    }

    private static void RemoveEmptyFolders(string root)
    {
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(folder => folder.Length))
            {
                if (!Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Empty folders left behind are harmless.
        }
    }

    /// <summary>Tests and pictures: places in states a short run can't show (copying for hours, a drive away for a week).</summary>
    internal void ShowPhotoBackupStatusesForCapture(IReadOnlyList<PhotoBackupStatus> statuses)
    {
        backupStatusesRead = true;
        PhotoBackupStatuses = statuses;
    }

    // Following the engine -----------------------------------------------------------------------------------------------

    private void OnBackupStatusesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PhotoBackupStatuses))
        {
            // The places are known once the engine said them for this library (none is an answer too).
            backupStatusesRead |= HasLibrary;
            if (SyncBackupPlaces())
            {
                QueueBackupAmounts();
            }
        }
        else if (e.PropertyName is nameof(IsBackgroundWorkPaused))
        {
            foreach (var place in BackupPlaces)
            {
                place.RaiseAll();
            }

            RaiseBackupsScreen();
            OnPropertyChanged(nameof(PhotoBackupTrayText));
        }
        else if (e.PropertyName is nameof(CurrentPage))
        {
            OnPropertyChanged(nameof(IsBackupsPage));
            if (IsBackupsPage && HasLibrary)
            {
                PostToUi(async () =>
                {
                    try
                    {
                        await RefreshBackupsScreenAsync().ConfigureAwait(true);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        PearlLog.Warning("backup", "The backups page could not be read.", ex);
                    }
                });
            }
        }
        else if (e.PropertyName is nameof(HasLibrary))
        {
            // Another library (or none): what it has is read again before "no copies" is said.
            backupStatusesRead = false;
            RaiseBackupsScreen();
            if (HasLibrary)
            {
                PostToUi(async () =>
                {
                    try
                    {
                        await RefreshBackupsScreenAsync().ConfigureAwait(true);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        PearlLog.Warning("backup", "The backups screen could not be read.", ex);
                    }
                });
            }
        }
    }

    /// <summary>The places follow the statuses (same objects, so the list does not jump); true when a state changed.</summary>
    private bool SyncBackupPlaces()
    {
        var places = BackupPlaces;
        var statuses = PhotoBackupStatuses;
        var changed = false;
        var now = DateTimeOffset.UtcNow;
        for (var index = places.Count - 1; index >= 0; index--)
        {
            if (statuses.All(status => status.Destination.Id != places[index].Id))
            {
                places.RemoveAt(index);
                changed = true;
            }
        }

        for (var index = 0; index < statuses.Count; index++)
        {
            var status = statuses[index];
            var place = places.FirstOrDefault(item => item.Id == status.Destination.Id);
            if (place is null)
            {
                place = new BackupPlaceViewModel(this, status);
                place.Update(status, null, now);
                places.Insert(Math.Min(index, places.Count), place);
                changed = true;
            }
            else
            {
                changed |= place.Status.State != status.State || place.Destination.IsEnabled != status.Destination.IsEnabled
                           || place.Destination.LastFullMatchAtUtc != status.Destination.LastFullMatchAtUtc;
                place.Update(status, null, now);
            }
        }

        RaiseBackupsScreen();
        return changed;
    }

    /// <summary>The amounts are read again after a state changes, not on every step of the copying.</summary>
    private void QueueBackupAmounts()
    {
        if (Interlocked.Exchange(ref backupReadingsQueued, 1) == 1)
        {
            return;
        }

        PostToUi(async () =>
        {
            try
            {
                await ReadBackupAmountsAsync().ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                PearlLog.Warning("backup", "The backups screen's amounts could not be read.", ex);
            }
        });
    }

    /// <summary>What each place holds, the copies of deleted originals, the previous versions and the library's size.</summary>
    internal async Task ReadBackupAmountsAsync()
    {
        Interlocked.Exchange(ref backupReadingsQueued, 0);
        if (currentPaths is null)
        {
            return;
        }

        var service = BackupService();
        var places = BackupPlaces.ToList();
        var library = await PhotoBackupReadings.LibraryAsync(service).ConfigureAwait(true);
        var deleted = PhotoBackupAmount.None;
        var previous = PhotoBackupAmount.None;
        var previousOnNetwork = false;
        var held = new Dictionary<string, PhotoBackupAmount>(StringComparer.Ordinal);
        foreach (var place in places)
        {
            held[place.Id] = await PhotoBackupReadings.CopiesAsync(service, place.Id).ConfigureAwait(true);
            var gone = await PhotoBackupReadings.DeletedInOriginalAsync(service, place.Id).ConfigureAwait(true);
            deleted = new PhotoBackupAmount(deleted.Files + gone.Files, deleted.Bytes + gone.Bytes);
            var destination = place.Destination;
            var versions = await Task.Run(() => PhotoBackupReadings.PreviousVersions(destination)).ConfigureAwait(true);
            previous = new PhotoBackupAmount(previous.Files + versions.Files, previous.Bytes + versions.Bytes);
            previousOnNetwork |= versions.Files > 0 && place.IsNetwork;
        }

        backupLibraryAmount = library;
        backupDeletedAmount = deleted;
        backupPreviousAmount = previous;
        backupPreviousOnNetwork = previousOnNetwork;
        var now = DateTimeOffset.UtcNow;
        foreach (var place in BackupPlaces)
        {
            if (held.TryGetValue(place.Id, out var amount))
            {
                place.Update(place.Status, amount, now);
            }
        }

        RaiseBackupsScreen();
    }

    private void RaiseBackupsScreen()
    {
        foreach (var name in new[]
                 {
                     nameof(HasBackupPlacesShown), nameof(IsBackupsEmpty), nameof(BackupCopiesCount), nameof(BackupsHeroTitle), nameof(BackupsHeroLine),
                     nameof(IsBackupsHeroOk), nameof(BackupsLibrarySizeText), nameof(BackupsPlacesInOrderText), nameof(BackupsLastMatchText),
                     nameof(BackupsWaitingCount), nameof(BackupsWaitingText), nameof(BackupDeletedCount), nameof(HasBackupDeleted), nameof(BackupDeletedText),
                     nameof(BackupPreviousCount), nameof(HasBackupPrevious), nameof(BackupPreviousText), nameof(IsBackupNavOk),
                     nameof(IsBackupNavCopying), nameof(IsBackupNavAttention), nameof(IsBackupNavProblem), nameof(BackupNavTip)
                 })
        {
            OnPropertyChanged(name);
        }

        foreach (var command in new[] { showBackupDeletedCommand, removeBackupDeletedCommand, clearPreviousVersionsCommand, addBackupPlaceCommand })
        {
            (command as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        }

        (showPreviousVersionsCommand as RelayCommand)?.RaiseCanExecuteChanged();
        RaiseBackupHealth();
    }
}

/// <summary>One copy whose original was deleted, in the list.</summary>
public sealed record BackupDeletedRow(string PlaceName, string CopyPath, string Size, string GoneSince, string FullPath);

/// <summary>"Deleted in the original — kept in the copy": the list (looking only; removing is on the screen, asked).</summary>
public sealed class BackupDeletedListViewModel(IReadOnlyList<BackupDeletedRow> rows, PhotoBackupAmount amount)
{
    public string Title => Strings.BackupsScreen_DeletedTitle;

    public IReadOnlyList<BackupDeletedRow> Rows => rows;

    public string Summary => PearlText.Format(Strings.BackupsScreen_DeletedListSummary,
        PearlText.Plural(Strings.BackupsScreen_FilesCount, amount.Files), DesktopMetadataFormatter.FormatFileSize(amount.Bytes));
}

/// <summary>The backups screen's windows.</summary>
public interface IBackupsDialogService
{
    /// <summary>"Add a place…": the window stays until the place is added (copying started) or it is closed.</summary>
    void ShowAddPlace(AddBackupPlaceViewModel dialog);

    void ShowDeletedList(BackupDeletedListViewModel list);
}
