using System.Diagnostics;
using System.IO;
using System.Reflection;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.ReplayGain;
using NAudio.Wave;
using Xunit;

namespace DPlayer.Tests.Services.ReplayGain;

public sealed class ReplayGainPerformancePipelineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"dplayer-rg-perf-{Guid.NewGuid():N}");

    public ReplayGainPerformancePipelineTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch { /* best-effort cleanup */ }
    }

    [Fact]
    public async Task LazyWorkerPool_AllCachedAndSingleUncached_SpawnsAtMostOneWorker_AndSkipsDuplicateLookups()
    {
        var ct = TestContext.Current.CancellationToken;
        var a1 = CreateDummyFile("lz-a1.flac", 10);
        var a2 = CreateDummyFile("lz-a2.flac", 10);
        var b1 = CreateDummyFile("lz-b1.flac", 10);
        var s1 = CreateDummyFile("lz-s1.flac", 10);
        var failed = CreateDummyFile("lz-fail.flac", 10);
        var cold = CreateDummyFile("lz-cold.flac", 10);

        var entries = new Dictionary<string, ReplayGainCacheEntry>(StringComparer.OrdinalIgnoreCase);
        void Put(string p, double? tg, double? ag, bool isFailed = false)
        {
            var fi = new FileInfo(p);
            entries[p] = new(fi.Length, fi.LastWriteTimeUtc.Ticks, tg, tg is null ? null : 0.85, ag, ag is null ? null : 0.90, isFailed);
        }
        Put(a1, -5.0, -5.5); Put(a2, -6.0, -5.5); Put(b1, -4.0, -4.0); Put(s1, -3.5, null); Put(failed, null, null, isFailed: true);

        int scanned = 0, skipped = 0, failedCount = 0, tagReads = 0, decodeCalls = 0, cacheLookups = 0;
        ReplayGainScanWorkerPool CreatePool(int maxConcurrency) => new(
            new FakeAudioDecoder(_ => { Interlocked.Increment(ref decodeCalls); return new SineWaveProvider(0.25f, totalFrames: 2_400); }),
            _ => { Interlocked.Increment(ref tagReads); return ReplayGainTrackData.Empty; },
            (path, size, ticks) => { Interlocked.Increment(ref cacheLookups); return entries.TryGetValue(path, out var e) && e.FileSizeBytes == size && e.LastWriteTimeUtcTicks == ticks ? e : null; },
            (path, entry, _) => { lock (entries) entries[path] = entry; return true; },
            (_, _) => { }, _ => { },
            (sc, sk, fl) => { Interlocked.Add(ref scanned, sc); Interlocked.Add(ref skipped, sk); Interlocked.Add(ref failedCount, fl); },
            maxConcurrency, runEpoch: 1, ct);

        var allCachedPool = CreatePool(maxConcurrency: 6);
        await allCachedPool.RunAsync([
            new("Empty", true, false, []),
            new("AlbumA", true, false, [a1, a2]),
            new("SingleAlbumB", true, false, [b1]),
            new(null, false, false, [s1, failed]),
        ]);
        Assert.Equal((1, 0, 5, 0, 0, 0), (allCachedPool.SpawnedWorkerCount, scanned, skipped, failedCount, tagReads, decodeCalls));

        scanned = skipped = failedCount = tagReads = decodeCalls = cacheLookups = 0;
        var mixedSinglePool = CreatePool(maxConcurrency: 6);
        await mixedSinglePool.RunAsync([new(null, false, false, [s1, failed, cold])]);
        Assert.Equal((1, 1, 2, 0, 1, 1, 3), (mixedSinglePool.SpawnedWorkerCount, scanned, skipped, failedCount, tagReads, decodeCalls, cacheLookups));
    }

    [Fact]
    public async Task CachedTracks_SkipTagReaderEntirely_ForBothSingleTrackAndAlbumCompleteness()
    {
        var ct = TestContext.Current.CancellationToken;
        var single = CreateDummyFile("single.flac", 12);
        var a1 = CreateDummyFile("a1.flac", 14);
        var a2 = CreateDummyFile("a2.flac", 16);
        var failed = CreateDummyFile("failed.flac", 18);

        var (sInfo, a1Info, a2Info, fInfo) = (new FileInfo(single), new FileInfo(a1), new FileInfo(a2), new FileInfo(failed));
        using var cache = CreateCache();
        await cache.SaveAsync(new ReplayGainCacheDocument
        {
            Entries = new(StringComparer.OrdinalIgnoreCase)
            {
                [cache.NormalizeKey(single)] = new(sInfo.Length, sInfo.LastWriteTimeUtc.Ticks, -4.5, 0.85, null, null),
                [cache.NormalizeKey(a1)] = new(a1Info.Length, a1Info.LastWriteTimeUtc.Ticks, -5.0, 0.90, -5.5, 0.95),
                [cache.NormalizeKey(a2)] = new(a2Info.Length, a2Info.LastWriteTimeUtc.Ticks, -6.0, 0.95, -5.5, 0.95),
                [cache.NormalizeKey(failed)] = new(fInfo.Length, fInfo.LastWriteTimeUtc.Ticks, null, null, null, null, IsScanFailed: true),
            },
        }, ct);

        int tagReads = 0, decodeCalls = 0;
        using var service = new ReplayGainService(
            cache,
            new FakeAudioDecoder(_ => { Interlocked.Increment(ref decodeCalls); return new SineWaveProvider(0.3f); }),
            fileTagReader: _ => { Interlocked.Increment(ref tagReads); return ReplayGainTrackData.Empty; },
            maxScanConcurrency: 2);

        await service.EnsureCacheLoadedAsync(ct);
        await RunScanAndWaitAsync(service, new([
            new(null, ComputeAlbumGain: false, ForceRetryFailed: false, [single, failed]),
            new("CachedAlbum", ComputeAlbumGain: true, ForceRetryFailed: false, [a1, a2]),
        ]), ReplayGainScanPhase.Completed, ct);

        Assert.Equal((4, 0, 0, 0), (service.ScanSnapshot.SkippedCount, service.ScanSnapshot.ScannedCount, decodeCalls, tagReads));

        // ForceRetryFailed must still bypass failed sentinel, consult tags, and decode.
        await RunScanAndWaitAsync(service, new([new(null, false, true, [failed])]), ReplayGainScanPhase.Completed, ct);
        Assert.Equal((1, 1), (service.ScanSnapshot.ScannedCount, decodeCalls));
        Assert.True(tagReads >= 1);
    }

    [Fact]
    public async Task CrossAlbumFlattenedPool_RunsMultipleSingleTrackAlbumsConcurrently_AndMergesAlbumEnergiesInOriginalOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var sa1 = CreateDummyFile("sa1.flac", 10);
        var sa2 = CreateDummyFile("sa2.flac", 10);
        var sa3 = CreateDummyFile("sa3.flac", 10);

        using var allThreeEntered = new CountdownEvent(3);
        var sawNonPoolBelowNormal = true;
        var lockObj = new Lock();

        using var cache1 = CreateCache();
        using var service1 = new ReplayGainService(
            cache1,
            new FakeAudioDecoder(_ =>
            {
                var thread = Thread.CurrentThread;
                lock (lockObj)
                {
                    if (thread.IsThreadPoolThread || thread.Priority != ThreadPriority.BelowNormal)
                        sawNonPoolBelowNormal = false;
                }

                return new SineWaveProvider(0.25f, onFirstRead: () =>
                {
                    allThreeEntered.Signal();
                    Assert.True(allThreeEntered.Wait(TimeSpan.FromSeconds(5), ct), "3 single-track albums did not run concurrently.");
                });
            }),
            fileTagReader: _ => ReplayGainTrackData.Empty,
            maxScanConcurrency: 3);

        await RunScanAndWaitAsync(service1, new([
            new("SingleAlbum1", true, false, [sa1]),
            new("SingleAlbum2", true, false, [sa2]),
            new("SingleAlbum3", true, false, [sa3]),
        ]), ReplayGainScanPhase.Completed, ct);

        Assert.True(sawNonPoolBelowNormal, "Scan workers must run on dedicated ThreadPriority.BelowNormal background threads.");
        Assert.Equal(3, service1.ScanSnapshot.ScannedCount);

        var tracks = Enumerable.Range(0, 4).Select(i => CreateDummyFile($"ord{i}.flac", 10 + i)).ToArray();
        var amplitudes = new[] { 0.002f, 0.70f, 0.015f, 0.45f };
        var frameCounts = new[] { 24_000, 48_000, 28_800, 38_400 };
        var expected = Enumerable.Range(0, 4).Select(i => AnalyzeSine(amplitudes[i], 48_000, 2, frameCounts[i])).ToArray();
        var expectedGain = EbuR128Analyzer.ComputeAlbumReplayGain2Db(expected)!.Value;
        var expectedPeak = expected.Max(a => a.TruePeak);

        var runA = await RunOrderedCompletionAlbumAsync(tracks, amplitudes, frameCounts, [3, 1, 2, 0], ct);
        var runB = await RunOrderedCompletionAlbumAsync(tracks, amplitudes, frameCounts, [0, 2, 1, 3], ct);

        Assert.Equal(BitConverter.DoubleToInt64Bits(expectedGain), BitConverter.DoubleToInt64Bits(runA.AlbumGainDb));
        Assert.Equal(BitConverter.DoubleToInt64Bits(expectedGain), BitConverter.DoubleToInt64Bits(runB.AlbumGainDb));
        Assert.Equal(expectedPeak, runA.AlbumPeak, 12);
        Assert.Equal(expectedPeak, runB.AlbumPeak, 12);
    }

    [Fact]
    public async Task DebouncedFlush_BatchesMultipleAlbumsIntoSingleSave_AndFlushesPartialDirtyEntriesOnCancel()
    {
        var ct = TestContext.Current.CancellationToken;

        // Part A: 6 albums x 2 tracks + 5 singles = 17 tracks (< 50, < 5s) => exactly 1 compact JSON save.
        var groups = Enumerable.Range(0, 6)
            .Select(a => new ReplayGainScanGroup($"Album{a}", true, false,
                [CreateDummyFile($"batch-a{a}-1.flac", 10), CreateDummyFile($"batch-a{a}-2.flac", 10)]))
            .Append(new(null, false, false, Enumerable.Range(0, 5).Select(i => CreateDummyFile($"batch-s{i}.flac", 10)).ToArray()))
            .ToList();

        var dirA = Path.Combine(_dir, "cache-a");
        using var innerA = new JsonReplayGainCache(new DPlayerDataPaths { Root = dirA });
        using var countingA = new CountingReplayGainCache(innerA);
        using var serviceA = new ReplayGainService(
            countingA, new FakeAudioDecoder(_ => new SineWaveProvider(0.3f, totalFrames: 4_800)), _ => ReplayGainTrackData.Empty, 3);

        await RunScanAndWaitAsync(serviceA, new(groups), ReplayGainScanPhase.Completed, ct);
        Assert.Equal((1, 17), (countingA.SaveCallCount, countingA.LastSavedEntryCount));
        var rawJson = await File.ReadAllTextAsync(Path.Combine(dirA, "replaygain-cache.json"), ct);
        Assert.DoesNotContain('\n', rawJson);
        Assert.DoesNotContain('\r', rawJson);
        Assert.Equal(17, (await innerA.LoadAsync(ct)).Entries.Count);

        // Part B: 55 singles crosses the 50-entry threshold, triggering an intermediate save before final flush.
        var manyPaths = Enumerable.Range(0, 55).Select(i => CreateDummyFile($"many-{i:D2}.flac", 10)).ToArray();
        var dirB = Path.Combine(_dir, "cache-b");
        using var innerB = new JsonReplayGainCache(new DPlayerDataPaths { Root = dirB });
        using var countingB = new CountingReplayGainCache(innerB);
        using var serviceB = new ReplayGainService(
            countingB, new FakeAudioDecoder(_ => new SineWaveProvider(0.25f, totalFrames: 2_400)), _ => ReplayGainTrackData.Empty, 2);

        await RunScanAndWaitAsync(serviceB, new([new(null, false, false, manyPaths)]), ReplayGainScanPhase.Completed, ct);
        Assert.True(countingB.SaveCallCount >= 2, $"Expected >= 2 saves for 55 dirty entries, got {countingB.SaveCallCount}.");
        Assert.Equal(55, (await innerB.LoadAsync(ct)).Entries.Count);

        // Part C (Review Focus #4): Canceling after 3 completed tracks (< 50, < 5s) must flush those 3 entries.
        var cancelPaths = Enumerable.Range(0, 10).Select(i => CreateDummyFile($"cancel-{i:D2}.flac", 10)).ToArray();
        var dirC = Path.Combine(_dir, "cache-c");
        using var innerC = new JsonReplayGainCache(new DPlayerDataPaths { Root = dirC });
        using var countingC = new CountingReplayGainCache(innerC);
        var scannedOnCancel = await RunAndCancelAtAsync(countingC, new([new(null, false, false, cancelPaths)]), cancelPaths[3], ct);

        Assert.Equal((3, 1), (scannedOnCancel, countingC.SaveCallCount));
        var docC = await innerC.LoadAsync(ct);
        Assert.Equal(3, docC.Entries.Count);
        for (var i = 0; i < 3; i++) Assert.Contains(innerC.NormalizeKey(cancelPaths[i]), docC.Entries.Keys);

        // Part D: Mid-album cancel preserves existing valid AlbumGainDb instead of overwriting with partial album level.
        var partA = CreateDummyFile("partial-a.flac", 10);
        var partB = CreateDummyFile("partial-b.flac", 10);
        var partAInfo = new FileInfo(partA);
        var dirD = Path.Combine(_dir, "cache-d");
        using var innerD = new JsonReplayGainCache(new DPlayerDataPaths { Root = dirD });
        await innerD.SaveAsync(new ReplayGainCacheDocument
        {
            Entries = new(StringComparer.OrdinalIgnoreCase)
            {
                [innerD.NormalizeKey(partA)] = new(partAInfo.Length, partAInfo.LastWriteTimeUtc.Ticks, null, null, -7.75, 0.88),
            },
        }, ct);

        await RunAndCancelAtAsync(innerD, new([new("PartialAlbum", true, false, [partA, partB])]), partB, ct);
        var entryPartA = (await innerD.LoadAsync(ct)).Entries[innerD.NormalizeKey(partA)];
        Assert.NotNull(entryPartA.TrackGainDb);
        Assert.Equal((-7.75, 0.88), (entryPartA.AlbumGainDb, entryPartA.AlbumPeak));
    }

    [Fact]
    public async Task FailedDecode_RecordsFailedSentinel_WhileSiblingAlbumTracksCompleteCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        var ok1 = CreateDummyFile("sibling-ok1.flac", 10);
        var bad = CreateDummyFile("sibling-bad.flac", 10);
        var ok2 = CreateDummyFile("sibling-ok2.flac", 10);

        var expectedOk1 = AnalyzeSine(0.2f, 48_000, 2, 24_000);
        var expectedOk2 = AnalyzeSine(0.6f, 48_000, 2, 24_000);
        var expectedAlbumGain = EbuR128Analyzer.ComputeAlbumReplayGain2Db([expectedOk1, expectedOk2])!.Value;
        var expectedAlbumPeak = Math.Max(expectedOk1.TruePeak, expectedOk2.TruePeak);

        var decodeCount = 0;
        using var cache = CreateCache();
        using var service = new ReplayGainService(
            cache,
            new FakeAudioDecoder(path =>
            {
                Interlocked.Increment(ref decodeCount);
                if (string.Equals(path, bad, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Simulated decode failure");

                return new SineWaveProvider(string.Equals(path, ok1, StringComparison.OrdinalIgnoreCase) ? 0.2f : 0.6f, 48_000, 2, 24_000);
            }),
            _ => ReplayGainTrackData.Empty,
            maxScanConcurrency: 3);

        await RunScanAndWaitAsync(service, new([new("MixedAlbum", true, false, [ok1, bad, ok2])]), ReplayGainScanPhase.Completed, ct);
        Assert.Equal((2, 1, 0, 2), (service.ScanSnapshot.ScannedCount, service.ScanSnapshot.FailedCount, service.ScanSnapshot.SkippedCount, service.CachedTrackCount));

        var doc = await cache.LoadAsync(ct);
        var (badEntry, ok1Entry, ok2Entry) = (doc.Entries[cache.NormalizeKey(bad)], doc.Entries[cache.NormalizeKey(ok1)], doc.Entries[cache.NormalizeKey(ok2)]);
        Assert.True(badEntry.IsScanFailed);
        Assert.Null(badEntry.TrackGainDb);
        Assert.Null(badEntry.AlbumGainDb);
        Assert.False(ok1Entry.IsScanFailed || ok2Entry.IsScanFailed);
        Assert.Equal(expectedAlbumGain, ok1Entry.AlbumGainDb!.Value, 12);
        Assert.Equal(expectedAlbumGain, ok2Entry.AlbumGainDb!.Value, 12);
        Assert.Equal(expectedAlbumPeak, ok1Entry.AlbumPeak!.Value, 12);
        Assert.Equal(expectedAlbumPeak, ok2Entry.AlbumPeak!.Value, 12);

        var previousDecodes = decodeCount;
        await RunScanAndWaitAsync(service, new([new("MixedAlbum", true, false, [ok1, bad, ok2])]), ReplayGainScanPhase.Completed, ct);
        Assert.Equal((3, previousDecodes), (service.ScanSnapshot.SkippedCount, decodeCount));
    }

    [Fact]
    public void WavDirectDecoder_MatchesMediaFoundationAnalysis_AndAvoidsLohBufferSize()
    {
        var ct = TestContext.Current.CancellationToken;
        var floatLenField = typeof(ReplayGainOfflineDecoder).GetField("DecodeBufferLength", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(floatLenField);
        var floatLen = (int)floatLenField!.GetRawConstantValue()!;
        Assert.True(floatLen <= 16_384 && floatLen * sizeof(float) < 85_000,
            $"DecodeBufferLength={floatLen} floats ({floatLen * sizeof(float)} bytes) must stay below LOH threshold.");

        var pcm16Wav = WriteSineWav("pcm16.wav", WaveFormat.CreateCustomFormat(WaveFormatEncoding.Pcm, 48_000, 2, 48_000 * 4, 4, 16), 0.35f, 24_000);
        var float32Wav = WriteSineWav("float32.wav", WaveFormat.CreateIeeeFloatWaveFormat(44_100, 2), 0.45f, 22_050);
        var corruptWav = CreateDummyFile("corrupt.wav", 64);

        var decoder = new MediaFoundationReplayGainDecoder();
        foreach (var wavPath in new[] { pcm16Wav, float32Wav })
        {
            var direct = ReplayGainOfflineDecoder.DecodeAndAnalyze(decoder, wavPath, ct);
            var mf = AnalyzeViaMediaFoundation(wavPath);
            Assert.NotNull(direct?.IntegratedLufs);
            Assert.NotNull(mf.IntegratedLufs);
            Assert.Equal(mf.IntegratedLufs!.Value, direct!.IntegratedLufs!.Value, 5);
            Assert.Equal(mf.ReplayGain2Db!.Value, direct.ReplayGain2Db!.Value, 5);
            Assert.Equal(mf.TruePeak, direct.TruePeak, 5);
        }

        Assert.ThrowsAny<Exception>(() => ReplayGainOfflineDecoder.DecodeAndAnalyze(decoder, corruptWav, ct));
    }

    [Fact]
    public async Task ScanStateChanged_ThrottlesHighFrequencyRunningUpdates_WhileDeliveringTerminalEventImmediately()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = Enumerable.Range(0, 150).Select(i => CreateDummyFile($"throttle-{i:D3}.flac", 10)).ToArray();

        var runningEvents = 0;
        var terminalDelivered = new TaskCompletionSource<(ReplayGainScanSnapshot Snapshot, long Timestamp)>(TaskCreationOptions.RunContinuationsAsynchronously);
        long lastDecodeTs = 0;

        using var cache = CreateCache();
        using var service = new ReplayGainService(
            cache,
            new FakeAudioDecoder(path =>
            {
                if (string.Equals(path, paths[^1], StringComparison.OrdinalIgnoreCase))
                    Volatile.Write(ref lastDecodeTs, Stopwatch.GetTimestamp());
                return new SineWaveProvider(0.25f, totalFrames: 480);
            }),
            _ => ReplayGainTrackData.Empty,
            maxScanConcurrency: 1);

        service.ScanStateChanged += snap =>
        {
            if (snap.Phase == ReplayGainScanPhase.Running) Interlocked.Increment(ref runningEvents);
            else if (snap.Phase == ReplayGainScanPhase.Completed) terminalDelivered.TrySetResult((snap, Stopwatch.GetTimestamp()));
        };

        service.EnqueueScan(new([new(null, false, false, paths)]));
        var (terminal, terminalTs) = await terminalDelivered.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);

        Assert.Equal((150, 150), (terminal.CompletedCount, terminal.ScannedCount));
        Assert.True(runningEvents <= 15, $"Expected throttled Running events (<= 15 for fast 150-track scan), got {runningEvents}.");
        if (Volatile.Read(ref lastDecodeTs) is var lastTs and > 0 && terminalTs >= lastTs)
            Assert.True(Stopwatch.GetElapsedTime(lastTs, terminalTs).TotalMilliseconds < 1_000);
    }

    [Fact]
    public async Task DecoderThrowingOnCancellation_DoesNotCrashWorkerOrRecordFailedSentinel()
    {
        var ct = TestContext.Current.CancellationToken;
        var (ok, throwOce, throwIo) = (CreateDummyFile("cancel-ok.flac", 10), CreateDummyFile("cancel-oce.flac", 10), CreateDummyFile("cancel-io.flac", 10));
        using var bothEntered = new CountdownEvent(2);
        using var release = new ManualResetEventSlim(false);

        using var cache = CreateCache();
        using var service = new ReplayGainService(
            cache,
            new FakeAudioDecoder(path =>
            {
                if (string.Equals(path, ok, StringComparison.OrdinalIgnoreCase)) return new SineWaveProvider(0.25f, totalFrames: 4_800);
                return new SineWaveProvider(0.25f, totalFrames: 4_800, onFirstRead: () =>
                {
                    bothEntered.Signal();
                    release.Wait(TimeSpan.FromSeconds(5));
                    if (string.Equals(path, throwOce, StringComparison.OrdinalIgnoreCase))
                        throw new OperationCanceledException("Simulated decoder cancel.");
                    throw new IOException("Simulated COM/IO abort raced with cancel.");
                });
            }),
            _ => ReplayGainTrackData.Empty,
            maxScanConcurrency: 3);

        var canceledWait = WaitForNextPhaseAsync(service, ReplayGainScanPhase.Canceled);
        // Covers both ProcessSingleTrack (throwOce) and ProcessAlbumTrack (throwIo) cancellation races.
        service.EnqueueScan(new([new(null, false, false, [ok, throwOce]), new("CancelAlbum", true, false, [throwIo])]));
        Assert.True(bothEntered.Wait(TimeSpan.FromSeconds(5), ct));
        Assert.True(SpinWait.SpinUntil(() => service.ScanSnapshot.ScannedCount >= 1, TimeSpan.FromSeconds(5)));

        service.CancelScan();
        release.Set();
        await canceledWait.WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal((1, 0), (service.ScanSnapshot.ScannedCount, service.ScanSnapshot.FailedCount));
        var doc = await cache.LoadAsync(ct);
        Assert.Single(doc.Entries);
        Assert.Contains(cache.NormalizeKey(ok), doc.Entries.Keys);
    }

    [Fact]
    public async Task Dispose_WithoutCleanupAsync_FlushesPendingDirtyEntriesUnderSingleThreadedSyncContext()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = Enumerable.Range(0, 5).Select(i => CreateDummyFile($"disp-{i}.flac", 10)).ToArray();
        var track3Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseTrack3 = new ManualResetEventSlim(false);
        using var innerCache = CreateCache();
        using var countingCache = new CountingReplayGainCache(innerCache);
        var service = new ReplayGainService(
            countingCache,
            new FakeAudioDecoder(path => string.Equals(path, paths[3], StringComparison.OrdinalIgnoreCase)
                ? new SineWaveProvider(0.3f, totalFrames: 4_800, onFirstRead: () => { track3Started.TrySetResult(); releaseTrack3.Wait(TimeSpan.FromSeconds(5)); })
                : new SineWaveProvider(0.3f, totalFrames: 4_800)),
            _ => ReplayGainTrackData.Empty,
            maxScanConcurrency: 1);
        service.EnqueueScan(new([new(null, false, false, paths)]));
        await track3Started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal(0, countingCache.SaveCallCount);
        var prevContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new UnpumpedSingleThreadSyncContext());
        try { _ = Task.Run(() => { Thread.Sleep(100); releaseTrack3.Set(); }, ct); service.Dispose(); service.Dispose(); }
        finally { SynchronizationContext.SetSynchronizationContext(prevContext); }
        Assert.Equal(1, countingCache.SaveCallCount);
        var doc = await innerCache.LoadAsync(ct);
        Assert.Equal(3, doc.Entries.Count);
        for (var i = 0; i < 3; i++) Assert.Contains(innerCache.NormalizeKey(paths[i]), doc.Entries.Keys);
    }

    private sealed class UnpumpedSingleThreadSyncContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { }
        public override void Send(SendOrPostCallback d, object? state) => throw new InvalidOperationException("Blocked UI context.");
    }
    private async Task<int> RunAndCancelAtAsync(IReplayGainCache cache, ReplayGainScanRequest request, string pausePath, CancellationToken ct)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim(false);
        using var service = new ReplayGainService(
            cache,
            new FakeAudioDecoder(path => string.Equals(path, pausePath, StringComparison.OrdinalIgnoreCase)
                ? new SineWaveProvider(0.3f, totalFrames: 4_800, onFirstRead: () => { started.TrySetResult(); release.Wait(TimeSpan.FromSeconds(5)); })
                : new SineWaveProvider(0.3f, totalFrames: 4_800)),
            _ => ReplayGainTrackData.Empty,
            maxScanConcurrency: 1);
        var canceledWait = WaitForNextPhaseAsync(service, ReplayGainScanPhase.Canceled);
        service.EnqueueScan(request);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        service.CancelScan();
        release.Set();
        await canceledWait.WaitAsync(TimeSpan.FromSeconds(5), ct);
        return service.ScanSnapshot.ScannedCount;
    }

    private async Task<(double AlbumGainDb, double AlbumPeak)> RunOrderedCompletionAlbumAsync(
        string[] tracks, float[] amplitudes, int[] frameCounts, int[] completionOrder, CancellationToken ct)
    {
        using var cache = new JsonReplayGainCache(new DPlayerDataPaths { Root = Path.Combine(_dir, $"order-{Guid.NewGuid():N}") });
        var gates = tracks.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var entered = tracks.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        using var service = new ReplayGainService(
            cache,
            new FakeAudioDecoder(path =>
            {
                var idx = Array.FindIndex(tracks, p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
                return new SineWaveProvider(amplitudes[idx], 48_000, 2, frameCounts[idx],
                    onFirstRead: () => { entered[idx].TrySetResult(); gates[idx].Task.Wait(TimeSpan.FromSeconds(5), ct); });
            }),
            _ => ReplayGainTrackData.Empty,
            maxScanConcurrency: 4);
        var completedWait = WaitForNextPhaseAsync(service, ReplayGainScanPhase.Completed);
        service.EnqueueScan(new([new("OrderedAlbum", true, false, tracks)]));
        await Task.WhenAll(entered.Select(e => e.Task)).WaitAsync(TimeSpan.FromSeconds(5), ct);
        foreach (var idx in completionOrder) { gates[idx].TrySetResult(); await Task.Delay(25, ct); }
        await completedWait.WaitAsync(TimeSpan.FromSeconds(5), ct);
        var entry0 = (await cache.LoadAsync(ct)).Entries[cache.NormalizeKey(tracks[0])];
        return (entry0.AlbumGainDb!.Value, entry0.AlbumPeak!.Value);
    }

    private JsonReplayGainCache CreateCache() => new(new DPlayerDataPaths { Root = _dir });
    private string CreateDummyFile(string name, int bytes) { var path = Path.Combine(_dir, name); File.WriteAllBytes(path, new byte[bytes]); return path; }
    private string WriteSineWav(string name, WaveFormat format, float amplitude, int frames)
    {
        var path = Path.Combine(_dir, name);
        using var writer = new WaveFileWriter(path, format);
        var samples = new float[frames * format.Channels];
        for (var f = 0; f < frames; f++)
        {
            var s = amplitude * MathF.Sin(2f * MathF.PI * 1000f * f / format.SampleRate);
            for (var ch = 0; ch < format.Channels; ch++) samples[f * format.Channels + ch] = s;
        }
        writer.WriteSamples(samples, 0, samples.Length);
        return path;
    }
    private static EbuR128TrackAnalysis AnalyzeSine(float amplitude, int sampleRate, int channels, int frames) => AnalyzeProvider(new SineWaveProvider(amplitude, sampleRate, channels, frames));
    private static EbuR128TrackAnalysis AnalyzeViaMediaFoundation(string path)
    { using var reader = new MediaFoundationReader(path, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true }); return AnalyzeProvider(reader.ToSampleProvider()); }
    private static EbuR128TrackAnalysis AnalyzeProvider(ISampleProvider provider)
    {
        var analyzer = new EbuR128Analyzer(provider.WaveFormat.SampleRate, provider.WaveFormat.Channels);
        var buf = new float[8192];
        int read;
        while ((read = provider.Read(buf)) > 0) analyzer.Process(buf.AsSpan(0, read));
        return analyzer.Complete();
    }
    private static async Task RunScanAndWaitAsync(IReplayGainService service, ReplayGainScanRequest request, ReplayGainScanPhase target, CancellationToken ct)
    { var waitTask = WaitForNextPhaseAsync(service, target); service.EnqueueScan(request); await waitTask.WaitAsync(TimeSpan.FromSeconds(10), ct); }
    private static Task WaitForNextPhaseAsync(IReplayGainService service, ReplayGainScanPhase target)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(ReplayGainScanSnapshot snap) { if (snap.Phase != target) return; service.ScanStateChanged -= Handler; tcs.TrySetResult(); }
        service.ScanStateChanged += Handler;
        return tcs.Task;
    }

    private sealed class CountingReplayGainCache(IReplayGainCache inner) : IReplayGainCache
    {
        private int _saveCallCount, _lastSavedEntryCount;
        public int SaveCallCount => Volatile.Read(ref _saveCallCount);
        public int LastSavedEntryCount => Volatile.Read(ref _lastSavedEntryCount);
        public Task<ReplayGainCacheDocument> LoadAsync(CancellationToken ct = default) => inner.LoadAsync(ct);
        public Task ClearAsync(CancellationToken ct = default) => inner.ClearAsync(ct);
        public string NormalizeKey(string filePath) => inner.NormalizeKey(filePath);
        public void Dispose() { }
        public Task SaveAsync(ReplayGainCacheDocument document, CancellationToken ct = default)
        { Interlocked.Increment(ref _saveCallCount); Volatile.Write(ref _lastSavedEntryCount, document.Entries?.Count ?? 0); return inner.SaveAsync(document, ct); }
    }
    private sealed class FakeAudioDecoder(Func<string, ISampleProvider> factory) : IReplayGainAudioDecoder
    { public ISampleProvider Open(string filePath, out IDisposable owner) { owner = new NoopDisposable(); return factory(filePath); } }
    private sealed class NoopDisposable : IDisposable { public void Dispose() { } }
    private sealed class SineWaveProvider(float amplitude, int sampleRate = 48_000, int channels = 2, int totalFrames = 24_000, Action? onFirstRead = null) : ISampleProvider
    {
        private readonly WaveFormat _waveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        private int _frameIndex;
        private bool _firstReadInvoked;
        public WaveFormat WaveFormat => _waveFormat;
        public int Read(Span<float> buffer)
        {
            if (!_firstReadInvoked) { _firstReadInvoked = true; onFirstRead?.Invoke(); }
            var remaining = totalFrames - _frameIndex;
            if (remaining <= 0) return 0;
            var frames = Math.Min(remaining, buffer.Length / channels);
            for (var f = 0; f < frames; f++)
            {
                var sample = amplitude * MathF.Sin(2f * MathF.PI * 1000f * (_frameIndex + f) / sampleRate);
                var baseIdx = f * channels;
                for (var ch = 0; ch < channels; ch++) buffer[baseIdx + ch] = sample;
            }
            _frameIndex += frames;
            return frames * channels;
        }
    }
}
