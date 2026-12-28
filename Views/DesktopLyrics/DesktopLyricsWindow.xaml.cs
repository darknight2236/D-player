using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using DPlayer.Models;

namespace DPlayer.Views.DesktopLyrics;

/// <summary>
/// 桌面双行透明悬浮歌词主窗口（无激活、可鼠标穿透、固定行高防跳动）。
/// </summary>
internal sealed partial class DesktopLyricsWindow : Window
{
    private enum PointerInteractionMode { None, DragMove, ResizeLeft, ResizeRight }

    private static readonly Duration HoverFadeDuration = new(TimeSpan.FromMilliseconds(160));
    private static readonly CubicEase HoverFadeEase = CreateFrozenEase();

    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _isLocked;
    private bool _allowHostClose;

    private PointerInteractionMode _interactionMode;
    private int _dragStartCursorX;
    private int _dragStartCursorY;
    private double _dragStartLeft;
    private double _dragStartTop;
    private double _dragStartWidth;

    public DesktopLyricsWindow() => InitializeComponent();

    public event Action? PrevRequested;
    public event Action? PlayPauseRequested;
    public event Action? NextRequested;
    public event Action<int>? FontSizeStepRequested;
    public event Action? LockRequested;
    public event Action? CloseLyricsRequested;
    public event Action<double, double, double>? UserBoundsChanged;

    public nint Hwnd => _hwnd;

    public void ApplySnapshot(
        DesktopLyricsSnapshot snapshot,
        bool isPlaying,
        int primaryFontSize,
        string paletteKey,
        bool isLocked)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var clampedPrimary = DesktopLyricsLayoutPolicy.ClampFontSize(primaryFontSize);
        var secondaryFontSize = DesktopLyricsLayoutPolicy.GetSecondaryFontSize(clampedPrimary, snapshot.SecondaryKind);
        var primarySlotHeight = Math.Ceiling(clampedPrimary * 1.48);
        var secondarySlotHeight = Math.Ceiling(Math.Max(15, (int)Math.Round(clampedPrimary * 0.78)) * 1.48);
        var normalizedPalette = DesktopLyricsPaletteCatalog.NormalizeKey(paletteKey);

        ToolbarTitleText.Text = snapshot.ToolbarTitle;
        if (TryFindResource(isPlaying ? "Icon.Pause" : "Icon.Play") is Geometry iconGeometry)
            PlayPauseIconPath.Data = iconGeometry;

        PrimaryLineControl.Text = snapshot.PrimaryText;
        PrimaryLineControl.FontSize = clampedPrimary;
        PrimaryLineControl.PaletteKey = normalizedPalette;
        PrimaryLineControl.TextOpacity = 1.0;
        PrimaryLineControl.FixedSlotHeight = primarySlotHeight;

        SecondaryLineControl.Text = snapshot.SecondaryText;
        SecondaryLineControl.FontSize = secondaryFontSize;
        SecondaryLineControl.PaletteKey = normalizedPalette;
        SecondaryLineControl.TextOpacity = snapshot.SecondaryKind == DesktopLyricsSecondaryKind.NextLinePreview ? 0.86 : 0.96;
        SecondaryLineControl.FixedSlotHeight = secondarySlotHeight;

        _isLocked = isLocked;
        DesktopLyricsWin32Interop.SetClickThrough(_hwnd, isLocked);
        if (isLocked)
        {
            CancelPointerInteraction();
            SetHoverChromeVisible(false, immediate: true);
        }

