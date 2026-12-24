using System.Buffers;
using System.IO;
using DPlayer.Models;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// 后台低优先级有界并发 ReplayGain 扫描调度器：支持运行中追加队列、按专辑聚合并增量原子落盘。
/// </summary>
internal sealed class ReplayGainScanCoordinator
{
    private const int DecodeBufferLength = 65_536;
    private const int SingleTrackFlushInterval = 10;

    private readonly IReplayGainAudioDecoder _decoder;
    private readonly Func<string, ReplayGainTrackData> _fileTagReader;
    private readonly Func<CancellationToken, Task> _ensureCacheLoadedAsync;
    private readonly Func<long> _getCacheEpoch;
    private readonly Func<int> _getCachedTrackCount;
    private readonly Func<string, long, long, ReplayGainCacheEntry?> _getValidCacheEntry;
    private readonly Func<string, ReplayGainCacheEntry, long, bool> _trySetCacheEntry;
    private readonly Func<long, HashSet<string>, Task> _flushEntriesAsync;
    private readonly Func<string, string> _normalizeKeyOrFallback;
    private readonly Action<ReplayGainScanSnapshot> _raiseScanStateChanged;
    private readonly int _maxConcurrency;

    private readonly Lock _stateLock = new();
    private readonly Lock _dirtyLock = new();
    private readonly Queue<ReplayGainScanGroup> _pendingGroups = new();
    private readonly HashSet<string> _dirtyPaths = new(StringComparer.OrdinalIgnoreCase);

    private int _singleCompletionsSinceFlush;
    private bool _isRunning;
    private bool _stoppedForCleanup;
    private Task? _runTask;
    private CancellationTokenSource? _runCts;
    private ReplayGainScanPhase _phase = ReplayGainScanPhase.Idle;
    private int _completedCount, _totalCount, _scannedCount, _skippedCount, _failedCount, _cachedTrackCount;
    private string? _currentTrackName;

    public ReplayGainScanCoordinator(
        IReplayGainAudioDecoder decoder,
        Func<string, ReplayGainTrackData> fileTagReader,
        Func<CancellationToken, Task> ensureCacheLoadedAsync,
        Func<long> getCacheEpoch,
        Func<int> getCachedTrackCount,
        Func<string, long, long, ReplayGainCacheEntry?> getValidCacheEntry,
        Func<string, ReplayGainCacheEntry, long, bool> trySetCacheEntry,
        Func<long, HashSet<string>, Task> flushEntriesAsync,
        Func<string, string> normalizeKeyOrFallback,
        Action<ReplayGainScanSnapshot> raiseScanStateChanged,
        int maxConcurrency)
    {
        _decoder = decoder;
        _fileTagReader = fileTagReader;
        _ensureCacheLoadedAsync = ensureCacheLoadedAsync;
        _getCacheEpoch = getCacheEpoch;
        _getCachedTrackCount = getCachedTrackCount;
        _getValidCacheEntry = getValidCacheEntry;
        _trySetCacheEntry = trySetCacheEntry;
        _flushEntriesAsync = flushEntriesAsync;
        _normalizeKeyOrFallback = normalizeKeyOrFallback;
        _raiseScanStateChanged = raiseScanStateChanged;
        _maxConcurrency = Math.Max(1, maxConcurrency);
    }

    public ReplayGainScanSnapshot Snapshot { get { lock (_stateLock) return BuildSnapshotLocked(); } }

    public void RefreshIdleCachedCount(int cachedTrackCount) => UpdateCachedCount(cachedTrackCount, idleOnly: true);
    public void NotifyCachedTrackCount(int cachedTrackCount) => UpdateCachedCount(cachedTrackCount, idleOnly: false);

    public void Enqueue(ReplayGainScanRequest request)
    {
        var normalizedGroups = NormalizeGroups(request.Groups);
        if (normalizedGroups.Count == 0) return;

        var addedCount = normalizedGroups.Sum(g => g.FilePaths.Count);
        ReplayGainScanSnapshot snapshotToRaise;
        lock (_stateLock)
        {
            if (_stoppedForCleanup) return;
            foreach (var group in normalizedGroups) _pendingGroups.Enqueue(group);

            if (!_isRunning)
            {
                _phase = ReplayGainScanPhase.Running;
                _completedCount = _scannedCount = _skippedCount = _failedCount = 0;
                _totalCount = addedCount;
                _currentTrackName = null;
                _cachedTrackCount = _getCachedTrackCount();
                _runCts?.Dispose();
                _runCts = new CancellationTokenSource();
                var token = _runCts.Token;
                _isRunning = true;
                _runTask = Task.Run(() => RunLoopAsync(token));
            }
            else
            {
                _totalCount += addedCount;
            }

            snapshotToRaise = BuildSnapshotLocked();
        }

        _raiseScanStateChanged(snapshotToRaise);
    }

