# D-player Phase 48 设计规格：歌单按需搜索过滤、跨页面一键定位当前曲与音乐库三页多维排序

- **日期**：2026-12-30
- **阶段**：Phase 48（Core + WPF 主壳）
- **状态**：待用户审阅确认
- **交互原型参考**：`phase48-search-locate-sort-drafts.html`

---

## 1. 背景与目标（Intent & Why）

经过前 47 个阶段的迭代，D-player 已具备多命名歌单、文件夹绑定歌单、6 类智能歌单、多根目录四级钻取音乐库以及后台 `play-history.json` 首次入库时间追踪能力。但在管理数百至上万首本地曲目时，日常高频找歌与浏览仍存在三处明显断点：

1. **大歌单内缺少即时检索能力**：音乐库已有 `Ctrl + F` 全局搜索，但歌单视图（尤其是大型文件夹歌单或「整个媒体库」智能歌单）无法原地按关键词筛选曲目。
2. **双指针与跨视图架构下缺少一键归位**：「正在浏览的页面（`ViewedPlaylist` 或音乐库各子页）」与「正在播放的音频源（`CurrentPlaylist`、隐藏库队列 `LibraryPlayback` 或临时插队 `UpNext`）」解耦后，用户切走浏览其他内容时，缺少一键跳回当前正在播放曲目所在行的方式。
3. **音乐库排序维度单一**：音乐库的「艺术家列表」「专辑网格」与「艺术家详情页专辑网格」此前固定按名称字母升序排列，无法按发行年份、专辑/曲目数量或最近入库时间纵览曲库。

本阶段在 **不触碰原始音频文件、不改动底层真实播放队列结构、保持 `D-player.Core` 100% WPF-free 且 `D-player.WinUI` 0 diff** 的前提下，一次性打通上述三项高频浏览与检索体验。

---

## 2. 目标、非目标与反目标（Goals, Non-Goals & Anti-Goals）

### 2.1 目标（Goals）
1. **歌单按需搜索过滤（`A1 + A2` 宽窄窗自适应）**：
   - 默认在歌单工具栏右侧仅展示 `28×28 DIP` 搜索图标按钮，点击或在歌单页按 `Ctrl + F` 展开过滤输入框；
   - **宽窗口**下直接在工具栏右侧向左延伸出内联玻璃输入框（零纵向高度跳动，且绝不把左侧完整文字按钮挤缩为纯图标）；**窄窗口**下自动切换为工具栏下方滑出的通栏玻璃过滤条，缩放窗口跨阈值时无缝保留过滤文本、键盘焦点与光标位置；
   - 纯视图投影过滤（大小写不敏感字面匹配 `Title` / `Artist` / `Album`），绝不篡改底层 `Queue` 与 `queue.json`；过滤态下双击起播、删除、`▶` 播放指示、表头排序、多选框选与右键菜单均精确映射回真实队列下标（含重复曲目场景）。
2. **跨页面一键定位当前曲（`B1` 底栏左下角全局入口 + `Ctrl + J` + 右栏右键菜单）**：
   - 在底栏左下角（`NowPlayingButton` 与 `DesktopLyricsButton` 右侧）常驻第 3 枚 `32×32 DIP` 定位按钮，配合全局窗口快捷键 `Ctrl + J` 与右栏曲目头部右键菜单首项，随时跨页面跳回当前播放曲目所在上下文；
   - 自动识别歌单源、音乐库专辑源（含多碟 `Disc N` 分组详情页）与临时插队源（`UpNext`），必要时自动解除遮挡当前曲的歌单过滤词、关闭上层抽屉/沉浸页，滚动目标行进入视口并播放柔和边框脉冲高亮。
3. **音乐库三页多维排序与持久化（`C1` 紧凑玻璃下拉胶囊 + 独立升降序按钮）**：
   - 同时支持 **艺术家列表页**（艺术家名称 / 专辑数量 / 曲目数量）、**专辑网格页**（专辑名称 / 艺术家 / 发行年份 / 最近添加）和 **艺术家详情页专辑区**（专辑名称 / 发行年份 / 最近添加）三处独立排序与正倒序翻转；
   - 「最近添加」直接复用 Phase 43 `IPlayHistoryService` 的曲目 `FirstSeenUtc` 聚合时间；艺术家详情页「播放全部」遵循当前界面展示的专辑排序顺序；三页排序偏好持久化至 `settings.json`。

### 2.2 非目标（Non-Goals）
- 不做拼音首字母、罗马音、正则表达式或模糊容错分词匹配（与 `LibrarySearch` 保持一致的内存 `OrdinalIgnoreCase` 字面子串匹配）。
- 不将歌单的临时过滤词 `FilterQuery` 持久化到 `queue.json` 或 `settings.json`（重启后默认全量展示）。
- 不对「音乐库 → 专辑详情页」内部的曲目列表增加排序控件（专辑详情页严格遵循 `Disc N` + `TrackNumber` 专辑原始曲序）。
- 不注册系统级全局 `RegisterHotKey`（`Ctrl + F` / `Ctrl + J` / `Esc` 均为主窗口内快捷键）。

