# D-player Phase 40 设计文档：Core + WPF 深度类拆分减负与性能全面优化

> 日期：2026-12-25 · 状态：Approved（用户已确认，2026-12-25） · 分支目标：`master`（在独立工作树开发，完成后合并回 `master`）
> 前置基线：Phase 39（`ff30b10`，742 测试 = 733 默认 + 9 真实音频；`M2=0 / M3=0 / M4 IPlaybackService=25 / M6=none`；Core 3 处 M5 > 600 LOC 违例）

---

## 1. 背景、意图与为什么现在做

自 Phase 29（非音频路径现代化）和 Phase 30（音频实时路径性能重写）以来，D-player 连续交付了 Phase 31–39 共 9 个大功能阶段（输出设备切换、WASAPI 独占、多碟归并、Gapless 无缝播放、ASIO、SMTC/快捷键/托盘、本地歌词与折叠封面、正在播放队列抽屉、ReplayGain 响度均衡与 EBU R128 本地扫描）。

整体架构的分层边界依然健康（0 循环依赖、0 层级违规、0 未消费 DI 服务），且音频实时线程底子扎实；但高频功能叠加也积累了两个必须集中清理的系统性问题：

1. **核心类通过 `partial` 掩盖了真实体量膨胀**：虽然多数单文件被控制在 600 行以内，但按“类”聚合看，Core 的 5 个核心类均已增长到 **1,364–1,717 LOC**（且有 3 个文件突破了耦合审计的 600 LOC M5 红线），WPF 的 `LibraryView`（1,947 LOC）与 `SettingsDialog`（1,431 LOC）也混装了多个独立子界面与重复样板。`partial` 文件仍共享全部私有字段、锁和隐式状态机，后续继续加功能的心智负担和回归面会持续上升。
2. **弱配机友好性与 ReplayGain 扫描效率存在明显短板**：日常播放与交互在高性能本机上很流畅，但代码实查暴露出多处低配机资源杀手（空闲/托盘 60fps 频谱空转、专辑页无虚拟化 + 原图无缩放封面解码、扫库顺手解码封面字节后当场丢弃、JSON 缓存双解析、大列表 `Clear+Add` 引发 O(N²) 布局风暴）以及 ReplayGain 本地扫描的 6 处可叠加瓶颈（标量 48-tap 环形分支 FIR、按专辑串行屏障、每专辑全量重写缓存、缓存命中仍读 ATL 标签、256 KB 缓冲打进 LOH）。

**用户明确优先级**：
- **主精力（Primary）**：**深度类拆分重构与核心架构彻底减负**——把超大类拆成职责单一、边界清晰、独立可测的真实协作者与子控件（绝不做换皮 `partial` 搬家）。
- **辅线（Secondary）**：**ReplayGain 扫描大提速 + 低配机非音频资源/内存/虚拟化完整收口**，配合可复现的前后量化基准证明客观收益。

---

## 2. 目标、非目标与反目标

### 2.1 目标（Goals）
1. **Core 层 5 大核心类深度减负**：将 `PlaylistViewModel`、`PlayerViewModel`、`LibraryViewModel`、`PlaylistsViewModel` 拆出独立协作类，对 `NAudioPlaybackService` 做精准两刀无锁抽离；**Core 与 WPF 生产代码中 > 600 LOC 的 `.cs` 文件清零（M5 仅余冻结的 WinUI 文件）**。
2. **WPF 层 2 大视图簇治理与去重**：拆解 `LibraryView` 与 `SettingsDialog` 的核心子控件/控制器，消除重复的扫描横幅、目录编辑器、设置弹窗入口、右键保多选逻辑和重复模板；顺手整理 `PlaylistView` / `PlayerBar` 的独立交互块并修复已发现的两个小隐患（`SpectrumView` 缩放重置主题、`SettingsDialog` 取消未回滚音量）。
3. **ReplayGain 本地扫描显著提速**：端到端消除 6 处扫描瓶颈，在 **严格保持 ITU-R BS.1770-5 / ReplayGain 2.0 数值精度** 的前提下，实现首次全库扫描 **≥ 2.5×**、增量重扫 **≥ 10×** 的实测加速。
4. **低配机资源与大曲库体验收口**：实现 `SpectrumView` 空闲/托盘 0% 渲染回调、封面按需缩放解码 + 有界缓存、专辑网格真正 UI 虚拟化（保留完整键盘/鼠标/右键交互）、扫库跳过无用封面字节并有界并行、`JsonLibraryCache` 内存化去双解析、列表批量通知防抖与分组虚拟化。
5. **量化证据闭环**：扩展 `tools/AudioBench`（`--phase40` 模式）产出可复现的改前基线与改后对比数据（Markdown + JSON），所有优化项都有硬指标支撑。

### 2.2 非目标（Non-Goals）
- **不新增面向用户的功能特性**（不改产品交互模型、不改持久化 JSON schema 版本、不加新设置项）。
- **不重写 Phase 30 已优化的音频实时热路径核心**（不重写 `EqualizerSampleProvider`、`GaplessSampleProvider`、WASAPI/ASIO 驱动核心与 `NAudioPlaybackService` 的 `_chainGate` / `_loadGate` 并发状态机）。
- **不改动冻结的 `D-player.WinUI/` 壳**（严格 0 diff，仅验证 Gate 3 编译通过）。
- **不把普通歌单启动水化改成全异步延迟加载**（避免破坏既有同步启动测试与断点续播时序假设；启动期仅去掉无谓的 `AlbumArt` 预读，在播放时按需加载封面）。
- **不拆 `MainViewModel.cs`**（目前 516 LOC，已是清晰的壳级 Facade，本阶段非优先对象）。
- **不引入任何新 NuGet 包或外部工具**。

