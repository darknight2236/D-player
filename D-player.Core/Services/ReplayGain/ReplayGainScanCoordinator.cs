using System.IO;
using DPlayer.Models;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// 后台低优先级有界并发 ReplayGain 扫描调度器：支持运行中追加队列、取消后安全续排、清理屏障与增量原子落盘。
/// </summary>
internal sealed class ReplayGainScanCoordinator
{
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
    private readonly Queue<ReplayGainScanGroup> _nextRunGroups = new();
    private readonly HashSet<string> _dirtyPaths = new(StringComparer.OrdinalIgnoreCase);

    private int _singleCompletionsSinceFlush;
    private int _clearDepth;
    private bool _isRunning;
    private bool _cancelRequested;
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

    public void ResetAfterClear()
    {
        ReplayGainScanSnapshot snapshot;
        lock (_stateLock)
        {
            _phase = ReplayGainScanPhase.Idle;
            _completedCount = 0;
            _totalCount = 0;
            _scannedCount = 0;
            _skippedCount = 0;
            _failedCount = 0;
            _currentTrackName = null;
            _cachedTrackCount = 0;
            snapshot = BuildSnapshotLocked();
        }

        _raiseScanStateChanged(snapshot);
    }

    public void Enqueue(ReplayGainScanRequest request)
    {
        var normalizedGroups = ReplayGainOfflineDecoder.NormalizeGroups(request.Groups, _normalizeKeyOrFallback);
        if (normalizedGroups.Count == 0) return;

        var addedCount = normalizedGroups.Sum(g => g.FilePaths.Count);
        ReplayGainScanSnapshot snapshotToRaise;
        lock (_stateLock)
        {
            if (_stoppedForCleanup) return;

            if (_isRunning && !_cancelRequested && _clearDepth == 0)
            {
                foreach (var group in normalizedGroups) _pendingGroups.Enqueue(group);
                _totalCount += addedCount;
                snapshotToRaise = BuildSnapshotLocked();
            }
            else if (_isRunning || _clearDepth > 0)
            {
                // Defer work until the canceling run exits or active cache clear finishes.
                foreach (var group in normalizedGroups) _nextRunGroups.Enqueue(group);
                return;
            }
            else
            {
                snapshotToRaise = StartRunLocked(normalizedGroups, addedCount);
            }
        }

        _raiseScanStateChanged(snapshotToRaise);
    }

    public void Cancel()
    {
        CancellationTokenSource? cts;
        lock (_stateLock)
        {
            if (!_isRunning) return;
            _cancelRequested = true;
            cts = _runCts;
        }

        TryCancel(cts);
    }

    public void RequestStopForCleanup() => TryCancel(CaptureStopForCleanup().Cts);

    public async Task BeginClearAsync(CancellationToken ct)
    {
        Task? runTask;
        CancellationTokenSource? cts = null;
        lock (_stateLock)
        {
            _clearDepth++;
            runTask = _runTask;
            if (_isRunning) { _cancelRequested = true; cts = _runCts; }
        }

        TryCancel(cts);
        if (runTask is not null)
        {
            try { await runTask.WaitAsync(ct).ConfigureAwait(false); }
            catch { EndClear(); throw; }
        }
    }

    public void EndClear()
    {
        ReplayGainScanSnapshot? promotedSnapshot = null;
        lock (_stateLock)
        {
            if (_clearDepth > 0) _clearDepth--;
            if (_clearDepth == 0) promotedSnapshot = StartPromotedRunIfReadyLocked();
        }

        if (promotedSnapshot is not null) _raiseScanStateChanged(promotedSnapshot);
    }

    public async Task StopAndFlushAsync()
    {
        var (runTask, cts) = CaptureStopForCleanup();
        TryCancel(cts);
        if (runTask is not null) await runTask.ConfigureAwait(false);
        await FlushDirtyAsync(_getCacheEpoch()).ConfigureAwait(false);
    }

    private ReplayGainScanSnapshot StartRunLocked(IEnumerable<ReplayGainScanGroup> groups, int totalCount)
    {
        foreach (var group in groups) _pendingGroups.Enqueue(group);
        _phase = ReplayGainScanPhase.Running;
        _completedCount = _scannedCount = _skippedCount = _failedCount = 0;
        _totalCount = totalCount;
        _currentTrackName = null;
        _cachedTrackCount = _getCachedTrackCount();
        _cancelRequested = false;
        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();
        var token = _runCts.Token;
        _isRunning = true;
        _runTask = Task.Run(() => RunLoopAsync(token));
        return BuildSnapshotLocked();
    }

