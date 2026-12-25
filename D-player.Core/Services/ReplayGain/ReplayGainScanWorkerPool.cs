using System.IO;
using DPlayer.Models;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// 跨专辑打平的专用低优先级后台扫描工作池：按原曲序归并专辑能量，缓存命中优先跳过标签读取。
/// </summary>
internal sealed class ReplayGainScanWorkerPool
{
    private readonly IReplayGainAudioDecoder _decoder;
    private readonly Func<string, ReplayGainTrackData> _fileTagReader;
    private readonly Func<string, long, long, ReplayGainCacheEntry?> _getValidCacheEntry;
    private readonly Func<string, ReplayGainCacheEntry, long, bool> _trySetCacheEntry;
    private readonly Action<string, long> _markDirty;
    private readonly Action<string> _setCurrentTrack;
    private readonly Action<int, int, int> _recordOutcome;
    private readonly int _maxConcurrency;
    private readonly long _runEpoch;
    private readonly CancellationToken _ct;

    private readonly object _queueLock = new();
    private readonly Queue<ReplayGainScanGroup> _pendingGroups = new();
    private readonly Queue<ScanWorkItem> _workItems = new();
    private readonly List<AlbumBatch> _activeAlbums = [];
    private readonly TaskCompletionSource _doneTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private int _expandingCount;
    private int _activeWorkCount;
    private int _spawnedWorkers;
    private int _remainingThreads;
    private int _nextWorkerId;
    private bool _closed;
    private CancellationTokenRegistration _cancelRegistration;

    public ReplayGainScanWorkerPool(
        IReplayGainAudioDecoder decoder,
        Func<string, ReplayGainTrackData> fileTagReader,
        Func<string, long, long, ReplayGainCacheEntry?> getValidCacheEntry,
        Func<string, ReplayGainCacheEntry, long, bool> trySetCacheEntry,
        Action<string, long> markDirty,
        Action<string> setCurrentTrack,
        Action<int, int, int> recordOutcome,
        int maxConcurrency,
        long runEpoch,
        CancellationToken ct)
    {
        _decoder = decoder;
        _fileTagReader = fileTagReader;
        _getValidCacheEntry = getValidCacheEntry;
        _trySetCacheEntry = trySetCacheEntry;
        _markDirty = markDirty;
        _setCurrentTrack = setCurrentTrack;
        _recordOutcome = recordOutcome;
        _maxConcurrency = Math.Max(1, maxConcurrency);
        _runEpoch = runEpoch;
        _ct = ct;
    }

    public Task RunAsync(IReadOnlyList<ReplayGainScanGroup> initialGroups)
    {
        List<Thread>? toStart = null;
        var finishImmediately = false;

        lock (_queueLock)
        {
            if (_ct.IsCancellationRequested || initialGroups.Count == 0)
            {
                _closed = true;
                finishImmediately = true;
            }
            else
            {
                var totalFiles = 0;
                foreach (var group in initialGroups)
                {
                    if (group.FilePaths.Count == 0) continue;
                    _pendingGroups.Enqueue(group);
                    totalFiles += group.FilePaths.Count;
                }

                if (totalFiles == 0)
                {
                    _closed = true;
                    finishImmediately = true;
                }
                else
                {
                    toStart = CreateWorkersLocked(totalFiles);
                }
            }
        }

        if (finishImmediately) { _doneTcs.TrySetResult(); return _doneTcs.Task; }

        _cancelRegistration = _ct.Register(static state => ((ReplayGainScanWorkerPool)state!).OnCanceled(), this);
        if (_ct.IsCancellationRequested) OnCanceled();

        StartThreads(toStart);
        return _doneTcs.Task;
    }

    public bool TryEnqueueGroups(IReadOnlyList<ReplayGainScanGroup> groups)
    {
        List<Thread>? toStart = null;
        lock (_queueLock)
        {
            if (_closed || _ct.IsCancellationRequested) return false;

            var addedFiles = 0;
            foreach (var group in groups)
            {
                _pendingGroups.Enqueue(group);
                addedFiles += group.FilePaths.Count;
            }

            toStart = CreateWorkersLocked(addedFiles);
            Monitor.PulseAll(_queueLock);
        }

        StartThreads(toStart);
        return true;
    }

