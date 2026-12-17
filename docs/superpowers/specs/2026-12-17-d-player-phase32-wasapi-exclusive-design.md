# Phase 32 设计：WASAPI Exclusive 独占音频输出模式（Core + WPF）

- 日期：2026-12-17
- 状态：已验收（2026-12-17，实现与实机 GUI 验收完成，详见 [PHASE32-ACCEPTANCE.md](../../PHASE32-ACCEPTANCE.md)）
- 代码基线：`master` / `42d49b0`（Phase 31 / 31.1 / 31.2 已验收；默认门禁 `409` + 真实音频 `5` = `414` 条测试；WinUI 3 壳继续冻结）。
- 前置：[Phase 30 设计](2026-11-13-d-player-phase30-audio-realtime-design.md) · [Phase 31 设计](2026-12-14-d-player-phase31-audio-device-switching-design.md) · [Phase 31 验收](../../PHASE31-ACCEPTANCE.md) · [耦合分析](../../COUPLING.md)。

---

## 1. 背景与意图（Intent & Why）

在 Phase 31 打通多音频输出设备热切与离线严防误外放后，D-player 已经能顺畅在音响与外置 USB 解码器 / 耳放（如本机实测的 `Gustard USB Audio 2.0`、`MOONDROP MM3A`）之间切换。然而在现有的 **WASAPI Shared（共享模式）** 下，所有音频流都必须经过 Windows 系统混音器统一重采样到系统混合格式（例如固定的 `48,000 Hz`），并经过系统 APO 音效管线处理，外置解码器无法直接锁定音源的原生采样率（`44.1 / 48 / 88.2 / 96 / 176.4 / 192 kHz` 等）。

本阶段兑现 [AppSettings.cs](../../../D-player.Core/Configuration/AppSettings.cs) 中早已预留的 `OutputMode` 扩展点，落地 **WASAPI Exclusive（独占直通模式）**：

1. **原生采样率直通 + 高位深完整协商**：绕过 Windows 混音器重采样，在保持曲目原生采样率的前提下，通过自建零分配独占格式协商器（`32-bit Float → 32-bit Int → 24-in-32 Container → 24-bit Packed → 16-bit Int`）补齐 `NAudio.Wasapi 3.3.0` 原生不支持 `32-bit Int` 与 `24-in-32` 容器的缺口，直接走 `WasapiPlayer` 零拷贝直通路径，同时完整保留现有的软件内音量、静音、10 段 EQ、FFT 频谱可视化与播放中途热切体验。
2. **契合真实桌面听歌习惯的无杂音独占锁管理**：刚启动软件做断点恢复时不抢占系统声卡；按下 `▶` 正式听歌后，暂停期间通过软件静音门控持续喂送精确全零数字静音帧（根治 `NAudio.Wasapi 3.3.0` `WasapiPlayer.Pause()` 在独占模式下不写静音导致硬件 DMA 循环复读残音的问题），既 100% 稳住外置 DAC 时钟锁（零继电器吸合声、零延迟瞬时续播），又保证绝对静音；从底栏一键切回共享模式即刻释放设备。
3. **透明诚实的错误诊断与驱动兼容性**：延续 Phase 31 严防静默越界行为的纪律——独占模式打开失败（被其他程序占用、系统未开启允许独占、硬件不支持当前曲目采样率或声道数）时，**绝不偷偷降级回共享模式重采样**，而是留在当前曲目和进度上，给出精准中文原因提示；同时针对高采样率/严格周期驱动内置 MMCSS `"Pro Audio"` 提权与三档同步周期自适应回退。

---

## 2. 目标、非目标与反目标

### 2.1 目标（Goals）

- **强类型输出模式模型与零迁移持久化**：新增 `DPlayer.Models.AudioOutputMode` 枚举（`WasapiShared = 0`、`WasapiExclusive = 1`），与 [AppSettings.cs](../../../D-player.Core/Configuration/AppSettings.cs) 的 `OutputMode` 字符串字段（`"WasapiShared"` / `"WasapiExclusive"`）双向映射；`null`/空白/未知值安全回退 `WasapiShared`，无需 `settings.json` schema 迁移，完全兼容 `DPlayerJsonContext` 源生成。
- **统一输出偏好与四象限输出工厂**：在 [IAudioDeviceManager.cs](../../../D-player.Core/Services/IAudioDeviceManager.cs) / [WasapiAudioDeviceManager.cs](../../../D-player.Core/Services/WasapiAudioDeviceManager.cs) 中统一维护 `(SelectedDeviceId, SelectedDeviceName, OutputMode)`；[WasapiAudioOutputFactory.cs](../../../D-player.Core/Services/WasapiAudioOutputFactory.cs) 支持 4 种组合：
  1. `SelectedDeviceId == null`（系统默认输出）+ `WasapiShared`：沿用 `WithDefaultDeviceStreamRouting().WithSharedMode().WithEventSync().WithLatency(100)` + `BuildAsync()`；
  2. `SelectedDeviceId == null`（系统默认输出）+ `WasapiExclusive`：鉴于 `NAudio.Wasapi 3.3.0` 硬约束 `WithDefaultDeviceStreamRouting()` 仅限标准共享模式、不可与 `WithExclusiveMode()` 混用，改为按需调用 `TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var device)` 获取当前系统默认渲染终端 `MMDevice`（**不**改写 `SelectedDeviceId`，保持用户偏好仍为「系统默认输出」），以独占构建策略（见 §4.3）构建并由包装器托管 `MMDevice` 释放；
  3. `SelectedDeviceId != null`（指定具体设备）+ `WasapiShared`：沿用 Phase 31 严格在线校验（离线绝不回退默认外放）与 `WithDevice(device).WithSharedMode().WithEventSync().WithLatency(100).Build()`；
  4. `SelectedDeviceId != null`（指定具体设备）+ `WasapiExclusive`：沿用严格在线校验（离线绝不回退默认外放），按独占构建策略与三档周期回退构建输出。
- **独占锁持有生命周期（用户已拍板：选项 A）**：
  - **启动断点恢复不抢声卡**：[IPlaybackService.cs](../../../D-player.Core/Services/IPlaybackService.cs) 的 `LoadAsync(Track track, bool attachOutput = true)` 增加默认值为 `true` 的可选参数；[MainViewModel.cs](../../../D-player.Core/ViewModels/MainViewModel.cs) 的 `RestoreLastPlayedAsync` 显式传入 `attachOutput: false`，仅打开解码源并 `Seek` 到上次断点、安装 `Output = null` 的无输出待命链（启动阶段零 WASAPI 硬件调用，绝不在用户未按 `▶` 时锁死声卡导致后台浏览器或系统静音）；
  - **开播拿锁、暂停保锁且零残音**：首次按 `▶` 复用既有 `AttachOutputAndPlayAsync` 挂载独占输出并从断点起播；起播后按 `⏸` 在独占包装器内启用**软件静音门控**（`ExclusiveSilenceGateWaveProvider`），冻结上游读取并向 `AudioRenderClient` 持续输出全零静音帧，既保持外置 DAC 时钟锁定与单周期（`~10–20ms`）瞬时续播、避免继电器反复吸合，又根治 `WasapiPlayer.Pause()` 不填静音帧引发的硬件 DMA 环形缓冲复读杂音；
  - **释放时机**：切歌重建（先 `old?.Dispose()` 释放上一曲采样率独占句柄，再打开新曲采样率独占链）、手动切回 `WasapiShared` 或切换其他设备（`SwitchOutputAsync` 先 `old.Dispose()`）、调用 `Unload()`（清空队列/移除当前曲）或关闭应用（`Dispose()`）时立即释放独占句柄。（注：`IPlaybackService.Stop()` 维持既有“停止流并归零位置、不拆链”语义；WPF 主界面无独立 Stop 按钮，用户在暂停态如需让其他软件发声，从底栏输出菜单一键切回 `WASAPI 共享模式` 即可在 `SwitchOutputAsync` 中立即释放独占锁。）
