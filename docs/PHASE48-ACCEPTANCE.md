# Phase 48 验收记录（歌单按需搜索过滤、跨页面一键定位当前曲与音乐库三页多维排序 · Core + WPF，2026-12-30）

- **日期**：2026-12-30
- **分支**：`feat/phase48-filter-locate-sort`（基线 `master` @ `e229efb`，实现与合流提交 `4251c00` → `HEAD`）
- **范围（Tasks 1–6，共计 44 个代码/测试/资源文件变更，+5361 / -142 行）**：
  - **纯托管过滤/排序核心模型、配置字段、快捷键分流与脉冲高亮基础（`4251c00`）**：
    - `D-player.Core/Models/PlaylistFilterModels.cs`（`115 LOC`，零 `Services`/`ViewModels` 依赖）新增不可变投影快照 `PlaylistFilterSnapshot`（维护严格递增 `DisplayToQueueIndices` 与 $O(\log N)$ `Array.BinarySearch` 双向下标映射，精确支持普通歌单内重复 `Track` 实例）与纯函数 `PlaylistFilterMatcher`（`OrdinalIgnoreCase` 字面匹配 `Title`/`Artist`/`Album` 及 `ShouldUseInlineFilter` 宽窄阈值公式 `InlineFilterBoxWidth = 210.0` + `InlineFilterToolbarSafetyGap = 12.0`）。
    - `D-player.Core/Models/LibrarySortModels.cs`（`170 LOC`，零 `Services`/`ViewModels` 依赖）新增三页排序枚举 `LibraryArtistSortBy` / `LibraryAlbumSortBy` / `LibraryArtistDetailSortBy`、`LibrarySortOption<T>` 与同源元数据目录 `LibrarySortCatalog`（中文名称、持久化键、大小写不敏感安全归一化回落、首次选中默认方向与方向说明 `ToolTip`）。
    - `D-player.Core/Configuration/AppSettings.cs`（`178 LOC`）追加 6 项向后兼容持久化字段：`LibraryArtistSortBy`（`"Name"`）、`LibraryArtistSortAscending`（`true`）、`LibraryAlbumSortBy`（`"Title"`）、`LibraryAlbumSortAscending`（`true`）、`LibraryArtistDetailSortBy`（`"Title"`）、`LibraryArtistDetailSortAscending`（`true`）。
    - `D-player.Core/ViewModels/PlayerViewModel.cs`（`423 LOC`）扩展 `HasCurrentTrack` 派生属性及 `[NotifyPropertyChangedFor]` 通知链。
    - `D-player.Core/Models/WindowShortcutAction.cs`（`262 LOC`）新增 `ShortcutKey.J`、尾部可选 `ShortcutFocusContext.IsPlaylistFilterExpanded = false` 与 3 个语义动作（`FocusPlaylistFilter`、`ClearOrClosePlaylistFilter`、`LocateCurrentTrack`）：`Ctrl + F` 在音乐库与歌单页自动分流、`Ctrl + J` 全场景触发跨页定位、`Esc` 严格遵循 `队列抽屉 > 沉浸播放页 > 歌单过滤框` 三层优先，并 1:1 同步至 `WindowShortcutCatalog`。
    - `Themes/Icons.xaml` 新增 4 枚 24×24 Feather/Lucide 描边图标（`Icon.LocateTrack`、`Icon.Sort`、`Icon.ArrowUp`、`Icon.ArrowDown`，全集由 `46` 增至 `50` 项资源键）。
    - `Views/Controls/LocateHighlightAnimator.cs`（`222 LOC`）实现纯 WPF 属性脉冲动画（零位图 `Effect`，`ConditionalWeakTable` 防重入状态漂移、`1.1s` 双脉冲后 `ClearValue` 完整归还样式/触发器控制权）与虚拟化容器生成后的安全滚动居中（含按项定位 `ScrollAndPulseListBoxItem` 与按下标定位 `ScrollAndPulseListBoxIndex`，后者基于 `SelectedIndex`、`BringIndexIntoViewPublic` 与 `ContainerFromIndex` 避免重复 `Track` 值相等错位）；`Views/Controls/PlayQueueDrawer.xaml` 为 Row 1 正在播放卡补充 `x:Name="NowPlayingCardBorder"`（将 `BorderBrush` 迁入 `<Border.Style>` 以配合 `ClearValue` 干净复原），`Views/Controls/PlayQueueDrawer.Locate.cs`（`7 LOC`）暴露 `FlashNowPlayingCard()` 且保持 `PlayQueueDrawer.xaml.cs` `588 LOC` 零改动。
  - **歌单按需搜索过滤投影与 WPF `A1 + A2` 宽窄窗自适应栏（`b313a00` + `744a82d`）**：
    - `D-player.Core/ViewModels/PlaylistViewModel.Filter.cs`（`123 LOC`）+ `PlaylistViewModel.cs`（`583 LOC`，仅 +2 行投影挂钩）：底层真实播放队列 `Queue` 与 `queue.json` 保持原样不动，暴露只读 `DisplayTracks`、`FilterQuery`、`IsFilterBoxExpanded`、`IsFilterActive`、`FilterMatchSummaryText`、与智能歌单空态互斥的 `ShowFilterEmptyState`/`FilterEmptyStateText`、双向索引映射 `MapDisplayIndexToQueueIndex`/`MapQueueIndexToDisplayIndex`、两段式 `ClearOrCollapseFilter()` 与一步式 `ClearAndCollapseFilter()`。
    - `Views/Controls/PlaylistView.xaml` + `.xaml.cs`（`487 LOC`）+ `.FilterAndLocate.cs`（`345 LOC`）+ `.ContextMenu.cs`（`147 LOC`）+ `.DragDrop.cs`（`334 LOC`）：默认工具栏右侧仅显 `28×28` `ToggleFilterButton`，点击或按 `Ctrl + F` 时按 `ToolbarGrid.ActualWidth` 无振荡判定——宽窗原地向左平滑伸出 `210×28` 内联玻璃过滤胶囊（`A1`，不挤缩左侧按钮、零纵向跳动），窄窗则在工具栏下方滑出 `34 DIP` 通栏过滤条（`A2`，工具栏 `🔍` 染强调色一键重置收起），窗口拉宽/拉窄跨阈值时无缝保留过滤文本、焦点与 `CaretIndex`，稳态重复刷新不打断在途 `150ms` 动画，过滤框内拦截 `Esc` 长按重复触发（`e.IsRepeat`）；列表绑定 `DisplayTracks`，双击起播、`▶` 标记、行尾 `×` / `Delete` 移除、两遍引用计数多选菜单均精确映射真实队列下标，过滤生效时挂起内部拖拽重排而放行外部文件拖入，并提供基于下标定位的 `ScrollAndFlashQueueTrack(int)`。
  - **音乐库三页多维排序、`RecentlyAdded` 聚合与 WPF `C1` 控件（`b850f79` + `894e222`）**：
    - `D-player.Core/ViewModels/LibrarySorter.cs`（`227 LOC`，`namespace DPlayer.ViewModels`）实现艺术家（名称 / 专辑数 / 曲目数）、专辑（专辑名称 / 艺术家 / 发行年份 / 最近添加）与艺术家详情专辑区（专辑名称 / 发行年份 / 最近添加）确定性排序，严格保证 `IsUnknown`、无有效年份（`Year is null or <= 0`）与无 `FirstSeenUtc` 记录在升/降序下恒定置底。
    - `D-player.Core/ViewModels/LibraryViewModel.Sorting.cs`（`297 LOC`）+ `LibraryViewModel.cs`（`454 LOC`）：末尾追加可选参数 `IPlayHistoryService? playHistoryService = null`（零破坏现有测试与冻结 WinUI 构造签名，DI 自动注入），冷启动在 `_index.InitializeFromCacheAsync()` 前先水合 6 项排序偏好并幂等等待 `EnsureInitializedAsync()`（附按页用户脏标记防止水合快照回写用户在首帧前手动选择的排序），监听 `HistoryChanged` 实时重排并在 `CleanupAsync` 确定性退订；暴露 `SelectedArtistAlbums` 并使艺术家详情页「播放全部」按当前展示的专辑排序顺序展平去重起播。
    - `Views/Controls/LibraryView.xaml` + `LibraryView.Sorting.cs`（`85 LOC`）+ `LibraryAlbumDetailView.Locate.cs`（`16 LOC`，保持 `LibraryAlbumDetailView.xaml.cs` `478 LOC <= 490` 零改动）：在顶层「艺术家 / 专辑」页右上角及「艺术家详情」页「播放全部」同行右侧布置统一 `C1` 紧凑玻璃下拉排序胶囊 + 独立 `28×28` 升降序切换按钮，并暴露 `ScrollAndFlashAlbumTrack(int)` 兼容多碟 `Disc N` 分组定位。
  - **跨页面定位核心规划、底栏 `B1` / 右栏入口与主窗快捷键桥接（`677e4ca`、`d6f5ce0`、`b2053e0`）**：
    - `D-player.Core/ViewModels/CurrentTrackLocateModels.cs`（`158 LOC`）+ `MainViewModel.Locate.cs`（`91 LOC`，`MainViewModel.cs` `575 LOC`）：纯函数 `CurrentTrackLocatePlanner` 完整覆盖无曲目静默、可见歌单（自动切回并仅在过滤词遮挡当前曲时清空过滤）、音乐库隐藏队列（主路径专辑键+全表归一化兜底定位多碟详情页，删库时回退开队列抽屉）与 `UpNext` 三层回落（音乐库专辑 → 活跃可见歌单 → 队列抽屉顶部卡片）。
    - `Views/Controls/PlayerBar.xaml` + `.xaml.cs`（`262 LOC`）+ `.Layout.cs`（`93 LOC`）：在左下角新增第 3 枚 `32×32` 全局定位按钮 `LocateCurrentTrackButton`（宽窗 `Margin="76,0,0,0"`，窄窗 `Margin="68,0,0,0"`，`MinWidth=600px` 净余量 `61px` 零重叠，`IsEnabled="{Binding HasCurrentTrack}"`）；`Views/Controls/TrackInfoView.xaml` + `.xaml.cs`（`177 LOC`）在曲目头部右键菜单顶部新增「定位当前播放曲目 (`Ctrl+J`)」。
    - `Views/MainWindow.xaml.cs`（由 `574` 精简至 **`549 LOC <= 575`**）+ `Views/MainWindow.Locate.cs`（`60 LOC`）：接入 `IsPlaylistFilterExpanded`、`Key.J`、`FocusPlaylistFilter`、`ClearOrClosePlaylistFilter`、`LocateCurrentTrack` 与 `DispatcherPriority.Loaded` 双重 `_isClosing` 守卫及三分支目标上下文防陈旧校验的定位视觉派发。
  - `D-player.WinUI/` 严格维持 **0 diff**。

