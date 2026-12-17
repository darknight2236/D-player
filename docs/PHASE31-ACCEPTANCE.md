# Phase 31 验收记录（音频输出设备切换 · Core + WPF，2026-12-15）

- 日期：2026-12-15
- 分支：`phase31-audio-device-switching`（基线 `master` / `a5219ac`）
- 本阶段代码提交区间：`a5219ac..4fa7625`（7 条，首个代码提交 `5e63d07`、末提交 `4fa7625`：设备管理器 / 输出工厂与离线防回退 / 播放服务无输出待命与热切 / PlayerViewModel 与同步上下文封送 / WPF 底栏菜单与设置下拉；逐条见 `git log a5219ac..4fa7625`；Task 6 验收与现状文档提交另计）
- 本轮验收测量点：**`4fa7625`（干净已提交工作树，无产品/测试代码改动）**；本文档自身的提交另计
- 设计：[2026-12-14-d-player-phase31-audio-device-switching-design.md](./superpowers/specs/2026-12-14-d-player-phase31-audio-device-switching-design.md)
- 范围：`D-player.Core`（输出设备枚举/选择、WASAPI 输出工厂、播放链无输出待命与热切、`PlayerViewModel` 同步与持久化）+ WPF 主壳（`Icons.xaml`、`PlayerBar`、`SettingsDialog`、`MainWindow`）+ 38 条新增默认单元测试；`D-player.WinUI` 壳冻结，零文件改动（仅门禁 3 编译通过）
- **本文档覆盖全量门禁、独立静态核对、Release 单文件发布自检与本机实机 GUI 走查（§5）。GUI 于 2026-12-15 在 `bin\Debug\net11.0-windows\D-player.exe` 上使用 20 秒全静音测试 WAV 实测，三份用户数据已按字节还原并完成 SHA-256 核对。**

---

## 1. 门禁读数

入口：`powershell -NoProfile -ExecutionPolicy Bypass -File tools/verify-gates.ps1 -Full -Audio`，末行：

```text
all requested steps passed.
```

| 关 | 命令 | 实测（2026-12-15，`4fa7625`） |
|---|---|---|
| 门禁 1 | `dotnet build D-player.slnf -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（1.56 s） |
| 门禁 2 | `dotnet test D-player.slnf -c Debug -v q --filter Category!=AudioDevice` | **401 通过 / 0 失败 / 0 跳过**（runner 1s 884ms，总 2s 230ms） |
| 音频 | `dotnet test D-player.slnf -c Debug -v q --filter Category=AudioDevice` | **5 通过 / 0 失败 / 0 跳过**（runner 3s 450ms，总 3s 803ms） |
| 门禁 3 | `dotnet build D-player.WinUI/D-player.WinUI.csproj -c Debug --nologo -v q` | **0 个警告 / 0 个错误**（12.69 s） |

- 全量测试口径：**406 = 401 默认 + 5 真实音频**。Phase 30 验收基线为 `368 = 363 + 5`，本阶段默认测试 **+38**（逐条见 §2），音频 5 条未增减。
- 测试命令未加 `--nologo`（MTP 不识别 `--nologo`，会导致零测试运行并返回退出码 8）。
- 门禁 1/3 的 0 警告是在全仓零 `#pragma warning disable` / `NoWarn` 前提下取得的（§3 核对）。

---

## 2. 新增与扩充测试清单（+38 条默认测试，全量落入默认门禁）

