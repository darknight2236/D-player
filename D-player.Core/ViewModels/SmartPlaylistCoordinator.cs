using System.Collections.Specialized;
using System.ComponentModel;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlayHistory;
using DPlayer.Services.SmartPlaylists;

namespace DPlayer.ViewModels;

/// <summary>PlaylistsViewModel 与 SmartPlaylistCoordinator 之间的内部控制钩子。</summary>
internal interface ISmartPlaylistController
{
    void EvaluateImmediate(PlaylistViewModel playlist, bool keepCurrentTrack);
    void SyncSmartPlaylistFlags(PlaylistViewModel playlist);
}

/// <summary>Phase 43 智能歌单生命周期、活跃/待命冻结与自动防抖刷新协作者。</summary>
internal sealed class SmartPlaylistCoordinator : ISmartPlaylistController
{
    private static readonly TimeSpan DefaultHistoryRefreshDebounce = TimeSpan.FromMilliseconds(750);
    private static readonly IReadOnlyDictionary<string, PlayHistoryEntry> EmptyHistoryEntries =
        new Dictionary<string, PlayHistoryEntry>(StringComparer.OrdinalIgnoreCase);

    private readonly PlaylistsViewModel _playlists;
    private readonly LibraryViewModel _library;
    private readonly IPlaybackService _player;
    private readonly IPlayHistoryService? _playHistory;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _historyRefreshDebounce;
    private readonly SynchronizationContext? _syncContext;
    private readonly ITimer _historyDebounceTimer;
    private readonly HashSet<string> _pendingRefreshIds = new(StringComparer.Ordinal);
    private readonly Lock _refreshGate = new();
    private readonly Lock _taskGate = new();
    private readonly HashSet<Task> _backgroundTasks = new();
    private readonly OneShotCleanup _cleanup = new();

    private bool _autoRefreshEnabled;
    private bool _isResumeStandby;
    private bool _sawScanningTrue;
    private volatile bool _cleaned;

    internal SmartPlaylistCoordinator(
        PlaylistsViewModel playlists,
        LibraryViewModel library,
        IPlaybackService player,
        IPlayHistoryService? playHistory = null,
        TimeProvider? clock = null,
        TimeSpan? historyRefreshDebounce = null)
    {
        ArgumentNullException.ThrowIfNull(playlists);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(player);

        _playlists = playlists;
        _library = library;
        _player = player;
        _playHistory = playHistory;
        _clock = clock ?? TimeProvider.System;
        _historyRefreshDebounce = historyRefreshDebounce ?? DefaultHistoryRefreshDebounce;
        _syncContext = SynchronizationContext.Current;
        _historyDebounceTimer = _clock.CreateTimer(
            OnHistoryDebounceTimerElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);

        _playlists.SmartPlaylistController = this;
        _playlists.PropertyChanged += OnPlaylistsPropertyChanged;
        _playlists.Playlists.CollectionChanged += OnPlaylistsCollectionChanged;
        _library.IndexUpdated += OnLibraryIndexUpdated;
        _library.ScanningStateChanged += OnLibraryScanningStateChanged;
        _player.StateChanged += OnPlayerStateChanged;
        _player.TrackChanged += OnPlayerTrackChanged;
        if (_playHistory is not null)
            _playHistory.HistoryChanged += OnPlayHistoryChanged;

        if (_library.IsScanning)
            _sawScanningTrue = true;
    }

    internal async Task InitializeAfterResumeAsync(bool hasResumedStandbyTrack)
    {
        if (_cleaned) return;
        _isResumeStandby = hasResumedStandbyTrack;

        if (_playHistory is not null)
        {
            try { await _playHistory.EnsureInitializedAsync().ConfigureAwait(true); }
            catch { /* 历史服务初始化异常不阻断启动，回退内存快照继续求值 */ }

            try
            {
                await _playHistory.RecordLibrarySnapshotAsync(
                    _library.GetTracksSnapshot(), completeBackfillIfPending: false).ConfigureAwait(true);
            }
            catch { /* 快照记录失败不打断启动求值 */ }
        }

        if (_cleaned) return;
        _historyDebounceTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _autoRefreshEnabled = true;
        RefreshAllSmartPlaylists();
    }

