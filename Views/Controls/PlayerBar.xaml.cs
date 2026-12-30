using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using DPlayer.Services;
using DPlayer.ViewModels;
using DPlayer.Views.Dialogs;

namespace DPlayer.Views.Controls;

/// <summary>
/// 播放栏 UserControl —— 唯一的可视化组件，包含封面、元数据、进度条、播放控制和音量。
///
/// Code-behind 只承担"WPF Slider 原生不支持的事件路由"：
///   1) 单击进度条空白处 → 跳转到该位置（PreviewMouseLeftButtonDown）
///   2) 拖动 thumb 开始/结束 → 触发 VM 的 SeekStarted/SeekCompleted
/// </summary>
public partial class PlayerBar : UserControl
{
    private const double WheelVolumeStep = 0.05;
    private const int VolumePopupCloseDelayMs = 180;

    private readonly DispatcherTimer _volumePopupCloseTimer;
    private bool _isCompactVolumeMode;
    private bool _isDraggingPopupVolume;
    private Window? _subscribedHostWindow;

    public PlayerBar()
    {
        InitializeComponent();
        _volumePopupCloseTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(VolumePopupCloseDelayMs)
        };
        _volumePopupCloseTimer.Tick += VolumePopupCloseTimer_Tick;

        SizeChanged += PlayerBar_SizeChanged;
        Loaded += PlayerBar_Loaded;
        Unloaded += PlayerBar_Unloaded;

