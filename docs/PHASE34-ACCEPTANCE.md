# Phase 34 验收记录（同规格音频采样级无缝播放 · Gapless Playback，Core，2026-12-18）

- 日期：2026-12-18
- 分支：`feat/phase34-gapless-playback`（隔离 worktree `.worktrees/phase34-gapless-playback`，基线 `master` / `cf2ae53`）
- 本阶段代码提交区间：`cf2ae53..b822b94`（6 条，含 `0748d3a` 链头无锁拼接器 `GaplessSampleProvider` / `b1a383a` 播放服务无缝预装集成与真实 WASAPI 测试 / `125d0d8` 队列全模式无缝编排 / `0a55477` 随机切歌去重单测确定性加固 / `937186f` 初版验收文档 / `b822b94` 终审修复启动库队列缓存回填、热切输出精确一次切槽发布、`Stop()` 抢占窗口、停机改队列重装、锁内 `DetachNext` 与跨歌单/换专辑旧索引清理及 +6 条回归测试；终审文档同步提交另计）
- 本轮验收测量点：**`b822b94`（干净已提交工作树，无产品/测试代码改动）**；本文档自身的提交另计
- 设计：[2026-12-18-d-player-phase34-gapless-playback-design.md](./superpowers/specs/2026-12-18-d-player-phase34-gapless-playback-design.md)
- 范围：`D-player.Core`（`GaplessSampleProvider` 链头无锁拼接器与 Pin 计数 `GaplessSlot`、`IPlaybackService` 窄扩展 `SetNextTrackAsync(Track?)` + `GaplessTransitioned`、`NAudioPlaybackService.Gapless.cs` 版本化预装与热切/补挂自动重装、`PlaylistViewModel.Gapless.cs` 与 `PlaylistsViewModel` 全模式/实时队列编排）+ **+25 条默认单元测试 + +2 条真实 WASAPI 音频设备测试**；`D-player.WinUI` 壳与 WPF `Views/` 均零文件改动（仅门禁 3 零警告编译通过）
- **本文档覆盖全量门禁、独立静态核对、Release 单文件发布自检与本机实机 GUI 走查（§5）。GUI 于 2026-12-18 在 `bin\Debug\net11.0-windows\D-player.exe` 上通过 UIAutomation 实测同规格双曲无缝切歌与状态同步，三份用户数据已按字节还原并完成 SHA-256 核对。**

---

## 1. 门禁读数

入口：`powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio`，末行：

```text
all requested steps passed.
```

| 关 | 命令 | 实测（2026-12-18，`b822b94`） |
|---|---|---|
| 门禁 1 | `dotnet build D-player.slnf -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（6.35 s） |
| 门禁 2 | `dotnet test D-player.slnf -c Debug -v q --filter Category!=AudioDevice` | **472 通过 / 0 失败 / 0 跳过**（含终审 +6 条回归测试） |
| 音频 | `dotnet test D-player.slnf -c Debug -v q --filter Category=AudioDevice` | **8 通过 / 0 失败 / 0 跳过**（含共享 + 独占无缝衔接实测） |
| 门禁 3 | `dotnet build D-player.WinUI/D-player.WinUI.csproj -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（13.80 s） |

- 全量测试口径：**480 = 472 默认 + 8 真实音频**。Phase 33 收官基线为 `453 = 447 默认 + 6 真实音频`，本阶段默认测试 **+25**、真实音频集成测试 **+2**（逐条见 §2）。
- 测试命令未加 `--nologo`（MTP 不识别 `--nologo`，会导致零测试运行并返回退出码 8）。
- 门禁 1/3 的 0 警告是在全仓零 `#pragma warning disable` / `NoWarn` 前提下取得的（§3 核对）。

---

## 2. 新增与扩充测试清单（+25 默认 + 2 真实音频 = +27）