### 2.3 反目标（Anti-Goals — 即使测试全绿也视为失败）
- **换皮 `partial` 拆分**：仅把大文件机械切成更多 `partial` 文件而未隔离私有状态与依赖边界。
- **破坏 BS.1770-5 / ReplayGain 2.0 数值一致性**：任何响度/真峰值优化导致相对参考实现偏差超过允许容差（见 §6.2 精度门禁）。
- **引入并发死锁、播放断流或 UI 冻结**：在 `NAudioPlaybackService` 音频回调中拿锁、在 `_chainGate` 内 `Dispose()` 播放链、或改动 `QueuedSynchronizationContext` / `ManualTimeProvider` 的封送语义导致测试抖动。
- **大面积破坏现有测试构造器或 WinUI 公开 API**：强改 5 个 Core 类的公共构造器签名导致上百处单测重写，或破坏 `D-player.WinUI/` 编译。
- **虚拟化退化交互体验**：专辑页升级虚拟化网格后出现方向键导航失效、双击/Enter 不响应、滚动后封面不加载/错位、右键菜单丢失或 `AlbumTracksList` 框选失效。
- **修改用户原始音频文件或污染用户本地数据目录**。

---

## 3. 硬约束与不可破坏不变量

1. **项目与依赖边界**：
   - `D-player.Core` 保持 `net11.0-windows`、100% WPF-free & WinRT-free；0 新增 NuGet 包。
   - `D-player.WinUI/` 严格 **0 diff**，且通过 `tools/verify-gates.ps1 -Full` 门禁 3。
   - `tools/coupling-audit/Invoke-CouplingAudit.ps1` 全检通过：
     - `M2 = 0 cycles`
     - `M3 = 0 layer violations`（严禁 `Services -> ViewModels/Views`、`ViewModels -> Views`、子命名空间与父命名空间双向依赖）
     - `M4`：`IPlaybackService` 维持 **25 成员不变**，`ITrackMetadataReader` 维持 **2 成员不变**（跳过封面的读取通过 `internal interface IMetadataOnlyTrackReader` 实现，不扩公开接口）
     - `M5`：**Core 与 WPF 生产代码中 `> 600 LOC` 文件数降为 0**（除冻结的 `D-player.WinUI\Views\PlayerBar.xaml.cs` 外无任何超标文件）
     - `M6 = none`（新协作者优先在宿主内部组合，不增加未消费的 DI 接口注册）
2. **公共 API 与测试兼容契约**：
   - 保留 `D-player.WinUI/` 依赖的全部 Core 公开属性、命令、方法与通知语义（`MainViewModel`、`PlayerViewModel`、`PlaylistsViewModel`、`PlaylistViewModel`、`IPlaybackService`）。
   - 保留 5 个 Core 核心类现有的公共/`internal` 构造器签名与被单测 await 的 `internal` 同步探针属性（`PendingAttachTask`、`PendingNextTrackTask`、`PendingReplayGainRefreshTask`、`PendingGaplessPreloadTask`、`PendingIsolatedGaplessPreloadTask`、`Container`、`RescanFolderBoundPlaylistsAsync`），将既有 742 条单测的被动修改控制在接近 0。
3. **持久化兼容性**：
   - `settings.json`、`queue.json`、`library-cache.json`、`replaygain-cache.json` 保持 100% 既有 schema 读写兼容；缓存文件关闭 `WriteIndented`（紧凑 JSON）对现有反序列化器完全透明。
4. **核心并发不变量（绝不可违背）**：
   - `NAudioPlaybackService`：音频线程回调 `OnPlaybackStopped` 与 `OnChainGaplessTransitioned` 严禁获取 `_chainGate`；`PlaybackChain.Dispose()` 严禁在 `_chainGate` 内调用；`OnChainGaplessTransitioned` 在音频线程直接 `_syncContext.Post`，且 UI 守卫维持 `_publishedTransitionSeq` 跨热切去重语义。
   - `PlaylistViewModel`：`_playToken`（防元数据回写错位）与 `_gaplessSessionToken`（防切歌旧链 EOF 篡改新索引）必须保持解耦；`MoveTracks` 必须按对象引用身份（`ReferenceEquals` / `ReferenceEqualityComparer.Instance`）追踪 `CurrentIndex` 与 Shuffle 历史；`Stopped` 态保持 `_needsRearmOnPlay` 语义不提前清空 `_armedQueueTrack`。
   - `PlaylistsViewModel`：`PlayUpNextTrackCoreAsync` 必须在 `await _metadataReader.ReadAsync` 之前先获取新 `_playbackEpoch` 并撤回旧预装；`CleanupAsync` 保持 `OneShotCleanup` 排空所有文件夹任务后再释放 CTS。
   - `LibraryViewModel`：扫描/搜索继续使用 `Post` + `TCS`（`RunOnUiAsync`），封面回写保持 `Send` 或确定性 UI 封送且继续经 `TimeProvider` 驱动防抖；`CleanupAsync` 排空全部 5 类任务；`CachedEntriesByPath` 返回拷贝快照；`PublishGrouping` 保留未变更专辑已加载的封面。
   - `PlayerViewModel`：`_isInitializing` 构造期保护不触发写盘与硬件枚举；`OutputMode` / `ReplayGain` 状态变化必须级联触发 `SampleRateText` 和 `CollapsedSubtitleText` 通知；WinUI 直接赋值 `Volume` / `Spectrum*` / `EqualizerEnabled` 保持即时生效与落盘语义。

---

## 4. 方案对比与决策

在进入设计前对比了三条路线：

| 方案 | 核心范围 | 主要优势 | 主要权衡 | 结论 |
|---|---|---|---|---|
| **方案 A** | Core 五大类拆解 + ReplayGain 扫描提速 + 不改大块 XAML 的低配机速赢 | 不碰 WPF 视图大改，回归风险最低、交付最快 | WPF `LibraryView`(1,947 行) / `SettingsDialog`(1,431 行) 及专辑页无虚拟化留债 | 未选 |
| **方案 B（已选定）** | **Core 五大类深度拆解 + ReplayGain 扫描与低配机性能完整收口 + WPF 两大视图治理与专辑虚拟化（分三波次独立验收）** | 一次把架构减负、响度扫描加速、低配机体验全部闭环；三波次天然契合多子代理并行与分阶段门禁 | 总改动面约为方案 A 两倍，Wave 3 需做完整 WPF STA + 实机 UIA 回归 | **采纳** |
| **方案 C** | Phase 40 只做 Core+WPF 纯结构重构；Phase 41 单独做性能专项 | 结构变更与算法优化跨阶段彻底解耦 | 本阶段内看不到响度扫描加速和低配机资源收益，拉长整理周期 | 未选 |

