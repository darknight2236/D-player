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
using DPlayer.Views.Theming;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

internal sealed record LibraryAlbumTrackRow(int Index, string DiscGroup, MediaTrack Track);

/// <summary>
/// 音乐库专辑详情子视图：封装专辑头、分碟分组虚拟化曲目列表、MarqueeDragSelector 框选、
/// 多选/整张专辑 ReplayGain 扫描与临时插队右键菜单。
/// </summary>
public partial class LibraryAlbumDetailView : UserControl
{
    private readonly BatchObservableCollection<LibraryAlbumTrackRow> _albumTrackRows = new();
    private readonly MarqueeDragSelector _dragSelector;
    private LibraryViewModel? _vm;
    private LibraryAlbum? _subscribedAlbum;
    private MainViewModel? _shell;
    private PlayerViewModel? _player;
    private PlaylistsViewModel? _playlists;
    private bool _vmSubscribed;
    private bool _themeSubscribed;
    private bool _generatorHooked;
    private bool _indicatorRefreshQueued;

    public ICollectionView AlbumTracksView { get; }

    internal event Action<ReplayGainScanRequest>? ReplayGainScanRequested;
    internal event Action<IReadOnlyList<MediaTrack>>? AddToPlaylistRequested;

    public LibraryAlbumDetailView()
    {
        AlbumTracksView = CollectionViewSource.GetDefaultView(_albumTrackRows);

        InitializeComponent();

        _dragSelector = new MarqueeDragSelector(
            AlbumTracksList,
            () => _albumTrackRows.Count,
            i => _albumTrackRows[i],
            item => item is LibraryAlbumTrackRow row ? row.Index : null);

        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) => { if (IsVisible) ScheduleRefreshTrackIndicator(); };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachVm();
        _vm = e.NewValue as LibraryViewModel;
        if (IsLoaded)
        {
            AttachVmSubscriptions();
            AttachAlbum(_vm?.SelectedAlbum);
        }

