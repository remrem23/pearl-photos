using System.Diagnostics;

namespace PearlPhotos.Media;

public sealed class ExifToolRunner : IExifToolRunner
{
    private readonly ExifToolOptions options;

    public ExifToolRunner(ExifToolOptions? options = null)
    {
        this.options = options ?? new ExifToolOptions();
    }

    public static bool TryResolveExecutablePath(ExifToolOptions? options, out string executablePath)
    {
        var resolvedOptions = options ?? new ExifToolOptions();
        executablePath = string.Empty;
        if (!resolvedOptions.Enabled)
        {
            return false;
        }

        if (IsExecutableFile(resolvedOptions.ExecutablePath))
        {
            executablePath = Path.GetFullPath(resolvedOptions.ExecutablePath!);
            return true;
        }

        var environmentPath = Environment.GetEnvironmentVariable(ExifToolOptions.EnvironmentVariableName);
        if (IsExecutableFile(environmentPath))
        {
            executablePath = Path.GetFullPath(environmentPath!);
            return true;
        }

        foreach (var candidate in EnumeratePathCandidates())
        {
            if (IsExecutableFile(candidate))
            {
                executablePath = candidate;
                return true;
            }
        }

        return false;
    }

    public async Task<string> ReadJsonAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("File path cannot be empty.", nameof(filePath));
        }

        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("Metadata source file was not found.", filePath);
        }

        if (!TryResolveExecutablePath(options, out var executablePath))
        {
            throw new ExifToolNotFoundException("ExifTool executable was not found. Set PEARL_EXIFTOOL_PATH or pass --exiftool <path>.");
        }

        var timeoutSeconds = options.TimeoutSeconds <= 0 ? 30 : options.TimeoutSeconds;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        process.StartInfo.ArgumentList.Add("-json");
        process.StartInfo.ArgumentList.Add("-n");
        process.StartInfo.ArgumentList.Add(filePath);

        try
        {
            process.Start();
            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            if (process.ExitCode != 0)
            {
                throw new ExifToolFailedException(string.IsNullOrWhiteSpace(stderr)
                    ? $"ExifTool failed with exit code {process.ExitCode}."
                    : stderr.Trim());
            }

            return stdout;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new ExifToolTimedOutException($"ExifTool timed out after {timeoutSeconds} seconds.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new ExifToolNotFoundException($"ExifTool could not be started: {ex.Message}");
        }
    }

    private static IEnumerable<string> EnumeratePathCandidates()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            yield break;
        }

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string fullDirectory;
            try
            {
                fullDirectory = Path.GetFullPath(directory.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            yield return Path.Combine(fullDirectory, "exiftool.exe");
            yield return Path.Combine(fullDirectory, "exiftool");
        }
    }

    private static bool IsExecutableFile(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        try
        {
            return File.Exists(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }
}