**选定方案 B**：以“三波次递进、每波独立过门禁”的方式落地——**Wave 1（Core 架构减负）→ Wave 2（性能基准 + ReplayGain 提速 + 低配机 Core/WPF 速赢）→ Wave 3（WPF 视图结构治理 + 专辑网格虚拟化）**。

---

## 5. Wave 1 设计：Core 五大核心类深度减负

> **原则**：把靠 `partial` 拼在一起的独立职责抽成真正的内部协作者类（`internal sealed class`，放在 `DPlayer.ViewModels` 或 `DPlayer.Services` 同层命名空间，不新增跨层边、不增 M6 接口）。宿主类保留公开 API、薄属性/命令转发与既有构造器签名；新协作者均配直接单元测试。

### 5.1 `PlaylistViewModel`（1,364 LOC → 宿主 ≤ 450 LOC，删除 `Gapless` partial）
当前 `PlaylistViewModel.cs`（938 LOC ❌）与 `PlaylistViewModel.Gapless.cs`（426 LOC）存在跨 partial 共享 Shuffle 状态机的问题。拆分如下：
- **`PlaylistPlaybackOrder`**（~160 LOC，纯算法/状态类，无异步无锁）：
  - 独占 `_shuffleHistory`、`_random`、`_plannedShuffleTrack`。
  - 统一负责 `CalculateNextIndex`、`CalculatePrevIndex`、`PeekNextIndex`、`TryConsumePlannedShuffleTrack`、`IsValidShuffleCandidate`、`ClearHistory`、`RemapHistoryByReference`（供 `MoveTracks` 重建引用顺序）。
- **`PlaylistTransferCoordinator`**（~140 LOC，I/O 编排类）：
  - 接管 `IFileDialogService`、`IPlaylistFileService`、`ITrackMetadataReader` 交互：`AddToQueueAsync`、`ImportFolderToCurrentAsync`、`DropExternalFiles`、`ImportPlaylistFileAsync`、`ExportPlaylistFileAsync`、`SanitizeFileName`、`EnsureAlbumArtAsync`。
  - 完全不碰 `_playToken`、`_shuffleHistory` 或 Gapless 状态。
- **`PlaylistGaplessCoordinator`**（~290 LOC，取代 `PlaylistViewModel.Gapless.cs`）：
  - 独占 `_gaplessSessionToken`、`_gaplessRefreshVersion`、`_armed*`、`_needsRearmOnPlay`、`_pendingGaplessPreloadTask`。
  - 通过轻量宿主回调接口/委托读取当前队列状态、调用 `PlaylistPlaybackOrder.PeekNextIndex`、在 `GaplessTransitioned` 时更新当前索引并触发元数据回写。
  - `PlaylistViewModel` 保留 `internal Task PendingGaplessPreloadTask => _gapless.PendingPreloadTask;` 兼容现有 85+ 处测试。
- **`PlaylistQueueEditor`**（~130 LOC，纯静态/无状态辅助）：
  - 封装 `SortBy`、`MoveTracks`（严格 `ReferenceEqualityComparer.Instance` 引用身份重映射）、`MapCurrentIndexAfterFilter` 与删除后的索引修正计算。

### 5.2 `PlayerViewModel`（1,517 LOC → 宿主 ≤ 450 LOC，删除全部 3 个 partial）
当前 4 个 partial 混装了 6 个几乎互不共享状态的领域。拆分如下：
- **`PlayerOutputController`**（~260 LOC）：
  - 接管 `IAudioDeviceManager` 交互、设备归一化、`_deviceSelectVersion` 代际仲裁、ASIO 单/多驱动选择与 `deferAsioAttach`、`ApplyDialogOutputDeviceAsync`、`OutputDeviceToolTip`、以及 `SelectedDeviceChanged` 的 UI 封送。
  - 状态变更通过回调通知宿主刷新绑定属性及级联的 `SampleRateText` / `CollapsedSubtitleText`。
- **`PlayerReplayGainController`**（~280 LOC）+ **`ReplayGainStatusFormatter`**（~90 LOC，纯静态格式化，顺带消除 `SettingsDialog` 与 `PlayerViewModel` 两处重复的 dB 格式化函数）：
  - 接管 `IReplayGainService` 的 3 个事件订阅、快照同步、5 秒完成横幅自动隐藏定时器（`_replayGainBannerHideCts` / `_replayGainBannerVersion`）与所有中文状态/ToolTip/进度文案。
  - 变更生效状态时通知宿主刷新 `CollapsedSubtitleText`。
- **`PlayerLyricsController`**（~190 LOC）：
  - 接管 `ILyricsService`、`_lyricsLoadCts` / `_lyricsLoadVersion` 竞态保护、按曲目路径去重、二分定位与当前行 `IsActive` 增量翻转。
- **`SpectrumSmoother`**（~60 LOC）：
  - 封装灵敏度增益与 EMA 平滑状态数组（无 UI/线程依赖，可独立单测）。
- **`PlayerViewModel` 宿主**：收敛为纯 Transport + 音量/静音/EQ/频谱配置转发 + 断点落盘 + 统一 `Dispose()`（按序释放 3 个控制器与事件订阅）。所有公开属性与 `[RelayCommand]` 保持原名原语义。

### 5.3 `LibraryViewModel`（1,415 LOC → 宿主 ≤ 380 LOC，删除 `Scanning` / `Search` partial）
直接消灭 `LibraryViewModel.Scanning.cs`（616 LOC ❌）M5 违例，且 WinUI 零依赖：
- **`LibraryIndexCoordinator`**（~420 LOC，核心拆分）：
  - 独占 `_stateGate` 及全部根级索引与错误状态（`_roots`、`_rootEntries`、`_cachedEntries`、`_tracksByPath`、`_scanUnavailableRoots`、`_watchUnavailableRoots`、`_cacheWriteFailedRoots`、`_refreshErrorCount`、`_libraryVersion`），并持有 `ILibraryRootScanner`、`ILibraryCache`、`ILibraryWatcher`、`LibraryRefreshScheduler`。
  - 提供 `InitializeFromCacheAsync`、`ScanInBackgroundAsync`、`RefreshFromSettingsAsync`、`StartWatchingAsync`、`CreateCachedEntriesSnapshot`、`FormatStatusMetrics` 与 `CleanupAsync`。
  - 每次根快照合并/分组完成，经回调在 UI 上下文把 `LibraryGroupingResult` 推送给宿主 `PublishGrouping`。
