using System.Collections.Concurrent;
using System.Diagnostics;
using PearlPhotos.Core;
using PearlPhotos.Media;
using PearlPhotos.Media.Faces;
using PearlPhotos.Storage;

namespace PearlPhotos.Workers;

/// <summary>
/// T205 (D59): People's engine, without a screen. Off by default. Once on, a background search looks at every photo the
/// library shows (newest first): reads its original at 1024 pixels, finds the faces (RetinaFace) and makes their
/// fingerprints (SFace), a few photos side by side at low priority; waits while paused, while an import runs and while the
/// person scrolls; saves as it goes, so "checked N of M" goes on after a restart. New photos are looked at when they come
/// (<see cref="StartScanAsync"/> after an import). Faces are put together into people (<see cref="RebuildAsync"/>, from the
/// fingerprints only) during and after the search. The models are loaded only while there are photos to look at.
/// <para>
/// Privacy: logs get numbers only, never a name, a face or a photo; reports for the bot are built from logs.
/// </para>
/// </summary>
public sealed class PeopleService
{
    /// <summary>Progress goes out at most this often.</summary>
    internal static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(250);

    /// <summary>During the first search, people are put together after this many photos, then every <see cref="RebuildEveryPhotos"/>.</summary>
    internal const int FirstRebuildAfter = 500;

    internal const int RebuildEveryPhotos = 5_000;

    /// <summary>A merged person's most typical faces confirmed for the other (a rebuild keeps them together).</summary>
    internal const int MergeAnchors = 5;

    /// <summary>A named person's most typical faces confirmed when they had none (a rebuild keeps the name on them).</summary>
    internal const int NameAnchors = 3;

    private readonly Func<LibraryPaths, Func<Task>, CancellationToken, Task> writeGate;
    private readonly Func<bool> isBusy;
    private readonly Func<IFaceAnalyzer> analyzerFactory;
    private readonly FaceThresholds thresholds;
    private readonly int workers;
    private readonly int batchSize;
    private readonly ThumbnailRenderer renderer;
    private readonly Func<bool> onBattery;
    private readonly object passGate = new();
    private readonly SemaphoreSlim rebuildGate = new(1, 1);
    private readonly ManualResetEventSlim resumed = new(initialState: true);
    private readonly object analyzerGate = new();
    private IFaceAnalyzer? analyzer;
    private int analyzerUsers;
    private volatile bool backgroundPaused;
    private Task currentPass = Task.CompletedTask;
    private CancellationTokenSource? currentStop;
    private string? currentRoot;
    private volatile bool running;
    private volatile bool rebuilding;
    private PeopleScanProgress progress = new(PeopleScanState.Off, 0, 0, 0, null);
    private volatile bool firstPassDone;

    /// <param name="writeGate">Wraps each write (the library's write lock in the app).</param>
    /// <param name="isBusy">True while the search must wait (an import or a copy runs).</param>
    /// <param name="analyzerFactory">Loads the models (tests give a fake).</param>
    /// <param name="workers">Photos looked at side by side (default: half the cores, 1 to 4).</param>
    /// <param name="onBattery">D60: true while the computer runs on its battery (Windows by default; tests give their own).</param>
    public PeopleService(
        Func<LibraryPaths, Func<Task>, CancellationToken, Task>? writeGate = null,
        Func<bool>? isBusy = null,
        Func<IFaceAnalyzer>? analyzerFactory = null,
        FaceThresholds? thresholds = null,
        int workers = 0,
        int batchSize = 24,
        ThumbnailRenderer? renderer = null,
        string model = FaceModels.Version,
        Func<bool>? onBattery = null)
    {
        this.onBattery = onBattery ?? PowerSource.IsOnBattery;
        this.writeGate = writeGate ?? ((_, write, _) => write());
        this.isBusy = isBusy ?? (() => false);
        this.analyzerFactory = analyzerFactory ?? (() => new OnnxFaceAnalyzer());
        this.thresholds = thresholds ?? FaceThresholds.Default;
        this.workers = workers > 0 ? Math.Clamp(workers, 1, 8) : Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        this.batchSize = Math.Max(1, batchSize);
        this.renderer = renderer ?? new ThumbnailRenderer();
        Model = model;
    }

