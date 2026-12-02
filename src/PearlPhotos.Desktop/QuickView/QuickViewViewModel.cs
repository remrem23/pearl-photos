using System.IO;
using PearlPhotos.Core.Localization;
using System.Windows.Input;
using System.Windows.Media;

namespace PearlPhotos.Desktop.QuickView;

/// <summary>
/// The quick viewer (D21): one file from Explorer, its folder's photos and videos with ← →, nothing written anywhere.
/// The first picture comes straight from the file; the folder is listed in the background meanwhile. Turning is on
/// screen only; there is no delete. "Open in Pearl" hands the file to the main window (<see cref="openInPearl"/>).
/// T57b adds the owner's window to it: the photo on its own with a panel, arrows and the folder's thumbnails that come
/// with the mouse and go 2 s after it rests (<c>.Chrome.cs</c>), zoom towards the pointer and drag (<c>.Zoom.cs</c>),
/// the neighbours decoded ahead (<c>.Pictures.cs</c>), the T54 video player and Live Photo motion (<c>.Video.cs</c>),
/// and the thumbnails (<c>.Strip.cs</c>).
/// </summary>
public sealed partial class QuickViewViewModel : ObservableObject
{
    private readonly Action<string> openInPearl;
    private readonly Func<string, CancellationToken, Task<LibraryFileMatch>>? findInLibrary;
    private readonly Func<string, CancellationToken, QuickViewFolderList> listFolder;
    private IReadOnlyList<QuickViewItem> items = [];
    private int index;
    private int version;
    private int lastStep = 1;
    private CancellationTokenSource? folderListing;
    private CancellationTokenSource? libraryCheck;
    private ImageSource? imageSource;
    private double imagePixelWidth;
    private double imagePixelHeight;
    private Uri? videoUri;
    private int videoRotationDegrees;
    private int rotationDegrees;
    private string errorTitle = "";
    private string errorMessage = "";
    private bool isLoading;
    private bool isFolderListed;
    private bool firstImageReported;
    private List<Action>? waitingForFirstPicture = [];
    private LibraryFileMatch libraryMatch = LibraryFileMatch.Unknown;

    /// <param name="openInPearl">Shows the file in the main window (a running Pearl, or a new one).</param>
    /// <param name="findInLibrary">Read-only "is it in the library?", or null when there is no library to ask.</param>
    /// <param name="listFolder">The folder listing (<see cref="QuickViewFolder.Build"/>); tests pass their own.</param>
    public QuickViewViewModel(
        Action<string> openInPearl,
        Func<string, CancellationToken, Task<LibraryFileMatch>>? findInLibrary = null,
        Func<string, CancellationToken, QuickViewFolderList>? listFolder = null)
    {
        this.openInPearl = openInPearl ?? throw new ArgumentNullException(nameof(openInPearl));
        this.findInLibrary = findInLibrary;
        this.listFolder = listFolder ?? QuickViewFolder.Build;
        PreviousCommand = new RelayCommand(() => Move(-1), () => index > 0);
        NextCommand = new RelayCommand(() => Move(1), () => index < items.Count - 1);
        RotateLeftCommand = new RelayCommand(() => Turn(270), () => IsPhoto);
        RotateRightCommand = new RelayCommand(() => Turn(90), () => IsPhoto);
        OpenInPearlCommand = new RelayCommand(() =>
        {
            if (Current is { } item)
            {
                this.openInPearl(item.Path);
            }
        }, () => Current is not null && !HasError);
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        ZoomInCommand = new RelayCommand(() => ZoomBy(QuickViewZoom.Step), () => IsPhoto && ImageSource is not null);
        ZoomOutCommand = new RelayCommand(() => ZoomBy(1 / QuickViewZoom.Step), () => IsPhoto && ImageSource is not null);
        ZoomFitCommand = new RelayCommand(ZoomToFit, () => IsPhoto && ImageSource is not null);
        ToggleInfoCommand = new RelayCommand(() => IsInfoOpen = !IsInfoOpen, () => Current is not null);
        ToggleFullScreenCommand = new RelayCommand(() => IsFullScreen = !IsFullScreen);
        TogglePlaybackCommand = new RelayCommand(TogglePlayback, () => IsVideo);
        ToggleMuteCommand = new RelayCommand(() => IsMuted = !IsMuted, () => IsVideo);
        ToggleMotionCommand = new RelayCommand(ToggleMotion, () => IsLivePhoto);
        GoToCommand = new RelayCommand(parameter =>
        {
            if (parameter is QuickViewStripItem item)
            {
                GoTo(item.Index);
            }
        });
    }

