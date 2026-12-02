using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PearlPhotos.Core;

namespace PearlPhotos.Import;

public sealed class WindowsIPhoneMediaEnumerator : IWindowsIPhoneMediaEnumerator
{
    private const int ShellMyComputer = 17;
    private const int DefaultMaxDepth = 10;
    private const int DefaultMaxItems = 0;

    private readonly ISupportedMediaTypePolicy mediaTypePolicy;
    private readonly IWindowsIPhoneMediaEnumerator wpdEnumerator;
    private readonly bool useShellFallback;
    private readonly int maxDepth;
    private readonly int maxItems;

    public WindowsIPhoneMediaEnumerator(
        ISupportedMediaTypePolicy? mediaTypePolicy = null,
        int maxDepth = DefaultMaxDepth,
        int maxItems = DefaultMaxItems,
        IWindowsIPhoneMediaEnumerator? wpdEnumerator = null,
        bool useShellFallback = true)
    {
        this.mediaTypePolicy = mediaTypePolicy ?? new SupportedMediaTypePolicy();
        this.wpdEnumerator = wpdEnumerator ?? new WpdIPhoneMediaEnumerator(mediaTypePolicy: this.mediaTypePolicy, maxDepth: maxDepth, maxItems: maxItems);
        this.useShellFallback = useShellFallback;
        this.maxDepth = Math.Max(1, maxDepth);
        this.maxItems = Math.Max(0, maxItems);
    }

    public async Task<WindowsIPhoneMediaEnumerationResult> ListMediaObjectsAsync(
        IPhoneDeviceView device,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);

        if (!OperatingSystem.IsWindows())
        {
            return WindowsIPhoneMediaEnumerationResult.Unavailable(
                DiagnosticEventCodes.IPhoneWpdUnsupportedBackend,
                "iPhone media enumeration is only available on Windows.",
                "Run the scan on Windows with the iPhone connected over USB.",
                backendName: "Windows");
        }

        var wpdResult = await wpdEnumerator.ListMediaObjectsAsync(device, cancellationToken).ConfigureAwait(false);
        if (wpdResult.IsAvailable && wpdResult.Objects.Count > 0)
        {
            if (useShellFallback
                && maxItems == 0
                && string.Equals(wpdResult.ScanStatus, IPhoneMediaScanStatuses.Partial, StringComparison.Ordinal))
            {
                var shellComparisonResult = ListMediaObjectsOnWindows(device, cancellationToken);
                if (shellComparisonResult.IsAvailable && shellComparisonResult.Objects.Count > wpdResult.Objects.Count)
                {
                    return shellComparisonResult with
                    {
                        WarningCode = shellComparisonResult.WarningCode ?? DiagnosticEventCodes.IPhoneWpdEnumerationPartial,
                        WarningMessage = shellComparisonResult.WarningMessage
                            ?? $"WPD returned a partial result ({wpdResult.Objects.Count}); Shell/Explorer namespace returned {shellComparisonResult.Objects.Count}.",
                        RecommendedAction = shellComparisonResult.RecommendedAction
                            ?? "Pearl Photos used Shell enumeration because it exposed more Explorer-visible iPhone media than the limited WPD sample."
                    };
                }
            }

            return wpdResult;
        }

        if (!useShellFallback
            || (wpdResult.WarningCode is not null
                && !string.Equals(wpdResult.WarningCode, DiagnosticEventCodes.IPhoneWpdUnsupportedBackend, StringComparison.Ordinal)))
        {
            return wpdResult;
        }

        var shellResult = ListMediaObjectsOnWindows(device, cancellationToken);
        if (shellResult.IsAvailable && shellResult.Objects.Count > 0)
        {
            return shellResult;
        }

        if (wpdResult.WarningMessage?.Contains("bypassed", StringComparison.OrdinalIgnoreCase) == true)
        {
            return shellResult with
            {
                WarningMessage = $"{shellResult.WarningMessage ?? "Shell fallback did not expose the iPhone's photos."} WPD was intentionally bypassed for this Shell-only comparison.",
                RecommendedAction = shellResult.RecommendedAction
                    ?? "Unlock the iPhone, confirm Trust This Computer, and verify Windows Explorer shows its photos under Apple iPhone > Internal Storage."
            };
        }

