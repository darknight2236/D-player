# Phase 47 验收记录（曲目属性检视器与资源管理器定位 Track Inspector & Explorer Reveal · Core + WPF，2026-12-30）

- **日期**：2026-12-30
- **分支**：`feat/phase47-track-inspector`（基线 `master` @ `38ac276`，实现与收口修复提交 `a86a10f` → `HEAD`）
- **范围（Tasks 1–7 + Final Fix Wave，共计 45 个代码/测试/资源文件变更，+7133 / -103 行）**：
  - **纯托管核心检视模型、二进制封面尺寸探测、定位规划器、`Alt+Enter` 快捷键与菜单模板升级（`a86a10f`）**：
    - `D-player.Core/Models/TrackInspectionModels.cs`（`372 LOC`）新增不可变检视报告模型（`TrackHeroPill`、`TrackPropertyRow`、`TrackPropertySection`、`TrackPropertiesReport`、`TrackBatchPropertiesReport`、`TrackInspectionResult`）、纯托管零 WPF 依赖二进制图像头尺寸探测器 `ImageHeaderProbe`（支持 `PNG`、`JPEG` 多段/填充字节扫描、`WebP` `VP8 `/`VP8L`/`VP8X`、`GIF` 与 `BMP` 含 `BITMAPINFOHEADER` 及 OS/2 12 字节 `BITMAPCOREHEADER`，面对截断或损坏头零异常返回 `null`）以及纯文本摘要格式化器 `TrackPropertiesSummaryFormatter`（含 `FormatFileSize` 与跳过空占位行的干净摘要输出）。
    - `D-player.Core/Models/ExplorerRevealModels.cs`（`429 LOC`）新增 `ExplorerRevealKind`（`SelectItemsInFolder` / `OpenFolder` / `Unavailable`）、`ExplorerRevealPlan` 与纯函数 `ExplorerRevealPlanner`：支持普通单曲定位、外部 `.cue` 虚拟分轨同目录 `[cueFullPath, audioFullPath]` 联合高亮及单边缺失/异目录降级、同目录多选批量去重高亮、跨目录多选向右键锚点 `anchorTrack` 收敛防炸屏（锚点文件已删但锚点目录存在时优先选中锚点目录内其他在选曲目，否则直接返回锚点目录 `OpenFolder` 而绝不跳去无关目录）、单目录与多碟 `Disc 1 / Disc 2` 子目录专辑父目录子文件夹高亮、文件夹歌单 `SourceFolder` 打开、`PlanForDirectFile` 识别现有目录路径与盘符根（如 `D:\Music\Album` / `D:\`）直接返回 `OpenFolder` 而非退回父目录，以及缺失文件自动降级打开父目录/返回中文不可用提示。
    - `D-player.Core/Services/ITrackInspectorService.cs`（`15 LOC`）定义独立只读检视契约（3 方法，完全不触碰 `ITrackMetadataReader` 及 M4 其余 5 大接口宽度）。
    - `D-player.Core/Models/WindowShortcutAction.cs` 扩展 `ShortcutKey.Enter` 与 `WindowShortcutAction.OpenTrackProperties`：`WindowShortcutResolver` 精确放行 `(ShortcutKey.Enter, ShortcutModifiers.Alt)`（长按连发、模态/菜单阻塞与文本输入框聚焦时返回 `None`，其余所有 `Alt + *` 与裸 `Enter` 保持 `None` 绝不劫持系统快捷键），并同步登记至 `WindowShortcutCatalog`（「导航与列表」分组 `"Alt + Enter"` → `"查看曲目属性"`）。
    - `Themes/Icons.xaml` 新增描边矢量图标 `Icon.Info` 与 `Icon.Copy`（当前全集共 `45` 个 `Icon.*` + `1` 个 `IconPath` = `46` 项资源键）；`Themes/Controls.xaml` 将隐式 `MenuItem` 与 `DarkMenuItemStyle` 升级为双列模板，右侧以 `MonoFont` `11px` 渲染可选 `InputGestureText`（空值时自动折叠零宽度开销，禁用态同步跟随 `ForegroundDisabled`）。
  - **Core 按需只读检视服务与封面/歌词同源探测（`645d58f`）**：
    - 扩展 `D-player.Core/Services/FolderCoverArtResolver.cs`（新增 `ExternalCoverMatch` 与 `TryResolveMatch`，`TryLoad` 同源委托）与 `D-player.Core/Services/LyricsService.cs`（新增 `LyricsSourceInspection` 与 `InspectAsync`，与 `LoadCoreAsync` 共享同一 4 级查找管线且零改动公开 `ILyricsService`）。
    - 新增 `D-player.Core/Services/TrackInspectorService.cs`（`325 LOC`）+ `.Batch.cs`（`471 LOC`）+ `.Formatting.cs`（`534 LOC`）：保持常驻内存 `Track` 与 `library-cache.json` 零膨胀且绝不修改用户文件；单曲模式离 UI 线程按需解析 `ATL.Track` 音频规格（格式/无损有损家族、采样率与 `.opus` 48kHz 回落、位深、码率 CBR/VBR、声道布局、总采样帧数、标签容器，严格区分磁盘存在但无法解析音频头的 `"{extBadge} · 无法解析"` / `"{extBadge} (无法解析音频头)"` 与真正缺失文件的 `"文件缺失"` / `"文件不存在或无法读取"`，且空白 `Title`/`FilePath` 安全回落至 `"—"` 绝不出现空 `HeroTitle`）、外部 `.cue` 分轨起止区间 / `75 fps` 帧范围与双路径独立复制/定位、`IReplayGainService` 单曲/专辑增益与峰值及四态数据来源、内嵌与外部封面尺寸/路径、同目录/歌词目录 `.lrc` 与内嵌歌词来源以及 8 项基础标签 + 非空时才生成的制作扩展标签；多选批量模式（`>= 2` 首）走零逐轨解码快路径，按归一化底层物理音频与 `.cue` 路径去重计算真实文件总大小（同一整轨 15 首分轨只计 1 次物理大小）、统计格式分布、ReplayGain 覆盖率及公共艺术家/专辑/目录。
  - **Win32 原生资源管理器定位桥接与形态 A 双页签琉璃弹窗（`aad8184`）**：
    - 新增独立叶子命名空间 `DPlayer.Views.Shell`（`Views/Shell/WindowsExplorerLauncher.cs`，`165 LOC`，仅 `using DPlayer.Models;` 保持零环路），封装 `shell32.dll` `ILCreateFromPathW` / `ILFindLastID` / `SHOpenFolderAndSelectItems` / `ILFree`：向 `SHOpenFolderAndSelectItems` 传入经 `ILFindLastID(fullItemPidl)` 提取的单级相对子 PIDL（`childPidls`），在 `finally` 块中仅确定性释放经 `ILCreateFromPathW` 分配的完整 `allocatedItemPidls` 与 `folderPidl`（严禁对内部指针 `childPidl` 调用 `ILFree`）；`OpenFolder` 优先采用 `ProcessStartInfo { FileName = folderPath, UseShellExecute = true }` 复用 Win11 既有资源管理器窗口/标签页，失败时安全回退 `explorer.exe`。
    - 新增 `Views/Dialogs/TrackPropertiesDialog.xaml(.cs)`（`443 LOC`）与 `TrackPropertiesDialogLauncher.cs`（`128 LOC`，`DPlayer.Views.Dialogs` 零反向引用 `DPlayer.Views` / `DPlayer.Views.Controls`）：`460 × 540 DIP` 模态琉璃弹窗（`TitleBar ShowMaximize="False"` 默认隔离 `ShowMiniMode`、`ThemeManager.RegisterWindow(..., isDialog: true)`、`AeroSheenOverlay Panel.ZIndex="90"`、零位图特效、零矩形 `CornerRadiusPill`）；内置封面主色氛围光 Hero 头（`HeroTitleText` 与 `HeroSubtitleText` 同步设置完整 `ToolTip` 便于长标题悬停阅读）、与 `SettingsDialog` 同源的双页签分段胶囊栏（`音频与文件` / `标签元数据`，多选汇总自动折叠）、行尾「复制」（`1.2s` `"已复制"` 剪贴板 `COMException` 防御反馈）与「定位」微按钮、固定底栏「复制摘要 / 在资源管理器中显示 / 关闭」，以及首帧内存无闪烁填充与窗口 `Closed` 时的 `CancellationTokenSource` / `DispatcherTimer` / `ThemeManager` 确定性清理。
  - **DI 注册与七大视图右键菜单全场景接入（`29370b7`、`eb00649`、`e8da3d6`、`bc45fda`）**：
    - `ServiceCollectionExtensions.AddDPlayerCore` 注册 `ITrackInspectorService -> TrackInspectorService` 单例。
    - 全面打通歌单（`PlaylistView`）、侧栏文件夹绑定歌单（`PlaylistsSidebarView`，`Tag="RevealFolder"` 仅单选且 `HasSourceFolder == true` 时可见）、右栏展开/折叠封面标题头（`TrackInfoView`）、音乐库专辑网格/艺术家详情/专辑详情曲目行与 Hero 卡/搜索结果（`LibraryView.InspectorMenu.cs`、`LibraryAlbumDetailView.InspectorMenu.cs`、`LibrarySearchView`），以及正在播放队列抽屉三区菜单（`PlayQueueDrawer.ContextMenu.cs` 保持 `PlayQueueDrawer.xaml.cs` `588 LOC` 零改动，补齐顶部正在播放卡与 `UpNext` 整行透明命中/多选保持/右键菜单，并内置引用计数两阶段选区收集器 `CollectSelectedIndicesWithRefBudget` 防重复引用离屏误匹配与 `!IsOpen` 快捷键守卫）。
  - **主窗口 `Alt + Enter` 四级优先级路由与 `Key.System` 解包（`9e5c116`）**：
    - `Views/MainWindow.xaml.cs`（`574 LOC <= 575`）就地将 `e.Key == Key.System ? e.SystemKey : e.Key` 解包并接入 `Key.Return => ShortcutKey.Enter` 与 `OpenTrackProperties`（裸 `Alt`、`Alt + F4`、`Alt + Space` 全部零拦截透传）；新建 `Views/MainWindow.TrackInspector.cs`（`32 LOC`）实现「队列抽屉 → 沉浸播放页 → 音乐库活跃页 → 歌单选中项 → 当前播放曲目」四级优先级检视与空态静默返回。
  - `D-player.WinUI/` 严格维持 **0 diff**。

---

## 1. 全场景入口、定位策略与快捷键契约

| 入口 / 能力 | 行为与规则 | 作用域 |
|---|---|---|
| `Alt + Enter` 快捷键 | 主窗口内按 `队列抽屉 → 沉浸播放页 → 音乐库活跃页 → 歌单选中项 → 当前播放曲目` 优先打开曲目属性弹窗（输入框聚焦、长按连发、模态/菜单阻塞时自动避让；其余 `Alt + *` 系统键透传） | `WindowShortcutResolver` / `MainWindow.TrackInspector.cs` |
| 单曲 / 多选曲目右键菜单 | 统一提供 `在资源管理器中显示` 与 `曲目属性…`（右列显示 `Alt+Enter`）：覆盖歌单、音乐库专辑详情与搜索曲目、队列抽屉（正在播放卡 / `UpNext` 插队行 / 当前播放列表行）及右栏展开/折叠头部 | 5 大曲目视图 |
| 容器级右键菜单 | 音乐库专辑卡片（专辑网格 / 艺术家详情 / 专辑详情 Hero 卡 / 搜索专辑行）支持 `在资源管理器中显示`（多碟子目录专辑自动在父专辑目录高亮各 `Disc N` 子文件夹）；侧栏文件夹绑定歌单单选时支持 `在资源管理器中显示` 打开 `SourceFolder` | `LibraryView*` / `PlaylistsSidebarView` |
| 原生 Shell 定位与防炸屏 | 使用 `SHOpenFolderAndSelectItems`（经 `ILFindLastID` 传入单级相对子 PIDL，`finally` 仅释放完整 PIDL）及 `UseShellExecute = true` 复用同目录窗口；`.cue` 同目录同时高亮 `.cue` 与整轨音频；同目录多选同窗批量高亮；跨目录多选向右键锚点收敛只开 1 窗（锚点文件已删但目录存在时打开锚点目录）；目录路径与盘符根直接打开目录；文件缺失回退打开父目录，全缺失弹 `ConfirmDialog` | `ExplorerRevealPlanner` / `WindowsExplorerLauncher` |
| 形态 A 属性检视器（`460×540`） | 单曲双页签（`音频与文件` / `标签元数据`）+ 封面主色微光 Hero 头 + 行内「复制 / 定位」（含 `.cue` 双路径、外部封面与外部 `.lrc` 独立定位）+ 底部「复制摘要」；多选（`>=2`）自动折叠页签栏展示整轨物理大小去重汇总视图 | `TrackInspectorService` / `TrackPropertiesDialog` |

---

## 2. 门禁、测试与发布核对

| 项 | 方法 / 命令 | 实测结果（2026-12-30） |
|---|---|---|
| 门禁 1（Core+WPF+Tests 构建） | `pwsh -NoProfile -File tools/verify-gates.ps1 -Full -Audio`（Gate 1） | **0 个警告 / 0 个错误**（8.49 s） |
| 门禁 2（默认测试） | `dotnet test D-player.slnf -c Debug -v q --filter "Category!=AudioDevice"` | **1215 通过 / 0 失败 / 0 跳过**（4 s 902 ms；dll 4 s 582 ms） |
| 真实音频回归 | `dotnet test D-player.slnf -c Debug -v q --filter "Category=AudioDevice"` | **9 通过 / 0 失败 / 0 跳过**（12 s 594 ms；dll 12 s 334 ms） |
| 门禁 3（WinUI 编译与零改动） | `pwsh -NoProfile -File tools/verify-gates.ps1 -Full -Audio`（Gate 3） | **0 个警告 / 0 个错误**（13.35 s）；`git diff --stat 38ac276..HEAD -- D-player.WinUI/` = **空（0 diff）** |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | **0 警告 / 0 错误**；单文件产物 `D-player.exe` = **`30,615,420 B`**（`30.62 MB` / `29.20 MiB`，较 Phase 46 `30,498,172 B` 增 **`+117,248 B`** / `+114.5 KB`）；发布目录共 4 个文件（`appsettings.json`、`D-player.Core.pdb`、`D-player.exe`、`D-player.pdb`），**0 个 `.dll` / 0 个第三方原生 DLL** |
| 零新包 / 零新抑制 | `git diff 38ac276..HEAD -- . ':!docs/'` 扫描 `<PackageReference`、`#pragma warning disable`、`<NoWarn>` | **0 / 0 / 0** |
| Core 零 WPF / WinRT / Drawing 依赖 | 扫描 `D-player.Core/**/*.cs`（排除 `obj`/`bin`） | **0 命中** |

