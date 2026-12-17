# Phase 32 验收记录（WASAPI Exclusive 独占音频输出模式 · Core + WPF，2026-12-17）

- 日期：2026-12-17
- 分支：`feat/phase32-wasapi-exclusive`（隔离 worktree `.worktrees/phase32-wasapi-exclusive`，基线 `master` / `a5cc779`）
- 本阶段代码提交区间：`a5cc779..61ea4b6`（6 条，首个代码提交 `5d6eea8`、末提交 `61ea4b6`：`AudioOutputMode` 与设备管理器扩展 / 独占高位深协商与静音门控 / 输出工厂四象限与三档周期回退 / 启动断点无输出待命与异常防御 / `PlayerViewModel.Output.cs` 拆分与热切 / WPF 底栏模式菜单与设置弹窗同步；Task 7 验收与现状文档提交另计）
- 本轮验收测量点：**`61ea4b6`（干净已提交工作树，无产品/测试代码改动）**；本文档自身的提交另计
- 设计：[2026-12-17-d-player-phase32-wasapi-exclusive-design.md](./superpowers/specs/2026-12-17-d-player-phase32-wasapi-exclusive-design.md)
- 范围：`D-player.Core`（`AudioOutputMode` 模型、`ExclusiveWaveFormatNegotiator` + `ExclusiveSilenceGateWaveProvider`、`WasapiAudioOutputFactory` + `WasapiManagedWavePlayer`、`IPlaybackService.LoadAsync(track, attachOutput = true)`、`PlayerViewModel.Output.cs` 拆分）+ WPF 主壳（`PlayerBar` 模式单选区与强调色高亮、`SettingsDialog` 双行同步与动态提示文案）+ 27 条新增默认单元测试 + 1 条独占真机自然播完音频回归；`D-player.WinUI` 壳冻结，零文件改动（仅门禁 3 零警告编译通过）
- **本文档覆盖全量门禁、独立静态核对、Release 单文件发布自检与本机实机 GUI 走查（§5）。GUI 于 2026-12-17 在 `bin\Debug\net11.0-windows\D-player.exe` 上使用全静音测试 WAV（`44,100 Hz` 与 `192,000 Hz`）实测，三份用户数据已按字节还原并完成 SHA-256 核对。**

---

## 1. 门禁读数

入口：`powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio`，末行：

```text
all requested steps passed.
```

| 关 | 命令 | 实测（2026-12-17，`61ea4b6`） |
|---|---|---|
| 门禁 1 | `dotnet build D-player.slnf -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（3.96 s） |
| 门禁 2 | `dotnet test D-player.slnf -c Debug -v q --filter Category!=AudioDevice` | **436 通过 / 0 失败 / 0 跳过**（含终审修复与独占曲尾 `0x88890016` 回归单测） |
| 音频 | `dotnet test D-player.slnf -c Debug -v q --filter Category=AudioDevice` | **6 通过 / 0 失败 / 0 跳过**（新增真实声卡独占自然播完并推进下一首回归） |
| 门禁 3 | `dotnet build D-player.WinUI/D-player.WinUI.csproj -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（11.87 s） |

- 全量测试口径：**442 = 436 默认 + 6 真实音频**。Phase 31.1/31.2 验收基线为 `414 = 409 + 5`，本阶段默认测试 **+27**、真实音频集成测试 **+1**（逐条见 §2）。
- 测试命令未加 `--nologo`（MTP 不识别 `--nologo`，会导致零测试运行并返回退出码 8）。
- 门禁 1/3 的 0 警告是在全仓零 `#pragma warning disable` / `NoWarn` 前提下取得的（§3 核对），且后端统一使用 `MMDevice.CreateAudioClient()` 避开 `NAudio.Wasapi 3.3.0` 已过时的 `MMDevice.AudioClient`（`CS0618`）。

---

## 2. 新增与扩充测试清单（+27 条默认测试 + 1 条独占真机音频回归）