        return wpdResult with
        {
            WarningMessage = $"{wpdResult.WarningMessage ?? "WPD did not return media."} Shell fallback also did not expose the iPhone's photos.",
            RecommendedAction = "Unlock the iPhone, confirm Trust This Computer, and verify Windows Explorer shows its photos under Apple iPhone > Internal Storage."
        };
    }

    [SupportedOSPlatform("windows")]
    private WindowsIPhoneMediaEnumerationResult ListMediaObjectsOnWindows(
        IPhoneDeviceView device,
        CancellationToken cancellationToken)
    {
        object? shell = null;
        object? rootFolder = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null)
            {
                return UnsupportedBackend();
            }

            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return UnsupportedBackend();
            }

            rootFolder = TryInvokeOptional(shell, "NameSpace", ShellMyComputer)
                         ?? TryInvokeOptional(shell, "NameSpace", "shell:MyComputerFolder");
            if (rootFolder is null)
            {
                return UnsupportedBackend();
            }

            var deviceRoots = FindDeviceRoots(rootFolder, device, cancellationToken);
            if (deviceRoots.Count == 0)
            {
                return WindowsIPhoneMediaEnumerationResult.Unavailable(
                    DiagnosticEventCodes.IPhoneWpdUnsupportedBackend,
                    "Windows did not expose iPhone media through the current Shell/WPD backend.",
                    "Unlock the iPhone, tap Trust This Computer if prompted, and confirm it appears under This PC in Windows.",
                    backendName: "Shell");
            }

            var objects = new List<WindowsIPhoneMediaObject>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var foldersVisited = 0;
            var depthLimitReached = false;
            foreach (var root in deviceRoots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TraverseFolderItem(root.Item, root.DisplayName, depth: 0, objects, visited, ref foldersVisited, ref depthLimitReached, cancellationToken);
                ReleaseIfComObject(root.Item);
                if (HasReachedLimit(objects.Count, maxItems))
                {
                    break;
                }
            }
            var hitItemLimit = HasReachedLimit(objects.Count, maxItems);
            var isPartial = hitItemLimit || depthLimitReached;
            var terminationReason = hitItemLimit
                ? IPhoneScanTerminationReasons.ExplicitItemLimit
                : depthLimitReached
                    ? IPhoneScanTerminationReasons.DepthLimit
                    : IPhoneScanTerminationReasons.Exhausted;

            if (objects.Count == 0)
            {
                return new WindowsIPhoneMediaEnumerationResult(
                    IsAvailable: true,
                    Objects: objects,
                    WarningCode: DiagnosticEventCodes.IPhoneWpdNoMediaFound,
                    WarningMessage: "No media files were found, or Windows did not expose this iPhone's photos.",
                    RecommendedAction: "Unlock the iPhone, tap Trust This Computer if prompted, and confirm Windows shows its photos under Internal Storage.",
                    BackendName: "Shell",
                    ScanStatus: isPartial ? IPhoneMediaScanStatuses.Partial : IPhoneMediaScanStatuses.Completed,
                    TraversalLimit: maxItems > 0 ? maxItems : null,
                    ObjectsVisited: objects.Count,
                    FoldersVisited: foldersVisited,
                    TerminationReason: terminationReason,
                    DepthLimit: maxDepth,
                    DepthLimitReached: depthLimitReached);
            }

            return new WindowsIPhoneMediaEnumerationResult(
                IsAvailable: true,
                Objects: objects,
                WarningCode: isPartial ? DiagnosticEventCodes.IPhoneWpdEnumerationPartial : null,
                WarningMessage: isPartial
                    ? hitItemLimit
                        ? $"Shell enumeration stopped after explicit media limit {maxItems}. Results are partial; rerun without --limit for full DCIM traversal."
                        : $"Shell enumeration reached depth limit {maxDepth}. Results are partial."
                    : null,
                RecommendedAction: isPartial
                    ? "Run a fresh scan without --limit, or use --timeout-seconds 180 if the iPhone has a large DCIM tree."
                    : null,
                BackendName: "Shell",
                ScanStatus: isPartial ? IPhoneMediaScanStatuses.Partial : IPhoneMediaScanStatuses.Completed,
                TraversalLimit: maxItems > 0 ? maxItems : null,
                ObjectsVisited: objects.Count,
                FoldersVisited: foldersVisited,
                TerminationReason: terminationReason,
                DepthLimit: maxDepth,
                DepthLimitReached: depthLimitReached);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            return AccessDenied();
        }
        catch (COMException ex) when (IsAccessDenied(ex))
        {
            return AccessDenied();
        }
        catch (COMException ex) when (IsDeviceDisconnected(ex))
        {
            return WindowsIPhoneMediaEnumerationResult.Unavailable(
                DiagnosticEventCodes.IPhoneWpdDeviceDisconnected,
                "The iPhone disconnected during the read-only scan. No files were copied.",
                "Reconnect the iPhone, keep it unlocked, and try the scan again.",
                backendName: "Shell");
        }
        catch (COMException ex) when (IsMemberNotFound(ex))
        {
            return WindowsIPhoneMediaEnumerationResult.Unavailable(
                DiagnosticEventCodes.IPhoneWpdUnsupportedBackend,
                "Windows exposed the iPhone, but this Shell view did not let Pearl list its folders.",
                "Unlock the iPhone, tap Trust This Computer if prompted, and confirm Windows shows its photos under This PC > Apple iPhone > Internal Storage.",
                backendName: "Shell");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TargetInvocationException)
        {
            return WindowsIPhoneMediaEnumerationResult.Unavailable(
                DiagnosticEventCodes.IPhoneWpdEnumerationFailed,
                $"Windows iPhone media enumeration failed: {ex.GetBaseException().Message}",
                "Retry the scan. If it fails again, open Diagnostics for the local error.",
                backendName: "Shell");
        }
        finally
        {
            ReleaseIfComObject(rootFolder);
            ReleaseIfComObject(shell);
        }
    }

    [SupportedOSPlatform("windows")]
    private IReadOnlyList<ShellDeviceRoot> FindDeviceRoots(
        object rootFolder,
        IPhoneDeviceView device,
        CancellationToken cancellationToken)
    {
        var roots = new List<ShellDeviceRoot>();
        var items = TryInvoke(rootFolder, "Items");
        if (items is null)
        {
            return roots;
        }

        try
        {
            var count = ToInt32(TryGetProperty(items, "Count")) ?? 0;
            for (var index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = TryGetShellItem(items, index);
                if (item is null)
                {
                    continue;
                }

                var displayName = GetString(item, "Name") ?? string.Empty;
                if (LooksLikeRequestedIPhone(item, displayName, device))
                {
                    roots.Add(new ShellDeviceRoot(item, string.IsNullOrWhiteSpace(displayName) ? device.DisplayName : displayName));
                }
                else
                {
                    ReleaseIfComObject(item);
                }
            }
        }
        finally
        {
            ReleaseIfComObject(items);
        }

        return roots;
    }

    [SupportedOSPlatform("windows")]
    private void TraverseFolderItem(
        object folderItem,
        string logicalPath,
        int depth,
        List<WindowsIPhoneMediaObject> objects,
        HashSet<string> visited,
        ref int foldersVisited,
        ref bool depthLimitReached,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (depth > maxDepth)
        {
            depthLimitReached = true;
            return;
        }

        if (HasReachedLimit(objects.Count, maxItems))
        {
            return;
        }

        var key = GetString(folderItem, "Path") ?? logicalPath;
        if (!visited.Add(key))
        {
            return;
        }

        if (!GetBool(folderItem, "IsFolder"))
        {
            var mediaObject = TryCreateMediaObject(folderItem, logicalPath, ParentOf(logicalPath));
            if (mediaObject is not null)
            {
                objects.Add(mediaObject);
            }

            return;
        }

        foldersVisited++;
        // FolderItem.GetFolder is a property. Called as a method it fails with "member not found", which every Shell
        // count so far ended on and blamed on DCIM (T72, iPhone XS).
        var folder = TryGetProperty(folderItem, "GetFolder") ?? TryInvokeOptional(folderItem, "GetFolder");
        if (folder is null)
        {
            return;
        }

        object? items = null;
        try
        {
            items = TryInvoke(folder, "Items");
            if (items is null)
            {
                return;
            }

            var count = ToInt32(TryGetProperty(items, "Count")) ?? 0;
            for (var index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (HasReachedLimit(objects.Count, maxItems))
                {
                    break;
                }

                var child = TryGetShellItem(items, index);
                if (child is null)
                {
                    continue;
                }

                try
                {
                    var name = GetString(child, "Name") ?? $"item-{index}";
                    var childPath = string.IsNullOrWhiteSpace(logicalPath)
                        ? name
                        : $"{logicalPath}/{name}";
                    TraverseFolderItem(child, childPath, depth + 1, objects, visited, ref foldersVisited, ref depthLimitReached, cancellationToken);
                }
                finally
                {
                    ReleaseIfComObject(child);
                }
            }
        }
        finally
        {
            ReleaseIfComObject(items);
            ReleaseIfComObject(folder);
        }
    }

    [SupportedOSPlatform("windows")]
    private WindowsIPhoneMediaObject? TryCreateMediaObject(
        object item,
        string logicalPath,
        string? parentPath)
    {
        var name = GetString(item, "Name");
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var extension = mediaTypePolicy.NormalizeExtension(name);
        if (string.IsNullOrWhiteSpace(extension))
        {
            return null;
        }

        var sourcePath = GetString(item, "Path") ?? logicalPath;
        var objectId = string.IsNullOrWhiteSpace(sourcePath) ? logicalPath : sourcePath;
        var size = GetInt64Extended(item, "System.Size");
        var created = GetDateExtended(item, "System.DateCreated");
        var modified = GetDateExtended(item, "System.DateModified");
        var width = GetInt32Extended(item, "System.Image.HorizontalSize");
        var height = GetInt32Extended(item, "System.Image.VerticalSize");
        var durationMs = GetDurationMsExtended(item, "System.Media.Duration");

        return new WindowsIPhoneMediaObject(
            ObjectId: objectId,
            Name: name,
            SourcePath: string.IsNullOrWhiteSpace(logicalPath) ? sourcePath : logicalPath,
            ParentPath: parentPath,
            FileSize: size,
            CreatedAtUtc: created,
            ModifiedAtUtc: modified,
            Width: width,
            Height: height,
            DurationMs: durationMs);
    }

    /// <summary>
    /// T74 (x-speed, 3): a file the Shell lists counts as a photo or video by the rule the WPD count uses
    /// (<c>WpdIPhoneMediaEnumerator.IsMediaCandidate</c>, without WPD's content types, which the Shell doesn't give):
    /// a supported extension, or any file in DCIM. Before, the count comparison put every Shell file, the .AAE edit
    /// files too, beside WPD's photos and videos (1029 against 997 on the iPhone X).
    /// </summary>
    public static bool IsMediaCandidate(WindowsIPhoneMediaObject item, ISupportedMediaTypePolicy mediaTypePolicy)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(mediaTypePolicy);
        return mediaTypePolicy.IsSupported(mediaTypePolicy.NormalizeExtension(item.Name))
               || (!string.IsNullOrWhiteSpace(Path.GetExtension(item.Name))
                   && item.SourcePath?.Contains("DCIM", StringComparison.OrdinalIgnoreCase) == true);
    }

    [SupportedOSPlatform("windows")]
    private static bool LooksLikeRequestedIPhone(object item, string displayName, IPhoneDeviceView device)
    {
        var text = string.Join(
            " ",
            displayName,
            GetString(item, "Path") ?? string.Empty,
            GetExtendedString(item, "System.ItemTypeText") ?? string.Empty,
            GetExtendedString(item, "System.Devices.Manufacturer") ?? string.Empty,
            GetExtendedString(item, "System.Devices.ModelName") ?? string.Empty);

        if (text.Contains("iPhone", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (text.Contains("Apple", StringComparison.OrdinalIgnoreCase)
            && (text.Contains("Portable", StringComparison.OrdinalIgnoreCase)
                || text.Contains("WPD", StringComparison.OrdinalIgnoreCase)
                || text.Contains("MTP", StringComparison.OrdinalIgnoreCase)
                || text.Contains("PTP", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(device.DisplayName)
               && displayName.Contains(device.DisplayName, StringComparison.OrdinalIgnoreCase);
    }

    [SupportedOSPlatform("windows")]
    private static object? TryGetShellItem(object items, int index)
        => TryInvokeOptional(items, "Item", index)
           ?? TryInvokeOptional(items, "Item", index + 1);

    private static WindowsIPhoneMediaEnumerationResult UnsupportedBackend()
        => WindowsIPhoneMediaEnumerationResult.Unavailable(
            DiagnosticEventCodes.IPhoneWpdUnsupportedBackend,
            "Windows did not expose the Shell/WPD media enumeration backend.",
            "Confirm the iPhone appears under This PC in Windows, then try again.",
            backendName: "Shell");

    private static WindowsIPhoneMediaEnumerationResult AccessDenied()
        => WindowsIPhoneMediaEnumerationResult.Unavailable(
            DiagnosticEventCodes.IPhoneWpdAccessDenied,
            "Windows denied access to iPhone media.",
            "Unlock the iPhone and tap Trust This Computer if prompted, then retry the scan.",
            backendName: "Shell");

    private static bool IsAccessDenied(COMException ex)
        => unchecked((uint)ex.HResult) is 0x80070005 or 0x80004005;

    private static bool IsDeviceDisconnected(COMException ex)
        => unchecked((uint)ex.HResult) is 0x8007001F or 0x8007048F or 0x80070490;

    private static bool IsMemberNotFound(COMException ex)
        => unchecked((uint)ex.HResult) == 0x80020003;

    private static string? ParentOf(string logicalPath)
    {
        var index = logicalPath.LastIndexOf('/');
        return index <= 0 ? null : logicalPath[..index];
    }

    private static bool HasReachedLimit(int count, int maxItems)
        => maxItems > 0 && count >= maxItems;

    [SupportedOSPlatform("windows")]
    private static string? GetExtendedString(object item, string propertyName)
        => TryInvokeOptional(item, "ExtendedProperty", propertyName)?.ToString();

    [SupportedOSPlatform("windows")]
    private static long? GetInt64Extended(object item, string propertyName)
    {
        var value = TryInvokeOptional(item, "ExtendedProperty", propertyName);
        if (value is null)
        {
            return null;
        }

        try
        {
            return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int? GetInt32Extended(object item, string propertyName)
    {
        var value = TryInvokeOptional(item, "ExtendedProperty", propertyName);
        if (value is null)
        {
            return null;
        }

        try
        {
            return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static long? GetDurationMsExtended(object item, string propertyName)
    {
        var duration100Ns = GetInt64Extended(item, propertyName);
        return duration100Ns is null ? null : duration100Ns.Value / 10_000;
    }

    [SupportedOSPlatform("windows")]
    private static DateTimeOffset? GetDateExtended(object item, string propertyName)
    {
        var value = TryInvokeOptional(item, "ExtendedProperty", propertyName);
        if (value is null)
        {
            return null;
        }

        if (value is DateTime dateTime)
        {
            var local = DateTime.SpecifyKind(dateTime, DateTimeKind.Local);
            return new DateTimeOffset(local).ToUniversalTime();
        }

        if (DateTimeOffset.TryParse(value.ToString(), out var parsed))
        {
            return parsed.ToUniversalTime();
        }

        return null;
    }

    [SupportedOSPlatform("windows")]
    private static string? GetString(object target, string propertyName)
        => TryGetProperty(target, propertyName)?.ToString();

    [SupportedOSPlatform("windows")]
    private static bool GetBool(object target, string propertyName)
    {
        var value = TryGetProperty(target, propertyName);
        return value is bool boolValue && boolValue;
    }

    private static int? ToInt32(object? value)
    {
        if (value is null)
        {
            return null;
        }

        try
        {
            return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static object? TryGetProperty(object target, string propertyName)
    {
        try
        {
            return target.GetType().InvokeMember(
                propertyName,
                BindingFlags.GetProperty,
                binder: null,
                target,
                args: null,
                culture: System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (COMException ex) when (IsMemberNotFound(ex))
        {
            return null;
        }
        catch (Exception ex) when (ex is MissingMethodException or COMException or TargetInvocationException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static object? TryInvoke(object target, string methodName, params object?[] args)
    {
        try
        {
            return target.GetType().InvokeMember(
                methodName,
                BindingFlags.InvokeMethod,
                binder: null,
                target,
                args,
                culture: System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is COMException inner && IsMemberNotFound(inner))
        {
            return null;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            return null;
        }
        catch (COMException ex) when (IsMemberNotFound(ex))
        {
            return null;
        }
        catch (Exception ex) when (ex is MissingMethodException or ArgumentException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static object? TryInvokeOptional(object target, string methodName, params object?[] args)
    {
        try
        {
            return TryInvoke(target, methodName, args);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReleaseIfComObject(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            try
            {
                Marshal.FinalReleaseComObject(value);
            }
            catch (ArgumentException)
            {
                // Best-effort cleanup only.
            }
        }
    }

    private sealed record ShellDeviceRoot(object Item, string DisplayName);
}
