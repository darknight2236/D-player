using DPlayer.Models;

namespace DPlayer.Services.PlayHistory;

/// <summary>
/// <see cref="IPlayHistoryService"/> 默认实现：维护播放次数与首次入库时间的线程安全内存快照，
/// 持有 <see cref="PlayCompletionTracker"/> 监听完整播放，并提供 2 秒防抖写盘与退出强制刷盘。
/// </summary>
public sealed class PlayHistoryService : IPlayHistoryService
{
    private static readonly TimeSpan DefaultSaveDebounce = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DisposeFlushTimeout = TimeSpan.FromSeconds(5);

    private readonly IPlayHistoryStore _store;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _saveDebounce;
    private readonly PlayCompletionTracker _tracker;
    private readonly Lock _stateLock = new();
    private readonly Lock _cleanupLock = new();
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly SemaphoreSlim _snapshotGate = new(1, 1);
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    private Dictionary<string, PlayHistoryEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private bool _backfillCompleted;
    private volatile bool _initialized;
    private volatile bool _stopping;
    private long _mutationVersion;
    private long _savedVersion;
    private ITimer? _debounceTimer;
    private Task _inFlightSaveTask = Task.CompletedTask;
    private Task? _cleanupTask;

    internal Task PendingSaveTask => Volatile.Read(ref _inFlightSaveTask);

    public event Action? HistoryChanged;

    public PlayHistoryService(
        IPlayHistoryStore store,
        IPlaybackService playbackService,
        TimeProvider? clock = null,
        TimeSpan? saveDebounce = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(playbackService);

        if (saveDebounce.HasValue && saveDebounce.Value < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(saveDebounce), saveDebounce.Value, "Save debounce cannot be negative.");

        _store = store;
        _clock = clock ?? TimeProvider.System;
        _saveDebounce = saveDebounce ?? DefaultSaveDebounce;
        _tracker = new PlayCompletionTracker(playbackService, RecordCompletedPlay, _clock);
    }

    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        if (_initialized)
            return;

        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        bool notifyAfterMerge = false;
        try
        {
            if (_initialized)
                return;

            var loaded = await _store.LoadAsync(ct).ConfigureAwait(false);
            var merged = new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase);

            if (loaded.Entries is not null)
            {
                foreach (var (rawKey, entry) in loaded.Entries)
                {
                    if (entry is null || string.IsNullOrWhiteSpace(rawKey))
                        continue;

                    try
                    {
                        merged[_store.NormalizeKey(rawKey)] = entry;
                    }
                    catch
                    {
                        // Ignore unparseable keys from custom store implementations
                    }
                }
            }

