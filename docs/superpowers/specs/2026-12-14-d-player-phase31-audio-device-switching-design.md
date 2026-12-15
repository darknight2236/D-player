# Phase 31 设计：音频输出设备切换（WASAPI Shared · Core + WPF）

- 日期：2026-12-14
- 状态：已交付并验收（core + 实机 GUI，2026-12-15 · [验收记录](../../PHASE31-ACCEPTANCE.md)）
- 代码基线：`master` / `60e5f95`（Phase 30 已验收；NuGet 依赖已升至 `Microsoft.Extensions.* 11.0.1`、`z440.atl.core 7.23.0`、`WindowsAppSDK 2.7.2`、`xunit.v3 4.0.4`；WinUI 3 壳继续冻结）。
- 前置：[Phase 30 设计](2026-11-13-d-player-phase30-audio-realtime-design.md) · [Phase 30 验收](../../PHASE30-ACCEPTANCE.md) · [耦合分析](../../COUPLING.md)。

---

## 1. 背景与意图（Intent & Why）

桌面音频的典型使用场景是电脑同时连接**外接音响**与**带独立电源开关的外置 USB 解码器（经耳放连耳机）**：用户习惯先开解码器/耳放用耳机听无损音源，戴耳机累了随时切到音响；同时日常高频遇到“先打开 D-player、忘了先开解码器电源”或“播放中途直接关掉解码器电源”的情况。

本阶段要解决两个核心体验：
1. **低门槛无缝切换**：在底部播放栏提供一键输出设备菜单，并打通「设置」对话框中的「音频输出」占位区。在播放或暂停中途切设备时，保留当前曲目、播放进度、播放/暂停状态、音量、EQ 与频谱状态无缝续接，不从头重播。
2. **严格防误外放**：选「系统默认输出」时跟随 Windows 默认设备自动路由；但一旦明确指定了具体输出设备（如外置解码器），当该设备未上电或中途断电时，**绝不擅自回退到系统默认设备（音响）出声**，避免深夜佩戴耳机忘开解码器导致音响突然外放。

---

## 2. 目标、非目标与反目标

### 2.1 目标（Goals）

- 兑现预留接口 [IAudioDeviceManager](../../../D-player.Core/Services/IAudioDeviceManager.cs)，基于 `NAudio.CoreAudioApi.MMDeviceEnumerator` 枚举 `DataFlow.Render` + `DeviceState.Active` 音频输出设备（使耦合审计 M6 未消费预留服务清零为 `none`）。
- 支持两种输出偏好，统一运行在 **WASAPI Shared + EventSync + 100 ms** 模式：
  - **系统默认输出**（`PreferredDeviceId = null`）：底层使用 `WasapiPlayerBuilder.WithDefaultDeviceStreamRouting()`，由 Windows 自动跟随系统默认设备切换与插拔。
  - **指定具体设备**（`PreferredDeviceId = MMDevice.ID`）：底层使用 `WasapiPlayerBuilder.WithDevice(device)` 锁定输出至目标物理/虚拟设备。
- 双入口同步：WPF 底部 `PlayerBar` 新增一键设备选择菜单按钮 + `SettingsDialog`「音频输出」区替换为设备下拉框；选择结果持久化至 `settings.json`（`PreferredDeviceId` + `PreferredDeviceName`）。
- 热切换（`IPlaybackService.SwitchOutputAsync()`）：播放/暂停中途切设备保留曲目、秒级精度位置、播放/暂停态、音量、EQ 与频谱设置。
- **音源先就位、输出设备按需挂载**：
  - 指定设备未上电时，启动断点续播与歌单装载仍可将音源、封面、时长及断点位置完整装上界面就位（无输出待命态 `Output == null`），**不丢失断点**，**不触发歌单坏文件连跳 3 首**；
  - 用户补开设备电源后直接按 `▶`，即可当场挂载输出设备从当前位置开播；设备仍未上电时停在原地并弹出明确提示；
  - 播放中途设备断电/拔出时立即暂停在当前进度（不归零、不外放）并提示用户。

### 2.2 非目标（Non-Goals）

- **不做 WASAPI Exclusive（独占直通采样率）与 ASIO**：`AppSettings.OutputMode` 保持 `"WasapiShared"` 预留给后续阶段；`IAudioOutputFactory` 在设计上保留向 `OutputMode` 扩展的接点。
- **不做 `IMMNotificationClient` 后台常驻 COM 热插拔监听**：菜单弹出与设置对话框打开时按需枚举（实测 < 2 ms），选「系统默认」已有 Windows 原生流路由兜底，避免引入原生 COM 跨线程回调与关停释放复杂度。
- **不补齐 WinUI 3 壳 UI**：WinUI 壳自 2026-11-02 起冻结，只要求 Core 改动后继续通过门禁 3（`verify-gates.ps1 -Full` 零警告编译）。

### 2.3 反目标（Anti-Goals — 违背即视为失败）

- 指定具体设备离线时偷偷回退到系统默认设备（音响）出声。
- 解码器未开机时打开 `SettingsDialog` 修改其他设置（如音量、频谱、库目录）并点“保存”，导致原先记住的 `PreferredDeviceId` / `PreferredDeviceName` 被静默冲成「系统默认」。
- 解码器未开机时双击歌单曲目，误触发 `PlaylistViewModel.PlayTrackAtAsync` 连跳 3 首并把 `CurrentIndex` 置 `-1`；或启动断点恢复时丢掉上次曲目与位置。
- 在 DI 容器构造或解析阶段（`WasapiAudioDeviceManager`、`WasapiAudioOutputFactory`、`NAudioPlaybackService`、`PlayerViewModel` 构造函数）调用 `MMDeviceEnumerator` 访问真实硬件，破坏无声卡机器上的 `AddDPlayerCoreTests`。
- 主窗口缩至 `MinWidth="600"` 时，`PlayerBar` 右侧功能按钮区与居中传输按钮组发生像素重叠。