        // 单击跳转必须用 handledEventsToo:true 挂接 —— 隐式 Slider 样式开启了
        // IsMoveToPointEnabled（Phase 13），Slider 的类处理器 OnPreviewMouseLeftButtonDown
        // 会在实例处理器之前把 e.Handled 置 true；XAML 附加的实例处理器（不接收已处理事件）
        // 会被静默跳过，导致点击进度条整体失效（音频不受只改本地 Value 的 move-to-point 影响：
        // Value 是 OneWay 绑定，被 PositionNormalized 的轮询覆盖且不通知 VM）。
        SeekBar.AddHandler(PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(SeekBar_PreviewMouseLeftButtonDown),
            handledEventsToo: true);
    }

    private void PlayerBar_Loaded(object sender, RoutedEventArgs e)
    {
        AttachHostWindowEvents();
        if (ActualWidth > 0)
            ApplyResponsiveLayout(ActualWidth);
    }

    private void PlayerBar_Unloaded(object sender, RoutedEventArgs e)
    {
        CloseVolumePopupImmediate();
        CloseOutputMenuImmediate();
        DetachHostWindowEvents();
    }

    /// <summary>三档窄窗自适应：6 枚居中传输键与右侧功能组在 600px 下严格零重叠（实现位于 PlayerBar.Layout.cs）。</summary>
    private void PlayerBar_SizeChanged(object sender, SizeChangedEventArgs e)
        => ApplyResponsiveLayout(e.NewSize.Width);

    internal bool IsVolumePopupOpen => VolumePopup.IsOpen;

    internal bool HasOpenTransientPopup => IsVolumePopupOpen || _activeOutputMenu is { IsOpen: true };

    internal void CloseTransientPopups()
    {
        CloseVolumePopupImmediate();
        CloseOutputMenuImmediate();
    }

    private void NowPlayingBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseTransientPopups();
        (Window.GetWindow(this)?.DataContext as MainViewModel)?.ToggleNowPlaying();
    }

    private void DesktopLyricsBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseTransientPopups();
        (Window.GetWindow(this)?.DataContext as MainViewModel)?.ToggleDesktopLyrics();
    }

    private void LocateCurrentTrackBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseTransientPopups();
        (Window.GetWindow(this)?.DataContext as MainViewModel)?.LocateCurrentTrack();
    }

    private void PlayQueueBtn_Click(object sender, RoutedEventArgs e)
        => CloseTransientPopups();

    private void AttachHostWindowEvents()
    {
        var window = Window.GetWindow(this);
        if (ReferenceEquals(_subscribedHostWindow, window)) return;

        DetachHostWindowEvents();
        if (window is null) return;

        _subscribedHostWindow = window;
        window.Deactivated += HostWindow_DismissVolumePopup;
        window.LocationChanged += HostWindow_DismissVolumePopup;
        window.StateChanged += HostWindow_DismissVolumePopup;
        window.PreviewKeyDown += HostWindow_PreviewKeyDown;
    }

    private void DetachHostWindowEvents()
    {
        if (_subscribedHostWindow is null) return;

        _subscribedHostWindow.Deactivated -= HostWindow_DismissVolumePopup;
        _subscribedHostWindow.LocationChanged -= HostWindow_DismissVolumePopup;
        _subscribedHostWindow.StateChanged -= HostWindow_DismissVolumePopup;
        _subscribedHostWindow.PreviewKeyDown -= HostWindow_PreviewKeyDown;
        _subscribedHostWindow = null;
    }

    private void HostWindow_DismissVolumePopup(object? sender, EventArgs e)
    {
        CloseVolumePopupImmediate();
        CloseOutputMenuImmediate();
    }

    private void HostWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !VolumePopup.IsOpen) return;

        CloseVolumePopupImmediate();
        e.Handled = true;
    }

    private void MuteButton_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!_isCompactVolumeMode || !IsLoaded) return;

        _volumePopupCloseTimer.Stop();
        VolumePopup.IsOpen = true;
    }

    private void MuteButton_MouseLeave(object sender, MouseEventArgs e)
        => ScheduleVolumePopupClose();

    private void VolumePopupRoot_MouseEnter(object sender, MouseEventArgs e)
        => _volumePopupCloseTimer.Stop();

    private void VolumePopupRoot_MouseLeave(object sender, MouseEventArgs e)
        => ScheduleVolumePopupClose();

    private void PopupVolumeSlider_DragStarted(object sender, DragStartedEventArgs e)
    {
        _isDraggingPopupVolume = true;
        _volumePopupCloseTimer.Stop();
    }

    private void PopupVolumeSlider_DragCompleted(object sender, DragCompletedEventArgs e)
        => EndPopupVolumeDrag();

    private void PopupVolumeSlider_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!PopupVolumeSlider.IsMouseCaptureWithin)
            EndPopupVolumeDrag();
    }

    private void EndPopupVolumeDrag()
    {
        _isDraggingPopupVolume = false;
        if (!MuteButton.IsMouseOver && !VolumePopupRoot.IsMouseOver)
            ScheduleVolumePopupClose();
    }

    private void ScheduleVolumePopupClose()
    {
        if (!VolumePopup.IsOpen || _isDraggingPopupVolume || PopupVolumeSlider.IsMouseCaptureWithin)
            return;

        _volumePopupCloseTimer.Stop();
        _volumePopupCloseTimer.Start();
    }

    private void VolumePopupCloseTimer_Tick(object? sender, EventArgs e)
    {
        _volumePopupCloseTimer.Stop();
        if (_isDraggingPopupVolume || PopupVolumeSlider.IsMouseCaptureWithin)
            return;

        if (!MuteButton.IsMouseOver && !VolumePopupRoot.IsMouseOver)
            VolumePopup.IsOpen = false;
    }

    private void CloseVolumePopupImmediate()
    {
        _volumePopupCloseTimer.Stop();
        _isDraggingPopupVolume = false;
        VolumePopup.IsOpen = false;
    }

    private void VolumeHover_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;

        (DataContext as PlayerViewModel)?.AdjustVolumeByStep((float)((e.Delta / 120.0) * WheelVolumeStep));
        e.Handled = true;
    }

    /// <summary>
    /// 单击跳转：从鼠标 X 坐标 / Track 宽度 计算归一化位置 [0,1]。
    /// 点击 Thumb 时不在此处理 —— 让 Thumb 自己触发 DragStarted/DragCompleted（更顺滑）。
    /// </summary>
    private void SeekBar_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 命中 Thumb 时跳过：避免单击 Thumb 也被当作"瞬移到鼠标位置"
        if (VisualTreeHelpers.FindAncestor<Thumb>(e.OriginalSource as DependencyObject) != null) return;

        if (sender is not Slider slider) return;

        // PART_Track 是 Slider ControlTemplate 中的核心轨道元素（见 Themes/Controls.xaml）
        if (slider.Template.FindName("PART_Track", slider) is not System.Windows.Controls.Primitives.Track track) return;

        var pos = e.GetPosition(track);
        var ratio = track.ActualWidth > 0 ? pos.X / track.ActualWidth : 0;
        ratio = Math.Clamp(ratio, 0, 1);

        (DataContext as PlayerViewModel)?.SeekCompletedCommand.Execute(ratio);
        e.Handled = true; // 阻止后续默认拖拽行为
    }

    // —— Thumb 拖拽：开始时让 VM 进入 IsSeeking 状态，结束时提交最终位置 ——

    private void SeekBar_DragStarted(object sender, DragStartedEventArgs e)
        => (DataContext as PlayerViewModel)?.SeekStartedCommand.Execute(null);

    private void SeekBar_DragCompleted(object sender, DragCompletedEventArgs e)
        => (DataContext as PlayerViewModel)?.SeekCompletedCommand.Execute(SeekBar.Value);

    /// <summary>点击 ⚙ 按钮打开设置对话框。</summary>
    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseVolumePopupImmediate();
        CloseOutputMenuImmediate();
        SettingsDialogLauncher.Show(Window.GetWindow(this));
    }

    /// <summary>点击 🎚 按钮打开均衡器对话框（Phase 14）。</summary>
    private void EqualizerBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseVolumePopupImmediate();
        CloseOutputMenuImmediate();
        var persistence = App.GetService<ISettingsPersistence>();
        var playbackService = App.GetService<IPlaybackService>();
        var playerViewModel = DataContext as PlayerViewModel;
        EqualizerDialog.Show(Window.GetWindow(this), persistence, playbackService, playerViewModel);
    }
}
