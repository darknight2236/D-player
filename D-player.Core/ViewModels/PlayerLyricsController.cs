using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>
/// 本地歌词加载、竞态取消、路径去重与活跃行增量翻转控制器（兼管右栏封面折叠偏好）。
/// </summary>
internal sealed class PlayerLyricsController : IDisposable
{
    private readonly ILyricsService? _lyricsService;
    private readonly ISettingsPersistence _persistence;
    private readonly Func<Track?> _getCurrentTrack;
    private readonly Func<TimeSpan> _getPosition;
    private readonly Func<bool> _isPersistenceSuppressed;
    private readonly SynchronizationContext? _syncContext;
    private readonly Action<string> _notifyPropertyChanged;

    private LyricsDocument _currentLyrics = LyricsDocument.Empty;
    private CancellationTokenSource? _loadCts;
    private long _loadVersion;
    private string? _loadedTrackPath;
    private IReadOnlyList<LyricLineItem> _lyricItems = Array.Empty<LyricLineItem>();
    private int _activeLyricIndex = -1;
    private volatile bool _hasLyrics;
    private bool _isSyncedLyrics;
    private LyricsSource _lyricsSource = LyricsSource.None;
    private bool _isCoverCollapsed;
    private volatile bool _disposed;

    public PlayerLyricsController(
        ILyricsService? lyricsService,
        ISettingsPersistence persistence,
        Func<Track?> getCurrentTrack,
        Func<TimeSpan> getPosition,
        Func<bool> isPersistenceSuppressed,
        SynchronizationContext? syncContext,
        Action<string> notifyPropertyChanged)
    {
        _lyricsService = lyricsService;
        _persistence = persistence;
        _getCurrentTrack = getCurrentTrack;
        _getPosition = getPosition;
        _isPersistenceSuppressed = isPersistenceSuppressed;
        _syncContext = syncContext;
        _notifyPropertyChanged = notifyPropertyChanged;
    }

    public IReadOnlyList<LyricLineItem> LyricItems
    {
        get => _lyricItems;
        set
        {
            if (ReferenceEquals(_lyricItems, value))
                return;

            _lyricItems = value;
            _notifyPropertyChanged(nameof(LyricItems));
        }
    }

    public int ActiveLyricIndex
    {
        get => _activeLyricIndex;
        set
        {
            if (_activeLyricIndex == value)
                return;

            _activeLyricIndex = value;
            _notifyPropertyChanged(nameof(ActiveLyricIndex));
        }
    }

    public bool HasLyrics
    {
        get => _hasLyrics;
        set
        {
            if (_hasLyrics == value)
                return;

            _hasLyrics = value;
            _notifyPropertyChanged(nameof(HasLyrics));
        }
    }

    public bool IsSyncedLyrics
    {
        get => _isSyncedLyrics;
        set
        {
            if (_isSyncedLyrics == value)
                return;

            _isSyncedLyrics = value;
            _notifyPropertyChanged(nameof(IsSyncedLyrics));
        }
    }

    public LyricsSource LyricsSource
    {
        get => _lyricsSource;
        set
        {
            if (_lyricsSource == value)
                return;

            _lyricsSource = value;
            _notifyPropertyChanged(nameof(LyricsSource));
        }
    }

    public bool IsCoverCollapsed
    {
        get => _isCoverCollapsed;
        set
        {
            if (_isCoverCollapsed == value)
                return;

            _isCoverCollapsed = value;
            _notifyPropertyChanged(nameof(IsCoverCollapsed));

            if (!_isPersistenceSuppressed())
                _ = _persistence.UpdateAsync(s => s with { TrackInfoCoverCollapsed = value });
        }
    }

    public void Initialize(AppSettings settings)
    {
        IsCoverCollapsed = settings.TrackInfoCoverCollapsed;
    }

    public void ToggleCoverCollapsed() => IsCoverCollapsed = !IsCoverCollapsed;

    public void ReloadCurrentLyrics()
    {
        var track = _getCurrentTrack();
        if (_disposed || track is null)
            return;

        _loadedTrackPath = null;
        OnTrackChanged(track);
    }

    public void OnTrackChanged(Track? track)
    {
        if (track is null || string.IsNullOrWhiteSpace(track.FilePath))
        {
            CancelPendingLoad();
            _loadedTrackPath = null;
            ClearState();
            return;
        }

        if (string.Equals(track.FilePath, _loadedTrackPath, StringComparison.OrdinalIgnoreCase))
        {
            UpdateActiveLine(_getPosition());
            return;
        }

        CancelPendingLoad();
        _loadedTrackPath = track.FilePath;
        ClearState();

        if (_lyricsService is null || _disposed)
            return;

        var version = Volatile.Read(ref _loadVersion);
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var captureCtx = SynchronizationContext.Current ?? _syncContext;

        _ = LoadLyricsAsync(track.FilePath, version, captureCtx, cts);
    }

    public void UpdateActiveLine(TimeSpan position)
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

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        CancelPendingLoad();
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
            if (_disposed || cts.IsCancellationRequested || version != Volatile.Read(ref _loadVersion))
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
            // 切歌或清理时预期取消
        }
        catch
        {
            // 防止自定义 ILyricsService 实现抛异常导致未观察任务崩溃
        }
        finally
        {
            Interlocked.CompareExchange(ref _loadCts, null, cts);
            cts.Dispose();
        }
    }

    private void ApplyLoadedLyrics(string filePath, long version, LyricsDocument document)
    {
        if (_disposed
            || version != Volatile.Read(ref _loadVersion)
            || !string.Equals(_getCurrentTrack()?.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _currentLyrics = document ?? LyricsDocument.Empty;
        if (!_currentLyrics.HasLyrics)
        {
            ClearState();
            return;
        }

        var items = new LyricLineItem[_currentLyrics.Lines.Count];
        for (int i = 0; i < _currentLyrics.Lines.Count; i++)
        {
            var line = _currentLyrics.Lines[i];
            items[i] = new LyricLineItem(i, line.Timestamp, line.PrimaryText, line.SecondaryText);
        }

        var isSynced = _currentLyrics.Kind == LyricsKind.Synced;
        var initialActiveIndex = isSynced && items.Length > 0
            ? _currentLyrics.FindActiveLineIndex(_getPosition())
            : -1;
        if (initialActiveIndex >= 0 && initialActiveIndex < items.Length)
            items[initialActiveIndex].IsActive = true;

        LyricsSource = _currentLyrics.Source;
        IsSyncedLyrics = isSynced;
        LyricItems = items;
        ActiveLyricIndex = initialActiveIndex;
        HasLyrics = true;
    }

    private void ClearState()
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

    private void CancelPendingLoad()
    {
        Interlocked.Increment(ref _loadVersion);
        var cts = Interlocked.Exchange(ref _loadCts, null);
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已由加载任务的 finally 块释放
        }
    }
}