- **原生采样率直通、自建高位深协商、软件 DSP 保留与精确错误诊断（绝不静默降级）**：
  - 独占 `Init` 前由 `ExclusiveWaveFormatNegotiator` 在锁定**原生采样率**前提下按 `32-bit Float → 32-bit Int → 24-in-32 Container → 24-bit Packed → 16-bit Int` 逐级探测并零分配转换，完整保留 `EqualizerSampleProvider`、`SampleAggregator` 与 `VolumeSampleProvider`（音量 `100%` 且 EQ 关闭时即为单位增益原生采样率直通）；
  - 独占 `Init(IWaveProvider)` 失败时**绝不静默回退到共享模式重采样**；先对驱动周期/缓冲拒绝（`0x88890020` / `0x88890016` / `0x88890011`）执行三档独占同步回退，仍失败则将 `NotSupportedException`、`ArgumentException`、`COMException` 与 `InvalidOperationException` 按 `HResult` 与音频规格精准翻译为携带设备名与具体原因的中文 `AudioOutputUnavailableException`（区分被其他程序占用 `AUDCLNT_E_DEVICE_IN_USE`、系统未允许独占 `AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED`、硬件不支持当前曲目采样率或 `>2` 声道规格 `NotSupportedException` / `AUDCLNT_E_UNSUPPORTED_FORMAT`、设备断开 `AUDCLNT_E_DEVICE_INVALIDATED` 及通用独占打开失败），曲目停在原地不丢进度、通过 `OutputDeviceError` 弹出提示，且绝不误触发歌单坏文件连跳 3 首。
- **双入口 UI 同步与可见状态提示（WPF 主壳）**：
  - [PlayerBar.xaml.cs](../../../Views/Controls/PlayerBar.xaml.cs) 输出菜单顶部增加 `WASAPI 共享模式` / `WASAPI 独占模式` 单选勾选区（与下方设备列表以分隔线隔开），播放/暂停中途一键热切；
  - [SettingsDialog.xaml](../../../Views/Dialogs/SettingsDialog.xaml)「音频输出」卡片增加「输出模式」下拉框及随模式实时切换的说明文案，同时为 `OutputDeviceComboBox` 条目补齐 `ToolTip="{Binding DisplayName}"`（顺手收掉 [PHASE31-ACCEPTANCE.md](../../PHASE31-ACCEPTANCE.md) §6 观察项 2）；
  - 状态可视化：独占开启时 [PlayerBar.xaml](../../../Views/Controls/PlayerBar.xaml) 的 `OutputDeviceButton` 点亮强调色（改绑 `HasCustomOutputSettings => HasCustomOutputDevice || IsExclusiveMode`），`OutputDeviceToolTip` 在独占模式下追加 `（WASAPI 独占）`（共享模式保持既有文案不变），右侧 [TrackInfoView.xaml](../../../Views/Controls/TrackInfoView.xaml) 绑定的 `SampleRateText` 在独占模式下展示 `{sr:N0} Hz · 独占`（共享模式保持 `{sr:N0} Hz`）。

### 2.2 非目标（Non-Goals）

- **不做 ASIO 驱动输出**：超出 WASAPI 生态，留待未来独立评估。
- **不引入软件侧重采样器（SRC / `MediaFoundationResampler`）兜底独占采样率不匹配**：软件重采样会违背独占直通的初衷；遇到硬件不支持的采样率时明确告知用户并建议切回共享模式或切换设备。
- **不做多声道（`> 2` 声道如 5.1/7.1）自动下混为立体声**：仅支持同声道与单/双声道无损互转（1↔2）；多声道音源在双声道 DAC 独占下不支持时明确提示音频规格（采样率与声道数）不兼容，避免静默丢失环绕声道。
- **不接管硬件终端主音量（`WasapiPlayer.DeviceVolume`）**：应用继续使用 `VolumeSampleProvider` 在软件层平滑控制 `0%~100%` 音量（避免切换独占时硬件被拉到 100% 导致炸耳）；需要满刻度直通的用户直接将软件音量调至 `100%` 并关闭 EQ、由外置解码器/耳放物理旋钮控音量即可。
- **不引入 `IMMNotificationClient` 常驻热插拔监听**：明确说明——在「系统默认输出 + 独占模式」下，独占流锁定的是打开流那一刻的系统默认终端，用户在 Windows 声音设置里更改默认设备时**不会**像共享自动流路由那样无缝热迁，会在下次切歌或再次点击输出菜单时重新解析最新默认终端。
- **不修改冻结的 `D-player.WinUI` 壳 UI**：WinUI 壳自 2026-11-02 冻结，只要求 Core 改动后门禁 3（`verify-gates.ps1 -Full`）保持 0 警告 0 错误编译通过。

### 2.3 反目标（Anti-Goals — 违背即视为失败）

- 独占模式打开失败（被占用 / 未勾选独占权限 / 不支持当前采样率或声道规格）时偷偷回退到 WASAPI 共享模式出声。
- 启动断点恢复（用户尚未按 `▶`）时触发 `MMDeviceEnumerator` 或 `WasapiPlayer.Init` 抢占声卡独占锁，导致刚打开软件就把后台浏览器/系统静音或弹出报错框。
- 独占模式下按 `⏸` 暂停直接直调 `WasapiPlayer.Pause()`，导致硬件 DMA 环形缓冲反复复读最后一段有声样本产生“哒哒”杂音。
- 独占模式下因 `NAudio.Wasapi 3.3.0` 不支持 `32-bit Int` / `24-in-32` 容器，导致仅接受该格式的 XMOS USB DAC 打不开或像本机 `NVIDIA High Definition Audio` 一样被无故降级到 `16-bit`。
- 独占模式下播放硬件不支持采样率或声道数的曲目时，`Init` 抛出的 `NotSupportedException` 未被识别为输出设置异常，反而被当成音频文件损坏导致 [PlaylistViewModel.cs](../../../D-player.Core/ViewModels/PlaylistViewModel.cs) 连跳 3 首并清空 `CurrentIndex`。
- 在 `SettingsDialog` 中未改动输出设备与输出模式（仅改音量、频谱或音乐库目录）点保存时，误触发 `SwitchOutputAsync()` 打断正在播放的独占流，或冲掉离线设备偏好 / `OutputMode`。
- 任何新增或修改源码文件超过 `600 LOC` 触发耦合审计 `M5` 新增超标告警（[PlayerViewModel.cs](../../../D-player.Core/ViewModels/PlayerViewModel.cs) 当前已 `585 LOC`，本阶段必须将输出相关成员拆入 `PlayerViewModel.Output.cs` partial 文件；格式协商器独立置入 `ExclusiveWaveFormatNegotiator.cs`）。
- 在 DI 构造或服务解析阶段触碰真实音频硬件，破坏无声卡环境下的 `AddDPlayerCoreTests`。

---

## 3. 备选方案与取舍（Approaches）

### 3.1 架构实现路线对比

| 方案 | 核心思路 | 优点 | 缺点与放弃原因 | 结论 |
|---|---|---|---|---|
| **方案一（已选）** | 在 `IAudioDeviceManager` 统一承载 `(SelectedDeviceId, SelectedDeviceName, OutputMode)`；`IPlaybackService.LoadAsync(Track, bool attachOutput = true)` 增加默认参数，仅启动恢复传 `attachOutput: false` 走无输出待命链 | `IPlaybackService` 成员数维持 `23` 零膨胀，现有 414 条测试与冻结 WinUI 壳源码级兼容；正常双击切歌与自动下一首一次建链到位、无双重解码开销；输出目标偏好收口单一权威源 | `IAudioDeviceManager` 职责由纯设备扩展为“设备 + 输出模式”偏好管理（两者本就强内聚，属正向收拢）；`PlaybackResumeTests` 的启动恢复 NSubstitute 断言需同步更新为显式钉住 `attachOutput: false` | **采用** |
| **方案二** | `IPlaybackService.LoadAsync(Track)` 签名不变；独占模式下所有 `LoadAsync` 一律先建无输出待命链，靠紧跟的 `Play()` 触发后台 `AttachOutputAndPlayAsync` 补挂 | `IPlaybackService` 与 `MainViewModel` 零签名改动 | 正常双击切歌与自动下一首（`await LoadAsync(meta); Play();`）每次都会触发 `AttachOutputAndPlayAsync` 重走 `OpenSourceAndPipeline`，造成**每切一首歌都要把音频文件打开解码两次**的冗余 IO 与切换延迟 | 放弃 |
| **方案三** | `IAudioDeviceManager` 只管设备；`OutputMode` 挂到 `IPlaybackService` 属性并修改 `IAudioOutputFactory.CreateOutput(AudioOutputMode)` | `IAudioDeviceManager` 字面职责保持最窄 | “发到哪台设备”与“用共享还是独占打开”被拆散到两个单例服务，`PlayerViewModel` 需双边同步；增大 `IPlaybackService` 接口体积并牵动既有工厂测试替身 | 放弃 |

### 3.2 独占锁持有生命周期对比

