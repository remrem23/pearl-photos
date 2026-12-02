using PearlPhotos.Core;
using PearlPhotos.Desktop;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T135, the owner's decision D40: a tester's library is E:\Фото and his photos E:\Фото\сами фото; "Add folder" and the
/// iPhone import folder failed with "… the details are in the diagnostics log". The person's own folders inside the
/// library's folder are allowed (only Pearl's own folders are not: Cache, Database, Logs, Originals, Trash, Staging,
/// Sidecars, and the library's folder itself), the walk skips only Pearl's own folders, and a failure always says its
/// reason on screen.
/// </summary>
public sealed class FoldersInLibraryT135Tests
{
    [Fact]
    public async Task The_persons_folder_inside_the_library_is_added_read_and_can_take_iPhone_imports()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var own = Path.Combine(paths.Root, "сами фото");
            Directory.CreateDirectory(Path.Combine(own, "2024"));
            TestImageFactory.CreatePng(Path.Combine(own, "a.png"), 20, 20);
            TestImageFactory.CreatePng(Path.Combine(own, "2024", "b.png"), 21, 21);

            var folder = await new LibraryFolderService().AddOrReactivateAsync(paths, own);
            var result = await new LibraryRootReconciler().ReconcileAsync(paths, folder.Id);
            Assert.Equal(2, result.PresentAssets);

            // The iPhone import folder may be inside the library's folder too.
            var iphone = Path.Combine(paths.Root, "iPhone");
            Directory.CreateDirectory(iphone);
            var destination = await new LibraryFolderService().ResolveImportDestinationAsync(paths, null, iphone);
            Assert.Equal(iphone, destination.RootPath, ignoreCase: true);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task Pearls_own_folders_and_the_librarys_folder_itself_are_never_photo_folders()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            foreach (var service in new[] { paths.Cache, paths.Database, paths.Logs, paths.Originals, paths.Trash, paths.Staging, paths.Sidecars })
            {
                var inside = Path.Combine(service, "x");
                Directory.CreateDirectory(inside);
                var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => new LibraryFolderService().AddOrReactivateAsync(paths, inside));
                Assert.Contains("Pearl's own folder", refused.Message, StringComparison.Ordinal);
                Assert.Contains(Path.GetFileName(service), refused.Message, StringComparison.OrdinalIgnoreCase);
            }

            var root = await Assert.ThrowsAsync<InvalidOperationException>(() => new LibraryFolderService().AddOrReactivateAsync(paths, paths.Root));
            Assert.Equal("This is the library's own folder. Choose your photo folder (it may be inside it).", root.Message);
            await Assert.ThrowsAsync<InvalidOperationException>(() => new LibraryFolderService().ResolveImportDestinationAsync(paths, null, Path.Combine(paths.Trash, "x")));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task A_folder_holding_the_library_reads_the_persons_folders_in_it_but_never_Pearls_own()
    {
        var parent = TestLibraryFactory.CreateTempLibraryPath();
        var paths = LibraryPaths.FromRoot(Path.Combine(parent, "Library"));
        try
        {
            await new LibraryLayoutService().CreateLayoutAsync(paths.Root);
            await new LibraryDatabaseService().InitializeAsync(paths);
            TestImageFactory.CreatePng(Path.Combine(parent, "top.png"), 20, 20);
            Directory.CreateDirectory(Path.Combine(paths.Root, "сами фото"));
            TestImageFactory.CreatePng(Path.Combine(paths.Root, "сами фото", "mine.png"), 21, 21);
            // Pearl's own files: an original, a preview, a file in Trash.
            TestImageFactory.CreatePng(Path.Combine(paths.Originals, "2024", "copied.png"), 22, 22);
            TestImageFactory.CreatePng(Path.Combine(paths.ThumbnailCache, "ab", "thumb.png"), 23, 23);
            TestImageFactory.CreatePng(Path.Combine(paths.Trash, "gone.png"), 24, 24);

            var folder = await new LibraryFolderService().AddOrReactivateAsync(paths, parent);
            var result = await new LibraryRootReconciler().ReconcileAsync(paths, folder.Id);

            Assert.Equal(2, result.PresentAssets);
            var names = (await new LibraryCatalogService().ListAssetsAsync(paths, new LibraryCatalogQuery(Limit: 50))).Select(asset => asset.OriginalFilename).Order().ToList();
            Assert.Equal(["mine.png", "top.png"], names);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(parent);
        }
    }

    [Fact]
    public void A_failure_says_its_reason_and_never_only_points_to_the_log()
    {
        var reason = new InvalidOperationException("Это внутри служебной папки Pearl E:\\Фото\\Originals. Выберите папку с вашими фото.");
        Assert.Equal(
            "Could not add the library folder: " + reason.Message,
            LibraryShellViewModel.DescribeFailure("Could not add the library folder.", reason));
        var technical = LibraryShellViewModel.DescribeFailure("Could not refresh", new AggregateException(new IOException("The device is not ready.")));
        Assert.Equal("Could not refresh: The device is not ready.", technical);

        // No message anywhere in Pearl only points to the log any more.
        var root = RepositoryRoot();
        foreach (var file in new[] { "Strings.resx", "Strings.ru.resx" })
        {
            var text = File.ReadAllText(Path.Combine(root, "src", "PearlPhotos.Core", "Localization", file));
            Assert.DoesNotContain("<value>Could not open the folder. The details are in the diagnostics log.", text, StringComparison.Ordinal);
            Assert.DoesNotMatch(@"<value>[^<]*(The details are in the diagnostics log|Подробности — в журнале диагностики)[^<]*</value>", text);
        }
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "PearlPhotos.sln")))
            {
                return folder.FullName;
            }
        }

        throw new DirectoryNotFoundException("PearlPhotos.sln");
    }
}