### 2.3 反目标（Anti-Goals）
- **严禁把过滤结果写回 `PlaylistViewModel.Queue`**：任何过滤操作都不得导致未命中曲目从 `queue.json` 丢失、不得打断当前播放与 Gapless 无缝预装，也不得改变 `CurrentIndex` 的真实语义。
- **严禁在按年份/入库时间升序排列时让缺失值霸占首屏**：`IsUnknown`（未知艺术家/未知专辑）、无有效年份（`Year is null or <= 0`）或无 `FirstSeenUtc` 记录的条目，无论升序或降序均必须固定排在有效条目末尾。
- **严禁宽窗展开内联过滤框时造成工具栏振荡死循环**：宽窄模式判定必须基于整个 `ToolbarGrid.ActualWidth` 与静态展开需求宽度，不得读取受展开状态反向影响的容器动态剩余宽度。

---

## 3. 硬性架构约束与行数预算（Constraints）

1. **工程边界**：
   - `D-player.Core` 与 `Tests` 维持 `net11.0-windows`，100% **WPF-free & WinRT-free**。
   - `D-player.WinUI/` 严格 **`0 diff`**，通过 `verify-gates.ps1 -Full` 门禁 3 编译（`0W / 0E`）。
2. **接口与耦合审计门禁（`Invoke-CouplingAudit.ps1`）**：
   - `M2 = 0`（零命名空间环路）、`M3 = 0`（零层违规）、`M6 = none`。
   - `M4` 六大核心接口成员数保持不变：`IPlaybackService = 25`，其余 5 个受审接口维持 `2 / 2 / 2 / 3 / 2`。
   - `M5` `D-player.Core` + WPF 主壳所有 `.cs` 文件严格 **`<= 600 LOC`**（`> 600 LOC` 计数维持 `0`）。
3. **高水位文件分部拆分约束**：
   - `Views/MainWindow.xaml.cs`（当前 `574 LOC`，既有契约测试硬上限 **`<= 575 LOC`**）：保持 `<= 575 LOC`，保留 `TrackInspectorMainWindowContractTests` 依赖的方法顺序签名，跨页定位 UI 协调放入新分部 `Views/MainWindow.Locate.cs`。
   - `D-player.Core/ViewModels/PlaylistViewModel.cs`（当前 `581 LOC`）：主文件仅挂接 1~2 行投影同步钩子（保持 `< 595 LOC`），过滤状态与映射逻辑全部放入 `PlaylistViewModel.Filter.cs` 与纯模型 `PlaylistFilterModels.cs`。
   - `D-player.Core/ViewModels/PlaylistsViewModel.cs`（当前 `588 LOC`）：主文件零膨胀；如需辅助方法一律放入新分部文件。
   - `D-player.Core/ViewModels/MainViewModel.cs`（当前 `573 LOC`）：跨页定位门面全部放入 `MainViewModel.Locate.cs`。
   - `Views/Controls/PlaylistView.xaml.cs`（当前 `472 LOC`）：过滤栏宽窄切换与定位脉冲动画放入 `PlaylistView.FilterAndLocate.cs`。
   - `Views/Controls/LibraryAlbumDetailView.xaml.cs`（当前 `478 LOC`，既有契约上限 **`<= 490 LOC`**）：详情页滚动定位与脉冲动画全部放入 `LibraryAlbumDetailView.Locate.cs`。
   - `Views/Controls/PlayQueueDrawer.xaml.cs`（当前 `588 LOC`，既有契约上限 **`<= 588 LOC`** 零行余量）：保持主文件 0 行改动，插队回退定位时的顶部卡片脉冲入口放入新分部 `PlayQueueDrawer.Locate.cs`。
   - **命名空间分层（防 `M3` 耦合违规）**：`LibraryArtist` / `LibraryAlbum` / `PlaylistViewModel` 均位于 `namespace DPlayer.ViewModels`，而耦合审计严禁 `DPlayer.Models -> DPlayer.ViewModels`；因此 `D-player.Core/Models/LibrarySortModels.cs`（`DPlayer.Models`）仅声明纯枚举与排序目录元数据，涉及 `LibraryAlbum` / `LibraryArtist` / `PlaylistViewModel` 的 `LibrarySorter` 与 `CurrentTrackLocateModels` 统一置于 `D-player.Core/ViewModels/`（`namespace DPlayer.ViewModels`）。
4. **依赖与构建洁净度**：
   - 零新增 NuGet 包、零第三方原生 DLL、零 `#pragma warning disable` / `<NoWarn>`、零 WPF 位图 `Effect`（`BlurEffect` / `DropShadowEffect`）；`DarkTwilight.xaml` 与 `LightFrost.xaml` 双主题键严格镜像且运行时全走 `DynamicResource`。

---

## 4. 技术方案选型（Approaches）