| 文件 | 新增 | 用例 / 变更 |
|---|---|---|
| `Tests/Services/WasapiAudioDeviceManagerTests.cs`（新） | +6 | `Constructor_DoesNotTouchProbe`、`EnumerateDevices_PlacesDefaultFirst_ThenSortsByNameThenId`、`EnumerateDevices_WhenProbeThrows_ReturnsEmptyWithoutThrowing`、`SelectDevice_WhitespaceAndCaseDifference_NormalizesAndPreservesSnapshotName`、`SelectDevice_RaisesChangedOnlyWhenIdOrNameChanges`、`SelectDevice_NullClearsNameEvenWhenDeviceNamePassed` |
| `Tests/Services/WasapiAudioOutputFactoryTests.cs`（新） | +12 | `Constructor_DoesNotTouchBackend_AndRejectsNulls`、`CreateOutput_DefaultSelection_UsesDefaultRouting`、`CreateOutput_DefaultSelection_WhenNoDefaultEndpoint_ThrowsUnavailable`、`CreateOutput_DefaultSelection_WhenBuildThrowsComException_ThrowsUnavailable`、`CreateOutput_SpecificDeviceOffline_ThrowsWithSnapshotNameAndNeverFallsBackToDefault`、`CreateOutput_SpecificDeviceNotFound_ThrowsWithFallbackMessage`、`CreateOutput_SpecificDeviceActive_RefreshesNameAndDisposesDeviceHandleWithPlayer`、`CreateOutput_SpecificDeviceBuildFails_DisposesHandleAndNeverFallsBackToDefault`、`CreateOutput_SpecificDeviceActive_WhenSelectionChangesDuringLookup_DoesNotOverwriteNewSelection`、`CreateOutput_SpecificDeviceActive_WrapperForwardsWavePlayerMembersAndEvents`、`CreateOutput_WhitespaceDeviceId_NormalizesToDefaultRouting`、`CreateOutput_TryGetDeviceThrowsComException_ThrowsUnavailableWithoutFallback` |
| `Tests/Services/NAudioPlaybackServiceDeterministicTests.cs`（扩充，原 14 → 24） | +10 | `LoadAsync_WhenOutputUnavailable_InstallsHeadlessChainAndAllowsSeek`、`LoadAsync_WhenSourceCreationThrows_PropagatesAndRaisesPlaybackError`、`Play_WhenHeadlessAndDeviceRecovers_AttachesOutputAndResumesFromPosition`、`Play_WhenHeadlessAndDeviceStillOffline_RaisesOutputDeviceErrorAndKeepsPosition`、`Play_HeadlessAttachInFlight_PauseCancelsAutoPlay`、`SwitchOutputAsync_WhilePlaying_DisposesOldAndPlaysNewFromSamePosition`、`SwitchOutputAsync_WhilePaused_KeepsPausedAtSamePosition`、`SwitchOutputAsync_WhenNewDeviceUnavailable_InstallsHeadlessPausedAndRaisesError`、`SwitchOutputAsync_WhenPlayheadNearTrackEnd_DoesNotRaiseTrackEnded`、`PlaybackStoppedWithException_MidPlayback_PausesAtCurrentPositionAndCanResume` |
| `Tests/ViewModels/PlayerViewModelTests.cs`（扩充，原 16 → 26） | +10 | `Constructor_SyncsPreferredDeviceToDeviceManagerAndProperties`、`HasCustomOutputDeviceAndToolTip_WhenDefault_ReturnsExpectedText`、`GetAvailableOutputDevices_DelegatesToDeviceManager`、`SelectOutputDeviceAsync_UpdatesManagerPersistsAndSwitchesOutput`、`SelectOutputDeviceAsync_SameHealthyDevice_SkipsSwitchOutput`、`SelectOutputDeviceAsync_SameDeviceWhenOutputUnavailable_RetriesSwitchOutput`、`ApplyDialogOutputDeviceAsync_OnlySwitchesWhenDeviceIdChanged`、`OutputDeviceError_AndCleanupAsync_ForwardsAndUnsubscribes`、`SelectedDeviceChanged_FromBackgroundThread_MarshalsOntoCapturedSynchronizationContext`、`SelectOutputDeviceAsync_RapidOverlappingCalls_OnlyLatestSwitchesOutput` |
| `Tests/Extensions/AddDPlayerCoreTests.cs`（扩充断言，2 条既有不变） | 0 | 补充断言 DI 容器解析出 `WasapiAudioDeviceManager`（Singleton）与 `WasapiAudioOutputFactory`（Transient） |
| `Tests/Services/JsonContractParityTests.cs`（扩充，3 条既有不变） | 0 | `AppSettings_SourceGenMatchesReflection` 补入 `PreferredDeviceId` 与 `PreferredDeviceName` 契约对照 |

- 合计 6 + 12 + 10 + 10 = **38**，与 `401 − 363 = 38` 一致；全部不依赖真实声卡。

---

## 3. 独立静态核对与单文件发布