- **`LibrarySearchCoordinator`**（~190 LOC）：
  - 独占 `_queryVersion`、`_queryCts`、`_queryTask`、`_searchDirty`，依赖 `TimeProvider` 执行 200ms 防抖与 `Task.Run` 匹配，库变更时按脏标记重算。
- **`LibraryCoverLoader`**（~120 LOC）：
  - 独占封面加载门禁、进行中任务集与关闭排空（Wave 2/3 同时在此处升级为有界并发度 2 + 有界 LRU 封面字节淘汰，见 §6.3 与 §7.2）。
- **`LibraryNavigationState`**（~120 LOC）：
  - 集中管理 5 页导航、`Back()`、`_albumOpenedFromArtist`、搜索返回快照的捕获与恢复（`CaptureNavigation` / `ResolveNavigation` / `RestoreSearchReturn`）。

### 5.4 `PlaylistsViewModel`（1,717 LOC → 宿主 ≤ 450 LOC，删除 2 个 `UpNext` partial）
直接消灭 `PlaylistsViewModel.cs`（925 LOC ❌）M5 违例：
- **`FolderPlaylistSyncCoordinator`**（~280 LOC，完全独立于 UpNext/Gapless）：
  - 接管 `_folderLifetimeCts`、`_folderGate`、`_folderTasks`、`_acceptingFolderTasks`，负责文件夹歌单扫描与增量差分（`ApplySnapshot`）、缓存回填、普通歌单元数据加载（见 §6.3 去封面优化）、`.m3u/.pls` 导入与 `CleanupAsync` 排空。
- **`UpNextPlaybackCoordinator`**（~360 LOC）：
  - 封装 `UpNextTracks` 增删移清、元数据回填、孤立插队播放推进与全局 `_playbackEpoch`（`Interlocked`）仲裁协议；保持“在 `await ReadAsync` 之前先签发新 epoch 并撤回旧预装”的双令牌时序。
- **`IsolatedGaplessCoordinator`**（~190 LOC）：
  - 取代 `PlaylistsViewModel.UpNext.Gapless.cs`，并与 `PlaylistGaplessCoordinator` 共享一份轻量的 `GaplessTrackMetadataHelper`（消除两处重复的封面/元数据补齐逻辑）；宿主保留 `internal PendingIsolatedGaplessPreloadTask`。
- **`PlaylistsViewModel` 宿主**：聚焦多歌单容器 CRUD、Viewed/Current 双指针、隐藏 `_libraryPlayback`、全局 Shuffle/Repeat、快照水化/构建与对外命令/属性门面。

### 5.5 `NAudioPlaybackService`（1,688 LOC → 精准两刀，各文件 ≤ 550 LOC，贴线 590 → ~290 LOC）
刻意**不拆**核心 `_chainGate` / `_loadGate` 锁状态机与 `Gapless` 音频线程 FIFO 回调，只切零锁与高度自治的两块：
- **`PlaybackChain` + `PlaybackChainFactory`**（`internal sealed`，~65 + ~210 LOC）：
  - 将原 `NAudioPlaybackService.OutputSwitching.cs` 下半段无状态建链逻辑（`PlaybackChain`、`ChainBuildConfig`、`AttachBuildResult`、`BuildChain`、`TryBuildAttachedChain`、`OpenSourceAndPipeline`、`FinalizeChain`、`DisposePartialResources`、`IsOutputSetupException`）彻底抽离。
  - **零锁变动**，直接把 `OutputSwitching.cs` 从 **590 LOC 压到 ~290 LOC**。
- **`PlaybackReplayGainBridge`**（`internal sealed`，~280 LOC，取代 `NAudioPlaybackService.ReplayGain.cs`）：
  - 接管 `_replayGainConfigLock`、订阅 `IReplayGainService` 事件、后台热刷新任务（`_pendingReplayGainRefreshTask`）与增益同步。
  - 通过窄委托与宿主交互（读取当前链 `Volatile.Read`、回传下一曲偏好增益更新、向 UI 封送状态）。宿主保留 `internal PendingReplayGainRefreshTask` 转发。

---

## 6. Wave 2 设计：ReplayGain 扫描提速 + 低配机性能优化 + 量化基准

### 6.1 可复现性能基准套件（`tools/AudioBench --phase40`）
在改动任何性能优化代码之前，先在 `tools/AudioBench` 中扩展 `--phase40` 子命令（复用现有纯 Core 控制台工程，不引入新工程、不改原 Phase 30 音频实时基准），跑出 **Baseline（`docs/PHASE40-PERF-BASELINE.md` + `.json`）**，Wave 2 完成后在同等参数下复跑 **After（`docs/PHASE40-PERF-AFTER.md` + `.json`）**：
- **基准 1（DSP 吞吐与精度）**：`EbuR128Analyzer` 分析 60 秒合成信号（44.1kHz 立体声动态音乐包络、48kHz 立体声满幅多音、96kHz 立体声、48kHz 单声道），输出 `ms/音频秒`、`实时倍速 (×RT)`、分配字节数，以及相对未优化标量参考实现的 **LUFS 与 TruePeak 最大绝对误差**。
- **基准 2（ReplayGain 端到端扫描）**：合成临时音频目录（混合多张 5 曲专辑 + 20 首单曲专辑，WAV 样本），测冷扫描耗时、热缓存增量重扫耗时、`replaygain-cache.json` 写盘次数与 Gen2/LOH 分配字节数。
- **基准 3（音乐库扫描与 JSON 缓存）**：测 `JsonLibraryCache` 2,000 条目 × 5 根加载/保存耗时与 `LibraryScannerService` 批量元数据读取耗时/分配字节数。
- **基准 4（批量集合通知开销）**：测 1,000 条目替换操作中 `ObservableCollection` (`Clear+Add`) 与 `BatchObservableCollection` (`ReplaceAll`) 的 `CollectionChanged` 事件次数与耗时。

### 6.2 ReplayGain 扫描管线 6 项优化（严格保留 BS.1770-5 精度）

> **数值精度红线**：所有现有 `EbuR128AnalyzerTests`（含 `precision: 12` 断言）必须 100% 无需放宽直接通过；新增“优化后实现 vs 朴素标量参考实现”交叉对比单测，确保在 44.1k / 48k / 96k / 单声道 / 立体声 / 多声道与边界静音/峰值输入下，综合响度误差 ≤ `1e-12 LUFS`、True Peak 误差 ≤ `1e-12`（非 FMA 逐运算等价可达 0–2 ULP）。

