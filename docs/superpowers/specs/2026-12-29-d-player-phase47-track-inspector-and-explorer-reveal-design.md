# D-player Phase 47 设计：曲目属性检视器与资源管理器定位（Track Inspector & Explorer Reveal）

> 日期：2026-12-29 · 状态：用户已审阅定稿 · 范围：`D-player.Core` + WPF 主壳（`D-player.WinUI/` 严格 0 diff）

## 1. 意图与动机

作为面向本地无损与抓轨收藏的桌面音乐播放器，D-player 在阶段 1–46 已构建起完整的双主题琉璃界面、10 种音频格式与外部 `.cue` 整轨分轨、ReplayGain 响度扫描、本地 `.lrc` / 内嵌歌词、智能歌单以及沉浸页 / 桌面歌词 / 迷你悬浮窗伴听体系。但在日常曲库核对与整理中，仍缺少两项高频基础能力：
1. **深度只读曲目属性检视**：内存中的 `Track` 记录为了万曲级曲库性能只保留了列表所需的轻量字段，用户此前无法在播放器内查看音频编码格式、有损/无损家族、位深、码率（CBR/VBR）、声道布局、总采样帧数、外部 `.cue` 分轨起止区间与双路径、ReplayGain 数据来源（内嵌标签 vs 本地缓存）、封面图像尺寸/来源、歌词命中文件路径以及作曲/厂牌/ISRC/编码器等完整标签，也无法在多选曲目时快速核对总时长与整轨去重后的物理总大小。
2. **一键在资源管理器中定位文件**：听到或搜到某首曲目、外部 `.cue` 分轨、某张专辑或文件夹歌单时，无法直接从右键菜单跳转至 Windows 资源管理器并高亮对应文件去核对同目录的 `.lrc`、封面图或源文件。

本阶段采用用户选定的 **形态 A（双页签分段琉璃弹窗）** 与 **路线一（Core 按需只读检视服务 + 纯函数定位规划器 + WPF 模态琉璃弹窗与原生 Win32 Shell 桥接）**，在不增加常驻内存 `Track` 与 `library-cache.json` 体积、绝不修改任何用户音频/歌词文件的前提下，把这两项能力全场景打通。

## 2. 目标 / 非目标 / 反目标

**目标**

- **形态 A 曲目属性检视器（`460 × 540 DIP` 模态琉璃弹窗）**：
  - **顶部概览头（Hero Header）**：左侧 `64 × 64 DIP` 圆角封面（叠加 `AlbumAccentSampler` 封面主色氛围微光，无封面回落音符矢量占位），右侧展示标题、副标题（`艺术家 · 专辑` 或多选统计说明）及核心规格胶囊徽标（单曲：`格式 · 无损/有损`、`采样率 · 位深`、`声道`，`.cue` 分轨首枚徽标突出 `CUE 分轨 #NN`；多选：`共 <总时长>`、`物理大小 <去重字节>`）。
  - **单曲双页签分段视图**（复用 `SettingsDialog` 同源分段玻璃胶囊标签栏）：
    1. **`音频与文件` 页签（默认首屏）**：
       - **音频规格卡片**：外部 `.cue` 分轨置顶显示 `分轨区间`（`起 → 止 (时长)`）与 `CUE 帧范围`（`75 fps`）；统一展示 `编码格式`、`采样率 / 位深`（有损无位深格式显示 `—`）、`平均码率`（有损标注 `CBR`/`VBR`，`.cue` 分轨标注底层整轨均值）、`声道布局`、`时长 / 总采样`、`标签容器`。
       - **文件与分轨定位卡片**：普通单曲展示完整 `文件路径`（附带行尾一键「复制」与「定位」微按钮）、`文件大小`（含精确字节数）、`修改时间`；外部 `.cue` 分轨自动展开**双路径视图**，分别列出 `CUE 索引文件` 与 `底层整轨音频`（含整轨物理大小，两行各自配备独立的「复制」与「定位」微按钮）及音频文件 `修改时间`。
       - **响度与附属资源卡片**：展示 `单曲响度` 与 `专辑响度`（增益 dB、峰值及 `内嵌标签` / `本地缓存` / `未扫描` 来源）、`封面来源`（内嵌封面尺寸/格式/大小，或同目录外部封面文件名/尺寸/大小；外部封面附带「定位」微按钮）、`歌词来源`（同目录/自定义歌词目录外部 `.lrc` 文件名与双语/单语同步行数，或音频内嵌歌词标签；外部 `.lrc` 附带「定位」微按钮）。
    2. **`标签元数据` 页签**：
       - **基础标签卡片**：固定顺序展示 `标题`、`艺术家`、`专辑艺术家`、`专辑`、`音轨号`（含 `TrackTotal` 如 `10 / 15`）、`碟号`（含 `DiscTotal` 如 `1 / 2`）、`年份`、`流派`（空值柔和显示 `—`，非空值支持行尾一键复制；`.cue` 分轨按 `.cue 分轨项 > .cue 专辑头 > 底层整轨标签` 合并）。
       - **制作与扩展标签卡片**：仅收集并展示非空扩展字段（`作曲`、`作词`、`指挥`、`发行厂牌`、`版权`、`目录编号`、`ISRC`、`BPM`、`编码人员`、`编码工具`、`注释`），若全部为空则自动隐藏该卡片，保持界面清爽。
  - **多选汇总视图（当选中曲目数 `>= 2` 时）**：
    - 自动隐藏双页签切换栏，直接展示 `多曲汇总统计`（选中曲目数与目录分布、总播放时长、**按底层物理音频文件去重后的真实总大小**、音频格式分布、ReplayGain 响度覆盖数）与 `公共元数据与目录`（共同艺术家或 `多位艺术家 (N 位)`、共同专辑或 `多张专辑 (N 张)`、同目录时的公共所在目录及一键复制/定位）。
  - **固定底部操作栏**：左侧 `复制摘要`（将当前单曲或多曲汇总格式化为对齐的纯文本技术清单写入剪贴板）与 `在资源管理器中显示`，右侧 `关闭`（支持 `Esc` / `Enter` 关闭）。