            lock (_stateLock)
            {
                bool hadDiskData = merged.Count > 0 || loaded.BackfillCompleted;

                foreach (var (preKey, preEntry) in _entries)
                {
                    if (merged.TryGetValue(preKey, out var diskEntry))
                    {
                        int baseCount = diskEntry.PlayCount > 0 ? diskEntry.PlayCount : 0;
                        merged[preKey] = new PlayHistoryEntry(
                            PlayCount: baseCount + Math.Max(0, preEntry.PlayCount),
                            LastPlayedUtc: MaxNullableUtc(diskEntry.LastPlayedUtc, preEntry.LastPlayedUtc),
                            FirstSeenUtc: diskEntry.FirstSeenUtc ?? preEntry.FirstSeenUtc);
                    }
                    else
                    {
                        merged[preKey] = preEntry;
                    }
                }

                _entries = merged;
                _backfillCompleted = loaded.BackfillCompleted;
                _initialized = true;
                notifyAfterMerge = hadDiskData && _mutationVersion > 0;
            }
        }
        finally
        {
            _initGate.Release();
        }

        if (notifyAfterMerge)
            HistoryChanged?.Invoke();
    }

    public PlayHistoryDocument GetSnapshot()
    {
        lock (_stateLock)
        {
            return CreateSnapshotLocked();
        }
    }

    public void RecordCompletedPlay(string filePath, DateTime completedAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        if (_stopping)
            return;

        var key = _store.NormalizeKey(filePath);
        var utc = EnsureUtc(completedAtUtc);

        lock (_stateLock)
        {
            if (_stopping)
                return;

            if (_entries.TryGetValue(key, out var existing))
            {
                int baseCount = existing.PlayCount > 0 ? existing.PlayCount : 0;
                _entries[key] = new PlayHistoryEntry(
                    PlayCount: baseCount + 1,
                    LastPlayedUtc: utc,
                    FirstSeenUtc: existing.FirstSeenUtc);
            }
            else
            {
                _entries[key] = new PlayHistoryEntry(
                    PlayCount: 1,
                    LastPlayedUtc: utc,
                    FirstSeenUtc: null);
            }

            _mutationVersion++;
            ArmDebounceTimerLocked();
        }

        HistoryChanged?.Invoke();
    }

    public async Task<bool> RecordLibrarySnapshotAsync(
        IReadOnlyList<Track> libraryTracks,
        bool completeBackfillIfPending,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(libraryTracks);

        if (_stopping)
            return false;

        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        await _snapshotGate.WaitAsync(ct).ConfigureAwait(false);
        bool changed;
        try
        {
            if (_stopping)
                return false;

            bool backfillCompleted;
            HashSet<string> keysWithFirstSeen;
            lock (_stateLock)
            {
                backfillCompleted = _backfillCompleted;
                keysWithFirstSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, entry) in _entries)
                {
                    if (entry.FirstSeenUtc is not null)
                        keysWithFirstSeen.Add(key);
                }
            }

            var nowUtc = _clock.GetUtcNow().UtcDateTime;
            var probed = await Task.Run(
                () => LibraryFirstSeenRecorder.ProbeMissingFirstSeenTimestamps(
                    libraryTracks,
                    keysWithFirstSeen,
                    backfillCompleted,
                    nowUtc,
                    _store.NormalizeKey),
                ct).ConfigureAwait(false);

            lock (_stateLock)
            {
                if (_stopping)
                    return false;

                changed = LibraryFirstSeenRecorder.ApplyProbedTimestamps(
                    _entries,
                    ref _backfillCompleted,
                    libraryTracks.Count,
                    probed,
                    completeBackfillIfPending);

                if (changed)
                {
                    _mutationVersion++;
                    ArmDebounceTimerLocked();
                }
            }
        }
        finally
        {
            _snapshotGate.Release();
        }

        if (changed)
            HistoryChanged?.Invoke();

        return changed;
    }

    public Task FlushAsync(CancellationToken ct = default) =>
        FlushInternalAsync(ct);

    public Task CleanupAsync()
    {
        lock (_cleanupLock)
        {
            if (_cleanupTask is not null)
                return _cleanupTask;

            _stopping = true;
            _tracker.Dispose();
            lock (_stateLock)
            {
                DisposeDebounceTimerLocked();
            }

            _cleanupTask = RunCleanupFlushAsync();
            return _cleanupTask;
        }
    }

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

    private PlayHistoryDocument CreateSnapshotLocked() =>
        new()
        {
            SchemaVersion = 1,
            BackfillCompleted = _backfillCompleted,
            Entries = new Dictionary<string, PlayHistoryEntry>(_entries, StringComparer.OrdinalIgnoreCase),
        };

    private void ArmDebounceTimerLocked()
    {
        if (_stopping)
            return;

        if (_debounceTimer is null)
        {
            _debounceTimer = _clock.CreateTimer(
                static state => ((PlayHistoryService)state!).OnDebounceTimerElapsed(),
                this,
                _saveDebounce,
                Timeout.InfiniteTimeSpan);
        }
        else
        {
            _debounceTimer.Change(_saveDebounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void CancelDebounceTimerLocked()
    {
        _debounceTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void DisposeDebounceTimerLocked()
    {
        var timer = _debounceTimer;
        _debounceTimer = null;
        timer?.Dispose();
    }

    private void OnDebounceTimerElapsed()
    {
        if (_stopping)
            return;

        var task = SaveOnceFromDebounceAsync();
        Volatile.Write(ref _inFlightSaveTask, task);
    }

    private async Task SaveOnceFromDebounceAsync()
    {
        try
        {
            bool needsSave;
            bool initialized;
            lock (_stateLock)
            {
                needsSave = _mutationVersion > _savedVersion;
                initialized = _initialized;
            }

            if (!needsSave || _stopping)
                return;

            if (!initialized)
                await EnsureInitializedAsync(CancellationToken.None).ConfigureAwait(false);

            await _saveGate.WaitAsync().ConfigureAwait(false);
            try
            {
                long targetVersion;
                PlayHistoryDocument snapshot;
                lock (_stateLock)
                {
                    if (_stopping || _mutationVersion <= _savedVersion)
                        return;

                    targetVersion = _mutationVersion;
                    snapshot = CreateSnapshotLocked();
                }

                await _store.SaveAsync(snapshot, CancellationToken.None).ConfigureAwait(false);

                lock (_stateLock)
                {
                    if (targetVersion > _savedVersion)
                        _savedVersion = targetVersion;
                }
            }
            finally
            {
                _saveGate.Release();
            }
        }
        catch
        {
            // Retain dirty version on transient background persistence failure so subsequent save/FlushAsync retries.
        }
    }

    private async Task FlushInternalAsync(CancellationToken ct)
    {
        bool needsInit;
        lock (_stateLock)
        {
            CancelDebounceTimerLocked();
            needsInit = _mutationVersion > _savedVersion && !_initialized;
        }

        if (needsInit)
            await EnsureInitializedAsync(ct).ConfigureAwait(false);

        await _saveGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (true)
            {
                long targetVersion;
                PlayHistoryDocument snapshot;
                lock (_stateLock)
                {
                    CancelDebounceTimerLocked();
                    if (_mutationVersion <= _savedVersion)
                        break;

                    targetVersion = _mutationVersion;
                    snapshot = CreateSnapshotLocked();
                }

                await _store.SaveAsync(snapshot, ct).ConfigureAwait(false);

                lock (_stateLock)
                {
                    if (targetVersion > _savedVersion)
                        _savedVersion = targetVersion;

                    if (_mutationVersion <= _savedVersion)
                        break;
                }
            }
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private async Task RunCleanupFlushAsync()
    {
        var inFlight = Volatile.Read(ref _inFlightSaveTask);
        try
        {
            await inFlight.ConfigureAwait(false);
        }
        catch
        {
            // FlushInternalAsync below handles any remaining unsaved state.
        }

        await FlushInternalAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private static DateTime? MaxNullableUtc(DateTime? left, DateTime? right)
    {
        if (left is null) return right;
        if (right is null) return left;
        var l = EnsureUtc(left.Value);
        var r = EnsureUtc(right.Value);
        return r >= l ? r : l;
    }

    private static DateTime EnsureUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
}
