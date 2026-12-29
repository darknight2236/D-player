using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using DPlayer.Services;
using DPlayer.ViewModels;
using DPlayer.Views.Dialogs;

namespace DPlayer.Views.Controls;

/// <summary>
/// 左侧歌单容器侧边栏：+ 新建、− 批量删除、双击重命名、多选框选与块拖拽重排、右键菜单；
/// 活跃歌单显示矢量 ▶ 标记（PART_SidebarMarker Path, Visibility 切换）；
/// 顶部固定“音乐库 / 艺术家 / 专辑”节点。
/// </summary>
public partial class PlaylistsSidebarView : UserControl
{
    private PlaylistsViewModel? _vm;
    private MainViewModel? _shell;
    private bool _isSyncingSelection;
    private bool _containerGeneratorHooked;

    public PlaylistsSidebarView()
    {
        InitializeComponent();
        InitializeDragSelection();

        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) =>
        {
            HookShell();
            if (!_containerGeneratorHooked)
            {
                _containerGeneratorHooked = true;
                PlaylistList.ItemContainerGenerator.StatusChanged += (_, _) =>
                {
                    if (PlaylistList.ItemContainerGenerator.Status ==
                        System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
                        RefreshActiveMarker();
                };
            }
            SyncSelectionToViewedPlaylist();
            RefreshActiveMarker();
        };
        Unloaded += (_, _) =>
        {
            _dragSelector.Cancel();
            UnhookShell();
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _dragSelector.Cancel();
        if (_vm != null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.Playlists.CollectionChanged -= OnPlaylistsChanged;
            UnhookAllPlaylistVms();
        }

        _vm = e.NewValue as PlaylistsViewModel;

        if (_vm != null)
        {
            _vm.PropertyChanged += OnVmPropertyChanged;
            _vm.Playlists.CollectionChanged += OnPlaylistsChanged;
            HookAllPlaylistVms();
            SyncSelectionToViewedPlaylist();
            RefreshActiveMarker();
        }
        else
        {
            UpdateRemoveButtonState();
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlaylistsViewModel.CurrentPlaylistId)
            or nameof(PlaylistsViewModel.IsLibraryPlaybackActive))
            RefreshActiveMarker();

        if (e.PropertyName == nameof(PlaylistsViewModel.ViewedPlaylist) && !_isSyncingSelection)
            SyncSelectionToViewedPlaylist();
    }

