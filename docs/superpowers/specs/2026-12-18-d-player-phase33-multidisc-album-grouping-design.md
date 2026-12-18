# Phase 33 设计：音乐库多碟专辑统一归并与详情页分碟展示（Core + WPF）

- 日期：2026-12-18
- 状态：已交付并验收（见 [PHASE33-ACCEPTANCE.md](../../PHASE33-ACCEPTANCE.md)）
- 代码基线：`master` / `f67158c`（Phase 32 已合入；`D-player.WinUI` 壳继续冻结）
- 规格尺度：小范围增强（Small Change）
- 关联：[Phase 27 验收](../../PHASE27-ACCEPTANCE.md) · [Phase 24 音乐库设计](2026-11-02-d-player-phase24-library-view-design.md)

---

## 1. 背景与意图（Intent & Why）

Phase 27 曾为音乐库补齐了“按碟子文件夹名（`Disc N / CD N / Disk N / 碟N / ディスクN`）上提归并”的能力，但受限于当时未读取音频内嵌 `DISCNUMBER` 标签、也未对专辑标签末尾分碟后缀做归一化，真实曲库里两类常见多碟专辑表现并不一致：

1. **专辑标签自带 `[Disc N]` 后缀（如 `D:\Music\鱼韵乐队\834.194`）**：`Disc 1` / `Disc 2` 子目录虽然被上提到了同一父目录，但因为内嵌标签分别写成了 `ALBUM=834.194 [Disc 1]` 和 `ALBUM=834.194 [Disc 2]`，专辑键 `LibraryAlbumKey(Album, Directory)` 仍判定为不同专辑，导致总览页拆成两张相同封面的卡片。
2. **平铺目录 + 内嵌 `DISCNUMBER` 标签（如 `D:\Music\夜鹿\ヨルシカ - 幻燈`）**：所有 25 首 FLAC 平铺在同一文件夹下，全部共享 `album=幻燈`，碟号存在 `discnumber=1 / 2`（`DISCTOTAL=2`）标签里。因 `Track` 与 `LibraryCacheEntry` 未读取 `DiscNumber`，`DiscOrderOf` 全返回 `0`：总览页合为 1 张卡片，但点进详情页不仅看不出分碟边界，还会按 `TrackNumber` 将 Disc 1 与 Disc 2 的曲目按 `1, 1, 2, 2...` 交错混排。

本改进旨在统一所有多碟资源在音乐库中的归并与阅读体验：总览页与艺术家页一律合并为 **1 张干净标题的专辑卡片**，点进专辑详情页后按 **`Disc 1` / `Disc 2`** 清晰分组并按正确碟序播放。

---

## 2. 目标、非目标与反目标

### 2.1 目标（Goals）

- **总览页统一归并**：无论是 `Disc N` 子目录、平铺目录 + `DISCNUMBER` 标签，还是 `ALBUM` 标签末尾附带 `[Disc N]` / `(CD N)` / `- Disc N` 等分碟后缀，同一专辑目录下的多碟曲目在专辑总览页、艺术家详情页与搜索结果中均统一归并为 **1 张干净标题的专辑卡片**（如 `834.194`、`幻燈`）。
- **详情页分碟标题与正确碟序**：多碟专辑（曲目跨越 2 个及以上不同碟组）在专辑详情页曲目列表内按 `Disc 1`、`Disc 2` 展示分组标题，曲序严格按「先碟序、后曲目号」排列；普通单碟专辑（即使每首都写了 `DISCNUMBER=1`）保持无分组头的简洁列表。
- **老缓存无缝一次性升级**：用户磁盘上升级前生成的 `library-cache.json` 启动后台扫描时自动触发一次性元数据补读并原子覆写，无需手动删除缓存文件。

### 2.2 非目标（Non-Goals）

- **不修改任何本地音频文件标签**：所有剥离与归并均在扫描/内存视图阶段完成，磁盘音频文件严格只读。
- **`D-player.WinUI` 壳继续冻结**：WinUI 壳零文件改动，仅保持门禁 3 零警告编译通过。
- **不新增 NuGet 包，不改动艺术家详情页布局**（艺术家页保持既有专辑网格，仅同步享有干净专辑标题与跨碟曲序）。

### 2.3 反目标（Anti-Goals）