| 文件 | 新增 | 用例 / 变更 |
|---|---|---|
| `Tests/Services/WasapiAudioDeviceManagerTests.cs`（扩充，6 → 8） | +2 | `AudioOutputModes_ParseNormalizeAndFormat_HandleAllVariantsAndFallbacks`、`SelectOutputMode_NormalizesAndRaisesChangedOnlyOnActualChange` |
| `Tests/Services/ExclusiveWaveFormatNegotiatorTests.cs`（新，6） | +6 | `Negotiate_SelectsHighestPrioritySupportedBitDepth_Including32IntAnd24In32`、`Negotiate_PcmConversions_ProduceExpectedLittleEndianBytes`、`Negotiate_PcmConversions_ClampOverrangeSamplesAndAlignFrameReads`、`Negotiate_AdaptsMonoAndStereo_ButRejectsUnsupportedMultichannelWithoutDownmix`、`SilenceGate_WhenPaused_OutputsZeroBytesWithoutPullingUpstream_AndResumesCleanly`、`SilenceGate_AtEndOfStream_EmitsSingleAlignedSilentDrainBlock_ThenReturnsZero_AndRecoversOnSubsequentData` |
| `Tests/Services/WasapiAudioOutputFactoryTests.cs`（扩充，12 → 21） | +9 | `CreateOutput_DefaultSelectionExclusive_UsesDefaultDeviceWithoutPinningSelectedDeviceId`、`CreateOutput_DefaultSelectionExclusive_WhenNoDefaultDevice_ThrowsUnavailable`、`CreateOutput_SpecificDeviceExclusive_PassesExclusiveModeAndNeverFallsBackWhenOffline`、`ExclusiveMode_PauseAndResume_UsesSilenceGateWithoutPausingInnerPlayer`、`ExclusiveMode_PauseSilenceGate_ResetsOnStopAndFaultedPlaybackStopped`、`ExclusiveMode_PauseSilenceGate_StaysMutedDuringInnerStopAndDispose_AndResetsAfterStop`、`ExclusiveMode_SyncPeriodFallback_MigratesSubscriptionAndPreservesDeviceHandleUntilDispose`、`ExclusiveMode_InitFailureDiagnostics_MapsOccupiedDisallowedSampleRateMultichannelAndDisconnected`、`ExclusiveMode_PlaybackStopped_SuppressesAudclntBufferSizeErrorOnlyAfterEndOfStream` |
| `Tests/Services/NAudioPlaybackServiceConcurrencyTests.cs`（扩充，3 → 4，`-Audio`） | +1（音频） | `PlayToNaturalEnd_ExclusiveMode_RaisesTrackEndedWithoutOutputDeviceError_AndAdvances`（真实 WASAPI 独占自然播完触发 `TrackEnded` 且不误报 `OutputDeviceError`，随后切下一首继续推进） |
| `Tests/Services/NAudioPlaybackServiceDeterministicTests.cs`（扩充，24 → 28） | +4 | `LoadAsync_WithAttachOutputFalse_StagesHeadlessWithoutTouchingOutputFactory_AndAttachesOnPlay`、`Pause_ThenPlay_ReusesExistingOutputWithoutDisposing`、`LoadAsync_NextTrack_DisposesOldOutputBeforeCreatingNewOutput`、`LoadAsync_AndPlay_WhenOutputInitThrowsNotSupportedException_StagesHeadlessAndRaisesOutputDeviceError` |
| `Tests/ViewModels/PlayerViewModelTests.cs`（扩充，34 → 40） | +6 | `Constructor_SyncsOutputModeToDeviceManagerAndProperties`、`DerivedOutputProperties_ReflectAllDeviceAndModeCombinations`、`SelectOutputModeAsync_UpdatesManagerPersistsAndSwitchesOutput_AndSkipsOrRetriesAppropriately`、`SelectOutputDeviceAndMode_RapidInterleavedCalls_OnlyLatestSwitchesOutput`、`ApplyDialogOutputDeviceAsync_SwitchesWhenModeChangesAndSkipsWhenUnchanged`、`SelectedDeviceChanged_FromBackgroundThread_AlsoSyncsOutputMode` |
| `Tests/ViewModels/PlaybackResumeTests.cs`（更新 9 处既有断言，24 条不变） | 0 | 将 6 处 `Received(1).LoadAsync(...)` 显式钉住 `attachOutput: false`，3 处 `DidNotReceive().LoadAsync(...)` 同步为 `Arg.Any<bool>()` |
| `Tests/Services/JsonContractParityTests.cs`（扩充，3 条不变） | 0 | `AppSettings_SourceGenMatchesReflection` 覆盖 `OutputMode = "WasapiExclusive"` 源生成与反射契约对照 |

