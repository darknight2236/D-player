using System.IO;

namespace DPlayer.Models;

/// <summary>WPF 无关的 RGBA 颜色值，供桌面歌词色板预设与渲染层共享。</summary>
public readonly record struct RgbaColor(byte R, byte G, byte B, byte A = 255);

/// <summary>WPF 无关的逻辑像素矩形（DIP）。</summary>
public readonly record struct DesktopRect(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>桌面歌词副行内容语义分类。</summary>
public enum DesktopLyricsSecondaryKind
{
    None,
    Translation,
    NextLinePreview,
    Metadata,
}

/// <summary>单帧桌面歌词显示快照（主行、副行、副行语义与悬停工具栏标题）。</summary>
public sealed record DesktopLyricsSnapshot(
    string PrimaryText,
    string SecondaryText,
    DesktopLyricsSecondaryKind SecondaryKind,
    string ToolbarTitle);

/// <summary>桌面歌词渐变字色预设。</summary>
public sealed record DesktopLyricsPaletteOption(
    string Key,
    string DisplayName,
    RgbaColor PrimaryTop,
    RgbaColor PrimaryMid,
    RgbaColor PrimaryBottom,
    RgbaColor SecondaryFill,
    RgbaColor OuterStroke,
    RgbaColor DropShadow);

/// <summary>桌面歌词字色预设只读同源目录。</summary>
public static class DesktopLyricsPaletteCatalog
{
    public const string DefaultKey = "TwilightCrystal";

    public static IReadOnlyList<DesktopLyricsPaletteOption> All { get; } =
    [
        new(
            Key: "TwilightCrystal",
            DisplayName: "暮紫晶白",
            PrimaryTop: new RgbaColor(255, 255, 255, 255),
            PrimaryMid: new RgbaColor(235, 227, 255, 255),
            PrimaryBottom: new RgbaColor(201, 181, 255, 255),
            SecondaryFill: new RgbaColor(246, 247, 252, 255),
            OuterStroke: new RgbaColor(24, 20, 44, 219),
            DropShadow: new RgbaColor(10, 10, 24, 112)),
        new(
            Key: "VividViolet",
            DisplayName: "晴紫琉璃",
            PrimaryTop: new RgbaColor(243, 237, 255, 255),
            PrimaryMid: new RgbaColor(203, 184, 255, 255),
            PrimaryBottom: new RgbaColor(165, 138, 255, 255),
            SecondaryFill: new RgbaColor(244, 245, 251, 255),
            OuterStroke: new RgbaColor(24, 20, 44, 224),
            DropShadow: new RgbaColor(10, 10, 24, 112)),
        new(
            Key: "FrostCyan",
            DisplayName: "冰青晴璃",
            PrimaryTop: new RgbaColor(255, 255, 255, 255),
            PrimaryMid: new RgbaColor(204, 243, 255, 255),
            PrimaryBottom: new RgbaColor(130, 218, 255, 255),
            SecondaryFill: new RgbaColor(243, 249, 253, 255),
            OuterStroke: new RgbaColor(18, 30, 51, 219),
            DropShadow: new RgbaColor(10, 10, 24, 112)),
        new(
            Key: "WarmAmber",
            DisplayName: "暖金琥珀",
            PrimaryTop: new RgbaColor(255, 255, 255, 255),
            PrimaryMid: new RgbaColor(255, 234, 192, 255),
            PrimaryBottom: new RgbaColor(255, 201, 120, 255),
            SecondaryFill: new RgbaColor(250, 246, 239, 255),
            OuterStroke: new RgbaColor(38, 25, 20, 219),
            DropShadow: new RgbaColor(10, 10, 24, 112)),
    ];

    public static string NormalizeKey(string? key)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            var trimmed = key.Trim();
            foreach (var option in All)
            {
                if (string.Equals(option.Key, trimmed, StringComparison.OrdinalIgnoreCase))
                    return option.Key;
            }
        }

        return DefaultKey;
    }

    public static DesktopLyricsPaletteOption Resolve(string? key)
    {
        var normalized = NormalizeKey(key);
        foreach (var option in All)
        {
            if (string.Equals(option.Key, normalized, StringComparison.Ordinal))
                return option;
        }

        return All[0];
    }
}

/// <summary>桌面歌词字号、宽度与多屏边界钳制纯策略。</summary>
public static class DesktopLyricsLayoutPolicy
{
    public const int DefaultFontSize = 28;
    public const int MinFontSize = 20;
    public const int MaxFontSize = 40;
    public const int FontSizeStep = 2;
    public const double DefaultWidth = 760.0;
    public const double MinWidth = 420.0;
    public const double MaxWidth = 1400.0;
    public const double BottomWorkAreaMarginDip = 48.0;
    public const int LockedUnlockHoverDelayMs = 250;

    public static int ClampFontSize(int fontSize) => Math.Clamp(fontSize, MinFontSize, MaxFontSize);

