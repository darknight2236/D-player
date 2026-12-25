# Phase 39 验收记录（ReplayGain 响度均衡与本地 EBU R128 扫描 · Core + WPF，2026-12-24）

- **日期**：2026-12-24
- **分支**：`feat/phase39-replaygain`（隔离 worktree `.worktrees/feat-phase39-replaygain`，基线 `master` / `207db3b`）
- **设计**：[2026-12-24-d-player-phase39-replaygain-design.md](./superpowers/specs/2026-12-24-d-player-phase39-replaygain-design.md)
- **范围**：
  - `D-player.Core`（维持 `net11.0-windows` 100% WPF-free，零新增 NuGet 包）：`ReplayGainModels.cs`、`AppSettings` 4 个向后兼容 ReplayGain 字段、`DPlayerJsonContext` 源生成注册、`IReplayGainCache` / `JsonReplayGainCache`（独立 `%LocalAppData%\D-player\replaygain-cache.json`，带文件大小/修改时间失效校验与 `IsScanFailed` 坏文件哨兵）、纯 C# `EbuR128Analyzer`（`ITU-R BS.1770-5` 全采样率精确 K-weighting 双级 `double` 滤波器、400 ms/75% 双门控综合响度、ReplayGain 2.0 `-18.0 LUFS` 换算、48-tap 4 相 4×/2×/1× True Peak 与专辑门控合并）、`ReplayGainTagReader`（`ATL.Track` 只读解析、`TXXX:` 前缀与 `R128_*` 换算、字段级配对缓存合并）、`ReplayGainCalculator`（关闭/自动/单曲/专辑四态、回退、双前置增益、True Peak 防削波与线性斜坡缩放）、`IReplayGainService` / `ReplayGainService` / `ReplayGainScanCoordinator`（离线 `RequestFloatOutput = true` 优先回退解码、低优先级有限并发后台手动扫描、取消保底落盘、清缓存屏障与 `ResetAfterClear()`）、`GaplessSampleProvider`（槽位级采样边界 0 错位切增益、同曲 ~10 ms 帧计数线性斜坡、关闭/0 dB 逐位旁路与单调配置版本号对齐）、`NAudioPlaybackService.ReplayGain.cs`（单一事实源上报、热切继承与音源失败清屏清态）、`ReplayGainContextHelper`、`PlayerViewModel.ReplayGain.cs`（仅在开启且命中响度数据时展示中文状态与详尽 ToolTip，无数据时彻底隐藏不显“未扫描”）、6 处上下文暂存点及去重短路更新、DI 单例注册。
  - WPF 主壳：`TrackInfoView.xaml`（展开态中文状态行 + 收起态副信息拼接与 ToolTip）、`SettingsDialog.xaml` + `SettingsDialog.ReplayGain.cs`（响度均衡模式/防削波/双前置滑块、全库扫描/取消/缓存统计与目录草稿未保存守卫、3 处 `SettingsDialog.Show` 透传）、`LibraryView.xaml` + `LibraryView.ReplayGainMenu.cs`（7 处右键扫描与窄窗防裁切底部扫描横幅）、`PlaylistView.xaml` + `PlaylistView.ContextMenu.cs`（右键「扫描响度」与底部可折叠扫描横幅）、`PlaylistsSidebarView.xaml(.cs)`（歌单行右键「扫描歌单响度」）。
- **严格 0 diff**：`D-player.WinUI/`、`D-player.Core/Services/IPlaybackService.cs`（25 成员）、`D-player.Core/Models/Track.cs`、`D-player.Core/Models/LibraryCacheEntry.cs`、`D-player.Core/Services/MediaFoundationAudioSource.cs`。

---

## 1. 门禁读数

入口：`pwsh -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio`，末行：

```text
all requested steps passed.
```

| 关 | 命令 | 实测（2026-12-24） |
|---|---|---|
| 门禁 1 | `dotnet build D-player.slnf -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（2.24 s） |
| 门禁 2 | `dotnet test D-player.slnf -c Debug -v q --filter Category!=AudioDevice` | **732 通过 / 0 失败 / 0 跳过**（5.44 s） |
| 音频 | `dotnet test D-player.slnf -c Debug -v q --filter Category=AudioDevice` | **9 通过 / 0 失败 / 0 跳过**（13.92 s） |
| 门禁 3 | `dotnet build D-player.WinUI/D-player.WinUI.csproj -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（10.96 s） |

- 全量测试口径：**741 = 732 默认 + 9 真实音频**。基线 `207db3b`（Phase 38 收官）为 `688 = 679 默认 + 9 真实音频`，本阶段净增 **+53 条默认单元测试**（`732 − 679 = 53`）。

---

## 2. 新增与扩充测试清单（+53 默认用例）