    public event EventHandler? CloseRequested;

    /// <summary>The first decoded picture of the session is on screen (startup timing, tests).</summary>
    public event EventHandler? FirstImageShown;

    public RelayCommand PreviousCommand { get; }

    public RelayCommand NextCommand { get; }

    public RelayCommand RotateLeftCommand { get; }

    public RelayCommand RotateRightCommand { get; }

    public RelayCommand OpenInPearlCommand { get; }

    public RelayCommand CloseCommand { get; }

    public RelayCommand ZoomInCommand { get; }

    public RelayCommand ZoomOutCommand { get; }

    public RelayCommand ZoomFitCommand { get; }

    public RelayCommand ToggleInfoCommand { get; }

    public RelayCommand ToggleFullScreenCommand { get; }

    public RelayCommand TogglePlaybackCommand { get; }

    public RelayCommand ToggleMuteCommand { get; }

    public RelayCommand ToggleMotionCommand { get; }

    public ICommand GoToCommand { get; }

    /// <summary>Longest side photos are decoded at (the screen size), as in the library viewer.</summary>
    public int DisplayPixelLimit { get; set; } = ViewerViewModel.DisplayPixelLimit;

    /// <summary>
    /// The first photo, already being decoded since the process started (<see cref="QuickViewHost.StartDecoding"/>):
    /// used instead of a new decode when the same file is shown first.
    /// </summary>
    public (string Path, Task<ViewerImage> Decode)? StartedDecode { get; set; }

    public IReadOnlyList<QuickViewItem> Items => items;

    public int CurrentIndex => index;

    public QuickViewItem? Current => index >= 0 && index < items.Count ? items[index] : null;

    public string Title => Current?.Name ?? "Pearl Photos";

    /// <summary>"3 of 120" once the folder is listed; empty before.</summary>
    public string PositionText => isFolderListed && items.Count > 1
        ? PearlText.Format(Strings.Viewer_Position, index + 1, items.Count)
        : "";

    public bool IsFolderListed
    {
        get => isFolderListed;
        private set
        {
            if (SetProperty(ref isFolderListed, value))
            {
                OnPropertyChanged(nameof(PositionText));
            }
        }
    }

    public bool IsPhoto => Current?.Kind == QuickViewKind.Photo && !HasError;

    public bool IsVideo => Current?.Kind == QuickViewKind.Video && !HasError;

    /// <summary>The Live Photo movie beside the still on screen, when there is one.</summary>
    public string? MotionPath => Current?.MotionPath;

