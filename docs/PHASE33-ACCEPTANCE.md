# Phase 33 验收记录（音乐库多碟专辑统一归并与详情页分碟展示 · Core + WPF，2026-12-18）

- 日期：2026-12-18
- 分支：`feat/phase33-multidisc-album-grouping`（隔离 worktree `.worktrees/phase33-multidisc-album-grouping`，基线 `master` / `12723bd`）
- 本阶段代码提交区间：`12723bd..c74455f`（3 条：`c7db65b` `DiscNumber` 读取/缓存与老缓存按根升级 / `e2a277e` 分碟后缀归一化与三级 `DiscOrderOf`、`IsMultiDisc` / `c74455f` WPF 专辑详情页 `Disc 1 / Disc 2` 动态分组头与行映射；Task 4 验收与现状文档提交另计）
- 本轮验收测量点：**`c74455f`（干净已提交工作树，无产品/测试代码改动）**；本文档自身的提交另计
- 设计：[2026-12-18-d-player-phase33-multidisc-album-grouping-design.md](./superpowers/specs/2026-12-18-d-player-phase33-multidisc-album-grouping-design.md)
- 范围：`D-player.Core`（`Track` / `LibraryCacheEntry` 可选 `int? DiscNumber = null`、`AtlMetadataReader` 读取、扫描/歌单透传、`JsonLibraryCache` 按根目录检测缺失 `"DiscNumber"` 键一次性无感升级、`LibraryIdentity.NormalizeAlbumTitle` + 三级 `DiscOrderOf`、`LibraryAlbum.IsMultiDisc`、`LibraryGrouping` 统一标题与排序）+ WPF 主壳（`Views/Controls/LibraryView.xaml(.cs)` 复用 `CollectionViewSource` + `LibraryAlbumTrackRow` + `ListBox.GroupStyle`）+ 9 条新增默认单元测试（含 `pro` 终审补齐的 `PlaylistsViewModel.TrackFromEntry` 回归）+ `JsonContractParityTests` 扩充；`D-player.WinUI` 壳冻结，零文件改动（仅门禁 3 零警告编译通过）
- **本文档覆盖全量门禁、独立静态核对、Release 单文件发布自检与本机实机 GUI 走查（§5）。GUI 于 2026-12-18 在 `bin\Debug\net11.0-windows\D-player.exe` 上针对真实本地曲库 `D:\Music`（含 `834.194`、`ヨルシカ - 幻燈` 与单碟专辑 `雲を抜け風下へ私だけ`）实测，三份用户数据已按字节还原并完成 SHA-256 核对。**

---

## 1. 门禁读数

入口：`powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio`，末行：

```text
all requested steps passed.
```

| 关 | 命令 | 实测（2026-12-18，`c74455f`） |
|---|---|---|
| 门禁 1 | `dotnet build D-player.slnf -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（3.86 s） |
| 门禁 2 | `dotnet test D-player.slnf -c Debug -v q --filter Category!=AudioDevice` | **445 通过 / 0 失败 / 0 跳过**（含终审 `PlaylistsViewModel.TrackFromEntry` 回归单测） |
| 音频 | `dotnet test D-player.slnf -c Debug -v q --filter Category=AudioDevice` | **6 通过 / 0 失败 / 0 跳过** |
| 门禁 3 | `dotnet build D-player.WinUI/D-player.WinUI.csproj -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（11.55 s） |

- 全量测试口径：**451 = 445 默认 + 6 真实音频**。Phase 32 验收基线为 `442 = 436 + 6`，本阶段默认测试 **+9**（逐条见 §2），真实音频集成测试保持 **6** 条不变。
- 测试命令未加 `--nologo`（MTP 不识别 `--nologo`，会导致零测试运行并返回退出码 8）。
- 门禁 1/3 的 0 警告是在全仓零 `#pragma warning disable` / `NoWarn` 前提下取得的（§3 核对）。

---

## 2. 新增与扩充测试清单（+9 条默认测试）