| 文件 | 新增 | 覆盖内容 |
|---|---|---|
| `Tests/Services/JsonContractParityTests.cs`（扩充） | +1 | `AppSettings_SourceGenMatchesReflection` 补齐 4 个 ReplayGain 字段；新增 `ReplayGainCacheDocument_SourceGenMatchesReflection`（含正常条目与 `IsScanFailed` 哨兵） |
| `Tests/Services/JsonSettingsPersistenceTests.cs`（扩充） | +1 | 旧版 JSON 默认 `"Off"`/`0.0`/`true` 与完整设置往返持久化 |
| `Tests/Services/ReplayGain/ReplayGainCacheTests.cs`（新建） | +4 | `ReplayGainConfig.Create` 钳制与 NaN 过滤、`ReplayGainModes` 归一化、`JsonReplayGainCache` 大小写路径键归一化/往返/清空、缺失/损坏/版本不匹配安全回空 |
| `Tests/Services/ReplayGain/EbuR128AnalyzerTests.cs`（新建） | +7 | EBU Tech 3341 双声道 48 kHz `-20 dBFS` 997 Hz（±0.05 LU）与单声道 1 kHz 满幅、5 档采样率（44.1k–192kHz）一致性、双门控前导静音与理论过渡块校验、4× True Peak（12 kHz π/4 相移检出 `>= 0.99`）及 2×/1× 路径、5.1 声道 LFE=0 与环绕 +1.49 LU、短曲/静音/NaN+Inf 防御、专辑门控合并忽略静音曲 |
| `Tests/Services/ReplayGain/ReplayGainTagReaderTests.cs`（新建） | +5 | 标准 `REPLAYGAIN_*` 单位/大小写/`TXXX:` 前缀解析、`R128_*` Q7.8 `+5 dB` 回退换算、异常值拒绝、字段级缓存合并（同级 Gain+Peak 配对、忽略 `IsScanFailed` 哨兵）、真实 `ATL.Track` MP3 标签读写与缺失文件兜底 |
| `Tests/Services/ReplayGain/ReplayGainCalculatorTests.cs`（新建） | +6 | `Off` 旁路、四模式与回退真值表、双前置增益、防削波（含 `0 dB` + `peak = 1.08` 与关闭防削波）、安全区间 `[-30, +18]` 与 `< 0.005 dB` 旁路、`ApplyRamp` 按帧线性插值 |
| `Tests/Services/ReplayGain/ReplayGainServiceTests.cs`（新建） | +11 | 文件标签覆盖有效缓存与修改失效、主曲/预装上下文路径隔离与状态上报、单曲/专辑跳过与单曲保原专辑增益、专辑内 1 首坏文件写 `IsScanFailed` 哨兵且不拖累健康曲目与二次扫描跳过、`ForceRetryFailed` 重试、未知专辑降级与有名单曲专辑、运行中追加队列与取消保底落盘、`Cancel` 后立刻 `Enqueue` 不吞任务、`ClearCacheAsync` 屏障防复活及重置 `Idle(0)`、`CleanupAsync` 排空 |
| `Tests/Services/ReplayGain/GaplessReplayGainTests.cs`（新建） | +9 | 单次 `Read` 跨曲切槽 0 采样错位、~10 ms 斜坡与 120 帧小块分段线性收敛、关闭/0 dB 逐位零改旁路、无缝切槽与 `Unload` 活跃态上报、`SwitchOutputAsync` 热切保留槽位状态、音源失败清屏清态、`TrackDataUpdated` 与 `NextContextChanged` 热更新、高频并发配置更新版本号防回滚 |
| `Tests/ViewModels/ReplayGainContextHelperTests.cs`（新建） | +3 | 自动模式 6 场景（随机/插队/空专辑/相邻同专辑/单曲库专辑）、音乐库未知专辑降级单曲与有名单曲/多曲专辑分组、歌单多选 `Count >= 2` 专辑分组 |
| `Tests/ViewModels/PlayerViewModelReplayGainTests.cs`（新建） | +6 | 关闭及无响度数据（含 `PreampWithoutRgDb = -4.0`）严格隐藏且无“未扫描”字样、有数据时中文状态/折叠副标题/详尽 ToolTip、后台扫描横幅与清缓存回 `Idle` 立即隐藏、曲中切 Shuffle 命中去重短路无锁更新预装槽及在途 `ArmCandidateAsync` 读最新 `_armedPreferAlbumGain`、`MainViewModel.CleanupAsync` 排空 |

---

## 3. 静态核对、耦合审计、右键 BAML 探针与单文件发布

