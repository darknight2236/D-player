# Phase 34 设计：同规格音频采样级无缝播放（Gapless Playback，Core）

- 日期：2026-12-18
- 状态：已交付并验收（见 [PHASE34-ACCEPTANCE.md](../../PHASE34-ACCEPTANCE.md)）
- 代码基线：`master` / `3e04922`（Phase 32 独占输出与 Phase 33 多碟专辑已合入；默认 447 + 真实音频 6 = 453 测；`D-player.WinUI` 壳继续冻结）
- 规格尺度：完整特性项目（Project）
- 关联：[Phase 32 验收](../../PHASE32-ACCEPTANCE.md) · [Phase 30 验收](../../PHASE30-ACCEPTANCE.md) · [架构耦合分析](../../COUPLING.md)（注：ReplayGain 响度均衡已拆分为后续独立阶段 Phase 35）

---

## 1. 背景与意图（Intent & Why）

当前 [NAudioPlaybackService.cs](../../../D-player.Core/Services/NAudioPlaybackService.cs) 的自然切歌链路是“停机后重建”模式：曲目播至曲尾后，底层 `WasapiPlayer` 排空并停止，触发 `PlaybackStopped` → 封送 `TrackEnded` 到 UI 线程 → [PlaylistViewModel.cs](../../../D-player.Core/ViewModels/PlaylistViewModel.cs) 的 `HandleTrackEnded` 读取下一曲元数据并再次调用 `LoadAsync` + `Play()`，完整拆除旧解码器（`MediaFoundationReader`）与旧 WASAPI 输出设备并重新初始化整条播放链。

这一模式在两类典型发烧聆听场景中存在明显断层：
1. **现场专辑、古典乐章、概念专辑连播（如 `834.194`、`ヨルシカ - 幻燈`）及单曲循环**：曲目切换之间会出现数百毫秒可闻空隙，打断连续音场与氛围过渡；
2. **WASAPI 独占模式接外置 USB DAC（如 Gustard）**：即使前后两曲采样率与声道数完全一致（例如整张 `44.1 kHz / 2 ch` 或 `96 kHz / 2 ch` 专辑），拆建输出链仍会导致独占 `AudioClient` 关闭重开，外置 DAC 反复失锁并重新锁定硬件时钟。

阶段 34 聚焦把**同规格采样级无缝播放（True Gapless）**打磨为底层音频引擎的默认常驻能力：同采样率、同声道数的连续曲目在同一条播放链上零采样空隙拼接，既保持 EQ 滤波与频谱分析连续，也让独占模式下的外置 DAC 全程锁死时钟不断流；遇到不同采样率或声道数时，严格守住 Phase 32 原生采样率直通原则，自动走曲尾自然停机并按新规格重建输出链。

---

## 2. 目标、非目标与反目标

### 2.1 目标（Goals）

- **同规格采样级零间隔衔接**：连续曲目满足同采样率、同声道数及相同浮点采样管线格式时，在 WASAPI 共享与独占两种模式下均实现管线层 **0 静音填充帧** 的无缝拼接；无损 `.flac` / `.wav` 达成严格听感零缝，有损 `.mp3` / `.aac` / `.wma` 同样消除输出链拆建中断，且 `EqualizerSampleProvider` 滤波状态、`SampleAggregator` 环形缓冲与后台 FFT 线程以及独占模式下的外置 DAC 硬件时钟全程不断流。
- **异规格原生采样率保真**：下一曲采样率或声道数与当前播放链不一致（如 `44.1 kHz` → `96 kHz`、`1 ch` → `2 ch`）时，绝不做软件重采样，而是让当前曲目自然排空触发既有 `TrackEnded`，由队列按下一曲原生规格重建新输出链。
- **全播放模式与实时队列变更一致**：完整覆盖顺序连播、列表循环（`RepeatMode.List`）、单曲循环（`RepeatMode.One`，预开同一文件的第二个独立只读解码源）、随机播放（`ShuffleEnabled`，预抽签锁定候选且不在实际切歌前提前污染 `_shuffleHistory`）、启动断点续播（`RestoreLastPlayedAsync` 无输出待命后首次点击 `▶`）、曲中输出设备/共享独占模式热切换（`SwitchOutputAsync`），以及播放中途的队列变更（`MoveTracks`、`RemoveTrack`、`SortBy`、`ClearQueue`、`AddToQueue`、文件夹扫描 `ApplySnapshot`、跨歌单切换）。
- **引擎默认常开、零 UI 设置负担**：作为底层默认行为常驻生效，不往 [SettingsDialog.xaml](../../../Views/Dialogs/SettingsDialog.xaml) 或 [PlayerBar.xaml](../../../Views/Controls/PlayerBar.xaml) 增添多余开关。

