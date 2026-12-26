using System.Collections.ObjectModel;
using System.Collections.Specialized;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.Cue;

namespace DPlayer.ViewModels;

/// <summary>UpNextPlaybackCoordinator 所需的轻量宿主视图（便于隔离单测，避免循环依赖）。</summary>
internal interface IUpNextPlaybackHost
{
    PlaylistViewModel? CurrentPlaylist { get; }
    RepeatMode RepeatMode { get; }
    bool IsHydrating { get; }
    void RaiseStateChanged();
    void OnActiveUpNextTrackChanged();
    void OnUpNextCollectionDerivedChanged();
    void RefreshCommandStates();
}

/// <summary>
/// 临时插队队列（Up Next）编辑、全局播放代际仲裁与孤立插队播放推进协作者。
/// </summary>
internal sealed class UpNextPlaybackCoordinator
{
    private readonly IUpNextPlaybackHost _host;
    private readonly IsolatedGaplessCoordinator _isolatedGapless;
    private readonly IPlaybackService _player;
    private readonly ITrackMetadataReader _metadataReader;
    private readonly IReplayGainService? _replayGainService;

    private int _playbackEpoch;
    private int _activeUpNextLoadDepth;
    private string? _pendingActiveUpNextPath;
    private bool _suppressUpNextRefresh;
    private bool _eventsHooked;
    private Track? _activeUpNextTrack;

    internal UpNextPlaybackCoordinator(
        IUpNextPlaybackHost host,
        IsolatedGaplessCoordinator isolatedGapless,
        IPlaybackService player,
        ITrackMetadataReader metadataReader,
        IReplayGainService? replayGainService)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(isolatedGapless);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(metadataReader);

