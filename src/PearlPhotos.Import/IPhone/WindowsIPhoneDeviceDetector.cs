using System.Security.Cryptography;
using System.Text;
using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed class WindowsIPhoneDeviceDetector : IIPhoneDeviceDetector
{
    private readonly IWindowsPortableDeviceEnumerator enumerator;
    private readonly TimeProvider timeProvider;

    public WindowsIPhoneDeviceDetector(
        IWindowsPortableDeviceEnumerator? enumerator = null,
        TimeProvider? timeProvider = null)
    {
        this.enumerator = enumerator ?? new CompositeWindowsPortableDeviceEnumerator();
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<IPhoneDetectionResult> DetectAsync(CancellationToken cancellationToken = default)
    {
        var detectedAtUtc = timeProvider.GetUtcNow();
        var devices = await enumerator.ListPortableDevicesAsync(cancellationToken).ConfigureAwait(false);
        if (devices.Count == 0)
        {
            return IPhoneDetectionResult.NoDevices(detectedAtUtc);
        }

        var views = devices
            .Select(device => ToDeviceView(device, detectedAtUtc))
            .ToArray();
        var collapsedViews = CollapseDuplicateDeviceViews(views);

        var diagnostics = new List<string>
        {
            $"Detected {collapsedViews.Length} possible iPhone USB device(s).",
            "Access is not verified until a later media scan step."
        };
        if (views.Length != collapsedViews.Length)
        {
            diagnostics.Add($"Collapsed {views.Length - collapsedViews.Length} Apple USB support component(s) into the main iPhone device row.");
        }

        return new IPhoneDetectionResult(detectedAtUtc, collapsedViews, diagnostics);
    }

    private static IPhoneDeviceView ToDeviceView(WindowsPortableDeviceInfo device, DateTimeOffset detectedAtUtc)
    {
        var hash = ComputeStableHash(device.RawDeviceId);
        var status = IPhoneDeviceAccessStatus.Connected;
        return new IPhoneDeviceView(
            DeviceId: $"iphone-{hash[..12]}",
            DisplayName: string.IsNullOrWhiteSpace(device.DisplayName) ? "Apple iPhone" : device.DisplayName,
            Model: string.IsNullOrWhiteSpace(device.Model) ? null : device.Model,
            Manufacturer: string.IsNullOrWhiteSpace(device.Manufacturer) ? "Apple" : device.Manufacturer,
            BackendKind: device.BackendKind,
            AccessStatus: status,
            IsAccessible: false,
            IsLocked: null,
            IsTrusted: null,
            StableDeviceHash: hash,
            ConnectionId: $"redacted-{hash[..12]}",
            LastSeenAtUtc: detectedAtUtc,
            UserMessage: IPhoneDeviceStatusMessages.GetUserMessage(status),
            RecommendedAction: IPhoneDeviceStatusMessages.GetRecommendedAction(status));
    }

    public static string ComputeStableHash(string value)
    {
        var input = string.IsNullOrWhiteSpace(value) ? "unknown-iphone-device" : value.Trim();
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static IPhoneDeviceView[] CollapseDuplicateDeviceViews(IReadOnlyList<IPhoneDeviceView> views)
    {
        if (views.Count <= 1)
        {
            return views.ToArray();
        }

        var primaryViews = views
            .Where(view => !LooksLikeAppleSupportComponent(view))
            .ToArray();
        if (primaryViews.Length == 0)
        {
            primaryViews =
            [
                views.OrderByDescending(ScoreDeviceView).First()
            ];
        }

        return primaryViews
            .GroupBy(NormalizeDeviceGroupKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(ScoreDeviceView).First())
            .OrderBy(view => view.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string NormalizeDeviceGroupKey(IPhoneDeviceView view)
    {
        var stable = view.StableDeviceHash;
        if (!string.IsNullOrWhiteSpace(stable)
            && !LooksLikeAppleSupportComponent(view)
            && !IsGenericAppleIPhoneName(view.DisplayName))
        {
            return stable;
        }

        var display = NormalizeText($"{view.Manufacturer} {view.Model} {view.DisplayName}");
        return display.Contains("iphone", StringComparison.OrdinalIgnoreCase)
            ? "apple-iphone"
            : display;
    }

    private static int ScoreDeviceView(IPhoneDeviceView view)
    {
        var text = NormalizeText($"{view.DisplayName} {view.Model} {view.Manufacturer}");
        var score = 0;
        if (text.Contains("iphone", StringComparison.OrdinalIgnoreCase))
        {
            score += 20;
        }

        if (text.Contains("portable", StringComparison.OrdinalIgnoreCase)
            || text.Contains("mtp", StringComparison.OrdinalIgnoreCase)
            || text.Contains("ptp", StringComparison.OrdinalIgnoreCase))
        {
            score += 8;
        }

        if (LooksLikeAppleSupportComponent(view))
        {
            score -= 30;
        }

        return score;
    }

    private static bool LooksLikeAppleSupportComponent(IPhoneDeviceView view)
    {
        var text = NormalizeText($"{view.DisplayName} {view.Model} {view.Manufacturer} {view.ConnectionId}");
        return text.Contains("ethernet", StringComparison.OrdinalIgnoreCase)
               || text.Contains("composite", StringComparison.OrdinalIgnoreCase)
               || text.Contains("network", StringComparison.OrdinalIgnoreCase)
               || text.Contains("usb device", StringComparison.OrdinalIgnoreCase)
               || text.Contains("apple mobile device usb", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsGenericAppleIPhoneName(string displayName)
    {
        var normalized = NormalizeText(displayName);
        return normalized.Equals("Apple iPhone", StringComparison.OrdinalIgnoreCase)
               || normalized.Equals("iPhone", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeText(string value)
        => string.Join(
            ' ',
            value.Split(new[] { ' ', '\t', '\r', '\n', '_', '-', '\\', '/', '&' }, StringSplitOptions.RemoveEmptyEntries))
            .Trim();
}
