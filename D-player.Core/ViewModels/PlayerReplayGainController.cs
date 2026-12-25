using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>
/// ReplayGain 状态展示与扫描横幅控制器。
/// 负责订阅 <see cref="IReplayGainService"/>、维护完成/取消横幅自动隐藏计时器，
/// 并委托 <see cref="ReplayGainStatusFormatter"/> 生成展示文本。
/// </summary>
internal sealed class PlayerReplayGainController : IDisposable
{
    private static readonly TimeSpan DefaultBannerHideDelay = TimeSpan.FromSeconds(5);

    private readonly IReplayGainService? _replayGainService;
    private readonly Func<Track?> _getCurrentTrack;
    private readonly SynchronizationContext? _syncContext;
    private readonly Action<string> _notifyPropertyChanged;
    private readonly Action _onCollapsedSubtitleChanged;
    private readonly TimeSpan _bannerHideDelay;

    private ReplayGainPlaybackSnapshot _playbackSnapshot = ReplayGainPlaybackSnapshot.Empty;
    private ReplayGainScanSnapshot _scanSnapshot = ReplayGainScanSnapshot.Idle();
    private CancellationTokenSource? _bannerHideCts;
    private long _bannerVersion;
    private bool _eventsSubscribed;
    private bool _showCompletedScanBanner;
    private bool _isReplayGainEnabled;
    private bool _isReplayGainActiveForCurrentTrack;
    private volatile bool _disposed;

    public PlayerReplayGainController(
        IReplayGainService? replayGainService,
        Func<Track?> getCurrentTrack,
        SynchronizationContext? syncContext,
        Action<string> notifyPropertyChanged,
        Action onCollapsedSubtitleChanged,
        TimeSpan? bannerHideDelay = null)
    {
        _replayGainService = replayGainService;
        _getCurrentTrack = getCurrentTrack;
        _syncContext = syncContext;
        _notifyPropertyChanged = notifyPropertyChanged;
        _onCollapsedSubtitleChanged = onCollapsedSubtitleChanged;
        _bannerHideDelay = bannerHideDelay ?? DefaultBannerHideDelay;
    }

    public bool IsReplayGainEnabled
    {
        get => _isReplayGainEnabled;
        set
        {
            if (_isReplayGainEnabled == value)
                return;

            _isReplayGainEnabled = value;
            _notifyPropertyChanged(nameof(IsReplayGainEnabled));
            NotifyDisplayChanged();
        }
    }

    public bool IsReplayGainActiveForCurrentTrack
    {
        get => _isReplayGainActiveForCurrentTrack;
        set
        {
            if (_isReplayGainActiveForCurrentTrack == value)
                return;

            _isReplayGainActiveForCurrentTrack = value;
            _notifyPropertyChanged(nameof(IsReplayGainActiveForCurrentTrack));
            NotifyDisplayChanged();
        }
    }

    public bool ShowReplayGainStatus =>
        IsReplayGainEnabled && _getCurrentTrack() is not null && IsReplayGainActiveForCurrentTrack;

    public string ReplayGainStatusText =>
        ShowReplayGainStatus
            ? ReplayGainStatusFormatter.FormatStatusText(_playbackSnapshot.Resolution)
            : string.Empty;

    public string? ReplayGainDetailToolTip =>
        ShowReplayGainStatus
            ? ReplayGainStatusFormatter.FormatDetailToolTip(_playbackSnapshot.Resolution)
            : null;

    public string CollapsedTag =>
        ShowReplayGainStatus
            ? ReplayGainStatusFormatter.FormatCollapsedTag(_playbackSnapshot.Resolution)
            : string.Empty;

    public bool IsReplayGainScanning => _scanSnapshot.IsScanning;

    public bool HasReplayGainScanBanner =>
        _scanSnapshot.IsScanning || _showCompletedScanBanner;

    public double ReplayGainScanProgressPercent =>
        _scanSnapshot.TotalCount > 0
            ? Math.Clamp(100.0 * _scanSnapshot.CompletedCount / _scanSnapshot.TotalCount, 0.0, 100.0)
            : 0.0;