| 选项 | 行为 | 优点 | 代价 | 结论 |
|---|---|---|---|---|
| **选项 A（已选）** | 启动断点恢复不锁声卡（`attachOutput: false`）；按 `▶` 开播后，`⏸` 暂停期间保持独占链不断开（经软件静音门控喂送精确全零帧）；切歌/切回共享/卸载/关闭时释放 | 启动不把电脑静音；听歌途中暂停/恢复零延迟瞬时响应且绝对静音，避免外置 USB DAC 反复掉锁、重锁采样率与继电器吸合声 | 暂停期间其他程序暂时无法使用该声卡，需在底栏输出菜单一键切回 `WASAPI 共享模式` 释放 | **采用** |
| **选项 B** | 仅 `Playing` 态持有独占锁，启动待命与按 `⏸` 暂停都立即释放独占句柄，按 `▶` 重新挂载 | 暂停瞬间浏览器视频立刻有声 | 每次暂停再继续都要重新执行 `IAudioClient.Initialize`，外置 USB DAC 容易出现 50–150ms 锁频停顿与继电器咔哒声 | 放弃 |

---

## 4. 架构与 Core 契约（`D-player.Core`）

### 4.1 输出模式模型与持久化映射（新文件 `D-player.Core/Models/AudioOutputMode.cs`）

```csharp
namespace DPlayer.Models;

/// <summary>WASAPI 音频输出模式。</summary>
public enum AudioOutputMode
{
    /// <summary>WASAPI 共享模式（经过系统混音器，多应用共存）。</summary>
    WasapiShared = 0,

    /// <summary>WASAPI 独占模式（绕过系统混音器，原生采样率直通）。</summary>
    WasapiExclusive = 1
}

/// <summary>AudioOutputMode 与 settings.json 字符串值的双向映射辅助。</summary>
public static class AudioOutputModes
{
    public const string WasapiSharedValue = "WasapiShared";
    public const string WasapiExclusiveValue = "WasapiExclusive";

    public static AudioOutputMode ParseOrDefault(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return AudioOutputMode.WasapiShared;

        return string.Equals(value.Trim(), WasapiExclusiveValue, StringComparison.OrdinalIgnoreCase)
            ? AudioOutputMode.WasapiExclusive
            : AudioOutputMode.WasapiShared;
    }

    public static AudioOutputMode Normalize(AudioOutputMode mode) =>
        mode == AudioOutputMode.WasapiExclusive
            ? AudioOutputMode.WasapiExclusive
            : AudioOutputMode.WasapiShared;

    public static string ToSettingValue(this AudioOutputMode mode) =>
        mode == AudioOutputMode.WasapiExclusive
            ? WasapiExclusiveValue
            : WasapiSharedValue;
}
```

- [AppSettings.cs](../../../D-player.Core/Configuration/AppSettings.cs) 既有字段 `public string OutputMode { get; init; } = "WasapiShared";` 保持类型、属性名与默认值不变（仅将注释从“预留”更新为生产字段说明）。
- `DPlayerJsonContext` 已包含 `AppSettings`，旧 `settings.json` 中的 `"OutputMode": "WasapiShared"`、缺失字段或历史/未知值（如 `"Asio"`）均无痛兼容并安全解析。

### 4.2 设备管理器扩展（[IAudioDeviceManager.cs](../../../D-player.Core/Services/IAudioDeviceManager.cs) & [WasapiAudioDeviceManager.cs](../../../D-player.Core/Services/WasapiAudioDeviceManager.cs)）

`IAudioDeviceManager` 扩充两个成员（所有既有成员签名不变；NSubstitute `Substitute.For<IAudioDeviceManager>()` 对 `AudioOutputMode` 属性默认返回 `0 = WasapiShared`，既有单测零破坏）：

```csharp
public interface IAudioDeviceManager
{
    IReadOnlyList<AudioDeviceInfo> EnumerateDevices();
    string? SelectedDeviceId { get; }
    string? SelectedDeviceName { get; }

    /// <summary>当前选中的 WASAPI 输出模式；默认 <see cref="AudioOutputMode.WasapiShared"/>。</summary>
    AudioOutputMode OutputMode { get; }

    void SelectDevice(string? deviceId, string? deviceName = null);

    /// <summary>更新内存中的当前输出模式（不直接触发切流或写盘）。</summary>
    void SelectOutputMode(AudioOutputMode mode);

    /// <summary>SelectedDeviceId、SelectedDeviceName 或 OutputMode 发生变化时触发。</summary>
    event Action? SelectedDeviceChanged;
}
```

`WasapiAudioDeviceManager` 规则：
1. 在既有 `_gate` 锁内维护 `private AudioOutputMode _outputMode = AudioOutputMode.WasapiShared;`。
2. `SelectOutputMode(AudioOutputMode mode)` 先经 `AudioOutputModes.Normalize(mode)` 归一化（防御非法强转枚举值），仅当 `_outputMode != normalized` 时更新字段，并在**锁外**触发 `SelectedDeviceChanged`。
3. 构造期继续保持零 COM / 零硬件访问。

### 4.3 独占高位深格式协商与零分配 PCM 转换（新文件 `D-player.Core/Services/ExclusiveWaveFormatNegotiator.cs` · 工程裁决 A）

> **工程裁决 A（Builder Check IL + 本机硬件实证）**：
> 反汇编 `NAudio.Wasapi 3.3.0` 的 `WasapiFormatAdaptation` 与实机只读探针证实：
> 1. `NAudio` 内置的 `FindSupportedExclusiveFormatAtSampleRate` 在 `bits == 32` 时固定生成 `MEDIASUBTYPE_IEEE_FLOAT`，绝不探测或转换 **`32-bit Integer PCM`** 与 **`24-in-32 Container PCM`**（`wBitsPerSample = 32, wValidBitsPerSample = 24, MEDIASUBTYPE_PCM`）。本机 `F24G40F (NVIDIA High Definition Audio)` 在 `48 kHz` 独占下实测 `24in32 = True, 24p = False`，`NAudio` 默认会退化至 `16-bit`；大量 XMOS / USB Audio 2.0 外置 DAC（含 `Gustard USB Audio 2.0` 一类终端）在独占模式下也要求 `32-bit Int` 或 `24-in-32`。
> 2. `WasapiPlayer.ConfigureExclusiveFormat` 入口前 6 条指令会先调用 `Client.IsFormatSupported(Exclusive, source.WaveFormat)`，命中即零包装直通采用。
> 3. `NAudio.Core 3.3.0` 的 `WaveFormatExtensible` 已提供公开构造器 `new WaveFormatExtensible(int rate, int bits, int channels, bool useIeeeFloat, int validBitsPerSample, int channelMask)`，可零反射构造上述全部 5 种规范 `WAVEFORMATEXTENSIBLE`。

`ExclusiveWaveFormatNegotiator`（`internal static class`）契约：
1. **入口签名**：
   ```csharp
   internal static IWaveProvider Negotiate(
       IWaveProvider sourceProvider,
       Func<WaveFormat, bool> isFormatSupported)
   ```
   - 生产调用方传入 `format => wasapiPlayer.IsFormatSupported(format)`；单测传入确定性谓词。
2. **原生采样率锁定 & 声道候选**（绝不重采样）：
   - 读取 `sampleRate = sourceProvider.WaveFormat.SampleRate` 与 `sourceChannels = sourceProvider.WaveFormat.Channels`；
   - 声道候选列表：
     - `sourceChannels == 2` → `[2, 1]`（必要时通过 `StereoToMonoSampleProvider` 适配单声道终端）；
     - `sourceChannels == 1` → `[1, 2]`（必要时通过 `MonoToStereoSampleProvider` 适配立体声独占 DAC，极常见于单声道历史录音）；
     - `sourceChannels > 2` → 仅 `[sourceChannels]`（不静默丢弃多声道，不被支持时直接报错）。