### 路线一：Core 层纯托管过滤投影、跨页定位规划与三页排序 + 壳侧自适应呈现（已选定）
- **做法**：
  - 在 `D-player.Core` 中实现 `PlaylistFilterProjection`（维护只读 `DisplayTracks` 与 `Display <-> Queue` 双向精确索引映射，不动底层 `Queue`）、`CurrentTrackLocatePlanner`（纯函数决策歌单 / 音乐库专辑详情 / 队列抽屉归位目标）与 `LibrarySorter`（纯函数三页确定性排序 + `AppSettings` 6 字段持久化 + `IPlayHistoryService` 可选尾参注入）；
  - WPF 壳侧仅负责 `A1 + A2` 工具栏宽度阈值切换与焦点迁移、`ListBox.ScrollIntoView` + 虚拟化容器生成后脉冲高亮动画以及 `C1` 玻璃下拉菜单绑定。
- **权衡与选定原因**：所有核心边界（重复曲目过滤后双击/删除、遮挡过滤词自动解除、缺失年份/未知项置底、艺术家详情页按当前排序播放全部）均可在 Core 单元测试中 100% 确定性验证，且直接复用 `BatchObservableCollection.ReplaceAll` 与 `VirtualizingTilePanel`，万首曲目过滤/重排耗时 `< 1 ms`。

### 路线二：WPF `ICollectionView` 壳侧过滤与即时排序（已放弃）
- **做法**：Core 层不新增投影与排序逻辑，在 WPF 各 `.xaml.cs` 中通过 `CollectionViewSource` 的 `Filter` 与 `CustomSort` 处理过滤和排序，在 `MainWindow` code-behind 串联定位跳转。
- **放弃原因**：真实播放下标换算、艺术家详情「播放全部」顺序同步与遮挡消解会散落在 UI code-behind 中难以单测，且 `ListCollectionView.CustomSort` 叠加自定义 `VirtualizingTilePanel` 更容易引发虚拟化容器复用闪烁。

---

## 5. 详细设计（Detailed Design）

### 5.1 模块一：歌单按需搜索过滤（Core 投影 + WPF `A1 + A2` 自适应）

#### 5.1.1 Core 层模型与 `PlaylistViewModel.Filter.cs`
新增 `D-player.Core/Models/PlaylistFilterModels.cs` 与 `D-player.Core/ViewModels/PlaylistViewModel.Filter.cs`：

- **匹配规则（`PlaylistFilterMatcher`）**：
  - 将 `FilterQuery` 做 `.Trim()`；若结果为空串，视为**未激活过滤**（`IsFilterActive == false`）。
  - 若非空（`IsFilterActive == true`），按底层 `Queue` 原始顺序逐首判定：`Track.Title`、`Track.Artist`、`Track.Album` 任一非空字符串包含该查询子串（`StringComparison.OrdinalIgnoreCase`）即命中。
  - 纯内存同步执行，不做异步防抖延迟，保证输入零延迟与测试同步确定性。（*架构师拍板：内存万首字面扫描 `< 1 ms`，同步更新体验远优于异步定时器*）。
- **投影与双向索引映射（`PlaylistFilterProjection`）**：
  - `PlaylistViewModel` 暴露 `ObservableCollection<Track> DisplayTracks`（底层为 `BatchObservableCollection<Track>`）。
  - 内部维护 `int[] _displayToQueueIndices`：
    - `int MapDisplayIndexToQueueIndex(int displayIndex)`：越界返回 `-1`；未过滤时直接返回 `displayIndex`，过滤态下返回 `_displayToQueueIndices[displayIndex]`。
    - `int MapQueueIndexToDisplayIndex(int queueIndex)`：越界返回 `-1`；未过滤时直接返回 `queueIndex`，过滤态下通过 `Array.BinarySearch(_displayToQueueIndices, queueIndex)` 查找（`_displayToQueueIndices` 严格单调递增），被过滤词隐藏时返回 `-1`。
  - 同步时机：`PlaylistViewModel` 构造初始化后、每次 `Queue.CollectionChanged`（含单曲增删、批量 `ReplaceAll`、`AddRange`、表头 `SortBy`、文件夹重扫、智能歌单刷新）以及 `FilterQuery` 变更时，自动调用 `RebuildFilterProjection()` 单次刷新 `DisplayTracks`。
- **展开/收起会话状态（用户选定 + 默认细节拍板）**：
  - `string FilterQuery`（默认 `""`，会话态，不写入 `Playlist` record / `queue.json`）。
  - `bool IsFilterBoxExpanded`（默认 `false`，每个 `PlaylistViewModel` 实例独立保存在内存中，切换查看其他歌单再切回时保留原歌单的展开/过滤状态）：
    - 当 `FilterQuery` 变为非空白字符串时，自动强制 `IsFilterBoxExpanded = true`；
    - 当 `IsFilterActive == true` 时，不允许仅收起输入框而保留隐藏过滤词——若用户调用 `CollapseOrResetFilterFromToggleButton()`（如在窄窗模式下再次点击工具栏高亮的 `🔍` 按钮），则**一步清空 `FilterQuery` 并收起 `IsFilterBoxExpanded = false`**；
    - 输入框右侧内嵌 `×` 按钮与 `Esc` 键采用符合桌面搜索直觉的**两段式动作** `ClearOrCollapseFilter()`（*架构师拍板*）：
      1. 若 `FilterQuery.Length > 0`：清空 `FilterQuery = string.Empty`，保持输入框展开与焦点，便于立即输入新词；
      2. 若 `FilterQuery.Length == 0`：收起 `IsFilterBoxExpanded = false`。