### 2.2 非目标（Non-Goals）

- **不做交叉淡入淡出（Crossfade）**：不混音叠加曲尾与下一曲前奏，原样输出音频样本。
- **不做 ReplayGain 响度均衡**：已拆分为后续独立阶段 Phase 35。
- **不做有损格式编码器延迟与尾帧填充裁剪**：不额外解析或裁剪 MP3 LAME/Xing `enc_delay`/`enc_padding` 及 AAC/WMA 编码填充，沿用现有 [MediaFoundationAudioSource.cs](../../../D-player.Core/Services/MediaFoundationAudioSource.cs) 解码输出，接受 Windows Media Foundation 解码有损文件自带的约 25–60 ms 编码静音边界（留作后续可选增强）。
- **不做整轨 `.cue` 分轨逻辑子区间切片**。
- **零 UI 壳改动与零新依赖**：`D-player.WinUI` 壳继续冻结（0 文件改动，仅须保持门禁 3 零警告编译通过），WPF XAML 零改动，不新增 NuGet 包，不新增 DI 服务（`M6 = none`）。

### 2.3 反目标（Anti-Goals）

- **绝不通过软件重采样强行实现跨采样率无缝**：破坏 Phase 32 确立的独占原生采样率直通（Bit-perfect / Native Sample Rate）底线。
- **绝不在 WASAPI 实时音频渲染线程 `Read(Span<float>)` 内加锁、做文件/COM 释放或稳态逐帧堆分配**：严格延续 Phase 30 音频实时路径性能纪律。
- **绝不破坏单向依赖拓扑**：严禁出现 `Services → ViewModels` 反向依赖或 `PlayerViewModel ↔ PlaylistViewModel` 直接引用（耦合审计保持 `M2 = 0 cycles`、`M3 = 0 violations`）。
- **绝不让任何新增或原 `< 600 LOC` 的源文件突破 600 行红线**：[NAudioPlaybackService.cs](../../../D-player.Core/Services/NAudioPlaybackService.cs)（当前 538 行）与 [NAudioPlaybackService.OutputSwitching.cs](../../../D-player.Core/Services/NAudioPlaybackService.OutputSwitching.cs)（当前 560 行）通过拆分 partial 文件严格维持 `< 600 LOC`。

---

## 3. 工程约束

- `D-player.Core` 保持 100% WPF-free；全仓零 `#pragma warning disable` / `NoWarn`。
- `WasapiManagedWavePlayer`、`ExclusiveWaveFormatNegotiator`、`ExclusiveSilenceGateWaveProvider` 无需任何改动：所有无缝逻辑完全收口在 `ISampleProvider` 链头与 `NAudioPlaybackService` / 队列协调层。
- 耦合审计基线约束：
  - `M2 cycles` = `0 cycles`；`M3 layer violations` = `0 violations`；`M6 registered-but-unconsumed services` = `none`；
  - `M4 interface width`：`IPlaybackService` 从 `23` 成员微增至 `25` 成员（仅新增 `SetNextTrackAsync` 与 `GaplessTransitioned`）；
  - `M5 files >600 LOC`：不新增任何 `> 600 LOC` 文件（仍仅保留既有 4 个历史观察文件）。