1. **`EbuR128Analyzer` 热循环重写**（预计单曲分析提速 **5×–12×**）：
   - **L1 范数精确块级 Early-Out（True Peak FIR 跳过）**：预计算 4 相归一化 12-tap FIR 系数的最大 L1 范数 $L_1^{\max} = \max_{p \in \{0..3\}} \sum_{k=0}^{11} |h_p[k]|$（常量约 `2.023`）。在每段连续分声道子块（含前 11 帧历史前缀）上，先快速求子块最大绝对样本值 $M_{\text{block}}$；由 Hölder 不等式知任意插值相输出 $|y| \le M_{\text{block}} \cdot L_1^{\max}$，故当 $M_{\text{block}} \cdot L_1^{\max} \le \text{\_truePeak}$ 且满足有效有限值时，**数学严格保证整块无可能刷新真峰值**，仅更新末 11 样本历史并跳过整块 48-tap FIR。
   - **转置 4 相 `Vector256<double>` SIMD FIR**：将 4 相 12 tap 系数预转置为 12 个 `Vector256<double>` 常量，在连续前缀缓冲上展开 12 步乘加，单次遍历同时产出 4 相插值结果（使用 `Vector256.Add` + `Vector256.Multiply`，避免跨硬件 FMA 舍入差异；非 AVX 环境平滑降级为 `Vector128<double>` 或展开标量），彻底消灭环形回绕分支与交错数组寻址。
   - **立体声（2ch）快路径 + 局部变量寄存器化 K-weighting + 块级有限值检查**：将 L/R 两声道 biquad 状态（`z1`, `z2`）与子块平方和提升到局部变量，按 `Math.Min(remainingFrames, _hopFrames - _framesInSubBlock)` 分块推进，消除逐样本 `_channelCursor` 与 `_framesInSubBlock` 分支；输入 span 整块做快速有限值检测（正常音频走零 `IsFinite` 快路径，检测到非有限值回退安全路径）。
2. **消除按专辑串行屏障（跨专辑打平工作池）**（预计端到端吞吐 **1.5×–3×**）：
   - `ReplayGainScanCoordinator` 将批次内所有待扫描曲目（单曲与专辑内曲目）统一投递到固定容量的后台工作队列，每个专辑任务绑定独立原子完成计数（`Interlocked.Decrement`）与按原曲序预分配槽位的结果数组；某专辑最后一首完成时，**按原曲目顺序**汇总 `GatedBlockEnergies` 计算 `AlbumGainDb` / `AlbumPeak`（保证浮点累加顺序与现有串行逻辑完全确定一致）并写脏缓冲，不再阻塞其他专辑启动。
3. **消除 `replaygain-cache.json` O(N²) 写放大**（减少 **90%+** 磁盘写 I/O）：
   - 改为 **双阈值批量防抖落盘**（脏条目累计达到 50 条或距上次落盘满 5 秒触发异步落盘，且扫描结束/取消/关闭时强制 `FlushAsync`），落盘不阻塞工作线程继续解码。
   - `JsonReplayGainCache.SaveAsync` 接收已规范化的不可变快照字典，去除二次全量拷贝与对历史条目的重复 `Path.GetFullPath`；序列化关闭 `WriteIndented`（紧凑 JSON，向后 100% 兼容）。
4. **缓存命中优先跳过 `ATL.Track` 读标签**（增量重扫提速 **10×–50×**）：
   - 在 `ReplayGainScanCoordinator` 单曲组与 `AreAllAlbumFilesComplete` 检查中，若本地缓存条目存在且 `FileSizeBytes` + `LastWriteTimeUtcTicks` 匹配且已有有效增益（且非 `ForceRetryFailed` 重试失败哨兵），直接命中跳过 `SafeReadTags`（不再打开磁盘音频文件解析 ATL 标签）。
5. **消除每曲 256 KB LOH 分配 + `.wav` 绕过 MediaFoundation COM**（降内存抖动、提速 **10%–25%**，`.wav` **2×–4×**）：
   - `IReplayGainAudioDecoder` 保持现有 `ISampleProvider` 契约以兼容测试替身，同时在内部为生产解码路径提供直读能力：
     - `.wav` 文件优先用 `NAudio.Wave.WaveFileReader` 直读，绕过 MediaFoundation 初始化开销（遇非常规 WAV 异常自动回退 `MediaFoundationReader`）。
     - 当 `MediaFoundationReader.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat` 时，跳过 `reader.ToSampleProvider()`，直接借用 `ArrayPool<byte>`（chunk 大小 **65,536 字节 < 85 KB LOH 阈值**，按 `channels * 4` 对齐）读字节并用 `MemoryMarshal.Cast<byte, float>` 喂给 `EbuR128Analyzer`；非浮点回退路径将 `DecodeBufferLength` 从 `65,536` floats 降至 `16,384` floats（64 KB），彻底避开 LOH。
6. **专用低优先级工作线程 + 并发上限调整 + UI 进度事件节流**：
   - 使用固定数量专用后台线程（`IsBackground = true`, `Priority = ThreadPriority.BelowNormal` 启动时一次性设定，不再污染 ThreadPool 线程优先级）；默认并发度调整为 `Math.Clamp(Environment.ProcessorCount - 1, 1, 6)`（双核为 1 保护播放流畅，4 核为 3，8+ 核为 6）。
   - `Running` 态 `ScanStateChanged` 按 **80–100 ms 节流合并**（阶段切换、启动、完成、取消、清空等关键状态变更即时推送不节流）。

### 6.3 低配机非音频路径 6 项性能收口

