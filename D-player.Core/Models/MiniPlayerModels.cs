using System.Globalization;
using System.IO;

namespace DPlayer.Models;

/// <summary>迷你悬浮窗尺寸常量、多屏边界钳制与曲目/时间纯格式化策略。</summary>
public static class MiniPlayerLayoutPolicy
{
    public const double CardWidth = 348.0;
    public const double CardHeight = 88.0;
    public const double ShadowMarginDip = 10.0;
    public const double WindowWidth = CardWidth + ShadowMarginDip * 2; // 368.0
    public const double WindowHeight = CardHeight + ShadowMarginDip * 2; // 108.0
    public const double TopRightWorkAreaMarginDip = 16.0;
    public const float WheelVolumeStep = 0.05f;
    public const int VolumeHudVisibleMs = 950;

    public static DesktopRect ResolveBounds(
        double? savedLeft,
        double? savedTop,
        DesktopRect primaryWorkArea,
        DesktopRect virtualScreen)
    {
        var hasSavedPosition = savedLeft is double rawLeft && double.IsFinite(rawLeft)
                               && savedTop is double rawTop && double.IsFinite(rawTop);

        double left;
        double top;

        if (hasSavedPosition)
        {
            left = savedLeft.GetValueOrDefault();
            top = savedTop.GetValueOrDefault();
        }
        else
        {
            left = primaryWorkArea.Right - WindowWidth - TopRightWorkAreaMarginDip;
            top = primaryWorkArea.Top + TopRightWorkAreaMarginDip;
        }

        left = Math.Clamp(left, virtualScreen.Left, Math.Max(virtualScreen.Left, virtualScreen.Right - WindowWidth));
        top = Math.Clamp(top, virtualScreen.Top, Math.Max(virtualScreen.Top, virtualScreen.Bottom - WindowHeight));

        return new DesktopRect(left, top, WindowWidth, WindowHeight);
    }

    public static string FormatTrackTitle(Track? track)
    {
        if (track is null)
            return "D-player";

        if (!string.IsNullOrWhiteSpace(track.Title))
            return track.Title.Trim();

        var fileName = string.IsNullOrWhiteSpace(track.FilePath)
            ? string.Empty
            : (Path.GetFileNameWithoutExtension(track.FilePath)?.Trim() ?? string.Empty);

        return fileName.Length > 0 ? fileName : "未知曲目";
    }

    public static string FormatTrackSubtitle(Track? track)
    {
        if (track is null)
            return "未加载曲目";

        var artist = !string.IsNullOrWhiteSpace(track.Artist) ? track.Artist.Trim() : string.Empty;
        var album = !string.IsNullOrWhiteSpace(track.Album) ? track.Album.Trim() : string.Empty;

        return (artist.Length > 0, album.Length > 0) switch
        {
            (true, true) => $"{artist} · {album}",
            (true, false) => artist,
            (false, true) => album,
            _ => "未知艺术家",
        };
    }

    public static string FormatTime(TimeSpan value)
    {
        var clamped = value <= TimeSpan.Zero ? TimeSpan.Zero : value;
        if (clamped >= TimeSpan.FromHours(1))
        {
            var totalHours = clamped.Days * 24L + clamped.Hours;
            return string.Create(CultureInfo.InvariantCulture, $"{totalHours}:{clamped.Minutes:D2}:{clamped.Seconds:D2}");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{clamped.Minutes}:{clamped.Seconds:D2}");
    }
}
