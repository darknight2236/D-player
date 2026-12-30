using System.Collections.ObjectModel;
using DPlayer.Models;

namespace DPlayer.ViewModels;

/// <summary>
/// PlaylistViewModel 纯视图投影过滤分部（Phase 48）：
/// 不改动底层 Queue 与 queue.json，仅维护 DisplayTracks 与双向真实下标映射。
/// </summary>
public partial class PlaylistViewModel
{
    private readonly BatchObservableCollection<Track> _displayTracks = new();
    private PlaylistFilterSnapshot _filterSnapshot = new(
        string.Empty,
        false,
        Array.Empty<Track>(),
        Array.Empty<int>());
    private string _filterQuery = string.Empty;
    private bool _isFilterBoxExpanded;

    /// <summary>供 UI 绑定的只读投影集合；未过滤时镜像 Queue。</summary>
    public ObservableCollection<Track> DisplayTracks => _displayTracks;

    /// <summary>会话级过滤关键词（不写入 ToRecord / queue.json）。</summary>
    public string FilterQuery
    {
        get => _filterQuery;
        set
        {
            var next = value ?? string.Empty;
            if (string.Equals(_filterQuery, next, StringComparison.Ordinal))
                return;

            _filterQuery = next;
            OnPropertyChanged(nameof(FilterQuery));

            if (!string.IsNullOrWhiteSpace(next) && !_isFilterBoxExpanded)
            {
                _isFilterBoxExpanded = true;
                OnPropertyChanged(nameof(IsFilterBoxExpanded));
            }

            RebuildFilterProjection();
        }
    }

    /// <summary>会话级过滤输入框展开状态；过滤激活期间不可单独收起，须经 ClearAndCollapseFilter 清空。</summary>
    public bool IsFilterBoxExpanded => _isFilterBoxExpanded;

    public bool IsFilterActive => !string.IsNullOrWhiteSpace(_filterQuery);

    public string FilterMatchSummaryText =>
        IsFilterActive ? $"{_displayTracks.Count} / {Queue.Count}" : string.Empty;

    public bool ShowFilterEmptyState =>
        IsFilterActive && Queue.Count > 0 && _displayTracks.Count == 0;

    public string FilterEmptyStateText =>
        ShowFilterEmptyState
            ? $"没有匹配「{PlaylistFilterMatcher.NormalizeQuery(_filterQuery)}」的曲目"
            : string.Empty;

    public int MapDisplayIndexToQueueIndex(int displayIndex)
        => _filterSnapshot.MapDisplayIndexToQueueIndex(displayIndex);

    public int MapQueueIndexToDisplayIndex(int queueIndex)
        => _filterSnapshot.MapQueueIndexToDisplayIndex(queueIndex, Queue.Count);

    public void ExpandFilterBox()
    {
        if (_isFilterBoxExpanded)
            return;

        _isFilterBoxExpanded = true;
        OnPropertyChanged(nameof(IsFilterBoxExpanded));
    }

    /// <summary>
    /// 两段式清空/收起：若仍有输入文本则先清空并保持展开（返回 true）；
    /// 若已空且处于展开态则收起（返回 false）。
    /// </summary>
    public bool ClearOrCollapseFilter()
    {
        if (_filterQuery.Length > 0)
        {
            FilterQuery = string.Empty;
            ExpandFilterBox();
            return true;
        }

        if (_isFilterBoxExpanded)
        {
            _isFilterBoxExpanded = false;
            OnPropertyChanged(nameof(IsFilterBoxExpanded));
        }

        return false;
    }

    /// <summary>一步清空过滤文本并收起输入框。</summary>
    public void ClearAndCollapseFilter()
    {
        if (_filterQuery.Length > 0)
            FilterQuery = string.Empty;

        if (_isFilterBoxExpanded)
        {
            _isFilterBoxExpanded = false;
            OnPropertyChanged(nameof(IsFilterBoxExpanded));
        }
    }

    private void RebuildFilterProjection()
    {
        _filterSnapshot = PlaylistFilterMatcher.Build(_queue, _filterQuery);
        _displayTracks.ReplaceAll(_filterSnapshot.DisplayTracks);

        OnPropertyChanged(nameof(IsFilterActive));
        OnPropertyChanged(nameof(FilterMatchSummaryText));
        OnPropertyChanged(nameof(ShowFilterEmptyState));
        OnPropertyChanged(nameof(FilterEmptyStateText));
    }
}
