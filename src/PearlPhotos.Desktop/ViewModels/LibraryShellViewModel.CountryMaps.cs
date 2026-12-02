using System.Net.Http;
using System.Windows.Input;
using PearlPhotos.Desktop.Places.CountryMaps;

namespace PearlPhotos.Desktop;

/// <summary>
/// T203 (D54, D56): detailed country maps for "Places". They live beside the open library (its Maps folder), so each
/// library has its own; downloads go on only for the library open and only what the person asked for.
/// <para>
/// <see cref="OpenCountryMapsCommand"/> opens the "Detailed maps" window: the button on the Places page (T201) binds to it.
/// </para>
/// </summary>
public sealed partial class LibraryShellViewModel
{
    private static readonly Lazy<CountryMapCatalog> ShippedCountryMaps = new(CountryMapCatalog.LoadDefault);
    private CountryMapDownloads? countryMaps;
    private ICommand? openCountryMapsCommand;

    /// <summary>Tests: another list of countries, and a pretend GitHub, instead of the shipped list and the internet.</summary>
    internal CountryMapCatalog? CountryMapCatalogOverride { get; set; }

    internal HttpMessageHandler? CountryMapHandlerOverride { get; set; }

    /// <summary>Shows the "Detailed maps" window (tests replace it); the default is Pearl's own window over this one.</summary>
    public Action<CountryMapsViewModel>? ShowCountryMaps { get; set; }

    /// <summary>The country maps of the open library (null without one).</summary>
    public CountryMapDownloads? CountryMaps
    {
        get
        {
            if (CurrentLibraryPath is not { Length: > 0 } root)
            {
                return null;
            }

            if (countryMaps is null || !string.Equals(System.IO.Path.GetDirectoryName(countryMaps.Folder), root, StringComparison.OrdinalIgnoreCase))
            {
                var old = countryMaps;
                countryMaps = new CountryMapDownloads(root, CountryMapCatalogOverride ?? ShippedCountryMaps.Value, CountryMapHandlerOverride);
                _ = DisposeCountryMapsAsync(old);
            }

            return countryMaps;
        }
    }

    /// <summary>"Detailed maps" (the Places page's button, T201); nothing happens without an open library.</summary>
    public ICommand OpenCountryMapsCommand => openCountryMapsCommand ??= new RelayCommand(OpenCountryMaps);

    private void OpenCountryMaps()
    {
        if (CountryMaps is not { } maps)
        {
            return;
        }

        var dialog = new CountryMapsViewModel(maps, action => PostToUi(action));
        try
        {
            (ShowCountryMaps ?? Views.CountryMapsWindow.ShowOver)(dialog);
        }
        finally
        {
            dialog.Dispose();
        }
    }

    /// <summary>The library opened with background work on: the downloads asked for before (and not paused) go on.</summary>
    private void ResumeCountryMaps() => CountryMaps?.ResumeAsked();

    private async Task CloseCountryMapsAsync()
    {
        var old = countryMaps;
        countryMaps = null;
        await DisposeCountryMapsAsync(old).ConfigureAwait(true);
    }

    private static async Task DisposeCountryMapsAsync(CountryMapDownloads? maps)
    {
        if (maps is null)
        {
            return;
        }

        try
        {
            await maps.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlPhotos.Core.PearlLog.Warning("places", "The country map downloads did not close cleanly.", ex);
        }
    }
}
