using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DPlayer.Converters;
using DPlayer.Models;
using DPlayer.ViewModels;
using DPlayer.Views.Theming;

namespace DPlayer.Views.MiniPlayer;

/// <summary>A1 常驻三键琉璃迷你悬浮窗（348×88 可视胶囊，外框 368×108，零抢焦点、零位图阴影）。</summary>
internal sealed partial class MiniPlayerWindow : Window
{
    private const double VolumeHudTrackWidth = 48.0;
    private static readonly Duration HoverFadeDuration = new(TimeSpan.FromMilliseconds(160));
    private static readonly Duration HudFadeInDuration = new(TimeSpan.FromMilliseconds(130));
    private static readonly Duration HudFadeOutDuration = new(TimeSpan.FromMilliseconds(200));
    private static readonly CubicEase FadeEase = CreateFrozenEase();
    private static readonly BytesToBitmapImageConverter CoverDecoder = new();

    private readonly DispatcherTimer _volumeHudTimer;
    private MainViewModel? _vm;
    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _allowHostClose;
    private bool _isDragging;
    private bool _isSeekThumbDragging;
    private bool _isTopChromeVisible;
    private int _dragStartCursorX;
    private int _dragStartCursorY;
    private double _dragStartLeft;
    private double _dragStartTop;

