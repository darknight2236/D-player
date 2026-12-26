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

    internal int SpawnedWorkerCount { get { lock (_queueLock) return _spawnedWorkers; } }

    public Task RunAsync(IReadOnlyList<ReplayGainScanGroup> initialGroups)
    {
        List<Thread>? toStart = null;
        var finishImmediately = false;
        lock (_queueLock)
        {
            if (!_ct.IsCancellationRequested)
            {
                foreach (var group in initialGroups)
                    if (group.FilePaths.Count > 0) _pendingGroups.Enqueue(group);
            }

            if (_ct.IsCancellationRequested || _pendingGroups.Count == 0)
            {
                _closed = true;
                finishImmediately = _spawnedWorkers == 0;
            }
            else
            {
                toStart = EnsureWorkersLocked(1);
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
                if (group.FilePaths.Count == 0) continue;
                _pendingGroups.Enqueue(group);
                addedFiles += group.FilePaths.Count;
            }

            if (addedFiles > 0)
            {
                if (_spawnedWorkers == 0) toStart = EnsureWorkersLocked(1);
                else if (_activeWorkCount >= _spawnedWorkers && _expandingCount == 0) toStart = EnsureWorkersLocked(_spawnedWorkers + 1);
            }

            Monitor.PulseAll(_queueLock);
        }

        StartThreads(toStart);
        return true;
    }

    private List<Thread>? EnsureWorkersLocked(int targetCount)
    {
        var desired = Math.Min(_maxConcurrency, Math.Max(0, targetCount));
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
                var singlePreSkipped = 0;
                CueSegmentGroupBuilder? cueBuilder = null;
                foreach (var path in group.FilePaths)
                {
                    if (_ct.IsCancellationRequested) return;
                    if (!ReplayGainOfflineDecoder.TryGetFileStamp(path, out var fileSize, out var lastWriteTicks))
                    { singlePreSkipped++; continue; }

                    var validEntry = _getValidCacheEntry(path, fileSize, lastWriteTicks);
                    if (ReplayGainOfflineDecoder.HasValidGain(validEntry?.TrackGainDb, validEntry?.IsScanFailed ?? true)
                        || (!group.ForceRetryFailed && validEntry is { IsScanFailed: true }))
                    { singlePreSkipped++; continue; }

                    if (TrackLocator.IsCueTrack(path))
                    {
                        cueBuilder ??= new CueSegmentGroupBuilder();
                        if (!cueBuilder.TryAdd(path, fileSize, lastWriteTicks, validEntry, resultIndex: -1))
                            singlePreSkipped++;
                        continue;
                    }

                    produced ??= new List<ScanWorkItem>(group.FilePaths.Count);
                    produced.Add(ScanWorkItem.Single(path, fileSize, lastWriteTicks, validEntry));
                }

                if (cueBuilder?.Build(albumBatch: null) is { } cueItems)
                    foreach (var cueItem in cueItems) (produced ??= new(cueItems.Count)).Add(ScanWorkItem.Cue(cueItem));

                if (singlePreSkipped > 0) _recordOutcome(0, singlePreSkipped, 0);
                return;
            }

            var activeFiles = new List<CueBatchFileItem>(group.FilePaths.Count);
            var preSkipped = 0;

            foreach (var path in group.FilePaths)
            {
                if (_ct.IsCancellationRequested) return;
                if (!ReplayGainOfflineDecoder.TryGetFileStamp(path, out var fileSize, out var lastWriteTicks)) { preSkipped++; continue; }
                var validEntry = _getValidCacheEntry(path, fileSize, lastWriteTicks);
                if (!group.ForceRetryFailed && validEntry is { IsScanFailed: true }) { preSkipped++; continue; }
                activeFiles.Add(new CueBatchFileItem(path, fileSize, lastWriteTicks, validEntry));
            }

            if (preSkipped > 0) _recordOutcome(0, preSkipped, 0);
            if (_ct.IsCancellationRequested || activeFiles.Count == 0) return;
            if (AreAllAlbumFilesComplete(activeFiles)) { _recordOutcome(0, activeFiles.Count, 0); return; }

            albumBatch = new AlbumBatch(activeFiles.ToArray());
            produced = new List<ScanWorkItem>(activeFiles.Count);
            CueSegmentGroupBuilder? albumCueBuilder = null;
            var unresolvedCueCount = 0;
            for (var i = 0; i < activeFiles.Count; i++)
            {
                var item = activeFiles[i];
                if (!TrackLocator.IsCueTrack(item.Path)) { produced.Add(ScanWorkItem.Album(albumBatch, i)); continue; }
                albumCueBuilder ??= new CueSegmentGroupBuilder();
                if (!albumCueBuilder.TryAdd(item.Path, item.FileSizeBytes, item.LastWriteTimeUtcTicks, item.ValidEntry, i))
                { unresolvedCueCount++; Interlocked.Decrement(ref albumBatch.Remaining); }
            }

            if (unresolvedCueCount > 0) _recordOutcome(0, unresolvedCueCount, 0);
            if (albumCueBuilder?.Build(albumBatch) is { } albumCueItems)
                foreach (var cueItem in albumCueItems) produced.Add(ScanWorkItem.Cue(cueItem));
            if (produced.Count == 0) albumBatch = null;
        }
        finally
        {
            CompleteExpansion(produced, albumBatch);
        }
    }

    private void CompleteExpansion(List<ScanWorkItem>? produced, AlbumBatch? albumBatch)
    {
        List<Thread>? toStart = null;
        lock (_queueLock)
        {
            _expandingCount--;
            if (!_ct.IsCancellationRequested && produced is { Count: > 0 })
            {
                if (albumBatch is not null) _activeAlbums.Add(albumBatch);
                foreach (var item in produced) _workItems.Enqueue(item);
                // Keep one spare worker when more groups remain so single-track albums scale in parallel.
                toStart = EnsureWorkersLocked(_workItems.Count + _activeWorkCount + (_pendingGroups.Count > 0 ? 1 : 0));
            }
            Monitor.PulseAll(_queueLock);
        }
        StartThreads(toStart);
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
        if (workItem.CueWork is not null)
            ProcessCueSegmentBatch(workItem.CueWork);
        else if (workItem.AlbumBatch is null)
            ProcessSingleTrack(workItem.FilePath!, workItem.FileSizeBytes, workItem.LastWriteTimeUtcTicks, workItem.ValidEntry);
        else
            ProcessAlbumTrack(workItem.AlbumBatch, workItem.AlbumTrackIndex);
    }

    private void ProcessCueSegmentBatch(CueBatchWorkItem cueWork)
    {
        var batch = cueWork.AlbumBatch as AlbumBatch;
        var segments = cueWork.Segments;
        CueBatchFileItem ItemAt(int i) => batch is not null ? batch.Items[segments[i].Index] : cueWork.SingleItems![i];
        try
        {
            if (_ct.IsCancellationRequested || segments.Length == 0) return;
            _setCurrentTrack(segments[0].VirtualPath);
            var results = ReplayGainCueBatchAnalyzer.AnalyzeSegments(_decoder, cueWork.PhysicalAudioPath, segments, _ct);
            if (_ct.IsCancellationRequested) return;

            for (var i = 0; i < segments.Length; i++)
            {
                var item = ItemAt(i);
                if (results[i] is not { } analysis) { RecordFailedSentinel(item.Path, item.FileSizeBytes, item.LastWriteTimeUtcTicks); continue; }
                if (batch is not null) { batch.Results[segments[i].Index] = analysis; continue; }

                var (albumGain, albumPeak) = ReplayGainOfflineDecoder.ExtractPreservedAlbumLevel(item.ValidEntry);
                var entry = new ReplayGainCacheEntry(
                    item.FileSizeBytes, item.LastWriteTimeUtcTicks, ReplayGainOfflineDecoder.SanitizeGain(analysis.ReplayGain2Db),
                    ReplayGainOfflineDecoder.SanitizePeak(analysis.TruePeak), albumGain, albumPeak, IsScanFailed: false);
                if (_trySetCacheEntry(item.Path, entry, _runEpoch)) { _markDirty(item.Path, _runEpoch); _recordOutcome(1, 0, 0); }
            }
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested) { }
        catch
        {
            if (!_ct.IsCancellationRequested)
                for (var i = 0; i < segments.Length; i++) { var item = ItemAt(i); RecordFailedSentinel(item.Path, item.FileSizeBytes, item.LastWriteTimeUtcTicks); }
        }
        finally
        {
            if (batch is not null && Interlocked.Add(ref batch.Remaining, -segments.Length) == 0)
                FinalizeAlbumBatch(batch, canceled: _ct.IsCancellationRequested);
        }
    }

    private void RecordFailedSentinel(string path, long fileSize, long lastWriteTicks)
    {
        var sentinel = ReplayGainOfflineDecoder.CreateFailedSentinel(fileSize, lastWriteTicks);
        if (_trySetCacheEntry(path, sentinel, _runEpoch)) { _markDirty(path, _runEpoch); _recordOutcome(0, 0, 1); }
    }

    private void ProcessSingleTrack(string path, long fileSize, long lastWriteTicks, ReplayGainCacheEntry? validEntry)
    {
        if (_ct.IsCancellationRequested) return;
        _setCurrentTrack(path);

        if (ReplayGainOfflineDecoder.SafeReadTags(_fileTagReader, path).HasTrackGain)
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
            RecordFailedSentinel(path, fileSize, lastWriteTicks);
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
            RecordFailedSentinel(item.Path, item.FileSizeBytes, item.LastWriteTimeUtcTicks);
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
        var ordered = new List<(CueBatchFileItem Item, EbuR128TrackAnalysis Analysis)>(batch.Items.Length);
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

    private bool AreAllAlbumFilesComplete(List<CueBatchFileItem> activeFiles)
    {
        foreach (var item in activeFiles)
        {
            var hasCachePair = item.ValidEntry is { IsScanFailed: false } entry
                && ReplayGainOfflineDecoder.HasValidGain(entry.TrackGainDb, isFailed: false)
                && ReplayGainOfflineDecoder.HasValidGain(entry.AlbumGainDb, isFailed: false);
            if (hasCachePair) continue;
            if (TrackLocator.IsCueTrack(item.Path)) return false;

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

    private sealed record ScanWorkItem(string? FilePath, long FileSizeBytes, long LastWriteTimeUtcTicks, ReplayGainCacheEntry? ValidEntry, AlbumBatch? AlbumBatch, int AlbumTrackIndex, CueBatchWorkItem? CueWork = null)
    {
        public static ScanWorkItem Single(string filePath, long fileSizeBytes, long lastWriteTicks, ReplayGainCacheEntry? validEntry) => new(filePath, fileSizeBytes, lastWriteTicks, validEntry, null, -1);
        public static ScanWorkItem Album(AlbumBatch batch, int index) => new(null, 0, 0, null, batch, index);
        public static ScanWorkItem Cue(CueBatchWorkItem cueWork) => new(null, 0, 0, null, null, -1, cueWork);
    }

    private sealed class AlbumBatch(CueBatchFileItem[] items)
    {
        public CueBatchFileItem[] Items { get; } = items;
        public EbuR128TrackAnalysis?[] Results { get; } = new EbuR128TrackAnalysis?[items.Length];
        public int Remaining = items.Length;
        public int Finalized;
    }
}
