using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

public partial class PlayerViewModel
{
    private static readonly TimeSpan ReplayGainBannerHideDelay = TimeSpan.FromSeconds(5);

    private readonly IReplayGainService? _replayGainService;
    private ReplayGainPlaybackSnapshot _replayGainPlaybackSnapshot = ReplayGainPlaybackSnapshot.Empty;
    private ReplayGainScanSnapshot _replayGainScanSnapshot = ReplayGainScanSnapshot.Idle();
    private CancellationTokenSource? _replayGainBannerHideCts;
    private long _replayGainBannerVersion;
    private bool _replayGainEventsSubscribed;
    private bool _showCompletedScanBanner;

    // ====== Phase 39: ReplayGain 响度均衡状态与扫描横幅 ======

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(ShowReplayGainStatus),
        nameof(ReplayGainStatusText),
        nameof(ReplayGainDetailToolTip),
        nameof(CollapsedSubtitleText))]
    private bool _isReplayGainEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(ShowReplayGainStatus),
        nameof(ReplayGainStatusText),
        nameof(ReplayGainDetailToolTip),
        nameof(CollapsedSubtitleText))]
    private bool _isReplayGainActiveForCurrentTrack;

    /// <summary>仅在开启响度均衡且当前曲目命中有效响度数据时展示中文状态与 ToolTip。</summary>
    public bool ShowReplayGainStatus =>
        IsReplayGainEnabled && CurrentTrack is not null && IsReplayGainActiveForCurrentTrack;

    public string ReplayGainStatusText
    {
        get
        {
            if (!ShowReplayGainStatus)
                return string.Empty;

            var resolution = _replayGainPlaybackSnapshot.Resolution;
            var modeLabel = resolution.EffectiveMode == ReplayGainMode.Album ? "专辑" : "单曲";
            return $"响度均衡 · {modeLabel} {FormatReplayGainDb(resolution.AppliedGainDb)} dB";
        }
    }

    public string? ReplayGainDetailToolTip
    {
        get
        {
            if (!ShowReplayGainStatus)
                return null;

            var resolution = _replayGainPlaybackSnapshot.Resolution;
            var appliedText = FormatReplayGainDb(resolution.AppliedGainDb);
            var lines = new List<string>(4);

            if (resolution.UsedAlbumFallbackToTrack)
            {
                lines.Add($"响度均衡：单曲模式（缺专辑增益已回退，生效 {appliedText} dB）");
            }
            else
            {
                var modeLabel = resolution.EffectiveMode == ReplayGainMode.Album ? "专辑模式" : "单曲模式";
                lines.Add($"响度均衡：{modeLabel}（生效 {appliedText} dB）");
            }

            var sourceLabel = resolution.ActiveDataSource == ReplayGainDataSource.FileTag
                ? "音频文件标签"
                : "本地扫描缓存";
            lines.Add($"数据来源：{sourceLabel}");

            if (Math.Abs(resolution.PreampDb) >= 0.05)
                lines.Add($"前置增益：{FormatReplayGainDb(resolution.PreampDb)} dB");

            var rawLine = $"原始增益：{FormatReplayGainDb(resolution.RawGainDb ?? 0.0)} dB";
            if (resolution.Peak is > 0.0)
            {
                var peakText = resolution.Peak.Value.ToString("F3", CultureInfo.InvariantCulture);
                var clipText = resolution.WasClippingPrevented ? "已限幅防削波" : "未触发防削波";
                rawLine += $" · 真峰值：{peakText}（{clipText}）";
            }
            else if (resolution.WasClippingPrevented)
            {
                rawLine += "（已限幅防削波）";
            }

            lines.Add(rawLine);
            return string.Join("\n", lines);
        }
    }

    private string ReplayGainCollapsedSuffix =>
        $"响度 {FormatReplayGainDb(_replayGainPlaybackSnapshot.Resolution.AppliedGainDb)} dB";

    public bool IsReplayGainScanning => _replayGainScanSnapshot.IsScanning;

    public bool HasReplayGainScanBanner =>
        _replayGainScanSnapshot.IsScanning || _showCompletedScanBanner;

    public double ReplayGainScanProgressPercent =>
        _replayGainScanSnapshot.TotalCount > 0
            ? Math.Clamp(100.0 * _replayGainScanSnapshot.CompletedCount / _replayGainScanSnapshot.TotalCount, 0.0, 100.0)
            : 0.0;

    public string ReplayGainScanBannerText
    {
        get
        {
            var s = _replayGainScanSnapshot;
            return s.Phase switch
            {
                ReplayGainScanPhase.Running =>
                    $"正在扫描响度 {s.CompletedCount} / {s.TotalCount}"
                    + (string.IsNullOrEmpty(s.CurrentTrackName) ? string.Empty : $" · {s.CurrentTrackName}"),
                ReplayGainScanPhase.Completed when _showCompletedScanBanner =>
                    $"响度扫描完成：新增 {s.ScannedCount} 首，跳过 {s.SkippedCount} 首"
                    + (s.FailedCount > 0 ? $"，失败 {s.FailedCount} 首" : string.Empty),
                ReplayGainScanPhase.Canceled when _showCompletedScanBanner =>
                    $"已取消响度扫描（已保存 {s.ScannedCount} 首"
                    + (s.FailedCount > 0 ? $"，失败 {s.FailedCount} 首" : string.Empty)
                    + "）",
                _ => string.Empty,
            };
        }
    }

    [RelayCommand]
    private void CancelReplayGainScan() => _replayGainService?.CancelScan();

    /// <summary>设置对话框保存后应用最新 ReplayGain 配置并刷新当前曲目展示状态。</summary>
    public void ApplyReplayGainSettings(ReplayGainConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        _replayGainService?.UpdateConfig(config);
        IsReplayGainEnabled = config.IsEnabled;

        if (!config.IsEnabled)
        {
            ApplyReplayGainPlaybackSnapshot(ReplayGainPlaybackSnapshot.Empty);
            return;
        }

        if (_replayGainService is not null)
            SyncReplayGainPlaybackStateFromService();
        else
            NotifyReplayGainDisplayChanged();
    }

    private void LoadReplayGainSettings(AppSettings settings)
    {
        var config = ReplayGainConfig.Create(
            ReplayGainModes.ParseOrDefault(settings.ReplayGainMode),
            settings.ReplayGainPreampWithRgDb,
            settings.ReplayGainPreampWithoutRgDb,
            settings.ReplayGainPreventClipping);

        IsReplayGainEnabled = config.IsEnabled;

        if (_replayGainService is null)
            return;

        if (!_replayGainEventsSubscribed)
        {
            _replayGainService.ConfigChanged += HandleReplayGainConfigChanged;
            _replayGainService.ActivePlaybackStateChanged += HandleReplayGainPlaybackStateChanged;
            _replayGainService.ScanStateChanged += HandleReplayGainScanStateChanged;
            _replayGainEventsSubscribed = true;
        }

        _replayGainService.UpdateConfig(config);
        var loadTask = _replayGainService.EnsureCacheLoadedAsync();
        if (loadTask is not null)
            _ = ObserveBackgroundTaskAsync(loadTask);

        SyncReplayGainPlaybackStateFromService();
        SyncReplayGainScanStateFromService();
    }

    private void SyncReplayGainForTrack(Track? track)
    {
        if (track is null || string.IsNullOrWhiteSpace(track.FilePath))
        {
            ApplyReplayGainPlaybackSnapshot(ReplayGainPlaybackSnapshot.Empty);
            return;
        }

        var state = _replayGainService?.CurrentPlaybackState;
        if (state is not null
            && !string.IsNullOrWhiteSpace(state.FilePath)
            && string.Equals(state.FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase))
        {
            ApplyReplayGainPlaybackSnapshot(state);
            return;
        }

        ApplyReplayGainPlaybackSnapshot(ReplayGainPlaybackSnapshot.Empty);
    }

    private void HandleReplayGainConfigChanged(ReplayGainConfig _)
        => DispatchReplayGainToUi(SyncReplayGainConfigFromService);

    private void HandleReplayGainPlaybackStateChanged(ReplayGainPlaybackSnapshot _)
        => DispatchReplayGainToUi(SyncReplayGainPlaybackStateFromService);

    private void HandleReplayGainScanStateChanged(ReplayGainScanSnapshot _)
        => DispatchReplayGainToUi(SyncReplayGainScanStateFromService);

    private void DispatchReplayGainToUi(Action action)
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

    private void SyncReplayGainConfigFromService()
    {
        if (_replayGainService?.Config is not { } config)
            return;

        IsReplayGainEnabled = config.IsEnabled;
        if (!config.IsEnabled)
            ApplyReplayGainPlaybackSnapshot(ReplayGainPlaybackSnapshot.Empty);
        else
            SyncReplayGainPlaybackStateFromService();
    }

    private void SyncReplayGainPlaybackStateFromService()
        => SyncReplayGainForTrack(CurrentTrack);

    private void SyncReplayGainScanStateFromService()
    {
        if (_replayGainService?.ScanSnapshot is not { } snapshot)
            return;

        ApplyReplayGainScanSnapshot(snapshot);
    }

    private void ApplyReplayGainPlaybackSnapshot(ReplayGainPlaybackSnapshot snapshot)
    {
        _replayGainPlaybackSnapshot = snapshot;
        var resolution = snapshot.Resolution;
        IsReplayGainActiveForCurrentTrack = resolution.IsEnabled && resolution.HasGainData;
        NotifyReplayGainDisplayChanged();
    }

    private void NotifyReplayGainDisplayChanged()
    {
        OnPropertyChanged(nameof(ShowReplayGainStatus));
        OnPropertyChanged(nameof(ReplayGainStatusText));
        OnPropertyChanged(nameof(ReplayGainDetailToolTip));
        OnPropertyChanged(nameof(CollapsedSubtitleText));
    }

    private void ApplyReplayGainScanSnapshot(ReplayGainScanSnapshot snapshot)
    {
        var previous = _replayGainScanSnapshot;
        _replayGainScanSnapshot = snapshot;

        if (snapshot.Phase == ReplayGainScanPhase.Running)
        {
            CancelReplayGainBannerHideTimer();
            _showCompletedScanBanner = false;
        }
        else if (snapshot.Phase is ReplayGainScanPhase.Completed or ReplayGainScanPhase.Canceled)
        {
            bool hasSummary = (snapshot.ScannedCount + snapshot.SkippedCount + snapshot.FailedCount) > 0;
            if (!hasSummary)
            {
                CancelReplayGainBannerHideTimer();
                _showCompletedScanBanner = false;
            }
            else if (previous != snapshot || !_showCompletedScanBanner)
            {
                _showCompletedScanBanner = true;
                ScheduleReplayGainBannerHide();
            }
        }
        else
        {
            CancelReplayGainBannerHideTimer();
            _showCompletedScanBanner = false;
        }

        NotifyReplayGainScanChanged();
    }

    private void NotifyReplayGainScanChanged()
    {
        OnPropertyChanged(nameof(IsReplayGainScanning));
        OnPropertyChanged(nameof(HasReplayGainScanBanner));
        OnPropertyChanged(nameof(ReplayGainScanProgressPercent));
        OnPropertyChanged(nameof(ReplayGainScanBannerText));
    }

    private void ScheduleReplayGainBannerHide()
    {
        CancelReplayGainBannerHideTimer();
        var version = Volatile.Read(ref _replayGainBannerVersion);
        var cts = new CancellationTokenSource();
        _replayGainBannerHideCts = cts;
        var captureCtx = _syncContext ?? SynchronizationContext.Current;
        _ = HideReplayGainBannerAfterDelayAsync(cts, version, captureCtx);
    }

    private async Task HideReplayGainBannerAfterDelayAsync(
        CancellationTokenSource cts,
        long version,
        SynchronizationContext? captureCtx)
    {
        try
        {
            await Task.Delay(ReplayGainBannerHideDelay, cts.Token).ConfigureAwait(false);
            if (_disposed || version != Volatile.Read(ref _replayGainBannerVersion))
                return;

            if (captureCtx is not null && SynchronizationContext.Current != captureCtx)
            {
                captureCtx.Post(_ => HideCompletedReplayGainBanner(version), null);
                return;
            }

            HideCompletedReplayGainBanner(version);
        }
        catch (OperationCanceledException)
        {
            // 被新一轮扫描、新终态或清理过程取消
        }
        finally
        {
            Interlocked.CompareExchange(ref _replayGainBannerHideCts, null, cts);
            cts.Dispose();
        }
    }

    private void HideCompletedReplayGainBanner(long version)
    {
        if (_disposed
            || version != Volatile.Read(ref _replayGainBannerVersion)
            || !_showCompletedScanBanner
            || IsReplayGainScanning)
        {
            return;
        }

        _showCompletedScanBanner = false;
        NotifyReplayGainScanChanged();
    }

    private void CancelReplayGainBannerHideTimer()
    {
        Interlocked.Increment(ref _replayGainBannerVersion);
        var cts = Interlocked.Exchange(ref _replayGainBannerHideCts, null);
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

    private void CleanupReplayGain()
    {
        if (_replayGainEventsSubscribed && _replayGainService is not null)
        {
            _replayGainService.ConfigChanged -= HandleReplayGainConfigChanged;
            _replayGainService.ActivePlaybackStateChanged -= HandleReplayGainPlaybackStateChanged;
            _replayGainService.ScanStateChanged -= HandleReplayGainScanStateChanged;
            _replayGainEventsSubscribed = false;
        }

        CancelReplayGainBannerHideTimer();
    }

    private static string FormatReplayGainDb(double value)
    {
        if (!double.IsFinite(value))
            return "0.0";

        var rounded = Math.Round(value, 1, MidpointRounding.AwayFromZero);
        if (rounded == 0.0)
            rounded = 0.0;

        return rounded.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture);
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