| 文件 | 新增 | 用例 / 变更 |
|---|---|---|
| `Tests/Services/JsonLibraryCacheTests.cs`（扩充，5 → 6） | +1 | `LoadAsync_LegacyEntryMissingDiscNumberProperty_InvalidatesPerFolderAndRoundTripsAfterSave`（多根目录混合新旧条目时按根独立失效，新版 `DiscNumber: null` 与 `DiscNumber: 2` 均正常往返） |
| `Tests/Services/LibraryScannerServiceTests.cs`（扩充，23 → 24） | +1 | `AtlMetadataReader_ReadsDiscNumberFromAudioTags_AndNormalizesZeroToNull`（真实 WAV 写入 `ATL.Track.DiscNumber = 2` 与未写碟号，校验读取为 `2` 与 `null`） |
| `Tests/Services/LibraryRootScannerTests.cs`（扩充，13 → 14） | +1 | `ScanAsync_PreservesDiscNumberInCacheEntries`（扫描输出 `Entries` 与持久化写盘均透传 `DiscNumber`） |
| `Tests/Services/JsonContractParityTests.cs`（扩充，3 条不变） | 0 | `LibraryCacheDictionary_SourceGenMatchesReflection` 增加含 `DiscNumber: 2` 的样本条目，校验源生成与反射逐字节一致 |
| `Tests/ViewModels/LibraryGroupingTests.cs`（扩充，22 → 26） | +4 | `NormalizeAlbumTitle_AndDiscOrderOf_HandleSuffixVariantsAndPreserveNonDiscTitles`、`Build_FlatDirectoryWithDiscNumberTags_MergesAndOrdersByDiscThenTrack`、`Build_AlbumTagDiscSuffixes_MergeIntoCleanTitleAndPreserveAlbumKeyInvariant`、`Build_IsMultiDisc_FalseForSingleDiscWithDiscOneTag_TrueWhenSpanningMultipleDiscGroups` |
| `Tests/ViewModels/LibrarySearchTests.cs`（扩充，9 → 10） | +1 | `Search_MultiDiscWithSuffixTags_FindsSingleCleanAlbum`（含 `[Disc 1]` / `[Disc 2]` 后缀的多碟专辑搜索仅命中 1 张干净标题专辑） |
| `Tests/ViewModels/PlaylistsViewModelTests.cs`（扩充，54 → 55） | +1 | `RefreshPlaylist_PreservesDiscNumber_WithoutSpuriousReplaceOrStateChanged`（终审回归：文件夹绑定歌单刷新未变更条目时保持 `DiscNumber` 且零冗余集合替换，新增条目同步透传 `DiscNumber`） |

- 合计默认测试 1 + 1 + 1 + 4 + 1 + 1 = **9**（与 `445 − 436 = 9` 一致）。

---

## 3. 独立静态核对与单文件发布