    /// <summary>The models' name stored with each photo looked at (<see cref="FaceModels.Version"/>).</summary>
    public string Model { get; }

    public event EventHandler<PeopleScanProgress>? ProgressChanged;

    /// <summary>
    /// D60: the person has answered <see cref="PeopleRules.SuggestRebuildAfterAnswers"/> questions since people were last put
    /// together: the screen offers "Rebuild people with your answers". Raised once each time the count reaches it.
    /// </summary>
    public event EventHandler? RebuildSuggested;

    /// <summary>
    /// D60 (a setting, on by default): the first look through the library waits while a laptop runs on its battery and goes on
    /// by itself on mains power. The person's own pause is not lifted by mains power.
    /// </summary>
    public bool PauseOnBattery { get; set; } = true;

    public bool IsPaused => !resumed.IsSet;

    /// <summary>
    /// T207: the tray's "Pause background work" holds People too; resuming there lets it go on. It is not the person's own
    /// pause of People (<see cref="PauseScan"/>): each holds the search on its own, and the battery's hold stays as well.
    /// </summary>
    public bool IsBackgroundPaused
    {
        get => backgroundPaused;
        set
        {
            if (backgroundPaused == value)
            {
                return;
            }

            backgroundPaused = value;
            if (running)
            {
                Publish(progress with { State = HeldState() ?? PeopleScanState.Running });
            }
        }
    }

    /// <summary>True while the models are loaded (only while photos are being looked at).</summary>
    public bool IsModelLoaded
    {
        get
        {
            lock (analyzerGate)
            {
                return analyzer is not null;
            }
        }
    }

    /// <summary>The search running now (completed when none): tests and shutdown wait for it.</summary>
    public Task CurrentPass
    {
        get
        {
            lock (passGate)
            {
                return currentPass;
            }
        }
    }

    // On and off --------------------------------------------------------------------------------------------------------------

    public async Task<PeopleStatus> GetStatusAsync(LibraryPaths paths, CancellationToken ct = default)
    {
        var counts = await new PeopleStore(paths).CountAsync(Model, ct).ConfigureAwait(false);
        var state = !counts.Enabled ? PeopleScanState.Off
            : running && string.Equals(currentRoot, paths.Root, StringComparison.OrdinalIgnoreCase)
                ? HeldState(counts.FirstPassDone) ?? PeopleScanState.Running
            : counts.PhotosChecked >= counts.PhotosTotal ? PeopleScanState.Done
            : counts.PhotosChecked == 0 ? PeopleScanState.NotStarted
            : PeopleScanState.Paused;
        var remaining = running && string.Equals(currentRoot, paths.Root, StringComparison.OrdinalIgnoreCase) ? progress.Remaining : null;
        return new PeopleStatus(counts.Enabled, state, counts.PhotosChecked, counts.PhotosTotal, counts.Faces, counts.People, counts.Questions, remaining, rebuilding,
            FaceModels.AreInstalled(), counts.FirstPassDone, counts.AnswersSinceRebuild, counts.AnswersSinceRebuild >= PeopleRules.SuggestRebuildAfterAnswers);
    }

