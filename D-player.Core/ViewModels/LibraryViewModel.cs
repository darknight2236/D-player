using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.Services.PlayHistory;

namespace DPlayer.ViewModels;

/// <summary>
/// 多根目录音乐库门面：组合索引、搜索、封面加载与导航协作者，
/// 所有 ObservableCollection 更新都回到构造时捕获的 UI 上下文。
/// </summary>
public sealed partial class LibraryViewModel : ObservableObject
{
    private readonly ISettingsPersistence _settingsPersistence;
    private readonly IPlayHistoryService? _playHistory;
    private readonly SynchronizationContext _syncContext;
    private readonly PlaylistsViewModel _playlists;
    private readonly LibraryIndexCoordinator _index;
    private readonly LibrarySearchCoordinator _search;
    private readonly LibraryCoverLoader _covers;
    private readonly LibraryNavigationState _navigation;
    private readonly Lock _cleanupGate = new();
    private readonly OneShotCleanup _cleanup = new();
    private bool _statusReady;
    private volatile bool _cleaned;

    private readonly BatchObservableCollection<LibraryArtist> _artists = new();
    private readonly BatchObservableCollection<LibraryAlbum> _albums = new();

    public ObservableCollection<LibraryArtist> Artists => _artists;
    public ObservableCollection<LibraryAlbum> Albums => _albums;

