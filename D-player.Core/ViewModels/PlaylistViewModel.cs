using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.Cue;
using DPlayer.Services.PlaylistFiles;

namespace DPlayer.ViewModels;

/// <summary>
/// 播放队列 ViewModel 宿主 —— 组合播放顺序、I/O 编排、队列编辑与无缝预装协作者。
/// 维持公开 API、6 参构造器、PendingGaplessPreloadTask 与双令牌并发不变量。
/// </summary>
public partial class PlaylistViewModel : ObservableObject, IPlaylistGaplessHost
{
    private readonly IPlaybackService _player;
    private readonly ITrackMetadataReader _metadataReader;
    private readonly IReplayGainService? _replayGainService;
    private readonly PlaylistPlaybackOrder _playbackOrder;
    private readonly PlaylistTransferCoordinator _transfer;
    private readonly PlaylistGaplessCoordinator _gapless;

    private string? _sortColumn;
    private ListSortDirection _sortDirection = ListSortDirection.Ascending;

    /// <summary>当前生效的表头排序列；null 表示未按表头排序（或智能歌单处于规则默认排序）。</summary>
    public string? SortColumn => _sortColumn;

    /// <summary>当前表头排序方向。</summary>
    public ListSortDirection SortDirection => _sortDirection;
    private SmartPlaylistRule? _smartRule;
    private bool _libraryHasRoots = true;
    private int _activePlayLoadDepth;

    /// <summary>
    /// PlayTrackAtAsync / 队列结构编辑重入哨兵：与无缝会话令牌 _gaplessSessionToken 严格解耦，
    /// 防止曲中删改非当前曲目误杀合法的 GaplessTransitioned 事件。
    /// </summary>
    private int _playToken;

    /// <summary>由 PlaylistsViewModel 在 HookPlaylistVm 中设置，用于读取全局 Shuffle/Repeat 状态。</summary>
    internal PlaylistsViewModel? Container { get; set; }

    /// <summary>供单测与上层 await 在途无缝预装任务。</summary>
    internal Task PendingGaplessPreloadTask => _gapless.PendingPreloadTask;

    /// <summary>当前是否正处于 PlayTrackAtAsync 异步读标签/装载切换窗口（防止切歌瞬态 Stopped 误解冻智能歌单）。</summary>
    internal bool IsLoadingTrack => _activePlayLoadDepth > 0;

    /// <summary>歌单主键(GUID); 创建时一次性确定, 不可变。</summary>
    public string Id { get; }

    /// <summary>文件夹绑定歌单的源文件夹路径; null 表示普通歌单。</summary>
    public string? SourceFolder { get; }

    /// <summary>是否为文件夹绑定歌单。sidebar DataTemplate 用。</summary>
    public bool HasSourceFolder => SourceFolder is not null;