- 既有契约不可破坏：`PositionChanged(TimeSpan.Zero) → DurationChanged → TrackChanged` 的广播顺序（[COUPLING.md](../../COUPLING.md) §5）；`PlaylistViewModel._playToken` 抢占守卫；全仓 `IPlaybackService` 唯一具体实现为 `NAudioPlaybackService`（单测均用 `NSubstitute`）。

---

## 4. 候选方案与取舍（Approaches）

| 方案 | 预装载与无缝衔接机制 | 取舍与结论 |
|---|---|---|
| **方案一（选定）** | **队列主动推送预装载 + 链头 `GaplessSampleProvider` 采样级拼接**：`IPlaybackService` 新增 `SetNextTrackAsync(Track?)` 与 `GaplessTransitioned`；队列层在起播、接棒或队列/模式变化时主动推下一曲；服务层在后台线程池预开同规格解码源并原子挂入链头，音频线程 EOF 同一次 `Read` 内无缝切入下一曲第 0 帧 | **采纳**：完全保持 `ViewModels → Services` 单向依赖；零时间窗竞态——哪怕 1~2 秒专辑过场短曲，或用户手动 `Seek` 到曲尾最后 1 秒试听衔接，均 100% 稳定触发无缝过渡；仅多持 1 个只读共享文件句柄，代价极小且可控 |
| 方案二（弃用） | **曲尾时间窗拉取预装载**：底层同样使用链头 `GaplessSampleProvider`，但改为由 `PollPositionAsync` 监测到距曲尾 3~5 秒时回调队列索要下一首并预开解码器 | 弃用：极短过场曲、大体积无损文件首次打开较慢，或用户拖进度条直达曲尾最后 1~2 秒时，异步打开解码器容易赶不上音频线程到达 EOF 而退化为有缝切歌；且进入窗口后队列变动仍需额外失效推送机制 |
| 方案三（排除） | **双 `WasapiPlayer` 输出链预热交替**：为下一曲提前新建第二条完整 `PlaybackChain` / `IWavePlayer`，上一曲 `PlaybackStopped` 瞬间启动第二条链 | 排除：WASAPI 独占模式下同一硬件终端不允许并存两个 `AudioClient`（直接撞 `0x8889000A` 设备占用），而停机后重建仍会导致外置 DAC 断流重锁时钟，无法做到采样级零间隔 |

---

## 5. 已确认的交互决策（User-Decided）

- 阶段 34 拆分独立聚焦做好**无缝播放（Gapless Playback）**，ReplayGain 留到阶段 35；
- 同规格曲目采样级不断流衔接，异规格（采样率或声道数不同）保原生采样率直通、不做软件重采样；
- 引擎默认常开，不在设置对话框或播放栏增加额外 UI 开关；
- 覆盖全部播放模式（顺序、列表循环、单曲循环、随机预抽签）并实时响应队列与模式变更；
- 阶段 34 聚焦管线层零空隙流拼接（**选项 A**）：无损 `.flac` / `.wav` 达成采样级听感零缝，不做 MP3 等有损格式的编码器延迟/尾帧填充裁剪；
- 技术上按 **方案一** 推进。

---

## 6. 默认工程细节（Builder Calls）

以下设计细节由架构侧预先拍板，供实现计划直接落地（如审阅时有不同偏好可直接提出调整）：

### 6.1 `IPlaybackService` 窄扩展（`23 → 25` 成员）

在 [IPlaybackService.cs](../../../D-player.Core/Services/IPlaybackService.cs) 新增 2 个成员：