- **计数与空态属性**：
  - `string FilterMatchSummaryText`：`IsFilterActive` 为 `true` 时返回 `$"{DisplayTracks.Count} / {Queue.Count}"`，否则返回 `string.Empty`。
  - `bool ShowFilterEmptyState`：`IsFilterActive && Queue.Count > 0 && DisplayTracks.Count == 0`。
  - `string FilterEmptyStateText`：`ShowFilterEmptyState` 为 `true` 时返回 `$"没有匹配「{FilterQuery.Trim()}」的曲目"`，否则 `string.Empty`（与智能歌单无曲目 `ShowSmartEmptyState` 严格互斥，互不重叠）。

#### 5.1.2 WPF `PlaylistView` 的 `A1 + A2` 宽窄窗自适应与真实索引接线
- **列表绑定与交互修正**：
  - `QueueList.ItemsSource` 绑定 `{Binding DisplayTracks}`。
  - `RefreshCurrentIndicator()`：计算 `int displayCurrent = _vm.MapQueueIndexToDisplayIndex(_vm.CurrentIndex)`，仅当 `_vm.IsCurrentTrackHighlighted && i == displayCurrent` 时显示行首紫色 `▶` 与 `Tag="Playing"`。
  - `QueueList_MouseDoubleClick`：取容器下标 `displayIndex`，映射 `int queueIndex = _vm.MapDisplayIndexToQueueIndex(displayIndex)`，若 `queueIndex >= 0` 调用 `playlistsVm.HandleDoubleClickPlay(_vm, queueIndex)`。
  - `RemoveButton_Click` 与 `QueueList_KeyDown`（`Key.Delete`）：统一通过容器下标 `displayIndex -> MapDisplayIndexToQueueIndex(displayIndex)` 调 `_vm.RemoveTrackCommand.Execute(queueIndex)`（同时顺手消除普通歌单存在重复曲目时 `Queue.IndexOf(track)` 误删首项的历史隐患）。
  - `GetSelectedTracksInOrder()`（右键菜单与 `Alt + Enter`）与 `MarqueeDragSelector`：基于 `DisplayTracks` 顺序收集选中项，并采用与 `PlayQueueDrawer.ContextMenu.cs` 一致的对象引用计数预算（`Dictionary<object, int>(ReferenceEqualityComparer.Instance)`）防止虚拟化离屏重复 `Track` 引用误命中。
  - `PlaylistView.DragDrop.cs`：当 `_vm.IsFilterActive` 为 `true` 时，禁止启动内部拖拽重排（`QueueItemsFormat`），但外部文件/播放列表拖入（`DataFormats.FileDrop`）照常可用（新曲目追加到底层 `Queue` 末尾后自动参与过滤投影）。
- **`A1 + A2` 宽窄窗自适应布局（用户选定方案）**：
  - **默认收起态**：工具栏 `ToolbarGrid` 右侧（`Grid.Column="1"`，位于刷新/编辑规则按钮左侧）常驻一枚 `28×28 DIP` 搜索按钮 `ToggleFilterButton`（`GlassSecondaryButtonStyle`，图标 `Icon.Search`，`ToolTip="在歌单中搜索过滤 (Ctrl+F)"`）。
  - **宽窄阈值判定（零振荡死循环）**：
    - 在 `ToolbarGrid.SizeChanged` 以及歌单类型切换（普通 / 文件夹 / 智能）时，基于 `ToolbarGrid.ActualWidth` 计算 `bool useInlineFilter`：
      - `leftExpandedWidth` = `GetExpandedToolbarThreshold(isSmart, items)`（左侧操作按钮全部保持完整文字展开所需宽度：普通/文件夹歌单约 `456 DIP`，智能歌单约 `96 DIP`）；
      - `rightAuxiliaryWidth` = 右侧当前可见的 `RefreshFolderButton` / `RefreshSmartButton` / `EditSmartRuleButton` 展开总宽（含间距）；
      - `InlineFilterWidth = 210.0`（内联玻璃过滤框固定宽度），安全间距 `12.0`；
      - 判定公式：`useInlineFilter = ToolbarGrid.ActualWidth >= leftExpandedWidth + rightAuxiliaryWidth + InlineFilterWidth + 12.0`。
    - **宽窗口模式（`IsFilterBoxExpanded && useInlineFilter`，即 `A1`）**：
      - `ToggleFilterButton` 折叠隐藏，原地向左平滑展开 `210×28 DIP` 的圆角玻璃内联过滤胶囊 `InlineFilterBorder`（`150ms` 透明度与水平滑展过渡，内含 `Icon.Search`、`InlineFilterTextBox`、等宽微字 `FilterMatchSummaryText` 与 `20×20` `×` 清空/收起按钮）；
      - 下方 `SlideDownFilterBorder` 保持 `Collapsed`（**零纵向位移，且左侧所有工具栏按钮 100% 维持完整文字态不被挤缩**）。
    - **窄窗口模式（`IsFilterBoxExpanded && !useInlineFilter`，即 `A2`）**：
      - `InlineFilterBorder` 折叠隐藏；工具栏右侧 `ToggleFilterButton` 保持可见并将图标着色为 `AccentPrimary`（点击该按钮执行一键清空并收起）；
      - 工具栏正下方独立行滑出 `34 DIP` 高的通栏圆角玻璃过滤条 `SlideDownFilterBorder`（`Margin="0,0,0,8"`，内含 `Icon.Search`、`SlideDownFilterTextBox`、`FilterMatchSummaryText` 与 `×` 按钮）。
    - **跨阈值无缝焦点迁移**：若用户在其中一个过滤输入框聚焦打字时缩放主窗口导致 `useInlineFilter` 翻转，代码隐藏旧框、显示新框后，在同一 UI 帧（`DispatcherPriority.Loaded`）将键盘焦点与 `CaretIndex` 迁移至新框，输入过程不断档。