        RebuildAlbumTrackRows();
        UpdateHeroAmbientOverlay();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachShell();
        AttachVmSubscriptions();
        AttachAlbum(_vm?.SelectedAlbum);
        if (!_themeSubscribed)
        {
            ThemeManager.EffectiveThemeChanged += OnEffectiveThemeChanged;
            _themeSubscribed = true;
        }
        if (!_generatorHooked)
        {
            AlbumTracksList.ItemContainerGenerator.StatusChanged += OnContainersStatusChanged;
            _generatorHooked = true;
        }
        RebuildAlbumTrackRows();
        EnsureSelectedAlbumCover();
        UpdateHeroAmbientOverlay();
        ScheduleRefreshTrackIndicator();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _dragSelector.Cancel();
        DetachShell();
        DetachAlbum();
        if (_vm is not null && _vmSubscribed)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vmSubscribed = false;
        }
        if (_themeSubscribed)
        {
            ThemeManager.EffectiveThemeChanged -= OnEffectiveThemeChanged;
            _themeSubscribed = false;
        }
        if (_generatorHooked)
        {
            AlbumTracksList.ItemContainerGenerator.StatusChanged -= OnContainersStatusChanged;
            _generatorHooked = false;
        }
    }

    private void AttachVmSubscriptions()
    {
        if (_vm is null || _vmSubscribed)
            return;

        _vm.PropertyChanged += OnVmPropertyChanged;
        _vmSubscribed = true;
    }

    private void DetachVm()
    {
        DetachAlbum();
        if (_vm is not null && _vmSubscribed)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vmSubscribed = false;
        }
    }

    private void AttachAlbum(LibraryAlbum? album)
    {
        if (ReferenceEquals(_subscribedAlbum, album))
            return;

        DetachAlbum();
        if (album is null)
            return;

        _subscribedAlbum = album;
        _subscribedAlbum.PropertyChanged += OnAlbumPropertyChanged;
    }

    private void DetachAlbum()
    {
        if (_subscribedAlbum is null)
            return;

        _subscribedAlbum.PropertyChanged -= OnAlbumPropertyChanged;
        _subscribedAlbum = null;
    }

    private void OnAlbumPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryAlbum.CoverArt))
            DispatchUpdateHeroAmbientOverlay();
    }

    private void OnEffectiveThemeChanged(AppThemeMode _)
        => DispatchUpdateHeroAmbientOverlay();

    private void DispatchUpdateHeroAmbientOverlay()
    {
        if (Dispatcher.CheckAccess())
            UpdateHeroAmbientOverlay();
        else
            _ = Dispatcher.BeginInvoke(UpdateHeroAmbientOverlay);
    }

    private void UpdateHeroAmbientOverlay()
        => HeroAmbientOverlay.Background =
            AlbumAccentSampler.GetAmbientGlowBrush(_vm?.SelectedAlbum?.CoverArt, ThemeManager.IsDarkEffective);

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
        if (AlbumTracksList.ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
            ScheduleRefreshTrackIndicator();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.SelectedAlbum))
        {
            if (IsLoaded)
                AttachAlbum(_vm?.SelectedAlbum);
            EnsureSelectedAlbumCover();
            RebuildAlbumTrackRows();
            UpdateHeroAmbientOverlay();
        }

        if (e.PropertyName is nameof(LibraryViewModel.SelectedAlbum) or nameof(LibraryViewModel.Page))
            ScheduleRefreshTrackIndicator();
    }

    private static string FormatDiscGroup(MediaTrack track) =>
        LibraryIdentity.DiscOrderOf(track) is > 0 and var disc
            ? $"Disc {disc}"
            : "未标碟";

    private void RebuildAlbumTrackRows()
    {
        _dragSelector.Cancel();

        using (AlbumTracksView.DeferRefresh())
        {
            if (_vm?.SelectedAlbum is not { } album)
            {
                if (AlbumTracksView.GroupDescriptions.Count > 0)
                    AlbumTracksView.GroupDescriptions.Clear();
                _albumTrackRows.ReplaceAll([]);
                return;
            }

            if (album.IsMultiDisc)
            {
                if (AlbumTracksView.GroupDescriptions.Count == 0)
                {
                    AlbumTracksView.GroupDescriptions.Add(
                        new PropertyGroupDescription(nameof(LibraryAlbumTrackRow.DiscGroup)));
                }
            }
            else if (AlbumTracksView.GroupDescriptions.Count > 0)
            {
                AlbumTracksView.GroupDescriptions.Clear();
            }

            var rows = new List<LibraryAlbumTrackRow>(album.Tracks.Count);
            for (var i = 0; i < album.Tracks.Count; i++)
            {
                var track = album.Tracks[i];
                rows.Add(new LibraryAlbumTrackRow(i, FormatDiscGroup(track), track));
            }
            _albumTrackRows.ReplaceAll(rows);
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
        if (!IsVisible || _player is null || _playlists is null)
            return;

        var currentPath = _player.CurrentTrack?.FilePath;
        var isLibraryActive = _playlists.IsLibraryPlaybackActive && !_playlists.IsPlayingUpNext;

        foreach (var row in _albumTrackRows)
        {
            if (AlbumTracksList.ItemContainerGenerator.ContainerFromItem(row)
                is not ListBoxItem container)
                continue;

            var marker = VisualTreeHelpers.FindChildByName<Path>(container, "PART_Marker");
            if (marker is null) continue;

            var isCurrent = isLibraryActive
                && currentPath is not null
                && string.Equals(row.Track.FilePath, currentPath, StringComparison.OrdinalIgnoreCase);
            marker.Visibility = isCurrent ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void AlbumDetailCover_Loaded(object sender, RoutedEventArgs e) => EnsureSelectedAlbumCover();

    private void AlbumDetailCover_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        => EnsureSelectedAlbumCover();

    private void EnsureSelectedAlbumCover()
    {
        if (_vm?.SelectedAlbum is not { } album) return;
        if (album.CoverArt is not null)
            _vm.TouchCover(album);
        else
            _ = _vm.EnsureCoverAsync(album);
    }

    private void AlbumTrackItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem item)
            VisualTreeHelpers.PreserveMultiSelectionOnRightClick(AlbumTracksList, item);
    }

    private void TrackRowContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;

        var selectedTracks = CollectSelectedAlbumTracks(menu);
        var album = _vm?.SelectedAlbum;
        var count = selectedTracks.Count;
        var isFullNamedAlbum = ReplayGainContextHelper.IsFullNamedAlbumSelection(album, selectedTracks);
        var isFullAnyAlbum = count >= 2 && ReplayGainContextHelper.IsFullAlbumTrackSelection(album, selectedTracks);

        foreach (var item in menu.Items)
        {
            if (item is not MenuItem menuItem) continue;

            switch (menuItem.Tag as string)
            {
                case "ScanSelected":
                    menuItem.Header = count <= 1
                        ? "扫描曲目响度"
                        : isFullNamedAlbum
                            ? $"扫描所选专辑响度 (全部 {count} 首)"
                            : isFullAnyAlbum
                                ? $"扫描所选曲目响度 (全部 {count} 首)"
                                : $"扫描所选曲目响度 ({count} 首)";
                    break;
                case "ScanAlbum":
                    menuItem.Visibility = album is { Tracks.Count: > 0 } && !isFullAnyAlbum
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    break;
            }
        }
    }

    private async void AlbumTracksList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm?.SelectedAlbum is not { } album) return;
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is LibraryAlbumTrackRow row)
            await _vm.PlayAlbumTrackAsync(album, row.Index);
    }

    private async void AlbumTracksList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (_vm?.SelectedAlbum is not { } album) return;
        if (AlbumTracksList.SelectedItem is LibraryAlbumTrackRow row)
            await _vm.PlayAlbumTrackAsync(album, row.Index);
    }

    private void EnqueueNext_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var tracks = ResolveTracksForQueueMenu(sender);
        if (tracks.Count > 0) _vm.EnqueueNext(tracks);
    }

    private void EnqueueLast_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var tracks = ResolveTracksForQueueMenu(sender);
        if (tracks.Count > 0) _vm.EnqueueLast(tracks);
    }

    private IReadOnlyList<MediaTrack> ResolveTracksForQueueMenu(object sender)
    {
        var dataContext = (sender as FrameworkElement)?.DataContext;
        return dataContext switch
        {
            LibraryAlbumTrackRow => CollectSelectedAlbumTracks(sender),
            LibraryAlbum album => album.Tracks,
            _ when _vm?.SelectedAlbum is { Tracks.Count: > 0 } selected => selected.Tracks,
            _ => [],
        };
    }

    private void AddAlbumToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var album = (sender as FrameworkElement)?.DataContext as LibraryAlbum ?? _vm?.SelectedAlbum;
        if (album is { Tracks.Count: > 0 })
            AddToPlaylistRequested?.Invoke(album.Tracks);
    }

    private void AddTrackToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var selected = CollectSelectedAlbumTracks(sender);
        if (selected.Count > 0)
            AddToPlaylistRequested?.Invoke(selected);
    }

    private void ScanReplayGain_Click(object sender, RoutedEventArgs e)
    {
        var dataContext = (sender as FrameworkElement)?.DataContext;
        ReplayGainScanRequest? request = dataContext switch
        {
            LibraryAlbum album => ReplayGainContextHelper.BuildForAlbums([album]),
            LibraryAlbumTrackRow row => CollectSelectedAlbumTracks(sender) is { Count: > 0 } selectedTracks &&
                                        _vm?.SelectedAlbum is { } currentAlbum
                ? ReplayGainContextHelper.BuildForAlbumSelection(currentAlbum, selectedTracks)
                : ReplayGainContextHelper.BuildForSingleTrack(row.Track),
            _ when _vm?.SelectedAlbum is { Tracks.Count: > 0 } selected =>
                ReplayGainContextHelper.BuildForAlbums([selected]),
            _ => null,
        };

        if (request is { Groups.Count: > 0 })
            ReplayGainScanRequested?.Invoke(request);
    }

    private void ScanCurrentAlbumReplayGain_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.SelectedAlbum is not { Tracks.Count: > 0 } album)
            return;

        var request = ReplayGainContextHelper.BuildForAlbums([album]);
        if (request.Groups.Count > 0)
            ReplayGainScanRequested?.Invoke(request);
    }

    internal IReadOnlyList<MediaTrack> CollectSelectedAlbumTracks(object sender)
    {
        if (AlbumTracksList.SelectedItems.Count > 0)
        {
            var ordered = AlbumTracksList.SelectedItems
                .OfType<LibraryAlbumTrackRow>()
                .OrderBy(r => r.Index)
                .Select(r => r.Track)
                .ToList();
            if (ordered.Count > 0)
                return ordered;
        }

        if ((sender as FrameworkElement)?.DataContext is LibraryAlbumTrackRow row)
            return [row.Track];

        return [];
    }
}