1. `Task SetNextTrackAsync(Track? track);`
   - **`track != null`**：记录期望的下一曲，并在线程池异步通过 `_sourceFactory.Create(track.FilePath)` 打开候选解码源：
     - 若候选源的 `ToSampleProvider().WaveFormat` 与当前活跃播放链的 `GaplessSampleProvider.WaveFormat` 完全一致（`Encoding`、`BitsPerSample`、`SampleRate`、`Channels` 四项全等），构造 `GaplessSlot`（含实测 `Duration = nextSource.TotalTime`、`SampleRate = nextSource.WaveFormat.SampleRate` 的 `ActualTrack`）并在校验代际有效后原子挂入当前链的 `_nextSlot`；
     - 若规格不兼容，或解码源打开抛异常（文件损坏/丢失/无权限），**在线程池直接释放候选源并清空当前链的 `_nextSlot`，正常返回且绝不抛异常、绝不触发 `PlaybackError`** —— 这样绝不打断正在播放的当前曲，待当前曲自然到达 EOF 后回退到既有 `TrackEnded` → `PlaylistViewModel.HandleTrackEnded` → `PlayTrackAtAsync`（异规格自动重建原生新链，损坏文件自动走既有最多连跳 3 首兜底逻辑）。
   - **`track == null`**：同步清除 `_desiredNextTrack` 并原子撤回当前链上尚未被消费的 `_nextSlot`（若存在则释放其 `IAudioSource`），无需占用线程池等待。

2. `event Action<Track>? GaplessTransitioned;`
   - 当音频链在曲尾无缝切入预装载的下一曲时，在 UI 线程（`_syncContext.Post`）触发，载荷为带实测 `Duration` / `SampleRate`（以及预读时保留的 `AlbumArt` 等标签）的新活跃 `Track`。
   - **单一封送批次与严格事件顺序**（延续 `LoadAsync` 与 [COUPLING.md](../../COUPLING.md) §5 契约）：
     ```csharp
     PositionChanged?.Invoke(TimeSpan.Zero);
     DurationChanged?.Invoke(actualNextTrack.Duration);
     TrackChanged?.Invoke(actualNextTrack);
     GaplessTransitioned?.Invoke(actualNextTrack);
     ```
   - UI 线程派发前校验 `!_disposed && ReferenceEquals(Volatile.Read(ref _current), chain)`（对齐 `LoadAsync` 的链身份校验），身份失效（已被 `LoadAsync`/`SwitchOutputAsync`/`Unload`/`Dispose` 换链）则整组丢弃；**刻意不**用 `!chain.StopRequested` 过滤——若切槽瞬间之后、UI 尚未消费该批次前用户按下 `Stop()`，链内活跃槽实际上已经切到新曲并被 `Stop()` 归零在 `0:00`，UI 与队列 `CurrentIndex` 必须同步推进到新曲，避免再次 `Play()` 时画面与实际出声曲目错位。
   - 发生无缝切换时底层 `WasapiPlayer` 未停机，因此**不会**对退役曲目触发 `TrackEnded`；`TrackEnded` 仅在无兼容预装载槽位、真实到达流尾停机时触发。

### 6.2 链头无锁拼接器 `GaplessSampleProvider`（新建 `D-player.Core/Services/GaplessSampleProvider.cs`，`< 260 LOC`）

- **在播放链中的位置**（[NAudioPlaybackService.OutputSwitching.cs](../../../D-player.Core/Services/NAudioPlaybackService.OutputSwitching.cs) 的 `OpenSourceAndPipeline`）：
  `GaplessSampleProvider` → `EqualizerSampleProvider` → `SampleAggregator` → `VolumeSampleProvider` → `IWavePlayer`（共享或独占 `WasapiManagedWavePlayer`）。
- **槽位对象 `GaplessSlot` 与原子引用计数（Pin Safety）**：
  - 每个 `GaplessSlot` 封装 `Track ActualTrack`、`IAudioSource Source`、`ISampleProvider SampleProvider` 与一个初始为 `1`（代表主所有权）的原子计数 `int _pinCount`。
  - 外部控制线程读取位置（`TryGetCurrentTime`）或跳转（`TrySeek`）时，先对当前 `_activeSlot` 执行 CAS `TryAcquirePin()`（仅当 `_pinCount > 0` 时递增），完成后在 `finally` 中 `ReleasePin()`；当任意路径使 `_pinCount` 归零时，才调用 `Source.Dispose()`。
  - **效果**：音频线程切换 `_activeSlot` 并把旧槽主计数移交线程池释放时，即使 UI 线程同一微秒正在调用 `Source.CurrentTime` 或 `Seek`，旧 `IAudioSource` 也绝不会被并发释放，杜绝 COM 访问冲突与 `ObjectDisposedException`，且**音频线程全程零锁**。