---

### 5.2 模块二：跨页面「定位当前曲」（Core 规划 + `B1` 底栏全局入口）

#### 5.2.1 入口与快捷键布局
1. **底栏左下角全局按钮（用户选定 `B1`）**：
   - 在 `PlayerBar.xaml` `Row 1` 左侧新增第 3 枚 `32×32 DIP` 圆形玻璃按钮 `LocateCurrentTrackButton`（复用 `TransportAuxButtonStyle`，`Focusable="False"`，`ToolTip="定位当前播放曲目 (Ctrl+J)"`，`AutomationProperties.Name="定位当前播放曲目"`）。
   - 图标：在 `Themes/Icons.xaml` 新增 `Icon.LocateTrack`（24×24 Lucide `crosshair` 准星圆环几何）。
   - 启用态：绑定 `MainViewModel.CanLocateCurrentTrack`（当 `Player.CurrentTrack is not null` 时为 `true`，无播放曲目时自动置灰禁用呈现 `ForegroundDisabled`）。
   - **窄窗防碰撞校验**：
     - 宽窗（`>= 850px`）：`NowPlayingButton` `0..32`、`DesktopLyricsButton` `Margin="38,0,0,0"` (`38..70`)、`LocateCurrentTrackButton` `Margin="76,0,0,0"` (`76..108`)；
     - 中/窄窗（`< 850px`）：`DesktopLyricsButton` `Margin="34,0,0,0"` (`34..66`)、`LocateCurrentTrackButton` `Margin="68,0,0,0"` (`68..100`)。在主窗口最小宽度 `600px`（内区净宽约 `554px`，中央紧凑播控坞宽 `244px`，左边缘位于 `155px`）下，仍留有 **`55px` 安全间距**，严格零重叠。
2. **右栏头部右键菜单入口**：
   - 在 `TrackInfoView.xaml` 的 `TrackHeaderContextMenu` 顶部新增首项：`MenuItem Header="定位当前播放曲目" InputGestureText="Ctrl+J" Click="LocateCurrentTrack_Click"`，其下加一条 `DarkMenuSeparatorStyle` 分隔原有的「在资源管理器中显示」与「曲目属性…」。
3. **主窗口快捷键扩展（`WindowShortcutAction.cs`）**：
   - `ShortcutKey` 新增 `J`；
   - `ShortcutFocusContext` 尾部新增可选默认参数 `bool IsPlaylistFilterExpanded = false`（保持既有测试构造调用 100% 向后兼容）；
   - `WindowShortcutAction` 新增：
     - `FocusPlaylistFilter`（歌单视图且沉浸页未打开时按 `Ctrl + F`）
     - `ClearOrClosePlaylistFilter`（队列抽屉与沉浸页均关闭、处于歌单视图且 `IsPlaylistFilterExpanded == true` 时按 `Esc`）
     - `LocateCurrentTrack`（未受模态窗/菜单阻塞且非长按连发时按 `Ctrl + J`）
   - `WindowShortcutCatalog` 同步更新（确保 `WindowShortcutCatalogTests.Groups_CoversEveryMainWindowShortcutActionExactlyOnce` 严格通过）：
     - `"Ctrl + F"` → `"聚焦音乐库搜索框 / 歌单过滤框"`（关联 `[FocusLibrarySearch, FocusPlaylistFilter]`）
     - `"Ctrl + J"` → `"定位当前播放曲目"`（关联 `[LocateCurrentTrack]`）
     - `"Esc"` → `"关闭队列抽屉 / 退出沉浸播放页 / 清空搜索或过滤"`（关联 `[ClosePlayQueue, CloseNowPlaying, ClearOrClosePlaylistFilter]`）