- 全量测试口径：**1224 = 1215 默认 + 9 真实音频**。说明：Phase 46 基线为 `1147 + 9 = 1156`；**Phase 47 净增 +68 条默认测试**（逐类实测执行用例数：`ImageHeaderProbeTests` +19、`ExplorerRevealPlannerTests` +8、`TrackPropertiesSummaryFormatterTests` +9、`WindowShortcutResolverTests` +1、`TrackInspectorServiceTests` +11、`TrackPropertiesDialogContractTests` +4、`TrackInspectorPlaylistAndSidebarContractTests` +5、`TrackInspectorLibraryContractTests` +3、`TrackInspectorPlayQueueContractTests` +4、`TrackInspectorMainWindowContractTests` +4，并同步扩充 `WindowShortcutCatalogTests` 与 `SmartPlaylistEndToEndIntegrationTests` 断言）。
- Release 单文件发布目录（`bin\Release\net11.0-windows10.0.19041.0\win-x64\publish`）文件清单：
  - `D-player.exe`：`30,615,420 B`（`30.62 MB` / `29.20 MiB`）
  - `D-player.Core.pdb`：`407,112 B`
  - `D-player.pdb`：`283,824 B`
  - `appsettings.json`：`338 B`

---

## 3. 耦合审计核对

脚本：`pwsh -NoProfile -File tools/coupling-audit/Invoke-CouplingAudit.ps1`