- **原生「在资源管理器中显示」全场景定位**：
  - 基于 Win32 `SHOpenFolderAndSelectItems`（`shell32.dll`）实现毫秒级打开并自动复用已打开的同目录资源管理器窗口，彻底告别重复拉起 `explorer.exe` 进程的慢启动与多窗闪烁（COM 调用异常时安全回退 `explorer.exe`）。
  - **外部 `.cue` 智能双高亮**：当 `.cue` 索引文件与底层整轨音频位于同一目录且均存在时，一次性在资源管理器中**同时高亮选中这两个文件**；异目录或仅其一存在时优先高亮存在的目标文件。
  - **多选与容器定位**：同目录多选多首曲目时，在单个资源管理器窗口内**一次性高亮全部所选物理文件**；跨不同目录多选时，收敛为仅定位当前右键触发项（或首项），绝不一次弹出十几个文件夹窗口；音乐库专辑卡片（含多碟子目录专辑自动在父专辑目录高亮各 `Disc N` 子文件夹）与左侧栏文件夹绑定歌单右键均支持直接定位。
  - **缺失文件优雅降级**：若音频文件已被外部移动/删除但父目录仍存在，自动退化为打开父目录；若父目录亦不存在，弹出统一的玻璃 `ConfirmDialog` 中文提示，绝不抛未处理异常。
- **全场景入口与 `Alt + Enter` 快捷键**：
  - 单曲/多选曲目右键菜单统一接入 `在资源管理器中显示` 与 `曲目属性…`（右侧带 `Alt+Enter` 快捷键提示）：覆盖歌单 `PlaylistView`、音乐库专辑详情 `LibraryAlbumDetailView`、音乐库搜索曲目行 `LibrarySearchView`、正在播放队列抽屉 `PlayQueueDrawer`（同时为抽屉顶部的「正在播放」卡片与 `UpNext` 插队列表补齐右键菜单）以及右栏当前播放信息面板 `TrackInfoView` 头部（展开态与折叠态封面/标题区）。
  - 容器级右键菜单接入 `在资源管理器中显示`：覆盖音乐库专辑网格与艺术家详情专辑卡片（`LibraryView`）、专辑详情页顶部 Hero 卡片（`LibraryAlbumDetailView`）、搜索结果专辑行（`LibrarySearchView`）以及左侧栏文件夹绑定歌单（`PlaylistsSidebarView`，仅单选且 `HasSourceFolder == true` 时显示）。
  - 主窗口快捷键 **`Alt + Enter`**（纳入 `WindowShortcutAction` / `WindowShortcutResolver` / `WindowShortcutCatalog`）：按当前活跃视图优先检视列表当前选中项，无选中项时自动回落至当前正在播放曲目 `Player.CurrentTrack`（均无时静默无操作）。

**非目标（本阶段不做）**

- 标签编辑或向音频/歌词文件写回元数据（严格坚守 D-player 本地文件 100% 只读原则）。
- 在属性检视器中展示后台播放次数或首次入库时间（延续阶段 43 明确不向界面暴露听歌计数的设计边界）。
- 非模态常驻跟随检视浮窗。
- 在内存 `Track` record 或 `library-cache.json` 中新增扩展技术参数字段。
- `D-player.WinUI/` 任何改动。

**反目标（做到了也算失败）**

- 为展示属性而向常驻内存 `Track` 或 `library-cache.json` 塞入位深/码率/扩展标签，导致万曲级曲库内存与缓存体积膨胀。
- 跨目录多选几十首曲目点「在资源管理器中显示」时循环启动几十个资源管理器进程炸屏。
- 多选同一张整轨 `.cue` 的 15 首虚拟分轨查看汇总属性时，把同一份 600 MB 整轨文件重复累加 15 次虚报成 9 GB。
- 调用 `ILCreateFromPathW` 分配的非托管 `ITEMIDLIST`（PIDL）指针未在 `finally` 中逐一调用 `ILFree` 释放造成原生内存泄漏。
- 在 WPF 中处理 `Alt + Enter` 时忽略 `Alt` 组合键下 `e.Key == Key.System`（真实键位位于 `e.SystemKey == Key.Return`）的特性导致快捷键实机死键，或误拦截 `Alt + F4` / `Alt + Space` 等系统快捷键。
- 在非 `1:1` 正方形的横向胶囊徽标（如顶部音频规格胶囊或快捷键胶囊）上误用 `{StaticResource CornerRadiusPill}`（`999`），导致 WPF 将矩形胶囊拉伸成椭圆形（横向胶囊一律复用既有 `GlassPillBadgeStyle` / `NeutralPillBadgeStyle` 或显式 `Height` + `CornerRadius = Height / 2`）。
- 破坏 `M2 = 0` 命名空间零环路、`M4` 六大接口固定成员数或 `MainWindow.xaml.cs <= 575 LOC`、`PlayQueueDrawer.xaml.cs <= 600 LOC` 等行数上限。

## 3. 约束