    /// <summary>Turns People on and starts looking at the library (once; new photos later as they come).</summary>
    public async Task EnableAsync(LibraryPaths paths, CancellationToken ct = default)
    {
        await writeGate(paths, () => new PeopleStore(paths).SetEnabledAsync(true, ct), ct).ConfigureAwait(false);
        PearlLog.Info("people", "People turned on.");
        await StartScanAsync(paths, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// "Turn off and erase face data": the search stops, the models are let go, and every face, fingerprint, person, name
    /// and answer is erased from the catalog.
    /// </summary>
    public async Task<PeopleEraseResult> DisableAndEraseAsync(LibraryPaths paths, CancellationToken ct = default)
    {
        await StopScanAsync().ConfigureAwait(false);
        await rebuildGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            PeopleEraseResult result = new(0, 0, 0);
            await writeGate(paths, async () => result = await new PeopleStore(paths).EraseAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            progress = new PeopleScanProgress(PeopleScanState.Off, 0, 0, 0, null);
            PearlLog.Info("people", "People turned off; face data erased.");
            ProgressChanged?.Invoke(this, progress);
            return result;
        }
        finally
        {
            rebuildGate.Release();
        }
    }

    // The search -----------------------------------------------------------------------------------------------------------------

    /// <summary>Looks at the photos not looked at yet (nothing when People is off or every photo is done).</summary>
    public Task StartScanAsync(LibraryPaths paths, CancellationToken ct = default)
    {
        lock (passGate)
        {
            if (!currentPass.IsCompleted && string.Equals(currentRoot, paths.Root, StringComparison.OrdinalIgnoreCase))
            {
                return Task.CompletedTask;
            }

            currentStop?.Cancel();
            var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            currentStop = stop;
            currentRoot = paths.Root;
            var previous = currentPass;
            currentPass = Task.Run(async () =>
            {
                await previous.ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
                await RunPassAsync(paths, stop.Token).ConfigureAwait(false);
            }, CancellationToken.None);
            return Task.CompletedTask;
        }
    }

    /// <summary>Stops the search (the library closes, People turned off); what was saved stays.</summary>
    public Task StopScanAsync()
    {
        lock (passGate)
        {
            currentStop?.Cancel();
            return currentPass;
        }
    }

    public void PauseScan()
    {
        resumed.Reset();
        Publish(progress with { State = PeopleScanState.Paused });
    }

    public void ResumeScan()
    {
        resumed.Set();
        Publish(progress with { State = running ? PeopleScanState.Running : progress.State });
    }

    /// <summary>"Rescan faces" (after a new model): every photo is looked at again in the background; answers stay.</summary>
    public async Task RescanFacesAsync(LibraryPaths paths, CancellationToken ct = default)
    {
        await StopScanAsync().ConfigureAwait(false);
        await writeGate(paths, () => new PeopleStore(paths).ForgetScansAsync(ct), ct).ConfigureAwait(false);
        PearlLog.Info("people", "Faces will be looked for again on every photo.");
        await StartScanAsync(paths, CancellationToken.None).ConfigureAwait(false);
    }

    internal async Task RunPassAsync(LibraryPaths paths, CancellationToken ct)
    {
        var store = new PeopleStore(paths);
        var rented = false;
        try
        {
            if (!await store.IsEnabledAsync(ct).ConfigureAwait(false))
            {
                return;
            }

            var sources = await store.ListScanSourcesAsync(Model, ct).ConfigureAwait(false);
            var todo = sources.Where(source => !source.Scanned).ToList();
            var total = sources.Count;
            var done = total - todo.Count;
            var counts = await store.CountAsync(Model, ct).ConfigureAwait(false);
            var faces = counts.Faces;
            firstPassDone = counts.FirstPassDone;
            if (todo.Count == 0)
            {
                if (!firstPassDone)
                {
                    await writeGate(paths, () => store.MarkFirstPassDoneAsync(ct), ct).ConfigureAwait(false);
                    firstPassDone = true;
                }

                Publish(new PeopleScanProgress(PeopleScanState.Done, done, total, faces, TimeSpan.Zero));
                return;
            }

            running = true;
            Publish(new PeopleScanProgress(PeopleScanState.Running, done, total, faces, null));
            var model = RentModels();
            rented = true;
            var clock = Stopwatch.StartNew();
            var published = Stopwatch.StartNew();
            var looked = 0;
            var sinceRebuild = 0;
            var nextRebuild = done == 0 ? FirstRebuildAfter : RebuildEveryPhotos;
            var queue = new ConcurrentQueue<PeopleScanSource>(todo);
            while (!queue.IsEmpty)
            {
                ct.ThrowIfCancellationRequested();
                await WaitWhileHeldAsync(paths, ct).ConfigureAwait(false);
                var batch = new List<PeopleScanSource>(batchSize);
                while (batch.Count < batchSize && queue.TryDequeue(out var source))
                {
                    batch.Add(source);
                }

                var results = new ConcurrentBag<FaceScanWrite>();
                var slices = batch.Chunk(Math.Max(1, (batch.Count + workers - 1) / workers)).ToList();
                await Task.WhenAll(slices.Select(slice => Task.Factory.StartNew(
                    () => Look(paths, model, slice, results, ct), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default))).ConfigureAwait(false);
                var writes = results.ToList();
                await writeGate(paths, () => store.SaveScansAsync(writes, Model, ct), ct).ConfigureAwait(false);
                looked += batch.Count;
                done += batch.Count;
                sinceRebuild += batch.Count;
                faces += writes.Sum(write => write.Faces.Count);
                var rate = looked / Math.Max(0.001, clock.Elapsed.TotalSeconds);
                var remaining = TimeSpan.FromSeconds((total - done) / Math.Max(0.001, rate));
                if (published.Elapsed >= ProgressEvery || queue.IsEmpty)
                {
                    published.Restart();
                    Publish(new PeopleScanProgress(IsPaused ? PeopleScanState.Paused : PeopleScanState.Running, done, total, faces, remaining));
                }

                if (sinceRebuild >= nextRebuild && !queue.IsEmpty)
                {
                    sinceRebuild = 0;
                    nextRebuild = RebuildEveryPhotos;
                    await RebuildAsync(paths, ct).ConfigureAwait(false);
                }
            }

            PearlLog.Info("people", $"People: {looked} photos looked at in {clock.Elapsed.TotalSeconds:0.0} s ({looked / Math.Max(0.001, clock.Elapsed.TotalSeconds):0.0} a second); {faces} faces in all.");
            running = false;
            rented = false;
            ReturnModels();
            await RebuildAsync(paths, ct).ConfigureAwait(false);
            if (!firstPassDone)
            {
                // D60: the library was looked through once: the Review tab may ask from now on.
                await writeGate(paths, () => store.MarkFirstPassDoneAsync(ct), ct).ConfigureAwait(false);
                firstPassDone = true;
            }

            Publish(new PeopleScanProgress(PeopleScanState.Done, done, total, faces, TimeSpan.Zero));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stopped: what was saved stays, and the search goes on from there next time.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            PearlLog.Warning("people", "The face search stopped.", ex);
        }
        finally
        {
            running = false;
            if (rented)
            {
                ReturnModels();
            }
        }
    }

    private async Task WaitWhileHeldAsync(LibraryPaths paths, CancellationToken ct)
    {
        var told = PeopleScanState.Running;
        while (HeldState() is { } why)
        {
            if (why != told)
            {
                told = why;
                Publish(progress with { State = why });
            }

            await Task.Delay(250, ct).ConfigureAwait(false);
        }

        if (told != PeopleScanState.Running)
        {
            Publish(progress with { State = PeopleScanState.Running });
        }

        await InteractionGovernor.WaitForQuietAsync(ct, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
    }

    /// <summary>One worker: low priority, one photo after another.</summary>
    private void Look(LibraryPaths paths, IFaceAnalyzer model, IReadOnlyList<PeopleScanSource> sources, ConcurrentBag<FaceScanWrite> results, CancellationToken ct)
    {
        var thread = Thread.CurrentThread;
        var priority = thread.Priority;
        thread.Priority = ThreadPriority.BelowNormal;
        try
        {
            foreach (var source in sources)
            {
                ct.ThrowIfCancellationRequested();
                results.Add(LookAt(paths, model, source, ct));
            }
        }
        finally
        {
            thread.Priority = priority;
        }
    }

    /// <summary>One photo: its faces, or why it could not be read (it is not tried again until its file changes or a rescan).</summary>
    internal FaceScanWrite LookAt(LibraryPaths paths, IFaceAnalyzer model, PeopleScanSource source, CancellationToken ct)
    {
        try
        {
            var file = SourcePath(paths, source);
            if (file is null)
            {
                return new FaceScanWrite(source.AssetId, source.ContentKey, [], "SourceMissing");
            }

            var pixels = renderer.DecodeStillPixels(file, source.MediaType, source.Extension, FaceModels.FrameSize, ct, out var error);
            if (pixels is null)
            {
                return new FaceScanWrite(source.AssetId, source.ContentKey, [], error ?? "DecodeFailed");
            }

            var found = model.Analyze(pixels, ct);
            return new FaceScanWrite(source.AssetId, source.ContentKey, found
                .Select(face => new FaceRowWrite(face.X, face.Y, face.Width, face.Height, face.Points, face.Score, face.SizePixels, FaceVectors.ToBytes(face.Fingerprint)))
                .ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ImageMagick.MagickException or InvalidOperationException
                                       or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            return new FaceScanWrite(source.AssetId, source.ContentKey, [], ex.GetType().Name);
        }
    }

    private static string? SourcePath(LibraryPaths paths, PeopleScanSource source)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(source.StorageRootPath) && !string.IsNullOrWhiteSpace(source.RelativePathWithinFolder))
            {
                var root = AssetOriginalPathResolver.ResolveStorageRoot(paths, source.StorageRootPath);
                return AssetOriginalPathResolver.ResolveInsideDirectory(root, source.RelativePathWithinFolder);
            }

            var absolute = Path.GetFullPath(Path.Combine(paths.Root, source.LibraryPath.Replace('/', Path.DirectorySeparatorChar)));
            return absolute.StartsWith(Path.GetFullPath(paths.Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                ? absolute
                : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The models, loaded for the first user (the search, a face marked by hand) and let go after the last.</summary>
    private IFaceAnalyzer RentModels()
    {
        lock (analyzerGate)
        {
            analyzer ??= analyzerFactory();
            analyzerUsers++;
            return analyzer;
        }
    }

    private void ReturnModels()
    {
        lock (analyzerGate)
        {
            if (--analyzerUsers > 0)
            {
                return;
            }

            analyzerUsers = 0;
            analyzer?.Dispose();
            analyzer = null;
        }
    }

    /// <summary>D60: the first look waits on battery power (when the setting says so).</summary>
    private bool HeldByBattery(bool firstLookDone) => !firstLookDone && PauseOnBattery && onBattery();

    /// <summary>
    /// Why the search waits now, or null when it may go on. The person's own pause first (mains power never lifts it, nor
    /// does resuming from the tray); then the tray's pause of all background work; the battery; an import.
    /// </summary>
    private PeopleScanState? HeldState(bool? firstLookDone = null)
        => !resumed.IsSet ? PeopleScanState.Paused
            : backgroundPaused ? PeopleScanState.BackgroundPaused
            : HeldByBattery(firstLookDone ?? firstPassDone) ? PeopleScanState.OnBattery
            : isBusy() ? PeopleScanState.Waiting
            : null;

    private void Publish(PeopleScanProgress next)
    {
        progress = next;
        ProgressChanged?.Invoke(this, next);
    }

    // Putting faces together --------------------------------------------------------------------------------------------------------

    /// <summary>
    /// "Rebuild people with your answers": every face is put together again from its fingerprint (no file is read), the
    /// person's answers kept as rules: confirmed faces are samples, "no" is never undone, merged people stay one, "different
    /// people" are not asked again. Minutes on 100,000 photos.
    /// </summary>
    public async Task<PeopleRebuildResult> RebuildAsync(LibraryPaths paths, CancellationToken ct = default)
    {
        await rebuildGate.WaitAsync(ct).ConfigureAwait(false);
        rebuilding = true;
        try
        {
            var clock = Stopwatch.StartNew();
            var since = DateTimeOffset.UtcNow;
            var store = new PeopleStore(paths);
            var stored = await store.ListFacesForRebuildAsync(ct).ConfigureAwait(false);
            var answers = await store.ReadAnswersAsync(ct).ConfigureAwait(false);
            var faces = stored.Select(face => new ClusterFace(
                face.FaceId,
                face.AssetId,
                FaceVectors.FromBytes(face.Fingerprint),
                FaceQuality.IsClear(face.Score, face.SizePixels),
                face.Date,
                face.PersonId is null ? null : answers.Resolve(face.PersonId),
                (float)(face.Score * Math.Min(face.SizePixels, 160) / 160))).ToList();
            var result = await Task.Run(() => FaceClusterer.Run(
                faces,
                new ClusterAnswers(answers.Confirmed, answers.Refused, answers.Different, answers.Hidden, answers.Named, answers.Favorites, answers.Kept),
                thresholds,
                ct), ct).ConfigureAwait(false);

            var changes = new List<FacePersonWrite>();
            for (var index = 0; index < stored.Count; index++)
            {
                var assignment = result.Confirmed[index] ? PeopleStore.AssignedConfirmed : result.PersonOf[index] is null ? PeopleStore.AssignedNone : PeopleStore.AssignedAuto;
                if (!string.Equals(result.PersonOf[index], stored[index].PersonId, StringComparison.Ordinal) || assignment != stored[index].Assignment)
                {
                    changes.Add(new FacePersonWrite(stored[index].FaceId, result.PersonOf[index], assignment, result.GroupOf[index] < 0 ? null : result.GroupOf[index]));
                }
            }

            var questions = result.Questions.Select(question => new PeopleQuestionWrite(
                question.Kind.ToString(), question.FaceId, question.PersonId, question.OtherPersonId, question.Similarity, question.Weight)).ToList();
            await writeGate(paths, () => store.ApplyRebuildAsync(changes, result.NewPeople, questions, since, ct), ct).ConfigureAwait(false);
            var people = result.PersonOf.OfType<string>().Distinct(StringComparer.Ordinal).Count();
            PearlLog.Info("people", $"People put together: {stored.Count} faces, {people} people, {result.Moved} faces moved, {questions.Count} questions, {clock.Elapsed.TotalSeconds:0.0} s.");
            return new PeopleRebuildResult(result.Moved, questions.Count, people, stored.Count, clock.Elapsed);
        }
        finally
        {
            rebuilding = false;
            rebuildGate.Release();
        }
    }

    // The person's answers -------------------------------------------------------------------------------------------------------------

    public async Task AnswerFaceAsync(LibraryPaths paths, string faceId, string personId, FaceAnswerKind kind, CancellationToken ct = default)
    {
        await writeGate(paths, () => new PeopleStore(paths).AnswerFaceAsync(faceId, personId, kind, ct: ct), ct).ConfigureAwait(false);
        await TellIfRebuildDueAsync(paths, ct).ConfigureAwait(false);
    }

    /// <summary>D60: raises <see cref="RebuildSuggested"/> when the answers since the last rebuild have just reached the number.</summary>
    private async Task TellIfRebuildDueAsync(LibraryPaths paths, CancellationToken ct)
    {
        var answers = (await new PeopleStore(paths).CountAsync(Model, ct).ConfigureAwait(false)).AnswersSinceRebuild;
        if (answers == PeopleRules.SuggestRebuildAfterAnswers)
        {
            RebuildSuggested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>"This is…": another person, or a new one (with a name or without).</summary>
    public async Task<string> AssignFaceAsync(LibraryPaths paths, string faceId, string? wrongPersonId, string? personId, string? newName, CancellationToken ct = default)
    {
        string person = "";
        await writeGate(paths, async () => person = await new PeopleStore(paths).AssignFaceAsync(faceId, wrongPersonId, personId, newName, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        await TellIfRebuildDueAsync(paths, ct).ConfigureAwait(false);
        return person;
    }

    /// <summary>"Merge": the first person is the second; their most typical faces keep them together through rebuilds.</summary>
    public async Task MergeAsync(LibraryPaths paths, string fromPersonId, string intoPersonId, CancellationToken ct = default)
    {
        var store = new PeopleStore(paths);
        var anchors = await TypicalFacesAsync(store, fromPersonId, MergeAnchors, ct).ConfigureAwait(false);
        await writeGate(paths, () => store.MergeAsync(fromPersonId, intoPersonId, anchors, ct), ct).ConfigureAwait(false);
        await TellIfRebuildDueAsync(paths, ct).ConfigureAwait(false);
    }

    /// <summary>"Split": these faces are someone else (a new person). Returns the new person.</summary>
    public async Task<string> SplitAsync(LibraryPaths paths, string personId, IReadOnlyCollection<string> faceIds, string? newName, CancellationToken ct = default)
    {
        string person = "";
        await writeGate(paths, async () => person = await new PeopleStore(paths).SplitAsync(personId, faceIds, newName, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        await TellIfRebuildDueAsync(paths, ct).ConfigureAwait(false);
        return person;
    }

    public async Task MarkDifferentAsync(LibraryPaths paths, string personA, string personB, CancellationToken ct = default)
    {
        await writeGate(paths, () => new PeopleStore(paths).MarkDifferentAsync(personA, personB, ct), ct).ConfigureAwait(false);
        await TellIfRebuildDueAsync(paths, ct).ConfigureAwait(false);
    }

    /// <summary>A name (empty: none). A person Pearl found with no confirmed face gets their most typical faces confirmed, so the name stays on them.</summary>
    public async Task RenameAsync(LibraryPaths paths, string personId, string? name, CancellationToken ct = default)
    {
        var store = new PeopleStore(paths);
        await writeGate(paths, () => store.RenameAsync(personId, name, ct), ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var faces = await store.ListPersonFingerprintsAsync(personId, ct).ConfigureAwait(false);
        if (faces.Any(face => face.Assignment == PeopleStore.AssignedConfirmed))
        {
            return;
        }

        foreach (var face in await TypicalFacesAsync(store, personId, NameAnchors, ct).ConfigureAwait(false))
        {
            await writeGate(paths, () => store.AnswerFaceAsync(face, personId, FaceAnswerKind.Yes, "Name", ct), ct).ConfigureAwait(false);
        }
    }

    // Faces marked by hand (T207) -------------------------------------------------------------------------------------------------------

    /// <summary>A marked face smaller than this on the photo as read is read again larger (up to <see cref="MarkedFaceMaxFrame"/>).</summary>
    internal const int MarkedFaceMinPixels = 112;

    /// <summary>The longest side a photo is read at for a small marked face (the face about 160 pixels tall).</summary>
    internal const int MarkedFaceMaxFrame = 4096;

    /// <summary>
    /// T207: "Mark a face": a face Pearl did not find (a profile, in shadow, small), in a box the person drew (fractions of
    /// the upright photo), for <paramref name="personId"/> or a new person (<paramref name="newName"/>, or no name). The
    /// photo is read (larger for a small face), the box looked at closer for the face's eyes, nose and mouth (lined up by
    /// the box when they are not found), and SFace makes its fingerprint. The face is the person's decision: kept with
    /// that person through rebuilds and rescans. A box on a face Pearl had found is that face: it is given to the person
    /// instead. Null when People cannot read the photo (a video, a missing or unreadable file). Works with People's
    /// search running or not (the models are shared, loaded only for as long as needed).
    /// </summary>
    public async Task<MarkedFace?> MarkFaceAsync(LibraryPaths paths, string assetId, FaceBox box, string? personId, string? newName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(box);
        var left = Math.Clamp(box.X, 0, 1);
        var top = Math.Clamp(box.Y, 0, 1);
        var clamped = new FaceBox(left, top, Math.Clamp(box.X + box.Width, 0, 1) - left, Math.Clamp(box.Y + box.Height, 0, 1) - top);
        if (clamped.Width <= 0 || clamped.Height <= 0)
        {
            throw new ArgumentException("The box has no size.", nameof(box));
        }

        var store = new PeopleStore(paths);
        var known = (await store.ListPhotoFacesAsync(assetId, ct).ConfigureAwait(false))
            .Select(face => (Face: face, Overlap: PeopleStore.Overlap(face.Box, clamped)))
            .Where(item => item.Overlap >= PeopleStore.SameFaceOverlap)
            .OrderByDescending(item => item.Overlap)
            .Select(item => item.Face)
            .FirstOrDefault();
        if (known is not null)
        {
            var wrong = known.PersonId is { } current && current != personId ? current : null;
            var person = await AssignFaceAsync(paths, known.FaceId, wrong, personId, newName, ct).ConfigureAwait(false);
            PearlLog.Info("people", "People: a marked face was one Pearl had found; given to the person.");
            return new MarkedFace(known.FaceId, person, WasFound: true, PointsFound: true);
        }

        var source = await store.GetScanSourceAsync(assetId, Model, ct).ConfigureAwait(false);
        var file = source is null ? null : SourcePath(paths, source);
        if (source is null || file is null)
        {
            return null;
        }

        var model = RentModels();
        RegionFace? region;
        try
        {
            region = await Task.Run(() =>
            {
                var pixels = renderer.DecodeStillPixels(file, source.MediaType, source.Extension, FaceModels.FrameSize, ct, out _);
                if (pixels is null)
                {
                    return null;
                }

                var height = clamped.Height * pixels.Height;
                if (height < MarkedFaceMinPixels)
                {
                    var larger = (int)Math.Min(MarkedFaceMaxFrame, Math.Ceiling(FaceModels.FrameSize * 160 / Math.Max(1, height)));
                    pixels = renderer.DecodeStillPixels(file, source.MediaType, source.Extension, larger, ct, out _) ?? pixels;
                }

                return model.AnalyzeRegion(pixels, (float)clamped.X, (float)clamped.Y, (float)clamped.Width, (float)clamped.Height, ct);
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ImageMagick.MagickException or InvalidOperationException
                                       or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        {
            PearlLog.Warning("people", "A marked face could not be read.", ex);
            return null;
        }
        finally
        {
            ReturnModels();
        }

        if (region is null)
        {
            return null;
        }

        var face = region.Face;
        var row = new FaceRowWrite(face.X, face.Y, face.Width, face.Height, face.Points, face.Score, face.SizePixels, FaceVectors.ToBytes(face.Fingerprint));
        (string FaceId, string PersonId) made = ("", "");
        await writeGate(paths, async () => made = await store.AddMarkedFaceAsync(source.AssetId, row, Model, personId, newName, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        PearlLog.Info("people", region.PointsFound ? "People: a face marked by hand (its points found)." : "People: a face marked by hand (lined up by its box).");
        await TellIfRebuildDueAsync(paths, ct).ConfigureAwait(false);
        return new MarkedFace(made.FaceId, made.PersonId, WasFound: false, region.PointsFound);
    }

    /// <summary>T207: "Remove the marked face" (only a face the person marked; false for one Pearl found, or gone).</summary>
    public async Task<bool> RemoveMarkedFaceAsync(LibraryPaths paths, string faceId, CancellationToken ct = default)
    {
        var removed = false;
        await writeGate(paths, async () => removed = await new PeopleStore(paths).RemoveMarkedFaceAsync(faceId, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        return removed;
    }

    public Task SetHiddenAsync(LibraryPaths paths, string personId, bool hidden, CancellationToken ct = default)
        => writeGate(paths, () => new PeopleStore(paths).SetHiddenAsync(personId, hidden, ct), ct);

    public Task SetBirthDateAsync(LibraryPaths paths, string personId, DateOnly? birthDate, CancellationToken ct = default)
        => writeGate(paths, () => new PeopleStore(paths).SetBirthDateAsync(personId, birthDate, ct), ct);

    public Task SetFavoriteAsync(LibraryPaths paths, string personId, bool favorite, CancellationToken ct = default)
        => writeGate(paths, () => new PeopleStore(paths).SetFavoriteAsync(personId, favorite, ct), ct);

    public Task ReorderFavoritesAsync(LibraryPaths paths, IReadOnlyList<string> personIds, CancellationToken ct = default)
        => writeGate(paths, () => new PeopleStore(paths).ReorderFavoritesAsync(personIds, ct), ct);

    public Task SetCoverAsync(LibraryPaths paths, string personId, string faceId, CancellationToken ct = default)
        => writeGate(paths, () => new PeopleStore(paths).SetCoverAsync(personId, faceId, ct), ct);

    /// <summary>The faces of a person closest to their average face (the ones that stand for them best).</summary>
    private static async Task<IReadOnlyList<string>> TypicalFacesAsync(PeopleStore store, string personId, int count, CancellationToken ct)
    {
        var faces = await store.ListPersonFingerprintsAsync(personId, ct).ConfigureAwait(false);
        if (faces.Count == 0)
        {
            return [];
        }

        var vectors = faces.Select(face => FaceVectors.FromBytes(face.Fingerprint)).ToList();
        var sum = new float[FaceVectors.Length];
        foreach (var vector in vectors)
        {
            for (var index = 0; index < FaceVectors.Length; index++)
            {
                sum[index] += vector[index];
            }
        }

        var centroid = FaceVectors.Normalized(sum);
        return faces.Select((face, index) => (face.FaceId, Similarity: FaceVectors.Similarity(vectors[index], centroid)))
            .OrderByDescending(item => item.Similarity)
            .ThenBy(item => item.FaceId, StringComparer.Ordinal)
            .Take(count)
            .Select(item => item.FaceId)
            .ToList();
    }
}
