using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>IsolatedGaplessCoordinator 所需的轻量宿主视图（便于隔离单测，避免循环依赖）。</summary>
internal interface IIsolatedGaplessHost
{
    PlaylistViewModel? CurrentPlaylist { get; }
    bool IsPlayingUpNext { get; }
    Track? ActiveUpNextTrack { get; set; }
    RepeatMode RepeatMode { get; }
    IReadOnlyList<Track> UpNextTracks { get; }
    Track? PopUpNextAtQuietly(int index);
}

/// <summary>
/// 孤立插队态（CurrentPlaylist == null）无缝预装与过渡协作者。
/// 复用 GaplessTrackMetadataHelper 统一补齐元数据与封面。
/// </summary>
internal sealed class IsolatedGaplessCoordinator
{
    private readonly IIsolatedGaplessHost _host;
    private readonly IPlaybackService _player;
    private readonly ITrackMetadataReader _metadataReader;
    private readonly IReplayGainService? _replayGainService;

    private int _isolatedGaplessSessionToken;
    private long _isolatedGaplessRefreshVersion;
    private Track? _isolatedArmedTrack;
    private string? _isolatedArmedFilePath;
    private bool _isolatedArmedIsRepeatOne;
    private int _isolatedArmedAtSessionToken = -1;
    private bool _isolatedNeedsRearmOnPlay;
    private Task _pendingPreloadTask = Task.CompletedTask;

    internal IsolatedGaplessCoordinator(
        IIsolatedGaplessHost host,
        IPlaybackService player,
        ITrackMetadataReader metadataReader,
        IReplayGainService? replayGainService)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(metadataReader);

