using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DPlayer.Models;
using DPlayer.ViewModels;
using DPlayer.Views.Dialogs;
using DPlayer.Views.Theming;

namespace DPlayer.Views.Controls;

/// <summary>
/// 当前播放曲目信息面板 —— 封面（可折叠为紧凑横条并支持点击打开沉浸播放页）、元数据、双语同步歌词与频谱图。
/// 歌词平滑居中滚动状态机已抽离至 <see cref="LyricsSmoothScrollController"/>；本类负责氛围微光、矮窗头部限高与入口路由。
/// </summary>
public partial class TrackInfoView : UserControl
{
    private readonly LyricsSmoothScrollController _lyricsScroll;
    private PlayerViewModel? _vm;
    private bool _isThemeSubscribed;

    public TrackInfoView()
    {
        InitializeComponent();

        _lyricsScroll = new LyricsSmoothScrollController(
            this,
            LyricsScrollViewer,
            LyricsContentHost,
            LyricsItemsControl);

        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

        ContentHostGrid.SizeChanged += (_, _) => UpdateExpandedHeaderMaxHeight();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_isThemeSubscribed)
        {
            ThemeManager.EffectiveThemeChanged += OnEffectiveThemeChanged;
            _isThemeSubscribed = true;
        }

        AttachViewModel(DataContext as PlayerViewModel);
        SyncMotionBaseline();
        UpdateAmbientGlow(animate: false);
        UpdateExpandedHeaderMaxHeight();
        _lyricsScroll.OnLoaded();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_isThemeSubscribed)
        {
            ThemeManager.EffectiveThemeChanged -= OnEffectiveThemeChanged;
            _isThemeSubscribed = false;
        }

        ResetMotionVisuals();
        _lyricsScroll.OnUnloaded();
        DetachViewModel();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        AttachViewModel(e.NewValue as PlayerViewModel);
        SyncMotionBaseline();
        UpdateAmbientGlow(animate: false);
        UpdateExpandedHeaderMaxHeight();
    }

    private void OnEffectiveThemeChanged(AppThemeMode mode)
        => UpdateAmbientGlow(animate: false);

    private void AttachViewModel(PlayerViewModel? vm)
    {
        if (!ReferenceEquals(_vm, vm))
        {
            DetachViewModel();
            _vm = vm;
            if (_vm is not null)
                _vm.PropertyChanged += OnViewModelPropertyChanged;
        }

        _lyricsScroll.Attach(vm);
    }

    private void DetachViewModel()
    {
        _lyricsScroll.Detach();
        if (_vm is null)
            return;

        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm = null;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null)
            return;

        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.AlbumArtBytes):
                HandleAlbumArtChanged();
                break;

            case nameof(PlayerViewModel.LyricItems):
            case nameof(PlayerViewModel.HasLyrics):
                UpdateExpandedHeaderMaxHeight();
                break;

            case nameof(PlayerViewModel.IsCoverCollapsed):
                UpdateExpandedHeaderMaxHeight();
                HandleCoverCollapsedChanged();
                break;
        }
    }

    private void LyricRow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LyricLineItem item })
            _lyricsScroll.HandleLyricRowClicked(item);
    }

    private void CoverHitTarget_Click(object sender, RoutedEventArgs e)
        => (Window.GetWindow(this)?.DataContext as MainViewModel)?.OpenNowPlayingManual();

    private void TrackHeader_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (_vm?.CurrentTrack is null)
            e.Handled = true;
    }

    private void LocateCurrentTrack_Click(object sender, RoutedEventArgs e)
        => (Window.GetWindow(this)?.DataContext as MainViewModel)?.LocateCurrentTrack();

    private void RevealCurrentTrackInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.CurrentTrack is not { } track)
            return;

        TrackPropertiesDialogLauncher.RevealTracks(Window.GetWindow(this), [track], track);
    }

    private void ShowCurrentTrackProperties_Click(object sender, RoutedEventArgs e)
    {
        if (_vm?.CurrentTrack is not { } track)
            return;

        TrackPropertiesDialogLauncher.ShowForSingleTrack(Window.GetWindow(this), track);
    }

    private void UpdateExpandedHeaderMaxHeight()
    {
        double available = ContentHostGrid.ActualHeight;
        if (available <= 0)
            return;

        if (_vm is null || !_vm.HasLyrics || _vm.IsCoverCollapsed)
        {
            ExpandedHeaderScroll.MaxHeight = available;
            return;
        }

        // 矮窗（MinHeight=500）或宽右栏（Viewbox 最高 250px）时，保底保留数行歌词高度，
        // 避免头部挤没歌词区域，同时由外层 Grid Row 1 (Auto) 确保底部 SpectrumView 永不被裁切。
        ExpandedHeaderScroll.MaxHeight = available >= 220
            ? Math.Max(120.0, available - 104.0)
            : available * 0.62;
    }
}
