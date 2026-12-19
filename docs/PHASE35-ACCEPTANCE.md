# Phase 35 验收记录（ASIO 音频输出模式支持 · Core + WPF，2026-12-19）

- 日期：2026-12-19
- 分支：`feat/phase35-asio-output`（隔离 worktree `.worktrees/phase35-asio-output`，基线 `master` / `2135e86`）
- 本阶段代码提交区间：`2135e86..a70c3c6`（5 条：`a3661be` 依赖归口与三态模型/`PreferredAsioDriver`、`07aab16` 惰性 `HWND_MESSAGE` STA 宿主 `AsioStaThreadHost`、`343260c` `AsioManagedWavePlayer` 状态机与静音门控/STA 停机/热重置、`22ff109` `IAudioDeviceManager` 扩展与 `RoutingAudioOutputFactory` DI 接线、`a70c3c6` `PlayerViewModel` 三态编排与 WPF `PlayerBar` / `SettingsDialog` 控制面板联动；本文档提交与终审同步另计）
- 本轮验收测量点：**`a70c3c6`（干净已提交工作树，无未提交产品/测试代码）**
- 设计：[2026-12-19-d-player-phase35-asio-output-design.md](./superpowers/specs/2026-12-19-d-player-phase35-asio-output-design.md)
- 范围：`D-player.Core`（`NAudio.Core / Wasapi / Asio 3.4.0` + `z440.atl.core 8.1.0` 归口、`AudioOutputMode.Asio` 三态枚举、`AppSettings.PreferredAsioDriver` 正交偏好、`AsioStaThreadHost` 纯 Win32 `HWND_MESSAGE` 惰性 STA 消息泵宿主、`AsioManagedWavePlayer` 双声道直通/单声道镜像/软件静音门控暂停/STA 串行停机/`DriverResetRequest` 热恢复、`RoutingAudioOutputFactory` 三态分发且 `WasapiAudioOutputFactory` 零改动、`PlayerViewModel.Output.cs` 三态编排）+ WPF 主壳（`PlayerBar` 三态输出菜单、`SettingsDialog` 双轨草稿联动与「打开 ASIO 控制面板」按钮及模态锁）+ **+43 条默认单元测试 + +1 条真实音频集成测试**（含独立终审 3 项修复与 +3 条回归测试）；`D-player.WinUI` 壳严格 **0 文件改动**并过门禁 3 零警告编译。
- **本文档覆盖全量门禁、独立静态核对、Release 单文件发布自检与本机实机 GUI 走查（§5）。GUI 于 2026-12-19 在 `bin\Debug\net11.0-windows\D-player.exe` 上通过 UIAutomation 实测三态输出菜单、多驱动不盲选、设置弹窗双轨草稿与按钮显隐、断电旧驱动 `Topping USB Audio Device` 防误外放以及主力 `Gustard USB Audio Device` 在线 `48,000 Hz · ASIO` 输出，三份用户数据已按字节还原并完成 SHA-256 核对。**

---

## 1. 门禁读数

入口：`powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio`，末行：

```text
all requested steps passed.
```

| 关 | 命令 | 实测（2026-12-19，终审修复后） |
|---|---|---|
| 门禁 1 | `dotnet build D-player.slnf -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（6.37 s） |
| 门禁 2 | `dotnet test D-player.slnf -c Debug -v q --filter Category!=AudioDevice` | **517 通过 / 0 失败 / 0 跳过**（含终审 +3 条回归、多驱动延后挂载 +1 条与跨模式快速连点代际合并 +1 条回归） |
| 音频 | `dotnet test D-player.slnf -c Debug -v q --filter Category=AudioDevice` | **9 通过 / 0 失败 / 0 跳过**（12.95 s） |
| 门禁 3 | `dotnet build D-player.WinUI/D-player.WinUI.csproj -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（13.69 s） |

- 全量测试口径：**526 = 517 默认 + 9 真实音频**。Phase 34 收官基线为 `480 = 472 默认 + 8 真实音频`，本阶段默认测试 **+45**（含 `[Theory]` 10 行 + 2 行展开、终审 +3 条、延后挂载 +1 条与快速连点代际合并 +1 条回归）、真实音频集成测试 **+1**（逐条见 §2）。
- 测试命令未加 `--nologo`（MTP 不识别 `--nologo`，会导致退出码 8）。
- 门禁 1/3 的 0 警告是在全仓零 `#pragma warning disable` / `NoWarn` 前提下取得的（§3 核对）。

