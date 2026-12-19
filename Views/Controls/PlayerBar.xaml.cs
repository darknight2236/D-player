using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DPlayer.Models;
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
    // 窄于该宽度时，居中的传输按钮组（272px）会与右对齐的音量/功能按钮组相撞。
    private const double WideLayoutThreshold = 810;
    private const double CollapseVolumeThreshold = 685;
    private const double WideVolumeWidth = 100;
    private const double MidVolumeWidth = 56;
    private const double WheelVolumeStep = 0.05;
    private const int VolumePopupCloseDelayMs = 180;
    // MenuPopupAnimation=Fade 下 Popup.HideWindow 约 150ms 后才触发 Closed，用于阻断同次按钮重击反弹。
    private const int OutputMenuReopenSuppressMs = 250;
    private const int OutputMenuClosedSuppressMs = 120;

    private sealed record OfflineItemTag(string Value);

    private readonly DispatcherTimer _volumePopupCloseTimer;
    private bool _isCompactVolumeMode;
    private bool _isDraggingPopupVolume;
    private Window? _subscribedHostWindow;
    private ContextMenu? _activeOutputMenu;
    private long _suppressReopenUntilTick;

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

    /// <summary>三档窄窗自适应：传输组居中固定 272px，最低 600px 宽时隐藏音量条保证零重叠。</summary>
    private void PlayerBar_SizeChanged(object sender, SizeChangedEventArgs e)
        => ApplyResponsiveLayout(e.NewSize.Width);

    private void ApplyResponsiveLayout(double width)
    {
        _isCompactVolumeMode = width < CollapseVolumeThreshold;
        if (!_isCompactVolumeMode)
            CloseVolumePopupImmediate();

        if (width >= WideLayoutThreshold)
        {
            VolumeSlider.Visibility = Visibility.Visible;
            VolumeSlider.Width = WideVolumeWidth;
            var wideGap = new Thickness(8, 0, 0, 0);
            OutputDeviceButton.Margin = wideGap;
            EqualizerButton.Margin = wideGap;
            SettingsButton.Margin = wideGap;
            return;
        }

        var compactGap = new Thickness(2, 0, 0, 0);
        OutputDeviceButton.Margin = compactGap;
        EqualizerButton.Margin = compactGap;
        SettingsButton.Margin = compactGap;

        if (width >= CollapseVolumeThreshold)
        {
            VolumeSlider.Visibility = Visibility.Visible;
            VolumeSlider.Width = MidVolumeWidth;
        }
        else
        {
            VolumeSlider.Visibility = Visibility.Collapsed;
        }
    }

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

    private void CloseOutputMenuImmediate()
    {
        var menu = _activeOutputMenu;
        _activeOutputMenu = null;
        _suppressReopenUntilTick = 0;
        if (menu is { IsOpen: true })
            menu.IsOpen = false;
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

    private bool IsOutputMenuReopenSuppressed => Environment.TickCount64 < _suppressReopenUntilTick;

    private bool TryCloseActiveOutputMenu()
    {
        if (_activeOutputMenu is not { } activeMenu)
            return false;
        _activeOutputMenu = null;
        _suppressReopenUntilTick = Environment.TickCount64 + OutputMenuReopenSuppressMs;
        if (activeMenu.IsOpen)
            activeMenu.IsOpen = false;
        return true;
    }

    private void OutputDeviceBtn_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (TryCloseActiveOutputMenu() || IsOutputMenuReopenSuppressed)
            e.Handled = true;
    }

    /// <summary>点击输出设备按钮，向上展开深色保持展开式切换菜单；再次点击可主动收起。</summary>
    private void OutputDeviceBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseVolumePopupImmediate();
        if (TryCloseActiveOutputMenu() || IsOutputMenuReopenSuppressed || DataContext is not PlayerViewModel vm)
            return;

        var menu = new ContextMenu
        {
            Style = (Style)FindResource("OutputDeviceContextMenuStyle"),
            PlacementTarget = OutputDeviceButton,
            Placement = PlacementMode.Top
        };
        _activeOutputMenu = menu;
        var closedExplicitly = false;
        menu.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            closedExplicitly = true;
            if (ReferenceEquals(_activeOutputMenu, menu))
                _activeOutputMenu = null;
            _suppressReopenUntilTick = 0;
        };
        menu.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_activeOutputMenu, menu))
                return;
            _activeOutputMenu = null;
            if (!closedExplicitly && OutputDeviceButton.IsMouseOver)
                _suppressReopenUntilTick = Math.Max(_suppressReopenUntilTick, Environment.TickCount64 + OutputMenuClosedSuppressMs);
        };

        var sharedModeItem = new MenuItem { Header = "WASAPI 共享模式", IsChecked = vm.OutputMode == AudioOutputMode.WasapiShared };
        var exclusiveModeItem = new MenuItem { Header = "WASAPI 独占模式", IsChecked = vm.OutputMode == AudioOutputMode.WasapiExclusive };
        var asioModeItem = new MenuItem { Header = "ASIO 模式", IsChecked = vm.OutputMode == AudioOutputMode.Asio };
        sharedModeItem.Click += (_, _) => SelectOutputModeFromMenuAsync(menu, vm, AudioOutputMode.WasapiShared, sharedModeItem, exclusiveModeItem, asioModeItem);
        exclusiveModeItem.Click += (_, _) => SelectOutputModeFromMenuAsync(menu, vm, AudioOutputMode.WasapiExclusive, sharedModeItem, exclusiveModeItem, asioModeItem);
        asioModeItem.Click += (_, _) => SelectOutputModeFromMenuAsync(menu, vm, AudioOutputMode.Asio, sharedModeItem, exclusiveModeItem, asioModeItem);

        menu.Items.Add(sharedModeItem);
        menu.Items.Add(exclusiveModeItem);
        menu.Items.Add(asioModeItem);
        menu.Items.Add(new Separator { Style = (Style)FindResource("OutputDeviceMenuSeparatorStyle") });

        RebuildOutputDeviceSection(menu, vm);
        menu.IsOpen = true;
    }

    private void RebuildOutputDeviceSection(ContextMenu menu, PlayerViewModel vm)
    {
        while (menu.Items.Count > 4)
            menu.Items.RemoveAt(4);

        if (vm.IsAsioMode)
            PopulateAsioDriversMenu(menu, vm);
        else
            PopulateWasapiDevicesMenu(menu, vm);
    }

    private void PopulateWasapiDevicesMenu(ContextMenu menu, PlayerViewModel vm)
    {
        var defaultItem = new MenuItem
        {
            Header = "系统默认输出",
            Tag = string.Empty,
            IsChecked = vm.SelectedDeviceId is null
        };
        defaultItem.Click += (_, _) => SelectOutputDeviceFromMenuAsync(menu, vm, null, null);
        menu.Items.Add(defaultItem);

        menu.Items.Add(new Separator { Style = (Style)FindResource("OutputDeviceMenuSeparatorStyle") });

        var devices = vm.GetAvailableOutputDevices();
        var hasSelectedOnline = false;
        foreach (var device in devices)
        {
            var isSelected = vm.SelectedDeviceId is not null &&
                string.Equals(vm.SelectedDeviceId, device.Id, StringComparison.OrdinalIgnoreCase);
            if (isSelected)
                hasSelectedOnline = true;

            var deviceId = device.Id;
            var deviceName = device.Name;
            var item = new MenuItem
            {
                Header = device.IsDefault ? CreateTaggedMenuHeader(deviceName, "（系统默认）") : deviceName,
                Tag = deviceId,
                IsChecked = isSelected
            };
            item.Click += (_, _) => SelectOutputDeviceFromMenuAsync(menu, vm, deviceId, deviceName);
            menu.Items.Add(item);
        }

        if (vm.SelectedDeviceId is not null && !hasSelectedOnline)
        {
            var selectedId = vm.SelectedDeviceId;
            var selectedName = vm.SelectedDeviceName;
            var offlineItem = new MenuItem
            {
                Header = CreateTaggedMenuHeader(selectedName ?? "已选设备", "（未连接）"),
                Tag = new OfflineItemTag(selectedId),
                IsChecked = true
            };
            offlineItem.Click += (_, _) => SelectOutputDeviceFromMenuAsync(menu, vm, selectedId, selectedName);
            menu.Items.Add(offlineItem);
        }

        if (devices.Count == 0 && vm.SelectedDeviceId is null)
            menu.Items.Add(new MenuItem { IsEnabled = false, Header = "未检测到可用音频输出设备" });
    }

    private void PopulateAsioDriversMenu(ContextMenu menu, PlayerViewModel vm)
    {
        var drivers = vm.GetAvailableAsioDrivers();
        var hasSelectedInstalled = false;

        foreach (var driver in drivers)
        {
            var isSelected = vm.SelectedAsioDriver is not null &&
                string.Equals(vm.SelectedAsioDriver, driver, StringComparison.OrdinalIgnoreCase);
            if (isSelected)
                hasSelectedInstalled = true;

            var driverName = driver;
            var item = new MenuItem
            {
                Header = driverName,
                Tag = driverName,
                IsChecked = isSelected
            };
            item.Click += (_, _) => SelectAsioDriverFromMenuAsync(menu, vm, driverName);
            menu.Items.Add(item);
        }

        if (vm.SelectedAsioDriver is not null && !hasSelectedInstalled)
        {
            var missingDriver = vm.SelectedAsioDriver;
            var missingItem = new MenuItem
            {
                Header = CreateTaggedMenuHeader(missingDriver, "（未安装）"),
                Tag = new OfflineItemTag(missingDriver),
                IsChecked = true
            };
            missingItem.Click += (_, _) => SelectAsioDriverFromMenuAsync(menu, vm, missingDriver);
            menu.Items.Add(missingItem);
        }

        if (drivers.Count == 0 && vm.SelectedAsioDriver is null)
            menu.Items.Add(new MenuItem { IsEnabled = false, Header = "未检测到已安装的 ASIO 驱动" });
    }

    private void UpdateDeviceSectionChecks(ContextMenu menu, PlayerViewModel vm)
    {
        List<MenuItem>? staleOfflineItems = null;
        for (var i = 4; i < menu.Items.Count; i++)
        {
            if (menu.Items[i] is not MenuItem item || !item.IsEnabled)
                continue;

            bool shouldCheck = vm.IsAsioMode
                ? item.Tag switch
                {
                    string driver => vm.SelectedAsioDriver is not null &&
                                     string.Equals(vm.SelectedAsioDriver, driver, StringComparison.OrdinalIgnoreCase),
                    OfflineItemTag offline => vm.SelectedAsioDriver is not null &&
                                              string.Equals(vm.SelectedAsioDriver, offline.Value, StringComparison.OrdinalIgnoreCase),
                    _ => false
                }
                : item.Tag switch
                {
                    string id when id.Length == 0 => vm.SelectedDeviceId is null,
                    string id => vm.SelectedDeviceId is not null &&
                                 string.Equals(vm.SelectedDeviceId, id, StringComparison.OrdinalIgnoreCase),
                    OfflineItemTag offline => vm.SelectedDeviceId is not null &&
                                              string.Equals(vm.SelectedDeviceId, offline.Value, StringComparison.OrdinalIgnoreCase),
                    _ => false
                };

            item.IsChecked = shouldCheck;
            if (item.Tag is OfflineItemTag && !shouldCheck)
                (staleOfflineItems ??= new List<MenuItem>(1)).Add(item);
        }

        if (staleOfflineItems is not null)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!menu.IsOpen) return;
                foreach (var stale in staleOfflineItems)
                {
                    if (!stale.IsChecked)
                        menu.Items.Remove(stale);
                }

                // 若移除失效离线项后下方无任何在线设备/驱动，补回空列表提示。
                var hasRemainingTarget = menu.Items.Count > (vm.IsAsioMode ? 4 : 6);
                if (!hasRemainingTarget &&
                    ((vm.IsAsioMode && vm.SelectedAsioDriver is null) || (!vm.IsAsioMode && vm.SelectedDeviceId is null)))
                {
                    RebuildOutputDeviceSection(menu, vm);
                }
            }));
        }
    }

    private StackPanel CreateTaggedMenuHeader(string name, string suffix)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = suffix, Foreground = (Brush)FindResource("ForegroundSecondary"), VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private async void SelectOutputDeviceFromMenuAsync(
        ContextMenu menu, PlayerViewModel vm, string? deviceId, string? deviceName)
    {
        try
        {
            var switchTask = vm.SelectOutputDeviceAsync(deviceId, deviceName);
            UpdateDeviceSectionChecks(menu, vm);
            await switchTask;
        }
        catch (Exception ex) { ShowMenuSwitchError(menu, "切换输出设备失败", ex); }
    }

    private async void SelectAsioDriverFromMenuAsync(
        ContextMenu menu, PlayerViewModel vm, string? driverName)
    {
        try
        {
            var switchTask = vm.SelectAsioDriverAsync(driverName);
            UpdateDeviceSectionChecks(menu, vm);
            await switchTask;
        }
        catch (Exception ex) { ShowMenuSwitchError(menu, "切换 ASIO 驱动失败", ex); }
    }

    private async void SelectOutputModeFromMenuAsync(
        ContextMenu menu, PlayerViewModel vm, AudioOutputMode mode,
        MenuItem sharedModeItem, MenuItem exclusiveModeItem, MenuItem asioModeItem)
    {
        try
        {
            var previousMode = vm.OutputMode;
            var previousAsioDriver = vm.SelectedAsioDriver;
            var switchTask = vm.SelectOutputModeAsync(mode);
            sharedModeItem.IsChecked = vm.OutputMode == AudioOutputMode.WasapiShared;
            exclusiveModeItem.IsChecked = vm.OutputMode == AudioOutputMode.WasapiExclusive;
            asioModeItem.IsChecked = vm.OutputMode == AudioOutputMode.Asio;
            if (previousMode != vm.OutputMode ||
                !string.Equals(previousAsioDriver, vm.SelectedAsioDriver, StringComparison.Ordinal))
            {
                RebuildOutputDeviceSection(menu, vm);
            }

            await switchTask;
        }
        catch (Exception ex) { ShowMenuSwitchError(menu, "切换输出模式失败", ex); }
    }

    private void ShowMenuSwitchError(ContextMenu menu, string action, Exception ex)
    {
        if (ReferenceEquals(_activeOutputMenu, menu))
            _activeOutputMenu = null;
        _suppressReopenUntilTick = 0;
        menu.IsOpen = false;
        var owner = Window.GetWindow(this);
        if (owner is { IsLoaded: true } || owner is null)
            ConfirmDialog.ShowError(owner, "错误", $"{action}：{ex.Message}");
        else
            System.Diagnostics.Trace.TraceError(ex.ToString());
    }

    /// <summary>点击 ⚙ 按钮打开设置对话框。</summary>
    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseVolumePopupImmediate();
        CloseOutputMenuImmediate();
        var persistence = App.GetService<ISettingsPersistence>();
        var playbackService = App.GetService<IPlaybackService>();
        var fileDialog = App.GetService<IFileDialogService>();
        var playerViewModel = DataContext as PlayerViewModel;
        if (SettingsDialog.Show(
                Window.GetWindow(this), persistence, playbackService,
                playerViewModel, fileDialog))
        {
            // 只有库根目录真的变了才重扫；频谱/音量保存不应触发整库刷新
            if (Window.GetWindow(this)?.DataContext is MainViewModel main)
                _ = main.Library.RefreshIfRootsChangedAsync();
        }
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
