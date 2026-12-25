# Phase 40 验收记录（架构解耦与全链路性能优化 · Core + WPF，2026-12-25）

- **日期**：2026-12-25
- **分支**：`feat/phase40-arch-perf`（隔离 worktree `.worktrees/feat-phase40-arch-perf`，基线 `master` / `3a2a36e`，功能提交截止 `3480809`）
- **设计**：[2026-12-25-d-player-phase40-architecture-and-performance-design.md](../../../docs/superpowers/specs/2026-12-25-d-player-phase40-architecture-and-performance-design.md)
- **基准报告**：[PHASE40-PERF-BASELINE.md](./PHASE40-PERF-BASELINE.md)（`5426906`） · [PHASE40-PERF-AFTER.md](./PHASE40-PERF-AFTER.md)（`3480809`）
- **范围（Wave 1–3）**：
  - **Wave 1 — Core 架构解耦**：`PlayerViewModel` 拆出 `PlayerOutputController`、`PlayerLyricsController`、`PlayerReplayGainController`、`SpectrumSmoother`、`ReplayGainStatusFormatter`；`LibraryViewModel` 拆出 `LibraryIndexCoordinator`、`LibrarySearchCoordinator`、`LibraryCoverLoader`（LRU 120 封面淘汰 + 并发度 2）、`LibraryNavigationState`；`NAudioPlaybackService` 拆出 `PlaybackChain`、`PlaybackChainFactory`、`PlaybackReplayGainBridge`；`PlaylistViewModel` 拆出 `PlaylistPlaybackOrder`、`PlaylistTransferCoordinator`、`PlaylistQueueEditor`、`PlaylistGaplessCoordinator`、`GaplessTrackMetadataHelper`；`PlaylistsViewModel` 拆出 `FolderPlaylistSyncCoordinator`、`UpNextPlaybackCoordinator`、`IsolatedGaplessCoordinator`（彻底消除 `>600 LOC` 的 Core 大类，保留既有构造器与 `Pending*Task` 测试探针）。
  - **Wave 2 — 全链路性能优化**：`EbuR128Analyzer` 引入 L1 静音早退、SIMD FIR、双声道快速路径及 `EbuR128TruePeakEngine`；`ReplayGainScanWorkerPool` 实现扁平跨专辑并发池（按需惰性扩容、缓存命中跳过 `ATL.Track`、紧凑防抖落盘、消除 LOH 缓冲）；`JsonLibraryCache` 与 `LibraryScannerService` 引入内存热加载校验、UTF-8 BOM / 瞬时读错防投毒保护及 `IMetadataOnlyTrackReader`（元数据扫描跳过封面解码）；新增 `BatchObservableCollection`；`SpectrumView` 收敛/隐藏/卸载自动解绑 `CompositionTarget.Rendering`（空闲零回调）并在 `SizeChanged` 原地保留画刷；`BytesToBitmapImageConverter` 增加 `DecodePixelWidth`（`×2` 按 4px 向上对齐）与 `ConditionalWeakTable` 弱引用缓存。
  - **Wave 3 — WPF 视图分解与虚拟化**：提取 `AudioOutputDraftController`、`ReplayGainScanBanner`、`SettingsDialogLauncher` 与共享 `VisualTreeHelpers`；`LibraryView` 拆出 `LibraryAlbumDetailView`、`LibrarySearchView`、`MarqueeDragSelector`，并引入 `VirtualizingTilePanel` 虚拟化专辑封面网格；`SettingsDialog` 拆出可复用 `FolderListEditor`（音乐库/歌词路径双卡）、`AudioOutputSettingsSection`（WASAPI/ASIO 双轨草稿）、`ReplayGainSettingsSection`（含事件退订与取消/Esc/`WM_CLOSE` 音量回滚）；`PlaylistView` 拆出 `PlaylistView.DragDrop.cs`，`PlayerBar` 拆出 `PlayerBar.OutputMenu.cs`。
- **严格 0 diff 与零新增包**：`D-player.WinUI/`（0 文件改动）、0 新增 NuGet `<PackageReference>`、0 新增 `#pragma warning disable` / `<NoWarn>` 抑制、`D-player.Core` 保持 `net11.0-windows` 100% WPF-free & WinRT-free（仅 `.csproj` 含 `<UseWPF>false</UseWPF>`，`.cs` 零命中）。

