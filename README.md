# D-player

> 本地优先的 Windows 音乐播放器（.NET 11 + NAudio）。共享层 `D-player.Core` 为 WPF-free；**WPF 主壳**承载完整功能，WinUI 3 壳自 2026-11-02 冻结，仅由门禁 3 编译防腐烂。原名 UmaPlayer，C# 命名空间为 `DPlayer`。

## 特性

- **播放**：播放 / 暂停 / 上一首 / 下一首 / 随机 / 循环；进度条拖拽与单击跳转（≈30 Hz 节流）；音量滑块、窄窗（`< 685px`）悬停喇叭弹出竖向音量胶囊、滚轮 `±5%` 微调与一键静音；**同规格采样级无缝播放（Gapless Playback，Phase 34）**：同采样率与声道数的连续曲目通过链头无锁拼接器 0 静音帧不断流衔接（保 EQ 滤波、FFT 频谱与独占/ASIO 外置 DAC 时钟锁），覆盖顺序 / 列表循环 / 单曲循环 / 随机预抽签与曲中队列编辑及热切输出，异规格或损坏文件静默回退原生采样率重建。
- **三态音频输出与直通（WASAPI 共享 / WASAPI 独占 / ASIO）**（Phase 31 / 32 / 35）：底栏一键菜单与「设置」弹窗双向同步三态输出模式与双轨设备偏好（WASAPI `PreferredDeviceId`/`PreferredDeviceName` 与 ASIO `PreferredAsioDriver` 正交独立）；WASAPI 独占按原生采样率直通并内置 5 档高位深协商（含 `32-bit Int` / `24-in-32`）、静音门控暂停、MMCSS `"Pro Audio"` 三档周期回退与启动断点无输出待命；ASIO 模式基于 `NAudio.Asio 3.4.0` `AsioDevice` 与专属惰性 Win32 `HWND_MESSAGE` STA 消息泵宿主，面向双声道 Hi-Fi DAC 原生采样率 PCM 直通（含单声道双声道镜像、软件静音门控暂停、STA 串行曲尾停机、`DriverResetRequest` 热恢复、多驱动不盲选与设置弹窗「打开 ASIO 控制面板」入口）；设备离线、驱动未安装或规格不兼容时严防静默回退，给出精准中文提示并保留进度。
- **格式与外部 `.cue` 分轨**（Phase 42）：支持 10 种常见音频格式——MP3 / WMA / FLAC / AAC / WAV / **M4A（AAC & ALAC 苹果无损）** / **OGG（Vorbis 与按魔数自动识别的 Ogg 封装 Opus）** / **OPUS** / **AIFF（`.aiff` / `.aif`）**，通过纯托管混合解码管线（Windows Media Foundation + NAudio 原生读取器 + `NAudio.Vorbis 3.0.0` + `Concentus 2.2.3` 与自研 RFC 3533/7845 Ogg Opus 读取器，零第三方原生 DLL）实现 32-bit 浮点直出；全面支持**外部 `.cue` 整轨分轨**（UTF-8/UTF-16/Shift-JIS/GBK 多编码自动探测、同主文件名音频回退、自动隐藏被覆盖的整轨大文件、自动跳过 EAC 散轨多 `FILE` 镜像 `.cue`、歌单区拖拽与弹窗导入、`.m3u8` 导出再导入往返、同物理整轨顺播流接力 0 采样缝隙无缝切换、ReplayGain 同整轨单遍顺序切段精确扫描、本地 `.lrc` 按分轨元数据匹配及队列/插队/断点续播恢复）。
- **元数据与外部封面回退**：标题 / 艺术家 / 专辑 / 流派 / 年份 / 采样率 / 曲目号 / 碟号（`DiscNumber`）/ 内嵌封面（z440.atl.core）；曲目无内嵌封面时自动惰性回退读取同目录 `cover` / `folder` / `front` / `album`（CUE 轨优先同名图，`.jpg`/`.jpeg`/`.png`/`.webp`，≤ 10 MB，Phase 42）。
- **队列与歌单**：内存队列（多选入队、删除、清空、自动推进、表头排序）；多命名歌单（Viewed/Current 双指针）；文件夹绑定歌单（递归扫描 + 后台增量同步 + 元数据缓存）；**智能歌单与后台播放历史**（Phase 43）：侧栏新建歌单时可选「普通歌单 / 智能歌单」（双主题玻璃 `NewPlaylistDialog`，支持自动建议命名与手改锁定，侧栏右键或工具栏可随时编辑规则），内置 **6 类预设规则**（整个媒体库 / 从没播放过的歌 / 有播放记录的歌 / 最常播放的歌 / 最近添加的歌 / 很久没听的歌）+ 固定档位参数；采用**方案 A 活跃播放冻结**（正在播放或暂停时后台更新不跳动队列、不打断听歌，停止或切走后自动刷新；手动点「刷新」或「编辑规则」立即生效并保留当前曲无缝衔接）与 UI + VM 全入口只读保护；后台按 **≥90% 连续收听且自然播完**（兼容无缝切歌与单曲循环）静默追踪完播历史与曲目首次入库时间（首轮完整非空扫描按文件创建时间回填），独立落盘 `%LocalAppData%\D-player\play-history.json`，绝不修改原始音频文件。
- **音乐库**（Phase 24/25/26/27/33）：多库根目录；艺术家列表 / 专辑网格 / 艺术家详情 / 专辑详情四级钻取；按专辑惰性读取封面；独立的隐藏库播放队列；断点续播与重启恢复；全局搜索（艺术家/专辑/曲目三组、200ms 去抖、CJK 字面匹配、Ctrl+F）与按库根实时监听（800ms 静默窗口 / 5s 上限、删除/改名不打断播放）；库内单曲 / 专辑可右键加入普通歌单（Phase 26）；多碟子文件夹（Disc N / CD N 等）、平铺 `DISCNUMBER` 标签与 `[Disc N]` 等显式分碟后缀统一归并为 1 张干净专辑卡片，多碟详情页按 `Disc 1 / Disc 2` 分组展示并按碟序 + 曲号排序（Phase 27/33）。
- **播放列表文件**：导入 `.m3u` / `.m3u8` / `.pls`（相对路径、UTF-8/UTF-16(BOM)/GBK 探测、严格过滤与跳过计数）；导出 `.m3u8`（绝对路径 + `#EXTINF`）。
- **拖拽**：外部音频文件拖入入队；队列内单/多选拖拽重排（插入线 + 高亮）。
- **持久化**：窗口几何、音量、队列、歌单、频谱/EQ、库根与库导航、断点续播均落盘。
- **音频可视化**：32 条频谱柱（8192 点 FFT + 汉宁窗 + 50% 重叠 + 对数分组 20 Hz–16 kHz + RMS/gamma）；4 种主题；灵敏度/平滑度可调。
- **均衡器**：10 段图形 EQ（31 Hz–16 kHz，±12 dB + preamp）；9 个内置预设 + Custom；拖动实时生效。
- **界面与主题**：全量描边矢量图标；无边框自定义标题栏；**Aero × Fluent 双主题视觉系统（Phase 41）**：内置「暮紫琉璃（深色）/ 霜紫晴璃（浅色）/ 跟随系统」三态热切主题、Win11 原生亚克力透窗与不透明分层渐变回落、封面主色动态氛围光、通栏底栏玻璃播控坞与统一玻璃化弹窗，设置弹窗顶部「外观」区块支持实时预览与取消回滚。
- **Windows 系统媒体集成、快捷键与深色托盘**（Phase 36）：WPF 主壳对齐 `net11.0-windows10.0.19041.0`（零新增包、不开 WinForms），接入官方 CsWinRT SMTC（曲目卡片、内嵌专辑封面流、节流时间轴、系统进度拖动及全局硬件多媒体键/耳机线控）；主窗口新增智能焦点避让快捷键（`Space` 播放/暂停、`←/→` ±5 秒、`Ctrl+←/→` 上下首、`Ctrl+↑/↓` ±5% 音量、`Ctrl+M` 静音，保留 `Ctrl+F` 与 `Ctrl+,`，并对底栏按钮/滑块防隐形焦点陷阱）；内置纯 Win32 `Shell_NotifyIconW` 深色系统托盘（DPI 矢量深紫音符图标、悬停曲目提示、模态守卫深色右键菜单、Explorer 重启自动重挂）、默认关闭的「点击关闭按钮时最小化到系统托盘」设置开关及按数据目录隔离的轻量单实例唤醒。
- **本地歌词显示与右栏折叠封面布局**（Phase 37）：纯本地零网络歌词加载（同目录 `.lrc` 优先，其次按顺序查找「设置 → 歌词路径」配置的自定义 `LyricsFolders`，均支持精确同名、`艺术家 - 曲名` / `艺术家-曲名`、`曲名 - 艺术家`、`曲名` 及非法文件名字符清理变体，复用 UTF-8/UTF-16 BOM/GBK 自动探测与 2 MB 限额；音频内嵌 `ATL.Track.Lyrics` 回落并按实测语义施加一次 `[offset:±ms]`），支持同时间戳双语主/译文合并、`//` 占位过滤、增强逐字时间戳清洗、`220ms` 平滑居中跟随、动态半屏留白使首尾句居中、悬浮叠层滚动条、4s 手动翻看让位、单击同步行跳转及非同步纯文本滚动；右栏 `TrackInfoView` 采用稳态三段布局（保底部 `120px` 频谱永不裁切）+ 可持久化的「收起/展开封面」切换（`TrackInfoCoverCollapsed`，默认展开）。
- **正在播放队列抽屉与临时插队（Up Next）**（Phase 38）：底栏第 6 枚队列按钮（含激活高亮与待播插队计数角标）与 `Ctrl+L` / `Esc` 切换窗口右锚定覆盖抽屉；保留双指针歌单与隐藏库播放队列，支持全场景右键「下一首播放 / 加入队列末尾」、拖拽重排、移除与无缝 Gapless 衔接，重启保留待播插队与断点续播。
- **ReplayGain 响度均衡与本地 EBU R128 扫描**（Phase 39）：纯 C# 实现 `ITU-R BS.1770-5` / ReplayGain 2.0（`-18.0 LUFS` 基准、全采样率精确 K-weighting、4× 过采样 True Peak），优先读取音频已有标准标签，无标签曲目通过手动后台有限并发扫描落盘至独立本地缓存 `%LocalAppData%\D-player\replaygain-cache.json`（绝不修改原音频文件）；支持关闭 / 自动 / 单曲 / 专辑四态、双前置增益与 True Peak 防削波；在 `GaplessSampleProvider` 槽位源头实现同规格无缝切歌 0 采样错位切换增益、同曲中途 10 ms 平滑斜坡及关闭/0 dB 透明旁路；设置弹窗统一配置与全库扫描/清空缓存，音乐库/歌单/侧栏全场景右键手动扫描，右侧 `TrackInfoView` 仅在开启且命中响度数据时展示直白中文状态与悬停详情。
- **沉浸播放页（Now Playing）、真全屏与前台闲置自动进入**（Phase 44）：通过 **`Ctrl+I`**、底栏左下角入口按钮或右栏展开/折叠态封面点击开启窗口内覆盖式沉浸播放页（`NowPlayingOverlayView`），**`F11`** 切换覆盖任务栏的真全屏（进出最大化态均经 `Normal` 中间态安全过渡并保留正常窗口几何），**`Esc`** 按「先关闭队列抽屉 → 再退出沉浸播放页 → 最后清空库搜索」分层响应；背景采用纯托管 `48px` 缩略图两遍 BGRA32 盒式模糊（16 项 LRU、零 WPF `BlurEffect`）叠加双主题幕布与封面主色光晕，底部 48 柱自适应氛围频谱与右栏严格互斥；支持双栏剧场 / 居中封面聚焦 / 无曲目空态三态舞台、共享 `LyricsSmoothScrollController` 平滑居中与点击跳转、悬浮玻璃播控栏 `GlassDock`（含 `3s` 控栏自动隐显）及 `600×500` 紧凑窗口防裁切；「设置 → 常规 → 沉浸播放页」提供前台播放闲置自动进入开关与等待时长（`NowPlayingAutoOpenEnabled` / `NowPlayingAutoOpenIdleSeconds`，默认关闭 / `180` 秒，支持 `30 / 60 / 180 / 300 / 600` 秒）。
- **悬浮双行可穿透桌面歌词**（Phase 45）：通过 **`Ctrl+D`**、底栏入口按钮、系统托盘右键菜单（`桌面歌词` / `锁定桌面歌词`）或「设置 → 常规 → 桌面歌词」（实时预览 + 取消回滚 + 位置重置）开关无属主 `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` 双浮窗，隐藏主窗到托盘或切入迷你悬浮窗时持续显示，仅在前台沉浸播放页打开时退让；采用 `LyricsFont` 双遍零侵蚀矢量描边与柔和偏移阴影（无位图投影特效），内置 **4 款晶透字色预设**（暮紫晶白 / 晴紫琉璃 / 冰青晴璃 / 暖金琥珀），支持双语译文优先与单语顺延下句预览、`20–40 px` 字号调节、左右拖拽缩放（`MinWidth 420 DIP`，`400 ms` 防抖落盘）与悬停紧凑工具栏；锁定穿透（`WS_EX_TRANSPARENT`）后光标在物理像素歌词区或 bridge 桥接区停留 `250 ms` 才浮现 `28×28` 纯图标解锁徽章。
- **置顶琉璃迷你悬浮窗（Mini Floating Player）**（Phase 46）：通过主窗口标题栏右上角入口（`TitleBar.ShowMiniMode` 默认隔离全部模态弹窗）、**`Ctrl+Shift+M`**、系统托盘右键菜单（`迷你悬浮窗`）或开启「设置 → 常规 → 迷你悬浮窗」中的「最小化主窗口时自动切换为迷你悬浮窗」（含默认位置重置、实时预览与取消回滚）切入 A1 `348×88 DIP` 常驻三键琉璃胶囊（外框 `368×108 DIP`）；采用「主窗 ↔ 迷你窗」严格互斥接力（主窗从任务栏/托盘/单实例/输出报错还原时立即自动收起迷你窗，点击迷你窗 `×` 仅收起挂件而不唤醒主窗或退出程序，`CloseToTray` 点主窗 `×` 维持静默入托盘不自动弹出）并与双行桌面歌词同屏默契共存；基于无属主 `ShowActivated="False"` + `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` + `MA_NOACTIVATE` 全程点击切歌、拖动进度、滚轮 `±5%` 调音（`950 ms` 顶部居中音量胶囊 HUD）零抢夺前台窗口焦点，叠加无位图双层柔影、当前专辑封面动态主色氛围光、`60×60` 圆角封面（双击还原主窗、单击按住全卡平滑拖拽）及 `400 ms` 防抖多屏防越界落盘。
- **曲目属性检视器与原生资源管理器定位**（Phase 47）：100% 只读按需深度检视与一键定位（零膨胀常驻 `Track` 与 `library-cache.json`，绝不修改原始音频/歌词文件）；右键菜单或 **`Alt+Enter`**（按队列抽屉 → 沉浸播放页 → 音乐库活跃页 → 歌单选中项 → 当前播放曲目四级优先级解析，兼容 WPF `Key.System` 解包且不拦截系统 `Alt` 组合键）打开形态 A `460×540` 双页签琉璃弹窗（`音频与文件` / `标签元数据`），展示封面主色微光 Hero 头、音频编码规格（无损/有损、采样率、位深、码率 CBR/VBR、声道、总采样帧、标签容器）、外部 `.cue` 切片时间区间 / `75 fps` 帧范围与双路径独立复制/定位、ReplayGain 增益/峰值及来源、内嵌与外部封面尺寸/路径、同目录/歌词目录 `.lrc` 与内嵌歌词来源、完整基础/扩展标签及底栏「复制摘要」；多选曲目（`>=2`）自动切换汇总视图，对同一整轨 `.cue` 分轨按底层物理路径去重统计真实文件大小；「在资源管理器中显示」底层封装 Win32 `SHOpenFolderAndSelectItems`（秒开复用同目录窗口，`.cue` 同目录同时高亮 `.cue` 与整轨音频、同目录多选同窗高亮、跨目录多选向右键锚点收敛防炸屏、多碟专辑在父目录高亮各 `Disc N` 子文件夹、文件缺失回退打开父目录），覆盖歌单、侧栏文件夹歌单、音乐库全子视图、播放队列抽屉三区与右栏头部。
- **歌单按需搜索过滤、跨页面一键定位当前曲与音乐库三页多维排序**（Phase 48）：歌单视图工具栏右侧默认收起为 `28×28` 搜索图标按钮，点击或在歌单页按 **`Ctrl+F`**（与音乐库搜索自动按当前页分流）按窗口宽度自适应展开——宽窗直接在工具栏原地向左平滑延伸 `210px` 玻璃过滤框（零纵向跳动、绝不挤缩左侧按钮），窄窗自动切为工具栏下方滑出的 `34px` 通栏过滤条并在缩放跨阈值时无缝保留过滤词、焦点与光标；纯视图投影 `DisplayTracks` 匹配标题/艺术家/专辑且绝不改写底层 `Queue` 与 `queue.json`（含重复曲目精确双向下标映射、`Esc`/`×` 两段式清空收起与过滤态内部拖拽保护）；底栏左下角第 3 枚全局定位按钮、**`Ctrl+J`** 快捷键及右栏头部右键首项支持跨页面一键归位到正在播放的歌单行（自动清除遮挡当前曲的过滤词）、音乐库多碟专辑详情行或队列抽屉「正在播放」卡片并播放 `1.1s` 双脉冲高亮；音乐库「艺术家」「专辑」与「艺术家详情」三页统一提供 `C1` 紧凑玻璃下拉排序胶囊 + 升降序小钮（支持名称/艺术家/发行年份/专辑数/曲目数及复用 `play-history.json` `FirstSeenUtc` 的「最近添加」，缺失值与未知项正倒序恒定置底，艺术家详情「播放全部」按当前专辑顺序连播，6 项偏好落盘 `settings.json`）。
- **外部文件关联启动、单实例跨进程投递与全应用高刷交互动效**（Phase 49）：全面打通冷启动传参、拖放音频/文件夹至 `D-player.exe` 与运行中经 `DPlayer.SingleInstance.Pipe.<hash>`（`CurrentUserOnly` + 零反射二进制帧 + 早鸟 FIFO 缓冲）的单实例跨进程投递；内置 **`150ms` 滑动突发聚合窗口（`600ms` 封顶）**将资源管理器多选「打开方式」连续拉起的多个短进程合批为单次有序起播，音频（10 种）、外部 `.cue`（自动展开分轨并去重同批次整轨音频）与文件夹（递归自然排序展开）按方案 A 走隐藏队列 `"外部打开"` 100% 零污染用户歌单，`.m3u/.m3u8/.pls` 导入新建普通歌单并自动起播首曲；冷启动带有效待播项时跳过旧断点弹窗直达新曲，遵循迷你悬浮窗感知默认唤醒策略（迷你窗开启时原位无缝切歌、空参或导入歌单唤醒主窗），并在 `HKCU\Software\Classes` 非侵入幂等登记 14 种后缀的 `OpenWithProgids`（绝不触碰 `UserChoice` 或 `HKLM`）。WPF 主壳建立纯叶子 **`FluentMotion` `120 FPS` 清晰文字合成动效引擎**（遵守系统动画无障碍开关、全仓模板与动态节点递归锁定 `TextHintingMode.Fixed` + 渲染前 `LayoutUpdated` 实时守卫、面板与弹窗进场采用 `CompositionTarget.Rendering` 逐帧物理设备像素对齐步进、零 `BitmapCache` 位图降级与零文字容器 `ScaleTransform` 变形），根治播放队列抽屉首帧水化卡顿、沉浸页高刷合成、歌单过滤框零重排右锚定几何裁剪揭示与对称收起及歌词 `280ms` 四次方逐帧物理像素对齐丝滑滚动，并补齐主内容区/音乐库四级方向性切页、全系 7 模态玻璃弹窗与右键/下拉/音量浮层显现、设置/属性分段页签切换、右栏 `240ms` 氛围光交叉淡入与封面收折，以及底栏/沉浸坞/迷你窗核心播控按钮弹性按压回弹。