| 文件 | 新增 | 用例 / 变更 |
|---|---|---|
| `Tests/Services/GaplessSampleProviderTests.cs`（新建，5 条） | +5 默认 | `Read_TwoCompatibleTracks_ConcatenatesAcrossPartialBoundaryWithZeroSilenceGap`、`Read_PartialTailAndUltraShortMiddleTrack_ConcatenatesSampleAccuratelyAcrossThreeTracksInSingleBuffer`、`TryArmNext_IncompatibleSampleRateOrChannels_ReturnsFalseWithoutTakingOwnership`、`ReplaceNext_ClearNext_AndDispose_ReleaseUnconsumedAndActiveSourcesExactlyOnce`、`ConcurrentPinOperations_DuringSlotTransition_NeverAccessDisposedSource` |
| `Tests/Services/NAudioPlaybackServiceGaplessTests.cs`（新建，7 条） | +7 默认 | `GaplessTransition_CompatibleNextTrack_StreamsWithoutStoppingOutputOrTrackEnded_AndFiresOrderedEvents`、`SetNextTrackAsync_FormatMismatchOrCorruptNextFile_DisarmsQuietlyAndFallsBackToTrackEnded`、`SwitchOutputAsync_AndHeadlessPlayAttach_ReArmDesiredNextTrackAndTransitionGaplessly`、`Stop_AfterAudioThreadSlotHandoffBeforeUiDrain_StillPublishesTransitionedTrackAtZeroPosition`、`RapidSetNextTrackAndLoadAsync_CancelsAndDisposesSupersededPreloadsWithoutLeak`；终审回归：`SwitchOutputAsync_AfterAudioThreadSlotHandoffBeforeUiDrain_StillPublishesTransitionedTrackOnce`、`Play_AfterStopAndQueuedSetNextTrack_ReArmsDesiredNextTrackAndTransitionsGaplessly` |
| `Tests/Services/NAudioPlaybackServiceConcurrencyTests.cs`（扩充，4 → 6，`Category=AudioDevice`） | +2 音频 | `GaplessTransition_SharedMode_TwoSameFormatWavs_AdvancesWithoutOutputErrorAndEndsOnSecondTrack`、`GaplessTransition_ExclusiveMode_TwoSameFormatWavs_AdvancesWithoutOutputErrorAndEndsOnSecondTrack` |
| `Tests/ViewModels/PlaylistViewModelGaplessTests.cs`（新建，13 条） | +13 默认 | `SequentialAndRepeatList_ArmsNextTrackOnPlay_AndChainsGaplessTransitionsWithPreloadedAlbumArt`、`RepeatOne_ArmsCurrentTrackAndLoopsGaplesslyWithoutChangingIndex`、`ShuffleMode_PreDrawsCandidateWithoutPollutingHistory_AndReEvaluatesOnShuffleOrRepeatToggle`、`RemoveTrack_BeforeCurrent_KeepsArmedDecoderWithoutReload_AndAdvancesOnGaplessTransition`、`RemoveTrack_ArmedNextTrack_RebindsToSubsequentTrackOrClears`、`MoveTracks_AndSortBy_CoalesceBatchAndUpdateArmedNextTrackOnce`、`StartupHeadlessResume_WhenPlayerEntersPlaying_ArmsNextTrackAutomatically`、`ManualPlayTrackAtAsync_DuringMetadataReadWindow_IgnoresStaleGaplessTransitionedFromPreviousSession`、`FallbackTrackEnded_WhenGaplessNotArmed_AdvancesNormallyAndConsumesPlannedShuffle`；终审回归：`StartupLibraryResume_ApplyCachedMetadataBeforeRestoreAndPlay_StillArmsSecondTrack`、`StopPreemptingGaplessTransition_StateChangedStoppedBeforeGaplessTransitioned_StillAdvancesIndexWithoutSpuriousPreload`、`Stop_ThenQueueEditAndPlay_ArmsUpdatedNextTrackWithoutStaleSkip`、`PlayLibraryTracksAsync_AndCrossPlaylistSwitch_DoNotSpuriouslyPreloadStaleCurrentIndex` |

- 另同步扩展 `Tests/TestSupport/FakeWavePlayer.cs`（记录 `WaveProvider`）与 `Tests/TestSupport/FakeAudioSource.cs`（可选有限样本序列重载，保持既有无限静音构造器 100% 兼容）。
- 合计默认测试 5 + 7 + 13 = **25**（`472 − 447 = 25`），音频测试 **+2**（`8 − 6 = 2`）。

---

## 3. 独立静态核对与单文件发布