        LeftResizeStrip.IsHitTestVisible = !isLocked;
        RightResizeStrip.IsHitTestVisible = !isLocked;
    }

    public void ApplyHostClose() => _allowHostClose = true;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        DesktopLyricsWin32Interop.ApplyToolNoActivateStyle(_hwnd, _hwndSource);
        DesktopLyricsWin32Interop.SetClickThrough(_hwnd, _isLocked);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowHostClose)
        {
            e.Cancel = true;
            CloseLyricsRequested?.Invoke();
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        CancelPointerInteraction();
        DesktopLyricsWin32Interop.RemoveToolNoActivateHook(_hwndSource);
        _hwndSource = null;
        _hwnd = 0;
        base.OnClosed(e);
    }

    private void RootGrid_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!_isLocked)
            SetHoverChromeVisible(true, immediate: false);
    }

    private void RootGrid_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_isLocked && _interactionMode == PointerInteractionMode.None)
            SetHoverChromeVisible(false, immediate: false);
    }

    private void RootGrid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isLocked || IsInsideButton(e.OriginalSource as DependencyObject))
            return;
        BeginPointerInteraction(RootGrid, PointerInteractionMode.DragMove, e);
    }

    private void RootGrid_MouseMove(object sender, MouseEventArgs e)
    {
        if (_interactionMode == PointerInteractionMode.DragMove)
            ApplyPointerDelta();
    }

    private void RootGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_interactionMode != PointerInteractionMode.DragMove)
            return;
        CompletePointerInteraction(RootGrid);
        e.Handled = true;
    }

    private void RootGrid_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_interactionMode == PointerInteractionMode.DragMove)
            FinishInteractionState();
    }

    private void LeftResizeStrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => BeginPointerInteraction(sender as UIElement, PointerInteractionMode.ResizeLeft, e);

    private void RightResizeStrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => BeginPointerInteraction(sender as UIElement, PointerInteractionMode.ResizeRight, e);

    private void ResizeStrip_MouseMove(object sender, MouseEventArgs e)
    {
        if (_interactionMode is PointerInteractionMode.ResizeLeft or PointerInteractionMode.ResizeRight)
            ApplyPointerDelta();
    }

    private void ResizeStrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_interactionMode is not (PointerInteractionMode.ResizeLeft or PointerInteractionMode.ResizeRight))
            return;
        CompletePointerInteraction(sender as UIElement);
        e.Handled = true;
    }

    private void ResizeStrip_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_interactionMode is PointerInteractionMode.ResizeLeft or PointerInteractionMode.ResizeRight)
            FinishInteractionState();
    }

    private void BeginPointerInteraction(UIElement? target, PointerInteractionMode mode, MouseButtonEventArgs e)
    {
        if (_isLocked || target is null || !DesktopLyricsWin32Interop.TryGetCursorPhysicalPoint(out var startX, out var startY))
            return;

        if (!target.CaptureMouse())
            return;

        _interactionMode = mode;
        _dragStartCursorX = startX;
        _dragStartCursorY = startY;
        _dragStartLeft = Left;
        _dragStartTop = Top;
        _dragStartWidth = Width;
        e.Handled = true;
    }

    private void ApplyPointerDelta()
    {
        if (!DesktopLyricsWin32Interop.TryGetCursorPhysicalPoint(out var cursorX, out var cursorY))
            return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var scaleX = dpi.DpiScaleX > 0.0 ? dpi.DpiScaleX : 1.0;
        var scaleY = dpi.DpiScaleY > 0.0 ? dpi.DpiScaleY : 1.0;
        var dxDip = (cursorX - _dragStartCursorX) / scaleX;
        var dyDip = (cursorY - _dragStartCursorY) / scaleY;

        var virtualLeft = SystemParameters.VirtualScreenLeft;
        var virtualTop = SystemParameters.VirtualScreenTop;
        var virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
        var virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;
        var currentHeight = ActualHeight > 0.0 ? ActualHeight : Height;

        if (_interactionMode == PointerInteractionMode.DragMove)
        {
            Left = Math.Clamp(_dragStartLeft + dxDip, virtualLeft, Math.Max(virtualLeft, virtualRight - Width));
            Top = Math.Clamp(_dragStartTop + dyDip, virtualTop, Math.Max(virtualTop, virtualBottom - currentHeight));
            return;
        }

        var maxAllowedWidth = DesktopLyricsLayoutPolicy.ClampWidth(
            DesktopLyricsLayoutPolicy.MaxWidth,
            SystemParameters.VirtualScreenWidth);

        if (_interactionMode == PointerInteractionMode.ResizeRight)
        {
            var maxRightWidth = Math.Min(maxAllowedWidth, Math.Max(DesktopLyricsLayoutPolicy.MinWidth, virtualRight - _dragStartLeft));
            Width = Math.Clamp(_dragStartWidth + dxDip, DesktopLyricsLayoutPolicy.MinWidth, maxRightWidth);
            return;
        }

        if (_interactionMode == PointerInteractionMode.ResizeLeft)
        {
            var rightEdge = _dragStartLeft + _dragStartWidth;
            var maxLeftWidth = Math.Min(maxAllowedWidth, Math.Max(DesktopLyricsLayoutPolicy.MinWidth, rightEdge - virtualLeft));
            var newWidth = Math.Clamp(_dragStartWidth - dxDip, DesktopLyricsLayoutPolicy.MinWidth, maxLeftWidth);
            Left = rightEdge - newWidth;
            Width = newWidth;
        }
    }

    private void CompletePointerInteraction(UIElement? capturedElement)
    {
        var boundsChanged = _interactionMode != PointerInteractionMode.None && HasBoundsChanged();
        _interactionMode = PointerInteractionMode.None;

        if (capturedElement is not null && capturedElement.IsMouseCaptured)
            capturedElement.ReleaseMouseCapture();

        if (boundsChanged)
            UserBoundsChanged?.Invoke(Left, Top, Width);

        if (!_isLocked && !RootGrid.IsMouseOver)
            SetHoverChromeVisible(false, immediate: false);
    }

    private void FinishInteractionState()
    {
        var boundsChanged = _interactionMode != PointerInteractionMode.None && HasBoundsChanged();
        _interactionMode = PointerInteractionMode.None;

        if (boundsChanged)
            UserBoundsChanged?.Invoke(Left, Top, Width);

        if (!_isLocked && !RootGrid.IsMouseOver)
            SetHoverChromeVisible(false, immediate: false);
    }

    private bool HasBoundsChanged()
        => Math.Abs(Left - _dragStartLeft) > 0.01
           || Math.Abs(Top - _dragStartTop) > 0.01
           || Math.Abs(Width - _dragStartWidth) > 0.01;

    private void CancelPointerInteraction()
    {
        _interactionMode = PointerInteractionMode.None;
        if (RootGrid.IsMouseCaptured) RootGrid.ReleaseMouseCapture();
        if (LeftResizeStrip.IsMouseCaptured) LeftResizeStrip.ReleaseMouseCapture();
        if (RightResizeStrip.IsMouseCaptured) RightResizeStrip.ReleaseMouseCapture();
    }

    private void SetHoverChromeVisible(bool visible, bool immediate)
    {
        var targetOpacity = visible ? 1.0 : 0.0;
        HoverToolbarBorder.IsHitTestVisible = visible;

        if (immediate)
        {
            HoverFrameBorder.BeginAnimation(OpacityProperty, null);
            HoverToolbarBorder.BeginAnimation(OpacityProperty, null);
            HoverFrameBorder.Opacity = targetOpacity;
            HoverToolbarBorder.Opacity = targetOpacity;
            return;
        }

        var animation = new DoubleAnimation(targetOpacity, HoverFadeDuration) { EasingFunction = HoverFadeEase };
        HoverFrameBorder.BeginAnimation(OpacityProperty, animation);
        HoverToolbarBorder.BeginAnimation(OpacityProperty, animation);
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        for (var current = source; current is not null;)
        {
            if (current is ButtonBase)
                return true;

            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private void PrevButton_Click(object sender, RoutedEventArgs e) => PrevRequested?.Invoke();
    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) => PlayPauseRequested?.Invoke();
    private void NextButton_Click(object sender, RoutedEventArgs e) => NextRequested?.Invoke();
    private void FontDecButton_Click(object sender, RoutedEventArgs e) => FontSizeStepRequested?.Invoke(-DesktopLyricsLayoutPolicy.FontSizeStep);
    private void FontIncButton_Click(object sender, RoutedEventArgs e) => FontSizeStepRequested?.Invoke(DesktopLyricsLayoutPolicy.FontSizeStep);
    private void LockButton_Click(object sender, RoutedEventArgs e) => LockRequested?.Invoke();
    private void CloseButton_Click(object sender, RoutedEventArgs e) => CloseLyricsRequested?.Invoke();

    private static CubicEase CreateFrozenEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }
}
