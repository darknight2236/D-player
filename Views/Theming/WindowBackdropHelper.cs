using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

namespace DPlayer.Views.Theming;

/// <summary>
/// Windows 11 原生 DWM 亚克力材质与圆角边框适配辅助。
/// 所有平台检测、注册表读取与 DWM 调用均安全兜底，失败时自动回落不透明纯色表面。
/// </summary>
internal static class WindowBackdropHelper
{
    private const int GwlStyle = -16;
    private const int WsSysMenu = 0x00080000;
    private const uint SwpFrameChangedFlags = 0x0027; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_FRAMECHANGED

    private const int SOk = 0;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaSystemBackdropType = 38;

    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;
    private const int DwmsbtNone = 1;
    private const int DwmsbtTransientWindow = 3; // Acrylic

    private const string PersonalizeSubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string EnableTransparencyValueName = "EnableTransparency";

    private static readonly Version Win11RtmVersion = new(10, 0, 22000);
    private static readonly Version Win11BackdropVersion = new(10, 0, 22621);
    private static readonly ConditionalWeakTable<Window, object> SysMenuStrippedWindows = new();
    private static readonly ConditionalWeakTable<Window, object> FullscreenWindows = new();
    private static readonly object SysMenuSentinel = new();

    /// <summary>当前环境是否启用了 DWM 桌面合成。</summary>
    internal static bool IsDwmCompositionActive =>
        OperatingSystem.IsWindows() && IsDwmCompositionEnabled();

    /// <summary>当前系统是否支持 Windows 11 原生圆角与 DWM 边框着色。</summary>
    internal static bool IsWin11RoundedCornersSupported =>
        OperatingSystem.IsWindows() && Environment.OSVersion.Version >= Win11RtmVersion;

    /// <summary>当前环境是否满足启用 Windows 11 原生 System Backdrop Acrylic 的全部条件。</summary>
    internal static bool IsWin11AcrylicSupported =>
        IsWin11BackdropApiSupported && IsDwmCompositionEnabled() && IsSystemTransparencyEnabled();

    private static bool IsWin11BackdropApiSupported =>
        OperatingSystem.IsWindows() && Environment.OSVersion.Version >= Win11BackdropVersion;

    /// <summary>
    /// 为目标窗口应用主题色 DWM 属性与亚克力/纯色背景。
    /// 返回 <c>true</c> 表示本次已实际启用原生 DWM Acrylic；否则表示已安全回落到不透明背景。
    /// </summary>
    internal static bool Apply(Window window, bool isDarkTheme, bool enableAcrylic, bool isDialog = false)
    {
        ArgumentNullException.ThrowIfNull(window);

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
            return false;

        var borderColorRef = TryGetWindowBorderColorRef();

        if (enableAcrylic && IsWin11AcrylicSupported && TryApplyAcrylic(window, hwnd, isDarkTheme, borderColorRef, isDialog))
            return true;

        ApplySolidFallback(window, hwnd, isDarkTheme, borderColorRef);
        return false;
    }

    private static bool TryApplyAcrylic(Window window, nint hwnd, bool isDarkTheme, int? borderColorRef, bool isDialog)
    {
        try
        {
            SetGlassFrameThickness(window, new Thickness(-1));
            window.Background = Brushes.Transparent;
            SetHwndTargetBackgroundColor(hwnd, Colors.Transparent);

            TrySetCommonDwmAttributes(window, hwnd, isDarkTheme, borderColorRef);

            var acrylicType = DwmsbtTransientWindow;
            if (DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref acrylicType, sizeof(int)) != SOk)
                return false;

            if (isDialog)
                TryRestoreNativeCaptionButtons(window, hwnd);
            else
                TryHideNativeCaptionButtons(window, hwnd);

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void ApplySolidFallback(Window window, nint hwnd, bool isDarkTheme, int? borderColorRef)
    {
        TryRestoreNativeCaptionButtons(window, hwnd);

        if (IsWin11BackdropApiSupported)
        {
            var noneType = DwmsbtNone;
            TryDwmSetIntAttribute(hwnd, DwmwaSystemBackdropType, noneType);
        }

        if (IsWin11RoundedCornersSupported)
        {
            TrySetCommonDwmAttributes(window, hwnd, isDarkTheme, borderColorRef);
            // Win11 SingleBorderWindow 下保留全玻璃帧并覆以不透明 ShellFallbackBackground，
            // 可保留原生圆角与外阴影且避免顶部 1px 白线。
            SetGlassFrameThickness(window, new Thickness(-1));
        }
        else
        {
            SetGlassFrameThickness(window, new Thickness(0));
        }

        window.SetResourceReference(Control.BackgroundProperty, "ShellFallbackBackground");
        SetHwndTargetBackgroundColor(hwnd, TryGetFallbackBackgroundColor() ?? Colors.Transparent);
    }

    /// <summary>
    /// 切换真全屏状态下的 Windows 11 窗口圆角策略（全屏期间禁用圆角避免四角露出桌面，退出后恢复圆角）。
    /// </summary>
    internal static void ApplyFullscreenCornerPreference(Window window, bool isFullscreen)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (isFullscreen)
            FullscreenWindows.AddOrUpdate(window, SysMenuSentinel);
        else
            FullscreenWindows.Remove(window);

        if (!IsWin11RoundedCornersSupported)
            return;

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == nint.Zero)
            return;

