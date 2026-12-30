using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;
using DPlayer.Models;
using DPlayer.Services;
using DPlayer.ViewModels;
using DPlayer.Views.Animation;
using DPlayer.Views.Dialogs;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

internal sealed record LibrarySearchRow(string Group, object Item);

/// <summary>
/// 音乐库搜索子视图：封装搜索框（含 IME 组合态守卫）、清空操作与分组虚拟化搜索结果列表。
/// 通过 MainContent 承载常规页面内容，保证搜索栏持久可见且控件可独立挂载测试。
/// </summary>
public partial class LibrarySearchView : UserControl
{
    private static readonly DependencyPropertyKey SearchBarHeightPropertyKey =
        DependencyProperty.RegisterReadOnly(
            nameof(SearchBarHeight),
            typeof(double),
            typeof(LibrarySearchView),
            new PropertyMetadata(44.0));

    public static readonly DependencyProperty SearchBarHeightProperty = SearchBarHeightPropertyKey.DependencyProperty;

    private readonly BatchObservableCollection<LibrarySearchRow> _searchRows = new();
    private LibraryViewModel? _vm;
    private MainViewModel? _shell;
    private PlayerViewModel? _player;
    private PlaylistsViewModel? _playlists;
    private bool _generatorHooked;
    private bool _indicatorRefreshQueued;
    private bool _isComposing;

    public double SearchBarHeight
    {
        get => (double)GetValue(SearchBarHeightProperty);
        private set => SetValue(SearchBarHeightPropertyKey, value);
    }

    public ICollectionView SearchRowsView { get; }

    internal event Action<ReplayGainScanRequest>? ReplayGainScanRequested;
    internal event Action<IReadOnlyList<MediaTrack>>? AddToPlaylistRequested;

    public LibrarySearchView()
    {
        SearchRowsView = CollectionViewSource.GetDefaultView(_searchRows);
        SearchRowsView.GroupDescriptions.Add(
            new PropertyGroupDescription(nameof(LibrarySearchRow.Group)));

        InitializeComponent();

        TextCompositionManager.AddPreviewTextInputStartHandler(SearchBox, SearchBox_CompositionStart);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(SearchBox, SearchBox_CompositionUpdate);
        TextCompositionManager.AddPreviewTextInputHandler(SearchBox, SearchBox_CompositionCommit);
        SearchBox.LostKeyboardFocus += (_, _) => _isComposing = false;

        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => { if (IsVisible) ScheduleRefreshTrackIndicator(); };
    }

    public void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    public void PlayResultsEntrance(double offsetX, double offsetY, Duration? duration = null)
        => FluentMotion.PlayEntrance(ResultsScroll, offsetX, offsetY, duration ?? FluentMotion.PageEntranceDuration);

