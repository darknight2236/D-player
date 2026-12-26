using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DPlayer.Models;
using DPlayer.ViewModels;
using MediaTrack = DPlayer.Models.Track;

namespace DPlayer.Views.Controls;

/// <summary>
/// 正在播放队列覆盖抽屉（Phase 38）：展示正在播放、可编辑 Up Next 与当前播放列表。
/// </summary>
public partial class PlayQueueDrawer : UserControl
{
    private const double DrawerShadowWidth = 10.0;
    private static readonly Duration OpenSlideDuration = TimeSpan.FromMilliseconds(240);
    private static readonly Duration OpenScrimDuration = TimeSpan.FromMilliseconds(200);
    private static readonly Duration CloseSlideDuration = TimeSpan.FromMilliseconds(190);
    private static readonly Duration CloseScrimDuration = TimeSpan.FromMilliseconds(170);
    private static readonly IEasingFunction OpenSlideEase = CreateFrozenEase(new QuarticEase { EasingMode = EasingMode.EaseOut });
    private static readonly IEasingFunction ScrimEase = CreateFrozenEase(new CubicEase { EasingMode = EasingMode.EaseOut });
    private static readonly IEasingFunction CloseSlideEase = CreateFrozenEase(new CubicEase { EasingMode = EasingMode.EaseIn });

    public static readonly DependencyProperty IsOpenProperty =
        DependencyProperty.Register(
            nameof(IsOpen),
            typeof(bool),
            typeof(PlayQueueDrawer),
            new PropertyMetadata(false, OnIsOpenChanged));

    private MainViewModel? _vm;
    private PlaylistViewModel? _hookedCurrentPlaylist;
    private bool _generatorsHooked;
    private int _animationToken;

    public PlayQueueDrawer()
    {
        InitializeComponent();
        Visibility = Visibility.Collapsed;
        IsHitTestVisible = false;
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    private static IEasingFunction CreateFrozenEase(EasingFunctionBase ease)
    {
        ease.Freeze();
        return ease;
    }

    private static void OnIsOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var drawer = (PlayQueueDrawer)d;
        if (e.NewValue is true)
            drawer.AnimateOpen();
        else
            drawer.AnimateClose();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_generatorsHooked)
        {
            _generatorsHooked = true;
            UpNextList.ItemContainerGenerator.StatusChanged += (_, _) =>
            {
                if (UpNextList.ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
                    RefreshUpNextIndices();
            };
            CurrentPlaylistList.ItemContainerGenerator.StatusChanged += (_, _) =>
            {
                if (CurrentPlaylistList.ItemContainerGenerator.Status == GeneratorStatus.ContainersGenerated)
                    RefreshCurrentPlaylistRows();
            };
        }

        if (_vm is not null)
            RefreshAllSections();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _animationToken++;
        ClearDrawerAnimations();
        VisualTreeHelpers.HideAdorner(UpNextList, ref _upNextAdorner);
        VisualTreeHelpers.HideAdorner(CurrentPlaylistList, ref _currentAdorner);
        UnhookMainVm();
    }

    private double GetHiddenSlideOffset()
    {
        var panelWidth = DrawerPanel.ActualWidth > 0 ? DrawerPanel.ActualWidth : DrawerPanel.Width;
        if (double.IsNaN(panelWidth) || panelWidth <= 0) panelWidth = 340.0;
        return panelWidth + DrawerShadowWidth;
    }

    private void ClearDrawerAnimations()
    {
        DrawerSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        DrawerSlideContainer.BeginAnimation(OpacityProperty, null);
        BackdropScrim.BeginAnimation(OpacityProperty, null);
    }

