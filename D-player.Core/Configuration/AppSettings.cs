using DPlayer.Models;

namespace DPlayer.Configuration;

/// <summary>
/// 应用全局配置 —— 同时承担两种角色：
/// 1) 启动默认值快照：通过 IOptions&lt;AppSettings&gt; 绑定 appsettings.json 的 "Player" 节；
/// 2) 运行时持久化载体：由 JsonSettingsPersistence 读写 %LocalAppData%\D-player\settings.json。
///
/// 使用 record + init 属性，通过 `with` 表达式不可变更新，避免并发写入时的数据竞争。
/// </summary>
public sealed record AppSettings
{
    /// <summary>默认音量 0.0~1.0，VM 启动时套用并随用户拖动音量条持久化。</summary>
    public float DefaultVolume { get; init; } = 0.8f;

    /// <summary>点击主窗口关闭按钮时是否最小化到系统托盘而非退出应用（默认关闭）。</summary>
    public bool CloseToTray { get; init; } = false;

    /// <summary>右栏 TrackInfoView 封面是否收起为紧凑横条（默认展开）。</summary>
    public bool TrackInfoCoverCollapsed { get; init; } = false;

    /// <summary>音频输出模式：WasapiShared / WasapiExclusive / Asio。</summary>
    public string OutputMode { get; init; } = "WasapiShared";

    /// <summary>音乐库根目录（多根、递归扫描）；空数组 = 尚未配置。</summary>
    public string[] LibraryFolders { get; init; } = Array.Empty<string>();

    /// <summary>自定义外部歌词搜索目录（同目录未命中时按顺序查找）；空数组 = 仅查找同目录与内嵌歌词。</summary>
    public string[] LyricsFolders { get; init; } = Array.Empty<string>();

    /// <summary>用户首选 WASAPI 输出设备 ID；null 表示「系统默认输出」。</summary>
    public string? PreferredDeviceId { get; init; }

    /// <summary>用户首选 WASAPI 输出设备的友好名称快照（供设备离线时显示）；<see cref="PreferredDeviceId"/> 为 null 时应为 null。</summary>
    public string? PreferredDeviceName { get; init; }

    /// <summary>用户首选 ASIO 驱动名称（与 WASAPI 设备偏好正交独立）；null 表示尚未选择。</summary>
    public string? PreferredAsioDriver { get; init; }

    /// <summary>上次播放的文件路径（断点续播：暂停/停止/切歌/关闭时写入，启动时据此就位）。</summary>
    public string? LastPlayedPath { get; init; }

    /// <summary>上次播放位置（秒），与 <see cref="LastPlayedPath"/> 配对；启动恢复时 Seek 到该位置。</summary>
    public double LastPlayedPositionSeconds { get; init; }

    // ====== 音乐库导航状态（关闭时保存，启动时恢复） ======

    /// <summary>上次退出时是否停留在音乐库视图。</summary>
    public bool LibraryViewActive { get; init; }

    /// <summary>音乐库页签（Artists/Albums/ArtistDetail/AlbumDetail）；不持久化具体控件。</summary>
    public string? LibraryViewPage { get; init; }

    /// <summary>艺术家详情恢复用的艺术家名。</summary>
    public string? LibraryViewArtistName { get; init; }

    /// <summary>专辑详情恢复用的曲目路径（专辑身份以所在文件夹为准，路径可唯一定位）。</summary>
    public string? LibraryViewAlbumTrackPath { get; init; }

    // 窗口几何 —— 关闭时由 MainWindow.Window_Closing 写入，启动时读取
    public double WindowLeft { get; init; }
    public double WindowTop { get; init; }
    public double WindowWidth { get; init; } = 800;
    public double WindowHeight { get; init; } = 450;

    // ====== Phase 13: 频谱可视化 ======

    /// <summary>启用频谱可视化</summary>
    public bool SpectrumEnabled { get; init; } = true;

    /// <summary>频谱灵敏度 (0.5 ~ 2.0)</summary>
    public double SpectrumSensitivity { get; init; } = 1.0;

    /// <summary>频谱颜色主题 (0=紫, 1=蓝, 2=绿, 3=彩虹)</summary>
    public int SpectrumColorTheme { get; init; } = 0;

    /// <summary>频谱动画平滑度 (0.0 ~ 0.95)</summary>
    public double SpectrumSmoothing { get; init; } = 0.8;

    // ====== Phase 14: 均衡器 ======

    /// <summary>启用均衡器（默认关，透明旁路）。</summary>
    public bool EqualizerEnabled { get; init; } = false;

    /// <summary>EQ 前置放大 dB（-12 ~ +12）。</summary>
    public double EqualizerPreamp { get; init; } = 0;

    /// <summary>EQ 10 段增益 dB（各 -12 ~ +12）；序列化为 JSON 数组。</summary>
    public double[] EqualizerBands { get; init; } = new double[10];

