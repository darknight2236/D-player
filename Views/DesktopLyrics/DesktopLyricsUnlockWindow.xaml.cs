using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace DPlayer.Views.DesktopLyrics;

/// <summary>
/// 锁定态悬浮解锁小徽章窗口（28×28 纯图标，无激活且永不启用鼠标穿透）。
/// </summary>
internal sealed partial class DesktopLyricsUnlockWindow : Window
{
    private nint _hwnd;
    private HwndSource? _hwndSource;
    private bool _allowHostClose;

    public DesktopLyricsUnlockWindow()
    {
        InitializeComponent();
    }

    public event Action? UnlockRequested;

    public nint Hwnd => _hwnd;

    public void PositionAbove(DesktopLyricsWindow target)
    {
        ArgumentNullException.ThrowIfNull(target);

        var dpi = VisualTreeHelper.GetDpi(target);
        var scaleX = dpi.DpiScaleX > 0.0 ? dpi.DpiScaleX : 1.0;
        var scaleY = dpi.DpiScaleY > 0.0 ? dpi.DpiScaleY : 1.0;

        double targetLeftDip;
        double targetTopDip;
        double targetWidthDip;

        if (target.Hwnd != 0 && DesktopLyricsWin32Interop.TryGetWindowPhysicalRect(target.Hwnd, out var targetRect))
        {
            targetLeftDip = targetRect.Left / scaleX;
            targetTopDip = targetRect.Top / scaleY;
            targetWidthDip = (targetRect.Right - targetRect.Left) / scaleX;
        }
        else
        {
            targetLeftDip = double.IsFinite(target.Left) ? target.Left : 0.0;
            targetTopDip = double.IsFinite(target.Top) ? target.Top : 0.0;
            targetWidthDip = target.ActualWidth > 0.0 ? target.ActualWidth : target.Width;
        }

        Left = targetLeftDip + (targetWidthDip - Width) / 2.0;
        Top = Math.Max(SystemParameters.VirtualScreenTop, targetTopDip - Height + 4.0);
    }

    public void ApplyHostClose() => _allowHostClose = true;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        DesktopLyricsWin32Interop.ApplyToolNoActivateStyle(_hwnd, _hwndSource);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowHostClose)
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        DesktopLyricsWin32Interop.RemoveToolNoActivateHook(_hwndSource);
        _hwndSource = null;
        _hwnd = 0;
        base.OnClosed(e);
    }

    private void UnlockButton_Click(object sender, RoutedEventArgs e) => UnlockRequested?.Invoke();
}
