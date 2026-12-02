using System.ComponentModel;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T150: the Backups page's catalog copies, said once. One status line ("No catalog copies yet — …" or "Last: yesterday,
/// 22:10 · 3 in all"), the explanation and Make a copy now; the automatic copy's tick; the list with Restore… and the
/// folder's button only when there are copies. The block never says "Backups" (the page's own name): only catalog copies.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    /// <summary>"Копий каталога пока нет — первая появится при закрытии Pearl или по кнопке" / "Последняя: вчера, 22:10 · всего 3".</summary>
    public string CatalogCopiesStatusText
    {
        get
        {
            if (DatabaseBackups.Count == 0)
            {
                // With the automatic copy off, closing Pearl makes none: only the button.
                return SettingsAutomaticCatalogBackup ? Strings.BackupsScreen_CatalogNone : Strings.BackupsScreen_CatalogNoneManual;
            }

            var last = DatabaseBackups.Max(backup => backup.CreatedAtUtc);
            return PearlText.Format(Strings.BackupsScreen_CatalogLast,
                DesktopMetadataFormatter.FormatDateInSentence(last, DateTimeOffset.Now, separator: ", "),
                PearlNumber.Format(DatabaseBackups.Count));
        }
    }

    /// <summary>The newest copy is more than a week old (with none, the status line already says so).</summary>
    public bool IsCatalogCopyOld => HasDatabaseBackups && BackupRecommended;

    private void InitializeBackupsCatalog()
    {
        DatabaseBackups.CollectionChanged += (_, _) => RaiseCatalogCopies();
        PropertyChanged += OnCatalogCopiesInputChanged;
    }

    private void OnCatalogCopiesInputChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BackupRecommended))
        {
            OnPropertyChanged(nameof(IsCatalogCopyOld));
        }
        else if (e.PropertyName == nameof(SettingsAutomaticCatalogBackup))
        {
            OnPropertyChanged(nameof(CatalogCopiesStatusText));
        }
    }

    private void RaiseCatalogCopies()
    {
        OnPropertyChanged(nameof(CatalogCopiesStatusText));
        OnPropertyChanged(nameof(IsCatalogCopyOld));
    }
}
