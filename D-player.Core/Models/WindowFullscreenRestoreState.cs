namespace DPlayer.Models;

/// <summary>进入真全屏前捕获的窗口几何与最大化状态快照（零 UI 依赖）。</summary>
public readonly record struct WindowFullscreenRestoreState(
    double Left,
    double Top,
    double Width,
    double Height,
    bool WasMaximized);

/// <summary>真全屏切换的纯状态规划辅助。</summary>
public static class WindowFullscreenPlan
{
    public static bool RequiresIntermediateNormalState(bool isCurrentlyMaximized) => isCurrentlyMaximized;

    public static (double Left, double Top, double Width, double Height)? ResolveBoundsToApplyOnExit(
        WindowFullscreenRestoreState snapshot) =>
        snapshot.WasMaximized ? null : (snapshot.Left, snapshot.Top, snapshot.Width, snapshot.Height);
}
