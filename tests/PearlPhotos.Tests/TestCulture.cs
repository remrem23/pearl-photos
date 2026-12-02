using System.Runtime.CompilerServices;
using PearlPhotos.Core.Localization;

namespace PearlPhotos.Tests;

/// <summary>
/// The tests read Pearl in English (T86): the one setting for the whole test assembly, whatever language Windows speaks.
/// A test that checks Russian applies it and puts English back.
/// </summary>
internal static class TestCulture
{
    [ModuleInitializer]
    internal static void UseEnglish() => PearlLanguage.Apply(UiLanguage.English);
}