## 技术栈

| 层 | 选型 |
|---|---|
| 运行时 | .NET 11（Core/Tests 为 `net11.0-windows`；WPF 主壳与冻结 WinUI 壳为 `net11.0-windows10.0.19041.0`） |
| UI | WPF 主壳（`UseWPF=true`）· WinUI 3 / Windows App SDK 2.7.2（冻结，unpackaged + self-contained） |
| 共享层 | `D-player.Core`：Models / Services / ViewModels / Configuration / DI，**不得出现 WPF 类型** |
| MVVM / DI / 配置 | CommunityToolkit.Mvvm 8.4.2（钉死） · Microsoft.Extensions.DependencyInjection 11.x · Configuration.Json + `IOptions<AppSettings>` |
| 音频 | NAudio 3.4.0（`NAudio.Core` + `NAudio.Wasapi` + `NAudio.Asio`）+ `NAudio.Vorbis 3.0.0` + `Concentus 2.2.3`（纯托管混合解码管线，零原生第三方 DLL；`WasapiPlayer` Shared/Exclusive 与 `AsioDevice` 三态路由输出） |
| 标签 / 测试 | z440.atl.core 8.1.0 · xUnit v3（MTP）+ NSubstitute；9 条真实音频集成测试标记 `Category=AudioDevice` |