    public MiniPlayerWindow()
    {
        InitializeComponent();
        _volumeHudTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(MiniPlayerLayoutPolicy.VolumeHudVisibleMs) };
        _volumeHudTimer.Tick += VolumeHudTimer_Tick;
        ThemeManager.EffectiveThemeChanged += OnEffectiveThemeChanged;
        MiniSeekSlider.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(MiniSeekSlider_PreviewMouseLeftButtonDown), handledEventsToo: true);
    }

    public event Action? RestoreRequested;
    public event Action? DismissRequested;
    public event Action<double, double>? UserPositionChanged;

    public void AttachViewModel(MainViewModel vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        if (!ReferenceEquals(_vm, vm))
        {
            DetachViewModel();
            _vm = vm;
            DataContext = vm;
            _vm.PropertyChanged += OnMainViewModelPropertyChanged;
            _vm.Player.PropertyChanged += OnPlayerViewModelPropertyChanged;
        }
        RefreshAllVisuals();
    }

    public void ApplyHostClose() => _allowHostClose = true;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        MiniPlayerWin32Interop.ApplyToolNoActivateStyle(_hwnd, _hwndSource);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowHostClose)
        {
            e.Cancel = true;
            DismissRequested?.Invoke();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelDragCapture();
        _volumeHudTimer.Stop();
        _volumeHudTimer.Tick -= VolumeHudTimer_Tick;
        ThemeManager.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        DetachViewModel();
        MiniPlayerWin32Interop.RemoveToolNoActivateHook(_hwndSource);
        _hwndSource = null;
        _hwnd = 0;
        base.OnClosed(e);
    }

    private void DetachViewModel()
    {
        if (_vm is null) return;
        _vm.PropertyChanged -= OnMainViewModelPropertyChanged;
        _vm.Player.PropertyChanged -= OnPlayerViewModelPropertyChanged;
        _vm = null;
    }

    private void OnEffectiveThemeChanged(AppThemeMode _) => UpdateAmbientGlow();

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsDesktopLyricsEnabled))
            UpdateLyricsToggleVisual();
    }

    private void OnPlayerViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlayerViewModel.CurrentTrack):
                UpdateTrackTexts();
                UpdateTimeline();
                break;
            case nameof(PlayerViewModel.AlbumArtBytes):
                UpdateCoverAndAmbientGlow();
                break;
            case nameof(PlayerViewModel.Position) or nameof(PlayerViewModel.Duration) or nameof(PlayerViewModel.PositionNormalized):
                UpdateTimeline();
                break;
            case nameof(PlayerViewModel.Volume) or nameof(PlayerViewModel.IsMuted) or nameof(PlayerViewModel.VolumePercentText):
                UpdateVolumeHudVisuals();
                break;
        }
    }

    private void RefreshAllVisuals()
    {
        UpdateTrackTexts();
        UpdateCoverAndAmbientGlow();
        UpdateTimeline();
        UpdateLyricsToggleVisual();
        UpdateVolumeHudVisuals();
    }

    private void UpdateTrackTexts()
    {
        var track = _vm?.Player.CurrentTrack;
        TrackTitleText.Text = MiniPlayerLayoutPolicy.FormatTrackTitle(track);
        TrackSubtitleText.Text = MiniPlayerLayoutPolicy.FormatTrackSubtitle(track);
        MiniSeekSlider.IsEnabled = track is not null;
    }

    private void UpdateAmbientGlow()
        => AmbientGlowLayer.Background = AlbumAccentSampler.GetAmbientGlowBrush(_vm?.Player.AlbumArtBytes, ThemeManager.IsDarkEffective);

    private void UpdateCoverAndAmbientGlow()
    {
        UpdateAmbientGlow();
        if (CoverDecoder.Convert(_vm?.Player.AlbumArtBytes, typeof(ImageSource), 60, CultureInfo.InvariantCulture) is ImageSource bitmap)
        {
            var brush = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
            brush.Freeze();
            CoverImageBorder.Background = brush;
            CoverImageBorder.Visibility = Visibility.Visible;
            CoverPlaceholderIcon.Visibility = Visibility.Collapsed;
            return;
        }
        CoverImageBorder.Background = null;
        CoverImageBorder.Visibility = Visibility.Collapsed;
        CoverPlaceholderIcon.Visibility = Visibility.Visible;
    }

    private void UpdateTimeline()
    {
        TotalTimeText.Text = MiniPlayerLayoutPolicy.FormatTime(_vm?.Player.Duration ?? TimeSpan.Zero);
        if (_isSeekThumbDragging || (_vm?.Player.IsSeeking ?? false)) return;
        CurrentTimeText.Text = MiniPlayerLayoutPolicy.FormatTime(_vm?.Player.Position ?? TimeSpan.Zero);
        MiniSeekSlider.Value = Math.Clamp(_vm?.Player.PositionNormalized ?? 0.0, 0.0, 1.0);
    }

    private void UpdateLyricsToggleVisual()
        => MiniLyricsIconPath.SetResourceReference(Shape.StrokeProperty, (_vm?.IsDesktopLyricsEnabled ?? false) ? "AccentPrimary" : "ForegroundSecondary");

    private void UpdateVolumeHudVisuals()
    {
        var volume = Math.Clamp(_vm?.Player.Volume ?? 0f, 0f, 1f);
        var isMuted = (_vm?.Player.IsMuted ?? false) || volume <= 0.0001f;
        if (TryFindResource(isMuted ? "Icon.VolumeMuted" : "Icon.Volume") is Geometry iconGeometry)
            VolumeHudIconPath.Data = iconGeometry;
        VolumeHudFillBar.Width = Math.Round(volume * VolumeHudTrackWidth, 2);
        VolumePercentText.Text = _vm?.Player.VolumePercentText ?? "0%";
    }

    private void CardRootGrid_MouseEnter(object sender, MouseEventArgs e) => SetTopChromeVisible(true);

    private void CardRootGrid_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isDragging) SetTopChromeVisible(false);
    }

    private void SetTopChromeVisible(bool visible)
    {
        if (_isTopChromeVisible == visible) return;
        _isTopChromeVisible = visible;
        TopChromeBar.IsHitTestVisible = visible;
        if (visible) Grid.SetColumnSpan(TrackTitleText, 1);

        var animation = new DoubleAnimation(visible ? 1.0 : 0.0, HoverFadeDuration) { EasingFunction = FadeEase };
        if (!visible)
            animation.Completed += (_, _) => { if (!_isTopChromeVisible) Grid.SetColumnSpan(TrackTitleText, 2); };

        TopChromeBar.BeginAnimation(OpacityProperty, animation);
    }

    private void CoverArtBox_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            CancelDragCapture();
            e.Handled = true;
            RestoreRequested?.Invoke();
        }
    }

    private void RootGrid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && !IsInteractiveControl(e.OriginalSource as DependencyObject))
            BeginDragMove(e);
    }

    private void BeginDragMove(MouseButtonEventArgs e)
    {
        if (!MiniPlayerWin32Interop.TryGetCursorPhysicalPoint(out var startX, out var startY))
            return;
        if (!RootGrid.CaptureMouse())
            return;

        _isDragging = true;
        _dragStartCursorX = startX;
        _dragStartCursorY = startY;
        _dragStartLeft = Left;
        _dragStartTop = Top;
        e.Handled = true;
    }

    private void RootGrid_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging || !MiniPlayerWin32Interop.TryGetCursorPhysicalPoint(out var cursorX, out var cursorY))
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var dxDip = (cursorX - _dragStartCursorX) / (dpi.DpiScaleX > 0.0 ? dpi.DpiScaleX : 1.0);
        var dyDip = (cursorY - _dragStartCursorY) / (dpi.DpiScaleY > 0.0 ? dpi.DpiScaleY : 1.0);
        var virtualLeft = SystemParameters.VirtualScreenLeft;
        var virtualTop = SystemParameters.VirtualScreenTop;
        var virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
        var virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

        Left = Math.Clamp(_dragStartLeft + dxDip, virtualLeft, Math.Max(virtualLeft, virtualRight - Width));
        Top = Math.Clamp(_dragStartTop + dyDip, virtualTop, Math.Max(virtualTop, virtualBottom - Height));
    }

    private void RootGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (FinishDragMove(releaseCapture: true))
            e.Handled = true;
    }

    private void RootGrid_LostMouseCapture(object sender, MouseEventArgs e) => _ = FinishDragMove(releaseCapture: false);

    private bool FinishDragMove(bool releaseCapture)
    {
        if (!_isDragging) return false;
        var moved = Math.Abs(Left - _dragStartLeft) > 0.01 || Math.Abs(Top - _dragStartTop) > 0.01;
        _isDragging = false;
        if (releaseCapture && RootGrid.IsMouseCaptured)
            RootGrid.ReleaseMouseCapture();
        if (moved)
            UserPositionChanged?.Invoke(Left, Top);
        if (!CardRootGrid.IsMouseOver)
            SetTopChromeVisible(false);
        return true;
    }

    private void CancelDragCapture()
    {
        _isDragging = false;
        if (RootGrid.IsMouseCaptured)
            RootGrid.ReleaseMouseCapture();
    }

    private void MiniSeekSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_vm?.Player.CurrentTrack is null || !MiniSeekSlider.IsEnabled) return;
        if (FindAncestor<Thumb>(e.OriginalSource as DependencyObject) is not null) return;
        if (MiniSeekSlider.Template.FindName("PART_Track", MiniSeekSlider) is not System.Windows.Controls.Primitives.Track track) return;

        var ratio = track.ActualWidth > 0.0 ? Math.Clamp(e.GetPosition(track).X / track.ActualWidth, 0.0, 1.0) : 0.0;
        MiniSeekSlider.Value = ratio;
        _vm.Player.SeekCompletedCommand.Execute(ratio);
        e.Handled = true;
    }

    private void MiniSeekSlider_DragStarted(object sender, DragStartedEventArgs e)
    {
        _isSeekThumbDragging = true;
        _vm?.Player.SeekStartedCommand.Execute(null);
    }

    private void MiniSeekSlider_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_vm is not null)
            CurrentTimeText.Text = MiniPlayerLayoutPolicy.FormatTime(TimeSpan.FromSeconds(MiniSeekSlider.Value * _vm.Player.Duration.TotalSeconds));
    }

    private void MiniSeekSlider_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isSeekThumbDragging = false;
        _vm?.Player.SeekCompletedCommand.Execute(MiniSeekSlider.Value);
    }

    private void RootGrid_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0 || _vm is null) return;
        _vm.Player.AdjustVolumeByStep((float)((e.Delta / 120.0) * MiniPlayerLayoutPolicy.WheelVolumeStep));
        UpdateVolumeHudVisuals();
        VolumeHudBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, HudFadeInDuration) { EasingFunction = FadeEase });
        _volumeHudTimer.Stop();
        _volumeHudTimer.Start();
        e.Handled = true;
    }

    private void VolumeHudTimer_Tick(object? sender, EventArgs e)
    {
        _volumeHudTimer.Stop();
        VolumeHudBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, HudFadeOutDuration) { EasingFunction = FadeEase });
    }

    private void MiniLyricsButton_Click(object sender, RoutedEventArgs e) => _vm?.ToggleDesktopLyrics();
    private void MiniRestoreButton_Click(object sender, RoutedEventArgs e) => RestoreRequested?.Invoke();
    private void MiniCloseButton_Click(object sender, RoutedEventArgs e) => DismissRequested?.Invoke();

    private static bool IsInteractiveControl(DependencyObject? source)
        => FindAncestor<ButtonBase>(source) is not null || FindAncestor<Slider>(source) is not null || FindAncestor<Thumb>(source) is not null;

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match) return match;
            current = current is Visual ? VisualTreeHelper.GetParent(current) : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static CubicEase CreateFrozenEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }
}