| 指标 | Phase 46 基线 | Phase 47 实测 |
|---|---|---|
| `M2 cycles` | `0 cycles` | **`0 cycles`**（新增叶子命名空间 `DPlayer.Views.Shell` `in=1 out=1`，仅指向 `DPlayer.Models`、仅被 `DPlayer.Views.Dialogs` 单向消费；`DPlayer.Views.Dialogs` 零反向引用 `Views` / `Views.Controls`） |
| `M3 layer violations` | `0 violations` | **`0 violations`**（`DPlayer.Models` `in=20 out=0`） |
| `M4 IPlaybackService` | `25 members` | **`25 members`** |
| `M4 IPlaylistService / ISettingsPersistence / ITrackMetadataReader / ILibraryScannerService / ILibraryCache` | `2 / 2 / 2 / 3 / 2` | **`2 / 2 / 2 / 3 / 2`** |
| `M5` Core + WPF `> 600 LOC` | `0 个` | **`0 个`**（Top 9：`PlaylistsViewModel.cs` `588`、`PlayQueueDrawer.xaml.cs` `588`、`PlaylistViewModel.cs` `581`、`DesktopLyricsWindowHost.cs` `578`、`ReplayGainScanWorkerPool.cs` `575`、`MainWindow.xaml.cs` `574`、`MainViewModel.cs` `573`、`GaplessSampleProvider.cs` `565`、`LibraryRefreshScheduler.cs` `549`；Phase 47 新增最大生产 C# 文件为 `TrackInspectorService.Formatting.cs` `534`、`TrackInspectorService.Batch.cs` `471`、`TrackPropertiesDialog.xaml.cs` `443`、`ExplorerRevealModels.cs` `429`、`TrackInspectionModels.cs` `372`、`TrackInspectorService.cs` `325`、`PlayQueueDrawer.ContextMenu.cs` `297`、`WindowsExplorerLauncher.cs` `165`、`TrackPropertiesDialogLauncher.cs` `128`、`MainWindow.TrackInspector.cs` `32`） |
| `M5` 全仓 `> 600 LOC` | `1 个`（冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） | **`1 个`**（仅冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） |
| `M6` 未消费注册服务 | `none` | **`none`**（`ITrackInspectorService` 已注册于 `AddDPlayerCore` 并由 WPF 壳消费） |