- `D-player.Core` 与 `Tests/D-player.Tests.csproj` 保持 `net11.0-windows`，100% WPF-free & WinRT-free（图像宽高探测在 Core 内以纯托管 `ReadOnlySpan<byte>` 二进制头解析实现，绝不引用 `System.Windows.Media.Imaging` 或 `System.Drawing`）。
- `D-player.WinUI/` 严格维持 **0 diff**，且通过 Gate 3 编译（`0W / 0E`）。
- `IPlaybackService` 维持 **25 个成员**（M4）；其余 5 个受审计公开接口（`IPlaylistService = 2`、`ISettingsPersistence = 2`、`ITrackMetadataReader = 2`、`ILibraryScannerService = 3`、`ILibraryCache = 2`）成员数全部保持不变（检视能力通过独立新增的 `ITrackInspectorService` 提供，不修改 `ITrackMetadataReader`）。
- 耦合审计（`tools/coupling-audit/Invoke-CouplingAudit.ps1`）：`M2 = 0`（零命名空间环路）、`M3 = 0`（零跨层反向依赖）、`M5`（Core + WPF 受扫描层目录 `.cs` > 600 行）= `0`、`M6 = none`（新增注册的 `ITrackInspectorService` 必须有真实非测试消费方）。
  - **命名空间单向无环约束（【工程裁定】）**：
    - Win32 资源管理器定位执行器置于独立叶子命名空间 **`DPlayer.Views.Shell`**（`Views/Shell/WindowsExplorerLauncher.cs`），仅 `using DPlayer.Models;` 与 BCL，供 `DPlayer.Views`、`DPlayer.Views.Controls` 与 `DPlayer.Views.Dialogs` 单向调用；
    - `DPlayer.Views.Dialogs` 下的 `.cs` 文件（`TrackPropertiesDialog.xaml.cs`、`TrackPropertiesDialogLauncher.cs`）**严禁**出现 `using DPlayer.Views;` 或 `using DPlayer.Views.Controls;`，确保 `DPlayer.Views -> DPlayer.Views.Controls -> DPlayer.Views.Dialogs -> DPlayer.Views.Shell / DPlayer.Views.Theming` 严格有向无环。
  - **高水位文件保护（【工程裁定】）**：
    - `Views/MainWindow.xaml.cs`（当前 `572 LOC`，既有单测硬上限 **`<= 575 LOC`**）：`Alt + Enter` 的选中项收集与打开弹窗逻辑全部放入新建分部文件 **`Views/MainWindow.TrackInspector.cs`**；`MainWindow.xaml.cs` 内仅就地把 `e.Key == Key.System` 归一到 `effectiveKey = e.Key == Key.System ? e.SystemKey : e.Key` 并单行接入 `ShortcutKey.Enter` / `OpenTrackProperties`，净增行数控制在 `<= 2` 行（总行数 `<= 574 <= 575`）。
    - `Views/Controls/PlayQueueDrawer.xaml.cs`（当前 `588 LOC`，硬上限 `<= 600 LOC`）：队列抽屉新增与扩展的右键菜单事件全部放入新建分部文件 **`Views/Controls/PlayQueueDrawer.ContextMenu.cs`**，原文件保持零膨胀。
    - `Views/Controls/LibraryAlbumDetailView.xaml.cs`（当前 `478 LOC`）与 `Views/Controls/LibraryView.xaml.cs`：新增检视与定位菜单处理优先拆入 `LibraryAlbumDetailView.InspectorMenu.cs` 与 `LibraryView.InspectorMenu.cs` partial 文件。
- 主题与快捷键契约：
  - 本阶段优先复用既有双色板动态资源键（`SurfaceElevatedBackground`、`SurfaceCardBackground`、`SurfaceInputBackground`、`BorderElevationBrush`、`BorderSubtleBrush`、`GlassPillBadgeStyle`、`NeutralPillBadgeStyle`、`SettingsTabRadioButtonStyle` 同源样式等）；若新增任何色板键，必须在 `DarkTwilight.xaml` 与 `LightFrost.xaml` 严格 100% 镜像。
  - 新增 `WindowShortcutAction.OpenTrackProperties` 必须同步注册到 `WindowShortcutCatalog.Groups`（`"Alt + Enter"` → `"查看曲目属性"`），通过 `WindowShortcutCatalogTests`。
- 全程 Debug / WinUI / Release 单文件发布 `0 警告 / 0 错误`，零 `#pragma warning disable` / `<NoWarn>`，零新增 NuGet 包，Release 单文件发布保持 **0 个第三方原生 DLL**。

## 4. 技术方案对比（用户已选定路线一）

| 方案 | 做法简述 | 取舍与结论 |
|---|---|---|
| **路线一（已选定）：Core 按需只读检视服务 + 纯函数定位规划器 + WPF 模态琉璃弹窗与原生 Shell 桥接** | `Track` 与 `library-cache.json` 维持原状；`D-player.Core` 提供按需异步读取的 `ITrackInspectorService`（复用 `ATL.Track`、`CueSheetCache`、`IReplayGainService`、封面/歌词同源探测与纯托管图像头解析）及纯函数 `ExplorerRevealPlanner`；WPF 壳提供 `DPlayer.Views.Shell.WindowsExplorerLauncher`（`SHOpenFolderAndSelectItems`）与模态双页签 `TrackPropertiesDialog`。 | **采用**。零常驻内存与扫库缓存膨胀，单曲深度检视、`.cue` 双路径、多选物理去重汇总与原生单窗多文件高亮一次性闭环，Core 规则 100% 可单元测试。 |
| **路线二：扫库阶段预存全部技术参数与扩展标签至 `Track` 与 `library-cache.json`** | 扩展 `Track` 记录与缓存 Schema，扫库时把位深、码率、声道、编码器、ISRC、作曲、封面尺寸等全量落盘常驻内存。 | **放弃**。属性检视为低频按需操作（单文件读取仅数毫秒），全库预存会显著劣化 Phase 40 建立的内存占用与冷热缓存加载性能基线。 |
| **路线三：非模态常驻跟随检视浮窗** | 检视窗作为非模态浮窗常驻，随主界面列表点选或切歌自动重读刷新。 | **放弃**。需额外协调迷你悬浮窗切换、托盘隐藏、`F11` 全屏显隐及框选多选时的频繁磁盘 IO 防抖；模态弹窗配合 `Alt + Enter` 秒开与 `Esc` 秒关生命周期更纯粹稳健。 |

## 5. `D-player.Core` 层详细设计

### 5.1 检视数据模型与纯托管图像头探测（`D-player.Core/Models/TrackInspectionModels.cs`）

1. **轻量展示单元（零 UI 类型依赖）**：
   - `TrackHeroPill(string Text, bool IsAccent)`：顶部概览胶囊徽标（`IsAccent = true` 使用强调胶囊样式，否则使用中性胶囊样式）。
   - `TrackPropertyRow(string Label, string Value, bool UseMonospace = false, string? CopyText = null, string? RevealTargetPath = null)`：
     - `CopyText` 非空时行尾渲染「复制」微按钮；
     - `RevealTargetPath` 非空时行尾渲染「定位」微按钮。
   - `TrackPropertySection(string Title, IReadOnlyList<TrackPropertyRow> Rows)`：一张分组玻璃卡片。
