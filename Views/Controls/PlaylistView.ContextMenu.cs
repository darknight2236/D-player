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

        // 同一 Track 对象引用可重复出现在 DisplayTracks；按引用计数配额做两遍收集：
        // Pass 1 先核验已具现化容器真实选中态并扣减配额；Pass 2 仅在剩余配额 > 0 时匹配离屏项并升序排序。
        var remainingBudget = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        int remainingTotal = 0;
        foreach (var selected in QueueList.SelectedItems)
        {
            if (selected is null)
                continue;

            remainingBudget.TryGetValue(selected, out int count);
            remainingBudget[selected] = count + 1;
            remainingTotal++;
        }

        int itemCount = QueueList.Items.Count;
        var selectedIndices = new List<int>(QueueList.SelectedItems.Count);
        for (int i = 0; i < itemCount; i++)
        {
            if (QueueList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem container)
                continue;

            if (!container.IsSelected)
                continue;

            selectedIndices.Add(i);
            if (QueueList.Items[i] is { } item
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
                if (QueueList.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem)
                    continue;

                if (QueueList.Items[i] is { } item
                    && remainingBudget.TryGetValue(item, out int budget)
                    && budget > 0)
                {
                    selectedIndices.Add(i);
                    remainingBudget[item] = budget - 1;
                    remainingTotal--;
                }
            }

            selectedIndices.Sort();
        }

        var ordered = new List<MediaTrack>(selectedIndices.Count);
        foreach (var displayIndex in selectedIndices)
        {
            if (displayIndex >= 0 && displayIndex < _vm.DisplayTracks.Count)
                ordered.Add(_vm.DisplayTracks[displayIndex]);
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
