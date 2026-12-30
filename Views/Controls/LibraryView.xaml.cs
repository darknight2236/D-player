using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using DPlayer.ViewModels;
using DPlayer.Views.Dialogs;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

/// <summary>
/// Phase 24/40 音乐库主面板壳：艺术家列表 / 虚拟化专辑网格 / 艺术家详情 / 空态与状态行，
/// 组合 LibrarySearchView 与 LibraryAlbumDetailView 子控件，并承接共享弹窗与 ReplayGain 服务分发。
/// </summary>
public partial class LibraryView : UserControl
{
    private LibraryViewModel? _vm;

    public LibraryView()
    {
        InitializeComponent();

        SearchView.ReplayGainScanRequested += OnReplayGainScanRequested;
        SearchView.AddToPlaylistRequested += ShowAddToPlaylistDialog;
        AlbumDetailView.ReplayGainScanRequested += OnReplayGainScanRequested;
        AlbumDetailView.AddToPlaylistRequested += ShowAddToPlaylistDialog;

        InitializeMotion();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _vm = e.NewValue as LibraryViewModel;
        OnMotionDataContextChanged(_vm);
    }

    public void FocusSearch() => SearchView.FocusSearch();

    /// <summary>点击列表空白处（不是项、也不是滚动条）时清除选中高亮。</summary>
    private void LibraryList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox list) return;

        var source = e.OriginalSource as DependencyObject;
        if (VisualTreeHelpers.FindAncestor<ListBoxItem>(source) is not null) return;
        if (VisualTreeHelpers.FindAncestor<ScrollBar>(source) is not null) return;

        if (list.SelectionMode == SelectionMode.Single)
            list.SelectedItem = null;
        else
            list.UnselectAll();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => _vm?.Back();

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not null) _ = _vm.RefreshAsync();
    }

    private void ArtistsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        => OpenArtist(FindItemDataContext<LibraryArtist>(e));

    private void ArtistsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        OpenArtist(ArtistsList.SelectedItem as LibraryArtist);
    }

    private void OpenArtist(LibraryArtist? artist)
    {
        if (artist is not null) _vm?.OpenArtist(artist);
    }

    private void AlbumsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (VisualTreeHelpers.FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
            return;
        OpenAlbum(FindItemDataContext<LibraryAlbum>(e), fromArtist: false);
    }

    private void AlbumsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        OpenAlbum(((ListBox)sender).SelectedItem as LibraryAlbum, fromArtist: false);
    }

    private void ArtistAlbumsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (VisualTreeHelpers.FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
            return;
        OpenAlbum(FindItemDataContext<LibraryAlbum>(e), fromArtist: true);
    }

    private void ArtistAlbumsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        OpenAlbum(((ListBox)sender).SelectedItem as LibraryAlbum, fromArtist: true);
    }

    private void QuickPlayAlbum_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_vm is null || (sender as FrameworkElement)?.DataContext is not LibraryAlbum album)
            return;

        if (_vm.PlayAlbumCommand.CanExecute(album))
            _vm.PlayAlbumCommand.Execute(album);
    }

    private void QuickPlayAlbum_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        => e.Handled = true;

    private void OpenAlbum(LibraryAlbum? album, bool fromArtist)
    {
        if (album is not null) _vm?.OpenAlbum(album, fromArtist);
    }

    private void AddAlbumToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        var album = (sender as FrameworkElement)?.DataContext as LibraryAlbum
            ?? _vm?.SelectedAlbum;
        if (album is { Tracks.Count: > 0 })
            ShowAddToPlaylistDialog(album.Tracks);
    }

    private void ShowAddToPlaylistDialog(IReadOnlyList<MediaTrack> tracks)
    {
        if (_vm is null || tracks.Count == 0) return;

        var snapshot = tracks.ToArray();
        var result = AddToPlaylistDialog.Show(
            Window.GetWindow(this), _vm.Playlists, snapshot.Length);
        if (result is null) return;

        if (result.NewPlaylistName is { } name)
            _vm.AddTracksToNewPlaylist(name, snapshot);
        else if (result.Target is { } target)
            _vm.AddTracksToPlaylist(target, snapshot);
    }

    private void AlbumTile_Loaded(object sender, RoutedEventArgs e) => ActivateAlbumTileCover(sender);

    private void AlbumTile_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        => ActivateAlbumTileCover(sender);

    private void ActivateAlbumTileCover(object sender)
    {
        if (sender is not FrameworkElement { DataContext: LibraryAlbum album } || _vm is null)
            return;

        if (album.CoverArt is not null)
            _vm.TouchCover(album);
        else
            _ = _vm.EnsureCoverAsync(album);
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e)
        => SettingsDialogLauncher.Show(Window.GetWindow(this));

    private static T? FindItemDataContext<T>(MouseButtonEventArgs e) where T : class
    {
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        return item?.DataContext as T;
    }
}
