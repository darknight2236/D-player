using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DPlayer.Models;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlayQueueDrawer 内部列表多选拖拽重排逻辑（UpNext 与可编辑的 LibraryPlayback 共享）。
/// </summary>
public partial class PlayQueueDrawer
{
    private const string UpNextDragFormat = "DPlayer.UpNextItems";
    private const string DrawerCurrentDragFormat = "DPlayer.DrawerCurrentItems";

    private Point? _upNextDragStart;
    private ListBoxItem? _upNextPendingSingle;
    private DropInsertionAdorner? _upNextAdorner;

    private Point? _currentDragStart;
    private ListBoxItem? _currentPendingSingle;
    private DropInsertionAdorner? _currentAdorner;

    private void UpNextList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => HandleListMouseDown(UpNextList, e, canDrag: true, ref _upNextDragStart, ref _upNextPendingSingle);

    private void UpNextList_PreviewMouseMove(object sender, MouseEventArgs e)
        => HandleListMouseMove(UpNextList, e, UpNextDragFormat, canDrag: true, ref _upNextDragStart, ref _upNextPendingSingle, ref _upNextAdorner);

    private void UpNextList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        => HandleListMouseUp(UpNextList, ref _upNextDragStart, ref _upNextPendingSingle);

    private void UpNextList_DragOver(object sender, DragEventArgs e)
        => HandleListDragOver(UpNextList, e, UpNextDragFormat, canDrag: true, ref _upNextAdorner);

    private void UpNextList_DragLeave(object sender, DragEventArgs e)
        => VisualTreeHelpers.HideAdorner(UpNextList, ref _upNextAdorner);

    private void UpNextList_Drop(object sender, DragEventArgs e)
        => HandleListDrop(UpNextList, e, UpNextDragFormat, canDrag: true, ref _upNextAdorner,
            args => _vm?.Playlists.MoveUpNextTracksCommand.Execute(args));

    private void CurrentPlaylistList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => HandleListMouseDown(CurrentPlaylistList, e, _vm?.Playlists.IsCurrentPlaylistEditableInDrawer == true,
            ref _currentDragStart, ref _currentPendingSingle);

    private void CurrentPlaylistList_PreviewMouseMove(object sender, MouseEventArgs e)
        => HandleListMouseMove(CurrentPlaylistList, e, DrawerCurrentDragFormat,
            _vm?.Playlists.IsCurrentPlaylistEditableInDrawer == true,
            ref _currentDragStart, ref _currentPendingSingle, ref _currentAdorner);

    private void CurrentPlaylistList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        => HandleListMouseUp(CurrentPlaylistList, ref _currentDragStart, ref _currentPendingSingle);

    private void CurrentPlaylistList_DragOver(object sender, DragEventArgs e)
        => HandleListDragOver(CurrentPlaylistList, e, DrawerCurrentDragFormat,
            _vm?.Playlists.IsCurrentPlaylistEditableInDrawer == true, ref _currentAdorner);

    private void CurrentPlaylistList_DragLeave(object sender, DragEventArgs e)
        => VisualTreeHelpers.HideAdorner(CurrentPlaylistList, ref _currentAdorner);

    private void CurrentPlaylistList_Drop(object sender, DragEventArgs e)
        => HandleListDrop(CurrentPlaylistList, e, DrawerCurrentDragFormat,
            _vm?.Playlists.IsCurrentPlaylistEditableInDrawer == true, ref _currentAdorner,
            args => _vm?.Playlists.CurrentPlaylist?.MoveTracksCommand.Execute(args));

    private static void HandleListMouseDown(
        ListBox listBox, MouseButtonEventArgs e, bool canDrag,
        ref Point? dragStart, ref ListBoxItem? pendingSingle)
    {
        dragStart = null;
        pendingSingle = null;
        if (!canDrag || VisualTreeHelpers.FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
            return;

        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item is null) return;

        dragStart = e.GetPosition(listBox);
        if (item.IsSelected && listBox.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            pendingSingle = item;
            e.Handled = true;
        }
    }

    private static void HandleListMouseMove(
        ListBox listBox, MouseEventArgs e, string format, bool canDrag,
        ref Point? dragStart, ref ListBoxItem? pendingSingle, ref DropInsertionAdorner? adorner)
    {
        if (!canDrag || e.LeftButton != MouseButtonState.Pressed || dragStart is not { } start)
            return;

        var pos = e.GetPosition(listBox);
        if (Math.Abs(pos.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var selectedIndices = CollectSelectedIndices(listBox);
        dragStart = null;
        pendingSingle = null;
        if (selectedIndices.Count == 0) return;

        var data = new DataObject(format, selectedIndices.ToArray());
        try
        {
            DragDrop.DoDragDrop(listBox, data, DragDropEffects.Move);
        }
        finally
        {
            VisualTreeHelpers.HideAdorner(listBox, ref adorner);
        }
    }

    private static void HandleListMouseUp(ListBox listBox, ref Point? dragStart, ref ListBoxItem? pendingSingle)
    {
        dragStart = null;
        if (pendingSingle is { } item)
        {
            listBox.SelectedItems.Clear();
            item.IsSelected = true;
            pendingSingle = null;
        }
    }

    private static void HandleListDragOver(
        ListBox listBox, DragEventArgs e, string format, bool canDrag,
        ref DropInsertionAdorner? adorner)
    {
        if (!canDrag || !e.Data.GetDataPresent(format))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        int insertIndex = VisualTreeHelpers.ComputeInsertIndex(listBox, e.GetPosition(listBox));
        VisualTreeHelpers.ShowAdorner(listBox, ref adorner, insertIndex);
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private static void HandleListDrop(
        ListBox listBox, DragEventArgs e, string format, bool canDrag,
        ref DropInsertionAdorner? adorner, Action<MoveTracksArgs> onMove)
    {
        VisualTreeHelpers.HideAdorner(listBox, ref adorner);
        if (!canDrag || !e.Data.GetDataPresent(format)) return;
        if (e.Data.GetData(format) is not int[] sourceIndices || sourceIndices.Length == 0) return;

        int targetIndex = VisualTreeHelpers.ComputeInsertIndex(listBox, e.GetPosition(listBox));
        onMove(new MoveTracksArgs(sourceIndices, targetIndex));
        e.Handled = true;
    }
}