- **`_nextSlot` 独占所有权交接（`Interlocked.Exchange`）**：
  - 控制/线程池线程挂载或清空预备槽时执行 `var replaced = Interlocked.Exchange(ref _nextSlot, candidate)`，若 `replaced != null` 说明音频线程尚未取走，由调用方负责释放 `replaced`；
  - 音频线程在 EOF 时执行 `var next = Interlocked.Exchange(ref _nextSlot, null)`，若取到非空槽则独占消费。两条路径互斥、无锁、零双释、零泄漏。
- **采样级精准 `Read(Span<float> buffer)` 循环**：
  - 先按声道对齐长度：`int aligned = buffer.Length - (buffer.Length % _channels);`（保证多声道交错 L/R 永不错位）。
  - 在 `while (totalRead < aligned)` 内循环：
    1. 从 `_activeSlot.SampleProvider.Read(buffer.Slice(totalRead, aligned - totalRead))` 读取样本；
    2. 若 `read > 0`：`totalRead += read; continue;` —— 正确兼容解码器返回小于请求长度的分包读（partial read），绝不把中途分包读误判为 EOF；
    3. 若 `read == 0`（确认当前槽真实到达 EOF）：
       - 原子取走 `var next = Interlocked.Exchange(ref _nextSlot, null);`；
       - 若 `next is null`：`break;` 返回已读到的 `totalRead`（若 `totalRead == 0` 则向上游下游呈现真实流尾，完整保留 `ExclusiveSilenceGateWaveProvider` 在真正曲尾的 1 块排空帧逻辑）；
       - 若 `next is not null`：将旧槽记为 `retired`，执行 `Volatile.Write(ref _activeSlot, next)`，**在音频线程切槽瞬间直接调用 `onTransitioned(next.ActualTrack)` 经 `_syncContext.Post` 异步入队 UI 事件批次**（与 `OnPlaybackStopped` 同线程按 FIFO 先后入队，确保即使下一首是超短曲目，`GaplessTransitioned` 也必然严格先于后续流尾 `TrackEnded` 到达 UI 线程），而**仅将 `retired.ReleasePin()`（底层 COM 解码源 `Dispose`）投递到 `ThreadPool.UnsafeQueueUserWorkItem` 异步执行**；随后**继续本轮 `while` 循环**，在同一次 WASAPI 缓冲回调里直接用 `next` 的第 0 帧起填满剩余 `aligned - totalRead` 采样，实现 **0 静音填充帧** 的真正采样级无缝拼接（同时也天然支持长度短于单个缓冲区的极短曲目连续穿透）。
- **整链统一委托**：
  - `PlaybackChain` 不再直接持有静态单一 `Source` / `Track`，改为持有 `GaplessSampleProvider Gapless`；
  - `NAudioPlaybackService` 的 `CurrentTrack`、`Duration`、`TryGetPosition`、`Seek`（钳制在当前活跃槽 `[0, ActiveTrack.Duration]`）、`Stop`（仅将当前活跃槽归零，不回退到已退役曲目）、`OnPlaybackStopped`（按当前活跃槽校验 `IsAtNaturalEnd(NaturalEndTolerance)`）、`SwitchOutputAsync` 与 `AttachOutputAndPlayAsync`（统一调用 `chain.Gapless.SnapshotActiveState()` 获取当前活跃 `Track` 与位置）全部统一委托给 `chain.Gapless`；
  - `PlaybackChain.Dispose()` 保持先 `Output.Stop()` / `Output.Dispose()`（确保 WASAPI 渲染线程已退出），再 `Aggregator.Dispose()`，最后 `Gapless.Dispose()`（确定性释放当前活跃槽及任何未消费的 `_nextSlot`）。