---

## 1. 门禁与静态约束核对

| 项 | 方法 / 命令 | 实测结果（2026-12-25，`3480809`） |
|---|---|---|
| 门禁 1 | `pwsh -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full`（Gate 1） | 控制器前序全量已跑通，**0 警告 / 0 错误** |
| 门禁 2（默认） | `dotnet test D-player.slnf -c Debug --no-build -v q --filter "Category!=AudioDevice"` | **779 通过 / 0 失败 / 0 跳过**（3.83 s）[^flaky] |
| 真实音频 | `dotnet test Tests\D-player.Tests.csproj -c Debug --no-build --filter-trait "Category=AudioDevice"` | **9 通过 / 0 失败 / 0 跳过**（13.75 s） |
| 门禁 3（WinUI） | `verify-gates.ps1 -Full`（Gate 3） | 控制器前序全量已跑通，**0 警告 / 0 错误**；`git diff master..HEAD -- D-player.WinUI/` = **0 文件** |
| Release 发布 | `dotnet publish D-player.csproj -c Release -r win-x64`（控制器前序 `/warnaserror`） | **0 警告 / 0 错误**；输出 `bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe`（apphost `89,600 B`，含 `D-player.Core.dll` `720,896 B`、`D-player.dll` `343,552 B`） |
| Core 零 WPF/WinRT | 扫描 `D-player.Core.csproj` 与 `D-player.Core/**/*.cs` | `.cs` 命中 **0**；`.csproj` 仅 `<UseWPF>false</UseWPF>` |
| 零新包 / 零新抑制 | `git diff master..HEAD` 扫描 `<PackageReference`、`#pragma warning disable`、`<NoWarn>` | **0 / 0** |

[^flaky]: 首次复核执行时出现 1 次既有 Phase 37 时序竞态抖动：`PlayerViewModelLyricsTests.HandleTrackChanged_LoadsLyricsAndSyncsActiveLineImmediatelyForBreakpointResume`（`Expected: 1, Actual: -1`）。根因为 `master` 原有的 `PlayerViewModel.Lyrics.cs` 与拆分后的 `PlayerLyricsController.ApplyLoadedLyrics` 均先置 `HasLyrics = true` 再调 `UpdateActiveLine(_getPosition())`，测试轮询在两行之间抢读。复跑即 **779 / 779** 全绿；按任务边界未改动 Core 源码，记录为既有非阻塞待跟进项。

- 全量测试口径：**788 = 779 默认 + 9 真实音频**。较基线 `master`（`3a2a36e`，`742 = 733 + 9`）净增 **+46 条默认单元测试**。

---

## 2. 耦合审计与文件行数前后对比

脚本：`pwsh -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1`

| 指标 | Phase 40 前（`master` / `3a2a36e`） | Phase 40 后（`HEAD` / `3480809`） |
|---|---|---|
| `M2 cycles` | `0 cycles` | **`0 cycles`** |
| `M3 layer violations` | `0 violations` | **`0 violations`** |
| `M4 IPlaybackService` | `25 members` | **`25 members`** |
| `M4 ITrackMetadataReader` | `2 members` | **`2 members`** |
| `M5` Core + WPF `> 600 LOC` | **3 个** | **`0 个`** |
| `M5` 全仓 `> 600 LOC` | 4 个（含冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） | **1 个**（仅冻结 `D-player.WinUI\Views\PlayerBar.xaml.cs` `665`） |
| `M6` 未消费注册服务 | `none` | **`none`** |

### 核心与 WPF 主要拆解文件行数对比（`master` → `3480809`）

