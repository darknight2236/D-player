using System.IO;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

internal readonly record struct LibraryStatusMetrics(int TrackCount, int UnavailableRootCount, int WatchUnavailableCount, int CacheWriteFailedCount, int RefreshErrorCount);
internal sealed record LibraryIndexUpdate(bool? HasLibraryRoots = null, int? UnavailableRootCount = null, LibraryGroupingResult? Grouping = null, bool PreserveSelection = false, bool RecomputeSearch = false, bool UpdateStatus = true);

internal sealed class LibraryIndexCoordinator
{
    private readonly ISettingsPersistence _settings;
    private readonly ILibraryRootScanner _rootScanner;
    private readonly ILibraryCache _cache;
    private readonly ILibraryWatcher _watcher;
    private readonly LibraryRefreshScheduler _scheduler;
    private readonly SynchronizationContext _syncContext;
    private readonly Action<bool> _onScanningChanged;
    private readonly Action<LibraryIndexUpdate> _onUpdated;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly Lock _stateGate = new();
    private readonly Lock _taskGate = new();
    private readonly Dictionary<string, Track> _tracksByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LibraryCacheEntry> _cachedEntries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<LibraryCacheEntry>> _rootEntries = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _scanUnavailableRoots = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _watchUnavailableRoots = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _cacheWriteFailedRoots = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<string> _roots = Array.Empty<string>();
    private long _libraryVersion;
    private int _refreshErrorCount;
    private Task? _initializeTask;
    private Task? _monitorTask;
    private Task? _scanTask;
    private volatile bool _monitoringRequested;
    private volatile bool _cleaned;
    private bool _disposed;