---

## 2. 新增与扩充测试清单（+45 默认用例 + +1 真实音频 = +46）

| 文件 | 新增 | 用例 / 变更 |
|---|---|---|
| `Tests/Models/AudioOutputModeTests.cs`（新建） | +11 默认 | `ParseOrDefault_RecognizesAllThreeModesCaseInsensitively_AndFallsBackToShared`（10 组 `[InlineData]`）、`Normalize_AndToSettingValue_RoundTripsAllValidModes_AndClampsInvalidEnum` |
| `Tests/Services/JsonContractParityTests.cs`（扩充） | — | `AppSettings_SourceGenMatchesReflection` 补入 `OutputMode = "Asio"` 与 `PreferredAsioDriver = "Gustard USB Audio Device"` |
| `Tests/Services/JsonSettingsPersistenceTests.cs`（扩充） | +1 默认 | `LoadAndUpdate_PreferredAsioDriver_DefaultsNullOnLegacyJson_AndRoundTripsOrthogonallyWithWasapiDevice` |
| `Tests/Services/AsioStaThreadHostTests.cs`（新建） | +7 默认 | 原 6 测（含 `No device is connected to the PC.` 面板报错翻译回归）+ 终审回归 `Dispose_DuringModalControlPanelLoop_DefersIdleSessionDisposeUntilPanelUnwinds_AndRejectsNewInvokes` |
| `Tests/Services/AsioManagedWavePlayerTests.cs`（新建） | +10 默认 | 原 8 测（`FakeAsioSession.Stop()` 升级为经 `SynchronizationContext.Post` 异步派发对齐 `NAudio.Asio 3.4.0` 真实 IL）+ 终审回归 `AsyncPostedStopped_DuringDriverResetAndExplicitStop_DoesNotBreakPausedGateOrEmitDuplicatePlaybackStopped`、`Init_WhenDriverThrowsNoDeviceConnectedMessageWithoutAsioErrorData_TranslatesToHardwareDisconnectedMessage` |
| `Tests/Services/WasapiAudioDeviceManagerTests.cs`（扩充） | +3 默认 | 更新旧三态回落用例，新增 `EnumerateAsioDrivers_TrimsDeduplicatesAndSortsCaseInsensitively_AndReturnsEmptyOnException`、`SelectAsioDriver_IsOrthogonalToWasapiSelection_NormalizesWhitespace_AndRaisesChangedOnlyOnDiff`、`OpenAsioControlPanelAsync_DelegatesToHost` |
| `Tests/Services/RoutingAudioOutputFactoryTests.cs`（新建） | +5 默认 | `CreateOutput_InWasapiModes_DelegatesToWasapiFactoryWithoutStartingAsioHost`（2 组 `[InlineData]`）、`CreateOutput_InAsioMode_WhenNoDriverSelected_ThrowsDistinctMessagesForZeroVsInstalledDrivers`、`CreateOutput_InAsioMode_WhenSelectedDriverNotInstalled_ThrowsUninstalledChineseException`、`CreateOutput_InAsioMode_WhenDriverInstalled_ReturnsAsioManagedWavePlayerWithCanonicalDriverName` |
| `Tests/Extensions/AddDPlayerCoreTests.cs`（扩充） | — | 断言 `IAudioOutputFactory` 解析为 `RoutingAudioOutputFactory`、`AsioStaThreadHost` 单例惰性未启动且同步/异步释放均安全 |
| `Tests/ViewModels/PlayerViewModelAsioTests.cs`（新建） | +7 默认 | `Initialize_RestoresAsioModeAndPreferredDriver_AndFormatsToolTipAndSampleRateBadge`、`SelectOutputModeAsync_FirstSwitchToAsio_AutoSelectsOnlyWhenSingleDriverInstalled_AndNeverBlindPicksAmongMultipleDrivers`、`SelectAsioDriverAsync_UpdatesPreferenceOrthogonallyFromWasapi_AndSharesGenerationGuardWithModeSwitch`、`SwitchingBetweenWasapiAndAsio_PreservesBothDeviceAndDriverPreferencesIndependently`、`ApplyDialogOutputDeviceAsync_PreservesStartupHeadlessStandby_AndSkipsSwitchWhenOnlyInactiveModeDraftChanged`、`OpenAsioControlPanelAsync_DelegatesToDeviceManager_AndPropagatesTranslatedException`、`RapidModeSwitchFollowedByDeviceOrDriverSelection_UpdatesPropertiesSynchronouslyBeforeAwait_AndCoalescesToSingleFinalSwitch` |
| `Tests/Services/NAudioPlaybackServiceDeterministicTests.cs`（扩充） | +1 默认 | `SwitchOutputAsync_WithAttachOutputFalse_DetachesActiveOutputWithoutError_AndDefersPromptUntilPlay`（启动待命态原地保持、活动播放态静默释锁退回无输出暂停态、直按 Play 才弹未选驱动提示） |
| `Tests/Services/NAudioPlaybackServiceConcurrencyTests.cs`（扩充，`Category=AudioDevice`） | +1 音频 | `AsioOutput_RealDriverEnumerationAndFailClosedContract` |

