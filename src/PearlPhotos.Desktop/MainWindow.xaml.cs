using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Collections.Specialized;

namespace PearlPhotos.Desktop;

public partial class MainWindow : System.Windows.Window
{
    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private LibraryShellViewModel? attachedViewModel;
    private HwndSource? hwndSource;
    private readonly DispatcherTimer timelineNavigationTimer;
    private readonly DispatcherTimer thumbnailViewportTimer;
    private Point? marqueeStart;
    private bool marqueeAdditive;
    private bool yearTimelineRefreshPending;
    private double? pendingTimelineNavigationIndex;
    private double? latestTimelineTarget;
    private readonly DispatcherTimer photosDriveTimer;
    private bool pendingTimelineNavigationIsDrag;
    private bool timelineNavigationRunning;

    public MainWindow()
    {
        InitializeComponent();
        timelineNavigationTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        timelineNavigationTimer.Tick += TimelineNavigationTimer_Tick;
        thumbnailViewportTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ViewportReportPause };
        thumbnailViewportTimer.Tick += (_, _) =>
        {
            thumbnailViewportTimer.Stop();
            if (isScrubbing || IsTimelineNavigationPending)
            {
                // The year scrubber is still being dragged (it may be waiting for a page far away): only where it rests.
                thumbnailViewportTimer.Start();
                return;
            }

            ReportThumbnailViewport();
        };
        scrubRestTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ViewportReportPause };
        scrubRestTimer.Tick += (_, _) =>
        {
            scrubRestTimer.Stop();
            isScrubbing = false;
            if (PhotoRowsPanel is { } rows)
            {
                rows.KeepsScreensAround = true;
            }

            // Where it rests is asked for once the grid has settled there, not at the first event.
            viewportPendingSinceUtc = null;
            ScheduleThumbnailViewportReport();
        };
        DataContextChanged += MainWindow_DataContextChanged;
        SourceInitialized += MainWindow_SourceInitialized;
        // T174: the sidebar's free space on the photos' drive: again when the window comes back, and once a minute while
        // it is open (read off the UI thread; never per frame).
        Activated += (_, _) => (DataContext as LibraryShellViewModel)?.RequestPhotosDriveRefresh(soon: true);
        photosDriveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        photosDriveTimer.Tick += (_, _) => (DataContext as LibraryShellViewModel)?.RequestPhotosDriveRefresh();
        Loaded += (_, _) => photosDriveTimer.Start();
        Closed += (_, _) => photosDriveTimer.Stop();
        SizeChanged += (_, _) => UpdateReportProblemLabel();
        SizeChanged += (_, _) => FitSidebarToHeight();
        Loaded += (_, _) =>
        {
            StartPerformanceDiagnostics();
            // The viewer decodes photos at screen resolution for fit-to-window (full resolution on zoom).
            var dpi = VisualTreeHelper.GetDpi(this);
            var screenPixels = Math.Max(SystemParameters.PrimaryScreenWidth * dpi.DpiScaleX, SystemParameters.PrimaryScreenHeight * dpi.DpiScaleY);
            ViewerViewModel.DisplayPixelLimit = (int)Math.Clamp(Math.Ceiling(screenPixels), 1920, 7680);
        };
        LibraryAssetTileViewModel.ThumbnailNeeded += OnTileThumbnailNeeded;
        PearlPhotos.Core.Localization.PearlLanguage.Applied += OnLanguageApplied;
    }

    /// <summary>T150: counts and check names written again in a language applied while the window is open.</summary>
    private void OnLanguageApplied(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess())
        {
            (DataContext as LibraryShellViewModel)?.FollowLanguage();
        }
        else
        {
            Dispatcher.BeginInvoke(() => (DataContext as LibraryShellViewModel)?.FollowLanguage());
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        timelineNavigationTimer.Stop();
        thumbnailViewportTimer.Stop();
        LibraryAssetTileViewModel.ThumbnailNeeded -= OnTileThumbnailNeeded;
        PearlPhotos.Core.Localization.PearlLanguage.Applied -= OnLanguageApplied;
        if (attachedViewModel is not null)
        {
            attachedViewModel.TimelineGroups.CollectionChanged -= TimelineGroups_CollectionChanged;
        }

        if (hwndSource is not null)
        {
            hwndSource.RemoveHook(WindowProc);
            hwndSource = null;
        }

        base.OnClosed(e);
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        hwndSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        hwndSource?.AddHook(WindowProc);
    }

    private static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmGetMinMaxInfo)
        {
            return IntPtr.Zero;
        }

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo))
        {
            return IntPtr.Zero;
        }

        var placement = WindowWorkAreaCalculator.Calculate(
            new NativePixelRect(monitorInfo.Monitor.Left, monitorInfo.Monitor.Top, monitorInfo.Monitor.Right, monitorInfo.Monitor.Bottom),
            new NativePixelRect(monitorInfo.Work.Left, monitorInfo.Work.Top, monitorInfo.Work.Right, monitorInfo.Work.Bottom));
        var minMaxInfo = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        minMaxInfo.MaxPosition = new NativePoint(placement.X, placement.Y);
        minMaxInfo.MaxSize = new NativePoint(placement.Width, placement.Height);
        minMaxInfo.MaxTrackSize = new NativePoint(placement.Width, placement.Height);
        Marshal.StructureToPtr(minMaxInfo, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }

    private void MainWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (attachedViewModel is not null)
        {
            attachedViewModel.ScrollRequested -= ViewModel_ScrollRequested;
            attachedViewModel.UpdateSettingsFocusRequested -= ViewModel_UpdateSettingsFocusRequested;
            attachedViewModel.CatalogFiltered -= ViewModel_CatalogFiltered;
            attachedViewModel.GridFocusMoved -= ViewModel_GridFocusMoved;
            attachedViewModel.TimelineGroups.CollectionChanged -= TimelineGroups_CollectionChanged;
            attachedViewModel.GridRowsChanging -= ViewModel_GridRowsChanging;
            attachedViewModel.GridRowsChanged -= ViewModel_GridRowsChanged;
            attachedViewModel.GridAnchorCandidates = null;
        }

        attachedViewModel = e.NewValue as LibraryShellViewModel;
        if (attachedViewModel is not null)
        {
            attachedViewModel.ScrollRequested += ViewModel_ScrollRequested;
            attachedViewModel.UpdateSettingsFocusRequested += ViewModel_UpdateSettingsFocusRequested;
            attachedViewModel.CatalogFiltered += ViewModel_CatalogFiltered;
            attachedViewModel.GridFocusMoved += ViewModel_GridFocusMoved;
            attachedViewModel.TimelineGroups.CollectionChanged += TimelineGroups_CollectionChanged;
            attachedViewModel.GridRowsChanging += ViewModel_GridRowsChanging;
            attachedViewModel.GridRowsChanged += ViewModel_GridRowsChanged;
            var anchored = attachedViewModel;
            attachedViewModel.GridAnchorCandidates = () => GetTopRowsAssetIds(anchored);
            SchedulePhotoYearTimelineRefresh();
        }
    }

    private void TimelineGroups_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SchedulePhotoYearTimelineRefresh();
        ScheduleThumbnailViewportReport();
    }

    /// <summary>The grid rests this long before what is on screen is reported.</summary>
    internal static readonly TimeSpan ViewportReportPause = TimeSpan.FromMilliseconds(150);

    /// <summary>While the grid keeps moving, what comes on screen is reported at least this often (T95).</summary>
    internal static readonly TimeSpan ViewportReportWhileMoving = TimeSpan.FromMilliseconds(300);

    private DateTime? viewportPendingSinceUtc;

    /// <summary>
    /// The year scrubber moved the grid less than 150 ms of quiet ago. A timer (not the clock): it cannot run out while
    /// the window is busy laying out a page the drag loaded, so a drag never asks for the rows it flies past (T95).
    /// </summary>
    private bool isScrubbing;
    private readonly DispatcherTimer scrubRestTimer;
    private List<string> lastReportedVisible = [];
    private List<string> lastReportedNearby = [];

    /// <summary>
    /// What is on screen is reported once the grid rests (150 ms). While it keeps moving (a long wheel glide), the tiles
    /// coming on screen are asked for on the way, every 300 ms; not while the year scrubber is dragged: it flies past rows
    /// nobody looks at, so only where it stops is asked for (T95).
    /// </summary>
    private void ScheduleThumbnailViewportReport()
    {
        thumbnailViewportTimer.Stop();
        var now = DateTime.UtcNow;
        viewportPendingSinceUtc ??= now;
        if (!isScrubbing && !IsTimelineNavigationPending && now - viewportPendingSinceUtc >= ViewportReportWhileMoving)
        {
            ReportThumbnailViewport();
            return;
        }

        thumbnailViewportTimer.Start();
    }

    /// <summary>
    /// Tells the thumbnail service which tiles are on screen and which are one screen away, so previews are
    /// generated where the user is looking instead of in catalog order.
    /// </summary>
    private void ReportThumbnailViewport()
    {
        viewportPendingSinceUtc = null;
        if (DataContext is not LibraryShellViewModel viewModel || !LibraryScrollViewer.IsVisible || LibraryScrollViewer.ViewportHeight <= 0)
        {
            return;
        }

        var viewportHeight = LibraryScrollViewer.ViewportHeight;
        var visible = new List<string>();
        var nearby = new List<string>();
        if (TryCollectGridViewport(visible, nearby))
        {
            ReportViewportIfChanged(viewModel, visible, nearby);
            return;
        }

        // Home: the few recent photos are walked directly.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<DependencyObject>();
        pending.Push(LibraryScrollViewer);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is FrameworkElement { DataContext: LibraryAssetTileViewModel tile } element
                && !ReferenceEquals(element, LibraryScrollViewer))
            {
                if (element.IsVisible && seen.Add(tile.AssetId) && tile.NeedsThumbnail)
                {
                    Rect bounds;
                    try
                    {
                        bounds = element.TransformToAncestor(LibraryScrollViewer).TransformBounds(new Rect(element.RenderSize));
                    }
                    catch (InvalidOperationException)
                    {
                        continue;
                    }

                    if (bounds.Bottom >= 0 && bounds.Top <= viewportHeight)
                    {
                        visible.Add(tile.AssetId);
                    }
                    else if (bounds.Bottom >= -viewportHeight && bounds.Top <= viewportHeight * 2)
                    {
                        nearby.Add(tile.AssetId);
                    }
                }

                continue;
            }

            if (current is UIElement { IsVisible: false })
            {
                continue;
            }

            var count = VisualTreeHelper.GetChildrenCount(current);
            for (var index = 0; index < count; index++)
            {
                pending.Push(VisualTreeHelper.GetChild(current, index));
            }
        }

        ReportViewportIfChanged(viewModel, visible, nearby);
    }

    /// <summary>The same tiles as last time are not asked for again (several triggers may follow one landing).</summary>
    private void ReportViewportIfChanged(LibraryShellViewModel viewModel, List<string> visible, List<string> nearby)
    {
        if (visible.SequenceEqual(lastReportedVisible, StringComparer.Ordinal) && nearby.SequenceEqual(lastReportedNearby, StringComparer.Ordinal))
        {
            return;
        }

        lastReportedVisible = visible;
        lastReportedNearby = nearby;
        viewModel.ReportViewport(visible, nearby, isNearTop: LibraryScrollViewer.VerticalOffset < 80);
    }

    /// <summary>
    /// Home: the top of the page; All Photos: the start of the grid, under the stuck toolbar (T41). On the library page a
    /// glide (the catalog stays); from another page at once.
    /// </summary>
    private void ViewModel_ScrollRequested(object? sender, LibraryScrollRequest request)
    {
        Dispatcher.BeginInvoke(() =>
        {
            // The page may have just changed (the hero shown or not): its layout first, so the anchor is where it will be.
            LibraryScrollViewer.UpdateLayout();
            UpdateGalleryBottomFiller();
            LibraryScrollViewer.UpdateLayout();
            var target = request.Target == LibraryShellViewModel.AllPhotosNavigation ? GetGalleryAnchorOffset() ?? 0 : 0;
            if (request.Smoothly)
            {
                if (!LibraryScrollViewer.ScrollSmoothlyTo(target))
                {
                    FadeInGrid();
                }
            }
            else
            {
                LibraryScrollViewer.JumpTo(target);
            }

            // T181b: sent here (Home, All Photos), not scrolled: at the top the library's start comes in one load.
            LibraryScrollViewer.MovedByHand = false;

            SchedulePhotoYearTimelineRefresh();
        });
    }

    /// <summary>T153: Privacy's "Update settings" — General is shown; its Updates group is scrolled to the top.</summary>
    private void ViewModel_UpdateSettingsFocusRequested(object? sender, EventArgs e)
        => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, ScrollSettingsToUpdates);

    internal void ScrollSettingsToUpdates()
    {
        SettingsSectionScroller.UpdateLayout();
        if (!SettingsUpdatesTitle.IsVisible || SettingsSectionScroller.Content is not Visual content)
        {
            return;
        }

        var top = SettingsUpdatesTitle.TransformToAncestor(content).Transform(new Point(0, 0)).Y;
        SettingsSectionScroller.ScrollToVerticalOffset(Math.Max(0, top - 12));
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void MaximizeRestoreButton_Click(object sender, RoutedEventArgs e)
        => ToggleMaximizeRestore();

    private void CloseButton_Click(object sender, RoutedEventArgs e)
        => Close();

    private void SettingsLayoutGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var isCompact = e.NewSize.Width < 1_100;
        SettingsMainColumn.MinWidth = isCompact ? 0 : 500;
        SettingsMainColumn.Width = isCompact ? new GridLength(1, GridUnitType.Star) : new GridLength(3, GridUnitType.Star);
        SettingsSideColumn.Width = isCompact ? new GridLength(0) : new GridLength(300);
        SettingsSidebar.Visibility = isCompact ? Visibility.Collapsed : Visibility.Visible;
        SettingsMainPanel.Margin = isCompact ? new Thickness(0) : new Thickness(0, 0, 16, 0);
    }

    private void LibraryHeroContentGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not Grid heroGrid || heroGrid.ColumnDefinitions.Count < 2)
        {
            return;
        }

        var isCompact = e.NewSize.Width < 720;
        heroGrid.ColumnDefinitions[1].Width = isCompact ? new GridLength(0) : new GridLength(258);
        LibraryHeroActionsPanel.Visibility = isCompact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ImportFolderDropZone_DragEnter(object sender, DragEventArgs e)
        => UpdateImportFolderDropFeedback(sender, GetDroppedFolder(e) is not null);

    private void ImportFolderDropZone_DragOver(object sender, DragEventArgs e)
    {
        var isFolderDrop = GetDroppedFolder(e) is not null;
        e.Effects = isFolderDrop ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        UpdateImportFolderDropFeedback(sender, isFolderDrop);
    }

    private void ImportFolderDropZone_DragLeave(object sender, DragEventArgs e)
    {
        UpdateImportFolderDropFeedback(sender, isActive: false);
        e.Handled = true;
    }

    private async void ImportFolderDropZone_Drop(object sender, DragEventArgs e)
    {
        var droppedPaths = e.Data.GetData(DataFormats.FileDrop) as string[];
        UpdateImportFolderDropFeedback(sender, isActive: false);
        e.Handled = true;
        if (DataContext is LibraryShellViewModel viewModel)
        {
            await viewModel.ImportFolderFromDropAsync(droppedPaths);
        }
    }

    private string? GetDroppedFolder(DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } paths
            || !Directory.Exists(paths[0]))
        {
            return null;
        }

        return paths[0];
    }

    /// <summary>The Folder Import card lights up while a folder is dragged over the page (not while an import runs).</summary>
    private void UpdateImportFolderDropFeedback(object sender, bool isActive)
    {
        if (sender is ImportPageLayout page)
        {
            page.IsDropHighlighted = isActive
                && DataContext is LibraryShellViewModel { FolderImportState: not FolderImportState.Working };
        }
    }

    private void QuickFavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;

        // The button's command runs after Click: a photo that is not a favorite yet is about to become one.
        if (sender is Button { DataContext: LibraryAssetTileViewModel { IsFavorite: false } } heart
            && SystemParameters.ClientAreaAnimation)
        {
            PulseHeart(heart);
        }
    }

    /// <summary>A heart turned on grows to 120 % and back over 180 ms (this button only; no layout, a render transform).</summary>
    private static void PulseHeart(UIElement heart)
    {
        if (heart.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform();
            heart.RenderTransform = scale;
        }

        var pulse = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(180) };
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.2, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90))));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180))));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    /// <summary>The check circle on a tile adds the photo to the selection or takes it out, as Ctrl+click does.</summary>
    private void TileCheck_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: LibraryAssetTileViewModel asset }
            && DataContext is LibraryShellViewModel viewModel)
        {
            _ = viewModel.HandleAssetClickAsync(
                asset,
                controlPressed: true,
                shiftPressed: Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        }
    }

    private void DiagnosticsEventsGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not DataGrid grid || grid.Columns.Count < 5 || grid.ActualWidth <= 0)
        {
            return;
        }

        var fixedColumnWidth = grid.Columns.Take(4).Sum(column => column.Width.Value);
        var availableWidth = grid.ActualWidth - grid.BorderThickness.Left - grid.BorderThickness.Right - fixedColumnWidth;
        grid.Columns[4].Width = new DataGridLength(Math.Max(300, Math.Floor(availableWidth)));
    }

    private void AssetTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: LibraryAssetTileViewModel asset }
            || DataContext is not LibraryShellViewModel viewModel)
        {
            return;
        }

        var modifiers = Keyboard.Modifiers;
        _ = viewModel.HandleAssetClickAsync(
            asset,
            controlPressed: modifiers.HasFlag(ModifierKeys.Control),
            shiftPressed: modifiers.HasFlag(ModifierKeys.Shift));
    }

    private void AssetContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu contextMenu
            || contextMenu.PlacementTarget is not Button { DataContext: LibraryAssetTileViewModel asset }
            || DataContext is not LibraryShellViewModel viewModel)
        {
            return;
        }

        viewModel.PrepareContextAsset(asset);
        contextMenu.DataContext = viewModel;
    }

    /// <summary>
    /// The photo menu closed. Its click (if any) has run by now; what actions work on goes back to the selection after
    /// the input in hand (T104).
    /// </summary>
    private void AssetContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryShellViewModel viewModel)
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, viewModel.EndContextMenu);
        }
    }

    /// <summary>T175: "?" opens its menu under it (the user guide, "Support the author").</summary>
    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button)
        {
            return;
        }

        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.DataContext = DataContext;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>The "..." button on an album card or next to an open album's title opens the album actions menu.</summary>
    private void AlbumActionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: AlbumCardViewModel } button
            || button.TryFindResource("AlbumActionsContextMenu") is not ContextMenu menu)
        {
            return;
        }

        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>An import card of Import history shows: it asks for its pictures (once; only cards on screen are made).</summary>
    private void ImportHistoryCard_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ImportHistoryCardViewModel card } && DataContext is LibraryShellViewModel viewModel)
        {
            _ = viewModel.LoadImportPreviewsAsync(card);
        }
    }

    private void ImportHistoryActionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ImportHistoryCardViewModel } button
            || button.TryFindResource("ImportHistoryContextMenu") is not ContextMenu menu)
        {
            return;
        }

        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void ImportHistoryContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        // Shared by every card: the commands are the window's view model's, the card is the button's Tag.
        if (sender is ContextMenu contextMenu && DataContext is LibraryShellViewModel viewModel)
        {
            contextMenu.DataContext = viewModel;
        }
    }

    private void AlbumActionsContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        // The menu is shared by every card: its commands come from the window's view model, and the album from the
        // element it was opened on (its Tag).
        if (sender is ContextMenu contextMenu && DataContext is LibraryShellViewModel viewModel)
        {
            contextMenu.DataContext = viewModel;
        }
    }

    /// <summary>
    /// Ctrl+F focuses the search box (and selects its text) from anywhere in the main window, except while another text
    /// field has the keyboard: there Ctrl+F stays that field's own. Only Ctrl+F: other keys (Esc, Enter, arrows, other
    /// Ctrl shortcuts) are never taken. Dialogs and the viewer are separate windows and never see it.
    /// </summary>
    internal static bool ShouldFocusSearch(Key key, ModifierKeys modifiers, object? focusedElement, object searchBox)
        => key == Key.F
           && modifiers == ModifierKeys.Control
           && (ReferenceEquals(focusedElement, searchBox) || !IsTextInput(focusedElement));

    private static bool IsTextInput(object? element)
        => element is TextBoxBase or PasswordBox
           || (element is ComboBox { IsEditable: true });

    internal void FocusSearch()
    {
        SearchTextBox.Focus();
        Keyboard.Focus(SearchTextBox);
        SearchTextBox.SelectAll();
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ShouldFocusSearch(e.Key, Keyboard.Modifiers, Keyboard.FocusedElement, SearchTextBox))
        {
            FocusSearch();
            e.Handled = true;
            return;
        }

        if (TryHandleGridKey(e))
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && DataContext is LibraryShellViewModel viewModel)
        {
            if (viewModel.IsAlbumSurfaceActive)
            {
                viewModel.ClearAlbumSelection();
            }
            else
            {
                viewModel.ClearAssetSelection();
            }

            e.Handled = true;
        }
    }

    private void LibraryScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (DataContext is not LibraryShellViewModel viewModel)
        {
            return;
        }

        var profiled = FrameProfiler.Now;
        NoteScrollChange(e);
        // The gallery's toolbar first (T41): it sticks, and the grid's visible top is under it.
        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            UpdateGalleryBottomFiller();
        }

        UpdateGalleryToolbar(viewModel);
        if (KeepGalleryStart(e))
        {
            // Back at the start of All Photos after the page was laid out again: the next tick (at once) shows it.
            return;
        }

        // One position per tick for the year scrubber (fractional: the view stops anywhere in a row, T37) and the sticky
        // day header: binary searches, nothing redrawn unless the month, the year or the day changed. Scrolling wakes it.
        var gridTop = viewModel.IsCatalogViewVisible ? PhotoRowsPanel?.GridTopInScroller : null;
        if (KeepGridInPlace(gridTop, e))
        {
            // Scrolled by the height that changed above the grid: the next tick (at once) shows the grid where it was.
            return;
        }

        YearScrubber.ShowPosition(GetCurrentCatalogPosition(viewModel, gridTop), byUser: e.VerticalChange != 0);
        UpdateStickyDayHeader(viewModel, gridTop);
        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            SchedulePhotoYearTimelineRefresh();
        }

        if (e.VerticalChange != 0)
        {
            PearlPhotos.Core.InteractionGovernor.NotifyInteraction();
            scrollingDown = e.VerticalChange > 0;
        }

        if (e.VerticalChange != 0 || e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            ExtendCatalogWindowIfNeeded(viewModel);
        }

        ScheduleThumbnailViewportReport();
        if (profiled != 0)
        {
            FrameProfiler.AddScrollHandler(profiled);
        }
    }

    private void LibraryScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        SchedulePhotoYearTimelineRefresh();
        ScheduleThumbnailViewportReport();
    }

    /// <summary>
    /// A click on a year or the track, or a drag of the capsule: shows that catalog index the way the old timeline did
    /// (in the loaded window at once; otherwise the window is loaded after a 140 ms pause, so a drag loads only where it
    /// stops).
    /// </summary>
    private void YearScrubber_NavigationRequested(object? sender, YearScrubberNavigation navigation)
    {
        if (DataContext is LibraryShellViewModel viewModel)
        {
            RequestTimelineNavigation(viewModel, navigation.Position, navigation.IsDrag);
        }
    }

    /// <summary>
    /// Shows catalog position <paramref name="position"/> (fractional) at the top of the view. In the loaded window at once:
    /// a drag (<paramref name="continuous"/>) lands to the pixel, so the grid follows the capsule without steps or delay; a
    /// click eases there when it is near, or lands with a short fade when it is far. Outside the loaded window a click's
    /// window is loaded there after a 140 ms pause, then placed the same way.
    /// <para>T173: a drag does not wait for a pause. Before, it loaded only where it stopped: on a large library (the
    /// window is a few hundred photos) the grid stood still for seconds while the capsule moved, then "teleported" when
    /// the hand rested or let go. Now the window is loaded at the capsule's place at once, one load at a time, and the
    /// latest place wins: the grid keeps up with the capsule while it is dragged.</para>
    /// </summary>
    internal void RequestTimelineNavigation(LibraryShellViewModel viewModel, double position, bool continuous)
    {
        PearlPhotos.Core.InteractionGovernor.NotifyInteraction();
        latestTimelineTarget = position;
        // The grid moves for the scrubber now: what is on screen is asked for once it rests there (T95).
        isScrubbing = true;
        scrubRestTimer.Stop();
        scrubRestTimer.Start();
        if (continuous && PhotoRowsPanel is { } rows)
        {
            rows.KeepsScreensAround = false;
        }
        if (position >= viewModel.CatalogPageOffset
            && position < viewModel.CatalogPageOffset + viewModel.CatalogLoadedCount)
        {
            pendingTimelineNavigationIndex = null;
            timelineNavigationTimer.Stop();
            ShowCatalogPosition(viewModel, position, continuous);
            return;
        }

        pendingTimelineNavigationIndex = position;
        pendingTimelineNavigationIsDrag = continuous;
        timelineNavigationTimer.Stop();
        if (continuous)
        {
            // A load already running picks this place up when it lands (the latest place wins).
            if (!timelineNavigationRunning)
            {
                _ = RunTimelineNavigationAsync();
            }

            return;
        }

        timelineNavigationTimer.Start();
    }

    /// <summary>Puts a loaded catalog position at the top of the view (see <see cref="RequestTimelineNavigation"/>).</summary>
    /// <param name="landAtOnce">A new window was loaded: its rows have nothing to do with the old offset, so the view lands
    /// exactly (a glide from the old offset could even run against the drag).</param>
    private bool ShowCatalogPosition(LibraryShellViewModel viewModel, double position, bool continuous, bool landAtOnce = false)
    {
        viewModel.FlushPhotoGridRows();
        if (GetOffsetForCatalogPosition(position) is not { } offset)
        {
            return false;
        }

        // T181b: the scrubber (a click, a drag, its landing) is the person's hand.
        LibraryScrollViewer.MovedByHand = true;
        if (landAtOnce)
        {
            LibraryScrollViewer.JumpTo(offset);
            LibraryScrollViewer.MovedByHand = true;
        }
        else if (continuous)
        {
            // A drag of the scrubber: the grid glides to the pointer's place on the track (about 100 ms, no overshoot);
            // the capsule moves with the grid.
            LibraryScrollViewer.FollowTo(offset);
        }
        else if (!LibraryScrollViewer.ScrollSmoothlyTo(offset))
        {
            FadeInGrid();
        }

        return true;
    }

    /// <summary>The wheel over the scrubber scrolls the grid, as anywhere else over it (smoothly, T37).</summary>
    private void YearScrubber_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        LibraryScrollViewer.ScrollByWheel(e.Delta);
        e.Handled = true;
    }

    private void LibraryScrollViewer_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left
            || e.OriginalSource is not DependencyObject source
            || FindAncestor<ButtonBase>(source) is not null
            || FindAncestor<ScrollBar>(source) is not null)
        {
            return;
        }

        marqueeStart = e.GetPosition(LibraryScrollViewer);
        marqueeAdditive = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        ShowMarquee(new Rect(marqueeStart.Value, marqueeStart.Value));
        MarqueeSelectionBorder.Visibility = Visibility.Visible;
        LibraryScrollViewer.CaptureMouse();
        e.Handled = true;
    }

    private void LibraryScrollViewer_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (marqueeStart is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var current = e.GetPosition(LibraryScrollViewer);
        ShowMarquee(NormalizeRect(marqueeStart.Value, current));
        e.Handled = true;
    }

    /// <summary>
    /// Draws the marquee for a rectangle in the scroll viewer's coordinates. Its canvas does not start where the viewer
    /// does (the viewer reaches 8 px further left, the focus ring's gutter), so the rectangle is moved onto the canvas.
    /// </summary>
    private void ShowMarquee(Rect rect)
    {
        var origin = MarqueeSelectionBorder.Parent is UIElement canvas
            ? LibraryScrollViewer.TranslatePoint(rect.TopLeft, canvas)
            : rect.TopLeft;
        Canvas.SetLeft(MarqueeSelectionBorder, origin.X);
        Canvas.SetTop(MarqueeSelectionBorder, origin.Y);
        MarqueeSelectionBorder.Width = rect.Width;
        MarqueeSelectionBorder.Height = rect.Height;
    }

    private void LibraryScrollViewer_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (marqueeStart is null || DataContext is not LibraryShellViewModel viewModel)
        {
            return;
        }

        var rect = NormalizeRect(marqueeStart.Value, e.GetPosition(LibraryScrollViewer));
        var selected = new List<LibraryAssetTileViewModel>();
        if (rect.Width >= 4 && rect.Height >= 4)
        {
            foreach (var button in FindVisualChildren<Button>(LibraryScrollViewer)
                         .Where(button => Equals(button.Tag, "AssetTile")))
            {
                try
                {
                    var bounds = button.TransformToAncestor(LibraryScrollViewer)
                        .TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
                    if (rect.IntersectsWith(bounds) && button.DataContext is LibraryAssetTileViewModel asset)
                    {
                        selected.Add(asset);
                    }
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        viewModel.ApplyMarqueeSelection(selected, marqueeAdditive);
        marqueeStart = null;
        MarqueeSelectionBorder.Visibility = Visibility.Collapsed;
        LibraryScrollViewer.ReleaseMouseCapture();
        e.Handled = true;
    }

    /// <summary>How many times the year scrubber's refresh was scheduled (tests: none while nothing changes, T108).</summary>
    internal int YearTimelineRefreshes { get; private set; }

    private void SchedulePhotoYearTimelineRefresh()
    {
        if (yearTimelineRefreshPending)
        {
            return;
        }

        yearTimelineRefreshPending = true;
        YearTimelineRefreshes++;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            yearTimelineRefreshPending = false;
            if (DataContext is LibraryShellViewModel viewModel)
            {
                RefreshPhotoYearTimeline(viewModel);
            }
        }));
    }

    /// <summary>
    /// After the catalog, the grid's size or its extent changed: the scrubber's data (sorted once by the view model) and
    /// whether there is anything to scroll (everything on screen: the scrubber shows nothing).
    /// </summary>
    private void RefreshPhotoYearTimeline(LibraryShellViewModel viewModel)
    {
        if (!IsLoaded || YearScrubber is null)
        {
            return;
        }

        YearScrubber.Timeline = viewModel.PhotoYearTimeline;
        // Nothing to scroll through: every photo is loaded and the grid fits under the stuck toolbar (the room under a
        // short grid only lets the view reach All Photos; T51).
        var gridFits = viewModel.CatalogLoadedCount >= viewModel.PhotoTimelineTotalCount && GalleryBottomFiller.Height > 0.5;
        YearScrubber.IsScrollable = !gridFits && !EverythingFits(
            viewModel.CatalogLoadedCount,
            viewModel.PhotoTimelineTotalCount,
            LibraryScrollViewer.ScrollableHeight);
        var gridTop = viewModel.IsCatalogViewVisible ? PhotoRowsPanel?.GridTopInScroller : null;
        UpdateGalleryToolbar(viewModel);
        YearScrubber.ShowPosition(GetCurrentCatalogPosition(viewModel, gridTop), byUser: false);
        UpdateStickyDayHeader(viewModel, gridTop);
    }

    /// <summary>All of the catalog is loaded and the grid doesn't scroll: there is nothing for the scrubber to do.</summary>
    internal static bool EverythingFits(int loadedCount, long totalCount, double scrollableHeight)
        => loadedCount >= totalCount && scrollableHeight <= 0.5d;

    private void TimelineNavigationTimer_Tick(object? sender, EventArgs e)
    {
        timelineNavigationTimer.Stop();
        if (!timelineNavigationRunning)
        {
            _ = RunTimelineNavigationAsync();
        }
    }

    /// <summary>
    /// Loads the window at the pending place and lands there; while a drag goes on outside the loaded window, the next
    /// place is loaded as soon as this one landed (T173), so the grid keeps up with the capsule.
    /// </summary>
    private async Task RunTimelineNavigationAsync()
    {
        while (pendingTimelineNavigationIndex is double next && DataContext is LibraryShellViewModel current)
        {
            // A drag lands in a new window at most every 100 ms (T37's "about 100 ms"): each landing lays out a screen of
            // new rows, and back to back they left no frames for anything else. Between landings the grid glides in the
            // window it has; the latest place is taken after the pause.
            var since = Environment.TickCount64 - lastTimelineLanding;
            if (pendingTimelineNavigationIsDrag && since < DragLandingInterval)
            {
                timelineNavigationRunning = true;
                await Task.Delay((int)(DragLandingInterval - since)).ConfigureAwait(true);
                timelineNavigationRunning = false;
                continue;
            }

            lastTimelineLanding = Environment.TickCount64;
            await NavigateTimelineOnceAsync(current, next).ConfigureAwait(true);
        }
    }

    /// <summary>T173: the shortest time between two landings of a drag in new windows (ms).</summary>
    private const long DragLandingInterval = 100;

    private long lastTimelineLanding;

    private async Task NavigateTimelineOnceAsync(LibraryShellViewModel viewModel, double target)
    {
        var continuous = pendingTimelineNavigationIsDrag;
        pendingTimelineNavigationIndex = null;
        timelineNavigationRunning = true;
        try
        {
            // The place may be in the window by now (an earlier load landed around it): the grid glides there.
            if (continuous && target >= viewModel.CatalogPageOffset && target < viewModel.CatalogPageOffset + viewModel.CatalogLoadedCount)
            {
                ShowCatalogPosition(viewModel, target, continuous: true);
                return;
            }

            // Rows of the new window are in place when this returns: the view is placed in the same dispatcher step, so no
            // frame shows the new window at the old offset (T37).
            // A new window: its rows have nothing to do with the old offset, so it always lands exactly (a click fades in).
            await viewModel.NavigatePhotoTimelineAsync((long)Math.Floor(target)).ConfigureAwait(true);
            // T173: the capsule moved on while the window loaded. Its latest place in the new window: the grid lands there;
            // outside it: lands here and the next load goes there (unless a newer one is waiting already).
            if (continuous && latestTimelineTarget is double latest && latest != target)
            {
                if (latest >= viewModel.CatalogPageOffset && latest < viewModel.CatalogPageOffset + viewModel.CatalogLoadedCount)
                {
                    target = latest;
                }
                else if (pendingTimelineNavigationIndex is null)
                {
                    pendingTimelineNavigationIndex = latest;
                    pendingTimelineNavigationIsDrag = true;
                }
            }

            if (!ShowCatalogPosition(viewModel, target, continuous: true, landAtOnce: true))
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ShowCatalogPosition(viewModel, target, continuous: true, landAtOnce: true)));
            }

            if (!continuous)
            {
                FadeInGrid();
            }

            SchedulePhotoYearTimelineRefresh();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // A failed page load leaves the loaded window as it was; the next scroll or click tries again.
        }
        finally
        {
            timelineNavigationRunning = false;
            // Landed: what is on screen there is asked for once the rows there are laid out (the reports waited for this).
            viewportPendingSinceUtc = null;
            ScheduleThumbnailViewportReport();
        }
    }

    private long GetCurrentCatalogIndex(LibraryShellViewModel viewModel)
    {
        if (GetGridTopCatalogIndex(viewModel) is { } exact)
        {
            return exact;
        }

        var ratio = LibraryScrollViewer.ScrollableHeight <= 0d
            ? 0d
            : LibraryScrollViewer.VerticalOffset / LibraryScrollViewer.ScrollableHeight;
        return viewModel.GetCatalogIndexForPageScroll(ratio);
    }

    private static Rect NormalizeRect(Point first, Point second)
        => new(
            Math.Min(first.X, second.X),
            Math.Min(first.Y, second.Y),
            Math.Abs(first.X - second.X),
            Math.Abs(first.Y - second.Y));

    private static T? FindAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
            {
                return match;
            }

            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }

        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private void ToggleMaximizeRestore()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo monitorInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public NativePoint(int x, int y)
        {
            X = x;
            Y = y;
        }

        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }
}