    public static int GetSecondaryFontSize(int primaryFontSize, DesktopLyricsSecondaryKind kind)
    {
        var clamped = ClampFontSize(primaryFontSize);
        return kind == DesktopLyricsSecondaryKind.Translation
            ? Math.Max(14, (int)Math.Round(clamped * 0.72))
            : Math.Max(15, (int)Math.Round(clamped * 0.78));
    }

    public static double ClampWidth(double width, double availableScreenWidth)
    {
        var max = double.IsFinite(availableScreenWidth) && availableScreenWidth > 0
            ? Math.Max(MinWidth, Math.Min(MaxWidth, availableScreenWidth - 32.0))
            : MaxWidth;
        var candidate = double.IsFinite(width) && width > 0 ? width : DefaultWidth;
        return Math.Clamp(candidate, MinWidth, max);
    }

    public static DesktopRect ResolveBounds(
        double? savedLeft,
        double? savedTop,
        double savedWidth,
        double windowHeight,
        DesktopRect primaryWorkArea,
        DesktopRect virtualScreen)
    {
        var height = double.IsFinite(windowHeight) && windowHeight >= 0 ? windowHeight : 0.0;
        var hasWorkAreaWidth = double.IsFinite(primaryWorkArea.Width) && primaryWorkArea.Width > 0;
        var hasVirtualWidth = double.IsFinite(virtualScreen.Width) && virtualScreen.Width > 0;
        var hasSavedPosition = savedLeft.HasValue && double.IsFinite(savedLeft.GetValueOrDefault())
                               && savedTop.HasValue && double.IsFinite(savedTop.GetValueOrDefault());
        var availableWidth = hasSavedPosition
            ? (hasVirtualWidth ? virtualScreen.Width : hasWorkAreaWidth ? primaryWorkArea.Width : MaxWidth)
            : (hasWorkAreaWidth ? primaryWorkArea.Width : hasVirtualWidth ? virtualScreen.Width : MaxWidth);

        var width = ClampWidth(savedWidth, availableWidth);
        double left;
        double top;

        if (hasSavedPosition)
        {
            left = savedLeft.GetValueOrDefault();
            top = savedTop.GetValueOrDefault();
        }
        else
        {
            left = primaryWorkArea.Left + (primaryWorkArea.Width - width) / 2.0;
            top = primaryWorkArea.Bottom - height - BottomWorkAreaMarginDip;
        }

        left = Math.Clamp(left, virtualScreen.Left, Math.Max(virtualScreen.Left, virtualScreen.Right - width));
        top = Math.Clamp(top, virtualScreen.Top, Math.Max(virtualScreen.Top, virtualScreen.Bottom - height));

        return new DesktopRect(left, top, width, height);
    }
}