- **绝不误剥普通专辑标题**：诸如 `"Album One"` / `"Album Two"` 或整张专辑名本身就叫 `"Disc 1"`（剥离后无剩余标题）的情况必须原样保留，绝不误并。
- **绝不向 `D-player.Core` 泄漏 WPF 类型**：严禁在 Core 引入 `ICollectionView`、`CollectionViewSource` 或 `System.Windows.*`。
- **绝不让分组标题行破坏键盘/鼠标交互与播放下标**：分组标题不能成为可选中、有悬停高亮的 `ListBoxItem`，双击或 `Enter` 播放必须精确映射到 `LibraryAlbum.Tracks` 的真实下标。

---

## 3. 工程约束

- `D-player.Core` 保持 100% WPF-free；全仓零 `#pragma warning disable` / `NoWarn`。
- 所有修改文件保持 `< 600 LOC`（[LibraryView.xaml.cs](../../../Views/Controls/LibraryView.xaml.cs) 当前 476 行，预计增至 ~520 行）。
- `Track` 与 `LibraryCacheEntry` 的扩展采用末尾可选默认参数 `int? DiscNumber = null`，保持既有调用点、`queue.json` 与 `DPlayerJsonContext` 源生成序列化向后兼容。

---

## 4. 候选方案与取舍（Approaches）

| 方案 | 详情页分碟实现方式 | 取舍与结论 |
|---|---|---|
| **方案一（选定）** | Core 层 `LibraryAlbum` 保持扁平有序 `Tracks` 并暴露只读 `IsMultiDisc`；WPF [LibraryView.xaml.cs](../../../Views/Controls/LibraryView.xaml.cs) 复用与搜索页同构的 `CollectionViewSource` + `ListBox.GroupStyle` + 轻量 `LibraryAlbumTrackRow(Index, DiscGroup, Track)` | **采纳**：Core 保持 100% WPF-free，WinUI 零改动过门禁；分组头不占焦点、不触发悬停高亮；`row.Index` 与 `album.Tracks` 严格一一对应，双击/`Enter`/右键「加入歌单…」/`▶` 指示器全部零偏移 |
| 方案二（弃用） | 在 Core 层把详情列表建模成 `DiscHeaderRow \| TrackRow` 混合行列表交给 `ListBox` | 弃用：标题假行会变成可聚焦/可悬停的 `ListBoxItem`，需额外屏蔽交互且易导致 `SelectedIndex` 与真实曲目索引脱钩 |
| 方案三（弃用） | 不渲染分碟标题，仅把多碟曲目的序号列显示成 `1-01` / `2-01` | 弃用：长多碟专辑（如 25 首）视觉上仍连成一整片，辨识度不如明确的 `Disc 1 / Disc 2` 分组头 |

---

## 5. 已确认的交互决策（User-Decided）

- 总览页统一将多碟专辑合并为 **1 张卡片**（剥离 `[Disc N]` 等常见分碟后缀）；
- 专辑详情页在多碟专辑下按 **`Disc 1` / `Disc 2`** 分组展示小标题与正确曲序；
- 技术上按 **方案一** 推进。

---

## 6. 默认工程细节（Builder Calls）

以下细节在实现时默认按此落地，如有调整意向请直接告知：

1. **模型、元数据读取与缓存透传**
   - [Track.cs](../../../D-player.Core/Models/Track.cs) 与 [LibraryCacheEntry.cs](../../../D-player.Core/Models/LibraryCacheEntry.cs) 末尾新增可选参数 `int? DiscNumber = null`（`<= 0` 归一化为 `null`）。
   - [AtlMetadataReader.cs](../../../D-player.Core/Services/AtlMetadataReader.cs) 读取 `DiscNumber: atlTrack.DiscNumber > 0 ? atlTrack.DiscNumber : null`。
   - [LibraryRootScanner.cs](../../../D-player.Core/Services/LibraryRootScanner.cs)、[LibraryViewModel.Scanning.cs](../../../D-player.Core/ViewModels/LibraryViewModel.Scanning.cs)（`TrackFromEntry`）与 [PlaylistsViewModel.cs](../../../D-player.Core/ViewModels/PlaylistsViewModel.cs) 完整透传 `DiscNumber`。
2. **老版 `library-cache.json` 一次性自动补读**
   - `JsonLibraryCache.JsonOptions` 默认不忽略 `null` 属性，新版写出的每条 `LibraryCacheEntry` 都会包含 `"DiscNumber"` 键（如 `"DiscNumber": 1` 或 `"DiscNumber": null`）。
   - [JsonLibraryCache.cs](../../../D-player.Core/Services/JsonLibraryCache.cs) 的 `LoadAsync` 在反序列化出非空条目列表、但原始 JSON 文本中完全不包含 `"DiscNumber"` 属性键时返回空列表；随后的启动后台扫描自动重读一次标签并原子写回新版缓存，之后每次启动继续直接命中缓存。
