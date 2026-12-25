using System.Windows;
using System.Windows.Controls;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;

namespace DPlayer.Views.Dialogs;

/// <summary>
/// 响度均衡设置区块：独立托管 IReplayGainService 事件生命周期、前置增益预览与扫描/取消/清空操作。
/// </summary>
public partial class ReplayGainSettingsSection : UserControl
{
    private sealed record ReplayGainModeOption(ReplayGainMode Mode, string DisplayName, string Hint)
    {
        public override string ToString() => DisplayName;
    }

    private static readonly ReplayGainModeOption[] ReplayGainModeOptions =
    {
        new(
            ReplayGainMode.Off,
            "关闭",
            "关闭响度均衡 · 按原始电平播放，音频热路径零处理开销"),
        new(
            ReplayGainMode.Auto,
            "自动（专辑/单曲智能切换）",
            "自动模式 · 顺序连播同专辑时保持曲间动态，随机、插队或跨专辑混播时按单曲对齐响度"),
        new(
            ReplayGainMode.Track,
            "单曲模式",
            "单曲模式 · 每首曲目独立对齐到同一响度，适合混合歌单与随机播放"),
        new(
            ReplayGainMode.Album,
            "专辑模式",
            "专辑模式 · 整张专辑使用同一增益保留强弱对比，缺专辑响度时自动回退单曲"),
    };

    private IReplayGainService? _replayGainService;
    private LibraryViewModel? _libraryViewModel;
    private Func<bool>? _hasUnsavedLibraryFolders;
    private bool _replayGainLoaded;
    private bool _replayGainScanSubscribed;
    private volatile bool _isClosed;
    private bool _isClearingReplayGainCache;

    public ReplayGainSettingsSection()
    {
        InitializeComponent();

        ReplayGainModeComboBox.ItemsSource = ReplayGainModeOptions;
        ReplayGainModeComboBox.SelectedItem = ReplayGainModeOptions[0];
        UpdateReplayGainModeHint(ReplayGainModeOptions[0]);

        ReplayGainPreampWithSlider.ValueChanged += (_, args) =>
            ReplayGainPreampWithValue.Text = ReplayGainStatusFormatter.FormatSignedDb(args.NewValue);
        ReplayGainPreampWithoutSlider.ValueChanged += (_, args) =>
            ReplayGainPreampWithoutValue.Text = ReplayGainStatusFormatter.FormatSignedDb(args.NewValue);

        ReplayGainPreampWithValue.Text = ReplayGainStatusFormatter.FormatSignedDb(ReplayGainPreampWithSlider.Value);
        ReplayGainPreampWithoutValue.Text = ReplayGainStatusFormatter.FormatSignedDb(ReplayGainPreampWithoutSlider.Value);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void Initialize(
        IReplayGainService? replayGainService,
        LibraryViewModel? libraryViewModel,
        Func<bool>? hasUnsavedLibraryFolders = null)
    {
        UnsubscribeScanEvents();

        _isClosed = false;
        _replayGainService = replayGainService;
        _libraryViewModel = libraryViewModel;
        _hasUnsavedLibraryFolders = hasUnsavedLibraryFolders;

        if (_replayGainService is not null)
        {
            EnsureScanSubscribed();
            UpdateReplayGainScanUi(_replayGainService.ScanSnapshot);
            _ = LoadReplayGainCacheStatusAsync();
        }
        else
        {
            UpdateReplayGainScanUi(ReplayGainScanSnapshot.Idle());
        }
    }

    public void Load(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var config = ReplayGainConfig.Create(
            ReplayGainModes.ParseOrDefault(settings.ReplayGainMode),
            settings.ReplayGainPreampWithRgDb,
            settings.ReplayGainPreampWithoutRgDb,
            settings.ReplayGainPreventClipping);

        var selectedOption = ReplayGainModeOptions.FirstOrDefault(o => o.Mode == config.Mode)
            ?? ReplayGainModeOptions[0];
        ReplayGainModeComboBox.SelectedItem = selectedOption;
        UpdateReplayGainModeHint(selectedOption);

        ReplayGainPreventClippingCheckBox.IsChecked = config.PreventClipping;
        ReplayGainPreampWithSlider.Value = config.PreampWithRgDb;
        ReplayGainPreampWithoutSlider.Value = config.PreampWithoutRgDb;
        ReplayGainPreampWithValue.Text = ReplayGainStatusFormatter.FormatSignedDb(ReplayGainPreampWithSlider.Value);
        ReplayGainPreampWithoutValue.Text = ReplayGainStatusFormatter.FormatSignedDb(ReplayGainPreampWithoutSlider.Value);

        _replayGainLoaded = true;
        UpdateReplayGainScanUi(_replayGainService?.ScanSnapshot ?? ReplayGainScanSnapshot.Idle());
    }

    public ReplayGainConfig? CaptureDraft()
    {
        if (!_replayGainLoaded)
            return null;

        var mode = (ReplayGainModeComboBox.SelectedItem as ReplayGainModeOption)?.Mode
            ?? ReplayGainMode.Off;
        return ReplayGainConfig.Create(
            mode,
            ReplayGainPreampWithSlider.Value,
            ReplayGainPreampWithoutSlider.Value,
            ReplayGainPreventClippingCheckBox.IsChecked ?? true);
    }

    public static AppSettings ApplyToSettings(AppSettings settings, ReplayGainConfig? config)
    {
        if (config is not { } draft)
            return settings;

        return settings with
        {
            ReplayGainMode = draft.Mode.ToSettingValue(),
            ReplayGainPreampWithRgDb = draft.PreampWithRgDb,
            ReplayGainPreampWithoutRgDb = draft.PreampWithoutRgDb,
            ReplayGainPreventClipping = draft.PreventClipping,
        };
    }

    public void Cleanup()
    {
        _isClosed = true;
        UnsubscribeScanEvents();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isClosed || _replayGainService is null)
            return;

        EnsureScanSubscribed();
        UpdateReplayGainScanUi(_replayGainService.ScanSnapshot);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnsubscribeScanEvents();
    }

