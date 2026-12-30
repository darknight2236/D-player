using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using DPlayer.Models;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using DPlayer.ViewModels;
using DPlayer.Views.Dialogs;
using DPlayer;

namespace DPlayer.Views.Controls;

/// <summary>
/// 播放队列 UserControl 的 code-behind。
///
/// 职责：
///   1) 双击 ListBox 项 → PlayTrackAtCommand(index)
///   2) Delete 键 → 确认后 RemoveTrackCommand(SelectedIndex)
///   3) × 按钮 → 确认后 RemoveTrackCommand(对应行 index)
///   4) 清空按钮 → 确认后 ClearQueueCommand
///   5) 监听 VM.CurrentIndex 变化，刷新行首 ▶ 标记与文字颜色
/// </summary>
public partial class PlaylistView : UserControl
{
    private enum ToolbarLayoutMode
    {
        Unknown,
        Expanded,
        CompactSingleRow,
        CompactWrapped
    }

    private const double MinExpandedToolbarThreshold = 456.0;
    private const double MinSmartExpandedToolbarThreshold = 96.0;
    private const double CompactButtonSize = 28.0;
    private const double ExpandedIconSize = 12.0;
    private const double CompactIconSize = 14.0;
    private const double CompactSingleRowThreshold = 156.0; // 5 * 28 + 4 * 4

    private readonly MarqueeDragSelector _dragSelector;
    private PlaylistViewModel? _vm;

    /// <summary>首次可见完整态测算出的单行展开阈值（缓存后不再受收缩态影响）。</summary>
    private double _expandedActionsRequiredWidth;
    private double _expandedSmartActionsRequiredWidth;

    private ToolbarLayoutMode _toolbarLayoutMode;
    private bool _queueGeneratorHooked;
    private bool _indicatorRefreshQueued;