3. **5 档位深/编码优先级探测**（对每个声道候选按从高到低依次构造 `new WaveFormatExtensible(sampleRate, bits, channels, useIeeeFloat, validBitsPerSample, channelMask: 0)` 并调用 `isFormatSupported`）：
   1. **`32-bit IEEE Float`**：`bits: 32, useIeeeFloat: true, validBitsPerSample: 32`
      - 若 `sourceChannels == targetChannels` 且源本就是 32-bit IEEE Float，可直接用 `sourceProvider` 零转换直通（或其 `WaveFormat` 为 `WaveFormatExtensible` 包装以满足驱动校验）；
   2. **`32-bit Integer PCM`**：`bits: 32, useIeeeFloat: false, validBitsPerSample: 32`
      - 将钳制到 `[-1.0f, +1.0f]` 的浮点样本线性量化至有符号 32-bit 小端整数（`Math.Clamp(Math.Round(clamped * 2147483647.0), int.MinValue, int.MaxValue)`）；
   3. **`24-in-32 Container PCM`**：`bits: 32, useIeeeFloat: false, validBitsPerSample: 24`
      - 将钳制到 `[-1.0f, +1.0f]` 的浮点样本量化至 24-bit 有符号整数 `[-8388608, 8388607]`，左移 8 位（`sample24 << 8`）以 MSB 高位对齐写入 32-bit 小端容器、低 8 位清零（符合 Windows WDM/KS `KSDATAFORMAT_SUBTYPE_PCM` 规范）；
   4. **`24-bit Packed PCM`**：`bits: 24, useIeeeFloat: false, validBitsPerSample: 24`
      - 写入 3 字节小端有符号 24-bit 整数 `[-8388608, 8388607]`；
   5. **`16-bit Integer PCM`**：`bits: 16, useIeeeFloat: false, validBitsPerSample: 16`
      - 写入 2 字节小端有符号 16-bit 整数 `[-32768, 32767]`。
4. **音频线程零堆分配纪律**（延续 Phase 30 红线）：
   - 内部转换器 `ExclusivePcmWaveProvider` 持有复用的 `private float[] _sampleBuffer` 暂存区，仅在请求样本数大于当前长度时扩容，日常 `Read(byte[] buffer, int offset, int count)` 路径零堆分配。
5. **无命中行为**：
   - 全部候选均返回 `false` 时抛出 `NotSupportedException`，由 §4.4 包装器按 `sourceChannels` 精确翻译为采样率不支持（`<= 2` 声道）或音频规格不支持（`> 2` 声道）的中文 `AudioOutputUnavailableException`。

### 4.4 输出工厂、静音门控暂停与三档独占周期回退（[WasapiAudioOutputFactory.cs](../../../D-player.Core/Services/WasapiAudioOutputFactory.cs) · 工程裁决 B & C）

> **工程裁决 B（独占暂停软件静音门控）**：
> `NAudio.Wasapi 3.3.0` IL 核实显示 `WasapiPlayer.Pause()` 仅将 `playbackState` 置为 `Paused`，`PlayThread` 中 `IAudioClient` 仍维持 `Start()` 运行态并直接跳过 `FillBuffer`，既不调用 `IAudioClient.Stop()` 也不写 `AUDCLNT_BUFFERFLAGS_SILENT`。在独占模式下，硬件 DMA 会循环重放环形缓冲内残留的最后一段有声 PCM 造成刺耳“哒哒”复读杂音；若改调 `IAudioClient.Stop()` 又会导致外置 USB DAC 停时钟触发静音继电器吸合声，违背选项 A。
> 因此，在独占模式下通过轻量内部 `ExclusiveSilenceGateWaveProvider` 包裹最终送入 `WasapiPlayer.Init` 的 `IWaveProvider`：暂停时**不**调用内层 `_inner.Pause()`，而是拉起 `_silenceGate.IsPaused = true` 停止读取上游源（冻结 `Source.CurrentTime`、暂停期 `Seek` 安全生效）并持续输出 `Array.Clear` 全 `0x00` 字节（在 16/24-packed/24-in-32/32-int PCM 与 IEEE 754 float 下全零字节均为精确数字静音 `0`）。既 100% 锁死外置 DAC 时钟（零继电器声、单周期 `~10–20ms` 瞬时续播），又保证所有驱动绝对静音。
>
> **工程裁决 C（MMCSS `"Pro Audio"` + 独占三档同步周期回退）**：
> `NAudio.Wasapi 3.3.0` 的 `WasapiPlayer.InitializeWithEventSync` 在独占模式下将 `latencyMilliseconds` 同时作为 `hnsBufferDuration` 和 `hnsPeriodicity` 传入 `IAudioClient.Initialize`，且仅捕获 `0x88890019`（`AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED`）重对齐，不处理 `0x88890020`（`AUDCLNT_E_INVALID_DEVICE_PERIOD`）、`0x88890016`（`AUDCLNT_E_BUFFER_SIZE_ERROR`，`192 kHz` 32-bit 下 `100ms` 达 `153.6 KB`，常超 HDAudio/USB DMA 缓冲上限）或 `0x88890011`（`AUDCLNT_E_EVENTHANDLE_NOT_EXPECTED`）。本机 4 台活跃终端实测 `DefaultDevicePeriod` 均为 `10.00 ms`。
> 因此，共享模式保持 `WithSharedMode().WithEventSync().WithLatency(100)` 不变；独占模式统一附加 `.WithMmcssThreadPriority("Pro Audio")`，并按以下三档策略在 `Init` 阶段透明回退（仅当 `Init` 抛出这 3 个同步/周期相关 `COMException` 时释放失败的 `_inner` 播放器、保留同一 `MMDevice` 句柄切至下一档重试）：
> 1. `ExclusiveSyncStrategy.EventPreferred`（首选）：`.WithExclusiveMode().WithEventSync().WithLatency(20).WithMmcssThreadPriority("Pro Audio")`（`20ms` 在 `192 kHz` 32-bit 立体声仅约 `30 KB`，低延迟且稳定）；
> 2. `ExclusiveSyncStrategy.EventDevicePeriod`（次选）：通过 `device.CreateAudioClient()` 读取 `DefaultDevicePeriod` 换算毫秒（`Math.Max(1, (int)Math.Round(period / 10000.0))`，读不到或 `<= 0` 时兜底 `10ms`），以 `.WithExclusiveMode().WithEventSync().WithLatency(defaultPeriodMs).WithMmcssThreadPriority("Pro Audio")` 重试；
> 3. `ExclusiveSyncStrategy.PollingFallback`（终极兜底）：`.WithExclusiveMode().WithPollingSync().WithLatency(60).WithMmcssThreadPriority("Pro Audio")`（`WasapiPlayer` 轮询模式传入 `hnsPeriodicity = 0`，由驱动自主决定周期，兼容拒绝独占事件回调的声卡）。

#### 1) 内部后端接口 `IWasapiOutputBackend` 演进

```csharp
internal enum ExclusiveSyncStrategy
{
    EventPreferred = 0,
    EventDevicePeriod = 1,
    PollingFallback = 2
}

internal interface IWasapiOutputBackend
{
    bool HasDefaultEndpoint();
    IWavePlayer CreateDefaultRoutingOutput();
    DeviceLookupResult TryGetDefaultDevice(out IDisposable? deviceHandle);
    DeviceLookupResult TryGetDevice(string deviceId, out IDisposable? deviceHandle);
    IWavePlayer CreateDeviceOutput(
        IDisposable deviceHandle,
        AudioOutputMode mode,
        ExclusiveSyncStrategy syncStrategy = ExclusiveSyncStrategy.EventPreferred);
    bool IsFormatSupported(IWavePlayer player, WaveFormat format);
}
```

生产实现 `MmDeviceWasapiOutputBackend` 要点：
- `CreateDefaultRoutingOutput()`：保持 Phase 31 实现不变（`WithDefaultDeviceStreamRouting().WithSharedMode().WithEventSync().WithLatency(100)` + `BuildAsync()`，STA 线程卸载至线程池等待）。
- `TryGetDefaultDevice(out IDisposable? deviceHandle)`：通过 `using var enumerator = new MMDeviceEnumerator();` 调用 `enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var device)`；若不存在或非 `DataFlow.Render`，释放并返回 `Exists: false`；若存在，读取 `device.State == DeviceState.Active` 与尽力读取 `FriendlyName`（捕获 `COMException` 允许为 `null`），移交 `deviceHandle` 返回；异常时释放并返回不可用，杜绝 RCW 泄漏。
- `CreateDeviceOutput(IDisposable deviceHandle, AudioOutputMode mode, ExclusiveSyncStrategy syncStrategy)`：
  - `WasapiShared`：`new WasapiPlayerBuilder().WithDevice(device).WithSharedMode().WithEventSync().WithLatency(100).Build()`；
  - `WasapiExclusive`：
    - `EventPreferred`：`.WithDevice(device).WithExclusiveMode().WithEventSync().WithLatency(20).WithMmcssThreadPriority("Pro Audio").Build()`；
    - `EventDevicePeriod`：用 `using var ac = device.CreateAudioClient();` 读取 `ac.DefaultDevicePeriod` 换算毫秒（异常/非法值兜底 `10ms`），`.WithDevice(device).WithExclusiveMode().WithEventSync().WithLatency(periodMs).WithMmcssThreadPriority("Pro Audio").Build()`；
    - `PollingFallback`：`.WithDevice(device).WithExclusiveMode().WithPollingSync().WithLatency(60).WithMmcssThreadPriority("Pro Audio").Build()`。