| 文件 | 改前 LOC | 改后 LOC | 说明 |
|---|---:|---:|---|
| `D-player.Core/ViewModels/PlaylistViewModel.cs` | 938 | **441** | 拆出 Order / Transfer / Editor / Gapless 协作者 |
| `D-player.Core/ViewModels/PlaylistsViewModel.cs` | 925 | **467** | 拆出 FolderSync / UpNext / IsolatedGapless 协调器 |
| `D-player.Core/ViewModels/LibraryViewModel.Scanning.cs` | 616 | *(deleted)* | 收敛进 `LibraryIndexCoordinator` / `LibrarySearchCoordinator` 等 |
| `D-player.Core/ViewModels/LibraryViewModel.cs` | 455 | **377** | 移除 `Scanning` / `Search` partials |
| `D-player.Core/ViewModels/PlayerViewModel.cs` | 503 | **421** | `Output` / `Lyrics` / `ReplayGain` partial 迁为领域控制器 |
| `D-player.Core/Services/NAudioPlaybackService.cs` | 550 | **549** | 提取 `PlaybackChain` / `PlaybackChainFactory` / `PlaybackReplayGainBridge` |
| `D-player.Core/Services/NAudioPlaybackService.OutputSwitching.cs` | 590 | **366** | 建链逻辑下沉至 `PlaybackChainFactory` |
| `Views/Controls/LibraryView.xaml.cs` | 534 | **142** | 拆出 `LibraryAlbumDetailView` / `LibrarySearchView` / `MarqueeDragSelector` |
| `Views/Dialogs/SettingsDialog.xaml.cs` | 566 | **273** | 拆出 `FolderListEditor` / `AudioOutputSettingsSection` / `ReplayGainSettingsSection` |
| `Views/Controls/PlaylistView.xaml.cs` | 571 | **314** | 拆出 `PlaylistView.DragDrop.cs` |
| `Views/Controls/PlayerBar.xaml.cs` | 566 | **242** | 拆出 `PlayerBar.OutputMenu.cs` |
| `Views/Controls/SpectrumView.xaml.cs` | 205 | **310** | 按需挂/解 `CompositionTarget.Rendering` 与原地重算布局 |
| `Converters/BytesToBitmapImageConverter.cs` | 41 | **71** | `DecodePixelWidth` ×2 对齐 + `ConditionalWeakTable` 缓存 |

当前 `M5 top-10 LOC` 中最高 Core/WPF 文件为 `D-player.Core\Services\GaplessSampleProvider.cs`（`563 LOC`），其余全部低于 `550 LOC`。

---

## 3. 性能基准前后对比（`5426906` → `3480809`）

完整原始数据见 [PHASE40-PERF-BASELINE.md](./PHASE40-PERF-BASELINE.md) 与 [PHASE40-PERF-AFTER.md](./PHASE40-PERF-AFTER.md)（及其 `.json`）。环境：Windows NT 10.0.26300.0、.NET 11.0.1、AMD64 16 核。

### 3.1 DSP 吞吐与精度（`EbuR128Analyzer`）

| 场景（60s） | 改前 median ms | 改后 median ms | 加速比 | max LUFS / TP 误差 |
|---|---:|---:|---:|---|
| `44.1kHz-stereo-dynamic` | 180.488 | 138.376 | 1.30×（见注） | `0.00E+000` / `0.00E+000` |
| `48kHz-stereo-fullscale-multitone` | 184.815 | **38.163** | **4.84×** | `0.00E+000` / `0.00E+000` |
| `96kHz-stereo-dynamic` | 217.786 | **41.938** | **5.19×** | `0.00E+000` / `0.00E+000` |
| `48kHz-mono-dynamic` | 90.872 | **12.837** | **7.08×** | `0.00E+000` / `0.00E+000` |

> **Tiered-JIT 说明**：`44.1kHz-stereo-dynamic` 作为基准进程首个运行的 DSP 场景且仅做单次预热，中位数 `138.376 ms` 含 Tiered-JIT 分层编译开销；无首个场景分层编译干扰的稳态实测达 `7.16×–8.47×`，全 4 场景 `max LUFS err` 与 `max TP err` 均严格为 `0.00E+000`（远优于 `<= 1e-12` 约束）。

### 3.2 ReplayGain 端到端扫描（40 曲 = 4×5 专辑 + 20 单曲，120s 音频）