1. **`SpectrumView` 按需渲染 + 修复缩放重置主题 Bug + `SampleAggregator` 去冗余 `Sqrt`**：
   - **设计裁决（Our Call）**：保持既有暂停/停止态频谱视觉行为不变，**不改动** `PlayerViewModel` 数据流（亦不触动冻结 WinUI 壳的暂停表现）。`SpectrumView` 仅当控件 `IsLoaded && IsVisible` 且收到新频谱数据或存在尚未收敛的柱体（`|target - current| >= 0.25`）时挂接 `CompositionTarget.Rendering`；一旦全部柱体收敛至各自当前目标高度（吸附到 `target`），或控件进入不可见状态（关闭频谱 / 最小化到托盘 / `IsVisibleChanged == false` / `Unloaded`），立刻解绑回调，确保暂停/停止/静音/托盘时 UI 渲染开销严格为 **0**；恢复可见或收到新帧时自动重挂。
   - `SizeChanged` 不再 `Children.Clear()` 重建 32 个 `Rectangle`，改为原地更新现有 32 根柱体的 `Width` 与 `Canvas.Left`，**彻底保留当前 `ColorTheme` 画刷**（同步修复缩放后回退紫色主题的现存 Bug）。
   - `SampleAggregator.ExtractSpectrumData` 直接累加 `re * re + im * im`（去掉对每 bin 先 `Math.Sqrt` 再立刻平方的无效运算，数值等价）。
2. **封面按目标尺寸缩放解码 + 弱引用缓存 + 消除 `TrackInfoView` 双重解码**：
   - 扩展 `BytesToBitmapImageConverter` 支持 `ConverterParameter` 传入目标逻辑宽度（像素按 `目标宽 × 2` 或系统 DPI 向上分档，如 48→96、140→280、250→500），在 `BitmapImage` 初始化时设置 `DecodePixelWidth`（仅当目标宽有效时设置，未传参保持兼容）。
   - 内部增加基于 `ConditionalWeakTable<byte[], ConcurrentDictionary<int, BitmapImage>>`（或按原 `byte[]` 引用弱关联的小表）的已冻结 `BitmapImage` 缓存：相同封面字节在同档宽下零重复解码，且随 `byte[]` 回收自动释放，绝不泄漏。
   - `TrackInfoView.xaml` 展开态（`ConverterParameter=250`）与折叠态（`ConverterParameter=48`）改为仅对当前可见态绑定或通过延迟/条件绑定避免切歌时同时解码两份封面；`LibraryView` 专辑卡片传 `140`、搜索行小图传 `40`、专辑详情头传 `120`。
3. **扫库与普通歌单水化跳过 `EmbeddedPictures` + 扫库有界并行**：
   - **设计裁决（Our Call）**：由于仓库内 10 余份既有单测使用 `NSubstitute.Substitute.For<ITrackMetadataReader>()`（Castle DynamicProxy 不会执行 C# 默认接口方法体），因此**保持公开接口 `ITrackMetadataReader`（2 成员）不变**，新增 `internal interface IMetadataOnlyTrackReader { Task<Track> ReadMetadataOnlyAsync(string filePath); }` 并由 `AtlMetadataReader` 实现。生产调用方优先经 `if (_metadataReader is IMetadataOnlyTrackReader fast)` 走免封面路径，其他实现及既有 NSubstitute 测试替身自动回退 `ReadAsync`，保证现有 742 条单测 0 被动修改且 `M4` / `M6` 零膨胀。
   - `AtlMetadataReader.ReadMetadataOnlyAsync` 读取除 `EmbeddedPictures` 外的全部标签（经确认 `z440.atl.core 8.1.0` 默认 `LoadPicturesOnDemand = true`，不访问 `EmbeddedPictures` 即零封面磁盘读取与 LOH 分配）。
   - `LibraryScannerService.ReadMetadataBatchAsync` 优先调用 `IMetadataOnlyTrackReader.ReadMetadataOnlyAsync`（回退 `ReadAsync`）并使用有界并行（`MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4)`，配合 `CancellationToken`），彻底消除冷扫库时的 GB 级封面丢弃垃圾。
   - `FolderPlaylistSyncCoordinator`（原 `PlaylistsViewModel.LoadMetadataForNormalPlaylistSync`）启动加载普通歌单同样优先调用 `ReadMetadataOnlyAsync`，仅在播放该曲目时由既有的 `PlayTrackAtAsync` / `EnsureAlbumArtAsync` 按需读封面，大幅降低大歌单常驻内存。
4. **`JsonLibraryCache` 单次内存化加载 + 单遍 `DiscNumber` 检测**：
   - 在 `_lock` 内缓存已反序列化的根目录字典和已校验过的升级标记，首次读取文件时用 `JsonDocument` 单遍完成 `DiscNumber` 存在性检测与条目反序列化（消除 `Deserialize + JsonDocument.Parse` 双解析），后续按根 `LoadAsync` 直接读内存（外部文件修改时间戳变化时自动重载，保持测试中手动改文件场景 100% 兼容）。
   - `SaveAsync` 直接基于内存字典更新目标根并关闭 `WriteIndented` 原子写盘，无需每次保存重新读盘反序列化。
5. **批量集合通知防抖 + `Refresh*Indicator` 合并 + 列表分组虚拟化**：
   - 在 `D-player.Core/ViewModels/` 引入轻量 `BatchObservableCollection<T> : ObservableCollection<T>`，提供 `ReplaceAll(IEnumerable<T>)` 与 `AddRange(IEnumerable<T>)`（单次发 `NotifyCollectionChangedAction.Reset` + `Count`/`Item[]` 通知，完全继承自 `ObservableCollection<T>`，公共属性类型与 WinUI/WPF 绑定 0 破坏）。
   - 应用于 `LibraryViewModel`（`Artists`、`Albums`）、`PlaylistViewModel`（`Queue` 在 `SortBy` / `Hydrate` / `ReplaceQueue` 批量替换时）与 `LibraryView`（`_searchRows`、`_albumTrackRows` 配合 `DeferRefresh()`）；`PlaylistsViewModel` 在批量更新期间抑制重复 `StateChanged` 广播。
   - `PlaylistView.RefreshCurrentIndicator` 与 `LibraryView.RefreshTrackIndicator` 增加 `_indicatorRefreshQueued` 合并防抖、**删除强制同步 `UpdateLayout()`**、跳过不可见列表，并缓存画刷引用。
   - 为 `AlbumTracksList`、`ArtistsList`、`QueueList` 统一开启 `VirtualizingPanel.IsVirtualizing="True"`、`VirtualizingPanel.IsVirtualizingWhenGrouping="True"`（分组列表）、`VirtualizingPanel.VirtualizationMode="Recycling"`。