## 构建与运行

环境：Windows 10 2004（build 19041）及以上、.NET 11 SDK；构建 WinUI 壳需 nuget.org 可达。

### 门禁 1/2（每次改动）

```bash
dotnet restore D-player.slnf
dotnet build   D-player.slnf -c Debug --nologo -v q      # 门禁 1：0 警告 0 错误
dotnet test    D-player.slnf -c Debug -v q --filter "Category!=AudioDevice"   # 门禁 2：1370 通过 0 失败
dotnet test    D-player.slnf -c Debug -v q --filter "Category=AudioDevice"    # 9 条真实音频（需设备）
dotnet run     --project D-player.csproj                 # 运行 WPF 壳
```

- `D-player.slnf` 只含 Core + WPF + Tests；WinUI 刻意不进日常门禁。
- 当前 **1370 默认测试 + 9 真实音频 = 1379**（Phase 49 外部文件关联启动、单实例跨进程投递与全应用高刷交互动效净增 63 条默认测试；Phase 48 为 1307 + 9；Phase 47 为 1215 + 9；Phase 46 为 1147 + 9；Phase 45 为 1123 + 9；Phase 44 最终为 1094 + 9；基线 `d81dfd4` 含 Phase 43 后续补强为 1028 + 9；Phase 43 收官 `bc57c72` 为 1013 + 9；Phase 42 为 927 + 9；Phase 41 为 817 + 9；Phase 40 为 779 + 9；Phase 39 含专辑详情页多选扫描补强为 733 + 9，Phase 38 为 679 + 9，Phase 37 为 650 + 9，Phase 36 收官含后续补强为 605 + 9，Phase 35 收官为 517 + 9，Phase 34 为 472 + 8，Phase 33 为 447 + 6，Phase 32 为 436 + 6，Phase 31.1/31.2 为 409 + 5，Phase 31 为 401 + 5，Phase 30 为 363 + 5）；默认门禁不含音频，`-Audio` 才执行 9 条音频测试。
- 两条测试命令**不要加 `--nologo`**：MTP 不识别该参数，会零测试运行却打印“成功: 0”（退出码 8）。`--nologo` 只用于 `dotnet build`。
- `dotnet test` 依赖仓库根 `global.json` 的 `{"test":{"runner":"Microsoft.Testing.Platform"}}`，不要删除。

