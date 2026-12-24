using System.IO;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.ReplayGain;
using NAudio.Wave;
using Xunit;

namespace DPlayer.Tests.Services.ReplayGain;

public sealed class ReplayGainServiceTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), $"dplayer-rg-svc-{Guid.NewGuid():N}");

    public ReplayGainServiceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* best-effort cleanup */ }
    }

    [Fact]
    public async Task ResolveTrackData_MergesFileTagOverValidCache_AndIgnoresStaleCacheAfterFileModified()
    {
        var ct = TestContext.Current.CancellationToken;
        var trackPath = CreateDummyFile("track1.flac", 16);
        var info = new FileInfo(trackPath);

        using var cache = CreateCache();
        await cache.SaveAsync(new ReplayGainCacheDocument
        {
            Entries = new(StringComparer.OrdinalIgnoreCase)
            {
                [cache.NormalizeKey(trackPath)] = new(info.Length, info.LastWriteTimeUtc.Ticks, -8.0, 0.85, -6.5, 0.92),
            },
        }, ct);

        var fileTags = new ReplayGainTrackData(-4.2, 0.77, null, null, ReplayGainDataSource.FileTag, ReplayGainDataSource.None);
        using var service = CreateService(cache, _ => throw new InvalidOperationException("Should not decode"), _ => fileTags);

        var merged = service.ResolveTrackData(trackPath);
        Assert.Equal(-4.2, merged.TrackGainDb);
        Assert.Equal(0.77, merged.TrackPeak);
        Assert.Equal(ReplayGainDataSource.FileTag, merged.TrackSource);
        Assert.Equal(-6.5, merged.AlbumGainDb);
        Assert.Equal(0.92, merged.AlbumPeak);
        Assert.Equal(ReplayGainDataSource.LocalCache, merged.AlbumSource);
        Assert.Equal(1, service.CachedTrackCount);

        File.WriteAllBytes(trackPath, new byte[64]);
        File.SetLastWriteTimeUtc(trackPath, info.LastWriteTimeUtc.AddSeconds(5));

        var afterModify = service.ResolveTrackData(trackPath);
        Assert.Equal(-4.2, afterModify.TrackGainDb);
        Assert.Equal(ReplayGainDataSource.FileTag, afterModify.TrackSource);
        Assert.Null(afterModify.AlbumGainDb);
        Assert.Null(afterModify.AlbumPeak);
        Assert.Equal(ReplayGainDataSource.None, afterModify.AlbumSource);
    }

    [Fact]
    public void PlaybackContext_StageConsumeAndReportState_IsolatesActiveAndNextByPath()
    {
        using var cache = CreateCache();
        using var service = CreateService(cache, _ => throw new InvalidOperationException("Should not decode"));

        var activePath = Path.Combine(_dir, "active.flac");
        var nextPath = Path.Combine(_dir, "next.flac");
        var otherPath = Path.Combine(_dir, "other.flac");

        service.StageActivePlaybackContext(activePath, preferAlbumGain: true);
        service.StageNextPlaybackContext(nextPath, preferAlbumGain: false);

        // Mismatch clears slot and returns false without affecting the other slot.
        Assert.False(service.ConsumeActivePlaybackContext(otherPath));
        Assert.False(service.ConsumeActivePlaybackContext(activePath));

        service.StageActivePlaybackContext(activePath, preferAlbumGain: true);
        Assert.True(service.ConsumeActivePlaybackContext(activePath.ToUpperInvariant()));
        Assert.False(service.ConsumeActivePlaybackContext(activePath));

        service.StageNextPlaybackContext(nextPath, preferAlbumGain: true);
        Assert.True(service.ConsumeNextPlaybackContext(nextPath.ToLowerInvariant()));
        Assert.False(service.ConsumeNextPlaybackContext(nextPath));

        ReplayGainConfig? receivedConfig = null;
        bool? receivedActiveCtx = null;
        (string Path, bool PreferAlbum)? receivedNextCtx = null;
        ReplayGainPlaybackSnapshot? receivedPlayback = null;

        service.ConfigChanged += cfg => receivedConfig = cfg;
        service.ActiveContextChanged += prefer => receivedActiveCtx = prefer;
        service.NextContextChanged += (p, prefer) => receivedNextCtx = (p, prefer);
        service.ActivePlaybackStateChanged += snap => receivedPlayback = snap;

        var config = ReplayGainConfig.Create(ReplayGainMode.Auto, 1.5, -2.0, true);
        service.UpdateConfig(config);
        Assert.Equal(config, service.Config);
        Assert.Equal(config, receivedConfig);

        service.NotifyActiveContextChanged(preferAlbumGain: true);
        Assert.True(receivedActiveCtx);

        service.UpdateNextPlaybackContext(nextPath, preferAlbumGain: true);
        Assert.Equal((nextPath, true), receivedNextCtx);

        var trackData = new ReplayGainTrackData(-5.0, 0.9, -6.0, 0.95, ReplayGainDataSource.LocalCache, ReplayGainDataSource.LocalCache);
        var resolution = ReplayGainCalculator.Compute(config, trackData, preferAlbumGain: true);
        service.ReportActivePlaybackState(activePath, trackData, preferAlbumGain: true, resolution);

        Assert.Equal(activePath, service.CurrentPlaybackState.FilePath);
        Assert.Equal(resolution, service.CurrentPlaybackState.Resolution);
        Assert.Equal(service.CurrentPlaybackState, receivedPlayback);
    }

    [Fact]
    public async Task ScanSingleAndAlbum_WritesCache_SkipsUpToDateEntries_AndPreservesExistingAlbumGainOnSingleTrackScan()
    {
        var ct = TestContext.Current.CancellationToken;
        var aPath = CreateDummyFile("albumA.flac", 10);
        var bPath = CreateDummyFile("albumB.flac", 12);
        var infoA = new FileInfo(aPath);

        var decodeCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var amplitudes = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase) { [aPath] = 0.25f, [bPath] = 0.50f };

        ISampleProvider Open(string path)
        {
            lock (decodeCounts) decodeCounts[path] = decodeCounts.GetValueOrDefault(path) + 1;
            return new SineWaveProvider(amplitudes[path]);
        }

        using var cache = CreateCache();
        using var service = CreateService(cache, Open);

        await RunScanAndWaitAsync(service, new([new("Album1", true, false, [aPath, bPath])]), ReplayGainScanPhase.Completed, ct);
        Assert.Equal((2, 0, 0, 2), (service.ScanSnapshot.ScannedCount, service.ScanSnapshot.SkippedCount, service.ScanSnapshot.FailedCount, service.CachedTrackCount));

        var doc1 = await cache.LoadAsync(ct);
        var entryA = doc1.Entries[cache.NormalizeKey(aPath)];
        var entryB = doc1.Entries[cache.NormalizeKey(bPath)];
        Assert.NotNull(entryA.TrackGainDb);
        Assert.NotNull(entryA.AlbumGainDb);
        Assert.Equal(entryA.AlbumGainDb!.Value, entryB.AlbumGainDb!.Value, 6);
        Assert.Equal(entryA.AlbumPeak!.Value, entryB.AlbumPeak!.Value, 6);
        Assert.NotEqual(entryA.TrackGainDb!.Value, entryB.TrackGainDb!.Value);

        await RunScanAndWaitAsync(service, new([new("Album1", true, false, [aPath, bPath])]), ReplayGainScanPhase.Completed, ct);
        Assert.Equal(0, service.ScanSnapshot.ScannedCount);
        Assert.Equal(2, service.ScanSnapshot.SkippedCount);
        Assert.Equal((1, 1), (decodeCounts[aPath], decodeCounts[bPath]));

        var seedEntries = new Dictionary<string, ReplayGainCacheEntry>(doc1.Entries, StringComparer.OrdinalIgnoreCase)
        {
            [cache.NormalizeKey(aPath)] = new(infoA.Length, infoA.LastWriteTimeUtc.Ticks, null, null, -7.25, 0.91),
        };
        await cache.SaveAsync(new ReplayGainCacheDocument { Entries = seedEntries }, ct);

        using var service2 = CreateService(cache, Open);
        await service2.EnsureCacheLoadedAsync(ct);
        await RunScanAndWaitAsync(service2, new([new(null, false, true, [aPath])]), ReplayGainScanPhase.Completed, ct);

        var updatedA = (await cache.LoadAsync(ct)).Entries[cache.NormalizeKey(aPath)];
        Assert.NotNull(updatedA.TrackGainDb);
        Assert.Equal(-7.25, updatedA.AlbumGainDb);
        Assert.Equal(0.91, updatedA.AlbumPeak);
        Assert.False(updatedA.IsScanFailed);
        Assert.Equal(2, decodeCounts[aPath]);
    }

    [Fact]
    public async Task ScanAlbum_WithOneCorruptFile_SavesHealthyTracksAlbumGain_WritesFailedSentinel_AndSkipsOnSecondFullScan()
    {
        var ct = TestContext.Current.CancellationToken;
        var healthyPath = CreateDummyFile("healthy.flac", 10);
        var corruptPath = CreateDummyFile("corrupt.flac", 10);
        var corruptShouldFail = true;
        var decodeCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        using var cache = CreateCache();
        using var service = CreateService(cache, path =>
        {
            lock (decodeCounts) decodeCounts[path] = decodeCounts.GetValueOrDefault(path) + 1;
            if (string.Equals(path, corruptPath, StringComparison.OrdinalIgnoreCase) && corruptShouldFail)
                throw new InvalidDataException("Corrupt stream");
            return new SineWaveProvider(string.Equals(path, healthyPath, StringComparison.OrdinalIgnoreCase) ? 0.25f : 0.75f);
        });

        await RunScanAndWaitAsync(service, new([new("AlbumMix", true, false, [healthyPath, corruptPath])]), ReplayGainScanPhase.Completed, ct);
        Assert.Equal((1, 1, 0, 1), (service.ScanSnapshot.ScannedCount, service.ScanSnapshot.FailedCount, service.ScanSnapshot.SkippedCount, service.CachedTrackCount));

        var doc1 = await cache.LoadAsync(ct);
        var healthyEntry = doc1.Entries[cache.NormalizeKey(healthyPath)];
        var corruptEntry = doc1.Entries[cache.NormalizeKey(corruptPath)];
        Assert.False(healthyEntry.IsScanFailed);
        Assert.Equal(healthyEntry.TrackGainDb, healthyEntry.AlbumGainDb);
        Assert.True(corruptEntry.IsScanFailed);
        Assert.Null(corruptEntry.TrackGainDb);
        Assert.Null(corruptEntry.AlbumGainDb);

        await RunScanAndWaitAsync(service, new([new("AlbumMix", true, false, [healthyPath, corruptPath])]), ReplayGainScanPhase.Completed, ct);
        Assert.Equal((0, 0, 2), (service.ScanSnapshot.ScannedCount, service.ScanSnapshot.FailedCount, service.ScanSnapshot.SkippedCount));
        Assert.Equal((1, 1), (decodeCounts[healthyPath], decodeCounts[corruptPath]));

        corruptShouldFail = false;
        await RunScanAndWaitAsync(service, new([new("AlbumMix", true, true, [healthyPath, corruptPath])]), ReplayGainScanPhase.Completed, ct);
        Assert.Equal((2, 0, 2), (service.ScanSnapshot.ScannedCount, service.ScanSnapshot.FailedCount, service.CachedTrackCount));

        var doc3 = await cache.LoadAsync(ct);
        var retriedHealthy = doc3.Entries[cache.NormalizeKey(healthyPath)];
        var retriedCorrupt = doc3.Entries[cache.NormalizeKey(corruptPath)];
        Assert.False(retriedCorrupt.IsScanFailed);
        Assert.Equal(retriedHealthy.AlbumGainDb!.Value, retriedCorrupt.AlbumGainDb!.Value, 6);
    }

    [Fact]
    public async Task ScanAlbum_UnknownAlbumAndSingleTrackAlbum_FollowGroupingContract()
    {
        var ct = TestContext.Current.CancellationToken;
        var u1 = CreateDummyFile("unknown1.mp3", 10);
        var u2 = CreateDummyFile("unknown2.mp3", 12);
        var single = CreateDummyFile("single.flac", 14);

        using var cache = CreateCache();
        using var service = CreateService(cache, path =>
            new SineWaveProvider(path.EndsWith("unknown1.mp3", StringComparison.OrdinalIgnoreCase) ? 0.2f : 0.4f));

        await RunScanAndWaitAsync(service, new([
            new(null, false, false, [u1, u2]),
            new("SingleAlbum", true, false, [single]),
        ]), ReplayGainScanPhase.Completed, ct);

        var doc = await cache.LoadAsync(ct);
        var eu1 = doc.Entries[cache.NormalizeKey(u1)];
        var eu2 = doc.Entries[cache.NormalizeKey(u2)];
        var es = doc.Entries[cache.NormalizeKey(single)];

        Assert.NotNull(eu1.TrackGainDb);
        Assert.Null(eu1.AlbumGainDb);
        Assert.Null(eu1.AlbumPeak);
        Assert.NotNull(eu2.TrackGainDb);
        Assert.Null(eu2.AlbumGainDb);
        Assert.Null(eu2.AlbumPeak);
        Assert.NotNull(es.TrackGainDb);
        Assert.Equal(es.TrackGainDb, es.AlbumGainDb);
        Assert.Equal(es.TrackPeak, es.AlbumPeak);
    }

    [Fact]
    public async Task Scan_EnqueueWhileRunning_AppendsQueue_AndCancelPreservesCompletedTracksToDisk()
    {
        var ct = TestContext.Current.CancellationToken;
        var f1 = CreateDummyFile("f1.flac", 10);
        var f2 = CreateDummyFile("f2.flac", 10);
        var f3 = CreateDummyFile("f3.flac", 10);
        var (f2Started, releaseF2, f3Opened) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new ManualResetEventSlim(false), false);
        using var _ = releaseF2;

        using var cache = CreateCache();
        using var service = CreateService(cache, path =>
        {
            if (string.Equals(path, f2, StringComparison.OrdinalIgnoreCase))
                return new SineWaveProvider(0.3f, onFirstRead: () => { f2Started.TrySetResult(); releaseF2.Wait(TimeSpan.FromSeconds(5)); });
            if (string.Equals(path, f3, StringComparison.OrdinalIgnoreCase)) f3Opened = true;
            return new SineWaveProvider(0.3f);
        });

        var canceled = WaitForNextPhaseAsync(service, ReplayGainScanPhase.Canceled);
        service.EnqueueScan(new([new(null, false, false, [f1, f2])]));
        await f2Started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        service.EnqueueScan(new([new(null, false, false, [f3])]));
        Assert.Equal((3, 1), (service.ScanSnapshot.TotalCount, service.ScanSnapshot.ScannedCount));

        service.CancelScan();
        releaseF2.Set();
        await canceled.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal((ReplayGainScanPhase.Canceled, 1, 1), (service.ScanSnapshot.Phase, service.ScanSnapshot.ScannedCount, service.ScanSnapshot.CachedTrackCount));
        Assert.False(f3Opened);
        var doc = await cache.LoadAsync(ct);
        Assert.Single(doc.Entries);
        Assert.Contains(cache.NormalizeKey(f1), doc.Entries.Keys);
    }

    [Fact]
    public async Task ClearCacheAsync_EmptiesCacheAndRaisesTrackDataUpdated()
    {
        var ct = TestContext.Current.CancellationToken;
        var f1 = CreateDummyFile("cached.flac", 10);
        var activePath = CreateDummyFile("active-not-in-cache.flac", 10);

        using var cache = CreateCache();
        using var service = CreateService(cache, _ => new SineWaveProvider(0.3f));

        await RunScanAndWaitAsync(service, new([new(null, false, false, [f1])]), ReplayGainScanPhase.Completed, ct);
        Assert.Equal((1, ReplayGainScanPhase.Completed, 1), (service.CachedTrackCount, service.ScanSnapshot.Phase, service.ScanSnapshot.ScannedCount));

        service.ReportActivePlaybackState(activePath, ReplayGainTrackData.Empty, false, ReplayGainResolution.Disabled);
        IReadOnlySet<string>? updated = null;
        service.TrackDataUpdated += paths => updated = paths;

        await service.ClearCacheAsync(ct);

        Assert.Equal(
            (0, ReplayGainScanPhase.Idle, 0, 0, 0, 0, 0, (string?)null, 0),
            (service.CachedTrackCount, service.ScanSnapshot.Phase, service.ScanSnapshot.CompletedCount,
                service.ScanSnapshot.TotalCount, service.ScanSnapshot.ScannedCount, service.ScanSnapshot.SkippedCount,
                service.ScanSnapshot.FailedCount, service.ScanSnapshot.CurrentTrackName, service.ScanSnapshot.CachedTrackCount));
        Assert.NotNull(updated);
        Assert.Contains(f1, updated, StringComparer.OrdinalIgnoreCase);
        Assert.Contains(activePath, updated, StringComparer.OrdinalIgnoreCase);
        Assert.Empty((await cache.LoadAsync(ct)).Entries);
    }

    [Fact]
    public async Task ClearCacheAsync_WhileScanRunning_CancelsScanAndPreventsResurrection()
    {
        var ct = TestContext.Current.CancellationToken;
        var f1 = CreateDummyFile("c1.flac", 10);
        var f2 = CreateDummyFile("c2.flac", 10);
        var f2Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseF2 = new ManualResetEventSlim(false);

        using var cache = CreateCache();
        using var service = CreateService(cache, path =>
            string.Equals(path, f2, StringComparison.OrdinalIgnoreCase)
                ? new SineWaveProvider(0.3f, onFirstRead: () => { f2Started.TrySetResult(); releaseF2.Wait(TimeSpan.FromSeconds(5)); })
                : new SineWaveProvider(0.3f));

        service.EnqueueScan(new([new(null, false, false, [f1, f2])]));
        await f2Started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        var clearTask = service.ClearCacheAsync(ct);
        releaseF2.Set();
        await clearTask.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal(0, service.CachedTrackCount);
        Assert.Empty((await cache.LoadAsync(ct)).Entries);
    }

    [Fact]
    public async Task CancelScan_FollowedImmediatelyByEnqueueScan_RunsNewScanWithoutDroppingIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var f1 = CreateDummyFile("race1.flac", 10);
        var f2 = CreateDummyFile("race2.flac", 10);
        var f3 = CreateDummyFile("race3.flac", 10);
        var f2Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseF2 = new ManualResetEventSlim(false);

        using var cache = CreateCache();
        using var service = CreateService(cache, path =>
            string.Equals(path, f2, StringComparison.OrdinalIgnoreCase)
                ? new SineWaveProvider(0.3f, onFirstRead: () => { f2Started.TrySetResult(); releaseF2.Wait(TimeSpan.FromSeconds(5)); })
                : new SineWaveProvider(0.3f));

        service.EnqueueScan(new([new(null, false, false, [f1, f2])]));
        await f2Started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        var canceled = WaitForNextPhaseAsync(service, ReplayGainScanPhase.Canceled);
        var nextCompleted = WaitForNextRunCompletedAsync(service);

        service.CancelScan();
        service.EnqueueScan(new([new(null, false, false, [f3])]));
        releaseF2.Set();

        await canceled.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await nextCompleted.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal((ReplayGainScanPhase.Completed, 1, 2), (service.ScanSnapshot.Phase, service.ScanSnapshot.ScannedCount, service.CachedTrackCount));
        var doc = await cache.LoadAsync(ct);
        Assert.Equal(2, doc.Entries.Count);
        Assert.Contains(cache.NormalizeKey(f1), doc.Entries.Keys);
        Assert.Contains(cache.NormalizeKey(f3), doc.Entries.Keys);
    }

    [Fact]
    public async Task ClearCacheAsync_WithConcurrentEnqueueScan_DoesNotDropCommittedCountOrLeaveStaleEpoch()
    {
        var ct = TestContext.Current.CancellationToken;
        var f1 = CreateDummyFile("epoch1.flac", 10);
        var f2 = CreateDummyFile("epoch2.flac", 10);
        var clearEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseClear = new ManualResetEventSlim(false);

        using var innerCache = CreateCache();
        using var cache = new BlockingReplayGainCache(innerCache, clearEntered, releaseClear);
        using var service = CreateService(cache, _ => new SineWaveProvider(0.3f));

        await RunScanAndWaitAsync(service, new([new(null, false, false, [f1])]), ReplayGainScanPhase.Completed, ct);
        Assert.Equal(1, service.CachedTrackCount);

        var clearTask = service.ClearCacheAsync(ct);
        await clearEntered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        var nextCompleted = WaitForNextRunCompletedAsync(service);
        service.EnqueueScan(new([new(null, false, false, [f2])]));
        releaseClear.Set();

        await clearTask.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await nextCompleted.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal((ReplayGainScanPhase.Completed, 1, 1), (service.ScanSnapshot.Phase, service.ScanSnapshot.ScannedCount, service.CachedTrackCount));
        var doc = await innerCache.LoadAsync(ct);
        Assert.Single(doc.Entries);
        Assert.Contains(innerCache.NormalizeKey(f2), doc.Entries.Keys);
    }

    [Fact]
    public async Task CleanupAsync_CancelsRunningScanAndFlushesCompletedEntries()
    {
        var ct = TestContext.Current.CancellationToken;
        var f1 = CreateDummyFile("clean1.flac", 10);
        var f2 = CreateDummyFile("clean2.flac", 10);
        var f3 = CreateDummyFile("clean3.flac", 10);
        var f2Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseF2 = new ManualResetEventSlim(false);
        var f3Opened = false;

        using var cache = CreateCache();
        using var service = CreateService(cache, path =>
        {
            if (string.Equals(path, f2, StringComparison.OrdinalIgnoreCase))
                return new SineWaveProvider(0.3f, onFirstRead: () => { f2Started.TrySetResult(); releaseF2.Wait(TimeSpan.FromSeconds(5)); });
            if (string.Equals(path, f3, StringComparison.OrdinalIgnoreCase)) f3Opened = true;
            return new SineWaveProvider(0.3f);
        });

        service.EnqueueScan(new([new(null, false, false, [f1, f2, f3])]));
        await f2Started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

        var cleanupTask = service.CleanupAsync();
        releaseF2.Set();
        await cleanupTask.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal((ReplayGainScanPhase.Canceled, 1), (service.ScanSnapshot.Phase, service.ScanSnapshot.ScannedCount));
        Assert.False(f3Opened);
        var doc = await cache.LoadAsync(ct);
        Assert.Single(doc.Entries);
        Assert.Contains(cache.NormalizeKey(f1), doc.Entries.Keys);
    }

    private JsonReplayGainCache CreateCache() => new(new DPlayerDataPaths { Root = _dir });

    private static ReplayGainService CreateService(
        IReplayGainCache cache,
        Func<string, ISampleProvider> decoderFactory,
        Func<string, ReplayGainTrackData>? fileTagReader = null) =>
        new(cache, new FakeAudioDecoder(decoderFactory), fileTagReader ?? (_ => ReplayGainTrackData.Empty), maxScanConcurrency: 1);

    private string CreateDummyFile(string name, int bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static async Task RunScanAndWaitAsync(
        IReplayGainService service,
        ReplayGainScanRequest request,
        ReplayGainScanPhase target,
        CancellationToken ct)
    {
        var waitTask = WaitForNextPhaseAsync(service, target);
        service.EnqueueScan(request);
        await waitTask.WaitAsync(TimeSpan.FromSeconds(5), ct);
    }

    private static Task WaitForNextPhaseAsync(IReplayGainService service, ReplayGainScanPhase target)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(ReplayGainScanSnapshot snap)
        {
            if (snap.Phase != target) return;
            service.ScanStateChanged -= Handler;
            tcs.TrySetResult();
        }

        service.ScanStateChanged += Handler;
        return tcs.Task;
    }

    private static Task WaitForNextRunCompletedAsync(IReplayGainService service)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sawRunning = false;
        void Handler(ReplayGainScanSnapshot snap)
        {
            if (snap.Phase == ReplayGainScanPhase.Running) { sawRunning = true; return; }
            if (!sawRunning || snap.Phase != ReplayGainScanPhase.Completed) return;
            service.ScanStateChanged -= Handler;
            tcs.TrySetResult();
        }

        service.ScanStateChanged += Handler;
        return tcs.Task;
    }

    private sealed class BlockingReplayGainCache(
        IReplayGainCache inner,
        TaskCompletionSource clearEntered,
        ManualResetEventSlim releaseClear) : IReplayGainCache
    {
        public Task<ReplayGainCacheDocument> LoadAsync(CancellationToken ct = default) => inner.LoadAsync(ct);
        public Task SaveAsync(ReplayGainCacheDocument document, CancellationToken ct = default) => inner.SaveAsync(document, ct);
        public string NormalizeKey(string filePath) => inner.NormalizeKey(filePath);
        public void Dispose() { }

        public Task ClearAsync(CancellationToken ct = default) => Task.Run(async () =>
        {
            clearEntered.TrySetResult();
            releaseClear.Wait(TimeSpan.FromSeconds(5), ct);
            await inner.ClearAsync(ct).ConfigureAwait(false);
        }, ct);
    }

    private sealed class FakeAudioDecoder(Func<string, ISampleProvider> factory) : IReplayGainAudioDecoder
    {
        public ISampleProvider Open(string filePath, out IDisposable owner)
        {
            owner = new NoopDisposable();
            return factory(filePath);
        }
    }

    private sealed class NoopDisposable : IDisposable { public void Dispose() { } }

    private sealed class SineWaveProvider(
        float amplitude,
        int sampleRate = 48_000,
        int channels = 2,
        int totalFrames = 24_000,
        Action? onFirstRead = null) : ISampleProvider
    {
        private readonly WaveFormat _waveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        private int _frameIndex;
        private bool _firstReadInvoked;

        public WaveFormat WaveFormat => _waveFormat;

        public int Read(Span<float> buffer)
        {
            if (!_firstReadInvoked) { _firstReadInvoked = true; onFirstRead?.Invoke(); }
            var remainingFrames = totalFrames - _frameIndex;
            if (remainingFrames <= 0) return 0;

            var framesToWrite = Math.Min(remainingFrames, buffer.Length / channels);
            for (var f = 0; f < framesToWrite; f++)
            {
                var sample = amplitude * MathF.Sin(2f * MathF.PI * 1000f * (_frameIndex + f) / sampleRate);
                var baseIdx = f * channels;
                for (var ch = 0; ch < channels; ch++) buffer[baseIdx + ch] = sample;
            }

            _frameIndex += framesToWrite;
            return framesToWrite * channels;
        }
    }
}
