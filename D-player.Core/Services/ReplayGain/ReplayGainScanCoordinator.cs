using System.Diagnostics;
using System.IO;
using DPlayer.Models;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// 后台低优先级 ReplayGain 扫描调度器：跨专辑工作池、双阈值非阻塞防抖落盘、状态事件节流与清理屏障。
/// </summary>
internal sealed class ReplayGainScanCoordinator
{
    private const int DirtyFlushThreshold = 50;
    private static readonly TimeSpan DirtyFlushInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RunningEmitInterval = TimeSpan.FromMilliseconds(90);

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
    private readonly SemaphoreSlim _flushGate = new(1, 1);
    private readonly Queue<ReplayGainScanGroup> _pendingGroups = new();
    private readonly Queue<ReplayGainScanGroup> _nextRunGroups = new();
    private readonly HashSet<string> _dirtyPaths = new(StringComparer.OrdinalIgnoreCase);

    private long _firstDirtyTimestamp;
    private long _flushEpoch;
    private bool _flushRequested;
    private Task? _activeFlushTask;
    private Timer? _dirtyFlushTimer;

    private int _clearDepth;
    private bool _isRunning;
    private bool _cancelRequested;
    private bool _stoppedForCleanup;
    private Task? _runTask;
    private CancellationTokenSource? _runCts;
    private ReplayGainScanWorkerPool? _activePool;
    private ReplayGainScanPhase _phase = ReplayGainScanPhase.Idle;
    private int _completedCount, _totalCount, _scannedCount, _skippedCount, _failedCount, _cachedTrackCount;
    private string? _currentTrackName;
    private long _lastRunningEmitTimestamp;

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
                if (_activePool is not { } pool || !pool.TryEnqueueGroups(normalizedGroups))
                {
                    foreach (var group in normalizedGroups) _pendingGroups.Enqueue(group);
                }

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
        await FlushAllDirtyAsync(_getCacheEpoch()).ConfigureAwait(false);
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
        _lastRunningEmitTimestamp = Stopwatch.GetTimestamp();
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