---

## 4. 已知边界与明确非目标

- **适用壳范围**：仅面向 Core + WPF 主壳；`D-player.WinUI` 维持冻结零改动。
- **严格只读原则**：曲目属性检视器为 100% 只读检视，不支持编辑或写回任何音频标签、`.cue` 或 `.lrc` 文件；遵循 Phase 43 约定，不向界面展示后台播放次数或首次入库时间。
- **图像头尺寸探测范围**：Core 层 `ImageHeaderProbe` 采用纯托管二进制头解析（支持 `JPEG`、`PNG`、`WebP`、`GIF`、`BMP` 五类常见音频封面格式），不引入 `System.Drawing` 或 WPF 编解码器依赖。
- **多选与跨目录定位收敛**：批量属性汇总走零逐轨重解码快路径，物理文件总大小按底层真实路径去重统计；跨目录多选点「在资源管理器中显示」时收敛为仅定位右键锚点项以防一次弹出多个资源管理器窗口。

---

## 5. 人工验收清单（Manual Acceptance Checklist）

- [ ] **单曲深度检视与双页签切换（深/浅双主题）**：对无损 FLAC（如 96kHz/24-bit）与有损 MP3/Opus 曲目分别打开「曲目属性…」，确认 `460×540` 琉璃弹窗顶部封面氛围光与矩形规格胶囊无椭圆拉伸、两页签（`音频与文件` / `标签元数据`）切换流畅、点击行尾「复制」短暂显示 `"已复制"` 且剪贴板内容准确、点击底部「复制摘要」得到完整纯文本技术清单；切换暮紫琉璃/霜紫晴璃双主题确认全部卡片与文字高对比度无硬编码残留。
- [ ] **外部 `.cue` 虚拟分轨双路径与多选去重汇总**：对外部 `.cue` 分轨打开「曲目属性…」，确认标题标示 `CUE 虚拟分轨`、展示准确分轨起止区间与 `75 fps` 帧范围、双路径卡片分别列出 `.cue` 与底层整轨音频并支持各自独立「定位」与「复制」；框选同一整轨 `.cue` 的多首分轨打开属性，确认自动收起页签栏进入多选汇总态且物理文件大小仅计 1 份整轨大小而非重复累加。
- [ ] **全场景「在资源管理器中显示」**：依次在歌单曲目（单选、同目录多选、跨目录多选）、外部 `.cue` 分轨（验证同目录同时高亮 `.cue` 与整轨音频）、音乐库单目录与多碟 `Disc 1 / Disc 2` 专辑卡片、侧栏文件夹绑定歌单（验证普通/智能歌单不显示该项）、播放队列抽屉（正在播放卡 / `UpNext` 插队行 / 当前列表行）及右栏展开/折叠头部触发「在资源管理器中显示」，验证窗口复用与定位精准；对已移走文件的条目触发定位验证回退父目录或弹出 `ConfirmDialog` 提示。
- [ ] **`Alt + Enter` 快捷键与系统热键隔离**：在歌单、音乐库、队列抽屉、沉浸播放页及无列表选中态按 `Alt + Enter`，验证按四级优先级准确打开对应选中项或当前播放曲目属性；聚焦音乐库搜索框按 `Alt + Enter` 不误弹窗；按 `Alt + F4` / `Alt + Space` 仍保持 Windows 原生系统行为，且右键菜单右侧正确显示 `Alt+Enter` 提示。