3. **专辑名分碟后缀归一化与三级碟序（[LibraryIdentity.cs](../../../D-player.Core/ViewModels/LibraryIdentity.cs)）**
   - 新增 `NormalizeAlbumTitle(string? album)`：仅当专辑名末尾匹配以下两类显式分碟后缀且剥离后前缀 `Trim()` 非空时，剥离后缀返回干净基础标题，否则原样返回 `Trim()` 结果：
     - 括号型：`\s*[\(\[（【]\s*(?:disc|cd|disk|碟|ディスク)[\s\-]*0*([1-9][0-9]*)\s*[\)\]）】]\s*$`（覆盖 `834.194 [Disc 1]`、`Album (CD 2)`、`专辑【碟1】`、`Album（ディスク 2）`）；
     - 分隔符型：`\s+[\-–—/:,]\s*(?:disc|cd|disk|碟|ディスク)[\s\-]*0*([1-9][0-9]*)\s*$`（覆盖 `Album - Disc 1`、`Album / CD2`）。
   - `AlbumOf(Track)` 与 [LibraryGrouping.cs](../../../D-player.Core/ViewModels/LibraryGrouping.cs) 的专辑显示标题及艺术家曲目排序统一采用 `NormalizeAlbumTitle(track.Album)`。
   - `DiscOrderOf(Track)` 按三级优先级提取碟号（无匹配返回 `0`）：
     1. 内嵌标签 `track.DiscNumber`（`> 0`）；
     2. 父目录名匹配既有 `DiscFolderPattern`（`Disc N / CD N / Disk N / 碟N / ディスクN`）；
     3. 原始 `track.Album` 末尾分碟后缀中的数字 `N`。
4. **专辑详情页分碟视图（[LibraryModels.cs](../../../D-player.Core/ViewModels/LibraryModels.cs) + [LibraryView.xaml](../../../Views/Controls/LibraryView.xaml) / [LibraryView.xaml.cs](../../../Views/Controls/LibraryView.xaml.cs)）**
   - `LibraryAlbum` 新增纯只读计算属性 `bool IsMultiDisc`：构造时判定 `tracks.Select(LibraryIdentity.DiscOrderOf).Distinct().Count() >= 2`。全曲未标碟（`{0}`）或全曲 `DISCNUMBER=1`（`{1}`）的单碟专辑均为 `false`，不显示任何分组头。
   - `LibraryView` 新增 `LibraryAlbumTrackRow(int Index, string DiscGroup, MediaTrack Track)`（`DiscOrderOf > 0 ? $"Disc {d}" : "未标碟"`）及 `AlbumTracksView`（`CollectionViewSource`）：切换 `SelectedAlbum` 时重建行集合，按 `album.IsMultiDisc` 动态挂/卸 `PropertyGroupDescription(nameof(LibraryAlbumTrackRow.DiscGroup))`；分组头复用与搜索页一致的深色次级标题视觉；双击/`Enter` 播放使用 `row.Index`，右键「加入歌单…」与 `PART_Marker` 播放指示器使用 `row.Track`。

---

## 7. 待留给实现计划的验证口径

- 单元测试覆盖：`LibraryIdentity` 后缀归一化（含括号/分隔符/防误剥守卫）与三级 `DiscOrderOf`；`LibraryGrouping` 覆盖平铺 `DiscNumber` 归并与排序、`[Disc 1]/[Disc 2]` 标签归并及 `IsMultiDisc` 单碟/多碟边界；`JsonLibraryCache` 老缓存无 `"DiscNumber"` 键自动失效与新版往返；`JsonContractParityTests` 覆盖 `DiscNumber` 源生成契约。
- 全量门禁与审计：`tools/verify-gates.ps1 -Full -Audio`、`tools/coupling-audit/Invoke-CouplingAudit.ps1`、Core WPF-free 与零抑制扫描全绿。
- 实机 GUI 验收（配合三份用户 JSON SHA-256 备份与按字节还原）：验证 `834.194` 与 `ヨルシカ - 幻燈` 在专辑总览页各显示为 1 张干净卡片、点进详情页正确展示 `Disc 1` / `Disc 2` 分组头与有序曲目、双击 Disc 2 首曲精确起播对应曲目、普通单碟专辑无多余 `Disc 1` 标题。
