using PearlPhotos.Desktop;
using PearlPhotos.Desktop.QuickView;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>T110 (D32): "Open photos with Pearl Photos?" once; never the owner's real registry (in-memory store).</summary>
[Collection(WorkLogCollection.Name)]
public sealed class OpenPhotosQuestionTests
{
    // The first-run question ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Not_now_registers_nothing_and_the_question_is_never_asked_again()
    {
        await WithQuestionAsync(answer: false, async (viewModel, asked, opened, settings) =>
        {
            await viewModel.AskToOpenPhotosOnceAsync();
            await viewModel.AskToOpenPhotosOnceAsync();

            Assert.Equal(1, asked());
            Assert.False(viewModel.IsOpenWithRegistered);
            Assert.Empty(opened);
            var stored = await settings.LoadAsync();
            Assert.True(stored.OpenWithAsked);
            Assert.False(stored.OpenWithRegistered);
        });
    }

    [Fact]
    public async Task Yes_registers_Pearl_for_photos_only_and_opens_Windows_default_apps()
    {
        await WithQuestionAsync(answer: true, async (viewModel, asked, opened, settings) =>
        {
            await viewModel.AskToOpenPhotosOnceAsync();
            await viewModel.AskToOpenPhotosOnceAsync();

            Assert.Equal(1, asked());
            Assert.True(viewModel.IsOpenWithRegistered);
            Assert.Equal([FileAssociationRegistrar.DefaultAppsUri], opened);
            var stored = await settings.LoadAsync();
            Assert.True(stored.OpenWithAsked);
            Assert.True(stored.OpenWithRegistered);
        });
    }

    [Fact]
    public async Task Yes_writes_photo_types_but_not_video_types()
    {
        var store = new InMemoryRegistryStore();
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var settings = new AppSettingsService(Path.Combine(folder, "settings.json"));
            var opened = new List<string>();
            Assert.True(await OpenPhotosWithPearl.SayYesAsync(new FileAssociationRegistrar(store), @"C:\Pearl\Desktop\PearlPhotos.Desktop.exe", opened.Add, settings));

            Assert.True(store.HasValue(@"Software\Classes\.jpg\OpenWithProgids", FileAssociationRegistrar.PhotoProgId));
            Assert.True(store.HasValue(@"Software\Classes\.heic\OpenWithProgids", FileAssociationRegistrar.PhotoProgId));
            Assert.False(store.HasValue(@"Software\Classes\.mp4\OpenWithProgids", FileAssociationRegistrar.VideoProgId));
            Assert.False(store.HasValue(@"Software\Classes\.mov\OpenWithProgids", FileAssociationRegistrar.VideoProgId));
            Assert.Null(store.GetString(@"Software\Classes\" + FileAssociationRegistrar.VideoProgId + @"\shell\open\command", ""));
            Assert.True((await settings.LoadAsync()).OpenWithAsked);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public async Task Without_the_question_hook_nothing_is_asked()
    {
        await WithQuestionAsync(answer: true, async (viewModel, asked, opened, settings) =>
        {
            viewModel.AskToOpenPhotosWithPearl = null;
            await viewModel.AskToOpenPhotosOnceAsync();
            Assert.False((await settings.LoadAsync()).OpenWithAsked);
            Assert.False(viewModel.IsOpenWithRegistered);
        });
    }

    [Fact]
    public void The_question_says_photos_and_Not_now()
    {
        var question = new PearlDialogViewModel(OpenPhotosWithPearl.Title, OpenPhotosWithPearl.Message, OpenPhotosWithPearl.YesText, ConfirmationKind.Normal, cancelText: OpenPhotosWithPearl.NotNowText);
        Assert.Equal("Not now", question.CancelText);
        Assert.Contains("HEIC", question.Message, StringComparison.Ordinal);
        Assert.Contains("Videos keep their program", question.Message, StringComparison.Ordinal);
    }

    // T111: the uninstaller removes the registration of the copy it removes, never another copy's.
    [Fact]
    public void Uninstall_removes_only_this_copys_registration()
    {
        var store = new InMemoryRegistryStore();
        var registrar = new FileAssociationRegistrar(store);
        registrar.Register(@"C:\Dev\Pearl\PearlPhotos.Desktop.exe", includeVideos: false);

        Assert.False(OpenPhotosWithPearl.RemoveIfThisCopy(registrar, @"C:\Users\x\AppData\Local\Programs\Pearl Photos\Desktop\PearlPhotos.Desktop.exe"));
        Assert.True(registrar.GetStatus().IsRegistered);

        Assert.True(OpenPhotosWithPearl.RemoveIfThisCopy(registrar, @"C:\Dev\Pearl\PearlPhotos.Desktop.exe"));
        Assert.False(registrar.GetStatus().IsRegistered);
    }
    private static async Task WithQuestionAsync(bool answer, Func<LibraryShellViewModel, Func<int>, List<string>, AppSettingsService, Task> test)
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var settings = new AppSettingsService(Path.Combine(folder, "settings.json"));
            var viewModel = new LibraryShellViewModel(appSettingsService: settings)
            {
                FileAssociations = new FileAssociationRegistrar(new InMemoryRegistryStore()),
                OpenWithExecutable = @"C:\Pearl\Desktop\PearlPhotos.Desktop.exe"
            };
            var asked = 0;
            var opened = new List<string>();
            viewModel.OpenWindowsSettings = opened.Add;
            viewModel.AskToOpenPhotosWithPearl = () =>
            {
                asked++;
                return answer;
            };
            await test(viewModel, () => asked, opened, settings);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }
}