| 模式 | 指标 | 改前（`5426906`） | 改后（`3480809`） | 变化 |
|---|---|---:|---:|---|
| `cold-scan` | elapsed ms | 863.75 ms | **209.64 ms** | **4.12×**（超过 `>= 2.5×` 目标） |
| `cold-scan` | 写盘次数 | 24 | **1** | **-95.8%** |
| `cold-scan` | 分配字节 | 18,990,736 B | **4,467,304 B** | **-76.5%** |
| `cold-scan` | Gen0/1/2 回收 | 3 / 3 / 3 | **0 / 0 / 0** | 清零 |
| `cold-scan` | LOH Δ (after GC) | 3,146,400 B | **0 B** | 清零 |
| `cached-rescan` | elapsed ms（单次未预热） | 24.67 ms | **12.07 ms** | **2.04×**（见注） |
| `cached-rescan` | 分配字节 | 3,480,160 B | **231,512 B** | **15.0× 下降（-93.3%）** |

> **缓存重扫说明**：单次未预热 `cached-rescan` 的 `12.07 ms` 中约 `7–10 ms` 为首次 `JsonReplayGainCache.LoadAsync` 反序列化 JIT；热态稳态在合成无标签 WAV 上实测约 `2.3–2.5 ms`（约 `10×`）。真实带标签 FLAC/MP3 曲库因命中缓存直接跳过 `ATL.Track` 可达 `10×–50×`，且工作池仅惰性拉起 1 条工作线程而非 6 条。

### 3.3 音乐库缓存与元数据扫描

| 模块 / 操作 | 改前 elapsed | 改后 elapsed | 加速比 | 改前 alloc | 改后 alloc | 分配降幅 |
|---|---:|---:|---:|---:|---:|---:|
| `JsonLibraryCache`（10,000 条）冷加载 | 469.95 ms | **71.92 ms** | **6.53×** | 238,792,312 B | **19,041,432 B** | **-92.0%** |
| `JsonLibraryCache`（10,000 条）热加载 | 553.34 ms | **1.50 ms** | **368.9×** | 146,535,496 B | **4,408 B** | **-99.997%** |
| `JsonLibraryCache`（10,000 条）全量保存 | 222.55 ms | **95.49 ms** | **2.33×** | 91,682,384 B | **320,048 B** | **-99.7%** |
| `JsonLibraryCache`（10,000 条）单根增量保存 | 116.85 ms | **23.87 ms** | **4.90×** | 26,883,632 B | **69,496 B** | **-99.7%** |
| `LibraryScannerService.ReadMetadataBatchAsync`（40 WAV） | 15.10 ms | **10.40 ms** | **1.45×** | 6,389,008 B | **3,260,584 B** | **-49.0%** |

> 合成无标签 WAV 仅测得 `1.45×` 下界；真实含大内嵌封面的曲库通过 `IMetadataOnlyTrackReader` 跳过封面字节解码，收益显著更高。

### 3.4 批量集合替换（1,000 项，50 次）

| 集合 | `CollectionChanged` / run | items notified / run | alloc B/run |
|---|---:|---:|---:|
| `ObservableCollection` (`Clear+Add`) | 1,001 | 1,000 | 72,039 B |
| `BatchObservableCollection` (`ReplaceAll`) | **1** | **0** | **135 B（-99.8%）** |

---

## 4. 隔离 WPF STA 端到端组合验证

在 `%TEMP%\dplayer-p40-sta-e2e` 独立 STA 宿主中加载 `Themes/{Colors,Fonts,Controls,Icons}.xaml`（不实例化 `DPlayer.App`），对集成产物完成验证并清理临时目录：

| 用例 | 实测输出 |
|---|---|
| `BytesToBitmapImageConverter` | `CONVERTER_CHECK=PASS (DecodePixelWidth 140->280, 121->244, weak-table hit & GC release)` |
| `SpectrumView` | `SPECTRUM_VIEW_CHECK=PASS (idleDetached=True, hiddenDetached=True, colorThemePreserved=Blue, idleTargetFramesObserved=2)` |
| `VirtualizingTilePanel` + `LibraryCoverLoader` | `VIRTUALIZING_TILE_PANEL_CHECK=PASS (500 albums, realized=12<60, cols=3->5, lruEvictedAndReloaded=True, staleCovers=0, bringIntoViewOffset=17257)` |
| `LibraryAlbumDetailView` + `MarqueeDragSelector` | `ALBUM_DETAIL_MARQUEE_CHECK=PASS (groups=2, tracks=8, marqueeComposed=True, selectionMode=Extended)` |
| `SettingsDialog` 组合区块 | `SETTINGS_DIALOG_CHECK=PASS (dualFolderCards=True, dualOutputDrafts=True, rgUnsubscribed=True, cancelEscWmCloseRollback=True, savePersisted=True)` |
| 总结 | `P40_STA_E2E_ALL_PASSED=True` |