### 6.3 服务层代际隔离与热切换保留（新建 `D-player.Core/Services/NAudioPlaybackService.Gapless.cs`，`< 200 LOC`）

- 在 `_chainGate` 保护下维护 `private Track? _desiredNextTrack;` 与 `private long _nextTrackVersion;`：
  - `LoadAsync`、`Unload`、`Stop`、`Dispose` 均在 `_chainGate` 内清空 `_desiredNextTrack = null` 并递增 `_nextTrackVersion`（`Stop` 同时原子撤回当前链的 `_nextSlot`，待下次 `Play` 再重新预装）。
  - `SetNextTrackAsync(Track? track)` 在 `_chainGate` 内更新 `_desiredNextTrack`、递增 `_nextTrackVersion` 并捕获当前 `chain`；后台线程池打开并校验格式完成后，再次进入 `_chainGate` 核对 `!_disposed && version == _nextTrackVersion && ReferenceEquals(_current, chain) && !chain.StopRequested`，校验不通过则在锁外释放刚打开的候选源，确保并发快速切歌/改队列时绝不串台、绝不泄漏。
  - `SwitchOutputAsync` 与 `AttachOutputAndPlayAsync` 在重建输出链（同曲换设备、共享↔独占热切、断点续播首次 `Play()` 挂载输出）时**保留 `_desiredNextTrack`**；新链安装完成后若 `_desiredNextTrack` 非空，自动以新 `_nextTrackVersion` 后台重装下一曲到新链上。
  - 暴露 `internal Task PendingNextTrackTask`（镜像既有 `PendingAttachTask`），便于确定性单元测试无 `Task.Delay` 精确等待后台预装完成。

### 6.4 队列层预装载协调（新建 `D-player.Core/ViewModels/PlaylistViewModel.Gapless.cs`，`< 240 LOC` + 少量钩子接入 `PlaylistViewModel.cs` 与 `PlaylistsViewModel.cs`）

- **订阅与生命周期**：
  - `PlaylistViewModel` 构造时增订 `_player.GaplessTransitioned` 与 `_player.StateChanged`，并在 `Cleanup()` 中与 `TrackEnded` 一并退订。
  - **严格活跃歌单隔离**：仅当 `IsActivePlaylist && CurrentIndex >= 0 && CurrentIndex < Queue.Count` 时才允许读写全局 `_player` 的预装槽；当 `IsActivePlaylist` 由 `true` 变为 `false`（跨歌单切换）时，仅重置本 VM 的本地预装跟踪字段（`_armedQueueTrack`、`_armedFilePath`、`_plannedShuffleTrack`），绝不干扰新活跃歌单对 `_player` 的操作。
- **无副作用下一首预览（`PeekNextIndex()`）**：
  - `RepeatMode.One`：返回 `CurrentIndex`（预开当前文件的独立只读解码器以实现单曲无缝循环）。
  - 顺序模式（`!ShuffleEnabled`）：`CurrentIndex + 1 < Queue.Count ? CurrentIndex + 1 : (RepeatMode == RepeatMode.List ? 0 : -1)`。
  - 随机模式（`ShuffleEnabled`）：若 `_plannedShuffleTrack` 仍在 `Queue` 中（按 `ReferenceEquals` 匹配，兼容重复文件路径）且其下标不在 `_shuffleHistory` 中，复用该候选；否则在不修改 `_shuffleHistory` 的前提下从候选集抽签（若全员已播且 `RepeatMode == RepeatMode.List`，下一轮候选优先排除 `CurrentIndex`（当 `Queue.Count > 1`），仅单曲队列取 `0`；非列表循环返回 `-1`）并缓存 `_plannedShuffleTrack = Queue[idx]`。手动点击“下一首”或走 `HandleTrackEnded` 回退时也优先消费未失效的 `_plannedShuffleTrack`，保证手动切歌与预装顺序一致。
