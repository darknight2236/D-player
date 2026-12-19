namespace DPlayer.Models;

/// <summary>主窗口快捷键关注的抽象键位（与具体 UI 框架解耦，供 Core 纯函数测试）。</summary>
public enum ShortcutKey
{
    Other,
    Space,
    Left,
    Right,
    Up,
    Down,
    M,
    F,
    Comma,
}

/// <summary>主窗口快捷键关注的修饰键位掩码。</summary>
[Flags]
public enum ShortcutModifiers
{
    None = 0,
    Control = 1,
    Alt = 2,
    Shift = 4,
}

/// <summary>按键发生时的焦点与窗口状态快照，用于精确避让文本框、菜单、模态窗与滑块。</summary>
public readonly record struct ShortcutFocusContext(
    bool IsBlockedByModalOrMenu,
    bool IsTextInputFocused,
    bool IsSliderFocused,
    bool IsSpaceConsumerFocused,
    bool IsLibraryViewActive,
    bool IsRepeat);

/// <summary>主窗口快捷键解析后的语义动作。</summary>
public enum WindowShortcutAction
{
    None,
    TogglePlayPause,
    SeekBackward,
    SeekForward,
    PreviousTrack,
    NextTrack,
    VolumeUp,
    VolumeDown,
    ToggleMute,
    FocusLibrarySearch,
    OpenSettings,
}

/// <summary>纯函数主窗口快捷键决策器：统一键位映射、长按连发过滤与智能焦点避让。</summary>
public static class WindowShortcutResolver
{
    public static WindowShortcutAction Resolve(
        ShortcutKey key,
        ShortcutModifiers modifiers,
        ShortcutFocusContext context)
    {
        if (context.IsBlockedByModalOrMenu)
            return WindowShortcutAction.None;

        // 仅接受精确修饰键集合（无修饰或纯 Control），避免劫持 ListBox Shift/Ctrl+Space 多选及系统 Alt 组合键
        if (modifiers is not (ShortcutModifiers.None or ShortcutModifiers.Control))
            return WindowShortcutAction.None;

        return (key, modifiers) switch
        {
            (ShortcutKey.Space, ShortcutModifiers.None) =>
                context.IsRepeat || context.IsTextInputFocused || context.IsSliderFocused || context.IsSpaceConsumerFocused
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.TogglePlayPause,

            (ShortcutKey.Left, ShortcutModifiers.None) =>
                context.IsTextInputFocused || context.IsSliderFocused
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.SeekBackward,

            (ShortcutKey.Right, ShortcutModifiers.None) =>
                context.IsTextInputFocused || context.IsSliderFocused
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.SeekForward,

            (ShortcutKey.Left, ShortcutModifiers.Control) =>
                context.IsRepeat || context.IsTextInputFocused
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.PreviousTrack,

            (ShortcutKey.Right, ShortcutModifiers.Control) =>
                context.IsRepeat || context.IsTextInputFocused
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.NextTrack,

            (ShortcutKey.Up, ShortcutModifiers.Control) =>
                context.IsTextInputFocused
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.VolumeUp,

            (ShortcutKey.Down, ShortcutModifiers.Control) =>
                context.IsTextInputFocused
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.VolumeDown,

            (ShortcutKey.M, ShortcutModifiers.Control) =>
                context.IsRepeat || context.IsTextInputFocused
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.ToggleMute,

            (ShortcutKey.F, ShortcutModifiers.Control) =>
                context.IsRepeat || !context.IsLibraryViewActive
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.FocusLibrarySearch,

            (ShortcutKey.Comma, ShortcutModifiers.Control) =>
                context.IsRepeat
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.OpenSettings,

            _ => WindowShortcutAction.None,
        };
    }
}

/// <summary>托盘悬停提示词格式化器，确保严格适配 Win32 NOTIFYICONDATAW.szTip[128] 且不劈裂 UTF-16 代理对。</summary>
public static class TrayTooltipFormatter
{
    public const int MaxLength = 120;
    private const string AppTitle = "D-player";

    public static string Format(Track? currentTrack)
    {
        if (currentTrack is null || string.IsNullOrWhiteSpace(currentTrack.Title))
            return AppTitle;

        var raw = !string.IsNullOrWhiteSpace(currentTrack.Artist)
            ? $"{AppTitle} — {currentTrack.Artist} - {currentTrack.Title}"
            : $"{AppTitle} — {currentTrack.Title}";

        if (raw.Length <= MaxLength)
            return raw;

        var cut = MaxLength - 1;
        if (cut > 0 && char.IsHighSurrogate(raw[cut - 1]))
            cut--;

        return string.Concat(raw.AsSpan(0, cut), "…");
    }
}
