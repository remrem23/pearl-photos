using System.Diagnostics;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Desktop;

/// <summary>
/// T171 (the owner: the installer came at ~100 KB/s and there was no way to stop it): while the new installer downloads,
/// the strip says how far, how fast and how long is left, and has Cancel (the tray's menu too). Cancel stops it at once
/// and keeps what came: the next Install goes on from there (the same file on the server only; its SHA-256 is still
/// checked over the whole file). Longer than ~3 minutes left: a hint and "Download in browser" (the release page; a
/// browser is often faster). Pearl closing during a download stops it the same way, without a question.
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private CancellationTokenSource? updateDownloadStop;
    private bool isUpdateDownloading;
    private bool isUpdateDownloadSlow;
    private int updateDownloadPercent;
    private ICommand? cancelUpdateDownloadCommand;

    /// <summary>The installer is downloading (Cancel shows).</summary>
    public bool IsUpdateDownloading
    {
        get => isUpdateDownloading;
        private set
        {
            if (SetProperty(ref isUpdateDownloading, value))
            {
                OnPropertyChanged(nameof(UpdateTrayDownloadText));
                OnPropertyChanged(nameof(AreUpdateOfferActionsVisible));
                (cancelUpdateDownloadCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Skip, What's new, Install: while not downloading (Cancel takes their place then).</summary>
    public bool AreUpdateOfferActionsVisible => !IsUpdateDownloading;

    /// <summary>More than ~3 minutes left: the hint and "Download in browser" show.</summary>
    public bool IsUpdateDownloadSlow
    {
        get => isUpdateDownloadSlow;
        private set => SetProperty(ref isUpdateDownloadSlow, value);
    }

    /// <summary>The tray's line while downloading: "Downloading Pearl Photos 0.9.0 Beta 9… 34%" (empty otherwise).</summary>
    public string UpdateTrayDownloadText => IsUpdateDownloading && ShownOffer is { } offer
        ? PearlText.Format(Strings.Update_TrayDownloading, PearlRelease.Display(offer.Version), updateDownloadPercent)
        : "";

    public ICommand CancelUpdateDownloadCommand
        => cancelUpdateDownloadCommand ??= new RelayCommand(CancelUpdateDownload, () => IsUpdateDownloading);

    /// <summary>Stops the download now; what came stays for the next Install.</summary>
    public void CancelUpdateDownload()
    {
        if (updateDownloadStop is { IsCancellationRequested: false } stop)
        {
            PearlLog.Info("update", "The download of the new version was stopped.");
            stop.Cancel();
        }
    }

    /// <summary>Test seam: the clock the speed is measured with.</summary>
    internal Func<TimeSpan> UpdateDownloadClock { get; set; } = () => Stopwatch.GetElapsedTime(ProcessStart);

    private static readonly long ProcessStart = Stopwatch.GetTimestamp();

    /// <summary>The progress the strip shows: how far, how fast, how long is left; slow beyond ~3 minutes.</summary>
    private IProgress<(long Received, long Total)> StartUpdateDownloadProgress()
    {
        var speed = new UpdateDownloadSpeed();
        IsUpdateDownloadSlow = false;
        updateDownloadPercent = 0;
        UpdateDownloadText = PearlText.Format(Strings.Update_DownloadingUnknown, DesktopMetadataFormatter.FormatFileSize(0));
        return new Progress<(long Received, long Total)>(value =>
        {
            speed.Add(UpdateDownloadClock(), value.Received);
            ShowUpdateDownload(value.Received, value.Total, speed);
        });
    }

    internal void ShowUpdateDownload(long received, long total, UpdateDownloadSpeed speed)
    {
        var size = DesktopMetadataFormatter.FormatFileSize(received);
        if (total <= 0)
        {
            UpdateDownloadText = PearlText.Format(Strings.Update_DownloadingUnknown, size);
            return;
        }

        updateDownloadPercent = (int)Math.Clamp(received * 100 / total, 0, 100);
        OnPropertyChanged(nameof(UpdateTrayDownloadText));
        var of = DesktopMetadataFormatter.FormatFileSize(total);
        UpdateDownloadText = speed.BytesPerSecond is { } perSecond && speed.Remaining(total) is { } left
            ? PearlText.Format(Strings.Update_DownloadingDetails, size, of, DesktopMetadataFormatter.FormatFileSize((long)perSecond), ImportRemaining.DescribeTime(left))
            : PearlText.Format(Strings.Update_Downloading, size, of);
        IsUpdateDownloadSlow = speed.IsSlow(total);
    }

    /// <summary>Design capture only: the strip as during a download (nothing is downloaded).</summary>
    internal void ShowDownloadForCapture(long received, long total, UpdateDownloadSpeed speed)
    {
        IsUpdateDownloading = true;
        ShowUpdateDownload(received, total, speed);
    }

    /// <summary>Design capture only: the strip back as it was.</summary>
    internal void EndDownloadForCapture()
    {
        IsUpdateDownloading = false;
        IsUpdateDownloadSlow = false;
        UpdateDownloadText = "";
    }
}