- `IsFormatSupported(IWavePlayer player, WaveFormat format)`：若 `player is WasapiPlayer wasapiPlayer` 则返回 `wasapiPlayer.IsFormatSupported(format)`；否则返回 `true`（兼容未重写格式探测的假测试替身）。

#### 2) 四象限 `CreateOutput()` 分流

1. **快照读取**：读取 `selectedDeviceId`（空白归一化为 `null`）与 `mode = AudioOutputModes.Normalize(_deviceManager.OutputMode)`。
2. **`selectedDeviceId is null && mode == AudioOutputMode.WasapiShared`（默认 + 共享）**：
   - `HasDefaultEndpoint()` + `CreateDefaultRoutingOutput()`，返回 `WasapiManagedWavePlayer(player, deviceHandle: null, deviceId: null, displayName: "系统默认输出", mode: WasapiShared, backend: _backend)`。
3. **`selectedDeviceId is null && mode == AudioOutputMode.WasapiExclusive`（默认 + 独占）**：
   - 调用 `TryGetDefaultDevice(out var deviceHandle)`；无默认设备或离线或异常时释放句柄并抛 `AudioOutputUnavailableException(null, "系统当前没有可用的音频输出设备。", ex)`；
   - **绝不**调用 `_deviceManager.SelectDevice(...)` 锁定该设备 ID（保持用户偏好仍为「系统默认输出」）；
   - `displayName = ResolveDisplayName(lookup.FriendlyName, "系统默认输出")`；
   - 以 `ExclusiveSyncStrategy.EventPreferred` 调用 `CreateDeviceOutput(deviceHandle, WasapiExclusive)`，返回 `WasapiManagedWavePlayer(player, deviceHandle, deviceId: null, displayName, WasapiExclusive, _backend)`。
4. **`selectedDeviceId is not null`（指定设备 + 共享 / 独占）**：
   - 沿用 Phase 31 `TryGetDevice(selectedDeviceId, out deviceHandle)`、严格离线校验（绝不回退默认设备！）与并发保护的名称刷新；
   - 以 `ExclusiveSyncStrategy.EventPreferred`（共享模式忽略此参）调用 `CreateDeviceOutput(deviceHandle, mode)` 并返回 `WasapiManagedWavePlayer(player, deviceHandle, selectedDeviceId, displayName, mode, _backend)`。

#### 3) 统一包装器 `WasapiManagedWavePlayer`（由原 `DisposingDeviceWavePlayer` 演进）

职责汇总：
1. **句柄托管与事件转发**：`PlaybackStopped` 经由包装器中转订阅/退订（便于在独占 `Init` 回退替换 `_inner` 时迁移订阅，并在底层异常停止时清除 `_isExclusiveGatedPause` 标志）；`Dispose()` 幂等释放 `_inner.Dispose()` 并在 `finally` 中释放可选 `_deviceHandle?.Dispose()`。
2. **独占 `Init(IWaveProvider waveProvider)` 全链路**：
   - **共享模式**：直接调用 `_inner.Init(waveProvider)`；异常按共享文案封装为 `AudioOutputUnavailableException`。
   - **独占模式**：
     1. 按策略序列 `[EventPreferred, EventDevicePeriod, PollingFallback]` 执行初始化（首轮直接复用构造期已建好的 `_inner`，仅当需要回退到下一档且 `_deviceHandle != null` 时先安全 `Dispose` 旧 `_inner` 再调 `_backend.CreateDeviceOutput(_deviceHandle, WasapiExclusive, nextStrategy)` 重建 `_inner` 并重新挂接 `PlaybackStopped` 订阅）；
     2. 每轮内先经 `ExclusiveWaveFormatNegotiator.Negotiate(waveProvider, fmt => _backend.IsFormatSupported(_inner, fmt))` 拿到设备原生支持的高位深 `IWaveProvider`，再包一层 `ExclusiveSilenceGateWaveProvider`，送入 `_inner.Init(gatedProvider)`；
     3. 若 `_inner.Init` 抛出 `COMException` 且 `HResult` 属于 `{ 0x88890020 (INVALID_DEVICE_PERIOD), 0x88890016 (BUFFER_SIZE_ERROR), 0x88890011 (EVENTHANDLE_NOT_EXPECTED) }` 且还有下一档回退策略，则记录并继续下一档重试；
     4. 其他异常或三档全部耗尽时，按下方异常映射表转换为精准中文 `AudioOutputUnavailableException(_deviceId, message, ex)` 抛出。
3. **独占静音门控 `Play()` / `Pause()` / `Stop()` / `PlaybackState`**：
   - `Pause()`：共享模式直接 `_inner.Pause()`；独占模式若 `_silenceGate != null` 且当前在播放（`_inner.PlaybackState == PlaybackState.Playing`），置 `_silenceGate.IsPaused = true` 与 `_isExclusiveGatedPause = true`，**不**调用 `_inner.Pause()`。
   - `Play()`：独占模式先置 `_isExclusiveGatedPause = false` 与 `_silenceGate?.SetPaused(false)`，再调 `_inner.Play()`（若底层已在门控暂停中运行，`_inner.Play()` 为幂等无操作，下一硬件周期立即无缝输出真实音频）。
   - `Stop()`：先清除 `_isExclusiveGatedPause = false` 与 `_silenceGate?.SetPaused(false)`，再调 `_inner.Stop()`。
   - `PlaybackState`：若 `_isExclusiveGatedPause && _inner.PlaybackState == PlaybackState.Playing`，返回 `PlaybackState.Paused`；否则返回 `_inner.PlaybackState`。
4. **中文诊断异常映射表**：

```csharp
private const int AudclntEDeviceInvalidated       = unchecked((int)0x88890004);
private const int AudclntEUnsupportedFormat       = unchecked((int)0x88890008);
private const int AudclntEDeviceInUse             = unchecked((int)0x8889000A);
private const int AudclntEExclusiveModeNotAllowed = unchecked((int)0x8889000E);
private const int AudclntEEventHandleNotExpected  = unchecked((int)0x88890011);
private const int AudclntEBufferSizeError         = unchecked((int)0x88890016);
private const int AudclntEInvalidDevicePeriod     = unchecked((int)0x88890020);
```

| 条件 | 产出的 `AudioOutputUnavailableException.Message`（保留原异常作 `InnerException`） |
|---|---|
| `WasapiExclusive` + `0x8889000A`（`AUDCLNT_E_DEVICE_IN_USE`） | `输出设备「{_displayName}」正被其他程序占用，无法开启 WASAPI 独占模式。\n请关闭正在发声的其他程序，或在底部播放栏切回 WASAPI 共享模式。` |
| `WasapiExclusive` + `0x8889000E`（`AUDCLNT_E_EXCLUSIVE_MODE_NOT_ALLOWED`） | `输出设备「{_displayName}」未允许独占控制。\n请在 Windows 声音设置中勾选“允许应用程序独占控制该设备”，或在底部播放栏切回 WASAPI 共享模式。` |
| `WasapiExclusive` + (`NotSupportedException` / `ArgumentException` / `0x88890008` `AUDCLNT_E_UNSUPPORTED_FORMAT`) | 读 `sr = waveProvider?.WaveFormat?.SampleRate ?? 0`、`ch = waveProvider?.WaveFormat?.Channels ?? 0`：<br>• `sr > 0 && ch > 2` → `输出设备「{_displayName}」在 WASAPI 独占模式下不支持当前曲目的音频规格（{sr:N0} Hz / {ch} 声道）。\n请切换其他输出设备，或在底部播放栏切回 WASAPI 共享模式。`<br>• `sr > 0 && ch <= 2` → `输出设备「{_displayName}」在 WASAPI 独占模式下不支持当前曲目的采样率（{sr:N0} Hz）。\n请切换其他输出设备，或在底部播放栏切回 WASAPI 共享模式。`<br>• 其他 → `输出设备「{_displayName}」在 WASAPI 独占模式下不支持当前曲目的音频格式。\n请切换其他输出设备，或在底部播放栏切回 WASAPI 共享模式。` |
| `WasapiExclusive` + `0x88890004`（`AUDCLNT_E_DEVICE_INVALIDATED`） | `输出设备「{_displayName}」已断开连接或不可用。\n请检查设备电源或在底部播放栏切换其他输出设备。` |
| `WasapiExclusive` + 三档回退后仍报 `0x88890020` / `0x88890016` / `0x88890011` 或其他 `COMException` / `InvalidOperationException` | `无法在输出设备「{_displayName}」上开启 WASAPI 独占模式。\n请检查设备连接与驱动状态，或在底部播放栏切回 WASAPI 共享模式。` |
| `WasapiShared` + 上述任一异常 | 延续 Phase 31 文案：`输出设备「{_displayName}」无法打开或已断开连接。\n请检查设备电源或在底部播放栏切换其他输出设备。` |