6. **封面加载有界并发与 LRU 内存上限**（由 Wave 1 `LibraryCoverLoader` 承载，Wave 2/3 启用）：
   - 封面后台读取并发从 1 提升到 **2**（兼顾响应与磁盘温和度），并维护最近访问专辑 LRU 列表（上限默认 **120 张专辑**，超过上限时清理最久未访问且非当前详情页/当前播放专辑的 `LibraryAlbum.CoverArt` 引用并复位 `CoverAttempted = false`，滚回视口时透明重载），将大曲库封面常驻内存锁死在可控常数级。

---

## 7. Wave 3 设计：WPF 超大视图治理 + 专辑网格虚拟化

### 7.1 `LibraryView` 视图簇拆解（1,947 LOC → 主壳 + 独立子控件，全员 < 550 LOC）
- **抽离 `MarqueeDragSelector` + `DragSelectionAdorner`**（`Views/Controls/MarqueeDragSelector.cs`，净拆 516 行）：
  - 将 `LibraryView.DragSelect.cs` 独立为可复用附加/组合控制器，只依赖目标 `ListBox` 与行集合委托；将其私有 `FindVisualChild<T>` 归并至 `VisualTreeHelpers`。
  - 完整保留 Phase 39 交付的所有行为：左键框选、24px 边缘自动滚动、跨碟多选、`Ctrl` 增量、空白/碟头起拖与反向收缩、与单击/双击播放/滚动条零冲突。
- **抽离 `ReplayGainScanBanner`**（`Views/Controls/ReplayGainScanBanner.xaml(.cs)`）：
  - 统一 `LibraryView.xaml` 与 `PlaylistView.xaml` 两处几乎逐字相同的底部扫描进度条与取消按钮。
- **抽离 `LibrarySearchView`**（`Views/Controls/LibrarySearchView.xaml(.cs)`）：
  - 封装搜索框（含 IME 组合输入态守卫）、清空按钮、`SearchResultsList` 与 `_searchRows` 分组视图，保留 `FocusSearch()` 与 `Ctrl+F` 聚焦能力。
- **抽离 `LibraryAlbumDetailView`**（`Views/Controls/LibraryAlbumDetailView.xaml(.cs)`）：
  - 封装专辑头（含右键菜单、封面与「播放全部」按钮）、`AlbumTracksList`（含分碟 `GroupStyle` + 分组虚拟化 + `MarqueeDragSelector` + 多选/整张专辑右键菜单）。
- **去重清理**：
  - 删除 `LibraryView.xaml` 中 `ArtistsList` 重复的内联 `ItemTemplate`，直接复用已定义的隐式 `LibraryArtist` `DataTemplate`。
  - 抽离 `Views/Dialogs/SettingsDialogLauncher.cs` 统一 `MainWindow` / `PlayerBar` / `LibraryView` 三处重复的打开设置弹窗逻辑。
  - 在 `VisualTreeHelpers` 增加 `PreserveMultiSelectionOnRightClick(ListBox, ListBoxItem)`，统一 `LibraryView` 与 `PlaylistView` 两处右键保多选代码。

### 7.2 专辑网格虚拟化（替换 `<WrapPanel/>`）
- **新增 `VirtualizingTilePanel : VirtualizingPanel, IScrollInfo`**（`Views/Controls/VirtualizingTilePanel.cs`，约 300–380 LOC）：
  - 面向定宽定高卡片网格（通过依赖属性 `TileWidth` / `TileHeight` 指定单元格外框尺寸，如专辑卡 `156 × 192`），按视口宽度自动计算每行列数 `columns = Math.Max(1, (int)(viewportWidth / TileWidth))`，仅实例化**可见行 + 上下各 1 行缓冲**的 `ListBoxItem`，支持 `VirtualizationMode="Recycling"` 与 `ScrollUnit="Pixel"` 平滑滚轮滚动。
  - 实现 `IScrollInfo`（含 `MakeVisible` 支撑键盘方向键滚入视口）与 `BringIndexIntoView`（支持标准 `ListBox` 选中滚动）。
  - 替换 `LibraryView.xaml` 中 `Albums` 页与 `ArtistDetail` 页的两处 `<WrapPanel/>`。
- **容器回收态封面加载契约**：
  - `AlbumTileTemplate` 除监听 `Loaded` 外，同步监听 `DataContextChanged`（因为 `VirtualizationMode="Recycling"` 复用旧容器绑定新 `LibraryAlbum` 时不会重新触发 `Loaded`），在 `DataContext is LibraryAlbum album` 时调用 `_vm.EnsureCoverAsync(album)`，并在每次访问时刷新 `LibraryCoverLoader` 的 LRU 活跃顺序。
- **交互完整性**：
  - `ListBox` 保持标准 `ItemsSource="{Binding Albums}"`（`ArtistDetail` 为 `SelectedArtist.Albums`），原有单选、双击打开专辑、Enter 打开、方向键跨行列导航、右键菜单（插队/加歌单/扫描专辑响度）、点击空白取消选中行为保持 100% 一致。

### 7.3 `SettingsDialog` 视图簇拆解（1,431 LOC → 协调壳 + 3 个内聚区块，全员 < 500 LOC）
- **抽离通用控件 `FolderListEditor`**（`Views/Dialogs/FolderListEditor.xaml(.cs)`，置于 `DPlayer.Views.Dialogs` 命名空间以彻底杜绝 `Views.Dialogs -> Views.Controls` 的 `M2` 环依赖）：
  - 统一「音乐库文件夹」与「自定义歌词搜索路径」两张卡片的 XAML 与添加/移除/规范化去重草稿逻辑，**直接删除 `SettingsDialog.LyricsFolders.cs`**。
- **抽离 `AudioOutputDraftController`（`D-player.Core/ViewModels/`，`DPlayer.ViewModels` 命名空间，WPF-free 可单测纯类）+ `AudioOutputSettingsSection`（`Views/Dialogs/AudioOutputSettingsSection.xaml(.cs)`）**：
  - 将 WASAPI/ASIO 双轨草稿切换、离线设备/未安装 ASIO 驱动保留占位项、动态模式提示文案、ASIO 控制面板按钮使能逻辑从 `SettingsDialog.xaml.cs` 整体抽出（净拆 ~260 行），并作为 `PlayerBar` 输出菜单共享的选项格式化来源（`Views.Dialogs` 与 `Views.Controls` 均已单向依赖 `DPlayer.ViewModels`，0 新依赖边）。
