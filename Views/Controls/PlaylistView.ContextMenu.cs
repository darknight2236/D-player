using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DPlayer.Services;
using DPlayer.ViewModels;
using DPlayer.Views.Dialogs;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlaylistView 右键菜单（Phase 38 / 39 / 47）：支持单选与多选按列表升序批量插队、响度扫描、资源管理器定位与曲目属性检视。
/// </summary>
public partial class PlaylistView
{
    private void QueueListItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem item) return;

        VisualTreeHelpers.PreserveMultiSelectionOnRightClick(QueueList, item);
    }

    private void EnqueueNextMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var tracks = CollectTracksForQueueMenu(sender);
        if (tracks.Count > 0)
            App.GetService<PlaylistsViewModel>().EnqueueNext(tracks);
    }

    private void EnqueueLastMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var tracks = CollectTracksForQueueMenu(sender);
        if (tracks.Count > 0)
            App.GetService<PlaylistsViewModel>().EnqueueLast(tracks);
    }

    private void ScanReplayGainMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var tracks = CollectTracksForQueueMenu(sender);
        if (tracks.Count == 0)
            return;

        var request = ReplayGainContextHelper.BuildForTracks(tracks);
        if (request.Groups.Count > 0)
            App.GetService<IReplayGainService>().EnqueueScan(request);
    }

    private void RevealInExplorerMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var tracks = CollectTracksForQueueMenu(sender);
        if (tracks.Count == 0)
            return;

        var anchorTrack = (sender as MenuItem)?.DataContext as MediaTrack;
        TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this), tracks, anchorTrack);
    }

    private void TrackPropertiesMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var tracks = CollectTracksForQueueMenu(sender);
        if (tracks.Count == 0)
            return;

        TrackPropertiesDialogLauncher.ShowForTracks(Window.GetWindow(this), tracks);
    }

    internal IReadOnlyList<MediaTrack> GetSelectedTracksInOrder()
    {
        if (_vm is null || QueueList.SelectedItems.Count == 0)
            return Array.Empty<MediaTrack>();

        // 多选时按列表当前物理顺序升序收集，离屏项严格按对象引用身份比对防 Track record 重复项误命中
        var selectedRefs = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var item in QueueList.SelectedItems)
        {
            if (item is not null)
                selectedRefs.Add(item);
        }

        var ordered = new List<MediaTrack>(QueueList.SelectedItems.Count);
        for (int i = 0; i < QueueList.Items.Count; i++)
        {
            var container = QueueList.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem;
            bool selected = container is { IsSelected: true }
                || (container is null && selectedRefs.Contains(QueueList.Items[i]));
            if (selected && i < _vm.Queue.Count)
                ordered.Add(_vm.Queue[i]);
        }

        return ordered;
    }

    private IReadOnlyList<MediaTrack> CollectTracksForQueueMenu(object sender)
    {
        var selected = GetSelectedTracksInOrder();
        if (selected.Count > 0)
            return selected;

        if (sender is MenuItem { DataContext: MediaTrack track })
            return new[] { track };

        return Array.Empty<MediaTrack>();
    }
}
