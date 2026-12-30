namespace DPlayer.Models;

/// <summary>
/// 歌单视图过滤投影快照：保留底层队列顺序并维护显示下标与真实队列下标的双向映射。
/// </summary>
public sealed record PlaylistFilterSnapshot(
    string NormalizedQuery,
    bool IsFilterActive,
    IReadOnlyList<Track> DisplayTracks,
    int[] DisplayToQueueIndices)
{
    public int MapDisplayIndexToQueueIndex(int displayIndex)
    {
        if (displayIndex < 0 || displayIndex >= DisplayTracks.Count)
            return -1;

        if (!IsFilterActive)
            return displayIndex;

        return displayIndex < DisplayToQueueIndices.Length
            ? DisplayToQueueIndices[displayIndex]
            : -1;
    }

    public int MapQueueIndexToDisplayIndex(int queueIndex, int totalQueueCount)
    {
        if (queueIndex < 0 || queueIndex >= totalQueueCount)
            return -1;

        if (!IsFilterActive)
            return queueIndex;

        var index = Array.BinarySearch(DisplayToQueueIndices, queueIndex);
        return index >= 0 ? index : -1;
    }
}

/// <summary>
/// 歌单按需过滤纯函数匹配器与工具栏宽窄切换阈值判定。
/// </summary>
public static class PlaylistFilterMatcher
{
    public const double InlineFilterBoxWidth = 210.0;
    public const double InlineFilterToolbarSafetyGap = 12.0;

    public static string NormalizeQuery(string? rawQuery)
        => string.IsNullOrWhiteSpace(rawQuery) ? string.Empty : rawQuery.Trim();

    public static bool IsMatch(Track track, string normalizedQuery)
    {
        ArgumentNullException.ThrowIfNull(track);

        if (normalizedQuery.Length == 0)
            return true;

        return ContainsIgnoreCase(track.Title, normalizedQuery)
            || ContainsIgnoreCase(track.Artist, normalizedQuery)
            || ContainsIgnoreCase(track.Album, normalizedQuery);
    }

    public static PlaylistFilterSnapshot Build(IReadOnlyList<Track> queue, string? rawQuery)
    {
        ArgumentNullException.ThrowIfNull(queue);

        var normalized = NormalizeQuery(rawQuery);
        if (normalized.Length == 0)
        {
            IReadOnlyList<Track> mirror = queue.Count == 0
                ? Array.Empty<Track>()
                : queue.ToArray();
            return new PlaylistFilterSnapshot(string.Empty, false, mirror, Array.Empty<int>());
        }

        var matchedTracks = new List<Track>();
        var matchedIndices = new List<int>();
        for (var i = 0; i < queue.Count; i++)
        {
            var track = queue[i];
            if (!IsMatch(track, normalized))
                continue;

            matchedTracks.Add(track);
            matchedIndices.Add(i);
        }

        return new PlaylistFilterSnapshot(
            normalized,
            true,
            matchedTracks,
            matchedIndices.ToArray());
    }

    public static bool ShouldUseInlineFilter(
        double toolbarActualWidth,
        double leftExpandedRequiredWidth,
        double rightAuxiliaryWidth)
    {
        if (!double.IsFinite(toolbarActualWidth)
            || !double.IsFinite(leftExpandedRequiredWidth)
            || !double.IsFinite(rightAuxiliaryWidth))
        {
            return false;
        }

        if (toolbarActualWidth <= 0 || leftExpandedRequiredWidth < 0 || rightAuxiliaryWidth < 0)
            return false;

        return toolbarActualWidth >=
            leftExpandedRequiredWidth + rightAuxiliaryWidth + InlineFilterBoxWidth + InlineFilterToolbarSafetyGap;
    }

    private static bool ContainsIgnoreCase(string? value, string normalizedQuery)
        => !string.IsNullOrEmpty(value)
            && value.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase);
}