| 项 | 方法 / 命令 | 实测结果（`c74455f`） |
|---|---|---|
| Core WPF-free | 扫描 `D-player.Core` 下所有 `.cs`/`.csproj`（排除 `bin`/`obj`）匹配 `System\.Windows\|PresentationFramework\|ICollectionView\|CollectionViewSource` | **0 命中**（`WPF_HITS=0`） |
| 零抑制项 | 扫描全仓 `.cs`/`.csproj`/`.props`/`.targets`（排除 `bin`/`obj`/`.git`/`.superpowers`）匹配 `#pragma warning disable\|NoWarn` | **0 命中**（`SUPPRESSION_HITS=0`） |
| 耦合审计 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1` | 退出码 `0`；`M2 cycles` = **`0 cycles`**；`M3 layer violations` = **`0 violations`**；`M4` `IPlaybackService = 23 members`（维持不变）；`M6 registered-but-unconsumed services` = **`none`**；`M5 files >600 LOC` 仍仅为既有 4 个观察项（`PlaylistsViewModel.cs` 836 / `PlaylistViewModel.cs` 760 / `D-player.WinUI\Views\PlayerBar.xaml.cs` 665 / `LibraryViewModel.Scanning.cs` 616），`Views\Controls\LibraryView.xaml.cs` 为 **523 LOC（< 600）** |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | 退出码 `0`；`bin\Release\net11.0-windows\win-x64\publish\D-player.exe` = **3,317,339 bytes**（2026-12-18 19:10:01）；publish 目录共 **4** 个文件（`D-player.exe` 3,317,339 B、`D-player.Core.pdb` 178,356 B、`D-player.pdb` 98,620 B、`appsettings.json` 246 B） |
| Debug 走查产物 | `Get-Item bin\Debug\net11.0-windows\D-player.exe` | **73,728 bytes**（2026-12-18 19:09:17） |

本阶段修改源码文件行数：

| 文件 | LOC |
|---|---|
| `D-player.Core/Models/Track.cs` | 28 |
| `D-player.Core/Models/LibraryCacheEntry.cs` | 18 |
| `D-player.Core/Services/AtlMetadataReader.cs` | 76 |
| `D-player.Core/Services/JsonLibraryCache.cs` | 140 |
| `D-player.Core/Services/LibraryRootScanner.cs` | 152 |
| `D-player.Core/ViewModels/LibraryViewModel.cs` | 431 |
| `D-player.Core/ViewModels/PlaylistsViewModel.cs`（既有 >600 LOC 观察项，仅透传 +5 行） | 837 |
| `D-player.Core/ViewModels/LibraryIdentity.cs` | 125 |
| `D-player.Core/ViewModels/LibraryModels.cs` | 107 |
| `D-player.Core/ViewModels/LibraryGrouping.cs` | 139 |
| `Views/Controls/LibraryView.xaml.cs` | 523 |

---

## 4. 行为与契约摘要（复核速查）

| 项 | 实现要点 |
|---|---|
| `DiscNumber` 透传与老缓存无感升级 | `Track` / `LibraryCacheEntry` 末尾追加可选默认参数 `int? DiscNumber = null`；`AtlMetadataReader` 将 `<= 0` 归一化为 `null`；`JsonLibraryCache.LoadAsync` 按当前请求根目录通过 `JsonDocument` 检查首元素是否存在 `"DiscNumber"` 属性键，缺失时仅对该根返回空列表触发一次后台补读与原子落盘，互不影响同一缓存文件内的其他根目录 |
| 专辑分碟后缀归一化与防误剥守卫 | `LibraryIdentity.NormalizeAlbumTitle` 通过 `[GeneratedRegex]` 识别括号型（`[Disc 1]`、`(CD 02)`、`【碟1】`、`（ディスク 2）`）与分隔符型（`- Disc 2`、`/ CD2`）显式后缀，且严格要求剥离后前缀非空；`"Album One"`、`"Discography"`、`"Disc 1"`、`"[Disc 1]"` 均原样保留 |
| 三级碟序与 `LibraryAlbum.IsMultiDisc` | `LibraryIdentity.DiscOrderOf` 优先级为 `Track.DiscNumber > 0` → 父目录 `DiscFolderPattern` → 原始 `Track.Album` 显式后缀数字 → `0`；`LibraryAlbum.IsMultiDisc` 仅在专辑曲目跨越 `>= 2` 个不同碟组时为 `true`，普通单碟（含全曲标 `DISCNUMBER=1`）为 `false` |
| WPF 分碟头渲染与零偏移交互 | `Views/Controls/LibraryView.xaml(.cs)` 保持 Core 100% WPF-free，以 `LibraryAlbumTrackRow(Index, DiscGroup, Track)` + `AlbumTracksView`（`CollectionViewSource`）+ `ListBox.GroupStyle` 动态开关分碟头；`RefreshTrackIndicator` 改用 `ContainerFromItem(row)`，双击/`Enter` 消费 `row.Index`，右键「加入歌单…」同时兼容 `MediaTrack` 与 `LibraryAlbumTrackRow` |

---

## 5. 实机 GUI 验收（2026-12-18，本机桌面窗口）

执行方式：在仓库外 `%TEMP%\phase33-gui-test\` 编写一次性 PowerShell + `UIAutomationClient` 驱动脚本（走查后已删除临时目录），启动 `bin\Debug\net11.0-windows\D-player.exe`（73,728 bytes），直接对接本机真实 `%LOCALAPPDATA%\D-player\` 旧版 `library-cache.json` 与 `D:\Music` 曲库全链路走查，全程包在 `try / finally` 内。

### 5.1 走查前用户数据保护与按字节还原（SHA-256 校验）

走查前后均确认 `Get-Process D-player` 为 `0` 个进程（`PRE_DPLAYER_PROCS=0`、`LEFTOVER_PROCESSES=0`）；三份用户数据备份至临时目录并在 `finally` 内按字节覆盖还原：

| 文件（`%LOCALAPPDATA%\D-player\`） | 字节大小 | 走查前 SHA-256 | 走查后还原 SHA-256 | 结果 |
|---|---|---|---|---|
| `settings.json` | 954 | `648902A6CCE6FA948E65E53C8784E293F4CE15331BE65762211C9453FC5E29AF` | 同左 | **一致 (`MATCH=True`)** |
| `queue.json` | 13,827 | `97BE4952573466F2863E3ED6F72946EFF0DE602443BD7A2D3D676F15383028DE` | 同左 | **一致 (`MATCH=True`)** |
| `library-cache.json` | 99,570 | `E6750DB3D8EE991B08E616756DD36FCCF1C9D502B57C73C43D4A462DD27807D4` | 同左 | **一致 (`MATCH=True`)** |

### 5.2 五项关键路径走查结果

| # | 验收项 | 结论 | 实测证据与观测读数 |
|---|---|---|---|
| 1 | 老版 `library-cache.json` 一次性自动升级 | **PASS** | 启动前 `LEGACY_CACHE_HAD_DISCNUMBER=False`；启动后后台扫描自动补读 `D:\Music` 标签并原子覆写磁盘缓存，`UPGRADED_CACHE_HAS_DISCNUMBER=True`，状态行稳定为 `20 位艺术家 · 25 张专辑 · 227 首` |
| 2 | 专辑总览页统一合并为单卡 | **PASS** | 共 `25` 张专辑卡片：`834.194` 仅 `1` 张（`834.194 [Disc *]` 拆卡数为 `0`），`幻燈` 仅 `1` 张 |
| 3 | `834.194`（子目录 + `[Disc N]` 标签）详情页分碟 | **PASS** | 分组标题为 `Disc 1, Disc 2`，共 `14` 首，按 Disc 1（`1 忘れられないの`..`7 「聴きたかったダンスミュージック、リキッドルームに」`）→ Disc 2（`1 グッドバイ`..`7 さよならはエモーション`）完整有序排列 |
| 4 | `ヨルシカ - 幻燈`（平铺目录 + `DISCNUMBER` 标签）详情页分碟 | **PASS** | 分组标题为 `Disc 1, Disc 2`，共 `25` 首，严格按 Disc 1（`1 夏の肖像`、`2 都落ち`..`15 アルジャーノン`）→ Disc 2（`1 第一夜`..`10 第十夜`）排列，彻底消除此前 `1, 1, 2, 2` 交错混排 |
| 5 | 普通单碟专辑不显示累赘 `Disc 1` 头 | **PASS** | 打开 `雲を抜け風下へ私だけ`（`1` 首）：`DETAIL_SINGLE_GROUP_COUNT=0`，无任何 `Disc 1` 分组标题 |

---

## 6. 已知边界与观察项

- **仅识别显式分碟后缀**：`NormalizeAlbumTitle` 刻意只剥离末尾括号型/分隔符型 `disc/cd/disk/碟/ディスク + 正整数` 后缀且要求前缀非空；自定义非标准分卷命名（如 `"Album Part I"` / `"Album Side A"`）仍保持原样以免误并两张独立专辑。
- **单碟 `DISCNUMBER=1` 抑制分组头**：当专辑全部曲目归属同一碟组（如全 `0` 或全 `1`）时 `IsMultiDisc = false`，界面保持简洁单列表。
- **`D-player.WinUI` 壳冻结**：本阶段零文件改动，仅由门禁 3 持续验证 0 警告 0 错误编译通过。

---

## 7. 结论

- Phase 33 音乐库多碟专辑统一归并与详情页分碟展示**完整达成设计目标**：内嵌 `DiscNumber` 读取与按根老缓存升级、分碟后缀归一化与防误剥守卫、三级 `DiscOrderOf`、`LibraryAlbum.IsMultiDisc` 与 WPF `GroupStyle` 详情分碟视图均已落地并验收。
- `verify-gates.ps1 -Full -Audio` 全关通过（0/0、**445 默认 + 6 真实音频 = 451**、0/0），耦合审计 `0 cycles / 0 violations / M4 IPlaybackService = 23 / M6 = none`，`LibraryView.xaml.cs = 523 LOC (< 600)`，Core 100% WPF-free，全仓零抑制项，Release 单文件发布自检通过（`D-player.exe` **3,317,339 bytes**，4 文件）。
- 本机实机 GUI 5 项全链路走查全部通过（覆盖老缓存自动升级、`834.194`、`幻燈` 与单碟专辑），用户 `%LOCALAPPDATA%\D-player\` 三份 JSON 已按字节还原且 SHA-256 100% 一致，残留进程为 `0`。