/// <summary>物理像素矩形（Win32 光标命中与锁定态解锁按钮桥接判定共用）。</summary>
public readonly record struct PhysicalRect(int Left, int Top, int Right, int Bottom)
{
    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;

    public PhysicalRect UnionWithBridge(PhysicalRect other, int bridgePadPx = 8)
    {
        var pad = Math.Max(0, bridgePadPx);
        return new PhysicalRect(
            Math.Min(Left, other.Left) - pad,
            Math.Min(Top, other.Top) - pad,
            Math.Max(Right, other.Right) + pad,
            Math.Max(Bottom, other.Bottom) + pad);
    }

    public static bool IsPointInHoverZone(
        int cursorX,
        int cursorY,
        PhysicalRect lyricsRect,
        PhysicalRect? visibleUnlockRect,
        int bridgePadPx = 8)
    {
        if (lyricsRect.Contains(cursorX, cursorY))
            return true;

        if (visibleUnlockRect is not { } unlock)
            return false;

        if (unlock.Contains(cursorX, cursorY))
            return true;

        var pad = Math.Max(0, bridgePadPx);
        if (cursorX >= unlock.Left - pad && cursorX < unlock.Right + pad)
        {
            if (unlock.Bottom <= lyricsRect.Top && lyricsRect.Top - unlock.Bottom <= pad * 2
                && cursorY >= unlock.Bottom - pad && cursorY < lyricsRect.Top + pad)
            {
                return true;
            }

            if (lyricsRect.Bottom <= unlock.Top && unlock.Top - lyricsRect.Bottom <= pad * 2
                && cursorY >= lyricsRect.Bottom - pad && cursorY < unlock.Top + pad)
            {
                return true;
            }
        }

        if (cursorY >= unlock.Top - pad && cursorY < unlock.Bottom + pad)
        {
            if (unlock.Right <= lyricsRect.Left && lyricsRect.Left - unlock.Right <= pad * 2
                && cursorX >= unlock.Right - pad && cursorX < lyricsRect.Left + pad)
            {
                return true;
            }

            if (lyricsRect.Right <= unlock.Left && unlock.Left - lyricsRect.Right <= pad * 2
                && cursorX >= lyricsRect.Right - pad && cursorX < unlock.Left + pad)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>锁定态鼠标悬停 250ms 才显露解锁徽章的纯同步状态机。</summary>
public sealed class LockedHoverProbeState
{
    private long? _hoverStartTimestamp;

    public bool IsUnlockVisible { get; private set; }

    public bool EvaluateTick(
        bool isInsideHoverZone,
        long nowTimestamp,
        long timestampFrequency,
        int requiredDelayMs = DesktopLyricsLayoutPolicy.LockedUnlockHoverDelayMs)
    {
        if (!isInsideHoverZone)
        {
            Reset();
            return false;
        }

        if (IsUnlockVisible)
            return true;

        _hoverStartTimestamp ??= nowTimestamp;
        var elapsedMs = timestampFrequency <= 0
            ? 1000.0
            : Math.Max(0.0, (nowTimestamp - _hoverStartTimestamp.Value) * 1000.0 / timestampFrequency);

        if (elapsedMs >= Math.Max(0, requiredDelayMs))
            IsUnlockVisible = true;

        return IsUnlockVisible;
    }

    public void Reset()
    {
        _hoverStartTimestamp = null;
        IsUnlockVisible = false;
    }
}

/// <summary>桌面歌词主/副行纯函数解析器（双语优先译文，单语顺延预览，跳过空白间奏行）。</summary>
public static class DesktopLyricsLineResolver
{
    public static DesktopLyricsSnapshot Resolve(
        Track? currentTrack,
        int lineCount,
        Func<int, (string PrimaryText, string? SecondaryText)> getLine,
        int activeLyricIndex,
        bool hasLyrics,
        bool isSyncedLyrics)
    {
        ArgumentNullException.ThrowIfNull(getLine);

        if (currentTrack is null)
            return new DesktopLyricsSnapshot("D-player", string.Empty, DesktopLyricsSecondaryKind.None, "D-player");

        var title = !string.IsNullOrWhiteSpace(currentTrack.Title)
            ? currentTrack.Title.Trim()
            : (Path.GetFileNameWithoutExtension(currentTrack.FilePath)?.Trim() ?? string.Empty);
        var artist = !string.IsNullOrWhiteSpace(currentTrack.Artist)
            ? currentTrack.Artist.Trim()
            : string.Empty;

        var toolbarTitle = (artist.Length > 0, title.Length > 0) switch
        {
            (true, true) => $"{artist} - {title}",
            (false, true) => title,
            (true, false) => artist,
            _ => "D-player",
        };

        var displayTitle = title.Length > 0 ? title : "未知曲目";

        if (hasLyrics && isSyncedLyrics && lineCount > 0)
        {
            if (activeLyricIndex >= 0 && activeLyricIndex < lineCount)
            {
                var (rawPrimary, rawSecondary) = getLine(activeLyricIndex);
                var primary = string.IsNullOrWhiteSpace(rawPrimary) ? "⋯" : rawPrimary.Trim();

                if (!string.IsNullOrWhiteSpace(rawSecondary))
                {
                    return new DesktopLyricsSnapshot(
                        primary,
                        rawSecondary.Trim(),
                        DesktopLyricsSecondaryKind.Translation,
                        toolbarTitle);
                }

                var nextLine = FindFirstNonEmptyPrimary(lineCount, activeLyricIndex + 1, getLine);
                return nextLine is not null
                    ? new DesktopLyricsSnapshot(primary, nextLine, DesktopLyricsSecondaryKind.NextLinePreview, toolbarTitle)
                    : new DesktopLyricsSnapshot(primary, string.Empty, DesktopLyricsSecondaryKind.None, toolbarTitle);
            }

            var firstLine = FindFirstNonEmptyPrimary(lineCount, 0, getLine);
            if (firstLine is not null)
                return new DesktopLyricsSnapshot(displayTitle, firstLine, DesktopLyricsSecondaryKind.NextLinePreview, toolbarTitle);

            return artist.Length > 0
                ? new DesktopLyricsSnapshot(displayTitle, artist, DesktopLyricsSecondaryKind.Metadata, toolbarTitle)
                : new DesktopLyricsSnapshot(displayTitle, string.Empty, DesktopLyricsSecondaryKind.None, toolbarTitle);
        }

        var album = !string.IsNullOrWhiteSpace(currentTrack.Album) ? currentTrack.Album.Trim() : string.Empty;
        var metadata = artist.Length > 0 ? artist : album;
        return metadata.Length > 0
            ? new DesktopLyricsSnapshot(displayTitle, metadata, DesktopLyricsSecondaryKind.Metadata, toolbarTitle)
            : new DesktopLyricsSnapshot(displayTitle, string.Empty, DesktopLyricsSecondaryKind.None, toolbarTitle);
    }

    private static string? FindFirstNonEmptyPrimary(
        int lineCount,
        int startIndex,
        Func<int, (string PrimaryText, string? SecondaryText)> getLine)
    {
        for (var i = Math.Max(0, startIndex); i < lineCount; i++)
        {
            var candidate = getLine(i).PrimaryText;
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate.Trim();
        }

        return null;
    }
}
