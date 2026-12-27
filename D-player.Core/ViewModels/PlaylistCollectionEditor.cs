namespace DPlayer.ViewModels;

internal sealed record PlaylistRemovalPlan(
    List<int> SortedIndices,
    bool RemovedActive,
    bool RemovedViewed,
    int RemainingViewedIndex);

/// <summary>
/// 侧栏歌单集合的纯索引规划与批量原地变更辅助：批量去重删除与多选块拖拽重排（含原位空操作判定）。
/// </summary>
internal static class PlaylistCollectionEditor
{
    internal static PlaylistRemovalPlan? BuildRemovalPlan(
        IReadOnlyList<PlaylistViewModel> playlists,
        IReadOnlyList<PlaylistViewModel>? targets,
        PlaylistViewModel? viewed,
        string currentPlaylistId)
    {
        if (playlists.Count == 0 || targets is not { Count: > 0 })
            return null;

        var targetSet = new HashSet<PlaylistViewModel>(ReferenceEqualityComparer.Instance);
        foreach (var target in targets)
        {
            if (target is not null)
                targetSet.Add(target);
        }
        if (targetSet.Count == 0)
            return null;

        var sortedIndices = new List<int>(targetSet.Count);
        bool removedActive = false;
        bool removedViewed = false;
        int viewedIndex = -1;

        for (int i = 0; i < playlists.Count; i++)
        {
            var item = playlists[i];
            if (ReferenceEquals(item, viewed))
                viewedIndex = i;

            if (!targetSet.Contains(item))
                continue;

            sortedIndices.Add(i);
            if (item.Id == currentPlaylistId)
                removedActive = true;
            if (ReferenceEquals(item, viewed))
                removedViewed = true;
        }

        if (sortedIndices.Count == 0)
            return null;

        int remainingViewedIndex = -1;
        if (removedViewed && viewedIndex >= 0)
        {
            int removedBeforeViewed = 0;
            foreach (var idx in sortedIndices)
            {
                if (idx < viewedIndex)
                    removedBeforeViewed++;
                else
                    break;
            }
            remainingViewedIndex = viewedIndex - removedBeforeViewed;
        }

        return new PlaylistRemovalPlan(sortedIndices, removedActive, removedViewed, remainingViewedIndex);
    }

    internal static void RemoveItems(
        IList<PlaylistViewModel> playlists,
        IReadOnlyList<int> sortedIndices,
        Action<PlaylistViewModel> onBeforeRemove)
    {
        for (int i = sortedIndices.Count - 1; i >= 0; i--)
        {
            var idx = sortedIndices[i];
            onBeforeRemove(playlists[idx]);
            playlists.RemoveAt(idx);
        }
    }

    internal static bool TryMoveItems(
        IList<PlaylistViewModel> playlists,
        IReadOnlyList<int>? sourceIndices,
        int targetIndex,
        out List<PlaylistViewModel> movedItems)
    {
        movedItems = new List<PlaylistViewModel>();
        int count = playlists.Count;
        if (count <= 1 || sourceIndices is not { Count: > 0 } || targetIndex < 0 || targetIndex > count)
            return false;

        var unique = new HashSet<int>();
        foreach (var idx in sourceIndices)
        {
            if (idx < 0 || idx >= count)
                return false;
            unique.Add(idx);
        }
        if (unique.Count == 0)
            return false;

        var sortedSources = unique.ToList();
        sortedSources.Sort();

        int beforeTarget = 0;
        foreach (var idx in sortedSources)
        {
            if (idx < targetIndex)
                beforeTarget++;
        }

        int adjustedTarget = Math.Clamp(targetIndex - beforeTarget, 0, count - sortedSources.Count);
        bool isContiguous = sortedSources[^1] - sortedSources[0] == sortedSources.Count - 1;
        if (isContiguous && adjustedTarget == sortedSources[0])
            return false;

        movedItems.Capacity = sortedSources.Count;
        foreach (var idx in sortedSources)
            movedItems.Add(playlists[idx]);

        for (int i = sortedSources.Count - 1; i >= 0; i--)
            playlists.RemoveAt(sortedSources[i]);

        for (int k = 0; k < movedItems.Count; k++)
            playlists.Insert(adjustedTarget + k, movedItems[k]);

        return true;
    }
}
