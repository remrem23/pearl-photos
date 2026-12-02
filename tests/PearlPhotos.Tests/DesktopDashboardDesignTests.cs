namespace PearlPhotos.Tests;

public sealed class DesktopDashboardDesignTests
{
    [Fact]
    public void Dashboard_design_assets_are_committed_as_desktop_resources()
    {
        var root = FindRepositoryRoot();
        var desktopRoot = Path.Combine(root, "src", "PearlPhotos.Desktop");
        var project = SourceText.Read(Path.Combine(desktopRoot, "PearlPhotos.Desktop.csproj"));

        Assert.True(File.Exists(Path.Combine(desktopRoot, "Assets", "Brand", "logo.png")));
        Assert.True(File.Exists(Path.Combine(desktopRoot, "Assets", "Backgrounds", "background.png")));

        // Icons are PearlIcon geometries (T23); the import button's pearl is the one picture left in Assets/Icons.
        Assert.Equal(["importpearl.png"], Directory.GetFiles(Path.Combine(desktopRoot, "Assets", "Icons")).Select(Path.GetFileName));
        Assert.Contains(@"<Resource Include=""Assets\Icons\importpearl.png"" />", project);
        Assert.DoesNotContain(@"Assets\Icons\*.png", project);
        Assert.Contains(@"Assets\Backgrounds\*.png", project);
        Assert.Contains("<OutputType>WinExe</OutputType>", project);
    }

    [Fact]
    public void Main_window_uses_integrated_titlebar_and_icon_topbar()
    {
        var xaml = ReadMainWindowXaml();

        Assert.Contains("WindowStyle=\"None\"", xaml);
        Assert.Contains("WindowChrome.WindowChrome", xaml);
        Assert.Contains("UseLayoutRounding=\"True\"", xaml);
        Assert.Contains("SnapsToDevicePixels=\"True\"", xaml);
        // One text mode (T43, see CrispTextTests).
        Assert.Contains("TextOptions.TextFormattingMode=\"Ideal\"", xaml);
        Assert.Contains("TextOptions.TextRenderingMode=\"Auto\"", xaml);
        Assert.Contains("TextOptions.TextHintingMode=\"Auto\"", xaml);
        Assert.Contains("x:Name=\"TopCommandBar\"", xaml);
        Assert.Contains("Background=\"Transparent\"", xaml);
        Assert.Contains("CaptionHeight=\"80\"", xaml);
        Assert.DoesNotContain("MouseLeftButtonDown=\"TitleBar_MouseLeftButtonDown\"", xaml);
        Assert.Contains("shell:WindowChrome.IsHitTestVisibleInChrome=\"True\"", xaml);
        Assert.Contains("MinimizeButton_Click", xaml);
        Assert.Contains("MaximizeRestoreButton_Click", xaml);
        Assert.Contains("CloseButton_Click", xaml);
        Assert.Contains("Assets/Icons/importpearl.png", xaml);
        // Top bar and window buttons draw Pearl icons (T23); their grey comes from the button styles.
        Assert.Contains("<desktop:PearlIcon Kind=\"Settings\" />", xaml);
        Assert.Contains("<desktop:PearlIcon Kind=\"Help\" />", xaml);
        Assert.Contains("PearlTopbarIconButtonStyle", xaml);
        Assert.Contains("PearlCloseWindowButtonStyle", xaml);
        Assert.Contains("<desktop:PearlIcon Kind=\"CaretDown\" Size=\"16\"", xaml);
        Assert.Contains("<desktop:PearlIcon Kind=\"Minimize\" Size=\"16\" />", xaml);
        Assert.Contains("<desktop:PearlIcon Kind=\"Maximize\" Size=\"16\" />", xaml);
        Assert.Contains("<desktop:PearlIcon Kind=\"Close\" Size=\"16\" />", xaml);

        Assert.DoesNotContain("Text=\" v\"", xaml);
        Assert.DoesNotContain("Content=\"Apply\"", xaml);
        Assert.DoesNotContain("Content=\"Settings\"", xaml);
        Assert.DoesNotContain("Content=\"Help\"", xaml);
    }