        using var flushTimer = new Timer(OnFlushTimerElapsed, state: null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        lock (_dirtyLock) _dirtyFlushTimer = flushTimer;

        try
        {
            await _ensureCacheLoadedAsync(ct).ConfigureAwait(false);
            runEpoch = _getCacheEpoch();

            while (true)
            {
                List<ReplayGainScanGroup> wave;
                ReplayGainScanWorkerPool? pool = null;

                lock (_stateLock)
                {
                    if (_cancelRequested || ct.IsCancellationRequested || _pendingGroups.Count == 0)
                    {
                        wave = [];
                    }
                    else
                    {
                        wave = [.. _pendingGroups];
                        _pendingGroups.Clear();
                        pool = new ReplayGainScanWorkerPool(
                            _decoder,
                            _fileTagReader,
                            _getValidCacheEntry,
                            _trySetCacheEntry,
                            MarkDirty,
                            SetCurrentTrack,
                            RecordOutcome,
                            _maxConcurrency,
                            runEpoch,
                            ct);
                        _activePool = pool;
                    }
                }

                if (pool is not null)
                {
                    try { await pool.RunAsync(wave).ConfigureAwait(false); }
                    finally
                    {
                        lock (_stateLock)
                        {
                            if (ReferenceEquals(_activePool, pool))
                                _activePool = null;
                        }
                    }
                }

                canceled |= ct.IsCancellationRequested;
                lock (_stateLock)
                {
                    canceled |= ct.IsCancellationRequested || _cancelRequested;
                    if (!canceled && _clearDepth == 0 && _pendingGroups.Count > 0) continue;
                }

                await FlushAllDirtyAsync(runEpoch).ConfigureAwait(false);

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
            lock (_dirtyLock)
            {
                _dirtyFlushTimer = null;
                DisarmFlushTimerLocked(flushTimer);
            }

            if (finalSnapshot is null)
            {
                if (runEpoch == 0) runEpoch = _getCacheEpoch();
                await FlushAllDirtyAsync(runEpoch).ConfigureAwait(false);
                lock (_stateLock)
                {
                    _activePool = null;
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

    private void MarkDirty(string filePath, long runEpoch)
    {
        var key = _normalizeKeyOrFallback(filePath);
        lock (_dirtyLock)
        {
            if (_dirtyPaths.Count == 0)
            {
                _firstDirtyTimestamp = Stopwatch.GetTimestamp();
                _flushEpoch = runEpoch;
                ArmFlushTimerLocked();
            }

            _dirtyPaths.Add(key);
            if (_dirtyPaths.Count >= DirtyFlushThreshold
                || Stopwatch.GetElapsedTime(_firstDirtyTimestamp) >= DirtyFlushInterval)
            {
                ScheduleBackgroundFlushLocked(runEpoch);
            }
        }
    }

    private void OnFlushTimerElapsed(object? _)
    {
        lock (_dirtyLock)
        {
            if (_dirtyPaths.Count == 0) return;
            ScheduleBackgroundFlushLocked(_flushEpoch);
        }
    }

    private void ScheduleBackgroundFlushLocked(long runEpoch)
    {
        _flushEpoch = runEpoch;
        _flushRequested = true;
        if (_activeFlushTask is not null) return;
        _activeFlushTask = Task.Run(DrainScheduledFlushesAsync);
    }

    private async Task DrainScheduledFlushesAsync()
    {
        while (true)
        {
            HashSet<string> snapshot;
            long epoch;

            lock (_dirtyLock)
            {
                if (!_flushRequested || _dirtyPaths.Count == 0)
                {
                    _flushRequested = false;
                    _activeFlushTask = null;
                    return;
                }

                snapshot = new HashSet<string>(_dirtyPaths, StringComparer.OrdinalIgnoreCase);
                _dirtyPaths.Clear();
                _flushRequested = false;
                epoch = _flushEpoch;
                DisarmFlushTimerLocked(_dirtyFlushTimer);
            }

            await FlushSnapshotSerializedAsync(epoch, snapshot).ConfigureAwait(false);
        }
    }

    private async Task FlushAllDirtyAsync(long runEpoch)
    {
        while (true)
        {
            Task? inFlight;
            HashSet<string>? snapshot = null;

            lock (_dirtyLock)
            {
                inFlight = _activeFlushTask;
                if (inFlight is null)
                {
                    if (_dirtyPaths.Count == 0)
                    {
                        DisarmFlushTimerLocked(_dirtyFlushTimer);
                        return;
                    }

                    snapshot = new HashSet<string>(_dirtyPaths, StringComparer.OrdinalIgnoreCase);
                    _dirtyPaths.Clear();
                    _flushRequested = false;
                    DisarmFlushTimerLocked(_dirtyFlushTimer);
                }
            }

            if (inFlight is not null)
            {
                await inFlight.ConfigureAwait(false);
                continue;
            }

            await FlushSnapshotSerializedAsync(runEpoch, snapshot!).ConfigureAwait(false);
        }
    }

    private async Task FlushSnapshotSerializedAsync(long epoch, HashSet<string> pathsSnapshot)
    {
        await _flushGate.WaitAsync().ConfigureAwait(false);
        try { await _flushEntriesAsync(epoch, pathsSnapshot).ConfigureAwait(false); }
        finally { _flushGate.Release(); }
    }

    private void ArmFlushTimerLocked()
    {
        try { _dirtyFlushTimer?.Change(DirtyFlushInterval, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    private static void DisarmFlushTimerLocked(Timer? timer)
    {
        try { timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    private void SetCurrentTrack(string filePath)
    {
        ReplayGainScanSnapshot? snapshot = null;
        lock (_stateLock)
        {
            _currentTrackName = TrackLocator.IsCueTrack(filePath)
                ? TrackLocator.GetDisplayFileName(filePath)
                : Path.GetFileName(filePath);
            if (ShouldEmitRunningLocked())
                snapshot = BuildSnapshotLocked();
        }

        if (snapshot is not null) _raiseScanStateChanged(snapshot);
    }

    private void RecordOutcome(int scannedDelta, int skippedDelta, int failedDelta)
    {
        ReplayGainScanSnapshot? snapshot = null;
        lock (_stateLock)
        {
            _scannedCount += scannedDelta;
            _skippedCount += skippedDelta;
            _failedCount += failedDelta;
            _completedCount += scannedDelta + skippedDelta + failedDelta;
            _cachedTrackCount = _getCachedTrackCount();
            if (ShouldEmitRunningLocked())
                snapshot = BuildSnapshotLocked();
        }

        if (snapshot is not null) _raiseScanStateChanged(snapshot);
    }

    private bool ShouldEmitRunningLocked()
    {
        if (_phase != ReplayGainScanPhase.Running) return true;
        var now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_lastRunningEmitTimestamp, now) < RunningEmitInterval) return false;
        _lastRunningEmitTimestamp = now;
        return true;
    }

    private ReplayGainScanSnapshot BuildSnapshotLocked() =>
        new(_phase, _completedCount, _totalCount, _scannedCount, _skippedCount, _failedCount, _currentTrackName, _cachedTrackCount);

    private static void TryCancel(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }
}