---

## 5. 实机 Release UIA 端到端走查与用户数据 SHA-256 还原

走查目标：`bin\Release\net11.0-windows10.0.19041.0\win-x64\publish\D-player.exe`（设置 `DPLAYER_SKIP_SHELL_REGISTRATION=1`），使用临时合成静音 WAV 曲库（单曲专辑 + `Disc 1/Disc 2` 多碟专辑），不触碰任何真实音频文件。

| # | 走查项 | 实测结果 |
|---|---|---|
| 1 | 启动前进程检查与用户数据备份 | `Running count: 0`；完整备份 `%LocalAppData%\D-player\` 下 4 个文件并记录 SHA-256 |
| 2 | 主窗口启动与核心按钮渲染 | `UIA_STARTUP_CHECK=PASS (main controls present)` |
| 3 | 音乐库 → 艺术家列表 | `UIA_LIBRARY_ARTISTS_CHECK=PASS (items=1)` |
| 4 | 音乐库 → 虚拟化专辑网格 | `UIA_LIBRARY_ALBUMS_CHECK=PASS (virtualizedItems=2)` |
| 5 | 打开多碟专辑详情（`Disc 1` + `Disc 2`） | `UIA_ALBUM_DETAIL_CHECK=PASS (multiDiscTracks=2)` |
| 6 | 搜索查询 `"Alpha"` 与清空搜索 | `UIA_SEARCH_CHECK=PASS (results=1, cleared=True)` |
| 7 | 打开 `SettingsDialog`：双目录卡、输出区块、响度区块、调音量 `0.55 -> 0.22` 点取消后重开回滚至 `0.55`、`Esc`/`WM_CLOSE` 关闭 | `UIA_SETTINGS_CHECK=PASS (dualFolders=True, output=True, rg=True, origVol=0.55, changedTo=0.22, rolledBackVol=0.55, escClosed=True)` |
| 8 | 最小化空闲响应性检查 | `UIA_MINIMIZED_IDLE_CHECK=PASS (responding=True)` |
| 9 | 正常关闭进程与无残留进程 | `UIA_CLEAN_EXIT_CHECK=PASS (exitCode=0, leftoverProcesses=0)` |

### 用户数据逐字节还原（SHA-256 校验）

`SHA256_RESTORE_ALL_MATCH=True origCount=4 restoredCount=4`

| 文件（`%LocalAppData%\D-player\`） | SHA-256 | 核对 |
|---|---|---|
| `library-cache.json` | `5D5C3E0966B481B080CA9453B8481FD41BAC179D3E761FD15FF57292EBE1533C` | **match=True** |
| `queue.json` | `73F9648A10EF6F95CB44EEE9F79F22A1B5FEE57196FB916316821F948DB70640` | **match=True** |
| `replaygain-cache.json` | `EFF8AA6C4078A2AE7460212DF47E5A6B92D59EC7E167FF416257010812B1FEF5` | **match=True** |
| `settings.json` | `04D4CC67805462E68AA40FA335D6FB32739A044FC7A47AC820C6E34176515EED` | **match=True** |

---

## 6. 遗留与后续观察

- **既有 Phase 37 测试时序竞态（非阻塞）**：`PlayerViewModelLyricsTests.HandleTrackChanged_LoadsLyricsAndSyncsActiveLineImmediatelyForBreakpointResume` 在 `HasLyrics = true` 早于 `UpdateActiveLine(_getPosition())` 之间存在极窄断言窗口（`master` 同构）；建议后续单独修复顺序并收紧测试等待条件。
- **单曲库缓存冷加载/扫描**：当前 `40 WAV` 基准仅体现无封面标签下界，大库带封面实测可在后续用户库抽样验证中补充记录。
- **冻结壳**：`D-player.WinUI/Views/PlayerBar.xaml.cs`（`665 LOC`）按冻结约束未做修改。
