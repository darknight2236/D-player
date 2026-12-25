using System.IO;
using DPlayer.Models;

namespace DPlayer.Services;

internal sealed record ReplayGainConfigSnapshot(long Version, ReplayGainConfig Config);

/// <summary>
/// NAudioPlaybackService 与 IReplayGainService 之间的自治桥接器：
/// 独占配置快照锁、事件订阅、后台热刷新任务与活跃槽位状态上报；
/// 通过窄委托读取当前链与同步下一曲期望上下文，绝不持有宿主 _chainGate。
/// </summary>
internal sealed class PlaybackReplayGainBridge : IDisposable
{
    private static readonly ReplayGainConfig DisabledReplayGainConfig =
        ReplayGainConfig.Create(ReplayGainMode.Off, 0.0, 0.0, true);

    private readonly IReplayGainService? _replayGainService;
    private readonly SynchronizationContext _syncContext;
    private readonly Func<PlaybackChain?> _getCurrentChain;
    private readonly Func<bool> _isHostDisposed;
    private readonly Func<string, bool, PlaybackChain?> _updateDesiredNextContext;
    private readonly Lock _configLock = new();

    private ReplayGainConfigSnapshot _configSnapshot = new(1, DisabledReplayGainConfig);

    /// <summary>最近一次后台 ReplayGain 数据刷新任务，供确定性单测无延时等待完成。</summary>
    private Task _pendingRefreshTask = Task.CompletedTask;

    private int _unsubscribed;
    private int _disposed;

    public PlaybackReplayGainBridge(
        IReplayGainService? replayGainService,
        SynchronizationContext syncContext,
        Func<PlaybackChain?> getCurrentChain,
        Func<bool> isHostDisposed,
        Func<string, bool, PlaybackChain?> updateDesiredNextContext)
    {
        _replayGainService = replayGainService;
        _syncContext = syncContext ?? throw new ArgumentNullException(nameof(syncContext));
        _getCurrentChain = getCurrentChain ?? throw new ArgumentNullException(nameof(getCurrentChain));
        _isHostDisposed = isHostDisposed ?? throw new ArgumentNullException(nameof(isHostDisposed));
        _updateDesiredNextContext = updateDesiredNextContext ?? throw new ArgumentNullException(nameof(updateDesiredNextContext));

        if (_replayGainService is not null)
        {
            Volatile.Write(ref _configSnapshot, new ReplayGainConfigSnapshot(1, _replayGainService.Config));
            _replayGainService.ConfigChanged += OnConfigChanged;
            _replayGainService.ActiveContextChanged += OnActiveContextChanged;
            _replayGainService.NextContextChanged += OnNextContextChanged;
            _replayGainService.TrackDataUpdated += OnTrackDataUpdated;
        }
    }

    internal Task PendingRefreshTask => Volatile.Read(ref _pendingRefreshTask);

    private bool IsInactive => Volatile.Read(ref _unsubscribed) != 0 || _isHostDisposed();

    private ReplayGainConfig CurrentConfig =>
        _replayGainService?.Config ?? DisabledReplayGainConfig;

    public ReplayGainConfigSnapshot EnsureLatestConfigSnapshot()
    {
        var liveConfig = CurrentConfig;
        var current = Volatile.Read(ref _configSnapshot);
        if (ReferenceEquals(current.Config, liveConfig))
            return current;

        lock (_configLock)
        {
            liveConfig = CurrentConfig;
            if (!ReferenceEquals(_configSnapshot.Config, liveConfig))
            {
                var next = new ReplayGainConfigSnapshot(_configSnapshot.Version + 1, liveConfig);
                Volatile.Write(ref _configSnapshot, next);
            }

            return _configSnapshot;
        }
    }

    public ReplayGainTrackData ResolveTrackData(string filePath) =>
        _replayGainService?.ResolveTrackData(filePath) ?? ReplayGainTrackData.Empty;

    public bool ConsumeActivePlaybackContext(string filePath) =>
        _replayGainService?.ConsumeActivePlaybackContext(filePath) ?? false;

    public bool ConsumeNextPlaybackContext(string filePath) =>
        _replayGainService?.ConsumeNextPlaybackContext(filePath) ?? false;

    public void ApplyLiveConfigLocked(PlaybackChain chain)
    {
        if (_replayGainService is not null)
        {
            var snapshot = EnsureLatestConfigSnapshot();
            chain.Gapless.UpdateReplayGainConfig(snapshot.Config, snapshot.Version);
        }
    }