> **模块解耦收益**：`ExclusiveWaveFormatNegotiator`、`ExclusiveSilenceGateWaveProvider` 与三档周期回退均封装在输出工厂侧，`NAudioPlaybackService` 依然完全不感知设备名、输出模式或 WASAPI HRESULT 细节。

### 4.5 播放服务与启动待命接线（[IPlaybackService.cs](../../../D-player.Core/Services/IPlaybackService.cs)、[NAudioPlaybackService.cs](../../../D-player.Core/Services/NAudioPlaybackService.cs)、[NAudioPlaybackService.OutputSwitching.cs](../../../D-player.Core/Services/NAudioPlaybackService.OutputSwitching.cs)、[MainViewModel.cs](../../../D-player.Core/ViewModels/MainViewModel.cs)）

1. **接口更新**：
   - `IPlaybackService.LoadAsync` 改为 `Task LoadAsync(Track track, bool attachOutput = true);`。
   - 接口成员数仍为 `23`；所有只传 `track` 的既有调用点（`PlaylistViewModel.PlayTrackAtAsync`、WinUI 壳、单测）均保持源码兼容且默认 `attachOutput = true`。
2. **`NAudioPlaybackService.LoadAsync(Track track, bool attachOutput = true)` 与 `BuildChain`**：
   - `BuildChain` 增加 `bool attachOutput` 参数：
     - 当 `attachOutput == false`：只调用 `OpenSourceAndPipeline` 打开解码器并构建 EQ / 频谱 / 音量节点，**完全跳过 `_outputFactory.CreateOutput()` 与 `output.Init(...)`**，直接以 `output: null` 调用 `FinalizeChain` 安装无输出待命链；
     - 当 `attachOutput == true`：维持 Phase 31 行为（构建并 `Init` 输出；捕获输出设置异常时回落 `output = null` 无输出待命链而不抛异常，避免误触发歌单坏文件连跳 3 首）。
3. **纵深防御异常判定**：
   - [NAudioPlaybackService.OutputSwitching.cs](../../../D-player.Core/Services/NAudioPlaybackService.OutputSwitching.cs) 的 `IsOutputSetupException(Exception ex)` 扩展为：
     ```csharp
     private static bool IsOutputSetupException(Exception ex) =>
         ex is AudioOutputUnavailableException or COMException or InvalidOperationException or NotSupportedException or ArgumentException;
     ```
4. **启动恢复不抢声卡（选项 A 落地）**：
   - [MainViewModel.cs](../../../D-player.Core/ViewModels/MainViewModel.cs) `RestoreLastPlayedAsync` 调用改为：
     ```csharp
     await _player.LoadAsync(track, attachOutput: false).ConfigureAwait(true);
     ```
   - 随后照常执行 `_player.Seek(position)` 与 `Player.SaveLastPlayedState()`。用户首次按 `▶` 时自动触发 `AttachOutputAndPlayAsync` 挂载独占/共享输出并从断点位置续播。
5. **跨采样率切歌与暂停/切换语义复核**：
   - **切歌（如 `44.1 kHz` → `96 kHz`）**：`LoadAsync` 线程池内先执行 `old?.Dispose()` 彻底释放上一首的独占 `IAudioClient`，再构建新曲的 `WasapiPlayer` 并以 `96 kHz` 执行协商与 `Init`，无同设备自冲突。
   - **暂停（`Pause()`）**：`NAudioPlaybackService.Pause()` 照旧调用 `chain.Output.Pause()` 并保持 `chain.Output` 存活；独占模式下由 `WasapiManagedWavePlayer` 内部的静音门控接管实现锁时钟 + 精确静音，再次 `Play()` 单周期瞬间恢复。
   - **热切（`SwitchOutputAsync()`）**：先 `old.Dispose()` 释放旧句柄（从独占切回共享时立即释放硬件独占锁），再用新 `(SelectedDeviceId, OutputMode)` 在 `resumePos` 重建并恢复原播放/暂停态；若用户停留在启动待命态时主动在菜单点了切换独占，立即尝试建链以第一时间反馈设备是否被占用或支持当前曲目规格。

### 4.6 `PlayerViewModel` 拆分与状态同步（[PlayerViewModel.cs](../../../D-player.Core/ViewModels/PlayerViewModel.cs) + 新文件 `D-player.Core/ViewModels/PlayerViewModel.Output.cs` · 工程裁决 D）

> **工程裁决 D（耦合审计 `M5` 护栏）**：[PlayerViewModel.cs](../../../D-player.Core/ViewModels/PlayerViewModel.cs) 当前已有 `585 LOC`，逼近 `Invoke-CouplingAudit.ps1` `M5` 的 `600 LOC` 阈值。本阶段将 Phase 31 的音频输出字段、属性、事件转发、UI 同步上下文封送以及本阶段新增的 `OutputMode` 逻辑整体迁入同类的 `D-player.Core/ViewModels/PlayerViewModel.Output.cs`（`public partial class PlayerViewModel`），保证拆后两个文件均远低于 `600 LOC`（预计 `~430 LOC` + `~240 LOC`）。

核心公开面与行为：
1. **属性与通知联动**：
   ```csharp
   [ObservableProperty]
   [NotifyPropertyChangedFor(
       nameof(HasCustomOutputDevice),
       nameof(HasCustomOutputSettings),
       nameof(OutputDeviceToolTip))]
   private string? _selectedDeviceId;

   [ObservableProperty]
   [NotifyPropertyChangedFor(nameof(OutputDeviceToolTip))]
   private string? _selectedDeviceName;

   [ObservableProperty]
   [NotifyPropertyChangedFor(
       nameof(IsExclusiveMode),
       nameof(HasCustomOutputSettings),
       nameof(OutputDeviceToolTip),
       nameof(SampleRateText))]
   private AudioOutputMode _outputMode = AudioOutputMode.WasapiShared;

   public bool IsExclusiveMode => OutputMode == AudioOutputMode.WasapiExclusive;
   public bool HasCustomOutputDevice => SelectedDeviceId is not null;
   public bool HasCustomOutputSettings => HasCustomOutputDevice || IsExclusiveMode;

   public string OutputDeviceToolTip
   {
       get
       {
           var target = HasCustomOutputDevice
               ? SelectedDeviceName ?? "指定设备"
               : "系统默认输出";
           return IsExclusiveMode
               ? $"音频输出：{target}（WASAPI 独占）"
               : $"音频输出：{target}";
       }
   }

   public string SampleRateText =>
       CurrentTrack?.SampleRate is { } sr
           ? (IsExclusiveMode ? $"{sr:N0} Hz · 独占" : $"{sr:N0} Hz")
           : "";
   ```
   - 共享模式下 `OutputDeviceToolTip` 与 `SampleRateText` 输出与 Phase 31 逐字一致，34 条既有 `PlayerViewModelTests` 零破坏。
2. **初始化与事件同步**：
   - `Initialize()` 在同步 `PreferredDeviceId` / `PreferredDeviceName` 之后，解析 `AudioOutputModes.ParseOrDefault(settings.OutputMode)` 并调用 `ApplyOutputMode(mode)`（更新 `OutputMode` 与 `_deviceManager?.SelectOutputMode(mode)`，构造期零硬件访问、不写盘）。
   - `SyncSelectedDeviceFromManager()` 同步回读 `SelectedDeviceId`、`SelectedDeviceName` 与 `OutputMode = AudioOutputModes.Normalize(_deviceManager.OutputMode)`。
3. **快捷菜单模式切换入口 `SelectOutputModeAsync(AudioOutputMode mode)`**：
   - 先归一化 `var nextMode = AudioOutputModes.Normalize(mode);`；
   - 若 `OutputMode == nextMode && !_player.IsOutputUnavailable`：直接返回（不重复写盘、不打断播放）；
   - 否则与 `SelectOutputDeviceAsync` **共用同一个 `_deviceSelectVersion`** 代际计数器（`Interlocked.Increment(ref _deviceSelectVersion)`，防止用户短时间内连续点击设备与模式发生交叉竞态）：立即调用 `ApplyOutputMode(nextMode)`，执行 `await _persistence.UpdateAsync(s => s with { OutputMode = nextMode.ToSettingValue() })`，复核 `version == Volatile.Read(ref _deviceSelectVersion)` 后调用 `await _player.SwitchOutputAsync()`。