    internal LibraryIndexCoordinator(
        ISettingsPersistence settings, ILibraryRootScanner rootScanner, ILibraryCache cache,
        ILibraryWatcher watcher, TimeProvider clock, SynchronizationContext syncContext,
        Action<bool> onScanningChanged, Action<LibraryIndexUpdate> onUpdated)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _rootScanner = rootScanner ?? throw new ArgumentNullException(nameof(rootScanner));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _watcher = watcher ?? throw new ArgumentNullException(nameof(watcher));
        _syncContext = syncContext ?? throw new ArgumentNullException(nameof(syncContext));
        _onScanningChanged = onScanningChanged ?? throw new ArgumentNullException(nameof(onScanningChanged));
        _onUpdated = onUpdated ?? throw new ArgumentNullException(nameof(onUpdated));
        _scheduler = new LibraryRefreshScheduler(
            clock ?? throw new ArgumentNullException(nameof(clock)),
            RunRefreshBatchAsync, ReportRefreshError);
    }

    internal CancellationToken LifetimeToken => _lifetimeCts.Token;
    internal long LibraryVersion => Volatile.Read(ref _libraryVersion);

    internal IReadOnlyDictionary<string, LibraryCacheEntry> CreateCachedEntriesSnapshot()
    {
        lock (_stateGate)
            return new Dictionary<string, LibraryCacheEntry>(_cachedEntries, StringComparer.OrdinalIgnoreCase);
    }

    internal IReadOnlyList<Track> CreateTracksSnapshot()
    {
        lock (_stateGate) return _tracksByPath.Values.ToArray();
    }

    internal LibraryStatusMetrics GetStatusMetrics()
    {
        lock (_stateGate)
            return new LibraryStatusMetrics(
                _tracksByPath.Count, _scanUnavailableRoots.Count,
                _watchUnavailableRoots.Count, _cacheWriteFailedRoots.Count, _refreshErrorCount);
    }

    internal Task InitializeFromCacheAsync()
    {
        lock (_taskGate) return _cleaned ? Task.CompletedTask : _initializeTask = InitializeCoreAsync();
    }

    internal Task ScanInBackgroundAsync()
    {
        lock (_taskGate) return _cleaned ? Task.CompletedTask : _scanTask = ScanInBackgroundCoreAsync();
    }

    internal Task StartWatchingAsync()
    {
        lock (_taskGate)
        {
            if (_cleaned) return Task.CompletedTask;
            _monitoringRequested = true;
            return _monitorTask ??= StartMonitoringCoreAsync();
        }
    }

    internal async Task RefreshFromSettingsAsync(bool forceEvenIfUnchanged)
    {
        var roots = await LoadRootsAsync().ConfigureAwait(false);
        if (!RootsEqual(roots, RootsSnapshot))
        {
            await ChangeRootsAsync(roots, LibraryRefreshReason.RootsChanged).ConfigureAwait(false);
            return;
        }
        if (!forceEvenIfUnchanged) return;

        if (roots.Count > 0 && _scheduler.RootEpoch == 0)
            _scheduler.ReplaceRoots(roots);
        if (_monitoringRequested)
            await ApplyWatcherRootsAsync(_scheduler.RootEpoch, roots).ConfigureAwait(false);
        if (roots.Count == 0)
        {
            await RunOnUiIfAliveAsync(() => _onUpdated(new LibraryIndexUpdate(HasLibraryRoots: false)))
                .ConfigureAwait(false);
            return;
        }
        await RefreshAllQuietlyAsync(LibraryRefreshReason.Manual).ConfigureAwait(false);
    }

    internal void BeginCleanup()
    {
        lock (_taskGate) { if (_cleaned) return; _cleaned = true; }
        _watcher.Changed -= OnWatcherChanged;
        try { _lifetimeCts.Cancel(); } catch (ObjectDisposedException) { }
    }

    internal async Task DrainAsync()
    {
        await _scheduler.StopAsync().ConfigureAwait(false);
        (Task? init, Task? monitor, Task? scan) tasks;
        lock (_taskGate) tasks = (_initializeTask, _monitorTask, _scanTask);
        await WaitQuietAsync(tasks.init).ConfigureAwait(false);
        await WaitQuietAsync(tasks.monitor).ConfigureAwait(false);
        await WaitQuietAsync(tasks.scan).ConfigureAwait(false);
    }

    internal async Task DisposeResourcesAsync()
    {
        lock (_taskGate) { if (_disposed) return; _disposed = true; }
        await _scheduler.DisposeAsync().ConfigureAwait(false);
        _watcher.Dispose();
        _lifetimeCts.Dispose();
    }

    internal async Task CleanupAsync()
    {
        BeginCleanup();
        await DrainAsync().ConfigureAwait(false);
        await DisposeResourcesAsync().ConfigureAwait(false);
    }

    private IReadOnlyList<string> RootsSnapshot
    {
        get { lock (_stateGate) return _roots.ToArray(); }
    }

    private async Task InitializeCoreAsync()
    {
        var roots = await LoadRootsAsync().ConfigureAwait(false);
        var rootEntries = await LoadMissingRootEntriesAsync(roots, reuseExisting: false).ConfigureAwait(false);
        await PublishRootsStateAsync(roots, rootEntries, isInitial: true).ConfigureAwait(false);
    }

    private async Task ScanInBackgroundCoreAsync()
    {
        var roots = RootsSnapshot;
        if (roots.Count == 0)
        {
            roots = await LoadRootsAsync().ConfigureAwait(false);
            if (roots.Count == 0)
            {
                await RunOnUiIfAliveAsync(() => _onUpdated(new LibraryIndexUpdate(HasLibraryRoots: false, UpdateStatus: false)))
                    .ConfigureAwait(false);
                return;
            }
            await ChangeRootsAsync(roots, LibraryRefreshReason.Startup).ConfigureAwait(false);
            return;
        }
        if (_cleaned) return;
        _scheduler.ReplaceRoots(roots);
        await RefreshAllQuietlyAsync(LibraryRefreshReason.Startup).ConfigureAwait(false);
    }

    private async Task ChangeRootsAsync(IReadOnlyList<string> roots, LibraryRefreshReason reason)
    {
        var rootEntries = await LoadMissingRootEntriesAsync(roots, reuseExisting: true).ConfigureAwait(false);
        await PublishRootsStateAsync(roots, rootEntries, isInitial: false).ConfigureAwait(false);
        if (_cleaned) return;

        var epoch = _scheduler.ReplaceRoots(roots);
        if (_monitoringRequested)
            await ApplyWatcherRootsAsync(epoch, roots).ConfigureAwait(false);
        if (roots.Count > 0)
            await RefreshAllQuietlyAsync(reason).ConfigureAwait(false);
    }

    private async Task PublishRootsStateAsync(
        IReadOnlyList<string> roots,
        Dictionary<string, IReadOnlyList<LibraryCacheEntry>> rootEntries,
        bool isInitial)
    {
        var (merged, tracks, grouping) = BuildGroupingSnapshot(roots, rootEntries);
        await RunOnUiIfAliveAsync(() =>
        {
            int unavailableCount;
            lock (_stateGate)
            {
                _roots = isInitial ? roots : roots.ToArray();
                ReplaceDictionary(_rootEntries, rootEntries);
                if (isInitial) { _scanUnavailableRoots.Clear(); _watchUnavailableRoots.Clear(); _cacheWriteFailedRoots.Clear(); }
                else
                {
                    var rootSet = new HashSet<string>(roots, StringComparer.OrdinalIgnoreCase);
                    _scanUnavailableRoots.IntersectWith(rootSet);
                    _watchUnavailableRoots.IntersectWith(rootSet);
                    _cacheWriteFailedRoots.IntersectWith(rootSet);
                }
                ApplyEntriesLocked(merged, tracks);
                unavailableCount = _scanUnavailableRoots.Count;
            }
            _onUpdated(new LibraryIndexUpdate(
                HasLibraryRoots: roots.Count > 0, UnavailableRootCount: unavailableCount,
                Grouping: grouping, PreserveSelection: !isInitial, RecomputeSearch: !isInitial));
        }).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<LibraryRootSnapshot>> RunRefreshBatchAsync(
        LibraryRefreshBatch batch, LibraryScanLease lease)
    {
        if (_cleaned) return Array.Empty<LibraryRootSnapshot>();
        await RunOnUiIfAliveAsync(() => _onScanningChanged(true)).ConfigureAwait(false);
        try
        {
            var results = new List<LibraryRootSnapshot>(batch.Roots.Count);
            foreach (var root in batch.Roots)
            {
                lease.Token.ThrowIfCancellationRequested();
                results.Add(await _rootScanner.ScanAsync(root, lease).ConfigureAwait(false));
            }
            lease.Token.ThrowIfCancellationRequested();

            var (roots, entryCopy, scanFailed, cacheFailed) = ApplyScanSnapshots(results);
            var (merged, tracks, grouping) = BuildGroupingSnapshot(roots, entryCopy);
            await RunOnUiIfAliveAsync(() =>
            {
                if (!_scheduler.IsCurrent(batch)) return;
                bool dataChanged;
                lock (_stateGate)
                {
                    dataChanged = !EntriesEqual(_cachedEntries, merged);
                    ReplaceDictionary(_rootEntries, entryCopy);
                    ReplaceSet(_scanUnavailableRoots, scanFailed);
                    ReplaceSet(_cacheWriteFailedRoots, cacheFailed);
                    if (dataChanged) ApplyEntriesLocked(merged, tracks);
                }
                _onUpdated(new LibraryIndexUpdate(
                    UnavailableRootCount: scanFailed.Count,
                    Grouping: dataChanged ? grouping : null,
                    PreserveSelection: true, RecomputeSearch: dataChanged));
            }).ConfigureAwait(false);
            return results;
        }
        finally
        {
            try { await RunOnUiIfAliveAsync(() => _onScanningChanged(false)).ConfigureAwait(false); }
            catch { /* 关闭期间 UI 队列可能已停止；扫描结果不再需要发布。 */ }
        }
    }

    private (IReadOnlyList<string> Roots, Dictionary<string, IReadOnlyList<LibraryCacheEntry>> Entries,
        HashSet<string> ScanFailed, HashSet<string> CacheFailed)
        ApplyScanSnapshots(IReadOnlyList<LibraryRootSnapshot> results)
    {
        Dictionary<string, IReadOnlyList<LibraryCacheEntry>> entryCopy;
        IReadOnlyList<string> roots;
        HashSet<string> scanFailed;
        HashSet<string> cacheFailed;
        lock (_stateGate)
        {
            entryCopy = new(_rootEntries, StringComparer.OrdinalIgnoreCase);
            roots = _roots.ToArray();
            scanFailed = new(_scanUnavailableRoots, StringComparer.OrdinalIgnoreCase);
            cacheFailed = new(_cacheWriteFailedRoots, StringComparer.OrdinalIgnoreCase);
        }

        foreach (var snapshot in results)
        {
            var root = roots.FirstOrDefault(c => string.Equals(c, snapshot.Root, StringComparison.OrdinalIgnoreCase));
            if (root is null) continue;
            if (snapshot.IsUnavailable)
            {
                scanFailed.Add(root);
                cacheFailed.Remove(root);
                continue;
            }
            scanFailed.Remove(root);
            entryCopy[root] = snapshot.Entries;
            if (snapshot.CacheWriteFailed) cacheFailed.Add(root);
            else cacheFailed.Remove(root);
        }
        return (roots, entryCopy, scanFailed, cacheFailed);
    }

    private async Task StartMonitoringCoreAsync()
    {
        _watcher.Changed += OnWatcherChanged;
        var roots = RootsSnapshot;
        if (roots.Count == 0) return;

        var epoch = _scheduler.ReplaceRoots(roots);
        await ApplyWatcherRootsAsync(epoch, roots).ConfigureAwait(false);
        if (!_cleaned)
            await RefreshAllQuietlyAsync(LibraryRefreshReason.Startup).ConfigureAwait(false);
    }

    private async Task ApplyWatcherRootsAsync(long epoch, IReadOnlyList<string> roots)
    {
        if (!_monitoringRequested || _cleaned) return;
        IReadOnlyList<string> failed;
        try
        {
            failed = await _watcher.ReplaceRootsAsync(epoch, roots, _lifetimeCts.Token)
                .ConfigureAwait(false) ?? Array.Empty<string>();
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) when (_cleaned) { return; }

        var failedSet = new HashSet<string>(failed, StringComparer.OrdinalIgnoreCase);
        await RunOnUiIfAliveAsync(() =>
        {
            lock (_stateGate)
                ReplaceSet(_watchUnavailableRoots, roots.Where(failedSet.Contains));
            _onUpdated(new LibraryIndexUpdate());
        }).ConfigureAwait(false);
    }

    private void OnWatcherChanged(LibraryWatchNotification notification)
    {
        if (_cleaned) return;
        if (notification.Kind == LibraryWatchKind.Unavailable)
        {
            PostStatusUpdate(() => { lock (_stateGate) _watchUnavailableRoots.Add(notification.Root); });
            return;
        }

        var roots = RootsSnapshot;
        if (roots.Count == 0) return;
        var affected = notification.Kind == LibraryWatchKind.Overflow || notification.Path is null
            ? FileSystemLibraryWatcher.AffectedRoots(roots, notification.Root, null)
            : FileSystemLibraryWatcher.AffectedRoots(roots, notification.Path, notification.OldPath);
        if (affected.Count == 0) return;

        bool cleared;
        lock (_stateGate) cleared = _watchUnavailableRoots.Remove(notification.Root);
        if (cleared) PostStatusUpdate(null);
        foreach (var root in affected)
            _scheduler.Invalidate(root, notification.RootEpoch);
    }

    private void ReportRefreshError(Exception _) =>
        PostStatusUpdate(() => { lock (_stateGate) _refreshErrorCount++; });

    private void PostStatusUpdate(Action? mutate) =>
        _syncContext.Post(_ =>
        {
            if (_cleaned) return;
            mutate?.Invoke();
            _onUpdated(new LibraryIndexUpdate());
        }, null);

    private async Task RefreshAllQuietlyAsync(LibraryRefreshReason reason)
    {
        try { await _scheduler.RefreshAllAsync(reason).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* Cleanup 或更新的一轮刷新接管。 */ }
    }

    private void ApplyEntriesLocked(
        IReadOnlyDictionary<string, LibraryCacheEntry> merged, IReadOnlyList<Track> tracks)
    {
        ReplaceDictionary(_cachedEntries, merged);
        _tracksByPath.Clear();
        foreach (var track in tracks) _tracksByPath[Path.GetFullPath(track.FilePath)] = track;
        _libraryVersion++;
    }

    private Task RunOnUiIfAliveAsync(Action action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _syncContext.Post(_ =>
        {
            try { if (!_cleaned) action(); completion.TrySetResult(); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }, null);
        return completion.Task;
    }

    private async Task<IReadOnlyList<string>> LoadRootsAsync()
    {
        try
        {
            var settings = await _settings.LoadAsync().ConfigureAwait(false);
            return LibraryPathNormalizer.NormalizeMany(settings.LibraryFolders);
        }
        catch { return Array.Empty<string>(); }
    }

    private async Task<Dictionary<string, IReadOnlyList<LibraryCacheEntry>>> LoadMissingRootEntriesAsync(
        IReadOnlyList<string> roots, bool reuseExisting)
    {
        var current = new Dictionary<string, IReadOnlyList<LibraryCacheEntry>>(StringComparer.OrdinalIgnoreCase);
        if (reuseExisting)
        {
            lock (_stateGate) ReplaceDictionary(current, _rootEntries);
            var rootSet = new HashSet<string>(roots, StringComparer.OrdinalIgnoreCase);
            foreach (var stale in current.Keys.Where(r => !rootSet.Contains(r)).ToList())
                current.Remove(stale);
        }
        foreach (var root in roots)
        {
            if (current.ContainsKey(root)) continue;
            IReadOnlyList<LibraryCacheEntry> cached;
            try { cached = await _cache.LoadAsync(root).ConfigureAwait(false) ?? Array.Empty<LibraryCacheEntry>(); }
            catch { cached = Array.Empty<LibraryCacheEntry>(); }
            current[root] = cached.OrderBy(e => e.FilePath, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        return current;
    }

    private static (Dictionary<string, LibraryCacheEntry> Merged, Track[] Tracks, LibraryGroupingResult Grouping)
        BuildGroupingSnapshot(
            IReadOnlyList<string> roots,
            IReadOnlyDictionary<string, IReadOnlyList<LibraryCacheEntry>> rootEntries)
    {
        var merged = new Dictionary<string, LibraryCacheEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (!rootEntries.TryGetValue(root, out var entries)) continue;
            foreach (var entry in entries)
            {
                try { merged.TryAdd(Path.GetFullPath(entry.FilePath), entry); }
                catch { /* skip invalid cached path */ }
            }
        }
        var tracks = merged.Values.Select(TrackFromEntry).ToArray();
        return (merged, tracks, LibraryGrouping.Build(tracks));
    }

    private static void ReplaceDictionary<TValue>(
        Dictionary<string, TValue> target, IReadOnlyDictionary<string, TValue> source)
    {
        target.Clear();
        foreach (var pair in source) target[pair.Key] = pair.Value;
    }

    private static void ReplaceSet(HashSet<string> target, IEnumerable<string> source)
    {
        target.Clear();
        target.UnionWith(source);
    }

    private static bool EntriesEqual(
        IReadOnlyDictionary<string, LibraryCacheEntry> left,
        IReadOnlyDictionary<string, LibraryCacheEntry> right) =>
        left.Count == right.Count &&
        left.All(p => right.TryGetValue(p.Key, out var other) && p.Value == other);

    private static bool RootsEqual(IReadOnlyList<string> left, IReadOnlyList<string> right) =>
        left.Count == right.Count &&
        left.All(new HashSet<string>(right, StringComparer.OrdinalIgnoreCase).Contains);

    private static async Task WaitQuietAsync(Task? task)
    {
        if (task is null) return;
        try { await task.ConfigureAwait(false); }
        catch { /* shutdown drains abandoned work */ }
    }

    private static Track TrackFromEntry(LibraryCacheEntry e) =>
        new(e.FilePath, e.Title, e.Artist, e.Album, e.Genre, e.Year,
            e.SampleRate, null, e.Duration, e.TrackNumber, e.DiscNumber);
}
