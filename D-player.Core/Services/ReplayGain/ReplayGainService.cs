using System.IO;
using DPlayer.Models;

namespace DPlayer.Services.ReplayGain;

/// <summary>
/// <see cref="IReplayGainService"/> 默认实现：管理配置广播、内存/磁盘缓存一致性、播放上下文交接与后台扫描调度。
/// </summary>
public sealed class ReplayGainService : IReplayGainService
{
    private readonly IReplayGainCache _cache;
    private readonly Func<string, ReplayGainTrackData> _fileTagReader;
    private readonly SemaphoreSlim _cacheGate = new(1, 1);
    private readonly Lock _entriesLock = new();
    private readonly Lock _contextLock = new();
    private readonly Lock _cleanupLock = new();
    private readonly ReplayGainScanCoordinator _scanCoordinator;

    private Dictionary<string, ReplayGainCacheEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private int _cachedTrackCount;
    private long _cacheEpoch;
    private volatile bool _cacheLoaded;
    private volatile bool _disposed;

    private ReplayGainConfig _config = ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true);
    private ReplayGainPlaybackSnapshot _currentPlaybackState = ReplayGainPlaybackSnapshot.Empty;
    private (string FilePath, bool PreferAlbumGain)? _stagedActiveContext;
    private (string FilePath, bool PreferAlbumGain)? _stagedNextContext;
    private Task? _cleanupTask;

    public ReplayGainService(IReplayGainCache cache)
        : this(cache, new MediaFoundationReplayGainDecoder(), fileTagReader: null, maxScanConcurrency: null)
    {
    }

    internal ReplayGainService(
        IReplayGainCache cache,
        IReplayGainAudioDecoder decoder,
        Func<string, ReplayGainTrackData>? fileTagReader = null,
        int? maxScanConcurrency = null)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(decoder);

        if (maxScanConcurrency.HasValue)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxScanConcurrency.Value);

        _cache = cache;
        _fileTagReader = fileTagReader ?? ReplayGainTagReader.ReadFromFile;

        var concurrency = maxScanConcurrency ?? Math.Clamp(Environment.ProcessorCount - 1, 1, 6);
        _scanCoordinator = new ReplayGainScanCoordinator(
            decoder,
            _fileTagReader,
            ensureCacheLoadedAsync: ct => EnsureCacheLoadedAsync(ct),
            getCacheEpoch: GetCacheEpoch,
            getCachedTrackCount: () => CachedTrackCount,
            getValidCacheEntry: TryGetValidCacheEntry,
            trySetCacheEntry: TrySetCacheEntry,
            flushEntriesAsync: FlushEntriesSafeAsync,
            normalizeKeyOrFallback: NormalizeKeyOrFallback,
            raiseScanStateChanged: snapshot => ScanStateChanged?.Invoke(snapshot),
            maxConcurrency: concurrency);
    }

    public ReplayGainConfig Config => Volatile.Read(ref _config);

    public ReplayGainScanSnapshot ScanSnapshot => _scanCoordinator.Snapshot;

    public ReplayGainPlaybackSnapshot CurrentPlaybackState => Volatile.Read(ref _currentPlaybackState);

    public int CachedTrackCount
    {
        get
        {
            lock (_entriesLock)
                return _cachedTrackCount;
        }
    }

    public event Action<ReplayGainConfig>? ConfigChanged;
    public event Action<bool>? ActiveContextChanged;
    public event Action<string, bool>? NextContextChanged;
    public event Action<ReplayGainPlaybackSnapshot>? ActivePlaybackStateChanged;
    public event Action<IReadOnlySet<string>>? TrackDataUpdated;
    public event Action<ReplayGainScanSnapshot>? ScanStateChanged;

    public void UpdateConfig(ReplayGainConfig config)
    {
        var sanitized = config is null
            ? ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true)
            : ReplayGainConfig.Create(
                config.Mode,
                config.PreampWithRgDb,
                config.PreampWithoutRgDb,
                config.PreventClipping);

        Volatile.Write(ref _config, sanitized);
        ConfigChanged?.Invoke(sanitized);
    }

    public async Task EnsureCacheLoadedAsync(CancellationToken ct = default)
    {
        if (_cacheLoaded || _disposed)
            return;

        var loadedValidCount = 0;
        var transitioned = false;

        await _cacheGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cacheLoaded || _disposed)
                return;

            var doc = await _cache.LoadAsync(ct).ConfigureAwait(false);
            var loaded = new Dictionary<string, ReplayGainCacheEntry>(StringComparer.OrdinalIgnoreCase);
            var validCount = 0;

            if (doc.Entries is not null)
            {
                foreach (var (rawKey, entry) in doc.Entries)
                {
                    if (entry is null || !TryNormalizeKey(rawKey, out var key))
                        continue;

                    if (loaded.TryGetValue(key, out var existing) && !existing.IsScanFailed)
                        validCount--;

                    loaded[key] = entry;
                    if (!entry.IsScanFailed)
                        validCount++;
                }
            }

            lock (_entriesLock)
            {
                _entries = loaded;
                _cachedTrackCount = validCount;
                _cacheLoaded = true;
            }

            loadedValidCount = validCount;
            transitioned = true;
        }
        finally
        {
            _cacheGate.Release();
        }

        if (!transitioned)
            return;

        _scanCoordinator.RefreshIdleCachedCount(loadedValidCount);

        if (loadedValidCount > 0 && CurrentPlaybackState.FilePath is { Length: > 0 } activePath)
        {
            var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { activePath };
            TrackDataUpdated?.Invoke(affected);
        }
    }

    public ReplayGainTrackData ResolveTrackData(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return ReplayGainTrackData.Empty;

        try
        {
            if (!_cacheLoaded && !_disposed)
                EnsureCacheLoadedAsync().GetAwaiter().GetResult();

            var fileTags = SafeReadFileTags(filePath);
            ReplayGainCacheEntry? validEntry = null;

            if (ReplayGainOfflineDecoder.TryGetFileStamp(filePath, out var fileSize, out var lastWriteTicks))
                validEntry = TryGetValidCacheEntry(filePath, fileSize, lastWriteTicks);

            return ReplayGainTagReader.MergeWithCache(fileTags, validEntry);
        }
        catch
        {
            return ReplayGainTrackData.Empty;
        }
    }

    public void StageActivePlaybackContext(string filePath, bool preferAlbumGain)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        lock (_contextLock)
            _stagedActiveContext = (filePath, preferAlbumGain);
    }

    public bool ConsumeActivePlaybackContext(string filePath)
    {
        lock (_contextLock)
        {
            var staged = _stagedActiveContext;
            _stagedActiveContext = null;
            return staged is not null
                && !string.IsNullOrWhiteSpace(filePath)
                && PathsEqual(staged.Value.FilePath, filePath)
                && staged.Value.PreferAlbumGain;
        }
    }

    public void StageNextPlaybackContext(string filePath, bool preferAlbumGain)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        lock (_contextLock)
            _stagedNextContext = (filePath, preferAlbumGain);
    }

    public bool ConsumeNextPlaybackContext(string filePath)
    {
        lock (_contextLock)
        {
            var staged = _stagedNextContext;
            _stagedNextContext = null;
            return staged is not null
                && !string.IsNullOrWhiteSpace(filePath)
                && PathsEqual(staged.Value.FilePath, filePath)
                && staged.Value.PreferAlbumGain;
        }
    }

    public void NotifyActiveContextChanged(bool preferAlbumGain) =>
        ActiveContextChanged?.Invoke(preferAlbumGain);

    public void UpdateNextPlaybackContext(string filePath, bool preferAlbumGain)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        NextContextChanged?.Invoke(filePath, preferAlbumGain);
    }

    public void ReportActivePlaybackState(
        string? filePath,
        ReplayGainTrackData trackData,
        bool preferAlbumGain,
        ReplayGainResolution resolution)
    {
        var snapshot = new ReplayGainPlaybackSnapshot(
            filePath,
            trackData ?? ReplayGainTrackData.Empty,
            preferAlbumGain,
            resolution ?? ReplayGainResolution.Disabled);

        Volatile.Write(ref _currentPlaybackState, snapshot);
        ActivePlaybackStateChanged?.Invoke(snapshot);
    }

    public void EnqueueScan(ReplayGainScanRequest request)
    {
        if (_disposed || request?.Groups is null || request.Groups.Count == 0)
            return;

        _scanCoordinator.Enqueue(request);
    }

    public void CancelScan() => _scanCoordinator.Cancel();

    public async Task ClearCacheAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        await _scanCoordinator.BeginClearAsync(ct).ConfigureAwait(false);
        try
        {
            HashSet<string> affectedPaths;
            await _cacheGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await _cache.ClearAsync(ct).ConfigureAwait(false);

                lock (_entriesLock)
                {
                    affectedPaths = new HashSet<string>(_entries.Keys, StringComparer.OrdinalIgnoreCase);
                    _entries.Clear();
                    _cachedTrackCount = 0;
                    _cacheLoaded = true;
                    _cacheEpoch++;
                }
            }
            finally
            {
                _cacheGate.Release();
            }

            if (CurrentPlaybackState.FilePath is { Length: > 0 } activePath)
                affectedPaths.Add(activePath);

            _scanCoordinator.ResetAfterClear();

            if (affectedPaths.Count > 0)
                TrackDataUpdated?.Invoke(affectedPaths);
        }
        finally
        {
            _scanCoordinator.EndClear();
        }
    }

    public Task CleanupAsync()
    {
        TaskCompletionSource completion;
        lock (_cleanupLock)
        {
            if (_cleanupTask is not null)
                return _cleanupTask;

            _disposed = true;
            _scanCoordinator.RequestStopForCleanup();
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _cleanupTask = completion.Task;
        }

        _ = CompleteCleanupAsync(completion);
        return completion.Task;
    }

    private static readonly TimeSpan DisposeFlushTimeout = TimeSpan.FromSeconds(10);

    public void Dispose()
    {
        try
        {
            Task.Run(CleanupAsync).Wait(DisposeFlushTimeout);
        }
        catch
        {
            // Dispose must never throw or propagate teardown faults.
        }
    }

    private async Task CompleteCleanupAsync(TaskCompletionSource completion)
    {
        try
        {
            await _scanCoordinator.StopAndFlushAsync().ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (Exception ex)
        {
            completion.TrySetException(ex);
        }
    }

    private long GetCacheEpoch()
    {
        lock (_entriesLock)
            return _cacheEpoch;
    }

    private ReplayGainCacheEntry? TryGetValidCacheEntry(string filePath, long fileSizeBytes, long lastWriteTicks)
    {
        if (!TryNormalizeKey(filePath, out var key))
            return null;

        lock (_entriesLock)
        {
            if (!_entries.TryGetValue(key, out var entry))
                return null;

            return entry.FileSizeBytes == fileSizeBytes && entry.LastWriteTimeUtcTicks == lastWriteTicks
                ? entry
                : null;
        }
    }

    private bool TrySetCacheEntry(string filePath, ReplayGainCacheEntry entry, long expectedEpoch)
    {
        if (!TryNormalizeKey(filePath, out var key))
            return false;

        lock (_entriesLock)
        {
            if (expectedEpoch != _cacheEpoch)
                return false;

            if (_entries.TryGetValue(key, out var previous) && !previous.IsScanFailed)
                _cachedTrackCount--;

            _entries[key] = entry;
            if (!entry.IsScanFailed)
                _cachedTrackCount++;

            return true;
        }
    }

    private async Task FlushEntriesSafeAsync(long expectedEpoch, HashSet<string> updatedPaths)
    {
        var saved = false;

        try
        {
            await _cacheGate.WaitAsync().ConfigureAwait(false);
            try
            {
                ReplayGainCacheDocument document;
                lock (_entriesLock)
                {
                    if (expectedEpoch != _cacheEpoch)
                        return;

                    document = new ReplayGainCacheDocument
                    {
                        SchemaVersion = 1,
                        Entries = new Dictionary<string, ReplayGainCacheEntry>(
                            _entries,
                            StringComparer.OrdinalIgnoreCase),
                    };
                }

                await _cache.SaveAsync(document).ConfigureAwait(false);
                saved = true;
            }
            finally
            {
                _cacheGate.Release();
            }
        }
        catch
        {
            // Keep scan loop healthy if background disk persistence fails temporarily.
        }

        if (saved && updatedPaths.Count > 0)
            TrackDataUpdated?.Invoke(updatedPaths);
    }

    private ReplayGainTrackData SafeReadFileTags(string filePath)
    {
        try
        {
            return _fileTagReader(filePath) ?? ReplayGainTrackData.Empty;
        }
        catch
        {
            return ReplayGainTrackData.Empty;
        }
    }

    private bool TryNormalizeKey(string? filePath, out string key)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            key = string.Empty;
            return false;
        }

        try
        {
            key = _cache.NormalizeKey(filePath);
            return !string.IsNullOrWhiteSpace(key);
        }
        catch
        {
            key = string.Empty;
            return false;
        }
    }

    private string NormalizeKeyOrFallback(string filePath) =>
        TryNormalizeKey(filePath, out var key) ? key : filePath.Trim().ToUpperInvariant();

    private bool PathsEqual(string left, string right)
    {
        if (TryNormalizeKey(left, out var leftKey) && TryNormalizeKey(right, out var rightKey))
            return string.Equals(leftKey, rightKey, StringComparison.OrdinalIgnoreCase);

        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}
