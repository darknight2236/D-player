using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>
/// Phase 38: 临时插队队列（Up Next）状态机、双令牌全局播放代际仲裁与容器级传输命令。
/// </summary>
public sealed partial class PlaylistsViewModel
{
    private int _playbackEpoch;
    private string? _pendingActiveUpNextPath;
    private bool _suppressUpNextRefresh;
    private bool _upNextEventsHooked;

    /// <summary>待播插队队列（优先于当前播放列表的下一首，按插入顺序播放）。</summary>
    public ObservableCollection<Track> UpNextTracks { get; } = new();

    /// <summary>当前正在播放的临时插队曲；null 表示当前并非播放插队曲。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlayingUpNext))]
    private Track? _activeUpNextTrack;

    /// <summary>当前是否正在播放临时插队曲。</summary>
    public bool IsPlayingUpNext => ActiveUpNextTrack is not null;

    /// <summary>待播插队队列是否非空。</summary>
    public bool HasUpNextTracks => UpNextTracks.Count > 0;

    /// <summary>待播插队数量。</summary>
    public int UpNextCount => UpNextTracks.Count;

    /// <summary>队列按钮角标文本：0 为空串，1~99 显示数字，&gt;=100 显示 "99+"。</summary>
    public string UpNextBadgeText => UpNextTracks.Count switch
    {
        <= 0 => string.Empty,
        <= 99 => UpNextTracks.Count.ToString(),
        _ => "99+",
    };

    /// <summary>当前活跃播放列表是否可在队列抽屉中直接编辑（仅临时音乐库队列允许，保护已保存歌单）。</summary>
    public bool IsCurrentPlaylistEditableInDrawer =>
        CurrentPlaylist is not null && ReferenceEquals(CurrentPlaylist, _libraryPlayback);

    /// <summary>当前活跃播放列表的展示来源标题（例如 "POP" / "默认歌单" / 空串）。</summary>
    public string CurrentPlaylistDisplayName => CurrentPlaylist?.Name ?? string.Empty;

    /// <summary>启动水化暂存的待恢复插队曲路径；供 MainViewModel 断点续播判定。</summary>
    public string? PendingActiveUpNextPath => _pendingActiveUpNextPath;

    /// <summary>容器级「下一首」可用性统一判定口径。</summary>
    public bool CanNextTrack
    {
        get
        {
            if (HasUpNextTracks) return true;
            if (IsPlayingUpNext) return CurrentPlaylist is { Queue.Count: > 0 };
            return CurrentPlaylist?.HasCurrentTrack == true;
        }
    }

    /// <summary>容器级「上一首」可用性统一判定口径。</summary>
    public bool CanPreviousTrack
    {
        get
        {
            if (IsPlayingUpNext) return true;
            return CurrentPlaylist?.HasCurrentTrack == true;
        }
    }

    /// <summary>递增并返回新的全局播放代际令牌（仅在争夺或撤销全局音频播放权时调用）。</summary>
    internal int AcquirePlaybackEpoch() => Interlocked.Increment(ref _playbackEpoch);

    /// <summary>当前全局播放代际令牌。</summary>
    internal int CurrentPlaybackEpoch => Volatile.Read(ref _playbackEpoch);

    internal bool IsPlaybackEpochCurrent(int epoch) => CurrentPlaybackEpoch == epoch;

    private void InitializeUpNext()
    {
        if (_upNextEventsHooked) return;
        UpNextTracks.CollectionChanged += OnUpNextCollectionChanged;
        _player.TrackEnded += HandleIsolatedTrackEnded;
        _player.GaplessTransitioned += HandleIsolatedGaplessTransitioned;
        _player.StateChanged += HandleIsolatedStateChangedForGapless;
        _upNextEventsHooked = true;
    }

    private void CleanupUpNext()
    {
        if (!_upNextEventsHooked) return;
        UpNextTracks.CollectionChanged -= OnUpNextCollectionChanged;
        _player.TrackEnded -= HandleIsolatedTrackEnded;
        _player.GaplessTransitioned -= HandleIsolatedGaplessTransitioned;
        _player.StateChanged -= HandleIsolatedStateChangedForGapless;
        _upNextEventsHooked = false;
    }