2. **单曲完整检视报告 `TrackPropertiesReport`**：
   - `string DialogTitle`（普通单曲 `"曲目属性"`，外部 `.cue` 虚拟分轨 `"曲目属性 · CUE 虚拟分轨"`）
   - `string TrackPath`（原始 `Track.FilePath`，供底部「在资源管理器中显示」调用 `ExplorerRevealPlanner.PlanForTrack`）
   - `bool IsCueTrack`、`int? CueTrackNumber`
   - `string HeroTitle`、`string HeroSubtitle`、`byte[]? CoverArtBytes`、`IReadOnlyList<TrackHeroPill> HeroPills`
   - `IReadOnlyList<TrackPropertySection> AudioAndFileSections`（对应页签 0 `音频与文件`：`音频规格` / `分轨区间与音频规格`、`文件信息` / `双路径文件定位`、`响度与附属资源`）
   - `IReadOnlyList<TrackPropertySection> MetadataTagSections`（对应页签 1 `标签元数据`：`基础标签`，以及非空时才附带的 `制作与扩展标签`）
3. **多曲汇总检视报告 `TrackBatchPropertiesReport`**：
   - `string DialogTitle`（`"曲目属性 · 已选 {TrackCount} 首曲目"`）
   - `int TrackCount`
   - `IReadOnlyList<string> TrackPaths`（供底部「在资源管理器中显示」调用 `ExplorerRevealPlanner.PlanForTrackSelection`）
   - `string HeroTitle`（`"已选 {TrackCount} 首曲目"`）、`string HeroSubtitle`（公共 `艺术家 · 专辑` 或汇总描述）、`byte[]? CoverArtBytes`（取首首含封面的曲目，无现成内存封面时按需尝试读取首曲封面）、`IReadOnlyList<TrackHeroPill> HeroPills`
   - `TimeSpan TotalDuration`、`int DistinctPhysicalFileCount`、`long TotalPhysicalSizeBytes`、`int ReplayGainCoveredCount`、`string? CommonDirectoryPath`
   - `IReadOnlyList<TrackPropertySection> SummarySections`（`多曲汇总统计` + `公共元数据与目录`）
4. **统一检视结果封闭判别模型 `TrackInspectionResult`**：
   - 包含 `bool IsBatch`、`TrackPropertiesReport? Single`、`TrackBatchPropertiesReport? Batch` 及静态工厂 `FromSingle(...)` / `FromBatch(...)`。
5. **纯托管二进制图像头尺寸探测器 `ImageHeaderProbe`（`internal static` 或 `public static`）**：
   - `ImageProbeInfo? TryProbe(ReadOnlySpan<byte> data)` → 返回 `ImageProbeInfo(string FormatName, int? Width, int? Height)`：
     - 支持 `PNG`（`89 50 4E 47` + `IHDR` 大端宽高）、`JPEG`（`FF D8` 扫描段标记至 `SOF0..SOF3 / SOF5..SOF7 / SOF9..SOF11 / SOF13..SOF15` 大端高宽，跳过 `FF 00` / `RSTn` 填充）、`WebP`（`RIFF....WEBP` 解析 `VP8 ` / `VP8L` / `VP8X` 块宽高）、`GIF`（`GIF87a`/`GIF89a` 小端宽高）、`BMP`（`BM` DIB 头宽高）；
     - 面对截断、损坏或未知图像头绝不抛异常，安全返回 `null` 或仅格式名。
6. **纯文本摘要格式化器 `TrackPropertiesSummaryFormatter`**：
   - `string Format(TrackInspectionResult result)`：将单曲（顶部曲名/副标题 + `音频与文件` 各分组 + `标签元数据` 非 `—` 字段）或多曲汇总各分组输出为干净对齐的纯文本（`Label: Value`），供底部 `复制摘要` 按钮一键复制。

### 5.2 纯函数资源管理器定位规划器（`D-player.Core/Models/ExplorerRevealModels.cs`）

- **输出模型 `ExplorerRevealPlan`**：
  - `ExplorerRevealKind Kind`：`SelectItemsInFolder` | `OpenFolder` | `Unavailable`
  - `string? FolderPath`
  - `IReadOnlyList<string> SelectedItemPaths`（当 `Kind == SelectItemsInFolder` 时非空、去重且保序，所有项均为 `FolderPath` 的直接子文件或直接子目录）
  - `string? ErrorMessage`（当 `Kind == Unavailable` 时提供直白中文说明）
- **`ExplorerRevealPlanner` 纯函数规划规则**（支持注入可选 `Func<string, bool>? fileExists`、`Func<string, bool>? directoryExists` 与 `Func<string, string?>? resolveCueAudioPath` 以便 100% 确定性单测）：
  1. **单曲定位 `PlanForTrack(string? trackPath, ...)`**：
     - 普通路径：归一化完整路径后，若文件存在 → `SelectItemsInFolder(parentDir, [fullPath])`；若文件不存在但 `parentDir` 存在 → `OpenFolder(parentDir)`；否则 → `Unavailable("找不到对应的音频文件或所在文件夹，文件可能已被移动或删除。")`。
     - 外部 `.cue` 虚拟分轨（`TrackLocator.TryParseCueTrack`）：解析 `cueFullPath` 与可选 `audioFullPath`（由 `resolveCueAudioPath` / `CueSheetCache` 提供）：
       - 若 `cueFullPath` 与 `audioFullPath` 均存在且父目录相同（`OrdinalIgnoreCase`）→ **`SelectItemsInFolder(cueDir, [cueFullPath, audioFullPath])`**（同目录双文件同时高亮）；
       - 若 `cueFullPath` 存在（底层音频异目录或缺失）→ `SelectItemsInFolder(cueDir, [cueFullPath])`；
       - 若 `cueFullPath` 缺失但 `audioFullPath` 存在 → `SelectItemsInFolder(audioDir, [audioFullPath])`；
       - 若两者均缺失但 `cueDir` 或 `audioDir` 存在 → `OpenFolder(existingDir)`；
       - 否则 → `Unavailable(...)`。
  2. **多选曲目定位 `PlanForTrackSelection(IReadOnlyList<string> trackPaths, string? anchorTrackPath = null, ...)`**：
     - `trackPaths.Count == 0` → 若 `anchorTrackPath` 非空则委托 `PlanForTrack(anchorTrackPath)`，否则 `Unavailable`。
     - `trackPaths.Count == 1` → 委托 `PlanForTrack(trackPaths[0])`。
     - `trackPaths.Count >= 2`：收集每首曲目解析出的现存目标文件列表（同目录 `.cue` 自动带上整轨音频并按路径大小写不敏感去重）；若所有现存目标文件共享**同一个父目录** → **`SelectItemsInFolder(commonDir, distinctFiles)`**（单窗口一次性高亮全部所选文件）；若跨多个不同父目录，或部分缺失无公共单目录 → 收敛委托给 `PlanForTrack(anchorTrackPath ?? trackPaths[0])`，严禁炸屏开多窗。
  3. **专辑定位 `PlanForAlbum(IReadOnlyList<string> albumTrackPaths, ...)`**：
     - 若所有现存物理曲目文件位于同一目录 → `SelectItemsInFolder(commonDir, distinctFiles)`；
     - 若现存物理曲目分布在多个子目录（典型如 `Album\Disc 1\...` 与 `Album\Disc 2\...` 多碟专辑）：若这些子目录拥有同一个现存直接父目录 `parentAlbumDir` → **`SelectItemsInFolder(parentAlbumDir, distinctChildDirs)`**（在父专辑目录中直接高亮 `Disc 1`、`Disc 2` 等子文件夹）；否则退化为 `PlanForTrack(albumTrackPaths[0])`。
  4. **显式文件夹定位 `PlanForFolder(string? folderPath, ...)`**（用于左侧栏文件夹绑定歌单）：
     - 目录存在 → `OpenFolder(fullFolderPath)`；不存在 → `Unavailable("找不到该歌单绑定的源文件夹，目录可能已被移动或位于离线磁盘。")`。
  5. **显式单文件定位 `PlanForDirectFile(string? filePath, ...)`**（用于属性窗内 `.cue`、底层整轨、外部 `.lrc`、外部封面图行尾的独立「定位」微按钮）：
     - 文件存在 → `SelectItemsInFolder(parentDir, [fullFilePath])`；文件缺失但父目录存在 → `OpenFolder(parentDir)`；否则 → `Unavailable(...)`。