    /// <summary>EQ 当前预设名（手动偏离即 "Custom"）。</summary>
    public string EqualizerPreset { get; init; } = "Flat";

    // ====== Phase 39: ReplayGain 响度均衡 ======

    /// <summary>ReplayGain 模式：Off / Auto / Track / Album。</summary>
    public string ReplayGainMode { get; init; } = "Off";

    /// <summary>含 ReplayGain 标签曲目的前置增益 dB（-12 ~ +12）。</summary>
    public double ReplayGainPreampWithRgDb { get; init; } = 0.0;

    /// <summary>无 ReplayGain 标签曲目的前置增益 dB（-12 ~ +12）。</summary>
    public double ReplayGainPreampWithoutRgDb { get; init; } = 0.0;

    /// <summary>是否根据 Peak 值限制增益以防削波（默认开启）。</summary>
    public bool ReplayGainPreventClipping { get; init; } = true;

    // ====== Phase 41: 外观主题与窗口亚克力 ======

    /// <summary>应用主题模式：Dark / Light / System。</summary>
    public string ThemeMode { get; init; } = "Dark";

    /// <summary>是否启用窗口亚克力半透明材质。</summary>
    public bool EnableAcrylicBackdrop { get; init; } = true;

    // ====== Phase 44: 沉浸播放页与前台闲置自动进入 ======

    /// <summary>前台播放闲置一段时间后是否自动进入沉浸播放页。</summary>
    public bool NowPlayingAutoOpenEnabled { get; init; } = false;

    /// <summary>前台播放闲置自动进入沉浸播放页的等待秒数（非法值归一化为 180）。</summary>
    public int NowPlayingAutoOpenIdleSeconds { get; init; } = NowPlayingIdleCatalog.DefaultIdleSeconds;

    // ====== Phase 45: 悬浮双行桌面歌词 ======

    /// <summary>是否开启桌面歌词浮窗。</summary>
    public bool DesktopLyricsEnabled { get; init; } = false;

    /// <summary>桌面歌词是否处于锁定（鼠标穿透）状态。</summary>
    public bool DesktopLyricsLocked { get; init; } = false;

    /// <summary>桌面歌词主行字号（20~40 DIP）。</summary>
    public int DesktopLyricsFontSize { get; init; } = DesktopLyricsLayoutPolicy.DefaultFontSize;

    /// <summary>桌面歌词渐变字色预设键。</summary>
    public string DesktopLyricsPalette { get; init; } = DesktopLyricsPaletteCatalog.DefaultKey;

    /// <summary>桌面歌词上次保存的左上角 X 坐标（DIP）；null 表示使用主屏底部居中默认位置。</summary>
    public double? DesktopLyricsLeft { get; init; }

    /// <summary>桌面歌词上次保存的左上角 Y 坐标（DIP）；null 表示使用主屏底部居中默认位置。</summary>
    public double? DesktopLyricsTop { get; init; }

    /// <summary>桌面歌词上次保存的窗口宽度（DIP）。</summary>
    public double DesktopLyricsWidth { get; init; } = DesktopLyricsLayoutPolicy.DefaultWidth;

    // ====== Phase 46: 琉璃迷你悬浮窗 ======

    /// <summary>最小化主窗口时是否自动切换为迷你悬浮窗（默认关闭）。</summary>
    public bool MiniPlayerAutoOpenOnMinimize { get; init; } = false;

    /// <summary>迷你悬浮窗上次保存的外框左上角 X 坐标（DIP）；null 表示停靠主屏工作区右上角默认位置。</summary>
    public double? MiniPlayerLeft { get; init; }

    /// <summary>迷你悬浮窗上次保存的外框左上角 Y 坐标（DIP）；null 表示停靠主屏工作区右上角默认位置。</summary>
    public double? MiniPlayerTop { get; init; }

    // ====== Phase 48: 音乐库三页排序偏好 ======

    /// <summary>音乐库艺术家列表页排序维度键。</summary>
    public string LibraryArtistSortBy { get; init; } = "Name";

    /// <summary>音乐库艺术家列表页是否升序排列。</summary>
    public bool LibraryArtistSortAscending { get; init; } = true;

    /// <summary>音乐库专辑网格页排序维度键。</summary>
    public string LibraryAlbumSortBy { get; init; } = "Title";

    /// <summary>音乐库专辑网格页是否升序排列。</summary>
    public bool LibraryAlbumSortAscending { get; init; } = true;

    /// <summary>音乐库艺术家详情页专辑区排序维度键。</summary>
    public string LibraryArtistDetailSortBy { get; init; } = "Title";

    /// <summary>音乐库艺术家详情页专辑区是否升序排列。</summary>
    public bool LibraryArtistDetailSortAscending { get; init; } = true;
}