    private void OnPlaylistsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // 新增的 VM 需要 hook，被移除的 VM 需要 unhook
        if (e.OldItems != null)
        {
            foreach (PlaylistViewModel vm in e.OldItems)
                vm.PropertyChanged -= OnPlaylistVmPropertyChanged;
        }
        if (e.NewItems != null)
        {
            foreach (PlaylistViewModel vm in e.NewItems)
                vm.PropertyChanged += OnPlaylistVmPropertyChanged;
        }
        UpdateRemoveButtonState();
        Dispatcher.BeginInvoke(new Action(RefreshActiveMarker),
            System.Windows.Threading.DispatcherPriority.Background);
    }

    private void OnPlaylistVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaylistViewModel.IsActivePlaylist))
            RefreshActiveMarker();
    }

    private void HookAllPlaylistVms()
    {
        if (_vm is null) return;
        foreach (var vm in _vm.Playlists)
            vm.PropertyChanged += OnPlaylistVmPropertyChanged;
    }

    private void UnhookAllPlaylistVms()
    {
        if (_vm is null) return;
        foreach (var vm in _vm.Playlists)
            vm.PropertyChanged -= OnPlaylistVmPropertyChanged;
    }

    /// <summary>
    /// 按 x:Name="PART_SidebarMarker" 定位每个 container 中的 Path，
    /// 根据 VM.IsActivePlaylist 切换 Visibility。
    /// </summary>
    private void RefreshActiveMarker()
    {
        if (_vm is null) return;
        PlaylistList.UpdateLayout();
        for (int i = 0; i < PlaylistList.Items.Count; i++)
        {
            if (PlaylistList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem container)
                continue;
            if (PlaylistList.Items[i] is not PlaylistViewModel vm) continue;

            var marker = VisualTreeHelpers.FindChildByName<Path>(container, "PART_SidebarMarker");
            if (marker is null) continue;
            marker.Visibility = vm.IsActivePlaylist ? Visibility.Visible : Visibility.Collapsed;
        }

        if (LibraryMarker is not null)
        {
            LibraryMarker.Visibility = _vm.IsLibraryPlaybackActive
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void SyncSelectionToViewedPlaylist()
    {
        _isSyncingSelection = true;
        try
        {
            if (_vm is null
                || _shell?.IsLibraryViewActive == true
                || _vm.ViewedPlaylist is not { } viewed
                || !_vm.Playlists.Contains(viewed))
            {
                PlaylistList.UnselectAll();
            }
            else
            {
                PlaylistList.SelectedItems.Clear();
                PlaylistList.SelectedItems.Add(viewed);
            }
        }
        finally
        {
            _isSyncingSelection = false;
        }

        UpdateRemoveButtonState();
    }

    private void ClearSelectionSilently()
    {
        _isSyncingSelection = true;
        try { PlaylistList.UnselectAll(); }
        finally { _isSyncingSelection = false; }
        UpdateRemoveButtonState();
    }

    private void UpdateRemoveButtonState()
    {
        if (RemoveBtn is null) return;
        int count = PlaylistList.SelectedItems.Count;
        RemoveBtn.IsEnabled = count > 0;
        RemoveBtn.ToolTip = count > 1 ? $"删除选中的 {count} 个歌单" : "删除选中歌单";
    }

    private List<PlaylistViewModel> GetSelectedPlaylistsInOrder()
    {
        if (_vm is null || PlaylistList.SelectedItems.Count == 0)
            return new List<PlaylistViewModel>();

        var selectedSet = new HashSet<PlaylistViewModel>(
            PlaylistList.SelectedItems.OfType<PlaylistViewModel>(),
            ReferenceEqualityComparer.Instance);
        var ordered = new List<PlaylistViewModel>(selectedSet.Count);
        foreach (var playlist in _vm.Playlists)
        {
            if (selectedSet.Contains(playlist))
                ordered.Add(playlist);
        }
        return ordered;
    }

    private List<PlaylistViewModel> ResolveContextTargets(FrameworkElement? source)
    {
        var selected = GetSelectedPlaylistsInOrder();
        if (selected.Count > 0)
            return selected;

        if (source?.DataContext is PlaylistViewModel single)
            return [single];

        return new List<PlaylistViewModel>();
    }

    private void ConfirmAndRemovePlaylists(IReadOnlyList<PlaylistViewModel> targets)
    {
        if (_vm is null || targets.Count == 0) return;

        var message = targets.Count == 1
            ? $"确定删除歌单「{targets[0].Name}」吗？此操作不可撤销。"
            : $"确定删除选中的 {targets.Count} 个歌单吗？此操作不可撤销。";

        if (!ConfirmDialog.Show(Window.GetWindow(this), "删除歌单", message)) return;

        _dragSelector.Cancel();
        _vm.RemovePlaylistsCommand.Execute(targets);

        // 若当前查看的歌单未在删除范围内，ViewedPlaylist 不会变更，主动同步侧栏高亮回当前歌单。
        if (_shell?.IsLibraryViewActive == true)
            ClearSelectionSilently();
        else
            SyncSelectionToViewedPlaylist();
    }

    // —— 事件处理 ——

    private void AddBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var result = NewPlaylistDialog.ShowCreate(Window.GetWindow(this));
        if (result is null) return;
        if (result.SmartRule is { } rule)
            _vm.CreateSmartPlaylist(result.Name, rule);
        else
            _vm.AddPlaylistCommand.Execute(result.Name);
    }

    private void RemoveBtn_Click(object sender, RoutedEventArgs e)
        => ConfirmAndRemovePlaylists(GetSelectedPlaylistsInOrder());

    private void DeleteSelectedPlaylists_Click(object sender, RoutedEventArgs e)
        => ConfirmAndRemovePlaylists(ResolveContextTargets(sender as FrameworkElement));

    private void PlaylistList_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null || e.Key != Key.Delete) return;
        var selected = GetSelectedPlaylistsInOrder();
        if (selected.Count == 0) return;

        ConfirmAndRemovePlaylists(selected);
        e.Handled = true;
    }

    /// <summary>导入播放列表文件 → 新建歌单（容器级语义，Phase 18）。</summary>
    private async void ImportBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        await PlaylistImportUi.RunDialogAsync(_vm.ImportPlaylistFileAsync, Window.GetWindow(this));
    }

    private void PlaylistList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null) return;
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item is null) return;
        if (item.DataContext is not PlaylistViewModel target) return;

        var (ok, text) = PromptDialog.Show(Window.GetWindow(this), "重命名歌单", "新名称", target.Name);
        if (!ok) return;
        _vm.RenamePlaylistCommand.Execute((target, text));
        e.Handled = true;
    }

    private void PlaylistItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem item)
            VisualTreeHelpers.PreserveMultiSelectionOnRightClick(PlaylistList, item);
    }

    private void PlaylistContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;

        var selected = ResolveContextTargets(menu);
        var count = selected.Count;
        var hasAnyTracks = selected.Any(p => p.Queue.Count > 0);

        foreach (var obj in menu.Items)
        {
            if (obj is not MenuItem menuItem) continue;
            switch (menuItem.Tag as string)
            {
                case "EditSmartRule":
                    menuItem.Visibility = count == 1 && selected[0].IsSmartPlaylist
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    break;
                case "ScanReplayGain":
                    menuItem.Header = count <= 1 ? "扫描歌单响度" : "扫描所选歌单响度";
                    menuItem.IsEnabled = hasAnyTracks;
                    break;
                case "RevealFolder":
                    menuItem.Visibility = count == 1 && selected[0].HasSourceFolder
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                    break;
                case "Delete":
                    menuItem.Header = count <= 1 ? "删除歌单" : $"删除选中的 {count} 个歌单";
                    menuItem.IsEnabled = count > 0;
                    break;
            }
        }
    }

    private void RevealPlaylistFolder_Click(object sender, RoutedEventArgs e)
    {
        var selected = ResolveContextTargets(sender as FrameworkElement);
        if (selected.Count != 1
            || selected[0] is not { HasSourceFolder: true } playlist)
            return;

        TrackPropertiesDialogLauncher.RevealFolder(Window.GetWindow(this), playlist.SourceFolder);
    }

    private void EditSmartPlaylistRule_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var selected = ResolveContextTargets(sender as FrameworkElement);
        if (selected.Count != 1
            || selected[0] is not { IsSmartPlaylist: true, SmartRule: { } currentRule } playlist)
            return;

        var result = NewPlaylistDialog.ShowEdit(Window.GetWindow(this), playlist.Name, currentRule);
        if (result?.SmartRule is { } newRule)
            _vm.UpdateSmartPlaylist(playlist, result.Name, newRule);
    }

    private void ScanPlaylistReplayGain_Click(object sender, RoutedEventArgs e)
    {
        var selected = ResolveContextTargets(sender as FrameworkElement);
        if (selected.Count == 0) return;

        var tracks = selected.SelectMany(p => p.Queue).ToList();
        if (tracks.Count == 0) return;

        var request = ReplayGainContextHelper.BuildForTracks(tracks);
        if (request.Groups.Count > 0)
            App.GetService<IReplayGainService>().EnqueueScan(request);
    }

    // —— Phase 24: 音乐库 / 歌单视图切换 ——

    private void LibraryArtists_Click(object sender, RoutedEventArgs e)
        => ShowLibrary(LibraryPage.Artists, artistsActive: true);

    private void LibraryAlbums_Click(object sender, RoutedEventArgs e)
        => ShowLibrary(LibraryPage.Albums, artistsActive: false);

    private void ShowLibrary(LibraryPage page, bool artistsActive)
    {
        // 库视图没有“查看中的歌单”，清掉侧栏选中但不清空 ViewedPlaylist，避免切回时画面空白。
        ClearSelectionSilently();

        if (Window.GetWindow(this)?.DataContext is MainViewModel main)
            main.ShowLibrary(page);

        SetLibraryNodeActive(LibraryArtistsButton, artistsActive);
        SetLibraryNodeActive(LibraryAlbumsButton, !artistsActive);
    }

    private void HookShell()
    {
        var shell = Window.GetWindow(this)?.DataContext as MainViewModel;
        if (ReferenceEquals(shell, _shell))
        {
            SyncLibraryNodeActive();
            return;
        }

        UnhookShell();
        _shell = shell;
        if (_shell is not null)
        {
            _shell.PropertyChanged += OnShellPropertyChanged;
            _shell.Library.PropertyChanged += OnLibraryPropertyChanged;
        }
        SyncLibraryNodeActive();
    }

    private void UnhookShell()
    {
        if (_shell is null) return;
        _shell.PropertyChanged -= OnShellPropertyChanged;
        _shell.Library.PropertyChanged -= OnLibraryPropertyChanged;
        _shell = null;
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.IsLibraryViewActive)) return;
        SyncLibraryNodeActive();
        if (_shell?.IsLibraryViewActive == true)
            ClearSelectionSilently();
        else if (PlaylistList.SelectedItems.Count == 0)
            SyncSelectionToViewedPlaylist();
    }

    private void OnLibraryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.Page))
            SyncLibraryNodeActive();
    }

    /// <summary>启动恢复库视图不会走点击路径，需要按 Library.Page 补亮正确的库节点；搜索态保持来源节点。</summary>
    private void SyncLibraryNodeActive()
    {
        if (_shell is null) return;

        if (!_shell.IsLibraryViewActive)
        {
            SetLibraryNodeActive(LibraryArtistsButton, false);
            SetLibraryNodeActive(LibraryAlbumsButton, false);
            return;
        }

        switch (_shell.Library.Page)
        {
            case LibraryPage.Artists:
            case LibraryPage.ArtistDetail:
                SetLibraryNodeActive(LibraryArtistsButton, true);
                SetLibraryNodeActive(LibraryAlbumsButton, false);
                break;
            case LibraryPage.Albums:
            case LibraryPage.AlbumDetail:
                SetLibraryNodeActive(LibraryArtistsButton, false);
                SetLibraryNodeActive(LibraryAlbumsButton, true);
                break;
            // Search：保留查询发起时的节点高亮
        }
    }

    private void PlaylistList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateRemoveButtonState();
        if (_isSyncingSelection || _vm is null) return;

        if (PlaylistList.SelectedItems.Count == 1
            && PlaylistList.SelectedItems[0] is PlaylistViewModel single)
        {
            _isSyncingSelection = true;
            try { _vm.ViewedPlaylist = single; }
            finally { _isSyncingSelection = false; }
            ShowPlaylistView();
            return;
        }

        if (PlaylistList.SelectedItems.Count >= 2 && _vm.ViewedPlaylist is null)
        {
            var first = GetSelectedPlaylistsInOrder().FirstOrDefault();
            if (first is not null)
            {
                _isSyncingSelection = true;
                try { _vm.ViewedPlaylist = first; }
                finally { _isSyncingSelection = false; }
            }
        }
    }

    private void ShowPlaylistView()
    {
        if (Window.GetWindow(this)?.DataContext is MainViewModel main)
            main.ShowPlaylist();

        SetLibraryNodeActive(LibraryArtistsButton, false);
        SetLibraryNodeActive(LibraryAlbumsButton, false);
    }

    /// <summary>
    /// 库节点的激活态走 Tag 而非 Background：GlassNavButtonStyle 模板把 Tag="Active" 的触发器
    /// 声明在悬停触发器之后，点亮左侧 3px NavIndicatorBrush 竖条与琉璃选中底色，避免悬停时被覆盖。
    /// </summary>
    private static void SetLibraryNodeActive(Button? node, bool active)
    {
        if (node is null) return;
        node.Tag = active ? "Active" : null;
    }
}