### 5.3 按需只读检视服务与同源资源探测（`D-player.Core/Services/`）

1. **同源封面与歌词物理来源探测（零规则漂移）**：
   - 扩展 `FolderCoverArtResolver`（`internal static`）：新增 `TryResolveMatch(string audioFilePath, string? cueFilePath = null)` 返回 `ExternalCoverMatch(string FilePath, byte[] Bytes)`，`TryLoad` 直接复用它，确保外部封面优先级（CUE 同名优先 → `cover`/`folder`/`front`/`album`/`albumart`/`albumartsmall` × `.jpg`/`.jpeg`/`.png`/`.webp` ≤ 10 MB）唯一同源。
   - 扩展 `LyricsService`：新增 `internal Task<LyricsSourceInspection> InspectAsync(string audioFilePath, CancellationToken ct = default)`，与 `LoadCoreAsync` 共享同一套 4 级候选路径查找逻辑，返回 `LyricsSourceInspection(LyricsSource Source, LyricsKind Kind, int LineCount, bool HasTranslation, string? SidecarFilePath, bool IsFromConfiguredLyricsFolder)`，不改动公开接口 `ILyricsService`。
2. **新增公开服务接口 `ITrackInspectorService` 与实现 `TrackInspectorService`**：
   - 接口定义（置于 `D-player.Core/Services/ITrackInspectorService.cs`，仅 3 个清晰方法）：
     ```csharp
     public interface ITrackInspectorService
     {
         Task<TrackInspectionResult> InspectAsync(IReadOnlyList<Track> tracks, CancellationToken ct = default);
         ExplorerRevealPlan PlanRevealForTracks(IReadOnlyList<Track> tracks, Track? anchorTrack = null);
         ExplorerRevealPlan PlanRevealForAlbum(IReadOnlyList<Track> albumTracks);
     }
     ```
   - `AddDPlayerCore` 注册 `services.AddSingleton<ITrackInspectorService, TrackInspectorService>();`（注入 `IReplayGainService`、`ISettingsPersistence`；内部复用 `CueSheetCache.Default` 与 `LyricsService`）。
   - **单曲读取细节（`tracks.Count == 1`）**：
     - 全程 `Task.Run` 离 UI 线程执行并响应 `CancellationToken`；
     - 打开底层物理音频 `new ATL.Track(physicalAudioPath)`（文件缺失或损坏时绝不抛异常，优雅回退至传入的内存 `Track` 字段并标记 `"文件不存在或无法读取"`）；
     - 编码格式与有损/无损识别：结合扩展名与 `ATL.Track.AudioFormat` / `CodecFamily`（`CF_LOSSLESS == 1` 标为无损，`CF_LOSSY == 0` 标为有损；`.m4a` 自动区分 `ALAC (无损)` 与 `AAC (有损)`；`.ogg` 区分 `Ogg Vorbis` 与 `Ogg Opus`；`.opus` 遵循 `48,000 Hz` 标准采样率兜底）；
     - 读取 `IReplayGainService.EnsureCacheLoadedAsync(ct)` + `ResolveTrackData(track.FilePath)`，准确标注单曲/专辑增益与峰值及其 `ReplayGainDataSource`（`FileTag` → `"内嵌标签"`，`LocalCache` → `"本地缓存"`，`None` → `"未扫描 / 无标签"`）；
     - 封面来源：优先检查 `atlTrack.EmbeddedPictures`（若存在首张非空图片字节，用 `ImageHeaderProbe.TryProbe` 解析格式与像素尺寸）；否则调用 `FolderCoverArtResolver.TryResolveMatch` 获取外部封面路径、字节大小与像素尺寸，并提供 `RevealTargetPath`；
     - 歌词来源：调用 `LyricsService.InspectAsync` 获取命中的同目录/外部歌词目录 `.lrc` 完整路径（提供 `RevealTargetPath`）或音频内嵌歌词统计。
   - **多曲汇总细节（`tracks.Count >= 2`）**：
     - 全程走轻量快路径（**不**逐首打开 `ATL.Track` 解码几十上百个音频头！）：
     - 时长直接累加 `Track.Duration`（若个别未水化曲目 `Duration <= Zero` 且数量有限可按需兜底，常规列表/库曲目均已有缓存时长）；
     - **物理文件大小严格去重**：对每首 `Track.FilePath`，若是 `.cue` 虚拟分轨则通过 `CueSheetCache` 解析其底层整轨 `AudioFilePath`（及 `.cue` 文件本身），用 `HashSet<string>(StringComparer.OrdinalIgnoreCase)` 按归一化物理文件完整路径去重后再读取 `FileInfo.Length` 累加，彻底杜绝同一整轨被重复计入 `N` 次；
     - 格式分布按物理音频扩展名（如 `FLAC`、`WAV`、`MP3`、`M4A`、`OPUS`、`OGG`、`AIFF`）聚合曲目计数并按数量降序排列（如 `"FLAC (12 首)、MP3 (3 首)"`；若还带有 `.cue` 分轨可附注 `"含 N 首 CUE 分轨"`）；
     - ReplayGain 覆盖度通过 `IReplayGainService.ResolveTrackData` 统计 `HasAnyGain` 曲目数。