- **独立会话代际 `_gaplessSessionToken`（与 `_playToken` 解耦）**：
  - 由于既有 `RemoveTrack` 与 `MoveTracks` 在删改非当前曲时也会自增 `_playToken`（保护异步写回不错位），无缝预装的守卫与去重改用独立的 `int _gaplessSessionToken`，**仅在 `PlayTrackAtAsync` 切换播放或 `UnloadCurrentTrack` 卸载当前曲时自增**，避免播放途中删除/拖拽其他曲目导致后续合法的 `GaplessTransitioned` 被误丢弃或无谓重开解码器。
- **触发时机、批量抑制与去重（`RefreshGaplessNextTrack()`）**：
  - 触发入口：
    1. `PlayTrackAtAsync` 入口递增 `_playToken` 与 `_gaplessSessionToken` 后**第一时间**（`await _metadataReader.ReadAsync` 之前）撤销旧预装计划（`CancelArmedGaplessPlan(clearPlayer: IsActivePlaylist)`），防止在读取元数据的 `await` 窗口内旧链恰好到达 EOF 导致过期 `GaplessTransitioned` 篡改新 `CurrentIndex`；待 `_player.Play()` 后调用 `RefreshGaplessNextTrack()` 预装下一首；
    2. `_player.StateChanged` 切入 `PlayState.Playing` 且 `IsActivePlaylist && HasCurrentTrack && _armedQueueTrack is null` 时触发（无缝覆盖**启动断点续播**后首次点击 `▶` 及 `Stop()` 后重新 `Play()`）；
    3. `HandleGaplessTransitioned` 推进 `CurrentIndex` 后立即触发（递进预装再下一首，支撑整张专辑从第 1 首连播到最后一首）；
    4. 活跃歌单的队列或全局模式变更：`Queue.CollectionChanged`（`MoveTracks`、`SortBy` 及 `PlaylistsViewModel.ApplySnapshot` 用 `BeginQueueBatch()` / `EndQueueBatch()` 合并批量变动，结束时统一刷新一次）；[PlaylistsViewModel.cs](../../../D-player.Core/ViewModels/PlaylistsViewModel.cs) 的 `ToggleShuffle` 除清理 `ViewedPlaylist` 外，若 `CurrentPlaylist` 存在且与 `ViewedPlaylist` 不同，同步调用 `CurrentPlaylist.ClearShuffleHistory()`，且 `OnShuffleEnabledChanged` 与 `OnRepeatModeChanged` 统一触发 `CurrentPlaylist?.RefreshGaplessNextTrack()`（确保浏览音乐库或其他歌单时切随机/循环也能实时刷新正在出声队列的预装槽）。
  - **路径去重避免无谓重开解码器**：若重算出的下一曲 `FilePath` 与当前已挂/在途的 `_armedFilePath` 相同（`OrdinalIgnoreCase`）且 `_armedAtSessionToken == _gaplessSessionToken`，只就地更新 `_armedQueueTrack = Queue[nextIdx]`，不重复调用 `SetNextTrackAsync`（例如删除当前曲之前的某首歌不会重开下一首的文件句柄）。
  - **元数据与封面预读**：调用 `SetNextTrackAsync` 之前先 `await _metadataReader.ReadAsync(candidate.FilePath)`（若返回 `null` 则回落 `candidate`，兼容未 stub `ReadAsync` 的既有 NSubstitute 单测），确保无缝切歌触发 `TrackChanged` 瞬间 `AlbumArtBytes` 与完整标签立刻就位，封面无空白闪烁。
