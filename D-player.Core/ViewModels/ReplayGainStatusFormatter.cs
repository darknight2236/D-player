using System.Globalization;
using DPlayer.Models;

namespace DPlayer.ViewModels;

/// <summary>
/// ReplayGain 响度均衡状态、ToolTip 与扫描横幅的统一中文格式化器。
/// </summary>
public static class ReplayGainStatusFormatter
{
    /// <summary>
    /// 统一格式化带符号分贝文本（如 <c>+2.0 dB</c>、<c>-6.2 dB</c>、<c>0.0 dB</c>）。
    /// </summary>
    public static string FormatSignedDb(double db)
    {
        if (!double.IsFinite(db))
            return "0.0 dB";

        var rounded = Math.Round(db, 1, MidpointRounding.AwayFromZero);
        if (rounded == 0.0)
            rounded = 0.0;

        return $"{rounded.ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture)} dB";
    }

    public static string FormatStatusText(ReplayGainResolution state)
    {
        if (!IsActive(state))
            return string.Empty;

        var modeLabel = state.EffectiveMode == ReplayGainMode.Album ? "专辑" : "单曲";
        return $"响度均衡 · {modeLabel} {FormatSignedDb(state.AppliedGainDb)}";
    }

    public static string FormatCollapsedTag(ReplayGainResolution state)
    {
        if (!IsActive(state))
            return string.Empty;

        return $"响度 {FormatSignedDb(state.AppliedGainDb)}";
    }

    public static string? FormatDetailToolTip(ReplayGainResolution state)
    {
        if (!IsActive(state))
            return null;

        var appliedText = FormatSignedDb(state.AppliedGainDb);
        var lines = new List<string>(4);

        if (state.UsedAlbumFallbackToTrack)
        {
            lines.Add($"响度均衡：单曲模式（缺专辑增益已回退，生效 {appliedText}）");
        }
        else
        {
            var modeLabel = state.EffectiveMode == ReplayGainMode.Album ? "专辑模式" : "单曲模式";
            lines.Add($"响度均衡：{modeLabel}（生效 {appliedText}）");
        }

        var sourceLabel = state.ActiveDataSource == ReplayGainDataSource.FileTag
            ? "音频文件标签"
            : "本地扫描缓存";
        lines.Add($"数据来源：{sourceLabel}");

        if (Math.Abs(state.PreampDb) >= 0.05)
            lines.Add($"前置增益：{FormatSignedDb(state.PreampDb)}");

        var rawLine = $"原始增益：{FormatSignedDb(state.RawGainDb ?? 0.0)}";
        if (state.Peak is > 0.0)
        {
            var peakText = state.Peak.Value.ToString("F3", CultureInfo.InvariantCulture);
            var clipText = state.WasClippingPrevented ? "已限幅防削波" : "未触发防削波";
            rawLine += $" · 真峰值：{peakText}（{clipText}）";
        }
        else if (state.WasClippingPrevented)
        {
            rawLine += "（已限幅防削波）";
        }

        lines.Add(rawLine);
        return string.Join("\n", lines);
    }

    public static string FormatScanBanner(ReplayGainScanSnapshot snapshot, bool showCompletedSummary = true) =>
        snapshot.Phase switch
        {
            ReplayGainScanPhase.Running =>
                $"正在扫描响度 {snapshot.CompletedCount} / {snapshot.TotalCount}"
                + (string.IsNullOrEmpty(snapshot.CurrentTrackName) ? string.Empty : $" · {snapshot.CurrentTrackName}"),
            ReplayGainScanPhase.Completed when showCompletedSummary =>
                $"响度扫描完成：新增 {snapshot.ScannedCount} 首，跳过 {snapshot.SkippedCount} 首"
                + (snapshot.FailedCount > 0 ? $"，失败 {snapshot.FailedCount} 首" : string.Empty),
            ReplayGainScanPhase.Canceled when showCompletedSummary =>
                $"已取消响度扫描（已保存 {snapshot.ScannedCount} 首"
                + (snapshot.FailedCount > 0 ? $"，失败 {snapshot.FailedCount} 首" : string.Empty)
                + "）",
            _ => string.Empty,
        };

    private static bool IsActive(ReplayGainResolution state) =>
        state is not null && state.IsEnabled && state.HasGainData;
}
