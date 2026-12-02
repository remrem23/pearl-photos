using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PearlPhotos.Core;
using PearlPhotos.Core.Localization;
using PearlPhotos.Desktop;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

/// <summary>
/// T179 (the owner, Beta 9): the removal dialog showed "Copies in your folders" with neither option ticked, and
/// "Remove N copies" still worked. The choice now has one source (the dialog's Mode): the two options show it, always one
/// of them ticked; with none ticked, Remove waits. Pictures: PEARL_T179_SHOTS.
/// </summary>
[Collection("Pearl language")]
public sealed class DuplicateRemovalModeT179Tests
{
    private static int made;

    private static DuplicateCopyView Copy(string name, bool recycleBin, DuplicateCopyLocation location = DuplicateCopyLocation.LibraryFolder)
        => new($"a-{name}-{Interlocked.Increment(ref made)}", location, "f-1", "Фото", @"G:\Фото", @"G:\Library", $@"2026\{name}.jpg", 3_400_000,
               null, DateTimeOffset.UtcNow.AddDays(-30), DateTimeOffset.UtcNow.AddDays(-2), false, 0, null, null, null, true)
        {
            FileExists = true,
            CanUseWindowsRecycleBin = recycleBin,
            WindowsRecycleBinUnavailableReason = recycleBin ? null : "Сетевой диск: у него нет корзины Windows."
        };

    /// <summary>A group of 2 or 3 copies; its copies in the person's folders can go to the Recycle Bin or not.</summary>
    private static DuplicateRemovalDialogViewModel Dialog(int index, bool recycleBin)
    {
        var copies = Enumerable.Range(0, 2 + (index % 2)).Select(copy => Copy($"IMG_{4000 + index}_{copy}", recycleBin)).ToList();
        var group = new DuplicateGroupViewModel(new DuplicateGroupView($"sha-{index}", 3_400_000, DateTimeOffset.UtcNow, false, copies), LibraryPaths.FromRoot(@"G:\Library"));
        return new DuplicateRemovalDialogViewModel(group.Copies[0], group.Copies.Skip(1).ToList(), isSingleCopy: false);
    }

    private static DuplicateRemovalWindow Show(DuplicateRemovalDialogViewModel dialog)
    {
        var window = new DuplicateRemovalWindow(dialog)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20_000, Top = -20_000, ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        return window;
    }

    private static void AssertOneTicked(DuplicateRemovalWindow window, DuplicateRemovalDialogViewModel dialog, string when)
    {
        var bin = (RadioButton)window.FindName("RecycleBinOption");
        var pearl = (RadioButton)window.FindName("PearlOnlyOption");
        var ticked = (bin.IsChecked == true ? 1 : 0) + (pearl.IsChecked == true ? 1 : 0);
        Assert.True(ticked == 1, $"{when}: Recycle Bin {bin.IsChecked}, Pearl only {pearl.IsChecked}, Mode {dialog.Mode}");
        Assert.True((dialog.Mode == DuplicateRemovalMode.WindowsRecycleBin) == (bin.IsChecked == true), $"{when}: Mode {dialog.Mode}, Recycle Bin ticked {bin.IsChecked}");
        Assert.True(((Button)window.FindName("RemoveButton")).IsEnabled, $"{when}: Remove works with an option ticked");
    }

    [Fact]
    public void Opened_twenty_times_for_different_groups_one_option_is_always_ticked_and_it_is_the_mode()
        => WalkthroughUiTests.RunUi(async () =>
        {
            for (var index = 0; index < 20; index++)
            {
                // Every third group has a copy on a drive without a Recycle Bin.
                var recycleBin = index % 3 != 2;
                var dialog = Dialog(index, recycleBin);
                Assert.Equal(recycleBin ? DuplicateRemovalMode.WindowsRecycleBin : DuplicateRemovalMode.PearlTrashOnly, dialog.Mode);
                var window = Show(dialog);
                try
                {
                    await WalkthroughUiTests.SettleAsync();
                    AssertOneTicked(window, dialog, $"opening {index + 1}");
                    if (index % 4 == 1 && recycleBin)
                    {
                        // The person changes their mind, then Cancel: the next dialog starts afresh.
                        ((RadioButton)window.FindName("PearlOnlyOption")).IsChecked = true;
                        await WalkthroughUiTests.SettleAsync();
                        AssertOneTicked(window, dialog, $"opening {index + 1}, Pearl only chosen");
                        Assert.Equal(DuplicateRemovalMode.PearlTrashOnly, dialog.Mode);
                    }
                }
                finally
                {
                    // Cancel (or the window closed): the next group opens a new one.
                    window.Close();
                }
            }
        });

    [Fact]
    public void Switching_there_and_back_the_tick_and_the_mode_agree()
        => WalkthroughUiTests.RunUi(async () =>
        {
            var dialog = Dialog(1, recycleBin: true);
            var window = Show(dialog);
            try
            {
                var bin = (RadioButton)window.FindName("RecycleBinOption");
                var pearl = (RadioButton)window.FindName("PearlOnlyOption");
                foreach (var (option, mode) in new[] { (pearl, DuplicateRemovalMode.PearlTrashOnly), (bin, DuplicateRemovalMode.WindowsRecycleBin), (pearl, DuplicateRemovalMode.PearlTrashOnly), (bin, DuplicateRemovalMode.WindowsRecycleBin) })
                {
                    // As a click does it.
                    option.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    if (option.IsChecked != true)
                    {
                        option.IsChecked = true;
                    }

                    await WalkthroughUiTests.SettleAsync();
                    Assert.Equal(mode, dialog.Mode);
                    AssertOneTicked(window, dialog, $"switched to {mode}");
                }

                // From the model's side too.
                dialog.Mode = DuplicateRemovalMode.PearlTrashOnly;
                await WalkthroughUiTests.SettleAsync();
                AssertOneTicked(window, dialog, "set to Pearl only by the model");
            }
            finally
            {
                window.Close();
            }
        });

