using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using DPlayer.Models;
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
    private const double CompactButtonSize = 28.0;
    private const double ExpandedIconSize = 12.0;
    private const double CompactIconSize = 14.0;
    private const double CompactSingleRowThreshold = 156.0; // 5 * 28 + 4 * 4

    private PlaylistViewModel? _vm;

    /// <summary>内部拖拽自定义 DataObject 格式名（用于区分外部 FileDrop）。</summary>
    private const string QueueItemsFormat = "DPlayer.QueueItems";

    /// <summary>PreviewMouseLeftButtonDown 时记录的起点；MouseMove 用于阈值判定。</summary>
    private Point? _dragStartPoint;

    /// <summary>本次按下时被拦截了默认塌选的 ListBoxItem；若没拖起来，MouseUp 时还原单选。</summary>
    private ListBoxItem? _pendingSingleSelectItem;

    /// <summary>当前 ListBox AdornerLayer 上的插入线 Adorner；同一时刻最多 1 个。</summary>
    private DropInsertionAdorner? _currentAdorner;

    /// <summary>首次可见完整态测算出的单行展开阈值（缓存后不再受收缩态影响）。</summary>
    private double _expandedActionsRequiredWidth;

    private ToolbarLayoutMode _toolbarLayoutMode;
    private bool _queueGeneratorHooked;

    public PlaylistView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        // ListBox 虚拟化下, 滚动会重建 container; 当生成器完成一批新容器时重画 ▶
        Loaded += (_, _) =>
        {
            if (!_queueGeneratorHooked)
            {
                _queueGeneratorHooked = true;
                QueueList.ItemContainerGenerator.StatusChanged += (_, _) =>
                {
                    if (QueueList.ItemContainerGenerator.Status == System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
                        RefreshCurrentIndicator();
                };
            }

            if (ToolbarActionsPanel.ActualWidth > 0)
                ApplyToolbarResponsiveLayout(ToolbarActionsPanel.ActualWidth);
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // 取消旧订阅
        if (_vm != null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.Queue.CollectionChanged -= OnQueueChanged;
        }

        _vm = e.NewValue as PlaylistViewModel;

        if (_vm != null)
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.Queue.CollectionChanged += OnQueueChanged;
            // 初次绑定时刷新一次
            RefreshCurrentIndicator();
            ScheduleToolbarResponsiveRefresh();
        }
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaylistViewModel.CurrentIndex) ||
            e.PropertyName == nameof(PlaylistViewModel.IsActivePlaylist) ||
            e.PropertyName == nameof(PlaylistViewModel.IsCurrentTrackHighlighted))
            RefreshCurrentIndicator();
        else if (e.PropertyName == nameof(PlaylistViewModel.HasSourceFolder))
            ScheduleToolbarResponsiveRefresh();
    }

    private void ToolbarActionsPanel_SizeChanged(object sender, SizeChangedEventArgs e)
        => ApplyToolbarResponsiveLayout(e.NewSize.Width);

    private void ScheduleToolbarResponsiveRefresh()
        => Dispatcher.BeginInvoke(
            new System.Action(() => ApplyToolbarResponsiveLayout(ToolbarActionsPanel.ActualWidth)),
            System.Windows.Threading.DispatcherPriority.Loaded);

    private (Button Button, Path Icon, TextBlock Label)[] GetToolbarItems() =>
    [
        (AddTrackButton, AddTrackIcon, AddTrackText),
        (ImportFolderButton, ImportFolderIcon, ImportFolderText),
        (ImportListButton, ImportListIcon, ImportListText),
        (ExportListButton, ExportListIcon, ExportListText),
        (ClearQueueButton, ClearQueueIcon, ClearQueueText)
    ];

    private void EnsureExpandedThresholdMeasured()
    {
        if (_expandedActionsRequiredWidth > 0) return;

        // 初次可用宽度 > 0 进入时 5 枚按钮仍处于 XAML 默认完整态（含右侧间距）；
        // 缓存此恒定阈值后，后续收缩态不再反向影响判定，避免临界点展开/收起抖动。
        double totalWidth = 0;
        var infiniteSize = new Size(double.PositiveInfinity, double.PositiveInfinity);
        foreach (var (button, _, _) in GetToolbarItems())
        {
            button.ApplyTemplate();
            button.Measure(infiniteSize);
            totalWidth += button.DesiredSize.Width;
        }

        _expandedActionsRequiredWidth = System.Math.Max(
            MinExpandedToolbarThreshold,
            System.Math.Ceiling(totalWidth) + 2.0);
    }

    private void ApplyToolbarResponsiveLayout(double availableWidth)
    {
        if (availableWidth <= 0) return;

        EnsureExpandedThresholdMeasured();

        var targetMode = availableWidth >= _expandedActionsRequiredWidth
            ? ToolbarLayoutMode.Expanded
            : availableWidth >= CompactSingleRowThreshold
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

        var items = GetToolbarItems();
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

    /// <summary>
    /// 队列变化（增删/替换）后刷新 ▶ 标记。
    /// 必要原因：PlayTrackAtAsync 会做 Queue[index]=meta 触发 Replace, ListBox 重建该容器,
    /// 默认 Foreground/marker 文字会回到 ForegroundPrimary/空, 必须重画。
    /// </summary>
    private void OnQueueChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        // 延迟到布局完成后刷新, 避免在 container 尚未生成时读取 ItemContainerGenerator
        Dispatcher.BeginInvoke(new Action(RefreshCurrentIndicator), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>
    /// 遍历 ListBox 所有可见项，根据 VM.CurrentIndex 设置 ▶ 标记与文字颜色。
    /// 通过 ItemContainerGenerator + VisualTree 直接修改，避开 MultiBinding/Converter 复杂度。
    /// </summary>
    private void RefreshCurrentIndicator()
    {
        if (_vm == null) return;

        QueueList.UpdateLayout(); // 确保 container 已生成
        for (int i = 0; i < QueueList.Items.Count; i++)
        {
            var container = QueueList.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem;
            if (container == null) continue;

            var marker = VisualTreeHelpers.FindChildByName<Path>(container, "PART_Marker");
            var title  = VisualTreeHelpers.FindChildByName<TextBlock>(container, "PART_Title");
            if (marker == null || title == null) continue;

            // Phase 6: 只在 _vm 是当前正在播放的歌单时才显示 ▶/高亮 ——
            // 用户切到别的歌单查看时, 那个歌单的 CurrentIndex 仍然是它自己的本地光标,
            // 但 ▶ 不应在非播放歌单上点亮(否则视觉与音频脱钩)。
            // Phase 16: marker 已由 TextBlock("▶") 改为 Path(Icon.PlayMarker)，用 Visibility 切换。
            // Phase 38: 插队播放期间 IsCurrentTrackHighlighted 为 false，原歌单行同步熄灭 ▶
            bool isCurrent = _vm.IsCurrentTrackHighlighted && (i == _vm.CurrentIndex);
            marker.Visibility = isCurrent ? Visibility.Visible : Visibility.Collapsed;
            title.Foreground = isCurrent
                ? (Brush)Application.Current.FindResource("AccentPrimary")
                : (Brush)Application.Current.FindResource("ForegroundPrimary");
        }
    }

    /// <summary>表头点击 → 按列排序（再次点击切换升/降序）。</summary>
    private void Header_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string column && _vm is not null)
            _vm.SortBy(column);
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

        int index = QueueList.ItemContainerGenerator.IndexFromContainer(item);
        if (index < 0) return;

        var playlistsVm = App.GetService<PlaylistsViewModel>();
        // fire-and-forget: PlaylistsViewModel.HandleDoubleClickPlay 内部 await PlayTrackAtCommand.ExecuteAsync,
        // 此处与 Phase 5 PlayTrackAtCommand.Execute(index) 行为对称(fire-and-forget UI 事件)。
        _ = playlistsVm.HandleDoubleClickPlay(_vm, index);
        e.Handled = true;
    }

    /// <summary>Delete 键 → 确认后删除选中项。</summary>
    private void QueueList_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm == null) return;
        if (e.Key != Key.Delete) return;
        if (QueueList.SelectedIndex < 0) return;

        var track = _vm.Queue[QueueList.SelectedIndex];
        if (!ConfirmDialog.Show(Window.GetWindow(this), "移除曲目", $"确定从歌单中移除「{track.Title}」吗？")) return;

        _vm.RemoveTrackCommand.Execute(QueueList.SelectedIndex);
        e.Handled = true;
    }

    /// <summary>× 按钮 → 确认后删除对应行。Tag 已绑定 DataContext (Track)。</summary>
    private void RemoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        if (sender is not Button btn) return;
        if (btn.Tag is not Track track) return;

        int index = _vm.Queue.IndexOf(track);
        if (index < 0) return;

        if (!ConfirmDialog.Show(Window.GetWindow(this), "移除曲目", $"确定从歌单中移除「{track.Title}」吗？")) return;

        _vm.RemoveTrackCommand.Execute(index);
        e.Handled = true;
    }

    /// <summary>清空按钮 → 确认后清空当前歌单队列。</summary>
    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        if (_vm.Queue.Count == 0) return;

        if (!ConfirmDialog.Show(Window.GetWindow(this), "清空歌单",
                $"确定清空歌单「{_vm.Name}」吗？此操作不可撤销。")) return;

        _vm.ClearQueueCommand.Execute(null);
    }

    /// <summary>导入播放列表文件 → 追加到当前歌单（歌单级语义，Phase 18）。</summary>
    private async void ImportListButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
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

    // —— Phase 5：拖拽启动（PreviewMouseLeftButton* + MouseMove） ——

    private void QueueList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 记录起点；实际启动在 MouseMove 阈值后。
        _dragStartPoint = e.GetPosition(QueueList);
        _pendingSingleSelectItem = null;

        // 多选塌选拦截：用户 Ctrl+多选后，再不带修饰键点击其中任一已选项，
        // ListBox 默认会立刻把选中塌成只剩这一项 —— 这会让 MouseMove 启动拖拽时
        // SelectedItems.Count == 1，多选拖拽失效。
        // 处理：若按下点是"已选 & 属于 ≥2 项的多选 & 无 Ctrl/Shift"，
        // Handled=true 拦掉塌选；MouseUp 时若没真正拖起来，再手动塌成单选模拟原行为。
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item is null) return;
        if (!item.IsSelected) return;
        if (QueueList.SelectedItems.Count < 2) return;

        var mods = Keyboard.Modifiers;
        if ((mods & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;

        _pendingSingleSelectItem = item;
        e.Handled = true;
    }

    private void QueueList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // 鼠标抬起即清除起点，避免松开后再移动还会触发拖拽
        _dragStartPoint = null;

        // 没真正拖起来（未过阈值）→ 还原 ListBox 默认的"单击塌成单选"行为
        if (_pendingSingleSelectItem is not null)
        {
            // 仅当鼠标抬起时还停在原项上才塌选；移到别处了说明是空操作
            var hover = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (ReferenceEquals(hover, _pendingSingleSelectItem))
            {
                QueueList.SelectedItems.Clear();
                _pendingSingleSelectItem.IsSelected = true;
            }
            _pendingSingleSelectItem = null;
        }
    }

    private void QueueList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_vm is null) return;
        if (_dragStartPoint is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _dragStartPoint = null; return; }

        var current = e.GetPosition(QueueList);
        var dx = System.Math.Abs(current.X - _dragStartPoint.Value.X);
        var dy = System.Math.Abs(current.Y - _dragStartPoint.Value.Y);
        if (dx < SystemParameters.MinimumHorizontalDragDistance &&
            dy < SystemParameters.MinimumVerticalDragDistance)
            return;

        // 只有当拖动起点落在某个 ListBoxItem 上时才启动（避免空白区拖出空选）
        var sourceItem = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (sourceItem is null) { _dragStartPoint = null; return; }

        // 按引用身份建立 selection 集合 —— Track 是 record（结构相等），用 IndexOf
        // 会让结构相等但引用不同的占位 Track 互相覆盖；扫一遍 Queue 按引用匹配既保证升序、
        // 又天然唯一（List.Add 插入顺序 = Queue 索引升序，无需额外 Distinct/OrderBy）
        var selected = new HashSet<Track>(
            QueueList.SelectedItems.Cast<Track>(),
            ReferenceEqualityComparer.Instance);
        var indices = new List<int>(selected.Count);
        for (int i = 0; i < _vm.Queue.Count; i++)
        {
            if (selected.Contains(_vm.Queue[i])) indices.Add(i);
        }
        if (indices.Count == 0) { _dragStartPoint = null; return; }

        _dragStartPoint = null; // 启动拖拽即消费起点
        _pendingSingleSelectItem = null; // 真的拖起来了，不再补单选
        var data = new DataObject(QueueItemsFormat, indices);
        // DoDragDrop 是同步 modal —— 期间 UI 线程被 OLE 阻塞，但 NAudio 在另一线程推流不停
        DragDrop.DoDragDrop(QueueList, data, DragDropEffects.Move);

        // 拖拽结束（无论 Drop / Esc / Leave）后清理 Adorner
        VisualTreeHelpers.HideAdorner(QueueList, ref _currentAdorner);
    }

    // —— Phase 5：DragOver / Drop（区分内部重排 vs 外部 FileDrop） ——

    private void QueueList_DragOver(object sender, DragEventArgs e)
    {
        if (_vm is null) { e.Effects = DragDropEffects.None; e.Handled = true; return; }

        if (e.Data.GetDataPresent(QueueItemsFormat))
        {
            // 内部重排
            int insertIdx = VisualTreeHelpers.ComputeInsertIndex(QueueList, e.GetPosition(QueueList));
            VisualTreeHelpers.ShowAdorner(QueueList, ref _currentAdorner, insertIdx);
            e.Effects = DragDropEffects.Move;
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            // 外部文件：音频 → 入队；播放列表文件 → 导入追加（Phase 18）
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            var audio = DragDropExtensions.FilterAudioPaths(paths);
            var lists = DragDropExtensions.FilterPlaylistPaths(paths);
            e.Effects = (audio.Count > 0 || lists.Count > 0) ? DragDropEffects.Copy : DragDropEffects.None;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void QueueList_DragLeave(object sender, DragEventArgs e)
    {
        // 拖出 ListBox 边界即隐藏插入线（外部高亮由 Root_DragLeave 处理）
        VisualTreeHelpers.HideAdorner(QueueList, ref _currentAdorner);
    }

    private void QueueList_Drop(object sender, DragEventArgs e)
    {
        if (_vm is null) { e.Handled = true; return; }
        try
        {
            if (e.Data.GetDataPresent(QueueItemsFormat))
            {
                var sources = e.Data.GetData(QueueItemsFormat) as IReadOnlyList<int>;
                if (sources is null || sources.Count == 0) return;
                int target = VisualTreeHelpers.ComputeInsertIndex(QueueList, e.GetPosition(QueueList));
                _vm.MoveTracksCommand.Execute(new MoveTracksArgs(sources, target));
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];

                var audio = DragDropExtensions.FilterAudioPaths(paths);
                if (audio.Count > 0)
                {
                    _vm.DropExternalFilesCommand.Execute(audio);
                }

                // 播放列表文件走导入管道（追加语义）。混合拖入时两条都跑。
                var lists = DragDropExtensions.FilterPlaylistPaths(paths);
                if (lists.Count > 0)
                {
                    _ = PlaylistImportUi.RunForDroppedFilesAsync(
                        _vm.ImportPlaylistFileAsync, Window.GetWindow(this), lists);
                }
            }
        }
        finally
        {
            VisualTreeHelpers.HideAdorner(QueueList, ref _currentAdorner);
            // 同时清掉外层文件高亮：QueueList_Drop 会 e.Handled=true，事件不再冒泡到 Root_Drop，
            // 否则用户拖文件落到列表区时高亮会卡住不消失（DragLeave 已先于 Drop 离场，
            // Root_DragLeave 也不会再触发）。
            DragDropExtensions.SetIsDragOver(QueueListBorder, false);
            e.Handled = true;
        }
    }

    // —— Phase 5：拖入高亮（外层 Border 承载 AllowDrop，但视觉高亮挂在 Row 1 的
    //    QueueListBorder 上，让用户只看到圆角列表框被框住，不连带工具栏）。
    //    仅外部文件拖入触发；内部重排走插入线 Adorner，不亮整框。 ——

    private void Root_DragEnter(object sender, DragEventArgs e)
    {
        // 仅在拖入"至少含 1 个白名单音频或播放列表文件"的文件集合时高亮；
        // 文件夹 / 全非音频且无播放列表文件 / 内部重排（QueueItemsFormat）都不亮。
        if (e.Data.GetDataPresent(QueueItemsFormat)) return;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        var audio = DragDropExtensions.FilterAudioPaths(paths);
        var lists = DragDropExtensions.FilterPlaylistPaths(paths);
        if (audio.Count == 0 && lists.Count == 0) return;

        DragDropExtensions.SetIsDragOver(QueueListBorder, true);
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        // DragEnter 已处理高亮；此处仅设 Effects 防止默认拒绝
        if (e.Data.GetDataPresent(QueueItemsFormat))
        {
            // 内部重排不在 Root 处理 Effects，让 ListBox 的 DragOver 决定
            return;
        }
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            var audio = DragDropExtensions.FilterAudioPaths(paths);
            var lists = DragDropExtensions.FilterPlaylistPaths(paths);
            e.Effects = (audio.Count > 0 || lists.Count > 0) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void Root_DragLeave(object sender, DragEventArgs e)
    {
        DragDropExtensions.SetIsDragOver(QueueListBorder, false);
    }

    private void Root_Drop(object sender, DragEventArgs e)
    {
        // 1) 清列表框高亮（无论哪条路径）
        DragDropExtensions.SetIsDragOver(QueueListBorder, false);

        // 2) 内部重排：QueueList_Drop 已 Handled=true，此处不会到；保险起见早退
        if (e.Handled) return;
        if (e.Data.GetDataPresent(QueueItemsFormat)) return;

        // 3) 外部文件落在 Border 内但 ListBox 之外（如工具栏 gutter）—— 当作末尾入队
        //    避免用户看到 Copy 光标却无反应的假死
        if (_vm is null) return;
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];

            var audio = DragDropExtensions.FilterAudioPaths(paths);
            if (audio.Count > 0)
            {
                _vm.DropExternalFilesCommand.Execute(audio);
            }

            var lists = DragDropExtensions.FilterPlaylistPaths(paths);
            if (lists.Count > 0)
            {
                _ = PlaylistImportUi.RunForDroppedFilesAsync(
                    _vm.ImportPlaylistFileAsync, Window.GetWindow(this), lists);
            }

            e.Handled = true;
        }
    }
}