- 合计默认测试 `11 + 1 + 7 + 10 + 3 + 5 + 7 + 1 = +45`（`517 − 472 = 45`），真实音频测试 **+1**（`9 − 8 = 1`）。

---

## 3. 独立静态核对与单文件发布

| 项 | 方法 / 命令 | 实测结果（`a70c3c6`） |
|---|---|---|
| Core WPF-free | 扫描 `D-player.Core` 下全部文件（排除 `bin`/`obj`）匹配 `System\.Windows\|PresentationFramework\|ICollectionView\|CollectionViewSource\|System\.Windows\.Forms` | **0 命中**（`WPF_HITS=0`） |
| 零抑制项 | 扫描全仓 `.cs`/`.csproj`/`.props`/`.targets`（排除 `bin`/`obj`/`.git`/`.superpowers`/`.worktrees`）匹配 `#pragma\s+warning\s+disable\|NoWarn` | **0 命中**（`SUPPRESSION_HITS=0`） |
| WinUI 零改动 | `git diff --name-only master...HEAD -- D-player.WinUI/` | **0 文件**（`WINUI_DIFF_FILES=0`） |
| 耦合审计 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1` | 退出码 `0`；`M2 cycles` = **`0 cycles`**；`M3 layer violations` = **`0 violations`**；`M4` `IPlaybackService = 25 members`（零膨胀）；`M6 registered-but-unconsumed services` = **`none`**；`M5 files >600 LOC` 仍仅为既有 4 个历史观察项，零新增 `> 600 LOC` 文件 |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | 退出码 `0`；`bin\Release\net11.0-windows\win-x64\publish\D-player.exe` = **3,449,103 bytes**（2026-12-19 13:55:10）；publish 目录共 **4** 个文件（`D-player.exe` 3,449,103 B、`D-player.Core.pdb` 192,080 B、`D-player.pdb` 100,756 B、`appsettings.json` 246 B） |
| Debug 走查产物 | `Get-Item bin\Debug\net11.0-windows\D-player.exe` | **73,728 bytes**（2026-12-19 13:54:34） |

本阶段新增及修改源码文件行数（以 `[System.IO.File]::ReadAllLines` 精确统计，全部严格 `< 600 LOC`）：

| 文件 | LOC |
|---|---|
| `D-player.Core/Models/AudioOutputMode.cs` | 57 |
| `D-player.Core/Configuration/AppSettings.cs` | 83 |
| `D-player.Core/Services/AsioStaThreadHost.cs`（新建） | 520 |
| `D-player.Core/Services/AsioManagedWavePlayer.cs`（新建） | 451 |
| `D-player.Core/Services/IAudioDeviceManager.cs` | 42 |
| `D-player.Core/Services/WasapiAudioDeviceManager.cs` | 258 |
| `D-player.Core/Services/RoutingAudioOutputFactory.cs`（新建） | 82 |
| `D-player.Core/Extensions/ServiceCollectionExtensions.cs` | 82 |
| `D-player.Core/ViewModels/PlayerViewModel.cs` | 447 |
| `D-player.Core/ViewModels/PlayerViewModel.Output.cs` | 326 |
| `Views/Controls/PlayerBar.xaml.cs` | 502 |
| `Views/Dialogs/SettingsDialog.xaml` | 245 |
| `Views/Dialogs/SettingsDialog.xaml.cs` | 537 |

---

## 4. 行为与契约摘要（复核速查）

| 项 | 实现要点 |
|---|---|
| 惰性 `HWND_MESSAGE` STA 宿主 `AsioStaThreadHost` | 构造期与 `GetDriverNames()` 零线程/零硬件调用；首次 ASIO 打开、播放或面板操作惰性拉起单条后台 STA 线程（`DPlayer.AsioSta`），通过纯 `user32.dll`/`kernel32.dll` P/Invoke 创建 `HWND_MESSAGE` 隐藏消息窗与 `AsioStaSynchronizationContext`（`PostMessageW`，避免 `PostThreadMessageW` 在模态循环内丢消息）；`_controlPanelDepth` + `_deferredDisposals` 保障阻塞式模态 `ShowControlPanel()` 栈上遇到并发释放时先 `Stop()`、出栈瞬间再 `Dispose()`；通过 `ex.Data["ASIOError"] is AsioError` 零反射识别 `NAudio.Asio 3.4.0` 内部 `AsioException` 错误码 |
| `AsioManagedWavePlayer` 状态机 | 全部操作经 STA 串行封送；`OutputChannelCount <= 0` 硬件未就绪检查优先于采样率检查；2ch → `[0, 1]`、1ch → 双声道镜像 `[0, 1]`（单声道驱动 `[0]`）、`> 2 ch` 明确中文拒绝；`Pause()` 复用 `ExclusiveSilenceGateWaveProvider` 输出全零静音帧锁住 DAC 时钟；固定 `autoStopOnEndOfStream: false` + 内部 `AsioStreamWaveProvider` 清零回调并原子投递 STA 串行停机（阻断 `AsioDevice` MTA 线程池停流 UAF 竞态）；`DriverResetRequest` 自动执行 `Stop → Reinitialize → Start` 且保留静音门控暂停态 |
| 三态路由与双轨偏好 | `RoutingAudioOutputFactory` 在 WASAPI 模式下原样委托未改动的 `WasapiAudioOutputFactory`（0 启动 ASIO STA 线程）；ASIO 模式下严格校验已选与已安装驱动，绝不静默外放；`AppSettings.PreferredAsioDriver` 与 `PreferredDeviceId`/`PreferredDeviceName` 正交独立 |
| VM 与 WPF 交互闭环 | 首次切入 ASIO 且 `PreferredAsioDriver == null` 时仅在整机恰好 1 个驱动时自动选中，多驱动绝不盲选首项；多驱动未选定驱动时以 `SwitchOutputAsync(attachOutput: false)` 静默释放旧输出退回无输出待命态（不提前弹窗打断选驱动，仅在直接按 `Play` 仍未选驱动时弹提示，0 驱动仍即时提示未安装）；底栏输出菜单统一开启 `StaysOpenOnClick` 保持展开，点击顶部模式项原地重建下方设备/驱动列表，点击设备项原地更新 `✓` 并延后清理失效离线项，同时在模态弹窗失焦、`Esc`、点空白处与重击按钮时干净收起；`ApplyDialogOutputDeviceAsync` 仅在活动输出目标真正变更时切流（不检查 `IsOutputUnavailable`，严守启动无输出待命）；`SettingsDialog` 双轨草稿互不覆盖，「打开 ASIO 控制面板」按钮随 ASIO 模式与已安装驱动选中态显隐/启禁，呼出期间锁定全窗控件与 `OnClosing` |

---

## 5. 实机 GUI 验收（2026-12-19，本机桌面窗口）

执行方式：在仓库外 `%TEMP%\phase35-gui-test-*` 运行一次性 PowerShell + `UIAutomationClient` 驱动脚本（走查后已删除临时目录），生成 5 秒静音 `48,000 Hz / 2 ch` WAV，拉起 `bin\Debug\net11.0-windows\D-player.exe`（73,728 bytes），全程包在 `try / finally` 内。

### 5.1 走查项与实测结果

| # | 走查项 | 实测结果 |
|---|---|---|
| 1 | 走查前进程检查与冷启动 | `PRE_DPLAYER_PROCS=0`，`D-player` 主窗口正常拉起（`STEP1_LAUNCHED=OK`） |
| 2 | 底栏三态输出菜单与多驱动不盲选 | 输出菜单列出 `WASAPI 共享模式 / WASAPI 独占模式 / ASIO 模式`；首次切入 `ASIO 模式` 落盘 `OutputMode: Asio`、`PreferredAsioDriver: null`，ToolTip 显示 `音频输出：未选择 ASIO 驱动（ASIO）`；重开菜单列出本机全部 4 个 ASIO 驱动（`DSDTranscoder`、`Gustard USB Audio Device`、`Realtek ASIO`、`Topping USB Audio Device`）（注：初版验收时该步立即弹出 `尚未选择 ASIO 输出驱动` 引导框，后续已按体验优化调整为静默退回无输出待命、仅在直接按 `Play` 时提示） |
| 3 | `SettingsDialog` 双轨草稿与「打开 ASIO 控制面板」按钮 | ASIO 未选驱动时 `OpenAsioControlPanelButton` 可见且 `Enabled=False`；选中 `Topping USB Audio Device` 后立刻变为 `Enabled=True`；切到 `WASAPI 共享模式` 后按钮折叠隐藏（`PanelVisible=False`）；再切回 `ASIO 模式` 后按钮重现且 `Topping` 草稿完整保留（`PanelVisible=True, PanelEnabled=True`） |
| 4 | 未连接旧驱动 `Topping USB Audio Device` 防误外放 | 保存后切流触发模态弹窗：`音频输出 \| ASIO 驱动「Topping USB Audio Device」（48,000 Hz）无法打开、已断开连接或正被其他程序占用：No device is connected to the PC.`，绝不回退默认扬声器外放 |
| 5 | 主力 `Gustard USB Audio Device` 实机 ASIO 输出与徽标 | 从底栏切换至 `Gustard USB Audio Device` 一次打开成功（无报错弹窗），右侧曲目信息栏显示 **`48,000 Hz · ASIO`**，底栏悬停提示更新为 **`音频输出：Gustard USB Audio Device（ASIO）`** |
| 6 | 底栏菜单保持展开、原地刷新与收起（后续体验优化复测） | 实机 DPI 感知真实鼠标走查验证：点击 `ASIO 模式` 保持展开并原地刷新 4 个 ASIO 驱动（带恢复曲目无过早弹窗）、切回 `WASAPI 共享模式` 与点选 WASAPI 设备均保持展开、点选断电 `Topping` 弹出 `音频输出` 框时菜单自动收起不遮挡、`Esc` / 再次点击输出按钮（无反弹重开）/ 点击外部空白处均可干净收起，三份用户 JSON 按 SHA-256 逐字节还原且 `LEFTOVER_PROCESSES=0` |

### 5.2 用户数据保护与按字节还原（SHA-256 校验）

走查前后均确认 `Get-Process D-player` 为 `0` 个进程（`PRE_DPLAYER_PROCS=0`、`LEFTOVER_PROCESSES=0`）；三份用户数据备份至临时目录并在 `finally` 内按字节覆盖还原：

| 文件（`%LocalAppData%\D-player\`） | 走查前 SHA-256 | 还原后 SHA-256 | 核对 |
|---|---|---|---|
| `settings.json` | `648902A6CCE6FA948E65E53C8784E293F4CE15331BE65762211C9453FC5E29AF` | `648902A6CCE6FA948E65E53C8784E293F4CE15331BE65762211C9453FC5E29AF` | **MATCH=True** |
| `queue.json` | `97BE4952573466F2863E3ED6F72946EFF0DE602443BD7A2D3D676F15383028DE` | `97BE4952573466F2863E3ED6F72946EFF0DE602443BD7A2D3D676F15383028DE` | **MATCH=True** |
| `library-cache.json` | `5D5C3E0966B481B080CA9453B8481FD41BAC179D3E761FD15FF57292EBE1533C` | `5D5C3E0966B481B080CA9453B8481FD41BAC179D3E761FD15FF57292EBE1533C` | **MATCH=True** |