| 项 | 方法 / 命令 | 实测结果（`4fa7625`） |
|---|---|---|
| Core WPF-free | 扫描 `D-player.Core` 下所有 `.cs`（排除 `bin`/`obj`，共 **74** 个文件）匹配 `System\.Windows\|PresentationFramework\|ICollectionView\|CollectionViewSource` | **0 命中** |
| 零抑制项 | 扫描 `D-player.Core`、`D-player.csproj`、`D-player.WinUI`、`Tests`、`Themes`、`Views`、`D-player`、`App.xaml.cs`（共 **186** 个文件，以及全仓 198 个 `.cs`/`.csproj`/`.xaml` 排除 `bin`/`obj`/`.git`/`.superpowers`）匹配 `#pragma warning disable\|NoWarn` | **0 命中** |
| 耦合审计 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools/coupling-audit/Invoke-CouplingAudit.ps1` | 退出码 `0`；`M2 cycles` = **`0 cycles`**；`M3 layer violations` = **`0 violations`**；`M6 registered-but-unconsumed services` = **`none`**（`IAudioDeviceManager`、`IAudioOutputFactory` 均已真实消费清零）；`M4` `IPlaybackService = 23 members`；`M5 files >600 LOC` 仅余 4 个未触碰旧文件（`PlaylistsViewModel.cs` 832 / `PlaylistViewModel.cs` 760 / `D-player.WinUI\Views\PlayerBar.xaml.cs` 665 / `LibraryViewModel.Scanning.cs` 616），Phase 31 新增与修改文件全数 `< 600 LOC`（`PlayerViewModel.cs` 573、`NAudioPlaybackService.OutputSwitching.cs` 534、`NAudioPlaybackService.cs` 532） |
| Release 单文件发布 | `dotnet publish D-player.csproj -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true` | 退出码 `0`；`bin\Release\net11.0-windows\win-x64\publish\D-player.exe` = **3,277,403 bytes**（2026-12-15 13:39:11）；publish 目录共 **4** 个文件（`D-player.exe` 3,277,403 B、`D-player.Core.pdb` 166,864 B、`D-player.pdb` 93,324 B、`appsettings.json` 234 B） |
| Debug 走查产物 | `Get-Item bin\Debug\net11.0-windows\D-player.exe` | **73,728 bytes**（2026-12-15 13:14:05） |

- 改动统计（`git diff --stat a5219ac..4fa7625`）：26 个文件，+2,861 / −212 行；删除占位 `StubAudioDeviceManager.cs` 与 `StubAudioOutputFactory.cs`，新增 `AudioOutputUnavailableException.cs`、`WasapiAudioDeviceManager.cs`、`WasapiAudioOutputFactory.cs`、`NAudioPlaybackService.OutputSwitching.cs`、`WasapiAudioDeviceManagerTests.cs`、`WasapiAudioOutputFactoryTests.cs`。`D-player.WinUI/**`、`D-player.slnf`、`tools/**`、`global.json` 零改动。

---

## 4. 行为与契约摘要（复核速查）

| 项 | 实现要点 |
|---|---|
| 设备管理 | `WasapiAudioDeviceManager` 构造期零硬件调用；`EnumerateDevices()` 按需枚举 `DataFlow.Render + DeviceState.Active` 并释放所有 `MMDevice`/`MMDeviceEnumerator`，默认设备置顶、其余按名称与 ID 稳定排序，异常返回空集；`SelectDevice` 归一化空白与名称快照并在锁外触发 `SelectedDeviceChanged` |
| 输出工厂 | `WasapiAudioOutputFactory`：默认输出走 `WithDefaultDeviceStreamRouting()` + `BuildAsync()`（STA 线程卸载防死锁）；指定设备校验 `Exists && IsActive`，离线/异常直接抛 `AudioOutputUnavailableException`（绝不回退系统默认设备），并用 `DisposingDeviceWavePlayer` 在 `Dispose` 时同步释放外部 `MMDevice` |
| 播放链演进 | `PlaybackChain.Output` 可空 + `OutputFaulted` + `_playIntentVersion`；`LoadAsync` 在音源有效但输出离线时安装无输出待命链且不报错；`Play()` 在无输出/故障时后台 `AttachOutputAndPlayAsync`；`SwitchOutputAsync()` 在 `_loadGate` 内拆旧链、保位置/状态/音量/EQ/频谱热切；`OnPlaybackStopped` 无锁拦截异常断开并保留位置置 `Paused`，转发至 `IPlaybackService.OutputDeviceError` |
| VM 与 UI 同步 | `PlayerViewModel` 注入可选 `IAudioDeviceManager?`，将 `SelectedDeviceChanged` 封送到构造时捕获的 UI `SynchronizationContext`；`SelectOutputDeviceAsync` 以 `_deviceSelectVersion` 代际保护连续快速点击；`SettingsDialog` 保留未连接设备选项不因修改其他设置被覆盖，关窗后再触发 `ApplyDialogOutputDeviceAsync`；`MainWindow` 以 `_isShowingOutputError` 防重入弹出 `ConfirmDialog("音频输出", ...)`；`PlayerBar` 实现 810 / 685 px 三档窄窗自适应 |

---

## 5. 实机 GUI 验收（2026-12-15，本机桌面窗口）

执行方式：在仓库外 `%TEMP%\phase31-gui-test\` 编写一次性 PowerShell + `UIAutomationClient` + Win32 + `System.Drawing.Graphics.CopyFromScreen` 自动化驱动脚本，启动 `bin\Debug\net11.0-windows\D-player.exe`（73,728 bytes，系统 DPI 96 / 缩放 100%，桌面交互态），使用生成的 **20 秒、44.1 kHz、16-bit、立体声、振幅全为 0（全静音）** 测试文件 `silent-phase31.wav`（3,528,044 bytes）全链路走查，全程包在 `try / finally` 内。

### 5.1 本机实测枚举到的在线音频渲染终端（共 5 台）

通过 `WasapiAudioDeviceManager.EnumerateDevices()` 实测枚举到本机当前活跃的 5 个渲染设备：

| 顺序 | 友好名称 | 设备 ID | `IsDefault` |
|---|---|---|---|
| 1 | `扬声器 (Gustard USB Audio 2.0)` | `{0.0.0.00000000}.{23481699-5c21-4bb7-afff-1065425e6019}` | `true` |
| 2 | `扬声器 (MOONDROP MM3A)` | `{0.0.0.00000000}.{6dcd4006-f923-427a-91b0-a5d843b8c9b3}` | `false` |
| 3 | `扬声器 (Realtek(R) Audio)` | `{0.0.0.00000000}.{8efcef35-1f44-4745-b0dd-4d7a7f87bde5}` | `false` |
| 4 | `扬声器 (Steam Streaming Speakers)` | `{0.0.0.00000000}.{998069dd-5f81-46ff-92db-b9b8e3e20edb}` | `false` |
| 5 | `F24G40F (NVIDIA High Definition Audio)` | `{0.0.0.00000000}.{0186960d-f7eb-4c67-a817-3b0aab953a3c}` | `false` |

> 说明：本机同时在线多台物理渲染设备，因此走查不仅覆盖了「系统默认输出 ↔ 具体在线设备」，也直接实测了多台物理设备 **A (`扬声器 (MOONDROP MM3A)`) ↔ B (`扬声器 (Realtek(R) Audio)`)** 在播放中与暂停中的真实 WASAPI 切换。

### 5.2 走查前用户数据保护与按字节还原（SHA-256 校验）

走查前后均确认 `Get-Process D-player` 为 0 个进程；三份用户数据备份至 `%TEMP%\phase31-data-backup\`，走查结束后按字节覆盖还原：

| 文件（`%LOCALAPPDATA%\D-player\`） | 字节大小 | 走查前 SHA-256 | 走查后还原 SHA-256 | 结果 |
|---|---|---|---|---|
| `settings.json` | 919 | `8FF849CA447F205841F5824B44F517DE53A877CEAA80EAD9C341C6E6E33AC236` | 同左 | **一致 (`Match=True`)** |
| `queue.json` | 11,245 | `810EA1BBB61B7D1374E36D7F5DDC7CE40D30DCD663BB3F8648460165E2F3B9C2` | 同左 | **一致 (`Match=True`)** |
| `library-cache.json` | 96,695 | `4758EA35A977CABC12211E21537434EE9B37A8AF6209B4EC00DC0A6564C60BCF` | 同左 | **一致 (`Match=True`)** |

### 5.3 五项关键路径走查结果

| # | 验收项 | 结论 | 实测证据与观测读数 |
|---|---|---|---|
| 1 | `PlayerBar` 输出设备按钮与深色弹出菜单 | **PASS** | `OutputDeviceButton` UIA `HelpText` = `"音频输出：系统默认输出"`；左键展开深色 `ContextMenu`，含 6 个菜单项（`系统默认输出` + 5 台在线设备，默认设备带灰字 `（系统默认）` 后缀），深色圆角菜单与紫色勾选对齐、无原生白边（见 `01-playerbar-menu-default.png`） |
| 2 | 播放/暂停中途切流与热接位置保留 | **PASS** | ① 播放至 `0:03 / 0:20` 时从「系统默认输出」切到 `扬声器 (MOONDROP MM3A)`：切换后 `0:04 → 0:05` 继续播放，按钮图标亮紫，`HelpText` = `"音频输出：扬声器 (MOONDROP MM3A)"`，`settings.json` 写入对应 `PreferredDeviceId` 与 `PreferredDeviceName`（`02`/`03`）；② 播放中 `0:06` 从 `MOONDROP MM3A` 切到 `扬声器 (Realtek(R) Audio)`：位置保留在 `0:06 → 0:08` 持续推进，`HelpText` 与 `settings.json` 同步更新；③ 暂停于 `0:08`（等待 1.1s 验证停在 `0:08`）后从 `Realtek(R) Audio` 切回 `MOONDROP MM3A`：切完仍停在 `0:08`（1.2s 内不动，不归零、不自动起播），`HelpText` 与 `settings.json` 同步更新 |
| 3 | `SettingsDialog` 下拉同步与切换保存 | **PASS** | 在当前设备为 `扬声器 (MOONDROP MM3A)` 时打开设置，下拉框显示并选中该设备，说明文本完整显示 `"WASAPI 共享模式 · 指定设备未连接时不会自动外放到其他设备"`（`04`）；下拉改回 `"系统默认输出"` 并保存后，`PlayerBar` `HelpText` 恢复 `"音频输出：系统默认输出"`，`settings.json` 清空 `PreferredDeviceId` 与 `PreferredDeviceName` 为 `null` |
| 4 | 指定设备离线「严防误外放」+ 断点不丢 + 离线设置保留 + 切回续播 | **PASS** | 写入离线 `PreferredDeviceId = "{0.0.0.00000000}.{deadbeef-phase31-0000-0000-000000000000}"`、`PreferredDeviceName = "外置 USB 解码器 (离线验收)"` 及 `LastPlayedPositionSeconds = 8.0` 重启：<br>• **4a**：仅 1 个主窗口无报错弹窗，曲目与 `0:08` 就位，等待 1.5s 保持 `0:08` 未自启播放，`HelpText` = `"音频输出：外置 USB 解码器 (离线验收)"`；<br>• **4b**：菜单末项显示并勾选 `"外置 USB 解码器 (离线验收)（未连接）"`（共 7 项，`05`）；<br>• **4c**：打开 `SettingsDialog` 下拉框显示 `"外置 USB 解码器 (离线验收)（未连接）"`，将频谱灵敏度微调至 `1.2` 点「保存」（`06`），无误报弹窗，且 `settings.json` 仍完整保留原离线 `PreferredDeviceId` / `PreferredDeviceName`（`SpectrumSensitivity = 1.2`）；<br>• **4d**：点 `▶` 弹出标题为 `"音频输出"` 的 `ConfirmDialog`，正文含 `"输出设备「外置 USB 解码器 (离线验收)」当前未连接或未开启电源"`，主窗位置仍停在 `0:08` 未外放（`07`）；<br>• **4e**：关闭弹窗并从菜单切回 `"系统默认输出"` 后点 `▶`，播放头从 `0:08` 向前推进至 `0:10` |
| 5 | 三档窄窗底栏防重叠走查 | **PASS** | 见 §5.4 实测 UIA 边界矩形表与 `08`/`09`/`10` 截图：`860` / `740` / `600` px 下全量非重叠，`860` → `740` 音量滑块由 `100.0 px` 缩至 `56.0 px`，`600` 下音量滑块隐藏且 `Mute.Left > Repeat.Right` |

### 5.4 三档窄窗 UIA 实测边界矩形（DPI 96，单位 px）

| 窗口尺寸（实测 `Actual`） | 传输组末键 `循环模式` `Right` | 音量滑块状态与宽度 | 右侧首个可见控件及 `Left` | `Repeat.Right → 右侧首控件.Left` 间隙 |
|---|---|---|---|---|
| `860×650`（`860×650`） | `666.0` | 可见：`L=724.0, R=824.0, W=100.0` | 静音钮 `L=692.0, R=724.0, W=32.0`；随后输出/EQ/设置宽各 `32.0`（右缘 `864.0 / 904.0 / 944.0`） | **`+26.0 px`**（零重叠） |
| `740×650`（`740×650`） | `606.0` | 可见：`L=666.0, R=722.0, W=56.0` | 静音钮 `L=634.0, R=666.0, W=32.0`；随后输出/EQ/设置宽各 `32.0`（右缘 `756.0 / 790.0 / 824.0`） | **`+28.0 px`**（零重叠） |
| `600×500`（`600×500`） | `536.0` | **隐藏**（`VolumeVisible=False`） | 静音钮 `L=550.0, R=582.0, W=32.0`；随后输出/EQ/设置宽各 `32.0`（右缘 `616.0 / 650.0 / 684.0`） | **`+14.0 px`**（零重叠） |

### 5.5 截图证据列表（保留在仓库外 `%TEMP%\phase31-gui-shots\`，不入仓）

- `01-playerbar-menu-default.png`（1096×674，159,167 B）— 默认态底栏菜单（6 项、紫色勾号、默认设备后缀）
- `02-playerbar-menu-custom.png`（1096×674，159,904 B）— 选定 `MOONDROP MM3A` 后按钮高亮与菜单勾选状态
- `03-playing-after-switch.png`（924×674，45,656 B）— 播放中从默认切到 `MOONDROP MM3A` 后继续推进（`0:05 / 0:20`）
- `04-settings-dialog-online.png`（924×684，64,579 B）— 设置弹窗在线设备下拉同步与 WASAPI 共享模式说明
- `05-menu-offline-pinned.png`（1096×674，151,570 B）— 离线固定设备菜单末项 `（未连接）` 保留与勾选
- `06-settings-offline-preserved.png`（924×684，64,922 B）— 设置弹窗保留 `（未连接）` 设备且微调灵敏度 `1.2`
- `07-offline-play-error-dialog.png`（924×674，51,468 B）— 点 `▶` 弹出 `"音频输出"` 提示且位置仍停在 `0:08`
- `08-layout-860.png`（884×674，48,466 B）— 860×650 宽窗布局（100px 音量滑块）
- `09-layout-740.png`（764×674，36,430 B）— 740×650 中窄窗布局（56px 音量滑块）
- `10-layout-600.png`（624×524，30,428 B）— 600×500 极窄窗布局（音量滑块隐藏、按钮无重叠）

---

## 6. 已知边界与观察项

- **测试音为全静音 WAV，不验证听感爆音**：自动化环境无法做人工听感验收，GUI 走查验证的是功能路径、位置与状态连续性、落盘同步及防误外放行为；真实有声播放中的硬件切流听感依赖硬件驱动响应。
- **按需枚举，未引入常驻 `IMMNotificationClient` 热插拔监听**：菜单打开或设置弹窗打开时按需枚举 Active 终端（「系统默认输出」已由 `WithDefaultDeviceStreamRouting()` 自动跟随 Windows 默认输出切流）；播到一半物理拔掉已指定的设备会触发 `OutputDeviceError` 暂停保进度，需要用户再次打开菜单或点 `▶` 恢复。
- **WASAPI Exclusive / ASIO 留待后续阶段**：`AppSettings.OutputMode` 仍固定 `"WasapiShared"`，独占采样率直通与 ASIO 未在本阶段实现。
- **`D-player.WinUI` 壳冻结，仅有门禁 3 编译覆盖**：WinUI 壳的 `SettingsDialog` 仍为只读占位，未新增输出设备选择 UI，运行时行为未做真机 GUI 走查。
- **UI 轻微视觉观察项（不阻塞验收）**：
  1. `PlayerBar` 的 `OutputDeviceContextMenuStyle` 模板设了 `CornerRadius="6"`，但未给 `ContextMenu` 显式启用 `AllowsTransparency="True"`，弹出层四角外沿保留极细微的原生长方形深底像素（`01`/`02`/`05` 可见，无白色边栏渗透）；
  2. `SettingsDialog` 的 `OutputDeviceComboBox` 条目 `TextBlock` 开启了 `TextTrimming="CharacterEllipsis"`，建议后续可补充 `ToolTip="{Binding DisplayName}"`，便于超长设备名在 420px 弹窗里悬停查看全称；
  3. 600px 极窄窗下 `PlayerBar` 本身零重叠，但中栏既有的 `PlaylistView` 列表表头（`# / 标题 / 艺术家 / 专辑`）在可用列宽压缩后出现既有文字挤叠（`10-layout-600.png` 可见，属既有中栏布局、非 Phase 31 改动范围）。

---

## 7. 结论

- Phase 31 音频输出设备切换功能**完整达成设计目标**：`IAudioDeviceManager` 与 `IAudioOutputFactory` 均已落地消费，耦合审计 `M6 = none`、`0 cycles / 0 violations`，Core 保持 100% WPF-free，全仓零抑制项。
- `verify-gates.ps1 -Full -Audio` 全关通过（0/0、**401 默认 + 5 音频 = 406**、0/0），Release 单文件发布自检通过（`D-player.exe` **3,277,403 bytes**，4 文件）。
- 本机实机 GUI 5 项全链路走查全部通过（覆盖 5 台在线音频终端中的两台真实物理设备互切、离线防误外放、设置持久化保留与 860/740/600px 三档布局测量），用户 `%LOCALAPPDATA%\D-player\` 三份 JSON 已按字节还原且 SHA-256 100% 一致，进程清理干净。
- **未推送**：分支停留在本地 `phase31-audio-device-switching`，待后续统一合入/推送决策。

---

## 8. Phase 31.1 补充验收：窄窗悬浮音量条（2026-12-16）

- 分支：`phase31.1-narrow-volume-popup`（基线 `master` / `e4f4dce`）
- 设计：[2026-12-16-d-player-narrow-volume-popup-design.md](./superpowers/specs/2026-12-16-d-player-narrow-volume-popup-design.md)
- 代码与单测提交：`a897982`（`PlayerViewModel` 新增 `VolumePercentText`、`AdjustVolumeByStep(float)` 与 `PlayerViewModelTests` +8 用例至 `34` 条）、`3a33d23`（`Themes/Controls.xaml` 竖向 `Slider` 触发器、`PlayerBar.xaml(.cs)` 窄窗悬停胶囊、透明桥接、`180ms` 防抖、拖拽锁与强制关闭 + 滚轮 `±5%`）
- **新增用例（+8 条默认测试，全量落入 `Category!=AudioDevice`，26 → 34 条）：**
  - `VolumePercentText_FormatsClampedRoundedPercentageAndNotifiesOnVolumeChange`
  - `AdjustVolumeByStep_ClampsWithinZeroAndOne_AndSkipsRedundantSaveAtBounds`
  - `AdjustVolumeByStep_WhenMutedAndPositiveDelta_UnmutesAndPersistsNewVolume`
  - `AdjustVolumeByStep_WhenMutedAndNegativeDelta_KeepsMutedAndPreservesRestoreVolume`
  - `AdjustVolumeByStep_NonFiniteOrZeroDelta_IsIgnored`（4 组 `[InlineData]`: `0f`、`NaN`、`PositiveInfinity`、`NegativeInfinity`）
- **门禁与耦合审计实测（`3a33d23`）：**
  - `verify-gates.ps1 -Full`：Gate 1 `0` 警告 `0` 错误（`5.99 s`）；Gate 2 `409/409` 通过、`0` 失败、`0` 跳过（`2.11 s`）；Gate 3 `D-player.WinUI` `0` 警告 `0` 错误（`14.45 s`）。
  - `Invoke-CouplingAudit.ps1`：`M2 = 0 cycles`、`M3 = 0 violations`、`M6 = none`、`PlayerViewModel.cs = 585 LOC`、`PlayerBar.xaml.cs = 382 LOC`（均 `< 600`）。
- **本机实机桌面 GUI 走查（`bin\Debug\net11.0-windows\D-player.exe`，`73,728 bytes`，截图存 `%TEMP%\phase31-1-gui-shots\`）：**
  - **宽窗 `860×650`**：内嵌 `VolumeSlider` 保持可见（实测宽 `100`），悬停 `MuteButton` **不弹出** `VolumePopup`；滚轮 `+120` / `-240` 将 `settings.json` `DefaultVolume` 由 `0.50` 步进落盘为 `0.45000002`。
  - **窄窗 `600×500`**：内嵌 `VolumeSlider` 隐藏；悬停 `MuteButton` 正上方浮出圆角竖向胶囊（`45%`，`01-narrow-volume-popup-open.png`）；在胶囊上滚轮 `+120` 变为 `50%`，拖动竖轨滑块越出 `44px` 胶囊边界并按住 `> 260ms` 保持展开不收起，`DefaultVolume` 落盘 `0.8255814`；左键点 `MuteButton` 切换至 `0%` 静音（`02-narrow-volume-popup-muted.png`）并再点恢复至 `83%`；移出光标 `> 180ms` 自动收起（`03-narrow-volume-popup-closed.png`）；分别实测 `Esc`、点击 `OutputDeviceButton`、窗口拉宽至 `860×650` 及临时夺焦窗口触发 `Deactivated` 均立即关闭浮层。
  - **用户数据 SHA-256 备份还原（`%LOCALAPPDATA%\D-player\`）**：`settings.json`（`1,043 B`、`661297...CEEA2`）、`queue.json`（`11,245 B`、`460D6D...67CCC`）与 `library-cache.json`（`99,570 B`、`E6750D...807D4`）全部按字节还原且 `Match=True`，残留 `D-player` 进程数为 **`0`**。

---

## 9. Phase 31.2 补充验收：曲目列表顶部工具栏窄窗自适应（2026-12-17）

- 分支：`phase31.2-playlist-toolbar-responsive`（基线 `master` / `1117b9a`）
- 设计：[2026-12-17-d-player-playlist-toolbar-responsive-design.md](./superpowers/specs/2026-12-17-d-player-playlist-toolbar-responsive-design.md)
- 代码提交：`e3cbcb8`（`PlaylistView.xaml` 顶部工具栏改为双列防撞 `Grid` + `WrapPanel` 并补齐 5 枚按钮中文 `ToolTip` 与无障碍名称；`PlaylistView.xaml.cs` 实现首次可见完整态恒定阈值缓存及 `Expanded` / `CompactSingleRow` / `CompactWrapped` 三态无抖动切换）
- **门禁与耦合审计实测（`e3cbcb8` / 文档同步复验）：**
  - `verify-gates.ps1 -Full`（`e3cbcb8`）：Gate 1 `0` 警告 `0` 错误（`4.37 s`）；Gate 2 `409/409` 通过（`2.37 s`）；Gate 3 `D-player.WinUI` `0` 警告 `0` 错误（`13.84 s`）。
  - `verify-gates.ps1 -Full -Audio`（文档同步复验）：Gate 1 `0` 警告 `0` 错误（`1.47 s`）；Gate 2 `409/409` 通过（`2.01 s`）；Audio `5/5` 真机 WASAPI 通过（`3.66 s`）；Gate 3 `D-player.WinUI` `0` 警告 `0` 错误（`12.31 s`）。
  - `Invoke-CouplingAudit.ps1`：`M2 = 0 cycles`、`M3 = 0 violations`、`M6 = none`、`PlaylistView.xaml.cs = 569 LOC`（`< 600`）。
- **本机实机桌面 GUI 走查（`bin\Debug\net11.0-windows\D-player.exe`，96 DPI 100%，截图存 `%TEMP%\phase31-2-gui-shots\`）：**
  - **宽窗 `1000×650`（常规歌单，`01-wide-1000-expanded.png`）**：5 枚按钮均处于单行完整「图标 + 文字」展开态（`添加` `64×28`、`导入文件夹` `100×28`），最右 `ClearQueueButton` 右缘 `696 <= QueueList.Right 838`，零裁切。
  - **默认窗宽 `800×650` 与最小窗宽 `600×500`（常规歌单，`02-default-800-compact.png`、`03-min-600-compact-single-row.png`）**：5 枚按钮整组切换为 `28×28` 纯图标紧凑单行（`TopSpan = 0`），`ClearQueueButton` 右缘 `416` 均稳居 `QueueList.Right`（`638` / `438`）之内，5 枚按钮完整可见。
  - **悬停 `ToolTip` 与 `清空` 红色警示（`600×500`，`04-min-600-clear-hover.png`）**：UIA 核验 5 枚按钮无障碍名称与设计稿完全一致；光标悬停 `ClearQueueButton` 时按钮图标亮出 `#FF6B6B` 危险红（实测 `87` 个高亮红像素）并弹出深色 `ToolTip='清空当前歌单'`。
  - **文件夹绑定歌单与自动折行/恢复（`05-folder-playlist-narrow-wrapped.png`、`06-folder-playlist-wide-restored.png`）**：切至带 `SourceFolder` 的文件夹歌单后，`600×500` 下右侧 `RefreshFolderButton`（`Left=412, Right=440`）独立居右上角，与左侧首行右缘（`Row1MaxRight=384`）零重叠；左侧 `WrapPanel` 自动折为 2 行、第 2 行首枚严格左对齐首行（`Row1Left=260 == Row2Left=260`、`RowGap=4`）；拉回 `1000×650` 无抖动恢复单行完整文字态（`添加` `64×28`、`ClearRight=696 < RefreshLeft=812`）。
  - **用户数据 SHA-256 备份还原（`%LOCALAPPDATA%\D-player\`）**：`settings.json`（`1,045 B`、`831523...2B75B`）、`queue.json`（`11,245 B`、`460D6D...67CCC`）与 `library-cache.json`（`99,570 B`、`E6750D...807D4`）全部按字节还原且 `Match=True`，残留 `D-player` 进程数为 **`0`**。
