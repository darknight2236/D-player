using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DPlayer.Services;
using DPlayer.ViewModels;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

/// <summary>
/// PlaylistView 右键临时插队菜单（Phase 38）：支持单选与多选按列表升序批量加入 Up Next。
/// </summary>
public partial class PlaylistView
{
    private void QueueListItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem item) return;

        // 未选中项右键时自动单选该行；已处于多选集合内则保留多选不塌选
        if (!item.IsSelected)
        {
            QueueList.SelectedItems.Clear();
            item.IsSelected = true;
        }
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

    private IReadOnlyList<MediaTrack> CollectTracksForQueueMenu(object sender)
    {
        if (_vm is null)
            return Array.Empty<MediaTrack>();

        // 多选时按列表当前物理顺序升序收集，离屏项严格按对象引用身份比对防 Track record 重复项误命中
        if (QueueList.SelectedItems.Count > 0)
        {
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
            if (ordered.Count > 0)
                return ordered;
        }

        if (sender is MenuItem { DataContext: MediaTrack track })
            return new[] { track };

        return Array.Empty<MediaTrack>();
    }
}
