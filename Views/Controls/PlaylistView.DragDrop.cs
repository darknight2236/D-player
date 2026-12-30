using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DPlayer.Models;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using DPlayer.Views.Dialogs;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlaylistView 内部多选拖拽重排与外部文件/播放列表拖入逻辑。
/// 与 PlayQueueDrawer.DragDrop.cs 命名对齐，并在 DragEnter 阶段缓存外部路径分类，
/// 避免每次 DragOver/Drop 重复过滤音频与播放列表后缀。
/// </summary>
public partial class PlaylistView
{
    /// <summary>内部拖拽自定义 DataObject 格式名（用于区分外部 FileDrop）。</summary>
    private const string QueueItemsFormat = "DPlayer.QueueItems";

    private sealed record CachedExternalDrop(
        IDataObject Data,
        IReadOnlyList<string> AudioPaths,
        IReadOnlyList<string> PlaylistPaths)
    {
        public bool HasSupportedFiles => AudioPaths.Count > 0 || PlaylistPaths.Count > 0;
    }

    /// <summary>PreviewMouseLeftButtonDown 时记录的起点；MouseMove 用于阈值判定。</summary>
    private Point? _dragStartPoint;

    /// <summary>本次按下时被拦截了默认塌选的 ListBoxItem；若没拖起来，MouseUp 时还原单选。</summary>
    private ListBoxItem? _pendingSingleSelectItem;

    /// <summary>当前 ListBox AdornerLayer 上的插入线 Adorner；同一时刻最多 1 个。</summary>
    private DropInsertionAdorner? _currentAdorner;

    /// <summary>单次拖拽会话内缓存的外部 FileDrop 分类结果；在 DragLeave/Drop 时清空。</summary>
    private CachedExternalDrop? _cachedExternalDrop;

    // —— 拖拽启动（PreviewMouseLeftButton* + MouseMove） ——

    private void QueueList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = null;
        _pendingSingleSelectItem = null;

        if (e.ClickCount >= 2) return;

        var source = e.OriginalSource as DependencyObject;
        if (VisualTreeHelpers.FindAncestor<ScrollBar>(source) is not null
            || VisualTreeHelpers.FindAncestor<ButtonBase>(source) is not null)
            return;

        // 仅当无修饰键按在"已选中"的曲目行上时才准备拖拽重排；
        // 未选中行与空白处统一让给 MarqueeDragSelector 触发框选与反选。
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(source);
        if (item is null || !item.IsSelected) return;

