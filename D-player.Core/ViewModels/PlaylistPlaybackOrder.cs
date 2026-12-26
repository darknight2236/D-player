using System.Linq;
using DPlayer.Models;

namespace DPlayer.ViewModels;

/// <summary>
/// 播放顺序与 Shuffle 状态机（纯内存算法，无异步、无锁）。
/// 独占 _shuffleHistory、_random 与 _plannedShuffleTrack，供播放推进与无缝预装共享。
/// </summary>
internal sealed class PlaylistPlaybackOrder
{
    private readonly HashSet<int> _shuffleHistory = new();
    private readonly Random _random;
    private Track? _plannedShuffleTrack;

    internal PlaylistPlaybackOrder(Random? random = null)
    {
        _random = random ?? new Random();
    }

    internal bool ContainsInHistory(int index) => _shuffleHistory.Contains(index);

    internal void RecordVisited(int index) => _shuffleHistory.Add(index);

    internal void RecordTransitionVisited(int index, int queueCount, bool shuffleEnabled, RepeatMode repeatMode)
    {
        if (shuffleEnabled && _shuffleHistory.Count >= queueCount && repeatMode == RepeatMode.List)
            _shuffleHistory.Clear();
        _shuffleHistory.Add(index);
    }

    internal void ClearPlannedShuffleTrack() => _plannedShuffleTrack = null;

    /// <summary>清空随机已播历史与预抽签；传入有效 currentIndex 时将其登记为当前会话首曲。</summary>
    internal void ClearHistory(int currentIndex = -1)
    {
        _shuffleHistory.Clear();
        _plannedShuffleTrack = null;
        if (currentIndex >= 0)
            _shuffleHistory.Add(currentIndex);
    }

    /// <summary>按对象引用身份快照当前历史集合，供队列物理重排后精确回填。</summary>
    internal HashSet<Track> SnapshotHistoryByReference(IReadOnlyList<Track> queue)
    {
        var historyObjs = new HashSet<Track>(_shuffleHistory.Count, ReferenceEqualityComparer.Instance);
        foreach (var i in _shuffleHistory)
        {
            if (i >= 0 && i < queue.Count)
                historyObjs.Add(queue[i]);
        }
        return historyObjs;
    }

    /// <summary>根据对象引用集合重建 _shuffleHistory，避免重复 Track 记录的索引错位。</summary>
    internal void RemapByReference(IReadOnlyList<Track> queue, IReadOnlySet<Track> historyByReference)
    {
        _shuffleHistory.Clear();
        for (int i = 0; i < queue.Count; i++)
        {
            if (historyByReference.Contains(queue[i]))
                _shuffleHistory.Add(i);
        }
    }

    /// <summary>删除指定索引后同步收缩历史集合（移除该索引，大于它的项前移 1）。</summary>
    internal void AdjustAfterRemoval(int removedIndex)
    {
        var rebuilt = new HashSet<int>(_shuffleHistory.Count);
        foreach (var i in _shuffleHistory)
        {
            if (i == removedIndex)
                continue;
            rebuilt.Add(i > removedIndex ? i - 1 : i);
        }

        _shuffleHistory.Clear();
        foreach (var i in rebuilt)
            _shuffleHistory.Add(i);
    }

    /// <summary>
    /// 计算下一首曲目的索引。RepeatOne 的重播当前逻辑由调用方直接处理。
    /// </summary>
    internal int CalculateNextIndex(
        IReadOnlyList<Track> queue,
        int currentIndex,
        bool shuffleEnabled,
        RepeatMode repeatMode,
        int? failedIndex = null)
    {
        if (queue.Count == 0)
            return -1;

        if (shuffleEnabled)
        {
            int planned = TryConsumePlannedShuffleTrack(queue, repeatMode, failedIndex);
            if (planned >= 0)
                return planned;

            var candidates = Enumerable.Range(0, queue.Count)
                .Where(i => !_shuffleHistory.Contains(i) && i != failedIndex)
                .ToList();

            if (candidates.Count == 0)
            {
                if (repeatMode == RepeatMode.List)
                {
                    _shuffleHistory.Clear();
                    candidates = Enumerable.Range(0, queue.Count)
                        .Where(i => i != failedIndex)
                        .ToList();
                    if (candidates.Count == 0)
                        return -1;
                }
                else
                {
                    return -1;
                }
            }

            return candidates[_random.Next(candidates.Count)];
        }

        var next = currentIndex + 1;
        if (next < queue.Count)
            return next;
        return repeatMode == RepeatMode.List ? 0 : -1;
    }

