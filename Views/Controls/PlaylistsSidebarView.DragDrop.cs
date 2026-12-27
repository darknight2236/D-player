using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using DPlayer.ViewModels;
using DPlayer.Views.Dialogs;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlaylistsSidebarView 框选多选（MarqueeDragSelector）、多选块拖拽重排与外部播放列表文件拖入。
/// 交互与 PlaylistView.DragDrop.cs 保持一致：
/// 按住已选中的歌单拖动 = 拖拽重排（支持整块多选移动）；
/// 从未选中歌单或侧栏空白处拖动 = 拉框多选，点空白处反选。
/// </summary>
public partial class PlaylistsSidebarView
{
    /// <summary>内部拖拽自定义 DataObject 格式名。</summary>
    private const string PlaylistItemsFormat = "DPlayer.PlaylistItems";

    private MarqueeDragSelector _dragSelector = null!;

    /// <summary>PreviewMouseLeftButtonDown 时记录的起点；MouseMove 用于阈值判定。</summary>
    private Point? _dragStartPoint;

    /// <summary>本次按下时被拦截了默认塌选的 ListBoxItem；若没拖起来，MouseUp 时还原单选。</summary>
    private ListBoxItem? _pendingSingleSelectItem;

    /// <summary>当前 AdornerLayer 上的插入线 Adorner；同一时刻最多 1 个。</summary>
    private DropInsertionAdorner? _currentAdorner;

    private void InitializeDragSelection()
    {
        _dragSelector = new MarqueeDragSelector(
            PlaylistList,
            () => _vm?.Playlists.Count ?? 0,
            i => _vm!.Playlists[i],
            ResolvePlaylistRowIndex,
            CanStartMarqueeDrag);
    }

    private int? ResolvePlaylistRowIndex(object? item)
    {
        if (_vm is null || item is not PlaylistViewModel playlist) return null;
        for (int i = 0; i < _vm.Playlists.Count; i++)
        {
            if (ReferenceEquals(_vm.Playlists[i], playlist))
                return i;
        }
        return null;
    }

    private static bool CanStartMarqueeDrag(MouseButtonEventArgs e, ListBoxItem? item)
    {
        if (item is null || !item.IsSelected)
            return true;

        var mods = Keyboard.Modifiers;
        return (mods & (ModifierKeys.Control | ModifierKeys.Shift)) != 0;
    }

    private void PlaylistList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = null;
        _pendingSingleSelectItem = null;

        if (e.ClickCount >= 2) return;

        var source = e.OriginalSource as DependencyObject;
        if (VisualTreeHelpers.FindAncestor<ScrollBar>(source) is not null
            || VisualTreeHelpers.FindAncestor<ButtonBase>(source) is not null)
            return;

        // 仅当无修饰键按在"已选中"的歌单行上时才准备拖拽重排；
        // 未选中行与空白处统一让给 MarqueeDragSelector 触发框选与反选。
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(source);
        if (item is null || !item.IsSelected) return;

        var mods = Keyboard.Modifiers;
        if ((mods & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;

        _dragStartPoint = e.GetPosition(PlaylistList);

        if (PlaylistList.SelectedItems.Count < 2)
        {
            // 点已选中的单个歌单不会触发 SelectionChanged，确保能从库视图切回歌单视图。
            ShowPlaylistView();
            return;
        }

        // 多选塌选拦截：保留多选以支持整块拖拽；若未拖起则在 MouseUp 时还原单选。
        _pendingSingleSelectItem = item;
        e.Handled = true;
    }

    private void PlaylistList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = null;

        if (_pendingSingleSelectItem is not null)
        {
            var hover = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (ReferenceEquals(hover, _pendingSingleSelectItem))
            {
                PlaylistList.SelectedItems.Clear();
                _pendingSingleSelectItem.IsSelected = true;
            }
            _pendingSingleSelectItem = null;
        }
    }

    private void PlaylistList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_vm is null) return;
        if (_dragStartPoint is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _dragStartPoint = null; return; }

        var current = e.GetPosition(PlaylistList);
        var dx = Math.Abs(current.X - _dragStartPoint.Value.X);
        var dy = Math.Abs(current.Y - _dragStartPoint.Value.Y);
        if (dx < SystemParameters.MinimumHorizontalDragDistance &&
            dy < SystemParameters.MinimumVerticalDragDistance)
            return;

        var sourceItem = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (sourceItem is null) { _dragStartPoint = null; return; }

        var selected = new HashSet<PlaylistViewModel>(
            PlaylistList.SelectedItems.OfType<PlaylistViewModel>(),
            ReferenceEqualityComparer.Instance);
        var indices = new List<int>(selected.Count);
        for (int i = 0; i < _vm.Playlists.Count; i++)
        {
            if (selected.Contains(_vm.Playlists[i]))
                indices.Add(i);
        }
        if (indices.Count == 0) { _dragStartPoint = null; return; }

        _dragStartPoint = null;
        _pendingSingleSelectItem = null;
        _dragSelector.Cancel();

        var data = new DataObject(PlaylistItemsFormat, indices);
        try
        {
            DragDrop.DoDragDrop(PlaylistList, data, DragDropEffects.Move);
        }
        finally
        {
            VisualTreeHelpers.HideAdorner(PlaylistList, ref _currentAdorner);
        }
    }

    private void PlaylistList_DragOver(object sender, DragEventArgs e)
    {
        if (_vm is null) { e.Effects = DragDropEffects.None; e.Handled = true; return; }

        if (e.Data.GetDataPresent(PlaylistItemsFormat))
        {
            int insertIdx = VisualTreeHelpers.ComputeInsertIndex(PlaylistList, e.GetPosition(PlaylistList));
            VisualTreeHelpers.ShowAdorner(PlaylistList, ref _currentAdorner, insertIdx);
            e.Effects = DragDropEffects.Move;
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            // 外部文件：只认播放列表文件；音频文件落在侧边栏无意义（那是列表区的活）
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            var lists = DragDropExtensions.FilterPlaylistPaths(paths);
            e.Effects = lists.Count > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void PlaylistList_DragLeave(object sender, DragEventArgs e)
    {
        VisualTreeHelpers.HideAdorner(PlaylistList, ref _currentAdorner);
    }

    private void PlaylistList_Drop(object sender, DragEventArgs e)
    {
        if (_vm is null) { e.Handled = true; return; }
        try
        {
            if (e.Data.GetDataPresent(PlaylistItemsFormat))
            {
                var sources = e.Data.GetData(PlaylistItemsFormat) as IReadOnlyList<int>;
                if (sources is null || sources.Count == 0) return;

                var movedItems = new List<PlaylistViewModel>(sources.Count);
                foreach (var idx in sources)
                {
                    if (idx >= 0 && idx < _vm.Playlists.Count)
                        movedItems.Add(_vm.Playlists[idx]);
                }

                int tgtIndex = VisualTreeHelpers.ComputeInsertIndex(PlaylistList, e.GetPosition(PlaylistList));
                _vm.MovePlaylistsCommand.Execute((sources, tgtIndex));

                // 拖拽落位后保留被拖动歌单块的选中态
                _isSyncingSelection = true;
                try
                {
                    PlaylistList.SelectedItems.Clear();
                    foreach (var item in movedItems)
                    {
                        if (_vm.Playlists.Contains(item))
                            PlaylistList.SelectedItems.Add(item);
                    }
                }
                finally
                {
                    _isSyncingSelection = false;
                }
                UpdateRemoveButtonState();
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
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
            VisualTreeHelpers.HideAdorner(PlaylistList, ref _currentAdorner);
            e.Handled = true;
        }
    }
}