---

## 1. 全场景交互与快捷键契约

| 能力 / 入口 | 行为与规则 | 作用域 |
|---|---|---|
| 歌单按需过滤（`Ctrl + F` / 工具栏 `🔍`） | 默认收起为 `28×28` 图标按钮；宽窗原地向左延伸 `210×28` 内联玻璃框（不挤缩左侧操作按钮），窄窗滑出下方 `34 DIP` 通栏过滤条，拉窗跨阈值无损迁移焦点与光标；纯视图投影不改底层 `Queue` 与 `queue.json`，重复曲目双击/删除/多选精确映射真实下标，过滤中禁内部拖拽重排、放行外部文件拖入 | `PlaylistFilterMatcher` / `PlaylistViewModel.Filter.cs` / `PlaylistView.FilterAndLocate.cs` |
| 两段式清空收起（`Esc` / `×`）与窄窗一键重置 | 有过滤词时按 `Esc` 或点 `×` 先清空文字留焦便于重搜，空框再按 `Esc` / `×` 收起回图标；窄窗模式下再次点击高亮 `🔍` 按钮一步清空并收起；`Esc` 严格按 `队列抽屉 > 沉浸播放页 > 歌单过滤框` 分层响应 | `WindowShortcutResolver` / `PlaylistViewModel.Filter.cs` / `MainWindow.xaml.cs` |
| 跨页面定位当前曲（`Ctrl + J` / 底栏左下角第 3 钮 / 右栏右键首项） | 自动收起沉浸页/队列抽屉并按来源归位：歌单源切回对应歌单（仅遮挡当前曲时清过滤）；音乐库源切到对应专辑详情页（兼容多碟 `Disc N` 分组）；`UpNext` 按「音乐库专辑 → 活跃歌单 → 队列抽屉顶部卡片」三层回落；虚拟化列表生成容器后滚动入视口并播放 `1.1s` 双脉冲高亮 | `CurrentTrackLocatePlanner` / `MainViewModel.Locate.cs` / `LocateHighlightAnimator` / `MainWindow.Locate.cs` |
| 音乐库三页排序（`C1` 紧凑下拉 + 升降序钮） | 艺术家页（名称/专辑数/曲目数）、专辑页（名称/艺术家/发行年份/最近添加）、艺术家详情页（名称/发行年份/最近添加）三页独立切换并落盘 `settings.json`；`IsUnknown`、无年份与无 `FirstSeenUtc` 无论升降序恒定置底；艺术家详情页「播放全部」遵循当前专辑排序顺序 | `LibrarySortCatalog` / `LibrarySorter` / `LibraryViewModel.Sorting.cs` / `LibraryView.Sorting.cs` |