#### 5.2.2 Core 层定位决策规划器（`D-player.Core/ViewModels/CurrentTrackLocateModels.cs` + `MainViewModel.Locate.cs`）
新增纯函数 `CurrentTrackLocatePlanner` 与结果模型 `CurrentTrackLocatePlan`（置于 `namespace DPlayer.ViewModels` 以满足 `M3` 分层守卫）：

| 当前播放上下文 | 规划结果与 `MainViewModel.LocateCurrentTrack()` 执行动作 |
|---|---|
| **无曲目**（`Player.CurrentTrack is null`） | `None`：静默无操作。 |
| **可见歌单播放态**（`!IsPlayingUpNext && !IsLibraryPlaybackActive && CurrentPlaylist is { HasCurrentTrack: true } pl`） | `PlaylistTrack(pl, pl.CurrentIndex)`：1) 关闭 `PlayQueueDrawer` 与 `NowPlaying`；2) 调用 `ShowPlaylist()` 切回歌单区并设 `Playlists.ViewedPlaylist = pl`；3) 若 `pl.IsFilterActive && pl.MapQueueIndexToDisplayIndex(pl.CurrentIndex) < 0`（当前曲被过滤词遮挡），自动调用 `pl.ClearAndCollapseFilter()`；4) 触发歌单行滚动与脉冲高亮事件。 |
| **音乐库隐藏队列播放态**（`!IsPlayingUpNext && IsLibraryPlaybackActive`） | 在 `Library.Albums` 中查找 `Player.CurrentTrack`：先按 `LibraryIdentity.AlbumOf(track)` 定位专辑并在 `album.Tracks` 中按 `TrackLocator.NormalizeKey` 找曲目下标，未命中则全表按归一化路径兜底扫描。<br>• **命中 `(album, trackIndex)`** → `LibraryAlbumTrack(album, trackIndex)`：1) 关闭 `PlayQueueDrawer` 与 `NowPlaying`；2) 退出库搜索（若处于 `Search` 页），设 `IsLibraryViewActive = true` 并调用 `Library.OpenAlbum(album, fromArtist: false)`；3) 触发专辑详情页行滚动与脉冲高亮事件。<br>• **未命中**（如播放中途该目录已从音乐库移除）→ `OpenPlayQueueFallback`：关闭沉浸页并打开 `PlayQueueDrawer` 展示当前播放卡。 |
| **临时插队播放态**（`IsPlayingUpNext`） | 取 `ActiveUpNextTrack ?? Player.CurrentTrack`：<br>1) 若在 `Library.Albums` 中命中所属专辑与曲目行 → 走 `LibraryAlbumTrack(album, trackIndex)` 跳到该专辑详情页对应行高亮；<br>2) 否则若当前活跃可见歌单 `CurrentPlaylist`（非 `LibraryPlayback`）中包含同归一化路径曲目 → 走 `PlaylistTrack(pl, matchedQueueIndex)` 跳到该歌单对应行高亮；<br>3) 否则（外部散曲临时插队）→ 走 `OpenPlayQueueFallback`，关闭沉浸页、打开 `PlayQueueDrawer` 并对顶部「正在播放」卡片做脉冲高亮。（*架构师拍板：三层递进确保任何来源的插队曲都有明确落点*）。 |

#### 5.2.3 虚拟化列表精准滚动与柔和脉冲闪烁
- 新增共享轻量 UI 辅助器 `Views/Controls/LocateHighlightAnimator.cs`（纯 WPF `ColorAnimation` / `DoubleAnimation` 属性动画，零位图 `Effect`）：
  - 在 `PlaylistView`（`DisplayTracks` 对应行）与 `LibraryAlbumDetailView`（`_albumTrackRows` 中 `row.Index == trackIndex` 的 `LibraryAlbumTrackRow`，兼容单碟与多碟 `Disc 1 / Disc 2` 分组 `CollectionView`）：
    1. 清除列表旧多选并将目标项设为 `SelectedItem`；
    2. 调用 `listBox.ScrollIntoView(targetItem)`；
    3. 通过 `Dispatcher.BeginInvoke(DispatcherPriority.Loaded)` 等待虚拟化容器实例化（若首次 `ContainerFromItem` 仍为 `null`，执行一次 `listBox.UpdateLayout()` 后再取容器并 `BringIntoView()`）；
    4. 对目标 `ListBoxItem`（或队列抽屉 `NowPlayingCard`）内部边框叠加一次 `1.1s` 双脉冲高亮（`AccentPrimary` 描边与柔光填充淡入淡出 2 次），动画 `Completed` 后自动清除临时动画属性，完整归还样式触发器控制权。

---

### 5.3 模块三：音乐库三页多维排序与偏好持久化（Core `LibrarySorter` + WPF `C1`）