    private void AnimateOpen()
    {
        var token = ++_animationToken;
        var wasCollapsed = Visibility != Visibility.Visible;
        Visibility = Visibility.Visible;
        IsHitTestVisible = true;

        var startOffset = wasCollapsed ? GetHiddenSlideOffset() : DrawerSlideTransform.X;
        if (wasCollapsed)
        {
            ClearDrawerAnimations();
            DrawerSlideTransform.X = startOffset;
            DrawerSlideContainer.Opacity = 0.72;
            BackdropScrim.Opacity = 0.0;
        }

        var slideIn = new DoubleAnimation
        {
            From = startOffset,
            To = 0.0,
            Duration = OpenSlideDuration,
            EasingFunction = OpenSlideEase
        };
        slideIn.Completed += (_, _) =>
        {
            if (token != _animationToken || !IsOpen) return;
            // 停靠到位后卸载动画时钟，避免 HoldEnd 让抽屉内文字长期处于动画模糊态
            DrawerSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            DrawerSlideTransform.X = 0.0;
            DrawerSlideContainer.BeginAnimation(OpacityProperty, null);
            DrawerSlideContainer.Opacity = 1.0;
        };

        var panelFadeIn = new DoubleAnimation
        {
            To = 1.0,
            Duration = TimeSpan.FromMilliseconds(160),
            EasingFunction = ScrimEase
        };

        var scrimFadeIn = new DoubleAnimation
        {
            To = 1.0,
            Duration = OpenScrimDuration,
            EasingFunction = ScrimEase
        };

        DrawerSlideTransform.BeginAnimation(TranslateTransform.XProperty, slideIn, HandoffBehavior.SnapshotAndReplace);
        DrawerSlideContainer.BeginAnimation(OpacityProperty, panelFadeIn, HandoffBehavior.SnapshotAndReplace);
        BackdropScrim.BeginAnimation(OpacityProperty, scrimFadeIn, HandoffBehavior.SnapshotAndReplace);

        if (_vm is not null)
        {
            RefreshSectionVisibilitiesAndHeaders();
            Dispatcher.BeginInvoke(() =>
            {
                if (!IsOpen) return;
                RefreshUpNextIndices();
                ScrollCurrentTrackIntoView();
                RefreshCurrentPlaylistRows();
            }, DispatcherPriority.Loaded);
        }
    }

    private void AnimateClose()
    {
        var token = ++_animationToken;
        IsHitTestVisible = false;
        VisualTreeHelpers.HideAdorner(UpNextList, ref _upNextAdorner);
        VisualTreeHelpers.HideAdorner(CurrentPlaylistList, ref _currentAdorner);

        if (Visibility != Visibility.Visible)
        {
            ClearDrawerAnimations();
            DrawerSlideTransform.X = GetHiddenSlideOffset();
            BackdropScrim.Opacity = 0.0;
            return;
        }

        var targetOffset = GetHiddenSlideOffset();
        var slideOut = new DoubleAnimation
        {
            To = targetOffset,
            Duration = CloseSlideDuration,
            EasingFunction = CloseSlideEase
        };
        slideOut.Completed += (_, _) =>
        {
            if (token != _animationToken || IsOpen) return;
            ClearDrawerAnimations();
            DrawerSlideTransform.X = targetOffset;
            DrawerSlideContainer.Opacity = 1.0;
            BackdropScrim.Opacity = 0.0;
            Visibility = Visibility.Collapsed;
        };

        var panelFadeOut = new DoubleAnimation
        {
            To = 0.65,
            Duration = CloseSlideDuration,
            EasingFunction = CloseSlideEase
        };

        var scrimFadeOut = new DoubleAnimation
        {
            To = 0.0,
            Duration = CloseScrimDuration,
            EasingFunction = ScrimEase
        };

        DrawerSlideTransform.BeginAnimation(TranslateTransform.XProperty, slideOut, HandoffBehavior.SnapshotAndReplace);
        DrawerSlideContainer.BeginAnimation(OpacityProperty, panelFadeOut, HandoffBehavior.SnapshotAndReplace);
        BackdropScrim.BeginAnimation(OpacityProperty, scrimFadeOut, HandoffBehavior.SnapshotAndReplace);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UnhookMainVm();
        _vm = e.NewValue as MainViewModel;
        if (_vm is null) return;

        _vm.Player.PropertyChanged += OnPlayerPropertyChanged;
        _vm.Playlists.PropertyChanged += OnPlaylistsPropertyChanged;
        _vm.Playlists.UpNextTracks.CollectionChanged += OnUpNextCollectionChanged;
        HookCurrentPlaylist(_vm.Playlists.CurrentPlaylist);
        RefreshAllSections();
    }