4. **设置弹窗同步入口 `ApplyDialogOutputDeviceAsync` 扩充**：
   ```csharp
   public async Task ApplyDialogOutputDeviceAsync(
       string? deviceId,
       string? deviceName = null,
       AudioOutputMode outputMode = AudioOutputMode.WasapiShared)
   ```
   - 尾部默认参数保持既有双参单测源码兼容；
   - 计算 `deviceChanged = !string.Equals(previousId, nextId, StringComparison.OrdinalIgnoreCase)` 与 `modeChanged = previousMode != nextMode`；
   - 递增 `_deviceSelectVersion`，先同步更新设备与模式到 VM 与 `_deviceManager`；
   - **仅当 `(deviceChanged || modeChanged)` 且 `version == Volatile.Read(ref _deviceSelectVersion)` 时**才调用 `await _player.SwitchOutputAsync()`（用户仅改音量/频谱/库目录点保存时绝不打断正在播放的独占流）。

---

## 5. WPF 主壳交互与视觉设计

### 5.1 底部播放栏按钮与一键菜单（[PlayerBar.xaml](../../../Views/Controls/PlayerBar.xaml) & [PlayerBar.xaml.cs](../../../Views/Controls/PlayerBar.xaml.cs)）

1. **高亮规则**：`OutputDeviceButton` 内矢量图标的 `Path.Stroke` 改为：
   `Stroke="{Binding HasCustomOutputSettings, Converter={StaticResource BoolToAccentBrush}}"`。
   - 无论是指定了具体外置设备，还是在「系统默认输出」下开启了 **WASAPI 独占模式**，底栏音箱图标均亮起深紫强调色，一眼可辨；
   - 按钮仍为 `32×32`，不新增任何按钮，Phase 31 的 `810 / 685 px` 三档窄窗防重叠像素预算与 Phase 31.1 竖向悬浮音量胶囊完全不受影响。
2. **弹出菜单结构（`OutputDeviceBtn_Click`）**：
   - 顶部为输出模式二选一勾选区，下方以分隔线承接既有设备列表：
     1. `WASAPI 共享模式`（`IsChecked = !vm.IsExclusiveMode`，点击调用 `SelectOutputModeFromMenuAsync(vm, AudioOutputMode.WasapiShared)`）
     2. `WASAPI 独占模式`（`IsChecked = vm.IsExclusiveMode`，点击调用 `SelectOutputModeFromMenuAsync(vm, AudioOutputMode.WasapiExclusive)`）
     3. `Separator`（`OutputDeviceMenuSeparatorStyle`）
     4. `系统默认输出`（`IsChecked = vm.SelectedDeviceId is null`）
     5. `Separator`（`OutputDeviceMenuSeparatorStyle`）
     6. 当前在线设备列表（默认设备带次要色后缀 `（系统默认）`）
     7. 离线已选设备保底项（`{SelectedDeviceName ?? "已选设备"}（未连接）`，如有）或无设备禁用提示（与 Phase 31 一致）
   - `SelectOutputModeFromMenuAsync` 采用与 `SelectOutputDeviceFromMenuAsync` 相同的 `async void` + `try / catch` + `ConfirmDialog.ShowError` 兜底模式，绝不让未捕获异常逃逸到 UI 线程。

### 5.2 设置对话框（[SettingsDialog.xaml](../../../Views/Dialogs/SettingsDialog.xaml) & [SettingsDialog.xaml.cs](../../../Views/Dialogs/SettingsDialog.xaml.cs)）

1. **「音频输出」卡片布局**：
   - 将原单行 `DockPanel` 升级为双行 `StackPanel`（对齐同窗「音频可视化」卡片的 `Margin="0,0,0,8"` 与标签 `Width="80"` 视觉节奏；弹窗主体已有 `ScrollViewer`，新增约 `36px` 行高无裁剪风险）：
     - 第 1 行（`Margin="0,0,0,8"`）：`输出设备` + `OutputDeviceComboBox`（`DataTemplate` 内的 `TextBlock` 补充 `ToolTip="{Binding DisplayName}"`，解决长设备名截断悬停不可见问题）；
     - 第 2 行：`输出模式` + `OutputModeComboBox`（使用轻量 `OutputModeOption(AudioOutputMode Mode, string DisplayName)`：`WASAPI 共享模式` / `WASAPI 独占模式`）。
   - 卡片底部 `TextBlock` 命名 `x:Name="OutputModeHintText"`，随 `OutputModeComboBox.SelectionChanged` 即时刷新：
     - 共享模式：`"WASAPI 共享模式 · 与其他应用混音输出，指定设备未连接时不会自动外放到其他设备"`
     - 独占模式：`"WASAPI 独占模式 · 绕过系统混音器按原生采样率直通，播放/暂停期间其他程序无法使用该设备"`
2. **加载、保存与关窗切流**：
   - `OnLoaded` 先在加载前完成 `OutputModeComboBox.ItemsSource` 初始化，读取 `settings.OutputMode` 经 `AudioOutputModes.ParseOrDefault` 选中对应项并刷新 `OutputModeHintText`，随后置 `_outputModeLoaded = true`（确保 `settings.json` 加载失败时保留磁盘原有 `s.OutputMode`，与 `_outputDeviceLoaded` 同等防护）。
   - `Save_Click` 在同一次 `_persistence.UpdateAsync(s => s with { ... })` 中同时落盘 `PreferredDeviceId`、`PreferredDeviceName` 与 `OutputMode`，记录 `_savedOutputMode` 后关闭弹窗（`DialogResult = true`）。
   - `SettingsDialog.Show(...)` 关窗返回 `true` 后，经 `ApplySavedOutputDeviceAsync` 将 `(selection.Id, selection.Name, savedMode)` 一并交给 `playerViewModel.ApplyDialogOutputDeviceAsync(...)`，保证独占切换失败弹出的 `"音频输出"` 提示框居中于 `MainWindow`。

### 5.3 右侧曲目信息面板（[TrackInfoView.xaml](../../../Views/Controls/TrackInfoView.xaml)）

- `TrackInfoView.xaml` 第 47 行已直接绑定 `{Binding SampleRateText}`，XAML 无需改动；切换至独占模式且当前有曲目时自动即时刷新为 `{SampleRate:N0} Hz · 独占`，切回共享模式即时恢复 `{SampleRate:N0} Hz`。

---

## 6. 测试、验收与门禁计划

### 6.1 自动化测试（全量落入默认门禁 `Category!=AudioDevice`，零真实声卡依赖）

1. **`Tests/Services/ExclusiveWaveFormatNegotiatorTests.cs`（新）**
   - 5 档位深优先级选择（`32f > 32i > 24in32 > 24p > 16i`），验证只允许 `24-in-32` 时准确命中 `wBitsPerSample = 32, wValidBitsPerSample = 24, SubFormat = MEDIASUBTYPE_PCM` 而绝不退化到 `16-bit`；
   - 数值转换精度与满幅钳制：验证 `Float → 32-bit Int`、`Float → 24-in-32`（低字节恒 `0x00`、高 24 位对齐）、`Float → 24-bit Packed`、`Float → 16-bit Int` 在 `-1.0f / 0.0f / +0.5f / +1.0f / +1.5f(超幅钳制)` 下的逐字节输出正确；
   - 声道适配：单声道源在双声道独占设备自动升 2ch、双声道源在单声道设备降 1ch、`5.1`（6 声道）源在仅支持 2ch 设备上直接抛 `NotSupportedException` 而不丢弃声道；
   - 任何格式均不支持该采样率时抛 `NotSupportedException`。
2. **`Tests/Services/WasapiAudioDeviceManagerTests.cs`（扩充）**
   - `AudioOutputModes.ParseOrDefault`：覆盖 `"WasapiExclusive"`、大小写混合/带首尾空格、`"WasapiShared"`、`null`/空白、未知值（如 `"Asio"`）回退 `WasapiShared`；`ToSettingValue` 覆盖两合法枚举与非法强制转换枚举；
   - `WasapiAudioDeviceManager.OutputMode` 默认为 `WasapiShared`；`SelectOutputMode` 仅在实际变更时触发 `SelectedDeviceChanged`，重复设相同模式不重复触发，非法枚举值归一化为 `WasapiShared`。