| 项 | 方法 / 命令 | 实测结果（`b822b94`） |
|---|---|---|
| Core WPF-free | 扫描 `D-player.Core` 下所有文件（排除 `bin`/`obj`）匹配 `System\.Windows\|PresentationFramework\|ICollectionView\|CollectionViewSource` | **0 命中**（`WPF_HITS=0`） |
| 零抑制项 | 扫描全仓 `.cs`/`.csproj`/`.props`/`.targets`（排除 `bin`/`obj`/`.git`/`.superpowers`）匹配 `#pragma warning disable\|NoWarn` | **0 命中**（`SUPPRESSION_HITS=0`） |
| 耦合审计 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1` | 退出码 `0`；`M2 cycles` = **`0 cycles`**；`M3 layer violations` = **`0 violations`**；`M4` `IPlaybackService = 25 members`（23 → 25）；`M6 registered-but-unconsumed services` = **`none`**；`M5 files >600 LOC` 仍仅为既有 4 个历史观察项，零新增 `> 600 LOC` 文件 |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | 退出码 `0`；`bin\Release\net11.0-windows\win-x64\publish\D-player.exe` = **3,330,651 bytes**（2026-12-19 00:05:26）；publish 目录共 **4** 个文件（`D-player.exe` 3,330,651 B、`D-player.Core.pdb` 183,920 B、`D-player.pdb` 98,616 B、`appsettings.json` 246 B） |
| Debug 走查产物 | `Get-Item bin\Debug\net11.0-windows\D-player.exe` | **73,728 bytes**（2026-12-18 23:53:07） |

本阶段新增及修改源码文件行数（以 `[System.IO.File]::ReadAllLines` 精确统计，均符合核心 `< 600 LOC` 红线）：

| 文件 | LOC |
|---|---|
| `D-player.Core/Services/GaplessSampleProvider.cs`（新建） | 338 |
| `D-player.Core/Services/NAudioPlaybackService.Gapless.cs`（新建） | 205 |
| `D-player.Core/Services/NAudioPlaybackService.cs`（精简委托，538 → 536） | 536 |
| `D-player.Core/Services/NAudioPlaybackService.OutputSwitching.cs`（精简委托，560 → 558） | 558 |
| `D-player.Core/Services/IPlaybackService.cs` | 100 |
| `D-player.Core/ViewModels/PlaylistViewModel.Gapless.cs`（新建） | 323 |
| `D-player.Core/ViewModels/PlaylistViewModel.cs`（既有 >600 LOC 观察项） | 817 |
| `D-player.Core/ViewModels/PlaylistsViewModel.cs`（既有 >600 LOC 观察项） | 879 |

---

## 4. 行为与契约摘要（复核速查）

| 项 | 实现要点 |
|---|---|
| 链头无锁拼接器 `GaplessSampleProvider` | 位于 `EqualizerSampleProvider` 之前，单次 `Read(Span<float>)` 内循环处理分包读（仅 `read == 0` 判 EOF）、零静音填充帧连续跨曲（支持极短过场曲三连穿透）；槽位以原子 `_pinCount` 保护并发 `TryGetCurrentTime` / `TrySeek` / `SnapshotActiveState` 与退役释放互斥；切槽瞬间在音频线程同步调用回调以维持 `_syncContext.Post` FIFO 顺序，底层 COM 解码器释放卸载到 `ThreadPool.UnsafeQueueUserWorkItem` |
| `IPlaybackService` 窄扩展与服务层代际隔离 | 仅新增 `SetNextTrackAsync(Track?)` 与 `GaplessTransitioned`（23 → 25 成员，0 新 DI 服务）；异规格或损坏下一曲在线程池静默释放并撤回预装槽、绝不抛异常也不触发 `PlaybackError`，曲尾自然回退 `TrackEnded`；`_consumedNextTrackVersion` 防止切槽瞬间热切输出重复重装已播曲目；`SwitchOutputAsync` 与无输出待命 `AttachOutputAndPlayAsync` 自动保留并重装期望下一曲；UI 派发按 `PositionChanged(0) → DurationChanged → TrackChanged → GaplessTransitioned` 单批次发送，刻意不过滤 `StopRequested` 以防切槽后立即 `Stop()` 造成 UI 与新曲错位 |
| 队列层全模式协调与独立 `_gaplessSessionToken` | 与 `_playToken` 解耦，曲中删改非当前曲不误杀合法 `GaplessTransitioned` 且同路径不重开解码器；完整覆盖顺序、列表循环、单曲循环、随机预抽签（不提前污染 `_shuffleHistory`，`ToggleShuffle` 先清查看歌单与出声歌单历史再刷新）、启动断点续播 `StateChanged(Playing)` 补装与 `StateChanged(Stopped)` 同步清本地跟踪；`RemoveTrack` / `MoveTracks` / `SortBy` / `ApplySnapshot` / `PlayLibraryTracksAsync` 均走批量抑制合并刷新一次；预装前异步预读 `AlbumArt` 并抑制元数据集写回自激 |

---

## 5. 实机 GUI 验收（2026-12-18，本机桌面窗口）

执行方式：在仓库外 `%TEMP%\phase34-gui-test\` 运行一次性 PowerShell + `UIAutomationClient` 驱动脚本（走查后已删除临时目录），生成两首同规格不同时长静音 WAV（`48000 Hz / 2 ch`，曲 1 `track1-gapless.wav` 3 秒、曲 2 `track2-gapless.wav` 4 秒），写入临时测试歌单与默认 WASAPI 共享配置，启动 `bin\Debug\net11.0-windows\D-player.exe`（73,728 bytes），全程包在 `try / finally` 内。

### 5.1 走查前用户数据保护与按字节还原（SHA-256 校验）

走查前后均确认 `Get-Process D-player` 为 `0` 个进程（`PRE_DPLAYER_PROCS=0`、`LEFTOVER_PROCESSES=0`）；三份用户数据备份至临时目录并在 `finally` 内按字节覆盖还原：

| 文件（`%LOCALAPPDATA%\D-player\`） | 字节大小 | 走查前 SHA-256 | 走查后还原 SHA-256 | 结果 |
|---|---|---|---|---|
| `settings.json` | 954 | `648902A6CCE6FA948E65E53C8784E293F4CE15331BE65762211C9453FC5E29AF` | 同左 | **一致 (`MATCH=True`)** |
| `queue.json` | 13,827 | `97BE4952573466F2863E3ED6F72946EFF0DE602443BD7A2D3D676F15383028DE` | 同左 | **一致 (`MATCH=True`)** |
| `library-cache.json` | 105,228 | `5D5C3E0966B481B080CA9453B8481FD41BAC179D3E761FD15FF57292EBE1533C` | 同左 | **一致 (`MATCH=True`)** |

### 5.2 走查结果

| # | 验收项 | 结论 | 实测证据与观测读数 |
|---|---|---|---|
| 1 | 启动并点击播放栏 `▶` 按钮起播曲 1 | **PASS** | `CLICKED_PLAY=True`，观测到曲 1 时长显示 `0:03`（`SAW_TRACK1_DUR_003=True`） |
| 2 | 曲 1 自然播完后无缝切入曲 2 且持续推进 | **PASS** | 于 `23:54:41.519` 观测到总时长无缝切换为 `0:04`（`SAW_TRACK2_DUR_004=True`）且播放进度连续推进（`SAW_TRACK2_PROGRESS=True`） |
| 3 | 全程无错误弹窗且曲 2 队尾自然停止 | **PASS** | `ERROR_MODAL_COUNT=0`，关闭前保存的 `LastPlayedPath` 准确指向 `...\phase34-gui-test\track2-gapless.wav`（注：UIA 走查观测端到端桌面 UI 表现，无缝通道与 `GaplessTransitioned` 触发本身由 §2 中 2 条真实 WASAPI 共享/独占 `Category=AudioDevice` 测试与确定性服务/队列测试直接断言，两者互补形成闭环） |

---

## 6. 已知边界与观察项

- **有损编码器延迟与尾帧填充（选项 A）**：本阶段聚焦管线层 0 静音填充帧不断流拼接，无损 `.flac` / `.wav` 达成严格听感零缝；有损 `.mp3` / `.aac` / `.wma` 同样消除流拆建与外置 DAC 时钟重锁，但不额外解析裁剪 MP3 LAME/Xing `enc_delay`/`enc_padding` 或 AAC 编码填充（保留 Windows Media Foundation 解码输出的约 25–60 ms 有损编码边界）。
- **异规格原生采样率保真**：前后曲采样率或声道数不同（如 `44.1 kHz` → `96 kHz`、`1 ch` → `2 ch`）时绝不做软件重采样，静默回退 `TrackEnded` 按新曲原生规格重建输出链。
- **ReplayGain 响度均衡**：已拆分为后续独立阶段 Phase 35。
- **零 UI 壳改动**：`D-player.WinUI` 壳冻结且零改动（仅由门禁 3 编译校验），WPF `Views/` 零改动。

---

## 7. 结论

- Phase 34 同规格音频采样级无缝播放**完整达成设计目标**：链头无锁拼接器 `GaplessSampleProvider`、`IPlaybackService` 窄扩展、`NAudioPlaybackService` 版本化预装与热切/补挂重装、队列全模式与实时编辑协调均已落地并验收。
- `verify-gates.ps1 -Full -Audio` 全关通过（0/0、**472 默认 + 8 真实音频 = 480**、0/0），耦合审计 `0 cycles / 0 violations / M4 IPlaybackService = 25 / M6 = none`，新增与原 `< 600 LOC` 修改文件均严格 `< 600 LOC`，Core 100% WPF-free，全仓零抑制项，Release 单文件发布自检通过（`D-player.exe` **3,330,651 bytes**，4 文件）。
- 本机实机 GUI 无缝切歌走查全部通过，用户 `%LOCALAPPDATA%\D-player\` 三份 JSON 已按字节还原且 SHA-256 100% 一致，残留进程为 `0`。