        _host = host;
        _player = player;
        _metadataReader = metadataReader;
        _replayGainService = replayGainService;
    }

    internal Task PendingPreloadTask => _pendingPreloadTask;
    internal Track? ArmedTrack => _isolatedArmedTrack;
    internal bool NeedsRearmOnPlay => _isolatedNeedsRearmOnPlay;

    internal void RefreshActiveNextTrack()
    {
        if (_host.CurrentPlaylist is { } current)
        {
            ClearTracking();
            current.RefreshGaplessNextTrack();
            return;
        }

        RefreshIsolatedNextTrack();
    }

    /// <summary>Gapless 无缝切到预装插队曲时弹出对应项并设为 ActiveUpNextTrack，绝不移动原歌单 CurrentIndex。</summary>
    internal void ConsumeArmedUpNextTrack(Track? armedTrack, Track actualTrack)
    {
        int index = -1;
        var upNext = _host.UpNextTracks;
        if (armedTrack is not null)
        {
            for (int i = 0; i < upNext.Count; i++)
            {
                if (ReferenceEquals(upNext[i], armedTrack))
                {
                    index = i;
                    break;
                }
            }
        }

        if (index < 0)
        {
            for (int i = 0; i < upNext.Count; i++)
            {
                if (string.Equals(upNext[i].FilePath, actualTrack.FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }

        Track? existing = index >= 0 ? _host.PopUpNextAtQuietly(index) : null;
        _host.ActiveUpNextTrack = GaplessTrackMetadataHelper.MergeAlbumArt(actualTrack, existing);
    }

    /// <summary>RepeatOne 插队曲无缝自循环后合并最新元数据并保留既有封面。</summary>
    internal void UpdateActiveUpNextMetadata(Track actualTrack)
    {
        var existing = _host.ActiveUpNextTrack;
        var merged = GaplessTrackMetadataHelper.MergeAlbumArt(actualTrack, existing);
        if (merged != existing)
            _host.ActiveUpNextTrack = merged;
    }

    internal void ClearTracking()
    {
        _isolatedGaplessRefreshVersion++;
        _isolatedArmedTrack = null;
        _isolatedArmedFilePath = null;
        _isolatedArmedIsRepeatOne = false;
        _isolatedArmedAtSessionToken = -1;
        _isolatedNeedsRearmOnPlay = false;
    }

    internal void CancelPlan(bool clearPlayer)
    {
        _isolatedGaplessSessionToken++;
        ClearTracking();
        if (clearPlayer)
            _pendingPreloadTask = _player.SetNextTrackAsync(null);
    }

    internal void HandleGaplessTransitioned(Track actualTrack)
    {
        if (_host.CurrentPlaylist is not null
            || _isolatedArmedTrack is null
            || _isolatedArmedAtSessionToken != _isolatedGaplessSessionToken)
        {
            return;
        }

        if (_isolatedArmedIsRepeatOne)
            UpdateActiveUpNextMetadata(actualTrack);
        else
            ConsumeArmedUpNextTrack(_isolatedArmedTrack, actualTrack);

        ClearTracking();
        RefreshIsolatedNextTrack();
    }

    internal void HandleStateChanged(PlayState state)
    {
        if (_host.CurrentPlaylist is not null) return;

        if (state == PlayState.Playing)
        {
            if (_host.IsPlayingUpNext && (_isolatedArmedTrack is null || _isolatedNeedsRearmOnPlay))
            {
                if (_isolatedNeedsRearmOnPlay)
                {
                    _isolatedNeedsRearmOnPlay = false;
                    _isolatedArmedFilePath = null;
                }
                RefreshIsolatedNextTrack();
            }
            return;
        }

        if (state == PlayState.Stopped)
        {
            _isolatedGaplessRefreshVersion++;
            _isolatedNeedsRearmOnPlay = true;
        }
    }

    private void RefreshIsolatedNextTrack()
    {
        if (_host.CurrentPlaylist is not null || _player.State == PlayState.Stopped)
            return;

        if (!_host.IsPlayingUpNext)
        {
            if (_isolatedArmedFilePath is not null)
                CancelPlan(clearPlayer: true);
            return;
        }

        Track? candidate;
        bool isRepeatOne;
        if (_host.RepeatMode == RepeatMode.One)
        {
            candidate = _host.ActiveUpNextTrack;
            isRepeatOne = true;
        }
        else if (_host.UpNextTracks.Count > 0)
        {
            candidate = _host.UpNextTracks[0];
            isRepeatOne = false;
        }
        else
        {
            candidate = null;
            isRepeatOne = false;
        }

        if (candidate is null)
        {
            if (_isolatedArmedFilePath is not null)
                CancelPlan(clearPlayer: true);
            return;
        }

        if (_isolatedArmedAtSessionToken == _isolatedGaplessSessionToken
            && _isolatedArmedFilePath is not null
            && _isolatedArmedIsRepeatOne == isRepeatOne
            && string.Equals(_isolatedArmedFilePath, candidate.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            _isolatedArmedTrack = candidate;
            return;
        }

        _isolatedArmedTrack = candidate;
        _isolatedArmedFilePath = candidate.FilePath;
        _isolatedArmedIsRepeatOne = isRepeatOne;
        _isolatedArmedAtSessionToken = _isolatedGaplessSessionToken;
        _isolatedNeedsRearmOnPlay = false;
        var sessionToken = _isolatedGaplessSessionToken;
        var refreshVersion = ++_isolatedGaplessRefreshVersion;

        _pendingPreloadTask = ArmIsolatedCandidateAsync(candidate, sessionToken, refreshVersion);
    }

    private async Task ArmIsolatedCandidateAsync(Track candidate, int sessionToken, long refreshVersion)
    {
        var enriched = await GaplessTrackMetadataHelper.EnrichAsync(_metadataReader, candidate).ConfigureAwait(true);

        if (_host.CurrentPlaylist is not null
            || sessionToken != _isolatedGaplessSessionToken
            || refreshVersion != _isolatedGaplessRefreshVersion)
        {
            return;
        }

        _replayGainService?.StageNextPlaybackContext(enriched.FilePath, preferAlbumGain: false);
        await _player.SetNextTrackAsync(enriched).ConfigureAwait(true);
    }
}