---

## 3. 备选方案与取舍（Approaches）

讨论阶段评估了三种实现路线：

| 方案 | 核心思路 | 优点 | 缺点与放弃原因 | 结论 |
|---|---|---|---|---|
| **方案 A（已选）** | 播放服务内聚热切 + **音源先就位、输出按需挂载**（`PlaybackChain.Output` 可空 + `OutputFaulted` + `SwitchOutputAsync()`） | 启动/双击在解码器关机时也能保留曲目与断点，不触发误跳 3 首；补开电源点 `▶` 即播；热切不断回到 `0:00`；异常逻辑内聚在 `NAudioPlaybackService`，不污染多个 VM | `PlaybackChain` 需支持无输出待命与二次挂载，服务内部状态多两条分支 | **采用** |
| **方案 B** | 维持“有链必有 `IWavePlayer`”，由 VM 层拦截专用异常并重跑 `LoadAsync` + `Seek` | `NAudioPlaybackService` 内部改动略少 | 忘开解码器启动时断点无法就位；重跑 `LoadAsync` 热切会闪回 `0:00`；设备异常特判需散落进 `MainViewModel` 与 `PlaylistViewModel` | 放弃 |
| **方案 C** | 在方案 A 基础上增加 `IMMNotificationClient` 常驻 COM 监听 | 不开菜单即可实时更新按钮图标态 | COM 多线程回调与关停清理复杂度高，按需枚举 + `WithDefaultDeviceStreamRouting` 性价比显著更优 | 放弃 |

---

## 4. 架构与 Core 契约（`D-player.Core`）

### 4.1 持久化模型（`AppSettings` & `DPlayerJsonContext`）

- 复用已有属性 `public string? PreferredDeviceId { get; init; }`（`null` 表示「系统默认输出」；非空为 `MMDevice.ID`）。
- 新增属性 `public string? PreferredDeviceName { get; init; }`（默认 `null`）：
  - 选择具体设备时同时写入设备友好名称快照；选择「系统默认输出」时置 `null`。
  - 作用：当指定设备（如外置解码器）未通电、无法出现在 Active 设备列表里时，底栏菜单、ToolTip、设置下拉框与错误提示仍能直接显示人类可读的设备名（如 `外置解码器 (USB DAC)`），而非生硬的 `{0.0.0.00000000}.{guid}`。
- `AppSettings` 已在 [DPlayerJsonContext](../../../D-player.Core/Services/DPlayerJsonContext.cs) 中，旧 `settings.json` 缺少 `PreferredDeviceName` 时自然反序列化为 `null`，无需额外迁移逻辑。

### 4.2 设备管理器（`IAudioDeviceManager` & `WasapiAudioDeviceManager`）

退休无人引用的 `StubAudioDeviceManager`（及其占位文件，或将其替换为生产实现并保留清晰命名 `WasapiAudioDeviceManager`），同时在 DI 中将 `IAudioDeviceManager` 注册为 `Singleton`。

```csharp
namespace DPlayer.Services;

public interface IAudioDeviceManager
{
    /// <summary>按需枚举当前在线的音频渲染设备（DataFlow.Render + DeviceState.Active）。</summary>
    IReadOnlyList<AudioDeviceInfo> EnumerateDevices();

    /// <summary>当前选中的设备 ID；null 表示「系统默认输出」。</summary>
    string? SelectedDeviceId { get; }

    /// <summary>当前选中设备的名称快照；SelectedDeviceId 为 null 时恒为 null。</summary>
    string? SelectedDeviceName { get; }

    /// <summary>更新内存中的当前选中设备（不直接触发切换或写盘）。</summary>
    void SelectDevice(string? deviceId, string? deviceName = null);

    /// <summary>SelectedDeviceId 或 SelectedDeviceName 发生变化时触发。</summary>
    event Action? SelectedDeviceChanged;
}
```

`WasapiAudioDeviceManager` 设计要点：
1. **构造期零硬件调用**：构造器只保存内部探针依赖（默认实现为内部 `MmDeviceProbe`，供单元测试替换为内存假探针），绝不在 ctor 中实例化 `MMDeviceEnumerator`。
2. **`EnumerateDevices()` 规则**：
   - 先通过 `TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var defaultDevice)` 读取系统默认设备 ID（拿不到时为 `null`），并及时释放 `defaultDevice`。
   - 调用 `EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)` 获取所有在线渲染终端，映射为 `AudioDeviceInfo(device.ID, device.FriendlyName, isDefault)`，随后立即释放每个 `MMDevice` 与 `MMDeviceEnumerator`。
   - 排序：默认设备（`IsDefault == true`）排在首位；其余按 `Name`（`StringComparer.CurrentCultureIgnoreCase`）升序，再用 `Id`（`StringComparer.Ordinal`）兜底稳定排序。
   - 若本机无声卡或底层抛出 COM/驱动异常，捕获并安全返回空集合 `Array.Empty<AudioDeviceInfo>()`，绝不向 UI 抛异常。
3. **`SelectDevice(deviceId, deviceName)` 规则**：
   - 空白字符串归一化为 `null`；当归一化后的 `id == null` 时，`SelectedDeviceName` 强制置 `null`。
   - 当 `id != null` 时：若传入非空白 `deviceName` 则更新快照；若 `deviceName` 为空且 `id` 与当前一致（`StringComparison.OrdinalIgnoreCase`），保留既有 `SelectedDeviceName` 快照；若 `id` 变更且未传名称则置 `null`。
   - 用内部状态锁保护读写；仅当 ID 或名称实际发生改变时，**在锁外**触发 `SelectedDeviceChanged`。