        var mods = Keyboard.Modifiers;
        if ((mods & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;

        _dragStartPoint = e.GetPosition(QueueList);

        // 多选塌选拦截：若按下点属于 ≥2 项的多选且无 Ctrl/Shift，
        // Handled=true 拦掉塌选，确保拖动时带走全部选中项；未拖起时 MouseUp 还原单选。
        if (QueueList.SelectedItems.Count < 2) return;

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
        if (_vm is null || _vm.IsSmartPlaylist || _vm.IsFilterActive) { _dragStartPoint = null; return; }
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
        _dragSelector.Cancel();
        var data = new DataObject(QueueItemsFormat, indices);
        try
        {
            // DoDragDrop 是同步 modal —— 期间 UI 线程被 OLE 阻塞，但 NAudio 在另一线程推流不停
            DragDrop.DoDragDrop(QueueList, data, DragDropEffects.Move);
        }
        finally
        {
            // 拖拽结束（无论 Drop / Esc / Leave）后清理 Adorner
            VisualTreeHelpers.HideAdorner(QueueList, ref _currentAdorner);
        }
    }

    // —— DragOver / Drop（区分内部重排 vs 外部 FileDrop） ——

    private void QueueList_DragOver(object sender, DragEventArgs e)
    {
        if (_vm is null || _vm.IsSmartPlaylist) { e.Effects = DragDropEffects.None; e.Handled = true; return; }

        if (e.Data.GetDataPresent(QueueItemsFormat))
        {
            if (_vm.IsFilterActive)
            {
                VisualTreeHelpers.HideAdorner(QueueList, ref _currentAdorner);
                e.Effects = DragDropEffects.None;
            }
            else
            {
                // 内部重排
                int insertIdx = VisualTreeHelpers.ComputeInsertIndex(QueueList, e.GetPosition(QueueList));
                VisualTreeHelpers.ShowAdorner(QueueList, ref _currentAdorner, insertIdx);
                e.Effects = DragDropEffects.Move;
            }
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            // 外部文件：复用 DragEnter 缓存的分类结果
            e.Effects = GetOrClassifyExternalDrop(e.Data).HasSupportedFiles
                ? DragDropEffects.Copy
                : DragDropEffects.None;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void QueueList_DragLeave(object sender, DragEventArgs e)
    {
        // 拖出 ListBox 边界即隐藏插入线（外部高亮与路径缓存由 Root_DragLeave 处理）
        VisualTreeHelpers.HideAdorner(QueueList, ref _currentAdorner);
    }

    private void QueueList_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (_vm is null || _vm.IsSmartPlaylist) return;

            if (e.Data.GetDataPresent(QueueItemsFormat))
            {
                if (_vm.IsFilterActive) return;
                var sources = e.Data.GetData(QueueItemsFormat) as IReadOnlyList<int>;
                if (sources is null || sources.Count == 0) return;
                int target = VisualTreeHelpers.ComputeInsertIndex(QueueList, e.GetPosition(QueueList));
                _vm.MoveTracksCommand.Execute(new MoveTracksArgs(sources, target));
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                DropExternalPaths(GetOrClassifyExternalDrop(e.Data));
            }
        }
        finally
        {
            ClearCachedExternalDrop();
            VisualTreeHelpers.HideAdorner(QueueList, ref _currentAdorner);
            // 同时清掉外层文件高亮：QueueList_Drop 会 e.Handled=true，事件不再冒泡到 Root_Drop，
            // 否则用户拖文件落到列表区时高亮会卡住不消失（DragLeave 已先于 Drop 离场，
            // Root_DragLeave 也不会再触发）。
            DragDropExtensions.SetIsDragOver(QueueListBorder, false);
            e.Handled = true;
        }
    }

    // —— 拖入高亮（外层 Border 承载 AllowDrop，但视觉高亮挂在 Row 1 的
    //    QueueListBorder 上，让用户只看到圆角列表框被框住，不连带工具栏）。
    //    仅外部文件拖入触发；内部重排走插入线 Adorner，不亮整框。 ——

    private void Root_DragEnter(object sender, DragEventArgs e)
    {
        if (_vm?.IsSmartPlaylist == true)
        {
            ClearCachedExternalDrop();
            return;
        }

        // 仅在拖入"至少含 1 个白名单音频或播放列表文件"的文件集合时高亮；
        // 文件夹 / 全非音频且无播放列表文件 / 内部重排（QueueItemsFormat）都不亮。
        if (e.Data.GetDataPresent(QueueItemsFormat) || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            ClearCachedExternalDrop();
            return;
        }

        var cached = ClassifyAndCacheExternalDrop(e.Data);
        if (!cached.HasSupportedFiles) return;

        DragDropExtensions.SetIsDragOver(QueueListBorder, true);
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (_vm is null || _vm.IsSmartPlaylist)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        // DragEnter 已处理高亮与分类缓存；此处仅设 Effects 防止默认拒绝
        if (e.Data.GetDataPresent(QueueItemsFormat))
        {
            // 内部重排不在 Root 处理 Effects，让 ListBox 的 DragOver 决定
            return;
        }
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = GetOrClassifyExternalDrop(e.Data).HasSupportedFiles
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void Root_DragLeave(object sender, DragEventArgs e)
    {
        ClearCachedExternalDrop();
        DragDropExtensions.SetIsDragOver(QueueListBorder, false);
    }

    private void Root_Drop(object sender, DragEventArgs e)
    {
        // 1) 清列表框高亮（无论哪条路径）
        DragDropExtensions.SetIsDragOver(QueueListBorder, false);

        try
        {
            if (_vm is null || _vm.IsSmartPlaylist)
            {
                e.Handled = true;
                return;
            }

            // 2) 内部重排：QueueList_Drop 已 Handled=true，此处不会到；保险起见早退
            if (e.Handled || e.Data.GetDataPresent(QueueItemsFormat))
                return;

            // 3) 外部文件落在 Border 内但 ListBox 之外（如工具栏 gutter）—— 当作末尾入队
            //    避免用户看到 Copy 光标却无反应的假死
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                DropExternalPaths(GetOrClassifyExternalDrop(e.Data));
                e.Handled = true;
            }
        }
        finally
        {
            ClearCachedExternalDrop();
        }
    }

    private CachedExternalDrop GetOrClassifyExternalDrop(IDataObject data)
    {
        if (_cachedExternalDrop is { } cached && ReferenceEquals(cached.Data, data))
            return cached;

        return ClassifyAndCacheExternalDrop(data);
    }

    private CachedExternalDrop ClassifyAndCacheExternalDrop(IDataObject data)
    {
        var paths = data.GetData(DataFormats.FileDrop) as string[];
        var cached = new CachedExternalDrop(
            data,
            DragDropExtensions.FilterAudioAndCuePaths(paths),
            DragDropExtensions.FilterPlaylistPaths(paths));
        _cachedExternalDrop = cached;
        return cached;
    }

    private void ClearCachedExternalDrop() => _cachedExternalDrop = null;

    private void DropExternalPaths(CachedExternalDrop cached)
    {
        if (_vm is null || _vm.IsSmartPlaylist) return;

        if (cached.AudioPaths.Count > 0)
            _vm.DropExternalFilesCommand.Execute(cached.AudioPaths);

        // 播放列表文件走导入管道（追加语义）。混合拖入时两条都跑。
        if (cached.PlaylistPaths.Count > 0)
        {
            _ = PlaylistImportUi.RunForDroppedFilesAsync(
                _vm.ImportPlaylistFileAsync, Window.GetWindow(this), cached.PlaylistPaths);
        }
    }
}
