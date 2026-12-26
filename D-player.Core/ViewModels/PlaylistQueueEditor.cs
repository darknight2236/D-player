using System.ComponentModel;
using System.Linq;
using DPlayer.Models;
using DPlayer.Services.Cue;

using DPlayer.Services.SmartPlaylists;

namespace DPlayer.ViewModels;

/// <summary>
/// 播放队列纯编辑与索引映射辅助：排序、引用身份拖拽重排、启动过滤映射与删除修正。
/// Track 是 record（结构相等），队列内重排一律使用引用身份追踪避免重复文件错位。
/// </summary>
internal static class PlaylistQueueEditor
{
    private static readonly IReadOnlyDictionary<string, PlayHistoryEntry> EmptyHistory =
        new Dictionary<string, PlayHistoryEntry>();

    internal static (string? Column, ListSortDirection Direction) ComputeNextSortState(
        bool isSmartPlaylist,
        string? currentColumn,
        ListSortDirection currentDirection,
        string requestedColumn)
    {
        if (!string.Equals(currentColumn, requestedColumn, StringComparison.Ordinal))
            return (requestedColumn, ListSortDirection.Ascending);

        if (currentDirection == ListSortDirection.Ascending)
            return (requestedColumn, ListSortDirection.Descending);

        return isSmartPlaylist
            ? (null, ListSortDirection.Ascending)
            : (requestedColumn, ListSortDirection.Ascending);
    }

    internal static int RestoreSmartDefaultOrder(IList<Track> queue, SmartPlaylistRule rule, int currentIndex)
    {
        var currentTrack = currentIndex >= 0 && currentIndex < queue.Count ? queue[currentIndex] : null;
        var restored = SmartPlaylistEvaluator.Evaluate(rule, queue.ToArray(), EmptyHistory, DateTime.UtcNow);
        if (queue is BatchObservableCollection<Track> batch)
        {
            batch.ReplaceAll(restored);
        }
        else
        {
            queue.Clear();
            foreach (var item in restored)
                queue.Add(item);
        }
        return currentTrack is null ? -1 : FindTrackIndexByReference(queue, currentTrack);
    }

    internal static int SortQueue(
        IList<Track> queue,
        string column,
        ListSortDirection direction,
        int currentIndex)
    {
        ArgumentNullException.ThrowIfNull(queue);

        var currentTrack = currentIndex >= 0 && currentIndex < queue.Count
            ? queue[currentIndex]
            : null;

        var sorted = direction == ListSortDirection.Ascending
            ? queue.OrderBy(t => GetSortKey(t, column)).ToList()
            : queue.OrderByDescending(t => GetSortKey(t, column)).ToList();

        if (queue is BatchObservableCollection<Track> batch)
        {
            batch.ReplaceAll(sorted);
        }
        else
        {
            queue.Clear();
            foreach (var item in sorted)
                queue.Add(item);
        }

        return currentTrack is null
            ? -1
            : FindTrackIndexByReference(queue, currentTrack);
    }

    internal static bool AreIndicesInRange(int queueCount, IReadOnlyList<int> indices)
    {
        foreach (var i in indices)
        {
            if (i < 0 || i >= queueCount)
                return false;
        }
        return true;
    }

    /// <summary>
    /// 队列内拖拽重排，严格按 ReferenceEquals / ReferenceEqualityComparer.Instance
    /// 回找 currentIndex 与 Shuffle 历史集合。
    /// </summary>
    internal static int MoveTracksByReference(
        IList<Track> queue,
        MoveTracksArgs? args,
        int currentIndex,
        PlaylistPlaybackOrder? playbackOrder = null)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (args?.SourceIndices is not { Count: > 0 } sources)
            return currentIndex;

        var moving = new List<Track>(sources.Count);
        foreach (var i in sources)
        {
            if (i < 0 || i >= queue.Count)
                return currentIndex;
            moving.Add(queue[i]);
        }

        var currentTrackObj = currentIndex >= 0 && currentIndex < queue.Count
            ? queue[currentIndex]
            : null;