    private ReplayGainScanSnapshot? StartPromotedRunIfReadyLocked()
    {
        if (_stoppedForCleanup || _clearDepth > 0 || _isRunning || _nextRunGroups.Count == 0) return null;

        var promoted = new List<ReplayGainScanGroup>(_nextRunGroups.Count);
        var total = 0;
        while (_nextRunGroups.Count > 0)
        {
            var group = _nextRunGroups.Dequeue();
            promoted.Add(group);
            total += group.FilePaths.Count;
        }

        return StartRunLocked(promoted, total);
    }

    private (Task? RunTask, CancellationTokenSource? Cts) CaptureStopForCleanup()
    {
        lock (_stateLock)
        {
            _stoppedForCleanup = true;
            _cancelRequested = true;
            _pendingGroups.Clear();
            _nextRunGroups.Clear();
            return (_runTask, _runCts);
        }
    }

    private void UpdateCachedCount(int cachedTrackCount, bool idleOnly)
    {
        ReplayGainScanSnapshot snapshot;
        lock (_stateLock)
        {
            if (idleOnly && (_phase != ReplayGainScanPhase.Idle || _cachedTrackCount == cachedTrackCount)) return;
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
        ReplayGainScanSnapshot? promotedSnapshot = null;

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
                        if (_cancelRequested || _pendingGroups.Count == 0) break;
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
                    canceled |= ct.IsCancellationRequested || _cancelRequested;
                    if (!canceled && _clearDepth == 0 && _pendingGroups.Count > 0) continue;
                    finalSnapshot = FinalizeRunLocked(canceled);
                    promotedSnapshot = StartPromotedRunIfReadyLocked();
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { canceled = true; }
        finally
        {
            if (finalSnapshot is null)
            {
                if (runEpoch == 0) runEpoch = _getCacheEpoch();
                await FlushDirtyAsync(runEpoch).ConfigureAwait(false);
                lock (_stateLock)
                {
                    finalSnapshot = FinalizeRunLocked(canceled || ct.IsCancellationRequested || _cancelRequested);
                    promotedSnapshot = StartPromotedRunIfReadyLocked();
                }
            }
        }

        _raiseScanStateChanged(finalSnapshot);
        if (promotedSnapshot is not null) _raiseScanStateChanged(promotedSnapshot);
    }

    private ReplayGainScanSnapshot FinalizeRunLocked(bool canceled)
    {
        if (canceled) _pendingGroups.Clear();
        _phase = canceled ? ReplayGainScanPhase.Canceled : ReplayGainScanPhase.Completed;
        _currentTrackName = null;
        _cachedTrackCount = _getCachedTrackCount();
        _cancelRequested = false;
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

                if (!ReplayGainOfflineDecoder.TryGetFileStamp(path, out var fileSize, out var lastWriteTicks))
                {
                    RecordOutcome(skippedDelta: 1);
                    return;
                }

                var validEntry = _getValidCacheEntry(path, fileSize, lastWriteTicks);
                var fileTags = !group.ForceRetryFailed && validEntry is { IsScanFailed: true }
                    ? null
                    : ReplayGainOfflineDecoder.SafeReadTags(_fileTagReader, path);
                if (fileTags is null
                    || fileTags.HasTrackGain
                    || ReplayGainOfflineDecoder.HasValidGain(validEntry?.TrackGainDb, validEntry?.IsScanFailed ?? true))
                {
                    RecordOutcome(skippedDelta: 1);
                    return;
                }

                if (itemCt.IsCancellationRequested) return;
                var shouldFlush = false;
                try
                {
                    var analysis = ReplayGainOfflineDecoder.DecodeAndAnalyze(_decoder, path, itemCt);
                    if (analysis is null) return;

                    var (albumGain, albumPeak) = ReplayGainOfflineDecoder.ExtractPreservedAlbumLevel(validEntry);
                    var entry = new ReplayGainCacheEntry(
                        fileSize, lastWriteTicks,
                        ReplayGainOfflineDecoder.SanitizeGain(analysis.ReplayGain2Db),
                        ReplayGainOfflineDecoder.SanitizePeak(analysis.TruePeak),
                        albumGain, albumPeak, IsScanFailed: false);

                    if (_trySetCacheEntry(path, entry, runEpoch))
                    {
                        shouldFlush = MarkDirty(path, isSingleTrackCompletion: true);
                        RecordOutcome(scannedDelta: 1);
                    }
                }
                catch when (!itemCt.IsCancellationRequested)
                {
                    var sentinel = ReplayGainOfflineDecoder.CreateFailedSentinel(fileSize, lastWriteTicks);
                    if (_trySetCacheEntry(path, sentinel, runEpoch))
                    {
                        shouldFlush = MarkDirty(path, isSingleTrackCompletion: true);
                        RecordOutcome(failedDelta: 1);
                    }
                }

                if (shouldFlush) await FlushDirtyAsync(runEpoch).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task ProcessAlbumGroupAsync(ReplayGainScanGroup group, long runEpoch, CancellationToken ct)
    {
        var activeFiles = new List<AlbumFileItem>(group.FilePaths.Count);
        var preSkipped = 0;

        foreach (var path in group.FilePaths)
        {
            if (ct.IsCancellationRequested) break;
            if (!ReplayGainOfflineDecoder.TryGetFileStamp(path, out var fileSize, out var lastWriteTicks)) { preSkipped++; continue; }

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
                    var analysis = ReplayGainOfflineDecoder.DecodeAndAnalyze(_decoder, item.Path, itemCt);
                    if (analysis is null) return ValueTask.CompletedTask;
                    lock (resultsLock) succeeded.Add(new AlbumTrackResult(item, analysis));
                }
                catch when (!itemCt.IsCancellationRequested)
                {
                    var sentinel = ReplayGainOfflineDecoder.CreateFailedSentinel(item.FileSizeBytes, item.LastWriteTimeUtcTicks);
                    if (_trySetCacheEntry(item.Path, sentinel, runEpoch))
                    {
                        MarkDirty(item.Path, isSingleTrackCompletion: false);
                        RecordOutcome(failedDelta: 1);
                    }
                }

                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }

        if (succeeded.Count > 0)
        {
            double? albumGain = null;
            double? albumPeak = null;
            if (!ct.IsCancellationRequested)
            {
                albumGain = succeeded.Count == 1
                    ? ReplayGainOfflineDecoder.SanitizeGain(succeeded[0].Analysis.ReplayGain2Db)
                    : ReplayGainOfflineDecoder.SanitizeGain(EbuR128Analyzer.ComputeAlbumReplayGain2Db(succeeded.Select(r => r.Analysis)));
                albumPeak = succeeded.Max(r => ReplayGainOfflineDecoder.SanitizePeak(r.Analysis.TruePeak));
            }

            var committed = CommitAlbumEntries(succeeded, albumGain, albumPeak, preserveExistingAlbum: ct.IsCancellationRequested, runEpoch);
            if (committed > 0) RecordOutcome(scannedDelta: committed);
        }

        await FlushDirtyAsync(runEpoch).ConfigureAwait(false);
    }

    private int CommitAlbumEntries(
        List<AlbumTrackResult> succeeded,
        double? albumGain,
        double? albumPeak,
        bool preserveExistingAlbum,
        long runEpoch)
    {
        var committed = 0;
        foreach (var result in succeeded)
        {
            var (entryAlbumGain, entryAlbumPeak) = preserveExistingAlbum
                ? ReplayGainOfflineDecoder.ExtractPreservedAlbumLevel(result.Item.ValidEntry)
                : (albumGain, albumPeak);

            var entry = new ReplayGainCacheEntry(
                result.Item.FileSizeBytes,
                result.Item.LastWriteTimeUtcTicks,
                ReplayGainOfflineDecoder.SanitizeGain(result.Analysis.ReplayGain2Db),
                ReplayGainOfflineDecoder.SanitizePeak(result.Analysis.TruePeak),
                entryAlbumGain,
                entryAlbumPeak,
                IsScanFailed: false);

            if (_trySetCacheEntry(result.Item.Path, entry, runEpoch))
            {
                MarkDirty(result.Item.Path, isSingleTrackCompletion: false);
                committed++;
            }
        }

        return committed;
    }

    private bool AreAllAlbumFilesComplete(List<AlbumFileItem> activeFiles)
    {
        foreach (var item in activeFiles)
        {
            var fileTags = ReplayGainOfflineDecoder.SafeReadTags(_fileTagReader, item.Path);
            var hasTagPair = fileTags.HasTrackGain && fileTags.HasAlbumGain;
            var hasCachePair = item.ValidEntry is { IsScanFailed: false } entry
                && ReplayGainOfflineDecoder.HasValidGain(entry.TrackGainDb, isFailed: false)
                && ReplayGainOfflineDecoder.HasValidGain(entry.AlbumGainDb, isFailed: false);
            if (!hasTagPair && !hasCachePair) return false;
        }

        return true;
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
        lock (_stateLock) { _currentTrackName = Path.GetFileName(filePath); snapshot = BuildSnapshotLocked(); }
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

    private ReplayGainScanSnapshot BuildSnapshotLocked() =>
        new(_phase, _completedCount, _totalCount, _scannedCount, _skippedCount, _failedCount, _currentTrackName, _cachedTrackCount);

    private static void TryCancel(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private sealed record AlbumFileItem(string Path, long FileSizeBytes, long LastWriteTimeUtcTicks, ReplayGainCacheEntry? ValidEntry);
    private sealed record AlbumTrackResult(AlbumFileItem Item, EbuR128TrackAnalysis Analysis);
}
