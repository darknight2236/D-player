using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

public partial class PlayerViewModel
{
    private readonly ILyricsService? _lyricsService;
    private LyricsDocument _currentLyrics = LyricsDocument.Empty;
    private CancellationTokenSource? _lyricsLoadCts;
    private long _lyricsLoadVersion;
    private string? _loadedLyricsTrackPath;

    // ====== Phase 37: 本地歌词与右栏折叠封面 ======

    [ObservableProperty]
    private IReadOnlyList<LyricLineItem> _lyricItems = Array.Empty<LyricLineItem>();

    [ObservableProperty]
    private int _activeLyricIndex = -1;

    [ObservableProperty]
    private bool _hasLyrics;

    [ObservableProperty]
    private bool _isSyncedLyrics;

    [ObservableProperty]
    private LyricsSource _lyricsSource = LyricsSource.None;

    [ObservableProperty]
    private bool _isCoverCollapsed;

    /// <summary>收起封面态单行副信息：自动拼接非空的艺术家、采样率与已生效响度增益，避免多余分隔符。</summary>
    public string CollapsedSubtitleText
    {
        get
        {
            var parts = new List<string>(3);
            var artist = CurrentTrack?.Artist?.Trim();
            if (!string.IsNullOrEmpty(artist))
                parts.Add(artist);

            var sampleRate = SampleRateText?.Trim();
            if (!string.IsNullOrEmpty(sampleRate))
                parts.Add(sampleRate);

            if (ShowReplayGainStatus)
                parts.Add(ReplayGainCollapsedSuffix);

            return parts.Count == 0 ? string.Empty : string.Join(" · ", parts);
        }
    }

    private void LoadLyricsPreferences(AppSettings settings)
    {
        IsCoverCollapsed = settings.TrackInfoCoverCollapsed;
    }

    partial void OnIsCoverCollapsedChanged(bool value)
    {
        if (_isInitializing || _suppressPersistence)
            return;

        _ = _persistence.UpdateAsync(s => s with { TrackInfoCoverCollapsed = value });
    }

    [RelayCommand]
    private void ToggleCoverCollapsed() => IsCoverCollapsed = !IsCoverCollapsed;

    [RelayCommand]
    private void SeekToLyricLine(LyricLineItem? item)
    {
        if (!IsSyncedLyrics || item?.Timestamp is not { } timestamp)
            return;

        SeekTo(timestamp);
    }

    /// <summary>强制重新加载当前曲目歌词（如用户在设置中修改了自定义歌词搜索目录）。</summary>
    public void ReloadCurrentLyrics()
    {
        if (_disposed || CurrentTrack is null)
            return;

        _loadedLyricsTrackPath = null;
        OnCurrentTrackChangedForLyrics(CurrentTrack);
    }

    private void OnCurrentTrackChangedForLyrics(Track? track)
    {
        if (track is null || string.IsNullOrWhiteSpace(track.FilePath))
        {
            CancelPendingLyricsLoad();
            _loadedLyricsTrackPath = null;
            ClearLyricsState();
            return;
        }

        if (string.Equals(track.FilePath, _loadedLyricsTrackPath, StringComparison.OrdinalIgnoreCase))
        {
            UpdateActiveLyricIndex(Position);
            return;
        }

        CancelPendingLyricsLoad();
        _loadedLyricsTrackPath = track.FilePath;
        ClearLyricsState();

        if (_lyricsService is null || _disposed)
            return;

        var version = _lyricsLoadVersion;
        var cts = new CancellationTokenSource();
        _lyricsLoadCts = cts;
        var captureCtx = SynchronizationContext.Current ?? _syncContext;

        _ = LoadLyricsAsync(track.FilePath, version, captureCtx, cts);
    }

    private async Task LoadLyricsAsync(
        string filePath,
        long version,
        SynchronizationContext? captureCtx,
        CancellationTokenSource cts)
    {
        try
        {
            var document = await _lyricsService!.LoadAsync(filePath, cts.Token).ConfigureAwait(false);
            if (_disposed || cts.IsCancellationRequested || version != _lyricsLoadVersion)
                return;

            if (captureCtx is not null && SynchronizationContext.Current != captureCtx)
            {
                captureCtx.Post(_ => ApplyLoadedLyrics(filePath, version, document), null);
                return;
            }

            ApplyLoadedLyrics(filePath, version, document);
        }
        catch (OperationCanceledException)
        {
            // Expected on track switch or cleanup
        }
        catch
        {
            // LyricsService never throws IO/parse errors; guard defensively against custom impls
        }
        finally
        {
            Interlocked.CompareExchange(ref _lyricsLoadCts, null, cts);
            cts.Dispose();
        }
    }

    private void ApplyLoadedLyrics(string filePath, long version, LyricsDocument document)
    {
        if (_disposed ||
            version != _lyricsLoadVersion ||
            !string.Equals(CurrentTrack?.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _currentLyrics = document ?? LyricsDocument.Empty;
        if (!_currentLyrics.HasLyrics)
        {
            ClearLyricsState();
            return;
        }

        var items = new LyricLineItem[_currentLyrics.Lines.Count];
        for (int i = 0; i < _currentLyrics.Lines.Count; i++)
        {
            var line = _currentLyrics.Lines[i];
            items[i] = new LyricLineItem(i, line.Timestamp, line.PrimaryText, line.SecondaryText);
        }

        ActiveLyricIndex = -1;
        LyricsSource = _currentLyrics.Source;
        IsSyncedLyrics = _currentLyrics.Kind == LyricsKind.Synced;
        LyricItems = items;
        HasLyrics = true;

        UpdateActiveLyricIndex(Position);
    }

    private void ClearLyricsState()
    {
        _currentLyrics = LyricsDocument.Empty;
        if (ActiveLyricIndex >= 0 && ActiveLyricIndex < LyricItems.Count)
            LyricItems[ActiveLyricIndex].IsActive = false;

        ActiveLyricIndex = -1;
        HasLyrics = false;
        IsSyncedLyrics = false;
        LyricsSource = LyricsSource.None;
        LyricItems = Array.Empty<LyricLineItem>();
    }

    private void UpdateActiveLyricIndex(TimeSpan position)
    {
        if (!IsSyncedLyrics || LyricItems.Count == 0)
            return;

        int next = _currentLyrics.FindActiveLineIndex(position);
        if (next == ActiveLyricIndex)
            return;

        if (ActiveLyricIndex >= 0 && ActiveLyricIndex < LyricItems.Count)
            LyricItems[ActiveLyricIndex].IsActive = false;

        if (next >= 0 && next < LyricItems.Count)
            LyricItems[next].IsActive = true;

        ActiveLyricIndex = next;
    }

    private void CancelPendingLyricsLoad()
    {
        _lyricsLoadVersion++;
        var cts = Interlocked.Exchange(ref _lyricsLoadCts, null);
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed by completing task finally block
        }
    }

    private void CleanupLyrics()
    {
        CancelPendingLyricsLoad();
    }
}