    private void UnhookMainVm()
    {
        UnhookCurrentPlaylist();
        if (_vm is null) return;

        _vm.Player.PropertyChanged -= OnPlayerPropertyChanged;
        _vm.Playlists.PropertyChanged -= OnPlaylistsPropertyChanged;
        _vm.Playlists.UpNextTracks.CollectionChanged -= OnUpNextCollectionChanged;
        _vm = null;
    }

    private void HookCurrentPlaylist(PlaylistViewModel? playlist)
    {
        if (ReferenceEquals(_hookedCurrentPlaylist, playlist)) return;
        UnhookCurrentPlaylist();
        _hookedCurrentPlaylist = playlist;
        if (_hookedCurrentPlaylist is null) return;

        _hookedCurrentPlaylist.PropertyChanged += OnCurrentPlaylistPropertyChanged;
        _hookedCurrentPlaylist.Queue.CollectionChanged += OnCurrentPlaylistQueueChanged;
    }

    private void UnhookCurrentPlaylist()
    {
        if (_hookedCurrentPlaylist is null) return;
        _hookedCurrentPlaylist.PropertyChanged -= OnCurrentPlaylistPropertyChanged;
        _hookedCurrentPlaylist.Queue.CollectionChanged -= OnCurrentPlaylistQueueChanged;
        _hookedCurrentPlaylist = null;
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerViewModel.CurrentTrack))
            RefreshSectionVisibilitiesAndHeaders();
    }

    private void OnPlaylistsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlaylistsViewModel.CurrentPlaylist):
                HookCurrentPlaylist(_vm?.Playlists.CurrentPlaylist);
                RefreshAllSections();
                break;
            case nameof(PlaylistsViewModel.IsPlayingUpNext):
            case nameof(PlaylistsViewModel.IsCurrentPlaylistEditableInDrawer):
            case nameof(PlaylistsViewModel.CurrentPlaylistDisplayName):
            case nameof(PlaylistsViewModel.UpNextCount):
            case nameof(PlaylistsViewModel.HasUpNextTracks):
                RefreshSectionVisibilitiesAndHeaders();
                ScheduleRowsRefresh();
                break;
        }
    }

    private void OnUpNextCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshSectionVisibilitiesAndHeaders();
        ScheduleRowsRefresh();
    }

    private void OnCurrentPlaylistPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PlaylistViewModel.CurrentIndex)
            or nameof(PlaylistViewModel.IsCurrentTrackHighlighted))
        {
            ScheduleRowsRefresh();
        }
        else if (e.PropertyName == nameof(PlaylistViewModel.Name))
        {
            RefreshSectionVisibilitiesAndHeaders();
        }
    }

    private void OnCurrentPlaylistQueueChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshSectionVisibilitiesAndHeaders();
        ScheduleRowsRefresh();
    }

    private void DrawerRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 0)
            DrawerPanel.Width = Math.Min(340, Math.Max(260, e.NewSize.Width - 48));
        if (e.NewSize.Height > 0)
            UpNextList.MaxHeight = Math.Max(96, e.NewSize.Height * 0.34);
    }

    private void RefreshAllSections()
    {
        RefreshSectionVisibilitiesAndHeaders();
        ScheduleRowsRefresh();
    }

    private void ScheduleRowsRefresh()
    {
        if (!IsVisible) return;
        Dispatcher.BeginInvoke(() =>
        {
            RefreshUpNextIndices();
            RefreshCurrentPlaylistRows();
        }, DispatcherPriority.Background);
    }

    private void RefreshSectionVisibilitiesAndHeaders()
    {
        if (_vm is null) return;

        var hasCurrentTrack = _vm.Player.CurrentTrack is not null;
        var hasUpNext = _vm.Playlists.HasUpNextTracks;
        var current = _vm.Playlists.CurrentPlaylist;
        var currentCount = current?.Queue.Count ?? 0;

        NowPlayingSection.Visibility = hasCurrentTrack ? Visibility.Visible : Visibility.Collapsed;
        UpNextHeaderText.Text = $"接下来播放 ({_vm.Playlists.UpNextCount})";

        bool hasPlaylistRows = current is not null && currentCount > 0;
        CurrentPlaylistSection.Visibility = hasPlaylistRows ? Visibility.Visible : Visibility.Collapsed;
        if (current is not null)
        {
            var displayName = string.IsNullOrWhiteSpace(_vm.Playlists.CurrentPlaylistDisplayName)
                ? "默认歌单"
                : _vm.Playlists.CurrentPlaylistDisplayName;
            CurrentPlaylistHeaderText.Text = $"当前播放列表 · {displayName} ({currentCount})";
            ReadOnlyPlaylistBadge.Visibility = _vm.Playlists.IsCurrentPlaylistEditableInDrawer
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        else
        {
            CurrentPlaylistHeaderText.Text = "当前播放列表";
            ReadOnlyPlaylistBadge.Visibility = Visibility.Collapsed;
        }

        bool isAllEmpty = !hasCurrentTrack && !hasUpNext && currentCount == 0;
        EmptyStatePanel.Visibility = isAllEmpty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ScrollCurrentTrackIntoView()
    {
        var current = _vm?.Playlists.CurrentPlaylist;
        if (current is null || !current.HasCurrentTrack) return;
        CurrentPlaylistList.ScrollIntoView(current.Queue[current.CurrentIndex]);
    }

    private void RefreshUpNextIndices()
    {
        for (int i = 0; i < UpNextList.Items.Count; i++)
        {
            if (UpNextList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem container)
                continue;
            var indexText = VisualTreeHelpers.FindChildByName<TextBlock>(container, "PART_IndexText");
            if (indexText is not null)
                indexText.Text = (i + 1).ToString();
        }
    }

    private void RefreshCurrentPlaylistRows()
    {
        var current = _vm?.Playlists.CurrentPlaylist;
        if (current is null || _vm is null) return;

        bool highlightAllowed = !_vm.Playlists.IsPlayingUpNext;

        for (int i = 0; i < CurrentPlaylistList.Items.Count; i++)
        {
            if (CurrentPlaylistList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem container)
                continue;

            var indexText = VisualTreeHelpers.FindChildByName<TextBlock>(container, "PART_IndexText");
            var marker = VisualTreeHelpers.FindChildByName<Path>(container, "PART_Marker");
            var title = VisualTreeHelpers.FindChildByName<TextBlock>(container, "PART_Title");
            if (indexText is null || marker is null || title is null) continue;

            bool isCurrent = highlightAllowed && i == current.CurrentIndex;
            indexText.Text = (i + 1).ToString();
            indexText.Visibility = isCurrent ? Visibility.Collapsed : Visibility.Visible;
            marker.Visibility = isCurrent ? Visibility.Visible : Visibility.Collapsed;
            title.SetResourceReference(TextBlock.ForegroundProperty, isCurrent ? "AccentPrimary" : "ForegroundPrimary");
            container.Tag = isCurrent ? "Playing" : null;
        }
    }

    private void Backdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _vm?.ClosePlayQueue();
        e.Handled = true;
    }

    private void CloseDrawer_Click(object sender, RoutedEventArgs e)
        => _vm?.ClosePlayQueue();

    private void ClearCurrentLibraryQueue_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.Playlists.IsCurrentPlaylistEditableInDrawer != true) return;
        _vm.Playlists.CurrentPlaylist?.ClearQueueCommand.Execute(null);
    }

    private void UpNextList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm is null || VisualTreeHelpers.FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
            return;
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item is null) return;
        int index = UpNextList.ItemContainerGenerator.IndexFromContainer(item);
        if (index >= 0)
            _ = _vm.Playlists.PlayUpNextAtCommand.ExecuteAsync(index);
    }

    private void RemoveUpNextRow_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(sender as DependencyObject);
        if (item is null) return;
        int index = UpNextList.ItemContainerGenerator.IndexFromContainer(item);
        if (index >= 0)
            _vm.Playlists.RemoveUpNextTrackCommand.Execute(index);
        e.Handled = true;
    }

    private void UpNextList_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (e.Key == Key.Delete)
        {
            var indices = CollectSelectedIndices(UpNextList);
            for (int i = indices.Count - 1; i >= 0; i--)
                _vm.Playlists.RemoveUpNextTrackCommand.Execute(indices[i]);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && UpNextList.SelectedIndex >= 0)
        {
            _ = _vm.Playlists.PlayUpNextAtCommand.ExecuteAsync(UpNextList.SelectedIndex);
            e.Handled = true;
        }
    }

    private void CurrentPlaylistList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm?.Playlists.CurrentPlaylist is not { } current) return;
        if (VisualTreeHelpers.FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
            return;
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item is null) return;
        int index = CurrentPlaylistList.ItemContainerGenerator.IndexFromContainer(item);
        if (index >= 0)
            _ = _vm.Playlists.HandleDoubleClickPlay(current, index);
    }

    private void RemoveCurrentPlaylistRow_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.Playlists.IsCurrentPlaylistEditableInDrawer != true) return;
        var current = _vm.Playlists.CurrentPlaylist;
        if (current is null) return;
        var item = VisualTreeHelpers.FindAncestor<ListBoxItem>(sender as DependencyObject);
        if (item is null) return;
        int index = CurrentPlaylistList.ItemContainerGenerator.IndexFromContainer(item);
        if (index >= 0)
            current.RemoveTrackCommand.Execute(index);
        e.Handled = true;
    }

    private void CurrentPlaylistList_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm?.Playlists.CurrentPlaylist is not { } current) return;
        if (e.Key == Key.Delete && _vm.Playlists.IsCurrentPlaylistEditableInDrawer)
        {
            var indices = CollectSelectedIndices(CurrentPlaylistList);
            for (int i = indices.Count - 1; i >= 0; i--)
                current.RemoveTrackCommand.Execute(indices[i]);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && CurrentPlaylistList.SelectedIndex >= 0)
        {
            _ = _vm.Playlists.HandleDoubleClickPlay(current, CurrentPlaylistList.SelectedIndex);
            e.Handled = true;
        }
    }

    private void CurrentListItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBoxItem item) return;
        if (!item.IsSelected)
        {
            CurrentPlaylistList.SelectedItems.Clear();
            item.IsSelected = true;
        }
    }

    private void CurrentListEnqueueNext_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var tracks = ResolveContextMenuTracks(sender);
        if (tracks.Count > 0)
            _vm.Playlists.EnqueueNext(tracks);
    }

    private void CurrentListEnqueueLast_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is null) return;
        var tracks = ResolveContextMenuTracks(sender);
        if (tracks.Count > 0)
            _vm.Playlists.EnqueueLast(tracks);
    }

    private IReadOnlyList<MediaTrack> ResolveContextMenuTracks(object sender)
    {
        if (_vm?.Playlists.CurrentPlaylist is not { } current)
            return Array.Empty<MediaTrack>();

        var indices = CollectSelectedIndices(CurrentPlaylistList);
        if (indices.Count > 0)
            return indices.Select(i => current.Queue[i]).ToArray();

        if (sender is MenuItem { DataContext: MediaTrack track })
            return new[] { track };

        return Array.Empty<MediaTrack>();
    }

    private static List<int> CollectSelectedIndices(ListBox listBox)
    {
        var result = new List<int>(listBox.SelectedItems.Count);
        if (listBox.SelectedItems.Count == 0)
            return result;

        // Track 是 record（结构相等），离屏虚拟化项必须按对象引用身份比对，防误命中重复文件路径的未选副本
        var selectedRefs = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var selected in listBox.SelectedItems)
        {
            if (selected is not null)
                selectedRefs.Add(selected);
        }

        for (int i = 0; i < listBox.Items.Count; i++)
        {
            var container = listBox.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem;
            if (container is { IsSelected: true } || (container is null && selectedRefs.Contains(listBox.Items[i])))
                result.Add(i);
        }
        return result;
    }
}