3. **`Tests/Services/WasapiAudioOutputFactoryTests.cs`（扩充）**
   - 默认设备 + `WasapiExclusive`：调用 `TryGetDefaultDevice` + `CreateDeviceOutput(handle, WasapiExclusive, EventPreferred)`，**绝不**调用 `CreateDefaultRoutingOutput()`，**不**改写 `SelectedDeviceId`，释放输出时同步释放默认设备句柄；无默认设备或离线时抛 `AudioOutputUnavailableException(null, ...)`；
   - 指定设备 + `WasapiExclusive`：透传 `WasapiExclusive`，离线时绝不回退默认设备；
   - **独占静音门控暂停测试**：向独占 `WasapiManagedWavePlayer.Init` 喂入有声（非零样本）上游 `IWaveProvider`，验证 `Play()` 时底层读到非零字节；`Pause()` 后不调用内层 `Pause()`、`PlaybackState == Paused`、底层继续拉取时收到的字节**全为 `0x00`** 且上游 `Read` 计数不再增长；再次 `Play()` 后无缝恢复拉取非零上游样本；`Stop()` 与异常 `PlaybackStopped` 正确复位门控态；
   - **三档同步周期回退测试**：模拟 `Init` 首轮（`EventPreferred`）抛 `0x88890020`（`INVALID_DEVICE_PERIOD`）→ 释放旧内层并保留 `deviceHandle` 切到 `EventDevicePeriod` 重试成功；模拟前两轮分别抛 `0x88890016`（`BUFFER_SIZE_ERROR`）与 `0x88890011`（`EVENTHANDLE_NOT_EXPECTED`）→ 切到 `PollingFallback` 成功；三档全败时释放所有内层且抛中文 `AudioOutputUnavailableException`；
   - `Init` 异常诊断矩阵：覆盖 `0x8889000A`（被占用）、`0x8889000E`（未允许独占）、`NotSupportedException` / `0x88890008`（2ch 报采样率、`6ch` 报采样率 + 声道规格）、`0x88890004`（断连）及共享/独占通用兜底文案。
4. **`Tests/Services/NAudioPlaybackServiceDeterministicTests.cs`（扩充）**
   - `LoadAsync(track, attachOutput: false)`：完全不调用 `_outputFactory.CreateOutput()`，`IsOutputUnavailable == true`，曲目/时长就位且 `Seek` 有效；
   - 启动待命态首次 `Play()`：触发 `AttachOutputAndPlayAsync` 创建输出并从 `Seek` 位置起播；
   - 播放中 `Pause()` 保持输出实例不 `Dispose`，再次 `Play()` 直接在原输出实例上恢复（不重建输出）；
   - 切歌 `LoadAsync(track2)` 先 `Dispose` 旧输出再创建并 `Init` 新输出；
   - `IWavePlayer.Init` 直接抛出 `NotSupportedException` 时，`LoadAsync` 静默回落无输出待命（不抛异常、不发 `PlaybackError`），随后 `Play()` 或 `SwitchOutputAsync()` 停在非播放态并触发 `OutputDeviceError`。
5. **`Tests/ViewModels/PlayerViewModelTests.cs`（扩充）**
   - 构造期从 `AppSettings.OutputMode` 同步 `OutputMode` 到 VM 与 `IAudioDeviceManager`（零硬件调用、不写盘）；
   - `IsExclusiveMode`、`HasCustomOutputSettings`、`OutputDeviceToolTip` 与 `SampleRateText` 在「默认+共享 / 默认+独占 / 指定设备+共享 / 指定设备+独占 / 无曲目+独占」五种组合下派生准确；
   - `SelectOutputModeAsync`：切换模式写盘并调 `SwitchOutputAsync()`；同模式且输出健康跳过切流与写盘；同模式但输出不可用时重试 `SwitchOutputAsync()`；与 `SelectOutputDeviceAsync` 快速并发交错点击时仅最后代际调用 `SwitchOutputAsync()`；
   - `ApplyDialogOutputDeviceAsync`：仅模式变化（设备 ID 不变）时调用 `SwitchOutputAsync()`；设备与模式均未变时不调用 `SwitchOutputAsync()`；`SelectedDeviceChanged` 后台线程封送同样同步 `OutputMode`。
6. **`Tests/ViewModels/PlaybackResumeTests.cs`（同步更新既有断言）**
   - 将既有 6 处正向 `Received(1).LoadAsync(...)` 与 3 处 `DidNotReceive().LoadAsync(...)` 显式更新为验证 `attachOutput: false`（与 `Arg.Any<bool>()`），把“启动断点恢复绝不提前挂载音频输出”钉成永久回归断言。
7. **`Tests/Services/JsonContractParityTests.cs`（扩充）**
   - `AppSettings_SourceGenMatchesReflection` 覆盖 `OutputMode = "WasapiExclusive"` 的源生成与反射序列化逐字节对照。

### 6.2 门禁、审计与实机 GUI 验收

- **全量门禁**：`powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio` —— 门禁 1（Core+WPF+Tests 0 警告 0 错误）、门禁 2（全部默认测试通过）、5 条真实 WASAPI 集成测试通过、门禁 3（WinUI 壳 0 警告 0 错误）。
- **耦合审计**：`powershell -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1` —— 保持 `0 cycles`、`0 violations`、`M6 = none`、`IPlaybackService = 23 members`，且本阶段新增/修改文件（含 `ExclusiveWaveFormatNegotiator.cs`、`WasapiAudioOutputFactory.cs`、`PlayerViewModel.cs`、`PlayerViewModel.Output.cs`、`NAudioPlaybackService.OutputSwitching.cs`、`PlayerBar.xaml.cs`、`SettingsDialog.xaml.cs`）全部 `< 600 LOC`。
- **静态红线**：`D-player.Core` 零 WPF 类型引用，全仓库零 `#pragma warning disable` / `NoWarn`。
- **发布自检**：`dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` 通过。
- **本机实机 GUI 走查**（走查前备份 `%LOCALAPPDATA%\D-player\` 三份 JSON，走查后按字节还原并核对 SHA-256；自动化 GUI 走查继续使用全静音测试 WAV 验证状态/落盘/防误外放且不打扰桌面环境，同时结合 §6.1 确定性有声样本单测 100% 钉住独占 `Pause()` 期间输出精确 `0x00` 静音帧且不消耗上游样本）：
  1. 在 `settings.json` 写入 `OutputMode = "WasapiExclusive"` + 断点位置后启动软件，验证启动阶段无报错弹窗、曲目与断点安静就位且未抢占声卡；
  2. 点击 `▶` 在线物理终端（如 `MOONDROP MM3A` / `Realtek` / `Gustard USB Audio 2.0`）以 WASAPI 独占模式起播，验证进度推进、`PlayerBar` 输出图标亮紫、`ToolTip` 含 `（WASAPI 独占）`、`TrackInfoView` 显示 `44,100 Hz · 独占`；
  3. 播放中途按 `⏸` 暂停再按 `▶` 续播，验证位置无缝续接；播放中途在底栏菜单执行 `WASAPI 独占模式 ↔ WASAPI 共享模式` 热切，验证不断流不归零且 `settings.json` 实时落盘；
  4. 打开 `SettingsDialog` 验证「输出设备」+「输出模式」下拉同步、长设备名 `ToolTip` 生效、说明文案随下拉实时切换，且仅改频谱灵敏度点保存时不中断当前独占播放；
  5. 构造本机端点独占不支持的高采样率静音测试 WAV（如在最高支持 `96 kHz` 的 `MOONDROP MM3A` 上播放 `192 kHz` WAV，或离线指定设备），验证独占失败弹 `"音频输出"` 中文原因弹窗、不静默降级共享、不触发歌单连跳 3 首；
  6. 复核 `600×500` 极窄窗下 `PlayerBar` 按钮与弹出菜单零重叠。

---

## 7. 留给实现者的工程细节裁量边界（What's Left to the Builder）

以下细节不影响外部行为、测试契约与架构边界，由实现者在编码阶段结合上下文自行裁定：

- `AudioOutputModes` 转换辅助方法是与 `AudioOutputMode` 同置 `D-player.Core/Models/AudioOutputMode.cs` 还是单独拆文件（推荐同置一文件保持精简）；
- `ExclusiveSilenceGateWaveProvider` 与 HRESULT 中文错误格式化逻辑是作为私有/内部类留在 `WasapiAudioOutputFactory.cs`、`ExclusiveWaveFormatNegotiator.cs` 还是再拆小文件（只要确保每个文件均远低于 `600 LOC` 即可）；
- `SettingsDialog.xaml` 中「音频输出」双行之间的纵向间距微调（`8px`~`10px`）与 `OutputModeOption` 内部记录命名；
- 弹窗提示句末标点与换行微调（须保留核心诊断要素：设备名、具体原因/采样率或声道规格数值、以及“切回 WASAPI 共享模式”或对应排查引导）。