    private static void Press(DuplicateRemovalWindow window, Key key)
    {
        var target = (UIElement)Keyboard.FocusedElement;
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    [Fact]
    public void The_arrows_switch_between_the_two_options()
        => WalkthroughUiTests.RunUi(async () =>
        {
            var dialog = Dialog(1, recycleBin: true);
            var window = Show(dialog);
            try
            {
                window.Activate();
                var bin = (RadioButton)window.FindName("RecycleBinOption");
                var pearl = (RadioButton)window.FindName("PearlOnlyOption");
                Assert.True(bin.Focus());
                await WalkthroughUiTests.SettleAsync();
                foreach (var (key, mode, focused) in new[] { (Key.Down, DuplicateRemovalMode.PearlTrashOnly, pearl), (Key.Up, DuplicateRemovalMode.WindowsRecycleBin, bin), (Key.Down, DuplicateRemovalMode.PearlTrashOnly, pearl), (Key.Up, DuplicateRemovalMode.WindowsRecycleBin, bin) })
                {
                    Press(window, key);
                    await WalkthroughUiTests.SettleAsync();
                    Assert.Equal(mode, dialog.Mode);
                    Assert.True(focused.IsKeyboardFocused, $"after {key} the focus is on the chosen option");
                    AssertOneTicked(window, dialog, $"after {key}");
                }
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void Without_a_recycle_bin_the_arrows_stay_on_pearl_only()
        => WalkthroughUiTests.RunUi(async () =>
        {
            var dialog = Dialog(2, recycleBin: false);
            var window = Show(dialog);
            try
            {
                window.Activate();
                var pearl = (RadioButton)window.FindName("PearlOnlyOption");
                Assert.True(pearl.Focus());
                Press(window, Key.Up);
                await WalkthroughUiTests.SettleAsync();
                Assert.Equal(DuplicateRemovalMode.PearlTrashOnly, dialog.Mode);
                Assert.True(pearl.IsKeyboardFocused);
                AssertOneTicked(window, dialog, "Up without a Recycle Bin");
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void Without_a_recycle_bin_pearl_only_is_ticked_and_the_bin_cannot_be_chosen()
        => WalkthroughUiTests.RunUi(async () =>
        {
            var dialog = Dialog(2, recycleBin: false);
            var window = Show(dialog);
            try
            {
                await WalkthroughUiTests.SettleAsync();
                Assert.Equal(DuplicateRemovalMode.PearlTrashOnly, dialog.Mode);
                AssertOneTicked(window, dialog, "no Recycle Bin");
                Assert.True(((RadioButton)window.FindName("PearlOnlyOption")).IsChecked);
                Assert.False(((RadioButton)window.FindName("RecycleBinOption")).IsEnabled);
                dialog.Mode = DuplicateRemovalMode.WindowsRecycleBin;
                Assert.Equal(DuplicateRemovalMode.PearlTrashOnly, dialog.Mode);
            }
            finally
            {
                window.Close();
            }
        });

    [Fact]
    public void With_no_option_ticked_remove_waits()
        => WalkthroughUiTests.RunUi(async () =>
        {
            // Should the options ever show none ticked (as the owner saw): "Remove" does not go on until one is.
            var dialog = Dialog(3, recycleBin: true);
            var window = Show(dialog);
            try
            {
                await WalkthroughUiTests.SettleAsync();
                var remove = (Button)window.FindName("RemoveButton");
                Assert.True(remove.IsEnabled);
                ((RadioButton)window.FindName("RecycleBinOption")).IsChecked = false;
                ((RadioButton)window.FindName("PearlOnlyOption")).IsChecked = false;
                await WalkthroughUiTests.SettleAsync();
                Assert.False(remove.IsEnabled);
                ((RadioButton)window.FindName("PearlOnlyOption")).IsChecked = true;
                await WalkthroughUiTests.SettleAsync();
                Assert.True(remove.IsEnabled);
                Assert.Equal(DuplicateRemovalMode.PearlTrashOnly, dialog.Mode);
                AssertOneTicked(window, dialog, "ticked again");
            }
            finally
            {
                window.Close();
            }
        });

    /// <summary>T179's picture: the dialog, RU light, the Recycle Bin ticked.</summary>
    [Fact]
    [Trait("Category", "Slow")]
    public void Picture_of_the_dialog()
    {
        if (Environment.GetEnvironmentVariable("PEARL_T179_SHOTS") is not { Length: > 0 } folder)
        {
            return;
        }

        WalkthroughUiTests.RunUi(async () =>
        {
            Directory.CreateDirectory(folder);
            try
            {
                PearlLanguage.Apply(UiLanguage.Russian);
                var dialog = Dialog(0, recycleBin: true);
                var window = Show(dialog);
                try
                {
                    await WalkthroughUiTests.SettleAsync();
                    await Task.Delay(300);
                    await WalkthroughUiTests.SettleAsync();
                    BackupsPicturesT114Tests.Save(window, Path.Combine(folder, "duplicate-removal-ru-light.png"), 0, background: true);
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                PearlLanguage.Apply(UiLanguage.English);
            }
        });
    }
}