    [Fact]
    public void Dashboard_uses_provided_assets_and_keeps_grid_thumbnail_only()
    {
        var xaml = ReadMainWindowXaml();

        Assert.Contains("Assets/Brand/logo.png", xaml);
        // The background picture is the theme's (T14a).
        Assert.Contains("{DynamicResource PearlBackgroundImage}", xaml);
        Assert.Contains("Text=\"memories,\"", xaml);
        Assert.Contains("beautifully safe.", xaml);
        // The hero's phone illustration keeps its own drawing (it is not an icon; the old icon dictionary is gone).
        Assert.Contains("<Path Data=\"M8,3 L16,3 A1.8,1.8 0 0 1 17.8,4.8 L17.8,19.2", xaml);
        Assert.Contains("Text=\"Import from folder\"", xaml);
        // Trash shows its thumbnails from memory: a file shown from its path stays open and could not be deleted (T52).
        Assert.Contains("Source=\"{Binding ThumbnailImage}\"", xaml);
        // The details preview from memory too (T62).
        Assert.Contains("Source=\"{Binding AssetDetails.PreviewImage}\"", xaml);
        Assert.Contains("x:Name=\"HeroClipRoot\"", xaml);
        Assert.Contains("PearlHeroActionButtonStyle", xaml);
        Assert.Contains("View import history", xaml);
        Assert.Contains("<desktop:PearlIcon Kind=\"ArrowRight\" Size=\"16\"", xaml);

        Assert.DoesNotContain("View import history ->", xaml);
        Assert.DoesNotContain("StringFormat=Assets: {0}", xaml);
        Assert.DoesNotContain("G:\\testAssets", xaml);
        Assert.DoesNotContain("relative_library_path", xaml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Effect=\"{DynamicResource PearlPanelShadow}\"", xaml);
        Assert.Contains("Effect=\"{DynamicResource PearlSoftShadow}\"", xaml);
        Assert.Contains("IsHitTestVisible=\"False\"", xaml);
    }

    [Fact]
    public void Pearl_component_styles_replace_default_focus_and_combo_visuals()
    {
        var root = FindRepositoryRoot();
        var components = SourceText.Read(Path.Combine(
            root,
            "src",
            "PearlPhotos.Desktop",
            "Themes",
            "PearlComponents.xaml"));

        Assert.Contains("PearlFocusVisualStyle", components);
        Assert.Contains("MoonlightBlueBrush", components);
        Assert.Contains("TargetType=\"{x:Type ComboBox}\"", components);
        Assert.Contains("PearlComboToggleButtonStyle", components);
        Assert.Contains("Kind=\"CaretDown\"", components);
        Assert.Contains("PearlScrollBarThumbStyle", components);
        Assert.Contains("PearlVerticalScrollBarTemplate", components);
        Assert.Contains("PearlHorizontalScrollBarTemplate", components);
        Assert.Contains("PearlTopbarIconButtonStyle", components);
        Assert.Contains("PearlWindowButtonStyle", components);
        Assert.Contains("PearlCloseWindowButtonStyle", components);
        Assert.Contains("PearlHeroActionButtonStyle", components);
        Assert.Contains("PearlLinkButtonStyle", components);
        Assert.Contains("PearlFilterTextBoxStyle", components);
        Assert.Contains("PearlFilterCheckBoxStyle", components);
        Assert.Contains("PearlToolbarButtonStyle", components);
        Assert.Contains("PearlToolbarToggleStyle", components);
        Assert.Contains("TargetType=\"{x:Type DataGrid}\"", components);
        Assert.Contains("<Setter Property=\"BorderThickness\" Value=\"0\" />", components);
        Assert.Contains("<Setter Property=\"Height\" Value=\"40\" />", components);
        Assert.DoesNotContain("<Setter Property=\"Effect\" Value=\"{DynamicResource PearlPanelShadow}\" />", components);
        Assert.DoesNotContain("Property=\"Opacity\" Value=\"0.58\"", components);
        Assert.DoesNotContain("Property=\"Opacity\" Value=\"0.62\"", components);
    }