- 合计默认测试 2 + 6 + 9 + 4 + 6 = **27**（与 `436 − 409 = 27` 一致，全部不依赖真实声卡），另于 `Category=AudioDevice` 新增 **1** 条独占自然播完真机集成测试（`5 → 6`）。

---

## 3. 独立静态核对与单文件发布

| 项 | 方法 / 命令 | 实测结果（`61ea4b6`） |
|---|---|---|
| Core WPF-free | 扫描 `D-player.Core` 下所有 `.cs`（排除 `bin`/`obj`，共 **78** 个文件）匹配 `System\.Windows\|PresentationFramework\|ICollectionView\|CollectionViewSource` | **0 命中** |
| 零抑制项 | 扫描全仓 `.cs`/`.csproj`/`.xaml`（排除 `bin`/`obj`/`.git`/`.superpowers`，共 **203** 个文件）匹配 `#pragma warning disable\|NoWarn` | **0 命中** |
| 耦合审计 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1` | 退出码 `0`；`M2 cycles` = **`0 cycles`**；`M3 layer violations` = **`0 violations`**；`M4` `IPlaybackService = 23 members`（维持不变）；`M6 registered-but-unconsumed services` = **`none`**；`M5 files >600 LOC` 仅余 4 个未触碰旧文件（`PlaylistsViewModel.cs` 832 / `PlaylistViewModel.cs` 760 / `D-player.WinUI\Views\PlayerBar.xaml.cs` 665 / `LibraryViewModel.Scanning.cs` 616），本阶段全部 11 个新增/修改文件均 `< 600 LOC`（见下表） |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | 退出码 `0`；`bin\Release\net11.0-windows\win-x64\publish\D-player.exe` = **3,305,051 bytes**（2026-12-17 22:42:54）；publish 目录共 **4** 个文件（`D-player.exe` 3,305,051 B、`D-player.Core.pdb` 172,612 B、`D-player.pdb` 97,952 B、`appsettings.json` 246 B） |
| Debug 走查产物 | `Get-Item bin\Debug\net11.0-windows\D-player.exe` | **73,728 bytes**（2026-12-17 22:42:11） |

本阶段新增与修改源码文件行数（全量 `< 600 LOC`）：

| 文件 | LOC |
|---|---|
| `D-player.Core/Models/AudioOutputMode.cs`（新） | 40 |
| `D-player.Core/Services/ExclusiveWaveFormatNegotiator.cs`（新） | 280 |
| `D-player.Core/Services/WasapiAudioDeviceManager.cs` | 197 |
| `D-player.Core/Services/WasapiAudioOutputFactory.cs` | 446 |
| `D-player.Core/Services/WasapiManagedWavePlayer.cs`（新） | 383 |
| `D-player.Core/Services/NAudioPlaybackService.cs` | 538 |
| `D-player.Core/Services/NAudioPlaybackService.OutputSwitching.cs` | 560 |
| `D-player.Core/ViewModels/PlayerViewModel.cs` | 443 |
| `D-player.Core/ViewModels/PlayerViewModel.Output.cs`（新） | 220 |
| `Views/Controls/PlayerBar.xaml.cs` | 421 |
| `Views/Dialogs/SettingsDialog.xaml.cs` | 298 |

---

## 4. 行为与契约摘要（复核速查）

| 项 | 实现要点 |
|---|---|
| 输出模式模型与偏好 | `AudioOutputMode`（`WasapiShared = 0` / `WasapiExclusive = 1`）与 `AudioOutputModes` 双向映射，兼容旧 `settings.json` 与未知值安全回退；`IAudioDeviceManager` 统一维护 `(SelectedDeviceId, SelectedDeviceName, OutputMode)`，构造期零硬件调用 |
| 高位深格式协商 | `ExclusiveWaveFormatNegotiator` 锁定音源原生采样率（绝不重采样），按 `32f → 32i → 24in32 (sample24 << 8) → 24p → 16i` 构造 `WaveFormatExtensible` 探测，支持 1↔2 声道无损互转并拒绝 `>2ch` 下混，热路径 `Read(Span<byte>)` 零每帧堆分配且钳制超满幅/NaN 样本 |
| 四象限输出与周期回退 | `WasapiAudioOutputFactory` 支持默认/指定 × 共享/独占四象限；「默认 + 独占」解析当前系统默认渲染终端而不写回 `SelectedDeviceId`；`WasapiManagedWavePlayer` 独占模式启用 MMCSS `"Pro Audio"` 并在 `0x88890020` / `0x88890016` / `0x88890011` 下依次执行 `EventPreferred (20ms)` → `EventDevicePeriod (CreateAudioClient().DefaultDevicePeriod)` → `PollingFallback (60ms)` 三档回退，失败后精准输出 6 类中文诊断异常（绝不静默降级共享） |
| 独占静音门控暂停与曲尾排空 | 独占暂停不调用内层 `WasapiPlayer.Pause()`，而是开启 `ExclusiveSilenceGateWaveProvider.IsPaused = true` 冻结上游读取并持续喂送整帧 `0x00` 数字静音帧，稳住外置 DAC 时钟且消除 DMA 残音；`Stop()`/`Dispose()` 在停/释内层后的 `finally` 复位门控；曲尾首次 EOF 先补送 1 块全零静音排空双缓冲，并将 `NAudio.Wasapi 3.3.0` 独占事件模式曲尾 `ReleaseBuffer(0, Silent)` 抛出的 `0x88890016` 仅在真实 EOF 时归一化为正常停止 |
| 启动无输出待命与防误跳 | `IPlaybackService.LoadAsync(Track, bool attachOutput = true)` 保持 `23` 成员不变；`MainViewModel.RestoreLastPlayedAsync` 传入 `attachOutput: false` 跳过硬件打开；`IsOutputSetupException` 纳入 `NotSupportedException` 与 `ArgumentException`，避免不支持的采样率触发歌单连跳 3 首 |
| VM 与 WPF UI 同步 | `PlayerViewModel.Output.cs` 统一管理设备与模式状态并共享 `_deviceSelectVersion` 代际守卫；`PlayerBar` 菜单顶部增 `WASAPI 共享模式` / `WASAPI 独占模式` 单选区，按钮描边改绑 `HasCustomOutputSettings`；`SettingsDialog` 升级双行下拉、设备名 `ToolTip` 与动态 `OutputModeHintText`，统一落盘后关窗切流；`TrackInfoView` 借既有 `SampleRateText` 绑定自动显示 `{sr:N0} Hz · 独占` |

---

## 5. 实机 GUI 验收（2026-12-17，本机桌面窗口）

执行方式：在仓库外 `%TEMP%\phase32-gui-test\` 编写一次性 PowerShell + `UIAutomationClient` 驱动脚本，启动 `bin\Debug\net11.0-windows\D-player.exe`（73,728 bytes），使用生成的全静音测试 WAV（`silent-44k.wav`：`44,100 Hz / 16-bit / 2ch / 30s`、`5,292,044 B`；`silent-192k.wav`：`192,000 Hz / 16-bit / 2ch / 5s`、`3,840,044 B`）全链路走查，全程包在 `try / finally` 内。

### 5.1 本机实测在线音频渲染终端（共 5 台）

`PlayerBar` 输出菜单（共 8 项：`WASAPI 共享模式` / `WASAPI 独占模式` + `系统默认输出` + 5 台在线物理/虚拟终端）：

1. `扬声器 (MOONDROP MM3A)（系统默认）`（ID `{0.0.0.00000000}.{c20b1db3-fecb-4453-af3b-40123bcca2a1}`，硬件独占上限 `96 kHz`）
2. `扬声器 (Gustard USB Audio 2.0)`
3. `扬声器 (Realtek(R) Audio)`
4. `扬声器 (Steam Streaming Speakers)`
5. `F24G40F (NVIDIA High Definition Audio)`

### 5.2 走查前用户数据保护与按字节还原（SHA-256 校验）

走查前后均确认 `Get-Process D-player` 为 `0` 个进程；三份用户数据备份至临时目录并在 `finally` 内按字节覆盖还原：

| 文件（`%LOCALAPPDATA%\D-player\`） | 字节大小 | 走查前 SHA-256 | 走查后还原 SHA-256 | 结果 |
|---|---|---|---|---|
| `settings.json` | 1,044 | `5D3DF995435EE04BFF872CDA864781EE251922CE789AFED24AD42A0283C1B41D` | 同左 | **一致 (`Match=True`)** |
| `queue.json` | 11,245 | `460D6DD58F157C28EF808CA128FD64E529BF07A00FF0230BB459F69894667CCC` | 同左 | **一致 (`Match=True`)** |
| `library-cache.json` | 99,570 | `E6750DB3D8EE991B08E616756DD36FCCF1C9D502B57C73C43D4A462DD27807D4` | 同左 | **一致 (`Match=True`)** |

### 5.3 六项关键路径走查结果

| # | 验收项 | 结论 | 实测证据与观测读数 |
|---|---|---|---|
| 1 | 独占模式启动断点恢复（无输出待命、不抢声卡） | **PASS** | 写入 `OutputMode = "WasapiExclusive"` + `LastPlayedPositionSeconds = 8.0` 启动：无 `"音频输出"` 弹窗（`ErrOnStart=False`），进度安静停在 `0:08 → 0:08`（1.2s 内未自启），`OutputDeviceButton` `HelpText` = `"音频输出：系统默认输出（WASAPI 独占）"`，`TrackInfoView` 显示 `"44,100 Hz · 独占"` |
| 2 | 真实物理 DAC 独占起播 | **PASS** | 从菜单选中 `扬声器 (MOONDROP MM3A)` 后点击 `▶`：无报错弹窗，播放头由 `0:08` 稳步推进至 `0:10`，`HelpText` = `"音频输出：扬声器 (MOONDROP MM3A)（WASAPI 独占）"`，`TrackInfoView` 显示 `"44,100 Hz · 独占"` |
| 3 | 独占暂停/续播 + 播放中 `独占 ↔ 共享` 热切 | **PASS** | ① 暂停定格在 `0:12 → 0:12`（1.3s 内不动且不归零），再按 `▶` 续播至 `0:14`；② 播放中从底栏菜单切 `WASAPI 共享模式`：播放头由 `0:14` 连续推进至 `0:18`，`HelpText` 去独占后缀，`SampleRateText` 变 `"44,100 Hz"`，`settings.json` 实时写入 `"WasapiShared"`；③ 播放中再切回 `WASAPI 独占模式`：推进至 `0:22`，`HelpText` 与 `"44,100 Hz · 独占"` 同步恢复，`settings.json` 实时写入 `"WasapiExclusive"` |
| 4 | `SettingsDialog` 双下拉同步、动态提示与不中断保存 | **PASS** | 打开「设置」后 `OutputModeHintText` 显示独占说明；下拉切共享即时刷新为 `"WASAPI 共享模式 · 与其他应用混音输出，指定设备未连接时不会自动外放到其他设备"`，切回独占即时刷新回 `"WASAPI 独占模式 · 绕过系统混音器按原生采样率直通，播放/暂停期间其他程序无法使用该设备"`；仅将频谱灵敏度改至 `1.3` 点保存后，无报错弹窗、`settings.json` 落盘 `SpectrumSensitivity=1.3` 且保留 `OutputMode="WasapiExclusive"`，播放头由 `0:22` 连续推进至 `0:30` |
| 5 | 硬件不支持采样率（`192 kHz`）与离线固定设备独占报错 | **PASS** | ① **5A（真实 192 kHz 不支持）**：3 首队列首曲 `silent-192k.wav`（`0:02`）于 `MOONDROP MM3A`（上限 `96 kHz`）启动无弹窗，点 `▶` 弹出 `"音频输出"` 弹窗，正文为 `"输出设备「扬声器 (MOONDROP MM3A)」在 WASAPI 独占模式下不支持当前曲目的采样率（192,000 Hz）。 / 请切换其他输出设备，或在底部播放栏切回 WASAPI 共享模式。"`；关闭后仍留在首曲 `0:02`、`"192,000 Hz · 独占"` 且 `settings.json` 保持 `"WasapiExclusive"`（未降级共享、未触发连跳 3 首）；<br>② **5B（离线指定设备独占）**：写入离线设备 `"外置 USB 解码器 (独占离线)"` 与 `0:05` 重启无弹窗，点 `▶` 弹出 `"音频输出"` 提示 `"输出设备「外置 USB 解码器 (独占离线)」当前未连接或未开启电源。"`，关闭后仍停在 `0:05` |
| 6 | `600×500` 极窄窗底栏与菜单零重叠 | **PASS** | `MoveWindow(600, 500)` 下 `Repeat.Right = 536`、`Mute.Left = 550`（净间隙 **`+14 px`**，零重叠），`OutputDeviceButton` 保持 `32×32`，展开菜单含全部 `8` 项（宽 `287 px`）正常可见 |

---

## 6. 已知边界与观察项

- **自动化走查使用全静音测试 WAV**：桌面自动化走查覆盖启动待命、真实 WASAPI Exclusive 硬件打开/停播/热切、采样率拒绝诊断、设置落盘与窄窗布局；暂停期精确全零静音帧与超满幅钳制由 `ExclusiveWaveFormatNegotiatorTests` 与 `WasapiAudioOutputFactoryTests` 的有声样本确定性单测 100% 钉住。
- **按需解析默认终端（无常驻 `IMMNotificationClient`）**：在「系统默认输出 + 独占模式」下，独占流锁定的是开播瞬间的系统默认渲染终端；播放中途在 Windows 声音设置里更改默认设备不会自动迁移，会在切歌或再次点击输出菜单时重新解析最新默认终端。
- **不自动重采样 / 不自动下混多声道 / 不接管硬件主音量**：硬件不支持当前曲目原生采样率或 `>2` 声道规格时，明确弹窗提示而不静默降级共享或丢弃声道；音量继续走软件层 `VolumeSampleProvider`（软件音量 `100%` 且 EQ 关闭即为单位增益直通）。
- **`D-player.WinUI` 壳冻结**：本阶段零文件改动，仅由门禁 3 持续验证 0 警告 0 错误编译通过。

---

## 7. 结论

- Phase 32 WASAPI Exclusive 独占音频输出模式**完整达成设计目标**：`AudioOutputMode`、`ExclusiveWaveFormatNegotiator`、`ExclusiveSilenceGateWaveProvider`、`WasapiManagedWavePlayer`、`LoadAsync(attachOutput: false)`、`PlayerViewModel.Output.cs` 与 WPF 双入口 UI 均已落地并验收。
- `verify-gates.ps1 -Full -Audio` 全关通过（0/0、**436 默认 + 6 真实音频 = 442**、0/0），耦合审计 `0 cycles / 0 violations / M4 IPlaybackService = 23 / M6 = none`，全部新增/修改文件 `< 600 LOC`，Core 100% WPF-free，全仓零抑制项，Release 单文件发布自检通过（`D-player.exe` **3,305,051 bytes**，4 文件）。
- 本机实机 GUI 6 项全链路走查全部通过（含真实 `MOONDROP MM3A` 独占起播/暂停续播/热切与 `192,000 Hz` 采样率精准中文报错验证），用户 `%LOCALAPPDATA%\D-player\` 三份 JSON 已按字节还原且 SHA-256 100% 一致，进程清理干净。