### 4.3 输出工厂与不可用异常（`IAudioOutputFactory`、`WasapiAudioOutputFactory`、`AudioOutputUnavailableException`）

1. **新增专用异常**：
   ```csharp
   namespace DPlayer.Services;

   public sealed class AudioOutputUnavailableException : InvalidOperationException
   {
       public string? DeviceId { get; }
       public AudioOutputUnavailableException(string? deviceId, string message, Exception? innerException = null)
           : base(message, innerException) => DeviceId = deviceId;
   }
   ```
2. **`WasapiAudioOutputFactory`（替换 `StubAudioOutputFactory`，DI 注册为 `Transient`）**：
   - 接收 `IAudioDeviceManager deviceManager`（内部也可注入探针或由默认探针委托驱动）。
   - `CreateOutput()` 分支逻辑：
     - **情况 1：`SelectedDeviceId is null`（系统默认输出）**
       - 检查系统是否存在默认渲染设备（`HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)`）：
         - 若无默认设备：抛出 `AudioOutputUnavailableException(null, "系统当前没有可用的音频输出设备。")`。
         - 若有默认设备：通过 `new WasapiPlayerBuilder().WithDefaultDeviceStreamRouting().WithSharedMode().WithEventSync().WithLatency(100).BuildAsync()` 构建（跟随 Windows 默认输出自动切流）。**注（工程实证）**：在 `NAudio.Wasapi 3.3.0` 中配置了 `WithDefaultDeviceStreamRouting()` 后调用同步 `Build()` 会直接抛 `InvalidOperationException`，必须使用 `BuildAsync()`；由于生产路径在 `Task.Run` 线程池（MTA）调用 `CreateOutput()`，如遇到 STA 线程调用则用 `Task.Run(...).GetAwaiter().GetResult()` 保持对现有同步 `IAudioOutputFactory` 接口的兼容。
     - **情况 2：`SelectedDeviceId` 非空（指定具体设备）**
       - 通过 `GetDevice(id)` 读取设备并检查 `State == DeviceState.Active`：
         - 若找不到设备或 `State != DeviceState.Active`：尽力读取 `device.FriendlyName`（异常时回退 `deviceManager.SelectedDeviceName ?? "所选输出设备"`），释放资源，**绝不回退默认设备**，直接抛出 `AudioOutputUnavailableException(id, $"输出设备「{displayName}」当前未连接或未开启电源。\n请开启设备电源，或在底部播放栏切换其他输出设备。")`。
         - 若在线（`Active`）：若读取到的最新 `FriendlyName` 非空且与 `deviceManager.SelectedDeviceName` 不同，顺手调用 `deviceManager.SelectDevice(id, friendlyName)` 刷新名称；构建 `new WasapiPlayerBuilder().WithDevice(device).WithSharedMode().WithEventSync().WithLatency(100).Build()`。
   - **COM 资源释放保障（工程实证）**：已核实 `NAudio.Wasapi 3.3.0` 的 `WasapiPlayer.Dispose()` 仅释放 `audioClient` 与同步事件，**不会释放外部传入的 `MMDevice`**；因此必须通过极薄的 `IWavePlayer` 包装类在 `Dispose()` 时同步释放该 `MMDevice`，同时 `MMDeviceEnumerator` 在 `CreateOutput()` 返回前即 `Dispose()`，杜绝 COM RCW 泄漏。

### 4.4 播放服务演进（`IPlaybackService` & `NAudioPlaybackService`）