    [Fact]
    public void Sidebar_and_recent_controls_use_scrollable_pearl_layout()
    {
        var xaml = ReadMainWindowXaml();

        Assert.Contains("VerticalScrollBarVisibility=\"Auto\"", xaml);
        Assert.Contains("HorizontalScrollBarVisibility=\"Disabled\"", xaml);
        Assert.Contains("Grid.Row=\"2\"", xaml);
        Assert.Contains("Text=\"Local library\"", xaml);
        Assert.Contains("TextTrimming=\"CharacterEllipsis\"", xaml);
        // Home and All Photos are one page (T41): no Recent Photos section with View All; the gallery's toolbar instead.
        Assert.DoesNotContain("Content=\"View All\"", xaml);
        // T186: no Refresh on Trash (it reads itself as it opens and after every move into or out of it).
        Assert.DoesNotContain("Command=\"{Binding RefreshTrashCommand}\"", xaml);
        Assert.Contains("x:Name=\"GalleryFiltersButton\"", xaml);
        Assert.Contains("LibraryDisplayModes.LargeGrid", xaml);
        Assert.Contains("LibraryDisplayModes.CompactGrid", xaml);
        Assert.Contains("LibraryDisplayModes.List", xaml);
        Assert.Contains("CommandParameter=\"{x:Static desktop:LibraryShellViewModel.AllPhotosNavigation}\"", xaml);
        Assert.Contains("CommandParameter=\"{x:Static desktop:LibraryShellViewModel.RecentlyAddedNavigation}\"", xaml);
        Assert.Contains("ConverterParameter=RecentlyAdded", xaml);
        Assert.DoesNotContain("DashboardRecentPhotos", xaml);
        // Folder Import (T32a): Choose Folder in its empty hero, "Type a path" instead of an expander, drops anywhere.
        Assert.Contains("x:Name=\"FolderImportChooseButton\"", xaml);
        Assert.Contains("<TextBlock Text=\"Choose folder\"", xaml);
        Assert.Contains("ChooseImportFolderCommand", xaml);
        Assert.Contains("Command=\"{Binding ToggleTypeImportPathCommand}\"", xaml);
        Assert.Contains("ScanImportFolderPreviewCommand", xaml);
        Assert.Contains("Choose a folder on this PC, or drop it here.", xaml);
        Assert.Contains("ItemsSource=\"{Binding DateFilters}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding ImportSessionFilters}\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding SortFilters}\"", xaml);
        Assert.Contains("IsChecked=\"{Binding FavoriteOnly}\"", xaml);
        Assert.Contains("IsChecked=\"{Binding HasGpsOnly}\"", xaml);
        // The grid's empty state (empty library, no favorites, no search results) is one EmptyState fed by the view model.
        Assert.Contains("Title=\"{Binding CatalogEmptyTitle}\"", xaml);
        Assert.DoesNotContain("Background=\"#B8FFFFFF\"\r\n                                        BorderBrush=\"{DynamicResource GlassBorderBrush}\"\r\n                                        BorderThickness=\"1\"\r\n                                        CornerRadius=\"19\"", xaml);

        Assert.DoesNotContain("DockPanel.Dock=\"Bottom\"", xaml);
        Assert.DoesNotContain("Run Thumbnail Jobs", xaml);
    }