### 门禁 3（WinUI 编译）

```bash
dotnet build D-player.WinUI/D-player.WinUI.csproj -c Debug --nologo -v q   # 0 警告 0 错误
dotnet run   --project D-player.WinUI/D-player.WinUI.csproj -c Debug
```

### 一键脚本与发布

```bash
powershell -File tools/verify-gates.ps1 -Fast          # 门禁 1 + 2
powershell -File tools/verify-gates.ps1 -Full          # 门禁 1 + 2 + 3
powershell -File tools/verify-gates.ps1 -Full -Audio   # 再加 9 条真实音频

dotnet publish D-player.csproj -c Release -r win-x64 \
    --self-contained false /p:PublishSingleFile=true
```

## 项目结构

```text
D-player/                    # 仓库根 = WPF 壳工程
├── App.xaml(.cs)            # DI 容器、数据迁移、主窗口
├── Views/ Converters/ Themes/
├── D-player/Services/       # 仅 WPF 壳：Win32FileDialogService
├── D-player.Core/           # 共享层（WPF-free）：Models / Services / ViewModels / Configuration
├── D-player.WinUI/          # WinUI 3 壳（冻结；不进 .slnf，由门禁 3 编译）
├── Tests/                   # xUnit v3，只引用 Core
├── tools/                   # verify-gates.ps1、coupling-audit/
├── appsettings.json         # 启动默认值
├── D-player.slnf            # 门禁 1/2 的解决方案筛选器
└── docs/                    # 当前文档 + archive/（历史设计与计划）
```

## 配置与数据