1. **接口扩展**（[IPlaybackService.cs](../../../D-player.Core/Services/IPlaybackService.cs)）：
   - 新增方法：`Task SwitchOutputAsync();` —— 用当前 `_outputFactory`（即最新选中设备）重建当前曲目的音频输出链，保留播放位置、播放/暂停态、音量、EQ 与频谱设置。
   - 新增事件：`event Action<string>? OutputDeviceError;` —— 专门承载「指定输出设备未连接/未开机」及「播放中途输出设备断开」的用户可读错误提示。
   - **重要工程裁决（为什么不复用 `PlaybackError` 弹窗）**：既有 `PlaybackError` 在 `LoadAsync` 打开损坏/缺失音频文件时也会触发，而 [PlaylistViewModel.PlayTrackAtAsync](../../../D-player.Core/ViewModels/PlaylistViewModel.cs#L332-L345) 依赖 `LoadAsync` 抛异常来自动连跳最多 3 首歌；WinUI 壳的 `AppLog` 也单独订阅了 `PlaybackError`。若把所有 `PlaybackError` 接成 WPF 模态弹窗，会破坏坏文件自动跳曲流。拆出专门的 `OutputDeviceError`（同时服务内部仍保留对 `PlaybackError` 的触发或记录），既 100% 保留坏文件跳曲语义和 WinUI 契约，又让输出设备提示精准干净。

2. **构造函数与 DI 接线**：
   - `NAudioPlaybackService` 新增 `[ActivatorUtilitiesConstructor] public NAudioPlaybackService(IAudioOutputFactory outputFactory)`（委托给 internal 3 参构造器），让生产 DI 容器真正解析并消费 `WasapiAudioOutputFactory`（进而消费 `IAudioDeviceManager`）。
   - 保留 `public NAudioPlaybackService()`（内部使用 `new WasapiAudioOutputFactory(new WasapiAudioDeviceManager())`）以兼容现有 5 条 `Category=AudioDevice` 真实 WASAPI 集成测试；保留原有 `internal` 3 参构造器以兼容 14 条确定性单测。

3. **`PlaybackChain` 演进与四条核心路径**：
   - `PlaybackChain` 修改：`public IWavePlayer? Output { get; init; }`（可空，安装后引用不可变）与 `public volatile bool OutputFaulted;`。
   - 同步新增播放意图代际字段 `private long _playIntentVersion;`（受 `_chainGate` 保护），用于协调“按 `▶` 后正在补挂输出”与期间并发的 `Pause` / `Stop` / `Unload` / `Dispose`。
   - **路径一：`LoadAsync(Track track)`（区分音源失败 vs 输出设备离线）**
     1. 在线程池先执行 `old?.Dispose()` 并调用 `_sourceFactory.Create(track.FilePath)` 打开解码源。如果文件不存在/格式损坏导致 `_sourceFactory.Create` 失败，**照旧抛出异常并触发 `PlaybackError`**（保持 `PlaylistViewModel` 坏文件连跳 3 首语义与现有单测行为不变）。
     2. 音源打开成功后构建 `EqualizerSampleProvider → SampleAggregator → VolumeSampleProvider`，然后尝试 `_outputFactory.CreateOutput()` 与 `output.Init(volumeProvider)`：
        - 成功：按 Phase 30 原路径安装完整 `PlaybackChain`。
        - 捕获 `AudioOutputUnavailableException`（或输出 `Init` 阶段的设备级异常）：安全释放半成品 `output`（**保留 `source` / `equalizer` / `aggregator` / `volumeProvider`**），以 `Output = null` 安装“无输出待命链”！照常封送一次 `PositionChanged(Zero)` / `DurationChanged` / `TrackChanged`，**不抛异常、不触发 `OutputDeviceError`** —— 确保启动断点恢复（`LoadAsync` + `Seek`）在解码器尚未上电时也能安静就位不丢进度。
   - **路径二：`Play()`（快路径 vs 补挂路径）**
     - 先判断当前 `_current`：
       - 无链（`_current == null`）：按设计立即 no-op。
       - 快路径（`chain.Output != null && !chain.OutputFaulted`）：与 Phase 30 一致，在 `_chainGate` 内直接 `chain.Output.Play()`、`session = ++_playSession`、`SetState(PlayState.Playing)` 并启动 `PollPositionAsync(session)`。
       - 补挂路径（`chain.Output == null || chain.OutputFaulted`）：在 `_chainGate` 内递增 `intent = ++_playIntentVersion`，在锁外触发 `AttachOutputAndPlayAsync(chain, intent)`（受 `_loadGate` 串行化）。
     - `AttachOutputAndPlayAsync` 内：
       1. 等入 `_loadGate` 后在 `_chainGate` 内复核 `_disposed == false`、`ReferenceEquals(_current, targetChain)` 且 `intent == _playIntentVersion`（若期间用户点了 `Pause`/`Stop`/`Unload` 或切了歌，立即放弃）。读取 `track`、`resumePos = ClampToDuration(targetChain.Source.CurrentTime, track.Duration)` 与实时音量/EQ/频谱配置。
       2. 在线程池**先尝试** `_outputFactory.CreateOutput()`：
          - 若仍离线（抛 `AudioOutputUnavailableException` 或 `Init` 失败）：**绝不动原 `_current` 链、不改播放进度**！只在 `_chainGate` 内确认仍处于当前态后确保 `SetState(PlayState.Paused)`（若 `resumePos > Zero`）或 `Stopped`，并封送一次 `OutputDeviceError(ex.Message)`。
          - 若设备已上线：在线程池打开新 `source` 并 `source.CurrentTime = resumePos`（先 Seek 再 `Init`，避免旧位置残留缓冲），构建新链并 `output.Init(...)`（此时尚未拆旧链）。
       3. 回 `_chainGate` 复核 `!_disposed && ReferenceEquals(_current, targetChain) && intent == _playIntentVersion`：若校验通过，先在闸门内摘下 `targetChain`（设 `targetChain.StopRequested = true`）并安装新链、重放实时音量/频谱开关/EQ、立即 `newChain.Output.Play()`、`session = ++_playSession`、`SetState(PlayState.Playing)`，**在锁外释放旧链 `targetChain.Dispose()`**，随后启动 `PollPositionAsync(session)` 并封送一次 `PositionChanged(resumePos)`（**不重复触发 `TrackChanged`**，防止 UI 闪烁或重新落盘）；若校验不通过则锁外释放刚建好的 `newChain`，保持原状不破坏当前链。
     - **与 `PlaylistViewModel.PlayTrackAtAsync` 的交互**：当用户在解码器未开电源时双击歌单曲目，`LoadAsync` 成功（无输出就位），紧接着 `Play()` 触发一次 `OutputDeviceError` 提示弹窗并保持当前曲目停留在该首 `Paused`/`Stopped`，**不再误跳 3 首或清空队列**！
   - **路径三：`SwitchOutputAsync()`（热切核心路径）**
     1. 受 `_loadGate` 串行化（同时递增 `_playIntentVersion` 取消可能排队的补挂任务）。
     2. 在 `_chainGate` 内若 `_current == null` 或 `_disposed`，直接返回（下一次 `LoadAsync` 会自动走新设备）。
     3. 若 `_current != null`：记录 `wasPlaying = (_state == PlayState.Playing)`、`priorState = (_state == PlayState.Stopped && old.Source.CurrentTime == TimeSpan.Zero) ? PlayState.Stopped : PlayState.Paused`、`track = old.Track`、`resumePos = ClampToDuration(old.Source.CurrentTime, track.Duration)`、`cancelVersion = _loadCancelVersion` 与配置快照；同时摘下 `old`（`_current = null; old.StopRequested = true;`）。
     4. 在线程池先执行 `old.Dispose()`（彻底关闭旧音频流与设备句柄，避免切回同设备或跨驱动切流时占着端口），再打开新 `source` 并设 `source.CurrentTime = resumePos`，建立 `Equalizer → Aggregator → Volume`。
     5. 尝试 `_outputFactory.CreateOutput()` + `output.Init(volumeProvider)`：
        - 若成功：回 `_chainGate` 校验 `!_disposed && cancelVersion == _loadCancelVersion`，安装新链并重放实时配置。若 `wasPlaying` 为真则调用 `newChain.Output.Play()`、`session = ++_playSession`、`SetState(PlayState.Playing)` 并启动 `PollPositionAsync(session)`；否则置回 `priorState`。向 UI 封送 `PositionChanged(resumePos)`（不触发 `TrackChanged`）。
        - 若新设备不可用（`AudioOutputUnavailableException`）：安全释放半成品 `output`，回到 `_chainGate` 校验 `!_disposed && cancelVersion == _loadCancelVersion`；若仍有效则以 `Output = null` 安装无输出链（`Source.CurrentTime = resumePos`），状态置为 `wasPlaying || resumePos > TimeSpan.Zero ? PlayState.Paused : PlayState.Stopped`，封送 `PositionChanged(resumePos)` 与 `OutputDeviceError(ex.Message)`（**绝不外放**）；若期间已发生 `Unload`/`Dispose` 则锁外释放半成品链并丢弃。
     6. 若重开 `source` 自身失败（极罕见文件在播放途中被删）：置 `SetState(PlayState.Stopped)` 并按原逻辑处理（封送 `TrackChanged(null)`/`DurationChanged(Zero)`/`PositionChanged(Zero)`/`PlaybackError`），保证不留半死链。
   - **路径四：播放中途设备断电/拔出（`OnPlaybackStopped` 带 `e.Exception != null`）**
     - 遵守既有**无锁防死锁红线**（`OnPlaybackStopped` 由播放线程回调，**绝不获取 `_chainGate`**）：先通过 `ReferenceEquals(Volatile.Read(ref _current), chain)` 核对链身份（保留 `chain.Source.CurrentTime` 在断电那一秒不归零），置 `chain.OutputFaulted = true`，调 `SetState(PlayState.Paused)`（触发 `PlayerViewModel.HandleStateChanged` 自动把断点位置写入 `settings.json`），并向 UI 封送可读中文提示到 `OutputDeviceError`（如 `"音频输出设备已断开连接，播放已暂停。\n请检查设备电源或在底部播放栏切换输出设备。"`，避免直接暴露十六进制 HRESULT）。
     - 若后续用户在界面上按 `▶`（解码器已重新通电）或从菜单切到音响，都可从这一秒精确续播。
   - **路径五：`Pause()` / `Stop()` / `Seek()` 对 `Output == null` 与补挂窗口的兼容**
     - `Pause()`：无链 no-op；有链时递增 `_playIntentVersion`（取消任何正在排队等待完成的补挂播放意图），`chain.Output?.Pause()`，`SetState(PlayState.Paused)`。
     - `Stop()`：无链 no-op；有链时递增 `_playIntentVersion`，`chain.StopRequested = true`，`chain.Output?.Stop()`，归零 `chain.Source.CurrentTime = TimeSpan.Zero`，`SetState(PlayState.Stopped)`，封送 `PositionChanged(TimeSpan.Zero)`。
     - `Seek(pos)`：在锁内无论 `Output` 是否为 `null`，均更新 `chain.Source.CurrentTime = pos` 并广播 `PositionChanged(clamped)`。

### 4.5 `PlayerViewModel` 与 DI 注册

1. **构造器向后兼容**（[PlayerViewModel.cs](../../../D-player.Core/ViewModels/PlayerViewModel.cs)）：
   ```csharp
   public PlayerViewModel(
       IPlaybackService player,
       ISettingsPersistence persistence,
       IOptions<AppSettings> options,
       IAudioDeviceManager? deviceManager = null)
   ```
   - 尾部可选参数 `= null` 使既有 23 处 `new PlayerViewModel(_player, _persistence, _options)` 单元测试无需修改即可编译通过；DI 容器解析时自动注入 Singleton `IAudioDeviceManager`。
2. **初始化与事件接线**：
   - `Initialize()` 在读取 `settings`（或 fallback `_options.Value`）后，同步调 `_deviceManager?.SelectDevice(settings.PreferredDeviceId, settings.PreferredDeviceName)`，并赋给本地可观察属性 `SelectedDeviceId`、`SelectedDeviceName`（纯内存，零硬件访问）。
   - 订阅 `_deviceManager.SelectedDeviceChanged`（在 `CleanupAsync()` 对称退订），从 `_deviceManager` 回读最新 ID/名称并更新 `SelectedDeviceId`、`SelectedDeviceName`、`HasCustomOutputDevice`、`OutputDeviceToolTip` 与 `OutputDeviceError`（或直接在 `PlayerViewModel` 转发 `IPlaybackService.OutputDeviceError` 事件）。
   - 在 `Initialize()` 订阅 `_player.OutputDeviceError`（`CleanupAsync()` 退订）并转发给 `PlayerViewModel` 或由壳直接订阅 `IPlaybackService.OutputDeviceError`。建议：同时在 `PlayerViewModel` 或直接由 `MainWindow` 订阅 `IPlaybackService.OutputDeviceError`（`MainWindow` 已有 `MainViewModel`，在 `PlayerViewModel` 暴露 `event Action<string>? OutputDeviceError` 转发自 `_player.OutputDeviceError` 更符合 View → VM 单向风格）。
3. **公开属性与方法**：
   - `[ObservableProperty] [NotifyPropertyChangedFor(nameof(HasCustomOutputDevice), nameof(OutputDeviceToolTip))] private string? _selectedDeviceId;`
   - `[ObservableProperty] [NotifyPropertyChangedFor(nameof(OutputDeviceToolTip))] private string? _selectedDeviceName;`
   - `public bool HasCustomOutputDevice => SelectedDeviceId is not null;`
   - `public string OutputDeviceToolTip => HasCustomOutputDevice ? $"音频输出：{SelectedDeviceName ?? "指定设备"}" : "音频输出：系统默认输出";`
   - `public IReadOnlyList<AudioDeviceInfo> GetAvailableOutputDevices() => _deviceManager?.EnumerateDevices() ?? Array.Empty<AudioDeviceInfo>();`
   - `public async Task SelectOutputDeviceAsync(string? deviceId, string? deviceName = null)`：
     - 用于底栏快捷菜单点击。先更新 `_deviceManager?.SelectDevice(deviceId, deviceName)`，同步持久化 `_persistence.UpdateAsync(s => s with { PreferredDeviceId = normalizedId, PreferredDeviceName = normalizedName })`，再 `await _player.SwitchOutputAsync()`。
     - **串行防重入细节**：即便在极短时间内连点两次不同设备，`_persistence` 内部已有 `SemaphoreSlim` 串行，`_player.SwitchOutputAsync()` 内部有 `_loadGate` 串行；不过为了保证“后选的最终写进磁盘与最终切流顺序一致”，`SelectOutputDeviceAsync` 以序列化门或先等待写盘更新状态后再 `SwitchOutputAsync`（因为 `_deviceManager` 已在调用入口更新为最新目标，即使两轮依次进入 `_loadGate`，第二轮读取 `_deviceManager.SelectedDeviceId` 也会落定在用户最后点击的设备）。
   - `public async Task ApplyDialogOutputDeviceAsync(string? deviceId, string? deviceName)`：
     - 供 `SettingsDialog.Save_Click` 整体落盘后调用。先判定目标 `normalizedId` 与当前 `_deviceManager?.SelectedDeviceId` 是否不同（`!string.Equals(previousId, normalizedId, StringComparison.OrdinalIgnoreCase)`）：
       - 无论是否相同，更新 `_deviceManager?.SelectDevice(normalizedId, deviceName)`（刷新可能更新的名称快照）；
       - **只有设备 ID 真正变化时**才调用 `await _player.SwitchOutputAsync()`；用户仅修改音量/频谱设置点保存时绝不打断正在播放的音频流。
   - 保持现有 `ApplyDialogSettings(float volume, bool spectrumEnabled, double sensitivity, int colorTheme, double smoothing)` 签名不变（兼容既有单元测试 `PlayerViewModelTests.ApplyDialogSettings_UpdatesFields_WithoutPerFieldPersistence`）。
4. **DI 注册变更**（[ServiceCollectionExtensions.cs](../../../D-player.Core/Extensions/ServiceCollectionExtensions.cs)）：
   - `services.AddSingleton<IAudioDeviceManager, WasapiAudioDeviceManager>();`
   - `services.AddTransient<IAudioOutputFactory, WasapiAudioOutputFactory>();`

---

## 5. WPF 主壳交互与视觉设计

### 5.1 矢量图标（[Themes/Icons.xaml](../../../Themes/Icons.xaml)）

- 新增 `Icon.OutputDevice` 描边矢量 `Geometry`（Lucide `speaker` 音箱造型：`M4,2 H20 A2,2 0 0 1 22,4 V20 A2,2 0 0 1 20,22 H4 A2,2 0 0 1 2,20 V4 A2,2 0 0 1 4,2 Z` 等价紧凑几何 `M6,2 H18 A2,2 0 0 1 20,4 V20 A2,2 0 0 1 18,22 H6 A2,2 0 0 1 4,20 V4 A2,2 0 0 1 6,2 Z M12,14 A4,4 0 1 0 12,6 A4,4 0 1 0 12,14 Z M12,18 H12.01`，或无点纯双圆/框线以匹配 `StrokeStartLineCap="Round"` 描边风格），与其他按钮共用 `IconPath`（16×16、`StrokeThickness="1.75"`）。
- 颜色绑定：`Stroke="{Binding HasCustomOutputDevice, Converter={StaticResource BoolToAccentBrush}}"` —— 选定具体设备（如解码器/音响）时高亮为强调色，选「系统默认输出」时呈次要色，与 Shuffle / Repeat / Equalizer 高亮语言一致。

### 5.2 底部播放栏一键菜单（[PlayerBar.xaml](../../../Views/Controls/PlayerBar.xaml) & [PlayerBar.xaml.cs](../../../Views/Controls/PlayerBar.xaml.cs)）

1. **右侧按钮顺序**：`[静音(32)] [音量条] [输出设备(32)] [均衡器(32)] [设置(32)]`。
2. **三档窄窗像素预算（防撞硬约束：`MainWindow.MinWidth="600"`）**：
   - `PlayerBar` 内边距 `16,8`（左右共 `32px`）；居中传输按钮组总宽 `48×5 + 8×4 = 272px`；当主窗宽 `W` 时，右侧半区可用空间为 `(W - 32 - 272) / 2`：
     - **宽窗 `W >= 810`**：`VolumeSlider.Visibility = Visible`、`Width = 100`，右侧三按钮 `Margin = "8,0,0,0"` → 总宽 `32 + 100 + 40×3 = 252px <= 253px`（可用 `(810 - 304) / 2 = 253px`）。
     - **中窄窗 `685 <= W < 810`**：`VolumeSlider.Visibility = Visible`、`Width = 56`，右侧三按钮 `Margin = "2,0,0,0"` → 总宽 `32 + 56 + 34×3 = 190px <= 190.5px`（可用 `(685 - 304) / 2 = 190.5px`）。
     - **极窄窗 `W < 685`（最低 `600`）**：`VolumeSlider.Visibility = Collapsed`（静音钮仍保留），右侧三按钮 `Margin = "2,0,0,0"` → 总宽 `32 + 34×3 = 134px <= 148px`（`600px` 时留有 `14px` 安全间隙，绝不重叠）。
3. **点击弹窗菜单结构与深色样式**：
   - 左键点击 `OutputDeviceButton` 时实时调用 `vm.GetAvailableOutputDevices()` 构建 `ContextMenu`（`PlacementTarget = OutputDeviceButton`，`Placement = PlacementMode.Top` 向上展开以免遮挡底栏）。
   - **样式契约（Phase 26 经验延续）**：复用/提取统一深色 `ContextMenu` + `MenuItem` 模板（无原生白色图标栏），每项显示左侧勾选标记（选中项为强调色 `✓`，未选中项留等宽空白占位对齐），字体清晰可读。
   - **菜单项排布**：
     1. `系统默认输出`（当 `SelectedDeviceId == null` 时打勾）
     2. 分隔线（当有在线设备或离线已选设备时显示）
     3. 当前在线设备列表（每项显示设备友好名；若 `IsDefault == true` 可加浅灰后缀 `（系统默认）` 帮助区分；匹配 `SelectedDeviceId` 时打勾）
     4. **离线已选设备保底项**：若 `SelectedDeviceId != null` 且在在线列表中未命中，在列表末尾追加一项 `{SelectedDeviceName ?? "已选设备"}（未连接）` 并打勾（点击它仍会触发一次尝试切流/重连，适合刚刚打开解码器电源时直接点一下重连）。
     5. 若在线设备列表为空且无离线已选设备，追加一行禁用态提示 `未检测到可用音频输出设备`。
   - 点击任意有效选项：触发 `await vm.SelectOutputDeviceAsync(targetId, targetName)`，操作异常由 `OutputDeviceError` 或 `ConfirmDialog.ShowError` 兜底（`async void` 加完整 `try/catch`）。

### 5.3 设置对话框（[SettingsDialog.xaml](../../../Views/Dialogs/SettingsDialog.xaml) & [SettingsDialog.xaml.cs](../../../Views/Dialogs/SettingsDialog.xaml.cs)）

- 将「音频输出」卡片内只读文本替换为深色 `ComboBox`（`x:Name="OutputDeviceComboBox"`，直接套用 [Themes/Controls.xaml](../../../Themes/Controls.xaml) 已有深色 `ComboBox` 模板），卡片布局：`输出设备` 标签在左（或上方） + 下拉框拉伸/右对齐占满卡片宽度；卡片底部说明文字改为：
  `"WASAPI 共享模式 · 指定设备未连接时不会自动外放到其他设备"`。
- `SettingsDialog` 构造函数新增可选/显式参数或通过 `_playerViewModel` 获取 `GetAvailableOutputDevices()`，或向 `SettingsDialog` 传入 `IAudioDeviceManager?`（建议直接通过 `_playerViewModel` 或新增 `IAudioDeviceManager?` 参数——为了不改动现有多处 `SettingsDialog.Show(...)` 对外不必要的耦合，复用已传入的 `_playerViewModel` 或给 `SettingsDialog` 加 `IAudioDeviceManager` 均可行；**由于 `SettingsDialog` 本身只被 `PlayerBar` 和 `MainWindow` 两处调用，且 `PlayerViewModel` 已经暴露 `GetAvailableOutputDevices()` 与 `ApplyDialogOutputDeviceAsync()`，优先走 `_playerViewModel` 而不增加 `SettingsDialog` 新构造依赖，仅当 `_playerViewModel == null` 时才为空列表**，最小化改动面）。
- **加载与保存行为**：
  - `OnLoaded` 在内部加载抑制之后构建下拉选项集合（使用轻量内部 `OutputDeviceOption(string? Id, string? Name, string DisplayName)` 记录并设 `DisplayMemberPath = "DisplayName"`）：
    - 项 0：`OutputDeviceOption(null, null, "系统默认输出")`
    - 后续项：枚举到的所有在线设备（默认设备显示 `"{Name}（系统默认）"`，`Name` 字段保持原始友好名以便写入 `PreferredDeviceName`）
    - **离线设备保留**：若 `settings.PreferredDeviceId` 非空且在枚举列表中未找到，额外插入一项 `OutputDeviceOption(settings.PreferredDeviceId, settings.PreferredDeviceName, $"{settings.PreferredDeviceName ?? "已选设备"}（未连接）")` 并将其设为 `SelectedItem`！这样用户打开设置改音量或音乐库目录并保存时，**绝对不会冲掉暂时断电的解码器偏好**。
  - 若 `settings.json` 加载失败（`_outputDeviceLoaded == false`），保存时保留磁盘原有 `s.PreferredDeviceId` / `s.PreferredDeviceName`（与 `_libraryFoldersLoaded` 同模式）。
  - `Save_Click`：在既有的单次 `_persistence.UpdateAsync(s => s with { ... })` 中一并写入 `PreferredDeviceId` 和 `PreferredDeviceName` 并同步基础配置与 `DialogResult = true` 先关闭模态设置窗；随后在对话框调用点（`PlayerBar.SettingsBtn_Click` 与 `MainWindow.MainWindow_KeyDown`）于 UI 线程调用 `await playerViewModel.ApplyDialogOutputDeviceAsync(selectedId, selectedName)`（或关闭弹窗后即刻触发），确保若新选设备离线触发 `OutputDeviceError`，提示弹窗稳定居中于 `MainWindow` 而不会与正在关闭的 `SettingsDialog` 争抢所有者窗口。

### 5.4 错误提示弹窗接通（[MainWindow.xaml.cs](../../../Views/MainWindow.xaml.cs)）

- `MainWindow` 构造/加载时订阅 `_vm.Player.OutputDeviceError`（在 `Window_Closing` 退订）。
- 收到错误事件且 `!_isClosing` 时，使用布尔防重入标记 `_isShowingOutputError`（若弹窗已在显示则跳过重复弹框），调用 `ConfirmDialog.ShowInfo(this, "音频输出", message)`，弹窗关闭后复位标记。
- 确保：启动静默断点恢复时（解码器未开电源）走无输出静默就位，**不弹打扰框**；只有用户明确点 `▶`、手动切去离线设备、或播放中途设备断电时才弹出清晰的中文提示。

---

## 6. 测试、验收与门禁计划

### 6.1 自动化测试（全量落入默认门禁，不依赖真实声卡）

1. **`Tests/Services/WasapiAudioDeviceManagerTests.cs`（新）**
   - 默认设备排首位，其余按名称不区分大小写排序、同名称按 ID 稳定排序；
   - `SelectDevice` 空/空白 ID 归一化为 `null` 并清空名称快照；
   - `SelectDevice(sameId, null)` 保留已有 `SelectedDeviceName` 快照；
   - 底层枚举抛异常时返回空列表不崩溃；
   - `SelectedDeviceChanged` 仅在 ID 或名称实际变化时触发。
2. **`Tests/Services/WasapiAudioOutputFactoryTests.cs`（新）**
   - `SelectedDeviceId == null` 时调用默认流路由构建器，无默认设备时抛 `AudioOutputUnavailableException`；
   - 指定设备在线（`Active`）时按该设备构建输出并刷新名称；
   - 指定设备离线（`NotPresent`/`Unplugged` 或不存在）时抛携带设备友好名的 `AudioOutputUnavailableException`，**绝不回退默认设备**。
3. **`Tests/Services/NAudioPlaybackServiceDeterministicTests.cs`（扩充）**
   - 指定设备离线时 `LoadAsync` 不抛异常、曲目就位且 `Seek` 有效（无输出待命态）；
   - 无输出就位后设备恢复在线，调 `Play()` 自动补挂并从 `Seek` 秒数起播；
   - 无输出就位后设备仍离线，调 `Play()` 保持非播放态、保留位置并触发 `OutputDeviceError`；
   - 播放中调 `SwitchOutputAsync()`：旧输出 `Stop`+`Dispose` 且不误发 `TrackEnded`，新输出从原播放位置起播并维持 `Playing`；
   - 暂停态调 `SwitchOutputAsync()`：新输出挂在原位置并保持 `Paused`；
   - 播放中 `SwitchOutputAsync()` 切到离线设备：保留进度停在 `Paused`、不外放、触发 `OutputDeviceError`；
   - 播放中途输出异常停止（`StoppedEventArgs(exception)`）：状态转为 `Paused`、保留断电进度、触发 `OutputDeviceError`，设备恢复后再调 `Play()` 能原地续播。
4. **`Tests/ViewModels/PlayerViewModelTests.cs`（扩充）**
   - 启动 `Initialize()` 同步 `PreferredDeviceId` / `PreferredDeviceName` 到 `IAudioDeviceManager` 与 VM 属性；
   - `HasCustomOutputDevice` 与 `OutputDeviceToolTip` 派生正确；
   - `SelectOutputDeviceAsync` 写盘并调用 `SwitchOutputAsync()`；
   - `ApplyDialogOutputDeviceAsync` 设备 ID 未变时不调 `SwitchOutputAsync()`，改变时才调 `SwitchOutputAsync()`。
5. **`Tests/Extensions/AddDPlayerCoreTests.cs` & `Tests/Services/JsonContractParityTests.cs`（扩充）**
   - 校验 DI 容器解析出 `WasapiAudioDeviceManager` Singleton 与 `WasapiAudioOutputFactory`；
   - 校验 `AppSettings` 含 `PreferredDeviceId` + `PreferredDeviceName` 时的源生成与反射 JSON 输出逐字节一致。

### 6.2 门禁、审计与实机/GUI 验收

- **构建与门禁**：`powershell -File tools/verify-gates.ps1 -Full -Audio` 必须三关 + 5 条真实 WASAPI 测试全部通过，0 警告 0 错误。
- **耦合审计**：`powershell -File tools/coupling-audit/Invoke-CouplingAudit.ps1` 保持 `0 cycles`、`0 violations`，且 M6 `registered-but-unconsumed services` 清零为 `none`。
- **Core WPF-free 与零抑制**：`D-player.Core` 零 WPF 类型引用，全仓库零新增 `#pragma warning disable` / `NoWarn`。
- **GUI 实机走查**：按既有数据保护流程（走查前备份 `%LOCALAPPDATA%\D-player` 三份 JSON，走查后按字节还原并核对 SHA-256），覆盖真实双输出切换（播放中/暂停中互切、断电防误外放、重启恢复设备偏好、`SettingsDialog` 在离线态保存其他配置不冲掉偏好、`600×500` 极窄窗底栏无遮挡）。