### 5.4 主窗口快捷键扩展（`D-player.Core/Models/WindowShortcutAction.cs`）

- `ShortcutKey` 枚举尾部新增 `Enter`。
- `WindowShortcutAction` 枚举尾部新增 `OpenTrackProperties`。
- `WindowShortcutResolver.Resolve`：
  - 在修饰键准入白名单中精确允许 `(key == ShortcutKey.Enter && modifiers == ShortcutModifiers.Alt)`（其余所有带 `ShortcutModifiers.Alt` 的组合键依旧立即返回 `WindowShortcutAction.None`，绝不干扰 `Alt + F4`、`Alt + Space`、`Alt + Tab` 等系统热键）；
  - 当 `(ShortcutKey.Enter, ShortcutModifiers.Alt)` 命中时：若 `context.IsRepeat || context.IsTextInputFocused` 返回 `WindowShortcutAction.None`（避让长按连发与搜索框/编辑框输入），否则返回 `WindowShortcutAction.OpenTrackProperties`。
- `WindowShortcutCatalog.Groups` 的 `"导航与列表"` 分组新增条目：`new("Alt + Enter", "查看曲目属性", [WindowShortcutAction.OpenTrackProperties])`。

## 6. WPF 主壳层详细设计

### 6.1 原生资源管理器定位桥接（`Views/Shell/WindowsExplorerLauncher.cs`）

- 命名空间：`DPlayer.Views.Shell`（仅引用 `System.*` 与 `DPlayer.Models`）。
- P/Invoke 签名（`shell32.dll`，Unicode）：
  - `ILCreateFromPathW([MarshalAs(UnmanagedType.LPWStr)] string pszPath)` → `nint`
  - `ILFree(nint pidl)` → `void`
  - `SHOpenFolderAndSelectItems(nint pidlFolder, uint cidl, [MarshalAs(UnmanagedType.LPArray)] nint[]? apidl, uint dwFlags)` → `int`（HRESULT）
- 执行流程 `TryExecute(ExplorerRevealPlan plan, out string? errorMessage)`：
  1. `ExplorerRevealKind.Unavailable`：返回 `false` 并透传 `plan.ErrorMessage`。
  2. `ExplorerRevealKind.SelectItemsInFolder`：
     - 在 `try / finally` 块中为 `plan.FolderPath` 分配 `folderPidl`，为 `plan.SelectedItemPaths` 中每一项分配 `itemPidls`（任何无效 `0` 指针跳过；`finally` 块对所有非零 `itemPidl` 与 `folderPidl` 逐一执行 `ILFree`）；
     - 若 `folderPidl != 0 && validItemPidls.Length > 0`，调用 `SHOpenFolderAndSelectItems(folderPidl, (uint)validItemPidls.Length, validItemPidls, 0)`，当 `hr >= 0` 时直接返回 `true`；
     - 若 Shell API 返回失败码，安全回退 `Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{plan.SelectedItemPaths[0]}\"") { UseShellExecute = true })`。
  3. `ExplorerRevealKind.OpenFolder`：
     - 调用 `Process.Start(new ProcessStartInfo { FileName = plan.FolderPath!, UseShellExecute = true })`。

### 6.2 形态 A 琉璃属性检视弹窗（`Views/Dialogs/TrackPropertiesDialog.xaml(.cs)` & `TrackPropertiesDialogLauncher.cs`）

1. **窗口骨架与双主题琉璃质感**：
   - `Width="460"`、`Height="540"`、`WindowStartupLocation="CenterOwner"`、`WindowStyle="SingleBorderWindow"`、`ResizeMode="NoResize"`、`ShowInTaskbar="False"`，挂载 `WindowChrome(CaptionHeight=36, UseAeroCaptionButtons=False, ResizeBorderThickness=0)`；
   - `OnSourceInitialized` 调用 `ThemeManager.RegisterWindow(this, isDialog: true)`，顶层铺设 `<theming:AeroSheenOverlay Panel.ZIndex="90"/>`，自绘 `<controls:TitleBar x:Name="DialogTitleBar" ShowMaximize="False"/>`（`ShowMiniMode` 默认为 `false`，天然不显示迷你窗按钮）。
   - 四行固定骨架：
     - `Row 0 (Auto)`：`TitleBar`（动态绑定 `DialogTitle`）；
     - `Row 1 (Auto)`：顶部 Hero 概览区（底层局部叠加 `HeroAmbientOverlay` 封面氛围光，左侧 `64 × 64` `CornerRadius="{StaticResource CornerRadiusCover}"` 封面框，右侧加粗标题、次级副标题及 `WrapPanel` 核心规格胶囊，横向胶囊严格复用 `GlassPillBadgeStyle` / `NeutralPillBadgeStyle`，**严禁**使用 `CornerRadiusPill`）；下方紧接分段双页签胶囊栏（`音频与文件` / `标签元数据`，复用 `SettingsDialog` 同源 `RadioButton` + `PointerRevealOverlay` + 底部 `2.5px` 发光指示条样式；多选汇总模式下自动 `Visibility="Collapsed"`）；
     - `Row 2 (*)`：隐藏式圆角滚动条 `ScrollViewer`，渲染当前页签（或汇总态）的 `ElevatedGlassCardBorderStyle` 分组卡片列表。每行采用左固定标签列（`92 DIP`，`ForegroundSecondary`）+ 右侧自适应值文本（技术数值与路径应用 `MonoFont` + `Tabular` 数字对齐）+ 可选行尾轻量玻璃微按钮（`复制` / `定位`，点击 `复制` 后按钮文字短暂变为 `已复制` `1.2s` 给予即时视觉确认）；
     - `Row 3 (Auto)`：固定底栏——左侧 `复制摘要`（点击后短暂显示 `已复制摘要` `1.2s`）与 `在资源管理器中显示`，右侧 `关闭`（`IsCancel="True"`、`IsDefault="True"`，支持 `Esc` / `Enter` 一键关闭）。