    public ImageSource? ImageSource
    {
        get => imageSource;
        private set
        {
            if (SetProperty(ref imageSource, value))
            {
                ZoomInCommand.RaiseCanExecuteChanged();
                ZoomOutCommand.RaiseCanExecuteChanged();
                ZoomFitCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>The photo's own size in pixels (upright): 100 % shows one of them on one screen pixel.</summary>
    public double ImagePixelWidth
    {
        get => imagePixelWidth;
        private set => SetProperty(ref imagePixelWidth, value);
    }

    public double ImagePixelHeight
    {
        get => imagePixelHeight;
        private set => SetProperty(ref imagePixelHeight, value);
    }

    public Uri? VideoUri
    {
        get => videoUri;
        private set => SetProperty(ref videoUri, value);
    }

    /// <summary>The turn stored in the video's track header; the player does not apply it by itself.</summary>
    public int VideoRotationDegrees
    {
        get => videoRotationDegrees;
        private set => SetProperty(ref videoRotationDegrees, value);
    }

    /// <summary>The user's turn of the photo, on screen only (D21): never saved, gone on the next photo.</summary>
    public int RotationDegrees
    {
        get => rotationDegrees;
        private set => SetProperty(ref rotationDegrees, value);
    }

    public bool IsLoading
    {
        get => isLoading;
        private set => SetProperty(ref isLoading, value);
    }

    public string ErrorTitle
    {
        get => errorTitle;
        private set
        {
            if (SetProperty(ref errorTitle, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(IsPhoto));
                OnPropertyChanged(nameof(IsVideo));
                OnPropertyChanged(nameof(IsLivePhoto));
                OnPropertyChanged(nameof(HasLibraryText));
            }
        }
    }

    public string ErrorMessage
    {
        get => errorMessage;
        private set => SetProperty(ref errorMessage, value);
    }

    public bool HasError => ErrorTitle.Length > 0;

    public LibraryFileMatch LibraryMatch
    {
        get => libraryMatch;
        private set
        {
            if (SetProperty(ref libraryMatch, value))
            {
                OnPropertyChanged(nameof(LibraryText));
                OnPropertyChanged(nameof(HasLibraryText));
            }
        }
    }

    /// <summary>
    /// Beside "Open in Pearl" (D21): whether the photo is in the library, said shortly; nothing while that is not known.
    /// A photo in a folder of the library but not among its photos (new, or in Trash) is not in it either; Open in Pearl
    /// then says which.
    /// </summary>
    public string LibraryText => LibraryMatch.State switch
    {
        LibraryFileState.InLibrary => Strings.QuickView_InLibrary,
        LibraryFileState.FolderInLibrary or LibraryFileState.NotInLibrary => Strings.QuickView_NotInLibrary,
        _ => ""
    };

    /// <summary>Nothing is said about a file that cannot be shown.</summary>
    public bool HasLibraryText => !HasError && LibraryText.Length > 0;

    /// <summary>Shows <paramref name="path"/> (from the command line or a second double click) and lists its folder.</summary>
    public void Open(string path)
    {
        folderListing?.Cancel();
        var check = QuickViewPath.Check(path);
        items = [QuickViewFolder.ItemFor(path)];
        index = 0;
        IsFolderListed = false;
        BuildStrip();
        if (!check.IsReady)
        {
            ShowError(check.Title, check.Message);
            return;
        }

        _ = ShowCurrentAsync();
        var listing = folderListing = new CancellationTokenSource();
        _ = ListFolderAsync(path, listing.Token);
    }

    private async Task ListFolderAsync(string path, CancellationToken cancellationToken)
    {
        QuickViewFolderList list;
        try
        {
            list = await Task.Run(() => listFolder(path, cancellationToken), cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // The photo on screen stays; it only gains its neighbours (the user may have turned it meanwhile).
        var current = Current?.Path;
        var position = current is null ? list.Index : FindIndex(list.Items, current);
        items = list.Items;
        index = position < 0 ? list.Index : position;
        if (Current is { } shown && current is not null && string.Equals(shown.Path, current, StringComparison.OrdinalIgnoreCase))
        {
            OnPropertyChanged(nameof(MotionPath));
            OnPropertyChanged(nameof(IsLivePhoto));
            ReadMotionRotation(shown);
        }

        IsFolderListed = true;
        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(CurrentIndex));
        RaiseCommands();
        AfterFirstPicture(() =>
        {
            BuildStrip();
            if (ImageSource is not null || IsVideo)
            {
                PreloadNeighbours();
            }
        });
    }

    /// <summary>
    /// The thumbnails and the neighbours' decodes wait until the first photo is drawn: they would only slow it down
    /// (T57b). Anything else (a video, a message) does not wait.
    /// </summary>
    private void AfterFirstPicture(Action action)
    {
        if (waitingForFirstPicture is { } waiting && Current?.Kind == QuickViewKind.Photo && !HasError)
        {
            waiting.Add(action);
        }
        else
        {
            action();
        }
    }

    /// <summary>The first picture is on screen (or there is none to wait for): what waited runs once WPF has drawn it.</summary>
    private void FirstPictureShown()
    {
        if (waitingForFirstPicture is not { } waiting)
        {
            return;
        }

        waitingForFirstPicture = null;
        void RunAll()
        {
            foreach (var action in waiting)
            {
                action();
            }

            PreloadNeighbours();
        }

        if (System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread) is { } dispatcher)
        {
            dispatcher.BeginInvoke(RunAll, System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
        else
        {
            RunAll();
        }
    }

    private static int FindIndex(IReadOnlyList<QuickViewItem> list, string path)
    {
        for (var position = 0; position < list.Count; position++)
        {
            if (string.Equals(list[position].Path, path, StringComparison.OrdinalIgnoreCase))
            {
                return position;
            }
        }

        return -1;
    }

    private void Move(int step)
    {
        var target = index + step;
        if (target < 0 || target >= items.Count)
        {
            return;
        }

        lastStep = step;
        index = target;
        _ = ShowCurrentAsync();
    }

    /// <summary>A thumbnail of the strip: straight to that file.</summary>
    public void GoTo(int target)
    {
        if (target < 0 || target >= items.Count || target == index)
        {
            return;
        }

        lastStep = target > index ? 1 : -1;
        index = target;
        _ = ShowCurrentAsync();
    }

    public Task ShowCurrentAsync()
    {
        var shownVersion = ++version;
        // T103: the GIF that was playing stops at once.
        StopGif();
        RotationDegrees = 0;
        ErrorTitle = "";
        ErrorMessage = "";
        VideoUri = null;
        ResetVideoState();
        ResetMotion();
        IsInfoOpen = false;
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(MotionPath));
        OnPropertyChanged(nameof(CurrentIndex));
        MarkCurrentInStrip();
        RaiseCommands();
        if (Current is not { } item)
        {
            return Task.CompletedTask;
        }

        CheckLibrary(item.Path);
        ReadMotionRotation(item);
        return item.Kind == QuickViewKind.Video ? ShowVideoAsync(item, shownVersion) : ShowPhotoAsync(item, shownVersion);
    }

    private async Task ShowPhotoAsync(QuickViewItem item, int shownVersion)
    {
        var decode = Decode(item.Path);
        QuickViewPicture? picture = null;
        Exception? failure = null;
        if (decode.IsCompletedSuccessfully)
        {
            // Decoded ahead: shown at once, with no frame of "loading" in between.
            picture = decode.Result;
        }
        else
        {
            IsLoading = true;
            try
            {
                picture = await decode.ConfigureAwait(true);
            }
            catch (Exception ex) when (IsDecodeFailure(ex))
            {
                failure = ex;
            }
        }

        if (shownVersion != version)
        {
            return;
        }

        IsLoading = false;
        if (picture is null)
        {
            if (decode.IsFaulted)
            {
                failure ??= decode.Exception?.InnerException;
                Forget(item.Path);
            }

            ImageSource = null;
            ShowDecodeFailure(item, failure);
            return;
        }

        ShowPicture(picture);
        if (IsGif(item.Path))
        {
            // T103: its first frame is on screen; the animation takes its place when it is ready.
            _ = StartGifAsync(item.Path, shownVersion);
        }

        if (!firstImageReported)
        {
            firstImageReported = true;
            FirstImageShown?.Invoke(this, EventArgs.Empty);
            FirstPictureShown();
            return;
        }

        PreloadNeighbours();
    }

    private void ShowDecodeFailure(QuickViewItem item, Exception? failure)
    {
        var state = failure is FileNotFoundException or DirectoryNotFoundException ? QuickViewFileState.NotFound
            : failure is UnauthorizedAccessException || (failure is IOException && failure is not FileFormatException) ? QuickViewFileState.Unreadable
            : (QuickViewFileState?)null;
        if (state is { } known)
        {
            var check = new QuickViewFileCheck(item.Path, known);
            ShowError(check.Title, check.Message);
        }
        else
        {
            ShowError(Strings.QuickView_CannotShowPhoto, Strings.QuickView_CannotShowPhotoMessage);
        }
    }

    /// <summary>
    /// What one file's decoding can throw: shown as that file's failure. Out of memory too (T91): one huge picture is not
    /// the whole process running out, and the spinner used to stay on it for good.
    /// </summary>
    internal static bool IsDecodeFailure(Exception ex)
        => ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException
            or ArgumentException or InvalidOperationException or OverflowException or OutOfMemoryException
            or System.Runtime.InteropServices.COMException or ImageMagick.MagickException;

    private async Task ShowVideoAsync(QuickViewItem item, int shownVersion)
    {
        ImageSource = null;
        var rotation = await Task.Run(() => PearlPhotos.Media.QuickTimeVideoRotation.ReadRotationDegrees(item.Path)).ConfigureAwait(true);
        if (shownVersion != version)
        {
            return;
        }

        if (!File.Exists(item.Path))
        {
            var check = new QuickViewFileCheck(item.Path, QuickViewFileState.NotFound);
            ShowError(check.Title, check.Message);
            return;
        }

        VideoRotationDegrees = rotation;
        VideoUri = new Uri(item.Path);
        FirstPictureShown();
        PreloadNeighbours();
    }

    /// <summary>The player could not open the video (codec missing, damaged file): said in the middle, as in the viewer (T54).</summary>
    public void NotifyVideoFailed()
    {
        if (IsVideo)
        {
            VideoUri = null;
            ShowError(VideoFormats.FailureTitle(Current?.Path), VideoFormats.FailureMessage(Current?.Path));
        }
    }

    private void CheckLibrary(string path)
    {
        libraryCheck?.Cancel();
        LibraryMatch = LibraryFileMatch.Unknown;
        if (findInLibrary is null)
        {
            return;
        }

        var check = libraryCheck = new CancellationTokenSource();
        _ = CheckLibraryAsync(path, check.Token);
    }

    private async Task CheckLibraryAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            // After the picture: walking quickly through a folder asks the catalog only where the user stops.
            await Task.Delay(TimeSpan.FromMilliseconds(400), cancellationToken).ConfigureAwait(true);
            var match = await Task.Run(() => findInLibrary!(path, cancellationToken), cancellationToken).ConfigureAwait(true);
            if (!cancellationToken.IsCancellationRequested)
            {
                LibraryMatch = match;
            }
        }
        catch (OperationCanceledException)
        {
            // Another photo is on screen now.
        }
    }

    private void ShowError(string title, string message)
    {
        IsLoading = false;
        ImageSource = null;
        VideoUri = null;
        ResetMotion();
        ErrorMessage = message;
        ErrorTitle = title;
        FirstPictureShown();
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(Title));
        RaiseCommands();
        RaiseVideoState();
    }

    private void RaiseCommands()
    {
        PreviousCommand.RaiseCanExecuteChanged();
        NextCommand.RaiseCanExecuteChanged();
        RotateLeftCommand.RaiseCanExecuteChanged();
        RotateRightCommand.RaiseCanExecuteChanged();
        OpenInPearlCommand.RaiseCanExecuteChanged();
        ZoomInCommand.RaiseCanExecuteChanged();
        ZoomOutCommand.RaiseCanExecuteChanged();
        ZoomFitCommand.RaiseCanExecuteChanged();
        ToggleInfoCommand.RaiseCanExecuteChanged();
        TogglePlaybackCommand.RaiseCanExecuteChanged();
        ToggleMuteCommand.RaiseCanExecuteChanged();
        ToggleMotionCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(IsPhoto));
        OnPropertyChanged(nameof(IsVideo));
        OnPropertyChanged(nameof(IsLivePhoto));
        OnPropertyChanged(nameof(HasNeighbours));
    }