- **启动默认值**：`appsettings.json` 的 `"Player"` 节（两壳共用同一份）。
- **运行时数据目录**（由各壳注入，不能共用）：
  - WPF：`%LocalAppData%\D-player\`
  - WinUI：`%LocalAppData%\D-player-winui\`
- **文件**：
  - `settings.json` — 窗口几何、默认音量、「关闭到托盘」开关（`CloseToTray`，默认 `false`）、双轨输出设备与三态模式偏好（`PreferredDeviceId`/`PreferredDeviceName`/`PreferredAsioDriver`/`OutputMode`）、频谱/EQ、ReplayGain 与外观设置、沉浸播放页闲置自动进入偏好（`NowPlayingAutoOpenEnabled`/`NowPlayingAutoOpenIdleSeconds`，默认 `false`/`180`）、桌面歌词偏好与窗口位置（`DesktopLyricsEnabled`/`DesktopLyricsLocked`/`DesktopLyricsFontSize`/`DesktopLyricsPalette`/`DesktopLyricsLeft`/`DesktopLyricsTop`/`DesktopLyricsWidth`）、迷你悬浮窗最小化自动切换偏好与位置（`MiniPlayerAutoOpenOnMinimize`/`MiniPlayerLeft`/`MiniPlayerTop`，默认 `false`/`null`/`null`）、音乐库三页排序偏好（`LibraryArtistSortBy`/`LibraryArtistSortAscending`/`LibraryAlbumSortBy`/`LibraryAlbumSortAscending`/`LibraryArtistDetailSortBy`/`LibraryArtistDetailSortAscending`，默认 `"Name"/true`、`"Title"/true`、`"Title"/true`）、库根目录、库导航、断点续播。
  - `queue.json` — 可见歌单（含智能歌单可选 `SmartRule`）、当前播放指针、全局 Shuffle/Repeat、临时插队列表，以及隐藏的 `LibraryPlayback` 库队列（Schema v3）。
  - `library-cache.json` — 文件夹歌单与音乐库根共用的元数据缓存（按根目录分组，含 `DiscNumber`；不含封面字节；旧版缺少 `"DiscNumber"` 键时按根自动补读升级）。
  - `replaygain-cache.json` — 独立本地响度扫描缓存（按完整路径归一化，附带文件大小与修改时间失效校验及损坏文件哨兵，绝不修改原始音频文件，Phase 39）。
  - `play-history.json` — 独立后台播放历史与首次入库时间记录（Schema v1，按 `TrackLocator.NormalizeUpperKey` 归一化路径与 `.cue|NN` 键，90% 自然完播计数、首轮完整非空扫描文件创建时间回填、2s 防抖原子写盘且绝不修改原始音频文件，Phase 43）。

## 开发阶段

| 阶段 | 内容 |
|---|---|
| 1–3 | 单曲播放骨架、内存队列、ViewModel 拆分与技术债清算 |
| 4–9 | 队列持久化、拖拽、多命名歌单、VM 测试体系、侧栏重排 |
| 10–14 | 文件夹绑定歌单、设置、UI 重构、FFT 频谱、10 段 EQ |
| 15–19 | 耦合审计、矢量图标、无边框深色标题栏、播放列表文件、依赖迁移 |
| 20–23 | WinUI 3 第二壳：共享 Core 抽取、视觉打磨、功能补齐、频谱/EQ；**2026-11-02 起冻结** |
| 24 | **音乐库视图（WPF）**：多库根、四级钻取、隐藏库播放队列、断点续播；验收完成 2026-11-02 |
| 25 | **音乐库搜索与实时监听（WPF）**：三组搜索、Ctrl+F、按根 watcher、可等待清理；验收完成 2026-11-06 |
| 26 | **音乐库 → 歌单互通（WPF）**：右键加入普通歌单、新建并加入；验收完成 2026-11-11 |
| 27 | **多碟专辑归并（Core）**：Disc N / CD N 等碟子文件夹上提一层归并、按碟序 + 曲号排序；验收完成 2026-11-11 |
| 28 | **升级到 .NET 11**：四工程 TFM 全抬 net11.0（Core/WPF `net11.0-windows`、WinUI `net11.0-windows10.0.19041.0`），零行为变更意图；验收完成 2026-11-12 |
| 29 | **非音频路径现代化（Core/WPF）**：RootGates 回收、树查找 helper 合并、JsonFileStore/源生成、union/closed 模型、清理/生命周期；验收完成 2026-11-12 |
| 30 | **音频实时路径性能重写（Core）**：频谱 FFT 离音频线程 + 重叠帧用真实时域样本、EQ 无锁配置下发 + 单位增益频段跳过、`PlaybackChain` 装载/回调重构、`PeriodicTimer` 位置轮询、`tools/AudioBench` 可复现基线；验收完成 2026-11-13 |
| 31 | **音频输出设备切换与窄窗布局打磨（Core + WPF）**：`WasapiAudioDeviceManager` 按需枚举、`WasapiAudioOutputFactory`（系统默认自动流路由 / 指定设备离线严防回退外放）、播放链无输出待命与 `SwitchOutputAsync` 热切、底栏一键菜单 + 设置下拉同步 + 三档窄窗防重叠 + **31.1 窄窗悬停竖向音量胶囊与滚轮微调** + **31.2 曲目列表顶部工具栏双态自适应（宽窗展开 / 窄窗 `28×28` 纯图标单行与极限折行兜底）**；验收完成 2026-12-17 |
| 32 | **WASAPI Exclusive 独占音频输出模式（Core + WPF）**：`AudioOutputMode` 强类型模型、`ExclusiveWaveFormatNegotiator` 5 档高位深零分配格式协商（含 `32-bit Int` / `24-in-32`）、`ExclusiveSilenceGateWaveProvider` 软件静音门控暂停、`WasapiManagedWavePlayer` 四象限独占与 MMCSS `"Pro Audio"` 三档同步周期回退、`LoadAsync(attachOutput: false)` 启动断点无输出待命、`PlayerViewModel.Output.cs` 拆分与 WPF 底栏/设置弹窗双入口热切同步；验收完成 2026-12-17 |
| 33 | **音乐库多碟专辑统一归并与详情页分碟展示（Core + WPF）**：`Track` / `LibraryCacheEntry` 扩展可选 `DiscNumber`、`AtlMetadataReader` 标签读取与 `JsonLibraryCache` 按根无感升级；`LibraryIdentity.NormalizeAlbumTitle` 剥离显式 `[Disc N]` / `(CD N)` / `- Disc N` 等后缀（含防误剥守卫）及三级 `DiscOrderOf`（标签 > 子目录 > 后缀）；`LibraryAlbum.IsMultiDisc` 与 WPF `LibraryView` 动态 `Disc 1 / Disc 2` 分组头与精确下标播放；验收完成 2026-12-18 |
| 34 | **同规格音频采样级无缝播放（Gapless Playback，Core）**：链头无锁拼接器 `GaplessSampleProvider`（原子 Pin 计数 + 0 静音填充帧跨曲拼接 + 离音频线程 COM 释放）、`IPlaybackService` 窄扩展 `SetNextTrackAsync` / `GaplessTransitioned`（23 → 25 成员）、`NAudioPlaybackService.Gapless.cs` 版本化预装与热切/补挂自动重装、`PlaylistViewModel.Gapless.cs` 与 `PlaylistsViewModel` 全播放模式及实时队列编辑协调；验收完成 2026-12-18 |
| 35 | **ASIO 音频输出模式支持（Core + WPF）**：依赖归口 `NAudio.Core / Wasapi / Asio 3.4.0` + `z440.atl.core 8.1.0`，`AudioOutputMode.Asio` 三态与 `AppSettings.PreferredAsioDriver` 双轨正交持久化、`AsioStaThreadHost` 惰性 Win32 `HWND_MESSAGE` STA 消息泵与 `_controlPanelDepth` 模态重入保护、`AsioManagedWavePlayer` 双声道直通/单声道镜像/静音门控暂停/STA 串行停机/`DriverResetRequest` 热恢复、`RoutingAudioOutputFactory` 三态分发（`WasapiAudioOutputFactory` 零改动）、`PlayerViewModel.Output.cs` 多驱动不盲选与 WPF 底栏三态菜单/`SettingsDialog` 双轨草稿及「打开 ASIO 控制面板」闭环；验收完成 2026-12-19 |
| 36 | **Windows 系统媒体集成与桌面快捷/托盘操控（Core + WPF）**：Core 新增 `AppSettings.CloseToTray`、`DPlayerDataPaths.GetSingleInstanceIdentifiers`、纯函数 `WindowShortcutResolver` / `TrayTooltipFormatter`、`PlayerViewModel.SeekTo` / `SeekByOffset` 与 `MainViewModel` 统一传输门面；WPF 主壳 TFM 升级至 `net11.0-windows10.0.19041.0`（零新增包、不开 WinForms），新增 `Views/WindowsSmtcBridge.cs`（CsWinRT SMTC 卡片、封面内存流、节流时间轴与全局硬件多媒体键）与 `Views/SystemTrayHost.cs`（纯 Win32 `Shell_NotifyIconW` + DPI 矢量图标 + 模态守卫深色右键菜单 + `TaskbarCreated` 重挂），串联 `MainWindow` 智能焦点避让快捷键、后台输出错误自动唤出、`SessionEnding` 退出放行、`SettingsDialog` 开关、`PlayerBar.xaml` 防隐形焦点及 `App.xaml.cs` 数据目录分桶单实例唤醒；验收完成 2026-12-20 |
| 37 | **本地歌词显示与右栏折叠封面布局（Core + WPF）**：纯本地零网络歌词架构（`LyricsDocument` / `LyricsParser` / `ILyricsService` / `LyricsService` 复用 `PlaylistFileEncoding.Decode`，外部 `.lrc` 优先、2 MB 限额、内嵌 `ATL.Track.Lyrics` 回落并按实测规则施加一次 `[offset:±ms]`），`LyricLineItem` 与 `PlayerViewModel.Lyrics.cs`（可选构造参数兼容既有测试与冻结 WinUI 壳），`AppSettings.TrackInfoCoverCollapsed` 持久化；WPF `TrackInfoView` 改为外层两行（保 `120px` `SpectrumView`）+ 内层两行可折叠头部与双语同步歌词、`220ms` cubic ease-out 平滑居中、4s 手动翻看让位、单击跳转恢复跟随及防隐形焦点陷阱；验收完成 2026-12-20 |
| 38 | **正在播放队列抽屉与临时插队（Core + WPF）**：`QueueState` 向后兼容加法持久化字段（`UpNextItems` / `ActiveUpNextPath`）、`PlaylistsViewModel.UpNext.cs` + `.Gapless.cs` 双令牌并发仲裁与无缝衔接、全场景深色右键插队菜单、`PlayerBar` 第 6 枚带角标队列按钮与窄窗三档零碰撞、`PlayQueueDrawer` 覆盖抽屉与 `Ctrl+L`/`Esc` 快捷键；验收完成 2026-12-23 |
| 39 | **ReplayGain 响度均衡与本地 EBU R128 扫描（Core + WPF）**：纯 C# `ITU-R BS.1770-5` / ReplayGain 2.0（`-18.0 LUFS`、全采样率 K-weighting、4× True Peak）与独立本地侧车缓存 `replaygain-cache.json`（绝不修改原音频文件），`ATL.Track` 已有标签优先 + `IReplayGainService` 低优先级手动后台扫描与清缓存复位，`GaplessSampleProvider` 槽位级采样边界精确增益与 10 ms 平滑斜坡（`IPlaybackService` 25 成员零膨胀、`D-player.WinUI` 0 diff），设置弹窗统一配置与全场景右键扫描入口，`TrackInfoView` 仅在有响度数据时展示中文状态与悬停详情；验收完成 2026-12-24 |
| 40 | **架构解耦与全链路性能优化（Core + WPF）**：Core 五大类拆分与 WPF 视图/设置区块复用（`M5` Core+WPF `>600 LOC` 由 `3 → 0`）；`EbuR128Analyzer` L1 静音早退/SIMD FIR/双声道快路径（48k/96k/mono 4.84×–7.08×，零误差），`ReplayGainScanWorkerPool` 冷扫描 **4.12×** / 写盘 `24→1` / LOH 清零，缓存重扫分配 **15.0× 下降**；`JsonLibraryCache` 10,000 条冷加载 **6.53×** / 热加载 **368.9×** / 增量写 **4.90×**；`IMetadataOnlyTrackReader`、`BatchObservableCollection`（`1,001→1` 通知）、`VirtualizingTilePanel` + 封面 LRU 120 淘汰、`SpectrumView` 空闲解绑渲染与 `BytesToBitmapImageConverter` 按尺寸弱引用缓存；验收完成 2026-12-25 |
| 41 | **Aero × Fluent 视觉重构与双主题系统（Core + WPF）**：`AppThemeMode` 三态与 `AlbumAccentColorCalculator`；`Themes/Tokens.xaml` + 严格镜像双色板 `DarkTwilight` / `LightFrost`（全 `DynamicResource` 热切守卫）；`DPlayer.Views.Theming`（`ThemeManager`、`WindowBackdropHelper` Win11 亚克力/回落/消除原生幽灵标题栏按钮、`AlbumAccentSampler` 氛围光 LRU 缓存）；全视图与 5 弹窗玻璃化升级（底栏通栏玻璃坞 + 46px 宝石球 + 三档零碰撞、圆角封面、专辑 Hero 氛围光、半透歌词渐隐、自适应双色频谱、外观实时预览与取消回滚）；验收完成 2026-12-25 |
| 42 | **常见音频格式扩展与外部 `.cue` 整轨分轨支持（Core + WPF）**：依赖归口纯托管 `NAudio.Vorbis 3.0.0` + `Concentus 2.2.3`（零原生第三方 DLL、`D-player.WinUI` 0 diff）；扩展至 10 种格式（新增 `.m4a` / `.ogg` / `.opus` / `.aiff` / `.aif`，`.ogg` 按魔数自动识别 Vorbis/Opus，自研 RFC 3533/7845 `OggOpusAudioSource`、`VorbisAudioSource` 双重边界防御）；`TrackLocator`（`<cuePath>\|NN`）与外部 `.cue` 解析/编码探测（UTF-8/UTF-16/Shift-JIS/GBK）/缓存/整轨去重/散轨镜像 `.cue` 跳过；`GaplessSlot` 拆分 + 同物理整轨顺播流接力 0 采样缝隙无缝切换与原子 Seek 协调；`ReplayGainCueBatchAnalyzer` 同整轨单遍顺序切段扫描；`FolderCoverArtResolver` 无内嵌封面时同目录外部封面回退；音乐库、歌单、`.m3u8` 往返、拖拽、本地歌词与队列/插队/断点续播全链路打通；验收完成 2026-12-26 |
| 43 | **智能歌单与后台播放历史追踪（Core + WPF）**：`SmartPlaylistRule` / `SmartPlaylistPresetCatalog`（6 类预设 + 固定档位参数 + 自动命名）与纯函数 `SmartPlaylistEvaluator`；`JsonPlayHistoryStore`（`play-history.json` Schema v1，`DPlayerJsonContext` 源生成、损坏文件只读回退不覆盖）、`PlayCompletionTracker`（≥90% 连续收听且自然播完计数，兼容无缝接力与单曲循环）、`LibraryFirstSeenRecorder`（首轮完整非空扫描文件创建时间回填门控）与 `PlayHistoryService`（2s 防抖 + 关闭刷盘）；`SmartPlaylistCoordinator` 方案 A 活跃播放冻结与主动刷新/编辑保留当前曲；双主题玻璃 `NewPlaylistDialog`、三态侧栏图标、自适应工具栏及 UI + VM 全入口只读保护（`IPlaybackService` 维持 25 成员、`D-player.WinUI` 0 diff）；验收完成 2026-12-26 |
| 44 | **沉浸播放页（Now Playing）、真全屏与前台闲置自动进入（Core + WPF）**：`NowPlayingSessionController` 纯同步会话状态机与 `NowPlayingIdleCatalog`（`30/60/180/300/600` 秒）、`AppSettings` 新增 `NowPlayingAutoOpenEnabled`/`NowPlayingAutoOpenIdleSeconds`、`WindowShortcutResolver`/`Catalog` 新增 `Ctrl+I`/`F11`/`Esc` 分层优先；`CoverBoxBlurCalculator` + `SoftenedCoverBackdropCache`（48px 缩略盒式柔化背景 + 16 项 LRU）、`SpectrumView` 48 柱自适应布局与渲染互斥挂起、共享 `LyricsSmoothScrollController`；`WindowFullscreenController` 真全屏（经 `Normal` 中间态进出 Maximized）、`ForegroundIdleMonitor`、`NowPlayingOverlayView` 三态舞台/`GlassDock`/3s 控栏隐显/`600×500` 紧凑布局防裁切及设置页「沉浸播放页」卡片（`IPlaybackService` 维持 25 成员、`D-player.WinUI` 0 diff）；验收完成 2026-12-28 |
| 45 | **悬浮双行可穿透桌面歌词（Core + WPF）**：`DesktopLyricsModels`（4 款晶透字色预设、边界钳制、`250 ms` 物理像素悬停状态机与双行解析器）、`DesktopLyricsSessionController` 纯同步会话与设置预览回滚、`AppSettings` 7 项桌面歌词字段与 `Ctrl+D` 快捷键；`OutlinedLyricTextControl`（`LyricsFont` 双遍零侵蚀矢量描边 + 软阴影）、`DesktopLyricsWin32Interop`、`DesktopLyricsWindow`（`MinWidth 420`、`160 ms` 悬停工具栏、`400 ms` 边界防抖）、`DesktopLyricsUnlockWindow`（`28×28` 纯图标解锁徽章）与无属主 `WS_EX_TOOLWINDOW \| WS_EX_NOACTIVATE` 托盘常驻宿主 `DesktopLyricsWindowHost`；打通底栏/托盘/设置实时预览回滚四大入口与沉浸播放页互斥（`IPlaybackService` 维持 25 成员、`D-player.WinUI` 0 diff）；验收完成 2026-12-29 |
| 46 | **琉璃迷你悬浮窗（Mini Floating Player，Core + WPF）**：`MiniPlayerLayoutPolicy`（`348×88` 可视胶囊 / `368×108` 外框、主屏右上默认定位与多屏 `VirtualScreen` 防越界钳制）、`MiniPlayerSessionController` 纯同步主窗 ↔ 迷你窗互斥接力与设置预览回滚、`MainViewModel.MiniPlayer.cs` 沉浸页/迷你窗/桌面歌词三方联动、`AppSettings` 3 项字段与 `Ctrl+Shift+M` 快捷键；独立 `DPlayer.Views.MiniPlayer` 零环路无属主 `ShowActivated="False"` + `WS_EX_TOOLWINDOW \| WS_EX_NOACTIVATE` + `MA_NOACTIVATE` 全程零抢焦点浮窗 `MiniPlayerWindow`（双层无位图柔影、封面主色氛围光、双击封面还原、单击瞬跳/拖拽进度条、`34×34` 宝石播放球与 `950 ms` 滚轮音量胶囊 HUD）及宿主 `MiniPlayerWindowHost`（`F11` 全屏退出最小化守卫、`400 ms` 位置防抖与真退出确定性销毁）；打通主窗标题栏 `ShowMiniMode`（隔离全部模态弹窗）/快捷键/托盘/设置四大入口（`IPlaybackService` 维持 25 成员、`D-player.WinUI` 0 diff）；验收完成 2026-12-29 |
| 47 | **曲目属性检视器与原生资源管理器定位（Track Inspector & Explorer Reveal，Core + WPF）**：Core 新增零 UI 依赖的 `TrackInspectionModels` / `ImageHeaderProbe`（纯托管 `PNG/JPEG/WebP/GIF/BMP` 含 OS/2 `BITMAPCOREHEADER` 头尺寸探测） / `TrackPropertiesSummaryFormatter` / `ExplorerRevealPlanner`（含目录/盘符根直开与跨目录删除锚点回落）、`ITrackInspectorService` 与分部 `TrackInspectorService`（不膨胀常驻 `Track` 与 `library-cache.json`，区分无法解析音频头与文件缺失，复用 `ATL.Track` / `CueSheetCache` / `IReplayGainService` 及 `FolderCoverArtResolver.TryResolveMatch` / `LyricsService.InspectAsync` 同源探测，支持外部 `.cue` 切片双路径及多选整轨物理大小去重）、`Alt+Enter` 快捷键与 `MenuItem.InputGestureText` 双列模板；WPF 新增零环路叶子层 `DPlayer.Views.Shell.WindowsExplorerLauncher`（`ILFindLastID` 相对子 PIDL + `SHOpenFolderAndSelectItems` + `finally` 完整 PIDL `ILFree` 及 `UseShellExecute` 文件夹复用）、形态 A `460×540` 双页签琉璃弹窗 `TrackPropertiesDialog` 及 `TrackPropertiesDialogLauncher`，全场景打通歌单、侧栏文件夹歌单、音乐库全子视图、播放队列抽屉三区（含引用计数离屏去重与 `!IsOpen` 守卫）、右栏展开/折叠头部与 `MainWindow.TrackInspector.cs` 四级 `Alt+Enter` 路由（`MainWindow.xaml.cs` `574 LOC <= 575`、`PlayQueueDrawer.xaml.cs` `588 LOC` 零改动、`IPlaybackService` 维持 25 成员、`D-player.WinUI` 0 diff）；验收完成 2026-12-30 |
| 48 | **歌单按需搜索过滤、跨页面一键定位当前曲与音乐库三页多维排序（Core + WPF）**：Core 新增零 UI/VM 依赖的 `PlaylistFilterModels`（`PlaylistFilterSnapshot` 严格递增双向下标映射含重复曲目支持 + `PlaylistFilterMatcher` `A1/A2` 宽窄阈值公式）、`LibrarySortModels`（三页枚举与 `LibrarySortCatalog` 同源元数据）、`AppSettings` 6 项排序持久化字段、`PlayerViewModel.HasCurrentTrack` 与 `WindowShortcutResolver`/`Catalog`（`Ctrl+F` 音乐库/歌单分流、`Ctrl+J` 跨页定位、`Esc` 三层优先）；新增 `PlaylistViewModel.Filter.cs`（只读 `DisplayTracks` 不改底层 `Queue` 与 `queue.json`、两段式 `ClearOrCollapseFilter` 与一步式 `ClearAndCollapseFilter`）、`LibrarySorter.cs` + `LibraryViewModel.Sorting.cs`（艺术家/专辑/艺术家详情三页确定性排序、缺失年份/未知项/无 `FirstSeenUtc` 恒定置底、冷启动先 `EnsureInitializedAsync` + 按页用户脏标记防覆盖、`HistoryChanged` 实时重排、`SelectedArtistAlbums` 与「播放全部」按展示顺序展平去重）及 `CurrentTrackLocateModels.cs` + `MainViewModel.Locate.cs`（4 分支跨页规划、仅遮挡当前曲时清过滤、`UpNext` 三层回落）；WPF 新增 `LocateHighlightAnimator`（零位图 `Effect` `1.1s` 双脉冲 + 虚拟化安全滚动）、`PlaylistView` `A1 + A2` 宽窄窗自适应过滤栏（宽窗 `210px` 原地向左伸展、窄窗下方 `34px` 通栏条、拉窗跨阈值无损迁移焦点/光标与稳态动画保护）、`LibraryView` 三页 `C1` 紧凑下拉排序与 `LibraryAlbumDetailView.Locate.cs`（`478 <= 490` 零改动）、`PlayerBar` `B1` 左下角第 3 枚全局定位按钮（`600px` 净余量 `61px`）、`TrackInfoView` 右键首项、`PlayQueueDrawer.Locate.cs`（`588 LOC` 零改动）与 `MainWindow.Locate.cs`（`MainWindow.xaml.cs` 压至 `549 <= 575 LOC`、`IPlaybackService` 维持 25 成员、`D-player.WinUI` 0 diff）；验收完成 2026-12-30 |
| 49 | **外部文件关联启动、单实例跨进程投递与全应用高刷交互动效打磨（Core + WPF）**：Core 新增 `AudioConstants` 14 后缀单一事实源（`PlaylistFileFormats` 委托复用）、`DPlayerDataPaths.GetSingleInstancePipeName()`、`ShellIdentitySpec` `OpenWith` 纯函数规范、`ExternalOpenModels`（命令行清洗与 `file://` 还原）、`MotionModels`（纯数学方向分类、有符号偏移物理像素取整与 `280ms` 四次方逐帧物理像素对齐歌词滚动规划器）、零反射二进制帧 `SingleInstanceIpcChannel`（`CurrentUserOnly` 并发命名管道 + 早鸟 FIFO 缓冲）、`ExternalOpenPathResolver`（音频/`.cue` 分轨展开与整轨去重/文件夹自然排序递归展开/`.m3u8` 分流）及 `ExternalLaunchCoordinator` + `MainViewModel.ExternalOpen.cs`（`150ms` 突发聚合 + `600ms` 封顶、方案 A 隐藏队列 `"外部打开"` 零污染用户歌单、冷启动跳过旧断点警告与迷你悬浮窗感知唤醒策略）；WPF 新增纯叶子 `DPlayer.Views.Animation`（`FluentMotion` `120 FPS` 高刷清晰文字合成原语、无障碍退让、全仓模板与 `LayoutUpdated` 动态子树锁定 `TextHintingMode.Fixed`、`CompositionTarget.Rendering` 逐帧物理像素步进零半像素模糊、`TactilePressBehavior` 弹性按压回弹）、`WindowsShellIdentity` 幂等 `HKCU\Software\Classes` 14 后缀 `OpenWith` 注册（零 `UserChoice`/`HKLM` 触碰）、`App.xaml.cs` 单实例管道生命周期与 `MainWindow.ExternalOpen.cs` / `.Motion.cs`；根治 `PlayQueueDrawer`（拆出 `PlayQueueDrawer.Animation.cs`，主文件降至 `441 <= 588 LOC`、列表水化延后至 `Background`）、`NowPlayingOverlayView`、`PlaylistView` 过滤框（固定宽几何裁剪揭示 + 对称 `125ms` 收起）与 `LyricsSmoothScrollController`（`280ms` 四次方逐帧物理像素对齐滚动）4 处流畅度与文字清晰度瓶颈，并补齐主内容区/音乐库四级方向性切页、7 模态玻璃弹窗与浮层菜单、设置/属性分段页签（`TrackPropertiesDialog.xaml.cs` `445 <= 450 LOC`）、右栏 `240ms` 氛围光交叉淡入/封面收折与三端核心播控弹性按压（`MainWindow.xaml.cs` `553 <= 575 LOC`、`PlaylistsViewModel.cs` `588 LOC` 零改动、`IPlaybackService` 维持 25 成员、`D-player.WinUI` 0 diff）；验收完成 2026-12-31 |

