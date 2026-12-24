using System.IO;
using DPlayer.Models;

namespace DPlayer.Services;

public sealed partial class NAudioPlaybackService
{
    private sealed record ReplayGainConfigSnapshot(long Version, ReplayGainConfig Config);

    private static readonly ReplayGainConfig DisabledReplayGainConfig =
        ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true);

    private readonly Lock _replayGainConfigLock = new();
    private ReplayGainConfigSnapshot _replayGainConfigSnapshot = new(1, DisabledReplayGainConfig);

    /// <summary>最近一次后台 ReplayGain 数据刷新任务，供确定性单测无延时等待完成。</summary>
    private Task _pendingReplayGainRefreshTask = Task.CompletedTask;

    internal Task PendingReplayGainRefreshTask => Volatile.Read(ref _pendingReplayGainRefreshTask);

    private ReplayGainConfig CurrentReplayGainConfig =>
        _replayGainService?.Config ?? DisabledReplayGainConfig;

    private void InitializeReplayGainConfigSnapshot()
    {
        if (_replayGainService is not null)
            Volatile.Write(ref _replayGainConfigSnapshot, new ReplayGainConfigSnapshot(1, _replayGainService.Config));
    }

    private ReplayGainConfigSnapshot EnsureLatestReplayGainConfigSnapshot()
    {
        var liveConfig = CurrentReplayGainConfig;
        var current = Volatile.Read(ref _replayGainConfigSnapshot);
        if (ReferenceEquals(current.Config, liveConfig))
            return current;

        lock (_replayGainConfigLock)
        {
            liveConfig = CurrentReplayGainConfig;
            if (!ReferenceEquals(_replayGainConfigSnapshot.Config, liveConfig))
            {
                var next = new ReplayGainConfigSnapshot(_replayGainConfigSnapshot.Version + 1, liveConfig);
                Volatile.Write(ref _replayGainConfigSnapshot, next);
            }

            return _replayGainConfigSnapshot;
        }
    }

    private ReplayGainConfigSnapshot AdvanceReplayGainConfigSnapshot(ReplayGainConfig fallbackConfig)
    {
        lock (_replayGainConfigLock)
        {
            var effectiveConfig = _replayGainService?.Config ?? fallbackConfig;
            var next = new ReplayGainConfigSnapshot(_replayGainConfigSnapshot.Version + 1, effectiveConfig);
            Volatile.Write(ref _replayGainConfigSnapshot, next);
            return next;
        }
    }

    private ReplayGainTrackData ResolveReplayGainData(string filePath) =>
        _replayGainService?.ResolveTrackData(filePath) ?? ReplayGainTrackData.Empty;

    private void SubscribeReplayGainEvents()
    {
        if (_replayGainService is null)
            return;

        _replayGainService.ConfigChanged += OnReplayGainConfigChanged;
        _replayGainService.ActiveContextChanged += OnReplayGainActiveContextChanged;
        _replayGainService.NextContextChanged += OnReplayGainNextContextChanged;
        _replayGainService.TrackDataUpdated += OnReplayGainTrackDataUpdated;
    }

    private void UnsubscribeReplayGainEvents()
    {
        if (_replayGainService is null)
            return;

        _replayGainService.ConfigChanged -= OnReplayGainConfigChanged;
        _replayGainService.ActiveContextChanged -= OnReplayGainActiveContextChanged;
        _replayGainService.NextContextChanged -= OnReplayGainNextContextChanged;
        _replayGainService.TrackDataUpdated -= OnReplayGainTrackDataUpdated;
    }

    private void ApplyLiveReplayGainConfigLocked(PlaybackChain chain)
    {
        if (_replayGainService is not null)
        {
            var snapshot = EnsureLatestReplayGainConfigSnapshot();
            chain.Gapless.UpdateReplayGainConfig(snapshot.Config, snapshot.Version);
        }
    }

    private void OnReplayGainConfigChanged(ReplayGainConfig config)
    {
        if (_disposed || config is null)
            return;

        var snapshot = AdvanceReplayGainConfigSnapshot(config);
        var chain = Volatile.Read(ref _current);
        if (chain is null)
            return;

        if (chain.Gapless.UpdateReplayGainConfig(snapshot.Config, snapshot.Version) is null)
            return;

        PostChainActiveReplayGainState(chain);
    }

    private void OnReplayGainActiveContextChanged(bool preferAlbumGain)
    {
        if (_disposed)
            return;

        var chain = Volatile.Read(ref _current);
        if (chain is null)
            return;

        if (chain.Gapless.UpdateActiveReplayGainContext(CurrentReplayGainConfig, preferAlbumGain) is null)
            return;

        PostChainActiveReplayGainState(chain);
    }

    private void OnReplayGainNextContextChanged(string filePath, bool preferAlbumGain)
    {
        if (_disposed || string.IsNullOrWhiteSpace(filePath))
            return;

        PlaybackChain? chain;
        lock (_chainGate)
        {
            if (_desiredNextTrack is { } desired
                && GaplessSampleProvider.PathsEqual(desired.FilePath, filePath))
            {
                _desiredNextPreferAlbumGain = preferAlbumGain;
            }

            chain = _current;
        }

        chain?.Gapless.TryUpdateNextReplayGainContext(CurrentReplayGainConfig, filePath, preferAlbumGain);
    }

    private void OnReplayGainTrackDataUpdated(IReadOnlySet<string> updatedPaths)
    {
        if (_disposed || _replayGainService is null || updatedPaths is null || updatedPaths.Count == 0)
            return;

        var chain = Volatile.Read(ref _current);
        if (chain is null)
            return;

        var (activePath, nextPath) = chain.Gapless.SnapshotSlotFilePaths();
        var pathsToRefresh = new List<string>(2);

        if (!string.IsNullOrWhiteSpace(activePath) && SetContainsPath(updatedPaths, activePath))
            pathsToRefresh.Add(activePath);

        if (!string.IsNullOrWhiteSpace(nextPath)
            && !GaplessSampleProvider.PathsEqual(activePath, nextPath)
            && SetContainsPath(updatedPaths, nextPath))
        {
            pathsToRefresh.Add(nextPath);
        }

        if (pathsToRefresh.Count == 0)
            return;

        var task = Task.Run(() => RefreshTrackReplayGainDataOnChain(chain, pathsToRefresh));
        Volatile.Write(ref _pendingReplayGainRefreshTask, task);
    }

    private void RefreshTrackReplayGainDataOnChain(PlaybackChain targetChain, List<string> paths)
    {
        try
        {
            if (_disposed || _replayGainService is null)
                return;

            var anyActiveMatched = false;
            foreach (var path in paths)
            {
                if (_disposed || !ReferenceEquals(Volatile.Read(ref _current), targetChain))
                    return;

                var newData = ResolveReplayGainData(path);
                if (_disposed || !ReferenceEquals(Volatile.Read(ref _current), targetChain))
                    return;

                var (activeMatched, _) = targetChain.Gapless.TryUpdateTrackReplayGainData(
                    CurrentReplayGainConfig,
                    path,
                    newData);

                if (activeMatched)
                    anyActiveMatched = true;
            }

            if (anyActiveMatched)
                PostChainActiveReplayGainState(targetChain);
        }
        catch
        {
            // 后台响度刷新属于尽力增强，不让异常冒泡到线程池未观察任务。
        }
    }

    private void PostChainActiveReplayGainState(PlaybackChain chain)
    {
        if (_replayGainService is null)
            return;

        _syncContext.Post(_ =>
        {
            if (_disposed || !ReferenceEquals(Volatile.Read(ref _current), chain))
                return;

            ReportChainActiveReplayGainState(chain);
        }, null);
    }

    private void ReportChainActiveReplayGainState(PlaybackChain chain)
    {
        if (_replayGainService is null || _disposed || !ReferenceEquals(Volatile.Read(ref _current), chain))
            return;

        var snapshot = chain.Gapless.SnapshotActiveReplayGainSlot();
        if (!snapshot.HasActiveSlot)
            return;

        _replayGainService.ReportActivePlaybackState(
            snapshot.Track.FilePath,
            snapshot.Data,
            snapshot.PreferAlbumGain,
            snapshot.Resolution);
    }

    private void ClearActiveReplayGainStateIfNoCurrentChain()
    {
        if (Volatile.Read(ref _current) is null)
            ClearActiveReplayGainStateImmediate();
    }

    private void ClearActiveReplayGainStateOnUiThread()
    {
        if (_replayGainService is null)
            return;

        _syncContext.Post(_ =>
        {
            if (Volatile.Read(ref _current) is not null)
                return;

            _replayGainService.ReportActivePlaybackState(
                null,
                ReplayGainTrackData.Empty,
                false,
                ReplayGainResolution.Disabled);
        }, null);
    }

    private void ClearActiveReplayGainStateImmediate()
    {
        _replayGainService?.ReportActivePlaybackState(
            null,
            ReplayGainTrackData.Empty,
            false,
            ReplayGainResolution.Disabled);
    }

    private static bool SetContainsPath(IReadOnlySet<string> updatedPaths, string path)
    {
        if (updatedPaths.Contains(path))
            return true;

        string? normalized = null;
        try
        {
            normalized = Path.GetFullPath(path).ToUpperInvariant();
        }
        catch
        {
            // 忽略非法路径并回退到字符串匹配。
        }

        if (normalized is not null && updatedPaths.Contains(normalized))
            return true;

        if (updatedPaths is HashSet<string> hashSet
            && hashSet.Comparer.Equals(StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var entry in updatedPaths)
        {
            if (GaplessSampleProvider.PathsEqual(entry, path))
                return true;
        }

        return false;
    }
}
