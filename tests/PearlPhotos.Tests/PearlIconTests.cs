using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>
/// The icon set (D15): Phosphor Icons converted to pixel-snapped geometries, drawn by one control, PearlIcon, in its
/// parent's Foreground, at 16/20/24 px (32/40 for empty states), without run-time scaling.
/// </summary>
public sealed class PearlIconTests
{
    [Fact]
    public void Every_icon_exists_at_every_interface_size_with_its_declared_variants()
    {
        var manifest = System.Text.Json.JsonDocument.Parse(SourceText.Read(Path.Combine(FindRepositoryRoot(), "tools", "icons", "icons.json")));
        var icons = manifest.RootElement.GetProperty("icons").EnumerateArray().ToList();
        Assert.Equal(Enum.GetNames<PearlIconKind>(), icons.Select(icon => icon.GetProperty("kind").GetString()));

        foreach (var icon in icons)
        {
            var kind = Enum.Parse<PearlIconKind>(icon.GetProperty("kind").GetString()!);
            var variants = icon.TryGetProperty("variants", out var declared)
                ? declared.EnumerateArray().Select(value => Enum.Parse<PearlIconVariant>(value.GetString()!)).ToList()
                : [];
            foreach (var size in new[] { 16, 20, 24 })
            {
                Assert.True(PearlIconGeometries.Has(kind, PearlIconVariant.Regular, size), $"{kind} Regular {size}");
                foreach (var variant in variants)
                {
                    Assert.True(PearlIconGeometries.Has(kind, variant, size), $"{kind} {variant} {size}");
                }
            }
        }

        var parts = PearlIconGeometries.Get(PearlIconKind.Heart, PearlIconVariant.Regular, 20)!;
        Assert.NotNull(parts.Stroke);
        Assert.True(parts.Stroke!.IsFrozen);
        Assert.Equal(1.5, parts.StrokeThickness);
        Assert.Null(PearlIconGeometries.Get(PearlIconKind.Heart, PearlIconVariant.Fill, 20)!.Stroke);
        Assert.NotNull(PearlIconGeometries.Get(PearlIconKind.Trash, PearlIconVariant.Duotone, 40)!.Tint);
        // A variant an icon does not have falls back to Regular.
        Assert.Same(
            PearlIconGeometries.Get(PearlIconKind.Search, PearlIconVariant.Regular, 20),
            PearlIconGeometries.Get(PearlIconKind.Search, PearlIconVariant.Fill, 20));
    }

    [Fact]
    public void Geometries_are_already_in_target_pixels_and_inside_the_icon_box()
    {
        foreach (var (kind, variant, size) in PearlIconGeometries.All)
        {
            var parts = PearlIconGeometries.Get(kind, variant, size)!;
            foreach (var geometry in new[] { parts.Stroke, parts.Fill, parts.Tint }.OfType<Geometry>())
            {
                // No transform at run time: the converter scaled the 256 grid to the size.
                Assert.True(geometry.Transform is null || geometry.Transform.Value.IsIdentity, $"{kind}.{variant}.{size}");
                var bounds = geometry.Bounds;
                Assert.True(bounds.Left >= -0.01 && bounds.Top >= -0.01 && bounds.Right <= size + 0.01 && bounds.Bottom <= size + 0.01,
                    $"{kind}.{variant}.{size}: {bounds}");
            }
        }
    }

    [Fact]
    public void The_icon_is_exactly_its_size_rounds_its_layout_and_inherits_the_parent_foreground()
    {
        RunOnSta(() =>
        {
            var icon = new PearlIcon { Kind = PearlIconKind.Trash, Size = 24 };
            var parent = new Border { Width = 40, Height = 40, Child = icon };
            var brush = new SolidColorBrush(Colors.Crimson);
            parent.SetValue(TextElement.ForegroundProperty, brush);
            parent.Measure(new Size(40, 40));
            parent.Arrange(new Rect(0, 0, 40, 40));

            Assert.Equal(new Size(24, 24), icon.DesiredSize);
            Assert.Equal(new Size(24, 24), icon.RenderSize);
            Assert.True(icon.UseLayoutRounding);
            Assert.Same(brush, icon.Foreground);
            Assert.True(icon.LayoutTransform.Value.IsIdentity);
            Assert.Equal(new Point(8, 8), icon.TranslatePoint(new Point(), parent));
        });
    }

