using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;
using DriveSpace = PearlPhotos.Storage.LibraryLocationPolicy.DriveSpace;

namespace PearlPhotos.Tests;

/// <summary>
/// T117 (the owner's walkthrough): a library inside the program folder is allowed after one warning; the first run
/// suggests the library on the drive Pearl went to, says the free space there, and offers a roomier drive below 20 GB.
/// The program folder and the drives are set by the tests (the same collection as the first-run tests, which read them).
/// </summary>
[Collection("WPF design captures")]
public sealed class LibraryLocationT117Tests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Trait("Category", "Slow")]
    [Fact]
    public async Task A_library_inside_the_program_folder_is_used_only_after_Keep_it_here()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        var package = Path.Combine(folder, "Pearl Photos");
        Directory.CreateDirectory(Path.Combine(package, "Desktop"));
        File.WriteAllText(Path.Combine(package, "RELEASE_MANIFEST.json"), "{}");
        var before = LibraryLocationPolicy.ProgramFolder;
        var confirm = new Confirmations { Result = false };
        try
        {
            LibraryLocationPolicy.ProgramFolder = LibraryLocationPolicy.FindProgramFolder(Path.Combine(package, "Desktop"));
            var viewModel = new LibraryShellViewModel(
                confirmationService: confirm,
                appSettingsService: new AppSettingsService(Path.Combine(folder, "settings.json")));
            await viewModel.StartAsync(null);
            await viewModel.ContinueOnboardingAsync();
            var inside = Path.Combine(package, "Pearl Photos Library");
            viewModel.OnboardingLibraryPath = inside;
            Assert.False(viewModel.IsOnboardingLocationRefused);
            Assert.True(viewModel.OnboardingContinueCommand.CanExecute(null));

            // Choose another: nothing is made, the step stays for another folder.
            await viewModel.ContinueOnboardingAsync();
            Assert.Equal(1, confirm.Count);
            Assert.Equal("The library will be inside the program folder", confirm.LastTitle);
            Assert.Equal(LibraryLocationPolicy.InsideProgramFolderMessage, confirm.LastMessage);
            Assert.Contains("deleted by hand", confirm.LastMessage, StringComparison.Ordinal);
            Assert.Equal("Keep it here", confirm.LastConfirm);
            Assert.Equal("Choose another", confirm.LastCancel);
            Assert.False(viewModel.HasLibrary);
            Assert.Equal(1, viewModel.OnboardingStepIndex);
            Assert.False(Directory.Exists(inside));

            // Keep it here: the library is made there and the steps go on.
            confirm.Result = true;
            await viewModel.ContinueOnboardingAsync();
            Assert.Equal(2, confirm.Count);
            Assert.True(viewModel.HasLibrary);
            Assert.True(Directory.Exists(Path.Combine(inside, "Database")));
            await viewModel.ShutdownAsync();

            // Outside the program folder: no question.
            var outside = new LibraryShellViewModel(
                confirmationService: confirm,
                appSettingsService: new AppSettingsService(Path.Combine(folder, "settings-2.json")));
            await outside.StartAsync(null);
            await outside.ContinueOnboardingAsync();
            outside.OnboardingLibraryPath = Path.Combine(folder, "Elsewhere");
            await outside.ContinueOnboardingAsync();
            Assert.Equal(2, confirm.Count);
            Assert.True(outside.HasLibrary);
            await outside.ShutdownAsync();
        }
        finally
        {
            LibraryLocationPolicy.ProgramFolder = before;
            TestLibraryFactory.DeleteTempLibrary(folder);
        }
    }

    [Fact]
    public void The_suggestion_is_on_the_program_drive_and_takes_the_next_free_name()
    {
        var before = LibraryLocationPolicy.ProgramFolder;
        var drive = TestLibraryFactory.CreateTempLibraryPath();
        Directory.CreateDirectory(drive);
        try
        {
            // The installed or unzipped program's drive, at its root; not Pictures on C:.
            LibraryLocationPolicy.ProgramFolder = @"G:\Apps\Pearl Photos";
            var suggested = LibraryLocationPolicy.SuggestedNewLibraryPath();
            Assert.NotNull(suggested);
            Assert.StartsWith(@"G:\Pearl Photos Library", suggested, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(@"G:\", Path.GetDirectoryName(suggested));

            // A free name; a folder of other files there → "… 2"; a Pearl library there is offered as it is.
            Assert.Equal(Path.Combine(drive, "Pearl Photos Library"), LibraryLocationPolicy.SuggestedOnDrive(drive));
            Directory.CreateDirectory(Path.Combine(drive, "Pearl Photos Library"));
            File.WriteAllText(Path.Combine(drive, "Pearl Photos Library", "notes.txt"), "someone's files");
            Assert.Equal(Path.Combine(drive, "Pearl Photos Library 2"), LibraryLocationPolicy.SuggestedOnDrive(drive));
            Directory.CreateDirectory(Path.Combine(drive, "Pearl Photos Library 2"));
            File.WriteAllText(Path.Combine(drive, "Pearl Photos Library 2", "notes.txt"), "more files");
            Assert.Equal(Path.Combine(drive, "Pearl Photos Library 3"), LibraryLocationPolicy.SuggestedOnDrive(drive));
            Assert.Null(LibraryLocationPolicy.SuggestedOnDrive(null));
        }
        finally
        {
            LibraryLocationPolicy.ProgramFolder = before;
            TestLibraryFactory.DeleteTempLibrary(drive);
        }
    }

    [Fact]
    public async Task Low_space_is_said_with_a_way_to_the_roomiest_local_drive()
    {
        var folder = TestLibraryFactory.CreateTempLibraryPath();
        var drives = LibraryLocationPolicy.Drives;
        try
        {
            LibraryLocationPolicy.Drives = () =>
            [
                new DriveSpace(@"C:\", 5 * Gb, IsLocalFixed: true),
                new DriveSpace(@"Q:\", 300 * Gb, IsLocalFixed: true),
                new DriveSpace(@"R:\", 900 * Gb, IsLocalFixed: false)
            ];
            Assert.Equal(@"Q:\", LibraryLocationPolicy.RoomiestDrive()?.Root);

            var viewModel = new LibraryShellViewModel(appSettingsService: new AppSettingsService(Path.Combine(folder, "settings.json")));
            await viewModel.StartAsync(null);
            await viewModel.ContinueOnboardingAsync();
            viewModel.OnboardingLibraryPath = @"C:\Pearl Photos Library";
            Assert.True(viewModel.HasOnboardingFreeSpace);
            Assert.Equal("5 GB free on drive C:", viewModel.OnboardingFreeSpaceText.Replace(",0", "").Replace(".0", ""));
            Assert.True(viewModel.IsOnboardingLowSpace);
            Assert.True(viewModel.CanPickRoomierDrive);

            // The removable drive with more room is not taken: the local fixed one with the most free space is.
            viewModel.PickRoomierDriveCommand.Execute(null);
            Assert.Equal(@"Q:\Pearl Photos Library", viewModel.OnboardingLibraryPath);
            Assert.False(viewModel.IsOnboardingLowSpace);
            Assert.False(viewModel.CanPickRoomierDrive);
            Assert.StartsWith("300 GB free on drive Q:", viewModel.OnboardingFreeSpaceText.Replace(",0", "").Replace(".0", ""), StringComparison.Ordinal);

            // Already on the roomiest drive and still low: said, but no button to nowhere.
            LibraryLocationPolicy.Drives = () => [new DriveSpace(@"C:\", 5 * Gb, IsLocalFixed: true)];
            viewModel.OnboardingLibraryPath = @"C:\Pearl Photos Library";
            Assert.True(viewModel.IsOnboardingLowSpace);
            Assert.False(viewModel.CanPickRoomierDrive);

            // A drive that cannot be read: nothing is said.
            LibraryLocationPolicy.Drives = () => [];
            viewModel.OnboardingLibraryPath = @"C:\Pearl Photos Library 2";
            Assert.False(viewModel.HasOnboardingFreeSpace);
            Assert.False(viewModel.IsOnboardingLowSpace);
            await viewModel.ShutdownAsync();
        }
        finally
        {
            LibraryLocationPolicy.Drives = drives;
            TestLibraryFactory.DeleteTempLibrary(folder);
        }

        // The card shows both rows under the folder field, the button bound to its command.
        var template = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "PearlPhotos.Desktop", "MainWindow.xaml"));
        template = template[template.IndexOf("<DataTemplate x:Key=\"SetupLibraryFolderTemplate\">", StringComparison.Ordinal)..];
        template = template[..template.IndexOf("</DataTemplate>", StringComparison.Ordinal)];
        Assert.Contains("{Binding OnboardingFreeSpaceText}", template, StringComparison.Ordinal);
        Assert.Contains("{Binding PickRoomierDriveCommand}", template, StringComparison.Ordinal);
        Assert.Contains("{Binding IsOnboardingLowSpace", template, StringComparison.Ordinal);
    }

    [Fact]
    public void The_warning_and_the_new_words_are_in_Russian()
    {
        var ru = new System.Globalization.CultureInfo("ru-RU");
        Assert.Equal("Медиатека будет внутри папки программы", Strings.ResourceManager.GetString(nameof(Strings.Folders_LocationInsideProgramTitle), ru));
        Assert.Equal(
            "Удаление и обновление Pearl её не затронут, но если удалить папку программы вручную, каталог пропадёт (фото в ваших папках останутся).",
            Strings.ResourceManager.GetString(nameof(Strings.Folders_LocationInsideProgram), ru));
        Assert.Equal("Всё равно здесь", Strings.ResourceManager.GetString(nameof(Strings.Folders_LocationKeepHere), ru));
        Assert.Equal("Выбрать другую", Strings.ResourceManager.GetString(nameof(Strings.Folders_LocationChooseAnother), ru));
        Assert.Equal("Свободно {0} на диске {1}", Strings.ResourceManager.GetString(nameof(Strings.Onboarding_FreeSpace), ru));
        Assert.Equal("Выбрать диск, где больше места", Strings.ResourceManager.GetString(nameof(Strings.Onboarding_PickRoomierDrive), ru));

        // The installer's folder page says where the library will go, in both languages, and is always shown.
        var iss = File.ReadAllText(Path.Combine(RepositoryRoot(), "installer", "PearlPhotos.iss"));
        Assert.Contains("DisableDirPage=no", iss, StringComparison.Ordinal);
        Assert.Contains("ru.SelectDirLabel3=", iss, StringComparison.Ordinal);
        Assert.Contains("Медиатека Pearl по умолчанию будет на этом же диске — выберите диск, где много места.", iss, StringComparison.Ordinal);
        Assert.Contains("en.SelectDirLabel3=", iss, StringComparison.Ordinal);
        Assert.DoesNotContain("[UninstallDelete]", iss, StringComparison.Ordinal);

        // The test build checked on a computer with the real Pearl installed is a program of its own.
        Assert.Contains("AppId={{32D08A01-57C6-4995-A8D3-69B16180AE07}", iss, StringComparison.Ordinal);
        Assert.Contains("#ifdef TestNoRegister\nAppId={{6E1B7C55-0F3A-4E8B-9C2D-5A7F31B4D0E9}", iss.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.Contains("#define AppTitle \"Pearl Photos (test)\"", iss, StringComparison.Ordinal);
        Assert.DoesNotContain("PrivilegesRequired=admin", iss, StringComparison.Ordinal);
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

    private sealed class Confirmations : IUserConfirmationService
    {
        public bool Result { get; set; }

        public int Count { get; private set; }

        public string LastTitle { get; private set; } = "";

        public string LastMessage { get; private set; } = "";

        public string LastConfirm { get; private set; } = "";

        public string LastCancel { get; private set; } = "";

        public bool Confirm(string title, string message, string confirmText, ConfirmationKind kind, PearlIconKind? icon = null, IReadOnlyList<ConfirmationLine>? lines = null)
            => Confirm(title, TestConfirmation.Text(message, lines), confirmText, "Cancel", kind);

        public bool Confirm(string title, string message, string confirmText, string cancelText, ConfirmationKind kind)
        {
            Count++;
            LastTitle = title;
            LastMessage = message;
            LastConfirm = confirmText;
            LastCancel = cancelText;
            return Result;
        }
    }
}