| 项 | 方法 / 命令 | 实测结果（2026-12-24） |
|---|---|---|
| 零抑制项 | 全仓手写 `.cs` / `.csproj` 扫描（排除 `bin`/`obj`/`.worktrees`） | `SOURCE_PRAGMA_HITS = 0` |
| Core 零 WPF/WinRT | 扫描 `D-player.Core/**/*.cs` | `CORE_WPF_WINRT_HITS = 0` |
| 受保护文件 0 diff | `git diff --name-only 207db3b..HEAD -- D-player.WinUI/ IPlaybackService.cs Track.cs LibraryCacheEntry.cs MediaFoundationAudioSource.cs` | **0 files** |
| 耦合审计 | `tools/coupling-audit/Invoke-CouplingAudit.ps1` | 退出码 `0`；`M2 = 0 cycles`；`M3 = 0 violations`；`M4 IPlaybackService = 25 members`；`M5` 零新增 `> 600 LOC` 文件；`M6 = none` |
| 关键新建/改动 `.cs` 行数 | `EbuR128Analyzer.cs` (541)、`ReplayGainScanCoordinator.cs` (551)、`ReplayGainService.cs` (466)、`GaplessSampleProvider.cs` (563)、`NAudioPlaybackService.OutputSwitching.cs` (590)、`NAudioPlaybackService.ReplayGain.cs` (305)、`PlayerViewModel.ReplayGain.cs` (425)、`SettingsDialog.xaml.cs` (566)、`SettingsDialog.ReplayGain.cs` (335)、`LibraryView.ReplayGainMenu.cs` (31) | **全部 `<= 600 LOC`** |
| 全量右键菜单 BAML 探针 | STA 加载 `D-player.dll` 实例化并打开 `LibraryView`(10) / `PlaylistView`(1) / `PlaylistsSidebarView`(1) / `PlayQueueDrawer`(1) | **13 / 13 PASS**（零 `Separator` 样式异常） |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | 退出码 `0`（**0 警告 / 0 错误**），`D-player.exe` = **29,338,097 bytes** |

---

## 4. 实机 WPF GUI / UIA 端到端走查（2026-12-24）

走查环境：提前备份 `%LOCALAPPDATA%\D-player\{settings.json,queue.json,library-cache.json}` 并记录原始 SHA-256，设置 `DPLAYER_SKIP_SHELL_REGISTRATION=1`，构造临时测试曲库（1 张 2 曲不同响度无标签专辑 WAV + 1 首带 `REPLAYGAIN_TRACK_GAIN=-7.50 dB` 的真实 MP3 + 1 首未扫描无标签 WAV），启动编译产物实机走查：

| # | 走查项 | 实测输出 |
|---|---|---|
| 1 | 响度均衡默认关闭态主界面不显示状态 | `CHECK1_OFF_HIDDEN=True` |
| 2 | 设置弹窗切至「自动」保存后，有标签 MP3 实时展示中文状态 | `CHECK2_TAGGED_STATUS=[响度均衡 · 单曲 -7.5 dB]` |
| 3 | 切到无标签未扫描 WAV（即使设置了 `PreampWithoutRgDb = -4.0 dB`）彻底隐藏、无“未扫描”字样 | `CHECK3_UNSCANNED_HIDDEN=True TEXT=[]` |
| 4 | 收起封面态：有数据曲拼接 `响度 -7.5 dB`、无数据曲不拼接任何响度后缀 | `CHECK4A_COLLAPSED_TAGGED=[P39 TagArtist · 44,100 Hz · 响度 -7.5 dB]`、`CHECK4B_COLLAPSED_UNSCANNED_HIDDEN=True` |
| 5 | 切到未扫描专辑曲 → 设置弹窗点击「扫描音乐库」→ 生成 `replaygain-cache.json` → 取消关闭弹窗后正在播的专辑曲实时刷新为专辑模式增益 | `CHECK5A_ALBUM_BEFORE_SCAN_HIDDEN=True`、`CHECK5B_CACHE_WRITTEN=True`、`CHECK5C_SETTINGS_CACHE_STATUS=[已缓存 4 首曲目 · 上次完成：新增 4 首，跳过 0 首]`、`CHECK5D_LIVE_ALBUM_STATUS=[响度均衡 · 专辑 -12.0 dB]` |
| 6 | 设置弹窗点击「清空缓存」确认 → 删除 `replaygain-cache.json` → 主界面状态与底部横幅双双隐藏 → 重开设置弹窗干净显示 `已缓存 0 首曲目` | `CHECK6A_CACHE_DELETED=True`、`CHECK6B_STATUS_AND_BANNER_HIDDEN_AFTER_CLEAR=True`、`CHECK6C_REOPEN_SETTINGS_CACHE_STATUS=[已缓存 0 首曲目]` |

### 用户数据按字节还原（SHA-256 校验）