2. **即时首帧与无闪烁异步加载生命周期**：
   - 打开弹窗前，先用传入的内存 `IReadOnlyList<Track>` 同步填充顶部 Hero 标题、副标题与内存已知封面（首帧零空白闪烁），同时启动带窗口生命周期绑定的 `CancellationTokenSource` 调用 `ITrackInspectorService.InspectAsync(tracks, ct)`；
   - 读取完成后在 UI 线程填充卡片与高清封面（若用户在数毫秒读取期间按 `Esc` 提前关窗，`Closed` 事件立即 `Cancel()` 并 `Dispose()` `CancellationTokenSource` 静默退出）。
3. **统一启动门面 `TrackPropertiesDialogLauncher`（`DPlayer.Views.Dialogs`）**：
   - `ShowForTracks(Window? owner, IReadOnlyList<Track> tracks)`：`tracks.Count == 0` 时无操作；否则模态弹出 `TrackPropertiesDialog`。
   - `RevealTracks(Window? owner, IReadOnlyList<Track> tracks, Track? anchorTrack = null)`、`RevealAlbum(Window? owner, IReadOnlyList<Track> albumTracks)`、`RevealFolder(Window? owner, string? folderPath)`、`RevealDirectFile(Window? owner, string? filePath)`：统一调用规划器与 `WindowsExplorerLauncher.TryExecute`，当返回 `false` 时调用 `ConfirmDialog.ShowInfo(owner, "定位文件", errorMessage)`。

### 6.3 全场景右键菜单、`MenuItem` 快捷键提示与 `Alt + Enter` 路由

1. **`Themes/Controls.xaml` 与 `Themes/Icons.xaml` 轻量增补**：
   - `Themes/Icons.xaml` 新增描边矢量图标 `Icon.Info`（圆圈 `i`）与 `Icon.Copy`（双叠圆角方框），供弹窗微按钮或辅助提示复用；
   - `Themes/Controls.xaml` 的隐式 `MenuItem` 与 `DarkMenuItemStyle` 模板升级为两列 `Grid`（`*` 承载 `ContentSource="Header"`，`Auto` 承载右对齐 `TextBlock Text="{TemplateBinding InputGestureText}"` `FontFamily="{StaticResource MonoFont}"` `FontSize="11"` `Foreground="{DynamicResource ForegroundSecondary}"` `Margin="18,0,0,0"`，当 `InputGestureText` 为空或 `null` 时通过触发器 `Visibility="Collapsed"` 零额外宽度开销）。
2. **七大视图入口清单**：
   - **歌单视图 `PlaylistView`**（`PlaylistView.xaml` + `PlaylistView.ContextMenu.cs`）：
     - 曲目行右键菜单末尾追加分隔线 + `在资源管理器中显示` + `曲目属性…`（`InputGestureText="Alt+Enter"`）；复用 `CollectTracksForQueueMenu` 收集升序多选曲目，同时记录右键直接命中的 `anchorTrack` 供跨目录定位收敛；额外公开 `internal IReadOnlyList<Track> GetSelectedTracksInOrder()` 供 `MainWindow` `Alt + Enter` 调用。
   - **音乐库专辑详情 `LibraryAlbumDetailView`**（`LibraryAlbumDetailView.xaml` + `LibraryAlbumDetailView.InspectorMenu.cs`）：
     - 曲目行右键菜单末尾追加分隔线 + `在资源管理器中显示` + `曲目属性…`（`InputGestureText="Alt+Enter"`）；
     - 顶部专辑 Hero 卡片右键菜单末尾追加分隔线 + `在资源管理器中显示`（调用 `RevealAlbum`）；公开 `internal IReadOnlyList<Track> GetSelectedOrAlbumTracksForShortcut()` 供 `Alt + Enter` 调用。
   - **音乐库主视图 `LibraryView`**（`LibraryView.xaml` + `LibraryView.InspectorMenu.cs`）：
     - `AlbumTileTemplate`（覆盖专辑网格页与艺术家详情页专辑卡片）右键菜单末尾追加分隔线 + `在资源管理器中显示`（调用 `RevealAlbum`）。
   - **音乐库搜索视图 `LibrarySearchView`**（`LibrarySearchView.xaml` + `LibrarySearchView.xaml.cs`）：
     - 搜索结果 `LibraryAlbum` 模板右键菜单末尾追加分隔线 + `在资源管理器中显示`（调用 `RevealAlbum`）；
     - 搜索结果 `Track` 模板右键菜单末尾追加分隔线 + `在资源管理器中显示` + `曲目属性…`（`InputGestureText="Alt+Enter"`）。
   - **正在播放队列抽屉 `PlayQueueDrawer`**（`PlayQueueDrawer.xaml` + `PlayQueueDrawer.ContextMenu.cs`）：
     - 顶部「正在播放」玻璃卡片补上 `DarkContextMenuStyle` 右键菜单：`在资源管理器中显示` + `曲目属性…`（`InputGestureText="Alt+Enter"`，针对 `Player.CurrentTrack`）；
     - 中部 `UpNextList` 插队列表行补上右键多选保持（`PreserveMultiSelectionOnRightClick`）与右键菜单：`在资源管理器中显示` + `曲目属性…`（`InputGestureText="Alt+Enter"`）+ 分隔线 + `移除`；
     - 下部 `CurrentPlaylistList` 当前播放列表行右键菜单在既有「下一首播放 / 加入队列末尾」下方追加分隔线 + `在资源管理器中显示` + `曲目属性…`（`InputGestureText="Alt+Enter"`）；
     - 公开 `internal IReadOnlyList<Track> GetSelectedTracksForShortcut()` 供抽屉打开时 `Alt + Enter` 优先读取焦点所在列表选中项。
   - **左侧歌单栏 `PlaylistsSidebarView`**（`PlaylistsSidebarView.xaml` + `PlaylistsSidebarView.xaml.cs`）：
     - 歌单右键菜单新增 `Tag="RevealFolder"` 的 `在资源管理器中显示` 菜单项；在 `PlaylistContextMenu_Opened` 中仅当**单选 1 个歌单且 `HasSourceFolder == true`** 时置为 `Visibility.Visible`，其余（普通歌单、智能歌单或多选歌单）全部 `Visibility.Collapsed`。
   - **右栏当前播放面板 `TrackInfoView`**（`TrackInfoView.xaml` + `TrackInfoView.xaml.cs`）：
     - 展开态头部（`ExpandedHeaderScroll` 内主区）与折叠态头部（`CollapsedHeaderGrid`）统一挂载 `DarkContextMenuStyle` 右键菜单：`在资源管理器中显示` + `曲目属性…`（`InputGestureText="Alt+Enter"`），操作 `PlayerViewModel.CurrentTrack`（不影响左键点击封面进入沉浸播放页及右上角折叠按钮）。
