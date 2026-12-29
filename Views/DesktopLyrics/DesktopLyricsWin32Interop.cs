using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using DPlayer.Models;

namespace DPlayer.Views.DesktopLyrics;

/// <summary>
/// 桌面歌词双浮窗所需的 Win32 样式（工具窗、无焦点激活、鼠标穿透）与物理坐标互操作。
/// </summary>
internal static class DesktopLyricsWin32Interop
{
    internal const int GWL_EXSTYLE = -20;
    internal const int WS_EX_TRANSPARENT = 0x00000020;
    internal const int WS_EX_TOOLWINDOW = 0x00000080;
    internal const int WS_EX_NOACTIVATE = 0x08000000;
    internal const int WM_MOUSEACTIVATE = 0x0021;
    internal const int MA_NOACTIVATE = 3;
    internal const uint SWP_NOSIZE = 0x0001;
    internal const uint SWP_NOMOVE = 0x0002;
    internal const uint SWP_NOZORDER = 0x0004;
    internal const uint SWP_NOACTIVATE = 0x0010;
    internal const uint SWP_FRAMECHANGED = 0x0020;

    private const uint SwpExStyleRefreshFlags =
        SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED;

    private static readonly ConditionalWeakTable<HwndSource, HwndSourceHook> NoActivateHooks = new();

    public static void ApplyToolNoActivateStyle(nint hwnd, HwndSource? hwndSource)
    {
        if (hwnd != 0)
        {
            var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            var desired = exStyle | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            if (desired != exStyle)
            {
                _ = SetWindowLongPtr(hwnd, GWL_EXSTYLE, desired);
                _ = SetWindowPos(hwnd, 0, 0, 0, 0, 0, SwpExStyleRefreshFlags);
            }
        }

        if (hwndSource is not null && !NoActivateHooks.TryGetValue(hwndSource, out _))
        {
            HwndSourceHook hook = NoActivateWndProc;
            hwndSource.AddHook(hook);
            NoActivateHooks.AddOrUpdate(hwndSource, hook);
        }
    }

    public static void RemoveToolNoActivateHook(HwndSource? hwndSource)
    {
        if (hwndSource is null)
            return;

        if (NoActivateHooks.TryGetValue(hwndSource, out var hook))
        {
            hwndSource.RemoveHook(hook);
            NoActivateHooks.Remove(hwndSource);
        }
    }

    public static void SetClickThrough(nint hwnd, bool enabled)
    {
        if (hwnd == 0)
            return;

        var exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        var desired = enabled
            ? exStyle | WS_EX_TRANSPARENT
            : exStyle & ~((nint)WS_EX_TRANSPARENT);

        if (desired != exStyle)
        {
            _ = SetWindowLongPtr(hwnd, GWL_EXSTYLE, desired);
            _ = SetWindowPos(hwnd, 0, 0, 0, 0, 0, SwpExStyleRefreshFlags);
        }
    }

    public static bool TryGetCursorPhysicalPoint(out int x, out int y)
    {
        if (GetCursorPos(out var pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    public static bool TryGetWindowPhysicalRect(nint hwnd, out PhysicalRect rect)
    {
        if (hwnd != 0 && GetWindowRect(hwnd, out var native))
        {
            rect = new PhysicalRect(native.Left, native.Top, native.Right, native.Bottom);
            return true;
        }

        rect = default;
        return false;
    }

    private static nint NoActivateWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return MA_NOACTIVATE;
        }

        return 0;
    }

    private static nint GetWindowLongPtr(nint hwnd, int index)
        => IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, index) : GetWindowLong32(hwnd, index);

    private static nint SetWindowLongPtr(nint hwnd, int index, nint newLong)
        => IntPtr.Size == 8
            ? SetWindowLongPtr64(hwnd, index, newLong)
            : SetWindowLong32(hwnd, index, (int)newLong);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern nint GetWindowLongPtr64(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(nint hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern nint SetWindowLongPtr64(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        nint hWnd,
        nint hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);
}
