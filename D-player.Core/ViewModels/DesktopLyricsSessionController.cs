using DPlayer.Configuration;
using DPlayer.Models;
using DPlayer.Services;

namespace DPlayer.ViewModels;

/// <summary>设置弹窗实时预览与取消回滚使用的桌面歌词状态快照。</summary>
public readonly record struct DesktopLyricsDialogSnapshot(
    bool IsEnabled,
    bool IsLocked,
    int FontSize,
    string PaletteKey,
    double? Left,
    double? Top,
    double Width);

/// <summary>桌面歌词会话状态机与持久化协调器（无 WPF 依赖，无后台计时器）。</summary>
public sealed class DesktopLyricsSessionController
{
    private readonly ISettingsPersistence _persistence;

    public DesktopLyricsSessionController(ISettingsPersistence persistence)
    {
        ArgumentNullException.ThrowIfNull(persistence);
        _persistence = persistence;
    }

    public bool IsEnabled { get; private set; }

    public bool IsLocked { get; private set; }

    public int FontSize { get; private set; } = DesktopLyricsLayoutPolicy.DefaultFontSize;

    public string PaletteKey { get; private set; } = DesktopLyricsPaletteCatalog.DefaultKey;

    public bool IsSuppressedByNowPlaying { get; private set; }

    public bool IsEffectiveVisible => IsEnabled && !IsSuppressedByNowPlaying;

    public double? SavedLeft { get; private set; }

    public double? SavedTop { get; private set; }

    public double SavedWidth { get; private set; } = DesktopLyricsLayoutPolicy.DefaultWidth;

    public event Action? StateChanged;

    public event Action? BoundsResetRequested;

    public void Initialize(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        IsEnabled = settings.DesktopLyricsEnabled;
        IsLocked = settings.DesktopLyricsLocked;
        FontSize = DesktopLyricsLayoutPolicy.ClampFontSize(settings.DesktopLyricsFontSize);
        PaletteKey = DesktopLyricsPaletteCatalog.NormalizeKey(settings.DesktopLyricsPalette);
        SavedLeft = SanitizeCoord(settings.DesktopLyricsLeft);
        SavedTop = SanitizeCoord(settings.DesktopLyricsTop);
        SavedWidth = SanitizeSavedWidth(settings.DesktopLyricsWidth);

        StateChanged?.Invoke();
    }

    public void SetEnabled(bool enabled)
    {
        if (IsEnabled == enabled)
            return;

        IsEnabled = enabled;
        StateChanged?.Invoke();
        Persist(s => s with { DesktopLyricsEnabled = enabled });
    }

    public void ToggleEnabled() => SetEnabled(!IsEnabled);

    public void SetLocked(bool locked)
    {
        if (IsLocked == locked)
            return;

        IsLocked = locked;
        StateChanged?.Invoke();
        Persist(s => s with { DesktopLyricsLocked = locked });
    }

    public void ToggleLocked() => SetLocked(!IsLocked);

    public void StepFontSize(int delta)
    {
        var next = DesktopLyricsLayoutPolicy.ClampFontSize(FontSize + delta);
        if (next == FontSize)
            return;

        FontSize = next;
        StateChanged?.Invoke();
        Persist(s => s with { DesktopLyricsFontSize = next });
    }

    public void SetSuppressedByNowPlaying(bool suppressed)
    {
        if (IsSuppressedByNowPlaying == suppressed)
            return;

        IsSuppressedByNowPlaying = suppressed;
        StateChanged?.Invoke();
    }

    public void UpdateSavedBounds(double? left, double? top, double width, bool persist = true)
    {
        var nextLeft = SanitizeCoord(left);
        var nextTop = SanitizeCoord(top);
        var nextWidth = SanitizeSavedWidth(width);

        SavedLeft = nextLeft;
        SavedTop = nextTop;
        SavedWidth = nextWidth;

        if (persist)
        {
            Persist(s => s with
            {
                DesktopLyricsLeft = nextLeft,
                DesktopLyricsTop = nextTop,
                DesktopLyricsWidth = nextWidth,
            });
        }
    }

    public DesktopLyricsDialogSnapshot CaptureSnapshot()
        => new(IsEnabled, IsLocked, FontSize, PaletteKey, SavedLeft, SavedTop, SavedWidth);

    public void PreviewSettings(
        bool isEnabled,
        bool isLocked,
        int fontSize,
        string paletteKey,
        bool resetPosition = false)
        => ApplyTransientSettings(isEnabled, isLocked, fontSize, paletteKey, resetPosition);

    public void RestoreSnapshot(DesktopLyricsDialogSnapshot snapshot)
    {
        var nextLeft = SanitizeCoord(snapshot.Left);
        var nextTop = SanitizeCoord(snapshot.Top);
        var nextWidth = SanitizeSavedWidth(snapshot.Width);
        var boundsChanged = SavedLeft != nextLeft || SavedTop != nextTop || SavedWidth != nextWidth;

        IsEnabled = snapshot.IsEnabled;
        IsLocked = snapshot.IsLocked;
        FontSize = DesktopLyricsLayoutPolicy.ClampFontSize(snapshot.FontSize);
        PaletteKey = DesktopLyricsPaletteCatalog.NormalizeKey(snapshot.PaletteKey);
        SavedLeft = nextLeft;
        SavedTop = nextTop;
        SavedWidth = nextWidth;

        if (boundsChanged)
            BoundsResetRequested?.Invoke();

        StateChanged?.Invoke();
    }

    public void ApplySavedSettings(
        bool isEnabled,
        bool isLocked,
        int fontSize,
        string paletteKey,
        bool resetPosition)
        => ApplyTransientSettings(isEnabled, isLocked, fontSize, paletteKey, resetPosition);

    private void ApplyTransientSettings(
        bool isEnabled,
        bool isLocked,
        int fontSize,
        string paletteKey,
        bool resetPosition)
    {
        IsEnabled = isEnabled;
        IsLocked = isLocked;
        FontSize = DesktopLyricsLayoutPolicy.ClampFontSize(fontSize);
        PaletteKey = DesktopLyricsPaletteCatalog.NormalizeKey(paletteKey);

        if (resetPosition)
        {
            SavedLeft = null;
            SavedTop = null;
            SavedWidth = DesktopLyricsLayoutPolicy.DefaultWidth;
            BoundsResetRequested?.Invoke();
        }

        StateChanged?.Invoke();
    }

    private void Persist(Func<AppSettings, AppSettings> mutator) => _ = PersistCoreAsync(mutator);

    private async Task PersistCoreAsync(Func<AppSettings, AppSettings> mutator)
    {
        try
        {
            await _persistence.UpdateAsync(mutator).ConfigureAwait(false);
        }
        catch
        {
            // Persistence failures must not disrupt floating desktop lyrics runtime updates.
        }
    }

    private static double? SanitizeCoord(double? value)
        => value is double d && double.IsFinite(d) ? d : null;

    private static double SanitizeSavedWidth(double value)
        => double.IsFinite(value) && value > 0
            ? Math.Clamp(value, DesktopLyricsLayoutPolicy.MinWidth, DesktopLyricsLayoutPolicy.MaxWidth)
            : DesktopLyricsLayoutPolicy.DefaultWidth;
}