    [Fact]
    public void Sizes_outside_the_scale_are_rejected()
    {
        RunOnSta(() =>
        {
            var icon = new PearlIcon();
            foreach (var size in new[] { 16d, 20d, 24d, 32d, 40d })
            {
                icon.Size = size;
            }

            Assert.Throws<ArgumentException>(() => icon.Size = 18);
            Assert.Throws<ArgumentException>(() => icon.Size = 20.5);
        });
    }

    [Fact]
    public void A_horizontal_line_lands_on_one_solid_pixel_row_at_100_percent()
    {
        RunOnSta(() =>
        {
            var icon = new PearlIcon { Kind = PearlIconKind.Minimize, Size = 20, Foreground = Brushes.Black };
            icon.Measure(new Size(20, 20));
            icon.Arrange(new Rect(0, 0, 20, 20));
            var bitmap = new RenderTargetBitmap(20, 20, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(icon);
            var pixels = new byte[20 * 20 * 4];
            bitmap.CopyPixels(pixels, 20 * 4, 0);

            // Coverage of the middle column (alpha) for every row.
            var alpha = Enumerable.Range(0, 20).Select(row => (int)pixels[((row * 20) + 10) * 4 + 3]).ToArray();
            var line = Array.IndexOf(alpha, alpha.Max());
            Assert.True(alpha[line] >= 245, string.Join(",", alpha));
            // The 1.5 px pen centred on the pixel row: a quarter pixel of soft edge on either side, nothing more.
            Assert.InRange(alpha[line - 1], 20, 100);
            Assert.InRange(alpha[line + 1], 20, 100);
            Assert.Equal(17, alpha.Count(value => value == 0));
        });
    }

    [Fact]
    public void Tiles_put_the_Live_or_video_icon_in_their_badge_and_have_no_heart_text()
    {
        var paths = PearlPhotos.Core.LibraryPaths.FromRoot(Path.Combine(Path.GetTempPath(), "pearl-icon-tests"));
        var date = new DateTimeOffset(2024, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var photo = new PearlPhotos.Core.LibraryAssetView(
            "p", PearlPhotos.Core.MediaType.Photo, "p.jpg", "p.jpg", "Originals/p.jpg", null, 1024, date, date, 100, 100, null,
            null, null, null, null, null, null, null, null, null, false, false, false, null,
            PearlPhotos.Core.ThumbnailStatus.Pending, null, PearlPhotos.Core.ThumbnailStatus.Pending, null, date);

        Assert.False(new LibraryAssetTileViewModel(photo, paths).HasMediaBadgeIcon);
        var video = new LibraryAssetTileViewModel(photo with { MediaType = PearlPhotos.Core.MediaType.Video, DurationMs = 4_000 }, paths);
        Assert.True(video.HasMediaBadgeIcon);
        Assert.Equal(PearlIconKind.Video, video.MediaBadgeIcon);
        var live = new LibraryAssetTileViewModel(photo with { IsLivePhoto = true, IsLivePhotoStillComponent = true }, paths);
        Assert.True(live.HasMediaBadgeIcon);
        Assert.Equal(PearlIconKind.Live, live.MediaBadgeIcon);
        var raw = new LibraryAssetTileViewModel(photo with { MediaType = PearlPhotos.Core.MediaType.Raw }, paths);
        Assert.True(raw.ShowMediaBadge);
        Assert.False(raw.HasMediaBadgeIcon);

        // The heart is an icon whose variant follows IsFavorite, not a ♥/♡ character.
        Assert.Null(typeof(LibraryAssetTileViewModel).GetProperty("FavoriteGlyph"));
        var converter = new IconVariantConverter();
        Assert.Equal(PearlIconVariant.Fill, converter.Convert(true, typeof(PearlIconVariant), null!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(PearlIconVariant.Regular, converter.Convert(false, typeof(PearlIconVariant), null!, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Metadata_rows_use_icons_of_the_set_and_the_second_icon_set_is_gone()
    {
        Assert.Equal(PearlIconKind.Camera, new MetadataRowViewModel("Camera", "iPhone", "camera").Icon);
        Assert.Equal(PearlIconKind.Places, new MetadataRowViewModel("Location", "Banff", "location").Icon);
        foreach (var key in new[] { "camera", "lens", "resolution", "filetype", "filesize", "iso", "aperture", "shutter", "focal", "location", "other" })
        {
            Assert.True(PearlIconGeometries.Has(MetadataRowViewModel.IconFor(key), PearlIconVariant.Regular, 16), key);
        }

        // The details panel used to draw its own 20x20 icon set in a Viewbox.
        Assert.Null(typeof(MetadataRowViewModel).Assembly.GetType("PearlPhotos.Desktop.MetadataIconPaths"));
        Assert.Null(typeof(MetadataRowViewModel).GetProperty("IconData"));
        Assert.Null(typeof(AssetDetailsPanelViewModel).GetProperty("FavoriteGlyph"));
        Assert.Null(typeof(ViewerViewModel).GetProperty("FavoriteGlyph"));
    }

    [Fact]
    public void Icons_are_never_scaled_and_only_illustrations_remain_as_paths()
    {
        foreach (var (file, xaml) in DesktopXaml())
        {
            // The old way: a 24 px drawing shrunk by a LayoutTransform, or a drawing fitted into a Viewbox.
            Assert.DoesNotContain("<Viewbox", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("Path.LayoutTransform", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("PearlLineIconStyle", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("PearlIcons.xaml", xaml, StringComparison.Ordinal);

            foreach (var icon in Elements(xaml, "desktop:PearlIcon"))
            {
                Assert.DoesNotContain("LayoutTransform", icon, StringComparison.Ordinal);
                Assert.DoesNotContain("RenderTransform", icon, StringComparison.Ordinal);
                Assert.DoesNotContain("Viewbox", icon, StringComparison.Ordinal);
            }

            // What is left of <Path> is the Home illustration (D15: not an icon), drawn to fit its box. Folder Import's
            // folder art went with T32a (its empty state uses the icon set).
            foreach (var path in Elements(xaml, "Path"))
            {
                Assert.True(path.Contains("Stretch=\"Uniform\"", StringComparison.Ordinal), $"{file}: {path}");
            }
        }

        Assert.Equal(3, DesktopXaml().Sum(entry => Elements(entry.Xaml, "Path").Count()));
        Assert.False(File.Exists(Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop", "Themes", "PearlIcons.xaml")));
    }

    [Fact]
    public void No_text_characters_are_used_as_icons()
    {
        var desktop = Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop");
        string[] glyphs =
        [
            "♥", "♡", "✓", "✔", "✕", "✖", "□", "❐", "◉", "◎", "▦", "▤", "▣", "◴", "◇",
            "&#x2665;", "&#x2661;", "&#x2713;", "&#x2715;", "&#x25A1;", "&#x25a1;", "&#x2750;",
            "\\u2665", "\\u2661", "\\u2713", "\\u2715", "\\u25a1", "\\u25A1", "\\u25c9", "\\u25ce", "\\u25a6", "\\u25a4", "\\u25a3"
        ];
        var sources = DesktopXaml().Select(entry => (entry.File, entry.Xaml))
            .Concat(Directory.EnumerateFiles(desktop, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .Select(path => (File: Path.GetRelativePath(desktop, path), Xaml: SourceText.Read(path))));
        foreach (var (file, text) in sources)
        {
            foreach (var glyph in glyphs)
            {
                Assert.False(text.Contains(glyph, StringComparison.Ordinal), $"{file} uses {glyph} as an icon");
            }
        }
    }

    [Fact]
    public void Every_icon_in_the_xaml_exists_at_its_variant_and_size_and_has_no_colour_of_its_own()
    {
        var used = 0;
        foreach (var (file, xaml) in DesktopXaml())
        {
            foreach (var icon in Elements(xaml, "desktop:PearlIcon"))
            {
                // Colours come from theme resources (or the parent's Foreground), never from a hex value.
                Assert.DoesNotMatch("=\"#[0-9A-Fa-f]{3,8}\"", icon);
                var kind = Attribute(icon, "Kind");
                if (kind is null || kind.StartsWith('{'))
                {
                    continue;
                }

                Assert.True(Enum.TryParse<PearlIconKind>(kind, out var parsed), $"{file}: unknown icon {kind}");
                var variant = Attribute(icon, "Variant") is { } value && !value.StartsWith('{')
                    ? Enum.Parse<PearlIconVariant>(value)
                    : PearlIconVariant.Regular;
                var size = int.Parse(Attribute(icon, "Size") ?? "20", System.Globalization.CultureInfo.InvariantCulture);
                Assert.True(PearlIconGeometries.Has(parsed, variant, size), $"{file}: {kind} {variant} {size} is not generated");
                if (Attribute(icon, "Variant")?.StartsWith('{') == true)
                {
                    Assert.True(PearlIconGeometries.Has(parsed, PearlIconVariant.Fill, size), $"{file}: {kind} Fill {size} is not generated");
                }

                used++;
            }

            // Kinds set by style setters (the Expander caret).
            foreach (System.Text.RegularExpressions.Match setter in System.Text.RegularExpressions.Regex.Matches(xaml, "<Setter TargetName=\"Caret\" Property=\"Kind\" Value=\"(\\w+)\""))
            {
                Assert.True(Enum.IsDefined(Enum.Parse<PearlIconKind>(setter.Groups[1].Value)));
            }

            // Navigation items turn their icon solid when chosen: every icon in a navigation item needs its Fill.
            foreach (System.Text.RegularExpressions.Match item in System.Text.RegularExpressions.Regex.Matches(
                         xaml, "<RadioButton Style=\"\\{StaticResource PearlNavRadioStyle\\}\".*?</RadioButton>", System.Text.RegularExpressions.RegexOptions.Singleline))
            {
                foreach (var icon in Elements(item.Value, "desktop:PearlIcon"))
                {
                    var kind = Enum.Parse<PearlIconKind>(Attribute(icon, "Kind")!);
                    Assert.True(PearlIconGeometries.Has(kind, PearlIconVariant.Fill, 20), $"{file}: navigation icon {kind} has no Fill");
                }
            }
        }

        Assert.True(used > 120, $"only {used} icons found");
    }

    /// <summary>Icons drawn mirror-symmetric left to right.</summary>
    private static readonly PearlIconKind[] HorizontallySymmetric =
    [
        PearlIconKind.Home, PearlIconKind.Heart, PearlIconKind.Places, PearlIconKind.Albums, PearlIconKind.Phone,
        PearlIconKind.Trash, PearlIconKind.Settings, PearlIconKind.Minimize, PearlIconKind.Maximize, PearlIconKind.Close,
        PearlIconKind.CaretDown, PearlIconKind.GridLarge, PearlIconKind.GridCompact, PearlIconKind.List, PearlIconKind.Filter,
        PearlIconKind.More, PearlIconKind.Live, PearlIconKind.Camera, PearlIconKind.Iso, PearlIconKind.FocalLength,
        PearlIconKind.Fit, PearlIconKind.Export, PearlIconKind.AddToAlbum, PearlIconKind.Lock, PearlIconKind.Download,
        PearlIconKind.Backup, PearlIconKind.Eye, PearlIconKind.Warning
    ];

    /// <summary>Icons drawn mirror-symmetric top to bottom.</summary>
    private static readonly PearlIconKind[] VerticallySymmetric =
    [
        PearlIconKind.Phone, PearlIconKind.Settings, PearlIconKind.Minimize, PearlIconKind.Maximize, PearlIconKind.Close,
        PearlIconKind.CaretLeft, PearlIconKind.CaretRight, PearlIconKind.ArrowLeft, PearlIconKind.ArrowRight,
        PearlIconKind.GridLarge, PearlIconKind.GridCompact, PearlIconKind.List, PearlIconKind.More, PearlIconKind.Play,
        PearlIconKind.Video, PearlIconKind.Live, PearlIconKind.Exposure, PearlIconKind.Iso, PearlIconKind.FocalLength,
        PearlIconKind.Fit, PearlIconKind.AddToAlbum, PearlIconKind.Eye, PearlIconKind.Drive
    ];

    [Fact]
    public void Symmetric_icons_render_mirror_symmetric_at_every_size()
    {
        // Pixel snapping must not push a centre line or one side of a frame off the middle (the large-grid icon had
        // cells of 7 and 6 px). Mirror axis: the box centre, or half a pixel before it when a centre line sits on a
        // pixel centre. The tolerance only allows anti-aliasing differences (an off-centre line differs by 150+).
        const int tolerance = 64;
        var failures = new List<string>();
        RunOnSta(() =>
        {
            foreach (var (kinds, horizontal) in new[] { (HorizontallySymmetric, true), (VerticallySymmetric, false) })
            {
                foreach (var kind in kinds)
                {
                    foreach (var variant in new[] { PearlIconVariant.Regular, PearlIconVariant.Fill, PearlIconVariant.Duotone })
                    {
                        foreach (var size in new[] { 16, 20, 24, 40 })
                        {
                            if (!PearlIconGeometries.Has(kind, variant, size))
                            {
                                continue;
                            }

                            var asymmetry = Asymmetry(Render(kind, variant, size), size, horizontal);
                            if (asymmetry > tolerance)
                            {
                                failures.Add($"{kind} {variant} {size} {(horizontal ? "left-right" : "top-bottom")}: {asymmetry}");
                            }
                        }
                    }
                }
            }
        });
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void The_view_mode_icons_have_equal_cells_and_the_large_grid_its_cross_in_the_middle()
    {
        foreach (var size in new[] { 16, 20, 24 })
        {
            // Large grid: frame and cross -> three vertical and three horizontal lines, two equal gaps: four equal cells.
            var large = StraightLines(PearlIconKind.GridLarge, size);
            Assert.Equal(3, large.X.Count);
            Assert.Equal(large.X, large.Y);
            Assert.Equal(large.X[1] - large.X[0], large.X[2] - large.X[1], 3);
            // Line centres on pixel centres: crisp 1.5 px lines.
            Assert.All(large.X, x => Assert.Equal(0.5, x - Math.Floor(x), 3));

            // T190 (D53): the compact grid and the list are Phosphor's grid-nine and list. Compact grid: a frame with two
            // lines each way; list: three rows. Every straight line on a pixel centre (crisp), mirror-symmetric (a cell of
            // the middle may be a pixel narrower than its neighbours at 16 px, where 12 px do not split in three).
            var compact = StraightLines(PearlIconKind.GridCompact, size);
            Assert.Equal(4, compact.X.Count);
            Assert.Equal(4, compact.Y.Count);
            var list = StraightLines(PearlIconKind.List, size);
            Assert.Equal(3, list.Y.Count);
            foreach (var lines in new[] { compact.X, compact.Y, list.Y })
            {
                Assert.All(lines, line => Assert.Equal(0.5, line - Math.Floor(line), 3));
                Assert.Equal(lines[1] - lines[0], lines[^1] - lines[^2], 3);
            }

            Assert.Equal(list.Y[1] - list.Y[0], list.Y[2] - list.Y[1], 3);
        }
    }

    /// <summary>The x positions of the vertical and the y positions of the horizontal straight lines of an icon.</summary>
    private static (List<double> X, List<double> Y) StraightLines(PearlIconKind kind, int size)
    {
        var geometry = PathGeometry.CreateFromGeometry(PearlIconGeometries.Get(kind, PearlIconVariant.Regular, size)!.Stroke);
        var xs = new SortedSet<double>();
        var ys = new SortedSet<double>();
        foreach (var figure in geometry.Figures)
        {
            var previous = figure.StartPoint;
            foreach (var segment in figure.Segments)
            {
                var points = segment switch
                {
                    LineSegment line => [line.Point],
                    PolyLineSegment poly => poly.Points.ToList(),
                    BezierSegment bezier => [bezier.Point3],
                    PolyBezierSegment poly => poly.Points.Where((_, index) => index % 3 == 2).ToList(),
                    _ => new List<Point>()
                };
                foreach (var point in points)
                {
                    if (segment is LineSegment or PolyLineSegment)
                    {
                        if (Math.Abs(point.X - previous.X) < 1e-6 && Math.Abs(point.Y - previous.Y) > 1)
                        {
                            xs.Add(Math.Round(point.X, 3));
                        }
                        else if (Math.Abs(point.Y - previous.Y) < 1e-6 && Math.Abs(point.X - previous.X) > 1)
                        {
                            ys.Add(Math.Round(point.Y, 3));
                        }
                    }

                    previous = point;
                }
            }
        }

        return (xs.ToList(), ys.ToList());
    }

    private static int[,] Render(PearlIconKind kind, PearlIconVariant variant, int size)
    {
        var icon = new PearlIcon { Kind = kind, Variant = variant, Size = size, Foreground = Brushes.Black, DuotoneBrush = Brushes.Black };
        icon.Measure(new Size(size, size));
        icon.Arrange(new Rect(0, 0, size, size));
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(icon);
        var pixels = new byte[size * size * 4];
        bitmap.CopyPixels(pixels, size * 4, 0);
        var alpha = new int[size, size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                alpha[x, y] = pixels[((y * size) + x) * 4 + 3];
            }
        }

        return alpha;
    }

    /// <summary>The largest alpha difference between mirrored pixels, for the better of the two possible mirror axes.</summary>
    private static int Asymmetry(int[,] alpha, int size, bool horizontal)
    {
        var best = int.MaxValue;
        foreach (var sum in new[] { size - 1, size - 2 })
        {
            var worst = 0;
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var mx = horizontal ? sum - x : x;
                    var my = horizontal ? y : sum - y;
                    var other = mx >= 0 && my >= 0 && mx < size && my < size ? alpha[mx, my] : 0;
                    worst = Math.Max(worst, Math.Abs(alpha[x, y] - other));
                }
            }

            best = Math.Min(best, worst);
        }

        return best;
    }

    [Fact]
    public void Phosphor_license_and_source_checksums_are_recorded_and_ship()
    {
        var root = FindRepositoryRoot();
        var license = SourceText.Read(Path.Combine(root, "docs", "PHOSPHOR_ICONS_LICENSE.txt"));
        Assert.Contains("MIT License", license, StringComparison.Ordinal);
        Assert.Contains("Copyright (c) 2023 Phosphor Icons", license, StringComparison.Ordinal);

        var manifest = System.Text.Json.JsonDocument.Parse(SourceText.Read(Path.Combine(root, "tools", "icons", "icons.json")));
        var source = manifest.RootElement.GetProperty("source");
        Assert.Equal("2.1.1", source.GetProperty("version").GetString());
        var notices = SourceText.Read(Path.Combine(root, "docs", "THIRD_PARTY_NOTICES.md"));
        var policy = SourceText.Read(Path.Combine(root, "docs", "LICENSES.md"));
        foreach (var checksum in new[] { source.GetProperty("archiveSha256").GetString()!, source.GetProperty("npmTarballSha256").GetString()! })
        {
            Assert.Contains(checksum, notices, StringComparison.Ordinal);
            Assert.Contains(checksum, policy, StringComparison.Ordinal);
        }

        Assert.Contains("PHOSPHOR_ICONS_LICENSE.txt", notices, StringComparison.Ordinal);
        Assert.Contains("PHOSPHOR_ICONS_LICENSE.txt", SourceText.Read(Path.Combine(root, "scripts", "package-release.ps1")), StringComparison.Ordinal);
        Assert.Contains(@"Docs\PHOSPHOR_ICONS_LICENSE.txt", SourceText.Read(Path.Combine(root, "scripts", "verify-release.ps1")), StringComparison.Ordinal);

        // Every converted Phosphor file has a recorded hash.
        var locked = File.ReadAllLines(Path.Combine(root, "tools", "icons", "phosphor-2.1.1.sha256"))
            .Where(line => line.Length > 0 && !line.StartsWith('#'))
            .Select(line => line.Split("  ", 2)[1])
            .ToHashSet();
        foreach (var icon in manifest.RootElement.GetProperty("icons").EnumerateArray())
        {
            if (icon.TryGetProperty("phosphor", out var name))
            {
                Assert.Contains($"regular/{name.GetString()}.svg", locked);
            }
        }

        var geometries = SourceText.Read(Path.Combine(root, "src", "PearlPhotos.Desktop", "Themes", "PearlIconGeometries.xaml"));
        Assert.Contains("MIT License", geometries, StringComparison.Ordinal);
        Assert.Contains("docs/PHOSPHOR_ICONS_LICENSE.txt", geometries, StringComparison.Ordinal);
    }

    /// <summary>The app's XAML (windows, views, themes), without the generated geometries.</summary>
    private static List<(string File, string Xaml)> DesktopXaml()
    {
        var desktop = Path.Combine(FindRepositoryRoot(), "src", "PearlPhotos.Desktop");
        return Directory.EnumerateFiles(desktop, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path) && !path.EndsWith("PearlIconGeometries.xaml", StringComparison.Ordinal))
            .Select(path => (Path.GetRelativePath(desktop, path), SourceText.Read(path)))
            .ToList();
    }

    private static bool IsBuildOutput(string path)
        => path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
            || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    /// <summary>The start tags (attributes included) of the elements with that name.</summary>
    private static IEnumerable<string> Elements(string xaml, string name)
        => System.Text.RegularExpressions.Regex.Matches(xaml, $"<{System.Text.RegularExpressions.Regex.Escape(name)}(\\s[^>]*)?/?>")
            .Select(match => match.Value);

    private static string? Attribute(string element, string name)
    {
        var match = System.Text.RegularExpressions.Regex.Match(element, $"\\s{name}=\"([^\"]*)\"");
        return match.Success ? match.Groups[1].Value : null;
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PearlPhotos.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