    private void EnsureScanSubscribed()
    {
        if (_isClosed || _replayGainScanSubscribed || _replayGainService is null)
            return;

        _replayGainService.ScanStateChanged += HandleReplayGainScanStateChanged;
        _replayGainScanSubscribed = true;
    }

    private void UnsubscribeScanEvents()
    {
        if (!_replayGainScanSubscribed || _replayGainService is null)
            return;

        _replayGainService.ScanStateChanged -= HandleReplayGainScanStateChanged;
        _replayGainScanSubscribed = false;
    }

    private async Task LoadReplayGainCacheStatusAsync()
    {
        if (_replayGainService is null)
            return;

        try
        {
            await _replayGainService.EnsureCacheLoadedAsync().ConfigureAwait(true);
        }
        catch
        {
            // 缓存加载失败不应阻断设置弹窗，维持当前状态展示即可
            return;
        }

        if (_isClosed || !IsLoaded || _replayGainService is null)
            return;

        UpdateReplayGainScanUi(_replayGainService.ScanSnapshot);
    }

    private void HandleReplayGainScanStateChanged(ReplayGainScanSnapshot _)
    {
        if (_isClosed || _replayGainService is null)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            if (_isClosed || !_replayGainScanSubscribed || !IsLoaded || _replayGainService is null)
                return;

            // 事件回调可能滞后于并发状态切换，始终以 UI 线程读取的最新快照为准
            UpdateReplayGainScanUi(_replayGainService.ScanSnapshot);
        });
    }

    private void ReplayGainModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ReplayGainModeComboBox.SelectedItem is not ReplayGainModeOption option)
            return;

        UpdateReplayGainModeHint(option);
    }

    private void UpdateReplayGainModeHint(ReplayGainModeOption option)
    {
        if (ReplayGainModeHintText is null)
            return;

        ReplayGainModeHintText.Text = option.Hint;
    }

    private void ScanLibraryReplayGain_Click(object sender, RoutedEventArgs e)
    {
        if (_replayGainService is null || _isClearingReplayGainCache)
            return;

        if (_replayGainService.ScanSnapshot.IsScanning)
        {
            _replayGainService.CancelScan();
            return;
        }

        var owner = Window.GetWindow(this);
        if (_hasUnsavedLibraryFolders?.Invoke() == true)
        {
            ConfirmDialog.ShowInfo(owner, "响度均衡", "音乐库文件夹有未保存的改动，请先点击「保存」后再扫描音乐库。");
            return;
        }

        if (_libraryViewModel is null || !_libraryViewModel.HasLibraryRoots)
        {
            ConfirmDialog.ShowInfo(owner, "响度均衡", "请先在下方添加音乐库文件夹并保存。");
            return;
        }

        if (_libraryViewModel.IsScanning)
        {
            ConfirmDialog.ShowInfo(owner, "响度均衡", "音乐库正在刷新中，请稍候再试。");
            return;
        }

        var request = ReplayGainContextHelper.BuildForAlbums(_libraryViewModel.Albums);
        if (request.Groups.Count == 0)
        {
            ConfirmDialog.ShowInfo(owner, "响度均衡", "当前音乐库中暂无可扫描的音频文件。");
            return;
        }

        _replayGainService.EnqueueScan(request);
    }

    private async void ClearReplayGainCache_Click(object sender, RoutedEventArgs e)
    {
        if (_replayGainService is null || _isClearingReplayGainCache || _replayGainService.ScanSnapshot.IsScanning)
            return;

        var owner = Window.GetWindow(this);
        if (!ConfirmDialog.Show(owner, "清空响度缓存", "确定清空所有本地响度扫描缓存吗？音频文件本身不会被修改。"))
            return;

        if (_isClosed || !IsLoaded || _replayGainService.ScanSnapshot.IsScanning)
            return;

        _isClearingReplayGainCache = true;
        ScanLibraryReplayGainButton.IsEnabled = false;
        ClearReplayGainCacheButton.IsEnabled = false;
        try
        {
            await _replayGainService.ClearCacheAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            if (!_isClosed && IsLoaded)
                ConfirmDialog.ShowError(Window.GetWindow(this), "响度均衡", $"清空缓存失败：{ex.Message}");
        }
        finally
        {
            _isClearingReplayGainCache = false;
            if (!_isClosed && IsLoaded && _replayGainService is not null)
                UpdateReplayGainScanUi(_replayGainService.ScanSnapshot);
        }
    }

    private void UpdateReplayGainScanUi(ReplayGainScanSnapshot snapshot)
    {
        if (_replayGainService is null)
        {
            ReplayGainScanProgressBar.Visibility = Visibility.Collapsed;
            ReplayGainScanProgressBar.Value = 0;
            ScanLibraryReplayGainButton.Content = "扫描音乐库";
            ScanLibraryReplayGainButton.IsEnabled = false;
            ClearReplayGainCacheButton.IsEnabled = false;
            ReplayGainCacheStatusText.Text = "响度扫描服务不可用";
            return;
        }

        if (snapshot.IsScanning)
        {
            var pct = snapshot.TotalCount > 0
                ? Math.Clamp(100.0 * snapshot.CompletedCount / snapshot.TotalCount, 0.0, 100.0)
                : 0.0;
            ReplayGainScanProgressBar.Value = pct;
            ReplayGainScanProgressBar.Visibility = Visibility.Visible;

            var trackSuffix = string.IsNullOrEmpty(snapshot.CurrentTrackName)
                ? string.Empty
                : $" · {snapshot.CurrentTrackName}";
            ReplayGainCacheStatusText.Text = $"正在扫描 {snapshot.CompletedCount} / {snapshot.TotalCount}{trackSuffix}";
            ScanLibraryReplayGainButton.Content = "取消扫描";
            ScanLibraryReplayGainButton.IsEnabled = true;
            ClearReplayGainCacheButton.IsEnabled = false;
            return;
        }

        ReplayGainScanProgressBar.Visibility = Visibility.Collapsed;
        ReplayGainScanProgressBar.Value = 0;
        ScanLibraryReplayGainButton.Content = "扫描音乐库";
        ScanLibraryReplayGainButton.IsEnabled = !_isClearingReplayGainCache;

        var cachedCount = _replayGainService.CachedTrackCount;
        ClearReplayGainCacheButton.IsEnabled = !_isClearingReplayGainCache && cachedCount > 0;

        var statusText = $"已缓存 {cachedCount} 首曲目";
        bool hasSummary = (snapshot.ScannedCount + snapshot.SkippedCount + snapshot.FailedCount) > 0;
        if (hasSummary)
        {
            if (snapshot.Phase == ReplayGainScanPhase.Completed)
            {
                statusText += $" · 上次完成：新增 {snapshot.ScannedCount} 首，跳过 {snapshot.SkippedCount} 首"
                    + (snapshot.FailedCount > 0 ? $"，失败 {snapshot.FailedCount} 首" : string.Empty);
            }
            else if (snapshot.Phase == ReplayGainScanPhase.Canceled)
            {
                statusText += $" · 上次已取消：已保存 {snapshot.ScannedCount} 首"
                    + (snapshot.FailedCount > 0 ? $"，失败 {snapshot.FailedCount} 首" : string.Empty);
            }
        }

        ReplayGainCacheStatusText.Text = statusText;
    }
}