#### 5.3.1 排序维度、默认方向与缺失值置底不变量
新增纯枚举/目录文件 `D-player.Core/Models/LibrarySortModels.cs`（`namespace DPlayer.Models`）与纯排序比较器 `D-player.Core/ViewModels/LibrarySorter.cs`（`namespace DPlayer.ViewModels`）：

1. **三组排序字段枚举与首次选中某字段时的直觉默认方向**：
   - **艺术家列表页（`LibraryArtistSortBy`）**：
     - `Name`（「艺术家名称」，首次选中默认**升序** `A → Z`）
     - `AlbumCount`（「专辑数量」，首次选中默认**降序** `多 → 少`；同数量按 `TrackCount` 降序 → `Name` 升序）
     - `TrackCount`（「曲目数量」，首次选中默认**降序** `多 → 少`；同数量按 `AlbumCount` 降序 → `Name` 升序）
   - **专辑网格页（`LibraryAlbumSortBy`）**：
     - `Title`（「专辑名称」，首次选中默认**升序** `A → Z`；同名按 `Artist` 升序）
     - `Artist`（「艺术家」，首次选中默认**升序** `A → Z`；同艺术家按有效 `Year` 升序 → `Title` 升序）
     - `Year`（「发行年份」，首次选中默认**降序** `新 → 旧`；同年份按 `Title` 升序 → `Artist` 升序）
     - `RecentlyAdded`（「最近添加」，首次选中默认**降序** `最近 → 最早`；同时间戳按 `Title` 升序 → `Artist` 升序）
   - **艺术家详情页专辑区（`LibraryArtistDetailSortBy`）**：
     - `Title`（「专辑名称」，首次选中默认**升序** `A → Z`）
     - `Year`（「发行年份」，首次选中默认**降序** `新 → 旧`；同年份按 `Title` 升序）
     - `RecentlyAdded`（「最近添加」，首次选中默认**降序** `最近 → 最早`；同时间戳按 `Title` 升序）
2. **缺失值恒定置底不变量（Anti-Goal 保障）**：
   - **艺术家列表**：`artist.IsUnknown == true`（「未知艺术家」）在任何排序字段、任何升降序下均固定排在所有具名艺术家之后。
   - **专辑网格与艺术家详情专辑网格**：
     - 按 `Title` 排：`album.IsUnknown == true`（「未知专辑」）无论升降序均置底；
     - 按 `Artist` 排：`album.Artist == LibraryGrouping.UnknownArtist` 无论升降序均置底；
     - 按 `Year` 排：`album.Year is null or <= 0`（无年份专辑）**无论升序（旧 → 新）或降序（新 → 旧）均固定置底**，在底部内部按 `Title` 升序稳定排列；
     - 按 `RecentlyAdded` 排：无 `FirstSeenUtc` 记录（`addedAtUtc is null`）的专辑**无论升序或降序均固定置底**，在底部内部按 `Title` 升序稳定排列。

#### 5.3.2 「最近添加」入库时间聚合与 `IPlayHistoryService` 接线
- **`LibraryViewModel` 构造兼容扩展与启动水化时序**：
  - 在 `LibraryViewModel` 构造函数末尾新增**可选参数** `IPlayHistoryService? playHistoryService = null`；`ServiceCollectionExtensions` 由 DI 容器自动注入单例 `IPlayHistoryService`；既有单元测试与冻结的 `D-player.WinUI` 无需修改任何调用代码（`0 diff`）。
  - 由于 `MainViewModel` 启动水化时 `Library.InitializeAsync()` 早于 `SmartPlaylistCoordinator.InitializeAfterResumeAsync()` 执行，且 `PlayHistoryService.EnsureInitializedAsync()` 幂等加载磁盘快照时不会触发 `HistoryChanged`，`LibraryViewModel.InitializeAsync()` 内部若持有 `IPlayHistoryService`，须在 `_index.InitializeFromCacheAsync()` 构建首轮缓存分组前先调用一次 `await _playHistory.EnsureInitializedAsync().ConfigureAwait(false)`，确保冷启动首屏按「最近添加」排序时立即拿到完整的 `FirstSeenUtc` 数据。
- **专辑入库时间计算**：
  - 每次构建或重排专辑集合时，若 `playHistoryService is not null`，调用一次 `playHistoryService.GetSnapshot()` 获取内存快照字典（$O(1)$ 快照拷贝，零磁盘 I/O）；
  - 每张 `LibraryAlbum` 的聚合入库时间为其 `Tracks` 中命中 `Entries[TrackLocator.NormalizeUpperKey(track.FilePath)].FirstSeenUtc` 的**最大值**（即该专辑最新入库音轨的时间戳）；无任何命中则为 `null`。
  - 订阅 `playHistoryService.HistoryChanged`（在 `LibraryViewModel.CleanupAsync` 中确定性退订）：当后台首轮库扫描刚回填完 `FirstSeenUtc` 或新增曲目写入入库时间时，若当前 `AlbumSortBy == RecentlyAdded` 或 `ArtistDetailSortBy == RecentlyAdded`，自动封送回 UI `SynchronizationContext` 轻量重排专辑集合。

