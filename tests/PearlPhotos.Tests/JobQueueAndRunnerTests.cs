using PearlPhotos.Core;
using PearlPhotos.Storage;
using PearlPhotos.Workers;

namespace PearlPhotos.Tests;

public sealed class JobQueueAndRunnerTests
{
    [Fact]
    public async Task JobQueue_enqueues_pending_job_and_sets_missing_values()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var queue = new JobQueue(paths);

            await queue.EnqueueAsync(new Job(
                Id: string.Empty,
                JobType: JobTypes.PairLivePhoto,
                Status: JobStatus.Completed,
                CreatedAtUtc: default,
                UpdatedAtUtc: default));

            var pending = await queue.GetPendingAsync();

            Assert.Single(pending);
            Assert.False(string.IsNullOrWhiteSpace(pending[0].Id));
            Assert.Equal(JobStatus.Pending, pending[0].Status);
            Assert.NotEqual(default, pending[0].CreatedAtUtc);
            Assert.NotEqual(default, pending[0].UpdatedAtUtc);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task JobQueue_rejects_empty_job_type()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var queue = new JobQueue(paths);

            await Assert.ThrowsAsync<ArgumentException>(() => queue.EnqueueAsync(new Job(
                Id: "bad",
                JobType: string.Empty,
                Status: JobStatus.Pending,
                CreatedAtUtc: DateTimeOffset.UtcNow,
                UpdatedAtUtc: DateTimeOffset.UtcNow)));
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task JobRunner_marks_successful_job_completed()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new JobRepository(paths);
            var job = CreateJob("stub-success", JobTypes.PairLivePhoto);
            await repository.AddAsync(job);
            var runner = new JobRunner(paths, [new CompletingJobHandler(JobTypes.PairLivePhoto)]);

            var processed = await runner.RunPendingAsync();
            var stored = await repository.GetByIdAsync(job.Id);

            Assert.Equal(1, processed);
            Assert.Equal(JobStatus.Completed, stored?.Status);
            Assert.Equal(0, stored?.AttemptCount);
            Assert.Null(stored?.LastError);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task JobRunner_marks_job_failed_when_no_handler_exists()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new JobRepository(paths);
            var job = CreateJob("no-handler", JobTypes.ExtractMetadata);
            await repository.AddAsync(job);
            var runner = new JobRunner(paths, [new CompletingJobHandler(JobTypes.PairLivePhoto)]);

            var processed = await runner.RunPendingAsync();
            var stored = await repository.GetByIdAsync(job.Id);

            Assert.Equal(1, processed);
            Assert.Equal(JobStatus.Failed, stored?.Status);
            Assert.Equal(1, stored?.AttemptCount);
            Assert.Contains("No job handler", stored?.LastError);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task JobRunner_can_skip_unhandled_jobs_for_optional_external_handlers()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new JobRepository(paths);
            var job = CreateJob("optional-handler", JobTypes.ExtractMetadata);
            await repository.AddAsync(job);
            var runner = new JobRunner(
                paths,
                [new CompletingJobHandler(JobTypes.PairLivePhoto)],
                skipUnhandledJobs: true);

            var processed = await runner.RunPendingAsync();
            var stored = await repository.GetByIdAsync(job.Id);

            Assert.Equal(0, processed);
            Assert.Equal(JobStatus.Pending, stored?.Status);
            Assert.Equal(0, stored?.AttemptCount);
            Assert.Null(stored?.LastError);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task JobRunner_skip_unhandled_jobs_does_not_block_handled_jobs_behind_metadata()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new JobRepository(paths);
            await repository.AddAsync(CreateJob("metadata-high", JobTypes.ExtractMetadata, priority: 20));
            await repository.AddAsync(CreateJob("pair-low", JobTypes.PairLivePhoto, priority: 10));
            var runner = new JobRunner(
                paths,
                [new CompletingJobHandler(JobTypes.PairLivePhoto)],
                skipUnhandledJobs: true);

            var processed = await runner.RunPendingAsync(limit: 10);

            var metadata = await repository.GetByIdAsync("metadata-high");
            var pair = await repository.GetByIdAsync("pair-low");
            Assert.Equal(1, processed);
            Assert.Equal(JobStatus.Pending, metadata?.Status);
            Assert.Equal(JobStatus.Completed, pair?.Status);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Fact]
    public async Task JobRunner_retries_failed_handler_then_marks_failed()
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            var repository = new JobRepository(paths);
            var job = CreateJob("throwing", JobTypes.ExtractMetadata);
            await repository.AddAsync(job);
            var runner = new JobRunner(paths, [new ThrowingJobHandler(JobTypes.ExtractMetadata)]);

            Assert.Equal(1, await runner.RunPendingAsync());
            var first = await repository.GetByIdAsync(job.Id);
            Assert.Equal(JobStatus.Retrying, first?.Status);
            Assert.Equal(1, first?.AttemptCount);

            Assert.Equal(1, await runner.RunPendingAsync());
            var second = await repository.GetByIdAsync(job.Id);
            Assert.Equal(JobStatus.Retrying, second?.Status);
            Assert.Equal(2, second?.AttemptCount);

            Assert.Equal(1, await runner.RunPendingAsync());
            var third = await repository.GetByIdAsync(job.Id);
            Assert.Equal(JobStatus.Failed, third?.Status);
            Assert.Equal(3, third?.AttemptCount);
            Assert.Contains("handler failed", third?.LastError);
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    [Theory]
    [InlineData(JobTypes.GenerateSmallThumbnail)]
    [InlineData(JobTypes.GenerateMediumThumbnail)]
    public async Task Retired_thumbnail_job_types_cannot_be_queued(string jobType)
    {
        var paths = await TestLibraryFactory.CreateInitializedDatabaseAsync();
        try
        {
            Assert.False(JobTypes.IsKnown(jobType));
            Assert.True(JobTypes.IsRetired(jobType));
            await Assert.ThrowsAsync<ArgumentException>(() => new JobQueue(paths).EnqueueAsync(CreateJob("queued", jobType)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => new JobRepository(paths).AddAsync(CreateJob("direct", jobType)));
            Assert.Empty(await new JobRepository(paths).ListRecentAsync());
        }
        finally
        {
            TestLibraryFactory.DeleteTempLibrary(paths.Root);
        }
    }

    private static Job CreateJob(string id, string jobType, int priority = 0)
    {
        var timestamp = DateTimeOffset.Parse("2026-05-21T12:00:00Z");
        return new Job(
            Id: id,
            JobType: jobType,
            Status: JobStatus.Pending,
            CreatedAtUtc: timestamp,
            UpdatedAtUtc: timestamp,
            Priority: priority);
    }

    private sealed class CompletingJobHandler : IJobHandler
    {
        public CompletingJobHandler(string jobType)
        {
            JobType = jobType;
        }

        public string JobType { get; }

        public Task HandleAsync(Job job, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class ThrowingJobHandler : IJobHandler
    {
        public ThrowingJobHandler(string jobType)
        {
            JobType = jobType;
        }

        public string JobType { get; }

        public Task HandleAsync(Job job, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("handler failed");
    }
}
