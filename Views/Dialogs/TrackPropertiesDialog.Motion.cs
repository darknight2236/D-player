using System;
using DPlayer.Models;
using DPlayer.Views.Animation;

namespace DPlayer.Views.Dialogs;

/// <summary>
/// Phase 49 曲目属性弹窗双标签页方向性微滑入过渡（独立分部类，保持主文件 &lt;= 450 LOC 且零 DPlayer.Views(.Controls) 耦合）。
/// </summary>
public partial class TrackPropertiesDialog
{
    private void AnimateTabTransition(int previousIndex, int nextIndex)
    {
        if (!IsLoaded || _isClosed || _currentResult is null || _currentResult.IsBatch)
            return;

        double offsetX = MotionTransitionPlanner.ComputeTabOffsetX(previousIndex, nextIndex);
        if (Math.Abs(offsetX) <= 1e-4)
            return;

        FluentMotion.PlayEntrance(SectionsItemsControl, offsetX, 0.0, FluentMotion.TabSwitchDuration);
    }
}