WinUI 壳保留但不再新增功能；后续开发在 Core + WPF。Avalonia 全量重构仅为未来可能（未排期、未选型）。

## 已知限制

- 支持 10 种常见音频格式（`.mp3`/`.wma`/`.flac`/`.aac`/`.wav`/`.m4a`/`.ogg`/`.opus`/`.aiff`/`.aif`）与外部 `.cue` 整轨分轨；暂不支持 `.ape`/`.wv`/`.tak`/`.tta`、DSD（`.dsf`/`.dff`）及 FLAC 内嵌 `CUESHEET` 块。同规格无缝播放对无损 `.flac` / `.wav` / `.aiff` 及同物理整轨 `.cue` 顺序连播达成 0 采样缝隙，对 MF 解码的整轨 `.cue`（`.flac`/`.m4a`/`.mp3`）仅直接空降中间轨或手动拖动受块级定位限制（0–100 ms）；有损跨独立文件消除流拆建与 DAC 重锁但不做 MP3 LAME/Xing 编码器延迟裁剪；异规格不做软件重采样，自动曲尾重建原生链。
- 三态输出（WASAPI Shared / Exclusive / ASIO）均已于 Phase 31 / 32 / 35 在 Core + WPF 交付（WinUI 壳冻结，未补输出设备/模式切换 UI）；独占与 ASIO 模式下均不做软件重采样与 `>2` 声道自动下混，ASIO 聚焦双声道 Hi-Fi DAC 原生 PCM（不做 DSD Native/DoP、不做多声道通道偏移、不支持 `Int16LSB/Int24LSB/Int32LSB/Float32LSB` 之外的非标准原生采样格式），硬件不支持或未连接时弹窗提示而不降级。
- 播放列表导出仅 M3U8（绝对路径）；不导出 PLS、不做相对路径导出。
- 列表文件中的网络流条目导入时计入“格式不支持”，不支持流媒体播放；`#EXTINF` / PLS `Title=` 元数据刻意忽略。
- 音乐库专辑身份为 `(NormalizedAlbum, 专辑文件夹)`：同文件夹合辑会合并；Disc N / CD N / Disk N / 碟N / ディスクN 命名的多碟子文件夹、平铺 `DISCNUMBER` 标签以及末尾显式 `[Disc N]` / `(CD N)` / `- Disc N` 等分碟后缀均归并为 1 张干净卡片并在多碟详情页分组展示（Phase 27/33），非标准自定义分卷命名（如 Part I / Side A）仍保持原样以防误并；同文件夹同名不同专辑（罕见）会合并。
- 库搜索为内存字面匹配（`OrdinalIgnoreCase` 子串，不做拼音/模糊/正则/分词），查询与结果不持久化。
- 实时监听为根级 best-effort：只监听文件名/目录名变化，不保证网络根、复制中文件、缓冲区溢出场景的固定延迟；删除/改名不主动停止当前播放。
- 库播放队列没有独立管理界面，也不出现在侧栏。
- 专辑封面只读该专辑第一首曲目的内嵌图；专辑网格已于 Phase 40 切换为 `VirtualizingTilePanel`（配合 LRU 120 封面淘汰与 `DecodePixelWidth` 弱引用缓存），大库首屏仅实例化可见行与上下 1 行缓冲。
- 进入库视图会清空当前查看的歌单（`ViewedPlaylist`）；库视图期间侧栏 `−` 与 PlayerBar 的无曲回落不可用，需点选一个可见歌单回到队列视图。
- 库内曲目 / 专辑只能加入普通歌单（文件夹歌单由目录管理，智能歌单由规则自动生成）；不支持拖拽入歌单。
- 智能歌单仅统计音乐库根目录索引内的曲目（含 `.cue` 分轨）；播放历史以归一化路径（`TrackLocator.NormalizeUpperKey`）为曲目身份，文件在外部改名或移动后历史不自动跟随；后台静默计数，不在界面展示播放次数、最近播放时间或收藏评分，也不支持普通/智能歌单互转。
- WinUI 壳冻结且没有自动行为回归：它只有门禁 3 编译保护，XAML 运行时行为仍需真机手测；拖拽、表头排序、文件夹绑定管理在 WinUI 侧仍未实现。