    public void Cancel() => TryCancel(CaptureRunHandle(stopForCleanup: false).Cts);
    public void RequestStopForCleanup() => TryCancel(CaptureRunHandle(stopForCleanup: true).Cts);

    public async Task CancelAndWaitAsync(CancellationToken ct)
    {
        var (runTask, cts) = CaptureRunHandle(stopForCleanup: false);
        TryCancel(cts);
        if (runTask is not null) await runTask.WaitAsync(ct).ConfigureAwait(false);
    }

    public async Task StopAndFlushAsync()
    {
        var (runTask, cts) = CaptureRunHandle(stopForCleanup: true);
        TryCancel(cts);
        if (runTask is not null) await runTask.ConfigureAwait(false);
        await FlushDirtyAsync(_getCacheEpoch()).ConfigureAwait(false);
    }

    internal static bool TryGetFileStamp(string filePath, out long fileSizeBytes, out long lastWriteTimeUtcTicks)
    {
        fileSizeBytes = 0;
        lastWriteTimeUtcTicks = 0;
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists) return false;
            fileSizeBytes = info.Length;
            lastWriteTimeUtcTicks = info.LastWriteTimeUtc.Ticks;
            return true;
        }
        catch { return false; }
    }

    private (Task? RunTask, CancellationTokenSource? Cts) CaptureRunHandle(bool stopForCleanup)
    {
        lock (_stateLock)
        {
            if (stopForCleanup)
            {
                _stoppedForCleanup = true;
                _pendingGroups.Clear();
            }

            return (_runTask, _runCts);
        }
    }

    private void UpdateCachedCount(int cachedTrackCount, bool idleOnly)
    {
        ReplayGainScanSnapshot snapshot;
        lock (_stateLock)
        {
            if (idleOnly && (_phase != ReplayGainScanPhase.Idle || _cachedTrackCount == cachedTrackCount))
                return;

            _cachedTrackCount = cachedTrackCount;
            snapshot = BuildSnapshotLocked();
        }

        _raiseScanStateChanged(snapshot);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        long runEpoch = 0;
        var canceled = false;
        ReplayGainScanSnapshot? finalSnapshot = null;

        try
        {
            await _ensureCacheLoadedAsync(ct).ConfigureAwait(false);
            runEpoch = _getCacheEpoch();

            while (true)
            {
                while (!ct.IsCancellationRequested)
                {
                    ReplayGainScanGroup? group;
                    lock (_stateLock)
                    {
                        if (_pendingGroups.Count == 0) break;
                        group = _pendingGroups.Dequeue();
                    }

                    if (group.ComputeAlbumGain)
                        await ProcessAlbumGroupAsync(group, runEpoch, ct).ConfigureAwait(false);
                    else
                        await ProcessSingleTrackGroupAsync(group, runEpoch, ct).ConfigureAwait(false);
                }

                canceled |= ct.IsCancellationRequested;
                await FlushDirtyAsync(runEpoch).ConfigureAwait(false);

                lock (_stateLock)
                {
                    canceled |= ct.IsCancellationRequested;
                    if (!canceled && _pendingGroups.Count > 0) continue;
                    finalSnapshot = FinalizeRunLocked(canceled);
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            canceled = true;
        }
        finally
        {
            if (finalSnapshot is null)
            {
                if (runEpoch == 0) runEpoch = _getCacheEpoch();
                await FlushDirtyAsync(runEpoch).ConfigureAwait(false);
                lock (_stateLock) finalSnapshot = FinalizeRunLocked(canceled || ct.IsCancellationRequested);
            }
        }

        _raiseScanStateChanged(finalSnapshot);
    }

    private ReplayGainScanSnapshot FinalizeRunLocked(bool canceled)
    {
        if (canceled) _pendingGroups.Clear();
        _phase = canceled ? ReplayGainScanPhase.Canceled : ReplayGainScanPhase.Completed;
        _currentTrackName = null;
        _cachedTrackCount = _getCachedTrackCount();
        _isRunning = false;
        return BuildSnapshotLocked();
    }

    private async Task ProcessSingleTrackGroupAsync(ReplayGainScanGroup group, long runEpoch, CancellationToken ct)
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = _maxConcurrency, CancellationToken = ct };
        try
        {
            await Parallel.ForEachAsync(group.FilePaths, options, async (path, itemCt) =>
            {
                if (itemCt.IsCancellationRequested) return;
                SetCurrentTrack(path);

                if (!TryGetFileStamp(path, out var fileSize, out var lastWriteTicks))
                {
                    RecordOutcome(skippedDelta: 1);
                    return;
                }

                var validEntry = _getValidCacheEntry(path, fileSize, lastWriteTicks);
                if (!group.ForceRetryFailed && validEntry is { IsScanFailed: true })
                {
                    RecordOutcome(skippedDelta: 1);
                    return;
                }

                var fileTags = SafeReadTags(path);
                if (fileTags.HasTrackGain || HasValidGain(validEntry?.TrackGainDb, validEntry?.IsScanFailed ?? true))
                {
                    RecordOutcome(skippedDelta: 1);
                    return;
                }

                if (itemCt.IsCancellationRequested) return;
                var shouldFlush = false;
                try
                {
                    var analysis = DecodeAndAnalyzeFile(path, itemCt);
                    if (analysis is null) return;

                    var (albumGain, albumPeak) = ExtractPreservedAlbumLevel(validEntry);
                    var entry = new ReplayGainCacheEntry(
                        fileSize, lastWriteTicks,
                        SanitizeGain(analysis.ReplayGain2Db), SanitizePeak(analysis.TruePeak),
                        albumGain, albumPeak, IsScanFailed: false);

                    if (_trySetCacheEntry(path, entry, runEpoch))
                        shouldFlush = MarkDirty(path, isSingleTrackCompletion: true);
                    RecordOutcome(scannedDelta: 1);
                }
                catch when (!itemCt.IsCancellationRequested)
                {
                    if (_trySetCacheEntry(path, CreateFailedSentinel(fileSize, lastWriteTicks), runEpoch))
                        shouldFlush = MarkDirty(path, isSingleTrackCompletion: true);
                    RecordOutcome(failedDelta: 1);
                }

                if (shouldFlush) await FlushDirtyAsync(runEpoch).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Completed tracks are flushed by RunLoopAsync.
        }
    }

    private async Task ProcessAlbumGroupAsync(ReplayGainScanGroup group, long runEpoch, CancellationToken ct)
    {
        var activeFiles = new List<AlbumFileItem>(group.FilePaths.Count);
        var preSkipped = 0;

        foreach (var path in group.FilePaths)
        {
            if (ct.IsCancellationRequested) break;
            if (!TryGetFileStamp(path, out var fileSize, out var lastWriteTicks)) { preSkipped++; continue; }

            var validEntry = _getValidCacheEntry(path, fileSize, lastWriteTicks);
            if (!group.ForceRetryFailed && validEntry is { IsScanFailed: true }) { preSkipped++; continue; }
            activeFiles.Add(new AlbumFileItem(path, fileSize, lastWriteTicks, validEntry));
        }

        if (preSkipped > 0) RecordOutcome(skippedDelta: preSkipped);
        if (ct.IsCancellationRequested || activeFiles.Count == 0) return;

        if (AreAllAlbumFilesComplete(activeFiles))
        {
            RecordOutcome(skippedDelta: activeFiles.Count);
            return;
        }

        var succeeded = new List<AlbumTrackResult>(activeFiles.Count);
        var resultsLock = new Lock();
        var options = new ParallelOptions { MaxDegreeOfParallelism = _maxConcurrency, CancellationToken = ct };

        try
        {
            await Parallel.ForEachAsync(activeFiles, options, (item, itemCt) =>
            {
                if (itemCt.IsCancellationRequested) return ValueTask.CompletedTask;
                SetCurrentTrack(item.Path);
                try
                {
                    var analysis = DecodeAndAnalyzeFile(item.Path, itemCt);
                    if (analysis is null) return ValueTask.CompletedTask;
                    lock (resultsLock) succeeded.Add(new AlbumTrackResult(item, analysis));
                }
                catch when (!itemCt.IsCancellationRequested)
                {
                    if (_trySetCacheEntry(item.Path, CreateFailedSentinel(item.FileSizeBytes, item.LastWriteTimeUtcTicks), runEpoch))
                        MarkDirty(item.Path, isSingleTrackCompletion: false);
                    RecordOutcome(failedDelta: 1);
                }

                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Persist already-decoded tracks without fabricating partial album gain.
        }

        if (succeeded.Count > 0)
        {
            double? albumGain = null;
            double? albumPeak = null;
            if (!ct.IsCancellationRequested)
            {
                if (succeeded.Count == 1)
                {
                    albumGain = SanitizeGain(succeeded[0].Analysis.ReplayGain2Db);
                    albumPeak = SanitizePeak(succeeded[0].Analysis.TruePeak);
                }
                else
                {
                    albumGain = SanitizeGain(EbuR128Analyzer.ComputeAlbumReplayGain2Db(succeeded.Select(r => r.Analysis)));
                    albumPeak = succeeded.Max(r => SanitizePeak(r.Analysis.TruePeak));
                }
            }

            CommitAlbumEntries(succeeded, albumGain, albumPeak, preserveExistingAlbum: ct.IsCancellationRequested, runEpoch);
            RecordOutcome(scannedDelta: succeeded.Count);
        }

        await FlushDirtyAsync(runEpoch).ConfigureAwait(false);
    }

    private void CommitAlbumEntries(
        List<AlbumTrackResult> succeeded,
        double? albumGain,
        double? albumPeak,
        bool preserveExistingAlbum,
        long runEpoch)
    {
        foreach (var result in succeeded)
        {
            var (entryAlbumGain, entryAlbumPeak) = preserveExistingAlbum
                ? ExtractPreservedAlbumLevel(result.Item.ValidEntry)
                : (albumGain, albumPeak);

            var entry = new ReplayGainCacheEntry(
                result.Item.FileSizeBytes,
                result.Item.LastWriteTimeUtcTicks,
                SanitizeGain(result.Analysis.ReplayGain2Db),
                SanitizePeak(result.Analysis.TruePeak),
                entryAlbumGain,
                entryAlbumPeak,
                IsScanFailed: false);

            if (_trySetCacheEntry(result.Item.Path, entry, runEpoch))
                MarkDirty(result.Item.Path, isSingleTrackCompletion: false);
        }
    }

    private bool AreAllAlbumFilesComplete(List<AlbumFileItem> activeFiles)
    {
        foreach (var item in activeFiles)
        {
            var fileTags = SafeReadTags(item.Path);
            var hasTagPair = fileTags.HasTrackGain && fileTags.HasAlbumGain;
            var hasCachePair = item.ValidEntry is { IsScanFailed: false } entry
                && HasValidGain(entry.TrackGainDb, isFailed: false)
                && HasValidGain(entry.AlbumGainDb, isFailed: false);
            if (!hasTagPair && !hasCachePair) return false;
        }

        return true;
    }

    private EbuR128TrackAnalysis? DecodeAndAnalyzeFile(string filePath, CancellationToken ct)
    {
        var previousPriority = Thread.CurrentThread.Priority;
        var priorityChanged = false;
        try
        {
            try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; priorityChanged = true; }
            catch { /* Ignore hosts that disallow lowering worker priority. */ }

            var provider = _decoder.Open(filePath, out var owner);
            using (owner)
            {
                var sampleRate = provider.WaveFormat.SampleRate;
                var channels = provider.WaveFormat.Channels;
                if (sampleRate <= 0 || channels <= 0)
                    throw new InvalidDataException($"Invalid wave format ({sampleRate} Hz, {channels} ch).");

                var analyzer = new EbuR128Analyzer(sampleRate, channels);
                var buffer = ArrayPool<float>.Shared.Rent(DecodeBufferLength);
                try
                {
                    var span = buffer.AsSpan(0, DecodeBufferLength);
                    while (!ct.IsCancellationRequested)
                    {
                        var read = provider.Read(span);
                        if (read <= 0) break;
                        analyzer.Process(span[..read]);
                    }

                    return ct.IsCancellationRequested ? null : analyzer.Complete();
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(buffer);
                }
            }
        }
        finally
        {
            if (priorityChanged)
            {
                try { Thread.CurrentThread.Priority = previousPriority; }
                catch { /* Best-effort priority restore. */ }
            }
        }
    }

    private List<ReplayGainScanGroup> NormalizeGroups(IReadOnlyList<ReplayGainScanGroup> groups)
    {
        var result = new List<ReplayGainScanGroup>(groups.Count);
        foreach (var group in groups)
        {
            if (group?.FilePaths is null || group.FilePaths.Count == 0) continue;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var uniquePaths = new List<string>(group.FilePaths.Count);
            foreach (var rawPath in group.FilePaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath)) continue;
                if (seen.Add(_normalizeKeyOrFallback(rawPath))) uniquePaths.Add(rawPath);
            }

            if (uniquePaths.Count > 0)
                result.Add(new ReplayGainScanGroup(group.AlbumKey, group.ComputeAlbumGain, group.ForceRetryFailed, uniquePaths));
        }

        return result;
    }

    private bool MarkDirty(string filePath, bool isSingleTrackCompletion)
    {
        var key = _normalizeKeyOrFallback(filePath);
        lock (_dirtyLock)
        {
            _dirtyPaths.Add(key);
            if (!isSingleTrackCompletion) return false;
            return ++_singleCompletionsSinceFlush >= SingleTrackFlushInterval;
        }
    }

    private async Task FlushDirtyAsync(long runEpoch)
    {
        HashSet<string> pathsSnapshot;
        lock (_dirtyLock)
        {
            if (_dirtyPaths.Count == 0) return;
            pathsSnapshot = new HashSet<string>(_dirtyPaths, StringComparer.OrdinalIgnoreCase);
            _dirtyPaths.Clear();
            _singleCompletionsSinceFlush = 0;
        }

        await _flushEntriesAsync(runEpoch, pathsSnapshot).ConfigureAwait(false);
    }

    private void SetCurrentTrack(string filePath)
    {
        ReplayGainScanSnapshot snapshot;
        lock (_stateLock)
        {
            _currentTrackName = Path.GetFileName(filePath);
            snapshot = BuildSnapshotLocked();
        }

        _raiseScanStateChanged(snapshot);
    }

    private void RecordOutcome(int scannedDelta = 0, int skippedDelta = 0, int failedDelta = 0)
    {
        ReplayGainScanSnapshot snapshot;
        lock (_stateLock)
        {
            _scannedCount += scannedDelta;
            _skippedCount += skippedDelta;
            _failedCount += failedDelta;
            _completedCount += scannedDelta + skippedDelta + failedDelta;
            _cachedTrackCount = _getCachedTrackCount();
            snapshot = BuildSnapshotLocked();
        }

        _raiseScanStateChanged(snapshot);
    }

    private ReplayGainTrackData SafeReadTags(string filePath)
    {
        try { return _fileTagReader(filePath) ?? ReplayGainTrackData.Empty; }
        catch { return ReplayGainTrackData.Empty; }
    }

    private ReplayGainScanSnapshot BuildSnapshotLocked() =>
        new(_phase, _completedCount, _totalCount, _scannedCount, _skippedCount, _failedCount, _currentTrackName, _cachedTrackCount);

    private static void TryCancel(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private static ReplayGainCacheEntry CreateFailedSentinel(long fileSizeBytes, long lastWriteTicks) =>
        new(fileSizeBytes, lastWriteTicks, null, null, null, null, IsScanFailed: true);

    private static (double? AlbumGainDb, double? AlbumPeak) ExtractPreservedAlbumLevel(ReplayGainCacheEntry? entry) =>
        entry is { IsScanFailed: false } && HasValidGain(entry.AlbumGainDb, isFailed: false)
            ? (entry.AlbumGainDb, entry.AlbumPeak)
            : (null, null);

    private static bool HasValidGain(double? gain, bool isFailed) =>
        !isFailed && gain is double value && double.IsFinite(value);

    private static double SanitizeGain(double? gain) =>
        gain is double value && double.IsFinite(value) ? value : 0.0;

    private static double SanitizePeak(double peak) =>
        double.IsFinite(peak) && peak >= 0.0 ? peak : 0.0;

    private sealed record AlbumFileItem(string Path, long FileSizeBytes, long LastWriteTimeUtcTicks, ReplayGainCacheEntry? ValidEntry);
    private sealed record AlbumTrackResult(AlbumFileItem Item, EbuR128TrackAnalysis Analysis);
}