    partial void OnActiveUpNextTrackChanged(Track? value)
    {
        RefreshUpNextCommandStates();
        if (!_isHydrating && !_suppressUpNextRefresh)
            StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnUpNextCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_suppressUpNextRefresh) return;
        NotifyUpNextCollectionDerivedProperties();
        if (!_isHydrating)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            RefreshActiveGaplessNextTrack();
        }
    }

    private void NotifyUpNextCollectionDerivedProperties()
    {
        OnPropertyChanged(nameof(HasUpNextTracks));
        OnPropertyChanged(nameof(UpNextCount));
        OnPropertyChanged(nameof(UpNextBadgeText));
        RefreshUpNextCommandStates();
    }

    private void NotifyCurrentPlaylistDerivedProperties()
    {
        OnPropertyChanged(nameof(IsCurrentPlaylistEditableInDrawer));
        OnPropertyChanged(nameof(CurrentPlaylistDisplayName));
    }

    internal void RefreshUpNextCommandStates()
    {
        OnPropertyChanged(nameof(CanNextTrack));
        OnPropertyChanged(nameof(CanPreviousTrack));
        NextTrackCommand.NotifyCanExecuteChanged();
        PrevTrackCommand.NotifyCanExecuteChanged();
        CurrentPlaylist?.NotifyUpNextStateChanged();
    }

    /// <summary>将曲目按原顺序插入 UpNext 头部（下一首播放）；绝不触发播放或修改原歌单。</summary>
    public void EnqueueNext(IReadOnlyList<Track> tracks)
    {
        if (tracks is null || tracks.Count == 0) return;

        bool insertedAny = false;
        _suppressUpNextRefresh = true;
        try
        {
            int insertAt = 0;
            foreach (var track in tracks)
            {
                if (track is null) continue;
                UpNextTracks.Insert(insertAt++, track);
                insertedAny = true;
            }
        }
        finally
        {
            _suppressUpNextRefresh = false;
        }

        if (!insertedAny) return;
        NotifyUpNextCollectionDerivedProperties();
        StateChanged?.Invoke(this, EventArgs.Empty);
        RefreshActiveGaplessNextTrack();
    }

    /// <summary>将曲目按原顺序追加到 UpNext 末尾；绝不触发播放或修改原歌单。</summary>
    public void EnqueueLast(IReadOnlyList<Track> tracks)
    {
        if (tracks is null || tracks.Count == 0) return;

        bool addedAny = false;
        _suppressUpNextRefresh = true;
        try
        {
            foreach (var track in tracks)
            {
                if (track is null) continue;
                UpNextTracks.Add(track);
                addedAny = true;
            }
        }
        finally
        {
            _suppressUpNextRefresh = false;
        }

        if (!addedAny) return;
        NotifyUpNextCollectionDerivedProperties();
        StateChanged?.Invoke(this, EventArgs.Empty);
        RefreshActiveGaplessNextTrack();
    }

    /// <summary>支持单选/多选拖拽重排 UpNext（按对象引用搬移，绝不打断当前播放）。</summary>
    [RelayCommand]
    private void MoveUpNextTracks(MoveTracksArgs? args)
    {
        if (args is null) return;
        var sources = args.SourceIndices;
        if (sources is null || sources.Count == 0) return;

        var moving = new List<Track>(sources.Count);
        var seen = new HashSet<int>();
        var distinctSources = new List<int>(sources.Count);
        foreach (var i in sources)
        {
            if (i < 0 || i >= UpNextTracks.Count) return;
            if (!seen.Add(i)) continue;
            distinctSources.Add(i);
            moving.Add(UpNextTracks[i]);
        }
        if (distinctSources.Count == 0) return;

        if (distinctSources.Count == 1
            && (distinctSources[0] == args.TargetIndex || distinctSources[0] == args.TargetIndex - 1))
        {
            return;
        }

        int adjustedTarget = args.TargetIndex;
        foreach (var i in distinctSources)
        {
            if (i < args.TargetIndex) adjustedTarget--;
        }
        if (adjustedTarget < 0) adjustedTarget = 0;

        _suppressUpNextRefresh = true;
        try
        {
            foreach (var i in distinctSources.OrderByDescending(x => x))
                UpNextTracks.RemoveAt(i);

            if (adjustedTarget > UpNextTracks.Count)
                adjustedTarget = UpNextTracks.Count;

            for (int k = 0; k < moving.Count; k++)
                UpNextTracks.Insert(adjustedTarget + k, moving[k]);
        }
        finally
        {
            _suppressUpNextRefresh = false;
        }

        NotifyUpNextCollectionDerivedProperties();
        StateChanged?.Invoke(this, EventArgs.Empty);
        RefreshActiveGaplessNextTrack();
    }

    /// <summary>按索引移除单首待播插队曲；不打断当前播放。</summary>
    [RelayCommand]
    private void RemoveUpNextTrack(int index)
    {
        if (index < 0 || index >= UpNextTracks.Count) return;
        UpNextTracks.RemoveAt(index);
    }

    /// <summary>清空全部待播插队曲；不打断当前播放（含当前正在播放的插队曲）。</summary>
    [RelayCommand]
    private void ClearUpNext()
    {
        if (UpNextTracks.Count == 0) return;

        _suppressUpNextRefresh = true;
        try
        {
            UpNextTracks.Clear();
        }
        finally
        {
            _suppressUpNextRefresh = false;
        }

        NotifyUpNextCollectionDerivedProperties();
        StateChanged?.Invoke(this, EventArgs.Empty);
        RefreshActiveGaplessNextTrack();
    }

    /// <summary>温和双击插队项：仅移出目标项并立即播放，保留排在其前面的其余插队曲。</summary>
    [RelayCommand]
    private async Task PlayUpNextAtAsync(int index)
    {
        if (index < 0 || index >= UpNextTracks.Count) return;
        var track = PopUpNextAtQuietly(index);
        await PlayUpNextTrackCoreAsync(track, skipCount: 0).ConfigureAwait(true);
    }

    /// <summary>容器级「下一首」：优先消耗 UpNext，否则回落 CurrentPlaylist。</summary>
    [RelayCommand(CanExecute = nameof(CanNextTrack))]
    private async Task NextTrackAsync()
    {
        if (await TryPlayNextUpNextAsync().ConfigureAwait(true))
            return;

        if (IsPlayingUpNext)
            ClearActiveUpNextTrack();

        if (CurrentPlaylist is { } current)
            await current.AdvanceToNextFromContainerAsync().ConfigureAwait(true);
    }

    /// <summary>容器级「上一首」：播插队曲时优先回到原歌单锚点，无锚点则重播当前插队曲。</summary>
    [RelayCommand(CanExecute = nameof(CanPreviousTrack))]
    private async Task PrevTrackAsync()
    {
        if (IsPlayingUpNext)
        {
            await PlayPrevFromUpNextAsync().ConfigureAwait(true);
            return;
        }

        if (CurrentPlaylist is { } current)
            await current.PrevTrackCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    internal async Task<bool> TryPlayNextUpNextAsync(int skipCount = 0)
    {
        if (UpNextTracks.Count == 0) return false;
        var next = PopUpNextAtQuietly(0);
        await PlayUpNextTrackCoreAsync(next, skipCount).ConfigureAwait(true);
        return true;
    }

    internal async Task ReplayActiveUpNextAsync()
    {
        if (ActiveUpNextTrack is not { } active) return;
        await PlayUpNextTrackCoreAsync(active, skipCount: 0).ConfigureAwait(true);
    }

    internal async Task PlayPrevFromUpNextAsync()
    {
        if (CurrentPlaylist is { HasCurrentTrack: true } current)
        {
            ClearActiveUpNextTrack();
            await current.PlayAnchorTrackFromUpNextAsync().ConfigureAwait(true);
            return;
        }

        if (ActiveUpNextTrack is not null)
            await ReplayActiveUpNextAsync().ConfigureAwait(true);
    }

    internal void ClearActiveUpNextTrack()
    {
        _pendingActiveUpNextPath = null;
        if (ActiveUpNextTrack is not null)
            ActiveUpNextTrack = null;
    }

    /// <summary>断点续播恢复插队曲时读取完整元数据（含封面），失败兜底占位 Track。</summary>
    internal async Task<Track> ReadTrackMetadataForResumeAsync(string filePath)
    {
        try
        {
            var meta = await _metadataReader.ReadAsync(filePath).ConfigureAwait(true);
            if (meta is not null)
                return meta;
        }
        catch
        {
            // 元数据读取失败退回占位 Track，保证仍可加载播放
        }

        return _metadataReader.CreateFallback(filePath);
    }

    /// <summary>启动时回填 UpNext 元数据：优先命中音乐库缓存，未命中项同步读文件元数据兜底。</summary>
    public void HydrateUpNextMetadata(IReadOnlyDictionary<string, LibraryCacheEntry> cachedEntries)
    {
        ArgumentNullException.ThrowIfNull(cachedEntries);
        if (UpNextTracks.Count == 0) return;

        _suppressUpNextRefresh = true;
        try
        {
            for (int i = 0; i < UpNextTracks.Count; i++)
            {
                var old = UpNextTracks[i];
                if (cachedEntries.TryGetValue(old.FilePath, out var entry))
                {
                    UpNextTracks[i] = TrackFromEntry(entry);
                    continue;
                }

                try
                {
                    var full = _metadataReader.ReadAsync(old.FilePath).GetAwaiter().GetResult();
                    if (full is not null)
                        UpNextTracks[i] = full;
                }
                catch
                {
                    // 单条元数据读取失败静默保留占位 Track
                }
            }
        }
        finally
        {
            _suppressUpNextRefresh = false;
        }
    }

    /// <summary>启动断点续播命中插队曲时恢复 ActiveUpNextTrack；未命中时传 null 清理暂存路径。</summary>
    public void RestoreActiveUpNextTrack(Track? track)
    {
        _pendingActiveUpNextPath = null;
        bool prevSuppress = _suppressUpNextRefresh;
        _suppressUpNextRefresh = true;
        try
        {
            ActiveUpNextTrack = track;
        }
        finally
        {
            _suppressUpNextRefresh = prevSuppress;
        }
        RefreshUpNextCommandStates();
    }

    private Track PopUpNextAtQuietly(int index)
    {
        var track = UpNextTracks[index];
        _suppressUpNextRefresh = true;
        try
        {
            UpNextTracks.RemoveAt(index);
        }
        finally
        {
            _suppressUpNextRefresh = false;
        }
        NotifyUpNextCollectionDerivedProperties();
        if (!_isHydrating)
            StateChanged?.Invoke(this, EventArgs.Empty);
        return track;
    }

    private async Task PlayUpNextTrackCoreAsync(Track track, int skipCount)
    {
        if (skipCount >= 3)
        {
            AcquirePlaybackEpoch();
            ClearActiveUpNextTrack();
            _player.Stop();
            return;
        }

        int myEpoch = AcquirePlaybackEpoch();
        _pendingActiveUpNextPath = null;

        // 读标签 await 窗口前立即递增并撤回旧预装，阻断旧歌单迟到 GaplessTransitioned 篡改 CurrentIndex
        if (CurrentPlaylist is { } activePlaylist)
            activePlaylist.CancelGaplessForExternalPlay(clearPlayer: true);
        else
            CancelIsolatedGaplessPlan(clearPlayer: true);

        ActiveUpNextTrack = track;

        try
        {
            var meta = await _metadataReader.ReadAsync(track.FilePath).ConfigureAwait(true);
            if (!IsPlaybackEpochCurrent(myEpoch)) return;

            var resolved = meta ?? track;
            ActiveUpNextTrack = resolved;

            _replayGainService?.StageActivePlaybackContext(resolved.FilePath, preferAlbumGain: false);
            await _player.LoadAsync(resolved).ConfigureAwait(true);
            if (!IsPlaybackEpochCurrent(myEpoch)) return;

            _player.Play();
            RefreshActiveGaplessNextTrack();
        }
        catch
        {
            if (!IsPlaybackEpochCurrent(myEpoch)) return;

            int nextSkip = skipCount + 1;
            if (nextSkip >= 3)
            {
                ClearActiveUpNextTrack();
                _player.Stop();
                return;
            }

            if (UpNextTracks.Count > 0)
            {
                await TryPlayNextUpNextAsync(nextSkip).ConfigureAwait(true);
                return;
            }

            ClearActiveUpNextTrack();
            if (CurrentPlaylist is { } current)
                await current.AdvanceAfterUpNextFailureAsync(nextSkip).ConfigureAwait(true);
            else
                _player.Stop();
        }
    }

    /// <summary>无活跃歌单时的孤立插队自然播完兜底；只要有活跃歌单则完全交由 CurrentPlaylist 处理。</summary>
    private async void HandleIsolatedTrackEnded()
    {
        if (CurrentPlaylist is not null || !IsPlayingUpNext) return;

        if (RepeatMode == RepeatMode.One)
        {
            await ReplayActiveUpNextAsync().ConfigureAwait(true);
            return;
        }

        if (await TryPlayNextUpNextAsync().ConfigureAwait(true))
            return;

        ClearActiveUpNextTrack();
    }

    private void HydrateUpNext(QueueState snapshot)
    {
        _suppressUpNextRefresh = true;
        try
        {
            UpNextTracks.Clear();
            ActiveUpNextTrack = null;
            _pendingActiveUpNextPath =
                !string.IsNullOrWhiteSpace(snapshot.ActiveUpNextPath) && File.Exists(snapshot.ActiveUpNextPath)
                    ? snapshot.ActiveUpNextPath
                    : null;

            if (snapshot.UpNextItems is { Count: > 0 } items)
            {
                foreach (var path in items)
                {
                    if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                        UpNextTracks.Add(_metadataReader.CreateFallback(path));
                }
            }
        }
        finally
        {
            _suppressUpNextRefresh = false;
        }

        NotifyUpNextCollectionDerivedProperties();
    }

    private bool ShouldPreserveIsolatedCurrentPlaylistId(QueueState snapshot) =>
        string.IsNullOrEmpty(snapshot.CurrentPlaylistId)
        && !string.IsNullOrWhiteSpace(_pendingActiveUpNextPath);

    private void StopAndClearPlaybackForRemovedActivePlaylist()
    {
        AcquirePlaybackEpoch();
        _player.Stop();
        _player.Unload();
        ClearActiveUpNextTrack();
    }
}
