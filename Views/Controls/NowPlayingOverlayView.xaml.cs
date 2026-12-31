using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DPlayer.Models;
using DPlayer.ViewModels;
using DPlayer.Views.Animation;
using DPlayer.Views.Theming;

namespace DPlayer.Views.Controls;

/// <summary>
/// 沉浸播放页覆盖视图：管理柔化封面背景、主题热切氛围光、三段式响应式舞台、
/// 180ms 淡入/微缩放转场以及 Manual 模式下的 3s 控栏自动隐显。
/// </summary>
public partial class NowPlayingOverlayView : UserControl
{
    private const double HiddenOffsetY = 10.0;
    private const double PointerWakeThresholdDip = 1.0;
    private const double CompactWidthThreshold = 720.0;

    private static readonly Duration TransitionDuration = TimeSpan.FromMilliseconds(180);
    private static readonly Duration OpenFadeDuration = TimeSpan.FromMilliseconds(95);
    private static readonly Duration ChromeHideDuration = TimeSpan.FromMilliseconds(220);

    public static readonly DependencyProperty IsOpenProperty =
        DependencyProperty.Register(nameof(IsOpen), typeof(bool), typeof(NowPlayingOverlayView),
            new PropertyMetadata(false, (d, e) => ((NowPlayingOverlayView)d).OnIsOpenChanged(e.NewValue is true)));

    private readonly LyricsSmoothScrollController _lyricsScroll;
    private readonly DispatcherTimer _chromeHideTimer;
    private MainViewModel? _vm;
    private PlayerViewModel? _playerVm;
    private byte[]? _lastBackdropBytes;
    private bool _lastBackdropIsDark;
    private bool _backdropInitialized;
    private bool _isThemeSubscribed;
    private bool _isPointerOverChrome;
    private bool _isSeekingDock;
    private Point? _lastPointerPosition;
    private int _transitionToken;
    private int _chromeToken;

    public NowPlayingOverlayView()
    {
        InitializeComponent();
        Visibility = Visibility.Collapsed;
        IsHitTestVisible = false;

        _lyricsScroll = new LyricsSmoothScrollController(
            this, LyricsScrollViewer, LyricsContentHost, LyricsItemsControl,
            horizontalPadding: 16.0, defaultTopPadding: 32.0, defaultBottomPadding: 40.0);

        _chromeHideTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(3),
        };
        _chromeHideTimer.Tick += OnChromeHideTimerTick;