    [Fact]
    public void Folder_import_dropzone_and_summary_are_wired_to_the_real_preview_and_destination()
    {
        var xaml = ReadMainWindowXaml();
        var codeBehind = SourceText.Read(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml.cs"));

        Assert.Contains("AllowDrop=\"True\"", xaml);
        Assert.Contains("DragOver=\"ImportFolderDropZone_DragOver\"", xaml);
        Assert.Contains("Drop=\"ImportFolderDropZone_Drop\"", xaml);
        Assert.Contains("ImportFolderFromDropAsync(droppedPaths)", codeBehind);
        // T32a: the counts are one line, the history is the header link, the formats are behind "Which files?".
        Assert.Contains("Text=\"{Binding FolderImportCountsText}\"", xaml);
        Assert.Contains("HistoryCommandParameter=\"{x:Static desktop:LibraryShellViewModel.RecentImportsPage}\"", xaml);
        Assert.Contains("JPG, PNG, HEIC, HEIF, TIF, WebP, AVIF, DNG", xaml);
        Assert.Contains("MOV, MP4, M4V", xaml);
    }

    [Fact]
    public void Sidebar_navigation_uses_distinct_active_anchors()
    {
        var xaml = ReadMainWindowXaml();

        Assert.Contains("CommandParameter=\"{x:Static desktop:LibraryShellViewModel.HomeNavigation}\"", xaml);
        Assert.Contains("ConverterParameter=Home", xaml);
        Assert.Contains("CommandParameter=\"{x:Static desktop:LibraryShellViewModel.AllPhotosNavigation}\"", xaml);
        Assert.Contains("ConverterParameter=AllPhotos", xaml);
        Assert.Contains("CommandParameter=\"{x:Static desktop:LibraryShellViewModel.FavoritesNavigation}\"", xaml);
        Assert.Contains("ConverterParameter=Favorites", xaml);
        Assert.Contains("CommandParameter=\"{x:Static desktop:LibraryShellViewModel.ImportIPhonePage}\"", xaml);
        Assert.Contains("ConverterParameter=ImportIPhone", xaml);
        Assert.Contains("CommandParameter=\"{x:Static desktop:LibraryShellViewModel.ImportFolderPage}\"", xaml);
        Assert.Contains("ConverterParameter=ImportFolder", xaml);
        Assert.Contains("Visibility=\"{Binding IsImportIPhonePage", xaml);
        Assert.Contains("Visibility=\"{Binding IsImportFolderPage", xaml);
        Assert.Contains("CommandParameter=\"{x:Static desktop:LibraryShellViewModel.SettingsPage}\"", xaml);
        Assert.Contains("ConverterParameter=Settings", xaml);
        Assert.DoesNotContain("SettingsPrivacyNavigation", xaml);
        Assert.Contains("Visibility=\"{Binding IsLibraryHeroVisible", xaml);
        Assert.DoesNotContain("Text=\"Soon\"", xaml);
    }

    [Fact]
    public void Dashboard_tiles_wire_basic_viewer_open_actions()
    {
        var xaml = ReadMainWindowXaml();
        var viewerWindow = SourceText.Read(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "PearlPhotos.Desktop",
            "ViewerWindow.xaml"));

        Assert.Contains("OpenSelectedViewerCommand", xaml);
        Assert.Contains("OpenViewerCommand", xaml);
        Assert.Contains("ToggleAssetFavoriteCommand", xaml);
        Assert.Contains("MouseAction=\"LeftDoubleClick\"", xaml);
        Assert.Contains("ViewerWindow_KeyDown", viewerWindow);
        Assert.Contains("ImageScrollViewer_PreviewMouseWheel", viewerWindow);
        Assert.Contains("RotateTransform", viewerWindow);
        Assert.Contains("RotateLeftCommand", viewerWindow);
        Assert.Contains("RotateRightCommand", viewerWindow);
        Assert.Contains("MediaElement", viewerWindow);
        // A video: the big Play in the middle and the controls over it (T54).
        Assert.Contains("x:Name=\"VideoBigPlayButton\"", viewerWindow);
        Assert.Contains("x:Name=\"VideoPlayPauseButton\"", viewerWindow);
        // A Live Photo plays from the LIVE badge on the photo (T44), not from a card.
        Assert.Contains("x:Name=\"LiveBadge\"", viewerWindow);
        Assert.Contains("PlayPauseButton_Click", viewerWindow);
        Assert.Contains("<desktop:RotatedFitSizeConverter />", viewerWindow);
        Assert.Contains("<Binding ElementName=\"ImageViewportContent\" Path=\"ActualWidth\" />", viewerWindow);
        Assert.Contains("No files were modified.", viewerWindow);
    }

