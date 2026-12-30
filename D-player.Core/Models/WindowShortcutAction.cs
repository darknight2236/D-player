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
    J,
    D,
    L,
    I,
    F11,
    Comma,
    Escape,
    Enter,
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
    bool IsRepeat,
    bool IsPlayQueueOpen = false,
    bool IsNowPlayingOpen = false,
    bool IsPlaylistFilterExpanded = false);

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
    FocusPlaylistFilter,
    ClearOrClosePlaylistFilter,
    LocateCurrentTrack,
    OpenSettings,
    TogglePlayQueue,
    ClosePlayQueue,
    ToggleDesktopLyrics,
    EnterMiniPlayer,
    ToggleNowPlaying,
    ToggleNowPlayingFullscreen,
    CloseNowPlaying,
    OpenTrackProperties,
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

        // 仅接受精确修饰键集合（无修饰、纯 Control、纯 Alt 或 Control+Shift），其中纯 Alt 仅放行 Alt+Enter，其余 Alt 组合键均返回 None
        if (modifiers is not (ShortcutModifiers.None or ShortcutModifiers.Control or ShortcutModifiers.Alt or (ShortcutModifiers.Control | ShortcutModifiers.Shift)))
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
                context.IsRepeat || context.IsNowPlayingOpen
                    ? WindowShortcutAction.None
                    : context.IsLibraryViewActive
                        ? WindowShortcutAction.FocusLibrarySearch
                        : WindowShortcutAction.FocusPlaylistFilter,

            (ShortcutKey.J, ShortcutModifiers.Control) =>
                context.IsRepeat
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.LocateCurrentTrack,

            (ShortcutKey.Comma, ShortcutModifiers.Control) =>
                context.IsRepeat
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.OpenSettings,

            (ShortcutKey.L, ShortcutModifiers.Control) =>
                context.IsRepeat
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.TogglePlayQueue,

            (ShortcutKey.D, ShortcutModifiers.Control) =>
                context.IsRepeat
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.ToggleDesktopLyrics,

            (ShortcutKey.M, ShortcutModifiers.Control | ShortcutModifiers.Shift) =>
                context.IsRepeat
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.EnterMiniPlayer,

            (ShortcutKey.I, ShortcutModifiers.Control) =>
                context.IsRepeat
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.ToggleNowPlaying,

            (ShortcutKey.F11, ShortcutModifiers.None) =>
                context.IsRepeat
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.ToggleNowPlayingFullscreen,

            (ShortcutKey.Enter, ShortcutModifiers.Alt) =>
                context.IsRepeat || context.IsTextInputFocused
                    ? WindowShortcutAction.None
                    : WindowShortcutAction.OpenTrackProperties,

            (ShortcutKey.Escape, ShortcutModifiers.None) =>
                context.IsRepeat
                    ? WindowShortcutAction.None
                    : context.IsPlayQueueOpen
                        ? WindowShortcutAction.ClosePlayQueue
                        : context.IsNowPlayingOpen
                            ? WindowShortcutAction.CloseNowPlaying
                            : !context.IsLibraryViewActive && context.IsPlaylistFilterExpanded
                                ? WindowShortcutAction.ClearOrClosePlaylistFilter
                                : WindowShortcutAction.None,

            _ => WindowShortcutAction.None,
        };
    }
}

/// <summary>单条快捷键说明项（Actions 用于与 WindowShortcutAction 枚举做防漂移校验）。</summary>
public sealed record ShortcutHintItem(
    string KeyGesture,
    string Description,
    IReadOnlyList<WindowShortcutAction> Actions);

/// <summary>设置页快捷键总表分组。</summary>
public sealed record ShortcutHintGroup(
    string Title,
    IReadOnlyList<ShortcutHintItem> Items);

/// <summary>应用内快捷键只读同源目录（供 WPF 设置页 x:Static 直接绑定，与 Core 保持零 UI 依赖）。</summary>
public static class WindowShortcutCatalog
{
    public static IReadOnlyList<ShortcutHintGroup> Groups { get; } =
    [
        new(
            "播放控制",
            [
                new("Space", "播放 / 暂停", [WindowShortcutAction.TogglePlayPause]),
                new("← / →", "快退 / 快进 5 秒", [WindowShortcutAction.SeekBackward, WindowShortcutAction.SeekForward]),
                new("Ctrl + ← / →", "上一首 / 下一首", [WindowShortcutAction.PreviousTrack, WindowShortcutAction.NextTrack]),
                new("Ctrl + ↑ / ↓", "音量 +5% / -5%", [WindowShortcutAction.VolumeUp, WindowShortcutAction.VolumeDown]),
                new("Ctrl + M", "静音 / 取消静音", [WindowShortcutAction.ToggleMute]),
                new("多媒体键", "系统媒体控制", []),
            ]),
        new(
            "导航与列表",
            [
                new("Ctrl + F", "聚焦音乐库搜索框 / 歌单过滤框", [WindowShortcutAction.FocusLibrarySearch, WindowShortcutAction.FocusPlaylistFilter]),
                new("Ctrl + J", "定位当前播放曲目", [WindowShortcutAction.LocateCurrentTrack]),
                new("Ctrl + D", "开启 / 关闭桌面歌词", [WindowShortcutAction.ToggleDesktopLyrics]),
                new("Ctrl + Shift + M", "切换迷你悬浮窗", [WindowShortcutAction.EnterMiniPlayer]),
                new("Ctrl + L", "打开 / 收起正在播放队列", [WindowShortcutAction.TogglePlayQueue]),
                new("Ctrl + I", "打开 / 收起沉浸播放页", [WindowShortcutAction.ToggleNowPlaying]),
                new("F11", "沉浸播放页真全屏切换", [WindowShortcutAction.ToggleNowPlayingFullscreen]),
                new("Ctrl + ,", "打开设置", [WindowShortcutAction.OpenSettings]),
                new("Esc", "关闭队列抽屉 / 退出沉浸播放页 / 清空搜索或过滤", [WindowShortcutAction.ClosePlayQueue, WindowShortcutAction.CloseNowPlaying, WindowShortcutAction.ClearOrClosePlaylistFilter]),
                new("Alt + Enter", "查看曲目属性", [WindowShortcutAction.OpenTrackProperties]),
                new("Enter", "打开选中项 / 播放选中曲目", []),
                new("Delete", "从当前歌单移除选中曲目", []),
            ]),
    ];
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