        TryDwmSetIntAttribute(hwnd, DwmwaWindowCornerPreference, isFullscreen ? DwmwcpDoNotRound : DwmwcpRound);
    }

    private static void TrySetCommonDwmAttributes(Window window, nint hwnd, bool isDarkTheme, int? borderColorRef)
    {
        var cornerPreference = FullscreenWindows.TryGetValue(window, out _) ? DwmwcpDoNotRound : DwmwcpRound;
        TryDwmSetIntAttribute(hwnd, DwmwaUseImmersiveDarkMode, isDarkTheme ? 1 : 0);
        TryDwmSetIntAttribute(hwnd, DwmwaWindowCornerPreference, cornerPreference);
        if (borderColorRef is { } colorRef)
            TryDwmSetIntAttribute(hwnd, DwmwaBorderColor, colorRef);
    }

    private static void TryHideNativeCaptionButtons(Window window, nint hwnd)
    {
        // Win11 build 26300 实测：SingleBorderWindow + GlassFrameThickness(-1) + DWM Acrylic 下
        // 即使 WindowChrome.UseAeroCaptionButtons=false 且 SetWindowThemeAttribute(WTA_NONCLIENT) 返回 S_OK，
        // DWM 仍会在亚克力层绘制原生 — □ × 字形并透过半透主窗口标题栏；
        // 仅在亚克力成功启用后对非弹窗清除 WS_SYSMENU，并在回落纯色时对称恢复（ConditionalWeakTable 跟踪无泄漏）。
        var chrome = WindowChrome.GetWindowChrome(window);
        if (chrome is null || chrome.UseAeroCaptionButtons)
            return;

        try
        {
            var style = GetWindowLong(hwnd, GwlStyle);
            if ((style & WsSysMenu) != 0)
            {
                _ = SetWindowLong(hwnd, GwlStyle, style & ~WsSysMenu);
                _ = SetWindowPos(hwnd, 0, 0, 0, 0, 0, SwpFrameChangedFlags);
                SysMenuStrippedWindows.AddOrUpdate(window, SysMenuSentinel);
            }
        }
        catch
        {
            // 非致命样式清理兜底。
        }
    }

    private static void TryRestoreNativeCaptionButtons(Window window, nint hwnd)
    {
        if (!SysMenuStrippedWindows.Remove(window))
            return;

        try
        {
            var style = GetWindowLong(hwnd, GwlStyle);
            if ((style & WsSysMenu) == 0)
            {
                _ = SetWindowLong(hwnd, GwlStyle, style | WsSysMenu);
                _ = SetWindowPos(hwnd, 0, 0, 0, 0, 0, SwpFrameChangedFlags);
            }
        }
        catch
        {
            // 非致命样式恢复兜底。
        }
    }

    private static void TryDwmSetIntAttribute(nint hwnd, int attribute, int value)
    {
        try
        {
            _ = DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
        }
        catch
        {
            // 个别精简版系统或远程桌面环境可能拒绝 DWM 属性，忽略并维持可用绘制。
        }
    }

    private static void SetGlassFrameThickness(Window window, Thickness thickness)
    {
        var chrome = WindowChrome.GetWindowChrome(window);
        if (chrome is not null && chrome.GlassFrameThickness != thickness)
            chrome.GlassFrameThickness = thickness;
    }

    private static void SetHwndTargetBackgroundColor(nint hwnd, Color color)
    {
        try
        {
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target)
                target.BackgroundColor = color;
        }
        catch
        {
            // CompositionTarget 在销毁阶段可能不可用，安全忽略。
        }
    }

    private static int? TryGetWindowBorderColorRef()
    {
        if (Application.Current?.TryFindResource("WindowBorderColor") is not Color color)
            return null;

        return color.R | (color.G << 8) | (color.B << 16);
    }

    private static Color? TryGetFallbackBackgroundColor()
    {
        if (Application.Current?.TryFindResource("BackgroundPrimary") is SolidColorBrush brush)
            return brush.Color;

        return null;
    }

    private static bool IsDwmCompositionEnabled()
    {
        try
        {
            return DwmIsCompositionEnabled(out var enabled) == SOk && enabled;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSystemTransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeSubKeyPath, writable: false);
            var raw = key?.GetValue(EnableTransparencyValueName);
            return raw is int value ? value != 0 : true;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        nint hwnd,
        int dwAttribute,
        ref int pvAttribute,
        int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmIsCompositionEnabled(
        [MarshalAs(UnmanagedType.Bool)] out bool pfEnabled);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(nint hWnd, int nIndex, int dwNewLong);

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