---

## 2. 门禁、测试与发布核对

| 项 | 方法 / 命令 | 实测结果（2026-12-30） |
|---|---|---|
| 门禁 1（Core+WPF+Tests 构建） | `pwsh -NoProfile -File tools/verify-gates.ps1 -Full -Audio`（Gate 1） | **0 个警告 / 0 个错误**（2.98 s） |
| 门禁 2（默认测试） | `dotnet test D-player.slnf -c Debug -v q --filter "Category!=AudioDevice"` | **1307 通过 / 0 失败 / 0 跳过**（4 s 612 ms；dll 4 s 340 ms） |
| 真实音频回归 | `dotnet test D-player.slnf -c Debug -v q --filter "Category=AudioDevice"` | **9 通过 / 0 失败 / 0 跳过**（12 s 412 ms；dll 12 s 170 ms） |
| 门禁 3（WinUI 编译与零改动） | `pwsh -NoProfile -File tools/verify-gates.ps1 -Full -Audio`（Gate 3） | **0 个警告 / 0 个错误**（12.35 s）；`git diff --stat e229efb..HEAD -- D-player.WinUI/` = **空（0 diff）** |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | **0 警告 / 0 错误**；单文件产物 `D-player.exe` = **`30,680,956 B`**（`30.68 MB` / `29.26 MiB`，较 Phase 47 `30,615,420 B` 增 **`+65,536 B`** / `+64.0 KB`）；发布目录共 4 个文件（`appsettings.json`、`D-player.Core.pdb`、`D-player.exe`、`D-player.pdb`），**0 个 `.dll` / 0 个第三方原生 DLL** |
| 零新包 / 零新抑制 | `git diff e229efb..HEAD -- . ':!docs/'` 扫描 `<PackageReference`、`#pragma warning disable`、`<NoWarn>` | **0 / 0 / 0** |
| Core 零 WPF / WinRT 依赖 | 扫描 `D-player.Core/**/*.cs` | **0 命中** |

