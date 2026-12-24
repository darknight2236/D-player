using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>
/// Phase 38: UpNext 与 Gapless 无缝播放协作（含 CurrentPlaylist == null 孤立插队态预装）。
/// </summary>
public sealed partial class PlaylistsViewModel
{
    private int _isolatedGaplessSessionToken;
    private long _isolatedGaplessRefreshVersion;
    private Track? _isolatedArmedTrack;
    private string? _isolatedArmedFilePath;
    private bool _isolatedArmedIsRepeatOne;
    private int _isolatedArmedAtSessionToken = -1;
    private bool _isolatedNeedsRearmOnPlay;
    private Task _pendingIsolatedGaplessPreloadTask = Task.CompletedTask;

    internal Task PendingIsolatedGaplessPreloadTask => _pendingIsolatedGaplessPreloadTask;

    internal void RefreshActiveGaplessNextTrack()
    {
        if (CurrentPlaylist is { } current)
        {
            ClearIsolatedGaplessTracking();
            current.RefreshGaplessNextTrack();
            return;
        }

        RefreshIsolatedGaplessNextTrack();
    }

    /// <summary>Gapless 无缝切到预装插队曲时弹出对应项并设为 ActiveUpNextTrack，绝不移动原歌单 CurrentIndex。</summary>
    internal void ConsumeArmedUpNextTrack(Track? armedTrack, Track actualTrack)
    {
        int index = -1;
        if (armedTrack is not null)
        {
            for (int i = 0; i < UpNextTracks.Count; i++)
            {
                if (ReferenceEquals(UpNextTracks[i], armedTrack))
                {
                    index = i;
                    break;
                }
            }
        }

        if (index < 0)
        {
            for (int i = 0; i < UpNextTracks.Count; i++)
            {
                if (string.Equals(UpNextTracks[i].FilePath, actualTrack.FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
        }

        Track? existing = null;
        if (index >= 0)
            existing = PopUpNextAtQuietly(index);

        var merged = existing?.AlbumArt is { Length: > 0 } && actualTrack.AlbumArt is not { Length: > 0 }
            ? actualTrack with { AlbumArt = existing.AlbumArt }
            : actualTrack;
        ActiveUpNextTrack = merged;
    }

    /// <summary>RepeatOne 插队曲无缝自循环后合并最新元数据。</summary>
    internal void UpdateActiveUpNextMetadata(Track actualTrack)
    {
        var existing = ActiveUpNextTrack;
        var merged = existing?.AlbumArt is { Length: > 0 } && actualTrack.AlbumArt is not { Length: > 0 }
            ? actualTrack with { AlbumArt = existing.AlbumArt }
            : actualTrack;
        if (merged != existing)
            ActiveUpNextTrack = merged;
    }

    private void ClearIsolatedGaplessTracking()
    {
        _isolatedGaplessRefreshVersion++;
        _isolatedArmedTrack = null;
        _isolatedArmedFilePath = null;
        _isolatedArmedIsRepeatOne = false;
        _isolatedArmedAtSessionToken = -1;
        _isolatedNeedsRearmOnPlay = false;
    }

    private void CancelIsolatedGaplessPlan(bool clearPlayer)
    {
        _isolatedGaplessSessionToken++;
        ClearIsolatedGaplessTracking();
        if (clearPlayer)
            _pendingIsolatedGaplessPreloadTask = _player.SetNextTrackAsync(null);
    }

    private void RefreshIsolatedGaplessNextTrack()
    {
        if (CurrentPlaylist is not null || _player.State == PlayState.Stopped)
            return;

        if (!IsPlayingUpNext)
        {
            if (_isolatedArmedFilePath is not null)
                CancelIsolatedGaplessPlan(clearPlayer: true);
            return;
        }

        Track? candidate;
        bool isRepeatOne;
        if (RepeatMode == RepeatMode.One)
        {
            candidate = ActiveUpNextTrack;
            isRepeatOne = true;
        }
        else if (UpNextTracks.Count > 0)
        {
            candidate = UpNextTracks[0];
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
                CancelIsolatedGaplessPlan(clearPlayer: true);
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

        _pendingIsolatedGaplessPreloadTask = ArmIsolatedCandidateAsync(candidate, sessionToken, refreshVersion);
    }

    private async Task ArmIsolatedCandidateAsync(Track candidate, int sessionToken, long refreshVersion)
    {
        Track enriched = candidate;
        try
        {
            var meta = await _metadataReader.ReadAsync(candidate.FilePath).ConfigureAwait(true);
            if (meta is not null)
            {
                enriched = meta.AlbumArt is { Length: > 0 } || candidate.AlbumArt is not { Length: > 0 }
                    ? meta
                    : meta with { AlbumArt = candidate.AlbumArt };
            }
        }
        catch
        {
            // 元数据预读失败不阻断预装
        }

        if (CurrentPlaylist is not null
            || sessionToken != _isolatedGaplessSessionToken
            || refreshVersion != _isolatedGaplessRefreshVersion)
        {
            return;
        }

        _replayGainService?.StageNextPlaybackContext(enriched.FilePath, preferAlbumGain: false);
        await _player.SetNextTrackAsync(enriched).ConfigureAwait(true);
    }

    private void HandleIsolatedGaplessTransitioned(Track actualTrack)
    {
        if (CurrentPlaylist is not null
            || _isolatedArmedTrack is null
            || _isolatedArmedAtSessionToken != _isolatedGaplessSessionToken)
        {
            return;
        }

        if (_isolatedArmedIsRepeatOne)
            UpdateActiveUpNextMetadata(actualTrack);
        else
            ConsumeArmedUpNextTrack(_isolatedArmedTrack, actualTrack);

        ClearIsolatedGaplessTracking();
        RefreshIsolatedGaplessNextTrack();
    }

    private void HandleIsolatedStateChangedForGapless(PlayState state)
    {
        if (CurrentPlaylist is not null) return;

        if (state == PlayState.Playing)
        {
            if (IsPlayingUpNext && (_isolatedArmedTrack is null || _isolatedNeedsRearmOnPlay))
            {
                if (_isolatedNeedsRearmOnPlay)
                {
                    _isolatedNeedsRearmOnPlay = false;
                    _isolatedArmedFilePath = null;
                }
                RefreshIsolatedGaplessNextTrack();
            }
            return;
        }

        if (state == PlayState.Stopped)
        {
            _isolatedGaplessRefreshVersion++;
            _isolatedNeedsRearmOnPlay = true;
        }
    }
}
