using PearlPhotos.App;
using PearlPhotos.Core;
using PearlPhotos.Diagnostics;
using PearlPhotos.Import;
using PearlPhotos.Storage;

namespace PearlPhotos.Tests;

public sealed class IPhoneDetectionTests
{
    [Fact]
    public void No_device_result_has_clean_empty_state()
    {
        var detectedAt = DateTimeOffset.UtcNow;

        var result = IPhoneDetectionResult.NoDevices(detectedAt);

        Assert.Equal(detectedAt, result.DetectedAtUtc);
        Assert.Equal(0, result.DeviceCount);
        Assert.Equal(0, result.AccessibleCount);
        Assert.Contains("No iPhone detected", result.Diagnostics[0]);
        Assert.Contains("Connect your iPhone", IPhoneDeviceStatusMessages.GetUserMessage(IPhoneDeviceAccessStatus.NotConnected));
    }

    [Theory]
    [InlineData(IPhoneDeviceAccessStatus.Accessible, "ready for import")]
    [InlineData(IPhoneDeviceAccessStatus.Locked, "is locked or hasn't trusted this computer")]
    [InlineData(IPhoneDeviceAccessStatus.NotTrusted, "Trust This Computer")]
    [InlineData(IPhoneDeviceAccessStatus.Connected, "iPhone detected")]
    public void Access_status_messages_are_user_readable(IPhoneDeviceAccessStatus status, string expected)
    {
        Assert.Contains(expected, IPhoneDeviceStatusMessages.GetUserMessage(status), StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(IPhoneDeviceStatusMessages.GetRecommendedAction(status)));
    }

    [Fact]
    public async Task Fake_enumerator_maps_connected_iphone_without_exposing_raw_id()
    {
        var rawId = @"USB\VID_05AC&PID_12A8\00008030PRIVATE";
        var detector = new WindowsIPhoneDeviceDetector(new FakeWindowsPortableDeviceEnumerator(
            [
                new WindowsPortableDeviceInfo(
                    RawDeviceId: rawId,
                    DisplayName: "Anna's iPhone",
                    BackendKind: DeviceImportBackendKind.Wpd,
                    Model: "iPhone",
                    Manufacturer: "Apple",
                    ConnectionId: rawId)
            ]));

        var result = await detector.DetectAsync();

        var device = Assert.Single(result.Devices);
        Assert.Equal(1, result.DeviceCount);
        Assert.Equal("Anna's iPhone", device.DisplayName);
        Assert.Equal(DeviceImportBackendKind.Wpd, device.BackendKind);
        Assert.Equal(IPhoneDeviceAccessStatus.Connected, device.AccessStatus);
        Assert.False(device.IsAccessible);
        Assert.DoesNotContain("PRIVATE", device.DeviceId, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PRIVATE", device.ConnectionId, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(device.StableDeviceHash);
        Assert.Equal(64, device.StableDeviceHash!.Length);
    }

    [Fact]
    public async Task Windows_detector_does_not_throw_without_real_iphone_requirement()
    {
        var detector = new WindowsIPhoneDeviceDetector();

        var result = await detector.DetectAsync();

        Assert.True(result.DeviceCount >= 0);
        Assert.True(result.AccessibleCount >= 0);
    }

    [Fact]
    public async Task Windows_detector_collapses_apple_usb_support_components()
    {
        var detector = new WindowsIPhoneDeviceDetector(new FakeWindowsPortableDeviceEnumerator(
            [
                new WindowsPortableDeviceInfo(
                    RawDeviceId: @"USB\VID_05AC&PID_12A8\iphone-main",
                    DisplayName: "Apple iPhone",
                    BackendKind: DeviceImportBackendKind.Wpd,
                    Model: "iPhone",
                    Manufacturer: "Apple"),
                new WindowsPortableDeviceInfo(
                    RawDeviceId: @"USB\VID_05AC&PID_12A8\composite",
                    DisplayName: "Apple Mobile Device USB Composite Device",
                    BackendKind: DeviceImportBackendKind.Wpd,
                    Model: "USB Composite Device",
                    Manufacturer: "Apple"),
                new WindowsPortableDeviceInfo(
                    RawDeviceId: @"USB\VID_05AC&PID_12A8\ethernet",
                    DisplayName: "Apple Mobile Device Ethernet",
                    BackendKind: DeviceImportBackendKind.Wpd,
                    Model: "Ethernet",
                    Manufacturer: "Apple")
            ]));

        var result = await detector.DetectAsync();

        var device = Assert.Single(result.Devices);
        Assert.Equal("Apple iPhone", device.DisplayName);
        Assert.Contains(result.Diagnostics, item => item.Contains("Collapsed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Diagnostics_reporter_writes_no_device_and_detected_events()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var writer = new DiagnosticEventWriter(new DiagnosticEventRepository(paths).AddAsync);
            await IPhoneDetectionDiagnosticReporter.WriteStartedAsync(writer);
            await IPhoneDetectionDiagnosticReporter.WriteResultAsync(writer, IPhoneDetectionResult.NoDevices(DateTimeOffset.UtcNow));

            var detected = new IPhoneDetectionResult(
                DateTimeOffset.UtcNow,
                [
                    new IPhoneDeviceView(
                        DeviceId: "iphone-redacted",
                        DisplayName: "Test iPhone",
                        BackendKind: DeviceImportBackendKind.Wpd,
                        AccessStatus: IPhoneDeviceAccessStatus.Accessible,
                        IsAccessible: true,
                        LastSeenAtUtc: DateTimeOffset.UtcNow,
                        UserMessage: IPhoneDeviceStatusMessages.GetUserMessage(IPhoneDeviceAccessStatus.Accessible),
                        RecommendedAction: IPhoneDeviceStatusMessages.GetRecommendedAction(IPhoneDeviceAccessStatus.Accessible),
                        StableDeviceHash: "abcdef1234567890")
                ],
                []);
            await IPhoneDetectionDiagnosticReporter.WriteResultAsync(writer, detected);

            var events = await new DiagnosticService().ListRecentAsync(paths, 20);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneDetectionStarted);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneNotDetected);
            Assert.Contains(events, item => item.EventCode == DiagnosticEventCodes.IPhoneAccessible);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    [Trait("Category", "Hardware")]
    [Trait("Category", "RealIPhone")]
    public async Task Cli_detect_iphones_exits_zero_without_real_device()
    {
        var root = TestLibraryFactory.CreateTempLibraryPath();
        try
        {
            var result = await CaptureConsoleAsync(() => Program.Main(["--detect-iphones", root]));

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("iPhone detection completed:", result.StandardOutput);
            Assert.Contains("Device count:", result.StandardOutput);
            Assert.True(
                result.StandardOutput.Contains("No iPhone detected", StringComparison.OrdinalIgnoreCase)
                || result.StandardOutput.Contains("Device:", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(root);
        }
    }

    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> CaptureConsoleAsync(Func<Task<int>> action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var standardOutput = new StringWriter();
        using var standardError = new StringWriter();

        try
        {
            Console.SetOut(standardOutput);
            Console.SetError(standardError);
            var exitCode = await action();
            return (exitCode, standardOutput.ToString(), standardError.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed class FakeWindowsPortableDeviceEnumerator : IWindowsPortableDeviceEnumerator
    {
        private readonly IReadOnlyList<WindowsPortableDeviceInfo> devices;

        public FakeWindowsPortableDeviceEnumerator(IReadOnlyList<WindowsPortableDeviceInfo> devices)
        {
            this.devices = devices;
        }

        public Task<IReadOnlyList<WindowsPortableDeviceInfo>> ListPortableDevicesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(devices);
    }
}