- **抽离 `ReplayGainSettingsSection`**（`Views/Dialogs/ReplayGainSettingsSection.xaml(.cs)`）：
  - 取代 `SettingsDialog.ReplayGain.cs`（342 行）及其对应 XAML 卡片，独立管理 `IReplayGainService` 事件订阅/解绑、增益滑块预览（复用 `ReplayGainStatusFormatter`）与扫描/取消/清空按钮。
- **顺手修复两处已有小隐患**（本设计主动收口，标明为架构整理附带修复）：
  1. **取消时回滚音量**：打开 `SettingsDialog` 时记录 `_initialPlaybackVolume`；用户拖动音量滑块实时试听后若点击取消（`DialogResult != true`），自动恢复 `_playbackService.Volume = _initialPlaybackVolume`。
  2. **事件挂载幂等性**：`SensitivitySlider` / `SmoothingSlider` 事件改为在构造期或一次性守卫挂载，避免 `Loaded` 多次触发重复订阅。

### 7.4 `PlaylistView` & `PlayerBar` 轻度对齐
- `PlaylistView.xaml.cs`（571 LOC）：将 255 行拖拽逻辑拆为 `PlaylistView.DragDrop.cs`（与 `PlayQueueDrawer.DragDrop.cs` 命名对齐），在 `DragEnter` 缓存路径分类避免 `DragOver`/`Drop` 重复扫描；替换重复横幅为共享 `ReplayGainScanBanner`；复用 `VisualTreeHelpers` 右键保多选。
- `PlayerBar.xaml.cs`（566 LOC）：将 280 行命令式输出菜单构建拆为 `PlayerBar.OutputMenu.cs`（或独立 `OutputDeviceMenuController`），与 `AudioOutputDraftController` 共享设备显示标签格式化，打开设置改走 `SettingsDialogLauncher`。

---

## 8. 留给实现者（Builder）自行决定的细节

以下细节不改变外部行为或架构边界，由实现者在编写计划与落地时自主权衡：
- 新增内部协作者的具体回调形态（窄接口 vs 构造器传入委托 vs 内部事件），前提是不引入循环依赖与测试构造器破坏。
- `VirtualizingTilePanel` 的具体像素滚轮步长（建议 48–64 px/notch）与单元格横向居中/左对齐微调（保持与现有 `AlbumTileItemStyle` 的 4px Margin/Padding 视觉一致）。
- `LibraryCoverLoader` 的 LRU 上限具体数值（建议 100–150 张专辑，保持可配置常量以便单测用小上限如 3 验证淘汰与重载）。
- `ReplayGainScanCoordinator` 跨专辑工作池的内部队列结构（`Channel<T>` vs `ConcurrentQueue<T>` + `SemaphoreSlim`）及防抖保存定时器实现方式。
- 新增单元测试的文件命名与分组组织（要求每个新抽出的协作者/控件至少有直接覆盖其核心逻辑与边界条件的单测）。

---

## 9. 验收与验证方案

每个 Wave 完成后独立验证，全阶段收官前执行完整回归矩阵：

1. **三门禁 + 真实音频全跑**：
   - `tools/verify-gates.ps1 -Full`：Gate 1（`D-player.slnf` Debug 构建 0 warnings / 0 errors）、Gate 2（默认单测全绿，预计 733 + 新增重构/性能/虚拟化单测）、Gate 3（`D-player.WinUI` Debug 构建 0 warnings / 0 errors）。
   - 真实音频设备测试：`dotnet test Tests\D-player.Tests.csproj --filter-trait Category=AudioDevice`（9 / 9 全绿）。
2. **结构与静态门禁**：
   - `tools/coupling-audit/Invoke-CouplingAudit.ps1`：`M2 = 0 cycles`、`M3 = 0 violations`、`M4 IPlaybackService = 25`、**`M5` Core + WPF 生产文件 `> 600 LOC` = 0**、`M6 = none`。
   - `D-player.Core` 0 WPF/WinRT 引用；0 新增 `#pragma warning disable` / `<NoWarn>`；`D-player.WinUI/` 严格 `git diff` 为空。
   - Release 单文件发布（`dotnet publish D-player.csproj -c Release -r win-x64`）0 warnings / 0 errors。
3. **性能与精度硬验收**：
   - `tools/AudioBench --phase40` 改前/改后对比报告落盘（`docs/PHASE40-PERF-BASELINE.md` & `docs/PHASE40-PERF-AFTER.md`）：
     - `EbuR128Analyzer` 吞吐显著提升且相对参考实现误差 ≤ `1e-12`（LUFS & TruePeak）
     - ReplayGain 首次扫描加速 ≥ 2.5×、缓存命中增量重扫 ≥ 10×、`replaygain-cache.json` 写盘次数大幅下降
     - `JsonLibraryCache` 与 `LibraryScannerService` 耗时与内存分配显著下降
     - `BatchObservableCollection` 通知次数从 `O(N)` 降至 `1`
4. **WPF BAML + 隔离 STA E2E + 实机 UIA 走查**：
   - 隔离 WPF STA 脚本验证：`VirtualizingTilePanel`（500 专辑仅实例化少量可见容器、滚动回收加载封面、键盘导航、双击/右键）、`LibraryAlbumDetailView`（分碟分组虚拟化 + `MarqueeDragSelector` 框选 + 多选/整张专辑扫响度）、`SettingsDialog`（`FolderListEditor` 音乐库/歌词双卡片、音频输出双轨草稿、取消音量回滚、ReplayGain 卡片）、`SpectrumView`（隐藏/收敛后解绑 `Rendering` 达 0 回调、缩放保留非紫主题）。
   - 实机 GUI / UIA 端到端走查（启动、播放、切换音乐库/专辑网格/专辑详情/搜索、设置弹窗、ReplayGain 扫描、系统托盘/最小化空闲验证），全程保护用户 `%LocalAppData%\D-player` 数据并在验收结束后按 SHA-256 逐字节还原。
5. **文档同步**：
   - 产出 `docs/PHASE40-ACCEPTANCE.md`，同步更新 `README.md`、`docs/README.md`、`docs/PROJECT.md`、`docs/COUPLING.md`。
