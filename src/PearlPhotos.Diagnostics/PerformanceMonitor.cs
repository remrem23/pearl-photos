using System.Collections.Concurrent;
using System.Diagnostics;
using PearlPhotos.Core;

namespace PearlPhotos.Diagnostics;

public sealed class PerformanceMonitor : IPerformanceMonitor
{
    private const int MaxRecentSamples = 200;

    private readonly IDiagnosticEventWriter diagnosticWriter;
    private readonly ConcurrentQueue<PerformanceSample> samples = new();

    public PerformanceMonitor(IDiagnosticEventWriter diagnosticWriter)
    {
        this.diagnosticWriter = diagnosticWriter ?? throw new ArgumentNullException(nameof(diagnosticWriter));
    }

    public IReadOnlyList<PerformanceSample> RecentSamples => samples.ToArray();

    public IDisposable Measure(string operationName, string? module = null, string? operationId = null)
    {
        if (string.IsNullOrWhiteSpace(operationName))
        {
            throw new ArgumentException("Operation name cannot be empty.", nameof(operationName));
        }

        return new Scope(this, operationName.Trim(), module, operationId);
    }

    private void Complete(string operationName, string? module, string? operationId, long durationMs)
    {
        var budget = PerformanceBudgets.Get(operationName);
        var exceededWarning = durationMs >= budget.WarningMs;
        var sample = new PerformanceSample(
            OperationName: operationName,
            Module: module,
            OperationId: operationId,
            DurationMs: durationMs,
            CompletedAtUtc: DateTimeOffset.UtcNow,
            ExceededWarning: exceededWarning);

        samples.Enqueue(sample);
        while (samples.Count > MaxRecentSamples && samples.TryDequeue(out _))
        {
        }

        if (!exceededWarning)
        {
            return;
        }

        var eventCode = operationName switch
        {
            "CatalogQuery" => DiagnosticEventCodes.CatalogQuerySlow,
            "SearchQuery" => DiagnosticEventCodes.SearchQuerySlow,
            "ThumbnailJob" => DiagnosticEventCodes.ThumbnailJobSlow,
            "ImportScan" => DiagnosticEventCodes.ImportScanSlow,
            "ViewerOpen" => DiagnosticEventCodes.ViewerOpenSlow,
            _ => DiagnosticEventCodes.PerformanceSlowOperation
        };

        var message = $"{operationName} took {durationMs} ms; warning budget is {budget.WarningMs} ms. {budget.Notes}";
        diagnosticWriter.WarningAsync(
                module ?? DiagnosticModules.Performance,
                eventCode,
                message,
                operationId: operationId)
            .GetAwaiter()
            .GetResult();
    }

    private sealed class Scope : IDisposable
    {
        private readonly PerformanceMonitor owner;
        private readonly string operationName;
        private readonly string? module;
        private readonly string? operationId;
        private readonly Stopwatch stopwatch = Stopwatch.StartNew();
        private bool disposed;

        public Scope(PerformanceMonitor owner, string operationName, string? module, string? operationId)
        {
            this.owner = owner;
            this.operationName = operationName;
            this.module = module;
            this.operationId = operationId;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            stopwatch.Stop();
            owner.Complete(operationName, module, operationId, stopwatch.ElapsedMilliseconds);
        }
    }
}