3. **主窗口 `Alt + Enter` 检视目标解析优先级（`Views/MainWindow.TrackInspector.cs`）**：
   - `MainWindow_PreviewKeyDown` 将 `var effectiveKey = e.Key == Key.System ? e.SystemKey : e.Key;` 传入 `MapKey(effectiveKey)`（`Key.Return => ShortcutKey.Enter`）；
   - 触发 `WindowShortcutAction.OpenTrackProperties` 时按以下确定性优先级解析目标 `IReadOnlyList<Track>`：
     1. 若队列抽屉打开（`_vm.IsPlayQueueOpen`）：优先取 `PlayQueueDrawerPanel.GetSelectedTracksForShortcut()`，为空则回落 `_vm.Player.CurrentTrack`；
     2. 若沉浸播放页打开（`_vm.IsNowPlayingOpen`）：取 `_vm.Player.CurrentTrack`；
     3. 若音乐库视图激活（`_vm.IsLibraryViewActive`）：在专辑详情页优先取选中曲目行（无选中行则取当前 `SelectedAlbum.Tracks`），在搜索页取当前选中的曲目或专辑曲目，在专辑网格/艺术家详情页取当前选中专辑曲目；均无选中时回落 `_vm.Player.CurrentTrack`；
     4. 其余（常规歌单视图）：优先取 `PlaylistPanel.GetSelectedTracksInOrder()`，为空则回落 `_vm.Player.CurrentTrack`；
     5. 若最终集合仍为空（未选任何曲目且当前无加载曲目），静默返回。

## 7. 留给实现者的工程裁量细节

- `TrackPropertiesDialog` 内部行列表采用轻量 `ItemsControl` 数据绑定还是 code-behind 辅助构造视觉卡片均可，只要严格使用 `{DynamicResource}` 引用双色板画刷以支持主题一致渲染、长路径自动换行或单行截断悬停完整 `ToolTip`、且文本可清晰阅读与一键复制。
- 复制按钮短暂切换 `"已复制"` 的恢复时长可在 `1.0s ~ 1.5s` 之间采用单个轻量 `DispatcherTimer` 管理，并在窗口 `Closed` 时停止退订。
- `ImageHeaderProbe` 对极端罕见或扩展格式（如 TIFF）无需支持，覆盖 `JPEG / PNG / WebP / GIF / BMP` 五类常见音频内嵌及目录封面格式即可。

## 8. 测试与验收策略

- **Core 单元测试（零 UI 依赖）**：
  - `ImageHeaderProbeTests`：覆盖 PNG / JPEG（含多 APPn/COM 段与填充字节）/ WebP（`VP8 ` / `VP8L` / `VP8X`）/ GIF / BMP 最小合法二进制头尺寸解析，以及空字节、截断字节、随机损坏字节零异常防御。
  - `ExplorerRevealPlannerTests`：覆盖普通单曲、外部 `.cue` 同目录双文件高亮、`.cue` 异目录/单边缺失降级、多选同目录批量去重高亮、多选跨目录向 `anchorTrack` 收敛防炸屏、单目录专辑与多碟 `Disc 1 / Disc 2` 子目录专辑父目录高亮、文件夹歌单 `SourceFolder`、直接文件路径定位及文件/目录全缺失时的中文 `Unavailable` 提示。
  - `TrackInspectorServiceTests`：覆盖真实临时音频文件（如 WAV / FLAC / OGG / OPUS）与外部 `.cue` 虚拟分轨的单曲报告构建（含分轨起止区间、双路径、ReplayGain 内嵌 vs 缓存来源、内嵌 vs 外部封面匹配、同目录 vs 外部歌词目录 `.lrc` 命中）、多选汇总中**同一整轨 `.cue` 多分轨物理文件大小严格只计 1 次**的去重断言、缺失文件容错，以及 `TrackPropertiesSummaryFormatter` 纯文本输出。
  - `WindowShortcutResolverTests` & `WindowShortcutCatalogTests`：覆盖 `(ShortcutKey.Enter, ShortcutModifiers.Alt)` 命中 `OpenTrackProperties`、长按连发/模态阻断/文本输入框聚焦时返回 `None`、其余 `Alt + *` 组合键保持 `None`，以及快捷键总表 100% 枚举对齐。
- **WPF 视图与架构契约测试**：
  - `TrackInspectorContractTests`：校验 `DPlayer.Views.Shell` 零反向依赖、`DPlayer.Views.Dialogs` `.cs` 零 `using DPlayer.Views(.Controls)`、`MainWindow.xaml.cs <= 575 LOC`（且正确转换 `Key.System -> e.SystemKey`）、`PlayQueueDrawer.xaml.cs <= 600 LOC`、`TrackPropertiesDialog.xaml` 严禁在矩形徽标使用 `CornerRadiusPill` 且 `TitleBar` 未开启 `ShowMiniMode`、七大入口右键菜单项与 `MenuItem` `InputGestureText` 模板完整性。
- **全门禁与耦合审计**：
  - `tools/verify-gates.ps1 -Full -Audio` 全绿（`0W / 0E`、`D-player.WinUI/` 0 diff），`Invoke-CouplingAudit.ps1` `M2 = 0`、`M3 = 0`、`M4` 六接口宽度不变、`M5 Core+WPF (>600 LOC) = 0`、`M6 = none`，Release 单文件发布 `0` 第三方原生 DLL。