    private List<Thread>? CreateWorkersLocked(int additionalWorkCount)
    {
        var desired = Math.Min(_maxConcurrency, _spawnedWorkers + Math.Max(0, additionalWorkCount));
        if (desired <= _spawnedWorkers) return null;

        var count = desired - _spawnedWorkers;
        var threads = new List<Thread>(count);
        for (var i = 0; i < count; i++)
        {
            var thread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Priority = ThreadPriority.BelowNormal,
                Name = $"D-player-RG-Scan-{_nextWorkerId++}",
            };
            threads.Add(thread);
            _spawnedWorkers++;
            _remainingThreads++;
        }

        return threads;
    }

    private static void StartThreads(List<Thread>? threads)
    {
        if (threads is null) return;
        foreach (var thread in threads) thread.Start();
    }

    private void OnCanceled()
    {
        lock (_queueLock)
        {
            _closed = true;
            _pendingGroups.Clear();
            _workItems.Clear();
            Monitor.PulseAll(_queueLock);
        }
    }

    private void WorkerLoop()
    {
        try
        {
            while (true)
            {
                var step = AcquireNextStep();
                switch (step.Kind)
                {
                    case StepKind.Done:
                        return;
                    case StepKind.ExpandGroup:
                        ExpandGroup(step.Group!);
                        break;
                    case StepKind.ProcessItem:
                        try { ProcessWorkItem(step.Item!); }
                        finally { CompleteWorkItem(); }
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException || _ct.IsCancellationRequested)
        {
            // Cancellation raced with worker teardown; never let raw threads crash the host process.
        }
        catch
        {
            // Last-resort guard so raw background threads cannot terminate the process.
        }
        finally
        {
            if (Interlocked.Decrement(ref _remainingThreads) == 0)
            {
                _cancelRegistration.Dispose();
                try { FinalizeRemainingAlbums(); }
                catch { /* Last-resort guard during teardown. */ }
                _doneTcs.TrySetResult();
            }
        }
    }

    private WorkerStep AcquireNextStep()
    {
        lock (_queueLock)
        {
            while (true)
            {
                if (_ct.IsCancellationRequested)
                {
                    _closed = true;
                    _pendingGroups.Clear();
                    _workItems.Clear();
                    Monitor.PulseAll(_queueLock);
                    return WorkerStep.Done;
                }

                if (_workItems.Count > 0)
                {
                    _activeWorkCount++;
                    return WorkerStep.ForItem(_workItems.Dequeue());
                }

                if (_pendingGroups.Count > 0)
                {
                    _expandingCount++;
                    return WorkerStep.ForGroup(_pendingGroups.Dequeue());
                }

                if (_expandingCount == 0 && _activeWorkCount == 0)
                {
                    _closed = true;
                    Monitor.PulseAll(_queueLock);
                    return WorkerStep.Done;
                }

                Monitor.Wait(_queueLock);
            }
        }
    }

    private void ExpandGroup(ReplayGainScanGroup group)
    {
        List<ScanWorkItem>? produced = null;
        AlbumBatch? albumBatch = null;

        try
        {
            if (_ct.IsCancellationRequested) return;

            if (!group.ComputeAlbumGain)
            {
                produced = new List<ScanWorkItem>(group.FilePaths.Count);
                foreach (var path in group.FilePaths)
                    produced.Add(ScanWorkItem.Single(path, group.ForceRetryFailed));
                return;
            }

            var activeFiles = new List<AlbumFileItem>(group.FilePaths.Count);
            var preSkipped = 0;

            foreach (var path in group.FilePaths)
            {
                if (_ct.IsCancellationRequested) return;
                if (!ReplayGainOfflineDecoder.TryGetFileStamp(path, out var fileSize, out var lastWriteTicks))
                {
                    preSkipped++;
                    continue;
                }

                var validEntry = _getValidCacheEntry(path, fileSize, lastWriteTicks);
                if (!group.ForceRetryFailed && validEntry is { IsScanFailed: true })
                {
                    preSkipped++;
                    continue;
                }

                activeFiles.Add(new AlbumFileItem(path, fileSize, lastWriteTicks, validEntry));
            }

            if (preSkipped > 0) _recordOutcome(0, preSkipped, 0);
            if (_ct.IsCancellationRequested || activeFiles.Count == 0) return;

            if (AreAllAlbumFilesComplete(activeFiles))
            {
                _recordOutcome(0, activeFiles.Count, 0);
                return;
            }

            albumBatch = new AlbumBatch(activeFiles.ToArray());
            produced = new List<ScanWorkItem>(activeFiles.Count);
            for (var i = 0; i < activeFiles.Count; i++)
                produced.Add(ScanWorkItem.Album(albumBatch, i));
        }
        finally
        {
            CompleteExpansion(produced, albumBatch);
        }
    }

    private void CompleteExpansion(List<ScanWorkItem>? produced, AlbumBatch? albumBatch)
    {
        lock (_queueLock)
        {
            _expandingCount--;
            if (!_ct.IsCancellationRequested && produced is { Count: > 0 })
            {
                if (albumBatch is not null)
                    _activeAlbums.Add(albumBatch);

                foreach (var item in produced)
                    _workItems.Enqueue(item);
            }

            Monitor.PulseAll(_queueLock);
        }
    }

    private void CompleteWorkItem()
    {
        lock (_queueLock)
        {
            _activeWorkCount--;
            Monitor.PulseAll(_queueLock);
        }
    }

    private void ProcessWorkItem(ScanWorkItem workItem)
    {
        if (workItem.AlbumBatch is null)
            ProcessSingleTrack(workItem.FilePath!, workItem.ForceRetryFailed);
        else
            ProcessAlbumTrack(workItem.AlbumBatch, workItem.AlbumTrackIndex);
    }

    private void ProcessSingleTrack(string path, bool forceRetryFailed)
    {
        if (_ct.IsCancellationRequested) return;
        _setCurrentTrack(path);

        if (!ReplayGainOfflineDecoder.TryGetFileStamp(path, out var fileSize, out var lastWriteTicks))
        {
            _recordOutcome(0, 1, 0);
            return;
        }

        var validEntry = _getValidCacheEntry(path, fileSize, lastWriteTicks);
        if (ReplayGainOfflineDecoder.HasValidGain(validEntry?.TrackGainDb, validEntry?.IsScanFailed ?? true)
            || (!forceRetryFailed && validEntry is { IsScanFailed: true })
            || ReplayGainOfflineDecoder.SafeReadTags(_fileTagReader, path).HasTrackGain)
        {
            _recordOutcome(0, 1, 0);
            return;
        }

        if (_ct.IsCancellationRequested) return;

        try
        {
            var analysis = ReplayGainOfflineDecoder.DecodeAndAnalyze(_decoder, path, _ct);
            if (analysis is null) return;

            var (albumGain, albumPeak) = ReplayGainOfflineDecoder.ExtractPreservedAlbumLevel(validEntry);
            var entry = new ReplayGainCacheEntry(
                fileSize, lastWriteTicks,
                ReplayGainOfflineDecoder.SanitizeGain(analysis.ReplayGain2Db),
                ReplayGainOfflineDecoder.SanitizePeak(analysis.TruePeak),
                albumGain, albumPeak, IsScanFailed: false);

            if (_trySetCacheEntry(path, entry, _runEpoch))
            {
                _markDirty(path, _runEpoch);
                _recordOutcome(1, 0, 0);
            }
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested)
        {
            // Expected cancellation from decoder/IO layer; do not record a failed sentinel.
        }
        catch
        {
            if (_ct.IsCancellationRequested) return;
            var sentinel = ReplayGainOfflineDecoder.CreateFailedSentinel(fileSize, lastWriteTicks);
            if (_trySetCacheEntry(path, sentinel, _runEpoch))
            {
                _markDirty(path, _runEpoch);
                _recordOutcome(0, 0, 1);
            }
        }
    }

    private void ProcessAlbumTrack(AlbumBatch batch, int index)
    {
        var item = batch.Items[index];
        try
        {
            if (_ct.IsCancellationRequested) return;
            _setCurrentTrack(item.Path);
            var analysis = ReplayGainOfflineDecoder.DecodeAndAnalyze(_decoder, item.Path, _ct);
            if (analysis is not null && !_ct.IsCancellationRequested)
                batch.Results[index] = analysis;
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested)
        {
            // Expected cancellation from decoder/IO layer; do not record a failed sentinel.
        }
        catch
        {
            if (_ct.IsCancellationRequested) return;
            var sentinel = ReplayGainOfflineDecoder.CreateFailedSentinel(item.FileSizeBytes, item.LastWriteTimeUtcTicks);
            if (_trySetCacheEntry(item.Path, sentinel, _runEpoch))
            {
                _markDirty(item.Path, _runEpoch);
                _recordOutcome(0, 0, 1);
            }
        }
        finally
        {
            if (Interlocked.Decrement(ref batch.Remaining) == 0)
                FinalizeAlbumBatch(batch, canceled: _ct.IsCancellationRequested);
        }
    }

    private void FinalizeRemainingAlbums()
    {
        AlbumBatch[] pending;
        lock (_queueLock)
        {
            if (_activeAlbums.Count == 0) return;
            pending = _activeAlbums.ToArray();
            _activeAlbums.Clear();
        }

        foreach (var batch in pending)
            FinalizeAlbumBatch(batch, canceled: _ct.IsCancellationRequested);
    }

    private void FinalizeAlbumBatch(AlbumBatch batch, bool canceled)
    {
        if (Interlocked.CompareExchange(ref batch.Finalized, 1, 0) != 0) return;
        lock (_queueLock) _activeAlbums.Remove(batch);

        // Collect succeeded analyses strictly in original track order for deterministic energy merging.
        var ordered = new List<(AlbumFileItem Item, EbuR128TrackAnalysis Analysis)>(batch.Items.Length);
        for (var i = 0; i < batch.Items.Length; i++)
        {
            if (batch.Results[i] is { } analysis)
                ordered.Add((batch.Items[i], analysis));
        }

        Array.Clear(batch.Results);
        if (ordered.Count == 0) return;

        double? albumGain = null;
        double? albumPeak = null;
        if (!canceled)
        {
            albumGain = ordered.Count == 1
                ? ReplayGainOfflineDecoder.SanitizeGain(ordered[0].Analysis.ReplayGain2Db)
                : ReplayGainOfflineDecoder.SanitizeGain(EbuR128Analyzer.ComputeAlbumReplayGain2Db(ordered.Select(r => r.Analysis)));
            albumPeak = ordered.Max(r => ReplayGainOfflineDecoder.SanitizePeak(r.Analysis.TruePeak));
        }

        var committed = 0;
        foreach (var (item, analysis) in ordered)
        {
            var (entryAlbumGain, entryAlbumPeak) = canceled
                ? ReplayGainOfflineDecoder.ExtractPreservedAlbumLevel(item.ValidEntry)
                : (albumGain, albumPeak);

            var entry = new ReplayGainCacheEntry(
                item.FileSizeBytes, item.LastWriteTimeUtcTicks,
                ReplayGainOfflineDecoder.SanitizeGain(analysis.ReplayGain2Db),
                ReplayGainOfflineDecoder.SanitizePeak(analysis.TruePeak),
                entryAlbumGain, entryAlbumPeak, IsScanFailed: false);

            if (_trySetCacheEntry(item.Path, entry, _runEpoch))
            {
                _markDirty(item.Path, _runEpoch);
                committed++;
            }
        }

        if (committed > 0) _recordOutcome(committed, 0, 0);
    }

    private bool AreAllAlbumFilesComplete(List<AlbumFileItem> activeFiles)
    {
        foreach (var item in activeFiles)
        {
            var hasCachePair = item.ValidEntry is { IsScanFailed: false } entry
                && ReplayGainOfflineDecoder.HasValidGain(entry.TrackGainDb, isFailed: false)
                && ReplayGainOfflineDecoder.HasValidGain(entry.AlbumGainDb, isFailed: false);
            if (hasCachePair) continue;

            var fileTags = ReplayGainOfflineDecoder.SafeReadTags(_fileTagReader, item.Path);
            if (!fileTags.HasTrackGain || !fileTags.HasAlbumGain) return false;
        }

        return true;
    }

    private enum StepKind { Done, ExpandGroup, ProcessItem }

    private readonly record struct WorkerStep(StepKind Kind, ReplayGainScanGroup? Group, ScanWorkItem? Item)
    {
        public static WorkerStep Done { get; } = new(StepKind.Done, null, null);
        public static WorkerStep ForGroup(ReplayGainScanGroup group) => new(StepKind.ExpandGroup, group, null);
        public static WorkerStep ForItem(ScanWorkItem item) => new(StepKind.ProcessItem, null, item);
    }

    private sealed record ScanWorkItem(string? FilePath, bool ForceRetryFailed, AlbumBatch? AlbumBatch, int AlbumTrackIndex)
    {
        public static ScanWorkItem Single(string filePath, bool forceRetryFailed) => new(filePath, forceRetryFailed, null, -1);
        public static ScanWorkItem Album(AlbumBatch batch, int index) => new(null, false, batch, index);
    }

    private sealed record AlbumFileItem(string Path, long FileSizeBytes, long LastWriteTimeUtcTicks, ReplayGainCacheEntry? ValidEntry);

    private sealed class AlbumBatch(AlbumFileItem[] items)
    {
        public AlbumFileItem[] Items { get; } = items;
        public EbuR128TrackAnalysis?[] Results { get; } = new EbuR128TrackAnalysis?[items.Length];
        public int Remaining = items.Length;
        public int Finalized;
    }
}
