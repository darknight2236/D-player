using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DPlayer.Views.Dialogs;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlayQueueDrawer 右键曲目属性、资源管理器文件定位与快捷键选区访问逻辑（Phase 47）。
/// </summary>
public partial class PlayQueueDrawer
{
    internal IReadOnlyList<MediaTrack> GetSelectedTracksForShortcut()
    {
        if (!IsOpen)
            return [];

        var upNextSelected = CollectOrderedSelectedTracks(UpNextList);
        var currentSelected = CollectOrderedSelectedTracks(CurrentPlaylistList);

        bool upNextFocused = IsListFocused(UpNextList);
        bool currentFocused = IsListFocused(CurrentPlaylistList);

        if (upNextFocused && upNextSelected.Count > 0)
            return upNextSelected;

        if (currentFocused && currentSelected.Count > 0)
            return currentSelected;

        if (upNextSelected.Count > 0)
            return upNextSelected;

        if (currentSelected.Count > 0)
            return currentSelected;

        return [];
    }

    private void NowPlayingRevealInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.Player.CurrentTrack is not { } track)
            return;

        TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this), [track], anchorTrack: track);
    }

    private void NowPlayingProperties_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.Player.CurrentTrack is not { } track)
            return;

        TrackPropertiesDialogLauncher.ShowForSingleTrack(Window.GetWindow(this), track);
    }

    private void UpNextListItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem item)
            return;

        VisualTreeHelpers.PreserveMultiSelectionOnRightClick(UpNextList, item);
    }

    private void UpNextRevealInExplorer_Click(object sender, RoutedEventArgs e)
    {
        var anchorTrack = ResolveMenuAnchorTrack(sender);
        var tracks = ResolveUpNextMenuTracks(anchorTrack);
        if (tracks.Count == 0)
            return;

        TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this), tracks, anchorTrack);
    }

    private void UpNextProperties_Click(object sender, RoutedEventArgs e)
    {
        var anchorTrack = ResolveMenuAnchorTrack(sender);
        var tracks = ResolveUpNextMenuTracks(anchorTrack);
        if (tracks.Count == 0)
            return;

        TrackPropertiesDialogLauncher.ShowForTracks(Window.GetWindow(this), tracks);
    }

    private void UpNextRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;

        var indices = CollectSelectedIndicesWithRefBudget(UpNextList);
        if (indices.Count > 0)
        {
            for (int i = indices.Count - 1; i >= 0; i--)
                _vm.Playlists.RemoveUpNextTrackCommand.Execute(indices[i]);
            return;
        }

        int fallbackIndex = ResolveClickedListItemIndex(UpNextList, sender);
        if (fallbackIndex >= 0)
            _vm.Playlists.RemoveUpNextTrackCommand.Execute(fallbackIndex);
    }

    private void CurrentListRevealInExplorer_Click(object sender, RoutedEventArgs e)
    {
        var anchorTrack = ResolveMenuAnchorTrack(sender);
        var tracks = ResolveCurrentListMenuTracks(anchorTrack);
        if (tracks.Count == 0)
            return;

        TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this), tracks, anchorTrack);
    }

    private void CurrentListProperties_Click(object sender, RoutedEventArgs e)
    {
        var anchorTrack = ResolveMenuAnchorTrack(sender);
        var tracks = ResolveCurrentListMenuTracks(anchorTrack);
        if (tracks.Count == 0)
            return;

        TrackPropertiesDialogLauncher.ShowForTracks(Window.GetWindow(this), tracks);
    }

    private IReadOnlyList<MediaTrack> ResolveUpNextMenuTracks(MediaTrack? anchorTrack)
        => _vm is null
            ? []
            : ResolveIndexedMenuTracks(UpNextList, _vm.Playlists.UpNextTracks, anchorTrack);

    private IReadOnlyList<MediaTrack> ResolveCurrentListMenuTracks(MediaTrack? anchorTrack)
        => _vm?.Playlists.CurrentPlaylist is not { } current
            ? []
            : ResolveIndexedMenuTracks(CurrentPlaylistList, current.Queue, anchorTrack);

    private static IReadOnlyList<MediaTrack> ResolveIndexedMenuTracks(
        ListBox listBox,
        IReadOnlyList<MediaTrack> backingTracks,
        MediaTrack? anchorTrack)
    {
        var indices = CollectSelectedIndicesWithRefBudget(listBox);
        if (indices.Count > 0)
        {
            var selected = new List<MediaTrack>(indices.Count);
            foreach (var index in indices)
            {
                if (index >= 0 && index < backingTracks.Count)
                    selected.Add(backingTracks[index]);
            }

            if (selected.Count > 0)
                return selected;
        }

        return anchorTrack is not null ? [anchorTrack] : [];
    }

    private static IReadOnlyList<MediaTrack> CollectOrderedSelectedTracks(ListBox listBox)
    {
        var indices = CollectSelectedIndicesWithRefBudget(listBox);
        if (indices.Count == 0)
            return [];

        var tracks = new List<MediaTrack>(indices.Count);
        foreach (var index in indices)
        {
            if (index >= 0 && index < listBox.Items.Count && listBox.Items[index] is MediaTrack track)
                tracks.Add(track);
        }

        return tracks;
    }

    private static List<int> CollectSelectedIndicesWithRefBudget(ListBox listBox)
    {
        int selectedCount = listBox.SelectedItems.Count;
        var result = new List<int>(selectedCount);
        if (selectedCount == 0)
            return result;

        // 同一 Track 对象引用可被多次加入插队或当前队列；按对象引用统计剩余配额：
        // Pass 1 先核验已具现化容器的真实选中态并扣减配额；Pass 2 仅在剩余配额 > 0 时匹配离屏虚拟化项并升序排序。
        var remainingBudget = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        int remainingTotal = 0;
        foreach (var selected in listBox.SelectedItems)
        {
            if (selected is null)
                continue;

            remainingBudget.TryGetValue(selected, out int count);
            remainingBudget[selected] = count + 1;
            remainingTotal++;
        }

        int itemCount = listBox.Items.Count;
        for (int i = 0; i < itemCount; i++)
        {
            if (listBox.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem container)
                continue;

            if (!container.IsSelected)
                continue;

            result.Add(i);
            if (listBox.Items[i] is { } item
                && remainingBudget.TryGetValue(item, out int budget)
                && budget > 0)
            {
                remainingBudget[item] = budget - 1;
                remainingTotal--;
            }
        }

        if (remainingTotal > 0)
        {
            for (int i = 0; i < itemCount && remainingTotal > 0; i++)
            {
                if (listBox.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem)
                    continue;

                if (listBox.Items[i] is { } item
                    && remainingBudget.TryGetValue(item, out int budget)
                    && budget > 0)
                {
                    result.Add(i);
                    remainingBudget[item] = budget - 1;
                    remainingTotal--;
                }
            }

            result.Sort();
        }

        return result;
    }

    private static bool IsListFocused(ListBox listBox)
    {
        if (listBox.IsKeyboardFocusWithin || listBox.IsFocused)
            return true;

        if (FocusManager.GetFocusScope(listBox) is { } scope
            && FocusManager.GetFocusedElement(scope) is DependencyObject focused)
        {
            return ReferenceEquals(focused, listBox)
                || ReferenceEquals(VisualTreeHelpers.FindAncestor<ListBox>(focused), listBox);
        }

        return false;
    }

    private static ContextMenu? FindOwningContextMenu(object? sender)
    {
        if (sender is MenuItem menuItem
            && ItemsControl.ItemsControlFromItemContainer(menuItem) is ContextMenu directMenu)
        {
            return directMenu;
        }

        return VisualTreeHelpers.FindAncestor<ContextMenu>(sender as DependencyObject);
    }

    private static MediaTrack? ResolveMenuAnchorTrack(object sender)
    {
        if (sender is FrameworkElement { DataContext: MediaTrack directTrack })
            return directTrack;

        if (FindOwningContextMenu(sender)?.PlacementTarget is FrameworkElement { DataContext: MediaTrack targetTrack })
            return targetTrack;

        return null;
    }

    private static int ResolveClickedListItemIndex(ListBox listBox, object sender)
    {
        if (FindOwningContextMenu(sender)?.PlacementTarget is DependencyObject placementTarget
            && VisualTreeHelpers.FindAncestor<ListBoxItem>(placementTarget) is { } container)
        {
            int containerIndex = listBox.ItemContainerGenerator.IndexFromContainer(container);
            if (containerIndex >= 0)
                return containerIndex;
        }

        if (ResolveMenuAnchorTrack(sender) is { } anchorTrack)
        {
            for (int i = 0; i < listBox.Items.Count; i++)
            {
                if (ReferenceEquals(listBox.Items[i], anchorTrack))
                    return i;
            }

            for (int i = 0; i < listBox.Items.Count; i++)
            {
                if (Equals(listBox.Items[i], anchorTrack))
                    return i;
            }
        }

        return -1;
    }
}
