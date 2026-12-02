using PearlPhotos.Desktop;

namespace PearlPhotos.Tests;

/// <summary>The test confirmations' view of a Pearl dialog (T66): its sentence and its lines as one text, as it reads.</summary>
internal static class TestConfirmation
{
    public static string Text(string message, IReadOnlyList<ConfirmationLine>? lines)
        => string.Join("\n", new[] { message }.Where(text => text.Length > 0).Concat((lines ?? []).Select(line => line.Text)));
}
