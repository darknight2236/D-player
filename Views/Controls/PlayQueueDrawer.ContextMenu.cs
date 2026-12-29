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

        var indices = CollectSelectedIndices(UpNextList);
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
        var tracks = ResolveContextMenuTracks(sender);
        if (tracks.Count == 0)
            return;

        TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this), tracks, anchorTrack);
    }

    private void CurrentListProperties_Click(object sender, RoutedEventArgs e)
    {
        var tracks = ResolveContextMenuTracks(sender);
        if (tracks.Count == 0)
            return;

        TrackPropertiesDialogLauncher.ShowForTracks(Window.GetWindow(this), tracks);
    }

    private IReadOnlyList<MediaTrack> ResolveUpNextMenuTracks(MediaTrack? anchorTrack)
    {
        if (_vm is null)
            return [];

        var upNext = _vm.Playlists.UpNextTracks;
        var indices = CollectSelectedIndices(UpNextList);
        if (indices.Count > 0)
        {
            var selected = new List<MediaTrack>(indices.Count);
            foreach (var index in indices)
            {
                if (index >= 0 && index < upNext.Count)
                    selected.Add(upNext[index]);
            }

            if (selected.Count > 0)
                return selected;
        }

        return anchorTrack is not null ? [anchorTrack] : [];
    }

    private static IReadOnlyList<MediaTrack> CollectOrderedSelectedTracks(ListBox listBox)
    {
        var indices = CollectSelectedIndices(listBox);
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