        _host = host;
        _isolatedGapless = isolatedGapless;
        _player = player;
        _metadataReader = metadataReader;
        _replayGainService = replayGainService;
    }

    internal ObservableCollection<Track> UpNextTracks { get; } = new();

    internal Track? ActiveUpNextTrack
    {
        get => _activeUpNextTrack;
        set
        {
            if (EqualityComparer<Track?>.Default.Equals(_activeUpNextTrack, value))
                return;

            _activeUpNextTrack = value;
            _host.OnActiveUpNextTrackChanged();
            if (!_host.IsHydrating && !_suppressUpNextRefresh)
                _host.RaiseStateChanged();
        }
    }

    internal bool IsPlayingUpNext => _activeUpNextTrack is not null;
    internal bool IsLoadingUpNextTrack => _activeUpNextLoadDepth > 0;
    internal string? PendingActiveUpNextPath => _pendingActiveUpNextPath;
    internal int CurrentPlaybackEpoch => Volatile.Read(ref _playbackEpoch);

    internal bool CanNextTrack
    {
        get
        {
            if (UpNextTracks.Count > 0) return true;
            if (_host.CurrentPlaylist is not { Queue.Count: > 0 } current) return false;
            if (IsPlayingUpNext || current.HasCurrentTrack) return true;
            return _player.CurrentTrack is not null
                && _player.State is PlayState.Playing or PlayState.Paused;
        }
    }

    internal bool CanPreviousTrack =>
        IsPlayingUpNext || _host.CurrentPlaylist?.HasCurrentTrack == true;

    internal int AcquirePlaybackEpoch() => Interlocked.Increment(ref _playbackEpoch);
    internal bool IsPlaybackEpochCurrent(int epoch) => CurrentPlaybackEpoch == epoch;

    internal void Initialize()
    {
        if (_eventsHooked) return;
        UpNextTracks.CollectionChanged += OnUpNextCollectionChanged;
        _player.TrackEnded += HandleIsolatedTrackEnded;
        _player.GaplessTransitioned += _isolatedGapless.HandleGaplessTransitioned;
        _player.StateChanged += HandlePlayerStateChanged;
        _player.TrackChanged += HandlePlayerTrackChanged;
        _eventsHooked = true;
    }

    internal void Cleanup()
    {
        if (!_eventsHooked) return;
        UpNextTracks.CollectionChanged -= OnUpNextCollectionChanged;
        _player.TrackEnded -= HandleIsolatedTrackEnded;
        _player.GaplessTransitioned -= _isolatedGapless.HandleGaplessTransitioned;
        _player.StateChanged -= HandlePlayerStateChanged;
        _player.TrackChanged -= HandlePlayerTrackChanged;
        _eventsHooked = false;
    }

    internal void EnqueueNext(IReadOnlyList<Track> tracks)
    {
        if (tracks is null || tracks.Count == 0) return;

        bool insertedAny = false;
        RunSuppressed(() =>
        {
            int insertAt = 0;
            foreach (var track in tracks)
            {
                if (track is null) continue;
                UpNextTracks.Insert(insertAt++, track);
                insertedAny = true;
            }
        });

        if (insertedAny)
            PublishMutation();
    }

    internal void EnqueueLast(IReadOnlyList<Track> tracks)
    {
        if (tracks is null || tracks.Count == 0) return;

        bool addedAny = false;
        RunSuppressed(() =>
        {
            foreach (var track in tracks)
            {
                if (track is null) continue;
                UpNextTracks.Add(track);
                addedAny = true;
            }
        });

        if (addedAny)
            PublishMutation();
    }

    internal void MoveUpNextTracks(MoveTracksArgs? args)
    {
        if (args?.SourceIndices is not { Count: > 0 } sources) return;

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

        RunSuppressed(() =>
        {
            foreach (var i in distinctSources.OrderByDescending(x => x))
                UpNextTracks.RemoveAt(i);

            if (adjustedTarget > UpNextTracks.Count)
                adjustedTarget = UpNextTracks.Count;

            for (int k = 0; k < moving.Count; k++)
                UpNextTracks.Insert(adjustedTarget + k, moving[k]);
        });

        PublishMutation();
    }

    internal void RemoveUpNextTrack(int index)
    {
        if (index < 0 || index >= UpNextTracks.Count) return;
        UpNextTracks.RemoveAt(index);
    }

    internal void ClearUpNext()
    {
        if (UpNextTracks.Count == 0) return;
        RunSuppressed(() => UpNextTracks.Clear());
        PublishMutation();
    }

    internal async Task PlayUpNextAtAsync(int index)
    {
        if (index < 0 || index >= UpNextTracks.Count) return;
        var track = PopUpNextAtQuietly(index);
        await PlayUpNextTrackCoreAsync(track, skipCount: 0).ConfigureAwait(true);
    }

    internal async Task NextTrackAsync()
    {
        if (await TryPlayNextUpNextAsync().ConfigureAwait(true))
            return;

        if (IsPlayingUpNext)
            ClearActiveUpNextTrack();

        if (_host.CurrentPlaylist is { } current)
            await current.AdvanceToNextFromContainerAsync().ConfigureAwait(true);
    }

    internal async Task PrevTrackAsync()
    {
        if (IsPlayingUpNext)
        {
            await PlayPrevFromUpNextAsync().ConfigureAwait(true);
            return;
        }

        if (_host.CurrentPlaylist is { } current)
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
        if (_host.CurrentPlaylist is { HasCurrentTrack: true } current)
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

    internal void HydrateUpNextMetadata(IReadOnlyDictionary<string, LibraryCacheEntry> cachedEntries)
    {
        ArgumentNullException.ThrowIfNull(cachedEntries);
        if (UpNextTracks.Count == 0) return;

        RunSuppressed(() =>
        {
            for (int i = 0; i < UpNextTracks.Count; i++)
            {
                var old = UpNextTracks[i];
                if (cachedEntries.TryGetValue(old.FilePath, out var entry))
                {
                    UpNextTracks[i] = FolderPlaylistSyncCoordinator.TrackFromEntry(entry);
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
        });
    }

    internal void RestoreActiveUpNextTrack(Track? track)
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
        _host.RefreshCommandStates();
    }

    internal Track PopUpNextAtQuietly(int index)
    {
        var track = UpNextTracks[index];
        RunSuppressed(() => UpNextTracks.RemoveAt(index));
        _host.OnUpNextCollectionDerivedChanged();
        if (!_host.IsHydrating)
            _host.RaiseStateChanged();
        return track;
    }

    internal void HydrateUpNext(QueueState snapshot)
    {
        RunSuppressed(() =>
        {
            UpNextTracks.Clear();
            ActiveUpNextTrack = null;
            _pendingActiveUpNextPath =
                !string.IsNullOrWhiteSpace(snapshot.ActiveUpNextPath) && CueSheetCache.Exists(snapshot.ActiveUpNextPath)
                    ? snapshot.ActiveUpNextPath
                    : null;

            if (snapshot.UpNextItems is { Count: > 0 } items)
            {
                foreach (var path in items)
                {
                    if (!string.IsNullOrWhiteSpace(path) && CueSheetCache.Exists(path))
                        UpNextTracks.Add(_metadataReader.CreateFallback(path));
                }
            }
        });

        _host.OnUpNextCollectionDerivedChanged();
    }

    internal bool ShouldPreserveIsolatedCurrentPlaylistId(QueueState snapshot) =>
        string.IsNullOrEmpty(snapshot.CurrentPlaylistId)
        && !string.IsNullOrWhiteSpace(_pendingActiveUpNextPath);

    internal void StopAndClearPlaybackForRemovedActivePlaylist()
    {
        AcquirePlaybackEpoch();
        _player.Stop();
        _player.Unload();
        ClearActiveUpNextTrack();
    }

    internal async Task PlayUpNextTrackCoreAsync(Track track, int skipCount)
    {
        if (skipCount >= 3)
        {
            AcquirePlaybackEpoch();
            ClearActiveUpNextTrack();
            _player.Stop();
            return;
        }

        // 读标签 await 窗口前立即递增并撤回旧预装，阻断旧歌单迟到 GaplessTransitioned 篡改 CurrentIndex
        int myEpoch = AcquirePlaybackEpoch();
        _pendingActiveUpNextPath = null;

        if (_host.CurrentPlaylist is { } activePlaylist)
            activePlaylist.CancelGaplessForExternalPlay(clearPlayer: true);
        else
            _isolatedGapless.CancelPlan(clearPlayer: true);

        ActiveUpNextTrack = track;
        _activeUpNextLoadDepth++;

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
            _isolatedGapless.RefreshActiveNextTrack();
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
            if (_host.CurrentPlaylist is { } current)
                await current.AdvanceAfterUpNextFailureAsync(nextSkip).ConfigureAwait(true);
            else
                _player.Stop();
        }
        finally
        {
            if (--_activeUpNextLoadDepth == 0)
                ((_host as PlaylistsViewModel)?.SmartPlaylistController as SmartPlaylistCoordinator)?.NotifyActiveTrackLoadFinished();
        }
    }

    private void OnUpNextCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_suppressUpNextRefresh) return;
        _host.OnUpNextCollectionDerivedChanged();
        if (!_host.IsHydrating)
        {
            _host.RaiseStateChanged();
            _isolatedGapless.RefreshActiveNextTrack();
        }
    }

    private void RunSuppressed(Action action)
    {
        bool prev = _suppressUpNextRefresh;
        _suppressUpNextRefresh = true;
        try
        {
            action();
        }
        finally
        {
            _suppressUpNextRefresh = prev;
        }
    }

    private void PublishMutation()
    {
        _host.OnUpNextCollectionDerivedChanged();
        _host.RaiseStateChanged();
        _isolatedGapless.RefreshActiveNextTrack();
    }

    private void HandlePlayerStateChanged(PlayState state)
    {
        _isolatedGapless.HandleStateChanged(state);
        _host.RefreshCommandStates();
    }

    private void HandlePlayerTrackChanged(Track? _) => _host.RefreshCommandStates();

    private async void HandleIsolatedTrackEnded()
    {
        if (_host.CurrentPlaylist is not null || !IsPlayingUpNext) return;

        if (_host.RepeatMode == RepeatMode.One)
        {
            await ReplayActiveUpNextAsync().ConfigureAwait(true);
            return;
        }

        if (await TryPlayNextUpNextAsync().ConfigureAwait(true))
            return;

        ClearActiveUpNextTrack();
    }
}