走查结束后确认 `LEFTOVER_PROCESSES=0`，临时 `replaygain-cache.json` 已清理，三份真实用户数据逐字节还原通过校验：

| 文件（`%LocalAppData%\D-player\`） | SHA-256 | 核对 |
|---|---|---|
| `settings.json` | `A03CFCD6ED0B44C59C5DB8E673892AACAF33B0691B29F4FA0826417F6CDA9929` | **MATCH=True** |
| `queue.json` | `1EB3366085FB95D22627768A66FAE8EF289AAF9268A3A6137FAE152DBA042D02` | **MATCH=True** |
| `library-cache.json` | `5D5C3E0966B481B080CA9453B8481FD41BAC179D3E761FD15FF57292EBE1533C` | **MATCH=True** |

---

## 5. 逐任务审查与全分支终审闭环

- **Tasks 1–8 逐任务独立审查**（全部由独立只读子代理审查 diff 包并经修复复审清零）：
  - Task 4 修复了 `Cancel/Enqueue` 吞任务竞态与 `ClearCache/EnqueueScan` epoch 屏障（`00024bd`）；
  - Task 5 修复了低延迟 `< 10 ms` 多块分段斜坡帧计数、音源错误清屏清态、切槽窗口单调版本配置对齐及锁内读取（`b1183b9`、`8657f08`）；
  - Task 6 修复了在途 `ArmCandidateAsync` 恢复后读取最新 `_armedPreferAlbumGain`（`4160e9c`）；
  - Task 8 修复了 `LibraryView.xaml` 600px 窄窗下底部扫描横幅取消按钮裁切问题（`fa8c831`）。
- **独立 `pro` 级全分支终审**（`207db3b..fa8c831`）：0 Critical，1 项跨任务 Important（与实机 UIA 第 6 步同步命中：`ClearCacheAsync` 未将扫描快照重置回 `Idle`），经单一修复提交 `a509c59`（新增 `ReplayGainScanCoordinator.ResetAfterClear()` + 离线解码缓冲按声道帧对齐 + `_isClosed` `volatile`）彻底闭环并通过范围复审（`APPROVED`）与实机 UIA 全绿复测。

---

## 6. 合并后体验补强（2026-12-25：专辑详情页多选与整张专辑响度扫描）

针对专辑详情页此前仅能单选曲目扫描、扫描整张专辑需退回总览页的痛点完成补强：

- **Core**：`ReplayGainContextHelper` 新增 `IsFullNamedAlbumSelection` / `IsFullAlbumTrackSelection` / `BuildForAlbumSelection`（具名多曲专辑全选时自动按完整专辑计算单曲+专辑增益，部分多选或未知专辑保持仅算单曲增益且不覆盖/污染已有专辑增益，允许重试失败项）；`ReplayGainContextHelperTests` 新增 1 条覆盖 5 种选区场景的单元测试（默认测试总数 **733**，含 9 条真实音频合计 **742**）。
- **WPF（`LibraryView`）**：
  - 专辑详情页头部「播放全部」旁新增次级按钮「扫描专辑响度」（`ScanAlbumReplayGainButton`，`Focusable="False"` 防焦点陷阱）；
  - `AlbumTracksList` 开启 `SelectionMode="Extended"`（支持 `Ctrl` / `Shift` / `Ctrl+A` 多选与全选），并新增 `LibraryView.DragSelect.cs` 支持左键按住拖动框选多选（半透明主题紫选框 `Adorner`、支持跨多碟分组与 24px 边缘自动滚动、按住 `Ctrl` 叠加选区、不干扰单击/双击播放/滚动条）；同步补齐右键不塌选（`AlbumTrackItem_PreviewMouseRightButtonDown`）、空白处按模式取消全选，以及「下一首播放 / 加入队列末尾 / 加入歌单… / 扫描响度」全菜单按专辑顺序多选联动；
  - 曲目右键菜单按当前选区动态切换文案（`扫描曲目响度` / `扫描所选曲目响度 (N 首)` / `扫描所选专辑响度 (全部 N 首)`），非全选态同时提供 `扫描整张专辑响度` 快捷项。
- **专项实测**：BAML 全量右键菜单探针 **13 / 13 PASS**；独立隔离临时数据目录的真实 WPF STA 端到端走查全项通过（`ALBUM_DETAIL_WPF_E2E_ALL_PASSED=True`、`DRAG_SELECT_WPF_ALL_PASSED=True`），完整覆盖单选/多选 2 首/全选 3 首、左键拖动跨多碟框选/回缩/反拖/Ctrl 叠加/空白区与分碟头起拖、多选插队、子集防专辑增益污染、全选写一致专辑增益、空白处取消选中、顶部按钮扫描以及未知专辑全选防误算专辑增益。