- **`HandleGaplessTransitioned(Track actualTrack)` 推进细节**：
  - 入口守卫：`if (!IsActivePlaylist || _armedQueueTrack is null || _armedAtSessionToken != _gaplessSessionToken) return;`
  - 优先按对象引用 `ReferenceEquals(Queue[i], _armedQueueTrack)` 定位 `nextIndex`，未命中时按 `FilePath`（`OrdinalIgnoreCase`）从当前播放位置附近回退查找；若已被并发删除则安全返回。
  - 随机模式进入新循环轮次（`_shuffleHistory` 已满且 `RepeatMode == RepeatMode.List`）时，此时才清空 `_shuffleHistory` 并登记 `nextIndex`。
  - 将 `actualTrack` 的实测 `Duration`、`SampleRate` 与非空 `AlbumArt` 合并回写至 `Queue[nextIndex]`（若与原项相等则跳过写回，且写回期间抑制自激 `Queue.CollectionChanged` 递归刷新），更新 `CurrentIndex = nextIndex`、清空本次 `_armedQueueTrack` / `_plannedShuffleTrack`，随后立即调用 `RefreshGaplessNextTrack()` 预备再下一曲。

---

## 7. 待留给实现计划的验证口径

1. **确定性单元测试（无需音频硬件，零 `Task.Delay`）**：
   - `GaplessSampleProviderTests`：单次 `Read` 跨曲尾分包与下一曲第 0 帧的精确逐样本浮点断言（0 静音填充样本）、`A → B → C` 连续三曲拼接、短于单个缓冲区的极短音频穿透、退役 `IAudioSource` 离音频线程释放、未消费 `_nextSlot` 在替换/清空/`Dispose` 时精确释放、`TryGetCurrentTime` / `TrySeek` 与曲目切换并发 Pin 安全性。
   - `NAudioPlaybackService` 无缝确定性测试：同规格切换不调 `Output.Stop()` 且不触发 `TrackEnded`、严格按 `PositionChanged(0) → DurationChanged → TrackChanged → GaplessTransitioned` 顺序广播；跨采样率（`44.1 kHz` vs `96 kHz`）/ 跨声道（`1 ch` vs `2 ch`）与损坏下一曲静默放弃预装并回退 `TrackEnded`；`SwitchOutputAsync` 与无输出待命 `Play()` 补挂后保留并重装下一曲；`LoadAsync` / `Stop` / `Unload` / `Dispose` 代际隔离丢弃过期预装与过期回调。
   - `PlaylistViewModel` / `PlaylistsViewModel` 无缝联动测试：顺序 `A → B → C` 自动递进、`RepeatMode.One` 单曲循环、`RepeatMode.List` 尾首回环、`ShuffleEnabled` 预抽签与不提前污染历史、切换 Shuffle/Repeat 重算、`RemoveTrack`（删前曲不重开、删下一曲换绑再下一曲）、`MoveTracks`、`SortBy`、断点续播首次 `Play()` 触发预装、`AlbumArt` 预读透传、快速手动切歌（`PlayTrackAtAsync` 读标签窗口）屏蔽过期 `GaplessTransitioned`。
2. **真实音频硬件集成测试（`Category=AudioDevice`）**：
   - 复用 `TestAudio.WriteWav` 生成两段同规格（`44.1 kHz / 2 ch`）短 WAV，验证真实 WASAPI 共享与独占模式下跨曲无缝切换全程零 `OutputDeviceError`、不中断流且 `GaplessTransitioned` 正常触发。
3. **全量门禁、耦合审计与实机 GUI 验收**：
   - `tools/verify-gates.ps1 -Full -Audio`（门禁 1/2/3 全部 0 警告 0 错误，含 WinUI 冻结壳）；
   - `tools/coupling-audit/Invoke-CouplingAudit.ps1`（`0 cycles`、`0 violations`、`M6 = none`、`IPlaybackService = 25 members`、无新增 `> 600 LOC` 文件）；
   - Core WPF-free 扫描（0 命中）与全仓警告抑制扫描（0 命中）；
   - 实机 GUI 自动化/交互验证（严格先确认 `D-player` 进程数为 0，并对 `%LOCALAPPDATA%\D-player\` 下 `settings.json` / `queue.json` / `library-cache.json` 做 `try / finally` SHA-256 备份与逐字节还原），验收同规格专辑曲目拖至曲尾无缝切歌及状态同步。