    private void SearchBarPanel_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var height = e.NewSize.Height + SearchBarPanel.Margin.Top + SearchBarPanel.Margin.Bottom;
        if (height > 0 && Math.Abs(height - SearchBarHeight) >= 0.5)
            SearchBarHeight = height;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null)
            _vm.PropertyChanged -= OnVmPropertyChanged;

        _vm = e.NewValue as LibraryViewModel;

        if (_vm is not null)
            _vm.PropertyChanged += OnVmPropertyChanged;

        RebuildSearchRows();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachShell();
        if (!_generatorHooked)
        {
            SearchResultsList.ItemContainerGenerator.StatusChanged += OnContainersStatusChanged;
            _generatorHooked = true;
        }
        RebuildSearchRows();
        ScheduleRefreshTrackIndicator();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachShell();
        if (_generatorHooked)
        {
            SearchResultsList.ItemContainerGenerator.StatusChanged -= OnContainersStatusChanged;
            _generatorHooked = false;
        }
    }

    private void AttachShell()
    {
        var shell = Window.GetWindow(this)?.DataContext as MainViewModel;
        if (ReferenceEquals(_shell, shell)) return;

        DetachShell();
        _shell = shell;
        if (_shell is null) return;

        _player = _shell.Player;
        _playlists = _shell.Playlists;
        _player.PropertyChanged += OnPlayerPropertyChanged;
        _playlists.PropertyChanged += OnPlaylistsPropertyChanged;
        ScheduleRefreshTrackIndicator();
    }

    private void DetachShell()
    {
        if (_player is not null)
            _player.PropertyChanged -= OnPlayerPropertyChanged;
        if (_playlists is not null)
            _playlists.PropertyChanged -= OnPlaylistsPropertyChanged;
        _player = null;
        _playlists = null;
        _shell = null;
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerViewModel.CurrentTrack))
            ScheduleRefreshTrackIndicator();
    }

    private void OnPlaylistsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlaylistsViewModel.IsLibraryPlaybackActive)
            or nameof(PlaylistsViewModel.CurrentPlaylistId)
            or nameof(PlaylistsViewModel.IsPlayingUpNext))
        {
            ScheduleRefreshTrackIndicator();
        }
    }

    private void OnContainersStatusChanged(object? sender, EventArgs e)
    {
        if (SearchResultsList.ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
            ScheduleRefreshTrackIndicator();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.SearchResults))
            RebuildSearchRows();

        if (e.PropertyName is nameof(LibraryViewModel.SearchResults) or nameof(LibraryViewModel.Page))
            ScheduleRefreshTrackIndicator();
    }

    private void RebuildSearchRows()
    {
        using (SearchRowsView.DeferRefresh())
        {
            if (_vm is null)
            {
                _searchRows.ReplaceAll([]);
                return;
            }

            var results = _vm.SearchResults;
            var rows = new List<LibrarySearchRow>(
                results.Artists.Count + results.Albums.Count + results.Tracks.Count);
            foreach (var artist in results.Artists)
                rows.Add(new LibrarySearchRow("艺术家", artist));
            foreach (var album in results.Albums)
                rows.Add(new LibrarySearchRow("专辑", album));
            foreach (var track in results.Tracks)
                rows.Add(new LibrarySearchRow("曲目", track));
            _searchRows.ReplaceAll(rows);
        }

        ScheduleRefreshTrackIndicator();
    }

    private void ScheduleRefreshTrackIndicator()
    {
        if (_indicatorRefreshQueued || !IsVisible)
            return;

        _indicatorRefreshQueued = true;
        Dispatcher.BeginInvoke(RefreshTrackIndicator, DispatcherPriority.Background);
    }

    private void RefreshTrackIndicator()
    {
        _indicatorRefreshQueued = false;
        if (!IsVisible || !SearchResultsList.IsVisible || _player is null || _playlists is null)
            return;

        var currentPath = _player.CurrentTrack?.FilePath;
        var isLibraryActive = _playlists.IsLibraryPlaybackActive && !_playlists.IsPlayingUpNext;

        foreach (var row in _searchRows)
        {
            if (row.Item is not MediaTrack track) continue;
            if (SearchResultsList.ItemContainerGenerator.ContainerFromItem(row)
                is not ListBoxItem container)
                continue;

            var marker = VisualTreeHelpers.FindChildByName<Path>(container, "PART_Marker");
            if (marker is null) continue;

            marker.Visibility = isLibraryActive && currentPath is not null &&
                string.Equals(track.FilePath, currentPath, StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        _isComposing = false;
        SearchBox.Clear();
        _vm?.ClearSearch();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_vm is null || _isComposing) return;
        _ = SubmitSearchAsync();
    }

    private async Task SubmitSearchAsync()
    {
        if (_vm is null) return;
        var text = SearchBox.Text;
        if (string.Equals(text, _vm.SearchQuery, StringComparison.Ordinal)) return;
        try
        {
            await _vm.UpdateSearchAsync(text);
        }
        catch
        {
            // 搜索失败不应打断输入；结果保持上一份。
        }
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _isComposing) return;
        _vm?.ClearSearch();
        e.Handled = true;
    }

    private void SearchBox_CompositionStart(object sender, TextCompositionEventArgs e)
        => _isComposing = true;

    private void SearchBox_CompositionUpdate(object sender, TextCompositionEventArgs e)
        => _isComposing = true;

    private void SearchBox_CompositionCommit(object sender, TextCompositionEventArgs e)
    {
        if (!_isComposing) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _isComposing = false;
            _ = SubmitSearchAsync();
        }), DispatcherPriority.Input);
    }

    private void SearchResultsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (VisualTreeHelpers.FindAncestor<ListBoxItem>(source) is not null) return;
        if (VisualTreeHelpers.FindAncestor<ScrollBar>(source) is not null) return;
        SearchResultsList.SelectedItem = null;
    }

    private void SearchResults_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is not LibrarySearchRow row) return;

        switch (row.Item)
        {
            case LibraryArtist artist:
                _vm?.OpenSearchArtist(artist);
                e.Handled = true;
                break;
            case LibraryAlbum album:
                _vm?.OpenSearchAlbum(album);
                e.Handled = true;
                break;
        }
    }

    private async void SearchResults_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is LibrarySearchRow { Item: MediaTrack track } && _vm is not null)
            await _vm.PlaySearchTrackAsync(track);
    }

    private async void SearchResults_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (SearchResultsList.SelectedItem is not LibrarySearchRow row) return;

        switch (row.Item)
        {
            case LibraryArtist artist:
                _vm?.OpenSearchArtist(artist);
                e.Handled = true;
                break;
            case LibraryAlbum album:
                _vm?.OpenSearchAlbum(album);
                e.Handled = true;
                break;
            case MediaTrack track when _vm is not null:
                await _vm.PlaySearchTrackAsync(track);
                e.Handled = true;
                break;
        }
    }

    private void SearchAlbum_Loaded(object sender, RoutedEventArgs e) => EnsureSearchAlbumCover(sender);

    private void SearchAlbum_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        => EnsureSearchAlbumCover(sender);

    private void EnsureSearchAlbumCover(object sender)
    {
        if (sender is not FrameworkElement { DataContext: LibraryAlbum album } || _vm is null)
            return;

        if (album.CoverArt is not null)
            _vm.TouchCover(album);
        else
            _ = _vm.EnsureCoverAsync(album);
    }

    private void EnqueueNext_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var tracks = ResolveTracks(sender);
        if (tracks.Count > 0) _vm.EnqueueNext(tracks);
    }

    private void EnqueueLast_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var tracks = ResolveTracks(sender);
        if (tracks.Count > 0) _vm.EnqueueLast(tracks);
    }

    private void AddAlbumToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is LibraryAlbum album && album.Tracks.Count > 0)
            AddToPlaylistRequested?.Invoke(album.Tracks);
    }

    private void AddTrackToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MediaTrack track)
            AddToPlaylistRequested?.Invoke([track]);
    }

    private void ScanReplayGain_Click(object sender, RoutedEventArgs e)
    {
        var request = (sender as FrameworkElement)?.DataContext switch
        {
            LibraryAlbum album => ReplayGainContextHelper.BuildForAlbums([album]),
            LibraryArtist artist => ReplayGainContextHelper.BuildForAlbums(artist.Albums),
            MediaTrack track => ReplayGainContextHelper.BuildForSingleTrack(track),
            _ => null,
        };

        if (request is { Groups.Count: > 0 })
            ReplayGainScanRequested?.Invoke(request);
    }

    private void RevealAlbumInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is LibraryAlbum album)
            TrackPropertiesDialogLauncher.RevealAlbum(Window.GetWindow(this), album.Tracks);
    }

    private void RevealTrackInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MediaTrack track)
            TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this), [track], track);
    }

    private void OpenTrackProperties_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MediaTrack track)
            TrackPropertiesDialogLauncher.ShowForSingleTrack(Window.GetWindow(this), track);
    }

    internal IReadOnlyList<MediaTrack> GetSelectedTracksForShortcut()
        => SearchResultsList.SelectedItem switch
        {
            LibrarySearchRow { Item: MediaTrack track } => [track],
            LibrarySearchRow { Item: LibraryAlbum album } => album.Tracks,
            _ => [],
        };

    private static IReadOnlyList<MediaTrack> ResolveTracks(object sender)
        => (sender as FrameworkElement)?.DataContext switch
        {
            MediaTrack track => [track],
            LibraryAlbum album => album.Tracks,
            LibraryArtist artist => artist.Tracks,
            _ => [],
        };
}