    /// <summary>计算上一首索引。Shuffle 模式下直接前退或停在 0。</summary>
    internal int CalculatePrevIndex(int queueCount, int currentIndex, bool shuffleEnabled, RepeatMode repeatMode)
    {
        if (queueCount == 0)
            return -1;

        if (shuffleEnabled)
            return currentIndex > 0 ? currentIndex - 1 : 0;

        var prev = currentIndex - 1;
        if (prev >= 0)
            return prev;
        return repeatMode == RepeatMode.List ? queueCount - 1 : -1;
    }

    /// <summary>预窥下一首索引（Shuffle 模式下缓存预抽签但不提前污染 _shuffleHistory）。</summary>
    internal int PeekNextIndex(
        IReadOnlyList<Track> queue,
        int currentIndex,
        bool hasCurrentTrack,
        bool isPlayingUpNext,
        bool shuffleEnabled,
        RepeatMode repeatMode,
        bool allowEvictedCurrent = false)
    {
        if (queue.Count == 0 || (!hasCurrentTrack && !isPlayingUpNext && !allowEvictedCurrent))
        {
            _plannedShuffleTrack = null;
            return -1;
        }

        if (repeatMode == RepeatMode.One && hasCurrentTrack)
        {
            _plannedShuffleTrack = null;
            return currentIndex;
        }

        if (!shuffleEnabled)
        {
            _plannedShuffleTrack = null;
            var next = currentIndex + 1;
            if (next < queue.Count)
                return next;
            return repeatMode == RepeatMode.List ? 0 : -1;
        }

        if (_plannedShuffleTrack is { } planned)
        {
            int plannedIdx = PlaylistQueueEditor.FindTrackIndexByReference(queue, planned);
            if (plannedIdx >= 0 && IsValidShuffleCandidate(queue.Count, currentIndex, repeatMode, plannedIdx, failedIndex: null))
                return plannedIdx;
            _plannedShuffleTrack = null;
        }

        var candidates = Enumerable.Range(0, queue.Count)
            .Where(i => !_shuffleHistory.Contains(i))
            .ToList();

        if (candidates.Count == 0)
        {
            if (repeatMode != RepeatMode.List)
                return -1;

            // 下一轮循环抽签：不提前清空 _shuffleHistory，待实际切歌时再重置
            candidates = queue.Count > 1
                ? Enumerable.Range(0, queue.Count).Where(i => i != currentIndex).ToList()
                : [0];
        }

        int picked = candidates[_random.Next(candidates.Count)];
        _plannedShuffleTrack = queue[picked];
        return picked;
    }

    internal int TryConsumePlannedShuffleTrack(IReadOnlyList<Track> queue, RepeatMode repeatMode, int? failedIndex)
    {
        var planned = _plannedShuffleTrack;
        _plannedShuffleTrack = null;
        if (planned is null)
            return -1;

        int plannedIdx = PlaylistQueueEditor.FindTrackIndexByReference(queue, planned);
        if (plannedIdx < 0 || plannedIdx == failedIndex)
            return -1;

        if (!_shuffleHistory.Contains(plannedIdx))
            return plannedIdx;

        if (_shuffleHistory.Count >= queue.Count && repeatMode == RepeatMode.List)
        {
            _shuffleHistory.Clear();
            return plannedIdx;
        }

        return -1;
    }

    private bool IsValidShuffleCandidate(
        int queueCount,
        int currentIndex,
        RepeatMode repeatMode,
        int index,
        int? failedIndex)
    {
        if (index == failedIndex)
            return false;
        if (!_shuffleHistory.Contains(index))
            return true;
        return _shuffleHistory.Count >= queueCount
            && repeatMode == RepeatMode.List
            && (queueCount == 1 || index != currentIndex);
    }
}