#### 5.3.3 艺术家详情页独立集合与「播放全部」顺序一致
- `LibraryViewModel.Sorting.cs` 新增 `ObservableCollection<LibraryAlbum> SelectedArtistAlbums`（底层 `BatchObservableCollection<LibraryAlbum>`）：
  - 当 `SelectedArtist` 切换、音乐库索引刷新（`PublishGrouping`）、或用户更改 `ArtistDetailSortBy` / `ArtistDetailSortAscending` 时，立即将 `SelectedArtist.Albums` 按当前艺术家详情页排序规则重排后 `ReplaceAll` 推入 `SelectedArtistAlbums`；
  - `LibraryView.xaml` 的 `ArtistAlbumsList.ItemsSource` 改为绑定 `{Binding SelectedArtistAlbums}`。
- **「播放全部」所见即所播（*架构师拍板*）**：
  - `LibraryViewModel.PlayArtistAsync(LibraryArtist artist)` 改为：若 `ReferenceEquals(artist, SelectedArtist)`（即从艺术家详情页点击「播放全部」），按当前排好序的 `SelectedArtistAlbums` 依次展开专辑内已按碟号+曲号排好的 `Tracks`（并用 `TrackLocator.NormalizeKey` 去重跨合辑重复路径）送入 `_playlists.PlayLibraryTracksAsync(...)`；若从艺术家列表页右键直接插队/播放，则维持艺术家默认曲目序列。

#### 5.3.4 `AppSettings` 持久化字段
在 `D-player.Core/Configuration/AppSettings.cs` 末尾新增 6 个向后兼容默认属性（天然兼容 `DPlayerJsonContext` 源生成，缺失旧配置文件时反序列化自动取默认值，同时保留与历史单元测试 100% 一致的开箱默认排序）：
- `public string LibraryArtistSortBy { get; init; } = "Name";`
- `public bool LibraryArtistSortAscending { get; init; } = true;`
- `public string LibraryAlbumSortBy { get; init; } = "Title";`
- `public bool LibraryAlbumSortAscending { get; init; } = true;`
- `public string LibraryArtistDetailSortBy { get; init; } = "Title";`
- `public bool LibraryArtistDetailSortAscending { get; init; } = true;`

`LibraryViewModel.InitializeAsync()` 启动水化时从 `ISettingsPersistence.LoadAsync()` 读取并归一化上述 6 项偏好（非法字符串安全回退默认值）；用户在界面切换排序字段或翻转升降序时，内存集合**立即同步重排**，后台 fire-and-forget 调用 `_settings.UpdateAsync(...)` 原子落盘。

#### 5.3.5 WPF `C1` 紧凑玻璃排序控件布局
- **图标扩展（`Themes/Icons.xaml`）**：
  - 新增 `Icon.LocateTrack`（准星定位）、`Icon.Sort`（双竖向升降箭头）、`Icon.ArrowUp`（升序 `↑`）、`Icon.ArrowDown`（降序 `↓`），共新增 4 枚 24×24 Feather/Lucide 描边几何（总资源键由 `46` 增至 `50`）。
- **控件组成与位置（用户选定 `C1`）**：
  - 由「排序字段胶囊按钮」（`GlassSecondaryButtonStyle`，高 `28 DIP`、`Padding="10,0"`，展示 `Icon.Sort` + 当前排序字段中文名 + `Icon.ChevronDown`，点击在按钮正下方打开勾选式玻璃 `ContextMenu`）与紧邻的「升降序翻转按钮」（`GlassSecondaryButtonStyle`，`28×28 DIP`，动态显示 `Icon.ArrowUp` / `Icon.ArrowDown` 与方向说明 `ToolTip`）组成。
  - **顶层「艺术家」页与「专辑」页**：置于 `LibraryView.xaml` `Row 0` 右上角、`刷新音乐库` 按钮左侧（当进入 `Search` 页或 `AlbumDetail` 页时自动折叠隐藏）；
  - **「艺术家详情」页**：置于「播放全部」按钮所在行的右侧（左 `播放全部`，右 `C1` 排序控件组），窄窗 `600px` 下互不挤压。

---

## 6. 留给实现阶段自主决定的细节（Left to the Builder）

1. 内联过滤框与下方滑出过滤条的精确过渡曲线与微距微调（控制在 `140~180ms` `CubicEase` 内，不引入布局抽动）。
2. `LocateHighlightAnimator` 脉冲闪烁的具体色值插值细节（须基于主题动态画刷 `AccentPrimary` / `SelectionFillBrush` 取色，兼容深浅双主题热切）。
3. `LibraryView` 三个页面的 `C1` 排序按钮是抽出小型内部 `UserControl` 还是共享 XAML 样式 + 分部事件处理器 `LibraryView.Sorting.cs`，以代码最清晰且单文件 `< 600 LOC` 为准。