- 全量测试口径：**1316 = 1307 默认 + 9 真实音频**。说明：Phase 47 基线为 `1215 + 9 = 1224`；**Phase 48 净增 +92 条默认测试**（逐类实测用例增量：`PlaylistFilterModelsTests` +20、`LibrarySortCatalogTests` +21、`WindowShortcutResolverTests` +4、`PlaylistViewModelFilterTests` +10、`PlaylistFilterContractTests` +9、`LibraryViewModelSortingTests` +10、`LibrarySortingContractTests` +3、`CurrentTrackLocateTests` +9、`LocateEntrypointsContractTests` +3、`Phase48MainWindowContractTests` +3，并同步更新 `WindowShortcutCatalogTests` 与 `TrackInspectorPlaylistAndSidebarContractTests`）。
- Release 单文件发布目录（`bin\Release\net11.0-windows10.0.19041.0\win-x64\publish`）文件清单：
  - `D-player.exe`：`30,680,956 B`（`30.68 MB` / `29.26 MiB`）
  - `D-player.Core.pdb`：`418,428 B`
  - `D-player.pdb`：`292,408 B`
  - `appsettings.json`：`338 B`

---

## 3. 耦合审计核对

脚本：`pwsh -NoProfile -File tools/coupling-audit/Invoke-CouplingAudit.ps1`

| 指标 | Phase 47 基线 | Phase 48 实测 |
|---|---|---|
| `M2 cycles` | `0 cycles` | **`0 cycles`** |
| `M3 layer violations` | `0 violations` | **`0 violations`**（`DPlayer.Models` `in=20 out=0`；`LibrarySorter` 与 `CurrentTrackLocateModels` 严格归属 `DPlayer.ViewModels`） |
| `M4 IPlaybackService` | `25 members` | **`25 members`** |
| `M4 IPlaylistService / ISettingsPersistence / ITrackMetadataReader / ILibraryScannerService / ILibraryCache` | `2 / 2 / 2 / 3 / 2` | **`2 / 2 / 2 / 3 / 2`** |
| `M5` Core + WPF `> 600 LOC` | `0 个` | **`0 个`**（Top 9：`PlaylistsViewModel.cs` `588`、`PlayQueueDrawer.xaml.cs` `588`、`PlaylistViewModel.cs` `583`、`DesktopLyricsWindowHost.cs` `578`、`ReplayGainScanWorkerPool.cs` `575`、`MainViewModel.cs` `575`、`GaplessSampleProvider.cs` `565`、`LibraryRefreshScheduler.cs` `549`、`MainWindow.xaml.cs` `549`；Phase 48 新增最大生产 C# 文件：`PlaylistView.FilterAndLocate.cs` `345`、`LibraryViewModel.Sorting.cs` `297`、`LibrarySorter.cs` `227`、`LocateHighlightAnimator.cs` `222`、`LibrarySortModels.cs` `170`、`CurrentTrackLocateModels.cs` `158`、`PlaylistViewModel.Filter.cs` `123`、`PlaylistFilterModels.cs` `115`、`MainViewModel.Locate.cs` `91`、`LibraryView.Sorting.cs` `85`、`MainWindow.Locate.cs` `60`、`LibraryAlbumDetailView.Locate.cs` `16`、`PlayQueueDrawer.Locate.cs` `7`） |
| `M5` 全仓 `> 600 LOC` | `1 个`（冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） | **`1 个`**（仅冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） |
| `M6` 未消费注册服务 | `none` | **`none`** |