    public PlaylistView()
    {
        InitializeComponent();
        _dragSelector = new MarqueeDragSelector(
            QueueList,
            () => _vm?.DisplayTracks.Count ?? 0,
            i => _vm!.DisplayTracks[i],
            ResolveQueueRowIndex,
            CanStartMarqueeDrag);

        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) => _dragSelector.Cancel();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                ScheduleRefreshCurrentIndicator();
                RefreshSortIndicators();
            }
            else
            {
                _dragSelector.Cancel();
            }
        };
        Loaded += (_, _) =>
        {
            if (!_queueGeneratorHooked)
            {
                _queueGeneratorHooked = true;
                QueueList.ItemContainerGenerator.StatusChanged += (_, _) =>
                {
                    if (QueueList.ItemContainerGenerator.Status == System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
                        ScheduleRefreshCurrentIndicator();
                };
            }
            if (ToolbarActionsPanel.ActualWidth > 0)
                ApplyToolbarResponsiveLayout(ToolbarActionsPanel.ActualWidth);
            UpdateFilterResponsiveLayout(forceAnimate: false);
            RefreshSortIndicators();
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _dragSelector.Cancel();

        // 取消旧订阅
        if (_vm != null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.DisplayTracks.CollectionChanged -= OnQueueChanged;
        }

        _vm = e.NewValue as PlaylistViewModel;

        if (_vm != null)
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.DisplayTracks.CollectionChanged += OnQueueChanged;
            _toolbarLayoutMode = ToolbarLayoutMode.Unknown;
            _hasComputedFilterMode = false;
            // 初次绑定时合并刷新一次
            ScheduleRefreshCurrentIndicator();
            ScheduleToolbarResponsiveRefresh();
            RefreshSortIndicators();
        }
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaylistViewModel.CurrentIndex) ||
            e.PropertyName == nameof(PlaylistViewModel.IsActivePlaylist) ||
            e.PropertyName == nameof(PlaylistViewModel.IsCurrentTrackHighlighted))
            ScheduleRefreshCurrentIndicator();
        else if (e.PropertyName is nameof(PlaylistViewModel.HasSourceFolder) or nameof(PlaylistViewModel.IsSmartPlaylist))
        {
            _toolbarLayoutMode = ToolbarLayoutMode.Unknown;
            ScheduleToolbarResponsiveRefresh();
        }
        else if (e.PropertyName is nameof(PlaylistViewModel.SortColumn) or nameof(PlaylistViewModel.SortDirection))
        {
            RefreshSortIndicators();
        }
        else if (e.PropertyName is nameof(PlaylistViewModel.IsFilterBoxExpanded) or nameof(PlaylistViewModel.IsFilterActive))
        {
            UpdateFilterResponsiveLayout(forceAnimate: false);
        }
    }

    private void ToolbarActionsPanel_SizeChanged(object sender, SizeChangedEventArgs e)
        => ApplyToolbarResponsiveLayout(e.NewSize.Width);

    private void ScheduleToolbarResponsiveRefresh()
        => Dispatcher.BeginInvoke(
            new System.Action(() =>
            {
                ApplyToolbarResponsiveLayout(ToolbarActionsPanel.ActualWidth);
                UpdateFilterResponsiveLayout(forceAnimate: false);
            }),
            System.Windows.Threading.DispatcherPriority.Loaded);

    private (Button Button, Path Icon, TextBlock Label)[] GetToolbarItems() =>
        _vm?.IsSmartPlaylist == true
            ? [(ExportListButton, ExportListIcon, ExportListText)]
            :
            [
                (AddTrackButton, AddTrackIcon, AddTrackText),
                (ImportFolderButton, ImportFolderIcon, ImportFolderText),
                (ImportListButton, ImportListIcon, ImportListText),
                (ExportListButton, ExportListIcon, ExportListText),
                (ClearQueueButton, ClearQueueIcon, ClearQueueText),
            ];

    private double GetExpandedToolbarThreshold(bool isSmart, (Button Button, Path Icon, TextBlock Label)[] items)
    {
        ref double cached = ref (isSmart ? ref _expandedSmartActionsRequiredWidth : ref _expandedActionsRequiredWidth);
        if (cached > 0) return cached;

        // 初次测算时显式还原按钮展开属性再测量，防止此前窄窗收缩态影响缓存阈值，避免临界点展开/收起抖动。
        double totalWidth = 0;
        var infiniteSize = new Size(double.PositiveInfinity, double.PositiveInfinity);
        for (int i = 0; i < items.Length; i++)
        {
            var (button, icon, label) = items[i];
            button.Width = double.NaN;
            button.Padding = new Thickness(12, 0, 12, 0);
            button.Margin = i == items.Length - 1 ? new Thickness(0) : new Thickness(0, 0, 8, 0);
            icon.Width = ExpandedIconSize;
            icon.Height = ExpandedIconSize;
            label.Visibility = Visibility.Visible;
            button.ApplyTemplate();
            button.Measure(infiniteSize);
            totalWidth += button.DesiredSize.Width;
        }

        double minThreshold = isSmart ? MinSmartExpandedToolbarThreshold : MinExpandedToolbarThreshold;
        cached = System.Math.Max(minThreshold, System.Math.Ceiling(totalWidth) + 2.0);
        return cached;
    }

    private void ApplyToolbarResponsiveLayout(double availableWidth)
    {
        if (availableWidth <= 0) return;

        bool isSmart = _vm?.IsSmartPlaylist == true;
        var items = GetToolbarItems();
        double expandedThreshold = GetExpandedToolbarThreshold(isSmart, items);
        double compactThreshold = isSmart ? CompactButtonSize : CompactSingleRowThreshold;

        var targetMode = availableWidth >= expandedThreshold
            ? ToolbarLayoutMode.Expanded
            : availableWidth >= compactThreshold
                ? ToolbarLayoutMode.CompactSingleRow
                : ToolbarLayoutMode.CompactWrapped;

        if (targetMode == _toolbarLayoutMode) return;
        _toolbarLayoutMode = targetMode;

        ToolbarActionsPanel.Margin = targetMode == ToolbarLayoutMode.CompactWrapped
            ? new Thickness(0, 0, 0, -4)
            : new Thickness(0);

        bool expanded = targetMode == ToolbarLayoutMode.Expanded;
        double buttonWidth = expanded ? double.NaN : CompactButtonSize;
        var padding = expanded ? new Thickness(12, 0, 12, 0) : new Thickness(0);
        double iconSize = expanded ? ExpandedIconSize : CompactIconSize;
        var labelVisibility = expanded ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < items.Length; i++)
        {
            var (button, icon, label) = items[i];
            bool isLast = i == items.Length - 1;

            button.Width = buttonWidth;
            button.Padding = padding;
            button.Margin = targetMode switch
            {
                ToolbarLayoutMode.Expanded => isLast ? new Thickness(0) : new Thickness(0, 0, 8, 0),
                ToolbarLayoutMode.CompactSingleRow => isLast ? new Thickness(0) : new Thickness(0, 0, 4, 0),
                _ => new Thickness(0, 0, 4, 4)
            };

            icon.Width = iconSize;
            icon.Height = iconSize;
            label.Visibility = labelVisibility;
        }
    }

    private void OnQueueChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        => ScheduleRefreshCurrentIndicator();

    private void ScheduleRefreshCurrentIndicator()
    {
        if (_vm == null || !IsVisible || _indicatorRefreshQueued) return;
        _indicatorRefreshQueued = true;
        Dispatcher.BeginInvoke(new Action(RefreshCurrentIndicator), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void RefreshCurrentIndicator()
    {
        _indicatorRefreshQueued = false;
        if (_vm == null || !IsVisible) return;

        int displayCurrentIndex = _vm.MapQueueIndexToDisplayIndex(_vm.CurrentIndex);
        for (int i = 0; i < QueueList.Items.Count; i++)
        {
            if (QueueList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem container) continue;
            var marker = VisualTreeHelpers.FindChildByName<Path>(container, "PART_Marker");
            var title = VisualTreeHelpers.FindChildByName<TextBlock>(container, "PART_Title");
            if (marker == null || title == null) continue;

            bool isCurrent = _vm.IsCurrentTrackHighlighted && displayCurrentIndex >= 0 && (i == displayCurrentIndex);
            marker.Visibility = isCurrent ? Visibility.Visible : Visibility.Collapsed;
            title.SetResourceReference(TextBlock.ForegroundProperty, isCurrent ? "AccentPrimary" : "ForegroundPrimary");
            container.Tag = isCurrent ? "Playing" : null;
        }
    }

    private int? ResolveQueueRowIndex(object? item)
    {
        if (_vm is null || item is null) return null;
        var tracks = _vm.DisplayTracks;
        for (var i = 0; i < tracks.Count; i++)
        {
            if (ReferenceEquals(tracks[i], item))
                return i;
        }
        return null;
    }

    private bool CanStartMarqueeDrag(MouseButtonEventArgs e, ListBoxItem? item)
    {
        if (_vm is null) return false;
        var source = e.OriginalSource as DependencyObject;
        if (IsInsideHeaderRow(source))
        {
            // 点表头排序列时保持排序；点表头空白处且无修饰键时顺手反选
            var isSortColumn = IsInsideSortHeader(source);
            if (!isSortColumn && (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) == 0)
                QueueList.UnselectAll();
            return false;
        }

        // 无修饰键按在已选中曲目行上 → 礼让给 PlaylistView.DragDrop 触发拖拽重排；
        // 未选中行、空白处或 Ctrl 增量 → 走 MarqueeDragSelector 框选与空白反选。
        var hasModifier = (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
        if (item is { IsSelected: true } && !hasModifier)
            return false;

        return true;
    }

    private bool IsInsideHeaderRow(DependencyObject? source)
    {
        for (var cur = source; cur is not null && !ReferenceEquals(cur, QueueList);)
        {
            if (cur is FrameworkElement { Name: "PART_HeaderRow" })
                return true;

            cur = cur is Visual ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void Root_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (QueueList.SelectedItems.Count == 0) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;

        var source = e.OriginalSource as DependencyObject;
        // QueueList 内部空白由 MarqueeDragSelector 接管；工具栏按钮与滚动条不触发反选
        if (source is not null && (
                VisualTreeHelpers.FindAncestor<ButtonBase>(source) is not null ||
                VisualTreeHelpers.FindAncestor<ScrollBar>(source) is not null ||
                ReferenceEquals(source, QueueList) ||
                (source is Visual v && v.IsDescendantOf(QueueList))))
            return;

        QueueList.UnselectAll();
    }

    private bool IsInsideSortHeader(DependencyObject? source)
    {
        for (var cur = source; cur is not null && !ReferenceEquals(cur, QueueList);)
        {
            if (cur is FrameworkElement { Name: "PART_HeaderRow" })
                return false;
            if (cur is FrameworkElement { Tag: string })
                return true;

            cur = cur is Visual ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void RefreshSortIndicators()
    {
        if (QueueList.Template?.FindName("PART_HeaderRow", QueueList) is not Border headerRow
            || headerRow.Child is not Grid headerGrid)
            return;

        var activeColumn = _vm?.SortColumn;
        var activeGlyph = _vm?.SortDirection == System.ComponentModel.ListSortDirection.Descending ? "▼" : "▲";

        foreach (UIElement child in headerGrid.Children)
        {
            if (child is not Border { Tag: string column, Child: StackPanel { Children.Count: >= 2 } stack }) continue;
            bool isActive = string.Equals(activeColumn, column, StringComparison.Ordinal);

            if (stack.Children[0] is TextBlock label)
                label.SetResourceReference(TextBlock.ForegroundProperty, isActive ? "AccentPrimary" : "ForegroundSecondary");

            if (stack.Children[1] is TextBlock indicator)
            {
                indicator.Text = isActive ? activeGlyph : string.Empty;
                indicator.Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }

    /// <summary>表头点击 → 按列排序（普通歌单升/降序切换，智能歌单升序 → 降序 → 恢复规则默认）。</summary>
    private void Header_Click(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null) return;
        if (sender is FrameworkElement fe && fe.Tag is string column)
        {
            _vm.SortBy(column);
            e.Handled = true;
        }
    }

    private void EditSmartRuleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not { IsSmartPlaylist: true, SmartRule: { } currentRule }) return;

        var result = NewPlaylistDialog.ShowEdit(Window.GetWindow(this), _vm.Name, currentRule);
        if (result?.SmartRule is { } newRule)
            App.GetService<PlaylistsViewModel>().UpdateSmartPlaylist(_vm, result.Name, newRule);
    }

    // —— 事件转发 ——

    /// <summary>
    /// 双击列表项 → 通过 PlaylistsViewModel 路由播放 ——
    /// 若双击的歌单不是 CurrentPlaylistId, 容器先切 CurrentPlaylistId(▶ 标记跨歌单移动),
    /// 然后让目标 PlaylistViewModel 跑 PlayTrackAtCommand。空白区双击不触发。
    /// </summary>
    private void QueueList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm == null) return;
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item == null) return;

        int displayIndex = QueueList.ItemContainerGenerator.IndexFromContainer(item);
        int queueIndex = _vm.MapDisplayIndexToQueueIndex(displayIndex);
        if (queueIndex < 0) return;

        var playlistsVm = App.GetService<PlaylistsViewModel>();
        // fire-and-forget: PlaylistsViewModel.HandleDoubleClickPlay 内部 await PlayTrackAtCommand.ExecuteAsync,
        // 此处与 Phase 5 PlayTrackAtCommand.Execute(index) 行为对称(fire-and-forget UI 事件)。
        _ = playlistsVm.HandleDoubleClickPlay(_vm, queueIndex);
        e.Handled = true;
    }

    /// <summary>Delete 键 → 确认后删除选中项。</summary>
    private void QueueList_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm == null || _vm.IsSmartPlaylist) return;
        if (e.Key != Key.Delete) return;
        int queueIndex = _vm.MapDisplayIndexToQueueIndex(QueueList.SelectedIndex);
        if (queueIndex < 0 || queueIndex >= _vm.Queue.Count) return;

        var track = _vm.Queue[queueIndex];
        if (!ConfirmDialog.Show(Window.GetWindow(this), "移除曲目", $"确定从歌单中移除「{track.Title}」吗？")) return;

        _vm.RemoveTrackCommand.Execute(queueIndex);
        e.Handled = true;
    }

    /// <summary>× 按钮 → 确认后通过容器下标映射真实队列下标再删除，避免重复曲目误删首项。</summary>
    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm == null || _vm.IsSmartPlaylist) return;
        if (sender is not Button btn) return;
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(btn);
        if (item is null) return;

        int queueIndex = _vm.MapDisplayIndexToQueueIndex(QueueList.ItemContainerGenerator.IndexFromContainer(item));
        if (queueIndex < 0 || queueIndex >= _vm.Queue.Count) return;

        var track = _vm.Queue[queueIndex];
        if (!ConfirmDialog.Show(Window.GetWindow(this), "移除曲目", $"确定从歌单中移除「{track.Title}」吗？")) return;

        _vm.RemoveTrackCommand.Execute(queueIndex);
        e.Handled = true;
    }

    /// <summary>清空按钮 → 确认后清空当前歌单队列。</summary>
    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm == null || _vm.IsSmartPlaylist) return;
        if (_vm.Queue.Count == 0) return;

        if (!ConfirmDialog.Show(Window.GetWindow(this), "清空歌单",
                $"确定清空歌单「{_vm.Name}」吗？此操作不可撤销。")) return;

        _vm.ClearQueueCommand.Execute(null);
    }

    /// <summary>导入播放列表文件 → 追加到当前歌单（歌单级语义，Phase 18）。</summary>
    private async void ImportListButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null || _vm.IsSmartPlaylist) return;
        await PlaylistImportUi.RunDialogAsync(_vm.ImportPlaylistFileAsync, Window.GetWindow(this));
    }

    /// <summary>导出当前歌单为 .m3u8。空队列静默返回（与清空按钮同处理方式）。</summary>
    private async void ExportListButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        if (_vm.Queue.Count == 0) return;

        try
        {
            var error = await _vm.ExportPlaylistFileAsync();
            if (error is not null)
                ConfirmDialog.ShowError(Window.GetWindow(this), "导出播放列表", error);
        }
        catch (Exception ex)
        {
            // VM 已经捕获了服务异常；这里兜的是对话框/线程等意外
            ConfirmDialog.ShowError(Window.GetWindow(this), "导出播放列表", $"导出失败：{ex.Message}");
        }
    }
}