    public string ReplayGainScanBannerText =>
        ReplayGainStatusFormatter.FormatScanBanner(_scanSnapshot, _showCompletedScanBanner);

    public void Initialize(AppSettings settings)
    {
        var config = ReplayGainConfig.Create(
            ReplayGainModes.ParseOrDefault(settings.ReplayGainMode),
            settings.ReplayGainPreampWithRgDb,
            settings.ReplayGainPreampWithoutRgDb,
            settings.ReplayGainPreventClipping);

        IsReplayGainEnabled = config.IsEnabled;

        if (_replayGainService is null)
            return;

        if (!_eventsSubscribed)
        {
            _replayGainService.ConfigChanged += HandleConfigChanged;
            _replayGainService.ActivePlaybackStateChanged += HandlePlaybackStateChanged;
            _replayGainService.ScanStateChanged += HandleScanStateChanged;
            _eventsSubscribed = true;
        }

        _replayGainService.UpdateConfig(config);
        var loadTask = _replayGainService.EnsureCacheLoadedAsync();
        if (loadTask is not null)
            _ = ObserveBackgroundTaskAsync(loadTask);

        SyncPlaybackStateFromService();
        SyncScanStateFromService();
    }

    public void CancelScan() => _replayGainService?.CancelScan();

    public void ApplySettings(ReplayGainConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        _replayGainService?.UpdateConfig(config);
        IsReplayGainEnabled = config.IsEnabled;

        if (!config.IsEnabled)
        {
            ApplyPlaybackSnapshot(ReplayGainPlaybackSnapshot.Empty);
            return;
        }

        if (_replayGainService is not null)
            SyncPlaybackStateFromService();
        else
            NotifyDisplayChanged();
    }