    internal bool IsFrozen(PlaylistViewModel vm) =>
        vm.IsSmartPlaylist
        && _playlists.CurrentPlaylistId == vm.Id
        && (_player.State is PlayState.Playing or PlayState.Paused
            || vm.IsLoadingTrack
            || _playlists.IsLoadingUpNextTrack
            || (_isResumeStandby && _player.CurrentTrack is not null));

    public void SyncSmartPlaylistFlags(PlaylistViewModel playlist)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        if (playlist.IsSmartPlaylist)
            playlist.LibraryHasRoots = _library.HasLibraryRoots;
    }

    internal void NotifyActiveTrackLoadFinished()
    {
        if (!_cleaned && _player.State == PlayState.Stopped)
            FlushUnfrozenPendingRefreshes();
    }

    public void EvaluateImmediate(PlaylistViewModel playlist, bool keepCurrentTrack)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        using (_refreshGate.EnterScope())
        {
            if (_cleaned || playlist.SmartRule is not { } rule) return;

            playlist.LibraryHasRoots = _library.HasLibraryRoots;
            _pendingRefreshIds.Remove(playlist.Id);

            var newTracks = EvaluateTracks(rule);
            if (!keepCurrentTrack || !IsFrozen(playlist))
                ApplyNonFrozenReplacement(playlist, newTracks);
            else
                ApplyFrozenImmediateReplacement(playlist, newTracks);
        }
    }

    internal Task CleanupAsync()
        => _cleanup.RunAsync(async () =>
        {
            Task[] pending;
            lock (_taskGate) pending = _backgroundTasks.ToArray();

            foreach (var task in pending)
            {
                try { await task.ConfigureAwait(false); }
                catch { /* 关闭期间排空在途快照任务 */ }
            }

            if (_playHistory is not null)
            {
                try { await _playHistory.CleanupAsync().ConfigureAwait(false); }
                catch { /* 关闭期间容忍历史落盘 IO 异常 */ }
            }
        }, onFirst: () =>
        {
            _cleaned = true;
            _playlists.PropertyChanged -= OnPlaylistsPropertyChanged;
            _playlists.Playlists.CollectionChanged -= OnPlaylistsCollectionChanged;
            _library.IndexUpdated -= OnLibraryIndexUpdated;
            _library.ScanningStateChanged -= OnLibraryScanningStateChanged;
            _player.StateChanged -= OnPlayerStateChanged;
            _player.TrackChanged -= OnPlayerTrackChanged;
            if (_playHistory is not null)
                _playHistory.HistoryChanged -= OnPlayHistoryChanged;
            _historyDebounceTimer.Dispose();
        });

    private void OnPlaylistsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_cleaned) return;

        if (e.PropertyName == nameof(PlaylistsViewModel.CurrentPlaylistId))
        {
            _isResumeStandby = false;
            FlushUnfrozenPendingRefreshes();
            return;
        }

        if (e.PropertyName == nameof(PlaylistsViewModel.ViewedPlaylist)
            && _autoRefreshEnabled
            && _playlists.ViewedPlaylist is { IsSmartPlaylist: true } viewed)
        {
            RefreshTargetedSmartPlaylist(viewed);
        }
    }

    private void OnPlaylistsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_cleaned && _pendingRefreshIds.Count > 0)
            _pendingRefreshIds.RemoveWhere(id => !_playlists.Playlists.Any(p => p.Id == id));
    }

    private void OnLibraryIndexUpdated()
    {
        if (_cleaned) return;

        SyncAllSmartPlaylistFlags();
        if (!_autoRefreshEnabled) return;

        if (_playHistory is not null)
            TrackBackgroundTask(RecordLibrarySnapshotCoreAsync(_library.GetTracksSnapshot(), completeBackfillIfPending: false));

        RefreshAllSmartPlaylists();
    }

    private void OnLibraryScanningStateChanged(bool isScanning)
    {
        if (_cleaned) return;
        if (isScanning) { _sawScanningTrue = true; return; }
        if (!_sawScanningTrue) return;

        _sawScanningTrue = false;
        if (_playHistory is null) return;

        var tracks = _library.GetTracksSnapshot();
        TrackBackgroundTask(RecordLibrarySnapshotCoreAsync(tracks, completeBackfillIfPending: tracks.Count > 0));
    }

    private void OnPlayerStateChanged(PlayState state)
    {
        if (_cleaned) return;
        _isResumeStandby = false;
        if (state == PlayState.Stopped)
            FlushUnfrozenPendingRefreshes();
    }

    private void OnPlayerTrackChanged(Track? track)
    {
        if (_cleaned || track is not null) return;
        _isResumeStandby = false;
        FlushUnfrozenPendingRefreshes();
    }

    private void OnPlayHistoryChanged()
    {
        if (!_cleaned && _autoRefreshEnabled)
            _historyDebounceTimer.Change(_historyRefreshDebounce, Timeout.InfiniteTimeSpan);
    }

    private void OnHistoryDebounceTimerElapsed(object? state)
    {
        if (!_cleaned && _autoRefreshEnabled)
            RunOnCapturedContext(RefreshAllSmartPlaylists);
    }

    private void SyncAllSmartPlaylistFlags()
    {
        bool hasRoots = _library.HasLibraryRoots;
        foreach (var vm in _playlists.Playlists)
        {
            if (vm.IsSmartPlaylist)
                vm.LibraryHasRoots = hasRoots;
        }
    }

    private void RefreshAllSmartPlaylists()
    {
        using (_refreshGate.EnterScope())
        {
            if (_cleaned) return;
            bool hasRoots = _library.HasLibraryRoots;
            foreach (var vm in _playlists.Playlists)
            {
                if (!vm.IsSmartPlaylist) continue;
                vm.LibraryHasRoots = hasRoots;
                RefreshTargetedSmartPlaylistCore(vm);
            }
        }
    }

    private void RefreshTargetedSmartPlaylist(PlaylistViewModel vm)
    {
        using (_refreshGate.EnterScope())
        {
            if (!_cleaned)
                RefreshTargetedSmartPlaylistCore(vm);
        }
    }

    private void RefreshTargetedSmartPlaylistCore(PlaylistViewModel vm)
    {
        if (vm.SmartRule is not { } rule) return;

        vm.LibraryHasRoots = _library.HasLibraryRoots;
        if (IsFrozen(vm))
        {
            _pendingRefreshIds.Add(vm.Id);
            return;
        }

        _pendingRefreshIds.Remove(vm.Id);
        ApplyNonFrozenReplacement(vm, EvaluateTracks(rule));
    }

    private void FlushUnfrozenPendingRefreshes()
    {
        using (_refreshGate.EnterScope())
        {
            if (_cleaned || _pendingRefreshIds.Count == 0) return;

            foreach (var id in _pendingRefreshIds.ToArray())
            {
                var vm = _playlists.Playlists.FirstOrDefault(p => p.Id == id);
                if (vm is null || vm.SmartRule is not { } rule)
                {
                    _pendingRefreshIds.Remove(id);
                    continue;
                }

                if (IsFrozen(vm)) continue;

                _pendingRefreshIds.Remove(id);
                vm.LibraryHasRoots = _library.HasLibraryRoots;
                ApplyNonFrozenReplacement(vm, EvaluateTracks(rule));
            }
        }
    }

    private IReadOnlyList<Track> EvaluateTracks(SmartPlaylistRule rule)
    {
        IReadOnlyDictionary<string, PlayHistoryEntry> entries;
        try { entries = _playHistory?.GetSnapshot().Entries ?? EmptyHistoryEntries; }
        catch { entries = EmptyHistoryEntries; }

        return SmartPlaylistEvaluator.Evaluate(
            rule, _library.GetTracksSnapshot(), entries, _clock.GetUtcNow().UtcDateTime);
    }

    private void ApplyNonFrozenReplacement(PlaylistViewModel vm, IReadOnlyList<Track> newTracks)
    {
        if (HasSameTracksAndMetadata(vm.Queue, newTracks))
        {
            if (vm.CurrentIndex != -1)
            {
                RunQueueBatch(vm, () => { vm.CurrentIndex = -1; vm.ClearShuffleHistory(); });
                if (ReferenceEquals(_playlists.CurrentPlaylist, vm))
                    _playlists.RefreshUpNextCommandStates();
            }
            else
            {
                vm.ClearShuffleHistory();
            }
            return;
        }

        RunQueueBatch(vm, () =>
        {
            vm.ReplaceQueue(newTracks);
            vm.CurrentIndex = -1;
            vm.ClearShuffleHistory();
        });

        if (ReferenceEquals(_playlists.CurrentPlaylist, vm))
            _playlists.RefreshUpNextCommandStates();
    }

    private void ApplyFrozenImmediateReplacement(PlaylistViewModel vm, IReadOnlyList<Track> newTracks)
    {
        Track? existingTrack = vm.HasCurrentTrack
            ? vm.Queue[vm.CurrentIndex]
            : (!_playlists.IsPlayingUpNext ? _player.CurrentTrack : null);
        string? currentPath = existingTrack?.FilePath;

        if (existingTrack is { AlbumArt: null }
            && _player.CurrentTrack is { AlbumArt: not null } playerTrack
            && TrackPathsEqual(existingTrack.FilePath, playerTrack.FilePath))
        {
            existingTrack = GaplessTrackMetadataHelper.MergeMissingFields(existingTrack, playerTrack);
        }

        int matchingNewIndex = -1;
        IReadOnlyList<Track> tracksToApply = newTracks;
        if (!string.IsNullOrWhiteSpace(currentPath))
        {
            for (int i = 0; i < newTracks.Count; i++)
            {
                if (TrackPathsEqual(newTracks[i].FilePath, currentPath))
                {
                    matchingNewIndex = i;
                    break;
                }
            }
        }

        if (matchingNewIndex >= 0 && existingTrack is not null)
        {
            var merged = GaplessTrackMetadataHelper.MergeMissingFields(newTracks[matchingNewIndex], existingTrack);
            if (!ReferenceEquals(merged, newTracks[matchingNewIndex]))
            {
                var copy = new Track[newTracks.Count];
                for (int i = 0; i < newTracks.Count; i++)
                    copy[i] = i == matchingNewIndex ? merged : newTracks[i];
                tracksToApply = copy;
            }
        }

        RunQueueBatch(vm, () =>
        {
            vm.ReplaceQueue(tracksToApply);
            vm.CurrentIndex = matchingNewIndex;
            vm.ClearShuffleHistory();
        });

        _playlists.RefreshUpNextCommandStates();
    }

    private static void RunQueueBatch(PlaylistViewModel vm, Action action)
    {
        vm.BeginQueueBatch();
        try { action(); }
        finally { vm.EndQueueBatch(); }
    }

    private async Task RecordLibrarySnapshotCoreAsync(IReadOnlyList<Track> tracks, bool completeBackfillIfPending)
    {
        if (_playHistory is null || _cleaned) return;
        try { await _playHistory.RecordLibrarySnapshotAsync(tracks, completeBackfillIfPending).ConfigureAwait(false); }
        catch { /* 后台曲库快照记录失败不中断运行 */ }
    }

    private void TrackBackgroundTask(Task task)
    {
        if (task.IsCompleted) return;
        lock (_taskGate)
        {
            if (_cleaned) return;
            _backgroundTasks.Add(task);
        }
        _ = RemoveWhenDoneAsync(task);
    }

    private async Task RemoveWhenDoneAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch { /* 后台快照异常已在内部处理 */ }
        finally
        {
            lock (_taskGate) _backgroundTasks.Remove(task);
        }
    }

    private void RunOnCapturedContext(Action action)
    {
        if (_cleaned) return;
        if (_syncContext is null || ReferenceEquals(SynchronizationContext.Current, _syncContext))
        {
            action();
            return;
        }
        _syncContext.Post(_ => { if (!_cleaned) action(); }, null);
    }

    private static bool TrackPathsEqual(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left)
        && !string.IsNullOrWhiteSpace(right)
        && (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)
            || string.Equals(TrackLocator.NormalizeUpperKey(left), TrackLocator.NormalizeUpperKey(right), StringComparison.Ordinal));

    private static bool HasSameTracksAndMetadata(IList<Track> current, IReadOnlyList<Track> next)
    {
        if (current.Count != next.Count) return false;

        for (int i = 0; i < current.Count; i++)
        {
            var a = current[i];
            var b = next[i];
            if (ReferenceEquals(a, b)) continue;

            if (!string.Equals(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(a.Title, b.Title, StringComparison.Ordinal)
                || !string.Equals(a.Artist, b.Artist, StringComparison.Ordinal)
                || !string.Equals(a.Album, b.Album, StringComparison.Ordinal)
                || !string.Equals(a.Genre, b.Genre, StringComparison.Ordinal)
                || a.Year != b.Year
                || a.SampleRate != b.SampleRate
                || a.Duration != b.Duration
                || a.TrackNumber != b.TrackNumber
                || a.DiscNumber != b.DiscNumber)
            {
                return false;
            }
        }

        return true;
    }
}