        var readOnlyQueue = queue as IReadOnlyList<Track> ?? queue.ToList();
        var historyObjs = playbackOrder?.SnapshotHistoryByReference(readOnlyQueue);

        int adjustedTarget = args.TargetIndex;
        foreach (var i in sources)
        {
            if (i < args.TargetIndex)
                adjustedTarget--;
        }
        if (adjustedTarget < 0)
            adjustedTarget = 0;

        foreach (var i in sources.OrderByDescending(x => x))
            queue.RemoveAt(i);

        if (adjustedTarget > queue.Count)
            adjustedTarget = queue.Count;
        for (int k = 0; k < moving.Count; k++)
            queue.Insert(adjustedTarget + k, moving[k]);

        var updatedReadOnly = queue as IReadOnlyList<Track> ?? queue.ToList();
        int newCurrentIndex = currentTrackObj is null
            ? -1
            : FindTrackIndexByReference(updatedReadOnly, currentTrackObj);

        if (playbackOrder is not null && historyObjs is not null)
            playbackOrder.RemapByReference(updatedReadOnly, historyObjs);

        return newCurrentIndex;
    }

    internal static int AdjustCurrentIndexAfterRemoval(
        int removedIndex,
        int currentIndex,
        bool isActiveAndPlayingUpNext,
        out bool shouldUnloadCurrent)
    {
        shouldUnloadCurrent = false;
        if (removedIndex == currentIndex)
        {
            if (isActiveAndPlayingUpNext)
                return removedIndex - 1;

            shouldUnloadCurrent = true;
            return -1;
        }

        return removedIndex < currentIndex ? currentIndex - 1 : currentIndex;
    }

    /// <summary>把过滤前的 CurrentIndex 映射到过滤后的索引（原项丢失时优先向后滑）。</summary>
    internal static int MapCurrentIndexAfterFilter(
        IReadOnlyList<string> originalItems,
        IReadOnlyList<string> survivingPaths,
        int originalIndex)
    {
        if (survivingPaths.Count == 0)
            return -1;
        if (originalIndex < 0 || originalIndex >= originalItems.Count)
            return 0;

        var originalPath = originalItems[originalIndex];
        if (CueSheetCache.Exists(originalPath))
        {
            var idx = IndexOf(survivingPaths, originalPath);
            if (idx >= 0)
                return idx;
        }

        for (int i = originalIndex + 1; i < originalItems.Count; i++)
        {
            var idx = IndexOf(survivingPaths, originalItems[i]);
            if (idx >= 0)
                return idx;
        }

        for (int i = originalIndex - 1; i >= 0; i--)
        {
            var idx = IndexOf(survivingPaths, originalItems[i]);
            if (idx >= 0)
                return idx;
        }

        return 0;
    }

    internal static int FindTrackIndexByReference(IList<Track> queue, Track target)
    {
        for (int i = 0; i < queue.Count; i++)
        {
            if (ReferenceEquals(queue[i], target))
                return i;
        }
        return -1;
    }

    internal static int FindTrackIndexByReference(IReadOnlyList<Track> queue, Track target)
    {
        for (int i = 0; i < queue.Count; i++)
        {
            if (ReferenceEquals(queue[i], target))
                return i;
        }
        return -1;
    }

    internal static int FindTrackIndexByPathNearCurrent(IReadOnlyList<Track> queue, string filePath, int startIndex)
    {
        if (queue.Count == 0)
            return -1;

        int start = startIndex >= 0 && startIndex < queue.Count ? startIndex : 0;
        for (int offset = 0; offset < queue.Count; offset++)
        {
            int idx = (start + offset) % queue.Count;
            if (string.Equals(queue[idx].FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                return idx;
        }
        return -1;
    }

    private static object? GetSortKey(Track t, string column) => column switch
    {
        "TrackNumber" => t.TrackNumber ?? 0,
        "Title"       => t.Title,
        "Artist"      => t.Artist ?? "",
        "Album"       => t.Album ?? "",
        "Duration"    => t.Duration,
        _             => null
    };

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == value)
                return i;
        }
        return -1;
    }
}