    [Fact]
    public void Photo_viewer_uses_Pearl_layout_with_truthful_details_and_navigation_filmstrip()
    {
        var desktopRoot = Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop");
        var viewerWindow = SourceText.Read(Path.Combine(desktopRoot, "ViewerWindow.xaml"));
        var viewerCode = SourceText.Read(Path.Combine(desktopRoot, "ViewerWindow.xaml.cs"));

        Assert.Contains("WindowStyle=\"None\"", viewerWindow);
        Assert.Contains("AuroraBackgroundBrush", viewerWindow);
        Assert.Contains("PearlToolbarBrush", viewerWindow);
        Assert.Contains("FilmstripItems", viewerWindow);
        Assert.Contains("Media details", viewerWindow);
        Assert.Contains("SelectInfoTabCommand", viewerWindow);
        Assert.Contains("SelectDetailsTabCommand", viewerWindow);
        Assert.Contains("ActualSizeCommand", viewerWindow);
        Assert.Contains("SetImageNaturalSize", viewerCode);
        Assert.Contains("WindowWorkAreaCalculator.Calculate", viewerCode);
    }

    [Fact]
    public void Dashboard_photo_tiles_are_visual_first_without_caption_footer()
    {
        var xaml = ReadMainWindowXaml();

        // File name and date live in the tile tooltip (one string binding set by the tile style).
        Assert.Contains("<Setter Property=\"ToolTip\" Value=\"{Binding ToolTipText}\" />", xaml);
        Assert.Contains("desktop:PhotoRowsPanel", xaml);
        Assert.Contains("RoundedClipBorder", xaml);
        Assert.Contains("Text=\"{Binding ThumbnailStatusText}\"", xaml);
        Assert.Contains("ShowMediaBadge", xaml);
        Assert.Contains("Content=\"Skip exact duplicates\"", xaml);
        // Settings (T26): saved the moment they change.
        Assert.Contains("AutomationProperties.Name=\"Skip exact duplicates by default\"", xaml);
        Assert.Contains("SetTileCornersCommand", xaml);
        Assert.Contains("PhotoTileWidthConverter", SourceText.Read(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "PearlPhotos.Desktop",
            "App.xaml")));
        Assert.DoesNotContain("Converter={StaticResource PhotoTileWidthConverter}", xaml);

        Assert.DoesNotContain("<RowDefinition Height=\"124\" />", xaml);
        Assert.DoesNotContain("Grid.Row=\"1\" Margin=\"10,7\"", xaml);
        var previewIndex = xaml.IndexOf("Text=\"{Binding ThumbnailStatusText}\"", StringComparison.Ordinal);
        Assert.True(previewIndex >= 0);
        var tileTemplateStart = xaml.LastIndexOf("<DataTemplate", previewIndex, StringComparison.Ordinal);
        var tileTemplateEnd = xaml.IndexOf("</DataTemplate>", previewIndex, StringComparison.Ordinal);
        Assert.True(tileTemplateStart >= 0 && tileTemplateEnd > tileTemplateStart);
        Assert.DoesNotContain("TextWrapping=\"NoWrap\"", xaml[tileTemplateStart..tileTemplateEnd]);
    }

    [Fact]
    public void Info_panel_keeps_human_metadata_first_and_technical_details_collapsed()
    {
        var xaml = ReadMainWindowXaml();

        Assert.Contains("Text=\"Metadata\"", xaml);
        Assert.Contains("Text=\"Choose a memory\"", xaml);
        Assert.Contains("Text=\"Your photo details\"", xaml);
        Assert.Contains("Header=\"Technical details\"", xaml);
        Assert.Contains("ItemsSource=\"{Binding AssetDetails.PrimaryMetadataRows}\"", xaml);
        Assert.Contains("OpenSelectedInExplorerCommand", xaml);
        Assert.Contains("ExportSelectedAssetCommand", xaml);
        Assert.Contains("AddSelectedToAlbumCommand", xaml);
        Assert.Contains("Library path:", xaml);
        Assert.True(xaml.IndexOf("Text=\"METADATA\"", StringComparison.Ordinal) <
                    xaml.IndexOf("Header=\"Technical details\"", StringComparison.Ordinal));
        Assert.DoesNotContain("StringFormat=Path: {0}", xaml);
    }

    private static string ReadMainWindowXaml()
    {
        var root = FindRepositoryRoot();
        return SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
    }

    private static string FindRepositoryRoot()
    {
        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "PearlPhotos.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException("Could not locate PearlPhotos.sln from the test working directory.");
    }
}