    /// <summary>
    /// The quick viewer's keys (D21): ← → walk the folder; + − 0 zoom and Fit; R and Shift+R turn (on screen only); F and
    /// F11 full screen; Esc leaves full screen, then closes; Space plays a video or a Live Photo's motion; on a video
    /// Shift+← → move 5 s and M is the sound. False for any other key.
    /// </summary>
    public bool HandleKey(Key key, ModifierKeys modifiers)
    {
        var plain = modifiers == ModifierKeys.None;
        switch (key)
        {
            case Key.Left when plain:
                Execute(PreviousCommand);
                return true;
            case Key.Right when plain:
                Execute(NextCommand);
                return true;
            case Key.Left when modifiers == ModifierKeys.Shift && IsVideo:
                SeekVideoBy(-VideoSeekStep);
                return true;
            case Key.Right when modifiers == ModifierKeys.Shift && IsVideo:
                SeekVideoBy(VideoSeekStep);
                return true;
            case Key.OemPlus or Key.Add when (modifiers & ModifierKeys.Control) == 0:
                Execute(ZoomInCommand);
                return true;
            case Key.OemMinus or Key.Subtract when (modifiers & ModifierKeys.Control) == 0:
                Execute(ZoomOutCommand);
                return true;
            case Key.D0 or Key.NumPad0 when plain:
                Execute(ZoomFitCommand);
                return true;
            case Key.R when plain:
                Execute(RotateRightCommand);
                return true;
            case Key.R when modifiers == ModifierKeys.Shift:
                Execute(RotateLeftCommand);
                return true;
            case Key.F or Key.F11 when plain:
                IsFullScreen = !IsFullScreen;
                return true;
            case Key.Escape:
                if (IsInfoOpen)
                {
                    IsInfoOpen = false;
                }
                else if (IsFullScreen)
                {
                    IsFullScreen = false;
                }
                else
                {
                    Execute(CloseCommand);
                }

                return true;
            case Key.Space when plain && IsVideo:
                Execute(TogglePlaybackCommand);
                return true;
            case Key.Space when plain && IsLivePhoto:
                Execute(ToggleMotionCommand);
                return true;
            case Key.Space when plain && gif is not null:
                Execute(ToggleGifCommand);
                return true;
            case Key.M when plain && IsVideo:
                IsMuted = !IsMuted;
                return true;
            default:
                return false;
        }
    }

    private static void Execute(ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }
}