    public LibraryPage Page { get => _navigation.Page; set => _navigation.Page = value; }
    public LibraryArtist? SelectedArtist { get => _navigation.SelectedArtist; set => _navigation.SelectedArtist = value; }
    public LibraryAlbum? SelectedAlbum { get => _navigation.SelectedAlbum; set => _navigation.SelectedAlbum = value; }

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(HasStatusText))] private string _statusText = string.Empty;
    [ObservableProperty] private int _unavailableRootCount;
    [ObservableProperty] private bool _hasLibraryRoots;

    public string SearchQuery => _search.SearchQuery;
    public LibrarySearchResults SearchResults => _search.SearchResults;
    public string SearchMessage => _search.SearchMessage;

    public bool IsArtistsPage => Page == LibraryPage.Artists;
    public bool IsAlbumsPage => Page == LibraryPage.Albums;
    public bool IsArtistDetailPage => Page == LibraryPage.ArtistDetail;
    public bool IsAlbumDetailPage => Page == LibraryPage.AlbumDetail;
    public bool IsSearchPage => Page == LibraryPage.Search;
    public bool CanGoBack => Page is LibraryPage.ArtistDetail or LibraryPage.AlbumDetail or LibraryPage.Search;
    public bool IsEmpty => Artists.Count == 0;
    public bool ShowLibraryEmptyState => IsEmpty && !IsSearchPage;
    public bool HasStatusText => StatusText.Length > 0;
    public string EmptyStateText =>
        !HasLibraryRoots ? "还没有音乐库文件夹"
        : IsScanning ? "正在扫描音乐库…"
        : "未找到音频文件";

    public string HeaderTitle => Page switch
    {
        LibraryPage.Artists => "艺术家",
        LibraryPage.Albums => "专辑",
        LibraryPage.ArtistDetail => SelectedArtist?.Name ?? "艺术家",
        LibraryPage.AlbumDetail => SelectedAlbum?.Title ?? "专辑",
        LibraryPage.Search => "搜索",
        _ => string.Empty,
    };

    /// <summary>所有根目录缓存条目的拷贝快照（路径 → 条目），供启动时回填库播放队列。</summary>
    public IReadOnlyDictionary<string, LibraryCacheEntry> CachedEntriesByPath
        => _index.CreateCachedEntriesSnapshot();

    public IReadOnlyList<Track> GetTracksSnapshot() => _index.CreateTracksSnapshot();

    internal event Action? IndexUpdated;
    internal event Action<bool>? ScanningStateChanged;

    public LibraryViewModel(
        ISettingsPersistence settings, ILibraryRootScanner rootScanner, ILibraryCache cache,
        ITrackMetadataReader metadataReader, PlaylistsViewModel playlists,
        ILibraryWatcher watcher, TimeProvider clock,
        IPlayHistoryService? playHistoryService = null)
    {
        _settingsPersistence = settings ?? throw new ArgumentNullException(nameof(settings));
        _playHistory = playHistoryService;
        _playlists = playlists ?? throw new ArgumentNullException(nameof(playlists));
        _syncContext = SynchronizationContext.Current ?? new SynchronizationContext();
        _navigation = new LibraryNavigationState(OnNavigationPropertyChanged);
        _covers = new LibraryCoverLoader(
            metadataReader,
            _syncContext,
            isProtected: album => ReferenceEquals(album, SelectedAlbum));
        _index = new LibraryIndexCoordinator(
            settings, rootScanner, cache, watcher, clock, _syncContext,
            isScanning => IsScanning = isScanning, ApplyIndexUpdate);
        _search = new LibrarySearchCoordinator(
            clock, _syncContext, _index.LifetimeToken, BuildSearchSnapshot,
            () => _index.LibraryVersion, () => IsSearchPage, OnPropertyChanged);
        if (_playHistory is not null)
            _playHistory.HistoryChanged += OnPlayHistoryChanged;
    }

    /// <summary>对话框的选择集；容器集合的只读视图，不复制、不排序。</summary>
    public IReadOnlyList<PlaylistViewModel> Playlists => _playlists.Playlists;

    public bool AddTracksToPlaylist(PlaylistViewModel target, IReadOnlyList<Track> tracks)
        => _playlists.AppendTracks(target, tracks);

    public PlaylistViewModel? AddTracksToNewPlaylist(string? name, IReadOnlyList<Track> tracks)
        => _playlists.CreatePlaylistWithTracks(name, tracks);

    public void EnqueueNext(IReadOnlyList<Track> tracks) => _playlists.EnqueueNext(tracks);
    public void EnqueueLast(IReadOnlyList<Track> tracks) => _playlists.EnqueueLast(tracks);

    public Task InitializeAsync()
    {
        lock (_cleanupGate) return _cleaned ? Task.CompletedTask : InitializeCoreAsync();
    }

    private async Task InitializeCoreAsync()
    {
        await HydrateSortPreferencesAsync().ConfigureAwait(false);
        if (_playHistory is not null)
        {
            lock (_cleanupGate)
            {
                if (_cleaned) return;
            }
            await _playHistory.EnsureInitializedAsync().ConfigureAwait(false);
        }

        Task indexInitTask;
        lock (_cleanupGate)
        {
            if (_cleaned) return;
            indexInitTask = _index.InitializeFromCacheAsync();
        }
        await indexInitTask.ConfigureAwait(false);
    }

    /// <summary>后台逐根扫描；由 MainViewModel fire-and-forget。不启动 watcher。</summary>
    public Task ScanInBackgroundAsync()
    {
        lock (_cleanupGate) return _cleaned ? Task.CompletedTask : _index.ScanInBackgroundAsync();
    }

    public Task StartMonitoringAsync()
    {
        lock (_cleanupGate) return _cleaned ? Task.CompletedTask : _index.StartWatchingAsync();
    }

    /// <summary>重新读设置、重载缓存并扫描；手动刷新用。</summary>
    public Task RefreshAsync() => _index.RefreshFromSettingsAsync(forceEvenIfUnchanged: true);

    /// <summary>设置保存后调用：只有库根集合变化时才重扫。</summary>
    public async Task RefreshIfRootsChangedAsync()
        => await _index.RefreshFromSettingsAsync(forceEvenIfUnchanged: false).ConfigureAwait(false);

    public Task CleanupAsync()
        => _cleanup.RunAsync(CompleteCleanupAsync, onFirst: () =>
        {
            lock (_cleanupGate)
            {
                _cleaned = true;
                if (_playHistory is not null)
                    _playHistory.HistoryChanged -= OnPlayHistoryChanged;
                _index.BeginCleanup();
                _search.BeginCleanup();
                _covers.BeginCleanup();
            }
        });

    public void ShowArtists()
    {
        ClearSearchForNavigation();
        Page = LibraryPage.Artists;
    }

    public void ShowAlbums()
    {
        ClearSearchForNavigation();
        Page = LibraryPage.Albums;
    }

    public void OpenArtist(LibraryArtist artist) => _navigation.OpenArtist(artist);

    public void OpenAlbum(LibraryAlbum album, bool fromArtist)
    {
        _navigation.OpenAlbum(album, fromArtist);
        _ = EnsureCoverAsync(album);
    }

    public void Back()
    {
        if (Page == LibraryPage.Search) { ClearSearch(); return; }
        _navigation.NavigateBack();
    }

    public Task UpdateSearchAsync(string query)
    {
        if (_cleaned) return Task.CompletedTask;
        query ??= string.Empty;
        if (string.IsNullOrWhiteSpace(query)) { ClearSearch(); return Task.CompletedTask; }
        if (!IsSearchPage) _navigation.EnterSearch();
        return _search.UpdateQueryAsync(query);
    }

    public void ClearSearch()
    {
        if (_cleaned) return;
        _search.CancelAndClear();
        if (Page == LibraryPage.Search &&
            _navigation.RestoreSearchReturn(Artists, Albums) is { } restoredAlbum)
        {
            _ = EnsureCoverAsync(restoredAlbum);
        }
        _navigation.ClearSearchReturn();
    }

    public void OpenSearchArtist(LibraryArtist artist)
    {
        var current = Artists.FirstOrDefault(c =>
            string.Equals(c.Name, artist.Name, StringComparison.CurrentCultureIgnoreCase));
        if (current is null) return;
        ClearSearchForNavigation();
        OpenArtist(current);
    }

    public void OpenSearchAlbum(LibraryAlbum album)
    {
        var key = LibraryIdentity.AlbumOf(album);
        var current = Albums.FirstOrDefault(c =>
            LibraryIdentity.AlbumComparer.Equals(LibraryIdentity.AlbumOf(c), key));
        if (current is null) return;
        ClearSearchForNavigation();
        OpenAlbum(current, fromArtist: false);
    }

    public async Task PlaySearchTrackAsync(Track track)
    {
        if (_cleaned) return;
        var album = Albums.FirstOrDefault(candidate => candidate.Tracks.Any(item =>
            string.Equals(item.FilePath, track.FilePath, StringComparison.OrdinalIgnoreCase)));
        var index = album is null ? -1 : FindTrackIndex(album.Tracks, track.FilePath);
        if (album is null || index < 0)
        {
            _search.SearchMessage = "该曲目已不在音乐库中";
            return;
        }
        await _playlists.PlayLibraryTracksAsync(album.Tracks, index, album.Title).ConfigureAwait(true);
    }

    public LibraryNavigationSnapshot CaptureNavigation()
        => _navigation.CaptureNavigation(Artists, Albums);

    public async Task PlayAlbumAsync(LibraryAlbum album)
    {
        if (album.Tracks.Count == 0) return;
        await _playlists.PlayLibraryTracksAsync(album.Tracks, 0, album.Title).ConfigureAwait(true);
    }

    public async Task PlayArtistAsync(LibraryArtist artist)
    {
        IReadOnlyList<Track> tracks;
        if (ReferenceEquals(artist, SelectedArtist) && SelectedArtistAlbums.Count > 0)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ordered = new List<Track>();
            foreach (var album in SelectedArtistAlbums)
            {
                foreach (var track in album.Tracks)
                {
                    if (string.IsNullOrWhiteSpace(track.FilePath)) continue;
                    var key = TrackLocator.NormalizeKey(track.FilePath);
                    if (seen.Add(key))
                        ordered.Add(track);
                }
            }
            tracks = ordered;
        }
        else
        {
            tracks = artist.Tracks;
        }

        if (tracks.Count == 0) return;
        await _playlists.PlayLibraryTracksAsync(tracks, 0, artist.Name).ConfigureAwait(true);
    }

    public async Task PlayAlbumTrackAsync(LibraryAlbum album, int index)
    {
        if (album.Tracks.Count == 0) return;
        await _playlists.PlayLibraryTracksAsync(album.Tracks, index, album.Title).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task PlayAlbum(LibraryAlbum? album)
        => album is null ? Task.CompletedTask : PlayAlbumAsync(album);

    [RelayCommand]
    private Task PlayArtist(LibraryArtist? artist)
        => artist is null ? Task.CompletedTask : PlayArtistAsync(artist);

    public Task EnsureCoverAsync(LibraryAlbum album)
        => _covers.EnsureCoverAsync(album, () => _index.LibraryVersion, item => Albums.Contains(item));

    public void TouchCover(LibraryAlbum album) => _covers.Touch(album);

    private async Task CompleteCleanupAsync()
    {
        await _index.DrainAsync().ConfigureAwait(false);
        await _search.DrainAndDisposeAsync().ConfigureAwait(false);
        await _covers.DrainAndDisposeAsync().ConfigureAwait(false);
        await _index.DisposeResourcesAsync().ConfigureAwait(false);
    }

    private void ApplyIndexUpdate(LibraryIndexUpdate update)
    {
        if (update.HasLibraryRoots is { } hasRoots) HasLibraryRoots = hasRoots;
        if (update.UnavailableRootCount is { } unavailable) UnavailableRootCount = unavailable;
        if (update.Grouping is { } grouping) PublishGrouping(grouping, update.PreserveSelection);
        if (update.RecomputeSearch) _search.RecomputeAfterLibraryChange();
        if (update.UpdateStatus) StatusText = BuildStatus();
        if (update.Grouping is not null || update.HasLibraryRoots is not null)
            IndexUpdated?.Invoke();
    }

    internal void ClearSearchForNavigation()
    {
        if (_cleaned) return;
        _search.CancelAndClear();
        _navigation.ClearSearchContext();
    }

    private LibrarySearchSnapshot BuildSearchSnapshot()
        => new(_index.LibraryVersion, Artists.ToArray(), Albums.ToArray(), _index.CreateTracksSnapshot());

    private void PublishGrouping(LibraryGroupingResult result, bool preserveSelection)
    {
        var previousAlbums = new Dictionary<LibraryAlbumKey, LibraryAlbum>(LibraryIdentity.AlbumComparer);
        foreach (var album in _rawAlbums)
            previousAlbums[LibraryIdentity.AlbumOf(album)] = album;

        var selectedArtistName = preserveSelection ? SelectedArtist?.Name : null;
        LibraryAlbumKey? selectedAlbumKey = preserveSelection && SelectedAlbum is not null
            ? LibraryIdentity.AlbumOf(SelectedAlbum) : null;

        foreach (var album in result.Albums)
        {
            if (previousAlbums.TryGetValue(LibraryIdentity.AlbumOf(album), out var old) &&
                SameAlbumTracks(old.Tracks, album.Tracks))
            {
                album.CoverArt = old.CoverArt;
                album.CoverAttempted = old.CoverAttempted && old.CoverArt is not null;
                if (old.CoverArt is not null)
                    _covers.ReplaceTrackedAlbum(old, album);
            }
        }

        ApplyPendingHydratedSort();
        _rawArtists = result.Artists.ToArray();
        _rawAlbums = result.Albums.ToArray();
        ApplyArtistSort();
        ApplyAlbumSort();

        if (preserveSelection)
            _navigation.ReconcileAfterGrouping(Artists, Albums, selectedArtistName, selectedAlbumKey);

        RefreshSelectedArtistAlbums();

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowLibraryEmptyState));
        OnPropertyChanged(nameof(EmptyStateText));
    }

    private void OnNavigationPropertyChanged(string propertyName)
    {
        OnPropertyChanged(propertyName);
        OnPropertyChanged(nameof(HeaderTitle));
        if (propertyName == nameof(SelectedArtist))
        {
            RefreshSelectedArtistAlbums();
            return;
        }
        if (propertyName != nameof(Page)) return;

        OnPropertyChanged(nameof(IsArtistsPage));
        OnPropertyChanged(nameof(IsAlbumsPage));
        OnPropertyChanged(nameof(IsArtistDetailPage));
        OnPropertyChanged(nameof(IsAlbumDetailPage));
        OnPropertyChanged(nameof(IsSearchPage));
        OnPropertyChanged(nameof(ShowLibraryEmptyState));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(ShowTopBarSortControls));
        NotifyActiveTopBarSortProperties();
        if (_statusReady) StatusText = FormatStatusForCurrentPage();
    }

    private string BuildStatus()
    {
        _statusReady = true;
        return FormatStatusForCurrentPage();
    }

    private string FormatStatusForCurrentPage()
    {
        var metrics = _index.GetStatusMetrics();
        var parts = new List<string>(5);
        if (Page is LibraryPage.Artists or LibraryPage.Albums)
            parts.Add($"{Artists.Count} 位艺术家 · {Albums.Count} 张专辑 · {metrics.TrackCount} 首");
        if (UnavailableRootCount > 0) parts.Add($"{UnavailableRootCount} 个文件夹不可用");
        if (metrics.WatchUnavailableCount > 0) parts.Add("部分文件夹未能自动监控，请手动刷新");
        if (metrics.CacheWriteFailedCount > 0) parts.Add($"{metrics.CacheWriteFailedCount} 个缓存未保存");
        if (metrics.RefreshErrorCount > 0) parts.Add("刷新失败");
        return string.Join(" · ", parts);
    }

    partial void OnIsScanningChanged(bool value)
    {
        OnPropertyChanged(nameof(EmptyStateText));
        ScanningStateChanged?.Invoke(value);
    }
    partial void OnHasLibraryRootsChanged(bool value) => OnPropertyChanged(nameof(EmptyStateText));

    private static int FindTrackIndex(IReadOnlyList<Track> tracks, string filePath)
    {
        for (var i = 0; i < tracks.Count; i++)
            if (string.Equals(tracks[i].FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    private static bool SameAlbumTracks(IReadOnlyList<Track> left, IReadOnlyList<Track> right)
    {
        if (left.Count != right.Count) return false;
        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (!string.Equals(a.FilePath, b.FilePath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.Title, b.Title, StringComparison.Ordinal) ||
                !string.Equals(a.Artist, b.Artist, StringComparison.Ordinal) ||
                !string.Equals(a.Album, b.Album, StringComparison.Ordinal) ||
                a.Duration != b.Duration || a.SampleRate != b.SampleRate ||
                a.TrackNumber != b.TrackNumber || a.DiscNumber != b.DiscNumber)
                return false;
        }
        return true;
    }
}