    /// <summary>Phase 43 智能歌单规则；非 null 表示智能歌单。</summary>
    public SmartPlaylistRule? SmartRule
    {
        get => _smartRule;
        internal set
        {
            var normalized = value is { } r ? SmartPlaylistPresetCatalog.NormalizeRule(r) : null;
            if (EqualityComparer<SmartPlaylistRule?>.Default.Equals(_smartRule, normalized))
                return;

            _smartRule = normalized;
            SyncSortStateFromSmartRule();
            OnPropertyChanged(nameof(SmartRule));
            OnPropertyChanged(nameof(IsSmartPlaylist));
            OnPropertyChanged(nameof(CanManualAppend));
            OnPropertyChanged(nameof(CanEditTracks));
            OnPropertyChanged(nameof(ShowSmartEmptyState));
            OnPropertyChanged(nameof(SmartEmptyStateText));
            AddToQueueCommand.NotifyCanExecuteChanged();
            ImportFolderToCurrentCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsSmartPlaylist => SmartRule is not null;

    public bool CanManualAppend => !HasSourceFolder && !IsSmartPlaylist;

    public bool CanEditTracks => !IsSmartPlaylist;

    internal bool LibraryHasRoots
    {
        get => _libraryHasRoots;
        set
        {
            if (_libraryHasRoots != value)
            {
                _libraryHasRoots = value;
                OnPropertyChanged(nameof(SmartEmptyStateText));
            }
        }
    }

    public bool ShowSmartEmptyState => IsSmartPlaylist && Queue.Count == 0;

    public string SmartEmptyStateText
    {
        get
        {
            if (_smartRule is not { } rule)
                return string.Empty;
            if (!_libraryHasRoots)
                return "先在设置中添加音乐库目录";
            if (rule.Preset is SmartPlaylistPreset.MostPlayed or SmartPlaylistPreset.Played or SmartPlaylistPreset.NotPlayedFor)
                return "完整听完歌曲后，这里会自动出现";
            return "暂时没有符合条件的歌曲";
        }
    }

    /// <summary>歌单显示名; 仅展示, 可重命名, 可重复。</summary>
    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>容器侧设置: 本 VM 是否为当前正在播放的歌单。仅读; 由 PlaylistsViewModel 维护。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCurrentTrackHighlighted))]
    [NotifyCanExecuteChangedFor(nameof(NextTrackCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrevTrackCommand))]
    private bool _isActivePlaylist;

    /// <summary>该歌单是否正在后台扫描。由 PlaylistsViewModel 设置。</summary>
    [ObservableProperty]
    private bool _isScanning;

    /// <summary>最近一次扫描是否失败。由 PlaylistsViewModel 设置。</summary>
    [ObservableProperty]
    private bool _hasScanError;

    private readonly BatchObservableCollection<Track> _queue = new();

    /// <summary>当前播放队列。ObservableCollection 自动通知 UI 增删改（底层支持单次 Reset 批量更新）。</summary>
    public ObservableCollection<Track> Queue => _queue;

    /// <summary>当前播放曲在 Queue 中的索引；-1 表示未选/队列空。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrentTrack))]
    [NotifyCanExecuteChangedFor(nameof(PlayCurrentCommand))]
    [NotifyCanExecuteChangedFor(nameof(NextTrackCommand))]
    [NotifyCanExecuteChangedFor(nameof(PrevTrackCommand))]
    private int _currentIndex = -1;

    /// <summary>UI 列表选中项（与"当前播放曲"无关，仅供 Delete 键定位）。</summary>
    [ObservableProperty]
    private Track? _selectedTrack;

    private bool ShuffleEnabled => Container?.ShuffleEnabled ?? false;
    private RepeatMode RepeatMode => Container?.RepeatMode ?? RepeatMode.Off;

    /// <summary>当前是否有正在播放的曲（用于 Next/Prev 按钮 CanExecute）。</summary>
    public bool HasCurrentTrack => CurrentIndex >= 0 && CurrentIndex < Queue.Count;

    /// <summary>当前歌单行是否应点亮紫色 ▶（播插队曲期间熄灭原歌单行标记）。</summary>
    public bool IsCurrentTrackHighlighted =>
        IsActivePlaylist && !(Container?.IsPlayingUpNext ?? false);

    private bool CanExecuteNextTrack =>
        IsActivePlaylist && Container is not null ? Container.CanNextTrack : HasCurrentTrack;

    private bool CanExecutePrevTrack =>
        IsActivePlaylist && Container is not null ? Container.CanPreviousTrack : HasCurrentTrack;

    // —— IPlaylistGaplessHost 显式实现 ——
    IList<Track> IPlaylistGaplessHost.Queue => Queue;
    bool IPlaylistGaplessHost.ShuffleEnabled => ShuffleEnabled;
    RepeatMode IPlaylistGaplessHost.RepeatMode => RepeatMode;
    bool IPlaylistGaplessHost.IsPlayingUpNext => Container?.IsPlayingUpNext == true;
    Track? IPlaylistGaplessHost.ActiveUpNextTrack => Container?.ActiveUpNextTrack;
    IReadOnlyList<Track>? IPlaylistGaplessHost.UpNextTracks => Container?.UpNextTracks;
    void IPlaylistGaplessHost.ClearActiveUpNextTrack() => Container?.ClearActiveUpNextTrack();
    void IPlaylistGaplessHost.ConsumeArmedUpNextTrack(Track armedTrack, Track actualTrack)
        => Container?.ConsumeArmedUpNextTrack(armedTrack, actualTrack);
    void IPlaylistGaplessHost.UpdateActiveUpNextMetadata(Track actualTrack)
        => Container?.UpdateActiveUpNextMetadata(actualTrack);
    bool IPlaylistGaplessHost.ComputePreferAlbumGainForIndex(int index)
        => ComputePreferAlbumGainForIndex(index);

    public PlaylistViewModel(
        Models.Playlist seed,
        IPlaybackService player,
        IFileDialogService fileDialog,
        ITrackMetadataReader metadataReader,
        IPlaylistFileService playlistFiles,
        IReplayGainService? replayGainService = null)
    {
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(fileDialog);
        ArgumentNullException.ThrowIfNull(metadataReader);
        ArgumentNullException.ThrowIfNull(playlistFiles);

        _player = player;
        _metadataReader = metadataReader;
        _replayGainService = replayGainService;
        _playbackOrder = new PlaylistPlaybackOrder();
        _transfer = new PlaylistTransferCoordinator(fileDialog, metadataReader, playlistFiles);
        _gapless = new PlaylistGaplessCoordinator(this, player, metadataReader, _playbackOrder, replayGainService);

        Id = seed.Id;
        Name = seed.Name;
        SourceFolder = seed.SourceFolder;
        _smartRule = seed.SmartRule is { } r ? SmartPlaylistPresetCatalog.NormalizeRule(r) : null;
        _sortColumn = _smartRule?.SortColumn;
        _sortDirection = _smartRule?.SortDescending == true ? ListSortDirection.Descending : ListSortDirection.Ascending;

        _player.TrackEnded += HandleTrackEnded;
        _player.GaplessTransitioned += _gapless.HandleGaplessTransitioned;
        _player.StateChanged += _gapless.HandlePlayerStateChanged;

        Queue.CollectionChanged += (_, _) =>
        {
            RebuildFilterProjection();
            OnPropertyChanged(nameof(HasCurrentTrack));
            OnPropertyChanged(nameof(ShowSmartEmptyState));
            NextTrackCommand.NotifyCanExecuteChanged();
            PrevTrackCommand.NotifyCanExecuteChanged();
            PlayCurrentCommand.NotifyCanExecuteChanged();
            _gapless.OnQueueCollectionChanged();
        };

        var seedItems = seed.Items ?? Array.Empty<string>();
        var existing = seedItems.Where(CueSheetCache.Exists).ToList();
        _queue.AddRange(existing.Select(_metadataReader.CreateFallback));
        RebuildFilterProjection();

        CurrentIndex = PlaylistQueueEditor.MapCurrentIndexAfterFilter(seedItems, existing, seed.CurrentIndex);
    }

    partial void OnIsActivePlaylistChanged(bool value) => _gapless.OnIsActivePlaylistChanged(value);

    internal void NotifyUpNextStateChanged()
    {
        OnPropertyChanged(nameof(IsCurrentTrackHighlighted));
        NextTrackCommand.NotifyCanExecuteChanged();
        PrevTrackCommand.NotifyCanExecuteChanged();
    }

    internal void CancelGaplessForExternalPlay(bool clearPlayer) => _gapless.CancelForExternalPlay(clearPlayer);
    internal void BeginQueueBatch() => _gapless.BeginQueueBatch();
    internal void EndQueueBatch() => _gapless.EndQueueBatch();
    internal void ReplaceQueue(IEnumerable<Track> items) => _queue.ReplaceAll(items);
    internal void AddTracksRange(IEnumerable<Track> items)
    {
        if (!IsSmartPlaylist) ClearManualSortState();
        _queue.AddRange(items);
    }
    internal void RunWithSuppressedCollectionRefresh(Action action) => _gapless.RunWithSuppressedCollectionRefresh(action);
    internal void RefreshGaplessNextTrack() => _gapless.RefreshNextTrack();

    /// <summary>把当前 VM 状态打包成持久化用 Playlist record（仅读、无副作用）。</summary>
    public Models.Playlist ToRecord() => new(
        Id: Id,
        Name: Name,
        Items: Queue.Select(t => t.FilePath).ToArray(),
        CurrentIndex: CurrentIndex,
        ShuffleEnabled: false,
        RepeatMode: RepeatMode.Off,
        SourceFolder: SourceFolder,
        SmartRule: SmartRule);

    /// <summary>断点续播装载前补齐封面，仅合并封面并同步替换队列中的同一项。</summary>
    internal Task<Track> EnsureAlbumArtAsync(Track track)
        => _transfer.EnsureAlbumArtAsync(Queue, track, _gapless.RunWithSuppressedCollectionRefresh);

    /// <summary>按指定列物理重排 Queue。普通歌单在升/降序间切换；智能歌单支持升序 → 降序 → 恢复规则默认排序。</summary>
    public void SortBy(string column)
    {
        if (!SmartPlaylistPresetCatalog.TryNormalizeSortColumn(column, out var normalizedColumn))
            return;

        var (nextColumn, nextDirection) = PlaylistQueueEditor.ComputeNextSortState(
            IsSmartPlaylist, _sortColumn, _sortDirection, normalizedColumn);

        if (_smartRule is { } rule)
        {
            SmartRule = rule with
            {
                SortColumn = nextColumn,
                SortDescending = nextColumn is not null && nextDirection == ListSortDirection.Descending,
            };

            if (nextColumn is not null)
                RunInQueueBatch(() => CurrentIndex = PlaylistQueueEditor.SortQueue(Queue, nextColumn, nextDirection, CurrentIndex));
            else if (Container?.SmartPlaylistController is { } controller)
                controller.EvaluateImmediate(this, keepCurrentTrack: true);
            else
                RunInQueueBatch(() => CurrentIndex = PlaylistQueueEditor.RestoreSmartDefaultOrder(Queue, SmartRule!, CurrentIndex));
            return;
        }

        SetSortState(nextColumn, nextDirection);
        RunInQueueBatch(() => CurrentIndex = PlaylistQueueEditor.SortQueue(Queue, nextColumn!, nextDirection, CurrentIndex));
    }

    private void SyncSortStateFromSmartRule()
        => SetSortState(
            _smartRule?.SortColumn,
            _smartRule?.SortDescending == true ? ListSortDirection.Descending : ListSortDirection.Ascending);

    private void ClearManualSortState() => SetSortState(null, ListSortDirection.Ascending);

    private void SetSortState(string? column, ListSortDirection direction)
    {
        bool colChanged = !string.Equals(_sortColumn, column, StringComparison.Ordinal);
        bool dirChanged = _sortDirection != direction;
        _sortColumn = column;
        _sortDirection = direction;
        if (colChanged) OnPropertyChanged(nameof(SortColumn));
        if (dirChanged) OnPropertyChanged(nameof(SortDirection));
    }

    /// <summary>导入 .m3u/.m3u8/.pls 并追加到本歌单。</summary>
    public async Task<PlaylistImportReport?> ImportPlaylistFileAsync(string? presetPath = null)
    {
        if (IsSmartPlaylist) return null;
        int before = Queue.Count;
        var report = await _transfer.ImportPlaylistFileAsync(Queue, Name, presetPath).ConfigureAwait(true);
        if (Queue.Count != before) ClearManualSortState();
        return report;
    }

    /// <summary>导出本歌单为 .m3u8。返回 null 表示成功或取消，非 null 表示错误文案。</summary>
    public Task<string?> ExportPlaylistFileAsync()
        => _transfer.ExportPlaylistFileAsync(Queue, Name);

    [RelayCommand(CanExecute = nameof(CanEditTracks))]
    private Task AddToQueue() => RunManualAppendAsync(() => _transfer.AddToQueueAsync(Queue));

    [RelayCommand(CanExecute = nameof(CanEditTracks))]
    private Task ImportFolderToCurrent() => RunManualAppendAsync(() => _transfer.ImportFolderToCurrentAsync(Queue));

    [RelayCommand]
    private Task DropExternalFiles(IReadOnlyList<string> paths)
        => RunManualAppendAsync(() => _transfer.DropExternalFilesAsync(Queue, paths));

    private async Task RunManualAppendAsync(Func<Task> action)
    {
        if (IsSmartPlaylist) return;
        int before = Queue.Count;
        await action().ConfigureAwait(true);
        if (Queue.Count != before) ClearManualSortState();
    }

    [RelayCommand]
    private void MoveTracks(MoveTracksArgs args)
    {
        if (IsSmartPlaylist) return;
        if (args?.SourceIndices is not { Count: > 0 } sources) return;

        // 仅递增 _playToken 顶替元数据回写，绝不触碰 _gaplessSessionToken
        _playToken++;
        if (!PlaylistQueueEditor.AreIndicesInRange(Queue.Count, sources)) return;

        ClearManualSortState();
        RunInQueueBatch(() =>
            CurrentIndex = PlaylistQueueEditor.MoveTracksByReference(Queue, args, CurrentIndex, _playbackOrder));
    }

    [RelayCommand]
    private void RemoveTrack(int index)
    {
        if (IsSmartPlaylist) return;
        if (index < 0 || index >= Queue.Count) return;

        // 仅递增 _playToken 顶替元数据回写，绝不触碰 _gaplessSessionToken
        _playToken++;

        RunInQueueBatch(() =>
        {
            Queue.RemoveAt(index);
            bool isActiveAndPlayingUpNext = IsActivePlaylist && Container?.IsPlayingUpNext == true;
            int updatedIndex = PlaylistQueueEditor.AdjustCurrentIndexAfterRemoval(
                index, CurrentIndex, isActiveAndPlayingUpNext, out bool shouldUnloadCurrent);

            if (shouldUnloadCurrent) UnloadCurrentTrack();
            else CurrentIndex = updatedIndex;

            _playbackOrder.AdjustAfterRemoval(index);
        });
    }

    [RelayCommand]
    private void ClearQueue()
    {
        if (IsSmartPlaylist) return;
        if (IsActivePlaylist && Container?.IsPlayingUpNext == true)
        {
            _playToken++;
            RunInQueueBatch(() =>
            {
                Queue.Clear();
                CurrentIndex = -1;
                _playbackOrder.ClearHistory();
            });
            return;
        }

        ClearManualSortState();
        UnloadCurrentTrack();
        Queue.Clear();
        _playbackOrder.ClearHistory();
    }

    [RelayCommand]
    private async Task PlayTrackAt(int index)
    {
        _playbackOrder.ClearHistory();
        await PlayTrackAtAsync(index);
    }

    [RelayCommand(CanExecute = nameof(CanExecuteNextTrack))]
    private async Task NextTrack()
    {
        if (IsActivePlaylist && Container is not null)
        {
            await Container.NextTrackCommand.ExecuteAsync(null);
            return;
        }
        await PlayNextTrackAsync();
    }

    [RelayCommand(CanExecute = nameof(CanExecutePrevTrack))]
    private async Task PrevTrack()
    {
        if (IsActivePlaylist && Container is not null && Container.IsPlayingUpNext)
        {
            await Container.PlayPrevFromUpNextAsync();
            return;
        }
        var prev = _playbackOrder.CalculatePrevIndex(Queue.Count, CurrentIndex, ShuffleEnabled, RepeatMode);
        if (prev != -1) await PlayTrackAtAsync(prev);
    }

    [RelayCommand(CanExecute = nameof(HasCurrentTrack))]
    private Task PlayCurrent() =>
        CurrentIndex >= 0 && CurrentIndex < Queue.Count ? PlayTrackAtAsync(CurrentIndex) : Task.CompletedTask;

    internal Task AdvanceToNextFromContainerAsync() => PlayNextTrackAsync();

    internal Task PlayAnchorTrackFromUpNextAsync() =>
        HasCurrentTrack ? PlayTrackAtAsync(CurrentIndex) : Task.CompletedTask;

    internal Task AdvanceAfterUpNextFailureAsync(int skipCount) =>
        PlayNextTrackAsync(skipCount, stopWhenEmpty: true);

    internal bool ComputePreferAlbumGainForIndex(int index)
        => ReplayGainContextHelper.ShouldPreferAlbumGain(
            Queue, index, ShuffleEnabled, isUpNext: false, isLibraryPlayback: Id == PlaylistsViewModel.LibraryPlaybackId);

    /// <summary>清空已播过历史（由 PlaylistsViewModel.ToggleShuffle 调用）。</summary>
    internal void ClearShuffleHistory() => _playbackOrder.ClearHistory(CurrentIndex);

    /// <summary>由 MainViewModel.CleanupAsync / PlaylistsViewModel.UnhookPlaylistVm 调用 —— 同步解绑全部 3 个播放器事件。</summary>
    public void Cleanup()
    {
        CancelGaplessForExternalPlay(clearPlayer: false);
        _player.TrackEnded -= HandleTrackEnded;
        _player.GaplessTransitioned -= _gapless.HandleGaplessTransitioned;
        _player.StateChanged -= _gapless.HandlePlayerStateChanged;
    }

    private void RunInQueueBatch(Action action)
    {
        BeginQueueBatch();
        try { action(); }
        finally { EndQueueBatch(); }
    }

    private Task PlayNextTrackAsync(int skipCount = 0, bool stopWhenEmpty = false)
    {
        var next = _playbackOrder.CalculateNextIndex(Queue, CurrentIndex, ShuffleEnabled, RepeatMode);
        if (next == -1)
        {
            if (stopWhenEmpty) _player.Stop();
            return Task.CompletedTask;
        }
        return PlayTrackAtAsync(next, skipCount);
    }

    private int AcquireGlobalEpoch() => Container?.AcquirePlaybackEpoch() ?? 0;

    private bool IsGlobalEpochCurrent(int epoch) =>
        Container is null || Container.IsPlaybackEpochCurrent(epoch);

    private async Task PlayTrackAtAsync(int index, int skipCount = 0)
    {
        if (index < 0 || index >= Queue.Count || skipCount >= 3)
        {
            Container?.ClearActiveUpNextTrack();
            CancelGaplessForExternalPlay(clearPlayer: false);
            _player.Stop();
            CurrentIndex = -1;
            return;
        }

        // 双令牌抢占：本地 _playToken 防队列编辑错位，全局 _playbackEpoch 防跨插队/跨歌单竞态
        int myToken = ++_playToken;
        int myGlobalEpoch = AcquireGlobalEpoch();
        Container?.ClearActiveUpNextTrack();

        if (Container is { } container && container.CurrentPlaylistId != Id)
            container.CurrentPlaylistId = Id;

        // 独立无缝会话代际递增并立即撤回旧预装，防止读标签 await 窗口内旧链 EOF 篡改新 CurrentIndex
        CancelGaplessForExternalPlay(clearPlayer: IsActivePlaylist);

        CurrentIndex = index;
        _playbackOrder.RecordVisited(index);
        _activePlayLoadDepth++;

        try
        {
            var meta = await _metadataReader.ReadAsync(Queue[index].FilePath);
            if (myToken != _playToken || !IsGlobalEpochCurrent(myGlobalEpoch))
                return;

            RunWithSuppressedCollectionRefresh(() => Queue[index] = meta);

            _replayGainService?.StageActivePlaybackContext(meta.FilePath, ComputePreferAlbumGainForIndex(index));
            await _player.LoadAsync(meta);
            if (myToken != _playToken || !IsGlobalEpochCurrent(myGlobalEpoch))
                return;

            _player.Play();
            RefreshGaplessNextTrack();
        }
        catch
        {
            if (myToken != _playToken || !IsGlobalEpochCurrent(myGlobalEpoch))
                return;

            var next = _playbackOrder.CalculateNextIndex(Queue, CurrentIndex, ShuffleEnabled, RepeatMode, failedIndex: index);
            if (next == -1 || next == index)
            {
                _player.Stop();
                CurrentIndex = -1;
                return;
            }
            await PlayTrackAtAsync(next, skipCount + 1);
        }
        finally
        {
            if (--_activePlayLoadDepth == 0)
                (Container?.SmartPlaylistController as SmartPlaylistCoordinator)?.NotifyActiveTrackLoadFinished();
        }
    }

    private void UnloadCurrentTrack()
    {
        _playToken++;
        CancelGaplessForExternalPlay(clearPlayer: false);
        if (IsActivePlaylist && !(Container?.IsPlayingUpNext ?? false))
        {
            Container?.AcquirePlaybackEpoch();
            _player.Unload();
        }
        CurrentIndex = -1;
    }

    private async void HandleTrackEnded()
    {
        if (!IsActivePlaylist) return;

        if (RepeatMode == RepeatMode.One)
        {
            if (Container?.IsPlayingUpNext == true) { await Container.ReplayActiveUpNextAsync(); return; }
            if (CurrentIndex >= 0) { await PlayTrackAtAsync(CurrentIndex); return; }
        }

        if (Container is not null && await Container.TryPlayNextUpNextAsync()) return;
        if (Container?.IsPlayingUpNext == true) Container.ClearActiveUpNextTrack();
        await PlayNextTrackAsync();
    }
}