## 文档

- [项目架构与模块详解](docs/PROJECT.md)
- [耦合分析与隐式契约](docs/COUPLING.md)
- [文档地图](docs/README.md) · [历史归档](docs/archive/README.md)
- 最近验收：[Phase 49](docs/PHASE49-ACCEPTANCE.md) · [Phase 48](docs/PHASE48-ACCEPTANCE.md) · [Phase 47](docs/PHASE47-ACCEPTANCE.md) · [Phase 46](docs/PHASE46-ACCEPTANCE.md) · [Phase 45](docs/PHASE45-ACCEPTANCE.md) · [Phase 44](docs/PHASE44-ACCEPTANCE.md) · [Phase 43](docs/PHASE43-ACCEPTANCE.md) · [Phase 42](docs/PHASE42-ACCEPTANCE.md) · [Phase 41](docs/PHASE41-ACCEPTANCE.md) · [Phase 40](docs/PHASE40-ACCEPTANCE.md) · [Phase 39](docs/PHASE39-ACCEPTANCE.md) · [Phase 38](docs/PHASE38-ACCEPTANCE.md) · [Phase 37](docs/PHASE37-ACCEPTANCE.md) · [Phase 36](docs/PHASE36-ACCEPTANCE.md) · [Phase 35](docs/PHASE35-ACCEPTANCE.md) · [Phase 34](docs/PHASE34-ACCEPTANCE.md) · [Phase 33](docs/PHASE33-ACCEPTANCE.md) · [Phase 32](docs/PHASE32-ACCEPTANCE.md) · [Phase 31](docs/PHASE31-ACCEPTANCE.md) · [Phase 30](docs/PHASE30-ACCEPTANCE.md) · [Phase 29](docs/PHASE29-ACCEPTANCE.md) · [Phase 28](docs/PHASE28-ACCEPTANCE.md) · [Phase 27](docs/PHASE27-ACCEPTANCE.md) · [Phase 26](docs/PHASE26-ACCEPTANCE.md) · [Phase 25](docs/PHASE25-ACCEPTANCE.md) · [Phase 24](docs/PHASE24-ACCEPTANCE.md)
- 历史验收与 WinUI 决策：[Phase 22](docs/PHASE22-ACCEPTANCE.md) · [Phase 21](docs/PHASE21-ACCEPTANCE.md) · [Phase 20 对比](docs/PHASE20-COMPARISON.md)
