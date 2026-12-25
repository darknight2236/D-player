using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using DPlayer.Models;
using DPlayer.ViewModels;
using DPlayer.Views.Dialogs;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlayerBar 输出模式/设备/ASIO 驱动命令式 ContextMenu 构建与原地刷新逻辑，
/// 与 SettingsDialog 共享 AudioOutputDraftController 的标签与模式选项定义。
/// </summary>
public partial class PlayerBar
{
    // MenuPopupAnimation=Fade 下 Popup.HideWindow 约 150ms 后才触发 Closed，用于阻断同次按钮重击反弹。
    private const int OutputMenuReopenSuppressMs = 250;
    private const int OutputMenuClosedSuppressMs = 120;

    private static readonly int OutputMenuHeaderItemCount =
        AudioOutputDraftController.ModeOptions.Count + 1;

    private sealed record OfflineItemTag(string Value);

    private ContextMenu? _activeOutputMenu;
    private long _suppressReopenUntilTick;

    private bool IsOutputMenuReopenSuppressed => Environment.TickCount64 < _suppressReopenUntilTick;

    private void CloseOutputMenuImmediate()
    {
        var menu = _activeOutputMenu;
        _activeOutputMenu = null;
        _suppressReopenUntilTick = 0;
        if (menu is { IsOpen: true })
            menu.IsOpen = false;
    }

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
            PlacementTarget = OutputDeviceButton,
            Placement = PlacementMode.Top
        };
        menu.SetResourceReference(StyleProperty, "OutputDeviceContextMenuStyle");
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

        var modeItems = new List<(AudioOutputMode Mode, MenuItem Item)>(AudioOutputDraftController.ModeOptions.Count);
        foreach (var option in AudioOutputDraftController.ModeOptions)
        {
            var mode = option.Mode;
            var modeItem = new MenuItem
            {
                Header = AudioOutputDraftController.FormatModeDisplayName(mode),
                IsChecked = vm.OutputMode == mode
            };
            modeItem.Click += (_, _) => SelectOutputModeFromMenuAsync(menu, vm, mode, modeItems);
            modeItems.Add((mode, modeItem));
            menu.Items.Add(modeItem);
        }
        var headerSeparator = new Separator();
        headerSeparator.SetResourceReference(StyleProperty, "OutputDeviceMenuSeparatorStyle");
        menu.Items.Add(headerSeparator);

        RebuildOutputDeviceSection(menu, vm);
        menu.IsOpen = true;
    }

    private void RebuildOutputDeviceSection(ContextMenu menu, PlayerViewModel vm)
    {
        while (menu.Items.Count > OutputMenuHeaderItemCount)
            menu.Items.RemoveAt(OutputMenuHeaderItemCount);

        if (vm.IsAsioMode)
            PopulateAsioDriversMenu(menu, vm);
        else
            PopulateWasapiDevicesMenu(menu, vm);
    }

    private void PopulateWasapiDevicesMenu(ContextMenu menu, PlayerViewModel vm)
    {
        var defaultItem = new MenuItem
        {
            Header = AudioOutputDraftController.DefaultOutputLabel,
            Tag = string.Empty,
            IsChecked = vm.SelectedDeviceId is null
        };
        defaultItem.Click += (_, _) => SelectOutputDeviceFromMenuAsync(menu, vm, null, null);
        menu.Items.Add(defaultItem);

        var deviceSeparator = new Separator();
        deviceSeparator.SetResourceReference(StyleProperty, "OutputDeviceMenuSeparatorStyle");
        menu.Items.Add(deviceSeparator);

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
            var label = AudioOutputDraftController.FormatWasapiDeviceLabel(deviceName, device.IsDefault);
            var item = new MenuItem
            {
                Header = device.IsDefault
                    ? CreateSuffixedMenuHeader(label, AudioOutputDraftController.DefaultDeviceSuffix)
                    : label,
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
                Header = CreateSuffixedMenuHeader(
                    AudioOutputDraftController.FormatOfflineWasapiDeviceLabel(selectedName),
                    AudioOutputDraftController.OfflineDeviceSuffix),
                Tag = new OfflineItemTag(selectedId),
                IsChecked = true
            };
            offlineItem.Click += (_, _) => SelectOutputDeviceFromMenuAsync(menu, vm, selectedId, selectedName);
            menu.Items.Add(offlineItem);
        }

        if (devices.Count == 0 && vm.SelectedDeviceId is null)
            menu.Items.Add(new MenuItem { IsEnabled = false, Header = AudioOutputDraftController.EmptyWasapiDevicesLabel });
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
                Header = CreateSuffixedMenuHeader(
                    AudioOutputDraftController.FormatMissingAsioDriverLabel(missingDriver),
                    AudioOutputDraftController.MissingAsioDriverSuffix),
                Tag = new OfflineItemTag(missingDriver),
                IsChecked = true
            };
            missingItem.Click += (_, _) => SelectAsioDriverFromMenuAsync(menu, vm, missingDriver);
            menu.Items.Add(missingItem);
        }

        if (drivers.Count == 0 && vm.SelectedAsioDriver is null)
            menu.Items.Add(new MenuItem { IsEnabled = false, Header = AudioOutputDraftController.EmptyAsioPlaceholderLabel });
    }

    private void UpdateDeviceSectionChecks(ContextMenu menu, PlayerViewModel vm)
    {
        List<MenuItem>? staleOfflineItems = null;
        for (var i = OutputMenuHeaderItemCount; i < menu.Items.Count; i++)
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
                var minExpectedCount = vm.IsAsioMode ? OutputMenuHeaderItemCount : OutputMenuHeaderItemCount + 2;
                var hasRemainingTarget = menu.Items.Count > minExpectedCount;
                if (!hasRemainingTarget &&
                    ((vm.IsAsioMode && vm.SelectedAsioDriver is null) || (!vm.IsAsioMode && vm.SelectedDeviceId is null)))
                {
                    RebuildOutputDeviceSection(menu, vm);
                }
            }));
        }
    }

    private object CreateSuffixedMenuHeader(string formattedLabel, string suffix)
    {
        if (!formattedLabel.EndsWith(suffix, StringComparison.Ordinal))
            return formattedLabel;

        var baseName = formattedLabel[..^suffix.Length];
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock { Text = baseName, VerticalAlignment = VerticalAlignment.Center });
        var suffixText = new TextBlock
        {
            Text = suffix,
            VerticalAlignment = VerticalAlignment.Center
        };
        suffixText.SetResourceReference(TextBlock.ForegroundProperty, "ForegroundSecondary");
        panel.Children.Add(suffixText);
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
        IReadOnlyList<(AudioOutputMode Mode, MenuItem Item)> modeItems)
    {
        try
        {
            var previousMode = vm.OutputMode;
            var previousAsioDriver = vm.SelectedAsioDriver;
            var switchTask = vm.SelectOutputModeAsync(mode);
            foreach (var (itemMode, item) in modeItems)
                item.IsChecked = vm.OutputMode == itemMode;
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
}