---

## 4. 已知边界与明确非目标

- **适用壳范围**：仅面向 Core + WPF 主壳；`D-player.WinUI` 维持冻结零改动。
- **歌单过滤边界**：内存 `OrdinalIgnoreCase` 字面子串匹配 `Title`/`Artist`/`Album`（不做拼音/罗马字/正则/分词）；过滤词与展开态为会话内存态，不写入 `queue.json`；过滤生效期间挂起列表内部拖拽重排，外部文件拖入照常可用。
- **音乐库排序边界**：仅作用于「艺术家列表」「专辑网格」与「艺术家详情页专辑区」（专辑详情页曲目始终遵循 `Disc N` + `TrackNumber` 原序）；「最近添加」聚合 `play-history.json` 中各曲目最大 `FirstSeenUtc`，无记录专辑与无年份/未知项在正倒序下均恒定置底。
- **快捷键范围**：`Ctrl + F`、`Ctrl + J` 与 `Esc` 均为主窗口内快捷键，不注册系统级全局 `RegisterHotKey`。

---

## 5. 人工验收清单（Manual Acceptance Checklist）

- [ ] **歌单 `A1 + A2` 宽窄窗自适应过滤**：在普通歌单与智能歌单宽窗下点击工具栏右侧 `🔍` 或按 `Ctrl + F`，确认原地向左平滑延伸出 `210px` 玻璃过滤框且左侧操作按钮不被挤缩、列表零纵向跳动；实时拖拽缩小窗口越过阈值，确认过滤框平滑切换至工具栏下方通栏条且保留输入内容、焦点与光标，再拉宽后平滑切回内联态；验证 `Esc` / `×` 两段式清空→收起、窄窗点高亮 `🔍` 一步收起、过滤态双击播放按原歌单续播、行尾 `×` 删除精准定位及表头排序实时同步。
- [ ] **跨页面「定位当前曲」（`B1` 按钮 / `Ctrl + J` / 右栏右键菜单）**：
  - 歌单播放中切到另一个歌单或音乐库搜索页，对原歌单输入会遮挡当前曲的过滤词，按 `Ctrl + J` 或点底栏左下角第 3 枚准星按钮，确认自动切回原歌单、清空遮挡过滤词、滚动定位并播放 2 次紫色边框脉冲高亮；
  - 从音乐库多碟专辑（`Disc 2` 某曲）起播后切到歌单视图或打开沉浸播放页，按 `Ctrl + J` 确认自动关闭沉浸页、切到音乐库该专辑详情页并精准滚动高亮 `Disc 2` 对应行；
  - 临时插队（`UpNext`）库内曲目与库外散曲，验证分别定位至音乐库专辑详情页与队列抽屉顶部「正在播放」卡片闪烁；验证无曲目播放时底栏定位按钮置灰禁用，且 `600px` 最窄窗口下底栏按钮零重叠。
- [ ] **音乐库三页多维排序与重启持久化**：在「艺术家」「专辑」「艺术家详情」三页分别通过 `C1` 紧凑下拉菜单与右侧 `↑/↓` 按钮切换各排序维度（含发行年份、最近添加、专辑数、曲目数），确认无年份/无入库记录与「未知」项无论正倒序均稳居末尾；在艺术家详情页按发行年份排序后点「播放全部」，确认起播顺序与界面展示顺序一致；关闭重启 D-player，确认三页排序偏好完整恢复，深/浅双主题下下拉菜单与脉冲高亮均清晰可读。