        AttachSeekSliderHandler();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width, e.NewSize.Height);
        PreviewMouseMove += OnOverlayPreviewMouseMove;
    }

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    private void OnIsOpenChanged(bool open) { if (open) AnimateOpen(); else AnimateClose(); }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        EnsureThemeSubscribed();
        AttachViewModel(DataContext as MainViewModel);
        ApplyResponsiveLayout(ActualWidth, ActualHeight);
        if (!IsOpen) return;

        UpdateBackdropVisuals(force: false);
        UpdateTrackSubtitle();
        _lyricsScroll.OnLoaded();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _transitionToken++;
        _chromeToken++;
        _chromeHideTimer.Stop();
        Cursor = null;

        if (_isThemeSubscribed)
        {
            ThemeManager.EffectiveThemeChanged -= OnEffectiveThemeChanged;
            _isThemeSubscribed = false;
        }

        ClearStageAnimations();
        ClearChromeAnimations();
        _lyricsScroll.OnUnloaded();
        DetachViewModel();
    }

    private void EnsureThemeSubscribed()
    {
        if (_isThemeSubscribed) return;
        ThemeManager.EffectiveThemeChanged += OnEffectiveThemeChanged;
        _isThemeSubscribed = true;
    }

    private void OnEffectiveThemeChanged(AppThemeMode mode) { if (IsOpen) UpdateBackdropVisuals(force: true); }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var prevPlayer = _playerVm;
        AttachViewModel(e.NewValue as MainViewModel);
        if (!IsOpen) return;
        UpdateBackdropVisuals(force: false);
        UpdateTrackSubtitle();
        if (!ReferenceEquals(prevPlayer, _playerVm))
            _lyricsScroll.SnapToCurrentLine();
    }

    private void AttachViewModel(MainViewModel? vm)
    {
        if (!ReferenceEquals(_vm, vm))
        {
            DetachViewModel();
            _vm = vm;
            if (_vm is not null) _vm.PropertyChanged += OnMainViewModelPropertyChanged;
        }

        var player = _vm?.Player;
        if (!ReferenceEquals(_playerVm, player))
        {
            if (_playerVm is not null) _playerVm.PropertyChanged -= OnPlayerViewModelPropertyChanged;
            _playerVm = player;
            if (_playerVm is not null) _playerVm.PropertyChanged += OnPlayerViewModelPropertyChanged;
        }

        if (IsOpen)
            _lyricsScroll.Attach(_playerVm);
        else
            _lyricsScroll.Detach();
    }

    private void DetachViewModel()
    {
        _lyricsScroll.Detach();
        if (_playerVm is not null) { _playerVm.PropertyChanged -= OnPlayerViewModelPropertyChanged; _playerVm = null; }
        if (_vm is not null) { _vm.PropertyChanged -= OnMainViewModelPropertyChanged; _vm = null; }
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsOpen || _vm is null) return;

        if (e.PropertyName == nameof(MainViewModel.IsPlayQueueOpen))
        {
            if (_vm.IsPlayQueueOpen)
            {
                _chromeHideTimer.Stop();
                if (_vm.NowPlayingOpenMode == NowPlayingOpenMode.Manual)
                    SetChromeVisibility(visible: true, animate: true);
            }
            else
            {
                RestartChromeHideTimerIfManual();
            }
        }
        else if (e.PropertyName == nameof(MainViewModel.NowPlayingOpenMode))
        {
            ApplyInitialChromeState();
        }
    }

    private void OnPlayerViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsOpen) return;

        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.AlbumArtBytes):
                UpdateBackdropVisuals(force: false);
                break;
            case nameof(PlayerViewModel.CurrentTrack):
                UpdateTrackSubtitle();
                break;
            case nameof(PlayerViewModel.HasLyrics) when _playerVm is { HasLyrics: true }:
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => { if (IsOpen) _lyricsScroll.SnapToCurrentLine(); });
                break;
        }
    }

    private void AnimateOpen()
    {
        var wasCollapsed = Visibility != Visibility.Visible;
        Visibility = Visibility.Visible;
        IsHitTestVisible = true;
        EnsureThemeSubscribed();
        AttachViewModel(DataContext as MainViewModel);
        UpdateBackdropVisuals(force: false);
        UpdateTrackSubtitle();
        ApplyResponsiveLayout(ActualWidth, ActualHeight);
        ApplyInitialChromeState();

        var startOpacity = wasCollapsed ? 0.0 : OverlaySurfaceRoot.Opacity;
        var startOffsetY = wasCollapsed ? HiddenOffsetY : StageTranslateTransform.Y;
        var token = BeginStageTransition(startOpacity, 1.0, startOffsetY, 0.0, FluentMotion.DecelerateEase, collapseOnComplete: false);

        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (IsOpen && token == _transitionToken) _lyricsScroll.SnapToCurrentLine();
        });
    }

    private void AnimateClose()
    {
        _chromeHideTimer.Stop();
        _lyricsScroll.Detach();
        _isPointerOverChrome = false;
        _isSeekingDock = false;
        Cursor = null;
        IsHitTestVisible = false;

        if (Visibility != Visibility.Visible)
        {
            _transitionToken++;
            ClearStageAnimations();
            OverlaySurfaceRoot.Opacity = 0.0;
            StageTranslateTransform.Y = 0.0;
            return;
        }

        BeginStageTransition(OverlaySurfaceRoot.Opacity, 0.0, StageTranslateTransform.Y, HiddenOffsetY, FluentMotion.AccelerateEase, collapseOnComplete: true);
    }

    private int BeginStageTransition(double fromOpacity, double toOpacity, double fromOffsetY, double toOffsetY, IEasingFunction ease, bool collapseOnComplete)
    {
        var token = ++_transitionToken;
        ClearStageAnimations();
        FluentMotion.LockCrispTextSubtree(OverlaySurfaceRoot);

        if (!FluentMotion.IsAnimationEnabled)
        {
            OverlaySurfaceRoot.Opacity = toOpacity;
            StageTranslateTransform.Y = 0.0;
            if (collapseOnComplete) Visibility = Visibility.Collapsed;
            return token;
        }

        OverlaySurfaceRoot.Opacity = fromOpacity;
        StageTranslateTransform.Y = fromOffsetY;

        var fadeDuration = collapseOnComplete ? TransitionDuration : OpenFadeDuration;
        var fade = FluentMotion.CreateAnimation(fromOpacity, toOpacity, fadeDuration, ease);
        var slide = FluentMotion.CreateAnimation(fromOffsetY, toOffsetY, TransitionDuration, ease);
        if (!collapseOnComplete)
        {
            fade.Completed += (_, _) =>
            {
                if (token != _transitionToken || !IsOpen) return;
                OverlaySurfaceRoot.BeginAnimation(OpacityProperty, null);
                OverlaySurfaceRoot.Opacity = 1.0;
            };
        }

        slide.Completed += (_, _) =>
        {
            if (token != _transitionToken || IsOpen == collapseOnComplete) return;
            ClearStageAnimations();
            OverlaySurfaceRoot.Opacity = toOpacity;
            StageTranslateTransform.Y = 0.0;
            if (collapseOnComplete) Visibility = Visibility.Collapsed;
        };

        OverlaySurfaceRoot.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);
        StageTranslateTransform.BeginAnimation(TranslateTransform.YProperty, slide, HandoffBehavior.SnapshotAndReplace);
        return token;
    }

    private void ClearStageAnimations()
    {
        OverlaySurfaceRoot.BeginAnimation(OpacityProperty, null);
        StageTranslateTransform.BeginAnimation(TranslateTransform.YProperty, null);
        FluentMotion.ClearTransientCache(OverlaySurfaceRoot);
    }

    private void UpdateBackdropVisuals(bool force)
    {
        var bytes = _playerVm?.AlbumArtBytes;
        var isDark = ThemeManager.IsDarkEffective;
        if (!force && _backdropInitialized && isDark == _lastBackdropIsDark && ReferenceEquals(bytes, _lastBackdropBytes))
            return;

        _backdropInitialized = true;
        _lastBackdropBytes = bytes;
        _lastBackdropIsDark = isDark;
        SoftenedBackdropImage.Source = SoftenedCoverBackdropCache.GetSoftenedBackdrop(bytes);
        AmbientGlowOverlay.Background = AlbumAccentSampler.GetAmbientGlowBrush(bytes, isDark);
    }

    private void ApplyResponsiveLayout(double width, double height)
    {
        if (width <= 0 || height <= 0) return;

        var isCompact = width < CompactWidthThreshold;
        double stageMarginH = isCompact ? 14.0 : 28.0, top = 50.0, bottom = isCompact ? 102.0 : 112.0;
        StageContentGrid.Margin = new Thickness(stageMarginH, top, stageMarginH, bottom);
        DualMetaPanel.Margin = new Thickness(0, 0, isCompact ? 8.0 : 18.0, 0);
        LyricsScrollViewer.Margin = new Thickness(isCompact ? 8.0 : 24.0, 0, 0, 0);
        DualTitleText.Margin = new Thickness(0, isCompact ? 12.0 : 18.0, 0, 0);
        DualSubtitleText.Margin = new Thickness(0, isCompact ? 4.0 : 6.0, 0, 0);
        DualBadgesPanel.Margin = new Thickness(0, isCompact ? 8.0 : 12.0, 0, 0);
        FocusTitleText.Margin = new Thickness(0, isCompact ? 12.0 : 20.0, 0, 0);
        FocusSubtitleText.Margin = new Thickness(0, isCompact ? 4.0 : 6.0, 0, 0);
        FocusBadgesPanel.Margin = new Thickness(0, isCompact ? 8.0 : 12.0, 0, 0);

        var stageH = Math.Max(220.0, height - top - bottom);
        var leftW = Math.Min(1360.0, Math.Max(320.0, width - stageMarginH * 2)) * (5.0 / 12.0);
        var dualCover = Math.Clamp(Math.Min(leftW - 28.0, stageH - 164.0), isCompact ? 150.0 : 200.0, isCompact ? 185.0 : 340.0);
        if (dualCover > stageH - 156.0) dualCover = Math.Max(136.0, stageH - 156.0);

        DualCoverHost.Width = DualCoverHost.Height = dualCover;
        DualTitleText.MaxWidth = DualSubtitleText.MaxWidth = Math.Max(170.0, leftW - 20.0);
        ApplyTwoLineTitleSizing(DualTitleText, isCompact ? 16.5 : Math.Round(Math.Clamp(19.0 + (width - 720.0) / 560.0 * 4.0, 19.0, 23.0), 1));
        ApplySubtitleLayout(DualSubtitleText, isCompact, isCompact ? 12.5 : 13.5);

        var focusCover = isCompact
            ? Math.Clamp(stageH - 168.0, 144.0, 204.0)
            : Math.Clamp(Math.Min(width * 0.34, stageH - 155.0), 200.0, 300.0);
        if (focusCover > stageH - 155.0) focusCover = Math.Max(136.0, stageH - 155.0);
        FocusCoverHost.Width = FocusCoverHost.Height = focusCover;
        ApplyTwoLineTitleSizing(FocusTitleText, isCompact ? 19.0 : 24.0);
        ApplySubtitleLayout(FocusSubtitleText, isCompact, isCompact ? 12.5 : 14.0);
        EmptyCoverPlaceholder.Width = EmptyCoverPlaceholder.Height = Math.Clamp(stageH - 90.0, 128.0, 180.0);

        Resources["ImmersiveActivePrimarySize"] = isCompact ? 18.5 : Math.Round(Math.Clamp(21.0 + (width - 720.0) / 560.0 * 3.0, 21.0, 24.0), 1);
        Resources["ImmersiveInactivePrimarySize"] = isCompact ? 14.5 : 17.5;
        Resources["ImmersiveActiveSecondarySize"] = isCompact ? 13.0 : Math.Round(Math.Clamp(14.0 + (width - 720.0) / 560.0, 14.0, 15.0), 1);
        Resources["ImmersiveInactiveSecondarySize"] = isCompact ? 12.0 : 14.0;
        GlassDock.Margin = isCompact ? new Thickness(16, 0, 16, 12) : new Thickness(24, 0, 24, 18);
        DockVolumeSlider.Width = isCompact ? 52.0 : 72.0;
    }

    private static void ApplyTwoLineTitleSizing(TextBlock block, double fontSize)
    {
        var lineHeight = Math.Round(fontSize * 1.28, 1);
        block.FontSize = fontSize;
        block.LineHeight = lineHeight;
        block.MaxHeight = Math.Ceiling(lineHeight * 2.0 + 1.0);
    }

    private static void ApplySubtitleLayout(TextBlock block, bool isCompact, double fontSize)
    {
        block.FontSize = fontSize;
        block.TextWrapping = isCompact ? TextWrapping.NoWrap : TextWrapping.Wrap;
        block.TextTrimming = TextTrimming.CharacterEllipsis;
        block.MaxHeight = isCompact ? Math.Ceiling(fontSize * 1.45 + 1.0) : double.PositiveInfinity;
    }
}