    public void ReportActiveState(PlaybackChain chain)
    {
        if (_replayGainService is null || IsInactive || !ReferenceEquals(_getCurrentChain(), chain))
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

    public void ClearActiveStateIfNoCurrentChain()
    {
        if (_getCurrentChain() is null)
            ClearActiveStateImmediate();
    }

    public void ClearActiveStateOnUiThread()
    {
        if (_replayGainService is null)
            return;

        _syncContext.Post(_ =>
        {
            if (_getCurrentChain() is not null)
                return;

            _replayGainService.ReportActivePlaybackState(
                null,
                ReplayGainTrackData.Empty,
                false,
                ReplayGainResolution.Disabled);
        }, null);
    }

    public void ClearActiveStateImmediate()
    {
        _replayGainService?.ReportActivePlaybackState(
            null,
            ReplayGainTrackData.Empty,
            false,
            ReplayGainResolution.Disabled);
    }

    public void Unsubscribe()
    {
        if (Interlocked.Exchange(ref _unsubscribed, 1) != 0 || _replayGainService is null)
            return;

        _replayGainService.ConfigChanged -= OnConfigChanged;
        _replayGainService.ActiveContextChanged -= OnActiveContextChanged;
        _replayGainService.NextContextChanged -= OnNextContextChanged;
        _replayGainService.TrackDataUpdated -= OnTrackDataUpdated;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Unsubscribe();
        ClearActiveStateImmediate();
    }

    private ReplayGainConfigSnapshot AdvanceConfigSnapshot(ReplayGainConfig fallbackConfig)
    {
        lock (_configLock)
        {
            var effectiveConfig = _replayGainService?.Config ?? fallbackConfig;
            var next = new ReplayGainConfigSnapshot(_configSnapshot.Version + 1, effectiveConfig);
            Volatile.Write(ref _configSnapshot, next);
            return next;
        }
    }

    private void OnConfigChanged(ReplayGainConfig config)
    {
        if (IsInactive || config is null)
            return;

        var snapshot = AdvanceConfigSnapshot(config);
        var chain = _getCurrentChain();
        if (chain is null)
            return;

        if (chain.Gapless.UpdateReplayGainConfig(snapshot.Config, snapshot.Version) is null)
            return;

        PostActiveState(chain);
    }

    private void OnActiveContextChanged(bool preferAlbumGain)
    {
        if (IsInactive)
            return;

        var chain = _getCurrentChain();
        if (chain is null)
            return;

        if (chain.Gapless.UpdateActiveReplayGainContext(CurrentConfig, preferAlbumGain) is null)
            return;

        PostActiveState(chain);
    }

    private void OnNextContextChanged(string filePath, bool preferAlbumGain)
    {
        if (IsInactive || string.IsNullOrWhiteSpace(filePath))
            return;

        var chain = _updateDesiredNextContext(filePath, preferAlbumGain);
        chain?.Gapless.TryUpdateNextReplayGainContext(CurrentConfig, filePath, preferAlbumGain);
    }

    private void OnTrackDataUpdated(IReadOnlySet<string> updatedPaths)
    {
        if (IsInactive || _replayGainService is null || updatedPaths is null || updatedPaths.Count == 0)
            return;

        var chain = _getCurrentChain();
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

        var task = Task.Run(() => RefreshTrackDataOnChain(chain, pathsToRefresh));
        Volatile.Write(ref _pendingRefreshTask, task);
    }

    private void RefreshTrackDataOnChain(PlaybackChain targetChain, List<string> paths)
    {
        try
        {
            if (IsInactive || _replayGainService is null)
                return;

            var anyActiveMatched = false;
            foreach (var path in paths)
            {
                if (IsInactive || !ReferenceEquals(_getCurrentChain(), targetChain))
                    return;

                var newData = ResolveTrackData(path);
                if (IsInactive || !ReferenceEquals(_getCurrentChain(), targetChain))
                    return;

                var (activeMatched, _) = targetChain.Gapless.TryUpdateTrackReplayGainData(
                    CurrentConfig,
                    path,
                    newData);

                if (activeMatched)
                    anyActiveMatched = true;
            }

            if (anyActiveMatched)
                PostActiveState(targetChain);
        }
        catch
        {
            // 后台响度刷新属于尽力增强，不让异常冒泡到线程池未观察任务。
        }
    }

    private void PostActiveState(PlaybackChain chain)
    {
        if (_replayGainService is null)
            return;

        _syncContext.Post(_ =>
        {
            if (IsInactive || !ReferenceEquals(_getCurrentChain(), chain))
                return;

            ReportActiveState(chain);
        }, null);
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
