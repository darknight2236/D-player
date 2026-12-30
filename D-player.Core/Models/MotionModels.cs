namespace DPlayer.Models;

/// <summary>
/// 音乐库四级页面与搜索页之间的方向性切换分类（Phase 49）。
/// </summary>
public enum LibraryTransitionKind
{
    None,
    Sibling,
    DrillIn,
    DrillOut,
}

/// <summary>
/// 视图进场初始位移（设备无关像素 DIP）。
/// </summary>
public readonly record struct MotionOffset(double OffsetX, double OffsetY);

/// <summary>
/// 纯数学与方向决策动效规划器（100% WPF-free，供 WPF 视图与单元测试共享）。
/// </summary>
public static class MotionTransitionPlanner
{
    public const double LibrarySiblingOffsetY = 8.0;
    public const double LibraryDrillOffsetX = 14.0;
    public const double TabSwitchOffsetX = 10.0;

    public static int GetLibraryPageDepth(string? pageName)
    {
        if (string.IsNullOrWhiteSpace(pageName))
            return -1;

        return pageName.Trim().ToUpperInvariant() switch
        {
            "ARTISTS" => 0,
            "ALBUMS" => 0,
            "ARTISTDETAIL" => 1,
            "ALBUMDETAIL" => 2,
            "SEARCH" => 3,
            _ => -1,
        };
    }

    public static LibraryTransitionKind ClassifyLibraryTransition(string? previousPage, string? nextPage)
    {
        int prevDepth = GetLibraryPageDepth(previousPage);
        int nextDepth = GetLibraryPageDepth(nextPage);
        if (prevDepth < 0 || nextDepth < 0)
            return LibraryTransitionKind.None;

        if (string.Equals(previousPage!.Trim(), nextPage!.Trim(), StringComparison.OrdinalIgnoreCase))
            return LibraryTransitionKind.None;

        if (nextDepth > prevDepth)
            return LibraryTransitionKind.DrillIn;

        if (nextDepth < prevDepth)
            return LibraryTransitionKind.DrillOut;

        return LibraryTransitionKind.Sibling;
    }

    public static MotionOffset GetLibraryEntranceOffset(LibraryTransitionKind kind) => kind switch
    {
        LibraryTransitionKind.Sibling => new MotionOffset(0.0, LibrarySiblingOffsetY),
        LibraryTransitionKind.DrillIn => new MotionOffset(LibraryDrillOffsetX, 0.0),
        LibraryTransitionKind.DrillOut => new MotionOffset(-LibraryDrillOffsetX, 0.0),
        _ => new MotionOffset(0.0, 0.0),
    };

    public static double ComputeTabOffsetX(int prevIndex, int newIndex)
    {
        if (newIndex == prevIndex)
            return 0.0;

        return newIndex > prevIndex ? TabSwitchOffsetX : -TabSwitchOffsetX;
    }

    public static double EvaluateQuarticOut(double t)
    {
        if (double.IsNaN(t))
            return 0.0;

        return 1.0 - Math.Pow(1.0 - Math.Clamp(t, 0.0, 1.0), 4.0);
    }

    public static double SnapToDevicePixel(double offset, double dpiScaleY, double scrollableHeight)
    {
        double maxScroll = Math.Max(0.0, double.IsFinite(scrollableHeight) ? scrollableHeight : 0.0);
        double scale = dpiScaleY > 0.0 && double.IsFinite(dpiScaleY) ? dpiScaleY : 1.0;
        double safeOffset = double.IsFinite(offset) ? offset : 0.0;
        double snapped = Math.Round(safeOffset * scale, MidpointRounding.AwayFromZero) / scale;
        return Math.Clamp(snapped, 0.0, maxScroll);
    }

    /// <summary>
    /// 计算歌词平滑居中滚动在进度 <paramref name="t"/> 处的垂直偏移：
    /// 运动帧（<c>t &lt; 1.0</c>）保持连续亚像素浮点值以消除慢速尾段 1px 阶梯跳动，
    /// 终止帧（<c>t &gt;= 1.0</c>）回落到精确物理像素对齐以保证静止文字锐利。
    /// </summary>
    public static double ComputeLyricScrollOffset(
        double start,
        double target,
        double t,
        double dpiScaleY,
        double scrollableHeight)
    {
        double maxScroll = Math.Max(0.0, double.IsFinite(scrollableHeight) ? scrollableHeight : 0.0);
        double clampedT = double.IsNaN(t) ? 0.0 : Math.Clamp(t, 0.0, 1.0);
        if (clampedT >= 1.0)
            return SnapToDevicePixel(target, dpiScaleY, maxScroll);

        double eased = EvaluateQuarticOut(clampedT);
        double current = start + ((target - start) * eased);
        if (!double.IsFinite(current))
            return 0.0;

        return Math.Clamp(current, 0.0, maxScroll);
    }
}
