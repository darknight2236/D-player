using System.Windows;
using System.Windows.Shell;
using DPlayer.Models;
using DPlayer.Views.Controls;
using DPlayer.Views.Theming;

namespace DPlayer.Views;

/// <summary>
/// 主窗口真全屏控制器：负责在最大化/正常窗口与无边框覆满屏幕之间安全切换，并原样恢复 WindowChrome 与几何快照。
/// </summary>
internal sealed class WindowFullscreenController
{
    private readonly Window _window;
    private readonly UIElement _titleBarElement;
    private readonly Func<Rect> _getLastNormalBounds;
    private WindowFullscreenRestoreState _restoreState;
    private WindowChrome? _originalWindowChrome;
    private bool _isTransitioning;

    public WindowFullscreenController(Window window, UIElement titleBarElement, Func<Rect> getLastNormalBounds)
    {
        _window = window;
        _titleBarElement = titleBarElement;
        _getLastNormalBounds = getLastNormalBounds;
    }

    public bool IsFullscreen { get; private set; }

    public bool IsBoundsTrackingFrozen => IsFullscreen || _isTransitioning;

    public void SetFullscreen(bool fullscreen)
    {
        if (fullscreen == IsFullscreen)
            return;

        _isTransitioning = true;
        try
        {
            if (fullscreen)
                EnterFullscreen();
            else
                ExitFullscreen();
        }
        finally
        {
            _isTransitioning = false;
        }
    }

    private void EnterFullscreen()
    {
        var bounds = ResolveNormalBoundsSnapshot();
        var wasMaximized = _window.WindowState == WindowState.Maximized;
        _restoreState = new WindowFullscreenRestoreState(
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            wasMaximized);

        _originalWindowChrome = WindowChrome.GetWindowChrome(_window);

        _titleBarElement.Visibility = Visibility.Collapsed;
        TitleBar.SetIsTrueFullscreen(_window, true);
        (_titleBarElement as TitleBar)?.RefreshWindowState();

        // 必须保持 GlassFrameThickness = -1（扩展 DWM 玻璃帧；非 DWM 环境卸载 WindowChrome），
        // 否则 WPF WindowChromeWorker 会在 Maximized 下调用 _SetRoundingRegion 按 WorkArea 施加 HRGN 裁剪，
        // 导致底部任务栏高度区域被裁空并遮切播放控制坞。
        WindowChrome.SetWindowChrome(
            _window,
            WindowBackdropHelper.IsDwmCompositionActive
                ? new WindowChrome
                {
                    CaptionHeight = 0,
                    ResizeBorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(0),
                    GlassFrameThickness = new Thickness(-1),
                    UseAeroCaptionButtons = false,
                }
                : null);
        WindowBackdropHelper.ApplyFullscreenCornerPreference(_window, isFullscreen: true);

        // 已最大化窗口须先短暂退回 Normal，再切换 WindowStyle.None + Maximized 才能盖住任务栏。
        if (WindowFullscreenPlan.RequiresIntermediateNormalState(_restoreState.WasMaximized))
            _window.WindowState = WindowState.Normal;

        _window.WindowStyle = WindowStyle.None;
        _window.ResizeMode = ResizeMode.NoResize;
        _window.WindowState = WindowState.Maximized;
        (_titleBarElement as TitleBar)?.RefreshWindowState();
        IsFullscreen = true;
    }

    private void ExitFullscreen()
    {
        var boundsToRestore = WindowFullscreenPlan.ResolveBoundsToApplyOnExit(_restoreState);

        // 先退回 Normal 再清除 IsTrueFullscreen 与切换 WindowStyle/ResizeMode，避免保持 Maximized 改样式后
        // HWND 仍停留在整屏遮挡任务栏，同时保证 IsBoundsTrackingFrozen 仍冻结且无边距闪烁。
        if (WindowFullscreenPlan.RequiresIntermediateNormalState(boundsToRestore is null))
            _window.WindowState = WindowState.Normal;

        TitleBar.SetIsTrueFullscreen(_window, false);
        _titleBarElement.Visibility = Visibility.Visible;

        WindowChrome.SetWindowChrome(_window, _originalWindowChrome ?? CreateDefaultMainWindowChrome());
        WindowBackdropHelper.ApplyFullscreenCornerPreference(_window, isFullscreen: false);
        _window.WindowStyle = WindowStyle.SingleBorderWindow;
        _window.ResizeMode = ResizeMode.CanResize;

        if (boundsToRestore is null)
        {
            _window.WindowState = WindowState.Maximized;
        }
        else
        {
            _window.WindowState = WindowState.Normal;
            if (IsValidBounds(boundsToRestore.Value))
            {
                _window.Left = boundsToRestore.Value.Left;
                _window.Top = boundsToRestore.Value.Top;
                _window.Width = boundsToRestore.Value.Width;
                _window.Height = boundsToRestore.Value.Height;
            }
        }

        (_titleBarElement as TitleBar)?.RefreshWindowState();
        IsFullscreen = false;
    }

    private Rect ResolveNormalBoundsSnapshot()
    {
        var bounds = _getLastNormalBounds();
        if (IsValidRect(bounds))
            return bounds;

        bounds = _window.RestoreBounds;
        if (IsValidRect(bounds))
            return bounds;

        return new Rect(_window.Left, _window.Top, _window.Width, _window.Height);
    }

    private static WindowChrome CreateDefaultMainWindowChrome() => new()
    {
        CaptionHeight = 36,
        UseAeroCaptionButtons = false,
        ResizeBorderThickness = new Thickness(6),
        CornerRadius = new CornerRadius(0),
    };

    private static bool IsValidRect(Rect rect) =>
        !rect.IsEmpty && IsValidBounds((rect.Left, rect.Top, rect.Width, rect.Height));

    private static bool IsValidBounds((double Left, double Top, double Width, double Height) bounds) =>
        double.IsFinite(bounds.Left)
        && double.IsFinite(bounds.Top)
        && double.IsFinite(bounds.Width)
        && double.IsFinite(bounds.Height)
        && bounds.Width > 0
        && bounds.Height > 0;
}