    public void SyncForTrack(Track? track)
    {
        if (track is null || string.IsNullOrWhiteSpace(track.FilePath))
        {
            ApplyPlaybackSnapshot(ReplayGainPlaybackSnapshot.Empty);
            return;
        }

        var state = _replayGainService?.CurrentPlaybackState;
        if (state is not null
            && !string.IsNullOrWhiteSpace(state.FilePath)
            && string.Equals(state.FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            ApplyPlaybackSnapshot(state);
            return;
        }

        ApplyPlaybackSnapshot(ReplayGainPlaybackSnapshot.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_eventsSubscribed && _replayGainService is not null)
        {
            _replayGainService.ConfigChanged -= HandleConfigChanged;
            _replayGainService.ActivePlaybackStateChanged -= HandlePlaybackStateChanged;
            _replayGainService.ScanStateChanged -= HandleScanStateChanged;
            _eventsSubscribed = false;
        }

        CancelBannerHideTimer();
    }

    private void HandleConfigChanged(ReplayGainConfig _)
        => DispatchToUi(SyncConfigFromService);

    private void HandlePlaybackStateChanged(ReplayGainPlaybackSnapshot _)
        => DispatchToUi(SyncPlaybackStateFromService);

    private void HandleScanStateChanged(ReplayGainScanSnapshot _)
        => DispatchToUi(SyncScanStateFromService);

    private void DispatchToUi(Action action)
    {
        if (_disposed)
            return;

        if (_syncContext is { } ctx && SynchronizationContext.Current != ctx)
        {
            ctx.Post(_ =>
            {
                if (!_disposed)
                    action();
            }, null);
            return;
        }

        action();
    }

    private void SyncConfigFromService()
    {
        if (_replayGainService?.Config is not { } config)
            return;

        IsReplayGainEnabled = config.IsEnabled;
        if (!config.IsEnabled)
            ApplyPlaybackSnapshot(ReplayGainPlaybackSnapshot.Empty);
        else
            SyncPlaybackStateFromService();
    }

    private void SyncPlaybackStateFromService()
        => SyncForTrack(_getCurrentTrack());

    private void SyncScanStateFromService()
    {
        if (_replayGainService?.ScanSnapshot is not { } snapshot)
            return;

        ApplyScanSnapshot(snapshot);
    }

    private void ApplyPlaybackSnapshot(ReplayGainPlaybackSnapshot snapshot)
    {
        _playbackSnapshot = snapshot;
        var resolution = snapshot.Resolution;
        IsReplayGainActiveForCurrentTrack = resolution.IsEnabled && resolution.HasGainData;
        NotifyDisplayChanged();
    }

    private void NotifyDisplayChanged()
    {
        _notifyPropertyChanged(nameof(ShowReplayGainStatus));
        _notifyPropertyChanged(nameof(ReplayGainStatusText));
        _notifyPropertyChanged(nameof(ReplayGainDetailToolTip));
        _onCollapsedSubtitleChanged();
    }

    private void ApplyScanSnapshot(ReplayGainScanSnapshot snapshot)
    {
        var previous = _scanSnapshot;
        _scanSnapshot = snapshot;

        if (snapshot.Phase == ReplayGainScanPhase.Running)
        {
            CancelBannerHideTimer();
            _showCompletedScanBanner = false;
        }
        else if (snapshot.Phase is ReplayGainScanPhase.Completed or ReplayGainScanPhase.Canceled)
        {
            bool hasSummary = (snapshot.ScannedCount + snapshot.SkippedCount + snapshot.FailedCount) > 0;
            if (!hasSummary)
            {
                CancelBannerHideTimer();
                _showCompletedScanBanner = false;
            }
            else if (previous != snapshot || !_showCompletedScanBanner)
            {
                _showCompletedScanBanner = true;
                ScheduleBannerHide();
            }
        }
        else
        {
            CancelBannerHideTimer();
            _showCompletedScanBanner = false;
        }

        NotifyScanChanged();
    }

    private void NotifyScanChanged()
    {
        _notifyPropertyChanged(nameof(IsReplayGainScanning));
        _notifyPropertyChanged(nameof(HasReplayGainScanBanner));
        _notifyPropertyChanged(nameof(ReplayGainScanProgressPercent));
        _notifyPropertyChanged(nameof(ReplayGainScanBannerText));
    }

    private void ScheduleBannerHide()
    {
        CancelBannerHideTimer();
        var version = Volatile.Read(ref _bannerVersion);
        var cts = new CancellationTokenSource();
        _bannerHideCts = cts;
        var captureCtx = _syncContext ?? SynchronizationContext.Current;
        _ = HideBannerAfterDelayAsync(cts, version, captureCtx);
    }

    private async Task HideBannerAfterDelayAsync(
        CancellationTokenSource cts,
        long version,
        SynchronizationContext? captureCtx)
    {
        try
        {
            await Task.Delay(_bannerHideDelay, cts.Token).ConfigureAwait(false);
            if (_disposed || version != Volatile.Read(ref _bannerVersion))
                return;

            if (captureCtx is not null && SynchronizationContext.Current != captureCtx)
            {
                captureCtx.Post(_ => HideCompletedBanner(version), null);
                return;
            }

            HideCompletedBanner(version);
        }
        catch (OperationCanceledException)
        {
            // 被新一轮扫描、新终态或清理过程取消
        }
        finally
        {
            Interlocked.CompareExchange(ref _bannerHideCts, null, cts);
            cts.Dispose();
        }
    }

    private void HideCompletedBanner(long version)
    {
        if (_disposed
            || version != Volatile.Read(ref _bannerVersion)
            || !_showCompletedScanBanner
            || IsReplayGainScanning)
        {
            return;
        }

        _showCompletedScanBanner = false;
        NotifyScanChanged();
    }

    private void CancelBannerHideTimer()
    {
        Interlocked.Increment(ref _bannerVersion);
        var cts = Interlocked.Exchange(ref _bannerHideCts, null);
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已由延时任务的 finally 块释放
        }
    }

    private static async Task ObserveBackgroundTaskAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            // 后台缓存预热失败不应产生未观察异常
        }
    }
}
